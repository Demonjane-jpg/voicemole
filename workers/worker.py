"""JSONL named-pipe control; audio uses two single-producer shared-memory rings."""
from __future__ import annotations
import argparse
import concurrent.futures
import json
import mmap
import os
import struct
import sys
import threading
import time
import traceback
from pathlib import Path
import numpy as np
from common import Job, Cancelled, save_json, configure_hf, cached_models_only


class Ring:
    def __init__(self,name):
        self.memory=mmap.mmap(-1,64+192000*4,tagname=name)
        self.capacity=struct.unpack_from("<i",self.memory,40)[0]
        if self.capacity != 192000:
            raise ValueError("Audio protocol capacity mismatch.")
    @property
    def available(self):
        return struct.unpack_from("<q",self.memory,0)[0]-struct.unpack_from("<q",self.memory,8)[0]
    def read(self,count):
        written,read=struct.unpack_from("<qq",self.memory,0)
        count=min(count,written-read)
        start=read%self.capacity
        first=min(count,self.capacity-start)
        part=np.frombuffer(self.memory,dtype="<f4",count=first,offset=64+start*4).copy()
        if first<count:
            part=np.concatenate([part,np.frombuffer(self.memory,dtype="<f4",count=count-first,offset=64).copy()])
        struct.pack_into("<q",self.memory,8,read+count)
        return part
    def write(self,audio):
        written,read=struct.unpack_from("<qq",self.memory,0)
        if len(audio)>self.capacity-(written-read):
            raise RuntimeError("Audio output buffer overflow. Choose faster mode or free GPU resources.")
        start=written%self.capacity
        first=min(len(audio),self.capacity-start)
        self.memory[64+start*4:64+(start+first)*4]=audio[:first].astype("<f4").tobytes()
        if first<len(audio):
            self.memory[64:64+(len(audio)-first)*4]=audio[first:].astype("<f4").tobytes()
        struct.pack_into("<q",self.memory,0,written+len(audio))
    def close(self):
        self.memory.close()


class Worker:
    def __init__(self,root,engine,write):
        self.root=Path(root)
        self.engine=engine
        self.write=write
        self.jobs={}
        self.executor=concurrent.futures.ThreadPoolExecutor(max_workers=1)
        self.stream=None
        self.stream_stop=threading.Event()
        self.model=None
        self.session_id=None
        self.live_request=None
        self.live_lock=threading.Lock()
    def emit(self,event,data):
        self.write({"event":event,"data":data})
    def dispatch(self,message):
        method=message.get("method")
        args=message.get("args",{})
        identifier=message.get("id")
        if method=="cancel":
            job=self.jobs.get(args.get("id"))
            if job: job.cancel.set()
            return
        if method=="shutdown":
            self.stream_stop.set()
            for job in self.jobs.values():job.cancel.set()
            return False
        if method=="live_stop":
            with self.live_lock:
                if args.get("session_id") and args["session_id"]!=(self.live_request or self.session_id):
                    self.write({"id":identifier,"error":"Stale live session stop ignored."})
                    return
                self.live_request=None
                self.stream_stop.set()
            if self.stream:self.stream.join(timeout=30)
            if self.stream and self.stream.is_alive():
                self.write({"id":identifier,"error":"Live worker did not stop. Restart the worker before starting conversion again."})
                return
            self.stream=None
            self.write({"id":identifier,"result":{"stopped":True}})
            return
        if self.engine=='analysis' and len(self.jobs)>=2:
            self.write({'id':identifier,'error':'CPU analyzer is busy; feedback skipped. Audio output is unaffected.'})
            return
        job=Job(self.root,identifier,self.emit)
        if method=="live_start":
            with self.live_lock:self.live_request=args.get("session_id") or identifier
        self.jobs[identifier]=job
        self.executor.submit(self.execute,job,method,args)
    def execute(self,job,method,args):
        state=self.root/"data/jobs"/(job.id+".json")
        persistent=method!="live_accuracy" # Live audio and rolling feedback remain in memory.
        try:
            if persistent:save_json(state,{"id":job.id,"method":method,"status":"running"})
            job.check()
            if self.stream and self.stream.is_alive() and method not in {"health"}:
                raise RuntimeError("Stop live conversion before starting another GPU job.")
            result=self.handle(job,method,args)
            job.check()
            if persistent:save_json(state,{"id":job.id,"method":method,"status":"completed","result":result})
            self.write({"id":job.id,"result":result})
        except Exception as exc:
            traceback.print_exc(file=sys.stderr)
            status="cancelled" if isinstance(exc,Cancelled) else "failed"
            try:
                if persistent:save_json(state,{"id":job.id,"method":method,"status":status,"error":str(exc)})
            except OSError:pass
            self.write({"id":job.id,"error":str(exc)})
        finally:
            self.jobs.pop(job.id,None)
    def handle(self,job,method,args):
        if method=="health":
            return {"engine":self.engine,"python":sys.version.split()[0],"ready":True}
        if method=="download":
            from download_models import download
            return download(job,self.engine)
        if self.engine=="analysis":
            from voice_analysis import AnalysisEngine
            if self.model is None:self.model=AnalysisEngine(self.root)
            if method=="analyze_references":return self.model.references(job,args)
            if method=="rescan_references":
                from reference_scan import scan
                return scan(self.model,job,args)
            if method=="live_accuracy":return self.model.live(job,args)
            if method=="build_conditioning":
                from conditioning import build_conditioning
                return build_conditioning(job,args)
        if self.engine=="tools":
            if method=="rescan_asr":
                from reference_scan import transcribe
                return transcribe(job,args)
            import media
            if method=="prepare_reference":
                from reference_import import prepare_reference
                return prepare_reference(job,args)
            actions={"import":media.import_sources,"prepare":media.prepare_dataset,"approve":media.approve_dataset,
                "cleanup":media.cleanup_preview,"compare":media.compare,"latency":media.measure_latency,
                "analyze":lambda j,a:media.analyze(a["source"]), "decode":media.decode_file}
            if method=="research":
                from research import research
                return research(job,args)
            if method in actions:return actions[method](job,args)
        elif self.engine=="seed":
            if method=="analyze_dataset":
                from speaker_analysis import analyze_dataset
                return analyze_dataset(job,args)
            from seed_engine import SeedEngine
            if self.model is None:self.model=SeedEngine(self.root)
            if method=="convert":return self.model.convert(job,args)
            if method=="convert_stream":return self.model.convert_stream(job,args)
            if method=="separate":return self.model.separate(job,args)
            if method=="train":return self.model.train(job,args)
            if method=="live_start":
                with cached_models_only():
                    result=self.model.start_stream(job,args)
                with self.live_lock:
                    job.check()
                    if self.live_request!=(args.get("session_id") or job.id):
                        raise Cancelled("Live startup was stopped during model loading.")
                    self.session_id=args.get("session_id")
                    result["session_id"]=self.session_id
                    self.stream_stop.clear()
                    self.stream=threading.Thread(target=self.live,args=(job,args),daemon=True)
                    self.stream.start()
                return result
        elif self.engine=="tts":
            from tts_engine import TtsEngine
            if self.model is None:self.model=TtsEngine(self.root)
            if method=="tts":return self.model.generate(job,args)
            if method=="train":return self.model.train(job,args)
            if method=="adapter_smoke":return self.model.adapter_smoke(job,args)
        raise ValueError(f"Unsupported {self.engine} operation: {method}")
    def live(self,job,args):
        incoming=outgoing=None
        try:
            incoming,outgoing=Ring(args["input_ring"]),Ring(args["output_ring"])
            received,sent=0,0
            while not self.stream_stop.is_set():
                if incoming.available > 48000:
                    raise RuntimeError("Conversion cannot keep up: input queue exceeded one second. Output muted.")
                if incoming.available < self.model.block:
                    time.sleep(.003);continue
                block=incoming.read(self.model.block)
                received+=len(block)
                output,inference_ms=self.model.process_stream(block)
                outgoing.write(output);sent+=len(output)
                self.emit("live_metrics",{"session_id":args.get("session_id"),"captured_samples":received,"output_samples":sent,
                    "inference_ms":inference_ms,"input_queue_ms":incoming.available/48,
                    "algorithm_ms":(self.model.block+self.model.cross+self.model.search+self.model.right)/48,
                    "stages":getattr(self.model,"stage_metrics",{}),
                    "sustainable":inference_ms<self.model.block/48})
            # Flush the remaining input and context delay; retain exactly the captured timeline.
            remaining=incoming.read(incoming.available)
            received+=len(remaining)
            delay=self.model.cross+self.model.search+self.model.right
            pending=np.concatenate([remaining,np.zeros(delay+self.model.block,dtype=np.float32)])
            wanted=received+delay
            for start in range(0,len(pending),self.model.block):
                part=pending[start:start+self.model.block]
                output,_=self.model.process_stream(np.pad(part,(0,self.model.block-len(part))))
                count=min(len(output),max(0,wanted-sent))
                if count:outgoing.write(output[:count]);sent+=count
                if sent>=wanted:break
            self.emit("live_flushed",{"session_id":args.get("session_id"),"captured_samples":received,"output_samples":sent,"context_samples":delay})
        except Exception as exc:
            traceback.print_exc(file=sys.stderr)
            self.emit("live_error",{"session_id":args.get("session_id"),"error":str(exc)})
        finally:
            if incoming:incoming.close()
            if outgoing:outgoing.close()


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--pipe",required=True)
    parser.add_argument("--root",required=True)
    parser.add_argument("--engine",choices=["tools","seed","tts","analysis"],required=True)
    options=parser.parse_args()
    if options.engine=="analysis":
        os.environ["OMP_NUM_THREADS"]="2"
        os.environ["MKL_NUM_THREADS"]="2"
        if os.name=="nt":
            import ctypes
            kernel=ctypes.windll.kernel32;kernel.GetCurrentProcess.restype=ctypes.c_void_p
            kernel.SetPriorityClass.argtypes=[ctypes.c_void_p,ctypes.c_uint]
            kernel.SetPriorityClass(kernel.GetCurrentProcess(),0x4000) # BELOW_NORMAL, no elevation.
    root=Path(options.root).resolve()
    configure_hf(root)
    os.environ["TORCH_HOME"]=str(root/".runtime/torchhub")
    lock=threading.Lock()
    # Client opens the already-created current-user-only server pipe.
    with open("\\\\.\\pipe\\"+options.pipe,"r+b",buffering=0) as pipe:
        print("Voicemole worker connected: "+options.engine, file=sys.stderr, flush=True)
        import ctypes
        from ctypes import wintypes
        import msvcrt
        handle=msvcrt.get_osfhandle(pipe.fileno())
        kernel=ctypes.WinDLL("kernel32",use_last_error=True)
        kernel.ReadFile.argtypes=[wintypes.HANDLE,ctypes.c_void_p,wintypes.DWORD,ctypes.POINTER(wintypes.DWORD),ctypes.c_void_p]
        kernel.WriteFile.argtypes=kernel.ReadFile.argtypes
        kernel.ReadFile.restype=kernel.WriteFile.restype=wintypes.BOOL
        kernel.PeekNamedPipe.argtypes=[wintypes.HANDLE,ctypes.c_void_p,wintypes.DWORD,ctypes.c_void_p,ctypes.POINTER(wintypes.DWORD),ctypes.c_void_p]
        kernel.PeekNamedPipe.restype=wintypes.BOOL
        def write(message):
            encoded=(json.dumps(message,ensure_ascii=False,allow_nan=False)+"\n").encode("utf-8")
            if os.environ.get("VOICEMOLE_TRACE"):
                print("SEND "+str(message.get("id",message.get("event"))),file=sys.stderr,flush=True)
            with lock:
                offset=0
                while offset<len(encoded):
                    buffer=ctypes.create_string_buffer(encoded[offset:])
                    count=wintypes.DWORD()
                    if not kernel.WriteFile(handle,buffer,len(encoded)-offset,ctypes.byref(count),None):
                        raise ctypes.WinError(ctypes.get_last_error())
                    offset+=count.value
                if os.environ.get("VOICEMOLE_TRACE"):
                    print("SENT bytes "+str(offset),file=sys.stderr,flush=True)
        worker=Worker(root,options.engine,write)
        import io
        # Bypass Windows CRT's per-file-descriptor lock: a blocked CRT read otherwise
        # prevents another thread from writing responses on the same duplex pipe.
        def lines():
            buffer=bytearray()
            while True:
                available=wintypes.DWORD()
                if not kernel.PeekNamedPipe(handle,None,0,None,ctypes.byref(available),None):break
                if not available.value:
                    time.sleep(.005);continue
                chunk=ctypes.create_string_buffer(4096)
                count=wintypes.DWORD()
                if not kernel.ReadFile(handle,chunk,min(len(chunk),available.value),ctypes.byref(count),None):break
                if not count.value:break
                buffer.extend(chunk.raw[:count.value])
                while b"\n" in buffer:
                    line,_,remaining=buffer.partition(b"\n")
                    buffer=bytearray(remaining)
                    yield line.decode("utf-8")
                if len(buffer)>4*1024*1024:raise ValueError("Control message exceeds protocol limit.")
        try:
            for line in lines():
                try:
                    if worker.dispatch(json.loads(line)) is False:break
                except Exception:
                    traceback.print_exc(file=sys.stderr)
        finally:
            worker.stream_stop.set()
            for job in worker.jobs.values():job.cancel.set()
            worker.executor.shutdown(wait=True,cancel_futures=True)


if __name__=="__main__":main()

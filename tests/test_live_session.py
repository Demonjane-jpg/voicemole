"""Worker lifecycle races; no synthetic model is described as inference validation."""
import sys
import threading
from pathlib import Path

sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,Cancelled
from worker import Worker
from common import cached_models_only


def test_live_model_cache_guard_restores_flags_on_failure(monkeypatch):
    from huggingface_hub import constants
    monkeypatch.setattr(constants,"HF_HUB_OFFLINE",False)
    monkeypatch.delenv("HF_HUB_OFFLINE",raising=False)
    import os
    try:
        with cached_models_only():
            assert constants.HF_HUB_OFFLINE and os.environ["HF_HUB_OFFLINE"]=="1"
            raise ValueError("load failed")
    except ValueError:
        pass
    assert not constants.HF_HUB_OFFLINE and "HF_HUB_OFFLINE" not in os.environ


def test_stop_during_model_loading_cannot_start_a_late_stream(tmp_path):
    entered,release=threading.Event(),threading.Event()
    responses,errors,started=[],[],[]
    worker=Worker(tmp_path,"seed",responses.append)
    class LoadingModel:
        def start_stream(self,job,args):
            entered.set()
            assert release.wait(3)
            return {"block_ms":240}
    worker.model=LoadingModel()
    worker.live=lambda *args:started.append(True)
    worker.live_request="pending-session"
    job=Job(tmp_path,"job",lambda *args:None)
    def load():
        try:worker.handle(job,"live_start",{"session_id":"pending-session"})
        except Exception as exc:errors.append(exc)
    thread=threading.Thread(target=load)
    thread.start()
    assert entered.wait(3)
    worker.dispatch({"id":"stop","method":"live_stop","args":{"session_id":"pending-session"}})
    release.set();thread.join(3)
    worker.executor.shutdown(wait=True)
    assert not started and worker.stream is None
    assert len(errors)==1 and isinstance(errors[0],Cancelled)
    assert responses[-1]["result"]["stopped"]


def test_stale_stop_does_not_interrupt_current_session(tmp_path):
    responses=[]
    worker=Worker(tmp_path,"seed",responses.append)
    worker.session_id=worker.live_request="current"
    worker.dispatch({"id":"old-stop","method":"live_stop","args":{"session_id":"old"}})
    worker.executor.shutdown(wait=True)
    assert not worker.stream_stop.is_set()
    assert worker.live_request=="current"
    assert "Stale" in responses[-1]["error"]


def test_old_session_stop_cannot_cancel_new_pending_start(tmp_path):
    responses=[]
    worker=Worker(tmp_path,"seed",responses.append)
    worker.session_id="old"
    worker.live_request="new-loading"
    worker.dispatch({"id":"old-stop","method":"live_stop","args":{"session_id":"old"}})
    worker.executor.shutdown(wait=True)
    assert worker.live_request=="new-loading" and not worker.stream_stop.is_set()
    assert "Stale" in responses[-1]["error"]

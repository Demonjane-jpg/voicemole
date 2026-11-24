import json
import os
import subprocess
import sys
import time
from pathlib import Path
import requests
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,save_json
from research import research

root=Path(__file__).parents[1].resolve();configure_hf(root)
log=(root/"artifacts/tests/research-server.log").open("w",encoding="utf-8")
server=subprocess.Popen([str(root/".runtime/llama/llama-server.exe"),"-m",str(root/".runtime/models/research/Qwen3-8B-Q4_K_M.gguf"),
    "-ngl","99","-c","8192","--host","127.0.0.1","--port","8766","--jinja"],stdout=log,stderr=subprocess.STDOUT,
    creationflags=subprocess.CREATE_NO_WINDOW)
try:
    for attempt in range(120):
        if server.poll() is not None:raise RuntimeError("Research server exited; see artifacts/tests/research-server.log")
        try:
            if requests.get("http://127.0.0.1:8766/health",timeout=2).ok:break
        except requests.RequestException:pass
        if attempt%15==0:print("Loading local research server",flush=True)
        time.sleep(1)
    else:raise TimeoutError("Research server did not start.")
    result=research(Job(root,"research-smoke",lambda e,d:print(d.get("text",""),flush=True)),{
        "description":"calm warm narrator voice clear diction", "limit":4,
        "links":["https://github.com/QwenLM/Qwen3-TTS"],"local_references":[]})
    assert result["results"]["inferred_description"]
    assert not any("Local research model" in x for x in result["results"]["incomplete"])
    save_json(root/"artifacts/tests/research-gpu.json",{"server_ready":True,"local_interpretation":True,
        "source_count":len(result["results"]["sources"]),"incomplete":result["results"]["incomplete"],"report":result["report"]})
    print(json.dumps(result,indent=2),flush=True)
finally:
    server.terminate()
    try:server.wait(timeout=5)
    except subprocess.TimeoutExpired:server.kill();server.wait()
    log.close()

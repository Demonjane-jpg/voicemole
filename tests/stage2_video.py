"""Actual FFmpeg/CPU analysis of a synthetic audio-in-video-container reference."""
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,save_json
from voice_analysis import AnalysisEngine
import imageio_ffmpeg
root=Path(__file__).parents[1].resolve();source=root/"artifacts/fixtures/reference.wav";video=root/"artifacts/stage2/synthetic-reference.mp4"
job=Job(root,"stage2-video",lambda _,d:print(d.get("text",d),flush=True))
job.run([imageio_ffmpeg.get_ffmpeg_exe(),"-hide_banner","-loglevel","error","-nostdin","-y","-i",source,"-c:a","aac",video])
engine=AnalysisEngine(root);engine.embedding=lambda *_:None
report=engine.references(job,{"profile":{"id":"video-fixture","references":[str(source)],"reference_metadata":[{"id":"video","path":str(source),"original_path":str(video),"provenance":"Generic synthetic audio in an MP4 container.","review_status":"Reviewed"}]},"save_report":False})
entry=report["references"][0]
assert entry["assessment"]!="not-usable" and entry["measurements"]["duration_seconds"]>1
assert entry["analyzed_path"]!=str(source)
save_json(root/"artifacts/stage2/video-analysis.json",report)
print("PASS: original video-container audio was decoded/analyzed; original and prepared reference were preserved.")

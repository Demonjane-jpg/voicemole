"""Real multi-paragraph TTS generation; follow with --transcribe in tools env.
ASR coverage is a diagnostic and does not establish voice quality or similarity.
"""
import argparse
import difflib
import json
import re
import sys
from pathlib import Path
import numpy as np
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,read_audio,save_json

parser=argparse.ArgumentParser();parser.add_argument("--transcribe",action="store_true");options=parser.parse_args()
root=Path(__file__).parents[1].resolve();configure_hf(root)
report=root/"artifacts/tests/audit-long-tts.json"
if not options.transcribe:
    from tts_engine import TtsEngine
    paragraphs=[
        "First, this is a longer local speech test. We want a clear voice with enough room for every word to finish. A gentle pause helps the next thought feel natural. The first sentence group ends with the word lantern.",
        "Second, the test continues at a steady pace. Quiet endings matter just as much as loud words. The software should keep punctuation, timing, and the complete audio tail. This paragraph ends with the word silver.",
        "Finally, we check another paragraph without rushing the last sentence. These are generic test words, generated on this computer. No microphone recording is needed for this check. The final word of the complete passage is willow."]
    text="\n\n".join(paragraphs)
    profile={"references":[str(root/"artifacts/fixtures/reference.wav")],"reference_transcript":"This is a local voice test. The quiet ending should finish naturally. A clear sentence leaves enough space for a breath."}
    result=TtsEngine(root).generate(Job(root,"audit-long-tts",lambda _,data:print(data.get("text",data),flush=True)),{"profile":profile,"text":text})
    audio,sr=read_audio(result["output"])
    assert sr==24000 and len(audio)>sr*10 and np.isfinite(audio).all()
    save_json(report,{"generation":result,"text":text,"expected_words":len(re.findall(r"\w+",text)),"finite":True,"listening_review_required":True})
    print("PASS: real three-paragraph TTS generation at 24 kHz",flush=True)
else:
    from faster_whisper import WhisperModel
    state=json.loads(report.read_text("utf-8"))
    model=WhisperModel("small.en",device="cpu",compute_type="int8",cpu_threads=8,download_root=str(root/".runtime/models/whisper"))
    audio,_=read_audio(state["generation"]["output"],16000)
    segments,_=model.transcribe(audio,language="en",vad_filter=False,condition_on_previous_text=False)
    transcript=" ".join(segment.text.strip() for segment in segments)
    expected=re.findall(r"\w+",state["text"].lower());observed=re.findall(r"\w+",transcript.lower())
    matched=sum(block.size for block in difflib.SequenceMatcher(a=expected,b=observed,autojunk=False).get_matching_blocks())
    state["asr"]={"transcript":transcript,"word_coverage":matched/len(expected),"paragraph_end_markers":{word:word in observed for word in ["lantern","silver","willow"]},"diagnostic_only":True}
    save_json(report,state)
    print(json.dumps(state["asr"],indent=2),flush=True)

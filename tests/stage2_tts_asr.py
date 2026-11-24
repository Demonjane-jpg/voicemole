"""CPU word-coverage diagnostic for generated synthetic TTS, not a listening score."""
import difflib,json,re,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import read_audio,save_json,configure_hf
from faster_whisper import WhisperModel
root=Path(__file__).parents[1].resolve();configure_hf(root);path=root/"artifacts/stage2/tts-results.json"
state=json.loads(path.read_text("utf-8"));audio,_=read_audio(state["generation"]["output"],16000)
model=WhisperModel("small.en",device="cpu",compute_type="int8",cpu_threads=2,download_root=str(root/".runtime/models/whisper"),local_files_only=True)
parts,_=model.transcribe(audio,language="en",vad_filter=False,condition_on_previous_text=False)
transcript=" ".join(p.text.strip() for p in parts)
expected=re.findall(r"\w+",state["text"].lower());observed=re.findall(r"\w+",transcript.lower())
matched=sum(block.size for block in difflib.SequenceMatcher(a=expected,b=observed,autojunk=False).get_matching_blocks())
state["asr_diagnostic"]={"transcript":transcript,"expected_words":len(expected),"observed_words":len(observed),"word_coverage":matched/len(expected),"ending_markers":{word:word in observed for word in ["lantern","silver","willow"]},"listening_required":True}
save_json(path,state);print(json.dumps(state["asr_diagnostic"],indent=2))

"""Installed cached-model integration check; no personal audio or GPU use.

Run with the Seed Python runtime. Records measured CPU correctness separately
from the fast unit suite, which does not require model weights.
"""
import json
import sys
from pathlib import Path

import numpy as np

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'workers'))
from common import configure_hf,read_audio
from voice_analysis import AnalysisEngine


def main():
    configure_hf(ROOT)
    import torch,torchaudio
    audio,rate=read_audio(ROOT/'artifacts/fixtures/reference.wav',16000)
    sample=audio[:96000]
    # Measure the old policy for diagnosis; a future runtime may already pass.
    torch.set_num_threads(2)
    probe=torchaudio.compliance.kaldi.fbank(torch.from_numpy(sample.copy())[None,:],num_mel_bins=80,dither=0,sample_frequency=16000)
    probe_expected=probe.numpy().astype(np.float64).mean(0,keepdims=True)
    parallel_error=float(np.max(np.abs(probe.mean(0,keepdim=True).numpy()-probe_expected)))
    engine=AnalysisEngine(ROOT)
    reference=engine.embedding(sample,rate)
    assert reference is not None and not engine.speaker_numeric_failure
    assert torch.get_num_threads()==1
    x=torch.from_numpy(sample.copy())[None,:]
    filterbank=torchaudio.compliance.kaldi.fbank(x,num_mel_bins=80,dither=0,sample_frequency=16000)
    expected=filterbank.numpy().astype(np.float64).mean(0,keepdims=True)
    measured=filterbank.mean(0,keepdim=True).numpy()
    np.testing.assert_allclose(measured,expected,rtol=2e-5,atol=2e-5)
    observations=[]
    before=torch.backends.mkldnn.enabled
    try:
        for backend in (True,False,True):
            torch.backends.mkldnn.enabled=backend
            vector=engine.embedding(sample,rate)
            assert vector is not None and np.isfinite(vector).all()
            cosine=float(np.dot(reference,vector))
            assert cosine>.99999
            observations.append({'mkldnn':backend,'cosine_to_first':cosine,'unit_norm':float(np.linalg.norm(vector))})
        other=engine.embedding(audio[32000:128000],rate)
        assert other is not None
        # Vary the input: the cached model must not return a constant vector.
        assert float(np.linalg.norm(other-reference))>1e-4
        # A corrupted reduction must suppress evidence rather than fabricate it.
        original_mean=torch.Tensor.mean
        try:
            torch.Tensor.mean=lambda self,*a,**kw:original_mean(self,*a,**kw)*32
            assert engine.embedding(sample,rate) is None
            assert engine.speaker_numeric_failure and engine.speaker is None
        finally:
            torch.Tensor.mean=original_mean
    finally:
        torch.backends.mkldnn.enabled=before
    output=ROOT/'artifacts/updated-implementation/continuation/cpu-speaker-validation.json'
    output.parent.mkdir(parents=True,exist_ok=True)
    report={'passed':True,'torch':torch.__version__,'cpu_threads':torch.get_num_threads(),
            'previous_two_thread_mean_max_absolute_error':parallel_error,
            'mean_max_absolute_error':float(np.max(np.abs(measured-expected))),
            'backend_repeats':observations,'different_input_vector_distance':float(np.linalg.norm(other-reference)),
            'corrupt_reduction_withheld':True,'source':'generic synthetic fixture',
            'physical_routing_verified':False,'human_identity_verified':False}
    output.write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    print(json.dumps(report,indent=2))


if __name__=='__main__':main()

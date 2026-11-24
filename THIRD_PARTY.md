# Third-party components

Voicemole integrates the following projects for personal use. Their own notices and license files remain in the downloaded packages/repositories; model licenses must be considered separately from software licenses.

| Component | Source | License / role |
| --- | --- | --- |
| NAudio 2.2.1 | https://github.com/naudio/NAudio | MIT; Windows audio |
| Seed-VC, commit 51383efd921027683c89e5348211d93ff12ac2a8 | https://github.com/Plachtaa/seed-vc | GPL-3.0; conversion and training |
| Qwen3-TTS, commit 022e286b98fbec7e1e916cb940cdf532cd9f488e | https://github.com/QwenLM/Qwen3-TTS | Apache-2.0; TTS and tokenizer |
| Qwen3-8B | https://huggingface.co/Qwen/Qwen3-8B-GGUF | See model card; local research |
| llama.cpp b11609 | https://github.com/ggml-org/llama.cpp | MIT; local research runtime |
| PyTorch / torchaudio | https://pytorch.org | See installed notices; CUDA inference/training |
| Whisper / faster-whisper | https://github.com/SYSTRAN/faster-whisper | MIT; local transcription |
| BigVGAN | https://github.com/NVIDIA/BigVGAN | See upstream code/model notices; conversion vocoder |
| OpenVoice | https://github.com/myshell-ai/OpenVoice | MIT; Seed-VC training augmentation |
| Demucs 4.0.1 | https://github.com/facebookresearch/demucs | MIT; vocal separation |
| DDGS | https://github.com/deedy5/ddgs | MIT; public metasearch |
| yt-dlp / yt-dlp-ejs | https://github.com/yt-dlp/yt-dlp | Unlicense and bundled dependency notices; public reference import |
| imageio-ffmpeg / FFmpeg | https://github.com/imageio/imageio-ffmpeg | See bundled FFmpeg license/configuration; media decoding |
| VB-CABLE | https://vb-audio.com/Cable/ | Separate donationware installation; not bundled |

This project does not bundle proprietary Voicemod models or driver binaries. Refer to the original project/model pages and installed license files for complete terms and dependency attributions.

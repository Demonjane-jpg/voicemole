# Project location repair

The active project is `C:\Users\user\Desktop\Codex Projects\voicemole`.

Open `Start-Voicemole.cmd` to launch `Voicemole-Updated.exe`. The launcher sets the working directory and project root, and keeps the older executable fallbacks.

160 saved metadata, Python environment, activation, and local-package source files were repaired. Only paths within the former project root were rebased. External recordings, corrected text, permissions, approvals, profile IDs, audio files, and model weights were retained. The original metadata bytes are backed up in the ZIP listed by `artifacts/location-repair/validation.json`; the original launcher and edited worker sources are beside it.

The longer location exposed a Windows file-path limit in frozen training audio copies. Training file operations and JSON writes now use extended Windows paths where needed, while stored paths remain ordinary paths. Regression coverage includes an audio copy beyond 260 characters, retained originals/content hashes, boundary-aware rebasing, URI/path keys, backups, and a clean second repair run. Python test scratch directories are isolated under the system temp folder.

Validation passed 88 Python tests, 43 native audio checks, core/media integration, training alignment and checkpoint recovery, 163 UI checks (115 button actions), 42 theme checks, and 49 GPU/CPU audio checks. All 267 saved project paths resolve. Both Python GPU runtimes load from the new location with CUDA available. The existing executable and original design were preserved. GPU checks use synthetic input and software sinks; physical microphone/headphone/virtual-cable acceptance was not performed.

For a later move, run `python scripts/repair-location.py --old-root "FORMER_FOLDER"` using the moved tools Python to inspect proposed changes; add `--apply` to back up and repair them. Close VoiceMole first. This utility changes active data/environment paths, and deliberately leaves historical artifacts and archives intact.

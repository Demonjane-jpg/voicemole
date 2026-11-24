# Windows executable

Published October 14, 2026. Double-click `Voicemole.exe` in the project folder. It is a self-contained, compressed, single-file Windows x64 build that includes the .NET runtime and embedded UI resources. Native runtime libraries extract automatically when required.

Keep the executable in the Voicemole project folder so it can find `workers/`, `.runtime/`, and `data/`. Python environments, model weights, recordings, and voice profiles remain local files alongside the application. The launcher now prefers this root executable.

Rebuild both the ordinary folder publication and the root single-file executable with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Publish
```

Validation ran against the root executable itself: 36 native UI checks and 104 feature checks passed in isolated QA workspaces. The PE header identifies a Windows x64 executable. Build and publication completed with zero warnings and zero errors. Personal voice data was unchanged.

Size: 95,843,004 bytes (91.4 MiB). SHA-256: `960A5DA49878412AAADF4A2A048050AAFDB3DB7DCD610F62A2F341016DBEB42A`.

To check the packaged executable explicitly:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-themes.ps1 -Executable "$PWD/Voicemole.exe"
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-features.ps1 -Executable "$PWD/Voicemole.exe"
```

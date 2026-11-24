param([ValidateSet('Tools','Seed','Tts','Research','All')][string]$Component = 'All', [switch]$DownloadModels)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$projectRoot = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $projectRoot
$env:UV_CACHE_DIR = Join-Path $projectRoot '.runtime/uv-cache'
$env:UV_PYTHON_INSTALL_DIR = Join-Path $projectRoot '.runtime/python'
$env:HF_HOME = Join-Path $projectRoot '.runtime/hf'
$env:PYTHONUTF8 = '1'
function Run([string]$Exe, [string[]]$Arguments) { & $Exe @Arguments; if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" } }
function Download([string]$Url, [string]$File, [string]$Timeout='1200') {
 $temporary = $File + '.download'
 Run 'curl.exe' @('--fail','--location','--retry','2','--connect-timeout','20','--max-time',$Timeout,'--output',$temporary,$Url)
 Move-Item -LiteralPath $temporary -Destination $File -Force
}
$uv = (Get-Command uv -ErrorAction Stop).Source
New-Item -ItemType Directory -Force -Path '.runtime/upstream','.runtime/models','artifacts' | Out-Null
foreach ($entry in @(@('seed-vc','https://github.com/Plachtaa/seed-vc.git','51383efd921027683c89e5348211d93ff12ac2a8'),@('qwen-tts','https://github.com/QwenLM/Qwen3-TTS.git','022e286b98fbec7e1e916cb940cdf532cd9f488e'))) {
 if ($Component -eq 'All' -or ($Component -eq 'Seed' -and $entry[0] -eq 'seed-vc') -or ($Component -eq 'Tts' -and $entry[0] -eq 'qwen-tts')) {
  $checkout = Join-Path '.runtime/upstream' $entry[0]
  if (-not (Test-Path -LiteralPath (Join-Path $checkout '.git'))) { Run 'git' @('clone',$entry[1],$checkout) }
  Run 'git' @('-C',$checkout,'checkout','--detach',$entry[2])
 }
}
foreach ($kind in @('tools','seed','tts')) {
 if ($Component -ne 'All' -and $Component.ToLowerInvariant() -ne $kind) { continue }
 $environment = Join-Path '.runtime' $kind
 if (-not (Test-Path -LiteralPath "$environment/Scripts/python.exe")) { Run $uv @('venv','--python','3.12.11','--managed-python',$environment) }
 $python = Join-Path $environment 'Scripts/python.exe'
 if ($kind -eq 'seed') { Run $uv @('pip','install','--python',$python,'torch==2.4.0','torchaudio==2.4.0','torchvision==0.19.0','--index-url','https://download.pytorch.org/whl/cu124') }
 if ($kind -eq 'tts') { Run $uv @('pip','install','--python',$python,'torch==2.9.1','torchaudio==2.9.1','--index-url','https://download.pytorch.org/whl/cu128') }
 $lock = "scripts/requirements-$kind.lock"
 $backend = @()
 if ($kind -eq 'seed') { $backend = @('--torch-backend','cu124') }
 if ($kind -eq 'tts') { $backend = @('--torch-backend','cu128') }
 if (-not (Test-Path -LiteralPath $lock)) { Run $uv (@('pip','compile',"scripts/requirements-$kind.in",'--python',$python,'--output-file',$lock) + $backend) }
 Run $uv (@('pip','install','--python',$python,'-r',$lock) + $backend)
 if ($kind -eq 'tts') { Run $uv @('pip','install','--python',$python,'--no-deps','.runtime/upstream/qwen-tts') }
 if ($DownloadModels -and $kind -ne 'tools') { Run $python @('workers/download_models.py','--engine',$kind,'--root',$projectRoot) }
}
if ($Component -in @('All','Research')) {
 $headers = @{ 'User-Agent' = 'Voicemole-setup' }
 $release = Invoke-RestMethod 'https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/b11609' -Headers $headers
 $asset = $release.assets | Where-Object { $_.name -match '^llama-.*-bin-win-cuda-12.*-x64.zip$' } | Select-Object -First 1
 if (-not $asset) { $asset = $release.assets | Where-Object { $_.name -match '^llama-.*-bin-win-cpu-x64.zip$' } | Select-Object -First 1 }
 if (-not $asset) { throw 'No supported llama.cpp Windows release asset was found.' }
 $archive = Join-Path $projectRoot '.runtime/llama.zip'
 Download $asset.browser_download_url $archive '600'
 if ($asset.digest -and $asset.digest.StartsWith('sha256:')) {
  if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $asset.digest.Substring(7)) { throw 'llama.cpp archive checksum mismatch.' }
 }
 Expand-Archive -LiteralPath $archive -DestinationPath '.runtime/llama' -Force
 if ($asset.name -match 'cuda') {
  $cudaAsset = $release.assets | Where-Object { $_.name -eq 'cudart-llama-bin-win-cuda-12.4-x64.zip' } | Select-Object -First 1
  if (-not $cudaAsset) { throw 'The pinned CUDA runtime asset is missing.' }
  $cudaArchive = Join-Path $projectRoot '.runtime/llama-cudart.zip'
  Download $cudaAsset.browser_download_url $cudaArchive '600'
  if ($cudaAsset.digest -and (Get-FileHash -LiteralPath $cudaArchive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $cudaAsset.digest.Substring(7)) { throw 'CUDA archive checksum mismatch.' }
  Expand-Archive -LiteralPath $cudaArchive -DestinationPath '.runtime/llama' -Force
 }
 $server = Get-ChildItem -LiteralPath '.runtime/llama' -Filter 'llama-server.exe' -Recurse | Select-Object -First 1
 if ($server -and $server.DirectoryName -ne (Join-Path $projectRoot '.runtime/llama')) { Get-ChildItem -LiteralPath $server.DirectoryName -File | Copy-Item -Destination '.runtime/llama' -Force }
 $release | Select-Object tag_name,@{N='asset';E={$asset.name}},@{N='digest';E={$asset.digest}} | ConvertTo-Json | Set-Content -LiteralPath '.runtime/llama-release.json' -Encoding utf8
 if ($DownloadModels) {
  New-Item -ItemType Directory -Force -Path '.runtime/models/research' | Out-Null
  $researchRepo = Invoke-RestMethod 'https://huggingface.co/api/models/Qwen/Qwen3-8B-GGUF'
  $researchUrl = 'https://huggingface.co/Qwen/Qwen3-8B-GGUF/resolve/' + $researchRepo.sha + '/Qwen3-8B-Q4_K_M.gguf'
  Download $researchUrl '.runtime/models/research/Qwen3-8B-Q4_K_M.gguf'
  @{repo='Qwen/Qwen3-8B-GGUF';revision=$researchRepo.sha;sha256=(Get-FileHash -LiteralPath '.runtime/models/research/Qwen3-8B-Q4_K_M.gguf' -Algorithm SHA256).Hash.ToLowerInvariant()} | ConvertTo-Json | Set-Content -LiteralPath '.runtime/research-model.json' -Encoding utf8
 }
}
Write-Host 'Voicemole runtime setup complete.'

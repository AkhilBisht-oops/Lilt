# Optional per-profile Tara runtime. Does not install system packages or start dictation.
[CmdletBinding()]
param([string]$ProfileDir, [ValidateSet('cpu','cu128')][string]$Device = 'cpu',
      [string]$Python = 'python', [string]$Weights, [string]$Assets, [switch]$DownloadWeights)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if (!$ProfileDir) {
    $ProfileDir = if ($env:LILT_DATA_DIR) { $env:LILT_DATA_DIR }
        elseif (Test-Path -LiteralPath "$repo\run.cmd") { "$repo\.local\profile" }
        else { Join-Path $env:LOCALAPPDATA 'Lilt\Voice' }
}
if ($Weights -and $DownloadWeights) { throw 'Select either a local model or a download.' }
$ProfileDir = [IO.Path]::GetFullPath($ProfileDir)
$runtime = Join-Path $ProfileDir 'TaraRuntime'
$py = Join-Path $runtime 'Scripts\python.exe'
if (!(Test-Path -LiteralPath $py)) {
    & $Python -I -m venv $runtime
    if ($LASTEXITCODE) { throw 'Install 64-bit Python 3.12 or 3.13, then retry.' }
}
& $py -I -c "import sys; assert (3, 11) <= sys.version_info[:2] <= (3, 13) and sys.maxsize > 2**32"
if ($LASTEXITCODE) { throw 'Unsupported Python. Use x64 Python 3.12 or 3.13.' }
$pipArgs = @('-I','-m','pip','--isolated','install','--disable-pip-version-check','--only-binary=:all:','--no-cache-dir','--timeout','150')
& $py @pipArgs --index-url https://pypi.org/simple 'transformers==4.57.6' 'safetensors==0.7.0' 'numpy==2.2.6' 'sympy' 'networkx' 'jinja2' 'setuptools'
if ($LASTEXITCODE) { throw 'Tara dependency installation failed.' }
& $py @pipArgs --no-deps --index-url "https://download.pytorch.org/whl/$Device" "torch==2.10.0+$Device"
if ($LASTEXITCODE) { throw 'PyTorch installation failed.' }
& $py -I -m pip --isolated check
if ($LASTEXITCODE) { throw 'Tara dependency check failed.' }
& $py -I -B -c "import torch; from transformers import WhisperForConditionalGeneration, WhisperFeatureExtractor; print('Tara runtime', torch.__version__, 'CUDA available',torch.cuda.is_available())"
if ($LASTEXITCODE) { throw 'The Tara runtime could not start.' }
$dest = Join-Path $runtime 'assets'
[void][IO.Directory]::CreateDirectory($dest)
$source = 'https://huggingface.co/Trelis/tara/resolve/23ff1cf8e761ffcb8eb26840c3c8d78f16d8b219/'
function Install-LiltTaraFile([string]$Name, [string]$Target, [string]$Digest, [long]$Length, [string]$Local) {
    if ((Test-Path -LiteralPath $Target -PathType Leaf) -and (Get-FileHash -LiteralPath $Target).Hash -eq $Digest) { return }
    $part = $Target + '.' + [guid]::NewGuid().ToString('N') + '.part'
    try {
        if ($Local) {
            if ((Get-Item -LiteralPath $Local).Length -ne $Length) { throw "Unexpected file size for $Name" }
            Copy-Item -LiteralPath $Local -Destination $part
        } else {
            & curl.exe --fail --silent --show-error --location --proto '=https' --retry 2 --max-filesize $Length --output $part ($source + $Name)
            if ($LASTEXITCODE) { throw "Download failed for $Name" }
        }
        if ((Get-Item -LiteralPath $part).Length -ne $Length -or (Get-FileHash -LiteralPath $part).Hash -ne $Digest) {
            throw "Verification failed for $Name"
        }
        if (Test-Path -LiteralPath $Target) { [IO.File]::Replace($part, $Target, $null) }
        else { [IO.File]::Move($part, $Target) }
    } finally {
        if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
    }
}
$files = @(
    @('config.json',1243,'c4af6913be5b4ce974ed82f4ebe45d95b262521010389bfc67bb9bf09a6b2255'),
    @('generation_config.json',3801,'71c4692f1148a9fa0e923ee91100223930a6b4bb54a2ee221c10228de0e9dab0'),
    @('tokenizer.json',3930834,'a7f550dd078671273f0bebe8bdc9b3e57467792d6f721a78a8bc7fe7c4cf12c3'),
    @('preprocessor_config.json',340,'7ccc62c6f2765af1f3b46c00c9b5894426835a05021c8b9c01eecb6dfb542711')
)
foreach ($file in $files) {
    $origin = if ($Assets) { Join-Path $Assets $file[0] } else { '' }
    Install-LiltTaraFile $file[0] (Join-Path $dest $file[0]) $file[2] $file[1] $origin
}
[IO.File]::WriteAllText((Join-Path $dest 'ready-v1'), '23ff1cf8e761ffcb8eb26840c3c8d78f16d8b219')
if ($DownloadWeights -or $Weights) {
    $models = Join-Path $ProfileDir 'Models'
    [void][IO.Directory]::CreateDirectory($models)
    Install-LiltTaraFile 'model.safetensors' (Join-Path $models 'trelis-tara-v1.safetensors') '48722cacd4a64028d785484b4d336ded216c401b52dc1f45a1686050835eac9b' 3087229512 $Weights
    Write-Host 'Tara files verified. Select Tara in Models and apply settings.'
} else { Write-Host 'Tara runtime ready. Open Models and use Download selected for Tara.' }

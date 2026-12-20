# Optional Qwen3 writing model. Reuse the verified Python environment from InstallTara.ps1.
[CmdletBinding()]
param([string]$ProfileDir, [string]$From)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if (!$ProfileDir) {
    $ProfileDir = if ($env:LILT_DATA_DIR) { $env:LILT_DATA_DIR }
        elseif (Test-Path -LiteralPath "$repo\run.cmd") { "$repo\.local\profile" }
        else { Join-Path $env:LOCALAPPDATA 'Lilt\Voice' }
}
$py = Join-Path $ProfileDir 'TaraRuntime\Scripts\python.exe'
if (!(Test-Path -LiteralPath $py -PathType Leaf)) { throw 'Run InstallTara.ps1 to install the local runtime first.' }
$dest = Join-Path $ProfileDir 'Assistant\Qwen3-1.7B'
[void][IO.Directory]::CreateDirectory($dest)
$base = 'https://huggingface.co/Qwen/Qwen3-1.7B/resolve/70d244cc86ccca08cf5af4e1e306ecf908b1ad5e'
# This revision ties the output projection to the input embeddings. Only the
# duplicate lm_head.weight is in shard two. The worker checks this contract.
$files = [ordered]@{
    'config.json' = '1ddb5b89ebc90dcb417a45c213d818577e65976454d29385c8f6140771d95197'
    'tokenizer_config.json' = 'd5d09f07b48c3086c508b30d1c9114bd1189145b74e982a265350c923acd8101'
    'LICENSE' = '832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e'
    'tokenizer.json' = 'aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4'
    'model-00001-of-00002.safetensors' = '169ad53ec313c3a34b06c0809216e4fc072cce444a5d4ff2b59690d064130ed5'
}
foreach ($name in $files.Keys) {
    $file = Join-Path $dest $name
    if (Test-Path -LiteralPath $file) {
        if ((Get-FileHash -LiteralPath $file).Hash -ne $files[$name]) { throw "Unexpected local file $file. Move it aside and retry." }
    } else {
        $part = "$file.part"
        if ((Test-Path -LiteralPath $part -PathType Leaf) -and (Get-FileHash -LiteralPath $part).Hash -eq $files[$name]) {
            # An interrupted install may have completed the download.
            [IO.File]::Move($part, $file)
            Write-Host "Verified $name"
            continue
        }
        if ($From) {
            Copy-Item -LiteralPath (Join-Path $From $name) -Destination $part
        } else {
            Write-Host "Downloading $name"
            & curl.exe -fsSL --proto '=https' --proto-redir '=https' --connect-timeout 30 --speed-time 90 --speed-limit 512 --retry 3 -C - -o $part "$base/$name"
            if ($LASTEXITCODE) { throw "Download stopped. Retry to resume $name." }
        }
        if ((Get-FileHash -LiteralPath $part).Hash -ne $files[$name]) { throw "Invalid file $part. Move it aside and retry." }
        [IO.File]::Move($part, $file)
    }
    Write-Host "Verified $name"
}
Write-Host 'Local assistant files verified. Open the Assistant tab in Lilt.'

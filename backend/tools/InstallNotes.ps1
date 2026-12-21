# One-time provisioning only. No downloads from the desktop application.
[CmdletBinding()]
param([string]$ProfileDir, [string]$CpuArchive)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if (!$ProfileDir) {
    $ProfileDir = if ($env:LILT_DATA_DIR) { $env:LILT_DATA_DIR }
        elseif (Test-Path -LiteralPath "$repo\run.cmd") { "$repo\.local\profile" }
        else { Join-Path $env:LOCALAPPDATA 'Lilt\Voice' }
}
$ProfileDir = (Resolve-Path -LiteralPath $ProfileDir).Path
$py = Join-Path $ProfileDir 'TaraRuntime\Scripts\python.exe'
if (!(Test-Path -LiteralPath $py)) { throw 'Install Tara first.' }
$weights = Join-Path $ProfileDir 'Assistant\Qwen3-1.7B'
$expected = @{
    'config.json' = '1ddb5b89ebc90dcb417a45c213d818577e65976454d29385c8f6140771d95197'
    'tokenizer_config.json' = 'd5d09f07b48c3086c508b30d1c9114bd1189145b74e982a265350c923acd8101'
    'LICENSE' = '832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e'
    'tokenizer.json' = 'aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4'
    'model-00001-of-00002.safetensors' = '169ad53ec313c3a34b06c0809216e4fc072cce444a5d4ff2b59690d064130ed5'
}
foreach ($name in $expected.Keys) {
    $inputFile = Join-Path $weights $name
    if (!(Test-Path -LiteralPath $inputFile) -or (Get-FileHash -LiteralPath $inputFile).Hash -ne $expected[$name]) {
        throw 'Install the pinned Qwen3 weights using InstallAssistant.ps1 first.'
    }
}
if (Get-ChildItem -LiteralPath $weights -File | Where-Object { !$expected.ContainsKey($_.Name) }) {
    throw 'Unexpected file in local Qwen3 weights folder.'
}
$dest = [IO.Directory]::CreateDirectory((Join-Path $ProfileDir 'NotesAI')).FullName
# The CPU libraries and CLI occupy the final 35,929,985 bytes of this pinned ZIP.
# Ignore earlier GPU entries. Check the byte range digest, ZIP CRCs and signatures.
if (!$CpuArchive) {
    $CpuArchive = Join-Path $dest 'ollama-0.40.25-cpu.tail'
    if (!(Test-Path -LiteralPath $CpuArchive)) {
        $url = 'https://github.com/ollama/ollama/releases/download/v0.40.25/ollama-windows-amd64.zip'
        & curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 3 --range 1772815984-1808745968 --max-filesize 35929985 --output "$CpuArchive.part" $url
        if ($LASTEXITCODE) { throw 'CPU runtime download failed.' }
        [IO.File]::Move("$CpuArchive.part",$CpuArchive)
    }
}
if ((Get-FileHash -LiteralPath $CpuArchive).Hash -ne '011A3AC5A981836BA4FB1E8FBC2BB54EAB7085257A166824366884E8F3DC459F') {
    throw 'Unrecognized CPU archive.'
}
$unpack=@'
from zipfile import ZipFile
import sys, re
with ZipFile(sys.argv[1]) as z:
    for f in z.infolist():
        if f.header_offset<0:
            continue
        if f.filename=='ollama.exe' or re.fullmatch(r'lib/ollama/[\w+.-]+', f.filename):
            z.extract(f,sys.argv[2])
'@
& $py -I -c $unpack $CpuArchive $dest
if ($LASTEXITCODE){throw 'Archive validation failed'}
$bin = @(Get-Item -LiteralPath "$dest\ollama.exe") + @(Get-ChildItem -LiteralPath "$dest\lib\ollama" -File | Where-Object { $_.Extension -in '.exe','.dll' })
if ($bin.Count -ne 28) { throw 'Unexpected Ollama runtime contents.' }
foreach ($item in $bin) {
    $sig = Get-AuthenticodeSignature -LiteralPath $item.FullName
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne '716CD3BC8C02361431A18F56F98C72DE88066103') {
        throw 'Invalid Ollama publisher signature.'
    }
}
$wheel = Join-Path $dest 'gguf-0.19.0-py3-none-any.whl'
if (!(Test-Path -LiteralPath $wheel)) {
    & curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 3 -o $wheel 'https://files.pythonhosted.org/packages/b3/bb/d71d6da82763528c2c2ed6b59a9d6142c6595545a4c448e2085d155e88c2/gguf-0.19.0-py3-none-any.whl'
}
if ((Get-FileHash -LiteralPath $wheel).Hash -ne '70bcd10edfe697fb2dad6e40af2234b9d8ece9a41a99761405121ebda1c3c1cd') {
    throw 'Invalid GGUF wheel.'
}

function Import-NotesModel {
    $exe = Join-Path $dest 'ollama.exe'
    $vars = @{}
    $server = $null
    $file = $null
    try {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        $endpoint = '127.0.0.1:' + $listener.LocalEndpoint.Port
        $listener.Stop()
        $homeDir = [IO.Directory]::CreateDirectory((Join-Path $dest 'home')).FullName
        $private = @{ OLLAMA_HOST=$endpoint; OLLAMA_NO_CLOUD='1'; OLLAMA_NOHISTORY='1'
            OLLAMA_MODELS=(Join-Path $dest 'models'); HOME=$homeDir; USERPROFILE=$homeDir }
        foreach ($name in $private.Keys) {
            $vars[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
            [Environment]::SetEnvironmentVariable($name,$private[$name],'Process')
        }
        $file = Join-Path $build 'Modelfile'
        $template = @'
FROM "__QWEN__"
TEMPLATE """{{ range .Messages }}<|im_start|>{{ .Role }}
{{ .Content }}<|im_end|>
{{ end }}<|im_start|>assistant
<think>

</think>

"""
PARAMETER stop <|im_end|>
PARAMETER stop <|im_start|>
'@
        [IO.File]::WriteAllText($file,$template.Replace('__QWEN__',$small.Replace('\','/')),[Text.UTF8Encoding]::new($false))
        $server = Start-Process -FilePath $exe -ArgumentList 'serve' -WorkingDirectory $dest -WindowStyle Hidden -PassThru
        $ready = $false
        for ($i=0; $i -lt 120; $i++) {
            Start-Sleep -Milliseconds 150
            if ($server.HasExited) { throw 'Could not start private Ollama.' }
            try {
                $req = [Net.WebRequest]::Create("http://$endpoint/api/version")
                $req.Proxy = $null
                $req.AllowAutoRedirect = $false
                $req.Timeout = 1000
                $res = $req.GetResponse()
                $ready = [int]$res.StatusCode -eq 200
                $res.Close()
                if ($ready) { break }
            } catch { }
        }
        if (!$ready -or $server.HasExited) { throw 'Local Ollama unavailable.' }
        $oldPreference=$ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            $log = & $exe create lilt-notes:q5 -f $file 2>&1
            if ($LASTEXITCODE) { throw ('Local import failed. ' + ($log | Select-Object -Last 3 | Out-String)) }
        } finally { $ErrorActionPreference=$oldPreference }
        if (!(Test-Path -LiteralPath "$dest\models\manifests-v2\ollama.com\library\lilt-notes\q5")) { throw 'Missing local model.' }
        Write-Host 'Ready for offline notes.'
    } finally {
        if ($file -and (Test-Path -LiteralPath $file)) { [IO.File]::Delete($file) }
        if ($server -and !$server.HasExited) { $server.Kill(); $null=$server.WaitForExit(5000) }
        foreach ($name in $vars.Keys) { [Environment]::SetEnvironmentVariable($name,$vars[$name],'Process') }
    }
}

# The CPU-only build imports GGUF. Keep the original Assistant weights intact.
$build = [IO.Directory]::CreateDirectory((Join-Path $dest ('setup-' + [guid]::NewGuid().ToString('N')))).FullName
$full=Join-Path $build 'qwen-bf16.gguf'
$small=Join-Path $build 'qwen-q5.gguf'
try {
    & $py -I "$PSScriptRoot\convert_notes.py" $wheel $weights $full
    if ($LASTEXITCODE) { throw 'Local conversion failed.' }
    $oldPreference=$ErrorActionPreference
    try {
        $ErrorActionPreference='Continue'
        & "$dest\lib\ollama\llama-quantize.exe" $full $small Q5_K_M 5 2>&1 | Select-Object -Last 2 | Out-String | Write-Verbose
        if ($LASTEXITCODE) { throw 'Local quantization failed.' }
    } finally { $ErrorActionPreference=$oldPreference }
    Import-NotesModel
} finally {
    [IO.File]::Delete($full)
    [IO.File]::Delete($small)
    if (![IO.Directory]::GetFileSystemEntries($build).Length) { [IO.Directory]::Delete($build) }
}

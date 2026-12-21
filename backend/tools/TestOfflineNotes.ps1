# Offline verification for the D-drive development install. Never changes network settings.
[CmdletBinding()]
param([string]$Root = 'D:\Lilt', [int]$WaitSeconds = 600, [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
Set-Location -LiteralPath $Root
$localDir = Join-Path $Root '.local'
$profileDir = Join-Path $localDir 'profile'
$env:DOTNET_ROOT = Join-Path $localDir 'sdk'
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$env:DOTNET_CLI_HOME = Join-Path $localDir 'home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TEMP = $env:TMP = Join-Path $localDir 'temp'
$env:PATH = $env:DOTNET_ROOT + ';' + $env:PATH
$exe = Join-Path $Root 'backend\src\App\bin\Release\net10.0-windows\Lilt.Desktop.exe'
$sdk = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$tests = Join-Path $Root 'backend\tests\Backend.Tests\bin\Release\net10.0-windows\Backend.Tests.dll'
$clips = Join-Path $localDir 'tara-check'
$report = Join-Path $localDir 'notes-offline-check.txt'
if ($DryRun) { $report = Join-Path $localDir 'notes-rehearsal.txt' }
function Write-Result([string]$message) {
    Write-Host $message
    Add-Content -LiteralPath $report -Value $message -Encoding UTF8
}
function Test-Disconnected {
    # An inactive adapter can retain default routes. Virtual switches can also
    # report "Up" without a physical link. Require the physical links to be down.
    $adapters = @(Get-NetAdapter -Physical -ErrorAction Stop)
    if ($adapters.Count -eq 0) { throw 'Cannot determine physical adapter state.' }
    $statusText = ($adapters | ForEach-Object { "$($_.MediaType) $($_.Status)" }) -join ', '
    if ($script:lastState -ne $statusText) {
        Write-Result ("{0:T}   {1}" -f (Get-Date),$statusText)
        $script:lastState = $statusText
    }
    foreach ($adapter in $adapters) {
        if ([string]$adapter.Status -notin 'Disconnected','Disabled','Not Present','Down','LowerLayerDown') {
            return $false
        }
    }
    return $true
}
function Assert-Disconnected {
    if ($DryRun) { Write-Result 'Rehearsal only. Network state is not being certified.'; return }
    if (!(Test-Disconnected)) { throw 'Network active. This run cannot certify offline behavior.' }
    Write-Result 'Offline check OK. Physical network adapters are disconnected.'
}
function Start-DesktopCheck {
    $p = Start-Process -FilePath $exe -ArgumentList '--smoke-test' -WorkingDirectory $Root -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(30000) -or $p.ExitCode -ne 0) { throw 'Desktop startup failed. Close any other smoke test.' }
    Write-Result 'Lilt desktop started and exited with a clean test profile.'
}
function Invoke-NotesChecks([string[]]$options) {
    & $sdk $tests @options | ForEach-Object { Write-Result $_ }
    if ($LASTEXITCODE) { throw 'A local check failed. See the output above.' }
}
$previousEncoding = [Console]::OutputEncoding
try {
    # The test process inherits the console code page. Preserve both scripts
    # before stdout is redirected into the UTF-8 report.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    Set-Content -LiteralPath $report -Value ("Lilt Notes / " + (Get-Date -Format s)) -Encoding UTF8
    foreach ($file in @($exe,$sdk,$tests,"$clips\4.pcm","$clips\4.txt","$profileDir\NotesAI\ollama.exe")) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing required test file $file" }
    }
    if (Get-Process -Name Lilt.Desktop -ErrorAction SilentlyContinue) { throw 'Exit Lilt from its tray menu before running the restart check.' }
    Start-DesktopCheck
    if (!$DryRun) { Write-Result 'READY - Turn Wi-Fi off now. Leave this window open.' }
    Write-Host 'The test starts automatically. It uses a public speech clip and synthetic notes.'
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    if ($DryRun) { $null = Test-Disconnected }
    while (!$DryRun -and !(Test-Disconnected)) {
        if ((Get-Date) -gt $deadline) { throw 'Timed out waiting for offline mode.' }
        Start-Sleep -Seconds 2
    }
    Assert-Disconnected
    Write-Result '1/3   Restarting Lilt...'
    Start-DesktopCheck
    Write-Result '2/3   Testing names, numbers, mixed text, fallback and storage...'
    Invoke-NotesChecks @('--notes-model',$profileDir)
    Assert-Disconnected
    Write-Result '3/3   Testing Tara and Ollama on public mixed-language speech...'
    Invoke-NotesChecks @('--notes-speech',$profileDir,$clips)
    Assert-Disconnected
    if ($DryRun) { Write-Result 'Rehearsal finished. No offline certification.' }
    else { Write-Result 'PASS - Please turn Wi-Fi back on now.' }
} catch {
    Write-Result ("STOPPED - " + $_.Exception.Message)
    Write-Result 'You can turn Wi-Fi back on now.'
    exit 1
} finally {
    [Console]::OutputEncoding = $previousEncoding
}

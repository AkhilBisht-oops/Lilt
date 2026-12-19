[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*\.exe$')][string]$EntryExe,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Compiler = 'ISCC.exe'
)
$ErrorActionPreference = 'Stop'
$publish = (Get-Item -LiteralPath $PublishDirectory -ErrorAction Stop).FullName
$brand = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot '..\docs\design\brand.json') | ConvertFrom-Json
if ($brand.name -notmatch '^[\p{L}\p{N}][\p{L}\p{N} ._-]{0,49}$') { throw 'Unsupported product name.' }
$files = @(Get-ChildItem -LiteralPath $publish -Recurse -Force)
if ($EntryExe -match 'UIPreview|\.Tests\.' -or ($files.Name -match 'UIPreview|\.Tests\.|^\.env|\.pfx$|\.key$|\.pem$|\.pdb$')) {
    throw 'Refusing preview, test, debug or private files. Use a clean production publish directory.'
}
if ($files | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) { throw 'No linked files allowed.' }
$binary = Join-Path $publish $EntryExe
foreach ($path in @($binary, (Join-Path $publish 'THIRD-PARTY-NOTICES.txt'))) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing required file $path" }
}
if ((Get-AuthenticodeSignature -LiteralPath $binary).Status -ne 'Valid') { throw 'Production executable must have a valid signature.' }
$compilerPath = (Get-Command $Compiler -CommandType Application -ErrorAction Stop).Source
$out = Join-Path $PSScriptRoot 'artifacts'
if ($out.StartsWith(($publish.TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose a separate publish directory.' }
$null = New-Item -ItemType Directory -Path $out -Force
& $compilerPath "/DProductName=$($brand.name)" "/DReleaseVersion=$Version" "/DPublishDir=$publish" "/DEntryExe=$EntryExe" "/O$out" (Join-Path $PSScriptRoot 'Windows.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }
Write-Output 'Staging installer only. Sign and test the installer before calculating the final release hash.'

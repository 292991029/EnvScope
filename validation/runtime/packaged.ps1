param([Parameter(Mandatory=$true)][string]$Archive,[Parameter(Mandatory=$true)][string]$Legacy)
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $PSScriptRoot).Path
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$history=(Resolve-Path -LiteralPath $Legacy).Path
if((Get-FileHash -LiteralPath $history).Hash -ne '7952354F39A8BE22ED6D6F0E3BF13B6D374BEE41D51D8471B8F3827EA85F6EB4'){throw 'Unexpected legacy build'}
if((Get-FileHash -LiteralPath $Archive).Hash -ne '71BE682150D8AB85126CD126CCFECEBD61894F9832EF5DE08847CC4E804F2B0B'){throw 'Unexpected preview archive'}
$work=Join-Path $base ('smoke-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -Path $work -ItemType Directory)
Expand-Archive -LiteralPath $Archive -DestinationPath (Join-Path $work 'unpacked')
Push-Location -LiteralPath $work
try {
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 "/r:$fx\WPF\UIAutomationClient.dll" "/r:$fx\WPF\UIAutomationTypes.dll" "/r:$fx\WPF\WindowsBase.dll" "/out:Packaged.exe" "$base\Packaged.cs"
    if($LASTEXITCODE -ne 0){throw 'compile failed'}
    & .\Packaged.exe $history
    if($LASTEXITCODE -ne 0){throw 'smoke failed'}
} finally { Pop-Location }

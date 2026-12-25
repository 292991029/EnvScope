param([Parameter(Mandatory=$true)][string]$Archive,[Parameter(Mandatory=$true)][string]$Legacy,
    [string]$Previous,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedHash='49D4B49B51D114566F923CE461225DAB70D0D6AEAA823148C7219FD6D1E3E242')
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $PSScriptRoot).Path
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$history=(Resolve-Path -LiteralPath $Legacy).Path
if((Get-FileHash -LiteralPath $history).Hash -ne '7952354F39A8BE22ED6D6F0E3BF13B6D374BEE41D51D8471B8F3827EA85F6EB4'){throw 'Unexpected legacy build'}
if((Get-FileHash -LiteralPath $Archive).Hash -ne $ExpectedHash){throw 'Unexpected preview archive'}
$work=Join-Path $base ('smoke-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -Path $work -ItemType Directory)
Expand-Archive -LiteralPath $Archive -DestinationPath (Join-Path $work 'unpacked')
if($Previous){
    if((Get-FileHash -LiteralPath $Previous).Hash -ne 'E4DE793139E91BD2B49FA36D7C4719E330127643C45EF83C41502633105DCFD6'){throw 'Unexpected original P2'}
    Copy-Item -LiteralPath $Previous -Destination (Join-Path $work 'unpacked\Previous.exe')
}
Push-Location -LiteralPath $work
try {
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 "/r:$fx\WPF\UIAutomationClient.dll" "/r:$fx\WPF\UIAutomationTypes.dll" "/r:$fx\WPF\WindowsBase.dll" "/out:Packaged.exe" "$base\PackagedHistory.cs"
    if($LASTEXITCODE -ne 0){throw 'compile failed'}
    & .\Packaged.exe $history
    if($LASTEXITCODE -ne 0){throw 'smoke failed'}
} finally { Pop-Location }

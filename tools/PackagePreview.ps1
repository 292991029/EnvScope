# Build from an isolated source copy after build.ps1 -Mode All -Snapshots.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$dist=Join-Path $root 'dist'
$exe=Join-Path $dist 'EnvScope.exe'
$notes=Join-Path $root 'validation\runtime\P3使用说明.txt'
foreach($inputFile in @($dist,$exe,$notes)) {
    if((Get-Item -LiteralPath $inputFile -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Use local files only'}
}
if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne '0.3.0.4'){throw 'Expected P3 0.3.0.4'}
$dest=Join-Path $dist 'P3-preview-2'
if(Test-Path -LiteralPath $dest){throw 'Preview folder already exists. Use a fresh independent build directory.'}
[void](New-Item -Path $dest -ItemType Directory)
Copy-Item -LiteralPath $exe -Destination $dest
Copy-Item -LiteralPath $notes -Destination $dest
$zip=Join-Path $dest 'EnvScope-P3-preview-win-x64.zip'
Compress-Archive -LiteralPath $exe,$notes -DestinationPath $zip
Get-FileHash -LiteralPath $exe,$zip | Format-List Hash,Path

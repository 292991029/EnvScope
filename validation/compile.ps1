param([ValidateSet('Trial','Trial2','Trial3')][string]$OutputName='Trial')
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$dir=Join-Path -Path $base -ChildPath '.build'
if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked build folder.'}
$system=Join-Path -Path $env:SystemRoot -ChildPath 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path -Path $system -ChildPath 'csc.exe'
$params=@('/nologo','/codepage:65001','/noconfig','/optimize+','/warnaserror+','/target:exe','/main:EnvScope.Trial',('/out:'+(Join-Path -Path $dir -ChildPath ($OutputName+'.exe'))))
foreach($lib in @('System.dll','System.Core.dll','System.Xml.dll','System.Runtime.Serialization.dll','System.Security.dll','System.IO.Compression.dll','System.Xaml.dll','System.Drawing.dll','System.Windows.Forms.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')){
    $params+=('/r:'+(Join-Path -Path $system -ChildPath $lib))
}
$params+=@(Get-ChildItem -LiteralPath (Join-Path -Path $base -ChildPath 'src') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$params+=(Join-Path -Path $PSScriptRoot -ChildPath 'Trial.cs')
$params+=('/win32manifest:'+(Join-Path -Path $base -ChildPath 'ui\app.manifest'))
$prior=$env:TEMP
$prior2=$env:TMP
try {
    $env:TEMP=$dir
    $env:TMP=$dir
    & $compiler @params
    if($LASTEXITCODE -ne 0){throw 'Bridge compilation failed.'}
}finally {
    $env:TEMP=$prior
    $env:TMP=$prior2
}

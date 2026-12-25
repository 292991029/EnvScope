[CmdletBinding()]
param([ValidateSet('Check','Test','Build','All')][string]$Mode='All',[switch]$Snapshots)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$fx=Join-Path -Path $env:SystemRoot -ChildPath 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path -Path $fx -ChildPath 'csc.exe'
if(-not (Test-Path -LiteralPath $compiler -PathType Leaf)){throw 'This build requires the Windows .NET Framework 4.8 compiler.'}
$work=Join-Path -Path $root -ChildPath '.build'
$dist=Join-Path -Path $root -ChildPath 'dist'
foreach($dir in @($work,$dist)){
    if(-not (Test-Path -LiteralPath $dir -PathType Container)){[void](New-Item -Path $dir -ItemType Directory)}
    if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Build directories cannot be links.'}
}
$originalTemp=$env:TEMP
$originalTmp=$env:TMP
function Invoke-EnvScopeCompiler([string[]]$Options){
    & $compiler @Options
    if($LASTEXITCODE -ne 0){throw "Compiler failed ($LASTEXITCODE)"}
}
try {
    $env:TEMP=$work
    $env:TMP=$work
    $common=@('/nologo','/codepage:65001','/utf8output','/noconfig','/optimize+','/platform:anycpu','/warn:4','/warnaserror+')
    foreach($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.Security.dll','System.IO.Compression.dll','System.Xaml.dll','System.Drawing.dll','System.Windows.Forms.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')){
        $common+=('/r:'+(Join-Path -Path $fx -ChildPath $reference))
    }
    $files=@(Get-ChildItem -LiteralPath (Join-Path -Path $root -ChildPath 'src') -File -Filter '*.cs' | Sort-Object Name | Select-Object -ExpandProperty FullName)
    $ui=Join-Path -Path $root -ChildPath 'ui\Shell.xaml'
    if(Test-Path -LiteralPath $ui){$common+=('/resource:'+$ui+',Shell.xaml')}
    if($Mode -eq 'Check'){
        Invoke-EnvScopeCompiler ($common+@('/target:library',('/out:'+(Join-Path -Path $work -ChildPath 'Check.dll')))+$files)
        Write-Output 'Source compiles.'
        return
    }
    $icon=Join-Path -Path $work -ChildPath 'EnvScope.ico'
    $tool=Join-Path -Path $work -ChildPath 'IconMaker.exe'
    Invoke-EnvScopeCompiler ($common+@('/target:exe',('/out:'+$tool),(Join-Path -Path $root -ChildPath 'tools\IconMaker.cs')))
    & $tool $icon
    if($LASTEXITCODE -ne 0){throw 'Icon generation failed.'}
    $common+=@(('/win32icon:'+$icon),('/win32manifest:'+(Join-Path -Path $root -ChildPath 'ui\app.manifest')))
    if($Mode -in @('All','Test')){
        $tester=Join-Path -Path $work -ChildPath 'EnvScope.Tests.exe'
        $testfiles=@(Get-ChildItem -LiteralPath (Join-Path -Path $root -ChildPath 'tests') -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
        Invoke-EnvScopeCompiler ($common+@('/target:exe','/main:EnvScope.Tests',('/out:'+$tester))+$files+$testfiles)
        if($Snapshots){& $tester 'snapshots'}else{& $tester}
        if($LASTEXITCODE -ne 0){throw 'Tests failed.'}
    }
    if($Mode -in @('All','Build')){
        $app=Join-Path -Path $dist -ChildPath 'EnvScope.exe'
        Invoke-EnvScopeCompiler ($common+@('/target:winexe','/main:EnvScope.Program',('/out:'+$app))+$files)
        $smoke=Join-Path -Path $work -ChildPath 'ProductionCheck.exe'
        $withoutUi=@($common | Where-Object {$_ -notlike '/resource:*'})
        Invoke-EnvScopeCompiler ($withoutUi+@('/target:exe',('/out:'+$smoke),(Join-Path -Path $root -ChildPath 'tools\Smoke.cs')))
        & $smoke $app
        if($LASTEXITCODE -ne 0){throw 'Production smoke check failed.'}
        Get-FileHash -LiteralPath $app -Algorithm SHA256
    }
} finally {
    $env:TEMP=$originalTemp
    $env:TMP=$originalTmp
}

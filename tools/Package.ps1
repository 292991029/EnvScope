[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$dist=Join-Path -Path $base -ChildPath 'dist'
$version='0.3.0'
Add-Type -AssemblyName System.IO.Compression
$utf8=[System.Text.UTF8Encoding]::new($false)
function Get-EnvScopeLocalFile([string]$Name) {
    $path=$base
    foreach($component in $Name.Split('/')) {
        if(-not $component -or $component -in @('.','..') -or $component.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {throw 'Invalid release input.'}
        $path=Join-Path -Path $path -ChildPath $component
        if((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Linked release input.'}
    }
    if(-not (Test-Path -LiteralPath $path -PathType Leaf)){throw "No file $Name"}
    return $path
}
$app=Get-EnvScopeLocalFile 'dist/EnvScope.exe'
if([Diagnostics.FileVersionInfo]::GetVersionInfo($app).FileVersion -ne ($version+'.0')){throw 'Version mismatch.'}
function Write-EnvScopePackage([string]$Suffix,[System.Collections.IDictionary]$Files) {
    $prefix='EnvScope-'+$version
    if($Suffix -eq 'source'){$prefix+='-src'}
    $output=Join-Path -Path $dist -ChildPath ('EnvScope-'+$version+'-'+$Suffix+'.zip')
    if(Test-Path -LiteralPath $output){throw "Already exists: $output"}
    $stream=[IO.File]::Open($output,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true,$utf8)
        try {
            foreach($file in $Files.GetEnumerator()) {
                $path=Get-EnvScopeLocalFile $file.Value
                $item=$zip.CreateEntry(($prefix+'/'+$file.Key),[IO.Compression.CompressionLevel]::Optimal)
                $handle=$item.Open()
                try {
                    if($Suffix -eq 'win' -and $file.Value -eq 'docs/QuickStart.txt') {
                        $content=[IO.File]::ReadAllText($path,$utf8).Replace("`r`n","`n").Replace("`n","`r`n")
                        $encoding=[Text.UTF8Encoding]::new($true)
                        $bytes=$encoding.GetPreamble()+$encoding.GetBytes($content)
                    } else { $bytes=[IO.File]::ReadAllBytes($path) }
                    $handle.Write($bytes,0,$bytes.Length)
                } finally { $handle.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
    Get-FileHash -LiteralPath $output -Algorithm SHA256
}
$portable=[ordered]@{'EnvScope.exe'='dist/EnvScope.exe'}
$portable[([string][char]0x4f7f+[char]0x7528+[char]0x8bf4+[char]0x660e+'.txt')]='docs/QuickStart.txt'
$source=[ordered]@{}
foreach($file in @('.gitignore','README.md','build.ps1','ui/app.manifest','ui/Shell.xaml','tools/IconMaker.cs','tools/Smoke.cs','tools/Package.ps1','docs/QuickStart.txt','docs/Validation.md','docs/Results.csv')) {
    $source[$file]=$file
}
foreach($component in @('Attempts','CodeArchive','Compare','Compatibility','Evidence','Insights','Launcher','Library','Materials','Model','NativeImports','NativeLinks','Packages','PairedUI','PairProof','Paths','Program','Progressive','References','Report','Requirements','Sample','Scan','Shell','Signal','Vault')) {
    $file='src/'+$component+'.cs'
    $source[$file]=$file
}
foreach($component in @('EvidenceTests','MaterialsTests','NativeTests','PairTests','Scenarios','Tests','VersionTests','WindowTests')) {
    $file='tests/'+$component+'.cs'
    $source[$file]=$file
}
foreach($file in $source.Values){[void](Get-EnvScopeLocalFile $file)}
Write-EnvScopePackage 'win' $portable
Write-EnvScopePackage 'source' $source

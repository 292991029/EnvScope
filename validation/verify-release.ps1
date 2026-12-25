$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$work=Join-Path -Path $base -ChildPath '.build'
$dir=Join-Path -Path $work -ChildPath (([string][char]0x9a8c+[char]0x6536)+' test '+[Guid]::NewGuid().ToString('N').Substring(0,8))
if((Get-Item -LiteralPath $work -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked scratch path'}
[void](New-Item -Path $dir -ItemType Directory)
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$portable=Join-Path -Path $dir -ChildPath 'EnvScope-0.3.0'
$src=Join-Path -Path $dir -ChildPath 'EnvScope-0.3.0-src'
foreach($variant in @('win','source')){
    $zipPath=Join-Path -Path $base -ChildPath ('dist\EnvScope-0.3.0-'+$variant+'.zip')
    $archive=[IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $seen=@{}
        foreach($entry in $archive.Entries){
            $name=$entry.FullName
            if($name -match '\\|:|(?:^|/)\.\.?/|^\s|^/|\.build|EnvScope\.data|\.esc$|\.esv$|\.writing$|\.busy$|\.pyc$|\.sqlite$|\.pdb$' -or $seen.ContainsKey($name)){throw "Unexpected entry $name"}
            $seen[$name]=$true
            if($variant -eq 'source'){
                if($name -notlike 'EnvScope-0.3.0-src/*' -or $name -match '\.(exe|dll|zip|whl|pyd|png)$'){throw "Invalid source item $name"}
            }else{
                if($name -notlike 'EnvScope-0.3.0/*' -or $name -notmatch '\.(exe|txt)$'){throw "Invalid portable item $name"}
            }
        }
        if($variant -eq 'win' -and $seen.Count -ne 2){throw 'Unexpected portable file count'}
        Write-Output ($variant+' entries '+$seen.Count)
    } finally { $archive.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath,$dir)
}
$app=Join-Path -Path $portable -ChildPath 'EnvScope.exe'
$built=Join-Path -Path $base -ChildPath 'dist\EnvScope.exe'
if((Get-FileHash -LiteralPath $app).Hash -ne (Get-FileHash -LiteralPath $built).Hash){throw 'Executable mismatch'}
$guide=Get-ChildItem -LiteralPath $portable -Filter '*.txt' -File
if($guide.BaseName.Length -ne 4 -or ((Get-Content -LiteralPath $guide.FullName -Raw -Encoding UTF8) -notmatch '^EnvScope 0\.3\.0')){throw 'Quick start encoding'}
foreach($item in Get-ChildItem -LiteralPath $src -Recurse -Force -File){
    $original=Join-Path -Path $base -ChildPath $item.FullName.Substring($src.Length+1)
    if((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash){throw 'Source mismatch'}
    $contents=Get-Content -LiteralPath $item.FullName -Encoding UTF8 -Raw
    if($contents -match '(?i)[A-Z]:\\Users\\|D:\\EnvScope|\.build\\test-runs|-----BEGIN .*PRIVATE KEY-----|ghp_[a-zA-Z0-9]{20,}'){throw ('Review potential local value in '+$item.Name)}
}
& (Join-Path -Path $work -ChildPath 'ProductionCheck.exe') $app
if($LASTEXITCODE -ne 0){throw 'Unpacked app failed'}
if(Test-Path -LiteralPath (Join-Path -Path $portable -ChildPath 'EnvScope.data')) {throw 'Unexpected first-run data'}
Write-Output 'Rebuilding from extracted sources'
& (Join-Path -Path $src -ChildPath 'build.ps1') -Mode All
if($LASTEXITCODE -ne 0){throw 'Rebuild error'}
& (Join-Path -Path $src -ChildPath 'tools\Package.ps1')
Write-Output ('Rebuild and packaging OK. Folder '+$dir)

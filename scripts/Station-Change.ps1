# Remembers in which version the Workstation last really changed, so a release that only changes the
# Controller does not ask for an update on every PC. The version number and comments do not count.
# Package-Full.ps1 runs this. StationChange.cs belongs in the same commit as the new version.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
Push-Location $repo
try{
    $out=Join-Path $repo 'obj\print'
    # Names from file paths end up in the program. These two keep them as they were before the code moved into src.
    & dotnet build src\Workstation\Lantern.Workstation.csproj -c Release -p:Version=0.0.0 -p:Deterministic=true -p:IncludeSourceRevisionInInformationalVersion=false "-p:PathMap=$repo\src\Shared=/%2C$repo\src=/" -p:IntermediateOutputPath=obj/print/ -p:UseSharedCompilation=false -o $out -v q --nologo | Out-Null
    if($LASTEXITCODE){throw "Build failed $LASTEXITCODE"}
    $parts=@((Get-FileHash "$out\Lantern.Workstation.dll").Hash,(Get-FileHash 'src\Setup\Install.wxs').Hash)
    $parts+=(Get-Content "$out\Lantern.Workstation.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | ForEach-Object {"$($_.name) $($_.version)"}
    $root=Join-Path $repo 'obj\payload\sunshine'
    $parts+=Get-ChildItem $root -Recurse -File | Sort-Object FullName | ForEach-Object {"$($_.FullName.Substring($root.Length)) $((Get-FileHash $_.FullName).Hash)"}
    $sha=[Security.Cryptography.SHA256]::Create()
    $print=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($parts -join "`n"))).Replace('-','')
    $version=([xml](Get-Content 'src\Controller\Lantern.csproj' -Raw)).SelectSingleNode('//Version').InnerText
    $file=Join-Path $repo 'src\Controller\StationChange.cs'
    if((Test-Path $file) -and (Get-Content $file -Raw).Contains($print)){"The Workstation is the same as before."}
    else{
        [IO.File]::WriteAllText($file,"namespace Lantern;`n`n// Written by Station-Change.ps1. PCs that have this version or a later one gain nothing from an update.`ninternal static class StationChange`n{`n    internal const string Version=`"$version`";`n    internal const string Print=`"$print`";`n}`n")
        "The Workstation changed in $version."
    }
}finally{Pop-Location}

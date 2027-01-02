# Builds Lantern's setup files from the source alone. Downloads WiX, Sunshine and Moonlight first, into obj.
# Nothing is installed on this PC. The release key is not needed, so Controller carries no update for other PCs.
# Use: powershell -ExecutionPolicy Bypass -File scripts\Build.ps1
param([string]$Out)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
$version=([xml](Get-Content (Join-Path $repo 'src\Controller\Lantern.csproj') -Raw)).SelectSingleNode('//Version').InnerText
if(!$Out){$Out="out\Lantern-$version"}
$full=[IO.Path]::GetFullPath([IO.Path]::Combine($repo,$Out))
if(Test-Path -LiteralPath $full){throw "$full already exists. Choose another folder with -Out."}
$found=if(Get-Command dotnet -ErrorAction SilentlyContinue){@(& dotnet --list-sdks)}else{@()}
if(!($found -match '^10\.0\.[4-9]\d\d ')){throw 'Install the .NET 10 SDK, version 10.0.4xx, from https://dotnet.microsoft.com/download/dotnet/10.0 and open a new PowerShell window.'}
$tools=Join-Path $repo 'obj\wix'
$wix=Join-Path $tools 'wix.exe'
if(!(Test-Path -LiteralPath $wix)){
    'Downloading WiX 5.0.2'
    & dotnet tool install wix --version 5.0.2 --tool-path $tools
    if($LASTEXITCODE){throw 'WiX could not be downloaded'}
}
& (Join-Path $PSScriptRoot 'Get-Streaming.ps1') -Packages (Join-Path $repo 'obj\packages') -Download
& (Join-Path $PSScriptRoot 'Package-Full.ps1') -Unsigned -Wix $wix -Out $full
"Done. The setup files are in $full"

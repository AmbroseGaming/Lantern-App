# Unpacks the pinned Sunshine and Moonlight packages into obj\payload for a full build.
# Nothing is installed, and a copy the user installed is not read or changed.
# -Download gets missing packages from the projects' own releases. Their digests are checked either way.
param([string]$Packages=(Join-Path $PSScriptRoot '..\..\packages'),[switch]$Download)
$ErrorActionPreference='Stop'
$payload=Join-Path (Split-Path $PSScriptRoot) 'obj\payload'
if(Test-Path -LiteralPath $payload){"Already unpacked in $payload";return}
$Packages=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Packages)
$sunshine=Join-Path $Packages 'sunshine\Sunshine-Windows-AMD64-installer.msi'
$moonlight=Join-Path $Packages 'moonlight\MoonlightPortable-x64-6.2.0.zip'
$pins=@{$sunshine='1D7FED8BEECD5889DC7FF14CF9F42D6D38F37C3066C13C6C2A5F4E91847E0CCF';$moonlight='6F91D268B41ED5CA8066D9D7578DC403B8DB190991FF48F00B1700465F8F7EBF'}
if($Download){
    [Net.ServicePointManager]::SecurityProtocol=[Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $ProgressPreference='SilentlyContinue' # The progress bar makes Windows PowerShell many times slower.
    $from=[ordered]@{
        'sunshine\Sunshine-Windows-AMD64-installer.msi'='https://github.com/LizardByte/Sunshine/releases/download/v2026.914.233613/Sunshine-Windows-AMD64-installer.msi'
        'moonlight\MoonlightPortable-x64-6.2.0.zip'='https://github.com/moonlight-stream/moonlight-qt/releases/download/v6.2.0/MoonlightPortable-x64-6.2.0.zip'
    }
    foreach($name in $from.Keys){
        $file=Join-Path $Packages $name
        if(Test-Path -LiteralPath $file){continue}
        "Downloading $(Split-Path $file -Leaf)"
        [void](New-Item -ItemType Directory -Path (Split-Path $file) -Force)
        Invoke-WebRequest $from[$name] -OutFile "$file.part" -UseBasicParsing
        if((Get-FileHash -LiteralPath "$file.part" -Algorithm SHA256).Hash -ne $pins[$file]){throw "The download is not the expected file: $file.part. Run this again."}
        Move-Item -LiteralPath "$file.part" $file
    }
}
foreach($file in $pins.Keys){if(!(Test-Path -LiteralPath $file)){throw "$file is missing. -Download gets it."};if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $pins[$file]){throw "Unexpected package $file"}}
$work=Join-Path (Split-Path $PSScriptRoot) ('obj\unpack-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work,"$work\out\sunshine")
$p=Start-Process msiexec -ArgumentList '/a',"`"$sunshine`"",'/qn',"TARGETDIR=`"$work\msi`"" -PassThru -Wait
if($p.ExitCode){throw "Unpacking Sunshine failed $($p.ExitCode)"}
$from=(Get-ChildItem "$work\msi" -Recurse -Filter sunshine.exe | Select-Object -First 1).DirectoryName
# Lantern's own service starts Sunshine, so its scripts and service are left out.
foreach($item in 'sunshine.exe','zlib1.dll','assets'){Copy-Item (Join-Path $from $item) "$work\out\sunshine" -Recurse}
Expand-Archive -LiteralPath $moonlight -DestinationPath "$work\out\moonlight"
[IO.File]::Delete("$work\out\moonlight\portable.dat")
Move-Item "$work\out" $payload
"Unpacked to $payload"

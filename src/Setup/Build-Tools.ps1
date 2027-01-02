# Builds the uninstaller of one role or its one-file setup. Uses the compiler from the .NET SDK and the
# .NET Framework 4.8 that Windows already has, so nothing is downloaded and the PCs need nothing extra.
param([Parameter(Mandatory)][ValidateSet('Workstation','Controller')][string]$Role,[Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$Out,[string]$Package)
$ErrorActionPreference='Stop'
$sdk=(& dotnet --list-sdks | Where-Object {$_ -like '10.*'} | Select-Object -Last 1) -replace '^(\S+) \[(.*)\]$','$2\$1'
$net="$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$work=(New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('..\..\obj\tools-'+[guid]::NewGuid().ToString('N')))).FullName
try{
    $info=Join-Path $work 'Version.cs'
    [IO.File]::WriteAllText($info,"[assembly: System.Reflection.AssemblyVersion(`"$Version.0`")][assembly: System.Reflection.AssemblyFileVersion(`"$Version.0`")]")
    $name=if($Package){"Lantern-$Role-$Version-Setup.exe"}else{"Lantern-$Role-$Version-Uninstall.exe"}
    $sources=if($Package){@('Common.cs','Install.cs')}else{@('Common.cs','Uninstall.cs','Removal.cs','SavedKeys.cs','KeyWindow.cs','Helper.cs')}
    $lines=@('/nologo','/nostdlib+','/target:winexe','/platform:x64','/optimize+','/langversion:12','/nullable:enable','/deterministic','/debug-','/warnaserror+',
        "/out:`"$(Join-Path $Out $name)`"","/win32icon:`"$PSScriptRoot\..\Shared\PrismAmber.ico`"","/win32manifest:`"$PSScriptRoot\$(if($Package){'admin'}else{'user'}).manifest`"")
    if($Role -eq 'Workstation'){$lines+='/define:WORKSTATION'}
    foreach($r in 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.ServiceProcess','System.Security','System.Web.Extensions','Microsoft.CSharp'){$lines+="/reference:`"$net\$r.dll`""}
    if($Package){
        [IO.File]::WriteAllText("$work\package.sha256",(Get-FileHash -LiteralPath $Package -Algorithm SHA256).Hash)
        $lines+="/resource:`"$((Resolve-Path -LiteralPath $Package).Path)`",package.msi","/resource:`"$work\package.sha256`",package.sha256"
    }
    $lines+=$sources | ForEach-Object {"`"$PSScriptRoot\$_`""}
    $lines+="`"$PSScriptRoot\..\Shared\Style.cs`""
    $lines+="`"$info`""
    [IO.File]::WriteAllLines("$work\build.rsp",$lines)
    & dotnet "$sdk\Roslyn\bincore\csc.dll" /noconfig "@$work\build.rsp"
    if($LASTEXITCODE){throw "$name did not compile"}
    Join-Path $Out $name
}finally{Remove-Item -LiteralPath $work -Recurse -Force}

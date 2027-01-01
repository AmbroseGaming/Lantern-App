# Builds the two full installers. Needs WiX 5, the packages used by Get-Streaming.ps1 and the release key.
# Controller carries the signed Workstation package, so it can update the other PCs.
# Each role also gets a one-file Setup.exe and an uninstaller that works without an installation.
# -Unsigned leaves out the update that Controller carries and never needs the key.
param([Parameter(Mandatory)][string]$Wix,[string]$Out,[switch]$Unsigned,[string]$Key)
$ErrorActionPreference='Stop'
# Not in param: Windows PowerShell leaves $PSScriptRoot empty there when started with -File.
if(!$Key){$Key=Join-Path $PSScriptRoot '..\..\release-key\lantern-release.key'}
$repo=Split-Path $PSScriptRoot
if(!$Out){$Out='obj\full'}
$Out=[IO.Path]::GetFullPath([IO.Path]::Combine($repo,$Out))
Push-Location $repo
try{
    if(Test-Path -LiteralPath $Out){throw "$Out already exists. Choose another folder with -Out."}
    if(!$Unsigned -and !(Test-Path -LiteralPath $Key)){throw "The release key is missing: $Key. Use -Unsigned to build without it."}
    & .\scripts\Get-Streaming.ps1
    & .\scripts\Station-Change.ps1
    $projects=[ordered]@{Controller='src\Controller\Lantern.csproj';Workstation='src\Workstation\Lantern.Workstation.csproj'}
    # Separate files, because a single-file app would unpack itself into a temp folder as the service.
    $builds=foreach($role in $projects.Keys){
        Start-Process dotnet -ArgumentList "publish $($projects[$role]) -c Release -p:PublishSingleFile=false -p:UseSharedCompilation=false -o `"$Out\$role`" -v q --nologo" -NoNewWindow -PassThru
    }
    foreach($build in $builds){[void]$build.Handle}
    foreach($build in $builds){$build.WaitForExit();if($build.ExitCode){throw "Build failed $($build.ExitCode)"}}
    # Install.wxs looks for these beside itself since the move into src, and WiX only warns. A change there would
    # count as a new Workstation, so they go in with the published files.
    foreach($role in $projects.Keys){Copy-Item 'licenses' "$Out\$role\licenses" -Recurse;Copy-Item 'LICENSE.md' "$Out\$role\licenses\Lantern-LICENSE.md"}
    $version=([version](Get-Item "$Out\Controller\Lantern.exe").VersionInfo.FileVersion).ToString(3)
    if((Get-Item "$Out\Workstation\Lantern.Workstation.exe").VersionInfo.FileVersion -ne "$version.0"){throw 'Role versions differ'}
    foreach($role in 'Workstation','Controller'){
        $uninstaller=& .\src\Setup\Build-Tools.ps1 -Role $role -Version $version -Out $Out
        $job=Start-Process $Wix -ArgumentList "build src\Setup\Install.wxs -bindpath . -bindpath src\Shared -arch x64 -d Role=$role -d Version=$version -d PublishFolder=`"$Out\$role`" -d Uninstaller=`"$uninstaller`" -intermediateFolder `"$Out\wix-$role`" -pdbtype none -o `"$Out\Lantern-$role-$version-x64.msi`"" -NoNewWindow -PassThru
        [void]$job.Handle;$job.WaitForExit();if($job.ExitCode){throw "WiX failed $($job.ExitCode)"}
        if($role -eq 'Workstation' -and !$Unsigned){& .\scripts\Sign-Release.ps1 -Package "$Out\Lantern-Workstation-$version-x64.msi" -Out "$Out\Controller\update" -Key $Key
            $check=Start-Process "$Out\Controller\Lantern.exe" '--update-check' -PassThru -Wait;if($check.ExitCode){throw 'Controller does not accept its own update package'}
        }
        [void](& .\src\Setup\Build-Tools.ps1 -Role $role -Version $version -Out $Out -Package "$Out\Lantern-$role-$version-x64.msi")
    }
    $hashes=Get-ChildItem "$Out\*" -Include *.msi,*.exe | ForEach-Object {"$((Get-FileHash $_.FullName).Hash)  $($_.Name)"}
    Set-Content "$Out\SHA256.txt" $hashes -Encoding ascii
    Get-ChildItem "$Out\*" -Include *.msi,*.exe | Select-Object Name,@{n='MB';e={[int]($_.Length/1MB)}}
}finally{Pop-Location}

# Signs a Workstation package and puts it in a folder that Controller can send from.
param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$Out,[string]$Key=(Join-Path $PSScriptRoot '..\..\release-key\lantern-release.key'),
    [string]$PublicKey)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security,System.Core
$file=Get-Item -LiteralPath $Package
if($file.Name -notmatch '^Lantern-Workstation-(\d+\.\d+\.\d+)-x64\.msi$'){throw 'Unexpected package name'}
$version=$Matches[1]
# Read the version from the package itself, so a renamed file cannot be signed as something else.
$installer=New-Object -ComObject WindowsInstaller.Installer
$db=$installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($file.FullName,0))
$view=$db.GetType().InvokeMember('OpenView','InvokeMethod',$null,$db,@("SELECT ``Value`` FROM ``Property`` WHERE ``Property``='ProductVersion'"))
[void]$view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null)
$row=$view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,$null)
$inside=$row.GetType().InvokeMember('StringData','GetProperty',$null,$row,@(1))
[void]$view.GetType().InvokeMember('Close','InvokeMethod',$null,$view,$null)
foreach($o in $row,$view,$db,$installer){[void][Runtime.InteropServices.Marshal]::ReleaseComObject($o)}
if($inside -ne $version){throw "The package contains $inside, not $version"}
$digest=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
$text="Lantern release v1`nWorkstation`nx64`n$version`n$($file.Length)`n$digest"
$private=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Key).Path),[Text.Encoding]::UTF8.GetBytes('Lantern release key'),'CurrentUser')
$cng=[Security.Cryptography.CngKey]::Import($private,[Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
[Array]::Clear($private,0,$private.Length)
$signer=New-Object Security.Cryptography.ECDsaCng $cng
try{
    $signer.HashAlgorithm=[Security.Cryptography.CngAlgorithm]::Sha256
    if(!$PublicKey){$PublicKey=[regex]::Match([IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\Shared\ReleaseKey.cs')),'Public="([0-9A-F]*)"').Groups[1].Value}
    $blob=$cng.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
    if((-join($blob[8..71]|ForEach-Object{$_.ToString('X2')})) -ne $PublicKey){throw 'This key does not match ReleaseKey.cs'}
    $signature=[Convert]::ToBase64String($signer.SignData([Text.Encoding]::UTF8.GetBytes($text)))
}finally{$signer.Dispose()}
[void](New-Item -ItemType Directory -Path $Out -Force)
Copy-Item -LiteralPath $file.FullName -Destination $Out
$release=[ordered]@{Version=$version;Length=$file.Length;Digest=$digest;Signature=$signature}|ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $Out 'release.json'),$release)
"Signed $($file.Name)"

# Publish exactly the reviewed files. Retry safely after an interrupted upload.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Folder,[Parameter(Mandatory)][string]$ConfirmTag,
      [switch]$Publish,[switch]$Refresh)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(Test-Path "$root\build\gh\bin\gh.exe"){$env:PATH="$root\build\gh\bin;$env:PATH"}
if($ConfirmTag -cnotmatch '^v(\d+\.\d+\.\d+)(-beta)?$'){throw 'Use vX.Y.Z or vX.Y.Z-beta'}
$v=$Matches[1]
$beta=[bool]$Matches[2]
$channel=if($beta){'Beta'}else{'Stable'}
$feed=$channel.ToLowerInvariant()+'.xml'
$d=(Resolve-Path -LiteralPath $Folder).Path
$repo='Smithey-Lab/Phos-Releases'
$names=@("Phos-Setup-$v.exe","Phos-Portable-$v.zip","Phos-Update-$v.zip",'PhosPresenter.exe','LICENSE.txt','RELEASE-NOTES.md',$feed)
$assets=$names+@('SHA256SUMS.txt','SHA256SUMS.sig')
if(Compare-Object $assets @(Get-ChildItem $d -Force | ForEach-Object Name) -CaseSensitive){throw 'Unexpected release contents'}
$publicKey=(Get-Content "$root\Update\metadata.pub.xml" -Raw).Trim()
$key=New-Object Security.Cryptography.RSACryptoServiceProvider
$key.PersistKeyInCsp=$false
$key.FromXmlString($publicKey)
if(!$key.VerifyData([IO.File]::ReadAllBytes("$d\SHA256SUMS.txt"),'SHA256',[IO.File]::ReadAllBytes("$d\SHA256SUMS.sig"))){throw 'Wrong signing key'}
$sums=Get-Content "$d\SHA256SUMS.txt"
if($sums.Count -ne $names.Count){throw 'Wrong hash count'}
foreach($name in $names){
    if("$((Get-FileHash "$d\$name").Hash)  $name" -cnotin $sums){throw "Unverified file $name"}
}
function Read-PhosFeed([byte[]]$Data){
    [xml]$envXml=[Text.Encoding]::UTF8.GetString($Data)
    $body=[Convert]::FromBase64String($envXml.signed.body)
    if(!$key.VerifyData($body,'SHA256',[Convert]::FromBase64String($envXml.signed.signature))){throw 'Feed signature mismatch'}
    [xml]$xml=[Text.Encoding]::UTF8.GetString($body)
    if($xml.PhosUpdate.channel -cne $channel){throw 'Wrong channel'}
    return $xml
}
$bytes=[IO.File]::ReadAllBytes("$d\$feed")
$release=Read-PhosFeed $bytes
if($release.PhosUpdate.version -cne $v -or $release.PhosUpdate.sha256 -ne (Get-FileHash "$d\Phos-Update-$v.zip").Hash){throw 'Wrong version or package'}
if(!$Refresh){
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\test-package.ps1" -Folder $d
    if($LASTEXITCODE){throw 'Package verification failed'}
}
if(!$Publish){Write-Host "Validated $ConfirmTag. No publication requested.";return}
if((gh api user --jq .login) -cne 'Smithey-Lab'){throw 'Sign in as Smithey-Lab'}
$dir=gh api "repos/$repo/contents/channels" | ConvertFrom-Json
if($LASTEXITCODE){throw 'Cannot read channels'}
$entry=$dir | Where-Object name -eq $feed
$endpoint="repos/$repo/contents/channels/$feed"
if($entry){
    $old=gh api $endpoint | ConvertFrom-Json
    if($LASTEXITCODE -or $entry.sha -ne $old.sha){throw 'Channel changed. Review and retry.'}
    $prev=Read-PhosFeed ([Convert]::FromBase64String($old.content))
    if([version]$prev.PhosUpdate.version -gt [version]$v){throw 'Refusing channel downgrade'}
    if($prev.PhosUpdate.version -eq $v -and $prev.PhosUpdate.sha256 -ne $release.PhosUpdate.sha256){throw 'Never replace an existing build'}
}
$prior=gh release list -R $repo --limit 1000 --json tagName,isDraft,isPrerelease | ConvertFrom-Json
if($LASTEXITCODE){throw 'Cannot inspect published versions'}
$existing=$prior | Where-Object tagName -ceq $ConfirmTag
if($Refresh){
    if(!$existing -or $existing.isDraft -or !$entry -or $prev.PhosUpdate.version -ne $v){throw 'Refresh only the current published build'}
    $cert=Get-Item 'Cert:\CurrentUser\My\1AAC49E596A28E76B52E48DAAEF7679CD8AE6484'
    $signer=[Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
    try {
        $release.PhosUpdate.SetAttribute('issued',[datetime]::UtcNow.ToString('o'))
        $body=[Text.Encoding]::UTF8.GetBytes($release.OuterXml)
        $signature=$signer.SignData($body,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $bytes=[Text.Encoding]::UTF8.GetBytes("<signed><body>$([Convert]::ToBase64String($body))</body><signature>$([Convert]::ToBase64String($signature))</signature></signed>")
        $null=Read-PhosFeed $bytes
    } finally {$signer.Dispose()}
}
if(!$existing){
    foreach($published in $prior){
        if($published.tagName -match '^v(\d+\.\d+\.\d+)(-beta)?$' -and [version]$Matches[1] -ge [version]$v){throw 'Choose a new higher build number'}
    }
    $files=@($assets | ForEach-Object {"$d\$_"})
    $opts=@()
    if($beta){$opts+='--prerelease'}
    gh release create $ConfirmTag -R $repo --draft @opts --title "Phos $v ($channel)" --notes-file "$d\RELEASE-NOTES.md" @files
    if($LASTEXITCODE){throw 'Draft creation failed'}
}
$remote=gh release view $ConfirmTag -R $repo --json assets,isDraft,isPrerelease | ConvertFrom-Json
if($LASTEXITCODE -or $remote.isPrerelease -ne $beta -or (Compare-Object $assets $remote.assets.name -CaseSensitive)){throw 'Remote asset list or channel mismatch'}
foreach($asset in $remote.assets){
    if($asset.digest -ne "sha256:$((Get-FileHash "$d\$($asset.name)").Hash)"){throw "Remote digest mismatch for $($asset.name)"}
}
if($remote.isDraft){
    $flag=if($beta){'--prerelease'}else{'--latest'}
    gh release edit $ConfirmTag -R $repo --draft=false $flag
    if($LASTEXITCODE){throw 'Could not publish the verified draft'}
}
if($entry -and !$Refresh -and $prev.PhosUpdate.version -eq $v){Write-Host 'Already promoted';return}
$request=@{message="Promote $ConfirmTag";content=[Convert]::ToBase64String($bytes)}
if($entry){$request.sha=$entry.sha}
$request | ConvertTo-Json -Compress | gh api -X PUT $endpoint --input - --silent
if($LASTEXITCODE){throw 'Published release. Retry with the same folder to update the channel.'}
$live=gh api $endpoint | ConvertFrom-Json
if($LASTEXITCODE -or ($live.content -replace '\s','') -cne $request.content){throw 'Channel readback failed'}
Write-Host "Verified $channel at $ConfirmTag"

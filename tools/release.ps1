# Run with Windows PowerShell 5.1 from the private checkout. Never use the pilot packager for distribution.
[CmdletBinding()]
param([ValidateSet('Development','Stable','Beta')]$Channel='Development',
      [string]$MetadataThumbprint,[string]$PublisherThumbprint,[string]$TimestampUrl,
      [string]$ApprovedTerms,[string]$Notes,[switch]$Publish,[string]$ConfirmTag,
      [switch]$SkipLocalTests,[Security.Cryptography.RSA]$RehearsalKey)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
Add-Type -AssemblyName System.IO.Compression.FileSystem,System.Xml.Linq
$dev=$Channel -eq 'Development'
if($RehearsalKey -and (!$dev -or $Publish)){throw 'Shared rehearsal keys are for local development only.'}
$version=[regex]::Match((Get-Content src/Version.cs -Raw),'AssemblyInformationalVersion\("([0-9.]+)"').Groups[1].Value
if(([version]$version).ToString(3) -ne $version){throw 'Invalid version'}
$tag="v$version"
if($Channel -ne 'Stable'){$tag+='-'+$Channel.ToLowerInvariant()}
if($Publish -and ($dev -or $ConfirmTag -cne $tag)){throw "Publication requires an explicit public channel and -ConfirmTag $tag"}
if(!$dev -and ($SkipLocalTests -or !$MetadataThumbprint -or !$PublisherThumbprint -or !$ApprovedTerms -or !$Notes -or $TimestampUrl -notlike 'https://*')){throw 'Production requires tests, approved terms, release notes, two signing identities and HTTPS timestamping.'}
if(!$dev){
    if($MetadataThumbprint -eq $PublisherThumbprint){throw 'Use distinct signing credentials.'}
    $publisher=Get-Item "Cert:\CurrentUser\My\$PublisherThumbprint"
    $meta=Get-Item "Cert:\CurrentUser\My\$MetadataThumbprint"
    $rsa=[Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($meta)
    if(!$rsa -or $rsa.KeySize -lt 3072){throw 'Metadata key unavailable or too small.'}
    $ApprovedTerms=(Resolve-Path $ApprovedTerms).Path
    $Notes=(Resolve-Path $Notes).Path
    if(!(Get-Content $ApprovedTerms -Raw).Trim()){throw 'Missing terms'}
} else {
    if($RehearsalKey){$rsa=$RehearsalKey}
    else {
        $rsa=New-Object Security.Cryptography.RSACryptoServiceProvider 2048
        $rsa.PersistKeyInCsp=$false
    }
}
function Sign-PhosBinary($File){
    if(!$dev){
        & signtool.exe sign /sha1 $PublisherThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $File
        if($LASTEXITCODE -or (Get-AuthenticodeSignature $File).Status -ne 'Valid'){throw "Signing failed for $File"}
    }
}
function Invoke-PhosBuild([string]$Script,[string[]]$Options){
    & powershell -NoProfile -ExecutionPolicy Bypass -File $Script @Options
    if($LASTEXITCODE){throw "$Script failed"}
}
if(!$SkipLocalTests){
    Invoke-PhosBuild tools/run-qa.ps1 @('-Suite','Local')
    Invoke-PhosBuild tools/test-update.ps1 @()
}
$work="$root\build\release-$([guid]::NewGuid().ToString('N'))"
$out="$root\dist\$tag-$((Get-Date).ToString('yyyyMMdd-HHmmss'))"
$portable="$work\portable"
$bin="$portable\versions\$version"
New-Item -ItemType Directory -Path $work,$out,$bin -Force | Out-Null
$key="$work\public.xml"
[IO.File]::WriteAllText($key,$rsa.ToXmlString($false))
$fw="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$opts=@('/target:winexe','/optimize+','/codepage:65001','/nologo','/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll','/r:System.Xml.Linq.dll','/r:Microsoft.CSharp.dll','/win32icon:src\app.ico','/win32manifest:src\app.manifest',"/resource:$key,update.pub")
if($dev){$opts+='/define:QA'}
Invoke-PhosBuild build.ps1 @('-Out',"$work\app",'-PublicKey',$key)
Invoke-PhosBuild Presenter/build.ps1 @('-Test')
Copy-Item "$work\app\Phos.exe" "$bin\Phos.App.exe"
Copy-Item Presenter/build/PhosPresenter.exe $bin
& "$fw\csc.exe" @opts "/out:$portable\Phos.exe" src\Update.cs src\Version.cs Update\Launcher.cs
if($LASTEXITCODE){throw 'Launcher compilation failed'}
foreach($file in "$bin\Phos.App.exe","$bin\PhosPresenter.exe","$portable\Phos.exe"){
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($file).FileVersion -ne "$version.0"){throw 'Version mismatch'}
    Sign-PhosBinary $file
}
Copy-Item "$portable\Phos.exe" "$portable\PhosRecovery.exe"
[IO.File]::WriteAllText("$portable\active.txt",$version)
Copy-Item "$bin\PhosPresenter.exe" $out
if($dev){
    New-Item -ItemType Directory "$portable\Data" | Out-Null
    [IO.File]::WriteAllText("$portable\Data\updates.xml",'<updates channel="Development" auto="false" download="false" last="Never" later="2000-01-01T00:00:00Z" latest=""/>')
} else {
    Copy-Item $ApprovedTerms "$portable\TERMS.txt"
    Copy-Item $ApprovedTerms "$out\TERMS.txt"
}
$zip="$out\Phos-Update-$version.zip"
$pack="$out\Phos-Portable-$version.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($bin,$zip)
[IO.Compression.ZipFile]::CreateFromDirectory($portable,$pack)
$setup="$out\Phos-Setup-$version.exe"
& "$fw\csc.exe" @opts "/resource:$pack,portable.zip" "/out:$setup" src\Update.cs src\Version.cs Update\Setup.cs
if($LASTEXITCODE){throw 'Setup compilation failed'}
Sign-PhosBinary $setup
$summary=if($Notes){Get-Content -LiteralPath $Notes -Raw -Encoding UTF8}else{'Private update rehearsal. Do not distribute.'}
if(!$summary.Trim() -or $summary.Length -gt 8000){throw 'Check release notes length'}
[IO.File]::WriteAllText("$out\RELEASE-NOTES.md",$summary)
$x=[xml]'<PhosUpdate schema="1"><notes/></PhosUpdate>'
$x.DocumentElement.SetAttribute('channel',$Channel)
$x.DocumentElement.SetAttribute('version',$version)
$x.DocumentElement.SetAttribute('issued',[DateTime]::UtcNow.ToString('o'))
$x.DocumentElement.SetAttribute('bytes',[string](Get-Item $zip).Length)
$x.DocumentElement.SetAttribute('sha256',(Get-FileHash $zip).Hash)
$x.DocumentElement.SelectSingleNode('notes').InnerText=$summary
$body=[Text.Encoding]::UTF8.GetBytes($x.OuterXml)
$sig=$rsa.SignData($body,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
$feed=$Channel.ToLowerInvariant()+'.xml'
[IO.File]::WriteAllText("$out\$feed","<signed><body>$([Convert]::ToBase64String($body))</body><signature>$([Convert]::ToBase64String($sig))</signature></signed>")
$files=@(Get-ChildItem $out -File)
$files | ForEach-Object { "$((Get-FileHash $_.FullName).Hash)  $($_.Name)" } | Set-Content "$out\SHA256SUMS.txt" -Encoding Ascii
$sums=[IO.File]::ReadAllBytes("$out\SHA256SUMS.txt")
[IO.File]::WriteAllBytes("$out\SHA256SUMS.sig",$rsa.SignData($sums,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1))
if(!$RehearsalKey){$rsa.Dispose()}
Invoke-PhosBuild tools/test-package.ps1 @('-Folder',$out)
Write-Host "Packages in $out"
if($Publish){
    $repo='Smithey-Lab/Phos-Releases'
    $extra=if($Channel -eq 'Beta'){'--prerelease'}else{'--latest'}
    $assets=$files.FullName+@("$out\SHA256SUMS.txt","$out\SHA256SUMS.sig")
    & gh release create $tag --repo $repo --draft $extra --title "Phos $version ($Channel)" --notes-file "$out\RELEASE-NOTES.md" @assets
    if($LASTEXITCODE){throw 'Release draft failed'}
    & gh release edit $tag --repo $repo --draft=false $extra
    if($LASTEXITCODE){throw 'Promotion failed'}
    $endpoint="repos/$repo/contents/channels/$feed"
    $sha=(& gh api "repos/$repo/contents/channels" | ConvertFrom-Json) | Where-Object name -eq $feed | Select-Object -ExpandProperty sha -First 1
    if($LASTEXITCODE){throw 'Cannot read channels folder.'}
    $params=@()
    if($sha){$params+=@('-f',"sha=$sha")}
    & gh api -X PUT $endpoint -f "message=Promote $tag" -f "content=$([Convert]::ToBase64String([IO.File]::ReadAllBytes("$out\$feed")))" @params --silent
    if($LASTEXITCODE){throw 'Release exists but update channel was not promoted.'}
}

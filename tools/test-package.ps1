param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$d=(Resolve-Path $Folder).Path
$test="$PSScriptRoot\..\build\inspect-$([guid]::NewGuid().ToString('N'))"
$zip=(Get-ChildItem "$d\Phos-Portable-*.zip").FullName
$installer=(Get-ChildItem "$d\Phos-Setup-*.exe").FullName
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$test)
$v=(Get-Content "$test\active.txt" -Raw).Trim()
$program="$test\versions\$v"
$launcher=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$test\Phos.exe"))
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$program\Phos.App.exe"))
$setup=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($installer))
$sha=[Security.Cryptography.SHA256]::Create()
$embedded=$setup.GetManifestResourceStream('portable.zip')
if([BitConverter]::ToString($sha.ComputeHash($embedded)).Replace('-','') -ne (Get-FileHash $zip).Hash){throw 'Setup payload mismatch'}
$embedded.Dispose()
if((Get-FileHash "$test\Phos.exe").Hash -ne (Get-FileHash "$test\PhosRecovery.exe").Hash){throw 'Recovery mismatch'}
if((Get-FileHash "$program\PhosPresenter.exe").Hash -ne (Get-FileHash "$d\PhosPresenter.exe").Hash){throw 'Presenter mismatch'}
$feed=Get-ChildItem "$d\*.xml"
$channelName=$feed.BaseName
$channel=$channelName.Substring(0,1).ToUpperInvariant()+$channelName.Substring(1)
[xml]$envelope=Get-Content $feed.FullName -Raw
$payload=[Convert]::FromBase64String($envelope.signed.body)
foreach($assembly in $launcher,$app,$setup){
    $reader=[IO.StreamReader]::new($assembly.GetManifestResourceStream('update.pub'))
    $key=$reader.ReadToEnd()
    $reader.Dispose()
    if($key.Contains('<D>')){throw 'Invalid public key'}
    $rsa=New-Object Security.Cryptography.RSACryptoServiceProvider
    $rsa.PersistKeyInCsp=$false
    $rsa.FromXmlString($key)
    if(!$rsa.VerifyData($payload,'SHA256',[Convert]::FromBase64String($envelope.signed.signature))){throw 'Wrong embedded key'}
    if(!$rsa.VerifyData([IO.File]::ReadAllBytes("$d\SHA256SUMS.txt"),'SHA256',[IO.File]::ReadAllBytes("$d\SHA256SUMS.sig"))){throw 'Checksum signature mismatch'}
    $rsa.Dispose()
}
foreach($line in Get-Content "$d\SHA256SUMS.txt"){
    $hash,$name=$line -split '  ',2
    if((Get-FileHash -LiteralPath "$d\$name").Hash -ne $hash){throw "Hash mismatch $name"}
}
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$type=$launcher.GetType('Phos.Update')
$release=$type.GetMethod('Read',$flags).Invoke($null,@($feed.FullName,$channel,$v))
$null=New-Item -ItemType Directory "$test\extracted"
$type.GetMethod('Verify',[Reflection.BindingFlags]'NonPublic,Instance').Invoke($release,@("$d\Phos-Update-$v.zip","$test\extracted"))
foreach($name in 'Phos.App.exe','PhosPresenter.exe'){
    if((Get-FileHash "$program\$name").Hash -ne (Get-FileHash "$test\extracted\$name").Hash){throw 'Inconsistent package binaries'}
}
Write-Host "PASS $channel $v installer, portable, update, recovery, Presenter, signatures and checksums"

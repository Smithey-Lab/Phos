$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.IO.Compression.FileSystem
if(Get-Process Phos,Phos.App,PhosPresenter,Phos-test -ErrorAction SilentlyContinue){throw 'Run recovery tests with Phos and Presenter closed.'}
$d="$pwd\build\updates-$([guid]::NewGuid().ToString('N'))"
$cache="$d\Cache"
$old="$d\versions\1.9.0"
New-Item -ItemType Directory "$d\Data",$cache,$old,"$d\fixture" -Force | Out-Null
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$rsa=New-Object Security.Cryptography.RSACryptoServiceProvider 2048
$rsa.PersistKeyInCsp=$false
[IO.File]::WriteAllText("$d\key.xml",$rsa.ToXmlString($false))
$refs=@('/nologo','/r:System.IO.Compression.dll','/r:System.Xml.Linq.dll','/r:System.Windows.Forms.dll',"/resource:$d\key.xml,update.pub")
& $csc @refs /target:winexe "/out:$d\Phos.exe" src\Update.cs Update\Launcher.cs
if($LASTEXITCODE){throw 'launcher'}
& $csc @refs "/out:$d\checks.exe" src\Update.cs Update\Checks.cs
if($LASTEXITCODE){throw 'checks'}
& $csc /nologo /target:winexe "/out:$old\Phos.App.exe" Update\Fixture.cs
if($LASTEXITCODE){throw 'fixture'}
Copy-Item "$old\Phos.App.exe" "$d\fixture\Phos.App.exe"
Copy-Item "$old\Phos.App.exe" "$d\fixture\PhosPresenter.exe"
$zip="$cache\Phos-Update-1.10.0.zip"
$feed="$cache\Stable.xml"
[IO.Compression.ZipFile]::CreateFromDirectory("$d\fixture",$zip)
function Write-TestFeed($Days=0){
    $xml='<PhosUpdate schema="1" channel="Stable" version="1.10.0" issued="{0}" bytes="{1}" sha256="{2}"><notes>Test</notes></PhosUpdate>' -f [DateTime]::UtcNow.AddDays($Days).ToString('o'),(Get-Item $zip).Length,(Get-FileHash $zip).Hash
    $body=[Text.Encoding]::UTF8.GetBytes($xml)
    $signature=$rsa.SignData($body,'SHA256')
    [IO.File]::WriteAllText($feed,"<signed><body>$([Convert]::ToBase64String($body))</body><signature>$([Convert]::ToBase64String($signature))</signature></signed>")
}
function Confirm-Test($Result,$Name){ if(!$Result){throw $Name}; Write-Host "PASS $Name" }
function Test-Feed($Name,$Code=1,$Channel='Stable',$Version='1.9.0'){
    $target=New-Item -ItemType Directory "$d\$([guid]::NewGuid())"
    & "$d\checks.exe" $feed $Channel $Version $zip $target.FullName
    Confirm-Test ($LASTEXITCODE -eq $Code) $Name
}
& "$d\checks.exe" url
Confirm-Test ($LASTEXITCODE -eq 1) 'reject HTTP'
Write-TestFeed
Test-Feed 'valid package' 0
Test-Feed 'reject wrong channel' 1 Beta
Test-Feed 'reject downgrade' 1 Stable 1.11.0
Write-TestFeed -100
Test-Feed 'reject expired feed'
Write-TestFeed 1
Test-Feed 'reject future feed'
Write-TestFeed
[IO.File]::WriteAllText($feed,([IO.File]::ReadAllText($feed)).Replace('<signature>','<signature>AAAA'))
Test-Feed 'reject changed signature'
Write-TestFeed
Copy-Item $zip "$d\saved.zip"
[IO.File]::AppendAllText($zip,'x')
Test-Feed 'reject wrong size'
$bytes=[IO.File]::ReadAllBytes("$d\saved.zip")
$bytes[4]=255
[IO.File]::WriteAllBytes($zip,$bytes)
Test-Feed 'reject damaged data'
[IO.File]::WriteAllText("$d\fixture\extra.txt",'x')
[IO.Compression.ZipFile]::CreateFromDirectory("$d\fixture","$d\bad.zip")
Copy-Item "$d\bad.zip" $zip -Force
Write-TestFeed
Test-Feed 'reject unexpected signed entry'
Copy-Item "$d\saved.zip" $zip -Force
Write-TestFeed
$rsa.Dispose()
[IO.File]::WriteAllText("$d\active.txt",'1.9.0')
[IO.File]::WriteAllText("$d\Data\Phos.settings.txt",'original')
[IO.File]::WriteAllText("$d\Data\Phos.song-use.txt",'history')
function Invoke-Trial($Target,$Expected){
    $p=Start-Process "$d\Phos.exe" -ArgumentList "--change 2147483647 $Target" -WindowStyle Hidden -PassThru
    if(!$p.WaitForExit(15000)){throw 'launcher timeout'}
    Start-Sleep -Milliseconds 800
    Confirm-Test ($p.ExitCode -eq 0 -and (Get-Content "$d\active.txt" -First 1) -eq $Expected -and !(Test-Path "$d\pending.txt")) "activation $Target -> $Expected"
    Confirm-Test ((Get-Content "$d\Data\Phos.settings.txt") -eq 'original' -and (Get-Content "$d\Data\Phos.song-use.txt") -eq 'history') 'preserve data'
}
New-Item -ItemType File "$d\fail" | Out-Null
Invoke-Trial Stable 1.9.0
Confirm-Test (Test-Path "$d\returned") 'failed launch returns to original'
Remove-Item -LiteralPath "$d\fail"
Invoke-Trial Stable 1.10.0
Invoke-Trial restore 1.9.0
Confirm-Test ((Get-ChildItem "$d\Backups" -Directory).Count -eq 3) 'backup each trial'
Confirm-Test ((Get-ChildItem "$d\versions" -Directory).Count -eq 2) 'retry reuses only an identical package'
$id=(Get-ChildItem "$d\Backups" -Directory | Select-Object -First 1).Name
[IO.File]::WriteAllText("$d\pending.txt","1.10.0`n$id")
[IO.File]::WriteAllText("$d\Data\Phos.settings.txt",'interrupted')
$p=Start-Process "$d\Phos.exe" -PassThru -WindowStyle Hidden
Confirm-Test ($p.WaitForExit(15000) -and !$p.ExitCode -and !(Test-Path "$d\pending.txt") -and (Get-Content "$d\Data\Phos.settings.txt") -eq 'original') 'recover an interrupted activation on next launch'
# GitHub's PowerShell wrapper propagates the last native exit code. The final
# negative fixture intentionally returned 1 and was asserted above.
$global:LASTEXITCODE=0

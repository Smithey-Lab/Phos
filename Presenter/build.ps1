param([switch]$Test)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (!(Test-Path "$fw\csc.exe")) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
$refs = @("/r:$fw\WPF\PresentationFramework.dll", "/r:$fw\WPF\PresentationCore.dll",
          "/r:$fw\WPF\WindowsBase.dll", "/r:$fw\System.Xaml.dll", "/r:System.Core.dll", "/r:System.Management.dll")
$refs += & "$PSScriptRoot/Capture/References.ps1"
$out = "$PSScriptRoot\build"
New-Item -ItemType Directory -Force $out | Out-Null
$files = @(Get-ChildItem "$PSScriptRoot\*.cs" | ForEach-Object { $_.FullName })
$files += "$PSScriptRoot\..\src\Version.cs"
$files += "$PSScriptRoot\Capture\Capture.cs"
$files += "$PSScriptRoot\Capture\Audio.cs"
$options = @('/nologo','/codepage:65001','/optimize+',"/win32manifest:$PSScriptRoot\app.manifest",
             "/win32icon:$PSScriptRoot\..\src\app.ico","/resource:$PSScriptRoot\Main.xaml,Main.xaml")
if(Test-Path "$PSScriptRoot\..\LICENSE.txt"){$options+="/resource:$PSScriptRoot\..\LICENSE.txt,LICENSE.txt"}
& "$fw\csc.exe" @options /target:winexe "/out:$out\PhosPresenter.exe" @refs @files
if ($LASTEXITCODE) { throw 'Presenter build failed' }
if ($Test) {
    & "$fw\csc.exe" @options /target:exe /main:Phos.Presenter.Tests "/out:$out\Checks.exe" @refs @files "$PSScriptRoot\Tests\Checks.cs"
    if ($LASTEXITCODE) { throw 'Checks build failed' }
    & "$out\Checks.exe"
    if ($LASTEXITCODE) { throw 'Checks failed' }
}

# Builds Phos.exe with the C# compiler that ships with Windows (.NET Framework 4.8).
# Run:  powershell -ExecutionPolicy Bypass -File build.ps1  [-Out <folder>]
param([string]$Out = '',[string]$PublicKey = '')
$ErrorActionPreference = 'Stop'
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path "$fw\csc.exe")) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }  # 32-bit Windows
if (-not (Test-Path "$fw\csc.exe")) { throw "The C# compiler was not found in $fw. Is .NET Framework 4.8 installed?" }
$csc = Join-Path $fw 'csc.exe'
$wpf = Join-Path $fw 'WPF'
$out = if ($Out) { $Out } else { Join-Path $PSScriptRoot 'build' }
New-Item -ItemType Directory -Force $out | Out-Null

$refs = @(
  "/r:$wpf\PresentationFramework.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\WindowsBase.dll",
  "/r:$fw\System.Xaml.dll", '/r:System.Management.dll', '/r:System.Xml.dll', '/r:System.Xml.Linq.dll', '/r:System.Core.dll',
  '/r:System.IO.Compression.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
)
$src = @(Get-ChildItem "$PSScriptRoot\src\*.cs" | Sort-Object Name | ForEach-Object { $_.FullName })  # App.cs, Help.cs, Pptx.cs

$manifest = @("/win32manifest:$PSScriptRoot\src\app.manifest", "/win32icon:$PSScriptRoot\src\app.ico")
# Source files contain characters like – — …: always read them as UTF-8.
$opts = @('/nologo', '/codepage:65001')

if ($PublicKey) { $opts += "/resource:$PublicKey,update.pub" }
if (Test-Path "$PSScriptRoot\LICENSE.txt") { $opts += "/resource:$PSScriptRoot\LICENSE.txt,LICENSE.txt" }
$appSources=@($src | Where-Object { [IO.Path]::GetFileName($_) -ne 'LyricsTest.cs' })
& $csc $opts /define:PHOS_DESKTOP /optimize+ /target:winexe $manifest "/out:$out\Phos.exe" $refs $appSources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# Same program as a console build, used for the --render / --shot / --notes-test helpers.
& $csc $opts /target:exe $manifest "/out:$out\Phos-test.exe" $refs $src
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Host "Built $out\Phos.exe"

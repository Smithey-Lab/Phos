$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $PSScriptRoot
$refs = & "$dir\References.ps1"
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Path "$dir\bin" -Force | Out-Null
& $csc /nologo /target:exe "/win32manifest:$dir\..\app.manifest" /r:System.Windows.Forms.dll "/out:$dir\bin\Check.exe" $refs "$dir\Capture.cs" "$PSScriptRoot\Check.cs"
if ($LASTEXITCODE) { exit 1 }
& "$dir\bin\Check.exe"
exit $LASTEXITCODE

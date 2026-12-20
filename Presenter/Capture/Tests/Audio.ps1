$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $PSScriptRoot
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Path "$dir\bin\SilentFixture" -Force | Out-Null
& $csc /nologo /target:exe "/out:$dir\bin\AudioCheck.exe" "$dir\Audio.cs" "$PSScriptRoot\AudioCheck.cs"
if ($LASTEXITCODE) { exit 1 }
Copy-Item -LiteralPath "$dir\bin\AudioCheck.exe" -Destination "$dir\bin\SilentFixture\POWERPNT.exe"
try {
    & "$dir\bin\AudioCheck.exe" "$dir\bin\SilentFixture\POWERPNT.exe"
} finally {
    Remove-Item -LiteralPath "$dir\bin\SilentFixture\POWERPNT.exe"
}
exit $LASTEXITCODE

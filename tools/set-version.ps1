param([Parameter(Mandatory)][version]$Version)
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if($Version.Build -lt 0 -or $Version.Revision -ge 0 -or [math]::Max([math]::Max($Version.Major,$Version.Minor),$Version.Build) -gt 65534){throw 'Use major.minor.patch'}
$source=Get-Content src/Version.cs -Raw
$current=[regex]::Match($source,'AssemblyInformationalVersion\("([0-9.]+)"').Groups[1].Value
if($Version -le [version]$current){throw 'Use a higher build version across all channels.'}
foreach($path in 'src/app.manifest','Presenter/app.manifest','src/Version.cs'){
    $full=(Resolve-Path $path).Path
    $text=[IO.File]::ReadAllText($full)
    if(!$text.Contains("$current.0")){throw "Version mismatch in $path"}
}
foreach($path in 'src/app.manifest','Presenter/app.manifest','src/Version.cs'){
    $full=(Resolve-Path $path).Path
    [IO.File]::WriteAllText($full,[IO.File]::ReadAllText($full).Replace($current,$Version.ToString()))
}

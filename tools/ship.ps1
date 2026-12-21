# Run from the release workstation in Windows PowerShell 5.1.
[CmdletBinding()]
param([Parameter(Mandatory)][version]$Version,[Parameter(Mandatory)][string]$Notes,
      [ValidateSet('Stable','Beta')][string]$Channel='Stable',[switch]$Publish,[string]$ConfirmTag)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
if($Version.Build -lt 0 -or $Version.Revision -ne -1){throw 'Choose major.minor.patch'}
$tag="v$Version"
if($Channel -eq 'Beta'){$tag+='-beta'}
if($Publish -and $ConfirmTag -cne $tag){throw "Approve this exact release with -ConfirmTag $tag"}
$cert=Get-Item 'Cert:\CurrentUser\My\1AAC49E596A28E76B52E48DAAEF7679CD8AE6484'
if(!$cert.HasPrivateKey){throw 'Use the signing workstation'}
$notesPath=(Resolve-Path -LiteralPath $Notes).Path
$current=[version][regex]::Match((Get-Content src/Version.cs -Raw),'AssemblyInformationalVersion\("([0-9.]+)"').Groups[1].Value
if($Version -ne $current){& "$PSScriptRoot\set-version.ps1" -Version $Version}
# Freeze inputs before starting long tests. Keep local slides outside every release archive.
$snapshot=Join-Path $root ("build\ship-"+[guid]::NewGuid().ToString('N'))
function Get-ShipInputs {
    $files=@('build.ps1','LICENSE.txt','docs\TESTING.md')
    foreach($dir in 'src','Update','tools','Presenter','Presenter\Capture','Presenter\Tests','Presenter\Capture\Tests'){
        $files+=@(Get-ChildItem "$root\$dir" -File | Where-Object Extension -in '.cs','.ps1','.ico','.manifest','.xaml','.xml' | ForEach-Object {"$dir\$($_.Name)"})
    }
    foreach($file in ($files | Sort-Object)){[pscustomobject]@{File=$file; Hash=(Get-FileHash -LiteralPath "$root\$file").Hash}}
}
$inputs=@(Get-ShipInputs)
foreach($inputFile in $inputs){
    $path=Join-Path $snapshot $inputFile.File
    New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
    Copy-Item -LiteralPath "$root\$($inputFile.File)" -Destination $path
    if((Get-FileHash -LiteralPath $path).Hash -ne $inputFile.Hash){throw 'Source changed during snapshot. Retry.'}
}
if(Compare-Object $inputs @(Get-ShipInputs) -Property File,Hash){throw 'Source changed during snapshot. Retry.'}
Copy-Item -LiteralPath $notesPath -Destination "$snapshot\notes.md"
Get-ChildItem -LiteralPath "$root\Sample Songs" -Recurse -File | Where-Object Extension -in '.pptx','.ppsx','.pptm' | ForEach-Object {
    $target=Join-Path $snapshot $_.FullName.Substring($root.Length+1)
    New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath $_.FullName -Destination $target
}
Push-Location $snapshot
try {
    & "$snapshot\tools\release.ps1" -Channel $Channel -MetadataOnly -MetadataThumbprint $cert.Thumbprint -ApprovedTerms "$snapshot\LICENSE.txt" -Notes "$snapshot\notes.md"
    $package=Get-ChildItem "$snapshot\dist" -Directory | Select-Object -First 1
    $output=Join-Path "$root\dist" $package.Name
    if(Test-Path $output){throw 'A release folder already exists at that location.'}
    New-Item -ItemType Directory -Force "$root\dist" | Out-Null
    Copy-Item -LiteralPath $package.FullName -Destination $output -Recurse
} finally {Pop-Location}
Write-Host "Verified package folder $output"
if($Publish){& "$PSScriptRoot\promote.ps1" -Folder $output -ConfirmTag $tag -Publish}

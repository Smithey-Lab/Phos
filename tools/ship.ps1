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
& "$PSScriptRoot\release.ps1" -Channel $Channel -MetadataOnly -MetadataThumbprint $cert.Thumbprint -ApprovedTerms "$root\LICENSE.txt" -Notes $notesPath -Publish:$Publish -ConfirmTag $ConfirmTag

# Run locally from Windows PowerShell. Keep the archive and its password separately.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath $Destination).Path
$project=(Split-Path -Parent $PSScriptRoot).TrimEnd('\')+'\'
if(($dir.TrimEnd('\')+'\').StartsWith($project,[StringComparison]::OrdinalIgnoreCase)){throw 'Choose a secure offline folder outside the repository.'}
$cert=Get-Item 'Cert:\CurrentUser\My\1AAC49E596A28E76B52E48DAAEF7679CD8AE6484'
$file=Join-Path $dir 'Phos-update-signing-2026.pfx'
if(Test-Path -LiteralPath $file){throw 'Archive already exists. Choose another directory.'}
$password=Read-Host 'New backup password (store separately in your password manager)' -AsSecureString
try {
    if($password.Length -lt 16){throw 'Use a strong unique password of at least 16 characters'}
    Export-PfxCertificate -Cert $cert -FilePath $file -Password $password -CryptoAlgorithmOption AES256_SHA256 -NoClobber | Out-Null
    $test=Get-PfxData -Password $password -FilePath $file
    if($cert.Thumbprint -notin $test.EndEntityCertificates.Thumbprint){throw 'Backup verification failed'}
    Write-Host "Verified encrypted backup at $file"
} finally {$password.Dispose()}

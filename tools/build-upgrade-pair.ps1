# Rebuild the private 1.10.0 snapshot with the same disposable trust root as the candidate.
# Neither the pilot directory nor any persistent signing key is touched.
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
Set-Location $project
$repo=if(Test-Path build/github/Phos/.git){"$project\build\github\Phos"}else{$project}
$base='4f67ab58027a1d708b2d771ec818cfed8afe44da'
$pair="$project\build\pair-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $pair | Out-Null
git -C $repo archive --format=zip "--output=$pair\baseline.zip" $base
if($LASTEXITCODE){throw 'Fetch the private source history before running this test.'}
Expand-Archive "$pair\baseline.zip" "$pair\baseline"
Copy-Item tools/release.ps1 "$pair\baseline\tools\release.ps1" -Force
$shared=New-Object Security.Cryptography.RSACryptoServiceProvider 2048
$shared.PersistKeyInCsp=$false
try {
    foreach($tree in "$pair\baseline",$project){
        Push-Location $tree
        try {
            & "$tree\tools\release.ps1" -RehearsalKey $shared -SkipLocalTests -Channel Development
            $package=Get-ChildItem "$tree\dist" -Directory -Filter 'v*-development-*' | Sort-Object CreationTime -Descending | Select-Object -First 1 -ExpandProperty FullName
            if($tree -eq $project){
                $candidate=[regex]::Match((Split-Path $package -Leaf),'^v([0-9.]+)-').Groups[1].Value
                if([version]$candidate -le [version]'1.10.0'){throw 'Need a higher version'}
                $feed=New-Item -ItemType Directory "$pair\Phos\Development"
                Copy-Item "$package\development.xml","$package\Phos-Update-$candidate.zip" $feed.FullName
                Expand-Archive "$package\Phos-Portable-$candidate.zip" "$pair\candidate"
            } else {
                Expand-Archive "$package\Phos-Portable-1.10.0.zip" "$pair\Phos"
            }
        } finally { Pop-Location }
    }
} finally { $shared.Dispose() }
Write-Host "Pair prepared at $pair\Phos"


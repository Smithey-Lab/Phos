# Make clean repositories with no local development history, then optionally create and push them.
param([switch]$Push,[switch]$PrivateOnly)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
if(Test-Path "$root\build\gh\bin\gh.exe"){$env:PATH="$root\build\gh\bin;$env:PATH"}
$owner='Smithey-Lab'
if($Push){
    $login=& gh api user --jq .login
    if($LASTEXITCODE -or $login -cne $owner){throw 'Sign in to GitHub CLI as Smithey-Lab.'}
}
$public=@('README.md','LICENSE.txt','CHANGELOG.md','SECURITY.md','channels/README.md','.github/ISSUE_TEMPLATE/bug.yml','.github/ISSUE_TEMPLATE/feature.yml')
$private=@('build.ps1','.gitignore','.github/workflows/verify.yml','docs/TESTING.md','docs/RELEASE.md','docs/PHOS-UPDATE-PLAN.md',
    'tools/run-qa.ps1','tools/test-update.ps1','tools/test-package.ps1','tools/release.ps1','tools/test-render.ps1','tools/test-connect.ps1','tools/test-powerpoint.ps1','tools/OfficeTest.cs','tools/set-version.ps1','tools/setup-github.ps1')
$private+=@('tools/build-upgrade-pair.ps1','tools/test-upgrade.ps1')
$private+=@('tools/backup-update-key.ps1')
$private+=@('LICENSE.txt','docs/SOURCE.md','docs/1.10.2.md','Update/metadata.pub.xml','tools/promote.ps1','tools/ship.ps1')
$private+=@($public | ForEach-Object {"Distribution/$_"})
$private+=@(git ls-files --cached --others --exclude-standard -- src Presenter Update | Where-Object {$_ -match '\.(cs|ps1|xaml|manifest|ico)$'})
function New-PhosRepo($Name,$Visibility,$Source,$Files){
    $dest="$root\build\github\$Name"
    if(!(Test-Path "$dest\.git")){
        git init --initial-branch=main $dest
        if($LASTEXITCODE){throw 'Git init failed'}
    }
    foreach($file in $Files){
        $target=Join-Path $dest $file
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $Source $file) -Destination $target -Force
    }
    if($Name -eq 'Phos'){
        Copy-Item "$root\docs\SOURCE.md" "$dest\README.md" -Force
        $Files+=@('README.md')
    }
    git -C $dest -c core.autocrlf=false add -- @Files
    if($LASTEXITCODE){throw 'Could not stage files'}
    if(Compare-Object ($Files | Sort-Object -Unique) (git -C $dest ls-files)){throw 'Unreviewed repository contents'}
    git -C $dest grep --cached -IlE 'BEGIN [A-Z ]*PRIVATE KEY|gh[pousr]_[0-9A-Za-z]{25,}|github_pat_[0-9A-Za-z_]{30,}|C:\\Users\\[A-Za-z]+\\|@gmail\.com' -- .
    if($LASTEXITCODE -ne 1){throw 'Review potential private content'}
    git -C $dest diff --cached --quiet
    if($LASTEXITCODE){
        git -C $dest -c user.name='Phos' -c user.email='phos@localhost' commit -q -m 'Prepare Phos update and distribution files'
        if($LASTEXITCODE){throw 'Could not commit'}
    }
    Write-Host "$Name ($Visibility) $($Files.Count) files"
    if(!$Push){return}
    $slug="$owner/$Name"
    $repos=gh repo list $owner --limit 1000 --json name | ConvertFrom-Json
    if($LASTEXITCODE){throw 'Cannot list repositories'}
    if($Name -notin $repos.name){
        & gh repo create $slug "--$Visibility"
        if($LASTEXITCODE){throw "Could not create $slug"}
    }
    $info=gh api "repos/$slug" | ConvertFrom-Json
    if($LASTEXITCODE -or $info.full_name -cne $slug -or $info.visibility -ne $Visibility -or $info.fork){throw 'Repository identity or visibility mismatch'}
    $url="https://github.com/$slug.git"
    if('origin' -notin @(git -C $dest remote)){git -C $dest remote add origin $url}
    if((git -C $dest remote get-url --push origin) -ne $url){throw 'Wrong remote'}
    git -C $dest -c credential.helper= -c 'credential.helper=!gh auth git-credential' push -u origin main
    if($LASTEXITCODE){throw 'Push failed. No force push attempted.'}
    $head=gh api "repos/$slug/commits/main" --jq .sha
    if($head -ne (git -C $dest rev-parse HEAD)){throw 'Could not verify remote commit'}
    if($Visibility -eq 'public'){
        gh api --method PUT "repos/$slug/private-vulnerability-reporting" --silent
        if($LASTEXITCODE){Write-Warning 'Check vulnerability reporting settings.'}
    }
}
New-PhosRepo Phos public $root $private
if(!$PrivateOnly){New-PhosRepo Phos-Releases public "$root\Distribution" $public}

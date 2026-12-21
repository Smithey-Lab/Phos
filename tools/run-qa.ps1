# Windows PowerShell 5.1. No execution without an explicit suite.
[CmdletBinding()]
param([ValidateSet('Plan','Core','Connect','Capture','Office','Local','Checklist')]
      [string]$Suite = 'Plan')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Suite -eq 'Plan') {
    Get-Content -LiteralPath "$root\docs\TESTING.md" -Encoding UTF8
    return
}
$run = Join-Path $root ('shots\qa\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + $Suite)
New-Item -ItemType Directory -Path $run | Out-Null
Write-Host "Results in $run"
Get-Content -LiteralPath "$root\docs\TESTING.md" -Encoding UTF8 | ForEach-Object {
    if ($_ -match '^\| ([A-Z]+\d+) \| (P[012]) \| (.+?) \| (.+?) \|$') {
        [pscustomobject]@{ID=$Matches[1]; Priority=$Matches[2]; Action=$Matches[3]
            Expected=$Matches[4]; Status='Not run'; Actual=''; Evidence=''; Issue=''}
    }
} | Export-Csv "$run\manual.csv" -NoTypeInformation -Encoding UTF8
if ($Suite -eq 'Checklist') { return }
if ($Suite -eq 'Office' -and (Get-Process POWERPNT -ErrorAction SilentlyContinue)) {
    throw 'Close PowerPoint before the Office rehearsal. No processes were closed.'
}
$ps = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$flags = @('-NoProfile','-NonInteractive','-STA','-ExecutionPolicy','Bypass','-File')
$previous = $env:PHOS_TEST_DESKTOP
Push-Location $run
try {
    $env:PHOS_TEST_DESKTOP = '1'
    # Work from current files, including uncommitted edits, without reusing old binaries.
    foreach ($dir in 'src','tools','Presenter','Presenter\Tests','Presenter\Capture','Presenter\Capture\Tests') {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        Get-ChildItem -LiteralPath "$root\$dir" -File |
            Where-Object { $_.Extension -in '.cs','.manifest','.ico','.ps1','.xaml' } |
            Copy-Item -Destination $dir
    }
    Copy-Item -LiteralPath "$root\build.ps1" -Destination .
    if(Test-Path "$root\LICENSE.txt"){Copy-Item -LiteralPath "$root\LICENSE.txt" -Destination .}
    Get-ChildItem -LiteralPath "$root\Sample Songs" -Recurse -File |
        Where-Object { $_.Extension -in '.pptx','.ppsx','.pptm' } | ForEach-Object {
            $dest = Join-Path $run ($_.FullName.Substring($root.Length+1))
            New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
            Copy-Item -LiteralPath $_.FullName -Destination $dest
        }
    @(Get-ChildItem -File -Recurse) | Get-FileHash | Select-Object Path,Hash |
        Export-Csv inputs.csv -NoTypeInformation -Encoding UTF8
    function Invoke-PhosStage([string]$Name,[string]$Program,[string[]]$Arguments) {
        Write-Host "Starting $Name"
        $start = Get-Date
        # Windows PowerShell turns native stderr (including the malformed JPEG fixture) into errors.
        $ErrorActionPreference='Continue'
        try { & $Program @Arguments *> "$Name.log"; $code=$LASTEXITCODE }
        finally { $ErrorActionPreference='Stop' }
        [pscustomobject]@{Stage=$Name; Started=$start.ToString('o'); ExitCode=$code
            Seconds=[math]::Round(((Get-Date)-$start).TotalSeconds,2)} |
            Export-Csv stages.csv -Append -NoTypeInformation -Encoding UTF8
        if ($code -ne 0) { throw "$Name exited with $code. See $run\$Name.log" }
    }
    if ($Suite -ne 'Capture') {
        Invoke-PhosStage build-app $ps ($flags + '.\build.ps1')
    }
    if ($Suite -in 'Core','Local') {
        $app = '.\build\Phos-test.exe'
        Invoke-PhosStage notes $app @('--notes-test')
        foreach ($name in 'screens','help','lyrics','operator') {
            $options = @("--$name-test",'Sample Songs')
            if ($name -eq 'operator') { $options += '--stress' }
            Invoke-PhosStage $name $app $options
        }
        Invoke-PhosStage render $ps ($flags + '.\tools\test-render.ps1')
    }
    if ($Suite -in 'Connect','Local') {
        Invoke-PhosStage presenter $ps ($flags + '.\Presenter\build.ps1' + '-Test')
        Invoke-PhosStage connect $ps ($flags + '.\tools\test-connect.ps1')
    }
    if ($Suite -eq 'Capture') {
        Invoke-PhosStage capture $ps ($flags + '.\Presenter\Capture\Tests\Run.ps1')
        Invoke-PhosStage audio $ps ($flags + '.\Presenter\Capture\Tests\Audio.ps1')
    }
    if ($Suite -eq 'Office') {
        Invoke-PhosStage office $ps ($flags + '.\tools\test-powerpoint.ps1')
    }
    Write-Host "$Suite finished. Review stage logs and record manual results separately."
} finally {
    Pop-Location
    $env:PHOS_TEST_DESKTOP = $previous
}

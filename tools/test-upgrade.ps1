# Interactive Windows integration test. Only use the disposable pair created by build-upgrade-pair.
using namespace System.Windows.Automation
param([Parameter(Mandatory)][string]$Pair,[switch]$CandidateLauncher,[version]$StableTarget)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type 'using System.Runtime.InteropServices; public class TrialDialog { [DllImport("user32.dll")] public static extern bool PostMessage(int h,int m,int w,int l); }'
$root=(Resolve-Path $Pair).Path
if($root -notmatch '\\build\\pair-[0-9a-f]{32}\\Phos$' -or (!$StableTarget -and !(Test-Path "$root\Development\development.xml"))){throw 'Use the isolated upgrade pair'}
if(Get-Process Phos,Phos.App,PhosPresenter,Phos-test,PhosRecovery -ErrorAction SilentlyContinue){throw 'Close other Phos processes first'}
$initial=(Get-Content "$root\active.txt" -First 1)
$targetVersion=if($StableTarget){$StableTarget.ToString(3)}else{'1.10.1'}
if($StableTarget -and ((Test-Path "$root\Cache") -or (Test-Path "$root\Development") -or (Test-Path "$root\Data\updates.xml"))){throw 'Use a clean baseline with default Stable settings'}
$run=Join-Path (Split-Path $root) ("trial-"+[guid]::NewGuid())
Copy-Item $root $run -Recurse
if($CandidateLauncher){
    $candidate=Join-Path (Split-Path $root) 'candidate'
    Copy-Item "$candidate\Phos.exe","$candidate\PhosRecovery.exe" $run -Force
}
Write-Host "Trial $run"
$songs=New-Item -ItemType Directory "$run\Songs"
$deck=Get-ChildItem "$PSScriptRoot\..\Sample Songs" -Recurse -Filter *.pptx | Select-Object -First 1
if(!$deck){throw 'Local rehearsal requires a sample deck'}
Copy-Item $deck.FullName "$songs\101.pptx"
@("SongsFolder=$songs",'Aspect=16:9','Theme=Dark','Profiles=<Profiles><Operator name="Rehearsal" dark="true" fwd="Next" /><Operator name="Backup" /></Profiles>','ProjectorSig=TestMonitor','Projector=display-test','Catalog=<Catalog/>') | Set-Content "$run\Data\Phos.settings.txt" -Encoding UTF8
'retained test usage' | Set-Content "$run\Data\Phos.song-use.txt"
$protected=@("$run\Data\Phos.settings.txt","$run\Data\Phos.song-use.txt","$songs\101.pptx")
$before=(Get-FileHash -LiteralPath $protected).Hash
function Wait-Trial([scriptblock]$Condition,[string]$Name){
    $until=(Get-Date).AddSeconds(35)
    do {
        $result=& $Condition
        if($result){return $result}
        Start-Sleep -Milliseconds 200
    } while((Get-Date) -lt $until)
    throw "Timeout waiting for $Name"
}
function Get-TrialApp($Version){
    $exe="$run\versions\$Version\Phos.App.exe"
    $proc=Wait-Trial {Get-Process Phos.App -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq $exe -and $_.MainWindowHandle -ne 0}} "Phos $Version"
    if($proc.MainModule.FileVersionInfo.FileVersion -ne "$Version.0"){throw 'Wrong app binary'}
    $null=Wait-Trial {!(Test-Path "$run\pending.txt") -and (Get-Content "$run\active.txt" -First 1) -eq $Version} 'committed version'
    if([Diagnostics.FileVersionInfo]::GetVersionInfo("$run\versions\$Version\PhosPresenter.exe").FileVersion -ne "$Version.0"){throw 'Wrong Presenter version'}
    if(Compare-Object $before (Get-FileHash -LiteralPath $protected).Hash){throw 'Settings, usage or deck changed'}
    Write-Host "PASS running $Version, matching Presenter, intact data"
    return $proc
}
function Find-Button($Proc,$Name){
    $window=[AutomationElement]::FromHandle($Proc.MainWindowHandle)
    $filter=[AndCondition]::new([PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button),[PropertyCondition]::new([AutomationElement]::NameProperty,$Name))
    $button=$window.FindFirst([TreeScope]::Descendants,$filter)
    if($button -and $button.Current.IsEnabled){return $button}
}
function Invoke-Button($Proc,$Name){
    $b=Wait-Trial {Find-Button $Proc $Name} $Name
    $b.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
    Write-Host "Invoked $Name"
    Start-Sleep -Milliseconds 300
}
function Find-TrialDialog($Proc){
    $Proc.Refresh()
    if(!$Proc.MainWindowHandle.ToInt64()){return}
    $filter=[AndCondition]::new([PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$Proc.Id),[PropertyCondition]::new([AutomationElement]::ClassNameProperty,'#32770'))
    [AutomationElement]::FromHandle($Proc.MainWindowHandle).FindFirst([TreeScope]::Subtree,$filter)
}
function Confirm-Dialog($Proc,$Version,$Button){
    $null=$Proc.Handle
    $box=Wait-Trial {Find-TrialDialog $Proc} 'version confirmation'
    $label=$box.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition) | ForEach-Object {$_.Current.Name}
    if(($label -join ' ') -notlike "*$Version*"){throw "Wrong confirmation target $label"}
    $id=if($Button -eq 'OK'){1}else{6}
    $ok=$box.FindFirst([TreeScope]::Children,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,[string]$id))
    if(!$ok -or !$ok.Current.IsEnabled -or ![TrialDialog]::PostMessage($box.Current.NativeWindowHandle,273,$id,0)){throw 'Missing confirmation button'}
    if(!$Proc.WaitForExit(75000)){throw 'Phos did not quit cleanly'}
    if($Proc.ExitCode -ne 0){throw "Exit $($Proc.ExitCode)"}
}
function Open-Updates($Proc){
    Invoke-Button $Proc 'Settings for Rehearsal'
    Invoke-Button $Proc 'Software Updates'
}
function Close-Trial($Proc){
    if(!$Proc.CloseMainWindow() -or !$Proc.WaitForExit(15000)){throw 'Could not close trial'}
}
function Install-Trial($Proc){
    if($StableTarget){
        $null=Wait-Trial {(Test-Path "$run\Cache\Stable.xml") -and (Test-Path "$run\Data\updates.xml") -and ([xml](Get-Content "$run\Data\updates.xml" -Raw)).updates.latest -eq $targetVersion} 'automatic signed Stable feed'
    }
    Open-Updates $Proc
    Invoke-Button $Proc 'Check for Updates'
    Invoke-Button $Proc 'Update Now'
    $null=Wait-Trial { (Find-TrialDialog $Proc) -or (Find-Button $Proc 'Update Now') } 'download and verification'
    if(!(Find-TrialDialog $Proc) -and (Find-Button $Proc 'Update Now')){Invoke-Button $Proc 'Update Now'}
    Confirm-Dialog $Proc $targetVersion 'OK'
}
$launcher=Start-Process "$run\Phos.exe" -WindowStyle Hidden -PassThru
if(!$launcher.WaitForExit(15000) -or $launcher.ExitCode){throw 'Launcher failed'}
$app=Get-TrialApp $initial
Install-Trial $app
$app=Get-TrialApp $targetVersion
Open-Updates $app
Invoke-Button $app 'Restore Previous Version'
Confirm-Dialog $app $initial 'OK'
$app=Get-TrialApp $initial
Install-Trial $app
$app=Get-TrialApp $targetVersion
Close-Trial $app
$recovery=Start-Process "$run\PhosRecovery.exe" -PassThru -WindowStyle Hidden
Confirm-Dialog $recovery $initial 'Yes'
$app=Get-TrialApp $initial
Close-Trial $app
if((Get-ChildItem "$run\Backups" -Directory).Count -ne 4){throw 'Missing backup'}
if($CandidateLauncher -and (Get-ChildItem "$run\versions" -Directory).Count -ne 2){throw 'Duplicate program folders'}
foreach($backup in Get-ChildItem "$run\Backups" -Directory){
    if((Get-FileHash "$($backup.FullName)\Phos.settings.txt").Hash -ne $before[0] -or
       (Get-FileHash "$($backup.FullName)\Phos.song-use.txt").Hash -ne $before[1]){throw 'Backup content mismatch'}
}
Write-Host 'PASS upgrade, in-app rollback, repeat upgrade and standalone rollback'

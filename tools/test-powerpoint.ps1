# Run under Windows PowerShell. The receiver uses offscreen test windows.
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
New-Item -ItemType Directory -Path shots/rehearsal190 -Force | Out-Null
$refs=& .\Presenter\Capture\References.ps1
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /out:shots\rehearsal190\OfficeTest.exe /win32manifest:Presenter\app.manifest /r:Microsoft.CSharp.dll /r:System.Management.dll /r:System.Windows.Forms.dll $refs Presenter\Capture\Capture.cs Presenter\Capture\Audio.cs Presenter\AudioFeed.cs Presenter\Lan.cs Presenter\Session.cs tools\OfficeTest.cs
if($LASTEXITCODE){exit 1}
if(Get-Process POWERPNT -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 }){ throw 'PowerPoint is already running. Test skipped.' }
$runner=[powershell]::Create()
$rs=[runspacefactory]::CreateRunspace()
$rs.ApartmentState='STA'
$rs.Open()
$runner.Runspace=$rs
$null=$runner.AddScript(@'
$ErrorActionPreference="Stop"
$env:PHOS_TEST_DESKTOP="1"
$dir=(Resolve-Path 'shots/rehearsal190').Path
$assembly=[Reflection.Assembly]::LoadFrom("$(Get-Location)\build\Phos-test.exe")
$native=$assembly.GetType('Phos.Native')
# All windows are synthetic, noninteractive and placed at (9000,9000) or farther.
# Run only if these bounds are outside the host's real monitors.
Add-Type -AssemblyName System.Windows.Forms
if([Windows.Forms.Screen]::AllScreens | Where-Object { $_.Bounds.IntersectsWith([Drawing.Rectangle]::new(9000,9000,3000,1200)) }){throw 'Test bounds overlap an actual display.'}
Add-Type -AssemblyName PresentationFramework,System.Drawing
[Phos.Settings]::NoSave=$true
$app=[Windows.Application]::new()
$app.ShutdownMode='OnExplicitShutdown'
function New-TestScreen($name,$x,$width,$height,$main) {
$s=[Phos.ScreenInfo]::new()
$s.DeviceName=$name
$s.Primary=$main
$s.Bounds=[Drawing.Rectangle]::new($x,9000,$width,$height)
$s.WorkingArea=[Drawing.Rectangle]::new($x,9000,$width,($height-44))
return $s
}
$laptop=New-TestScreen 'Laptop' 9000 1366 768 $true
$projector=New-TestScreen 'Projector' 10366 1024 768 $false
$wide=New-TestScreen 'Projector' 10366 1280 720 $false
[Phos.ScreenInfo]::Fake=@($laptop,$projector)
$w=[Phos.OperatorWindow]::new()
$w.TestMode=$true
$w.ShowInTaskbar=$false
$w.ShowActivated=$false
$w.WindowStartupLocation='Manual'
$w.Left=$w.Top=-30000
$native.GetMethod('Disable').Invoke($null,@($w))
$w.Show()
$w.UseFolder((Resolve-Path 'Sample Songs').Path)
$w.TestStart("",$laptop,$false)
$w.TestSetFade($false)
function Save-RehearsalFrame($name){
$w.TestPause()
$p=$w.GetType().GetField('display','NonPublic,Instance').GetValue($w)
"$name $($w.TestState()) $($w.TestDisplayMonitor()) $($w.TestDisplayRect())"
foreach($target in 'laptop','output'){
$window=if($target -eq 'laptop'){$w}else{$p}
if($null -eq $window){continue};$window.UpdateLayout()
$el=$window.Content
$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$el.ActualWidth,[int]$el.ActualHeight,96,96,[Windows.Media.PixelFormats]::Pbgra32)
$bmp.Render($el)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
$f=[IO.File]::Create("$dir\$name-$target.png")
try{$encoder.Save($f)}finally{$f.Dispose()}
}
}

$flags=[Reflection.BindingFlags]'NonPublic,Instance'
function Invoke-PhosCommand($name,[object[]]$vals=@()){$w.GetType().GetMethod($name,$flags).Invoke($w,$vals)}
function Get-TestField($obj,$name){$obj.GetType().GetField($name,$flags).GetValue($obj)}
function Get-PhosField($name){Get-TestField $w $name}
function Test-Result($condition,$description){
    if(!$condition){throw "FAIL $description"}
    $script:results++
    "PASS $description"
}
function Wait-Condition([scriptblock]$check){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $w.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
        $w.TestPause()
        if(& $check){return}
        Start-Sleep -Milliseconds 25
    } while($timer.Elapsed.TotalSeconds -lt 12)
    throw "Timeout waiting for $check. State $(Get-TestField $room State) $(Get-TestField $room Reason)"
}

$port=49714
$script:results=0
$adapter=$assembly.GetType('Phos.RoomAdapter').GetMethod('Test',40).Invoke($null,@())
function Test-FrameColor($red){
    $frame=Get-PhosField sentFrame
    if(!$frame){return $false}
    $buf=[byte[]]::new(4)
    $frame.CopyPixels([Windows.Int32Rect]::new([int]($frame.PixelWidth/2),[int]($frame.PixelHeight/2),1,1),$buf,4,0)
    if($red){return ($buf[2] -gt 145 -and $buf[0] -lt 100)}
    return ($buf[0] -gt 145 -and $buf[2] -lt 100)
}
try{
    $w.TestChoose('Projector')
    Invoke-PhosCommand ShowConnect
    Invoke-PhosCommand BeginRoom @($adapter,$port)
    $room=Get-PhosField room
    Wait-Condition { (Get-TestField $room State) -eq 'Waiting' }
    $client=Start-Process -WindowStyle Hidden -FilePath "$dir\OfficeTest.exe" -ArgumentList @((Get-TestField $room Code),(Get-TestField $room Fingerprint)) -PassThru -RedirectStandardOutput "$dir\powerpoint.txt"
    $handle=$client.Handle
    Wait-Condition { $client.HasExited -or (Get-TestField $room State) -eq 'Request' }
    Test-Result (!$client.HasExited) "PowerPoint session verified"
    Invoke-PhosCommand RoomTick
    Invoke-PhosCommand PressPanel @("Approve preview")
    Wait-Condition { (Get-TestField $room Frames) -gt 0 }
    Invoke-PhosCommand RoomTick
    Test-Result (!(Get-PhosField display)) 'PowerPoint remains private'
    Invoke-PhosCommand TakeGuest
    Wait-Condition { Test-FrameColor $true }
    Save-RehearsalFrame office1
    Wait-Condition { Test-FrameColor $false }
    Save-RehearsalFrame office2
    Test-Result ((Get-PhosField guestActive) -and $w.TestDisplayMonitor() -eq "Projector") 'PowerPoint advanced on the audience screen'
    Wait-Condition {
        if((Get-PhosField sentFrame) -and !(Test-FrameColor $false)){ throw 'Unexpected image after final slide' }
        !(Get-PhosField room)
    }
    Test-Result ((Get-PhosField guestSlate) -and $w.TestDisplayCovered()) 'Closing PowerPoint show blacks out output'
    Save-RehearsalFrame officeEnd
    Wait-Condition { $client.HasExited }
    $client.WaitForExit()
    "Fixture exit $($client.ExitCode)"
    Test-Result ($client.ExitCode -eq 0) 'PowerPoint source closed cleanly'
}finally{
    $w.Close()
}

'@)
try {
    $runner.Invoke()
    if($runner.HadErrors){ $runner.Streams.Error | ForEach-Object { $_.ToString(); $_.ScriptStackTrace }; exit 1 }
} catch {
    $_.Exception.InnerException.Message
    $runner.InvocationStateInfo.Reason.ScriptStackTrace
    exit 1
} finally { $runner.Dispose(); $rs.Dispose() }
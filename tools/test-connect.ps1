# Run under Windows PowerShell. The receiver uses offscreen test windows.
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
New-Item -ItemType Directory -Path shots/rehearsal190 -Force | Out-Null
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
function Start-Guest([string]$code){
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=(Resolve-Path 'Presenter/build/PhosPresenter.exe').Path
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.Arguments="--synthetic-test 127.0.0.1:$port $code ""$dir\guest-$code.log.txt"""
    [Diagnostics.Process]::Start($start)
}
$port=49713
$script:results=0
$adapter=$assembly.GetType('Phos.RoomAdapter').GetMethod('Test',40).Invoke($null,@())
try{
    $w.TestKeys("003{Enter}")
    $w.TestChoose('Projector')
    Invoke-PhosCommand ShowConnect
    Invoke-PhosCommand BeginRoom @($adapter,$port)
    $room=Get-PhosField room
    Wait-Condition { (Get-TestField $room State) -eq 'Waiting' }
    $code=Get-TestField $room Code
    Test-Result ($code -match '^[0-9]{6}$') 'Six digit invitation'
    $bad=if($code -eq '000000'){'111111'}else{'000000'}
    $client=Start-Guest $bad
    Wait-Condition { $client.HasExited }
    Test-Result ((Get-TestField $room State) -eq 'Waiting' -and !(Get-TestField $room Frame)) 'Wrong code refused'
    $client=Start-Guest $code
    Wait-Condition { (Get-TestField $room State) -eq 'Request' }
    Test-Result (!(Get-TestField $room Frame) -and !(Get-PhosField display)) 'No frames or output before approval'
    Invoke-PhosCommand CloseRoom @("Declined")
    Wait-Condition { $client.HasExited }
    Test-Result (!(Get-PhosField room)) 'Decline closes guest session'
    Invoke-PhosCommand BeginRoom @($adapter,$port)
    $room=Get-PhosField room
    Wait-Condition { (Get-TestField $room State) -eq 'Waiting' }
    $client=Start-Guest (Get-TestField $room Code)
    Wait-Condition { (Get-TestField $room State) -eq 'Request' }
    Invoke-PhosCommand RoomTick
    Invoke-PhosCommand PressPanel @('Approve preview')
    Wait-Condition { (Get-TestField $room Frames) -ge 4 }
    Invoke-PhosCommand RoomTick
    Test-Result (!(Get-PhosField display) -and (Get-TestField $room Status) -eq 'PREVIEW') 'Preview requires explicit take'
    Save-RehearsalFrame preview
    Invoke-PhosCommand PressPanel @('Start with presenter')
    $d=Get-PhosField display
    Test-Result ($d.Monitor -eq "Projector" -and (Get-PhosField guestActive) -and (Get-TestField $room Status) -eq 'LIVE') 'Presenter is taken directly to the chosen display'
    Save-RehearsalFrame live
    $w.TestKeys("{Escape}{Ctrl+H}")
    $frame=Get-PhosField sentFrame
    $count=Get-TestField $room Frames
    Wait-Condition { (Get-TestField $room Frames) -gt ($count+3) }
    Test-Result ($frame -eq (Get-PhosField sentFrame) -and (Get-TestField $room Status) -eq 'HELD') 'Hold freezes only the output'
    $w.TestKeys("{Ctrl+H}{OemPeriod}{Right}")
    Test-Result ($w.TestDisplayCovered() -and (Get-TestField $room Status) -eq 'BLACK') 'Song navigation cannot clear guest blackout'
    $w.TestKeys("{OemPeriod}{F}101{Enter}{Right}")
    Test-Result ((Get-PhosField guestActive) -and $w.TestState().Contains("song=101")) 'New song staged behind presenter'
    Invoke-PhosCommand TakePreparedSong
    Test-Result (!(Get-PhosField guestActive) -and (Get-TestField $room Status) -eq 'PREVIEW' -and $w.TestDisplayState().StartsWith($w.TestExpectedDisplay()+" ")) 'Return to the prepared song without reconnect'
    Invoke-PhosCommand TakeGuest
    Test-Result ((Get-PhosField guestActive) -and !$client.HasExited) 'Retake without reconnect'
    [Phos.ScreenInfo]::Fake.Remove($projector) | Out-Null
    $w.TestDisplaysChanged()
    [Phos.ScreenInfo]::Fake.Add($projector)
    $w.TestDisplaysChanged()
    Test-Result ((Get-PhosField guestSlate) -and $w.TestDisplayCovered() -and !(Get-PhosField guestActive)) 'Cable return requires new take'
    Invoke-PhosCommand TakeGuest
    Test-Result ($w.TestDisplayCovered()) 'Take does not remove the cover'
    $w.TestKeys("{OemPeriod}")
    Test-Result (!$w.TestDisplayCovered()) 'Operator clears cover'
    $w.TestToggleOutput()
    Test-Result (!(Get-PhosField guestActive) -and !(Get-PhosField display) -and (Get-TestField $room Status) -eq 'PREVIEW') 'Stop disarms guest output'
    Invoke-PhosCommand TakeGuest
    $client.Kill()
    Wait-Condition { !(Get-PhosField room) }
    $w.TestKeys("{Right}{OemPeriod}")
    Test-Result ((Get-PhosField guestSlate) -and $w.TestDisplayCovered()) 'Sudden guest loss stays black after keys'
    Save-RehearsalFrame lost
    Invoke-PhosCommand TakePreparedSong
    Test-Result (!(Get-PhosField guestSlate) -and $w.TestDisplayCovered()) 'Song recovery retains blackout'
    $w.TestKeys("{OemPeriod}")
    Test-Result (!$w.TestDisplayCovered()) 'Recovered song can go live'
    $pixels=[Drawing.Bitmap]::new("$dir\lost-output.png")
    $black=$true
    for($y=0;$y -lt $pixels.Height;$y+=13){for($x=0;$x -lt $pixels.Width;$x+=13){
        if($pixels.GetPixel($x,$y).ToArgb() -ne [Drawing.Color]::Black.ToArgb()){$black=$false}
    }}
    $pixels.Dispose()
    Test-Result $black 'Output pixels are black after loss'
    Invoke-PhosCommand BeginRoom @($adapter,$port)
    $room=Get-PhosField room
    Wait-Condition { (Get-TestField $room State) -eq 'Waiting' }
    $before=$w.TestDisplayState()
    $client=Start-Guest (Get-TestField $room Code)
    Wait-Condition { (Get-TestField $room State) -eq 'Request' }
    $room.GetType().GetMethod('Approve',$flags).Invoke($room,@())
    Wait-Condition { (Get-TestField $room Frames) -gt 4 }
    Test-Result ($before -eq $w.TestDisplayState() -and !(Get-PhosField guestActive)) 'Approval does not replace a live song'
    $sound=Get-TestField $room Sound
    Test-Result ((Get-TestField $sound level) -eq 0) 'Guest preview muted'
    Invoke-PhosCommand TakeGuest
    Test-Result ((Get-TestField $sound level) -eq 0) 'Guest starts muted'
    $w.GetType().GetField("guestMute",$flags).SetValue($w,$false)
    Invoke-PhosCommand SyncGuest
    Test-Result ((Get-TestField $sound level) -eq 75) 'Only explicitly enabled live audio can play'
    Invoke-PhosCommand HoldGuest
    Test-Result ((Get-TestField $sound level) -eq 0) 'Hold mutes guest'
    Invoke-PhosCommand HoldGuest
    $w.TestKeys("{OemPeriod}")
    Test-Result ((Get-TestField $sound level) -eq 0) 'Black mutes guest'
    $w.TestKeys("{OemPeriod}")
    Invoke-PhosCommand TakePreparedSong
    Test-Result ((Get-TestField $sound level) -eq 0) 'Returning to songs mutes guest'
    Invoke-PhosCommand CloseRoom @("Operator disconnected")
    Wait-Condition { $client.HasExited }
    Test-Result ($client.ExitCode -eq 0 -and !(Get-PhosField guestSlate)) 'Clean disconnect from preview leaves song on screen'
    $decoder=$room.GetType().GetMethod("Decode",40)
    $b=[Drawing.Bitmap]::new(1920,1080)
    $gfx=[Drawing.Graphics]::FromImage($b)
    $gfx.Clear([Drawing.Color]::Navy)
    $gfx.FillRectangle([Drawing.Brushes]::White,310,210,1010,380)
    $ms=[IO.MemoryStream]::new()
    $b.Save($ms,[Drawing.Imaging.ImageFormat]::Jpeg)
    $jpeg=$ms.ToArray()
    $ms.Dispose()
    $gfx.Dispose()
    $b.Dispose()
    $args1=[object[]]::new(1)
    $args1[0]=$jpeg
    $clock=[Diagnostics.Stopwatch]::StartNew()
    for($i=0;$i -lt 60;$i++){$frame=$decoder.Invoke($null,$args1)}
    $clock.Stop()
    Test-Result ($frame.PixelWidth -eq 1920 -and $frame.PixelHeight -eq 1080 -and $frame.IsFrozen) '1080p decode and thread-safe frame'
    "60 synthetic 1080p decodes in $($clock.ElapsedMilliseconds) ms (decode-only)"
    $args1[0]=[byte[]]@(255,216,0,0)
    $rejected=$false
    try{$decoder.Invoke($null,$args1)}catch{$rejected=$true}
    Test-Result $rejected 'Malformed image rejected'
    "Connect interop $script:results passed"
}finally{
    $w.Close()
    if($client -and !$client.HasExited){$null=$client.WaitForExit(3000)}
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
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (!(Test-Path "$fw\csc.exe")) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
'/r:System.Drawing.dll'
"/r:$fw\System.Runtime.WindowsRuntime.dll"
"/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll"
"/r:$fw\System.Runtime.dll"
foreach($component in 'Foundation','Graphics','Storage','System','UI','Media') {
    "/r:$env:WINDIR\System32\WinMetadata\Windows.$component.winmd"
}

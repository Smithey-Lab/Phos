# Run with Windows PowerShell -STA after build.ps1. No windows or output files.
$ErrorActionPreference = 'Stop'
$env:PHOS_TEST_DESKTOP = '1'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName PresentationFramework
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'build\Phos-test.exe'))
$files = @(Get-ChildItem (Join-Path $root 'Sample Songs') -Recurse -File | Where-Object { $_.Extension -in '.pptx','.ppsx','.pptm' })
if (!$files.Count) { throw 'No sample decks found' }
$frames = 0
foreach ($file in $files) {
    try {
        $deck = [Phos.Presentation]::new($file.FullName)
        if (!$deck.Slides.Count) { throw 'Empty deck' }
        foreach ($ratio in @((4.0/3.0),(16.0/9.0))) {
            $deck.TargetAspect = $ratio
            foreach ($slide in $deck.Slides) {
                $box = [Windows.Controls.Viewbox]::new()
                $box.Child = $deck.BuildSlide($slide.Number)
                $h = [int](480/$ratio)
                $box.Measure([Windows.Size]::new(480,$h))
                $box.Arrange([Windows.Rect]::new(0,0,480,$h))
                $box.UpdateLayout()
                $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(480,$h,96,96,[Windows.Media.PixelFormats]::Pbgra32)
                $bitmap.Render($box)
                $frames++
            }
        }
    } catch { throw "$($file.Name) slide $($slide.Number) at ratio $ratio - $_" }
}
"Rendered $frames frames from $($files.Count) decks at 4:3 and 16:9."

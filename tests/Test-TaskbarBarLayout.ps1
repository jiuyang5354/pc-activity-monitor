$ErrorActionPreference = 'Stop'
$exePath = Join-Path $PSScriptRoot '..\build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Kora.exe not found at $exePath. Run build.ps1 first."
}

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$asm = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $exePath).Path)
$barType = $asm.GetType('PcActivityMonitor.TaskbarMonitorBar', $true)
$cfgType = $asm.GetType('PcActivityMonitor.HudDisplayConfig', $true)
$policyType = $asm.GetType('PcActivityMonitor.AlertPolicy', $true)
$frameType = $asm.GetType('PcActivityMonitor.MonitorTelemetryFrame', $true)
$actType = $asm.GetType('PcActivityMonitor.ActivitySnapshot', $true)
$sensorType = $asm.GetType('PcActivityMonitor.HardwareSensorSnapshot', $true)

$computeDock = $barType.GetMethod('ComputeDockRect', [Reflection.BindingFlags]'NonPublic,Static')

# 1. Windows 10 1080p bottom taskbar (height=40, tray on right x=1700..1920)
$tb10 = New-Object System.Drawing.Rectangle(0, 1040, 1920, 40)
$tray10 = New-Object System.Drawing.Rectangle(1700, 1040, 220, 40)
$strip = New-Object System.Drawing.Size(188, 34)
$r10 = $computeDock.Invoke($null, @($tb10, $tray10, $strip, 0, 8))
if ($r10.Right -gt $tray10.Left) { throw "Win10 strip overlaps tray: $r10 vs $tray10" }
if ($r10.Top -lt $tb10.Top -or $r10.Bottom -gt $tb10.Bottom) { throw "Win10 strip outside taskbar vertically: $r10" }

# 2. Windows 11 4K 150% DPI bottom taskbar (height=72, tray on right x=3460..3840)
$tb11 = New-Object System.Drawing.Rectangle(0, 2088, 3840, 72)
$tray11 = New-Object System.Drawing.Rectangle(3460, 2088, 380, 72)
$strip4k = New-Object System.Drawing.Size(282, 54)
$r11 = $computeDock.Invoke($null, @($tb11, $tray11, $strip4k, 0, 12))
if ($r11.Right -gt $tray11.Left) { throw "Win11 4K strip overlaps tray: $r11 vs $tray11" }
if ($r11.Left -lt $tb11.Left -or $r11.Right -gt $tb11.Right) { throw "Win11 4K strip out of horizontal bounds: $r11" }

# 3. Extreme Shift+Drag offset clamping must stay strictly inside taskbar bounds
$rLeftClamp = $computeDock.Invoke($null, @($tb10, $tray10, $strip, -9999, 8))
if ($rLeftClamp.Left -lt $tb10.Left) { throw "Left clamp failed: $rLeftClamp" }
$rRightClamp = $computeDock.Invoke($null, @($tb10, $tray10, $strip, 9999, 8))
if ($rRightClamp.Right -gt $tb10.Right) { throw "Right clamp failed: $rRightClamp" }

# 4. Top-edge horizontal taskbar + vertical left taskbar
$tbTop = New-Object System.Drawing.Rectangle(0, 0, 1920, 40)
$trayTop = New-Object System.Drawing.Rectangle(1700, 0, 220, 40)
$rTop = $computeDock.Invoke($null, @($tbTop, $trayTop, $strip, 0, 8))
if ($rTop.Top -lt 0 -or $rTop.Bottom -gt 40) { throw "Top taskbar dock out of bounds: $rTop" }

$tbVert = New-Object System.Drawing.Rectangle(0, 0, 80, 1080)
$rVert = $computeDock.Invoke($null, @($tbVert, [System.Drawing.Rectangle]::Empty, $strip, 0, 8))
if ($rVert.Width -gt 80 -or $rVert.Bottom -gt 1080) { throw "Vertical taskbar dock out of bounds: $rVert" }

# 5. Live TaskbarMonitorBar render verification (TwoLine=true and TwoLine=false)
$cfg = $cfgType.GetMethod('CreateDefault').Invoke($null, $null)
$policy = $policyType.GetMethod('CreateDefault').Invoke($null, $null)
$act = [Activator]::CreateInstance($actType)
$act.Cpu = 96.0
$act.Memory = 68.0
$sens = [Activator]::CreateInstance($sensorType)
$sens.GpuTempC = 82.0
$sens.CpuFreqGhz = 4.42
$frame = [Activator]::CreateInstance($frameType)
$frame.Activity = $act
$frame.Sensors = $sens

$bar = [Activator]::CreateInstance($barType, @($cfg, $policy))
try {
    foreach ($twoLine in @($true, $false)) {
        $cfg.TaskbarTwoLine = $twoLine
        $bar.UpdateConfig($cfg, $policy)
        $bar.UpdateTelemetry($frame)
        $renderMethod = $barType.GetMethod('RenderStripBitmap', [Reflection.BindingFlags]'NonPublic,Instance')
        $bmp = New-Object System.Drawing.Bitmap(220, 36, [System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
        try {
            $argsArr = [System.Array]::CreateInstance([object], 1)
            $argsArr.SetValue($bmp, 0)
            $renderMethod.Invoke($bar, $argsArr) | Out-Null
            $nonEmpty = 0
            for ($y = 0; $y -lt $bmp.Height; $y += 2) {
                for ($x = 0; $x -lt $bmp.Width; $x += 2) {
                    if ($bmp.GetPixel($x, $y).A -gt 20) { $nonEmpty++ }
                }
            }
            if ($nonEmpty -lt 30) { throw "Rendered taskbar bitmap appears blank (twoLine=$twoLine, pixels=$nonEmpty)" }
        } finally { $bmp.Dispose() }
    }
} finally {
    $bar.Dispose()
}

Write-Output 'PASS: Verified Win10/Win11 1080p/4K taskbar dock geometry, offset clamping, and 1-row/2-row alpha rendering.'

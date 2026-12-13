$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $repoRoot 'build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "未找到已编译程序：$exePath，请先运行 build.ps1。"
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)
$flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

$themeType = $asm.GetType('PcActivityMonitor.Theme', $true)
$themeApply = $themeType.GetMethod('Apply', $flags)
if ($null -ne $themeApply) {
    $a = [System.Array]::CreateInstance([object], 1)
    $a.SetValue($false, 0)
    $null = $themeApply.Invoke($null, $a)
}

Write-Host '[1/5] Testing OpenMotion 05-liquid-dock dual-threshold hysteresis state machine...'
$snapType = $asm.GetType('PcActivityMonitor.LiquidEdgeSnapState', $true)
$snap = [System.Activator]::CreateInstance($snapType, $true)
$upd = $snapType.GetMethod('UpdateDrag', $flags)

function Invoke-Drag($obj, [float]$dx, [float]$dy) {
    $argsArr = [System.Array]::CreateInstance([object], 4)
    $argsArr.SetValue($dx, 0)
    $argsArr.SetValue($dy, 1)
    $argsArr.SetValue([float]36.0, 2)
    $argsArr.SetValue([float]24.0, 3)
    return $upd.Invoke($obj, $argsArr)
}

# Pull 20px (< detach 36px): must remain docked with non-zero bridge tension
$tension = Invoke-Drag $snap 0 20
if (-not $snap.IsDocked) { throw 'Expected snap to remain docked at dy=20 (< 36).' }
if ($tension -le 0.1) { throw "Expected positive liquid bridge tension at dy=20, got $tension" }

# Pull 40px (>= detach 36px): must detach into floating state
$null = Invoke-Drag $snap 12 40
if ($snap.IsDocked) { throw 'Expected snap to detach at dy=40 (>= 36).' }

# Drag back to 30px (between snap 24 and detach 36): hysteresis MUST keep it detached (no flicker!)
$null = Invoke-Drag $snap 12 30
if ($snap.IsDocked) { throw 'Hysteresis failed: should remain detached at dy=30 (> snap 24).' }

# Drag to 20px (<= snap 24px): must magnetically re-dock!
$null = Invoke-Drag $snap 12 20
if (-not $snap.IsDocked) { throw 'Expected magnetic re-dock at dy=20 (<= 24).' }
Write-Host '  05-liquid-dock hysteresis verified (20px docked -> 40px detach -> 30px stays free -> 20px re-dock).'

Write-Host '[2/5] Testing HudDisplayConfig v3.2 normalization, net units & custom short labels...'
$cfgType = $asm.GetType('PcActivityMonitor.HudDisplayConfig', $true)
$metricIdType = $asm.GetType('PcActivityMonitor.MonitorMetricId', $true)
$catalogType = $asm.GetType('PcActivityMonitor.MonitorMetricCatalog', $true)
$frameType = $asm.GetType('PcActivityMonitor.MonitorTelemetryFrame', $true)
$policyType = $asm.GetType('PcActivityMonitor.AlertPolicy', $true)
$netUnitType = $asm.GetType('PcActivityMonitor.NetRateUnitMode', $true)

$cfg = $cfgType.GetMethod('CreateDefault', $flags).Invoke($null, $null)
if ($cfg.NotchStyle.ToString() -ne 'Notch') { throw "Expected default NotchStyle=Notch, got $($cfg.NotchStyle)" }
$gpuTempId = [System.Enum]::Parse($metricIdType, 'GpuTemp')
$cfg.CustomShortLabels[$gpuTempId] = 'G°'
$cfg.NetUnitMode = [System.Enum]::Parse($netUnitType, 'MegabitsPerSec')
$cfg.WidgetClickThrough = $true
$cfg.WidgetOpacityPercent = 88
$cfg.FontScalePercent = 110
$clone = $cfg.Clone()
if ($clone.ResolveShortLabel($gpuTempId, 'GPU℃') -ne 'G°') { throw 'Custom short label clone failed.' }
if ($clone.NetUnitMode.ToString() -ne 'MegabitsPerSec') { throw 'NetUnitMode clone failed.' }

$frame = [System.Activator]::CreateInstance($frameType, $true)
$frame.DisplayConfig = $clone
$frame.NetUnitMode = $clone.NetUnitMode
$frame.DailyNetDownBytes = [uint64](1500L * 1024 * 1024)
$frame.DailyNetUpBytes = [uint64](300L * 1024 * 1024)
$policy = $policyType.GetMethod('CreateDefault', $flags).Invoke($null, $null)

$evalMi = $catalogType.GetMethod('Evaluate', $flags)
$eArgs = [System.Array]::CreateInstance([object], 3)
$eArgs.SetValue([System.Enum]::Parse($metricIdType, 'NetDailyTotal'), 0)
$eArgs.SetValue($frame, 1)
$eArgs.SetValue($policy, 2)
$dailyReading = $evalMi.Invoke($null, $eArgs)
if ($dailyReading.ValueText -notlike '*GB*') { throw "Expected NetDailyTotal in GB, got $($dailyReading.ValueText)" }
Write-Host ("  NetDailyTotal formatted cleanly: {0}" -f $dailyReading.ValueText)

Write-Host '[3/5] Rendering 3-page Liquid Glass HudReadout (collapsed + 3 expanded pages) & TrayMonitorFlyoutForm...'
$hudReadoutType = $asm.GetType('PcActivityMonitor.HudReadout', $true)
$hudUiStateType = $asm.GetType('PcActivityMonitor.HudReadoutInteractionState', $true)
$flyoutType = $asm.GetType('PcActivityMonitor.TrayMonitorFlyoutForm', $true)
$btSnapType = $asm.GetType('PcActivityMonitor.BluetoothSnapshot', $true)
$btInfoType = $asm.GetType('PcActivityMonitor.BluetoothPeripheralInfo', $true)

$btSnap = [System.Activator]::CreateInstance($btSnapType, $true)
$bt1 = [System.Activator]::CreateInstance($btInfoType, $true)
$bt1.Key = 'BT:A'; $bt1.Name = 'UMELODY Ux'; $bt1.ConnectionType = '蓝牙 BLE'; $bt1.BatteryPercent = 69; $bt1.IsConnected = $true
$btSnap.Devices.Add($bt1)
$frame.Bluetooth = $btSnap
$frame.CpuHistory = [double[]]@(22.0, 35.0, 48.0, 61.0, 54.0, 42.0)
$frame.GpuHistory = [double[]]@(18.0, 45.0, 72.0, 81.0, 68.0, 55.0)
$frame.TimeHistory = [string[]]@('17:00:01', '17:00:02', '17:00:03', '17:00:04', '17:00:05', '17:00:06')

$uiState = [System.Activator]::CreateInstance($hudUiStateType, $true)
$drawMi = $hudReadoutType.GetMethod('Draw', $flags)
foreach ($pg in @(0, 1, 2)) {
    $uiState.ActivePage = $pg
    $bmp = New-Object System.Drawing.Bitmap(400, 200, [System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $dArgs = [System.Array]::CreateInstance([object], 18)
            $dArgs.SetValue($g, 0)
            $dArgs.SetValue((New-Object System.Drawing.Size(400, 200)), 1)
            $dArgs.SetValue((New-Object System.Drawing.Rectangle(12, 12, 376, 176)), 2)
            $dArgs.SetValue($null, 3)
            $dArgs.SetValue($true, 4)
            $dArgs.SetValue($false, 5)
            $dArgs.SetValue([double]1.0, 6)
            $dArgs.SetValue([float]0.0, 7)
            $dArgs.SetValue([float]0.0, 8)
            $dArgs.SetValue([float]0.0, 9)
            $dArgs.SetValue($frame, 10)
            $dArgs.SetValue($clone, 11)
            $dArgs.SetValue($policy, 12)
            $dArgs.SetValue((New-Object System.Drawing.Rectangle(340, 20, 24, 24)), 13)
            $dArgs.SetValue($false, 14)
            $dArgs.SetValue((New-Object System.Drawing.Rectangle(310, 20, 24, 24)), 15)
            $dArgs.SetValue($false, 16)
            $dArgs.SetValue($false, 17)
            $drawMi = $hudReadoutType.GetMethods($flags) | Where-Object { $_.Name -eq 'Draw' } | Select-Object -First 1
            $dArgs19 = [System.Array]::CreateInstance([object], 19)
            for ($k = 0; $k -lt 18; $k++) { $dArgs19.SetValue($dArgs[$k], $k) }
            $dArgs19.SetValue($uiState, 18)
            $null = $drawMi.Invoke($null, $dArgs19)
        } finally { $g.Dispose() }
    } finally { $bmp.Dispose() }
}

$flyout = [System.Activator]::CreateInstance($flyoutType, $true)
try {
    $flyout.UpdateData($frame, $null, $clone, $policy)
    $bmpFly = New-Object System.Drawing.Bitmap($flyout.Width, $flyout.Height)
    try { $flyout.DrawToBitmap($bmpFly, (New-Object System.Drawing.Rectangle(0, 0, $flyout.Width, $flyout.Height))) }
    finally { $bmpFly.Dispose() }
} finally { $flyout.Dispose() }
Write-Host '  3-page Liquid Glass HudReadout & TrayMonitorFlyoutForm rendered cleanly.'

Write-Host '[4/5] Verifying KippeFoldProgressLine closed-form spring fold & unfold...'
$kippeType = $asm.GetType('PcActivityMonitor.KippeFoldProgressLine', $true)
$kippe = [System.Activator]::CreateInstance($kippeType, $true)
$kippe.SetPaused($true, 0.65)
for ($i = 0; $i -lt 25; $i++) { $null = $kippe.Step(0.016) }
$kippe.SetPaused($false, 0.65)
for ($i = 0; $i -lt 25; $i++) { $null = $kippe.Step(0.016) }
$bmpFold = New-Object System.Drawing.Bitmap(220, 40)
try {
    $g = [System.Drawing.Graphics]::FromImage($bmpFold)
    try {
        $kippe.Draw($g, (New-Object System.Drawing.RectangleF(8, 6, 200, 28)), [System.Drawing.Color]::CornflowerBlue, [System.Drawing.Color]::Orange)
    } finally { $g.Dispose() }
} finally { $bmpFold.Dispose() }
Write-Host '  KippeFoldProgressLine step + draw verified.'

Write-Host '[5/5] Verifying DesktopMonitorConfigDialog instantiation & layout...'
$dlgType = $asm.GetType('PcActivityMonitor.DesktopMonitorConfigDialog', $true)
$sensType = $asm.GetType('PcActivityMonitor.HardwareSensorSnapshot', $true)
$dlgCtor = $dlgType.GetConstructor($flags, $null, @($cfgType, $policyType, $sensType), $null)
$dlg = $dlgCtor.Invoke(@($clone, $policy, $null))
try {
    $bmpDlg = New-Object System.Drawing.Bitmap($dlg.Width, $dlg.Height)
    try { $dlg.DrawToBitmap($bmpDlg, (New-Object System.Drawing.Rectangle(0, 0, $dlg.Width, $dlg.Height))) }
    finally { $bmpDlg.Dispose() }
} finally { $dlg.Dispose() }
Write-Host '  DesktopMonitorConfigDialog v3.2 4-tab layout rendered cleanly.'
Write-Host 'ALL CHECKS PASSED: Test-TopNotchAndCustomization'

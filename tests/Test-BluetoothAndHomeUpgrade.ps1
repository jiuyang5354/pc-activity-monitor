$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $repoRoot 'build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "未找到已编译程序：$exePath，请先运行 build.ps1。"
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)

$btSamplerType = $asm.GetType('PcActivityMonitor.BluetoothBatterySampler', $true)
$btSnapType = $asm.GetType('PcActivityMonitor.BluetoothSnapshot', $true)
$btInfoType = $asm.GetType('PcActivityMonitor.BluetoothPeripheralInfo', $true)
$overviewType = $asm.GetType('PcActivityMonitor.SpatialOverviewView', $true)
$hwViewType = $asm.GetType('PcActivityMonitor.HardwarePowerView', $true)
$activityType = $asm.GetType('PcActivityMonitor.ActivitySnapshot', $true)
$usbSnapType = $asm.GetType('PcActivityMonitor.UsbSnapshot', $true)
$usbPortType = $asm.GetType('PcActivityMonitor.UsbPort', $true)
$sensorSnapType = $asm.GetType('PcActivityMonitor.HardwareSensorSnapshot', $true)
$hwSnapType = $asm.GetType('PcActivityMonitor.SystemHardwareSnapshot', $true)
$catalogType = $asm.GetType('PcActivityMonitor.MonitorMetricCatalog', $true)
$metricIdType = $asm.GetType('PcActivityMonitor.MonitorMetricId', $true)
$severityType = $asm.GetType('PcActivityMonitor.MetricSeverity', $true)
$frameType = $asm.GetType('PcActivityMonitor.MonitorTelemetryFrame', $true)
$policyType = $asm.GetType('PcActivityMonitor.AlertPolicy', $true)
$engineType = $asm.GetType('PcActivityMonitor.AlertEngine', $true)
$themeType = $asm.GetType('PcActivityMonitor.Theme', $true)

$flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

# Ensure Theme is initialized for control painting
$themeInit = $themeType.GetMethod('Apply', $flags)
if ($null -ne $themeInit) {
    $initArgs = [System.Array]::CreateInstance([object], 1)
    $initArgs.SetValue($false, 0)
    $null = $themeInit.Invoke($null, $initArgs)
}

Write-Host '[1/5] Testing live BluetoothBatterySampler.Capture()...'
$captureMi = $btSamplerType.GetMethod('Capture', $flags)
$liveBt = $captureMi.Invoke($null, $null)
if ($null -eq $liveBt) { throw 'BluetoothBatterySampler.Capture() returned null.' }
$liveDevices = $btSnapType.GetField('Devices', $flags).GetValue($liveBt)
Write-Host ("  Live Bluetooth devices discovered: {0}" -f $liveDevices.Count)
foreach ($d in $liveDevices) {
    $dName = $btInfoType.GetField('Name', $flags).GetValue($d)
    $dConn = $btInfoType.GetField('ConnectionType', $flags).GetValue($d)
    $dBat = $btInfoType.GetField('BatteryPercent', $flags).GetValue($d)
    $dChg = $btInfoType.GetField('IsCharging', $flags).GetValue($d)
    $batStr = if ($null -eq $dBat) { 'N/A' } else { "$dBat%" + $(if ($dChg) { ' (charging)' } else { '' }) }
    Write-Host ("    - {0} [{1}] battery={2}" -f $dName, $dConn, $batStr)
}

Write-Host '[2/5] Testing MonitorMetricCatalog & AlertEngine for BtPrimaryBattery...'
function New-BtDevice([string]$key, [string]$name, [string]$connType, $batteryPct, [bool]$charging, [bool]$connected) {
    $obj = [System.Activator]::CreateInstance($btInfoType, $true)
    $btInfoType.GetField('Key', $flags).SetValue($obj, $key)
    $btInfoType.GetField('ContainerId', $flags).SetValue($obj, $key)
    $btInfoType.GetField('Name', $flags).SetValue($obj, $name)
    $btInfoType.GetField('InstanceId', $flags).SetValue($obj, "BTHLE\$key")
    $btInfoType.GetField('ConnectionType', $flags).SetValue($obj, $connType)
    $btInfoType.GetField('BatteryPercent', $flags).SetValue($obj, $batteryPct)
    $btInfoType.GetField('IsCharging', $flags).SetValue($obj, $charging)
    $btInfoType.GetField('IsConnected', $flags).SetValue($obj, $connected)
    return $obj
}

$btSnap = [System.Activator]::CreateInstance($btSnapType, $true)
$btList = $btSnapType.GetField('Devices', $flags).GetValue($btSnap)
$btList.Add((New-BtDevice 'BT:1' 'AirPods Pro' '蓝牙' 85 $false $true))
$btList.Add((New-BtDevice 'BT:2' 'MX Master 3S' '蓝牙 BLE' 15 $false $true))
$btList.Add((New-BtDevice 'BT:3' 'Keychron K2' '蓝牙 BLE' 8 $false $true))
$btList.Add((New-BtDevice 'BT:4' 'WH-1000XM5' '蓝牙' 72 $true $true))

$policy = $policyType.GetMethod('CreateDefault', $flags).Invoke($null, $null)
$frame = [System.Activator]::CreateInstance($frameType, $true)
$frameType.GetField('Bluetooth', $flags).SetValue($frame, $btSnap)

$btMetric = [System.Enum]::Parse($metricIdType, 'BtPrimaryBattery')
$evalMi = $catalogType.GetMethod('Evaluate', $flags)
$evalArgs = [System.Array]::CreateInstance([object], 3)
$evalArgs.SetValue($btMetric, 0)
$evalArgs.SetValue($frame, 1)
$evalArgs.SetValue($policy, 2)
$reading = $evalMi.Invoke($null, $evalArgs)
$readVal = $reading.GetType().GetField('NumericValue', $flags).GetValue($reading)
$readSev = $reading.GetType().GetField('Severity', $flags).GetValue($reading).ToString()
if ($readVal -ne 8) { throw "Expected lowest BT battery 8, got $readVal" }
if ($readSev -ne 'Critical') { throw "Expected Critical severity for 8%, got $readSev" }

$engine = [System.Activator]::CreateInstance($engineType, $true)
$engEval = $engineType.GetMethod('Evaluate', $flags)
$nowUtc = [DateTime]::UtcNow
$fired = $null
for ($s = 0; $s -lt 3; $s++) {
    $ea = [System.Array]::CreateInstance([object], 3)
    $ea.SetValue($frame, 0)
    $ea.SetValue($policy, 1)
    $ea.SetValue($nowUtc.AddSeconds($s * 2), 2)
    $notes = $engEval.Invoke($engine, $ea)
    if ($notes.Count -gt 0) { $fired = $notes[0] }
}
if ($null -eq $fired) { throw 'Expected AlertEngine to fire critical BT battery notification on 3rd sample.' }
$detail = $fired.GetType().GetField('Detail', $flags).GetValue($fired)
if ($detail -notlike '*Keychron K2*') { throw "Expected BT alert detail to mention device name 'Keychron K2', got: $detail" }
Write-Host ("  Critical BT alert fired as expected: {0}" -f $detail)

Write-Host '[3/5] Verifying charging suppression for low Bluetooth battery...'
$btSnapChg = [System.Activator]::CreateInstance($btSnapType, $true)
$btListChg = $btSnapType.GetField('Devices', $flags).GetValue($btSnapChg)
$btListChg.Add((New-BtDevice 'BT:3' 'Keychron K2' '蓝牙 BLE' 6 $true $true))
$frameChg = [System.Activator]::CreateInstance($frameType, $true)
$frameType.GetField('Bluetooth', $flags).SetValue($frameChg, $btSnapChg)

$evalArgsChg = [System.Array]::CreateInstance([object], 3)
$evalArgsChg.SetValue($btMetric, 0)
$evalArgsChg.SetValue($frameChg, 1)
$evalArgsChg.SetValue($policy, 2)
$readingChg = $evalMi.Invoke($null, $evalArgsChg)
$sevChg = $readingChg.GetType().GetField('Severity', $flags).GetValue($readingChg).ToString()
if ($sevChg -ne 'Normal') { throw "Expected Normal severity while charging, got $sevChg" }

$engine2 = [System.Activator]::CreateInstance($engineType, $true)
for ($s = 0; $s -lt 4; $s++) {
    $ea = [System.Array]::CreateInstance([object], 3)
    $ea.SetValue($frameChg, 0)
    $ea.SetValue($policy, 1)
    $ea.SetValue($nowUtc.AddSeconds($s * 2), 2)
    $notesChg = $engEval.Invoke($engine2, $ea)
    if ($notesChg.Count -gt 0) { throw 'AlertEngine should suppress critical BT alert while charging.' }
}
Write-Host '  Charging suppression verified (0 false alerts).'

Write-Host '[4/5] Rendering SpatialOverviewView with dual-hero KPIs + mixed USB/BT cards across 4 widths...'
$act = [System.Activator]::CreateInstance($activityType, $true)
$activityType.GetField('Cpu', $flags).SetValue($act, [double]86.5)
$activityType.GetField('Memory', $flags).SetValue($act, [double]72.4)
$activityType.GetProperty('GpuPercent', $flags).SetValue($act, [double]91.2, $null)
$activityType.GetProperty('HasBattery', $flags).SetValue($act, $true, $null)
$activityType.GetProperty('BatteryPercent', $flags).SetValue($act, 92, $null)
$activityType.GetProperty('BatteryCharging', $flags).SetValue($act, $true, $null)
$activityType.GetField('MemoryUsedBytes', $flags).SetValue($act, [uint64](23L * 1024 * 1024 * 1024))
$activityType.GetField('MemoryTotalBytes', $flags).SetValue($act, [uint64](32L * 1024 * 1024 * 1024))

$usbSnap = [System.Activator]::CreateInstance($usbSnapType, $true)
$usbPorts = $usbSnap.Ports
for ($p = 1; $p -le 4; $p++) {
    $up = [System.Activator]::CreateInstance($usbPortType, $true)
    $up.Key = "USB:1:$p"
    $up.Hub = 'USB 3.2 Root Hub'
    $up.HubIndex = 1
    $up.Number = $p
    $up.Connected = ($p -le 2)
    $up.Status = if ($p -le 2) { '已连接' } else { '空闲' }
    $up.Device = if ($p -eq 1) { 'Samsung T7 SSD' } elseif ($p -eq 2) { 'Logitech Receiver' } else { '' }
    $up.Speed = if ($p -eq 1) { 'SuperSpeedPlus (10G+)' } else { 'High-Speed (480M)' }
    $up.IsTypeC = ($p -eq 1)
    $usbPorts.Add($up)
}

$sens = [System.Activator]::CreateInstance($sensorSnapType, $true)
$sensorSnapType.GetField('CpuFreqGhz', $flags).SetValue($sens, [double]4.65)
$sensorSnapType.GetField('CpuTempC', $flags).SetValue($sens, [double]83.0)
$sensorSnapType.GetField('CpuPowerWatts', $flags).SetValue($sens, [double]42.5)
$sensorSnapType.GetField('GpuName', $flags).SetValue($sens, 'NVIDIA GeForce RTX 3060 Laptop GPU')
$sensorSnapType.GetField('GpuUsagePercent', $flags).SetValue($sens, [double]91.2)
$sensorSnapType.GetField('GpuTempC', $flags).SetValue($sens, [double]89.0)
$sensorSnapType.GetField('GpuPowerWatts', $flags).SetValue($sens, [double]78.4)
$sensorSnapType.GetField('GpuCoreClockMhz', $flags).SetValue($sens, 1740)
$sensorSnapType.GetField('GpuVramUsedBytes', $flags).SetValue($sens, [uint64](5200L * 1024 * 1024))
$sensorSnapType.GetField('GpuVramTotalBytes', $flags).SetValue($sens, [uint64](6144L * 1024 * 1024))
$sensorSnapType.GetField('GpuFanPercent', $flags).SetValue($sens, 64)
$sensorSnapType.GetField('DiskTempC', $flags).SetValue($sens, [double]44.0)
$sensorSnapType.GetField('SystemFanRpm', $flags).SetValue($sens, 2450)
$sensorSnapType.GetField('SourceSummary', $flags).SetValue($sens, 'CPU 频率 + NVML + HWiNFO')

$procListType = [System.Collections.Generic.List`1].MakeGenericType($asm.GetType('PcActivityMonitor.ProcessSample', $true))
$evListType = [System.Collections.Generic.List`1].MakeGenericType($asm.GetType('PcActivityMonitor.TimelineEntry', $true))
$emptyProcs = [System.Activator]::CreateInstance($procListType)
$emptyEvs = [System.Activator]::CreateInstance($evListType)
[double[]]$hist = @(32.0, 48.0, 65.0, 86.5)
[double[]]$gpuHist = @(40.0, 62.0, 79.0, 91.2)
[string[]]$times = @('15:00:01', '15:00:02', '15:00:03', '15:00:04')

$overview = [System.Activator]::CreateInstance($overviewType, $true)
$updateMi = $overviewType.GetMethod('UpdateData', $flags)
try {
    foreach ($w in @(320, 500, 960, 1680)) {
        $overview.Size = New-Object System.Drawing.Size($w, 760)
        $uArgs = [System.Array]::CreateInstance([object], 16)
        $uArgs.SetValue($act, 0)
        $uArgs.SetValue($usbSnap, 1)
        $uArgs.SetValue($emptyProcs, 2)
        $uArgs.SetValue($emptyEvs, 3)
        $uArgs.SetValue($hist, 4)
        $uArgs.SetValue($hist, 5)
        $uArgs.SetValue($hist, 6)
        $uArgs.SetValue($times, 7)
        $uArgs.SetValue([double]2450000.0, 8)
        $uArgs.SetValue([double]320000.0, 9)
        $uArgs.SetValue($hist, 10)
        $uArgs.SetValue($hist, 11)
        $uArgs.SetValue($sens, 12)
        $uArgs.SetValue($btSnap, 13)
        $uArgs.SetValue($policy, 14)
        $uArgs.SetValue($gpuHist, 15)
        $null = $updateMi.Invoke($overview, $uArgs)

        $bmp = New-Object System.Drawing.Bitmap($w, 760)
        try {
            $overview.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $w, 760)))
        }
        finally {
            $bmp.Dispose()
        }
    }
}
finally {
    $overview.Dispose()
}
Write-Host '  SpatialOverviewView rendered cleanly at 320 / 500 / 960 / 1680 px.'

Write-Host '[5/5] Rendering HardwarePowerView with live sensor badges across 3 widths...'
$hwView = [System.Activator]::CreateInstance($hwViewType, $true)
$hwSnap = [System.Activator]::CreateInstance($hwSnapType, $true)
$hwUpdateMi = $hwViewType.GetMethod('UpdateSnapshot', $flags)
try {
    foreach ($w in @(420, 960, 1440)) {
        $hwView.Size = New-Object System.Drawing.Size($w, 720)
        $hArgs = [System.Array]::CreateInstance([object], 8)
        $hArgs.SetValue($hwSnap, 0)
        $hArgs.SetValue([double]86.5, 1)
        $hArgs.SetValue([double]72.4, 2)
        $hArgs.SetValue([uint64](23L * 1024 * 1024 * 1024), 3)
        $hArgs.SetValue([uint64](32L * 1024 * 1024 * 1024), 4)
        $hArgs.SetValue(120, 5)
        $hArgs.SetValue(45, 6)
        $hArgs.SetValue($sens, 7)
        $null = $hwUpdateMi.Invoke($hwView, $hArgs)

        $bmp = New-Object System.Drawing.Bitmap($w, 720)
        try {
            $hwView.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $w, 720)))
        }
        finally {
            $bmp.Dispose()
        }
    }
}
finally {
    $hwView.Dispose()
}
Write-Host '  HardwarePowerView rendered cleanly at 420 / 960 / 1440 px.'
Write-Host 'ALL CHECKS PASSED: Test-BluetoothAndHomeUpgrade'

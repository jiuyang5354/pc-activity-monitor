$ErrorActionPreference = 'Stop'
$exePath = Join-Path $PSScriptRoot '..\build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Kora.exe not found at $exePath. Run build.ps1 first."
}

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$asm = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $exePath).Path)

$sensorSamplerType = $asm.GetType('PcActivityMonitor.HardwareSensorSampler', $true)
$sensorSnapType = $asm.GetType('PcActivityMonitor.HardwareSensorSnapshot', $true)
$frameType = $asm.GetType('PcActivityMonitor.MonitorTelemetryFrame', $true)
$actSnapType = $asm.GetType('PcActivityMonitor.ActivitySnapshot', $true)
$metricIdType = $asm.GetType('PcActivityMonitor.MonitorMetricId', $true)
$severityType = $asm.GetType('PcActivityMonitor.MetricSeverity', $true)
$catalogType = $asm.GetType('PcActivityMonitor.MonitorMetricCatalog', $true)
$policyType = $asm.GetType('PcActivityMonitor.AlertPolicy', $true)
$engineType = $asm.GetType('PcActivityMonitor.AlertEngine', $true)
$displayCfgType = $asm.GetType('PcActivityMonitor.HudDisplayConfig', $true)
$hudReadoutType = $asm.GetType('PcActivityMonitor.HudReadout', $true)

# 1. Live zero-driver hardware sensor probe
$sampler = [Activator]::CreateInstance($sensorSamplerType)
try {
    $live1 = $sampler.Capture([Nullable[double]]25.0)
    Start-Sleep -Milliseconds 120
    $live2 = $sampler.Capture([Nullable[double]]25.0)
    if ($null -eq $live2.CpuFreqGhz -or [double]$live2.CpuFreqGhz -lt 0.3 -or [double]$live2.CpuFreqGhz -gt 12.0) {
        throw "Unexpected CpuFreqGhz reading: $($live2.CpuFreqGhz)"
    }
    Write-Output ("LIVE SENSORS: Sources='$($live2.SourceSummary)' CpuFreq=$($live2.CpuFreqGhz)GHz GpuName='$($live2.GpuName)' GpuTemp=$($live2.GpuTempC)C GpuPower=$($live2.GpuPowerWatts)W GpuFan=$($live2.GpuFanPercent)% DiskTemp=$($live2.DiskTempC)C HwInfo=$($live2.HwInfoActive)")
} finally {
    $sampler.Dispose()
}

# 2. Severity & Threshold Evaluation (Normal / Warning / Critical + LowerIsWorse Battery + Charging suppression)
$policy = $policyType.GetMethod('CreateDefault').Invoke($null, $null)
$idCpu = [Enum]::Parse($metricIdType, 'CpuUsage')
$idGpuTemp = [Enum]::Parse($metricIdType, 'GpuTemp')
$idBattery = [Enum]::Parse($metricIdType, 'Battery')
$sevNormal = [Enum]::Parse($severityType, 'Normal')
$sevWarn = [Enum]::Parse($severityType, 'Warning')
$sevCrit = [Enum]::Parse($severityType, 'Critical')

if ($policy.EvaluateSeverity($idCpu, [Nullable[double]]40.0) -ne $sevNormal) { throw 'CPU 40% should be Normal' }
if ($policy.EvaluateSeverity($idCpu, [Nullable[double]]85.0) -ne $sevWarn) { throw 'CPU 85% should be Warning' }
if ($policy.EvaluateSeverity($idCpu, [Nullable[double]]96.0) -ne $sevCrit) { throw 'CPU 96% should be Critical' }
if ($policy.EvaluateSeverity($idGpuTemp, [Nullable[double]]80.0) -ne $sevWarn) { throw 'GPU 80C should be Warning' }
if ($policy.EvaluateSeverity($idGpuTemp, [Nullable[double]]92.0) -ne $sevCrit) { throw 'GPU 92C should be Critical' }
if ($policy.EvaluateSeverity($idBattery, [Nullable[double]]15.0) -ne $sevWarn) { throw 'Battery 15% should be Warning' }
if ($policy.EvaluateSeverity($idBattery, [Nullable[double]]8.0) -ne $sevCrit) { throw 'Battery 8% should be Critical' }

# Charging battery must suppress low-battery severity in catalog
$actCharging = [Activator]::CreateInstance($actSnapType)
$actCharging.HasBattery = $true
$actCharging.BatteryPercent = 5
$actCharging.BatteryCharging = $true
$frameCharging = [Activator]::CreateInstance($frameType)
$frameCharging.Activity = $actCharging
$batReading = $catalogType.GetMethod('Evaluate').Invoke($null, @($idBattery, $frameCharging, $policy))
if ($batReading.Severity -ne $sevNormal) { throw 'Charging battery at 5% must not trigger alert severity' }

# 3. AlertEngine debounce streak (3 consecutive ticks), cooldown, and PopupEnabled=false toggle
$engine = [Activator]::CreateInstance($engineType)
$hotSensor = [Activator]::CreateInstance($sensorSnapType)
$hotSensor.GpuTempC = 93.0
$hotFrame = [Activator]::CreateInstance($frameType)
$hotFrame.Sensors = $hotSensor
$t0 = [DateTime]::UtcNow

$n1 = $engine.Evaluate($hotFrame, $policy, $t0)
$n2 = $engine.Evaluate($hotFrame, $policy, $t0.AddSeconds(2))
$n3 = $engine.Evaluate($hotFrame, $policy, $t0.AddSeconds(4))
$n4 = $engine.Evaluate($hotFrame, $policy, $t0.AddSeconds(10)) # inside 60s cooldown
$n5 = $engine.Evaluate($hotFrame, $policy, $t0.AddSeconds(70)) # after 60s cooldown

if ($n1.Count -ne 0 -or $n2.Count -ne 0) { throw "Expected 0 alerts on ticks 1-2 (debounce), got $($n1.Count), $($n2.Count)" }
if ($n3.Count -ne 1 -or $n3[0].MetricId -ne $idGpuTemp) { throw "Expected 1 GpuTemp critical alert on tick 3, got $($n3.Count)" }
if ($n4.Count -ne 0) { throw "Expected cooldown suppression on tick 4, got $($n4.Count)" }
if ($n5.Count -ne 1) { throw "Expected alert after cooldown expired on tick 5, got $($n5.Count)" }

# Verify PopupEnabled = false completely suppresses popups
$policy.PopupEnabled = $false
$nMuted = $engine.Evaluate($hotFrame, $policy, $t0.AddSeconds(200))
if ($nMuted.Count -ne 0) { throw 'Expected 0 popups when PopupEnabled=false' }

# 4. Verify HudReadout.Draw with custom configured metrics + critical severity coloring
$cfg = $displayCfgType.GetMethod('CreateDefault').Invoke($null, $null)
$cfg.HudHeroMetric = $idGpuTemp
$cfg.HudSecondaryMetric = [Enum]::Parse($metricIdType, 'CpuFreq')
$hotSensor.CpuFreqGhz = 4.65
$hotSensor.GpuPowerWatts = 142.5
$hotSensor.GpuFanPercent = 64

$bmp = New-Object System.Drawing.Bitmap(420, 160, [System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
try {
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $pillRect = New-Object System.Drawing.Rectangle(24, 16, 356, 112)
        $emptyRect = [System.Drawing.Rectangle]::Empty
        $drawMethod = $hudReadoutType.GetMethod('Draw', [Reflection.BindingFlags]'Public,Static')
        $drawMethod.Invoke($null, @(
            $g, $bmp.Size, $pillRect, $null,
            $true, $false, [double]1.0,
            [single]0, [single]0, [single]0,
            $hotFrame, $cfg, $policy,
            $emptyRect, $false, $emptyRect, $false, $false, $null
        )) | Out-Null
    } finally { $g.Dispose() }
} finally { $bmp.Dispose() }

Write-Output 'PASS: Zero-driver sensors, AlertPolicy/AlertEngine debounce+cooldown+mute, and customized HudReadout verified.'

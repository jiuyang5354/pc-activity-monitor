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
    $a = [System.Array]::CreateInstance([object], 1); $a.SetValue($false, 0)
    $null = $themeApply.Invoke($null, $a)
}

Write-Host '[1/3] Testing Argus-style thermal smoothing + hysteresis alert anti-chatter...'
$policyType = $asm.GetType('PcActivityMonitor.AlertPolicy', $true)
$engineType = $asm.GetType('PcActivityMonitor.AlertEngine', $true)
$metricIdType = $asm.GetType('PcActivityMonitor.MonitorMetricId', $true)

$policy = $policyType.GetMethod('CreateDefault', $flags).Invoke($null, $null)
$policy.TempHysteresisC = 3.0
$gpuTempId = [System.Enum]::Parse($metricIdType, 'GpuTemp')
# Default GpuTemp: Warning=78, Critical=90
$engine = [System.Activator]::CreateInstance($engineType, $true)
$evalSm = $engineType.GetMethod('EvaluateSmoothedSeverity', $flags)

function Eval-Smooth($eng, $mid, [double]$val, $pol) {
    $arr = [System.Array]::CreateInstance([object], 3)
    $arr.SetValue($mid, 0)
    $arr.SetValue([double]$val, 1)
    $arr.SetValue($pol, 2)
    return $evalSm.Invoke($eng, $arr).ToString()
}

# Ramp GPU temp up to 91°C -> Critical
$null = Eval-Smooth $engine $gpuTempId 90.0 $policy
$null = Eval-Smooth $engine $gpuTempId 91.0 $policy
$sCrit = Eval-Smooth $engine $gpuTempId 92.0 $policy
if ($sCrit -ne 'Critical') { throw "Expected Critical at 91°C smoothed, got $sCrit" }

# Small drop to 88.5°C (still above Critical - 3°C = 87°C) -> MUST stay Critical due to hysteresis!
$sHold = Eval-Smooth $engine $gpuTempId 88.0 $policy
if ($sHold -ne 'Critical') { throw "Hysteresis failed: expected Critical hold near 89.5°C, got $sHold" }

# Cool down cleanly below 87°C (3 samples of 82°C -> smoothed 82°C < 87°C) -> steps down to Warning (above 78°C)
$null = Eval-Smooth $engine $gpuTempId 82.0 $policy
$null = Eval-Smooth $engine $gpuTempId 82.0 $policy
$sWarn = Eval-Smooth $engine $gpuTempId 82.0 $policy
if ($sWarn -ne 'Warning') { throw "Expected step-down to Warning at 82°C, got $sWarn" }

# Cool below 75°C (Warning 78 - 3 = 75°C) -> Normal
$null = Eval-Smooth $engine $gpuTempId 70.0 $policy
$null = Eval-Smooth $engine $gpuTempId 70.0 $policy
$sNorm = Eval-Smooth $engine $gpuTempId 70.0 $policy
if ($sNorm -ne 'Normal') { throw "Expected step-down to Normal at 70°C, got $sNorm" }
Write-Host '  Thermal smoothing + 3°C hysteresis verified (Critical -> Hold -> Warning -> Normal).'

Write-Host '[2/3] Testing 49-day ActivityHeatmapControl streak statistics...'
$heatType = $asm.GetType('PcActivityMonitor.ActivityHeatmapControl', $true)
$daySnapType = $asm.GetType('PcActivityMonitor.DailyActivitySnapshot', $true)
$dayListType = [System.Collections.Generic.List`1].MakeGenericType($daySnapType)
$days = [System.Activator]::CreateInstance($dayListType)

$startDay = [DateTime]::Today.AddDays(-48)
for ($i = 0; $i -lt 49; $i++) {
    $d = [System.Activator]::CreateInstance($daySnapType, $true)
    $d.Date = $startDay.AddDays($i)
    # Create a 5-day streak at indices 10..14, and a 3-day current streak at 46..48
    if ($i -ge 10 -and $i -le 14) { $d.ActiveSeconds = 7200.0 }
    elseif ($i -ge 46 -and $i -le 48) { $d.ActiveSeconds = 14400.0 }
    elseif ($i -eq 25) { $d.ActiveSeconds = 1800.0 }
    else { $d.ActiveSeconds = 0.0 }
    $days.Add($d)
}

$compMi = $heatType.GetMethod('ComputeStats', $flags)
$cArr = [System.Array]::CreateInstance([object], 1); $cArr.SetValue($days, 0)
$stats = $compMi.Invoke($null, $cArr)
if ($stats.ActiveDays -ne 9) { throw "Expected ActiveDays=9, got $($stats.ActiveDays)" }
if ($stats.LongestStreak -ne 5) { throw "Expected LongestStreak=5, got $($stats.LongestStreak)" }
if ($stats.CurrentStreak -ne 3) { throw "Expected CurrentStreak=3, got $($stats.CurrentStreak)" }
Write-Host ("  ActivityHeatmapStats exact match: ActiveDays={0}, LongestStreak={1}, CurrentStreak={2}" -f $stats.ActiveDays, $stats.LongestStreak, $stats.CurrentStreak)

Write-Host '[3/3] Rendering ActivityHeatmapControl across widths 420 / 780 / 1200 px...'
$heat = [System.Activator]::CreateInstance($heatType, $true)
try {
    $setMi = $heatType.GetMethod('SetDays', $flags)
    $sArr = [System.Array]::CreateInstance([object], 2)
    $sArr.SetValue($days, 0)
    $sArr.SetValue($false, 1)
    $null = $setMi.Invoke($heat, $sArr)

    foreach ($w in @(420, 780, 1200)) {
        $heat.Size = New-Object System.Drawing.Size($w, 460)
        $bmp = New-Object System.Drawing.Bitmap($w, 460)
        try {
            $heat.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $w, 460)))
        } finally { $bmp.Dispose() }
    }
}
finally {
    $heat.Dispose()
}
Write-Host '  ActivityHeatmapControl rendered cleanly at 420 / 780 / 1200 px.'
Write-Host 'ALL CHECKS PASSED: Test-ActivityHeatmapAndHysteresis'

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $repoRoot 'build\Kora.exe'
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)

# 1. Verify Issue #1: LatticeChrome spotlight & HardwarePowerView stress paint (zero SetClip(GraphicsPath) / GdipGetClip crash)
Write-Host "[1/3] Stress-testing LatticeChrome.DrawCardLight + DrawBorderSpotlight + NaN/edge guards..."
$themeType = $asm.GetType('PcActivityMonitor.Theme', $true)
$latticeType = $asm.GetType('PcActivityMonitor.LatticeChrome', $true)
$spotType = $asm.GetType('PcActivityMonitor.PointerSpotlightTracker', $true)
$drawCardLight = $latticeType.GetMethod('DrawCardLight', [System.Reflection.BindingFlags]'Public,Static')
$drawBorderSpot = $latticeType.GetMethod('DrawBorderSpotlight', [System.Reflection.BindingFlags]'Public,Static')

$bmp = New-Object System.Drawing.Bitmap(640, 420)
$g = [System.Drawing.Graphics]::FromImage($bmp)
foreach ($dark in @($true, $false)) {
    $themeType.GetMethod('ApplyMode').Invoke($null, @($dark))
    $spot = [Activator]::CreateInstance($spotType, $true)
    $xF = $spotType.GetProperty('X')
    $yF = $spotType.GetProperty('Y')
    $aF = $spotType.GetProperty('Alpha')
    # Move spotlight rapidly across all 4 rounded corners + interior + outside + degenerate bounds
    $cardRect = New-Object System.Drawing.Rectangle(40, 40, 420, 260)
    $pts = @(@(40, 40), @(460, 40), @(40, 300), @(460, 300), @(250, 170), @(0, 0), @(500, 320))
    for ($i = 0; $i -lt 80; $i++) {
        $pt = $pts[$i % $pts.Count]
        $spot.OnMove((New-Object System.Drawing.Point([int]$pt[0], [int]$pt[1])))
        $spot.Step([float]0.016) | Out-Null
        $drawCardLight.Invoke($null, @($g, $cardRect, $spot, [System.Drawing.Color]::FromArgb(205, 242, 60), $true, [float]4.0)) | Out-Null
    }
    # Explicitly test NaN & empty path guards on DrawBorderSpotlight
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddRectangle((New-Object System.Drawing.RectangleF(10, 10, 100, 100)))
    $argsArr = [System.Array]::CreateInstance([object], 7)
    $argsArr.SetValue($g, 0); $argsArr.SetValue($p, 1); $argsArr.SetValue([float][double]::NaN, 2)
    $argsArr.SetValue([float]50.0, 3); $argsArr.SetValue([float]120.0, 4)
    $argsArr.SetValue([System.Drawing.Color]::Lime, 5); $argsArr.SetValue([float]1.0, 6)
    $drawBorderSpot.Invoke($null, $argsArr) | Out-Null
    $p.Dispose()
}
$g.Dispose(); $bmp.Dispose()
Write-Host "  LatticeChrome 160-frame corner/NaN spotlight stress test passed cleanly."

# 2. Verify Issue #2: Live HardwareSensorSampler multi-tier CPU/Disk temperature probes
Write-Host "[2/3] Testing upgraded HardwareSensorSampler (zero-admin ACPI thermal + NVMe/SMART + LibreHM/HWiNFO)..."
$samplerType = $asm.GetType('PcActivityMonitor.HardwareSensorSampler', $true)
$sampler = [Activator]::CreateInstance($samplerType, $true)
$snap = $sampler.Capture($null)
$sampler.Dispose()
Write-Host ("  Live Sources='{0}' Admin={1} CpuFreq={2}GHz CpuTemp={3}C Acpi={4} GpuTemp={5}C DiskTemp={6}C" -f `
    $snap.SourceSummary, $snap.RunningAsAdmin, $snap.CpuFreqGhz, $snap.CpuTempC, $snap.AcpiThermalActive, $snap.GpuTempC, $snap.DiskTempC)
if (-not $snap.CpuTempC) {
    Write-Warning "  Note: This host did not expose ACPI thermal zone or bridge; skipping strict CpuTempC non-null assert."
} else {
    if ($snap.CpuTempC -lt 15 -or $snap.CpuTempC -gt 118) {
        throw "CpuTempC out of sane range: $($snap.CpuTempC)"
    }
    Write-Host "  Verified live CpuTempC=$($snap.CpuTempC)C within sane range [15..118]."
}

# 3. Verify Issue #3: CaptureCompatDetector & CaptureCompatMode config policy
Write-Host "[3/3] Testing CaptureCompatDetector & HudDisplayConfig.CaptureCompat..."
$cfgType = $asm.GetType('PcActivityMonitor.HudDisplayConfig', $true)
$modeType = $asm.GetType('PcActivityMonitor.CaptureCompatMode', $true)
$detType = $asm.GetType('PcActivityMonitor.CaptureCompatDetector', $true)
$shouldAvoidM = $detType.GetMethod('ShouldAvoidCaptureExclusion', [System.Reflection.BindingFlags]'Public,Static')

$cfg = $cfgType.GetMethod('CreateDefault').Invoke($null, $null)
$cfg.CaptureCompat = [Enum]::Parse($modeType, 'AlwaysCompatible')
if (-not $shouldAvoidM.Invoke($null, @($cfg))) { throw "AlwaysCompatible must avoid WDA_EXCLUDEFROMCAPTURE" }

$cfg.CaptureCompat = [Enum]::Parse($modeType, 'ForceDx11Refraction')
if ($shouldAvoidM.Invoke($null, @($cfg))) { throw "ForceDx11Refraction must allow native DX11 capture exclusion" }

$clone = $cfg.Clone()
if ($clone.CaptureCompat.ToString() -ne 'ForceDx11Refraction') { throw "CaptureCompat not preserved by Clone()" }

Write-Host "ALL CHECKS PASSED: Test-Issues123Fixes"

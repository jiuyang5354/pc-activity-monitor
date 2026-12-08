$ErrorActionPreference = 'Stop'
$exePath = Join-Path $PSScriptRoot '..\build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Kora.exe not found at $exePath. Run build.ps1 first."
}

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$asm = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $exePath).Path)

# 1. Verify TargetFrameworkAttribute is embedded so .NET 4.x does not fall back to 4.0 quirks mode
$tfAttr = $asm.GetCustomAttributes([System.Runtime.Versioning.TargetFrameworkAttribute], $false) | Select-Object -First 1
if (-not $tfAttr -or $tfAttr.FrameworkName -ne '.NETFramework,Version=v4.5') {
    throw "Expected TargetFrameworkAttribute '.NETFramework,Version=v4.5', got: $($tfAttr.FrameworkName)"
}

# 2. Verify Win32 manifest is embedded in PE binary (Windows 10/11 compatibility GUID + PerMonitorV2)
$rawText = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes((Resolve-Path $exePath).Path))
if ($rawText.IndexOf('8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a', [StringComparison]::OrdinalIgnoreCase) -lt 0) {
    throw 'Embedded Win32 manifest missing Windows 10/11 compatibility GUID.'
}
if ($rawText.IndexOf('PerMonitorV2', [StringComparison]::Ordinal) -lt 0) {
    throw 'Embedded Win32 manifest missing PerMonitorV2 DPI declaration.'
}

# 3. Verify Theme static initialization and font safety
$themeType = $asm.GetType('PcActivityMonitor.Theme', $true)
foreach ($propName in @('FontDisplay', 'FontBody', 'FontMonoHero', 'FontMonoSmall')) {
    $font = $themeType.GetProperty($propName, [Reflection.BindingFlags]'Public,Static').GetValue($null, $null)
    if ($null -eq $font) { throw "Theme.$propName was null." }
}

# 4. Regression test for RuiRuiRui1204 ArgumentOutOfRangeException in SpatialOverviewView.ComputeLayoutPass
#    Reproduces totalPorts > 8 with connectedPorts < 7 across all responsive width tiers + full Paint.
$viewType = $asm.GetType('PcActivityMonitor.SpatialOverviewView', $true)
$usbSnapType = $asm.GetType('PcActivityMonitor.UsbSnapshot', $true)
$usbPortType = $asm.GetType('PcActivityMonitor.UsbPort', $true)
$actSnapType = $asm.GetType('PcActivityMonitor.ActivitySnapshot', $true)
$procType = $asm.GetType('PcActivityMonitor.ProcessSample', $true)
$timelineType = $asm.GetType('PcActivityMonitor.TimelineEntry', $true)

$updateMethod = $viewType.GetMethod('UpdateData', [Reflection.BindingFlags]'Public,Instance')
$slotsField = $viewType.GetField('_slots', [Reflection.BindingFlags]'NonPublic,Instance')

$procListType = [System.Collections.Generic.List`1].MakeGenericType($procType)
$evListType = [System.Collections.Generic.List`1].MakeGenericType($timelineType)

$cases = @(
    @(0, 0),
    @(4, 0), @(4, 2), @(4, 4),
    @(12, 0), @(12, 1), @(12, 2), @(12, 4), @(12, 6), @(12, 7), @(12, 8), @(12, 10),
    @(28, 0), @(28, 3), @(28, 6), @(28, 7), @(28, 9), @(28, 16)
)
$widths = @(320, 500, 960, 1680)

$view = [Activator]::CreateInstance($viewType)
try {
    foreach ($w in $widths) {
        $view.Size = New-Object System.Drawing.Size($w, 760)
        foreach ($pair in $cases) {
            $totalPorts = $pair[0]
            $connectedCount = $pair[1]

            $usb = [Activator]::CreateInstance($usbSnapType)
            $usb.HubCount = [Math]::Max(1, [int][Math]::Ceiling($totalPorts / 8.0))
            for ($p = 0; $p -lt $totalPorts; $p++) {
                $port = [Activator]::CreateInstance($usbPortType)
                $port.Hub = "Root Hub #$(([int]($p / 8)) + 1)"
                $port.HubIndex = ([int]($p / 8)) + 1
                $port.Number = ($p % 8) + 1
                $port.Connected = ($p -lt $connectedCount)
                $port.Status = if ($port.Connected) { 'Connected' } else { 'Empty' }
                $port.Device = if ($port.Connected) { "USB Peripheral #$($p + 1)" } else { '' }
                $port.Speed = if ($port.Connected) { '5 Gbps (SuperSpeed)' } else { '—' }
                $port.HardwareId = "USB\VID_046D&PID_$($p.ToString('X4'))"
                $port.InstanceId = "USB\VID_046D&PID_$($p.ToString('X4'))\INST$p"
                $usb.Ports.Add($port)
            }

            $act = [Activator]::CreateInstance($actSnapType)
            $act.CapturedAt = [DateTime]::Now
            $act.Cpu = 18.5
            $act.Memory = 42.0
            $act.MemoryUsedBytes = [uint64](8GB)
            $act.MemoryTotalBytes = [uint64](16GB)
            $act.Processes = [Activator]::CreateInstance($procListType)

            $procs = [Activator]::CreateInstance($procListType)
            $evs = [Activator]::CreateInstance($evListType)
            $cpuArr = [double[]]@(12.0, 18.5)
            $readArr = [double[]]@(1024.0, 2048.0)
            $writeArr = [double[]]@(512.0, 1024.0)
            $timeArr = [string[]]@('08:00:00', '08:00:02')

            $updateMethod.Invoke($view, @(
                $act, $usb, $procs, $evs,
                $cpuArr, $readArr, $writeArr, $timeArr,
                [double]1048576.0, [double]262144.0,
                [double[]]@(41.0, 42.0), [double[]]@(524288.0, 1048576.0),
                $null, $null, $null, $null
            )) | Out-Null

            $slots = $slotsField.GetValue($view)
            $expectedMore = ($connectedCount -gt 8 -or $totalPorts -gt 8)
            $expectedCards = [Math]::Min($(if ($expectedMore) { 7 } else { 8 }), $connectedCount) + $(if ($expectedMore) { 1 } else { 0 })
            if ($slots.Count -ne $expectedCards) {
                throw "Slot count mismatch for width=$w total=$totalPorts connected=$connectedCount : expected $expectedCards, got $($slots.Count)"
            }
            if ($slots.Count -gt 8) {
                throw "Slot count exceeded 8 ($($slots.Count)) for width=$w total=$totalPorts connected=$connectedCount"
            }

            $bmp = New-Object System.Drawing.Bitmap($w, 420)
            try {
                $view.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $w, 420)))
            } finally {
                $bmp.Dispose()
            }
        }
    }
} finally {
    $view.Dispose()
}

Write-Output "PASS: Verified $($cases.Count * $widths.Count) SpatialOverviewView layout+paint combinations, embedded Win10/11 manifest, TargetFramework v4.5, and safe Theme fonts."

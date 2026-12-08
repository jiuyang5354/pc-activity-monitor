$ErrorActionPreference = 'Stop'
$exePath = Join-Path $PSScriptRoot '..\build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Kora.exe not found at $exePath. Run build.ps1 first."
}

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$asm = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $exePath).Path)
$updType = $asm.GetType('PcActivityMonitor.AutoUpdater', $true)
$prefsType = $asm.GetType('PcActivityMonitor.UpdatePreferences', $true)
$dlgType = $asm.GetType('PcActivityMonitor.UpdateDialog', $true)

# 1. Semantic version comparisons
$cmp = $updType.GetMethod('CompareVersions', [Reflection.BindingFlags]'Public,Static')
if ($cmp.Invoke($null, @('v3.1.0', '3.0.1')) -le 0) { throw 'v3.1.0 should be > 3.0.1' }
if ($cmp.Invoke($null, @('3.0.1', 'v3.0.1')) -ne 0) { throw '3.0.1 should equal v3.0.1' }
if ($cmp.Invoke($null, @('v3.0.10', 'v3.0.2')) -le 0) { throw 'v3.0.10 should be > v3.0.2' }
if ($cmp.Invoke($null, @('3.0.0', '3.0.1')) -ge 0) { throw '3.0.0 should be < 3.0.1' }

# 2. GitHub Release JSON parsing (including digest + body SHA-256 fallback)
$parseJson = $updType.GetMethod('ParseGitHubReleaseJson', [Reflection.BindingFlags]'NonPublic,Static')
$sampleJson = @'
{
  "tag_name": "v3.1.0",
  "name": "Kora v3.1.0 — 任务栏监控条与自动更新",
  "html_url": "https://github.com/jiuyang5354/pc-activity-monitor/releases/tag/v3.1.0",
  "published_at": "2026-12-08T05:00:00Z",
  "body": "## 更新内容\n- **任务栏监控条**：支持 Win10/11\n### SHA-256 校验值\n- Kora-v3.1.0-win-x64.zip: `aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa`",
  "assets": [
    {
      "name": "Kora-v3.1.0-win-x64.zip",
      "size": 456789,
      "browser_download_url": "https://github.com/jiuyang5354/pc-activity-monitor/releases/download/v3.1.0/Kora-v3.1.0-win-x64.zip"
    }
  ]
}
'@
$parsed = $parseJson.Invoke($null, @($sampleJson))
if ($parsed.Version -ne '3.1.0') { throw "Expected Version 3.1.0, got $($parsed.Version)" }
if ($parsed.AssetName -ne 'Kora-v3.1.0-win-x64.zip') { throw "Expected asset zip, got $($parsed.AssetName)" }
if ($parsed.AssetSizeBytes -ne 456789) { throw "Expected size 456789, got $($parsed.AssetSizeBytes)" }
if ($parsed.ExpectedSha256 -ne ('a' * 64)) { throw "Expected body SHA-256 extraction, got '$($parsed.ExpectedSha256)'" }

# 3. SHA-256 computation verification
$tmpFile = Join-Path $env:TEMP 'kora_sha256_test.bin'
[System.IO.File]::WriteAllText($tmpFile, 'kora-update-integrity', (New-Object System.Text.UTF8Encoding($false)))
try {
    $expectedHash = (Get-FileHash -LiteralPath $tmpFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $shaArgs = [System.Array]::CreateInstance([object], 1)
    $shaArgs.SetValue($tmpFile, 0)
    $actualHash = $updType.GetMethod('ComputeFileSha256', [Reflection.BindingFlags]'Public,Static').Invoke($null, $shaArgs)
    if ($actualHash -ne $expectedHash) { throw "SHA-256 mismatch: $actualHash vs $expectedHash" }
} finally {
    Remove-Item -LiteralPath $tmpFile -Force -ErrorAction SilentlyContinue
}

# 4. UpdateDialog rendering in both Announcement and UpdateAvailable modes (without blocking modal loop)
$prefs = [Activator]::CreateInstance($prefsType)
$noop = [Action]{}
foreach ($mode in @($false, $true)) {
    $dlg = [Activator]::CreateInstance($dlgType, @($parsed, $mode, $prefs, $noop))
    try {
        $bmp = New-Object System.Drawing.Bitmap(560, 500)
        try {
            $dlg.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $dlg.Width, $dlg.Height)))
        } finally { $bmp.Dispose() }
    } finally { $dlg.Dispose() }
}

# 5. Live GitHub Releases API check (verifies TLS 1.2 + real JSON payload from jiuyang5354/pc-activity-monitor)
$checkTask = $updType.GetMethod('CheckLatestAsync', [Reflection.BindingFlags]'Public,Static').Invoke($null, $null)
$res = $checkTask.GetAwaiter().GetResult()
if ($res.Success) {
    Write-Output ("LIVE GITHUB CHECK: Success=True Latest=v$($res.LatestRelease.Version) Asset=$($res.LatestRelease.AssetName) HasSha256=$(-not [string]::IsNullOrEmpty($res.LatestRelease.ExpectedSha256))")
} else {
    Write-Output ("LIVE GITHUB CHECK (non-fatal offline/rate-limit): $($res.ErrorMessage)")
}

Write-Output 'PASS: Verified semver comparison, GitHub Release JSON & SHA-256 parsing, file hash check, and UpdateDialog rendering.'

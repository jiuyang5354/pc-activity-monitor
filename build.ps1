$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not [Environment]::Is64BitOperatingSystem) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '.NET Framework 4.x C# compiler was not found.'
}

$wpfDir = Join-Path (Split-Path $compiler) 'WPF'
$uiaProvider = Join-Path $wpfDir 'UIAutomationProvider.dll'
$uiaTypes = Join-Path $wpfDir 'UIAutomationTypes.dll'
$windowsBase = Join-Path $wpfDir 'WindowsBase.dll'

$output = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$binary = Join-Path $output 'Kora.exe'
$iconFile = Join-Path (Join-Path $PSScriptRoot 'assets') 'kora.ico'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName)
$iconArg = @()
if (Test-Path -LiteralPath $iconFile -PathType Leaf) {
    $iconArg = @("/win32icon:$iconFile")
}
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 @iconArg "/out:$binary" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Management.dll `
    "/reference:$uiaProvider" "/reference:$uiaTypes" "/reference:$windowsBase" @sources
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
$legacyExe = Join-Path $output 'PcActivityMonitor.exe'
if (Test-Path -LiteralPath $legacyExe -PathType Leaf) {
    Remove-Item -LiteralPath $legacyExe -Force -ErrorAction SilentlyContinue
}
Write-Output $binary

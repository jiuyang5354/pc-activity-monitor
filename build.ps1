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
$manifestFile = Join-Path (Join-Path $PSScriptRoot 'assets') 'Kora.manifest'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName)
$iconArg = @()
if (Test-Path -LiteralPath $iconFile -PathType Leaf) {
    $iconArg = @("/win32icon:$iconFile")
}
$manifestArg = @()
if (Test-Path -LiteralPath $manifestFile -PathType Leaf) {
    $manifestArg = @("/win32manifest:$manifestFile")
}
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 @iconArg @manifestArg "/out:$binary" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Management.dll `
    /reference:System.IO.Compression.FileSystem.dll `
    "/reference:$uiaProvider" "/reference:$uiaTypes" "/reference:$windowsBase" @sources
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
$legacyExe = Join-Path $output 'PcActivityMonitor.exe'
if (Test-Path -LiteralPath $legacyExe -PathType Leaf) {
    Remove-Item -LiteralPath $legacyExe -Force -ErrorAction SilentlyContinue
}

# The native backdrop is optional. A missing MSVC toolchain leaves Kora on the CPU renderer.
$nativeBuildScript = Join-Path $PSScriptRoot 'native\KoraLiquidGlass\build_native.ps1'
if (Test-Path -LiteralPath $nativeBuildScript -PathType Leaf) {
    & $nativeBuildScript -OutDir $output
}

# Keep the standard installed copy synced so Desktop / Start Menu shortcuts never launch stale builds.
$installedDir = Join-Path $env:LOCALAPPDATA 'Programs\Kora'
if (Test-Path -LiteralPath $installedDir -PathType Container) {
    foreach ($asset in @('Kora.exe', 'KoraLiquidGlassNative.dll', 'Shaders.hlsl')) {
        $srcFile = Join-Path $output $asset
        if (Test-Path -LiteralPath $srcFile -PathType Leaf) {
            try {
                Copy-Item -LiteralPath $srcFile -Destination (Join-Path $installedDir $asset) -Force -ErrorAction Stop
            } catch {
                Write-Warning "Could not sync $asset to $installedDir (close running Kora first): $($_.Exception.Message)"
            }
        }
    }
}
Write-Output $binary

$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not [Environment]::Is64BitOperatingSystem) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '.NET Framework 4.x C# compiler was not found.'
}

# CRITICAL FOR WINDOWS 10 (.NET 4.8.0) COMPATIBILITY:
# On Windows 11 (.NET Framework 4.8.1), Microsoft moved IRawElementProviderSimple and ProviderOptions
# from UIAutomationProvider.dll into UIAutomationTypes.dll (leaving TypeForwardedTo in UIAutomationProvider).
# Compiling against the live 4.8.1 runtime DLLs emits [UIAutomationTypes] TypeRefs that throw
# System.TypeLoadException on Windows 10 22H2 (19045) running .NET 4.8.0!
# Always prefer .NET Framework v4.8 (or earlier 4.x) Reference Assemblies with /nostdlib+ /noconfig
# so TypeRefs stay pinned to UIAutomationProvider (forward-compatible on 4.8.1 AND native on 4.5..4.8.0).
$refRoot = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework'
$refDir = $null
foreach ($ver in @('v4.8', 'v4.7.2', 'v4.7.1', 'v4.7', 'v4.6.2', 'v4.6.1', 'v4.5.2', 'v4.5')) {
    $cand = Join-Path $refRoot $ver
    if ((Test-Path -LiteralPath (Join-Path $cand 'mscorlib.dll') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $cand 'System.Windows.Forms.dll') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $cand 'UIAutomationProvider.dll') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $cand 'UIAutomationTypes.dll') -PathType Leaf)) {
        $refDir = $cand
        break
    }
}

$refArgs = @()
if ($refDir) {
    Write-Host "Using .NET Framework Reference Assemblies: $refDir"
    $refArgs = @(
        '/nostdlib+',
        '/noconfig',
        "/reference:$(Join-Path $refDir 'mscorlib.dll')",
        "/reference:$(Join-Path $refDir 'System.dll')",
        "/reference:$(Join-Path $refDir 'System.Core.dll')",
        "/reference:$(Join-Path $refDir 'Accessibility.dll')",
        "/reference:$(Join-Path $refDir 'System.Windows.Forms.dll')",
        "/reference:$(Join-Path $refDir 'System.Drawing.dll')",
        "/reference:$(Join-Path $refDir 'System.Management.dll')",
        "/reference:$(Join-Path $refDir 'System.IO.Compression.dll')",
        "/reference:$(Join-Path $refDir 'System.IO.Compression.FileSystem.dll')",
        "/reference:$(Join-Path $refDir 'UIAutomationProvider.dll')",
        "/reference:$(Join-Path $refDir 'UIAutomationTypes.dll')",
        "/reference:$(Join-Path $refDir 'WindowsBase.dll')"
    )
} else {
    Write-Warning 'No .NET Framework Reference Assemblies found; falling back to runtime GAC (binaries built on .NET 4.8.1 may fail on Win10 .NET 4.8.0).'
    $wpfDir = Join-Path (Split-Path $compiler) 'WPF'
    $refArgs = @(
        '/reference:System.Windows.Forms.dll',
        '/reference:System.Drawing.dll',
        '/reference:System.Management.dll',
        '/reference:System.IO.Compression.dll',
        '/reference:System.IO.Compression.FileSystem.dll',
        "/reference:$(Join-Path $wpfDir 'UIAutomationProvider.dll')",
        "/reference:$(Join-Path $wpfDir 'UIAutomationTypes.dll')",
        "/reference:$(Join-Path $wpfDir 'WindowsBase.dll')"
    )
}

$output = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$binary = Join-Path $output 'Kora.exe'
$iconFile = Join-Path (Join-Path $PSScriptRoot 'assets') 'kora.ico'
$manifestFile = Join-Path (Join-Path $PSScriptRoot 'assets') 'Kora.manifest'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName)
$iconArg = @()
if (Test-Path -LiteralPath $iconFile -PathType Leaf) {
    $iconArg = @("/win32icon:$iconFile", "/resource:$iconFile,Kora.kora.ico")
}
$manifestArg = @()
if (Test-Path -LiteralPath $manifestFile -PathType Leaf) {
    $manifestArg = @("/win32manifest:$manifestFile")
}
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 @iconArg @manifestArg "/out:$binary" @refArgs @sources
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

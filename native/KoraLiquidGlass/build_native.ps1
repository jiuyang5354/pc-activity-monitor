#
# build_native.ps1
# Builds KoraLiquidGlassNative.dll with the MSVC toolchain (cl.exe) found by
# vswhere/vcvars, then copies it (and its companion Shaders.hlsl) next to
# build/Kora.exe.
#
# This is called from the repo's root build.ps1.
# It fails SOFT: if no MSVC toolchain is found, it prints a warning and exits
# 0 so the main .NET Framework build of Kora.exe is never blocked. In that
# case Kora falls back to the existing CPU-rendered glass automatically
# (HudNativeGlassBackdrop.IsAvailable will be false).
#
param(
    [string]$OutDir = "$PSScriptRoot\..\..\build"
)

$ErrorActionPreference = 'SilentlyContinue'

function Find-VsDevCmd {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * `
            -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
            -property installationPath
        if ($vsPath) {
            $cmd = Join-Path $vsPath "Common7\Tools\VsDevCmd.bat"
            if (Test-Path $cmd) { return $cmd }
        }
    }
    return $null
}

$vsDevCmd = Find-VsDevCmd
if (-not $vsDevCmd) {
    Write-Warning "KoraLiquidGlassNative: no MSVC toolchain found (Visual Studio Build Tools with the 'Desktop development with C++' workload). Skipping native build -- Kora will fall back to the CPU-rendered glass renderer automatically."
    exit 0
}

$src = [System.IO.Path]::GetFullPath($PSScriptRoot)
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$outDll = Join-Path $OutDir "KoraLiquidGlassNative.dll"
$outObj = Join-Path $OutDir "KoraLiquidGlassNative.obj"
$srcCpp = Join-Path $src "KoraLiquidGlassNative.cpp"

Write-Host "Building KoraLiquidGlassNative.dll ..."

$prevEnv = @{}
foreach ($entry in [Environment]::GetEnvironmentVariables('Process').GetEnumerator()) {
    $prevEnv[[string]$entry.Key] = [string]$entry.Value
}

$exitCode = 1
try {
    $envLines = & cmd.exe /d /s /c "`"$vsDevCmd`" -no_logo -arch=x64 >nul && set"
    foreach ($line in $envLines) {
        $eq = $line.IndexOf('=')
        if ($eq -gt 0) {
            [Environment]::SetEnvironmentVariable($line.Substring(0, $eq), $line.Substring($eq + 1), 'Process')
        }
    }

    & cl.exe /nologo /utf-8 /LD /EHsc /std:c++17 /O2 /DNDEBUG `
        $srcCpp `
        "/Fo:$outObj" `
        "/Fe:$outDll" `
        /link d3d11.lib dxgi.lib dcomp.lib d3dcompiler.lib dwmapi.lib user32.lib ole32.lib
    $exitCode = $LASTEXITCODE
} finally {
    foreach ($entry in [Environment]::GetEnvironmentVariables('Process').GetEnumerator()) {
        $key = [string]$entry.Key
        if (-not $prevEnv.ContainsKey($key)) {
            [Environment]::SetEnvironmentVariable($key, $null, 'Process')
        }
    }
    foreach ($kv in $prevEnv.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, 'Process')
    }
    foreach ($intermediate in @('KoraLiquidGlassNative.obj', 'KoraLiquidGlassNative.exp', 'KoraLiquidGlassNative.lib')) {
        Remove-Item -LiteralPath (Join-Path $OutDir $intermediate) -Force -ErrorAction SilentlyContinue
    }
}

if ($exitCode -ne 0 -or -not (Test-Path $outDll)) {
    Write-Warning "KoraLiquidGlassNative: native build failed (exit $exitCode). Kora will fall back to the CPU-rendered glass renderer automatically."
    exit 0
}

Copy-Item -Path (Join-Path $src "Shaders.hlsl") -Destination $OutDir -Force
Write-Host "KoraLiquidGlassNative.dll + Shaders.hlsl -> $OutDir"
exit 0

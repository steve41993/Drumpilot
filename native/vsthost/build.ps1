# Builds vsthost.dll (#110) and copies it to src/Drumpilot.Audio/Native. Needs Visual Studio 2022 (or its Build Tools) with the C++
# workload and Git. Fetches the VST 3 SDK (MIT) unless -Sdk points at a checkout with its base, pluginterfaces, public.sdk and cmake
# submodules.
param(
    [string]$Sdk = "",
    [string]$Tag = "v3.8.1_build_84"
)
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "drumpilot-vsthost"
if (-not $Sdk) {
    $Sdk = Join-Path $work "vst3sdk"
    if (-not (Test-Path $Sdk)) {
        git clone --depth 1 --branch $Tag https://github.com/steinbergmedia/vst3sdk.git $Sdk
        git -C $Sdk submodule update --init --depth 1 base pluginterfaces public.sdk cmake
    }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$cmakeBin = Join-Path $vs "Common7\IDE\CommonExtensions\Microsoft\CMake"
$build = Join-Path $work "build"
$script = @"
call "$vs\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
set PATH=$cmakeBin\CMake\bin;$cmakeBin\Ninja;%PATH%
cmake -S "$here" -B "$build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DVST3_SDK="$($Sdk -replace '\\','/')" || exit /b 1
cmake --build "$build" --target vsthost || exit /b 1
"@
$cmd = Join-Path $work "build.cmd"
New-Item -ItemType Directory -Force $work | Out-Null
Set-Content -Path $cmd -Value $script -Encoding ascii
$ErrorActionPreference = "Continue" # the compiler's warnings go to stderr
cmd /c $cmd
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$ErrorActionPreference = "Stop"
Copy-Item (Join-Path $build "vsthost.dll") (Join-Path $here "..\..\src\Drumpilot.Audio\Native\vsthost.dll") -Force
Write-Host "vsthost.dll copied to src/Drumpilot.Audio/Native"

# Builds the 64-bit client with CMake + Ninja inside a Visual Studio x64 developer shell.
#   .\Client\build.ps1                      # clang-cl Release build: build\clang-x64\bin\TClient.exe
#   .\Client\build.ps1 -Deploy              # also copies TClient.exe into Game\
#   .\Client\build.ps1 -Preset msvc-x64     # MSVC build into build\msvc-x64\bin\
#   .\Client\build.ps1 -Target TCMLParser  # the UI script compiler: build\clang-x64\bin\TCMLParser.exe
#   .\Client\build.ps1 -KeepGoing           # builds every file it can: all the errors
param(
    [string]$Preset = "clang-x64",
    [string]$Target = "all",
    [switch]$Deploy,
    [switch]$Clean,
    [switch]$KeepGoing
)
$ErrorActionPreference = "Stop"

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "Visual Studio with the C++ x86/x64 tools was not found." }

# Enter the x64 developer environment (cl, rc, link, INCLUDE/LIB, cmake, ninja).
# VsDevCmd itself calls vswhere, so it must be on PATH.
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
Import-Module "$vs\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments "-arch=x64 -host_arch=x64" | Out-Null
# clang-cl / lld-link for the clang presets.
$llvm = "$vs\VC\Tools\Llvm\x64\bin"
if (Test-Path $llvm) { $env:PATH = "$llvm;$env:PATH" }

Push-Location $PSScriptRoot
try {
    $binaryDir = Join-Path $PSScriptRoot "..\build\$Preset"
    if ($Clean -and (Test-Path $binaryDir)) { Remove-Item -Recurse -Force $binaryDir }

    $deployFlag = if ($Deploy) { "ON" } else { "OFF" }
    cmake --preset $Preset "-DTCLIENT_DEPLOY_TO_GAME=$deployFlag"
    if ($LASTEXITCODE) { throw "CMake configure failed." }
    if ($KeepGoing) { cmake --build --preset $Preset --target $Target -- -k 0 } else { cmake --build --preset $Preset --target $Target }
    if ($LASTEXITCODE) { throw "Build failed." }
} finally {
    Pop-Location
}

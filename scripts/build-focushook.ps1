$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcHook = Join-Path $repoRoot "src\DualPlay.FocusHook\DualPlayFocusHook.cpp"
$srcInjX86 = Join-Path $repoRoot "src\DualPlay.FocusHook\DualPlayInjectorX86.cpp"
$outDir = Join-Path $repoRoot "src\DualPlay.FocusHook\bin"
$outDll64 = Join-Path $outDir "DualPlay.FocusHook.dll"
$outDll86 = Join-Path $outDir "DualPlay.FocusHook.x86.dll"
$outInj86 = Join-Path $outDir "DualPlay.Injector.x86.exe"

if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

& g++ -shared -O2 -Wall -Wextra -std=c++17 -fno-exceptions -fno-rtti -static-libgcc "-Wl,--kill-at" -o $outDll64 $srcHook -luser32 -lkernel32
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar DualPlay.FocusHook.dll (x64)"
}

$zigExe = (Get-Command zig -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $zigExe) {
    $candidate = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Filter "zig.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($candidate) { $zigExe = $candidate.FullName }
}
if (-not $zigExe -and (Test-Path "$env:LOCALAPPDATA\Microsoft\WinGet\Links\zig.exe")) {
    $zigExe = "$env:LOCALAPPDATA\Microsoft\WinGet\Links\zig.exe"
}
if (-not $zigExe) {
    throw "Compilador Zig não encontrado. Execute: winget install --id zig.zig --exact"
}

if (-not $env:ZIG_GLOBAL_CACHE_DIR) { $env:ZIG_GLOBAL_CACHE_DIR = Join-Path $env:TEMP "zig-cache" }
if (-not $env:ZIG_LOCAL_CACHE_DIR) { $env:ZIG_LOCAL_CACHE_DIR = Join-Path $env:TEMP "zig-local" }

& $zigExe c++ -target x86-windows-gnu -shared -O2 -Wall -Wextra -std=c++17 -fno-exceptions -fno-rtti -o $outDll86 $srcHook -luser32 -lkernel32
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar DualPlay.FocusHook.x86.dll (x86)"
}

& $zigExe c++ -target x86-windows-gnu -O2 -Wall -Wextra -std=c++17 -fno-exceptions -fno-rtti -municode "-Wl,--subsystem,windows" -o $outInj86 $srcInjX86 -lkernel32 -ladvapi32 -lshell32
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar DualPlay.Injector.x86.exe (x86)"
}

Write-Host "Compilados: $outDll64, $outDll86, $outInj86"
& objdump -p $outDll64 | Select-String "DLL Name"
& objdump -p $outDll86 | Select-String "DLL Name"

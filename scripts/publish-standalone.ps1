$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $repoRoot "publish\DualPlay-win-x64"
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$env:DOTNET_CLI_HOME = Join-Path $env:TEMP "dotnet-cli-home"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_NOLOGO = "1"

& (Join-Path $PSScriptRoot "build-focushook.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar DualPlay.FocusHook.dll"
}

Get-Process -Name "DualPlay.UI", "DualPlay.Service" -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($publishDir, [System.StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

$projects = @(
    "src\DualPlay.Setup\DualPlay.Setup.csproj",
    "src\DualPlay.Service\DualPlay.Service.csproj",
    "src\DualPlay.UI\DualPlay.UI.csproj"
)

foreach ($proj in $projects) {
    $fullProj = Join-Path $repoRoot $proj
    & $dotnet publish $fullProj `
        --no-restore `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:UseSharedCompilation=false `
        -m:1 `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao publicar $proj"
    }
}

$startBat = @"
@echo off
cd /d "%~dp0"
start "" "%~dp0DualPlay.UI.exe"
"@
Set-Content -Path (Join-Path $publishDir "Iniciar-DualPlay.bat") -Value $startBat -Encoding ASCII

$installPs1 = @'
$ErrorActionPreference = "Continue"
Write-Host "=== DualPlay Setup (Instalando drivers e registrando servico) ===" -ForegroundColor Cyan
& "$PSScriptRoot\DualPlay.Setup.exe" --install-missing
Write-Host "`n--- Registrando DualPlayService ---" -ForegroundColor Cyan
& "$PSScriptRoot\DualPlay.Setup.exe" --register-service "$PSScriptRoot\DualPlay.Service.exe"
Write-Host "`n--- Status Final ---" -ForegroundColor Cyan
& "$PSScriptRoot\DualPlay.Setup.exe" --check
Read-Host "`nConcluido! Pressione Enter para fechar"
'@
Set-Content -Path (Join-Path $publishDir "Instalar-Drivers.ps1") -Value $installPs1 -Encoding UTF8

$installBat = @"
@echo off
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -Wait -WorkingDirectory '%~dp0' -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','.\Instalar-Drivers.ps1'"
"@
Set-Content -Path (Join-Path $publishDir "Instalar-Drivers-Admin.bat") -Value $installBat -Encoding ASCII

Write-Host "Pacote standalone gerado com sucesso em: $publishDir"

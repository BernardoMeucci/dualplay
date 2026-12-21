param(
    [ValidateSet("Register", "Unregister")]
    [string]$Action = "Register"
)

$ErrorActionPreference = "Stop"
$setupExe = Join-Path $PSScriptRoot "..\src\DualPlay.Setup\bin\Release\net8.0-windows\DualPlay.Setup.exe"
$serviceExe = Join-Path $PSScriptRoot "..\src\DualPlay.Service\bin\Release\net8.0-windows\DualPlay.Service.exe"

if (-not (Test-Path $setupExe)) {
    throw "Execute scripts/build-all.ps1 em modo Release antes de registrar o serviço."
}

if ($Action -eq "Register") {
    & $setupExe --register-service $serviceExe
} else {
    & $setupExe --unregister-service
}

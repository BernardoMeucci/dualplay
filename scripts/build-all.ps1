$ErrorActionPreference = "Stop"
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

& $dotnet restore "$PSScriptRoot\..\DualPlay.sln"
& $dotnet build "$PSScriptRoot\..\DualPlay.sln" --no-restore --configuration Release

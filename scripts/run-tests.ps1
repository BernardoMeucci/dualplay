$ErrorActionPreference = "Stop"
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

& $dotnet test "$PSScriptRoot\..\DualPlay.sln" --configuration Release --verbosity normal

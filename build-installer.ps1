# Builds MonitorDeckSetup.exe: a single installer file that contains the whole app.
# Usage (from this folder):  powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
if (Test-Path $artifacts) { Remove-Item -Recurse -Force $artifacts }

$common = @(
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-nologo',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=none'
)

Write-Host 'Publishing the app...' -ForegroundColor Cyan
dotnet publish "$root\src\MonitorDeck\MonitorDeck.csproj" @common -o "$artifacts\app"
if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }

Write-Host 'Building the installer...' -ForegroundColor Cyan
dotnet publish "$root\src\MonitorDeck.Setup\MonitorDeck.Setup.csproj" @common "-p:PayloadPath=$artifacts\app\MonitorDeck.exe" -o "$artifacts\setup"
if ($LASTEXITCODE -ne 0) { throw 'Installer publish failed.' }

Copy-Item "$artifacts\setup\MonitorDeckSetup.exe" "$root\MonitorDeckSetup.exe" -Force
$size = [math]::Round((Get-Item "$root\MonitorDeckSetup.exe").Length / 1MB, 1)
Write-Host "Done: $root\MonitorDeckSetup.exe ($size MB)" -ForegroundColor Green

# Builds DevHub.exe into artifacts\app. The result runs on any 64-bit Windows 10 or 11 PC.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'artifacts\app'

dotnet publish (Join-Path $root 'src\DevHub.App') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Start it once to prove that the packaged file opens.
$app = Start-Process (Join-Path $out 'DevHub.exe') -PassThru
$opened = $false
foreach ($i in 1..60) {
    Start-Sleep -Milliseconds 500
    $app.Refresh()
    if ($app.HasExited) { break }
    if ($app.MainWindowTitle -eq 'Digital Random | DevHub') { $opened = $true; break }
}
if (-not $app.HasExited) { Stop-Process -Id $app.Id }
if (-not $opened) { Write-Error 'DevHub.exe did not open its window.' }
Write-Host "DevHub.exe opened. It is in $out"

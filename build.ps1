# Builds PrismKeys.exe, a single file that needs no .NET install.
param([string]$Destination = (Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Destination 'PrismKeys.exe'
$old = "$exe.old"
if (Test-Path $old) { Remove-Item $old -ErrorAction SilentlyContinue -Confirm:$false }
$running = [bool](Get-Process PrismKeys -ErrorAction Ignore | Where-Object Path -eq $exe)
if ($running) { Rename-Item $exe (Split-Path $old -Leaf) } # a running exe can be renamed but not replaced; the app deletes it later
dotnet publish (Join-Path $PSScriptRoot 'src\PrismKeys\PrismKeys.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o $Destination
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Write-Host "Done: $exe"
if ($running) { Write-Host 'The old version is still running: exit it from the tray icon, then start the new one.' }

# Builds PrismKeys.exe, a single file that needs no .NET install.
# -Restart: when the destination's copy is running, exit it once the new one is built and start the new one.
param([string]$Destination = (Join-Path $PSScriptRoot 'dist'), [switch]$Restart)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Destination 'PrismKeys.exe'
$old = "$exe.old"
if (Test-Path $old) { Remove-Item $old -ErrorAction SilentlyContinue -Confirm:$false }
$running = @(Get-Process PrismKeys -ErrorAction Ignore | Where-Object Path -eq $exe)
if ($running) { Rename-Item $exe (Split-Path $old -Leaf) } # a running exe can be renamed but not replaced; the app deletes it later
dotnet publish (Join-Path $PSScriptRoot 'src\PrismKeys\PrismKeys.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o $Destination
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Write-Host "Done: $exe"
if ($Restart) {
    if ($running) {
        # Ask it to exit as from the tray: it saves and lets the keyboard go back to its own effect
        $request = $null
        if ([Threading.EventWaitHandle]::TryOpenExisting('PrismKeys-exit', [ref]$request)) { [void]$request.Set(); $request.Dispose() }
        foreach ($p in $running) {
            if (-not $p.WaitForExit(10000)) { Write-Host "Version $($p.Id) did not exit by itself; stopping it."; $p | Stop-Process -Force }
        }
    }
    Start-Process explorer.exe "`"$exe`"" # through Explorer, so it runs like one started by hand
    Write-Host 'Started the new version.'
}
elseif ($running) { Write-Host 'The old version is still running: exit it from the tray icon, then start the new one.' }

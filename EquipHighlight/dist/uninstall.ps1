# Uninstall EquipHighlight, restore original exe.
param([string]$GamePath)
$ErrorActionPreference = 'Stop'
if (-not $GamePath) {
    $GamePath = Read-Host 'Enter game folder'
}
$exe  = Join-Path $GamePath 'LanRen2.exe'
$orig = Join-Path $GamePath 'LanRen2.dll'
$running = Get-Process -Name 'LanRen2' -ErrorAction SilentlyContinue
if ($running) { throw 'game is running, please exit it first' }
if (Test-Path $orig) {
    Remove-Item -LiteralPath $exe -Force
    Rename-Item -LiteralPath $orig -NewName 'LanRen2.exe'
    Write-Host 'uninstalled OK'
} else {
    Write-Host 'not installed (LanRen2.dll not found)'
}

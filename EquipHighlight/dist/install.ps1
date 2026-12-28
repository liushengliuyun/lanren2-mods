# Install EquipHighlight from the Release zip (player version).
param([string]$GamePath)
$ErrorActionPreference = 'Stop'
if (-not $GamePath) {
    $GamePath = Read-Host 'Enter game folder (e.g. E:\SteamLibrary\steamapps\common\lan ren xiu xian zhuan 2)'
}
if (-not (Test-Path (Join-Path $GamePath 'LanRen2.exe'))) {
    throw "LanRen2.exe not found in: $GamePath"
}
$exe  = Join-Path $GamePath 'LanRen2.exe'
$orig = Join-Path $GamePath 'LanRen2.dll'
$running = Get-Process -Name 'LanRen2' -ErrorAction SilentlyContinue
if ($running) { throw 'game is running, please exit it first' }
if (Test-Path $orig) {
    Write-Host 'already installed? LanRen2.dll exists, skip rename'
} else {
    Rename-Item -LiteralPath $exe -NewName 'LanRen2.dll'
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'EquipHighlight.exe') -Destination $exe -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '0Harmony.dll') -Destination (Join-Path $GamePath '0Harmony.dll') -Force
Write-Host 'installed OK - launch game via Steam as usual'

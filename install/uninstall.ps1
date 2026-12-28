# Uninstall EquipHighlight: remove launcher, restore original exe and config.
$ErrorActionPreference = 'Stop'
$base = 'E:\SteamLibrary\steamapps\common'
$game = Join-Path $base '懒人修仙传2'
$exe = Join-Path $game 'LanRen2.exe'
$orig = Join-Path $game 'LanRen2.dll'

if (Test-Path $orig) {
    Remove-Item -LiteralPath $exe -Force
    Rename-Item -LiteralPath $orig -NewName 'LanRen2.exe'
}

$bak = Join-Path $game 'LanRen2.exe.config.bak'
if (Test-Path $bak) {
    Copy-Item -LiteralPath $bak -Destination (Join-Path $game 'LanRen2.exe.config') -Force
    Remove-Item -LiteralPath $bak -Force
}

Remove-Item (Join-Path $game 'EquipHighlight.dll') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $game 'EquipHighlight.log') -ErrorAction SilentlyContinue
Write-Host 'uninstalled OK'

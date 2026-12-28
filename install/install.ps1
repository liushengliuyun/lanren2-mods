﻿# Install EquipHighlight launcher: rename original exe once, deploy launcher as LanRen2.exe.
$ErrorActionPreference = 'Stop'
$game = 'E:\SteamLibrary\steamapps\common\懒人修仙传2'
$repo = Split-Path -Parent $PSScriptRoot

$exe = Join-Path $game 'LanRen2.exe'
$orig = Join-Path $game 'LanRen2.dll'

# 1) rename original exe once (keep as LanRen2.game.exe)
if (-not (Test-Path $orig)) {
    if (Test-Path (Join-Path $game 'LanRen2.game.exe')) { Rename-Item -LiteralPath (Join-Path $game 'LanRen2.game.exe') -NewName 'LanRen2.dll' }
    elseif (Test-Path $exe) { Rename-Item -LiteralPath $exe -NewName 'LanRen2.dll' }
    else { throw 'LanRen2.exe not found in game folder' }
}

# 2) deploy launcher as LanRen2.exe
$launcher = Join-Path $repo 'EquipHighlight\bin\Release\EquipHighlight.exe'
if (-not (Test-Path $launcher)) { throw 'launcher not built: ' + $launcher }
Copy-Item -LiteralPath $launcher -Destination $exe -Force
Get-ChildItem -LiteralPath (Join-Path $repo 'EquipHighlight\bin\Release') -Filter '*.dll' |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $game -Force }

# 3) restore original config (config-injection proved useless; keep settings intact)
$cfg = Join-Path $game 'LanRen2.exe.config'
if (Test-Path "$cfg.bak") { Copy-Item -LiteralPath "$cfg.bak" -Destination $cfg -Force }

# 4) clean up dead artifacts from the abandoned config-injection attempt
Remove-Item (Join-Path $game 'EquipHighlight.dll') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $game 'EquipHighlight.log') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $game 'Harness.exe') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $game 'Harness.exe.config') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $game 'harness_main.txt') -Force -ErrorAction SilentlyContinue

Write-Host 'installed OK (launcher mode)'

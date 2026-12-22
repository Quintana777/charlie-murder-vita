# Charlie Murder Vita rebuild: Windows half of the build (FNA.dll, assembly closure, P/Invoke list), then the WSL half.
# Usage: powershell -File build.ps1   (final version; $env:CM_EDITION='dev' first for the measuring copy)
$ErrorActionPreference = 'Stop'
$P = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)   # holds the repository and herramientas\dotnet
$R = "$P\reconstruccion"
$H = "$P\herramientas"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_ROOT = "$H\dotnet"
$out = "$R\out"
New-Item -ItemType Directory -Force "$out\managed" | Out-Null

Write-Host '== 0. FNA.dll (FNA 26.12 + the rebuild''s changes)'
& "$H\dotnet\dotnet.exe" build "$R\FNA\FNA.Core.csproj" -c Release -o "$out\managed" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'FNA build failed' }

# The game's own managed files come from the player's Steam copy (CM_STEAM_DIR): local only, never published.
# CharlieMurder.exe goes through GamePatch, FNA.Steamworks.dll is used as it is, and Steamworks.NET.dll (which
# needs the Steam client) is replaced by tools\SteamStub, our offline stand-in. out\gamein gathers the three.
# CM_GAME_SRC=juego_local builds from the original community port's files instead (the older way, kept for comparison).
if (-not $env:CM_STEAM_DIR) { $env:CM_STEAM_DIR = 'D:\SteamLibrary\steamapps\common\Charlie Murder' }
$gin = "$out\gamein"
Remove-Item -Recurse -Force $gin -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $gin | Out-Null
if ($env:CM_GAME_SRC -eq 'juego_local') {
    foreach ($f in 'CharlieMurder.exe', 'FNA.Steamworks.dll') { Copy-Item "$R\juego_local\$f" $gin }
} else {
    foreach ($f in 'CharlieMurder.exe', 'FNA.Steamworks.dll') {
        if (-not (Test-Path "$env:CM_STEAM_DIR\$f")) { throw "missing $env:CM_STEAM_DIR\$f (set CM_STEAM_DIR to the game's Steam folder)" }
        Copy-Item "$env:CM_STEAM_DIR\$f" $gin
    }
    & "$H\dotnet\dotnet.exe" build "$R\tools\SteamStub\SteamStub.csproj" -c Release -o "$R\tools\SteamStub\bin" -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'SteamStub build failed' }
    Copy-Item "$R\tools\SteamStub\bin\Steamworks.NET.dll" $gin
}

Write-Host '== 0a. GamePatch: game methods the Vita does not need, emptied (out\game\CharlieMurder.exe; CM_GAMEPATCH=off skips)'
New-Item -ItemType Directory -Force "$out\game" | Out-Null
Remove-Item "$out\game\CharlieMurder.exe" -ErrorAction SilentlyContinue
if ($env:CM_GAMEPATCH -ne 'off') {
    if ($true) {   # always: incremental, and a stale GamePatch.exe once hid a compile error
        & "$H\dotnet\dotnet.exe" build "$R\tools\GamePatch\GamePatch.csproj" -c Release -o "$R\tools\GamePatch\bin" -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'GamePatch build failed' }
    }
    # CM_EDITION=dev: the measuring copy (CMRB00002) also gets the CALLPROF timing in the game's main loop
    if ($env:CM_EDITION -eq 'dev') { $env:CM_CALLPROF_PATCH = '1' } else { Remove-Item Env:CM_CALLPROF_PATCH -ErrorAction SilentlyContinue }
    & "$R\tools\GamePatch\bin\GamePatch.exe" "$gin\CharlieMurder.exe" "$out\game\CharlieMurder.exe"
    if ($LASTEXITCODE -ne 0) { throw 'GamePatch failed' }
}

Write-Host '== 0b. assembly closure and P/Invoke list'
$tool = "$R\tools\AsmInfo\bin\AsmInfo.exe"
$pack = '\\wsl.localhost\Ubuntu' + (((wsl -e sh -c 'echo $HOME') | Out-String).Trim() -replace '/', '\') + '\cm-work\packs\mono.linux-arm.8.0.31\runtimes\linux-arm'
$ErrorActionPreference = 'Continue'   # the tool lists unresolvable .NET Framework facade references on stderr (not needed)
$files = & $tool closure "$out\managed;$gin;$pack\lib\net8.0;$pack\native" "$gin\CharlieMurder.exe" 2>$null
$ErrorActionPreference = 'Stop'
$files | ForEach-Object { Split-Path $_ -Leaf } | Out-File -Encoding ascii "$out\closure.txt"
& $tool pinvokes @files | Out-File -Encoding ascii "$out\pinvokes.txt"
Write-Host ("   {0} assemblies, {1} P/Invokes" -f $files.Count, (Get-Content "$out\pinvokes.txt").Count)

Write-Host '== WSL half'
# CM_LLVM (thumb|arm|off) passes through to the WSL half; LLVM thumb is the default since session 14 (25.4 vs 17.4 fps in a game)
if (-not $env:CM_LLVM) { $env:CM_LLVM = 'thumb' }
if ($env:CM_LLVM -eq 'off') { Remove-Item Env:CM_LLVM; $env:WSLENV = 'CM_EDITION' } else { $env:WSLENV = 'CM_LLVM:CM_EDITION' }
wsl -e bash ((wsl -e wslpath -a "$R\build\cm_build.sh") | Out-String).Trim()
if ($LASTEXITCODE -ne 0) { throw 'WSL build failed' }

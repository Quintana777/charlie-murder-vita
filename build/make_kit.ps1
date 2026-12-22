# Charlie Murder Vita rebuild: the installer kit players download (out\kit\CharlieMurderVita, and a zip of it).
# It holds only the project's own work and open-source parts: the game itself comes from each player's Steam copy,
# which kit\instalar.bat turns into the vpk on their PC. Steps: final build from the Steam files (unless -NoBuild),
# the Windows tools (GamePatch, xnbtex: framework-dependent, they need the .NET 8 Runtime), prebuilt/ (WSL,
# make_kit_prebuilt.sh), the scripts and documents, then a check that no game file slipped in.
# Usage: powershell -File make_kit.ps1 [-NoBuild] [-NoZip]
param([switch]$NoBuild, [switch]$NoZip)
$ErrorActionPreference = 'Stop'
$P = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)   # holds the repository and herramientas\dotnet
$R = "$P\reconstruccion"
$H = "$P\herramientas"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_ROOT = "$H\dotnet"
$kit = "$R\out\kit\CharlieMurderVita"

if (-not $NoBuild) {
    Remove-Item Env:CM_EDITION, Env:CM_GAME_SRC -ErrorAction SilentlyContinue
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$R\build\build.ps1"
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
    'final' | Out-File -Encoding ascii "$R\out\kit_edition.txt"
}

Remove-Item -Recurse -Force $kit -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$kit\herramientas" | Out-Null

Write-Host '== Windows tools'
& "$H\dotnet\dotnet.exe" build "$R\tools\xnbtex\xnbtex.csproj" -c Release -o "$R\tools\xnbtex\bin\kit" -nologo -v q -p:RollForward=Major
if ($LASTEXITCODE -ne 0) { throw 'xnbtex build failed' }
foreach ($f in 'GamePatch.exe', 'GamePatch.dll', 'GamePatch.runtimeconfig.json', 'GamePatch.deps.json', 'Mono.Cecil.dll') { Copy-Item "$R\tools\GamePatch\bin\$f" "$kit\herramientas\" }
foreach ($f in 'xnbtex.exe', 'xnbtex.dll', 'xnbtex.runtimeconfig.json', 'xnbtex.deps.json') { Copy-Item "$R\tools\xnbtex\bin\kit\$f" "$kit\herramientas\" }

Write-Host '== prebuilt (WSL)'
$kitWsl = (wsl -e wslpath -a "$kit").Trim()
wsl -e bash ((wsl -e wslpath -a "$R\build\make_kit_prebuilt.sh") | Out-String).Trim() "$kitWsl"
if ($LASTEXITCODE -ne 0) { throw 'prebuilt failed' }

Write-Host '== scripts and documents'
foreach ($f in 'instalar.bat', 'instalar.ps1', 'achievements.ps1', 'vpk.sh', 'LEEME.md', 'README.md', 'THIRD_PARTY.md') {
    if (Test-Path "$R\kit\$f") { Copy-Item "$R\kit\$f" "$kit\" }
}
if (Test-Path "$R\LICENSE") { Copy-Item "$R\LICENSE" "$kit\" }
# vpk.sh must keep LF line endings for bash
$sh = [IO.File]::ReadAllText("$kit\vpk.sh").Replace("`r`n", "`n"); [IO.File]::WriteAllText("$kit\vpk.sh", $sh)

Write-Host '== no game files in the kit'
# every file of the Steam copy, by content: none may be in the kit (the game's managed files, textures, audio...)
$steam = 'D:\SteamLibrary\steamapps\common\Charlie Murder'
$gameHashes = @{}
Get-ChildItem $steam -Recurse -File | Where-Object { $_.Length -lt 64MB } | ForEach-Object { $gameHashes[(Get-FileHash $_.FullName -Algorithm SHA256).Hash] = $_.Name }
foreach ($f in "$R\juego_local\CharlieMurder.exe", "$R\juego_local\FNA.Steamworks.dll", "$R\out\game\CharlieMurder.exe") {
    if (Test-Path $f) { $gameHashes[(Get-FileHash $f -Algorithm SHA256).Hash] = Split-Path $f -Leaf }
}
$bad = Get-ChildItem $kit -Recurse -File | Where-Object {
    $_.Extension -in '.xnb', '.xwb', '.xsb', '.xgs', '.pak', '.rgba' -or $_.Name -in 'CharlieMurder.exe', 'FNA.Steamworks.dll', 'achievement_text.txt' -or
    $gameHashes.ContainsKey((Get-FileHash $_.FullName -Algorithm SHA256).Hash)
}
if ($bad) { $bad | ForEach-Object { Write-Host "   GAME FILE: $($_.FullName)" }; throw 'the kit contains game files' }
# the achievements' official text must not be in our compiled FNA.dll either
$fna = [IO.File]::ReadAllText("$kit\prebuilt\bcl\FNA.dll", [Text.Encoding]::Unicode)
if ($fna.Contains('I CAN SAVE THE WORLD')) { throw 'FNA.dll still carries the achievement names' }
# nor paths of the machine that built it (user name, folders)
$leak = Get-ChildItem $kit -Recurse -File | Where-Object { $b = [IO.File]::ReadAllBytes($_.FullName); $s = [Text.Encoding]::ASCII.GetString($b); $s.Contains($env:USERNAME) -or $s.Contains($P) -or $s.Contains('/home/' + ((wsl -e whoami) | Out-String).Trim()) }
if ($leak) { $leak | ForEach-Object { Write-Host "   PATH LEAK: $($_.FullName)" }; throw 'the kit contains build-machine paths' }
$mb = [math]::Round(((Get-ChildItem $kit -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB)
Write-Host "   clean: $((Get-ChildItem $kit -Recurse -File).Count) files, $mb MB"

if (-not $NoZip) {
    $zip = "$R\out\kit\CharlieMurderVita-kit.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path $kit -DestinationPath $zip -CompressionLevel Optimal
    Write-Host "   $zip  $([math]::Round((Get-Item $zip).Length / 1MB)) MB"
}

# Charlie Murder for PS Vita: builds the vpk from the player's own Steam copy of the game (MIT, see LICENSE).
# Windows half: finds the game, patches its exe (GamePatch), packs its textures for the Vita (xnbtex), makes the
# achievements' text and icons, then hands over to the WSL half (vpk.sh), which compiles the game's code for the Vita
# and links it with the prebuilt engine. Nothing of the game leaves the player's PC.
# Usage: instalar.bat [-Steam "<folder of Charlie Murder>"] [-Keep]
param([string]$Steam, [switch]$Keep)
$ErrorActionPreference = 'Stop'
$K = $PSScriptRoot
$work = Join-Path $K 'trabajo'
$outDir = Join-Path $K 'salida'
$t0 = Get-Date

function Say($es, $en) { Write-Host ""; Write-Host "== $es / $en" -ForegroundColor Cyan }
function Fail($es, $en) { Write-Host ""; Write-Host "ERROR: $es" -ForegroundColor Red; Write-Host "       $en" -ForegroundColor Red; exit 1 }
function Run($exe) { & $exe @args; if ($LASTEXITCODE -ne 0) { Fail "fallo: $exe" "failed: $exe" } }

foreach ($f in 'herramientas\GamePatch.dll', 'herramientas\xnbtex.dll', 'prebuilt\closure.txt', 'vpk.sh') {
    if (-not (Test-Path (Join-Path $K $f))) { Fail "falta ${f}: descomprime el kit completo" "missing ${f}: extract the whole kit" }
}

Say 'Buscando el juego' 'Looking for the game'
function Find-Game {
    $roots = @()
    try { $roots += (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath -replace '/', '\' } catch { }
    foreach ($r in @($roots)) {
        $vdf = "$r\steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) { $roots += (Select-String -Path $vdf -Pattern '"path"\s+"(.+)"' | ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' }) }
    }
    foreach ($r in $roots) { $g = "$r\steamapps\common\Charlie Murder"; if (Test-Path "$g\CharlieMurder.exe") { return $g } }
    return $null
}
if (-not $Steam) { $Steam = Find-Game }
if (-not $Steam -or -not (Test-Path "$Steam\CharlieMurder.exe") -or -not (Test-Path "$Steam\Content")) {
    Fail 'no encuentro Charlie Murder de Steam. Instálalo, o indica la carpeta: instalar.bat -Steam "D:\...\Charlie Murder"' `
         'Charlie Murder (Steam) not found. Install it, or give its folder: instalar.bat -Steam "D:\...\Charlie Murder"'
}
Write-Host "   $Steam"
$want = (Get-Content (Join-Path $K 'prebuilt\game_sha256.txt') -ErrorAction SilentlyContinue) -split '\s+' | Select-Object -First 1
$have = (Get-FileHash "$Steam\CharlieMurder.exe" -Algorithm SHA256).Hash
if ($want -and $want -ne $have) { Write-Host '   aviso: tu CharlieMurder.exe no es la versión con la que se probó el kit; se intenta igual' -ForegroundColor Yellow }

Say 'Comprobando requisitos' 'Checking requirements'
$rt = & dotnet --list-runtimes 2>$null | Select-String 'Microsoft\.NETCore\.App 8\.'
if (-not $rt) {
    Fail 'falta .NET 8 Runtime (gratis, de Microsoft): https://dotnet.microsoft.com/download/dotnet/8.0 (".NET Runtime", x64)' `
         '.NET 8 Runtime is missing (free, from Microsoft): https://dotnet.microsoft.com/download/dotnet/8.0 (".NET Runtime", x64)'
}
wsl -e true 2>$null
if ($LASTEXITCODE -ne 0) { Fail 'falta WSL con Ubuntu. En PowerShell como administrador: wsl --install, reinicia y vuelve a empezar' 'WSL with Ubuntu is missing. In an administrator PowerShell: wsl --install, restart, run this again' }
$kitWsl = (wsl -e wslpath -a "$K").Trim()
wsl -e bash "$kitWsl/vpk.sh" --check
if ($LASTEXITCODE -eq 3) {
    Write-Host ''
    Write-Host 'Falta VitaSDK en WSL (~1 GB, gratis y oficial: github.com/vitasdk). / VitaSDK is missing in WSL (~1 GB, free, official).'
    $a = Read-Host '¿Instalarlo ahora en ~/vitasdk? / Install it now in ~/vitasdk? (s/n, y/n)'
    if ($a -notmatch '^[sSyY]') { Fail 'sin VitaSDK no se puede crear el vpk' 'the vpk cannot be built without VitaSDK' }
    wsl -e bash "$kitWsl/vpk.sh" --install-vitasdk
    if ($LASTEXITCODE -ne 0) { Fail 'no se pudo instalar VitaSDK' 'VitaSDK could not be installed' }
} elseif ($LASTEXITCODE -ne 0) { Fail 'WSL no está listo (mira el mensaje de arriba)' 'WSL is not ready (see the message above)' }

Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\gamein", "$work\vpkfiles", $outDir | Out-Null

Say '1/5 Parcheando el código del juego' '1/5 Patching the game code'
Copy-Item "$Steam\FNA.Steamworks.dll" "$work\gamein\"
Run dotnet (Join-Path $K 'herramientas\GamePatch.dll') "$Steam\CharlieMurder.exe" "$work\gamein\CharlieMurder.exe"

Say '2/5 Preparando las texturas para la Vita (varios minutos)' '2/5 Preparing the textures for the Vita (several minutes)'
$x = Join-Path $K 'herramientas\xnbtex.dll'
Run dotnet $x --decompress "$Steam\Content" "$work\c_plain"
Run dotnet $x --half "$work\c_plain" "$work\c_half" 1024
Remove-Item -Recurse -Force "$work\c_plain"
Run dotnet $x --fit "$work\c_half" "$work\c_fit" 1.25
Remove-Item -Recurse -Force "$work\c_half"
Run dotnet $x --lz4 "$work\c_fit" "$work\c_lz4"
Remove-Item -Recurse -Force "$work\c_fit"
Run dotnet $x --pack "$work\c_lz4" "$work\vpkfiles\content.pak" 'content/'
Remove-Item -Recurse -Force "$work\c_lz4"

Say '3/5 Logros: nombres e iconos de Steam' '3/5 Achievements: names and icons from Steam'
& (Join-Path $K 'achievements.ps1') -OutDir "$work\vpkfiles"
Remove-Item -Recurse -Force "$work\vpkfiles\icons_jpg" -ErrorAction SilentlyContinue

Say '4/5 Compilando el juego para la Vita (unos minutos)' '4/5 Compiling the game for the Vita (a few minutes)'
$workWsl = (wsl -e wslpath -a "$work").Trim()
$outWsl = (wsl -e wslpath -a "$outDir").Trim()
wsl -e bash "$kitWsl/vpk.sh" "$workWsl" "$outWsl/CharlieMurder.vpk"
if ($LASTEXITCODE -ne 0) { Fail 'falló la compilación (mira el mensaje de arriba)' 'the build failed (see the message above)' }

Say '5/5 Carpeta para la memoria de la Vita' '5/5 Folder for the Vita memory card'
# The game reads its sounds, music and other data files from ux0:data/cmport/game; the textures are in the vpk.
$dst = "$outDir\ux0\data\cmport\game"
Remove-Item -Recurse -Force "$outDir\ux0" -ErrorAction SilentlyContinue
$skip = @('x86', 'x64')
Get-ChildItem $Steam -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($Steam.Length + 1)
    ($skip -notcontains $rel.Split('\')[0]) -and $_.Extension -ne '.xnb'
} | ForEach-Object {
    $rel = $_.FullName.Substring($Steam.Length + 1)
    $to = Join-Path $dst $rel
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    Copy-Item $_.FullName $to
}
New-Item -ItemType Directory -Force "$outDir\ux0\data\cmrebuild" | Out-Null
if (-not $Keep) { Remove-Item -Recurse -Force $work }

$mb = [math]::Round(((Get-ChildItem $dst -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB)
Write-Host ''
Write-Host "Listo en $([math]::Round(((Get-Date) - $t0).TotalMinutes)) min. / Done." -ForegroundColor Green
Write-Host "  salida\CharlieMurder.vpk  -> instálalo con VitaShell / install it with VitaShell"
Write-Host "  salida\ux0\  ($mb MB)     -> cópialo a la raíz de ux0: / copy it to the root of ux0:"
Write-Host "  Necesitas ur0:data/libshacccg.suprx (ver LEEME.md) / You need ur0:data/libshacccg.suprx (see README.md)"

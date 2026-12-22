# Charlie Murder Vita rebuild, installer: the achievements screen's text and icons, made on the player's PC.
# The game has only internal ids for its 30 achievements; the names, descriptions and icons are Steam's. Steam keeps them
# in its stats schema (<Steam>\appcache\stats\UserGameStatsSchema_405290.bin, present once the game has been run from
# Steam), and the icons on its image server. Writes, into <OutDir>:
#   achievement_text.txt    one "NAME<tab>DESCRIPTION" line per achievement, in the game's order (UTF-8)
#   achievement_icons.rgba  512x512 RGBA, no header: icon 2*id unlocked, 2*id+1 locked, 64x64, 8 per row
# Nothing is fatal: without the schema the game shows numbered names, without the icons plain squares.
# Usage: achievements.ps1 -OutDir <dir> [-NoIcons]
param([Parameter(Mandatory)] [string]$OutDir, [switch]$NoIcons)
$ErrorActionPreference = 'Stop'

function Read-KeyValues([byte[]]$d, [ref]$p) {
    $o = @{}
    while ($true) {
        $t = $d[$p.Value]; $p.Value++
        if ($t -eq 8) { return $o }
        $e = [Array]::IndexOf($d, [byte]0, $p.Value)
        $k = [Text.Encoding]::UTF8.GetString($d, $p.Value, $e - $p.Value); $p.Value = $e + 1
        switch ($t) {
            0 { $v = Read-KeyValues $d $p }
            1 { $e = [Array]::IndexOf($d, [byte]0, $p.Value); $v = [Text.Encoding]::UTF8.GetString($d, $p.Value, $e - $p.Value); $p.Value = $e + 1 }
            { $_ -in 2, 4, 6 } { $v = [BitConverter]::ToInt32($d, $p.Value); $p.Value += 4 }
            3 { $v = [BitConverter]::ToSingle($d, $p.Value); $p.Value += 4 }
            7 { $v = [BitConverter]::ToUInt64($d, $p.Value); $p.Value += 8 }
            default { throw "KeyValues type $t" }
        }
        $o[$k] = $v
    }
}

function Get-English($x) { if ($x -is [hashtable]) { $x['english'] } else { $x } }

function Find-Achievements($o, $list) {
    # stats -> <n> -> bits -> <n> -> { name, display { name, desc, icon, icon_gray } }, in the game's order
    foreach ($k in ($o.Keys | Sort-Object { [int]($_ -as [int]) })) {
        $v = $o[$k]
        if ($v -isnot [hashtable]) { continue }
        if ($v.ContainsKey('display') -and $v.ContainsKey('name')) {
            $dd = $v['display']
            $list.Add([pscustomobject]@{ Name = (Get-English $dd['name']); Desc = (Get-English $dd['desc']); Icon = $dd['icon']; Gray = $dd['icon_gray'] })
        } else { Find-Achievements $v $list }
    }
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$steam = $null
try { $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath -replace '/', '\' } catch { }
$schema = if ($steam) { "$steam\appcache\stats\UserGameStatsSchema_405290.bin" } else { $null }
if (-not $schema -or -not (Test-Path $schema)) {
    Write-Host '   Steam stats schema not found (run the game once from Steam): achievements will have numbered names'
    return
}
$bytes = [IO.File]::ReadAllBytes($schema)
$pos = 0
$root = Read-KeyValues $bytes ([ref]$pos)
$list = New-Object System.Collections.Generic.List[object]
Find-Achievements $root $list
if ($list.Count -ne 30) { Write-Host "   expected 30 achievements in the schema, found $($list.Count): skipped"; return }
$lines = $list | ForEach-Object { ($_.Name -replace '\s+', ' ') + "`t" + ($_.Desc -replace '\s+', ' ') }
[IO.File]::WriteAllLines("$OutDir\achievement_text.txt", [string[]]$lines, (New-Object Text.UTF8Encoding $false))
Write-Host '   achievement_text.txt: 30 achievements'
if ($NoIcons) { return }

Add-Type -AssemblyName System.Drawing
$base = 'https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/405290/'
$jpgDir = Join-Path $OutDir 'icons_jpg'
New-Item -ItemType Directory -Force $jpgDir | Out-Null
$atlas = New-Object byte[] (512 * 512 * 4)
try {
    for ($id = 0; $id -lt 30; $id++) {
        foreach ($k in 0, 1) {
            $name = if ($k -eq 0) { $list[$id].Icon } else { $list[$id].Gray }
            if ($name -notmatch '^[0-9a-f]+\.jpg$') { throw "unexpected icon name $name" }
            $jpg = Join-Path $jpgDir $name
            if (-not (Test-Path $jpg)) { Invoke-WebRequest -UseBasicParsing -Uri ($base + $name) -OutFile $jpg }
            $img = [System.Drawing.Bitmap]::FromFile($jpg)
            try {
                $bmp = New-Object System.Drawing.Bitmap 64, 64, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
                $g = [System.Drawing.Graphics]::FromImage($bmp)
                $g.InterpolationMode = 'HighQualityBicubic'
                $g.DrawImage($img, 0, 0, 64, 64)
                $g.Dispose()
                $idx = 2 * $id + $k; $ox = ($idx % 8) * 64; $oy = [math]::Floor($idx / 8) * 64
                $r = New-Object System.Drawing.Rectangle 0, 0, 64, 64
                $bd = $bmp.LockBits($r, 'ReadOnly', ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb))
                $row = New-Object byte[] 256
                for ($y = 0; $y -lt 64; $y++) {
                    [Runtime.InteropServices.Marshal]::Copy([IntPtr]($bd.Scan0.ToInt64() + $y * $bd.Stride), $row, 0, 256)
                    $o = (($oy + $y) * 512 + $ox) * 4
                    for ($x = 0; $x -lt 256; $x += 4) {   # BGRA -> RGBA, opaque
                        $atlas[$o + $x] = $row[$x + 2]; $atlas[$o + $x + 1] = $row[$x + 1]; $atlas[$o + $x + 2] = $row[$x]; $atlas[$o + $x + 3] = 255
                    }
                }
                $bmp.UnlockBits($bd); $bmp.Dispose()
            } finally { $img.Dispose() }
        }
    }
    [IO.File]::WriteAllBytes("$OutDir\achievement_icons.rgba", $atlas)
    Write-Host '   achievement_icons.rgba: 60 icons from Steam'
} catch {
    Write-Host "   achievement icons skipped ($($_.Exception.Message)): plain squares instead"
}

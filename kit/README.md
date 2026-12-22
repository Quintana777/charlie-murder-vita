# Charlie Murder for PS Vita

Charlie Murder on the PS Vita at a steady 30 fps, without overclocking. The kit **does not include the game**: it builds
the vpk on your PC from **your own Steam copy**. Nothing of the game is downloaded or shared. (Spanish: `LEEME.md`.)

## Requirements

- Charlie Murder bought on Steam and installed on your PC. Start it once from Steam so the achievement names are there.
- Windows 10 or 11 with **WSL and Ubuntu**. If you don't have them, run `wsl --install` in an administrator PowerShell
  and restart.
- **.NET 8 Runtime** (free, from Microsoft): https://dotnet.microsoft.com/download/dotnet/8.0
- About 6 GB free during the install, and an internet connection the first time. The installer downloads VitaSDK from
  github.com/vitasdk (it asks first) and the achievement icons from Steam.
- A PS Vita with HENkaku/Ensō, VitaShell, and the file `ur0:data/libshacccg.suprx`. The **ShaRKF00D** app extracts
  that file on the Vita itself.

## Install

1. Extract the kit to a folder.
2. Run `instalar.bat`. It finds the game on its own. If it doesn't, run
   `instalar.bat -Steam "D:\SteamLibrary\steamapps\common\Charlie Murder"`.
   It takes 10 to 30 minutes depending on the PC (7 on the test PC), plus the VitaSDK download the first time.
3. When it finishes, the `salida` folder contains:
   - `CharlieMurder.vpk`: copy it to the Vita and install it with VitaShell.
   - `ux0\`: copy its `data` folder to the root of `ux0:` (about 790 MB of the game's sound and data).
4. Start **Charlie Murder** on the Vita.

## Good to know

- Saves go to `ux0:data/cmrebuild/save`. Achievements are kept in `ux0:data/cmrebuild/achievements.txt` and shown in
  the game's achievements menu.
- In Settings, the **TRIGGERS** row puts L2/R2 on the front or the rear touch panel.
- There is no online play and no Steam achievements.

## How it works

`instalar.bat` patches the game's exe for the Vita (`GamePatch`), repacks its textures to fit the Vita's memory
(`xnbtex`), and makes the achievements' text and icons. In WSL, `vpk.sh` then compiles the game's .NET code to ARM with
Mono's AOT compiler and links it with the engine, which comes precompiled in `prebuilt/`. The project's source code is
in the repository: `FNA/` (the engine), `native/` (the Vita host), `tools/` and `build/`.

## Licence and credits

Our code is MIT (`LICENSE`). FNA stays Ms-PL. The other parts and the credits are in `THIRD_PARTY.md`.
Charlie Murder is © Ska Studios. This project is not affiliated with Ska Studios.

# Charlie Murder for PS Vita

A rebuild of Charlie Murder for the PS Vita that runs at a steady 30 fps without overclocking: the game's own .NET code
compiled ahead of time to ARM (Mono full AOT through LLVM) on FNA, FNA3D over vitaGL, FAudio and SDL3.

**No game files are included or distributed.** You need your own copy of Charlie Murder on Steam. The installer kit
builds the vpk on your PC from it.

## Play it

Download the kit (`CharlieMurderVita-kit.zip`) from **Releases**. Then follow `README.md` in the kit (Spanish:
`LEEME.md`), which is the same as [kit/README.md](kit/README.md). In short, you need Windows with WSL, the .NET 8 Runtime,
and a Vita with HENkaku/Ensō and `ur0:data/libshacccg.suprx`. You run `instalar.bat`, then install the vpk and copy one
folder to `ux0:`.

## What is in this repository

| Folder | Contents |
|---|---|
| `FNA/` | FNA 26.12 with the Vita changes (graphics memory, texture loading, achievements screen, safe saves...). Ms-PL |
| `native/` | the Vita host: starts Mono, OpenGL/vitaGL glue, input, saves, threads |
| `tools/GamePatch` | patches the game's exe on the player's PC (Mono.Cecil): Vita settings, achievements, no online play |
| `tools/SteamStub` | an offline stand-in for Steamworks.NET (the Vita has no Steam) |
| `tools/xnbtex` | repacks the game's textures to fit the Vita's graphics memory |
| `kit/` | the installer players run |
| `build/` | the project's own build (runtime, natives, AOT, link) and `make_kit.ps1`, which makes the kit |

Building from source needs the Shepherd Mono runtime for the Vita, its LLVM AOT cross compiler and VitaSDK. The scripts
in `build/` show each step. They expect those tools in `~/cm-work` inside WSL.

## About the code

Most of this project's code and scripts were written with an AI assistant (Claude), directed and tested on real hardware
by the project's author. FNA asks that AI-generated code not be contributed to FNA itself, so the changes in `FNA/` are
for this port only and are not offered upstream. Please report problems with this port here, not to the FNA project.

## Licence

Our code is MIT ([LICENSE](LICENSE)). `FNA/` stays under the Ms-PL. The other parts are listed in
[kit/THIRD_PARTY.md](kit/THIRD_PARTY.md). Charlie Murder is © Ska Studios. This project is not affiliated with Ska
Studios.

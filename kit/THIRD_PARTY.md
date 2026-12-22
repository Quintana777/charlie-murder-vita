# Third-party software / Software de terceros

The kit's `prebuilt/` folder and the vpk it builds contain these open-source parts, each under its own licence.
The game itself (code, art, sound, text) is **not** included: it comes from your own Steam copy.

| Part | Use | Licence |
|---|---|---|
| [FNA](https://github.com/FNA-XNA/FNA) (modified, source in `FNA/`) | XNA 4.0 reimplementation the game runs on | Microsoft Public License (Ms-PL) |
| [FNA3D](https://github.com/FNA-XNA/FNA3D), MojoShader | graphics | zlib |
| [FAudio](https://github.com/FNA-XNA/FAudio) | audio (XACT) | zlib |
| [SDL3](https://github.com/libsdl-org/SDL) | input, audio output, window | zlib |
| [.NET runtime / Mono](https://github.com/dotnet/runtime) (BCL, AOT compiler) | runs the game's .NET code | MIT |
| [LLVM](https://llvm.org) (opt, llc, libc++) | Mono's AOT backend | Apache-2.0 with LLVM exception |
| Shepherd (Mono on PS Vita) | the Vita port of the Mono runtime and its LLVM patches | MIT |
| [vitaGL](https://github.com/Rinnegatamante/vitaGL) (patched build) | OpenGL on the Vita's GXM | LGPL-3.0 |
| [Mono.Cecil](https://github.com/jbevain/cecil) | GamePatch (patches the game's exe on your PC) | MIT |

**vitaGL (LGPL-3.0):** the vpk links vitaGL statically. The kit ships every other object file and the link
script (`vpk.sh`), so you can relink the vpk against your own build of vitaGL: replace `prebuilt/lib/libvitaGL.a`
and run `instalar.bat` again.

VitaSDK (toolchain and the packages vitaShaRK, SceShaccCgExt, libmathneon, taiHEN stubs) is not part of the kit: the
installer installs it with VitaSDK's own tools from github.com/vitasdk, under their licences.

## Credits / Créditos

- **Ska Studios** made Charlie Murder.
- **The original community PS Vita port** of Charlie Murder showed it could run on the Vita and chose the settings this
  rebuild keeps (touch-trigger row in Settings, bloom at a quarter size, DualShock button icons). This project redoes
  those changes on the Steam exe and does not use any of that port's files.
- Ethan Lee and the FNA contributors; the Mono/.NET, LLVM, SDL, vitaGL (Rinnegatamante), VitaSDK and Shepherd projects.

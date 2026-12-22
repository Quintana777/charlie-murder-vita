#!/bin/bash
# Charlie Murder Vita rebuild: the kit's prebuilt/ folder, from the last FINAL build (build.ps1 from the Steam files).
# Usage: make_kit_prebuilt.sh <kit dir>     (run by make_kit.ps1)
# prebuilt/ holds only the project's own work and open-source parts, never anything of the game:
#   bcl/        the managed set minus the game's two assemblies (Mono's BCL, our FNA.dll, our Steamworks.NET stand-in)
#   aot/        those assemblies compiled for the Vita (.link.o + -llvm.o, as cm_build.sh step 6 links them)
#   obj/        the host (native/*.c) and the generated tables, compiled for the final edition
#   lib/        Mono runtime, System.Native shim, FNA3D, MojoShader, FAudio, SDL3 and our vitaGL (the player's VitaSDK
#               adds vitashark, SceShaccCgExt, mathneon and the taiHEN stubs, from its own package manager)
#   toolchain/  Mono's AOT cross compiler for the Vita and its LLVM opt/llc, with the libc++ they load
#   sce_sys/    LiveArea art drawn by make_livearea.py (no game art)
set -euo pipefail
KIT="$1"; P="$KIT/prebuilt"
CW=$HOME/cm-work; W=$CW/cmb; OBJ=$CW/obj; RT=$OBJ/vita-runtime; VITASDK=$HOME/vitasdk
PR="$(cd "$(dirname "$0")/.." && pwd)"
[ -f "$PR/out/gamein/Steamworks.NET.dll" ] || { echo "the last build did not use the Steam files + SteamStub"; exit 1; }
[ "$(tr -d '\r\n' < "$PR/out/kit_edition.txt" 2>/dev/null)" = final ] || { echo "run make_kit.ps1 (it builds the final edition first)"; exit 1; }
rm -rf "$P"; mkdir -p "$P"/{bcl,aot,obj,lib,toolchain/bin,toolchain/llvm-bin,toolchain/lib,sce_sys}

GAME=(CharlieMurder FNA.Steamworks)
tr -d '\r' < "$PR/out/closure.txt" > "$P/closure.txt"
while read -r f; do
  case "$f" in CharlieMurder.exe|FNA.Steamworks.dll) continue ;; esac
  cp "$W/bcl/$f" "$P/bcl/"
done < "$P/closure.txt"

# the AOT modules in cm_build.sh's order (cm_tables.o registers them in that order)
sed -n 's/^\s*"\(.*\)",$/\1/p' "$W/obj/cm_tables.c" > "$P/aot_modules.txt"
while read -r a; do
  case " ${GAME[*]} " in *" $a "*) continue ;; esac
  cp "$W/aot/$a.link.o" "$W/aot/$a-llvm.o" "$P/aot/"
done < "$P/aot_modules.txt"

for c in cm_host cm_vita_gl cm_vita_input cm_selftest cm_save cm_threads cm_lz4 cm_tables; do cp "$W/obj/$c.o" "$P/obj/"; done
cp "$W/obj/libSystem.Native.vita.a" "$P/lib/"
cp "$OBJ/vita-runtime-ehvfp/libmonosgen-2.0.a" "$P/lib/"
cp "$RT"/mono/mini/libmono-component-{marshal-ilgen-static,debugger-stub-static,hot_reload-stub-static,diagnostics_tracing-stub-static}.a "$P/lib/"
cp "$OBJ/FNA3D/libFNA3D.a" "$OBJ/FNA3D/libmojoshader.a" "$OBJ/FAudio/libFAudio.a" "$CW/vgl/libvitaGL.a" "$P/lib/"
cp "$VITASDK/arm-vita-eabi/lib/libSDL3.a" "$P/lib/"   # the SDL3 FNA3D and FAudio were built against (zlib); the other VitaSDK packages come from vdpm

XL=$OBJ/cross-vita-llvm/out
cp "$XL/bin/mono-aot-cross" "$P/toolchain/bin/"
cp "$XL/llvm-bin/opt" "$XL/llvm-bin/llc" "$P/toolchain/llvm-bin/"
cp -L "$CW/llvm/sdk/lib/libc++.so.1" "$CW/llvm/sdk/lib/libc++abi.so.1" "$P/toolchain/lib/"
strip --strip-unneeded "$P/toolchain/bin/mono-aot-cross" "$P/toolchain/llvm-bin/opt" "$P/toolchain/llvm-bin/llc" 2>/dev/null || true

cp -r "$W/obj/sce_sys/." "$P/sce_sys/"
sha256sum "$PR/out/gamein/CharlieMurder.exe" | cut -d' ' -f1 > "$P/game_sha256.txt"
echo "prebuilt: $(du -sh "$P" | cut -f1), $(wc -l < "$P/aot_modules.txt") AOT modules ($(ls "$P/aot" | wc -l) objects), $(ls "$P/bcl" | wc -l) assemblies"

# no build-machine paths in what players download: debug info off the static libraries, and the source paths the
# compilers left in the rest (assert messages, the AOT compiler's RUNPATH, the .NET tools' PDB paths) overwritten with
# a neutral path of the same length (nothing reads them)
for a in "$P"/lib/*.a; do "$VITASDK/bin/arm-vita-eabi-strip" --strip-debug "$a"; done
python3 -I - "$KIT" "$HOME" "$(cd "$PR/.." && pwd)" <<'PY'
import os, sys
kit, home, proj = sys.argv[1], sys.argv[2], sys.argv[3]
def same(s, fill):
    return (fill + 'x' * len(s))[:len(s)].encode()
win = 'D:' + proj[len('/mnt/d'):].replace('/', '\\') if proj.startswith('/mnt/d/') else None
pairs = [(home.encode(), same(home, '/home/builder'))]
if win:
    pairs += [(win.encode(), same(win, 'C:\\build\\')), (win.replace('\\', '/').encode(), same(win, 'C:/build/'))]
n = 0
for d, _, fs in os.walk(kit):
    for f in fs:
        p = os.path.join(d, f); b = open(p, 'rb').read(); o = b
        for a, r in pairs: b = b.replace(a, r)
        if b != o: open(p, 'wb').write(b); n += 1
print('paths neutralised in %d files' % n)
PY
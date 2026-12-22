#!/bin/bash
# Charlie Murder for PS Vita, installer, WSL half (MIT, see LICENSE). Run by instalar.ps1.
#   vpk.sh --check              0 = ready, 3 = VitaSDK missing, other = something else missing (printed)
#   vpk.sh --install-vitasdk    VitaSDK's own installer (github.com/vitasdk/vdpm) into ~/vitasdk
#   vpk.sh <work dir> <out.vpk> builds the vpk
# <work dir> (written by instalar.ps1 from the player's game): gamein/CharlieMurder.exe (patched), gamein/FNA.Steamworks.dll,
# vpkfiles/content.pak, vpkfiles/achievement_text.txt and achievement_icons.rgba (both optional).
# Everything else is in prebuilt/ (made by build/make_kit.sh from the project's own build): the .NET runtime and FNA
# already compiled for the Vita, the host, the native libraries, and the Mono AOT compiler with its LLVM tools.
# Here only the game's two assemblies are compiled (Mono full AOT through LLVM, as the project's build does), then the
# whole program is linked, signed and packed. The steps mirror build/cm_build.sh (steps 2, 6 and 7).
set -euo pipefail
K="$(cd "$(dirname "$0")" && pwd)"
P="$K/prebuilt"
export VITASDK="${VITASDK:-$HOME/vitasdk}"
export PATH="$VITASDK/bin:$PATH"
# VitaSDK packages the link needs, installed with VitaSDK's own package manager (vdpm)
PKG_LIBS="vitashark SceShaccCgExt mathneon taihen_stub"; PKGS="vitaShaRK SceShaccCgExt libmathneon taihen"

check() {
  local bad=0
  for c in git tar sha256sum; do command -v $c >/dev/null || { echo "WSL: falta / missing '$c' (sudo apt install $c)"; bad=1; }; done
  [ $bad = 0 ] || return 1
  [ -x "$VITASDK/bin/arm-vita-eabi-gcc" ] && [ -x "$VITASDK/bin/vita-pack-vpk" ] || return 3
  for l in $PKG_LIBS; do [ -f "$VITASDK/arm-vita-eabi/lib/lib$l.a" ] || return 3; done
  chmod +x "$P/toolchain/bin/"* "$P/toolchain/llvm-bin/"* 2>/dev/null || true
  "$P/toolchain/bin/mono-aot-cross" --version >/dev/null 2>&1 || { echo "WSL: el compilador del kit no arranca / the kit's compiler does not start"; LD_LIBRARY_PATH="$P/toolchain/lib" ldd "$P/toolchain/bin/mono-aot-cross" | grep "not found" || true; return 1; }
  return 0
}

case "${1:-}" in
  --check)
    export LD_LIBRARY_PATH="$P/toolchain/lib"
    set +e; check; exit $? ;;
  --install-vitasdk)
    if [ ! -x "$VITASDK/bin/arm-vita-eabi-gcc" ]; then
      tmp=$(mktemp -d)
      git clone --depth 1 https://github.com/vitasdk/vdpm "$tmp/vdpm"
      (cd "$tmp/vdpm" && ./bootstrap-vitasdk.sh --install-dir "$VITASDK")
      rm -rf "$tmp"
      [ -x "$VITASDK/bin/arm-vita-eabi-gcc" ] || { echo "VitaSDK: install failed"; exit 1; }
    fi
    "$VITASDK/bin/vdpm" install $PKGS
    echo "VitaSDK: $VITASDK"; exit 0 ;;
esac

WORK="$1"; VPK_OUT="$2"
B=$(mktemp -d); trap 'rm -rf "$B"' EXIT   # Linux side, no spaces: the AOT compiler's options take paths
mkdir -p "$B/bcl" "$B/aot"
cp -r "$P/toolchain" "$B/tc"; chmod +x "$B/tc/bin/"* "$B/tc/llvm-bin/"*
export LD_LIBRARY_PATH="$B/tc/lib"   # the AOT compiler, opt and llc use the kit's libc++
X="$B/tc/bin/mono-aot-cross"; LLVMBIN="$B/tc/llvm-bin/"
cp "$P/bcl/"* "$B/bcl/"
cp "$WORK/gamein/CharlieMurder.exe" "$WORK/gamein/FNA.Steamworks.dll" "$B/bcl/"

echo "   AOT (LLVM thumb): FNA.Steamworks, CharlieMurder"
export MONO_AGGRESSIVE_INLINELIMIT=256
LLC="-mcpu=cortex-a9 -exception-model=dwarf -arm-assume-misaligned-load-store"
BASE="full,interp,static,asmonly,direct-icalls,nodebug,llvm,llvm-path=$LLVMBIN,mtriple=thumbv7-vita-eabihf,llvmllc=$LLC,mattr=+d32"
for a in FNA.Steamworks CharlieMurder; do
  dll="$B/bcl/$a.dll"; [ -f "$dll" ] || dll="$B/bcl/$a.exe"
  EXTRA=""
  # as cm_build.sh: SimplifyCFG's common-code sinking breaks the swifterror slots in CharlieMurder
  [ $a = CharlieMurder ] && EXTRA=",llvmopts=-simplifycfg-sink-common=false -simplifycfg-hoist-common=false,llvmllc=$LLC -simplifycfg-sink-common=false -simplifycfg-hoist-common=false"
  t0=$(date +%s)
  MONO_PATH="$B/bcl" "$X" "--aot=$BASE$EXTRA,llvm-outfile=$B/aot/$a-llvm.o,outfile=$B/aot/$a.s" "$dll" > "$B/aot/$a.log" 2>&1 || { tail -20 "$B/aot/$a.log"; exit 1; }
  arm-vita-eabi-as -mfpu=neon -mfloat-abi=hard -o "$B/aot/$a.o" "$B/aot/$a.s"
  arm-vita-eabi-objcopy --rename-section .data.rel.ro=.text.cm_mtab,alloc,load,readonly,code,contents "$B/aot/$a.o" "$B/aot/$a.link.o"
  echo "   $a: $(grep -o 'Compiled: [0-9/]*' "$B/aot/$a.log" | tail -1) methods, $(( $(date +%s) - t0 )) s"
done

echo "   link"
AOT_OBJS=()
while read -r a; do
  a=${a%$'\r'}
  if [ -f "$B/aot/$a.link.o" ]; then AOT_OBJS+=("$B/aot/$a.link.o" "$B/aot/$a-llvm.o"); else AOT_OBJS+=("$P/aot/$a.link.o" "$P/aot/$a-llvm.o"); fi
done < "$P/aot_modules.txt"
L="$P/lib"
STUBS=(-lSceLibKernel_stub -lSceKernelThreadMgr_stub -lSceKernelModulemgr_stub -lSceSysmem_stub -lSceIofilemgr_stub
       -lSceRtc_stub -lSceDisplay_stub -lSceCtrl_stub -lSceProcessmgr_stub -lScePower_stub -lSceGxm_stub
       -lSceAudio_stub -lSceAudioIn_stub -lSceHid_stub -lSceTouch_stub -lSceMotion_stub -lSceIme_stub -lSceAppMgr_stub
       -lSceAppUtil_stub -lSceCommonDialog_stub -lSceSysmodule_stub -lSceKernelDmacMgr_stub -lSceCamera_stub
       -ltaihen_stub -lSceShaccCg_stub)
link_elf() {
  arm-vita-eabi-gcc -Wl,-q -Wl,--gc-sections -Wl,--no-enum-size-warning -Wl,--undefined=sceUserMainThreadStackSize -Wl,--undefined=cm_seg_pad \
    -Wl,--wrap=SystemNative_Open -Wl,--wrap=SystemNative_Close -Wl,--wrap=sceKernelCreateThread -o "$B/cm.elf" \
    "$P"/obj/cm_*.o "$B/cm_pad.o" "${AOT_OBJS[@]}" \
    -Wl,--start-group "$L/libmonosgen-2.0.a" "$L"/libmono-component-*.a "$L/libSystem.Native.vita.a" \
      "$L/libFNA3D.a" "$L/libmojoshader.a" "$L/libFAudio.a" "$L/libSDL3.a" \
      "$L/libvitaGL.a" -lvitashark -lSceShaccCgExt -lmathneon -Wl,--end-group \
    -lstdc++ -lpthread -lm -lc "${STUBS[@]}" 2> "$B/link.log" \
    || { grep -E "undefined reference|error" "$B/link.log" | sort | uniq -c | sort -rn | head -40; exit 1; }
}
# as cm_build.sh: a padding block pushes the data segment past the ~5 KiB vita-elf-create appends to the code segment
make_pad() { echo "const char cm_seg_pad [$1] __attribute__((section(\".rodata.cm_pad\"))) = { 1 };" > "$B/cm_pad.c"
             arm-vita-eabi-gcc -O2 -c "$B/cm_pad.c" -o "$B/cm_pad.o"; }
make_pad 4
link_elf
read -r S0END S1START < <(arm-vita-eabi-readelf -lW "$B/cm.elf" | awk '/LOAD/{n++; if(n==1) e=strtonum($3)+strtonum($5); if(n==2) s=strtonum($3)} END{print e, s}')
GAP=$((S1START - S0END))
if [ $GAP -lt 16384 ]; then make_pad $((GAP + 16384)); link_elf; fi

echo "   vpk"
vita-elf-create "$B/cm.elf" "$B/cm.velf" > "$B/velf.log" 2>&1 || { tail -20 "$B/velf.log"; exit 1; }
vita-make-fself -c "$B/cm.velf" "$B/eboot.bin" > /dev/null
vita-mksfoex -s TITLE_ID=CMRB00001 -s APP_VER=01.00 -d ATTRIBUTE2=12 "Charlie Murder" "$B/param.sfo"
PACKED=()
while read -r f; do f=${f%$'\r'}; PACKED+=(-a "$B/bcl/$f=managed/$f"); done < "$P/closure.txt"
for f in content.pak achievement_text.txt achievement_icons.rgba; do
  [ -f "$WORK/vpkfiles/$f" ] && PACKED+=(-a "$WORK/vpkfiles/$f=$f")
done
S="$P/sce_sys"
rm -f "$VPK_OUT"
vita-pack-vpk -s "$B/param.sfo" -b "$B/eboot.bin" "${PACKED[@]}" -a "$S/icon0.png=sce_sys/icon0.png" \
  -a "$S/livearea/contents/template.xml=sce_sys/livearea/contents/template.xml" \
  -a "$S/livearea/contents/bg.png=sce_sys/livearea/contents/bg.png" \
  -a "$S/livearea/contents/startup.png=sce_sys/livearea/contents/startup.png" "$VPK_OUT" > /dev/null
echo "   $(basename "$VPK_OUT"): $(( $(stat -c %s "$VPK_OUT") / 1048576 )) MiB"

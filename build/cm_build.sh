#!/bin/bash
# Charlie Murder Vita rebuild: managed set -> static AOT (mono-aot-cross) -> native libs + host -> eboot.bin -> VPK.
# Run by build.ps1 (which first builds FNA.dll and writes out/closure.txt + out/pinvokes.txt on Windows).
# Everything heavy lives in ~/cm-work (no spaces in paths); the VPK lands in reconstruccion/out (local only, never published).
set -euo pipefail
# Shared PC: another project may build in the same WSL (its tools in ~/mono-work). Only processes are
# looked at, never its files. Our build runs at low priority, and each heavy step waits while that project's AOT
# compiler, opt or llc is running, so two LLVM AOTs never share the 8 GB of WSL memory. CM_SHARE_WAIT=0 turns it off.
renice -n 15 $$ >/dev/null 2>&1 || true
share_wait() {
  [ "${CM_SHARE_WAIT:-1}" = 0 ] && return 0
  local n=0
  while pgrep -f '/mono-work/(cross|llvm|mono)' >/dev/null 2>&1; do
    [ $n = 0 ] && echo "   waiting: the other project's compiler is running ($(date +%T))"
    n=$((n+1)); sleep 20
  done
  [ $n -gt 0 ] && echo "   resumed after ~$((n*20)) s ($(date +%T))"
  return 0
}
share_wait
PR="$(cd "$(dirname "$0")/.." && pwd)"
CW=$HOME/cm-work
W=$CW/cmb
R=$CW/runtime
RT=$CW/obj/vita-runtime
X=$CW/obj/cross-vita/out/bin/mono-aot-cross
# CM_LLVM=thumb|arm (opt-in): AOT through Mono's LLVM backend (build_cross_llvm.sh: the fork + Shepherd's three LLVM patches,
# official Mono LLVM 16), and the runtime with the exception fix B/C (build_runtime_ehvfp.sh). Options as Shepherd's
# vita/llvm/aot-vita.sh (latest): cortex-a9, DWARF exceptions, no paired/misaligned LDRD/LDM, VFPv3-D32, NEON off.
# Each module gets a second object <M>-llvm.o (LLVM methods + AOT tables + Mono EH table). Unset = the usual build.
AOT_LLVM=${CM_LLVM:-}
case "$AOT_LLVM" in ""|arm|thumb) ;; *) echo "CM_LLVM must be arm or thumb"; exit 1 ;; esac
LLVM_OPTS=""
if [ -n "$AOT_LLVM" ]; then
  XL=$CW/obj/cross-vita-llvm/out; X=$XL/bin/mono-aot-cross; LLVMBIN=$XL/llvm-bin/
  [ -x "$X" ] && [ -x "$LLVMBIN/llc" ] || { echo "LLVM cross compiler missing: build_cross_llvm.sh"; exit 1; }
  [ -f $CW/obj/vita-runtime-ehvfp/libmonosgen-2.0.a ] || { echo "LLVM runtime missing: build_runtime_ehvfp.sh"; exit 1; }
  export LD_LIBRARY_PATH=$CW/llvm/sdk/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}   # opt/llc use the SDK's libc++
  LT=armv7-vita-eabihf; [ "$AOT_LLVM" = thumb ] && LT=thumbv7-vita-eabihf
  LLVM_OPTS=",llvm,llvm-path=$LLVMBIN,mtriple=$LT,llvmllc=-mcpu=cortex-a9 -exception-model=dwarf -arm-assume-misaligned-load-store,mattr=+d32"
  echo "   LLVM AOT: $AOT_LLVM"
fi
PACK=$CW/packs/mono.linux-arm.8.0.31/runtimes/linux-arm
SHIM=$CW/shepherd/vita/runtime/system-native
OBJ=$CW/obj
export VITASDK=$HOME/vitasdk PATH=$HOME/vitasdk/bin:$PATH
# CM_EDITION (2026-12-18): "final" (default) = the version to play, CMRB00001 "Charlie Murder", ignores env.txt and
# measures nothing; "dev" = the same code as a separate app, CMRB00002 "Charlie Murder DEV", reads env.txt, measures
# by default (CM_MEASURE=1) and has the CALLPROF timing (build.ps1 sets CM_CALLPROF_PATCH). Both use ux0:data/cmrebuild.
EDITION="${CM_EDITION:-final}"
if [ "$EDITION" = dev ]; then
  TITLE_ID=CMRB00002; TITLE="${CM_TITLE:-Charlie Murder DEV}"; VPK=CharlieMurderDev.vpk
else
  TITLE_ID=CMRB00001; TITLE="${CM_TITLE:-Charlie Murder}"; VPK=CharlieMurderRebuild.vpk
fi
OUT="$PR/out"
mkdir -p $W/aot $W/obj "$OUT"

echo "== 1. managed set"
rm -rf $W/bcl; mkdir -p $W/bcl
cp $PACK/lib/net8.0/*.dll $W/bcl/
cp $PACK/native/System.Private.CoreLib.dll $W/bcl/
cp "$OUT/managed/FNA.dll" $W/bcl/
cp "$OUT/gamein/"*.exe "$OUT/gamein/"*.dll $W/bcl/   # the player's game files (+ our Steamworks.NET stand-in), gathered by build.ps1
# the GamePatch copy (build.ps1 step 0a), when there is one, replaces the game exe
[ -f "$OUT/game/CharlieMurder.exe" ] && cp "$OUT/game/CharlieMurder.exe" $W/bcl/ && echo "   game exe: GamePatch copy"
tr -d '\r' < "$OUT/closure.txt" > $W/obj/closure.txt
tr -d '\r' < "$OUT/pinvokes.txt" > $W/obj/pinvokes.txt
echo "   packaged: $(wc -l < $W/obj/closure.txt) assemblies"

echo "== 2. static AOT"
export MONO_AGGRESSIVE_INLINELIMIT=${MONO_AGGRESSIVE_INLINELIMIT:-256}
AOT_BCL=(System.Private.CoreLib System.Runtime System.Collections System.Linq System.Memory System.Collections.Concurrent
         System.Threading System.Threading.Thread System.Runtime.InteropServices System.Console Microsoft.Win32.Primitives)
AOT_APP=(FNA FNA.Steamworks CharlieMurder)
[ -f "$OUT/gamein/Steamworks.NET.dll" ] && AOT_APP=(FNA Steamworks.NET FNA.Steamworks CharlieMurder)
AOT=("${AOT_BCL[@]}" "${AOT_APP[@]}")
BASE_OPTS="full,interp,static,asmonly,direct-icalls,nodebug,mtriple=armv7-vita-eabihf"; [ -n "$AOT_LLVM" ] && BASE_OPTS="full,interp,static,asmonly,direct-icalls,nodebug$LLVM_OPTS"
CORELIB_TRAMPS=",ntrampolines=8192,nrgctx-trampolines=8192,nimt-trampolines=2048,ngsharedvt-trampolines=4096,nftnptr-arg-trampolines=4096,nunbox-arbitrary-trampolines=1024"
XTOOLS=("$X"); [ -n "$AOT_LLVM" ] && XTOOLS+=("$LLVMBIN/opt" "$LLVMBIN/llc")
DEPS_ALL=$(cat $W/bcl/*.dll $W/bcl/*.exe "${XTOOLS[@]}" | sha256sum | cut -c1-16)
DEPS_CORELIB=$(cat $W/bcl/System.Private.CoreLib.dll "${XTOOLS[@]}" | sha256sum | cut -c1-16)
file_of() { if [ -f "$W/bcl/$1.dll" ]; then echo "$W/bcl/$1.dll"; else echo "$W/bcl/$1.exe"; fi; }
for a in "${AOT[@]}"; do
  share_wait
  dll=$(file_of $a); s="$W/aot/$a.s"; o="$W/aot/$a.o"; lo="$W/aot/$a-llvm.o"
  LOUT=""; [ -n "$AOT_LLVM" ] && LOUT=",llvm-outfile=$lo"
  OPTS="$BASE_OPTS"; EXTRA=""; DEPS=$DEPS_ALL
  case " ${AOT_BCL[*]} " in *" $a "*) OPTS="$BASE_OPTS,direct-pinvoke" ;; esac   # BCL: P/Invokes straight to the System.Native shim
  [ $a = System.Private.CoreLib ] && { EXTRA=$CORELIB_TRAMPS; DEPS=$DEPS_CORELIB; }
  # LLVM: opt's SimplifyCFG may sink two inlined calls that pass different swifterror slots (the armhf-cc fix's r8 slot) into
  # one call fed by a phi, which the verifier rejects ("swifterror argument should come from an alloca or parameter");
  # seen in CharlieMurder (Rand.GetRandomFloat). There, common-code sinking/hoisting is turned off in opt and in llc (the ARM
  # backend runs SimplifyCFG too; llvmllc= replaces the base one, so it repeats the base flags).
  [ -n "$AOT_LLVM" ] && [ $a = CharlieMurder ] && EXTRA="$EXTRA,llvmopts=-simplifycfg-sink-common=false -simplifycfg-hoist-common=false,llvmllc=-mcpu=cortex-a9 -exception-model=dwarf -arm-assume-misaligned-load-store -simplifycfg-sink-common=false -simplifycfg-hoist-common=false"
  stamp="$W/aot/$a.stamp"; want="$DEPS opts=$OPTS$EXTRA inl=$MONO_AGGRESSIVE_INLINELIMIT"
  if [ -f "$o" ] && { [ -z "$AOT_LLVM" ] || [ -f "$lo" ]; } && [ "$(cat "$stamp" 2>/dev/null)" = "$want" ]; then echo "   $a: up to date"; continue; fi
  rm -f "$stamp" "$lo"; t0=$(date +%s)
  MONO_PATH=$W/bcl "$X" "--aot=$OPTS$EXTRA$LOUT,outfile=$s" "$dll" > "$W/aot/$a.log" 2>&1 || { tail -20 "$W/aot/$a.log"; exit 1; }
  rm -f "$s.bc" "$s.opt.bc"   # LLVM intermediate bitcode
  arm-vita-eabi-as -mfpu=neon -mfloat-abi=hard -o "$o" "$s"
  if [ -n "$AOT_LLVM" ]; then mv "$s" "$W/aot/$a.dll.s"; else rm -f "$s"; fi   # LLVM: kept for check_llvm_eh.py
  echo "$want" > "$stamp"
  echo "   $a: $(grep -o 'Compiled: [0-9/]*' "$W/aot/$a.log" | tail -1) methods, $(( $(date +%s) - t0 )) s"
done
: > "$OUT/aot-sizes.txt"
for a in "${AOT[@]}"; do
  t=$(arm-vita-eabi-size "$W/aot/$a.o" | tail -1 | awk '{print $1}')
  if [ -n "$AOT_LLVM" ] && [ -f "$W/aot/$a-llvm.o" ]; then t=$((t + $(arm-vita-eabi-size "$W/aot/$a-llvm.o" | tail -1 | awk '{print $1}'))); fi
  printf "%-36s text %10d (%6.2f MiB)\n" "$a" "$t" "$(echo "$t / 1048576" | bc -l)" >> "$OUT/aot-sizes.txt"
  [ "$t" -lt $((28 * 1024 * 1024)) ] || { echo "AOT module $a text $t >= 28 MiB (bl reach)"; exit 1; }
done
cat "$OUT/aot-sizes.txt"

echo "== 3. System.Native shim + globalization stubs"
for a in "${AOT[@]}"; do arm-vita-eabi-nm -u "$W/aot/$a.o"; if [ -n "$AOT_LLVM" ]; then arm-vita-eabi-nm -u "$W/aot/$a-llvm.o"; fi; done | awk '{print $2}' | sort -u > $W/obj/aot-undefined.txt
grep -E '^GlobalizationNative_' $W/obj/aot-undefined.txt > $W/obj/globalization.txt || true
{
  echo "/* GENERATED: GlobalizationNative_* referenced by the AOT code; InvariantGlobalization=true, so none may ever run */"
  echo "#include <stdint.h>"
  echo "void shepherd_vita_native_log (const char *msg);"
  echo "static void once (int *done, const char *name) { if (!*done) { *done = 1; shepherd_vita_native_log (name); } }"
  while read -r s; do echo "int32_t $s (void) { static int d; once (&d, \"$s called with InvariantGlobalization (unsupported)\"); return 0; }"; done < $W/obj/globalization.txt
} > $W/obj/cm_globalization_stubs.c
sed -e 's/^#cmakedefine01 \([A-Z0-9_]*\)/#define \1 0/' "$R/src/native/libs/Common/pal_config.h.in" > $W/obj/pal_config.h
printf '#undef HAVE_GNU_STRERROR_R\n#define HAVE_GNU_STRERROR_R 1\n#undef HAVE_STRLCPY\n#define HAVE_STRLCPY 1\n' >> $W/obj/pal_config.h
CFLAGS=(-O2 -g0 -Wall -Wno-unused-function -ffunction-sections -fdata-sections -D_GNU_SOURCE -DTARGET_UNIX -D__vita__
        -mcpu=cortex-a9 -mfpu=neon -mfloat-abi=hard -ffile-prefix-map="$R"=/runtime -ffile-prefix-map="$W"=/cmb)
[ "$EDITION" = dev ] && CFLAGS+=(-DCM_DEV=1)
NATIVE_INC=(-I$W/obj -I"$R/src/native/libs/System.Native" -I"$R/src/native/libs/Common" -I"$R/src/native")
arm-vita-eabi-gcc "${CFLAGS[@]}" "${NATIVE_INC[@]}" -c "$SHIM/pal_vita.c" -o $W/obj/pal_vita.o
arm-vita-eabi-gcc "${CFLAGS[@]}" -c "$SHIM/pal_vita_misc.c" -o $W/obj/pal_vita_misc.o
arm-vita-eabi-gcc "${CFLAGS[@]}" -c "$SHIM/vita_pthread_fix.c" -o $W/obj/vita_pthread_fix.o
arm-vita-eabi-gcc "${CFLAGS[@]}" -c $W/obj/cm_globalization_stubs.c -o $W/obj/cm_globalization_stubs.o
rm -f $W/obj/libSystem.Native.vita.a
arm-vita-eabi-ar rcs $W/obj/libSystem.Native.vita.a $W/obj/pal_vita.o $W/obj/pal_vita_misc.o $W/obj/vita_pthread_fix.o $W/obj/cm_globalization_stubs.o

echo "== 4. host"
mkdir -p $W/obj/include/mono/utils
cp "$R/src/mono/mono/utils/mono-vita.h" $W/obj/include/mono/utils/
MONO_INC=(-I$W/obj/include -I"$R/src/native/public")
NSRC=$CW/src/cmvita
rm -rf $NSRC; mkdir -p $NSRC; cp "$PR/native/"*.c "$PR/native/"*.h $NSRC/
BUILD_ID="$(date +%Y%m%d-%H%M%S)"
HOST_OBJS=()
for c in cm_host cm_vita_gl cm_vita_input cm_selftest cm_save cm_threads cm_lz4; do
  arm-vita-eabi-gcc "${CFLAGS[@]}" "${MONO_INC[@]}" -I$NSRC -DCM_BUILD_ID="\"$BUILD_ID\"" -c $NSRC/$c.c -o $W/obj/$c.o
  HOST_OBJS+=($W/obj/$c.o)
done

echo "== 5. tables (AOT modules, static P/Invoke symbols)"
NATIVE_LIBS=($OBJ/FNA3D/libFNA3D.a $OBJ/FNA3D/libmojoshader.a $OBJ/FAudio/libFAudio.a $VITASDK/arm-vita-eabi/lib/libSDL3.a)
{
  arm-vita-eabi-nm -g --defined-only $W/obj/libSystem.Native.vita.a "${NATIVE_LIBS[@]}" "${HOST_OBJS[@]}" 2>/dev/null | awk 'NF==3 && $2=="T" {print $3}'
} | sort -u > $W/obj/static-candidates.txt
{ grep -E '^(SystemNative_|GlobalizationNative_)' $W/obj/static-candidates.txt; awk -F'\t' '{print $3}' $W/obj/pinvokes.txt; } | sort -u > $W/obj/wanted.txt
comm -12 $W/obj/static-candidates.txt $W/obj/wanted.txt > $W/obj/static-symbols.txt
awk -F'\t' '{print $2"\t"$3}' $W/obj/pinvokes.txt | sort -u | while IFS=$'\t' read -r lib e; do
  grep -qx "$e" $W/obj/static-symbols.txt || echo "$lib!$e"
done > "$OUT/pinvokes-unlinked.txt"
echo "   static symbols: $(wc -l < $W/obj/static-symbols.txt); P/Invokes with no native code (only fail if called): $(wc -l < "$OUT/pinvokes-unlinked.txt")"
{
  echo "/* GENERATED by cm_build.sh */"
  echo "#include <stddef.h>"
  echo "#include <mono/utils/mono-vita.h>"
  for a in "${AOT[@]}"; do echo "extern void *mono_aot_module_${a//./_}_info;"; done
  echo "void mono_aot_register_module (void **aot_info);"
  echo "void cm_register_aot_modules (void) {"
  for a in "${AOT[@]}"; do echo "	mono_aot_register_module (mono_aot_module_${a//./_}_info);"; done
  echo "}"
  echo "const char *const cm_aot_module_names [] = {"; for a in "${AOT[@]}"; do echo "	\"$a\","; done; echo "	NULL };"
  while read -r s; do echo "extern void $s (void);"; done < $W/obj/static-symbols.txt
  echo "const MonoVitaStaticSymbol cm_static_symbols [] = {"
  while read -r s; do echo "	{ \"$s\", (void *) $s },"; done < $W/obj/static-symbols.txt
  echo "};"
  echo "const int cm_static_symbols_count = sizeof (cm_static_symbols) / sizeof (cm_static_symbols [0]);"
} > $W/obj/cm_tables.c
arm-vita-eabi-gcc "${CFLAGS[@]}" "${MONO_INC[@]}" -c $W/obj/cm_tables.c -o $W/obj/cm_tables.o

echo "== 6. link"
# Each AOT module's method_addresses table (A32 'bl' words the runtime decodes) is the only thing Mono puts in .data.rel.ro.
# The default layout puts .data.rel.ro after ALL code (~50 MiB here), out of 'bl' reach (+-32 MiB) of the first modules:
# renamed to .text.cm_mtab it is placed right after its own module's .text (always < 28 MiB away).
AOT_OBJS=()
for a in "${AOT[@]}"; do
  arm-vita-eabi-objcopy --rename-section .data.rel.ro=.text.cm_mtab,alloc,load,readonly,code,contents "$W/aot/$a.o" "$W/aot/$a.link.o"
  AOT_OBJS+=("$W/aot/$a.link.o"); if [ -n "$AOT_LLVM" ]; then AOT_OBJS+=("$W/aot/$a-llvm.o"); fi
done
SGEN=$RT/mono/mini/libmonosgen-2.0.a; [ -n "$AOT_LLVM" ] && SGEN=$CW/obj/vita-runtime-ehvfp/libmonosgen-2.0.a
MONO_LIBS=($SGEN $RT/mono/mini/libmono-component-marshal-ilgen-static.a
           $RT/mono/mini/libmono-component-debugger-stub-static.a $RT/mono/mini/libmono-component-hot_reload-stub-static.a
           $RT/mono/mini/libmono-component-diagnostics_tracing-stub-static.a)
STUBS=(-lSceLibKernel_stub -lSceKernelThreadMgr_stub -lSceKernelModulemgr_stub -lSceSysmem_stub -lSceIofilemgr_stub
       -lSceRtc_stub -lSceDisplay_stub -lSceCtrl_stub -lSceProcessmgr_stub -lScePower_stub -lSceGxm_stub
       -lSceAudio_stub -lSceAudioIn_stub -lSceHid_stub -lSceTouch_stub -lSceMotion_stub -lSceIme_stub -lSceAppMgr_stub
       -lSceAppUtil_stub -lSceCommonDialog_stub -lSceSysmodule_stub -lSceKernelDmacMgr_stub -lSceCamera_stub
       -ltaihen_stub -lSceShaccCg_stub)
VGL=-lvitaGL   # own patched build (build_vitagl.sh) when present
[ -f $CW/vgl/libvitaGL.a ] && VGL=$CW/vgl/libvitaGL.a && echo "   vitaGL: own build $VGL"
link_elf() {
arm-vita-eabi-gcc -Wl,-q -Wl,--gc-sections -Wl,--no-enum-size-warning -Wl,--undefined=sceUserMainThreadStackSize -Wl,--undefined=cm_seg_pad -Wl,--wrap=SystemNative_Open -Wl,--wrap=SystemNative_Close -Wl,--wrap=sceKernelCreateThread -Wl,-Map=$W/obj/cm.map -o $W/obj/cm.elf \
  "${HOST_OBJS[@]}" $W/obj/cm_tables.o $W/obj/cm_pad.o "${AOT_OBJS[@]}" \
  -Wl,--start-group "${MONO_LIBS[@]}" $W/obj/libSystem.Native.vita.a "${NATIVE_LIBS[@]}" \
    $VGL -lvitashark -lSceShaccCgExt -lmathneon -Wl,--end-group \
  -lstdc++ -lpthread -lm -lc "${STUBS[@]}" 2> $W/obj/link.log \
  || { grep -E "undefined reference|error" $W/obj/link.log | sed 's/.*undefined reference to/undefined:/' | sort | uniq -c | sort -rn | head -60; exit 1; }
}
# vita-elf-create appends ~5 KiB of SCE data after the code segment: when the data segment starts right after it,
# a padding block in the code segment pushes the data segment to the next page boundary.
make_pad() { echo "const char cm_seg_pad [$1] __attribute__((section(\".rodata.cm_pad\"))) = { 1 };" > $W/obj/cm_pad.c
             arm-vita-eabi-gcc -O2 -c $W/obj/cm_pad.c -o $W/obj/cm_pad.o; }
make_pad 4
link_elf
read -r S0END S1START < <(arm-vita-eabi-readelf -lW $W/obj/cm.elf | awk '/LOAD/{n++; if(n==1) e=strtonum($3)+strtonum($5); if(n==2) s=strtonum($3)} END{print e, s}')
GAP=$((S1START - S0END))
if [ $GAP -lt 16384 ]; then
  echo "   code/data gap only $GAP bytes: padding the code segment"
  make_pad $((GAP + 16384)); link_elf
fi
grep -i "warning" $W/obj/link.log | grep -v "RWX permissions" | head -10 || true
arm-vita-eabi-nm $W/obj/cm.elf > $W/obj/elf-symbols.txt
for sym in sceUserMainThreadStackSize _newlib_heap_size_user _pthread_stack_default_user; do
  grep -qE " [DdRr] $sym\$" $W/obj/elf-symbols.txt || { echo "$sym missing from the ELF"; exit 1; }
done
arm-vita-eabi-size $W/obj/cm.elf | tee "$OUT/elf-size.txt"
if [ -n "$AOT_LLVM" ]; then
  # the runtime binary-searches each module's Mono EH table and takes its LLVM code range from it: check (Shepherd's checker)
  # that ld kept the methods in table order, the Thumb bits and the CFA ops the unwinder decodes
  python3 -I $CW/shepherd/vita/llvm/check_llvm_eh.py $W/aot $W/obj/cm.elf > "$OUT/llvm-eh.txt" || { grep -E "FAIL|TOTAL" "$OUT/llvm-eh.txt" | head -20; exit 1; }
  echo "   LLVM EH tables: $(grep '^TOTAL' "$OUT/llvm-eh.txt")"
fi

echo "== 7. SELF + VPK"
vita-elf-create $W/obj/cm.elf $W/obj/cm.velf > $W/obj/velf.log 2>&1 || { tail -20 $W/obj/velf.log; exit 1; }
vita-make-fself -c $W/obj/cm.velf $W/obj/eboot.bin
python3 -I "$PR/build/make_livearea.py" $W/obj/sce_sys > /dev/null
vita-mksfoex -s TITLE_ID=$TITLE_ID -s APP_VER=01.00 -d ATTRIBUTE2=12 "$TITLE" $W/obj/param.sfo
PACKED=(); while read -r f; do PACKED+=(-a "$W/bcl/$f=managed/$f"); done < $W/obj/closure.txt
# 2026-12-21: the vpk also carries the user's content pack (made from their copy of the game by xnbtex: never
# committed nor published) and the achievement icons (kit/achievements.ps1, from Steam's icons): installing
# is then one step. CM_CONTENT_PAK=none leaves the pack out (the game then reads ux0:data/cmrebuild/content.pak).
PAK="${CM_CONTENT_PAK:-$PR/out/content.pak}"
if [ "$PAK" != none ] && [ -f "$PAK" ]; then PACKED+=(-a "$PAK=content.pak"); echo "vpk carries $(basename "$PAK") as content.pak"; fi
ICONS="${CM_ACH_ICONS:-$CW/achievements/achievement_icons.rgba}"
if [ -f "$ICONS" ]; then PACKED+=(-a "$ICONS=achievement_icons.rgba"); echo "vpk carries the achievement icons"; fi
# the achievements' names and descriptions (Steam's, from its stats schema on this PC: kit/achievements.ps1)
ACHTXT="${CM_ACH_TEXT:-$CW/achievements/achievement_text.txt}"
if [ -f "$ACHTXT" ]; then PACKED+=(-a "$ACHTXT=achievement_text.txt"); echo "vpk carries the achievement text"; fi
LA=$W/obj/sce_sys/livearea/contents
rm -f "$OUT/$VPK"
vita-pack-vpk -s $W/obj/param.sfo -b $W/obj/eboot.bin "${PACKED[@]}" -a $W/obj/sce_sys/icon0.png=sce_sys/icon0.png \
  -a $LA/template.xml=sce_sys/livearea/contents/template.xml -a $LA/bg.png=sce_sys/livearea/contents/bg.png \
  -a $LA/startup.png=sce_sys/livearea/contents/startup.png "$OUT/$VPK" > /dev/null
cp $W/obj/eboot.bin "$OUT/eboot.bin"
{
  echo "build $BUILD_ID  title $TITLE_ID ($EDITION)"
  echo "elf text/data/bss: $(arm-vita-eabi-size $W/obj/cm.elf | tail -1 | awk '{print $1" / "$2" / "$3}')"
  echo "eboot.bin: $(stat -c %s "$OUT/eboot.bin") bytes"
  echo "vpk: $(stat -c %s "$OUT/$VPK") bytes"
  echo "static P/Invoke table: $(wc -l < $W/obj/static-symbols.txt) symbols"
} | tee "$OUT/build-info.txt"

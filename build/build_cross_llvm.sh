#!/bin/bash
# Charlie Murder rebuild: an LLVM-enabled mono-aot-cross for the Vita (linux-x64 host), from a PRIVATE copy of the fork.
# Linux port of Shepherd's vita/llvm/build-cross-llvm-armhf.sh + build-cross-llvm.sh: same cmake options as our
# obj/cross-vita (see its CMakeCache.txt) plus -DLLVM_PREFIX (what mono.proj adds for MonoAOTEnableLLVM), and the fork's
# three LLVM patches from shepherd/vita/llvm:
#   fork-llvm.patch           Thumb-2 unbox trampoline tail branch (GNU as picks the +-2 KiB B otherwise)
#   fork-llvm-armhf-cc.patch  float/double arguments in the right VFP registers (armhf), LLVM methods <-> Mono methods
#   fork-eh-vfp.patch         fix A: throw trampolines keep d8-d15 for LLVM frames (the runtime half: build_runtime_ehvfp.sh)
# Writes only ~/cm-work/llvmfork (fork copy) and ~/cm-work/obj/cross-vita-llvm; the shared fork and obj/cross-vita are read.
set -euo pipefail
CW=$HOME/cm-work
R=$CW/runtime
D=$CW/llvmfork
B=$CW/obj/cross-vita-llvm
P=$CW/shepherd/vita/llvm
LLVM=$CW/llvm/sdk
if [ ! -d $D/runtime/src/mono ] || [ "${RECOPY:-0}" = 1 ]; then
  mkdir -p $D/runtime
  rsync -a --delete --exclude /src/libraries --exclude /src/tests --exclude /.git "$R/" "$D/runtime/"
  # the cross compiler's cmake reads a few files from src/libraries (System.Native headers for the components)
  mkdir -p $D/runtime/src/libraries
fi
apply () {   # apply <patch> <marker> <file holding the marker>
  grep -q "$2" "$D/runtime/$3" && { echo "$1: already applied"; return 0; }
  (cd $D/runtime && patch -p1 --dry-run -s < "$P/$1") || { echo "$1: does not apply"; exit 1; }
  (cd $D/runtime && patch -p1 -s < "$P/$1") && echo "$1: applied"
}
M=src/mono/mono/mini
apply fork-llvm.patch MONO_ARM_THUMB_UNBOX_TAIL_BRANCH $M/mini-arm.h
apply fork-llvm-armhf-cc.patch SHEPHERD_LLVM_ARMHF_CC $M/mini-llvm.c
apply fork-eh-vfp.patch SHEPHERD_EH_VFP_FIX $M/exceptions-arm.c
[ -f "$LLVM/include/llvm/Config/llvm-config.h" ] && [ -x "$LLVM/bin/llc" ] && [ -x "$LLVM/bin/opt" ] || { echo "LLVM SDK missing: llvm_fetch.sh"; exit 1; }
[ "${PATCH_ONLY:-0}" = 1 ] && exit 0
# host zlib for the LLVM-enabled build (System.IO.Compression.Native's cmake asks for it; WSL has no zlib headers):
# static, from the runtime tree's own bundled copy (src/native/external/zlib), into ~/cm-work/llvm/zlib
Z=$CW/llvm/zlib
if [ ! -f $Z/lib/libz.a ]; then
  ZS=$D/runtime/src/native/external/zlib
  rm -rf $Z && mkdir -p $Z/obj $Z/lib $Z/include
  cp $ZS/zconf.h.in $Z/include/zconf.h; cp $ZS/zlib.h $Z/include/
  for c in adler32 compress crc32 deflate gzclose gzlib gzread gzwrite infback inffast inflate inftrees trees uncompr zutil; do
    gcc -O2 -fPIC -DHAVE_UNISTD_H -I$Z/include -c $ZS/$c.c -o $Z/obj/$c.o
  done
  ar rcs $Z/lib/libz.a $Z/obj/*.o
fi
mkdir -p $B && cd $B
cmp -s $CW/obj/cross-vita/offsets-arm-vita.h $B/offsets-arm-vita.h 2>/dev/null || cp $CW/obj/cross-vita/offsets-arm-vita.h $B/
if [ ! -f build.ninja ] || [ "${RECONF:-0}" = 1 ]; then
  # the Mono LLVM SDK is built with clang + libc++ (its llvm-config asks for -stdlib=libc++): build with clang, using the
  # SDK's own libc++ headers and static libc++/libc++abi
  CC=clang CXX=clang++ cmake -G Ninja -DCMAKE_MAKE_PROGRAM=$CW/tools/ninja -DENABLE_ICALL_EXPORT=1 -DAOT_TARGET_TRIPLE=armv7-vita-eabihf \
    -DCMAKE_INSTALL_PREFIX=$B/out -DCMAKE_BUILD_TYPE=Release \
    -DENABLE_MINIMAL= -DENABLE_ICALL_SYMBOL_MAP=1 -DDISABLE_SHARED_LIBS=1 -DDISABLE_LIBS=1 \
    -DAOT_COMPONENTS=1 -DSTATIC_COMPONENTS=1 -DAOT_OFFSETS_FILE=$B/offsets-arm-vita.h \
    -DLLVM_PREFIX=$LLVM -DZLIB_LIBRARY=$Z/lib/libz.a -DZLIB_INCLUDE_DIR=$Z/include -DCMAKE_C_FLAGS=-I$Z/include "-DCMAKE_CXX_FLAGS=-I$Z/include -nostdinc++ -isystem $LLVM/include/c++/v1" "-DCMAKE_EXE_LINKER_FLAGS=-L$Z/lib -L$LLVM/lib -Wl,-rpath,$LLVM/lib" -DGC_SUSPEND=coop -DMONO_CROSS_COMPILE_EXECUTABLE_NAME=1 \
    $D/runtime/src/mono > $B/configure.log 2>&1 || { tail -30 $B/configure.log; exit 1; }
fi
t0=$(date +%s)
$CW/tools/ninja -C $B install > $B/build.log 2>&1 || { grep -E "error|FAILED" $B/build.log | head -40; exit 1; }
mkdir -p $B/out/llvm-bin && cp -p "$LLVM/bin/opt" "$LLVM/bin/llc" $B/out/llvm-bin/
echo "built in $(( $(date +%s) - t0 )) s"
X=$B/out/bin/mono-aot-cross
ls -la $X
strings $X | grep -c SHEPHERD_LLVM_ARMHF_CC | sed 's/^/armhf float-argument fix strings: /'
strings $X | grep -c SHEPHERD_EH_VFP_FIX | sed 's/^/exception fix A strings: /'
$X --version | head -5

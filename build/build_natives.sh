#!/bin/bash
# Build FAudio, FNA3D (+MojoShader) and our vitaGL glue (libcmvita) as static libs for the Vita in ~/cm-work/obj.
# Sources are copied out of the spaced Windows path; our own glue lives in "reconstruccion/native".
export VITASDK=$HOME/vitasdk PATH=$HOME/vitasdk/bin:$HOME/cm-work/tools:$PATH
# the rebuild's own copy of FNA's native libs (FAudio has the stream read-ahead, 2026-12-17); same as fuentes/ otherwise
W=$HOME/cm-work; S="$(cd "$(dirname "$0")/.." && pwd)/FNA/lib"
N="$(cd "$(dirname "$0")/.." && pwd)/native"
mkdir -p $W/src $W/src/cmvita
cp "$N"/*.c "$N"/*.h $W/src/cmvita/
for l in FAudio FNA3D; do rm -rf $W/src/$l; cp -r "$S/$l" $W/src/$l; done
# FNA3D on Vita: window without SDL_WINDOW_OPENGL (vitaGL owns the display, not SDL's PVR path)
sed -i 's|^\t\*flags = SDL_WINDOW_OPENGL;|#ifdef __vita__\n\t*flags = 0;\n#else\n\t*flags = SDL_WINDOW_OPENGL;\n#endif|' $W/src/FNA3D/src/FNA3D_Driver_OpenGL.c
grep -c '__vita__' $W/src/FNA3D/src/FNA3D_Driver_OpenGL.c
# FAudio on Vita: its NEON mixing/resampling (AArch64-only upstream) on ARMv7, chosen with CM_FAUDIO_NEON=1
python3 -I "$(dirname "$0")/faudio_neon_armv7.py" $W/src/FAudio/src/FAudio_internal_simd.c $W/src/FAudio/src/FAudio_platform_sdl3.c
TC="-DCMAKE_TOOLCHAIN_FILE=$VITASDK/share/vita.toolchain.cmake -DCMAKE_POLICY_VERSION_MINIMUM=3.5 -G Ninja -DCMAKE_MAKE_PROGRAM=$W/tools/ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF"
SDL="-DSDL3_DIR=$VITASDK/arm-vita-eabi/lib/cmake/SDL3"
CF="-O2 -mcpu=cortex-a9 -mfpu=neon -mfloat-abi=hard"
for l in FAudio FNA3D; do
  B=$W/obj/$l; rm -rf $B; mkdir -p $B; cd $B
  echo "== $l"
  # vitasdk's gcc uses 1-byte enums by default; these libraries share structs with C# (P/Invoke), which reads enums as 4 bytes
  EXTRA="-fno-short-enums"; [ $l = FNA3D ] && EXTRA="$EXTRA -include $W/src/cmvita/cm_vita_gl.h"
  cmake $TC $SDL -DCMAKE_C_FLAGS="$CF $EXTRA" $W/src/$l > configure.log 2>&1 || { tail -25 configure.log; continue; }
  $W/tools/ninja > build.log 2>&1 || { grep -E 'error|FAILED' build.log | head -25; continue; }
  ls -la $B/*.a
done
echo "== cmvita"
B=$W/obj/cmvita; rm -rf $B; mkdir -p $B
arm-vita-eabi-gcc $CF -Wall -I$VITASDK/arm-vita-eabi/include -c $W/src/cmvita/cm_vita_gl.c -o $B/cm_vita_gl.o && arm-vita-eabi-ar rcs $B/libcmvita.a $B/cm_vita_gl.o && ls -la $B/libcmvita.a
echo "== undefined SDL_GL in FNA3D (should be none):"
arm-vita-eabi-nm $W/obj/FNA3D/libFNA3D.a | grep -E ' U SDL_GL_' || echo none

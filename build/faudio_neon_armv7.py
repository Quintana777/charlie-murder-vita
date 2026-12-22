import sys
# faudio_neon_armv7.py <FAudio_internal_simd.c> <FAudio_platform_sdl3.c>
p=sys.argv[1]; s=open(p).read()
a='#if defined(__aarch64__) || defined(_M_ARM64) || defined(__arm64ec__) || defined(_M_ARM64EC)\n#include <arm_neon.h>\n#define HAVE_NEON_INTRINSICS 1\n#endif'
assert a in s, 'neon block not found'
b='''#if defined(__aarch64__) || defined(_M_ARM64) || defined(__arm64ec__) || defined(_M_ARM64EC)
#include <arm_neon.h>
#define HAVE_NEON_INTRINSICS 1
#elif defined(__vita__) && defined(__ARM_NEON__)
/* Charlie Murder Vita rebuild: the NEON paths on the Vita's ARMv7 (Cortex-A9). They use three AArch64-only
 * intrinsics; these are the ARMv7 equivalents (vaddvq's sum order differs: float rounding only). */
#include <arm_neon.h>
#define HAVE_NEON_INTRINSICS 1
static inline float32x4_t cm_vuzp1q_f32(float32x4_t a, float32x4_t b) { return vuzpq_f32(a, b).val[0]; }
static inline float32x4_t cm_vuzp2q_f32(float32x4_t a, float32x4_t b) { return vuzpq_f32(a, b).val[1]; }
static inline float cm_vaddvq_f32(float32x4_t a)
{
	float32x2_t s = vadd_f32(vget_low_f32(a), vget_high_f32(a));
	s = vpadd_f32(s, s);
	return vget_lane_f32(s, 0);
}
#define vuzp1q_f32 cm_vuzp1q_f32
#define vuzp2q_f32 cm_vuzp2q_f32
#define vaddvq_f32 cm_vaddvq_f32
#endif'''
s=s.replace(a,b)
open(p,'w').write(s)
# The NEON functions are only chosen on the Vita with CM_FAUDIO_NEON=1 (env.txt), so they can be measured against
# the scalar ones.
q=sys.argv[2]; t=open(q).read()
c='\t\tSDL_HasNEON()'
assert t.count(c) == 1, 'SDL_HasNEON call not found once'
t=t.replace(c, '#ifdef __vita__\n\t\t(SDL_getenv("CM_FAUDIO_NEON") != NULL && SDL_getenv("CM_FAUDIO_NEON")[0] == \'1\')\n#else\n\t\tSDL_HasNEON()\n#endif')
open(q,'w').write(t)
print('patched')
/* Charlie Murder Vita rebuild: vitaGL-backed replacements for the SDL_GL_* calls FNA3D makes,
 * plus the per-frame measurement (PERF lines) taken at the buffer swap.
 *
 * Settings (env.txt, all optional):
 *   SDL_VITA_VGL_RAM_POOL_MB      vitaGL RAM pool (textures/buffers that do not fit CDRAM)   default 144
 *   SDL_VITA_VGL_CDRAM_POOL_MB    vitaGL CDRAM (VMEM) pool                                    default 96
 *   SDL_VITA_VGL_PHYCONT_POOL_MB  vitaGL phycont pool                                         default 8
 *   CM_VGL_PARAM_BUFFER_MB        sceGxm parameter buffer                                     default: vitaGL's (16)
 *   CM_VGL_CIRCULAR_MB            vitaGL circular pools (per-frame vertex/uniform data)       default: vitaGL's (32)
 *   CM_SHADER_LOWP=1              GLSL translator uses half precision (vglUseLowPrecision)    default 0
 *   CM_TARGET_FPS=60              original 60 Hz game step (default: fixed 30 FPS)            default 30
 *   CM_SWAP_INTERVAL=n            force the swap interval (1 = 60 Hz vsync, 2 = fixed 30)     default 2 (0 if 60)
 *   CM_MEASURE=1                  turns on the measurements (PERF lines, GL counters, texture log): the final build
 *                                 measures nothing without it (2026-12-18: a port only to be played)
 *   CM_PERF_SECONDS=n             seconds between PERF lines                                  default 2 with CM_MEASURE, else 0
 * Our vitaGL build (build/build_vitagl.sh) adds:
 *   CM_VGL_GC_EXACT=1             forced GC waits for the GC thread instead of sleeping 1 s   default 1
 *   CM_VGL_DEPTH_CACHE=1          reuse hidden depth buffers by size across attachments       default 1
 *   CM_VGL_ALLOC_STATS=1          log vitaGL allocations grouped by caller                    default 0
 */
#include "cm_vita_gl.h"
#include "cm_host.h"
#include <SDL3/SDL.h>
#include <vitaGL.h>
#include <psp2/io/stat.h>
#include <psp2/kernel/processmgr.h>
#include <psp2/kernel/sysmem.h>
#include <psp2/kernel/threadmgr.h>
#include <pthread.h>
#include <psp2/gxm.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int cm_swap_interval = 1;
static int cm_forced_interval = 0;
static int cm_inited = 0;
static const int cm_w = 960, cm_h = 544;

static int env_int(const char *name, int def)
{
	const char *v = getenv(name);
	return (v && *v) ? atoi(v) : def;
}

bool CMVGL_SetAttribute(SDL_GLAttr attr, int value) { (void) attr; (void) value; return true; }

bool CMVGL_GetAttribute(SDL_GLAttr attr, int *value)
{
	switch (attr)
	{
	case SDL_GL_CONTEXT_PROFILE_MASK: *value = SDL_GL_CONTEXT_PROFILE_ES; break;
	case SDL_GL_CONTEXT_MAJOR_VERSION: *value = 2; break;
	case SDL_GL_CONTEXT_MINOR_VERSION: *value = 0; break;
	case SDL_GL_DEPTH_SIZE: *value = 24; break;   /* reported as D24S8: FNA3D's backbuffer format */
	case SDL_GL_STENCIL_SIZE: *value = 8; break;
	case SDL_GL_RED_SIZE: case SDL_GL_GREEN_SIZE: case SDL_GL_BLUE_SIZE: case SDL_GL_ALPHA_SIZE: *value = 8; break;
	case SDL_GL_DOUBLEBUFFER: *value = 1; break;
	default: *value = 0; break;
	}
	return true;
}

bool CMVGL_LoadLibrary(const char *path) { (void) path; return true; }

static void apply_interval(void)
{
	int n = cm_forced_interval > 0 ? cm_forced_interval : cm_swap_interval;
	if (n < 0) n = 1;   /* adaptive vsync is not available: plain vsync */
	eglSwapInterval(0, n);
}

SDL_GLContext CMVGL_CreateContext(SDL_Window *window)
{
	(void) window;
	if (!cm_inited)
	{
		/* 144: the 16 MiB come from the newlib heap (80 -> 64, cm_host.c). 144 with newlib at 80 left the game without
		 * memory (2026-12-14); with 128 the cemetery/shops area left only 11-12 MiB free (s19, 2026-12-17) */
		int ram = env_int("SDL_VITA_VGL_RAM_POOL_MB", 144);
		int cdram = env_int("SDL_VITA_VGL_CDRAM_POOL_MB", 96);   /* 104 does not fit on the Vita (no CDRAM pool at all, 2026-12-14 s5) */
		int phy = env_int("SDL_VITA_VGL_PHYCONT_POOL_MB", 8);
		int param = env_int("CM_VGL_PARAM_BUFFER_MB", 0);
		int circ = env_int("CM_VGL_CIRCULAR_MB", 0);
		/* fixed 30 FPS by default (FNA side: Game.cs, same CM_TARGET_FPS): present every second vblank */
		{ const char *fps = getenv("CM_TARGET_FPS"); cm_forced_interval = env_int("CM_SWAP_INTERVAL", (fps && !strcmp(fps, "60")) ? 0 : 2); }
		if (param > 0) vglSetParamBufferSize((uint32_t) param * 1024 * 1024);
		if (circ > 0) vglSetCircularPoolSize((uint32_t) circ * 1024 * 1024);
		{
			extern int vgl_cm_gc_exact, vgl_cm_depth_cache;
			vgl_cm_gc_exact = env_int("CM_VGL_GC_EXACT", 1);
			vgl_cm_depth_cache = env_int("CM_VGL_DEPTH_CACHE", 1);
			/* patch 4 (NPOT DXT buffers end at their last block): only while no mip levels are uploaded later,
			 * i.e. with the sprite mips skipped (FNA Texture2DReader, CM_TEX_MIPS unset). Off until measured on the Vita. */
			extern int vgl_cm_trim, vgl_cm_ms_lock;
			vgl_cm_ms_lock = env_int("CM_VGL_MS_LOCK", 1);
			{ const char *m = getenv("CM_TEX_MIPS"); vgl_cm_trim = env_int("CM_VGL_TRIM", 0) && !(m && !strcmp(m, "1")); }
			cm_log("GL vitaGL patches: gc exact %d, depth cache %d, trim %d, mspace lock %d, alloc stats %d",
			       vgl_cm_gc_exact, vgl_cm_depth_cache, vgl_cm_trim, vgl_cm_ms_lock, env_int("CM_VGL_ALLOC_STATS", 0));
		}
		/* vitaGL keys its shader cache on the GLSL before translation, so half precision needs its own cache */
		if (env_int("CM_FRAG_HALF", 0)) { vglSetShaderCachePath(CM_DATA_DIR "/shader_cache_fhalf"); sceIoMkdir(CM_DATA_DIR "/shader_cache_fhalf", 0777); }
		else { vglSetShaderCachePath(CM_DATA_DIR "/shader_cache"); sceIoMkdir(CM_DATA_DIR "/shader_cache", 0777); }
		/* CM_RT_SCENES_FBO / CM_RT_SCENES_MAIN (1..8, vitaGL default 1): scenes per frame of each render target
		 * (SceGxmRenderTargetParams.scenesPerFrame). With 1, a render target drawn to twice per frame (the bloom's
		 * 240x136 target), or again before the GPU finished the previous frame's scene on it, makes
		 * sceGxmBeginScene wait for the GPU: the CPU and the GPU stop overlapping. */
		{
			int rm = env_int("CM_RT_SCENES_MAIN", 1), rf = env_int("CM_RT_SCENES_FBO", 1);
			rm = rm < 1 ? 1 : rm > 8 ? 8 : rm; rf = rf < 1 ? 1 : rf > 8 ? 8 : rf;
			if (rm != 1 || rf != 1) { vglSetupRenderTargetScenesNum(rm, rf); cm_log("GL render target scenes per frame: main %d, fbo %d", rm, rf); }
		}
		uint64_t t0 = sceKernelGetProcessTimeWide();
		/* vitaGL's return value only says whether the resolution was clamped (GL_FALSE = normal init); pool
		 * allocations are not checked there, so the real check is the pool totals read right after */
		if (vglInitWithCustomSizes(0, cm_w, cm_h, ram * 1024 * 1024, cdram * 1024 * 1024,
		                           phy * 1024 * 1024, 0, SCE_GXM_MULTISAMPLE_NONE))
			cm_log("WARN vitaGL clamped the %dx%d resolution", cm_w, cm_h);
		{
			size_t got_c = vglMemTotal(VGL_MEM_VRAM) / (1024 * 1024), got_r = vglMemTotal(VGL_MEM_RAM) / (1024 * 1024);
			if (got_c + 1 < (size_t) cdram || got_r + 1 < (size_t) ram)
				cm_log("FAIL [VMEM-bound] vitaGL pools smaller than asked: cdram %u of %d MiB, ram %u of %d MiB",
				       (unsigned) got_c, cdram, (unsigned) got_r, ram);
		}
		if (env_int("CM_SHADER_LOWP", 0)) vglUseLowPrecision(GL_TRUE);
		cm_inited = 1;
		cm_log("GL vitaGL up in %.1f ms: pools ram %d / cdram %d / phycont %d MiB, param %s, circular %s, lowp %d, swap interval %s",
		       (sceKernelGetProcessTimeWide() - t0) / 1000.0, ram, cdram, phy,
		       param > 0 ? "custom" : "default", circ > 0 ? "custom" : "default", env_int("CM_SHADER_LOWP", 0),
		       cm_forced_interval > 0 ? "forced by CM_SWAP_INTERVAL" : "from the game");
		apply_interval();
		if (env_int("CM_SELFTEST_DXT", 0))
		{
			extern void cm_selftest_dxt_layouts(void);
			cm_selftest_dxt_layouts();   /* logs its results and exits the app */
		}
	}
	return (SDL_GLContext) (uintptr_t) 1;
}

bool CMVGL_DestroyContext(SDL_GLContext context)
{
	(void) context;
	/* this vitaGL has no teardown call: the context lives until the app exits */
	return true;
}

/* ---------------------------------------------------------------- GL calls FNA3D needs and vitaGL lacks */

static void cm_glBlendColor(GLfloat r, GLfloat g, GLfloat b, GLfloat a)
{
	static int warned;
	(void) r; (void) g; (void) b; (void) a;
	if (!warned) { warned = 1; cm_log("WARN glBlendColor is not supported by vitaGL: BlendState.BlendFactor is ignored"); }
}

static void cm_glDrawBuffers(GLsizei n, const GLenum *bufs)
{
	static int warned;
	(void) bufs;
	if (n > 1 && !warned) { warned = 1; cm_log("WARN glDrawBuffers(%d): vitaGL has no multiple render targets, only the first is drawn", (int) n); }
}

/* FNA Texture2DReader (CM_TEX_RAM): 1 around the upload of a texture that is seldom on screen, so vitaGL puts it in
 * RAM and leaves CDRAM for the area backgrounds and enemies (build_vitagl.sh patch 11) */
extern volatile int vgl_cm_tex_ram;
void cm_tex_prefer_ram(int on) { vgl_cm_tex_ram = on; }

static void tex_where_log(GLenum t, GLint l, GLsizei w, GLsizei h, GLsizei s, const void *d);
static void cm_glCompressedTexSubImage2D(GLenum target, GLint level, GLint x, GLint y, GLsizei w, GLsizei h,
                                         GLenum format, GLsizei size, const GLvoid *data)
{
	/* FNA3D uploads whole mip levels: a full-level update becomes a (re)definition of that level */
	if (x == 0 && y == 0)
	{
		glCompressedTexImage2D(target, level, format, w, h, 0, size, data);
		tex_where_log(target, level, w, h, size, data);
		return;
	}
	static int warned;
	if (!warned) { warned = 1; cm_log("WARN compressed texture partial update (%d,%d %dx%d) is not supported by vitaGL: skipped", x, y, w, h); }
}

/* vitaGL leaves the output untouched for queries it does not know (e.g. GL_MAX_DRAW_BUFFERS): FNA3D then reads
 * stack garbage and indexes its attachment arrays with it. Unknown queries get the answer of a single-target ES 2 GPU. */
static void cm_glGetIntegerv(GLenum pname, GLint *data)
{
	const GLint sentinel = 0x7eadbeef;
	data[0] = sentinel;
	glGetIntegerv(pname, data);
	if (data[0] != sentinel)
		return;
	GLint v;
	switch (pname)
	{
	case 0x8824: v = 1; break;   /* GL_MAX_DRAW_BUFFERS */
	case 0x8CDF: v = 1; break;   /* GL_MAX_COLOR_ATTACHMENTS */
	case 0x8D57: v = 1; break;   /* GL_MAX_SAMPLES */
	case 0x821D: v = 0; break;   /* GL_NUM_EXTENSIONS */
	case 0x8872: v = 16; break;  /* GL_MAX_TEXTURE_IMAGE_UNITS */
	case 0x8869: v = 16; break;  /* GL_MAX_VERTEX_ATTRIBS */
	default: v = 0; break;
	}
	data[0] = v;
	static GLenum warned[16];
	for (int i = 0; i < 16; i++)
	{
		if (warned[i] == pname) break;
		if (!warned[i]) { warned[i] = pname; cm_log("GL glGetIntegerv(0x%04x) unknown to vitaGL: answered %d", (unsigned) pname, (int) v); break; }
	}
}

/* ---------------------------------------------------------------- per-frame GL counters (PERF "gl" line)
 * Counting wrappers around the calls that cost CPU in vitaGL: draws, buffer and texture uploads, texture binds.
 * The time inside them is the driver's share of the main-thread CPU time. CM_GL_STATS=0 turns them off. */
static struct { unsigned draws, prims, bufs, binds, uploads, clears, fbs, unis, progs; uint64_t buf_bytes, up_bytes, us, draw_us, clear_us, fb_us, uni_us, prog_us; } gs;
static struct { unsigned updates; uint64_t update_us, draw_us, update_max, draw_max; } ms;   /* from CMPerf.cs */

void cm_perf_managed(int phase, long long us)
{
	if (us < 0) us = 0;
	if (phase == 0) { ms.updates++; ms.update_us += us; if ((uint64_t) us > ms.update_max) ms.update_max = us; }
	else { ms.draw_us += us; if ((uint64_t) us > ms.draw_max) ms.draw_max = us; }
}

#define GL_TIMED(call) do { uint64_t t0_ = sceKernelGetProcessTimeWide(); call; gs.us += sceKernelGetProcessTimeWide() - t0_; } while (0)
static void (*r_glDrawElements)(GLenum, GLsizei, GLenum, const void *);
static void (*r_glDrawArrays)(GLenum, GLint, GLsizei);
static void (*r_glDrawRangeElements)(GLenum, GLuint, GLuint, GLsizei, GLenum, const void *);
static void (*r_glClear)(GLbitfield);
static void (*r_glDrawRangeElementsBaseVertex)(GLenum, GLuint, GLuint, GLsizei, GLenum, const void *, GLint);
static void (*r_glBindFramebuffer)(GLenum, GLuint);
static void (*r_glUniform4fv)(GLint, GLsizei, const GLfloat *);
static void (*r_glUseProgram)(GLuint);
static void (*r_glBufferData)(GLenum, GLsizeiptr, const void *, GLenum);
static void (*r_glBufferSubData)(GLenum, GLintptr, GLsizeiptr, const void *);
static void (*r_glBindTexture)(GLenum, GLuint);
static void (*r_glTexImage2D)(GLenum, GLint, GLint, GLsizei, GLsizei, GLint, GLenum, GLenum, const void *);
static void (*r_glTexSubImage2D)(GLenum, GLint, GLint, GLint, GLsizei, GLsizei, GLenum, GLenum, const void *);
static void (*r_glCompressedTexImage2D)(GLenum, GLint, GLenum, GLsizei, GLsizei, GLint, GLsizei, const void *);
static int tr_draws = -1;   /* CM_TRACE_FRAMES: log the first draws (synced) */
static void tr_draw(const char *what, int c)
{
	if (tr_draws < 0) tr_draws = env_int("CM_TRACE_FRAMES", 0) ? 12 : 0;
	if (tr_draws > 0) { tr_draws--; cm_log("TRACE %s %d", what, c); cm_log_flush(1); }
}
static void w_glDrawElements(GLenum m, GLsizei c, GLenum t, const void *i)
{
	gs.draws++; gs.prims += c; tr_draw("before glDrawElements", c); GL_TIMED(r_glDrawElements(m, c, t, i));
	if (tr_draws >= 0 && tr_draws < 12 && tr_draws > 0) { cm_log("TRACE after glDrawElements"); cm_log_flush(1); }
}
/* ---- CM_GPU_SCENES=1 (diagnostic: it costs frame rate): GPU time per render target. vitaGL ends a scene (and
 * submits it) at the first clear or draw on the next target; right after that call sceGxmFinish waits for the GPU,
 * and the wait is about the GPU time of the scene just ended. The call itself is the "begin" time of the new target:
 * for the screen it includes waiting for a free display buffer. The screen's scene is timed the same way right
 * after vglSwapBuffers. Render targets are named by size. */
#define GSC_TEX 4096
extern SceGxmContext *gxm_context;   /* vitaGL */
static int gsc_on = -1, gsc_pending;
static GLuint gsc_bound;                          /* last texture bound (FNA3D binds before it defines one) */

/* CM_TEX_LOG (default on): where each compressed texture of 256 KiB or more was put, video memory (CDRAM) or the
 * slower RAM, with running totals; FNA's "CM texture <name>" line right after names it (s25: CDRAM full) */
static void tex_where_log(GLenum t, GLint l, GLsizei w, GLsizei h, GLsizei s, const void *d)
{
	static int tex_log = -1;
	static uint64_t tex_kb[3];
	static int tex_logged;
	if (tex_log < 0) tex_log = env_int("CM_TEX_LOG", env_int("CM_MEASURE", 0));
	if (tex_log && t == GL_TEXTURE_2D && l == 0 && d) {
		void *p = vglGetTexDataPointer(GL_TEXTURE_2D);
		SceKernelMemBlockInfo info;
		memset(&info, 0, sizeof info);
		info.size = sizeof info;
		int where = !p ? 2 : (sceKernelGetMemBlockInfoByAddr(p, &info) >= 0 && info.type == SCE_KERNEL_MEMBLOCK_TYPE_USER_CDRAM_RW) ? 0 : 1;
		tex_kb[where] += (uint64_t) s / 1024;
		if (s >= 256 * 1024 && tex_logged < 400) {
			tex_logged++;
			static const char *names[3] = { "CDRAM", "RAM", "no storage" };
			cm_log("GL texture %u %dx%d %d KiB in %s | compressed textures uploaded so far: CDRAM %llu KiB, RAM %llu KiB",
			       gsc_bound, w, h, s / 1024, names[where], (unsigned long long) tex_kb[0], (unsigned long long) tex_kb[1]);
		}
	}
}
static unsigned short gsc_w[GSC_TEX], gsc_h[GSC_TEX];
static GLuint gsc_fbo_tex;                        /* colour texture attached to FNA3D's framebuffer */
static int gsc_cur_w = -1, gsc_cur_h = -1, gsc_next_w = -1, gsc_next_h = -1;   /* -1 = the screen */
static struct { int w, h; unsigned n; uint64_t us, begin_us; } gsc[24];
static int gsc_n;
static void (*r_glFramebufferTexture2D)(GLenum, GLenum, GLenum, GLuint, GLint);
static int gsc_slot(int w, int h)
{
	int i;
	for (i = 0; i < gsc_n && (gsc[i].w != w || gsc[i].h != h); i++) ;
	if (i == gsc_n) { if (gsc_n == 24) return -1; gsc[i].w = w; gsc[i].h = h; gsc[i].n = 0; gsc[i].us = gsc[i].begin_us = 0; gsc_n++; }
	return i;
}
static void gsc_target(int w, int h)
{
	if (gsc_on < 0) gsc_on = env_int("CM_GPU_SCENES", 0);
	if (!gsc_on) return;
	gsc_next_w = w; gsc_next_h = h;
	gsc_pending = w != gsc_cur_w || h != gsc_cur_h;
}
/* after the first clear or draw on a new target (op_us: the time of that call) */
static void gsc_after_op(uint64_t op_us)
{
	gsc_pending = 0;
	uint64_t t0 = sceKernelGetProcessTimeWide();
	sceGxmFinish(gxm_context);
	uint64_t d = sceKernelGetProcessTimeWide() - t0;
	int i = gsc_slot(gsc_cur_w, gsc_cur_h), j = gsc_slot(gsc_next_w, gsc_next_h);
	if (i >= 0) { gsc[i].n++; gsc[i].us += d; }
	if (j >= 0) gsc[j].begin_us += op_us;
	gsc_cur_w = gsc_next_w; gsc_cur_h = gsc_next_h;
}
#define GSC_OP(call) do { if (gsc_pending) { uint64_t t0_ = sceKernelGetProcessTimeWide(); call; gsc_after_op(sceKernelGetProcessTimeWide() - t0_); } else { call; } } while (0)
static void gsc_after_swap(void)
{
	if (gsc_on <= 0) return;
	uint64_t t0 = sceKernelGetProcessTimeWide();
	sceGxmFinish(gxm_context);
	uint64_t d = sceKernelGetProcessTimeWide() - t0;
	int i = gsc_slot(gsc_cur_w, gsc_cur_h);
	if (i >= 0) { gsc[i].n++; gsc[i].us += d; }
	gsc_cur_w = gsc_cur_h = gsc_next_w = gsc_next_h = -1;
	gsc_pending = 0;
}
static int prof_fw, prof_fh;
static void gsc_fbo_target(int bound)
{
	if (!bound) { prof_fw = prof_fh = -1; }
	else if (gsc_fbo_tex && gsc_fbo_tex < GSC_TEX) { prof_fw = gsc_w[gsc_fbo_tex]; prof_fh = gsc_h[gsc_fbo_tex]; }
	if (!bound) gsc_target(-1, -1);
	else if (gsc_fbo_tex && gsc_fbo_tex < GSC_TEX) gsc_target(gsc_w[gsc_fbo_tex], gsc_h[gsc_fbo_tex]);
	else gsc_target(0, 0);
}
static int gsc_fbo_bound;

/* ---- CM_DRAW_PROFILE_AT=n (diagnostic): during present n and every 600 after it, glFinish before and after every draw and clear,
 * so each one's GPU time is measured alone (it includes a scene end and begin: a near constant per call). At the
 * next present the list is logged with the program, the texture on unit 0 (size, CDRAM or RAM), blending and target.
 * That frame looks broken on screen (every draw is its own scene). */
static int prof_at = -1, prof_on, prof_frame;
static GLuint prof_prog, prof_unit, prof_unit_tex[8];
static int prof_blend; static GLenum prof_bsrc, prof_bdst;
static struct { char kind; GLuint prog, tex; unsigned short tw, th; char tex_cdram; char blend; GLenum bsrc, bdst; int count, fw, fh; float ms; } prof[200];
static int prof_n;
static void (*r_glActiveTexture)(GLenum);
static void (*r_glEnable)(GLenum);
static void (*r_glDisable)(GLenum);
static void (*r_glBlendFuncSeparate)(GLenum, GLenum, GLenum, GLenum);
static void w_glActiveTexture(GLenum u) { prof_unit = u - GL_TEXTURE0; r_glActiveTexture(u); }
static void w_glEnable(GLenum c) { if (c == GL_BLEND) prof_blend = 1; r_glEnable(c); }
static void w_glDisable(GLenum c) { if (c == GL_BLEND) prof_blend = 0; r_glDisable(c); }
static void w_glBlendFuncSeparate(GLenum a, GLenum b, GLenum c, GLenum d) { prof_bsrc = a; prof_bdst = b; r_glBlendFuncSeparate(a, b, c, d); }
static int prof_tex_cdram(void)
{
	SceKernelMemBlockInfo info;
	memset(&info, 0, sizeof info);
	info.size = sizeof info;
	GLuint keep = prof_unit;
	if (keep != 0) glActiveTexture(GL_TEXTURE0);   /* vitaGL's own entry: not counted */
	void *p = vglGetTexDataPointer(GL_TEXTURE_2D);
	if (keep != 0) glActiveTexture(GL_TEXTURE0 + keep);
	if (!p || sceKernelGetMemBlockInfoByAddr(p, &info) < 0) return -1;
	return info.type == SCE_KERNEL_MEMBLOCK_TYPE_USER_CDRAM_RW;
}
#define PROF_OP(kind_, count_, call) do { \
	if (prof_on && prof_n < 200) { \
		glFinish(); \
		uint64_t pt0_ = sceKernelGetProcessTimeWide(); \
		call; \
		glFinish(); \
		float ms_ = (sceKernelGetProcessTimeWide() - pt0_) / 1000.0f; \
		GLuint t_ = prof_unit_tex[0]; \
		prof[prof_n].kind = kind_; prof[prof_n].prog = prof_prog; prof[prof_n].tex = t_; \
		prof[prof_n].tw = t_ < GSC_TEX ? gsc_w[t_] : 0; prof[prof_n].th = t_ < GSC_TEX ? gsc_h[t_] : 0; \
		prof[prof_n].tex_cdram = (char) prof_tex_cdram(); prof[prof_n].blend = (char) prof_blend; \
		prof[prof_n].bsrc = prof_bsrc; prof[prof_n].bdst = prof_bdst; prof[prof_n].count = count_; \
		prof[prof_n].fw = prof_fw; prof[prof_n].fh = prof_fh; prof[prof_n].ms = ms_; prof_n++; \
	} else { call; } } while (0)
static void prof_present(void)
{
	if (prof_at < 0) prof_at = env_int("CM_DRAW_PROFILE_AT", 0);
	if (prof_at <= 0) return;
	prof_frame++;
	if (prof_on)
	{
		float sum = 0;
		for (int i = 0; i < prof_n; i++) sum += prof[i].ms;
		cm_log("DRAWPROF frame %d: %d calls, %.1f ms in all (each includes a scene end/begin)", prof_frame - 1, prof_n, sum);
		for (int i = 0; i < prof_n; i++)
			cm_log("DRAWPROF %3d %s %6.2f ms | target %dx%d | prog %u | tex %u %dx%d %s | blend %d src 0x%x dst 0x%x | %d indices",
			       i, prof[i].kind == 'c' ? "clear" : "draw ", prof[i].ms, prof[i].fw, prof[i].fh, prof[i].prog,
			       prof[i].tex, prof[i].tw, prof[i].th, prof[i].tex_cdram == 1 ? "CDRAM" : prof[i].tex_cdram == 0 ? "RAM" : "?",
			       prof[i].blend, prof[i].bsrc, prof[i].bdst, prof[i].count);
		prof_on = 0;
	}
	if (prof_frame >= prof_at && (prof_frame - prof_at) % 600 == 0) { prof_on = 1; prof_n = 0; }   /* then every 600 presents */
}

/* timed into gs.us and into its own bucket */
#define GL_TIMED2(bucket, call) do { uint64_t t0_ = sceKernelGetProcessTimeWide(); call; uint64_t d_ = sceKernelGetProcessTimeWide() - t0_; gs.us += d_; gs.bucket += d_; } while (0)
/* FNA3D draws with glDrawRangeElements[BaseVertex]: the draws counted before (glDrawElements) were none */
static void w_glDrawRangeElementsBaseVertex(GLenum m, GLuint s, GLuint e, GLsizei c, GLenum t, const void *i, GLint b)
{ gs.draws++; gs.prims += c; tr_draw("before glDrawRangeElementsBaseVertex", c); GL_TIMED2(draw_us, PROF_OP('d', c, GSC_OP(r_glDrawRangeElementsBaseVertex(m, s, e, c, t, i, b)))); }
static void w_glDrawRangeElements(GLenum m, GLuint s, GLuint e, GLsizei c, GLenum t, const void *i)
{ gs.draws++; gs.prims += c; tr_draw("before glDrawRangeElements", c); GL_TIMED2(draw_us, PROF_OP('d', c, GSC_OP(r_glDrawRangeElements(m, s, e, c, t, i)))); }
static void w_glClear(GLbitfield b) { gs.clears++; GL_TIMED2(clear_us, PROF_OP('c', (int) b, GSC_OP(r_glClear(b)))); }

static void w_glUniform4fv(GLint l, GLsizei c, const GLfloat *v) { gs.unis++; GL_TIMED2(uni_us, r_glUniform4fv(l, c, v)); }
static void w_glUseProgram(GLuint p) { prof_prog = p; gs.progs++; GL_TIMED2(prog_us, r_glUseProgram(p)); }
static void w_glDrawArrays(GLenum m, GLint f, GLsizei c) { gs.draws++; gs.prims += c; tr_draw("before glDrawArrays", c); GL_TIMED(r_glDrawArrays(m, f, c)); }
/* CM_LAZY_ORPHAN=1: FNA3D updates a dynamic vertex buffer (every SpriteBatch flush) with glBufferData(whole size,
 * NULL) and then glBufferSubData(0, used part). vitaGL makes a new allocation of the WHOLE size for the first and
 * frees the old one later in its garbage collector: ~100 KB per flush, 64 flushes per frame in a game (6 MB per
 * frame, the GC thread at 18 ms per frame). Here the orphaning is held until the upload, and the new storage is
 * only as large as the data written (offset + size). A later plain glBufferSubData beyond that storage gets the
 * whole size back first (its old content is lost: FNA3D always orphans before writing these buffers anyway). */
#define LO_MAX 64
static struct { GLuint id; GLsizeiptr full, alloc; GLenum usage; int pending; } lo[LO_MAX];
static GLuint lo_array_bound;
static unsigned lo_held, lo_saved_kb;
/* on by default since session 14 (vertex data 10 MB -> 57 KB per frame, RAM pool 13 -> 39 MB free); CM_LAZY_ORPHAN=0 turns it off */
static int lo_on(void) { static int on = -1; if (on < 0) on = env_int("CM_LAZY_ORPHAN", 1); return on; }
static int lo_find(GLuint id, int make)
{
	int i, free_i = -1;
	if (!id) return -1;
	for (i = 0; i < LO_MAX; i++) {
		if (lo[i].id == id) return i;
		if (!lo[i].id && free_i < 0) free_i = i;
	}
	if (make && free_i >= 0) { lo[free_i].id = id; lo[free_i].pending = 0; lo[free_i].alloc = lo[free_i].full = 0; return free_i; }
	return -1;
}
static void (*r_glBindBuffer)(GLenum, GLuint);
static void w_glBindBuffer(GLenum t, GLuint b) { if (t == GL_ARRAY_BUFFER) lo_array_bound = b; r_glBindBuffer(t, b); }
static void (*r_glDeleteBuffers)(GLsizei, const GLuint *);
static void w_glDeleteBuffers(GLsizei n, const GLuint *b)
{
	for (GLsizei k = 0; k < n; k++) { int i = lo_find(b[k], 0); if (i >= 0) lo[i].id = 0; if (b[k] == lo_array_bound) lo_array_bound = 0; }
	r_glDeleteBuffers(n, b);
}
static void w_glBufferData(GLenum t, GLsizeiptr s, const void *d, GLenum u)
{
	if (t == GL_ARRAY_BUFFER && lo_on()) {
		int i = (!d && (u == GL_DYNAMIC_DRAW || u == GL_STREAM_DRAW)) ? lo_find(lo_array_bound, 1) : lo_find(lo_array_bound, 0);
		if (i >= 0 && !d && (u == GL_DYNAMIC_DRAW || u == GL_STREAM_DRAW)) {
			lo[i].full = s; lo[i].usage = u; lo[i].pending = 1; lo_held++;
			return;
		}
		if (i >= 0) lo[i].id = 0;   /* real data or a static buffer: no longer ours */
	}
	gs.bufs++; gs.buf_bytes += s; GL_TIMED(r_glBufferData(t, s, d, u));
}
static void w_glBufferSubData(GLenum t, GLintptr o, GLsizeiptr s, const void *d)
{
	if (t == GL_ARRAY_BUFFER && lo_on()) {
		int i = lo_find(lo_array_bound, 0);
		if (i >= 0 && lo[i].pending) {
			lo[i].pending = 0;
			lo[i].alloc = o + s;
			lo_saved_kb += (unsigned) ((lo[i].full - (o + s)) / 1024);
			gs.bufs++; gs.buf_bytes += s;
			if (o == 0) { GL_TIMED(r_glBufferData(t, s, d, lo[i].usage)); return; }
			GL_TIMED(r_glBufferData(t, o + s, NULL, lo[i].usage));
		} else if (i >= 0 && o + s > lo[i].alloc) {
			GL_TIMED(r_glBufferData(t, lo[i].full, NULL, lo[i].usage));
			lo[i].alloc = lo[i].full;
		}
	}
	gs.bufs++; gs.buf_bytes += s; GL_TIMED(r_glBufferSubData(t, o, s, d));
}
static void w_glBindFramebuffer(GLenum t, GLuint f) { gs.fbs++; GL_TIMED2(fb_us, r_glBindFramebuffer(t, f)); if (t != GL_READ_FRAMEBUFFER) { gsc_fbo_bound = f != 0; gsc_fbo_target(gsc_fbo_bound); } }
static void w_glFramebufferTexture2D(GLenum t, GLenum a, GLenum tt, GLuint x, GLint l)
{
	if (a == GL_COLOR_ATTACHMENT0) { gsc_fbo_tex = x; if (gsc_fbo_bound) gsc_fbo_target(1); }
	gs.fbs++; GL_TIMED2(fb_us, r_glFramebufferTexture2D(t, a, tt, x, l));
}
static void w_glBindTexture(GLenum t, GLuint x) { if (t == GL_TEXTURE_2D) { gsc_bound = x; if (prof_unit < 8) prof_unit_tex[prof_unit] = x; } gs.binds++; GL_TIMED(r_glBindTexture(t, x)); }
/* where the storage of a render-target-like texture (defined empty, 64x64 or more) lives: CDRAM or RAM */
static void gsc_where(GLsizei w, GLsizei h)
{
	static int logged;
	void *p = vglGetTexDataPointer(GL_TEXTURE_2D);
	SceKernelMemBlockInfo info;
	memset(&info, 0, sizeof info);
	info.size = sizeof info;
	SceUID b = p ? sceKernelFindMemBlockByAddr(p, 0) : -1;
	const char *where = !p ? "no storage" : (b < 0 || sceKernelGetMemBlockInfoByAddr(p, &info) < 0) ? "unknown"
		: info.type == SCE_KERNEL_MEMBLOCK_TYPE_USER_CDRAM_RW ? "CDRAM" : "RAM";
	if (logged++ < 48) cm_log("GL empty texture %u %dx%d: storage in %s", gsc_bound, w, h, where);
}
static void w_glTexImage2D(GLenum t, GLint l, GLint f, GLsizei w, GLsizei h, GLint b, GLenum fo, GLenum ty, const void *d)
{
	gs.uploads++; gs.up_bytes += (uint64_t) w * h * 4; GL_TIMED(r_glTexImage2D(t, l, f, w, h, b, fo, ty, d));
	if (t == GL_TEXTURE_2D && l == 0 && gsc_bound < GSC_TEX) { gsc_w[gsc_bound] = w; gsc_h[gsc_bound] = h; }
	if (t == GL_TEXTURE_2D && l == 0 && !d && w >= 64 && h >= 64) gsc_where(w, h);
}
static void w_glTexSubImage2D(GLenum t, GLint l, GLint x, GLint y, GLsizei w, GLsizei h, GLenum fo, GLenum ty, const void *d)
{ gs.uploads++; gs.up_bytes += (uint64_t) w * h * 4; GL_TIMED(r_glTexSubImage2D(t, l, x, y, w, h, fo, ty, d)); }
/* FNA3D creates a compressed texture empty (data NULL, every level) and fills it with glCompressedTexSubImage2D,
 * which vitaGL lacks (see cm_glCompressedTexSubImage2D: it re-defines the level with the data). vitaGL allocates and
 * zeroes the padded storage for the empty definition, and the re-definition allocates again and only queues the
 * first block for freeing 4 presented frames later: while loading (no frames) every texture costs twice its size.
 * CM_DXT_DEFER=1 (default) skips the empty definition, so the upload with data is the only allocation. */
static unsigned dxt_deferred;
static void w_glCompressedTexImage2D(GLenum t, GLint l, GLenum f, GLsizei w, GLsizei h, GLint b, GLsizei s, const void *d)
{
	static int defer = -1;
	if (defer < 0) defer = env_int("CM_DXT_DEFER", 1);
	if (t == GL_TEXTURE_2D && l == 0 && gsc_bound < GSC_TEX) { gsc_w[gsc_bound] = w; gsc_h[gsc_bound] = h; }   /* sizes for the diagnostics */
	if (!d && defer) { dxt_deferred++; return; }
	gs.uploads++; gs.up_bytes += s; GL_TIMED(r_glCompressedTexImage2D(t, l, f, w, h, b, s, d));
	tex_where_log(t, l, w, h, s, d);

}

/* every shader compile or program link that takes 5 ms or more is logged: vitaGL compiles GLSL to GXP with SceShaccCg
 * (or reads it from its shader cache, HAVE_SHADER_CACHE in build_vitagl.sh), which freezes a frame the first time
 * an effect is drawn */
static unsigned cm_shader_n; static double cm_shader_ms;
static void cm_shader_time(const char *what, GLuint id, SceUInt64 t0)
{
	double ms = (sceKernelGetProcessTimeWide() - t0) / 1000.0;
	cm_shader_n++; cm_shader_ms += ms;
	if (ms >= 5.0) cm_log("PERF shader %s %u: %.0f ms (%u so far, %.0f ms in all)", what, id, ms, cm_shader_n, cm_shader_ms);
}

/* CM_FRAG_HALF=1: fragment shaders in half precision (vitaGL's low-precision header, which maps float to half), vertex
 * shaders untouched (positions need full precision). vitaGL translates GLSL in glCompileShader. */
static void (*r_glCompileShader)(GLuint);
static void w_glCompileShader(GLuint s)
{
	static int on = -1;
	if (on < 0) on = env_int("CM_FRAG_HALF", 0);
	GLint type = 0;
	if (on) glGetShaderiv(s, GL_SHADER_TYPE, &type);
	if (type == GL_FRAGMENT_SHADER) vglUseLowPrecision(GL_TRUE);
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	r_glCompileShader(s);
	cm_shader_time("compile", s, t0);
	if (type == GL_FRAGMENT_SHADER) vglUseLowPrecision(GL_FALSE);
}

/* CM_FAST_MAPFX=1: the game's final colour filter (fx/main, MapFX: saturation, top/bottom tint, vignette burn,
 * brightness, gamma offset) as MojoShader writes it is 27 scalar operations per pixel on the whole screen. This is
 * the same arithmetic written with vectors, with the same uniforms, sampler and varying, so FNA binds it unchanged.
 * mix(a, a*burn, v) == a * (1 + v*(burn - 1)). */
static const char cm_mapfx_sig1[] = "uniform vec4 ps_uniforms_vec4[13];";
static const char cm_mapfx_sig2[] = "ps_r2.x = mix(ps_r1.y, ps_r1.w, ps_r1.x);";
static const char cm_mapfx_fast[] =
	"#version 100\n"
	"precision mediump float;\n"
	"precision mediump int;\n"
	"uniform vec4 ps_uniforms_vec4[13];\n"
	"uniform sampler2D ps_s0;\n"
	"varying highp vec4 io_5_0;\n"
	"void main()\n"
	"{\n"
	"	vec4 c = texture2D(ps_s0, io_5_0.xy);\n"
	"	vec2 d = io_5_0.xy - vec2(0.5);\n"
	"	float v = dot(d, d);\n"
	"	float g = (c.r + c.g + c.b) * (0.333333342 * ps_uniforms_vec4[0].x);\n"
	"	vec3 tint = vec3(ps_uniforms_vec4[1].x, ps_uniforms_vec4[2].x, ps_uniforms_vec4[3].x) * io_5_0.y\n"
	"		+ vec3(ps_uniforms_vec4[4].x, ps_uniforms_vec4[5].x, ps_uniforms_vec4[6].x);\n"
	"	vec3 col = (c.rgb * ps_uniforms_vec4[7].x + vec3(g)) * tint;\n"
	"	vec3 burn = vec3(ps_uniforms_vec4[9].x, ps_uniforms_vec4[10].x, ps_uniforms_vec4[11].x);\n"
	"	col *= vec3(1.0) + v * (burn - vec3(1.0));\n"
	"	gl_FragColor = vec4(col * ps_uniforms_vec4[8].x + vec3(ps_uniforms_vec4[12].x), c.a);\n"
	"}\n";
/* CM_BLOOM_MERGE=1: the same filter, after the bloom combine that the game's BloomCombine pass did in a separate
 * full-screen pass (FNA/src/Graphics/CMBloomMerge.cs): the bloom comes from texture unit 1 (ps_s1, set to unit 1
 * after the link, as MojoShader only knows the samplers of the original shader). With BloomCombine's parameters
 * (all intensities and saturations 1): base + bloom * (1 - saturate(base)). */
static const char cm_mapfx_merge[] =
	"#version 100\n"
	"precision mediump float;\n"
	"precision mediump int;\n"
	"uniform vec4 ps_uniforms_vec4[13];\n"
	"uniform sampler2D ps_s0;\n"
	"uniform sampler2D ps_s1;\n"
	"varying highp vec4 io_5_0;\n"
	"void main()\n"
	"{\n"
	"	vec4 c = texture2D(ps_s0, io_5_0.xy);\n"
	"	vec4 b = texture2D(ps_s1, io_5_0.xy);\n"
	"	c = c + b * (vec4(1.0) - clamp(c, 0.0, 1.0));\n"
	"	vec2 d = io_5_0.xy - vec2(0.5);\n"
	"	float v = dot(d, d);\n"
	"	float g = (c.r + c.g + c.b) * (0.333333342 * ps_uniforms_vec4[0].x);\n"
	"	vec3 tint = vec3(ps_uniforms_vec4[1].x, ps_uniforms_vec4[2].x, ps_uniforms_vec4[3].x) * io_5_0.y\n"
	"		+ vec3(ps_uniforms_vec4[4].x, ps_uniforms_vec4[5].x, ps_uniforms_vec4[6].x);\n"
	"	vec3 col = (c.rgb * ps_uniforms_vec4[7].x + vec3(g)) * tint;\n"
	"	vec3 burn = vec3(ps_uniforms_vec4[9].x, ps_uniforms_vec4[10].x, ps_uniforms_vec4[11].x);\n"
	"	col *= vec3(1.0) + v * (burn - vec3(1.0));\n"
	"	gl_FragColor = vec4(col * ps_uniforms_vec4[8].x + vec3(ps_uniforms_vec4[12].x), c.a);\n"
	"}\n";
static int cm_mapfx_swaps;
static GLuint cm_merge_shaders[8], cm_merge_progs[8];
static int bloom_merge_on(void) { static int on = -1; if (on < 0) on = env_int("CM_BLOOM_MERGE", 0); return on; }

static void (*r_glShaderSource)(GLuint, GLsizei, const GLchar *const *, const GLint *);
static void w_glShaderSource(GLuint s, GLsizei n, const GLchar *const *str, const GLint *len)
{
	static int on = -1;
	if (on < 0) on = env_int("CM_FAST_MAPFX", 0) || bloom_merge_on();
	/* MojoShader passes the length (mojoshader_opengl.c: glShaderSource(shader, 1, &output, &codelen)) */
	int match = 0;
	if (on && n == 1 && str && str[0]) {
		size_t l = (len && len[0] >= 0) ? (size_t) len[0] : strlen(str[0]);
		char *tmp = malloc(l + 1);
		if (tmp) {
			memcpy(tmp, str[0], l); tmp[l] = 0;
			match = strstr(tmp, cm_mapfx_sig1) && strstr(tmp, cm_mapfx_sig2);
			free(tmp);
		}
	}
	if (match) {
		const GLchar *fast = bloom_merge_on() ? cm_mapfx_merge : cm_mapfx_fast;
		cm_mapfx_swaps++;
		if (bloom_merge_on()) for (int k = 0; k < 8; k++) if (!cm_merge_shaders[k]) { cm_merge_shaders[k] = s; break; }
		cm_log("CM_FAST_MAPFX: final colour filter replaced (%d)%s", cm_mapfx_swaps, bloom_merge_on() ? ", with the bloom combine (CM_BLOOM_MERGE)" : "");
		r_glShaderSource(s, 1, &fast, NULL);
		return;
	}
	r_glShaderSource(s, n, str, len);
}

static void (*r_glAttachShader)(GLuint, GLuint);
static void w_glAttachShader(GLuint p, GLuint s)
{
	for (int k = 0; k < 8 && cm_merge_shaders[k]; k++)
		if (cm_merge_shaders[k] == s) { for (int j = 0; j < 8; j++) if (!cm_merge_progs[j] || cm_merge_progs[j] == p) { cm_merge_progs[j] = p; break; } break; }
	r_glAttachShader(p, s);
}
static void (*r_glLinkProgram)(GLuint);
static void w_glLinkProgram(GLuint p)
{
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	r_glLinkProgram(p);
	cm_shader_time("link", p, t0);
	for (int j = 0; j < 8 && cm_merge_progs[j]; j++)
		if (cm_merge_progs[j] == p) {
			/* vitaGL keeps sampler units per uniform, whatever program is current */
			GLint loc = glGetUniformLocation(p, "ps_s1");
			glUniform1i(loc, 1);
			cm_log("CM_BLOOM_MERGE: program %u links the merged filter, bloom sampler at %d -> unit 1", p, loc);
			break;
		}
}
static void *gl_stats_wrap(const char *proc, void *real)
{
	static int on = -1;
	if (on < 0) on = env_int("CM_GL_STATS", env_int("CM_MEASURE", 0)) || env_int("CM_TRACE_FRAMES", 0);
	if (!real) return real;
#define WRAP(n) if (!strcmp(proc, #n)) { r_##n = real; return (void *) w_##n; }
	WRAP(glCompressedTexImage2D)   /* always: it carries CM_DXT_DEFER */
	WRAP(glCompileShader)          /* always: it carries CM_FRAG_HALF */
	WRAP(glShaderSource)           /* always: it carries CM_FAST_MAPFX */
	WRAP(glAttachShader) WRAP(glLinkProgram)   /* always: CM_BLOOM_MERGE */
	WRAP(glBufferData) WRAP(glBufferSubData) WRAP(glBindBuffer) WRAP(glDeleteBuffers)   /* always: CM_LAZY_ORPHAN */
	if (!on) return real;
	WRAP(glDrawElements) WRAP(glDrawArrays) WRAP(glBindTexture)
	WRAP(glTexImage2D) WRAP(glTexSubImage2D)
	WRAP(glDrawRangeElements) WRAP(glDrawRangeElementsBaseVertex) WRAP(glClear) WRAP(glBindFramebuffer) WRAP(glUniform4fv) WRAP(glUseProgram) WRAP(glFramebufferTexture2D)
	WRAP(glActiveTexture) WRAP(glEnable) WRAP(glDisable) WRAP(glBlendFuncSeparate)
#undef WRAP
	return real;
}

SDL_FunctionPointer CMVGL_GetProcAddress(const char *proc)
{
	if (!strcmp(proc, "glGetIntegerv")) return (SDL_FunctionPointer) cm_glGetIntegerv;
	{
		void *real = vglGetProcAddress(proc);
		void *w = gl_stats_wrap(proc, real);
		if (w != real) return (SDL_FunctionPointer) w;
	}
	void *p = vglGetProcAddress(proc);
	if (p) return (SDL_FunctionPointer) p;
	if (!strcmp(proc, "glBlendColor")) return (SDL_FunctionPointer) cm_glBlendColor;
	if (!strcmp(proc, "glDrawBuffers")) return (SDL_FunctionPointer) cm_glDrawBuffers;
	if (!strcmp(proc, "glCompressedTexSubImage2D")) return (SDL_FunctionPointer) cm_glCompressedTexSubImage2D;
	cm_log("GL %s: not in vitaGL", proc);
	return NULL;
}

/* ---------------------------------------------------------------- per-frame measurement */

static uint64_t pf_last_swap_end, pf_window_start;
static unsigned pf_frames;

/* CM_STALL_DUMP_MS=n (diagnosis only): when no frame is presented for n ms after the first minute of play, a watchdog
 * thread logs it and crashes on purpose, so the Vita writes a crash dump holding every thread's registers: where the
 * game's thread (and the others) were stuck. s22/s23 (2026-12-18): freezes of 0.7-1.2 s in new areas, outside the
 * game's own code (CALLPROF sees ~80 ms of them), with the audio mixer stuck 0.2-0.3 s at the same time. */
static volatile uint64_t stall_last_present;
static volatile unsigned stall_presents;
static int stall_ms = -1;

static void *stall_thread(void *arg)
{
	(void) arg;
	for (;;)
	{
		sceKernelDelayThread(50 * 1000);
		uint64_t last = stall_last_present, now = sceKernelGetProcessTimeWide();
		if (stall_presents > 1800 && last && now > last && now - last > (uint64_t) stall_ms * 1000)
		{
			cm_log("STALL no frame for %llu ms (after %u frames): crashing on purpose for a dump of every thread",
			       (unsigned long long) ((now - last) / 1000), stall_presents);
			cm_log_flush(1);
			*(volatile int *) 8 = 0x5747;   /* data abort here; the dump shows the stuck threads too */
		}
	}
	return NULL;
}

static void cm_stall_watch(uint64_t now)
{
	if (stall_ms < 0)
	{
		stall_ms = env_int("CM_STALL_DUMP_MS", 0);
		if (stall_ms > 0)
		{
			pthread_t t;
			pthread_attr_t a;
			pthread_attr_init(&a);
			pthread_attr_setstacksize(&a, 16 * 1024);
			if (pthread_create(&t, &a, stall_thread, NULL) == 0) pthread_detach(t);
			pthread_attr_destroy(&a);
			cm_log("STALL watchdog on: a crash dump after %d ms without a frame", stall_ms);
		}
	}
	stall_last_present = now;
	stall_presents++;
}
static double pf_frame_sum, pf_frame_max, pf_swap_sum, pf_cpu_sum, pf_cpu_max;
static unsigned pf_over_budget;
static unsigned af_count, af_logged, af_failed;   /* vgl_alloc_fail_hook counters */
static uint64_t af_t0, af_wait_us;

static int current_interval(void)
{
	return cm_forced_interval > 0 ? cm_forced_interval : (cm_swap_interval > 0 ? cm_swap_interval : 1);
}

void cm_threads_report(uint64_t window_us, unsigned frames);   /* cm_threads.c */
static void perf_line(uint64_t now)
{
	double secs = (now - pf_window_start) / 1e6;
	cm_threads_report(now - pf_window_start, pf_frames);
	double fps = pf_frames / secs;
	double frame = pf_frame_sum / pf_frames, swap = pf_swap_sum / pf_frames, cpu = pf_cpu_sum / pf_frames;
	double budget = 1000.0 / 60.0 * current_interval();
	size_t vram_free = vglMemFree(VGL_MEM_VRAM), ram_free = vglMemFree(VGL_MEM_RAM);
	CMMemInfo mi;
	cm_mem_info(&mi);
	const char *tag, *why;
	if (vram_free < 1024 * 1024)
		tag = "[VMEM-bound]", why = "vitaGL CDRAM pool almost full: textures spill to slower RAM";
	else if (mi.newlib_free < 4u * 1024 * 1024 || mi.arena_free < 4u * 1024 * 1024)
		tag = "[RAM-bound]", why = "newlib heap or Mono arena almost full";
	else if (cpu > budget)
		tag = "[CPU-bound]", why = "game + FNA + driver work on the main thread exceeds the frame budget";
	else if (frame > budget * 1.05)
		tag = "[GPU-bound]", why = "CPU work fits but the frame waits for the GPU at the swap";
	else
		tag = "[ok]", why = "within budget";
	cm_log("PERF %u frames %.1f fps | frame avg %.1f max %.1f ms | swap wait %.1f ms | cpu avg %.1f max %.1f ms | budget %.1f ms, over %u | "
	       "vgl free cdram %u ram %u KiB | newlib free %u KiB | arena used %u KiB %s %s",
	       pf_frames, fps, frame, pf_frame_max, swap, cpu, pf_cpu_max, budget, pf_over_budget,
	       (unsigned) (vram_free / 1024), (unsigned) (ram_free / 1024), (unsigned) (mi.newlib_free / 1024),
	       (unsigned) (mi.arena_used / 1024), tag, why);
	{
		double f = pf_frames ? pf_frames : 1;
		cm_log("PERF split per frame: %.2f updates %.1f ms (max %.1f) | game draw %.1f ms (max %.1f) | in vitaGL %.1f ms: "
		       "%.0f draws %.0f verts, %.0f buffer uploads %.0f KiB, %.0f texture binds, %.1f texture uploads %.0f KiB",
		       ms.updates / f, ms.update_us / f / 1000.0, ms.update_max / 1000.0, ms.draw_us / f / 1000.0, ms.draw_max / 1000.0,
		       gs.us / f / 1000.0, gs.draws / f, gs.prims / f, gs.bufs / f, gs.buf_bytes / f / 1024.0, gs.binds / f,
		       gs.uploads / f, gs.up_bytes / f / 1024.0);
		cm_log("PERF gl per frame: draws %.1f ms | clears %.0f, %.1f ms | framebuffer binds %.0f, %.1f ms | uniform uploads %.0f, %.1f ms | "
		       "program binds %.0f, %.1f ms", gs.draw_us / f / 1000.0, gs.clears / f, gs.clear_us / f / 1000.0, gs.fbs / f, gs.fb_us / f / 1000.0,
		       gs.unis / f, gs.uni_us / f / 1000.0, gs.progs / f, gs.prog_us / f / 1000.0);
		if (lo_on()) { cm_log("PERF lazy orphan per frame: %.1f held, %.0f KiB not allocated", lo_held / f, lo_saved_kb / f); lo_held = 0; lo_saved_kb = 0; }
		if (gsc_on > 0 && gsc_n)
		{
			char buf[640];
			int o = 0;
			for (int i = 0; i < gsc_n && o < (int) sizeof buf - 64; i++)
			{
				if (gsc[i].w < 0) o += snprintf(buf + o, sizeof buf - o, " | screen");
				else o += snprintf(buf + o, sizeof buf - o, " | %dx%d", gsc[i].w, gsc[i].h);
				o += snprintf(buf + o, sizeof buf - o, " %.1fx gpu %.1f ms begin %.1f ms", gsc[i].n / f, gsc[i].us / f / 1000.0, gsc[i].begin_us / f / 1000.0);
				gsc[i].n = 0; gsc[i].us = gsc[i].begin_us = 0;
			}
			cm_log("PERF gpu per frame by render target (CM_GPU_SCENES, the waits slow the frame)%s", buf);
		}
		memset(&gs, 0, sizeof gs);
		memset(&ms, 0, sizeof ms);
	}
	extern int vgl_cm_skipped_uploads;   /* build_vitagl.sh patch 6 */
	if (af_count)
		cm_log("PERF vgl allocations that fit no pool: %u so far (%u failed), %.1f s spent in forced waits, %d uploads skipped "
		       "(texture without storage) [VMEM-bound]", af_count, af_failed, af_wait_us / 1e6, vgl_cm_skipped_uploads);
	cm_note_vgl_peaks(vglMemTotal(VGL_MEM_VRAM) - vram_free, vglMemTotal(VGL_MEM_RAM) - ram_free);
	pf_frames = 0;
	pf_frame_sum = pf_frame_max = pf_swap_sum = pf_cpu_sum = pf_cpu_max = 0;
	pf_over_budget = 0;
	pf_window_start = now;
}

/* Called by our vitaGL build (build_vitagl.sh, patch 1) when an allocation fits in no pool: vitaGL then waits
 * for the GPU and sleeps 1 s per garbage-collection retry (up to 4). what: bit0 gpu-side, bit2 recovered, bit3 failed. */
/* CM_VGL_ALLOC_STATS=1: every successful vitaGL allocation, grouped by return address (resolve the addresses
 * with build/find_shift.sh: the loader places the eboot about 4 KiB above the ELF addresses) */
static struct { void *caller; unsigned n, max; uint64_t bytes; uint8_t gpu; } as_tab[96];
static int as_count, as_on = -1, as_dropped;
void vgl_alloc_ok_hook(int what, size_t size, void *caller)
{
	if (as_on < 0) as_on = env_int("CM_VGL_ALLOC_STATS", 0);
	if (!as_on) return;
	int i;
	for (i = 0; i < as_count && as_tab[i].caller != caller; i++)
		;
	if (i == as_count)
	{
		if (as_count == 96) { as_dropped++; return; }
		as_tab[as_count].caller = caller;
		as_tab[as_count].gpu = what & 1;
		as_count++;
	}
	as_tab[i].n++;
	as_tab[i].bytes += size;
	if (size > as_tab[i].max) as_tab[i].max = (unsigned) size;
}

static void alloc_stats_dump(const char *when)
{
	if (as_on <= 0) return;
	static int done[96];
	uint64_t total = 0;
	for (int i = 0; i < as_count; i++) total += as_tab[i].bytes;
	cm_log("VGLSTATS %s: %u KiB allocated in total by %d call sites (cumulative, frees not subtracted)%s",
	       when, (unsigned) (total / 1024), as_count, as_dropped ? ", table full" : "");
	for (int k = 0; k < 24; k++)
	{
		int best = -1;
		for (int i = 0; i < as_count; i++)
			if (!done[i] && (best < 0 || as_tab[i].bytes > as_tab[best].bytes)) best = i;
		if (best < 0) break;
		done[best] = 1;
		cm_log("VGLSTATS   %p %s: %u allocations, %u KiB, largest %u bytes", as_tab[best].caller,
		       as_tab[best].gpu ? "gpu" : "cpu", as_tab[best].n, (unsigned) (as_tab[best].bytes / 1024), as_tab[best].max);
	}
	memset(done, 0, sizeof done);
}

void vgl_alloc_fail_hook(int what, size_t size, void *caller)
{
	if (af_count == 0) alloc_stats_dump("at the first allocation that fits no pool");
	uint64_t now = sceKernelGetProcessTimeWide();
	const char *side = (what & 1) ? "gpu" : "cpu";
	if (!(what & 12))
	{
		af_t0 = now;
		af_count++;
		/* No vglMemFree here: it reads the pools' mspace statistics without a lock while vitaGL's garbage
		 * collector thread, woken by this same failure, frees into them. On the Vita (2026-12-14, dumps of
		 * s2_base and s2_pack) that crashed in sceClibMspaceMallocStats during loading. The PERF line reports
		 * the free space at a quiet moment instead. */
		if (af_logged < 120)
			cm_log("VGL alloc %u bytes (%s side, asked from %p) fits no pool [VMEM-bound]", (unsigned) size, side, caller);
		return;
	}
	af_wait_us += now - af_t0;
	if (what & 8) af_failed++;
	if (af_logged < 120)
	{
		af_logged++;
		cm_log("VGL alloc %u bytes (%s side) %s after %.0f ms of forced GPU waits and GC [VMEM-bound]",
		       (unsigned) size, side, (what & 4) ? "recovered" : "FAILED (GL_OUT_OF_MEMORY)", (now - af_t0) / 1000.0);
			if (what & 8) cm_log_flush(1);   /* a failure is what precedes a crash: keep it on the card */
	}
}

/* end of the last present, read by the host's slow-frame watchdog */
volatile uint64_t cm_last_swap_us;

bool CMVGL_SwapWindow(SDL_Window *window)
{
	(void) window;
	static int perf_us = -1;
	if (perf_us < 0) perf_us = env_int("CM_PERF_SECONDS", env_int("CM_MEASURE", 0) ? 2 : 0) * 1000000;
	/* CM_TRACE_FRAMES=n: log (synced to the card) around the first n presents, to find where a crash happens */
	static int trace = -1, traced;
	if (trace < 0) trace = env_int("CM_TRACE_FRAMES", 0);
	if (traced < trace) { cm_log("TRACE present %d: before vglSwapBuffers", traced + 1); cm_log_flush(1); }
	uint64_t t0 = sceKernelGetProcessTimeWide();
	vglSwapBuffers(GL_FALSE);
	uint64_t t1 = sceKernelGetProcessTimeWide();
	gsc_after_swap();   /* CM_GPU_SCENES */
	prof_present();     /* CM_DRAW_PROFILE_AT */
	if (traced < trace) { traced++; cm_log("TRACE present %d: after vglSwapBuffers", traced); cm_log_flush(1); }
	cm_stall_watch(t1);
	if (pf_last_swap_end)
	{
		double frame = (t1 - pf_last_swap_end) / 1000.0;
		double swap = (t1 - t0) / 1000.0;
		double cpu = (t0 - pf_last_swap_end) / 1000.0;
		pf_frames++;
		pf_frame_sum += frame;
		pf_swap_sum += swap;
		pf_cpu_sum += cpu;
		if (frame > pf_frame_max) pf_frame_max = frame;
		if (cpu > pf_cpu_max) pf_cpu_max = cpu;
		if (frame > 1000.0 / 60.0 * current_interval() * 1.05) pf_over_budget++;
	}
	else
	{
		pf_window_start = t1;
		cm_log("GL first frame presented at %.1f s", t1 / 1e6);
		alloc_stats_dump("at the first frame");
	}
	{
		static uint64_t first;
		if (!first) first = t1;
		else if (first != 1 && t1 - first > 20000000) { alloc_stats_dump("20 s after the first frame"); first = 1; }
	}
	pf_last_swap_end = t1;
	cm_last_swap_us = t1;
	if (perf_us > 0 && pf_frames && t1 - pf_window_start >= (uint64_t) perf_us)
		perf_line(t1);
	return true;
}

bool CMVGL_SetSwapInterval(int interval)
{
	cm_swap_interval = interval;
	if (cm_inited) apply_interval();
	return true;
}

bool CMVGL_GetSwapInterval(int *interval) { *interval = current_interval(); return true; }

bool CMVGL_MakeCurrent(SDL_Window *window, SDL_GLContext context) { (void) window; (void) context; return true; }

bool CMVGL_GetWindowSizeInPixels(SDL_Window *window, int *w, int *h)
{
	(void) window;
	if (w) *w = cm_w;
	if (h) *h = cm_h;
	return true;
}

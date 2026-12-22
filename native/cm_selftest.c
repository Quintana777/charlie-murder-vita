/* Charlie Murder Vita rebuild: on-device check of GXM memory layouts for DXT5 (UBC3) textures.
 *
 * Why: vitaGL stores compressed textures swizzled and padded to powers of two (1748x1080 -> 2048x2048), which makes
 * the game's boot textures take 174 MiB instead of 104. A layout without that padding (tiled 32x32, or linear) would
 * save ~70 MiB, but how GXM addresses 4x4 blocks in those layouts is not documented. This test builds a 96x64 DXT5
 * texture whose every block is a solid, unique colour, stores it under each candidate layout, draws it 1:1 into a
 * framebuffer and reads the pixels back: a layout passes when every block lands where it belongs.
 *
 * Runs only with CM_SELFTEST_DXT=1 (env.txt), right after vitaGL init, logs "SELFTEST ..." lines and exits the app.
 */
#include "cm_host.h"
#include <vitaGL.h>
#include <psp2/gxm.h>
#include <psp2/kernel/processmgr.h>
#include <stdlib.h>
#include <string.h>

#define TW 96
#define TH 64
#define BW (TW / 4)
#define BH (TH / 4)

static void block_colour(int bx, int by, uint8_t *blk)
{
	/* DXT5: alpha 255 everywhere (a0 = a1 = 255, indices 0), colour c0 = c1 = unique RGB565, indices 0 */
	unsigned r = bx * 10, g = by * 15, b = 128;
	uint16_t c = (uint16_t) (((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
	memset(blk, 0, 16);
	blk[0] = 255; blk[1] = 255;
	blk[8] = c & 0xff; blk[9] = c >> 8; blk[10] = c & 0xff; blk[11] = c >> 8;
}

static unsigned morton(unsigned x, unsigned y, int x_odd)
{
	unsigned m = 0;
	for (int i = 0; i < 8; i++)
	{
		unsigned xb = (x >> i) & 1, yb = (y >> i) & 1;
		if (x_odd) m |= (yb << (2 * i)) | (xb << (2 * i + 1));
		else m |= (xb << (2 * i)) | (yb << (2 * i + 1));
	}
	return m;
}

enum { L_LINEAR, L_TILED_ROW, L_TILED_MORTON_XEVEN, L_TILED_MORTON_XODD, L_TILED_TEXELBYTE, L_COUNT };
static const char *lname[L_COUNT] = { "linear (block rows)", "tiled 32x32, blocks row-major", "tiled 32x32, blocks morton x-even",
                                      "tiled 32x32, blocks morton x-odd", "tiled 32x32 as 1-byte texels (Vita3K's reading)" };

/* memory offset (in bytes) of block (bx, by) under a layout */
static unsigned block_offset(int layout, int bx, int by)
{
	const unsigned tiles_w = (BW + 7) / 8;
	unsigned tile = (by / 8) * tiles_w + (bx / 8), in;
	switch (layout)
	{
	case L_LINEAR: return (by * BW + bx) * 16;
	case L_TILED_ROW: in = (by % 8) * 8 + (bx % 8); return (tile * 64 + in) * 16;
	case L_TILED_MORTON_XEVEN: in = morton(bx % 8, by % 8, 0); return (tile * 64 + in) * 16;
	case L_TILED_MORTON_XODD: in = morton(bx % 8, by % 8, 1); return (tile * 64 + in) * 16;
	default: return 0;
	}
}

static int run_layout(int layout, GLuint fbo_tex, GLuint fbo)
{
	const unsigned size = BW * BH * 16;
	uint8_t *data = vglAlloc(size, VGL_MEM_RAM);
	if (!data) { cm_log("SELFTEST %s: no memory", lname[layout]); return -1; }
	uint8_t blk[16];
	if (layout == L_TILED_TEXELBYTE)
	{
		/* Vita3K reads tiled BCn as 1-byte texels in 32x32 tiles, then as row-major blocks: write the inverse */
		uint8_t *lin = malloc(size);
		for (int by = 0; by < BH; by++)
			for (int bx = 0; bx < BW; bx++) { block_colour(bx, by, blk); memcpy(lin + (by * BW + bx) * 16, blk, 16); }
		const unsigned stride = TW, wt = TW / 32;   /* 1 byte per texel: a block row of 16 bytes = 16 texels */
		for (unsigned i = 0; i < size; i++)
		{
			unsigned x = i % stride, y = i / stride;
			unsigned off = (((x >> 5) + wt * (y >> 5)) << 10) | ((x & 31) | ((y & 31) << 5));
			data[off] = lin[i];
		}
		free(lin);
	}
	else
		for (int by = 0; by < BH; by++)
			for (int bx = 0; bx < BW; bx++) { block_colour(bx, by, blk); memcpy(data + block_offset(layout, bx, by), blk, 16); }

	GLuint tex;
	glGenTextures(1, &tex);
	glBindTexture(GL_TEXTURE_2D, tex);
	/* a normal 4x4 DXT5 upload gives the GL texture object its state; then its GXM descriptor is re-pointed */
	static uint8_t one[16];
	block_colour(0, 0, one);
	glCompressedTexImage2D(GL_TEXTURE_2D, 0, GL_COMPRESSED_RGBA_S3TC_DXT5_EXT, 4, 4, 0, 16, one);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
	SceGxmTexture *gt = vglGetGxmTexture(GL_TEXTURE_2D);
	int r = layout == L_LINEAR ? sceGxmTextureInitLinear(gt, data, SCE_GXM_TEXTURE_FORMAT_UBC3_ABGR, TW, TH, 0)
	                           : sceGxmTextureInitTiled(gt, data, SCE_GXM_TEXTURE_FORMAT_UBC3_ABGR, TW, TH, 0);
	if (r < 0)
	{
		cm_log("SELFTEST %s: GXM refuses the layout (0x%08x)", lname[layout], (unsigned) r);
		glDeleteTextures(1, &tex);
		return 0;
	}
	sceGxmTextureSetMinFilter(gt, SCE_GXM_TEXTURE_FILTER_POINT);
	sceGxmTextureSetMagFilter(gt, SCE_GXM_TEXTURE_FILTER_POINT);

	glBindFramebuffer(GL_FRAMEBUFFER, fbo);
	glViewport(0, 0, TW, TH);
	glClearColor(0, 0, 0, 0);
	glClear(GL_COLOR_BUFFER_BIT);
	static const float v[] = { -1, -1, 1, -1, -1, 1, 1, 1 }, t[] = { 0, 0, 1, 0, 0, 1, 1, 1 };
	glEnable(GL_TEXTURE_2D);
	glColor4f(1, 1, 1, 1);
	glEnableClientState(GL_VERTEX_ARRAY);
	glEnableClientState(GL_TEXTURE_COORD_ARRAY);
	glVertexPointer(2, GL_FLOAT, 0, v);
	glTexCoordPointer(2, GL_FLOAT, 0, t);
	glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
	static uint8_t px[TW * TH * 4];
	glReadPixels(0, 0, TW, TH, GL_RGBA, GL_UNSIGNED_BYTE, px);
	glDisableClientState(GL_VERTEX_ARRAY);
	glDisableClientState(GL_TEXTURE_COORD_ARRAY);
	glDisable(GL_TEXTURE_2D);

	int ok = 0, okflip = 0;
	for (int oy = 0; oy < BH; oy++)
		for (int ox = 0; ox < BW; ox++)
		{
			const uint8_t *p = px + (((oy * 4 + 2) * TW) + ox * 4 + 2) * 4;
			int bx = (p[0] + 5) / 10, by = (p[1] + 7) / 15;
			if (p[2] < 100 || p[2] > 150) continue;
			if (bx == ox && by == oy) ok++;
			if (bx == ox && by == BH - 1 - oy) okflip++;
		}
	int best = ok > okflip ? ok : okflip;
	cm_log("SELFTEST %s: %d of %d blocks in place%s -> %s", lname[layout], best, BW * BH, okflip > ok ? " (rows flipped by the FBO)" : "",
	       best == BW * BH ? "PASS" : "fail");
	glDeleteTextures(1, &tex);
	/* data stays allocated: the GPU may still read it; the app exits right after the test */
	return best == BW * BH;
}

void cm_selftest_dxt_layouts(void)
{
	cm_log("SELFTEST DXT5 layouts on a %dx%d texture (%dx%d blocks)", TW, TH, BW, BH);
	GLuint fbo_tex, fbo;
	glGenTextures(1, &fbo_tex);
	glBindTexture(GL_TEXTURE_2D, fbo_tex);
	glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, TW, TH, 0, GL_RGBA, GL_UNSIGNED_BYTE, NULL);
	glGenFramebuffers(1, &fbo);
	glBindFramebuffer(GL_FRAMEBUFFER, fbo);
	glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, fbo_tex, 0);
	glMatrixMode(GL_PROJECTION); glLoadIdentity();
	glMatrixMode(GL_MODELVIEW); glLoadIdentity();
	int passed = 0;
	for (int l = 0; l < L_COUNT; l++)
		passed += run_layout(l, fbo_tex, fbo) > 0;
	cm_log("SELFTEST done: %d layout(s) passed; exiting", passed);
	cm_log_flush(1);
	sceKernelExitProcess(0);
}

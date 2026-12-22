#!/bin/bash
# Own build of vitaGL (LGPL-3.0, github.com/Rinnegatamante/vitaGL) at the commit vitasdk's package was built from,
# with the same flags as vitasdk's recipe (make NO_DEBUG=1) plus small, documented patches.
# Every behaviour change is OFF unless the host turns it on (globals set from env.txt before vglInit), so one
# build serves for one-change-at-a-time measurements.
# Source clone: ~/cm-work/src/vitaGL (untouched); patched copy and the library: ~/cm-work/vgl.
# cm_build.sh links ~/cm-work/vgl/libvitaGL.a when it exists, vitasdk's otherwise.
set -euo pipefail
export VITASDK=$HOME/vitasdk PATH=$HOME/vitasdk/bin:$PATH
SRC=$HOME/cm-work/src/vitaGL
V=$HOME/cm-work/vgl
COMMIT=ee07531
[ "$(git -C $SRC rev-parse --short=7 HEAD)" = "$COMMIT" ] || { echo "vitaGL clone is not at $COMMIT"; exit 1; }
rm -rf $V/src && mkdir -p $V && cp -r $SRC $V/src && rm -rf $V/src/.git
cd $V/src

python3 - <<'EOF'
def patch(path, old, new, count=1):
    s = open(path).read()
    assert s.count(old) == count, (path, old[:60], s.count(old))
    open(path, 'w').write(s.replace(old, new))

G = 'source/utils/gpu_utils.c'
# Patch 1 (diagnostic): weak hooks for every allocation (ok) and for those that fit no pool (fail), with the size
# and the return address, so the host can log them. vgl_log itself only reaches the debug console.
patch(G, 'int unsafe_allocator_counter = 0;',
      '__attribute__((weak)) void vgl_alloc_fail_hook(int what, size_t size, void *caller) { (void)what; (void)size; (void)caller; }\n'
      '__attribute__((weak)) void vgl_alloc_ok_hook(int what, size_t size, void *caller) { (void)what; (void)size; (void)caller; }\n'
      '/* Patch 2: 1 = after forcing a GC cycle, wait for the GC thread to finish instead of sleeping 1 s */\n'
      'int vgl_cm_gc_exact = 0;\n'
      '\nint unsafe_allocator_counter = 0;')
for kind, bit in (('cpu', 0), ('gpu', 1)):
    head = ('void *gpu_alloc_mapped_aligned_for_%s(size_t alignment, size_t size) {\n\tvoid *res = gpu_alloc_mapped_aligned_for_%s_inner(alignment, size);\n'
            '\tif (res) {\n\t\treturn res;\n\t}\n\t\n') % (kind, kind)
    patch(G, head,
          ('void *gpu_alloc_mapped_aligned_for_%s(size_t alignment, size_t size) {\n\tvoid *res = gpu_alloc_mapped_aligned_for_%s_inner(alignment, size);\n'
           '\tvoid *cm_caller = __builtin_return_address(0);\n'
           '\tif (res) {\n\t\tvgl_alloc_ok_hook(%d, size, cm_caller);\n\t\treturn res;\n\t}\n\tvgl_alloc_fail_hook(%d, size, cm_caller);\n\t\n') % (kind, kind, bit, bit))
    tail = '\tunsafe_allocator_counter = 0;\n\tres = gpu_alloc_mapped_aligned_unsafe_for_%s(alignment, size);\n' % kind
    patch(G, tail, tail + '\tvgl_alloc_fail_hook(%d | (res ? 4 : 8), size, cm_caller);\n' % bit)

# Patch 2: the forced-GC path sleeps 1 s per retry (up to 4): wait exactly for the GC cycle instead (all tokens back).
patch(G, '\tsceKernelSignalSema(gc_mutex[0], 1);\n\tsceKernelDelayThread(1000000);\n',
      '\tsceKernelSignalSema(gc_mutex[0], 1);\n'
      '\tif (vgl_cm_gc_exact) {\n\t\tsceKernelWaitSema(gc_mutex[1], FRAME_PURGE_FREQ, NULL);\n\t\tsceKernelSignalSema(gc_mutex[1], FRAME_PURGE_FREQ);\n'
      '\t} else {\n\t\tsceKernelDelayThread(1000000);\n\t}\n', count=2)

# Patch 3: reuse hidden depth/stencil buffers by size. Each time a framebuffer's colour attachment changes size
# (FNA3D binds every render target to ONE framebuffer) vitaGL frees the hidden depth buffer and allocates a new one
# at the next scene. GXM does not load/store depth unless STORE_DEPTH_STENCIL (off), so contents are scratch and
# one buffer per size can be shared. Cached buffers are never freed (at most 8 sizes).
X = 'source/gxm.c'
patch(X, 'static void init_depth_stencil_buffer(',
      'int vgl_cm_depth_cache = 0;\n'
      'static struct { uint32_t n; GLboolean st; void *d, *s; } cm_ds[8];\nstatic int cm_ds_count;\n'
      'int vgl_cm_is_cached_depth(void *p) {\n\tfor (int i = 0; i < cm_ds_count; i++)\n\t\tif (p && (cm_ds[i].d == p || cm_ds[i].s == p))\n\t\t\treturn 1;\n\treturn 0;\n}\n'
      'static int cm_ds_find(uint32_t n, GLboolean st) {\n\tif (vgl_cm_depth_cache)\n\t\tfor (int i = 0; i < cm_ds_count; i++)\n\t\t\tif (cm_ds[i].n == n && cm_ds[i].st == st)\n\t\t\t\treturn i;\n\treturn -1;\n}\n'
      'static void init_depth_stencil_buffer(')
patch(X, '\tvoid *depth_buffer = gpu_alloc_mapped_aligned_for_gpu(SCE_GXM_DEPTHSTENCIL_SURFACE_ALIGNMENT, 4 * depth_stencil_samples);\n',
      '\tint cm_hit = cm_ds_find(depth_stencil_samples, has_stencil);\n'
      '\tvoid *depth_buffer = cm_hit >= 0 ? cm_ds[cm_hit].d : gpu_alloc_mapped_aligned_for_gpu(SCE_GXM_DEPTHSTENCIL_SURFACE_ALIGNMENT, 4 * depth_stencil_samples);\n')
patch(X, '\tvoid *stencil_buffer = has_stencil ? gpu_alloc_mapped_aligned_for_gpu(SCE_GXM_DEPTHSTENCIL_SURFACE_ALIGNMENT, depth_stencil_samples) : NULL;\n',
      '\tvoid *stencil_buffer = cm_hit >= 0 ? cm_ds[cm_hit].s : (has_stencil ? gpu_alloc_mapped_aligned_for_gpu(SCE_GXM_DEPTHSTENCIL_SURFACE_ALIGNMENT, depth_stencil_samples) : NULL);\n'
      '\tif (vgl_cm_depth_cache && cm_hit < 0 && depth_buffer && (!has_stencil || stencil_buffer) && cm_ds_count < 8) {\n'
      '\t\tcm_ds[cm_ds_count].n = depth_stencil_samples; cm_ds[cm_ds_count].st = has_stencil;\n'
      '\t\tcm_ds[cm_ds_count].d = depth_buffer; cm_ds[cm_ds_count].s = stencil_buffer; cm_ds_count++;\n\t}\n')
S = 'source/shared.h'
patch(S, 'static inline __attribute__((always_inline)) void mark_depth_stencil_as_dirty(SceGxmDepthStencilSurface *surface) {\n',
      'extern int vgl_cm_is_cached_depth(void *p);\n'
      'static inline __attribute__((always_inline)) void mark_depth_stencil_as_dirty(SceGxmDepthStencilSurface *surface) {\n'
      '\tif (vgl_cm_is_cached_depth(surface->depthData))\n\t\treturn;\n')
# Patch 4: trim NPOT DXT textures. vitaGL stores a compressed texture swizzled in square tiles of side
# T = min(po2(w), po2(h)) blocks laid along the longer axis, inside a buffer sized po2(w) x po2(h): a 2448x2560 DXT5 takes
# 16 MiB for 6 MiB of data. Writes (the swizzler) and GPU reads stop at block (w-1, h-1), whose swizzled index is
# tile * T * T + morton(x % T, y % T) (x on the odd bits), so the buffer can end right after that block. Only for a
# level-0 upload with data and no mip levels to come (the host sets vgl_cm_trim only when sprite mips are skipped).
patch(G, 'int unsafe_allocator_counter = 0;',
      '/* Patch 4 */\nint vgl_cm_trim = 0;\n'
      'static uint32_t cm_part1by1(uint32_t n) {\n\tn &= 0xffff;\n\tn = (n | (n << 8)) & 0x00ff00ff;\n\tn = (n | (n << 4)) & 0x0f0f0f0f;\n'
      '\tn = (n | (n << 2)) & 0x33333333;\n\tn = (n | (n << 1)) & 0x55555555;\n\treturn n;\n}\n'
      'static int cm_trimmed_size(uint32_t w, uint32_t h, uint32_t aligned_w, uint32_t aligned_h, SceGxmTextureFormat format, int full) {\n'
      '\tif (!vgl_cm_trim || aligned_w < 4 || aligned_h < 4 || (aligned_w == w && aligned_h == h))\n\t\treturn full;\n'
      '\tif (format != SCE_GXM_TEXTURE_FORMAT_UBC1_ABGR && format != SCE_GXM_TEXTURE_FORMAT_UBC2_ABGR && format != SCE_GXM_TEXTURE_FORMAT_UBC3_ABGR)\n\t\treturn full;\n'
      '\tuint32_t aw = aligned_w / 4, ah = aligned_h / 4, t = aw < ah ? aw : ah;\n'
      '\tuint32_t bs = (uint32_t)full / (aw * ah), xi = (w + 3) / 4 - 1, yi = (h + 3) / 4 - 1;\n'
      '\tuint32_t tile = aw >= ah ? xi / t : yi / t;\n'
      '\tuint32_t idx = tile * t * t + ((cm_part1by1(xi % t) << 1) | cm_part1by1(yi % t));\n'
      '\tuint32_t sz = ((idx + 1) * bs + 1023) & ~1023u;\n'
      '\treturn sz < (uint32_t)full ? (int)sz : full;\n}\n'
      '\nint unsafe_allocator_counter = 0;')
patch(G, '\t\ttex_height = h;\n\t\ttexture_data = gpu_alloc_mapped_for_gpu(tex_size);\n',
      '\t\ttex_height = h;\n\t\ttexture_data = gpu_alloc_mapped_for_gpu(data ? cm_trimmed_size(w, h, aligned_width, aligned_height, format, tex_size) : tex_size);\n')
# Patch 5: one lock around every sceClibMspace call. vitaGL (no HAVE_CUSTOM_HEAP) allocates on the main thread and
# frees on its garbage-collector thread with no lock of its own; on the Vita a pool-statistics call made while the
# GC thread freed crashed inside sceClibMspaceMallocStats (dumps s2_base, s2_pack). Uncontended LwMutex: well under
# a microsecond per allocation. vgl_cm_ms_lock = 0 (CM_VGL_MS_LOCK=0) turns it off.
M = 'source/utils/mem_utils.c'
patch(M, 'static void *mempool_mspace[VGL_MEM_ALL - 1] = {}; // sceClibMspace heaps',
      'static void *mempool_mspace[VGL_MEM_ALL - 1] = {}; // sceClibMspace heaps\n'
      'int vgl_cm_ms_lock = 1;\nstatic SceKernelLwMutexWork cm_ms_mtx;\nstatic int cm_ms_ready;\n'
      '#define CM_MS_LOCK() int cm_ms_on = cm_ms_ready && vgl_cm_ms_lock; if (cm_ms_on) sceKernelLockLwMutex(&cm_ms_mtx, 1, NULL);\n'
      '#define CM_MS_UNLOCK() if (cm_ms_on) sceKernelUnlockLwMutex(&cm_ms_mtx, 1);\n'
      '#define CM_MS_RET(expr) { CM_MS_LOCK() __typeof__(expr) cm_ms_r = (expr); CM_MS_UNLOCK() return cm_ms_r; }')
patch(M, '\t\t\t\tmempool_mspace[i] = sceClibMspaceCreate(mempool_addr[i], mempool_size[i]);\n',
      '\t\t\t\tif (!cm_ms_ready) {\n\t\t\t\t\tsceKernelCreateLwMutex(&cm_ms_mtx, "cm mspace lock", 0, 0, NULL);\n\t\t\t\t\tcm_ms_ready = 1;\n\t\t\t\t}\n'
      '\t\t\t\tmempool_mspace[i] = sceClibMspaceCreate(mempool_addr[i], mempool_size[i]);\n')
patch(M, '\t\tsceClibMspaceMallocStats(mempool_mspace[type], &stats);\n',
      '\t\t{ CM_MS_LOCK() sceClibMspaceMallocStats(mempool_mspace[type], &stats); CM_MS_UNLOCK() }\n')
patch(M, '\treturn sceClibMspaceMallocUsableSize(ptr);\n', '\tCM_MS_RET(sceClibMspaceMallocUsableSize(ptr))\n')
patch(M, '\t\tsceClibMspaceFree(mempool_mspace[type], ptr);\n',
      '\t{ CM_MS_LOCK() sceClibMspaceFree(mempool_mspace[type], ptr); CM_MS_UNLOCK() }\n')
patch(M, '\t\treturn sceClibMspaceMalloc(mempool_mspace[type], size);\n', '\t\tCM_MS_RET(sceClibMspaceMalloc(mempool_mspace[type], size))\n')
patch(M, '\t\treturn sceClibMspaceCalloc(mempool_mspace[type], num, size);\n', '\t\tCM_MS_RET(sceClibMspaceCalloc(mempool_mspace[type], num, size))\n')
patch(M, '\t\treturn sceClibMspaceMemalign(mempool_mspace[type], alignment, size);\n', '\t\tCM_MS_RET(sceClibMspaceMemalign(mempool_mspace[type], alignment, size))\n')
patch(M, '\treturn sceClibMspaceRealloc(mempool_mspace[type], ptr, size);\n', '\tCM_MS_RET(sceClibMspaceRealloc(mempool_mspace[type], ptr, size))\n')
# Patch 4b: the compressed mip path, when realloc fails, copied the full level-0 size out of the old buffer (an
# over-read once patch 4 trimmed it) and wrote into a NULL buffer when the new allocation failed too. Copy only what
# the old buffer holds, and keep the old texture if there is no room.
patch(G, '\t\t\t\ttexture_data = gpu_alloc_mapped_for_gpu(tex_size);\n'
         '\t\t\t\tconst int old_data_size = gpu_get_compressed_mipchain_size(mip_count, aligned_max_width, aligned_max_height, format);\n'
         '\t\t\t\tvgl_memcpy(texture_data, tex->data, old_data_size);\n',
      '\t\t\t\ttexture_data = gpu_alloc_mapped_for_gpu(tex_size);\n'
      '\t\t\t\tif (!texture_data)\n\t\t\t\t\treturn;\n'
      '\t\t\t\tint old_data_size = gpu_get_compressed_mipchain_size(mip_count, aligned_max_width, aligned_max_height, format);\n'
      '\t\t\t\tif ((size_t)old_data_size > vgl_malloc_usable_size(tex->data))\n\t\t\t\t\told_data_size = vgl_malloc_usable_size(tex->data);\n'
      '\t\t\t\tvgl_memcpy(texture_data, tex->data, old_data_size);\n')
# Patch 6: glTexSubImage2D on a texture whose storage could not be allocated. With SKIP_ERROR_HANDLING (vitaGL's
# NO_DEBUG build) the TEX_VALID check is compiled out, so after a glTexImage2D that failed for lack of memory the
# upload wrote through a NULL pointer: the Vita crash of 2026-12-14 (s3_base/s3_trim/s3_map dumps, textures.c:1247,
# loading the clothes). Now the upload is skipped (that texture stays missing), and the copy-on-write of a texture
# still in use keeps writing in place when there is no room for the copy.
X2 = 'source/textures.c'
patch(X2, '#ifdef HAVE_TEX_CACHE\n\trestore_tex_cache(tex);\n#endif\n\n#ifndef TEXTURES_SPEEDHACK\n\t// Copying the texture in a new mem location and dirtying old one\n',
      '\tif (tex->status != TEX_VALID || !tex->data) {\n\t\tvgl_cm_skipped_uploads++;\n\t\treturn;\n\t}\n'
      '#ifdef HAVE_TEX_CACHE\n\trestore_tex_cache(tex);\n#endif\n\n#ifndef TEXTURES_SPEEDHACK\n\t// Copying the texture in a new mem location and dirtying old one\n')
patch(X2, '\t\tvoid *texture_data = gpu_alloc_mapped_for_gpu(size);\n\t\tvgl_fast_memcpy(texture_data, tex->data, size);\n\t\tgpu_free_texture_data(tex);\n\t\tsceGxmTextureSetData(&tex->gxm_tex, texture_data);\n\t\ttex->data = texture_data;\n',
      '\t\tvoid *texture_data = gpu_alloc_mapped_for_gpu(size);\n\t\tif (texture_data) {\n\t\tvgl_fast_memcpy(texture_data, tex->data, size);\n\t\tgpu_free_texture_data(tex);\n\t\tsceGxmTextureSetData(&tex->gxm_tex, texture_data);\n\t\ttex->data = texture_data;\n\t\t}\n')
patch(X2, 'static inline __attribute__((always_inline)) void _glTexSubImage2D(',
      'int vgl_cm_skipped_uploads = 0;\nstatic inline __attribute__((always_inline)) void _glTexSubImage2D(')
# Patch 7: free space without sceClibMspaceMallocStats. With patch 5's lock in place it still crashed inside that call
# on the Vita (2026-12-14, s4 dumps: PERF line right after the first frame), so it is not a race: the call itself is
# unsafe here. Each pool now keeps its bytes in use (the chunk's usable size, under the same lock) and the free space
# is the pool size minus that (allocator overhead not counted: an estimate a little above the real free space).
patch(M, 'int vgl_cm_ms_lock = 1;\n', 'int vgl_cm_ms_lock = 1;\nstatic size_t cm_used[VGL_MEM_ALL];\n'
      '#define CM_MS_RET_T(t, expr) { CM_MS_LOCK() void *cm_ms_r = (expr); if (cm_ms_r) cm_used[t] += sceClibMspaceMallocUsableSize(cm_ms_r); CM_MS_UNLOCK() return cm_ms_r; }\n')
patch(M, '\t\tSceClibMspaceStats stats;\n\t\t{ CM_MS_LOCK() sceClibMspaceMallocStats(mempool_mspace[type], &stats); CM_MS_UNLOCK() }\n\t\treturn stats.capacity - stats.current_in_use;\n',
      '\t\tsize_t cm_u = cm_used[type];\n\t\treturn cm_u < mempool_size[type] ? mempool_size[type] - cm_u : 0;\n')
patch(M, '\t{ CM_MS_LOCK() sceClibMspaceFree(mempool_mspace[type], ptr); CM_MS_UNLOCK() }\n',
      '\t{ CM_MS_LOCK() cm_used[type] -= sceClibMspaceMallocUsableSize(ptr); sceClibMspaceFree(mempool_mspace[type], ptr); CM_MS_UNLOCK() }\n')
patch(M, '\t\tCM_MS_RET(sceClibMspaceMalloc(mempool_mspace[type], size))\n', '\t\tCM_MS_RET_T(type, sceClibMspaceMalloc(mempool_mspace[type], size))\n')
patch(M, '\t\tCM_MS_RET(sceClibMspaceCalloc(mempool_mspace[type], num, size))\n', '\t\tCM_MS_RET_T(type, sceClibMspaceCalloc(mempool_mspace[type], num, size))\n')
patch(M, '\t\tCM_MS_RET(sceClibMspaceMemalign(mempool_mspace[type], alignment, size))\n', '\t\tCM_MS_RET_T(type, sceClibMspaceMemalign(mempool_mspace[type], alignment, size))\n')
patch(M, '\tCM_MS_RET(sceClibMspaceRealloc(mempool_mspace[type], ptr, size))\n',
      '\t{\n\t\tCM_MS_LOCK()\n\t\tsize_t cm_old = sceClibMspaceMallocUsableSize(ptr);\n\t\tvoid *cm_r = sceClibMspaceRealloc(mempool_mspace[type], ptr, size);\n'
      '\t\tif (cm_r) {\n\t\t\tcm_used[type] -= cm_old;\n\t\t\tcm_used[type] += sceClibMspaceMallocUsableSize(cm_r);\n\t\t}\n\t\tCM_MS_UNLOCK()\n\t\treturn cm_r;\n\t}\n')
# Patch 8: a pool whose memory block could not be allocated (e.g. CDRAM 104 MiB on the Vita: user CDRAM is ~112 MiB
# and the display buffers come out of it first) kept its size, with no mspace behind it: every CDRAM allocation then
# fell to the RAM pool and the free-space query called sceClibMspaceMallocStats(NULL) (the s3/s4 crashes). Now such a
# pool gets size 0, so vglMemTotal reports it and the host logs it.
patch(M, '\t\t\tmempool_addr[i] = NULL;\n\t\t\tsceKernelGetMemBlockBase(mempool_id[i], &mempool_addr[i]);\n',
      '\t\t\tmempool_addr[i] = NULL;\n\t\t\tsceKernelGetMemBlockBase(mempool_id[i], &mempool_addr[i]);\n'
      '\t\t\tif (mempool_id[i] < 0 || !mempool_addr[i]) {\n\t\t\t\tmempool_addr[i] = NULL;\n\t\t\t\tmempool_size[i] = 0;\n\t\t\t}\n')
# Patch 9 (microSD safety): vitaGL's shader cache wrote each compiled shader straight into its final file: a crash or
# a power-off in the middle left a cut file that later boots would read as a valid shader. Now it is written to
# "<name>.tmp", checked (every byte written), flushed to the card, and only then renamed to its real name; on any
# error the .tmp is deleted and nothing is cached (the shader is just compiled again next time).
C = 'source/custom_shaders.c'
patch(C, '\tSceUID f = sceIoOpen(cache_fname, SCE_O_CREAT | SCE_O_WRONLY | SCE_O_TRUNC, 0777);\n\tsize_t sz;\n\tvoid *buf = serialize_shader(NULL, &sz, s, save_bindings);\n\tsceIoWrite(f, buf, sz);\n\tsceIoClose(f);\n\tvgl_free(buf);\n',
      '\tsize_t sz;\n\tvoid *buf = serialize_shader(NULL, &sz, s, save_bindings);\n'
      '\tchar cm_tmp[300];\n\tsnprintf(cm_tmp, sizeof(cm_tmp), "%s.tmp", cache_fname);\n'
      '\tSceUID f = sceIoOpen(cm_tmp, SCE_O_CREAT | SCE_O_WRONLY | SCE_O_TRUNC, 0777);\n'
      '\tif (f >= 0) {\n\t\tint cm_ok = buf && sceIoWrite(f, buf, sz) == (int)sz && sceIoSyncByFd(f, 0) >= 0;\n\t\tsceIoClose(f);\n'
      '\t\tif (!cm_ok || sceIoRename(cm_tmp, cache_fname) < 0)\n\t\t\tsceIoRemove(cm_tmp);\n\t}\n\tvgl_free(buf);\n')
# Patch 10 (microSD safety): the fixed-function shader cache lived in ux0:data/shader_cache (shared by every vitaGL
# app, outside the game's folder); vglInit created folders there on every boot. It now lives in the game's own
# folder, so the game writes nowhere but ux0:data/cmrebuild. (FNA always draws with its own shaders, so the
# fixed-function pipeline, and this cache, should never be used.)
for path in ('source/vgl.c', 'source/ffp.c'):
    s = open(path).read()
    assert 'ux0:data/shader_cache/v%d' in s, path
    s = s.replace('sceIoMkdir("ux0:data/shader_cache", 0777);', 'sceIoMkdir("ux0:data/cmrebuild/ffp_cache", 0777);')
    open(path, 'w').write(s.replace('ux0:data/shader_cache/v%d', 'ux0:data/cmrebuild/ffp_cache/v%d'))
# Patch 11: vgl_cm_tex_ram = 1 puts the next compressed textures in RAM first (CDRAM only if RAM is full). The host
# sets it around the upload of textures that are seldom on screen (outfits, title art), so the CDRAM they took at
# boot stays free for the area backgrounds and enemies loaded later (s26, 2026-12-18: outfits filled CDRAM at boot,
# every background and enemy of the areas went to RAM).
patch(G, 'int unsafe_allocator_counter = 0;',
      '/* Patch 11 */\nvolatile int vgl_cm_tex_ram = 0;\n\nint unsafe_allocator_counter = 0;')
patch(G, '\t\ttexture_data = gpu_alloc_mapped_for_gpu(data ? cm_trimmed_size(',
      '\t\ttexture_data = (vgl_cm_tex_ram ? gpu_alloc_mapped_for_cpu : gpu_alloc_mapped_for_gpu)(data ? cm_trimmed_size(')
print("patches 1-11 applied")
EOF

# NO_SPLASHSCREEN=1: no vitaGL boot splash (a GXM context + thread that draws a spinning logo until the first frame:
# CPU/GPU taken from the game's load, and Vita3K crashes in it). VGL_SPLASH=1 builds it back.
SPL="NO_SPLASHSCREEN=1"; [ "${VGL_SPLASH:-0}" = 1 ] && SPL=""
# HAVE_SHADER_CACHE: each shader that vitaGL compiles (GLSL -> GXP with SceShaccCg, 0.1-0.7 s each on the Vita: the
# freezes the first time an effect appears) is saved in ux0:data/cmrebuild/shader_cache/ (cm_vita_gl.c sets the path) and read back next time.
SPL="$SPL HAVE_SHADER_CACHE=1"
make -s NO_DEBUG=1 $SPL -j$(nproc) > $V/build.log 2>&1 || { grep -E 'error' $V/build.log | head -20; tail -10 $V/build.log; exit 1; }
cp libvitaGL.a $V/libvitaGL.a
echo "vitaGL $COMMIT built: $(stat -c %s $V/libvitaGL.a) bytes"

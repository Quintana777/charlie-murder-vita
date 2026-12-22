/* Charlie Murder Vita rebuild: what the host shares with the other native pieces. */
#ifndef CM_HOST_H
#define CM_HOST_H
#include <stddef.h>
#include <stdint.h>

#define CM_DATA_DIR "ux0:data/cmrebuild"        /* our log, env.txt, config, saves, shader cache */
#define CM_GAME_DIR "ux0:data/cmport/game"      /* the game's content, installed by the original port (read only) */

/* One log line (printf format). Lines are buffered in RAM and written in blocks (no sync per line);
 * a line starting with "FAIL" or "WARN" is written and synced right away. */
void cm_log(const char *fmt, ...) __attribute__((format(printf, 1, 2)));
/* Write the buffered lines now; sync = 1 also flushes the file to the card. */
void cm_log_flush(int sync);

typedef struct {
	size_t newlib_total, newlib_free;
	size_t arena_total, arena_used, arena_free;
	size_t user_free;                    /* sceKernelGetFreeMemorySize: what is left outside every pool */
} CMMemInfo;
void cm_mem_info(CMMemInfo *mi);
/* peaks of the vitaGL pools in use (bytes), reported in the summary at exit */
void cm_note_vgl_peaks(size_t vram_used, size_t ram_used);

#endif

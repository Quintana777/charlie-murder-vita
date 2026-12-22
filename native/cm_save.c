/* Charlie Murder Vita rebuild: atomic save writes.
 *
 * The game writes its saves in place (Store.Write: File.Open(path, OpenOrCreate, Write), then the data): a crash, a
 * forced power-off or a full card in the middle leaves a half-written save. Every file the game opens for writing in
 * its save folder (ux0:data/cmrebuild/save/), its settings folder (config/), cm_options.txt or achievements.txt is written instead to "<name>.tmp"; when the game closes it, the data is
 * flushed to the card (sceIoSyncByFd), the old save is renamed to "<name>.bak", the new one takes its name and the
 * .bak is deleted. At any moment the folder holds a whole save: the old one (as itself or as .bak) or the new one.
 * An open of a save that is missing while its .bak exists (power lost between the two renames) puts the .bak back.
 *
 * The game's file format is not touched: the bytes are the ones the game wrote (with OpenOrCreate the old file kept
 * any bytes past the new end; here the file ends where the game's data ends, which the game never reads).
 * Linked with --wrap=SystemNative_Open --wrap=SystemNative_Close (the runtime's own calls, from the P/Invoke table).
 * CM_SAVE_ATOMIC=0 in env.txt turns it off. One "SAVE" log line per write.
 */
#include "cm_host.h"
#include <psp2/io/fcntl.h>
#include <psp2/io/stat.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define PAL_O_ACCESS_MODE_MASK 0x000F
#define PAL_O_WRONLY 0x0001
#define PAL_O_CREAT 0x0020
#define PAL_O_EXCL 0x0040
#define PAL_O_TRUNC 0x0080

intptr_t __real_SystemNative_Open(const char *path, int32_t flags, int32_t mode);
int32_t __real_SystemNative_Close(intptr_t fd);

#define SV_TRACK 8
static struct { intptr_t fd; char path[256]; } sv[SV_TRACK];
static volatile int sv_n;
static int sv_state;   /* 0 = not read yet, 1 = on, -1 = off */
static unsigned sv_lines;
static pthread_mutex_t sv_lock = PTHREAD_MUTEX_INITIALIZER;

/* "/ux0:data/..." (how .NET passes Vita paths) -> "ux0:data/..." for sceIo. As in the runtime's shim, the last
 * "<device>:" component wins: a relative path made absolute by .NET comes as "/app0:/ux0:data/..." or similar (the
 * rebuild's achievements.txt, 2026-12-18: its rename used the whole path and failed, leaving only the .tmp) */
static const char *sce_path(const char *p)
{
	const char *colon = strrchr(p, ':');
	if (!colon) return p;
	const char *s = colon;
	while (s > p && s[-1] != '/') s--;
	return s;
}

static int is_save(const char *p)
{
	/* the saves, the game's settings (config/), the rebuild's own options file and its achievements */
	if (!strstr(p, "data/cmrebuild/save/") && !strstr(p, "data/cmrebuild/config/") && !strstr(p, "data/cmrebuild/cm_options.txt") &&
	    !strstr(p, "data/cmrebuild/achievements.txt")) return 0;
	size_t n = strlen(p);
	if (n + 5 > sizeof(sv[0].path)) return 0;
	return !(n > 4 && (!strcmp(p + n - 4, ".tmp") || !strcmp(p + n - 4, ".bak")));
}

static int exists(const char *p)
{
	SceIoStat st;
	return sceIoGetstat(p, &st) >= 0;
}

intptr_t __wrap_SystemNative_Open(const char *path, int32_t flags, int32_t mode)
{
	if (!sv_state) { const char *e = getenv("CM_SAVE_ATOMIC"); sv_state = (e && !strcmp(e, "0")) ? -1 : 1; }
	if (sv_state < 0 || !path || !is_save(path))
		return __real_SystemNative_Open(path, flags, mode);

	char bak[264], tmp[264];
	const char *real = sce_path(path);
	snprintf(bak, sizeof bak, "%s.bak", real);
	if (!exists(real) && exists(bak))
	{
		int r = sceIoRename(bak, real);
		cm_log("SAVE %s was missing: restored from its .bak (0x%08x)", real, (unsigned) r);
	}
	int writing = (flags & PAL_O_ACCESS_MODE_MASK) == PAL_O_WRONLY && (flags & (PAL_O_CREAT | PAL_O_TRUNC)) &&
	              !(flags & PAL_O_EXCL);
	if (!writing)
		return __real_SystemNative_Open(path, flags, mode);

	snprintf(tmp, sizeof tmp, "%s.tmp", path);
	intptr_t fd = __real_SystemNative_Open(tmp, flags | PAL_O_CREAT | PAL_O_TRUNC, mode);
	if (fd < 0)
	{
		cm_log("SAVE cannot open %s.tmp: writing the save in place", real);
		return __real_SystemNative_Open(path, flags, mode);
	}
	pthread_mutex_lock(&sv_lock);
	int i;
	for (i = 0; i < SV_TRACK && sv[i].fd; i++) ;
	if (i < SV_TRACK) { sv[i].fd = fd; strcpy(sv[i].path, path); sv_n++; }
	pthread_mutex_unlock(&sv_lock);
	if (i == SV_TRACK)
	{
		/* more saves open at once than tracked: fall back to the game's own in-place write */
		__real_SystemNative_Close(fd);
		sceIoRemove(sce_path(tmp));
		return __real_SystemNative_Open(path, flags, mode);
	}
	return fd;
}

int32_t __wrap_SystemNative_Close(intptr_t fd)
{
	if (!sv_n)
		return __real_SystemNative_Close(fd);
	char path[256];
	int i;
	pthread_mutex_lock(&sv_lock);
	for (i = 0; i < SV_TRACK && sv[i].fd != fd; i++) ;
	if (i < SV_TRACK) { strcpy(path, sv[i].path); sv[i].fd = 0; sv_n--; }
	pthread_mutex_unlock(&sv_lock);
	if (i == SV_TRACK)
		return __real_SystemNative_Close(fd);

	int sync = sceIoSyncByFd((SceUID) fd, 0);
	SceIoStat st;
	int size = sceIoGetstatByFd((SceUID) fd, &st) >= 0 ? (int) st.st_size : -1;
	int32_t res = __real_SystemNative_Close(fd);

	const char *real = sce_path(path);
	char tmp[264], bak[264];
	snprintf(tmp, sizeof tmp, "%s.tmp", real);
	snprintf(bak, sizeof bak, "%s.bak", real);
	int r1 = 0, r2;
	sceIoRemove(bak);
	if (exists(real)) r1 = sceIoRename(real, bak);
	r2 = sceIoRename(tmp, real);
	if (r2 >= 0)
		sceIoRemove(bak);
	else if (r1 >= 0)
		sceIoRename(bak, real);   /* the new save could not take its name: the old one stays */
	if (sv_lines < 100 || r2 < 0)
	{
		sv_lines++;
		const char *name = strrchr(real, '/');
		cm_log("SAVE %s: %d bytes, flushed %s, %s", r2 >= 0 && name ? name + 1 : real, size, sync >= 0 ? "ok" : "FAILED",
		       r2 >= 0 ? "in place (old copy replaced at once)" : "FAILED to replace the old save, which is kept");
	}
	return res;
}

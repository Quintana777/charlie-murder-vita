/* Per-thread and per-core CPU load, and the audio thread's time per frame (PERF "threads" line).
 *
 * Every thread of the process is created through sceKernelCreateThread (SDL3's threads, pthreads for Mono and FAudio),
 * so the link wraps it (-Wl,--wrap=sceKernelCreateThread) and keeps each new thread's id and name. At every PERF line
 * the run time of each known thread (SceKernelThreadInfo.runClocks, microseconds) is read again: its growth over the
 * window is that thread's CPU time. Threads pinned to one core add to that core; threads allowed on several cores are
 * counted under the core they last ran on (marked "~"), which is an approximation.
 * The audio threads (name containing "audio", any case) are also summed into "audio ms per frame": the rule is < 1 ms.
 * CM_THREAD_STATS=0 turns the report off (the wrap stays, it only records). */
#include <psp2/kernel/threadmgr.h>
#include <stdint.h>
#include <string.h>
#include <ctype.h>
#include <stdio.h>

#include <stdlib.h>
#include "cm_host.h"
static int env_int(const char *name, int def) { const char *v = getenv(name); return v && *v ? atoi(v) : def; }

#define MAXT 64
static struct { SceUID id; char name[32]; uint64_t last; int dead; } th[MAXT];
static int nth;
static volatile int th_lock;

SceUID __real_sceKernelCreateThread(const char *name, SceKernelThreadEntry entry, int prio, SceSize stack, SceUInt attr,
                                    int affinity, const SceKernelThreadOptParam *opt);

static void add_thread(SceUID id, const char *name)
{
	while (__sync_lock_test_and_set(&th_lock, 1)) ;
	if (nth < MAXT) {
		th[nth].id = id;
		strncpy(th[nth].name, name ? name : "?", sizeof th[nth].name - 1);
		th[nth].name[sizeof th[nth].name - 1] = 0;
		th[nth].last = 0;
		th[nth].dead = 0;
		nth++;
	}
	__sync_lock_release(&th_lock);
}

/* CM_AUDIO_CORE (default 0, -1 leaves it to the system): SDL's audio device thread ("SDLAudioP..") is pinned to that
 * core, and cm_host.c keeps the game's main thread off it. In s19 core 0 was idle (1-3 %) while the main thread and the
 * mixer (up to 13.5 ms per frame in the band area) moved between cores 1 and 2, sometimes landing on the same one. */
int cm_audio_core(void)
{
	static int c = -2;
	if (c == -2) { c = env_int("CM_AUDIO_CORE", 0); if (c > 2) c = -1; }
	return c;
}

SceUID __wrap_sceKernelCreateThread(const char *name, SceKernelThreadEntry entry, int prio, SceSize stack, SceUInt attr,
                                    int affinity, const SceKernelThreadOptParam *opt)
{
	if (name && !strncmp(name, "SDLAudio", 8) && cm_audio_core() >= 0)
		affinity = 0x10000 << cm_audio_core();
	SceUID id = __real_sceKernelCreateThread(name, entry, prio, stack, attr, affinity, opt);
	if (id >= 0) add_thread(id, name);
	return id;
}

static int core_of(int mask, int last_cpu, int *exact)
{
	/* user affinity bits are 0x10000 << core (cores 0-2 for applications, 3 is the system's) */
	int m = (mask >> 16) & 0xf;
	if (m == 1 || m == 2 || m == 4 || m == 8) { *exact = 1; return m == 1 ? 0 : m == 2 ? 1 : m == 4 ? 2 : 3; }
	*exact = 0;
	return last_cpu >= 0 && last_cpu < 4 ? last_cpu : 3;
}

static int has_audio(const char *s)
{
	static const char k[] = "audio";
	for (; *s; s++) {
		int i = 0;
		while (k[i] && s[i] && tolower((unsigned char) s[i]) == k[i]) i++;
		if (!k[i]) return 1;
	}
	return 0;
}

/* called from the PERF line on the main thread; window_us = length of the window, frames = frames presented in it */
void cm_threads_report(uint64_t window_us, unsigned frames)
{
	static int on = -1, main_added;
	if (on < 0) on = env_int("CM_THREAD_STATS", env_int("CM_MEASURE", 0));
	if (!on || !window_us) return;
	if (!main_added) { main_added = 1; add_thread(sceKernelGetThreadId(), "main (game)"); }

	double core[4] = { 0 }, audio = 0;
	int approx[4] = { 0 };
	struct { int i; double us; int c, exact; } top[MAXT];
	int ntop = 0, n = nth, first = 1;
	for (int i = 0; i < n; i++) {
		if (th[i].dead) continue;
		SceKernelThreadInfo info;
		memset(&info, 0, sizeof info);
		info.size = sizeof info;
		if (sceKernelGetThreadInfo(th[i].id, &info) < 0) { th[i].dead = 1; continue; }
		uint64_t run = (uint64_t) info.runClocks;   /* SceKernelSysClock: 64-bit microseconds */
		uint64_t d = th[i].last && run >= th[i].last ? run - th[i].last : 0;
		int fresh = th[i].last == 0;
		th[i].last = run;
		if (fresh) continue;
		first = 0;
		int exact, c = core_of(info.currentCpuAffinityMask, info.lastExecutedCpuId, &exact);
		core[c] += d;
		if (!exact) approx[c] = 1;
		if (has_audio(th[i].name)) audio += d;
		if (d) { top[ntop].i = i; top[ntop].us = d; top[ntop].c = c; top[ntop].exact = exact; ntop++; }
	}
	if (first) return;   /* first window only sets the starting points */

	double w = (double) window_us, f = frames ? frames : 1;
	char buf[512];
	int p = snprintf(buf, sizeof buf, "PERF threads: core0 %s%.0f%% core1 %s%.0f%% core2 %s%.0f%% | audio %.2f ms per frame %s | top:",
	                 approx[0] ? "~" : "", core[0] * 100 / w, approx[1] ? "~" : "", core[1] * 100 / w,
	                 approx[2] ? "~" : "", core[2] * 100 / w, audio / f / 1000.0, audio / f > 1000.0 ? "[CPU-bound: audio over 1 ms]" : "[ok]");
	for (int k = 0; k < 6 && k < ntop && p < (int) sizeof buf - 64; k++) {
		int b = k;
		for (int j = k + 1; j < ntop; j++) if (top[j].us > top[b].us) b = j;
		typeof(top[0]) t = top[k]; top[k] = top[b]; top[b] = t;
		p += snprintf(buf + p, sizeof buf - p, " %s %.1f ms/frame (core %s%d)", th[top[k].i].name, top[k].us / f / 1000.0,
		              top[k].exact ? "" : "~", top[k].c);
	}
	cm_log("%s", buf);
	/* FAudio stream read-ahead (FACT_internal.c): chunks that were ready in time, late (mixer waited for the worker),
	 * or read on the mixer thread because the worker had not started them. Cumulative, logged when they change. */
	{
		extern unsigned long long cm_fact_prefetch_hits, cm_fact_prefetch_late, cm_fact_prefetch_sync;
		extern unsigned long long cm_fact_head_hits, cm_fact_head_miss, cm_fact_head_read_us, cm_fact_head_read_max_us;
		static unsigned long long last_h, last_l, last_s, last_hh, last_hm, last_us;
		if (cm_fact_prefetch_hits != last_h || cm_fact_prefetch_late != last_l || cm_fact_prefetch_sync != last_s ||
		    cm_fact_head_hits != last_hh || cm_fact_head_miss != last_hm) {
			/* first chunks: per window, read when a sound starts (on the thread that starts it) or taken from RAM */
			cm_log("PERF audio streams: chunks read ahead in time %llu, late %llu, read on the mixer %llu (total) | "
			       "sound starts: first chunk from RAM %llu, read %llu in %.1f ms (max %.1f ms)",
			       cm_fact_prefetch_hits, cm_fact_prefetch_late, cm_fact_prefetch_sync,
			       cm_fact_head_hits - last_hh, cm_fact_head_miss - last_hm,
			       (cm_fact_head_read_us - last_us) / 1000.0, cm_fact_head_read_max_us / 1000.0);
			last_h = cm_fact_prefetch_hits; last_l = cm_fact_prefetch_late; last_s = cm_fact_prefetch_sync;
			last_hh = cm_fact_head_hits; last_hm = cm_fact_head_miss; last_us = cm_fact_head_read_us;
			cm_fact_head_read_max_us = 0;
		}
		/* mixing: each 10 ms mix (average, worst, how many took longer than the 10 ms they make), most voices at once;
		 * first chunks preloaded into RAM so far */
		extern unsigned long long cm_fa_mix_us, cm_fa_mix_max_us, cm_fa_mix_n, cm_fa_mix_over, cm_fa_voices_max;
		extern unsigned long long cm_fact_head_preloaded, cm_fact_head_preload_kb, cm_fact_sfx_refused, cm_fa_rate;
		if (cm_fa_mix_n > 0) {
			cm_log("PERF audio mix at %llu Hz: %llu mixes, avg %.2f ms, max %.2f ms, over 10 ms %llu | voices max %llu | effects not started (CM_SFX_LIMIT) %llu | first chunks preloaded %llu (%llu KiB)",
			       cm_fa_rate, cm_fa_mix_n, cm_fa_mix_us / 1000.0 / cm_fa_mix_n, cm_fa_mix_max_us / 1000.0, cm_fa_mix_over,
			       cm_fa_voices_max, cm_fact_sfx_refused, cm_fact_head_preloaded, cm_fact_head_preload_kb);
			cm_fact_sfx_refused = 0;
			cm_fa_mix_us = cm_fa_mix_max_us = cm_fa_mix_n = cm_fa_mix_over = cm_fa_voices_max = 0;
		}
	}
	/* the log's own writes to the card (by the flusher thread): s23/s24 showed single writes of ~1 s */
	{
		extern volatile unsigned cm_log_win_writes, cm_log_win_dropped;
		extern volatile uint64_t cm_log_win_us, cm_log_win_max_us;
		if (cm_log_win_writes > 0) {
			unsigned n = cm_log_win_writes, d = cm_log_win_dropped;
			uint64_t us = cm_log_win_us, mx = cm_log_win_max_us;
			cm_log_win_writes = cm_log_win_dropped = 0;
			cm_log_win_us = cm_log_win_max_us = 0;
			cm_log("PERF log writes to the card: %u, avg %.1f ms, max %.1f ms%s | lines dropped %u",
			       n, us / 1000.0 / n, mx / 1000.0, mx > 300000 ? " [bandwidth-bound: microSD write stalled]" : "", d);
		}
	}
}

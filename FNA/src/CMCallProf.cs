#region License
/* Charlie Murder Vita rebuild: call-site profiler for the game's main loop (MS-PL, as FNA).
 * With CM_CALLPROF=1, GamePatch's timing of Game1.Update/UpdateGame/Draw/DrawGame/DrawHud calls Enter/Exit around
 * each call to the game's own methods. Every 300 frames: the call sites that cost most per frame on average; and
 * every frame whose updates take over 40 ms: the call sites that made it slow. Off: one bool test per call. */
#endregion

using System;
using System.Diagnostics;
using System.Text;

namespace Microsoft.Xna.Framework
{
	public static class CMCallProf
	{
		public static readonly bool On = Environment.GetEnvironmentVariable("CM_CALLPROF") == "1";
		private const int N = 4096;
		private static readonly string[] names = new string[N];
		private static readonly long[] start = new long[N];
		private static readonly long[] total = new long[N];   /* 300 frames */
		private static readonly long[] frame = new long[N];   /* this frame */
		private static readonly int[] used = new int[N];
		private static int usedCount, frames, spikes;
		private static long frameStart;

		public static void Name(int id, string name)
		{
			if (id >= 0 && id < N)
			{
				names[id] = name;
			}
		}

		public static void Enter(int id)
		{
			if (On)
			{
				start[id] = Stopwatch.GetTimestamp();
			}
		}

		public static void Exit(int id)
		{
			if (!On)
			{
				return;
			}
			long d = Stopwatch.GetTimestamp() - start[id];
			if (frame[id] == 0 && total[id] == 0)
			{
				used[usedCount++] = id;
			}
			frame[id] += d;
			total[id] += d;
		}

		/* every Present */
		internal static void EndFrame()
		{
			if (!On)
			{
				return;
			}
			long now = Stopwatch.GetTimestamp();
			double msPerTick = 1000.0 / Stopwatch.Frequency;
			double frameMs = frameStart == 0 ? 0 : (now - frameStart) * msPerTick;
			frameStart = now;
			if (frameMs > 50.0 && spikes < 400)
			{
				spikes++;
				Log("CALLPROF slow frame " + frameMs.ToString("F0") + " ms:", frame, 1.0, 6, 3.0);
			}
			if (++frames == 300)
			{
				Log("CALLPROF per frame (300 frames):", total, 300.0, 14, 0.15);
				for (int i = 0; i < usedCount; i++)
				{
					total[used[i]] = 0;
				}
				frames = 0;
			}
			for (int i = 0; i < usedCount; i++)
			{
				frame[used[i]] = 0;
			}
			int k = 0;
			for (int i = 0; i < usedCount; i++)
			{
				if (total[used[i]] != 0)
				{
					used[k++] = used[i];
				}
			}
			usedCount = k;
		}

		private static void Log(string title, long[] v, double div, int top, double minMs)
		{
			double msPerTick = 1000.0 / Stopwatch.Frequency;
			StringBuilder sb = new StringBuilder(title);
			bool[] taken = new bool[usedCount];
			for (int n = 0; n < top; n++)
			{
				int best = -1;
				for (int i = 0; i < usedCount; i++)
				{
					if (!taken[i] && (best < 0 || v[used[i]] > v[used[best]]))
					{
						best = i;
					}
				}
				if (best < 0)
				{
					break;
				}
				double ms = v[used[best]] * msPerTick / div;
				if (ms < minMs)
				{
					break;
				}
				taken[best] = true;
				sb.Append(" | ").Append(names[used[best]] ?? used[best].ToString()).Append(' ').Append(ms.ToString("F2"));
			}
			FNALoggerEXT.LogInfo?.Invoke(sb.ToString());
		}
	}
}
#region License
/* Charlie Murder Vita rebuild: per-frame timing of the game's Update and Draw, handed to the native host,
 * which folds it into its PERF lines (split of the main-thread CPU time). Does nothing off the Vita.
 */
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Microsoft.Xna.Framework
{
	internal static class CMPerf
	{
		[DllImport("cmhost", EntryPoint = "cm_perf_managed", CallingConvention = CallingConvention.Cdecl)]
		private static extern void cm_perf_managed(int phase, long microseconds);

		[DllImport("cmhost", EntryPoint = "cm_lz4_decode", CallingConvention = CallingConvention.Cdecl)]
		private static extern unsafe int cm_lz4_decode(byte* src, int srcLen, byte[] dst, int dstLen);

		/* LZ4 XNBs (ContentManager, flag 0x40): only the Vita build has the native decoder */
		internal static unsafe int Lz4Decode(byte[] src, int srcOffset, int srcLen, byte[] dst, int dstLen)
		{
			if (!SDL3_FNAPlatform.IsVita || srcOffset < 0 || srcLen < 0 || srcOffset + srcLen > src.Length)
			{
				return -1;
			}
			fixed (byte* p = src)
			{
				return cm_lz4_decode(p + srcOffset, srcLen, dst, dstLen);
			}
		}

		private static readonly double usPerTick = 1e6 / Stopwatch.Frequency;

		/* only with CM_MEASURE=1 in env.txt: the final build times nothing */
		private static readonly bool measure = SDL3_FNAPlatform.IsVita && System.Environment.GetEnvironmentVariable("CM_MEASURE") == "1";

		internal static long Now()
		{
			return measure ? Stopwatch.GetTimestamp() : 0;
		}

		/* phase 0: one Update call; phase 1: one Draw call (without the present) */
		internal static void AddUpdate(long t0)
		{
			if (t0 != 0) cm_perf_managed(0, (long) ((Stopwatch.GetTimestamp() - t0) * usPerTick));
		}

		internal static void AddDraw(long t0)
		{
			if (t0 != 0) cm_perf_managed(1, (long) ((Stopwatch.GetTimestamp() - t0) * usPerTick));
		}
	}
}

#region License
/* Charlie Murder Vita rebuild: system events for the game (MS-PL, as FNA).
 * GamePatch calls ConsumeResume at the start of Game1.UpdateGame: after a suspend (sleep, PS button) the game opens
 * its pause menu instead of carrying on with the fight. */
#endregion

using System;
using System.Runtime.InteropServices;

namespace Microsoft.Xna.Framework
{
	public static class CMSystem
	{
		[DllImport("cmhost", EntryPoint = "cm_app_resumed", CallingConvention = CallingConvention.Cdecl)]
		private static extern int cm_app_resumed();

		private static bool unavailable;
		private static int framesSinceResume = int.MaxValue;

		/* every Present */
		internal static void Poll()
		{
			if (framesSinceResume < int.MaxValue)
			{
				framesSinceResume++;
			}
			if (unavailable)
			{
				return;
			}
			try
			{
				if (cm_app_resumed() != 0)
				{
					framesSinceResume = 0;
				}
			}
			catch (Exception)
			{
				unavailable = true;   /* not on the Vita */
			}
		}

		/* true once, in the few frames right after a resume (a resume in a menu does not pause the next level) */
		public static bool ConsumeResume()
		{
			if (framesSinceResume > 10)
			{
				return false;
			}
			framesSinceResume = int.MaxValue;
			return true;
		}
	}
}
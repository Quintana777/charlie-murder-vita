#region License
/* Charlie Murder Vita rebuild: bloom switch (MS-PL, as FNA).
 * Bloom is off: on the Vita it costs about 3 fps (26.6 against 29.2 in the same game, 2026-12). The Settings menu row
 * that chose it was removed for the final build (2026-12-18, no performance/quality modes), and an old
 * cm_options.txt is no longer read. CM_NO_BLOOM=0 in env.txt turns bloom back on for a test.
 * Also the menu helpers GamePatch uses to take rows out of the game's menus (OnlineOffPatch: no online play).
 */
#endregion

using System;

namespace Microsoft.Xna.Framework
{
	public static class CMGameOptions
	{
		public static bool NoBloom = true;

		static CMGameOptions()
		{
			string env = Environment.GetEnvironmentVariable("CM_NO_BLOOM");
			if (!string.IsNullOrEmpty(env))
			{
				NoBloom = env != "0";
				FNALoggerEXT.LogInfo?.Invoke("CMGameOptions: bloom " + (NoBloom ? "off" : "on") + " (CM_NO_BLOOM in env.txt)");
			}
		}
		/* GamePatch (OnlineOffPatch): a copy of a menu's item array without one row */
		public static Array DropItem(Array items, int index)
		{
			if (items == null || index < 0 || index >= items.Length)
			{
				return items;
			}
			Array copy = Array.CreateInstance(items.GetType().GetElementType(), items.Length - 1);
			Array.Copy(items, 0, copy, 0, index);
			Array.Copy(items, index + 1, copy, index, items.Length - index - 1);
			return copy;
		}

		/* the menu's selected row -> the row it was before DropItem took out row 'dropped' */
		public static int RowBeforeDrop(int row, int dropped)
		{
			return row >= dropped ? row + 1 : row;
		}
	}
}

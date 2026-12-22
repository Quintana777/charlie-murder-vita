#region License
/* Charlie Murder Vita rebuild: save writes one at a time, without exceptions (MS-PL, as FNA).
 * The game writes game.sav and scores.sav from a new thread each time (PlayerMgr.WritePlayers): two writes can run
 * at once, and an I/O error on that thread ends the game. GamePatch sends Store.Write and Store.Read here:
 * - a write goes to memory; on Close the bytes are written under one lock, errors logged, never thrown. The file
 *   itself is replaced atomically by native/cm_save.c (.tmp, .bak, rename), which sees an ordinary open/close;
 * - Exists is also true when only <file>.bak is there (power lost between cm_save.c's two renames): the open that
 *   follows puts the .bak back, instead of the game starting a new save over it.
 */
#endregion

using System;
using System.IO;

namespace Microsoft.Xna.Framework
{
	public static class CMSafeSave
	{
		private static readonly object gate = new object();

		public static bool Exists(string path)
		{
			return Usable(path) || Usable(path + ".bak");
		}

		public static Stream Open(string path, FileMode mode, FileAccess access)
		{
			if ((access & FileAccess.Write) != 0)
			{
				return new CommitStream(path);
			}
			return File.Open(path, mode, access);
		}

		private static bool Usable(string path)
		{
			try
			{
				return File.Exists(path) && new FileInfo(path).Length > 0;
			}
			catch
			{
				return false;
			}
		}

		private static void Commit(string path, byte[] data, int length)
		{
			lock (gate)
			{
				try
				{
					using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
					{
						fs.Write(data, 0, length);
					}
				}
				catch (Exception e)
				{
					FNALoggerEXT.LogError?.Invoke("CMSafeSave: " + path + " not saved: " + e.GetType().Name + ": " + e.Message);
				}
			}
		}

		private sealed class CommitStream : MemoryStream
		{
			private readonly string path;
			private bool done;

			public CommitStream(string path)
			{
				this.path = path;
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing && !done)
				{
					done = true;
					Commit(path, GetBuffer(), (int) Length);
				}
				base.Dispose(disposing);
			}
		}
	}
}
#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

#region CASE_SENSITIVITY_HACK Option
// #define CASE_SENSITIVITY_HACK
/* On Linux, the file system is case sensitive.
 * This means that unless you really focused on it, there's a good chance that
 * your filenames are not actually accurate! The result: File/DirectoryNotFound.
 * This is a quick alternative to MONO_IOMAP=all, but the point is that you
 * should NOT depend on either of these two things. PLEASE fix your paths!
 * -flibit
 */
#endregion

#region Using Statements
using System;
using System.IO;
#endregion

namespace Microsoft.Xna.Framework
{
	public static class TitleContainer
	{
		#region Public Static Methods

		public static Stream OpenStream(string name)
		{
			if (string.IsNullOrEmpty(name))
			{
				throw new ArgumentNullException("name");
			}
			string safeName = MonoGame.Utilities.FileHelpers.NormalizeFilePathSeparators(name);

#if CASE_SENSITIVITY_HACK
			if (Path.IsPathRooted(safeName))
			{
				safeName = GetCaseName(safeName);
			}
			else
			{
				safeName = GetCaseName(Path.Combine(TitleLocation.Path, safeName));
			}
#endif
			string full = Path.IsPathRooted(safeName) ? safeName : Path.Combine(TitleLocation.Path, safeName);
			Stream plain = CMPlainXnb(full);
			if (plain != null)
			{
				return plain;
			}
			return File.OpenRead(full);
		}

		/* CM Vita rebuild: the game's XNBs are LZX-compressed and the Vita spends seconds of every load decoding them.
		 * On the PC, from the user's own copy, xnbtex writes the same files without LZX (--decompress) or with LZ4
		 * instead (--lz4, decoded natively, see ContentManager). They are read instead of the game's when present:
		 *   ux0:data/cmrebuild/content.pak  one pack of them (xnbtex --pack <dir> content.pak content/): one file to
		 *                                   upload and one to open; checked first
		 *   ux0:data/cmrebuild/plain/       a folder mirroring the game folder (plain/Content/gfx/x.xnb)
		 * Missing files fall back to the game's. CM_PLAIN_XNB=0 turns both off, CM_PLAIN_XNB=dir skips the pack. */
		private static int cmPlainState; /* 0 = not checked, 1 = on, -1 = off */
		private static string cmPlainRoot;
		private static string cmPackPath;
		private static System.Collections.Generic.Dictionary<string, System.Collections.Generic.KeyValuePair<long, int>> cmPack;
		private static Stream CMPlainXnb(string full)
		{
			if (cmPlainState == 0)
			{
				cmPlainState = -1;
				string mode = Environment.GetEnvironmentVariable("CM_PLAIN_XNB");
				if (SDL3_FNAPlatform.IsVita && mode != "0")
				{
					/* inside the app (the vpk carries it since 2026-12-21: installing is one step), else the data folder */
					string pak = "/app0:content.pak";
					if (!File.Exists(pak))
					{
						pak = "/ux0:data/cmrebuild/content.pak";
					}
					FNALoggerEXT.LogInfo?.Invoke("CM content pack: " + (File.Exists(pak) ? pak : "none"));
					if (mode != "dir" && File.Exists(pak))
					{
						cmPack = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.KeyValuePair<long, int>>();
						using (BinaryReader r = new BinaryReader(File.OpenRead(pak)))
						{
							if (new string(r.ReadChars(4)) == "CMPK")
							{
								int n = r.ReadInt32();
								for (int i = 0; i < n; i += 1)
								{
									string name = System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
									long off = r.ReadInt64();
									int len = r.ReadInt32();
									cmPack[name] = new System.Collections.Generic.KeyValuePair<long, int>(off, len);
								}
								cmPackPath = pak;
								cmPlainState = 1;
							}
						}
					}
					string root = "/ux0:data/cmrebuild/plain";
					if (Directory.Exists(root))
					{
						cmPlainRoot = root;
						cmPlainState = 1;
					}
				}
			}
			if (cmPlainState < 0 || !full.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			string title = TitleLocation.Path;
			if (!full.StartsWith(title, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			string rel = full.Substring(title.Length).TrimStart('/', '\\').Replace('\\', '/');
			System.Collections.Generic.KeyValuePair<long, int> e;
			if (cmPack != null && cmPack.TryGetValue(rel.ToLowerInvariant(), out e))
			{
				byte[] b = new byte[e.Value];
				using (FileStream fs = File.OpenRead(cmPackPath))
				{
					fs.Seek(e.Key, SeekOrigin.Begin);
					int got = 0;
					while (got < b.Length)
					{
						int k = fs.Read(b, got, b.Length - got);
						if (k <= 0)
						{
							return null;
						}
						got += k;
					}
				}
				return new MemoryStream(b, 0, b.Length, false, true);
			}
			if (cmPlainRoot == null)
			{
				return null;
			}
			string p = cmPlainRoot + "/" + rel;
			return File.Exists(p) ? File.OpenRead(p) : null;
		}

		#endregion

		#region Internal Static Methods

		internal static IntPtr ReadToPointer(string name, out IntPtr size)
		{
			string safeName = MonoGame.Utilities.FileHelpers.NormalizeFilePathSeparators(name);

#if CASE_SENSITIVITY_HACK
			if (Path.IsPathRooted(safeName))
			{
				safeName = GetCaseName(safeName);
			}
			else
			{
				safeName = GetCaseName(Path.Combine(TitleLocation.Path, safeName));
			}
#endif
			string realName;
			if (Path.IsPathRooted(safeName))
			{
				realName = safeName;
			}
			else
			{
				realName = Path.Combine(TitleLocation.Path, safeName);
			}
			if (!File.Exists(realName))
			{
				throw new FileNotFoundException(realName);
			}
			return FNAPlatform.ReadFileToPointer(realName, out size);
		}

		#endregion

		#region Private Static fcaseopen Method

#if CASE_SENSITIVITY_HACK
		private static string GetCaseName(string name)
		{
			if (File.Exists(name))
			{
				return name;
			}

			string[] splits = name.Split(Path.DirectorySeparatorChar);
			splits[0] = "/";
			int i;

			// The directories...
			for (i = 1; i < splits.Length - 1; i += 1)
			{
				splits[0] += SearchCase(
					splits[i],
					Directory.GetDirectories(splits[0])
				);
			}

			// The file...
			splits[0] += SearchCase(
				splits[i],
				Directory.GetFiles(splits[0])
			);

			// Finally.
			splits[0] = splits[0].Remove(0, 1);
			FNALoggerEXT.LogError(
				"Case sensitivity!\n\t" +
				name.Substring(TitleLocation.Path.Length) + "\n\t" +
				splits[0].Substring(TitleLocation.Path.Length)
			);
			return splits[0];
		}

		private static string SearchCase(string name, string[] list)
		{
			foreach (string l in list)
			{
				string li = l.Substring(l.LastIndexOf("/") + 1);
				if (name.ToLower().Equals(li.ToLower()))
				{
					return Path.DirectorySeparatorChar + li;
				}
			}
			// If you got here, get ready to crash!
			return Path.DirectorySeparatorChar + name;
		}
#endif

		#endregion
	}
}


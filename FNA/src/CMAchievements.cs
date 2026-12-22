#region License
/* Charlie Murder Vita rebuild: the game's achievements, kept and shown inside the game (MS-PL, as FNA).
 * The game decides when each of its 30 achievements is earned (AchievementDef.Unlock) and hands it to Xbox Live or
 * Steam, which keep it and list it. The original port's offline Steam keeps it only in memory, and the menu's
 * "Achievements" row opens Steam's overlay, which does not exist: on the Vita they were lost and could not be seen.
 * GamePatch (tools/GamePatch) wires the game to this class:
 *   AchievementDef.Unlock          -> Award(ID, playerIdx): kept in CM_DATA_DIR/achievements.txt, and a notice
 *   Game1.DrawHud (before its End) -> the notice, drawn with the game's own text (Text.DrawText) for a few seconds
 *   XDKTools.ShowAchievements      -> Open(): the achievements screen below (in MessageMgr's place)
 * The game has only internal ids (A_KILL_TEPES): the names and descriptions are Steam's, read from achievement_text.txt.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Microsoft.Xna.Framework
{
	public static class CMAchievements
	{
		/* index = the game's achievement id (PlayerAchievements.A_*), in the order of Steam's list for the game (app 405290).
		 * The game has no text for them: the names and descriptions are read from achievement_text.txt (in the vpk, or in
		 * CM_DATA_DIR), one "NAME<tab>DESCRIPTION" line per achievement, which the installer writes from Steam's stats
		 * schema on the player's PC (kit/achievements.ps1). Without it the screen shows "ACHIEVEMENT 1" and so on. */
		private const int Total = 30;
		private static readonly string[] names = new string[Total], descs = new string[Total];

		static CMAchievements()
		{
			for (int i = 0; i < Total; i++)
			{
				names[i] = "ACHIEVEMENT " + (i + 1);
				descs[i] = string.Empty;
			}
			string dir = Environment.GetEnvironmentVariable("CM_DATA_DIR");
			foreach (string p in new[] { "/app0:achievement_text.txt", Path.Combine(string.IsNullOrEmpty(dir) ? "ux0:data/cmrebuild" : dir, "achievement_text.txt") })
			{
				try
				{
					if (!File.Exists(p))
					{
						continue;
					}
					string[] lines = File.ReadAllLines(p, Encoding.UTF8);
					for (int i = 0; i < Total && i < lines.Length; i++)
					{
						int tab = lines[i].IndexOf('\t');
						string n = (tab < 0 ? lines[i] : lines[i].Substring(0, tab)).Trim();
						if (n.Length > 0)
						{
							names[i] = n.ToUpperInvariant();
							descs[i] = tab < 0 ? string.Empty : lines[i].Substring(tab + 1).Trim().ToUpperInvariant();
						}
					}
					FNALoggerEXT.LogInfo?.Invoke("CMAchievements: text from " + p);
					return;
				}
				catch (Exception e)
				{
					FNALoggerEXT.LogWarn?.Invoke("CMAchievements: " + p + ": " + e.Message);
				}
			}
			FNALoggerEXT.LogInfo?.Invoke("CMAchievements: no achievement_text.txt, numbered names");
		}
		private const int ToastFrames = 150;   /* drawn frames, about 5 s */

		private static bool[] got;
		private static string file;
		private static readonly Queue<int> toastQueue = new Queue<int>();
		private static int toastId = -1, toastFrame;
		private static readonly StringBuilder toastTitle = new StringBuilder(), toastText = new StringBuilder();

		private static void Load()
		{
			if (got != null)
			{
				return;
			}
			got = new bool[names.Length];
			string dir = Environment.GetEnvironmentVariable("CM_DATA_DIR");
			file = Path.Combine(string.IsNullOrEmpty(dir) ? "ux0:data/cmrebuild" : dir, "achievements.txt");
			try
			{
				/* a power cut between the native layer's two renames leaves only the .bak: opening the file puts it back.
				 * Only a .tmp: llvm31 could not rename it (cm_save.c path bug, 2026-12-18); its lines are whole or ignored. */
				string src = file;
				if (!File.Exists(file) && !File.Exists(file + ".bak") && File.Exists(file + ".tmp"))
				{
					src = file + ".tmp";
					FNALoggerEXT.LogInfo?.Invoke("CMAchievements: reading " + src);
				}
				if (File.Exists(src) || File.Exists(file + ".bak"))
				{
					foreach (string line in File.ReadAllLines(src))
					{
						int sp = line.IndexOf(' ');
						int id;
						if (int.TryParse(sp < 0 ? line : line.Substring(0, sp), out id) && id >= 0 && id < got.Length)
						{
							got[id] = true;
						}
					}
				}
			}
			catch (Exception e)
			{
				FNALoggerEXT.LogWarn?.Invoke("CMAchievements: " + file + ": " + e.Message);
			}
			FNALoggerEXT.LogInfo?.Invoke("CMAchievements: " + Count() + "/" + got.Length + " unlocked");
		}

		private static int Count()
		{
			int n = 0;
			foreach (bool b in got)
			{
				if (b) n++;
			}
			return n;
		}

		/* AchievementDef.Unlock, at its start: the game earned it (playerIdx < 0 is a remote player's copy) */
		public static void Award(int id, int playerIdx)
		{
			Load();
			if (playerIdx < 0 || id < 0 || id >= got.Length || got[id])
			{
				return;
			}
			got[id] = true;
			FNALoggerEXT.LogInfo?.Invoke("CMAchievements: unlocked " + id + " " + names[id]);
			try
			{
				StringBuilder sb = new StringBuilder();
				for (int i = 0; i < got.Length; i++)
				{
					if (got[i]) sb.Append(i).Append(' ').Append(names[i]).Append('\n');
				}
				/* never damaged by a power cut or a crash mid-write: native/cm_save.c writes it to achievements.txt.tmp,
				 * flushes it to the card, and only then swaps it with the old file (as for the game's saves) */
				File.WriteAllText(file, sb.ToString());
			}
			catch (Exception e)
			{
				FNALoggerEXT.LogWarn?.Invoke("CMAchievements: " + file + ": " + e.Message);
			}
			toastQueue.Enqueue(id);
		}

		/* Game1.DrawHud, once per drawn frame: a notice is showing (it advances only while drawn) */
		public static bool ToastActive()
		{
			if (toastId < 0)
			{
				if (toastQueue.Count == 0)
				{
					return false;
				}
				toastId = toastQueue.Dequeue();
				toastFrame = 0;
				toastTitle.Clear().Append("ACHIEVEMENT UNLOCKED: ").Append(names[toastId]);
				toastText.Clear().Append(descs[toastId]);
				ReadToastIcon(toastId);
			}
			if (++toastFrame > ToastFrames)
			{
				toastId = -1;
				return toastQueue.Count > 0 && ToastActive();
			}
			return true;
		}

		public static StringBuilder ToastLine(int line)
		{
			return line == 0 ? toastTitle : toastText;
		}

		private static float ToastAlpha()
		{
			float a = Math.Min(toastFrame, ToastFrames - toastFrame) / 10f;
			return a > 1f ? 1f : a;
		}

		/* the notice shows the achievement's coloured icon left of its two lines (2026-12-21); the game measures the
		 * lines (Text.GetStringSpace) and passes their widths here, so icon and text are centred together. Only that
		 * icon is read (64 rows of the atlas, 16 KiB), not the whole atlas: no pause in play. */
		private static float toastTextW;
		private static Texture2D toastIcon;
		private static byte[] toastIconData;
		private static bool toastIconReady, toastIconDirty;

		private static void ReadToastIcon(int id)
		{
			toastIconReady = false;
			string path = AtlasPath();
			if (path == null)
			{
				return;
			}
			try
			{
				if (toastIconData == null) toastIconData = new byte[IconSize * IconSize * 4];
				int k = 2 * id, per = AtlasSize / IconSize, ox = (k % per) * IconSize, oy = (k / per) * IconSize;
				using (FileStream f = File.OpenRead(path))
				{
					for (int y = 0; y < IconSize; y++)
					{
						f.Position = ((long) (oy + y) * AtlasSize + ox) * 4;
						int row = y * IconSize * 4, done = 0;
						while (done < IconSize * 4)
						{
							int n = f.Read(toastIconData, row + done, IconSize * 4 - done);
							if (n <= 0) throw new EndOfStreamException();
							done += n;
						}
					}
				}
				toastIconReady = toastIconDirty = true;
			}
			catch (Exception e)
			{
				FNALoggerEXT.LogWarn?.Invoke("CMAchievements: icon " + id + ": " + e.Message);
			}
		}

		public static void ToastLayout(float w0, float w1)
		{
			toastTextW = Math.Max(w0, w1);
		}

		private static float ToastX(Vector2 screen)
		{
			float block = (toastIconReady ? IconSize + 18f : 0f) + toastTextW;
			return (screen.X - block) / 2f;
		}

		/* the band and the icon; the game then draws the two lines (ToastPos, left-aligned) */
		public static void ToastDraw(SpriteBatch sb, Texture2D white, Vector2 screen)
		{
			Rectangle band = ToastRect(screen);
			sb.Draw(white, band, ToastBack());
			if (!toastIconReady)
			{
				return;
			}
			if (toastIcon == null)
			{
				toastIcon = new Texture2D(sb.GraphicsDevice, IconSize, IconSize, false, SurfaceFormat.Color);
			}
			if (toastIconDirty)
			{
				toastIcon.SetData(toastIconData);
				toastIconDirty = false;
			}
			float a = ToastAlpha();
			sb.Draw(toastIcon, new Rectangle((int) ToastX(screen), band.Y + (band.Height - IconSize) / 2, IconSize, IconSize), new Color(1f, 1f, 1f, a));
		}

		public static Vector2 ToastPos(Vector2 screen, int line)
		{
			return new Vector2(ToastX(screen) + (toastIconReady ? IconSize + 18f : 0f), screen.Y * 0.12f + line * 30f);
		}

		public static Color ToastColor(int line)
		{
			float a = ToastAlpha();
			return line == 0 ? new Color(1f, 0.9f, 0.8f, a) : new Color(1f, 1f, 1f, a);
		}

		public static float ToastSize(int line)
		{
			return line == 0 ? 0.75f : 0.6f;
		}

		public static Rectangle ToastRect(Vector2 screen)
		{
			int h = 72;
			return new Rectangle(0, (int) (screen.Y * 0.12f) - 22, (int) screen.X, h);
		}

		public static Color ToastBack()
		{
			return new Color(0f, 0f, 0f, 0.6f * ToastAlpha());
		}

		/* ---- the achievements screen (2026-12-21, tester: the 10 message boxes had to be read to the end to leave, and
		 * each achievement should show its picture). XDKTools.ShowAchievements -> Open(). While it is open the game's
		 * MessageMgr counts as showing a message (GetActive -> true: menus and players ignore input), and its Update and
		 * Draw run ScreenUpdate and ScreenDraw instead (GamePatch). Up/down move, L/R or left/right a page, Circle (B),
		 * Select or Start close it. Pictures: Steam's 64x64 icons, coloured when unlocked and grey when locked, in a
		 * 512x512 RGBA atlas (index 2 * id unlocked, 2 * id + 1 locked) made on the PC by kit/achievements.ps1;
		 * without it a plain square stands in. */
		private const int Rows = 5, RowH = 84, IconSize = 64, AtlasSize = 512;
		private static int screen;   /* 0 closed, 1 open, 2 closing */
		private static int sel, top, holdDir, holdFrames;
		private static float screenAlpha;
		private static GamePadState prevPad;
		private static Texture2D atlas;
		private static bool atlasTried;
		private static readonly StringBuilder[] txt = new StringBuilder[3 * Rows + 4];
		private static readonly Vector2[] txtPos = new Vector2[txt.Length];
		private static readonly Color[] txtColor = new Color[txt.Length];
		private static readonly float[] txtSize = new float[txt.Length];
		private static readonly int[] txtAlign = new int[txt.Length];
		private static int txtCount;

		public static void Open()
		{
			Load();
			screen = 1;
			sel = 0;
			top = 0;
			screenAlpha = 0f;
			holdDir = 0;
			prevPad = GamePad.GetState(PlayerIndex.One);   /* the press that opened it does not count */
			FNALoggerEXT.LogInfo?.Invoke("CMAchievements: screen opened (" + Count() + "/" + names.Length + ")");
		}

		public static bool IsOpen()
		{
			return screen != 0;
		}

		private static bool Pressed(GamePadState s, Buttons b)
		{
			return s.IsButtonDown(b) && !prevPad.IsButtonDown(b);
		}

		private static void Move(int d)
		{
			sel = Math.Max(0, Math.Min(names.Length - 1, sel + d));
			if (sel < top) top = sel;
			if (sel >= top + Rows) top = sel - Rows + 1;
		}

		/* MessageMgr.Update while open: once per game update */
		public static void ScreenUpdate()
		{
			GamePadState s = GamePad.GetState(PlayerIndex.One);
			if (screen == 1)
			{
				screenAlpha = Math.Min(1f, screenAlpha + 0.15f);
				if (Pressed(s, Buttons.B) || Pressed(s, Buttons.Back) || Pressed(s, Buttons.Start))
				{
					screen = 2;
				}
				else
				{
					int dir = 0;
					if (s.IsButtonDown(Buttons.DPadUp) || s.ThumbSticks.Left.Y > 0.5f) dir = -1;
					else if (s.IsButtonDown(Buttons.DPadDown) || s.ThumbSticks.Left.Y < -0.5f) dir = 1;
					if (dir != 0 && dir == holdDir)
					{
						if (++holdFrames > 14 && holdFrames % 4 == 0) Move(dir);
					}
					else if (dir != 0)
					{
						Move(dir);
						holdFrames = 0;
					}
					holdDir = dir;
					if (Pressed(s, Buttons.LeftShoulder) || Pressed(s, Buttons.DPadLeft)) Move(-Rows);
					if (Pressed(s, Buttons.RightShoulder) || Pressed(s, Buttons.DPadRight)) Move(Rows);
				}
			}
			else if (screen == 2)
			{
				screenAlpha = Math.Max(0f, screenAlpha - 0.2f);
				/* closed only once the button is up again: the menu underneath must not see the same press */
				if (screenAlpha <= 0f && !s.IsButtonDown(Buttons.B) && !s.IsButtonDown(Buttons.Back) && !s.IsButtonDown(Buttons.Start))
				{
					screen = 0;
				}
			}
			prevPad = s;
		}

		private static string atlasPath;
		private static bool atlasPathChecked;

		/* in the app (the vpk), else in the data folder; null without one or with a file of the wrong size */
		private static string AtlasPath()
		{
			if (!atlasPathChecked)
			{
				atlasPathChecked = true;
				string dir = Environment.GetEnvironmentVariable("CM_DATA_DIR");
				foreach (string p in new string[] { "/app0:achievement_icons.rgba", Path.Combine(string.IsNullOrEmpty(dir) ? "ux0:data/cmrebuild" : dir, "achievement_icons.rgba") })
				{
					try
					{
						if (File.Exists(p) && new FileInfo(p).Length == AtlasSize * AtlasSize * 4)
						{
							atlasPath = p;
							break;
						}
					}
					catch (Exception)
					{
					}
				}
				FNALoggerEXT.LogInfo?.Invoke("CMAchievements: icons: " + (atlasPath ?? "none, plain squares"));
			}
			return atlasPath;
		}

		private static void LoadAtlas(GraphicsDevice gd)
		{
			if (atlasTried)
			{
				return;
			}
			atlasTried = true;
			string path = AtlasPath();
			if (path != null)
			{
				try
				{
					byte[] data = File.ReadAllBytes(path);
					atlas = new Texture2D(gd, AtlasSize, AtlasSize, false, SurfaceFormat.Color);
					atlas.SetData(data);
					FNALoggerEXT.LogInfo?.Invoke("CMAchievements: icon atlas loaded");
					return;
				}
				catch (Exception e)
				{
					FNALoggerEXT.LogWarn?.Invoke("CMAchievements: " + path + ": " + e.Message);
				}
			}
		}

		private static void AddText(string s, float x, float y, Color c, float size, int align)
		{
			if (txt[txtCount] == null) txt[txtCount] = new StringBuilder(64);
			txt[txtCount].Clear().Append(s);
			txtPos[txtCount] = new Vector2(x, y);
			txtColor[txtCount] = c;
			txtSize[txtCount] = size;
			txtAlign[txtCount] = align;
			txtCount++;
		}

		private static Color Fade(float r, float g, float b, float a)
		{
			return new Color(r, g, b, a * screenAlpha);
		}

		/* MessageMgr.Draw while open, inside the menu's batch (SpriteTools.BeginAlpha: non-premultiplied); the texts it
		 * lays out are drawn after it by the game's Text.DrawText (TextCount/TextStr/...) */
		public static void ScreenDraw(SpriteBatch sb, Texture2D white)
		{
			LoadAtlas(sb.GraphicsDevice);
			Viewport vp = sb.GraphicsDevice.Viewport;
			float w = vp.Width, h = vp.Height;
			txtCount = 0;
			sb.Draw(white, new Rectangle(0, 0, vp.Width, vp.Height), Fade(0f, 0f, 0f, 0.92f));
			AddText("ACHIEVEMENTS  " + Count() + "/" + names.Length, w / 2f, 22f, Fade(1f, 0.9f, 0.8f, 1f), 0.9f, 1);
			float x0 = 40f, x1 = w - 56f, y0 = 76f;
			for (int r = 0; r < Rows; r++)
			{
				int i = top + r;
				if (i >= names.Length) break;
				float y = y0 + r * RowH;
				bool on = got[i];
				sb.Draw(white, new Rectangle((int) x0, (int) y, (int) (x1 - x0), RowH - 8), i == sel ? Fade(0.45f, 0.08f, 0.08f, 0.85f) : Fade(0.14f, 0.14f, 0.14f, 0.85f));
				Rectangle icon = new Rectangle((int) x0 + 6, (int) y + 6, IconSize, IconSize);
				if (atlas != null)
				{
					int k = 2 * i + (on ? 0 : 1), per = AtlasSize / IconSize;
					sb.Draw(atlas, icon, new Rectangle((k % per) * IconSize, (k / per) * IconSize, IconSize, IconSize), Fade(1f, 1f, 1f, 1f));
				}
				else
				{
					sb.Draw(white, icon, on ? Fade(0.85f, 0.7f, 0.2f, 1f) : Fade(0.35f, 0.35f, 0.35f, 1f));
				}
				float tx = x0 + IconSize + 22f;
				AddText(names[i], tx, y + 8f, on ? Fade(1f, 1f, 1f, 1f) : Fade(0.6f, 0.6f, 0.6f, 1f), 0.62f, 0);
				AddText(descs[i], tx, y + 40f, on ? Fade(0.85f, 0.85f, 0.85f, 1f) : Fade(0.5f, 0.5f, 0.5f, 1f), 0.48f, 0);
				AddText(on ? "UNLOCKED" : "LOCKED", x1 - 12f, y + 8f, on ? Fade(1f, 0.85f, 0.3f, 1f) : Fade(0.5f, 0.5f, 0.5f, 1f), 0.48f, 2);
			}
			/* scroll bar */
			float barTop = y0, barH = Rows * RowH - 8f;
			sb.Draw(white, new Rectangle((int) w - 44, (int) barTop, 6, (int) barH), Fade(0.25f, 0.25f, 0.25f, 1f));
			float th = barH * Rows / names.Length, ty = barTop + (barH - th) * top / Math.Max(1, names.Length - Rows);
			sb.Draw(white, new Rectangle((int) w - 44, (int) ty, 6, (int) th), Fade(0.8f, 0.2f, 0.2f, 1f));
			AddText("[b] BACK", w - 40f, h - 42f, Fade(1f, 1f, 1f, 1f), 0.6f, 2);
		}

		public static int TextCount()
		{
			return txtCount;
		}

		public static StringBuilder TextStr(int i)
		{
			return txt[i];
		}

		public static Vector2 TextPos(int i)
		{
			return txtPos[i];
		}

		public static Color TextColor(int i)
		{
			return txtColor[i];
		}

		public static float TextSize(int i)
		{
			return txtSize[i];
		}

		public static int TextAlign(int i)
		{
			return txtAlign[i];
		}
	}
}

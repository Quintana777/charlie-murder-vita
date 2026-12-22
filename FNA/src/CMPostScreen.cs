#region License
/* Charlie Murder Vita rebuild: the end-of-level results (kills, cash, followers) laid out for the Vita (MS-PL, as FNA).
 * The game draws each player's results at fixed positions made for a 1280x720 screen (PlayerMgr.GameDraw:
 * x = 640 + (slot - 1.5) * 300, y = 80, lines 100 apart, PlayerPostScreen.DrawLine): on the Vita's 960x544 the first
 * player's column sits left of the middle and its last line runs off the bottom. GamePatch wraps the call
 * player.postScreen.Draw(orig) so that it is drawn as on a 1280x720 screen, scaled down to the real one:
 *   orig = CMPostScreen.Orig(orig); CMPostScreen.Begin(SpriteTools.sprite); <Draw>; CMPostScreen.End(SpriteTools.sprite);
 * and with only one player (the Vita's usual case) its column is centred. CM_POSTSCREEN_FIX=0 in env.txt turns it off.
 */
#endregion

using System;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework
{
	public static class CMPostScreen
	{
		private static readonly bool on = Environment.GetEnvironmentVariable("CM_POSTSCREEN_FIX") != "0";
		private static int lastSlot = 99, seen, playersLastFrame;

		/* called once per player drawn, slots in rising order: a slot not above the last one starts a new frame */
		public static Vector2 Orig(Vector2 orig)
		{
			if (!on)
			{
				return orig;
			}
			int slot = (int) Math.Round((orig.X - 640f) / 300f + 1.5f);
			if (slot <= lastSlot)
			{
				playersLastFrame = seen;
				seen = 0;
			}
			lastSlot = slot;
			seen++;
			if (playersLastFrame <= 1 && seen == 1)
			{
				orig.X = 640f;
			}
			return orig;
		}

		/* inside the HUD's batch (SpriteTools.BeginAlpha: deferred, non-premultiplied): the same batch, scaled */
		public static void Begin(SpriteBatch sb)
		{
			if (!on)
			{
				return;
			}
			Viewport vp = sb.GraphicsDevice.Viewport;
			float s = Math.Min(vp.Width / 1280f, vp.Height / 720f);
			sb.End();
			sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, null, null, null, null, Matrix.CreateScale(s, s, 1f));
		}

		/* PostScreen.Draw (the banners "READY", "FIGHT", the results title and, on losing, "OBLITERATED" at twice the
		 * size: 1024 px wide, wider than the Vita's screen): drawn around the screen's centre as on 1280x720, i.e.
		 * scaled by 0.75 about the centre (2026-12-18, tester: the losing screen sat off). */
		private static float centredScale = 1f;

		public static void BeginCentered(SpriteBatch sb)
		{
			centredScale = 1f;
			if (!on)
			{
				return;
			}
			Viewport vp = sb.GraphicsDevice.Viewport;
			float s = Math.Min(vp.Width / 1280f, vp.Height / 720f);
			if (s >= 1f)
			{
				return;
			}
			centredScale = s;
			Vector3 c = new Vector3(vp.Width / 2f, vp.Height / 2f, 0f);
			sb.End();
			sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, null, null, null, null,
				Matrix.CreateTranslation(-c) * Matrix.CreateScale(s, s, 1f) * Matrix.CreateTranslation(c));
		}

		/* the full-screen black fade inside PostScreen.Draw: grown so that, scaled about the centre, it still covers it */
		public static Rectangle FullRect(int x, int y, int w, int h)
		{
			if (centredScale >= 1f)
			{
				return new Rectangle(x, y, w, h);
			}
			int bw = (int) Math.Ceiling(w / centredScale) + 2, bh = (int) Math.Ceiling(h / centredScale) + 2;
			return new Rectangle(x - (bw - w) / 2, y - (bh - h) / 2, bw, bh);
		}

		public static void EndCentered(SpriteBatch sb)
		{
			if (centredScale >= 1f)
			{
				return;
			}
			centredScale = 1f;
			sb.End();
			sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
		}

		public static void End(SpriteBatch sb)
		{
			if (!on)
			{
				return;
			}
			sb.End();
			sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
		}
	}
}

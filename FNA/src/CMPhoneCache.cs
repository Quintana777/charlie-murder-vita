#region License
/* Charlie Murder Vita rebuild: keeps the phone's social feed ("Squiddlus") from being drawn again when nothing in it
 * changed (MS-PL, as FNA).
 *
 * The game draws every visible player's feed into an 800x720 render target every frame (SquidRender.Prepare): a
 * clear and, per feed line, one DrawString and one MeasureString per word. Its content only depends on the player's
 * name, follower count, level and list of posts, which change when the phone is opened (Activate makes new strings)
 * or when followers are added; the scroll is applied later, when the target is drawn. On the Vita that redraw cost
 * 13.5 ms per frame in the shops area (s19, 2026-12-17: 20-23 fps with the feed open).
 *
 * GamePatch (tools/GamePatch) inserts:
 *   PlayerSquiddlus.Update(me):  CMPhoneCache.NoteSquid(me.ID, alpha, followers, level, squips, nameStr);  (at the start)
 *   SquidRender.Prepare(gd):     if (CMPhoneCache.SquidUnchanged()) return;                                (at the start)
 * The render target keeps its pixels while it is not set (FNA clears a DiscardContents target only when it is set),
 * so the previous feed is drawn again as it was. CM_PHONE_CACHE=0 in env.txt redraws every frame, as the game does.
 */
#endregion

using System;
using System.Collections;

namespace Microsoft.Xna.Framework
{
	public static class CMPhoneCache
	{
		private static readonly bool enabled = Environment.GetEnvironmentVariable("CM_PHONE_CACHE") != "0";

		private struct Feed
		{
			public bool visible;
			public int followers, level, count;
			public object list, first, name;

			public bool Same(Feed o)
			{
				return visible == o.visible && followers == o.followers && level == o.level && count == o.count
					&& ReferenceEquals(list, o.list) && ReferenceEquals(first, o.first) && ReferenceEquals(name, o.name);
			}
		}

		private static readonly Feed[] now = new Feed[4], drawn = new Feed[4];
		private static bool everDrawn;
		public static long Redraws, Skips;

		public static void NoteSquid(int id, float alpha, int followers, int level, object squips, object name)
		{
			if ((uint) id >= 4u)
			{
				return;
			}
			Feed f;
			f.visible = alpha > 0f;
			f.followers = followers;
			f.level = level;
			f.list = squips;
			f.name = name;
			IList l = squips as IList;
			f.count = l != null ? l.Count : -1;
			f.first = l != null && l.Count > 0 ? l[0] : null;
			now[id] = f;
		}

		/* true: the target already holds this feed, skip the redraw */
		public static bool SquidUnchanged()
		{
			if (!enabled)
			{
				return false;
			}
			bool same = everDrawn;
			for (int i = 0; i < 4 && same; i++)
			{
				same = now[i].Same(drawn[i]);
			}
			if (same)
			{
				Skips++;
				return true;
			}
			Array.Copy(now, drawn, 4);
			everDrawn = true;
			Redraws++;
			return false;
		}

		/* Messages app ("Trollmail"). PlayerCamRender has one 200x340 target per player, shared by the messages, the
		 * level-up screen and the camera; PlayerEmail.Prepare draws the whole screen into it every frame (Text.DrawText
		 * per sender and title), 3-4 ms on the Vita. GamePatch inserts:
		 *   PlayerCamRender ctor:          CMPhoneCache.PreserveTargets(rTarg);    (before each ret)
		 *   PlayerEmail.Prepare(mainTarg): if (CMPhoneCache.EmailUnchanged(this, readFrame, scroll, fcursor, readScroll,
		 *                                      cursor, emails, body)) return;      (at the start)
		 *   PlayerLevUp.Prepare, PlayerCamPhone.Prepare: CMPhoneCache.PhoneTargetUsed();   (at the start)
		 * The targets keep their pixels (PreserveContents: FNA no longer clears them when they are set, which costs
		 * nothing visible: every app paints the whole 200x340 screen, opaque, as the game already had to with XNA's
		 * purple discard colour). The messages are drawn again when any of those values change (opening the app,
		 * moving the cursor, the scroll or read animations, a new mail) or after another app used the targets. */
		private static int targetUses;
		private struct Mail
		{
			public object key, emails, body;
			public float readFrame, scroll, fcursor, readScroll;
			public int cursor, count, uses;
		}
		private static readonly Mail[] mail = new Mail[4];

		public static void PreserveTargets(object targets)
		{
			if (!enabled)
			{
				return;
			}
			Microsoft.Xna.Framework.Graphics.RenderTarget2D[] t = targets as Microsoft.Xna.Framework.Graphics.RenderTarget2D[];
			if (t == null)
			{
				return;
			}
			foreach (Microsoft.Xna.Framework.Graphics.RenderTarget2D rt in t)
			{
				if (rt != null)
				{
					rt.CMPreserveContents();
				}
			}
			preserved = true;
		}
		private static bool preserved;

		public static void PhoneTargetUsed()
		{
			targetUses++;
		}

		public static bool EmailUnchanged(object key, float readFrame, float scroll, float fcursor, float readScroll,
			int cursor, object emails, object body)
		{
			if (!enabled || !preserved)
			{
				return false;
			}
			IList l = emails as IList;
			int count = l != null ? l.Count : -1;
			int free = -1;
			for (int i = 0; i < mail.Length; i++)
			{
				if (ReferenceEquals(mail[i].key, key))
				{
					Mail m = mail[i];
					if (	m.uses == targetUses && m.readFrame == readFrame && m.scroll == scroll &&
						m.fcursor == fcursor && m.readScroll == readScroll && m.cursor == cursor &&
						m.count == count && ReferenceEquals(m.emails, emails) && ReferenceEquals(m.body, body)	)
					{
						Skips++;
						return true;
					}
					free = i;
					break;
				}
				if (free < 0 && mail[i].key == null)
				{
					free = i;
				}
			}
			if (free < 0)
			{
				free = 0;
			}
			mail[free].key = key;
			mail[free].readFrame = readFrame;
			mail[free].scroll = scroll;
			mail[free].fcursor = fcursor;
			mail[free].readScroll = readScroll;
			mail[free].cursor = cursor;
			mail[free].count = count;
			mail[free].emails = emails;
			mail[free].body = body;
			/* this draw takes the targets too: another player's cached screen stays valid only if it was its own
			 * target (each player has one), so only other apps count as a use */
			mail[free].uses = targetUses;
			Redraws++;
			return false;
		}
	}
}

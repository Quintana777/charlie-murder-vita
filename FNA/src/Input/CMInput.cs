#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

/* Charlie Murder Vita rebuild: test input for player one.
 *
 * CM_INPUT_LOG=1     logs every change of player one's pad:
 *                    "CMINPUT t=<seconds> b=<Buttons hex> l=<x>,<y>"
 * CM_INPUT_SCRIPT=f  plays back a file of lines "<seconds> <Buttons hex> <lx> <ly>"
 *                    (the same values) instead of the real pad; '#' starts a comment.
 *                    Each line holds until the next one.
 * Time counts from the first time the game reads the pad.
 */

#region Using Statements
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
#endregion

namespace Microsoft.Xna.Framework.Input
{
	internal static class CMInput
	{
		private static readonly bool logOn = Environment.GetEnvironmentVariable("CM_INPUT_LOG") == "1";
		private static readonly string scriptPath = Environment.GetEnvironmentVariable("CM_INPUT_SCRIPT");

		private static Stopwatch clock;
		private static bool loaded;
		private static double[] sTime;
		private static Buttons[] sButtons;
		private static Vector2[] sLeft;
		private static int sIndex;

		private static Buttons lastButtons = (Buttons) (-1);
		private static int lastLx, lastLy;

		internal static readonly bool Active = logOn || !String.IsNullOrEmpty(scriptPath);

		internal static GamePadState Filter(int index, GamePadState state)
		{
			if (index != 0)
			{
				return state;
			}
			if (clock == null)
			{
				clock = Stopwatch.StartNew();
			}
			double t = clock.Elapsed.TotalSeconds;
			if (!String.IsNullOrEmpty(scriptPath))
			{
				state = Play(t, state);
			}
			if (logOn)
			{
				Log(t, state);
			}
			return state;
		}

		private static void Log(double t, GamePadState state)
		{
			Buttons b = state.Buttons.buttons;
			if (state.DPad.Up == ButtonState.Pressed) b |= Buttons.DPadUp;
			if (state.DPad.Down == ButtonState.Pressed) b |= Buttons.DPadDown;
			if (state.DPad.Left == ButtonState.Pressed) b |= Buttons.DPadLeft;
			if (state.DPad.Right == ButtonState.Pressed) b |= Buttons.DPadRight;
			// Sticks in steps of 0.25, so that small wobbles do not flood the log.
			int lx = (int) Math.Round(state.ThumbSticks.Left.X * 4f);
			int ly = (int) Math.Round(state.ThumbSticks.Left.Y * 4f);
			if (b == lastButtons && lx == lastLx && ly == lastLy)
			{
				return;
			}
			lastButtons = b;
			lastLx = lx;
			lastLy = ly;
			FNALoggerEXT.LogInfo(string.Format(
				CultureInfo.InvariantCulture,
				"CMINPUT t={0:F2} b=0x{1:X8} l={2:F2},{3:F2}",
				t, (uint) b, lx / 4f, ly / 4f
			));
		}

		private static void Load()
		{
			loaded = true;
			List<double> times = new List<double>();
			List<Buttons> buttons = new List<Buttons>();
			List<Vector2> left = new List<Vector2>();
			try
			{
				foreach (string raw in File.ReadAllLines(scriptPath))
				{
					string line = raw;
					int hash = line.IndexOf('#');
					if (hash >= 0)
					{
						line = line.Substring(0, hash);
					}
					string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
					if (p.Length < 2)
					{
						continue;
					}
					string hex = p[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? p[1].Substring(2) : p[1];
					times.Add(double.Parse(p[0], CultureInfo.InvariantCulture));
					buttons.Add((Buttons) uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
					left.Add(new Vector2(
						p.Length > 2 ? float.Parse(p[2], CultureInfo.InvariantCulture) : 0f,
						p.Length > 3 ? float.Parse(p[3], CultureInfo.InvariantCulture) : 0f
					));
				}
				FNALoggerEXT.LogInfo("CMINPUT script " + scriptPath + ": " + times.Count + " lines");
			}
			catch (Exception e)
			{
				FNALoggerEXT.LogWarn("CMINPUT script " + scriptPath + " unreadable: " + e.Message);
			}
			sTime = times.ToArray();
			sButtons = buttons.ToArray();
			sLeft = left.ToArray();
		}

		private static GamePadState Play(double t, GamePadState real)
		{
			if (!loaded)
			{
				Load();
			}
			if (sTime.Length == 0)
			{
				return real;
			}
			while (sIndex + 1 < sTime.Length && sTime[sIndex + 1] <= t)
			{
				sIndex += 1;
			}
			Buttons b = (t >= sTime[sIndex]) ? sButtons[sIndex] : (Buttons) 0;
			Vector2 l = (t >= sTime[sIndex]) ? sLeft[sIndex] : Vector2.Zero;
			// FNA keeps the D-pad in both Buttons and DPad: so does the script.
			Buttons pad = b;
			return new GamePadState(
				new GamePadThumbSticks(l, Vector2.Zero),
				new GamePadTriggers(
					(b & Buttons.LeftTrigger) != 0 ? 1f : 0f,
					(b & Buttons.RightTrigger) != 0 ? 1f : 0f
				),
				new GamePadButtons(pad),
				new GamePadDPad(
					(b & Buttons.DPadUp) != 0 ? ButtonState.Pressed : ButtonState.Released,
					(b & Buttons.DPadDown) != 0 ? ButtonState.Pressed : ButtonState.Released,
					(b & Buttons.DPadLeft) != 0 ? ButtonState.Pressed : ButtonState.Released,
					(b & Buttons.DPadRight) != 0 ? ButtonState.Pressed : ButtonState.Released
				)
			);
		}
	}
}

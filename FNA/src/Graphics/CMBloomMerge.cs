#region License
/* Charlie Murder Vita rebuild: CM_BLOOM_MERGE (MS-PL, as FNA).
 * The game's bloom ends with a full-screen pass that mixes the blurred bloom into the scene, writing a second
 * 960x544 target that the final colour filter then reads: about 11 ms of GPU time per frame on the Vita. With
 * CM_BLOOM_MERGE=1 the game's BloomComponent.Draw (GamePatch) calls Merge instead of that pass: the bloom goes to
 * texture unit 1, and until the goal target is written again or the frame ends, every sprite drawn from the goal
 * is drawn from the scene instead. The final colour filter (native glue, cm_vita_gl.c) adds the bloom from unit 1
 * with the same formula as BloomCombine: base + bloom * (1 - saturate(base)).
 */
#endregion

namespace Microsoft.Xna.Framework.Graphics
{
	public static class CMBloomMerge
	{
		internal static Texture2D Goal, Scene;
		private static GraphicsDevice device;
		internal static int Merges;
		private static bool ownsUnit1;

		public static void Merge(Texture2D goal, Texture2D scene, Texture2D bloom)
		{
			Goal = goal;
			Scene = scene;
			device = scene.GraphicsDevice;
			device.Textures[1] = bloom;
			ownsUnit1 = true;
			Merges++;
		}

		/* no bloom: the goal is the scene, without the copy the game did (a full-screen pass) */
		public static void Alias(Texture2D goal, Texture2D scene)
		{
			Goal = goal;
			Scene = scene;
			device = scene.GraphicsDevice;
		}

		/* the goal written again: its own content is the real one from now on */
		internal static void OnSetTargets(RenderTargetBinding[] targets)
		{
			if (Goal == null || targets == null)
			{
				return;
			}
			for (int i = 0; i < targets.Length; i++)
			{
				if (targets[i].RenderTarget == Goal)
				{
					Goal = null;
					return;
				}
			}
		}

		internal static void OnPresent()
		{
			if (Goal == null && device == null)
			{
				return;
			}
			Goal = null;
			Scene = null;
			if (device != null)
			{
				if (ownsUnit1)
				{
					device.Textures[1] = null;   /* the bloom target is rendered to again next frame */
					ownsUnit1 = false;
				}
				device = null;
			}
		}
	}
}
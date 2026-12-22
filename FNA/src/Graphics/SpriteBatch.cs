#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

#region Using Statements
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
#endregion

namespace Microsoft.Xna.Framework.Graphics
{
	/* MSDN Docs:
	 * http://msdn.microsoft.com/en-us/library/microsoft.xna.framework.graphics.spritebatch.aspx
	 * Other References:
	 * http://directxtk.codeplex.com/SourceControl/changeset/view/17079#Src/SpriteBatch.cpp
	 * http://gamedev.stackexchange.com/questions/21220/how-exactly-does-xnas-spritebatch-work
	 */
	public class SpriteBatch : GraphicsResource
	{
		#region Private Constant Values

		// As defined by the HiDef profile spec
		private const int MAX_SPRITES = 2048;
		private const int MAX_VERTICES = MAX_SPRITES * 4;
		private const int MAX_INDICES = MAX_SPRITES * 6;

		/* This is the largest array size for a VertexBuffer using VertexPositionColorTexture.
		 * Note that we do NOT change the GPU buffer size since that would break XNA accuracy,
		 * but if you want to optimize your batching you can make this change in a custom SpriteBatch.
		 */
		private const int MAX_ARRAYSIZE = 0x3FFFFFF / 96;

		// Used to quickly flip text for DrawString
		private static readonly float[] axisDirectionX = new float[]
		{
			-1.0f,
			1.0f,
			-1.0f,
			1.0f
		};
		private static readonly float[] axisDirectionY = new float[]
		{
			-1.0f,
			-1.0f,
			1.0f,
			1.0f
		};
		private static readonly float[] axisIsMirroredX = new float[]
		{
			0.0f,
			1.0f,
			0.0f,
			1.0f
		};
		private static readonly float[] axisIsMirroredY = new float[]
		{
			0.0f,
			0.0f,
			1.0f,
			1.0f
		};

		// Used to calculate texture coordinates
		private static readonly float[] CornerOffsetX = new float[]
		{
			0.0f,
			1.0f,
			0.0f,
			1.0f
		};
		private static readonly float[] CornerOffsetY = new float[]
		{
			0.0f,
			0.0f,
			1.0f,
			1.0f
		};

		#endregion

		#region Private Variables

		// Buffer objects used for actual drawing
		private DynamicVertexBuffer vertexBuffer;
		private IndexBuffer indexBuffer;

		// Local data stored before buffering to GPU
		private SpriteInfo[] spriteInfos;
		private IntPtr[] sortedSpriteInfos; // SpriteInfo*[]
		private VertexPositionColorTexture4[] vertexInfo;
		private Texture2D[] textureInfo;

		// Default SpriteBatch Effect
		private Effect spriteEffect;
		private IntPtr spriteMatrixTransform;
		private EffectPass spriteEffectPass;

		// Tracks Begin/End calls
		private bool beginCalled;

		// Current sort mode
		private SpriteSortMode sortMode;

		// Keep render state for non-Immediate modes.
		private BlendState blendState;
		private SamplerState samplerState;
		private DepthStencilState depthStencilState;
		private RasterizerState rasterizerState;

		// How many sprites are in the current batch?
		private int numSprites;

		// Where are we in the vertex buffer ring?
		private int bufferOffset;

		/* ---- Charlie Murder Vita: CM_OPAQUE_CORES=1. The GPU pays for every blended pixel of every overlapping
		 * sprite. For a Deferred AlphaBlend/NonPremultiplied batch, each large sprite whose texture has a fully
		 * opaque area (CMOpaqueMap) also gets a "core" quad over that area. Every sprite of the batch gets its own
		 * depth, decreasing in drawing order; the cores are drawn first, opaque, writing depth, and then the sprites
		 * with a depth test, so whatever a later sprite's opaque core covers is rejected before it is shaded. The
		 * result is the same image: inside a core the sprite would have drawn exactly the core's colour on top.
		 * vitaGL gives every scene a depth buffer that starts at the far plane, and a scene starts at every render
		 * target change, so the depth counter restarts there (GraphicsDevice resets CMCoreZ). */
		private VertexPositionColorTexture4[] cmCoreInfo;
		private Texture2D[] cmCoreTex;
		private int[] cmCoreParent;
		private int cmCoreCount;
		internal static int CMCoreZ;
		internal static int CMStatCores, CMStatFlushes, CMStatSprites;
		internal static double CMStatArea;
		private const float CM_Z_STEP = 1f / 262144f;
		private static readonly DepthStencilState cmDsCore = new DepthStencilState
		{
			DepthBufferEnable = true,
			DepthBufferWriteEnable = true,
			DepthBufferFunction = CompareFunction.LessEqual
		};
		private static readonly DepthStencilState cmDsTest = new DepthStencilState
		{
			DepthBufferEnable = true,
			DepthBufferWriteEnable = false,
			DepthBufferFunction = CompareFunction.Less
		};
		private bool supportsNoOverwrite;

		// Matrix to be used when creating the projection matrix
		private Matrix transformMatrix;

		// User-provided Effect, if applicable
		private Effect customEffect;

		#endregion

		#region Private Static Variables

		/* If you use this file to make your own SpriteBatch, take the
		 * shader source and binary and load it as a file. Find it in
		 * src/Graphics/Effect/StockEffects/, the HLSL and FXB folders!
		 * -flibit
		 */
		private static readonly byte[] spriteEffectCode = SpriteEffectCode.Code;
		private static readonly short[] indexData = GenerateIndexArray();
		private static readonly TextureComparer TextureCompare = new TextureComparer();
		private static readonly BackToFrontComparer BackToFrontCompare = new BackToFrontComparer();
		private static readonly FrontToBackComparer FrontToBackCompare = new FrontToBackComparer();

		#endregion

		#region Public Constructor

		public SpriteBatch(GraphicsDevice graphicsDevice)
		{
			if (graphicsDevice == null)
			{
				throw new ArgumentNullException("graphicsDevice", "The GraphicsDevice must not be null when creating new resources.");
			}
			base.graphicsDevice = graphicsDevice;

			vertexInfo = new VertexPositionColorTexture4[MAX_SPRITES];
			textureInfo = new Texture2D[MAX_SPRITES];
			spriteInfos = new SpriteInfo[MAX_SPRITES];
			sortedSpriteInfos = new IntPtr[MAX_SPRITES];
			vertexBuffer = new DynamicVertexBuffer(
				graphicsDevice,
				VertexPositionColorTexture.VertexDeclaration,
				MAX_VERTICES,
				BufferUsage.WriteOnly
			);
			indexBuffer = new IndexBuffer(
				graphicsDevice,
				IndexElementSize.SixteenBits,
				MAX_INDICES,
				BufferUsage.WriteOnly
			);
			indexBuffer.SetData(indexData);

			spriteEffect = new Effect(
				graphicsDevice,
				spriteEffectCode
			);
			spriteMatrixTransform = spriteEffect.Parameters["MatrixTransform"].values;
			spriteEffectPass = spriteEffect.CurrentTechnique.Passes[0];

			beginCalled = false;
			numSprites = 0;
			supportsNoOverwrite = FNA3D.FNA3D_SupportsNoOverwrite(
				GraphicsDevice.GLDevice
			) == 1;
		}

		#endregion

		#region Public Dispose Method

		protected override void Dispose(bool disposing)
		{
			if (!IsDisposed)
			{
				spriteEffect.Dispose();
				indexBuffer.Dispose();
				vertexBuffer.Dispose();
			}
			base.Dispose(disposing);
		}

		#endregion

		#region Public Begin Methods

		public void Begin()
		{
			Begin(
				SpriteSortMode.Deferred,
				BlendState.AlphaBlend,
				SamplerState.LinearClamp,
				DepthStencilState.None,
				RasterizerState.CullCounterClockwise,
				null,
				Matrix.Identity
			);
		}

		public void Begin(
			SpriteSortMode sortMode,
			BlendState blendState
		) {
			Begin(
				sortMode,
				blendState,
				SamplerState.LinearClamp,
				DepthStencilState.None,
				RasterizerState.CullCounterClockwise,
				null,
				Matrix.Identity
			);
		}

		public void Begin(
			SpriteSortMode sortMode,
			BlendState blendState,
			SamplerState samplerState,
			DepthStencilState depthStencilState,
			RasterizerState rasterizerState
		) {
			Begin(
				sortMode,
				blendState,
				samplerState,
				depthStencilState,
				rasterizerState,
				null,
				Matrix.Identity
			);
		}

		public void Begin(
			SpriteSortMode sortMode,
			BlendState blendState,
			SamplerState samplerState,
			DepthStencilState depthStencilState,
			RasterizerState rasterizerState,
			Effect effect
		) {
			Begin(
				sortMode,
				blendState,
				samplerState,
				depthStencilState,
				rasterizerState,
				effect,
				Matrix.Identity
			);
		}

		public void Begin(
			SpriteSortMode sortMode,
			BlendState blendState,
			SamplerState samplerState,
			DepthStencilState depthStencilState,
			RasterizerState rasterizerState,
			Effect effect,
			Matrix transformMatrix
		) {
			if (beginCalled)
			{
				throw new InvalidOperationException("Begin cannot be called again until End has been successfully called.");
			}
			beginCalled = true;

			this.sortMode = sortMode;

			this.blendState = blendState ?? BlendState.AlphaBlend;
			this.samplerState = samplerState ?? SamplerState.LinearClamp;
			this.depthStencilState = depthStencilState ?? DepthStencilState.None;
			this.rasterizerState = rasterizerState ?? RasterizerState.CullCounterClockwise;

			customEffect = effect;
			this.transformMatrix = transformMatrix;

			if (sortMode == SpriteSortMode.Immediate)
			{
				if (graphicsDevice.spriteBeginCount > 0)
				{
					throw new InvalidOperationException("Nesting more than one SpriteBatch.Begin when using a SpriteBatch with SpriteSortMode.Immediate is not allowed.");
				}
				PrepRenderState();
				graphicsDevice.spriteImmediateBegin = true;
			}
			else if (graphicsDevice.spriteImmediateBegin)
			{
				throw new InvalidOperationException("Nesting more than one SpriteBatch.Begin when using a SpriteBatch with SpriteSortMode.Immediate is not allowed.");
			}
			graphicsDevice.spriteBeginCount++;
		}

		#endregion

		#region Public End Method

		public void End()
		{
			if (!beginCalled)
			{
				throw new InvalidOperationException("Begin must be called successfully before End can be called.");
			}
			beginCalled = false;

			if (sortMode != SpriteSortMode.Immediate)
			{
				if (CMSbProf)
				{
					long t0 = Stopwatch.GetTimestamp();
					FlushBatch();
					CMSbFlushTicks += Stopwatch.GetTimestamp() - t0;
					CMSbEnds++;
				}
				else
				{
					FlushBatch();
				}
			}
			else
			{
				graphicsDevice.spriteImmediateBegin = false;
			}
			customEffect = null;
			graphicsDevice.spriteBeginCount--;
		}

		#endregion

		#region Public Draw Methods

		public void Draw(
			Texture2D texture,
			Vector2 position,
			Color color
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			PushSprite(
				texture,
				0.0f,
				0.0f,
				1.0f,
				1.0f,
				position.X,
				position.Y,
				texture.Width,
				texture.Height,
				color,
				0.0f,
				0.0f,
				0.0f,
				1.0f,
				0.0f,
				0
			);
		}

		public void Draw(
			Texture2D texture,
			Vector2 position,
			Rectangle? sourceRectangle,
			Color color
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			float sourceX, sourceY, sourceW, sourceH;
			float destW, destH;
			if (sourceRectangle.HasValue)
			{
				sourceX = sourceRectangle.Value.X / (float) texture.Width;
				sourceY = sourceRectangle.Value.Y / (float) texture.Height;
				sourceW = sourceRectangle.Value.Width / (float) texture.Width;
				sourceH = sourceRectangle.Value.Height / (float) texture.Height;
				destW = sourceRectangle.Value.Width;
				destH = sourceRectangle.Value.Height;
			}
			else
			{
				sourceX = 0.0f;
				sourceY = 0.0f;
				sourceW = 1.0f;
				sourceH = 1.0f;
				destW = texture.Width;
				destH = texture.Height;
			}
			PushSprite(
				texture,
				sourceX,
				sourceY,
				sourceW,
				sourceH,
				position.X,
				position.Y,
				destW,
				destH,
				color,
				0.0f,
				0.0f,
				0.0f,
				1.0f,
				0.0f,
				0
			);
		}

		public void Draw(
			Texture2D texture,
			Vector2 position,
			Rectangle? sourceRectangle,
			Color color,
			float rotation,
			Vector2 origin,
			float scale,
			SpriteEffects effects,
			float layerDepth
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			float sourceX, sourceY, sourceW, sourceH;
			float destW = scale;
			float destH = scale;
			if (sourceRectangle.HasValue)
			{
				sourceX = sourceRectangle.Value.X / (float) texture.Width;
				sourceY = sourceRectangle.Value.Y / (float) texture.Height;
				sourceW = Math.Sign(sourceRectangle.Value.Width) * Math.Max(
					Math.Abs(sourceRectangle.Value.Width),
					MathHelper.FloatEpsilon
				) / (float) texture.Width;
				sourceH = Math.Sign(sourceRectangle.Value.Height) * Math.Max(
					Math.Abs(sourceRectangle.Value.Height),
					MathHelper.FloatEpsilon
				) / (float) texture.Height;
				destW *= sourceRectangle.Value.Width;
				destH *= sourceRectangle.Value.Height;
			}
			else
			{
				sourceX = 0.0f;
				sourceY = 0.0f;
				sourceW = 1.0f;
				sourceH = 1.0f;
				destW *= texture.Width;
				destH *= texture.Height;
			}
			PushSprite(
				texture,
				sourceX,
				sourceY,
				sourceW,
				sourceH,
				position.X,
				position.Y,
				destW,
				destH,
				color,
				origin.X / sourceW / (float) texture.Width,
				origin.Y / sourceH / (float) texture.Height,
				(float) Math.Sin(rotation),
				(float) Math.Cos(rotation),
				layerDepth,
				(int) (effects & (SpriteEffects) 0x03)
			);
		}

		public void Draw(
			Texture2D texture,
			Vector2 position,
			Rectangle? sourceRectangle,
			Color color,
			float rotation,
			Vector2 origin,
			Vector2 scale,
			SpriteEffects effects,
			float layerDepth
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			float sourceX, sourceY, sourceW, sourceH;
			if (sourceRectangle.HasValue)
			{
				sourceX = sourceRectangle.Value.X / (float) texture.Width;
				sourceY = sourceRectangle.Value.Y / (float) texture.Height;
				sourceW = Math.Sign(sourceRectangle.Value.Width) * Math.Max(
					Math.Abs(sourceRectangle.Value.Width),
					MathHelper.FloatEpsilon
				) / (float) texture.Width;
				sourceH = Math.Sign(sourceRectangle.Value.Height) * Math.Max(
					Math.Abs(sourceRectangle.Value.Height),
					MathHelper.FloatEpsilon
				) / (float) texture.Height;
				scale.X *= sourceRectangle.Value.Width;
				scale.Y *= sourceRectangle.Value.Height;
			}
			else
			{
				sourceX = 0.0f;
				sourceY = 0.0f;
				sourceW = 1.0f;
				sourceH = 1.0f;
				scale.X *= texture.Width;
				scale.Y *= texture.Height;
			}
			PushSprite(
				texture,
				sourceX,
				sourceY,
				sourceW,
				sourceH,
				position.X,
				position.Y,
				scale.X,
				scale.Y,
				color,
				origin.X / sourceW / (float) texture.Width,
				origin.Y / sourceH / (float) texture.Height,
				(float) Math.Sin(rotation),
				(float) Math.Cos(rotation),
				layerDepth,
				(int) (effects & (SpriteEffects) 0x03)
			);
		}

		public void Draw(
			Texture2D texture,
			Rectangle destinationRectangle,
			Color color
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			PushSprite(
				texture,
				0.0f,
				0.0f,
				1.0f,
				1.0f,
				destinationRectangle.X,
				destinationRectangle.Y,
				destinationRectangle.Width,
				destinationRectangle.Height,
				color,
				0.0f,
				0.0f,
				0.0f,
				1.0f,
				0.0f,
				0
			);
		}

		public void Draw(
			Texture2D texture,
			Rectangle destinationRectangle,
			Rectangle? sourceRectangle,
			Color color
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			float sourceX, sourceY, sourceW, sourceH;
			if (sourceRectangle.HasValue)
			{
				sourceX = sourceRectangle.Value.X / (float) texture.Width;
				sourceY = sourceRectangle.Value.Y / (float) texture.Height;
				sourceW = sourceRectangle.Value.Width / (float) texture.Width;
				sourceH = sourceRectangle.Value.Height / (float) texture.Height;
			}
			else
			{
				sourceX = 0.0f;
				sourceY = 0.0f;
				sourceW = 1.0f;
				sourceH = 1.0f;
			}
			PushSprite(
				texture,
				sourceX,
				sourceY,
				sourceW,
				sourceH,
				destinationRectangle.X,
				destinationRectangle.Y,
				destinationRectangle.Width,
				destinationRectangle.Height,
				color,
				0.0f,
				0.0f,
				0.0f,
				1.0f,
				0.0f,
				0
			);
		}

		public void Draw(
			Texture2D texture,
			Rectangle destinationRectangle,
			Rectangle? sourceRectangle,
			Color color,
			float rotation,
			Vector2 origin,
			SpriteEffects effects,
			float layerDepth
		) {
			if (texture == null)
			{
				throw new ArgumentNullException("texture", "This method does not accept null for this parameter.");
			}
			CheckBegin();
			float sourceX, sourceY, sourceW, sourceH;
			if (sourceRectangle.HasValue)
			{
				sourceX = sourceRectangle.Value.X / (float) texture.Width;
				sourceY = sourceRectangle.Value.Y / (float) texture.Height;
				sourceW = Math.Sign(sourceRectangle.Value.Width) * Math.Max(
					Math.Abs(sourceRectangle.Value.Width),
					MathHelper.FloatEpsilon
				) / (float) texture.Width;
				sourceH = Math.Sign(sourceRectangle.Value.Height) * Math.Max(
					Math.Abs(sourceRectangle.Value.Height),
					MathHelper.FloatEpsilon
				) / (float) texture.Height;
			}
			else
			{
				sourceX = 0.0f;
				sourceY = 0.0f;
				sourceW = 1.0f;
				sourceH = 1.0f;
			}
			PushSprite(
				texture,
				sourceX,
				sourceY,
				sourceW,
				sourceH,
				destinationRectangle.X,
				destinationRectangle.Y,
				destinationRectangle.Width,
				destinationRectangle.Height,
				color,
				origin.X / sourceW / (float) texture.Width,
				origin.Y / sourceH / (float) texture.Height,
				(float) Math.Sin(rotation),
				(float) Math.Cos(rotation),
				layerDepth,
				(int) (effects & (SpriteEffects) 0x03)
			);
		}

		#endregion

		#region Public DrawString Methods

		public void DrawString(
			SpriteFont spriteFont,
			StringBuilder text,
			Vector2 position,
			Color color
		) {
			if (text == null)
			{
				throw new ArgumentNullException("text");
			}
			DrawString(
				spriteFont,
				text,
				position,
				color,
				0.0f,
				Vector2.Zero,
				Vector2.One,
				SpriteEffects.None,
				0.0f
			);
		}

		public void DrawString(
			SpriteFont spriteFont,
			StringBuilder text,
			Vector2 position,
			Color color,
			float rotation,
			Vector2 origin,
			float scale,
			SpriteEffects effects,
			float layerDepth
		) {
			if (text == null)
			{
				throw new ArgumentNullException("text");
			}
			DrawString(
				spriteFont,
				text,
				position,
				color,
				rotation,
				origin,
				new Vector2(scale),
				effects,
				layerDepth
			);
		}

		public void DrawString(
			SpriteFont spriteFont,
			StringBuilder text,
			Vector2 position,
			Color color,
			float rotation,
			Vector2 origin,
			Vector2 scale,
			SpriteEffects effects,
			float layerDepth
		) {
			/* FIXME: This method is a duplicate of DrawString(string)!
			 * The only difference is how we iterate through the StringBuilder.
			 * We don't use ToString() since it generates garbage.
			 * -flibit
			 */
			if (spriteFont == null)
			{
				throw new ArgumentNullException("spriteFont");
			}
			if (text == null)
			{
				throw new ArgumentNullException("text");
			}
			CheckBegin();
			if (text.Length == 0)
			{
				return;
			}
			effects &= (SpriteEffects) 0x03;

			/* We pull all these internal variables in at once so
			 * anyone who wants to use this file to make their own
			 * SpriteBatch can easily replace these with reflection.
			 * -flibit
			 */
			Texture2D textureValue = spriteFont.textureValue;
			List<Rectangle> glyphData = spriteFont.glyphData;
			List<Rectangle> croppingData = spriteFont.croppingData;
			List<Vector3> kerning = spriteFont.kerning;
			Dictionary<char, int> characterIndexMap = spriteFont.characterIndexMap;

			// FIXME: This needs an accuracy check! -flibit

			// Calculate offsets/axes, using the string size for flipped text
			Vector2 baseOffset = origin;
			float axisDirX = axisDirectionX[(int) effects];
			float axisDirY = axisDirectionY[(int) effects];
			float axisDirMirrorX = 0.0f;
			float axisDirMirrorY = 0.0f;
			if (effects != SpriteEffects.None)
			{
				Vector2 size = spriteFont.MeasureString(text);
				baseOffset.X -= size.X * axisIsMirroredX[(int) effects];
				baseOffset.Y -= size.Y * axisIsMirroredY[(int) effects];
				axisDirMirrorX = axisIsMirroredX[(int) effects];
				axisDirMirrorY = axisIsMirroredY[(int) effects];
			}

			Vector2 curOffset = Vector2.Zero;
			bool firstInLine = true;
			for (int i = 0; i < text.Length; i += 1)
			{
				char c = text[i];

				// Special characters
				if (c == '\r')
				{
					continue;
				}
				if (c == '\n')
				{
					curOffset.X = 0.0f;
					curOffset.Y += spriteFont.LineSpacing;
					firstInLine = true;
					continue;
				}

				/* Get the List index from the character map, defaulting to the
				 * DefaultCharacter if it's set.
				 */
				int index;
				if (!characterIndexMap.TryGetValue(c, out index))
				{
					if (!spriteFont.DefaultCharacter.HasValue)
					{
						throw new ArgumentException("The character '" + c + "' (0x" + ((uint) c).ToString("x4") + ") is not available in this SpriteFont. If applicable, adjust the font's start and end CharacterRegions to include this character.", "character");
					}
					index = characterIndexMap[spriteFont.DefaultCharacter.Value];
				}

				/* For the first character in a line, always push the width
				 * rightward, even if the kerning pushes the character to the
				 * left.
				 */
				Vector3 cKern = kerning[index];
				if (firstInLine)
				{
					curOffset.X += Math.Abs(cKern.X);
					firstInLine = false;
				}
				else
				{
					curOffset.X += spriteFont.Spacing + cKern.X;
				}

				// Calculate the character origin
				Rectangle cCrop = croppingData[index];
				Rectangle cGlyph = glyphData[index];
				float offsetX = baseOffset.X + (
					curOffset.X + cCrop.X
				) * axisDirX;
				float offsetY = baseOffset.Y + (
					curOffset.Y + cCrop.Y
				) * axisDirY;
				if (effects != SpriteEffects.None)
				{
					offsetX += cGlyph.Width * axisDirMirrorX;
					offsetY += cGlyph.Height * axisDirMirrorY;
				}

				// Draw!
				float sourceW = Math.Sign(cGlyph.Width) * Math.Max(
					Math.Abs(cGlyph.Width),
					MathHelper.FloatEpsilon
				) / (float) textureValue.Width;
				float sourceH = Math.Sign(cGlyph.Height) * Math.Max(
					Math.Abs(cGlyph.Height),
					MathHelper.FloatEpsilon
				) / (float) textureValue.Height;
				PushSprite(
					textureValue,
					cGlyph.X / (float) textureValue.Width,
					cGlyph.Y / (float) textureValue.Height,
					sourceW,
					sourceH,
					position.X,
					position.Y,
					cGlyph.Width * scale.X,
					cGlyph.Height * scale.Y,
					color,
					offsetX / sourceW / (float) textureValue.Width,
					offsetY / sourceH / (float) textureValue.Height,
					(float) Math.Sin(rotation),
					(float) Math.Cos(rotation),
					layerDepth,
					(int) effects
				);

				/* Add the character width and right-side
				 * bearing to the line width.
				 */
				curOffset.X += cKern.Y + cKern.Z;
			}
		}

		public void DrawString(
			SpriteFont spriteFont,
			string text,
			Vector2 position,
			Color color
		) {
			DrawString(
				spriteFont,
				text,
				position,
				color,
				0.0f,
				Vector2.Zero,
				Vector2.One,
				SpriteEffects.None,
				0.0f
			);
		}

		public void DrawString(
			SpriteFont spriteFont,
			string text,
			Vector2 position,
			Color color,
			float rotation,
			Vector2 origin,
			float scale,
			SpriteEffects effects,
			float layerDepth
		) {
			DrawString(
				spriteFont,
				text,
				position,
				color,
				rotation,
				origin,
				new Vector2(scale),
				effects,
				layerDepth
			);
		}

		public void DrawString(
			SpriteFont spriteFont,
			string text,
			Vector2 position,
			Color color,
			float rotation,
			Vector2 origin,
			Vector2 scale,
			SpriteEffects effects,
			float layerDepth
		) {
			/* FIXME: This method is a duplicate of DrawString(StringBuilder)!
			 * The only difference is how we iterate through the string.
			 * -flibit
			 */
			if (spriteFont == null)
			{
				throw new ArgumentNullException("spriteFont");
			}
			if (text == null)
			{
				throw new ArgumentNullException("text");
			}
			CheckBegin();
			if (text.Length == 0)
			{
				return;
			}
			effects &= (SpriteEffects) 0x03;

			/* We pull all these internal variables in at once so
			 * anyone who wants to use this file to make their own
			 * SpriteBatch can easily replace these with reflection.
			 * -flibit
			 */
			Texture2D textureValue = spriteFont.textureValue;
			List<Rectangle> glyphData = spriteFont.glyphData;
			List<Rectangle> croppingData = spriteFont.croppingData;
			List<Vector3> kerning = spriteFont.kerning;
			Dictionary<char, int> characterIndexMap = spriteFont.characterIndexMap;

			// FIXME: This needs an accuracy check! -flibit

			// Calculate offsets/axes, using the string size for flipped text
			Vector2 baseOffset = origin;
			float axisDirX = axisDirectionX[(int) effects];
			float axisDirY = axisDirectionY[(int) effects];
			float axisDirMirrorX = 0.0f;
			float axisDirMirrorY = 0.0f;
			if (effects != SpriteEffects.None)
			{
				Vector2 size = spriteFont.MeasureString(text);
				baseOffset.X -= size.X * axisIsMirroredX[(int) effects];
				baseOffset.Y -= size.Y * axisIsMirroredY[(int) effects];
				axisDirMirrorX = axisIsMirroredX[(int) effects];
				axisDirMirrorY = axisIsMirroredY[(int) effects];
			}

			Vector2 curOffset = Vector2.Zero;
			bool firstInLine = true;
			foreach (char c in text)
			{
				// Special characters
				if (c == '\r')
				{
					continue;
				}
				if (c == '\n')
				{
					curOffset.X = 0.0f;
					curOffset.Y += spriteFont.LineSpacing;
					firstInLine = true;
					continue;
				}

				/* Get the List index from the character map, defaulting to the
				 * DefaultCharacter if it's set.
				 */
				int index;
				if (!characterIndexMap.TryGetValue(c, out index))
				{
					if (!spriteFont.DefaultCharacter.HasValue)
					{
						throw new ArgumentException("The character '" + c + "' (0x" + ((uint) c).ToString("x4") + ") is not available in this SpriteFont. If applicable, adjust the font's start and end CharacterRegions to include this character.", "character");
					}
					index = characterIndexMap[spriteFont.DefaultCharacter.Value];
				}

				/* For the first character in a line, always push the width
				 * rightward, even if the kerning pushes the character to the
				 * left.
				 */
				Vector3 cKern = kerning[index];
				if (firstInLine)
				{
					curOffset.X += Math.Abs(cKern.X);
					firstInLine = false;
				}
				else
				{
					curOffset.X += spriteFont.Spacing + cKern.X;
				}

				// Calculate the character origin
				Rectangle cCrop = croppingData[index];
				Rectangle cGlyph = glyphData[index];
				float offsetX = baseOffset.X + (
					curOffset.X + cCrop.X
				) * axisDirX;
				float offsetY = baseOffset.Y + (
					curOffset.Y + cCrop.Y
				) * axisDirY;
				if (effects != SpriteEffects.None)
				{
					offsetX += cGlyph.Width * axisDirMirrorX;
					offsetY += cGlyph.Height * axisDirMirrorY;
				}

				// Draw!
				float sourceW = Math.Sign(cGlyph.Width) * Math.Max(
					Math.Abs(cGlyph.Width),
					MathHelper.FloatEpsilon
				) / (float) textureValue.Width;
				float sourceH = Math.Sign(cGlyph.Height) * Math.Max(
					Math.Abs(cGlyph.Height),
					MathHelper.FloatEpsilon
				) / (float) textureValue.Height;
				PushSprite(
					textureValue,
					cGlyph.X / (float) textureValue.Width,
					cGlyph.Y / (float) textureValue.Height,
					sourceW,
					sourceH,
					position.X,
					position.Y,
					cGlyph.Width * scale.X,
					cGlyph.Height * scale.Y,
					color,
					offsetX / sourceW / (float) textureValue.Width,
					offsetY / sourceH / (float) textureValue.Height,
					(float) Math.Sin(rotation),
					(float) Math.Cos(rotation),
					layerDepth,
					(int) effects
				);

				/* Add the character width and right-side
				 * bearing to the line width.
				 */
				curOffset.X += cKern.Y + cKern.Z;
			}
		}

		#endregion

		#region Private Methods

		/* CM_SB_PROF=1: time spent generating sprites (PushSprite, every Draw and every glyph of DrawString) and
		 * flushing batches (End, GL calls included), to split the game's ~33 ms draw time into FNA and game code.
		 * GetTimestamp twice per sprite costs some time itself: compare the game draw time with it off. */
		internal static readonly bool CMSbProf = Environment.GetEnvironmentVariable("CM_SB_PROF") == "1";
		internal static long CMSbPushTicks, CMSbFlushTicks;
		internal static int CMSbPushes, CMSbEnds;

		private void PushSprite(
			Texture2D texture,
			float sourceX,
			float sourceY,
			float sourceW,
			float sourceH,
			float destinationX,
			float destinationY,
			float destinationW,
			float destinationH,
			Color color,
			float originX,
			float originY,
			float rotationSin,
			float rotationCos,
			float depth,
			int effects
		) {
			if (CMBloomMerge.Goal != null && texture == CMBloomMerge.Goal)
			{
				texture = CMBloomMerge.Scene;
			}
			if (!CMSbProf)
			{
				PushSpriteCore(texture, sourceX, sourceY, sourceW, sourceH, destinationX, destinationY, destinationW, destinationH, color, originX, originY, rotationSin, rotationCos, depth, effects);
				return;
			}
			long t0 = Stopwatch.GetTimestamp();
			PushSpriteCore(texture, sourceX, sourceY, sourceW, sourceH, destinationX, destinationY, destinationW, destinationH, color, originX, originY, rotationSin, rotationCos, depth, effects);
			CMSbPushTicks += Stopwatch.GetTimestamp() - t0;
			CMSbPushes++;
		}

		private unsafe void PushSpriteCore(
			Texture2D texture,
			float sourceX,
			float sourceY,
			float sourceW,
			float sourceH,
			float destinationX,
			float destinationY,
			float destinationW,
			float destinationH,
			Color color,
			float originX,
			float originY,
			float rotationSin,
			float rotationCos,
			float depth,
			int effects
		) {
			if (numSprites >= vertexInfo.Length)
			{
				if (vertexInfo.Length >= MAX_ARRAYSIZE)
				{
					/* FIXME: We're doing this for safety but it's possible that
					 * XNA just keeps expanding and crashes with OutOfMemory.
					 * Since GraphicsProfile has a buffer cap, we use that for safety.
					 * This might change if someone depends on running out of memory(?!).
					 */
					FlushBatch();
				}
				else
				{
					/* We're out of room, add another batch max
					 * to the total array size. This is required for
					 * sprite sorting accuracy; note that we do NOT
					 * increase the graphics buffer sizes!
					 * -flibit
					 */
					int newMax = Math.Min(vertexInfo.Length * 2, MAX_ARRAYSIZE);
					Array.Resize(ref vertexInfo, newMax);
					Array.Resize(ref textureInfo, newMax);
					Array.Resize(ref spriteInfos, newMax);
					Array.Resize(ref sortedSpriteInfos, newMax);
				}
			}

			if (sortMode == SpriteSortMode.Immediate)
			{
				int offset;
				fixed (VertexPositionColorTexture4* sprite = &vertexInfo[0])
				{
					GenerateVertexInfo(
						sprite,
						sourceX,
						sourceY,
						sourceW,
						sourceH,
						destinationX,
						destinationY,
						destinationW,
						destinationH,
						color,
						originX,
						originY,
						rotationSin,
						rotationCos,
						depth,
						effects
					);

					if (supportsNoOverwrite)
					{
						offset = UpdateVertexBuffer(0, 1);
					}
					else
					{
						/* We do NOT use Discard here because
						 * it would be stupid to reallocate the
						 * whole buffer just for one sprite.
						 *
						 * Unless you're using this to blit a
						 * target, stop using Immediate ya donut
						 * -flibit
						 */
						offset = 0;
						vertexBuffer.SetDataPointerEXT(
							0,
							(IntPtr) sprite,
							VertexPositionColorTexture4.RealStride,
							SetDataOptions.None
						);
					}
				}
				DrawPrimitives(texture, offset, 1);
			}
			else if (sortMode == SpriteSortMode.Deferred)
			{
				fixed (VertexPositionColorTexture4* sprite = &vertexInfo[numSprites])
				{
					GenerateVertexInfo(
						sprite,
						sourceX,
						sourceY,
						sourceW,
						sourceH,
						destinationX,
						destinationY,
						destinationW,
						destinationH,
						color,
						originX,
						originY,
						rotationSin,
						rotationCos,
						depth,
						effects
					);
				}

				textureInfo[numSprites] = texture;
				numSprites += 1;
				if (CMOpaqueMap.Enabled && texture.CMOpaque != null)
				{
					CMTryCore(
						texture,
						sourceX,
						sourceY,
						sourceW,
						sourceH,
						destinationX,
						destinationY,
						destinationW,
						destinationH,
						color,
						originX,
						originY,
						rotationSin,
						rotationCos,
						effects
					);
				}
			}
			else			{
				fixed (SpriteInfo* spriteInfo = &spriteInfos[numSprites])
				{
					spriteInfo->textureHash = texture.GetHashCode();
					spriteInfo->sourceX = sourceX;
					spriteInfo->sourceY = sourceY;
					spriteInfo->sourceW = sourceW;
					spriteInfo->sourceH = sourceH;
					spriteInfo->destinationX = destinationX;
					spriteInfo->destinationY = destinationY;
					spriteInfo->destinationW = destinationW;
					spriteInfo->destinationH = destinationH;
					spriteInfo->color = color;
					spriteInfo->originX = originX;
					spriteInfo->originY = originY;
					spriteInfo->rotationSin = rotationSin;
					spriteInfo->rotationCos = rotationCos;
					spriteInfo->depth = depth;
					spriteInfo->effects = effects;
				}

				textureInfo[numSprites] = texture;
				numSprites += 1;
			}
		}

		/* Charlie Murder Vita rebuild: CM_HALF_GLOWS=1 (idea and logic from the original Vita port, off there too by
		 * default). A batch made only of the game's glow textures (gfx/glow*) that covers its area more than 1.6
		 * times over (and over 200 kpx) is drawn at half size into its own target, then composited once. */
		internal static long CMSbPrepTicks, CMSbUploadTicks, CMSbDrawTicks;
		internal static readonly bool CMHalfGlows = Environment.GetEnvironmentVariable("CM_HALF_GLOWS") == "1";
		internal static int CMGlowGroups;
		internal static double CMGlowArea, CMGlowComposite;
		private static RenderTarget2D cmGlowRT;
		private static SpriteBatch cmGlowComposite;
		private static readonly BlendState cmNonPremulToPremul = new BlendState
		{
			ColorSourceBlend = Blend.SourceAlpha,
			ColorDestinationBlend = Blend.InverseSourceAlpha,
			AlphaSourceBlend = Blend.One,
			AlphaDestinationBlend = Blend.InverseSourceAlpha
		};

		private void FlushBatch()
		{
			if (!CMHalfGlows || numSprites <= 0 || !CMTryGlowFlush())
			{
				FlushBatchCore();
			}
		}

		private unsafe bool CMTryGlowFlush()
		{
			if (sortMode != SpriteSortMode.Deferred || customEffect != null || numSprites > MAX_SPRITES || this == cmGlowComposite)
			{
				return false;
			}
			BlendState bs = blendState ?? BlendState.AlphaBlend;
			bool additive;
			BlendState drawBs;
			if (bs == BlendState.Additive || (bs.ColorSourceBlend == Blend.SourceAlpha && bs.ColorDestinationBlend == Blend.One && bs.ColorBlendFunction == BlendFunction.Add))
			{
				additive = true;
				drawBs = bs;
			}
			else if (bs == BlendState.NonPremultiplied)
			{
				additive = false;
				drawBs = cmNonPremulToPremul;
			}
			else if (bs == BlendState.AlphaBlend)
			{
				additive = false;
				drawBs = bs;
			}
			else
			{
				return false;
			}
			for (int i = 0; i < numSprites; i += 1)
			{
				string name = textureInfo[i].Name;
				if (name == null || !name.StartsWith("gfx/glow", StringComparison.Ordinal))
				{
					return false;
				}
			}
			RenderTargetBinding[] targets = GraphicsDevice.GetRenderTargets();
			if (targets.Length != 1)
			{
				return false;
			}
			RenderTarget2D target = targets[0].RenderTarget as RenderTarget2D;
			if (target == null || target.Width < 64 || target.Height < 64)
			{
				return false;
			}
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			double area = 0.0;
			Matrix m = transformMatrix;
			fixed (VertexPositionColorTexture4* p = &vertexInfo[0])
			{
				for (int j = 0; j < numSprites; j += 1)
				{
					VertexPositionColorTexture4* s = p + j;
					for (int k = 0; k < 4; k += 1)
					{
						Vector3 v = k == 0 ? s->Position0 : k == 1 ? s->Position1 : k == 2 ? s->Position2 : s->Position3;
						float x = v.X * m.M11 + v.Y * m.M21 + m.M41;
						float y = v.X * m.M12 + v.Y * m.M22 + m.M42;
						if (x < minX) minX = x;
						if (x > maxX) maxX = x;
						if (y < minY) minY = y;
						if (y > maxY) maxY = y;
					}
					float ax = s->Position1.X - s->Position0.X, ay = s->Position1.Y - s->Position0.Y;
					float bx = s->Position2.X - s->Position0.X, by = s->Position2.Y - s->Position0.Y;
					area += Math.Abs(ax * by - ay * bx);
				}
			}
			area *= Math.Abs(m.M11 * m.M22 - m.M12 * m.M21);
			int x0 = Math.Max(0, ((int) Math.Floor(minX) - 2) & -2);
			int y0 = Math.Max(0, ((int) Math.Floor(minY) - 2) & -2);
			int x1 = Math.Min(target.Width, ((int) Math.Ceiling(maxX) + 3) & -2);
			int y1 = Math.Min(target.Height, ((int) Math.Ceiling(maxY) + 3) & -2);
			if (float.IsNaN(minX) || x1 <= x0 || y1 <= y0)
			{
				numSprites = 0;   /* all off screen */
				return true;
			}
			double box = (double) (x1 - x0) * (y1 - y0);
			if (area < 1.6 * box || area < 200000.0)
			{
				return false;
			}
			int hw = target.Width / 2, hh = target.Height / 2;
			if (cmGlowRT == null || cmGlowRT.IsDisposed || cmGlowRT.Width != hw || cmGlowRT.Height != hh)
			{
				if (cmGlowRT != null)
				{
					cmGlowRT.Dispose();
				}
				cmGlowRT = new RenderTarget2D(GraphicsDevice, hw, hh, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
				if (cmGlowComposite == null)
				{
					cmGlowComposite = new SpriteBatch(GraphicsDevice);
				}
			}
			Viewport vp = GraphicsDevice.Viewport;
			GraphicsDevice.SetRenderTarget(cmGlowRT);
			GraphicsDevice.Clear(Color.Transparent);
			BlendState oldBs = blendState;
			transformMatrix = m * Matrix.CreateScale(0.5f, 0.5f, 1f);
			blendState = drawBs;
			FlushBatchCore();
			transformMatrix = m;
			blendState = oldBs;
			GraphicsDevice.CMNoDiscardClear = true;
			GraphicsDevice.SetRenderTargets(targets);
			GraphicsDevice.CMNoDiscardClear = false;
			GraphicsDevice.Viewport = vp;
			cmGlowComposite.Begin(SpriteSortMode.Deferred, additive ? BlendState.Additive : BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
			cmGlowComposite.Draw(cmGlowRT, new Rectangle(x0, y0, x1 - x0, y1 - y0), new Rectangle(x0 / 2, y0 / 2, (x1 - x0) / 2, (y1 - y0) / 2), Color.White);
			cmGlowComposite.End();
			GraphicsDevice.BlendState = blendState;
			GraphicsDevice.SamplerStates[0] = samplerState;
			GraphicsDevice.DepthStencilState = depthStencilState;
			GraphicsDevice.RasterizerState = rasterizerState;
			CMGlowGroups += 1;
			CMGlowArea += area;
			CMGlowComposite += box;
			return true;
		}

		private unsafe void FlushBatchCore()
		{
			long cmT = CMSbProf ? Stopwatch.GetTimestamp() : 0;
			PrepRenderState();
			if (CMSbProf) { long n = Stopwatch.GetTimestamp(); CMSbPrepTicks += n - cmT; }

			if (numSprites == 0)
			{
				// Nothing to do.
				cmCoreCount = 0;
				return;
			}

			bool cmCores = cmCoreCount > 0 && CMDrawCores();

			if (sortMode != SpriteSortMode.Deferred)
			{
				IComparer<IntPtr> comparer;
				if (sortMode == SpriteSortMode.Texture)
				{
					comparer = TextureCompare;
				}
				else if (sortMode == SpriteSortMode.BackToFront)
				{
					comparer = BackToFrontCompare;
				}
				else
				{
					comparer = FrontToBackCompare;
				}
				fixed (SpriteInfo* spriteInfo = &spriteInfos[0]) {
				fixed (IntPtr* sortedSpriteInfo = &sortedSpriteInfos[0]) {
				fixed (VertexPositionColorTexture4* sprites = &vertexInfo[0])
				{
					for (int i = 0; i < numSprites; i += 1)
					{
						sortedSpriteInfo[i] = (IntPtr) (&spriteInfo[i]);
					}
					Array.Sort(
						sortedSpriteInfos,
						textureInfo,
						0,
						numSprites,
						comparer
					);
					for (int i = 0; i < numSprites; i += 1)
					{
						SpriteInfo* info = (SpriteInfo*) sortedSpriteInfo[i];
						GenerateVertexInfo(
							&sprites[i],
							info->sourceX,
							info->sourceY,
							info->sourceW,
							info->sourceH,
							info->destinationX,
							info->destinationY,
							info->destinationW,
							info->destinationH,
							info->color,
							info->originX,
							info->originY,
							info->rotationSin,
							info->rotationCos,
							info->depth,
							info->effects
						);
					}
				}}}
			}

			if (cmCoverClear && arrayOffset0IsCover())
			{
				GraphicsDevice.CMNextDrawCovers = true;
			}

			int arrayOffset = 0;
		nextbatch:
			int batchSize = Math.Min(numSprites, MAX_SPRITES);
			if (CMSbProf) cmT = Stopwatch.GetTimestamp();
			int baseOff = UpdateVertexBuffer(arrayOffset, batchSize);
			if (CMSbProf) { long n = Stopwatch.GetTimestamp(); CMSbUploadTicks += n - cmT; cmT = n; }
			int offset = 0;

			Texture2D curTexture = textureInfo[arrayOffset];
			for (int i = 1; i < batchSize; i += 1)
			{
				Texture2D tex = textureInfo[arrayOffset + i];
				if (tex != curTexture)
				{
					DrawPrimitives(curTexture, baseOff + offset, i - offset);
					curTexture = tex;
					offset = i;
				}
			}
			DrawPrimitives(curTexture, baseOff + offset, batchSize - offset);
			if (CMSbProf) CMSbDrawTicks += Stopwatch.GetTimestamp() - cmT;

			if (cmCores)
			{
				GraphicsDevice.DepthStencilState = depthStencilState;
				cmCores = false;
			}

			if (numSprites > MAX_SPRITES)
			{
				numSprites -= MAX_SPRITES;
				arrayOffset += MAX_SPRITES;
				goto nextbatch;
			}
			numSprites = 0;
		}

		private unsafe void CMTryCore(
			Texture2D texture,
			float sourceX,
			float sourceY,
			float sourceW,
			float sourceH,
			float destinationX,
			float destinationY,
			float destinationW,
			float destinationH,
			Color color,
			float originX,
			float originY,
			float rotationSin,
			float rotationCos,
			int effects
		) {
			if (	customEffect != null ||
				color.A != 255 ||
				(blendState != BlendState.AlphaBlend && blendState != BlendState.NonPremultiplied) ||
				depthStencilState != DepthStencilState.None ||
				transformMatrix.M13 != 0f || transformMatrix.M23 != 0f || transformMatrix.M33 <= 0f ||
				numSprites > MAX_SPRITES ||
				sourceW <= 0f || sourceH <= 0f	)
			{
				return;
			}
			float scale = Math.Abs((transformMatrix.M11 * transformMatrix.M22) - (transformMatrix.M12 * transformMatrix.M21));
			float area = Math.Abs(destinationW * destinationH) * scale;
			if (area < 4096f || float.IsInfinity(area) || float.IsNaN(area))
			{
				return;
			}
			float cu0, cv0, cu1, cv1;
			if (!texture.CMOpaque.Core(sourceX, sourceY, sourceX + sourceW, sourceY + sourceH, out cu0, out cv0, out cu1, out cv1))
			{
				return;
			}
			// the core as fractions of the source rectangle
			float fx0 = (cu0 - sourceX) / sourceW, fx1 = (cu1 - sourceX) / sourceW;
			float fy0 = (cv0 - sourceY) / sourceH, fy1 = (cv1 - sourceY) / sourceH;
			float fw = fx1 - fx0, fh = fy1 - fy0;
			if (fw <= 0f || fh <= 0f || fw * fh * area < 2048f)
			{
				return;
			}
			if (cmCoreInfo == null)
			{
				cmCoreInfo = new VertexPositionColorTexture4[MAX_SPRITES];
				cmCoreTex = new Texture2D[MAX_SPRITES];
				cmCoreParent = new int[MAX_SPRITES];
			}
			if (cmCoreCount >= MAX_SPRITES)
			{
				return;
			}
			// where the core sits in the destination quad (texture coordinates are flipped, positions are not)
			float px0 = ((effects & 1) != 0) ? (1f - fx1) : fx0;
			float py0 = ((effects & 2) != 0) ? (1f - fy1) : fy0;
			fixed (VertexPositionColorTexture4* core = &cmCoreInfo[cmCoreCount])
			{
				GenerateVertexInfo(
					core,
					cu0,
					cv0,
					cu1 - cu0,
					cv1 - cv0,
					destinationX,
					destinationY,
					destinationW * fw,
					destinationH * fh,
					color,
					(originX - px0) / fw,
					(originY - py0) / fh,
					rotationSin,
					rotationCos,
					0f,
					effects
				);
			}
			cmCoreTex[cmCoreCount] = texture;
			cmCoreParent[cmCoreCount] = numSprites - 1;
			cmCoreCount += 1;
			CMStatCores += 1;
			CMStatArea += fw * fh * area;
		}

		/* CM_COVER_CLEAR: the first sprite of an Opaque batch, untransformed,
		 * axis-aligned and covering the whole viewport, which is the whole
		 * target, with no scissor: a clear held before it is useless (the
		 * post-process passes: SetRenderTarget, then one full-screen quad).
		 */
		private static readonly bool cmCoverClear = Environment.GetEnvironmentVariable("CM_COVER_CLEAR") == "1";

		private unsafe bool arrayOffset0IsCover()
		{
			BlendState b = blendState;
			if (	b.ColorSourceBlend != Blend.One || b.ColorDestinationBlend != Blend.Zero ||
				b.AlphaSourceBlend != Blend.One || b.AlphaDestinationBlend != Blend.Zero ||
				b.ColorBlendFunction != BlendFunction.Add || b.AlphaBlendFunction != BlendFunction.Add ||
				b.ColorWriteChannels != ColorWriteChannels.All ||
				rasterizerState.ScissorTestEnable ||
				transformMatrix != Matrix.Identity	)
			{
				return false;
			}
			Viewport vp = GraphicsDevice.Viewport;
			int tw, th;
			if (!GraphicsDevice.CMTargetSize(out tw, out th) ||
				vp.X != 0 || vp.Y != 0 || vp.Width != tw || vp.Height != th)
			{
				return false;
			}
			fixed (VertexPositionColorTexture4* s = &vertexInfo[0])
			{
				Vector3 p0 = s->Position0, p1 = s->Position1, p2 = s->Position2, p3 = s->Position3;
				float x0 = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
				float x1 = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
				float y0 = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
				float y1 = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
				if (x0 > 0f || y0 > 0f || x1 < tw || y1 < th)
				{
					return false;
				}
				// Axis-aligned: every corner sits on the bounding box's corners.
				if (	(p0.X != x0 && p0.X != x1) || (p1.X != x0 && p1.X != x1) ||
					(p2.X != x0 && p2.X != x1) || (p3.X != x0 && p3.X != x1) ||
					(p0.Y != y0 && p0.Y != y1) || (p1.Y != y0 && p1.Y != y1) ||
					(p2.Y != y0 && p2.Y != y1) || (p3.Y != y0 && p3.Y != y1) ||
					p0.X == p1.X && p1.X == p2.X	)
				{
					return false;
				}
			}
			return true;
		}

		private unsafe bool CMDrawCores()
		{
			int n = cmCoreCount;
			cmCoreCount = 0;
			if (numSprites > MAX_SPRITES || CMCoreZ + numSprites + 2 > 200000)
			{
				Array.Clear(cmCoreTex, 0, n);
				return false;
			}
			fixed (VertexPositionColorTexture4* s = &vertexInfo[0])
			{
				for (int i = 0; i < numSprites; i += 1)
				{
					float z = 1f - ((CMCoreZ + i + 1) * CM_Z_STEP);
					s[i].Position0.Z = z;
					s[i].Position1.Z = z;
					s[i].Position2.Z = z;
					s[i].Position3.Z = z;
				}
			}
			fixed (VertexPositionColorTexture4* c = &cmCoreInfo[0])
			{
				for (int i = 0; i < n; i += 1)
				{
					float z = 1f - ((CMCoreZ + cmCoreParent[i] + 1) * CM_Z_STEP);
					c[i].Position0.Z = z;
					c[i].Position1.Z = z;
					c[i].Position2.Z = z;
					c[i].Position3.Z = z;
				}
			}
			CMCoreZ += numSprites;

			int offset;
			SetDataOptions options;
			if ((bufferOffset + n) > MAX_SPRITES || !supportsNoOverwrite)
			{
				offset = 0;
				options = SetDataOptions.Discard;
			}
			else
			{
				offset = bufferOffset;
				options = SetDataOptions.NoOverwrite;
			}
			fixed (VertexPositionColorTexture4* p = &cmCoreInfo[0])
			{
				vertexBuffer.SetDataPointerEXT(
					offset * VertexPositionColorTexture4.RealStride,
					(IntPtr) p,
					n * VertexPositionColorTexture4.RealStride,
					options
				);
			}
			bufferOffset = offset + n;

			GraphicsDevice.BlendState = BlendState.Opaque;
			GraphicsDevice.DepthStencilState = cmDsCore;
			int start = 0;
			for (int i = 1; i <= n; i += 1)
			{
				if (i == n || cmCoreTex[i] != cmCoreTex[start])
				{
					DrawPrimitives(cmCoreTex[start], offset + start, i - start);
					start = i;
				}
			}
			Array.Clear(cmCoreTex, 0, n);
			GraphicsDevice.BlendState = blendState;
			GraphicsDevice.DepthStencilState = cmDsTest;
			CMStatFlushes += 1;
			CMStatSprites += numSprites;
			return true;
		}

		private unsafe int UpdateVertexBuffer(int start, int count)		{
			int offset;
			SetDataOptions options;
			if (	(bufferOffset + count) > MAX_SPRITES ||
				!supportsNoOverwrite	)
			{
				offset = 0;
				options = SetDataOptions.Discard;
			}
			else
			{
				offset = bufferOffset;
				options = SetDataOptions.NoOverwrite;
			}

			fixed (VertexPositionColorTexture4* p = &vertexInfo[start])
			{
				/* We use Discard here because the last batch
				 * may still be executing, and we can't always
				 * trust the driver to use a staging buffer for
				 * buffer uploads that overlap between commands.
				 *
				 * If you aren't using the whole vertex buffer,
				 * that's your own fault. Use the whole buffer!
				 * -flibit
				 */
				vertexBuffer.SetDataPointerEXT(
					offset * VertexPositionColorTexture4.RealStride,
					(IntPtr) p,
					count * VertexPositionColorTexture4.RealStride,
					options
				);
			}
			bufferOffset = offset + count;
			return offset;
		}

		private static unsafe void GenerateVertexInfo(
			VertexPositionColorTexture4* sprite,
			float sourceX,
			float sourceY,
			float sourceW,
			float sourceH,
			float destinationX,
			float destinationY,
			float destinationW,
			float destinationH,
			Color color,
			float originX,
			float originY,
			float rotationSin,
			float rotationCos,
			float depth,
			int effects
		) {
			float cornerX = -originX * destinationW;
			float cornerY = -originY * destinationH;
			sprite->Position0.X = (
				(-rotationSin * cornerY) +
				(rotationCos * cornerX) +
				destinationX
			);
			sprite->Position0.Y = (
				(rotationCos * cornerY) +
				(rotationSin * cornerX) +
				destinationY
			);
			cornerX = (1.0f - originX) * destinationW;
			cornerY = -originY * destinationH;
			sprite->Position1.X = (
				(-rotationSin * cornerY) +
				(rotationCos * cornerX) +
				destinationX
			);
			sprite->Position1.Y = (
				(rotationCos * cornerY) +
				(rotationSin * cornerX) +
				destinationY
			);
			cornerX = -originX * destinationW;
			cornerY = (1.0f - originY) * destinationH;
			sprite->Position2.X = (
				(-rotationSin * cornerY) +
				(rotationCos * cornerX) +
				destinationX
			);
			sprite->Position2.Y = (
				(rotationCos * cornerY) +
				(rotationSin * cornerX) +
				destinationY
			);
			cornerX = (1.0f - originX) * destinationW;
			cornerY = (1.0f - originY) * destinationH;
			sprite->Position3.X = (
				(-rotationSin * cornerY) +
				(rotationCos * cornerX) +
				destinationX
			);
			sprite->Position3.Y = (
				(rotationCos * cornerY) +
				(rotationSin * cornerX) +
				destinationY
			);
			fixed (float* flipX = &CornerOffsetX[0]) {
			fixed (float* flipY = &CornerOffsetY[0])
			{
				sprite->TextureCoordinate0.X = (flipX[0 ^ effects] * sourceW) + sourceX;
				sprite->TextureCoordinate0.Y = (flipY[0 ^ effects] * sourceH) + sourceY;
				sprite->TextureCoordinate1.X = (flipX[1 ^ effects] * sourceW) + sourceX;
				sprite->TextureCoordinate1.Y = (flipY[1 ^ effects] * sourceH) + sourceY;
				sprite->TextureCoordinate2.X = (flipX[2 ^ effects] * sourceW) + sourceX;
				sprite->TextureCoordinate2.Y = (flipY[2 ^ effects] * sourceH) + sourceY;
				sprite->TextureCoordinate3.X = (flipX[3 ^ effects] * sourceW) + sourceX;
				sprite->TextureCoordinate3.Y = (flipY[3 ^ effects] * sourceH) + sourceY;
			}}
			sprite->Position0.Z = depth;
			sprite->Position1.Z = depth;
			sprite->Position2.Z = depth;
			sprite->Position3.Z = depth;
			sprite->Color0 = color;
			sprite->Color1 = color;
			sprite->Color2 = color;
			sprite->Color3 = color;
		}

		private void PrepRenderState()
		{
			GraphicsDevice.BlendState = blendState;
			GraphicsDevice.SamplerStates[0] = samplerState;
			GraphicsDevice.DepthStencilState = depthStencilState;
			GraphicsDevice.RasterizerState = rasterizerState;

			GraphicsDevice.SetVertexBuffer(vertexBuffer);
			GraphicsDevice.Indices = indexBuffer;

			Viewport viewport = GraphicsDevice.Viewport;

			// Inlined CreateOrthographicOffCenter * transformMatrix
			float tfWidth = (float) (2.0 / (double) viewport.Width);
			float tfHeight = (float) (-2.0 / (double) viewport.Height);
			unsafe
			{
				float* dstPtr = (float*) spriteMatrixTransform;
				dstPtr[0] = (tfWidth * transformMatrix.M11) - transformMatrix.M14;
				dstPtr[1] = (tfWidth * transformMatrix.M21) - transformMatrix.M24;
				dstPtr[2] = (tfWidth * transformMatrix.M31) - transformMatrix.M34;
				dstPtr[3] = (tfWidth * transformMatrix.M41) - transformMatrix.M44;
				dstPtr[4] = (tfHeight * transformMatrix.M12) + transformMatrix.M14;
				dstPtr[5] = (tfHeight * transformMatrix.M22) + transformMatrix.M24;
				dstPtr[6] = (tfHeight * transformMatrix.M32) + transformMatrix.M34;
				dstPtr[7] = (tfHeight * transformMatrix.M42) + transformMatrix.M44;
				dstPtr[8] = transformMatrix.M13;
				dstPtr[9] = transformMatrix.M23;
				dstPtr[10] = transformMatrix.M33;
				dstPtr[11] = transformMatrix.M43;
				dstPtr[12] = transformMatrix.M14;
				dstPtr[13] = transformMatrix.M24;
				dstPtr[14] = transformMatrix.M34;
				dstPtr[15] = transformMatrix.M44;
			}

			// FIXME: When is this actually applied? -flibit
			spriteEffectPass.Apply();
		}

		private void DrawPrimitives(Texture texture, int baseSprite, int batchSize)
		{
			if (customEffect != null)
			{
				foreach (EffectPass pass in customEffect.CurrentTechnique.Passes)
				{
					pass.Apply();
					// Set this _after_ Apply, otherwise EffectParameters override it!
					GraphicsDevice.Textures[0] = texture;
					GraphicsDevice.DrawIndexedPrimitives(
						PrimitiveType.TriangleList,
						baseSprite * 4,
						0,
						batchSize * 4,
						0,
						batchSize * 2
					);
				}
			}
			else
			{
				GraphicsDevice.Textures[0] = texture;
				GraphicsDevice.DrawIndexedPrimitives(
					PrimitiveType.TriangleList,
					baseSprite * 4,
					0,
					batchSize * 4,
					0,
					batchSize * 2
				);
			}
		}

		private void CheckBegin()
		{
			if (!beginCalled)
			{
				throw new InvalidOperationException("Begin must be called successfully before a Draw can be called.");
			}
		}

		#endregion

		#region Private Static Methods

		private static short[] GenerateIndexArray()
		{
			short[] result = new short[MAX_INDICES];
			for (int i = 0, j = 0; i < MAX_INDICES; i += 6, j += 4)
			{
				result[i] = (short) (j);
				result[i + 1] = (short) (j + 1);
				result[i + 2] = (short) (j + 2);
				result[i + 3] = (short) (j + 3);
				result[i + 4] = (short) (j + 2);
				result[i + 5] = (short) (j + 1);
			}
			return result;
		}

		#endregion

		#region Private Sprite Data Container Class

		[StructLayout(LayoutKind.Sequential, Pack = 1)]
		private struct VertexPositionColorTexture4 : IVertexType
		{
			public const int RealStride = 96;

			VertexDeclaration IVertexType.VertexDeclaration
			{
				get
				{
					throw new NotImplementedException();
				}
			}

			public Vector3 Position0;
			public Color Color0;
			public Vector2 TextureCoordinate0;
			public Vector3 Position1;
			public Color Color1;
			public Vector2 TextureCoordinate1;
			public Vector3 Position2;
			public Color Color2;
			public Vector2 TextureCoordinate2;
			public Vector3 Position3;
			public Color Color3;
			public Vector2 TextureCoordinate3;
		}

		#endregion

		#region Private SpriteInfo Container Type

		[StructLayout(LayoutKind.Sequential, Pack = 1)]
		private struct SpriteInfo
		{
			/* We store the hash instead of the Texture2D because
			 * it allows this to stay an unmanaged type and prevents
			 * us from constantly calling GetHashCode during sorts.
			 */
			public int textureHash;
			public float sourceX;
			public float sourceY;
			public float sourceW;
			public float sourceH;
			public float destinationX;
			public float destinationY;
			public float destinationW;
			public float destinationH;
			public Color color;
			public float originX;
			public float originY;
			public float rotationSin;
			public float rotationCos;
			public float depth;
			public int effects; // actually 4 bits, but we're using int for alignment (fixes vfp inst SIGBUS on armhf)
		}

		#endregion

		#region Private Sprite Comparison Classes

		private class TextureComparer : IComparer<IntPtr>
		{
			public unsafe int Compare(IntPtr i1, IntPtr i2)
			{
				SpriteInfo* p1 = (SpriteInfo*) i1;
				SpriteInfo* p2 = (SpriteInfo*) i2;
				return p1->textureHash.CompareTo(p2->textureHash);
			}
		}

		private class BackToFrontComparer : IComparer<IntPtr>
		{
			public unsafe int Compare(IntPtr i1, IntPtr i2)
			{
				SpriteInfo* p1 = (SpriteInfo*) i1;
				SpriteInfo* p2 = (SpriteInfo*) i2;
				return p2->depth.CompareTo(p1->depth);
			}
		}

		private class FrontToBackComparer : IComparer<IntPtr>
		{
			public unsafe int Compare(IntPtr i1, IntPtr i2)
			{
				SpriteInfo* p1 = (SpriteInfo*) i1;
				SpriteInfo* p2 = (SpriteInfo*) i2;
				return p1->depth.CompareTo(p2->depth);
			}
		}

		#endregion
	}
}

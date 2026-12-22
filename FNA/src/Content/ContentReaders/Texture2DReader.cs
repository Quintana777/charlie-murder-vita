#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */

/* Derived from code by the Mono.Xna Team (Copyright 2006).
 * Released under the MIT License. See monoxna.LICENSE for details.
 */
#endregion

#region Using Statements
using System;
using System.IO;

using Microsoft.Xna.Framework.Graphics;
#endregion

namespace Microsoft.Xna.Framework.Content
{
	internal class Texture2DReader : ContentTypeReader<Texture2D>
	{
		private static bool VitaSkipMips
		{
			get
			{
				return	SDL3_FNAPlatform.IsVita &&
					System.Environment.GetEnvironmentVariable("CM_TEX_MIPS") != "1";
			}
		}

		#region Internal Constructor

		internal Texture2DReader()
		{
		}

		#endregion

		#region Protected Read Method

		protected internal override Texture2D Read(
			ContentReader reader,
			Texture2D existingInstance
		) {
			Texture2D texture = null;

			SurfaceFormat surfaceFormat;
			bool cmHalf = false;
			int cmLog2W = 0, cmLog2H = 0;
			if (reader.version < 5)
			{
				/* These integer values are based on the enum values
				 * from previous XNA versions.
				 * -flibit
				 */
				int legacyFormat = reader.ReadInt32();
				if (legacyFormat == 1)
				{
					surfaceFormat = SurfaceFormat.ColorBgraEXT;
				}
				else if (legacyFormat == 28)
				{
					surfaceFormat = SurfaceFormat.Dxt1;
				}
				else if (legacyFormat == 30)
				{
					surfaceFormat = SurfaceFormat.Dxt3;
				}
				else if (legacyFormat == 32)
				{
					surfaceFormat = SurfaceFormat.Dxt5;
				}
				else
				{
					throw new NotSupportedException(
						"Unsupported legacy surface format."
					);
				}
			}
			else
			{
				/* Vita rebuild: bit 30 marks a DXT texture whose level 0 is stored at half size (xnbtex --half, the content
				 * pack built on the PC; the original port also kept large textures at half size on the Vita). The texture
				 * keeps its logical size, so the game's source rectangles and texture coordinates are unchanged. */
				int rawFormat = reader.ReadInt32();
				cmHalf = (rawFormat & 0x40000000) != 0;
				/* bits 16-19 / 20-23: log2 of the stored width / height, when xnbtex --fit snapped that axis to a power of
				 * two (vitaGL keeps a DXT level in a po2 x po2 buffer: 2026-12-18, 143 MiB of graphics memory for 88 MiB
				 * of texture data). 0 = that axis is at half size (bit 30) or full size. */
				cmLog2W = (rawFormat >> 16) & 15;
				cmLog2H = (rawFormat >> 20) & 15;
				surfaceFormat = (SurfaceFormat) (rawFormat & 0xFFFF);
			}
			int width = reader.ReadInt32();
			int height = reader.ReadInt32();
			int levelCount = reader.ReadInt32();
			int levelCountOutput = levelCount;
			/* Vita rebuild: vitaGL reallocates the whole texture for every mip level uploaded, and the game's one big
			 * mipmapped atlas ("sprites", 2048x1728 DXT5, 12 levels) then fails to fit at load. The game draws its
			 * sprites near 1:1, so level 0 alone keeps the look. CM_TEX_MIPS=1 restores the mip levels. */
			if (levelCount > 1 && VitaSkipMips)
			{
				levelCountOutput = 1;
			}

			GraphicsDevice device = reader.ContentManager.GetGraphicsDevice();

			// Check to see if we need to convert the surface data
			SurfaceFormat convertedFormat = surfaceFormat;
			if (	surfaceFormat == SurfaceFormat.Dxt1 &&
				FNA3D.FNA3D_SupportsDXT1(device.GLDevice) == 0	)
			{
				convertedFormat = SurfaceFormat.Color;
			}
			else if (	(	surfaceFormat == SurfaceFormat.Dxt3 ||
						surfaceFormat == SurfaceFormat.Dxt5	) &&
					FNA3D.FNA3D_SupportsS3TC(device.GLDevice) == 0	)
			{
				convertedFormat = SurfaceFormat.Color;
			}

			// Check for duplicate instances
			if (existingInstance == null)
			{
				texture = new Texture2D(
					device,
					width,
					height,
					levelCountOutput > 1,
					convertedFormat
				);
			}
			else
			{
				texture = existingInstance;
			}

			for (int level = 0; level < levelCount; level += 1)
			{
				int levelDataSizeInBytes = reader.ReadInt32();
				byte[] levelData = null; // Don't assign this quite yet...
				int levelWidth = width >> level;
				int levelHeight = height >> level;
				if (level >= levelCountOutput)
				{
					reader.BaseStream.Seek(levelDataSizeInBytes, System.IO.SeekOrigin.Current);
					continue;
				}

				// Swap the image data if required.
				if (reader.platform == 'x')
				{
					if (	surfaceFormat == SurfaceFormat.Color ||
						surfaceFormat == SurfaceFormat.ColorBgraEXT	)
					{
						levelData = X360TexUtil.SwapColor(
							reader.ReadBytes(levelDataSizeInBytes)
						);
						levelDataSizeInBytes = levelData.Length;
					}
					else if (surfaceFormat == SurfaceFormat.Dxt1)
					{
						levelData = X360TexUtil.SwapDxt1(
							reader.ReadBytes(levelDataSizeInBytes),
							levelWidth,
							levelHeight
						);
						levelDataSizeInBytes = levelData.Length;
					}
					else if (surfaceFormat == SurfaceFormat.Dxt3)
					{
						levelData = X360TexUtil.SwapDxt3(
							reader.ReadBytes(levelDataSizeInBytes),
							levelWidth,
							levelHeight
						);
						levelDataSizeInBytes = levelData.Length;
					}
					else if (surfaceFormat == SurfaceFormat.Dxt5)
					{
						levelData = X360TexUtil.SwapDxt5(
							reader.ReadBytes(levelDataSizeInBytes),
							levelWidth,
							levelHeight
						);
						levelDataSizeInBytes = levelData.Length;
					}
				}

				// Convert the image data if required
				if (convertedFormat != surfaceFormat)
				{
					// May already be read in by 'x' conversion
					if (levelData == null)
					{
						levelData = reader.ReadBytes(levelDataSizeInBytes);
					}
					if (surfaceFormat == SurfaceFormat.Dxt1)
					{
						levelData = DxtUtil.DecompressDxt1(
							levelData,
							levelWidth,
							levelHeight
						);
					}
					else if (surfaceFormat == SurfaceFormat.Dxt3)
					{
						levelData = DxtUtil.DecompressDxt3(
							levelData,
							levelWidth,
							levelHeight
						);
					}
					else if (surfaceFormat == SurfaceFormat.Dxt5)
					{
						levelData = DxtUtil.DecompressDxt5(
							levelData,
							levelWidth,
							levelHeight
						);
					}
					levelDataSizeInBytes = levelData.Length;
				}

				int levelDataByteOffset = 0;
				if (levelData == null)
				{
					if (	reader.BaseStream is MemoryStream &&
						((MemoryStream) reader.BaseStream).TryGetBuffer(out levelData)	)
					{
						/* Ideally, we didn't have to perform any conversion or
						 * unnecessary reading. Just throw the buffer directly
						 * into SetData, skipping a redundant byte[] copy.
						 */
						levelDataByteOffset = (int) reader.BaseStream.Seek(0, SeekOrigin.Current);
						reader.BaseStream.Seek(
							levelDataSizeInBytes,
							SeekOrigin.Current
						);
					}
					else
					{
						/* If we don't have to perform any conversion and
						 * the ContentReader is not backed by a MemoryStream
						 * with a public buffer, we have to read the data in.
						 */
						levelData = reader.ReadBytes(levelDataSizeInBytes);
					}
				}
				/* half-size level 0 (cmHalf): same rounding as xnbtex HalfDim; the Vita's glCompressedTexSubImage2D
				 * substitute defines the level with this size */
				Rectangle? cmRect = null;
				if ((cmHalf || cmLog2W != 0 || cmLog2H != 0) && level == 0 && convertedFormat == surfaceFormat)
				{
					int bw = cmHalf ? Math.Max(4, ((width / 2) + 3) & ~3) : width;
					int bh = cmHalf ? Math.Max(4, ((height / 2) + 3) & ~3) : height;
					cmRect = new Rectangle(0, 0, cmLog2W != 0 ? 1 << cmLog2W : bw, cmLog2H != 0 ? 1 << cmLog2H : bh);
				}
				if (level == 0 && CMOpaqueMap.Enabled && convertedFormat == surfaceFormat)
				{
					texture.CMOpaque = CMOpaqueMap.Build(
						levelData,
						levelDataByteOffset,
						levelDataSizeInBytes,
						cmRect.HasValue ? cmRect.Value.Width : levelWidth,
						cmRect.HasValue ? cmRect.Value.Height : levelHeight,
						surfaceFormat
					);
				}
				bool cmRam = level == 0 && CMPreferRam(reader.AssetName);
				if (cmRam)
				{
					cm_tex_prefer_ram(1);
				}
				try
				{
					texture.SetData(
						level,
						cmRect,
						levelData,
						levelDataByteOffset,
						levelDataSizeInBytes
					);
				}
				finally
				{
					if (cmRam)
					{
						cm_tex_prefer_ram(0);
					}
				}

			}

			CMLogTexture(reader.AssetName, surfaceFormat, convertedFormat, width, height, cmHalf, cmLog2W, cmLog2H);
			return texture;
		}

		/* Charlie Murder Vita: CM_TEX_RAM is a comma list of asset name parts (default "clothes_,gloves_,hat_,scenes/");
		 * a texture whose name holds one goes to RAM first (vitaGL patch 11). s26 (2026-12-18): the outfits (about
		 * 26 MB, loaded at boot, a few small pieces on screen) filled the video memory (CDRAM), so every background
		 * and enemy of the areas, loaded later and drawn every frame, went to the slower RAM. CM_TEX_RAM=0: off. */
		[System.Runtime.InteropServices.DllImport("cmhost", EntryPoint = "cm_tex_prefer_ram", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
		private static extern void cm_tex_prefer_ram(int on);

		private static string[] cmRamParts;
		private static bool CMPreferRam(string name)
		{
			if (!SDL3_FNAPlatform.IsVita || name == null)
			{
				return false;
			}
			if (cmRamParts == null)
			{
				string e = System.Environment.GetEnvironmentVariable("CM_TEX_RAM");
				if (e == null)
				{
					e = "clothes_,gloves_,hat_,scenes/";
				}
				cmRamParts = (e == "0" || e.Length == 0) ? new string[0] : e.Split(',');
			}
			string n = name.Replace('\\', '/');
			foreach (string p in cmRamParts)
			{
				if (p.Length > 0 && n.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return true;
				}
			}
			return false;
		}

		/* Charlie Murder Vita: which textures fill the video memory (s25, 2026-12-18: vitaGL CDRAM full at 98 MB, textures
		 * spilling into slower RAM [VMEM-bound]). Each texture of 256 KiB or more is logged with its size in video memory
		 * (level 0 as uploaded) and the running total of all textures loaded, at most 400 lines. Only with CM_MEASURE=1; CM_TEX_LOG=0: off. */
		private static int cmTexLogged;
		private static long cmTexTotal, cmTexCount;
		private static int cmTexLogOn = -1;
		private static void CMLogTexture(string name, SurfaceFormat from, SurfaceFormat fmt, int w, int h, bool half, int l2w, int l2h)
		{
			if (cmTexLogOn < 0)
			{
				cmTexLogOn = (SDL3_FNAPlatform.IsVita && System.Environment.GetEnvironmentVariable("CM_MEASURE") == "1" && System.Environment.GetEnvironmentVariable("CM_TEX_LOG") != "0") ? 1 : 0;
			}
			if (cmTexLogOn == 0)
			{
				return;
			}
			int sw = fmt != from ? w : l2w != 0 ? 1 << l2w : half ? Math.Max(4, ((w / 2) + 3) & ~3) : w;
			int sh = fmt != from ? h : l2h != 0 ? 1 << l2h : half ? Math.Max(4, ((h / 2) + 3) & ~3) : h;
			long bytes;
			if (fmt == SurfaceFormat.Dxt1)
			{
				bytes = (long) ((sw + 3) / 4) * ((sh + 3) / 4) * 8;
			}
			else if (fmt == SurfaceFormat.Dxt3 || fmt == SurfaceFormat.Dxt5)
			{
				bytes = (long) ((sw + 3) / 4) * ((sh + 3) / 4) * 16;
			}
			else
			{
				bytes = (long) sw * sh * 4;
			}
			cmTexTotal += bytes;
			cmTexCount += 1;
			if (bytes >= 256 * 1024 && cmTexLogged < 400)
			{
				cmTexLogged += 1;
				FNALoggerEXT.LogInfo(string.Format(
					"CM texture {0}: {1}x{2} {3}{4}, {5} KiB | all textures loaded so far: {6}, {7} KiB",
					name, w, h, fmt, half ? " (stored at half size)" : "", bytes / 1024, cmTexCount, cmTexTotal / 1024
				));
			}
		}

		#endregion
	}
}

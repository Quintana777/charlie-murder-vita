#region License
/* Charlie Murder Vita rebuild: opaque-block map of a texture, for the opaque cores of SpriteBatch (CM_OPAQUE_CORES).
 * Released under the Microsoft Public License, as FNA.
 */
#endregion

using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Graphics
{
	/* One bit per 4x4 block of level 0: set when every texel of the block has alpha 255. Rows and columns are both
	 * kept as bit sets, so "is this rectangle of blocks fully opaque" grows one side at a time in O(side / 64).
	 * Core() finds a large fully opaque rectangle inside a sprite's source rectangle; results are cached per source
	 * rectangle, because a sprite draws the same source rectangle every frame. */
	internal sealed class CMOpaqueMap
	{
		internal static readonly bool Enabled = Environment.GetEnvironmentVariable("CM_OPAQUE_CORES") == "1";
		internal static int Built, BytesUsed;

		private readonly int tw, th, bw, bh, rowWords, colWords;
		private readonly ulong[] rows;   // bh rows of rowWords words
		private readonly ulong[] cols;   // bw columns of colWords words
		private Dictionary<ulong, ulong> cache;

		private CMOpaqueMap(int tw, int th, int bw, int bh)
		{
			this.tw = tw;
			this.th = th;
			this.bw = bw;
			this.bh = bh;
			rowWords = (bw + 63) >> 6;
			colWords = (bh + 63) >> 6;
			rows = new ulong[rowWords * bh];
			cols = new ulong[colWords * bw];
		}

		/* data: level 0 as stored (w x h, after the half-size step), in format fmt */
		internal static CMOpaqueMap Build(byte[] data, int offset, int length, int w, int h, SurfaceFormat fmt)
		{
			if (w < 32 || h < 32)
			{
				return null;
			}
			int bw = (w + 3) >> 2, bh = (h + 3) >> 2;
			int blockBytes = fmt == SurfaceFormat.Dxt1 ? 8 : (fmt == SurfaceFormat.Dxt3 || fmt == SurfaceFormat.Dxt5) ? 16 : 0;
			if (fmt == SurfaceFormat.Color)
			{
				if (length < w * h * 4) return null;
			}
			else if (blockBytes == 0 || length < bw * bh * blockBytes)
			{
				return null;
			}
			CMOpaqueMap m = null;
			int count = 0;
			for (int by = 0; by < bh; by++)
			{
				for (int bx = 0; bx < bw; bx++)
				{
					bool opaque;
					if (fmt == SurfaceFormat.Color)
					{
						opaque = true;
						int y1 = Math.Min(h, by * 4 + 4), x1 = Math.Min(w, bx * 4 + 4);
						for (int y = by * 4; y < y1 && opaque; y++)
						{
							int p = offset + (y * w + bx * 4) * 4 + 3;
							for (int x = bx * 4; x < x1; x++, p += 4)
							{
								if (data[p] != 255) { opaque = false; break; }
							}
						}
					}
					else
					{
						opaque = BlockOpaque(data, offset + (by * bw + bx) * blockBytes, fmt);
					}
					if (opaque)
					{
						if (m == null) m = new CMOpaqueMap(w, h, bw, bh);
						m.rows[by * m.rowWords + (bx >> 6)] |= 1UL << (bx & 63);
						m.cols[bx * m.colWords + (by >> 6)] |= 1UL << (by & 63);
						count++;
					}
				}
			}
			if (m == null || count < 16)
			{
				return null;
			}
			Built++;
			BytesUsed += (m.rows.Length + m.cols.Length) * 8;
			return m;
		}

		private static bool BlockOpaque(byte[] d, int p, SurfaceFormat fmt)
		{
			if (fmt == SurfaceFormat.Dxt1)
			{
				int c0 = d[p] | (d[p + 1] << 8), c1 = d[p + 2] | (d[p + 3] << 8);
				if (c0 > c1) return true;   // four-colour mode: no transparent index
				uint idx = (uint) (d[p + 4] | (d[p + 5] << 8) | (d[p + 6] << 16) | (d[p + 7] << 24));
				for (int i = 0; i < 16; i++, idx >>= 2)
				{
					if ((idx & 3) == 3) return false;
				}
				return true;
			}
			if (fmt == SurfaceFormat.Dxt3)
			{
				for (int i = 0; i < 8; i++)
				{
					if (d[p + i] != 0xFF) return false;
				}
				return true;
			}
			// Dxt5: which of the 8 alpha indices decode to 255
			int a0 = d[p], a1 = d[p + 1];
			int ok;   // bit i set: index i gives 255
			if (a0 > a1)
			{
				ok = (a0 == 255 ? 1 : 0) | (a1 == 255 ? 2 : 0);   // interpolated values are below a0
			}
			else
			{
				ok = (a0 == 255 ? 1 : 0) | (a1 == 255 ? 2 : 0) | 0x80;   // index 7 is 255 in six-value mode
				if (a0 == 255) ok |= 0x3C;   // a0 == a1 == 255: interpolations are 255 too
			}
			if (ok == 0) return false;
			ulong bits = 0;
			for (int i = 0; i < 6; i++)
			{
				bits |= (ulong) d[p + 2 + i] << (8 * i);
			}
			for (int i = 0; i < 16; i++, bits >>= 3)
			{
				if ((ok & (1 << (int) (bits & 7))) == 0) return false;
			}
			return true;
		}

		// all blocks of row y in [x0, x1) opaque
		private bool RowOpaque(int y, int x0, int x1)
		{
			return SpanSet(rows, y * rowWords, x0, x1);
		}

		private bool ColOpaque(int x, int y0, int y1)
		{
			return SpanSet(cols, x * colWords, y0, y1);
		}

		private static bool SpanSet(ulong[] a, int baseWord, int i0, int i1)
		{
			while (i0 < i1)
			{
				int w = i0 >> 6, b = i0 & 63;
				int n = Math.Min(64 - b, i1 - i0);
				ulong mask = (n == 64 ? ulong.MaxValue : ((1UL << n) - 1)) << b;
				if ((a[baseWord + w] & mask) != mask) return false;
				i0 += n;
			}
			return true;
		}

		/* Source rectangle in normalized texture coordinates (u0,v0)-(u1,v1). Returns false, or a fully opaque
		 * rectangle inside it, inset by one texel so bilinear filtering at its edge only reads opaque texels. */
		internal bool Core(float u0, float v0, float u1, float v1, out float cu0, out float cv0, out float cu1, out float cv1)
		{
			cu0 = cv0 = cu1 = cv1 = 0f;
			if (u1 <= u0 || v1 <= v0 || u0 < 0f || v0 < 0f || u1 > 1.0001f || v1 > 1.0001f)
			{
				return false;
			}
			// blocks wholly inside the source rectangle
			int bx0 = (int) Math.Ceiling(u0 * tw / 4f - 0.001f), by0 = (int) Math.Ceiling(v0 * th / 4f - 0.001f);
			int bx1 = Math.Min(bw, (int) Math.Floor(u1 * tw / 4f + 0.001f)), by1 = Math.Min(bh, (int) Math.Floor(v1 * th / 4f + 0.001f));
			if (bx1 - bx0 < 2 || by1 - by0 < 2)
			{
				return false;
			}
			ulong key = (ulong) bx0 | ((ulong) by0 << 16) | ((ulong) bx1 << 32) | ((ulong) by1 << 48);
			if (cache == null) cache = new Dictionary<ulong, ulong>();
			ulong r;
			if (!cache.TryGetValue(key, out r))
			{
				r = Grow(bx0, by0, bx1, by1);
				if (cache.Count < 4096) cache[key] = r;
			}
			if (r == 0)
			{
				return false;
			}
			int x0 = (int) (r & 0xFFFF), y0 = (int) ((r >> 16) & 0xFFFF), x1 = (int) ((r >> 32) & 0xFFFF), y1 = (int) (r >> 48);
			// one texel inset (blocks are 4 texels)
			cu0 = (x0 * 4 + 1) / (float) tw;
			cv0 = (y0 * 4 + 1) / (float) th;
			cu1 = (Math.Min(x1 * 4, tw) - 1) / (float) tw;
			cv1 = (Math.Min(y1 * 4, th) - 1) / (float) th;
			return cu1 > cu0 && cv1 > cv0;
		}

		/* largest-ish opaque rectangle inside [bx0,bx1)x[by0,by1): the whole of it if opaque, else grown from the
		 * centre block one side at a time. 0 = none worth drawing. */
		private ulong Grow(int bx0, int by0, int bx1, int by1)
		{
			int x0, y0, x1, y1;
			bool all = true;
			for (int y = by0; y < by1 && all; y++)
			{
				all = RowOpaque(y, bx0, bx1);
			}
			if (all)
			{
				x0 = bx0; y0 = by0; x1 = bx1; y1 = by1;
			}
			else
			{
				int cx = (bx0 + bx1) >> 1, cy = (by0 + by1) >> 1;
				if (!RowOpaque(cy, cx, cx + 1))
				{
					return 0;
				}
				x0 = cx; x1 = cx + 1; y0 = cy; y1 = cy + 1;
				bool grew = true;
				while (grew)
				{
					grew = false;
					if (x0 > bx0 && ColOpaque(x0 - 1, y0, y1)) { x0--; grew = true; }
					if (x1 < bx1 && ColOpaque(x1, y0, y1)) { x1++; grew = true; }
					if (y0 > by0 && RowOpaque(y0 - 1, x0, x1)) { y0--; grew = true; }
					if (y1 < by1 && RowOpaque(y1, x0, x1)) { y1++; grew = true; }
				}
			}
			// worth it only if it covers a fair part of the sprite
			if ((x1 - x0) < 2 || (y1 - y0) < 2 || (x1 - x0) * (y1 - y0) * 8 < (bx1 - bx0) * (by1 - by0))
			{
				return 0;
			}
			return (ulong) x0 | ((ulong) y0 << 16) | ((ulong) x1 << 32) | ((ulong) y1 << 48);
		}
	}
}

// xnbtex <Content dir> <out.csv> : every Texture2D in the XNBs: format, width, height, mips, bytes as stored by vitaGL
// (DXT stays compressed on the Vita; Color = 4 bytes per pixel). Also notes whether the texture has transparent pixels
// only in mip 0 analysis is skipped: headers only, plus the opaque/alpha check for Color textures.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework.Content;

static class P
{
	static int Read7(BinaryReader r) { int v = 0, s = 0; byte b; do { b = r.ReadByte(); v |= (b & 0x7f) << s; s += 7; } while ((b & 0x80) != 0); return v; }

	static byte[] Decompress(byte[] file)
	{
		var br = new BinaryReader(new MemoryStream(file));
		br.ReadBytes(3); br.ReadByte(); br.ReadByte(); byte flags = br.ReadByte();
		int xnbLength = br.ReadInt32();
		if ((flags & 0x80) == 0) return file.Skip(10).ToArray();
		int compressedSize = xnbLength - 14, decompressedSize = br.ReadInt32();
		var outS = new MemoryStream(new byte[decompressedSize], 0, decompressedSize, true, true);
		var inS = new MemoryStream(file, 14, compressedSize);
		var dec = new LzxDecoder(16);
		long pos = 0;
		while (pos < compressedSize)
		{
			int hi = inS.ReadByte(), lo = inS.ReadByte();
			int block = (hi << 8) | lo, frame = 0x8000;
			if (hi == 0xFF) { hi = lo; lo = (byte) inS.ReadByte(); frame = (hi << 8) | lo; hi = (byte) inS.ReadByte(); lo = (byte) inS.ReadByte(); block = (hi << 8) | lo; pos += 5; }
			else pos += 2;
			if (block == 0 || frame == 0) break;
			dec.Decompress(inS, block, outS, frame);
			pos += block;
			inS.Seek(pos, SeekOrigin.Begin);
		}
		return outS.GetBuffer();
	}

	static readonly string[] Fmt = { "Color", "Bgr565", "Bgra5551", "Bgra4444", "Dxt1", "Dxt3", "Dxt5", "NByte2", "NByte4", "Rgba1010102", "Rg32", "Rgba64", "Alpha8" };

	static long LevelBytes(string f, int w, int h) =>
		f == "Dxt1" ? (long) Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8 :
		f.StartsWith("Dxt") ? (long) Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16 :
		f == "Alpha8" ? (long) w * h : (f == "Bgr565" || f == "Bgra5551" || f == "Bgra4444" || f == "NByte2") ? (long) w * h * 2 : (long) w * h * 4;

	// xnbtex --decompress <Content dir> <out dir>: the same XNBs without LZX (flag 0x80 cleared, same payload), which FNA
	// reads as they are: the Vita then skips the LZX decoding at load. Local copies of the user's own files, never shipped.
	static int DecompressAll(string inDir, string outDir)
	{
		long inBytes = 0, outBytes = 0; int n = 0;
		var sw = System.Diagnostics.Stopwatch.StartNew();
		foreach (var path in Directory.EnumerateFiles(inDir, "*.xnb", SearchOption.AllDirectories))
		{
			var file = File.ReadAllBytes(path);
			var d = Decompress(file);
			var dst = Path.Combine(outDir, Path.GetRelativePath(inDir, path));
			Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
			using (var w = new BinaryWriter(File.Create(dst)))
			{
				w.Write(file, 0, 5);                 // "XNB", platform, version
				w.Write((byte) (file[5] & ~0x80));   // not compressed
				w.Write(10 + d.Length);
				w.Write(d);
			}
			inBytes += file.Length; outBytes += 10 + d.Length; n++;
		}
		Console.WriteLine($"{n} xnb: {inBytes / 1048576.0:F1} MiB compressed -> {outBytes / 1048576.0:F1} MiB plain, {sw.Elapsed.TotalSeconds:F1} s");
		return 0;
	}

	// LZ4 block encoder (public LZ4 block format): greedy, 64 KiB window, 4-byte hash of 2^16 entries. Follows the
	// format's end rules: the last 5 bytes are literals and no match starts in the last 12 bytes.
	static byte[] Lz4Encode(byte[] s)
	{
		var o = new MemoryStream(s.Length / 2 + 16);
		int n = s.Length, anchor = 0, i = 0, mflimit = n - 12, matchEnd = n - 5;
		var table = new int[1 << 16];
		Array.Fill(table, -1);
		static uint H(byte[] b, int p) => (BitConverter.ToUInt32(b, p) * 2654435761u) >> 16;
		void Len(int v) { while (v >= 255) { o.WriteByte(255); v -= 255; } o.WriteByte((byte) v); }
		void Seq(int litStart, int litLen, int off, int mlen)
		{
			int t = (Math.Min(litLen, 15) << 4) | (mlen < 0 ? 0 : Math.Min(mlen - 4, 15));
			o.WriteByte((byte) t);
			if (litLen >= 15) Len(litLen - 15);
			o.Write(s, litStart, litLen);
			if (mlen < 0) return;
			o.WriteByte((byte) off); o.WriteByte((byte) (off >> 8));
			if (mlen - 4 >= 15) Len(mlen - 4 - 15);
		}
		while (i < mflimit)
		{
			uint h = H(s, i);
			int c = table[h];
			table[h] = i;
			if (c >= 0 && i - c <= 65535 && BitConverter.ToUInt32(s, c) == BitConverter.ToUInt32(s, i))
			{
				int len = 4;
				while (i + len < matchEnd && s[c + len] == s[i + len]) len++;
				Seq(anchor, i - anchor, i - c, len);
				i += len; anchor = i;
				if (i - 2 >= 0 && i - 2 < mflimit) table[H(s, i - 2)] = i - 2;
				continue;
			}
			i++;
		}
		Seq(anchor, n - anchor, 0, -1);
		return o.ToArray();
	}

	// reference decoder, to check every file the encoder writes
	static byte[] Lz4Decode(byte[] s, int outLen)
	{
		var d = new byte[outLen]; int ip = 0, op = 0;
		while (ip < s.Length)
		{
			int t = s[ip++], lit = t >> 4;
			if (lit == 15) { int b; do { b = s[ip++]; lit += b; } while (b == 255); }
			Buffer.BlockCopy(s, ip, d, op, lit); ip += lit; op += lit;
			if (ip >= s.Length) break;
			int off = s[ip] | (s[ip + 1] << 8); ip += 2;
			int ml = t & 15;
			if (ml == 15) { int b; do { b = s[ip++]; ml += b; } while (b == 255); }
			ml += 4;
			for (int k = 0; k < ml; k++, op++) d[op] = d[op - off];
		}
		if (op != outLen) throw new Exception("LZ4 round trip size");
		return d;
	}

	// xnbtex --lz4 <Content dir> <out dir>: the same XNBs with LZ4 instead of LZX (flag 0x40, int32 decompressed size,
	// one LZ4 block), checked by decoding each one back. Local copies of the user's own files, never shipped.
	static int Lz4All(string inDir, string outDir)
	{
		long inBytes = 0, outBytes = 0; int n = 0;
		var sw = System.Diagnostics.Stopwatch.StartNew();
		foreach (var path in Directory.EnumerateFiles(inDir, "*.xnb", SearchOption.AllDirectories))
		{
			var file = File.ReadAllBytes(path);
			var d = Decompress(file);
			if ((file[5] & 0x80) == 0) d = file.Skip(10).ToArray();
			int dlen = (file[5] & 0x80) != 0 ? BitConverter.ToInt32(file, 10) : file.Length - 10;
			if (d.Length != dlen) d = d.Take(dlen).ToArray();
			var c = Lz4Encode(d);
			if (!Lz4Decode(c, d.Length).AsSpan().SequenceEqual(d)) throw new Exception("LZ4 round trip failed: " + path);
			var dst = Path.Combine(outDir, Path.GetRelativePath(inDir, path));
			Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
			using (var w = new BinaryWriter(File.Create(dst)))
			{
				w.Write(file, 0, 5);
				w.Write((byte) ((file[5] & ~0x80) | 0x40));
				w.Write(14 + c.Length);
				w.Write(d.Length);
				w.Write(c);
			}
			inBytes += file.Length; outBytes += 14 + c.Length; n++;
		}
		Console.WriteLine($"{n} xnb: {inBytes / 1048576.0:F1} MiB LZX -> {outBytes / 1048576.0:F1} MiB LZ4 (all decoded back and equal), {sw.Elapsed.TotalSeconds:F1} s");
		return 0;
	}

	// xnbtex --pack <dir> <out.pak> [prefix]: (prefix, e.g. "content/", goes before every path) every file of <dir> in one pack, so the Vita gets a single upload and opens one file:
	// "CMPK", int32 count, per entry (int32 name length, UTF-8 relative path with '/', lower case, int64 offset,
	// int32 length), then the files' bytes. Read by FNA's TitleContainer (CMPack).
	static int Pack(string dir, string outPath, string prefix)
	{
		var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToList();
		var names = files.Select(f => System.Text.Encoding.UTF8.GetBytes(prefix + Path.GetRelativePath(dir, f).Replace('\\', '/').ToLowerInvariant())).ToList();
		long header = 8 + names.Sum(n => 4 + n.Length + 8 + 4);
		using var w = new BinaryWriter(File.Create(outPath));
		w.Write(System.Text.Encoding.ASCII.GetBytes("CMPK")); w.Write(files.Count);
		long off = header;
		for (int i = 0; i < files.Count; i++)
		{
			long len = new FileInfo(files[i]).Length;
			w.Write(names[i].Length); w.Write(names[i]); w.Write(off); w.Write((int) len);
			off += len;
		}
		foreach (var f in files) w.Write(File.ReadAllBytes(f));
		Console.WriteLine($"{files.Count} files -> {outPath}, {off / 1048576.0:F1} MiB");
		return 0;
	}

	// ---- half resolution (as the original port did on the Vita: its native side kept large DXT textures at half size) ----
	// DXT5 decode / encode (bounding-box endpoints; alpha in 8-level mode). Only the user's own files, re-encoded locally.
	static void Decode565(int c, out int r, out int g, out int b) { r = (c >> 11) * 255 / 31; g = ((c >> 5) & 63) * 255 / 63; b = (c & 31) * 255 / 31; }
	static void DecodeDxt5(byte[] s, int off, int w, int h, byte[] rgba)
	{
		int bw = (w + 3) / 4, bh = (h + 3) / 4;
		var ca = new int[4, 3]; var al = new int[8];
		for (int by = 0; by < bh; by++)
			for (int bx = 0; bx < bw; bx++)
			{
				int p = off + (by * bw + bx) * 16;
				int a0 = s[p], a1 = s[p + 1];
				al[0] = a0; al[1] = a1;
				if (a0 > a1) for (int i = 1; i < 7; i++) al[i + 1] = ((7 - i) * a0 + i * a1) / 7;
				else { for (int i = 1; i < 5; i++) al[i + 1] = ((5 - i) * a0 + i * a1) / 5; al[6] = 0; al[7] = 255; }
				ulong abits = 0; for (int i = 0; i < 6; i++) abits |= (ulong) s[p + 2 + i] << (8 * i);
				int c0 = s[p + 8] | (s[p + 9] << 8), c1 = s[p + 10] | (s[p + 11] << 8);
				Decode565(c0, out ca[0, 0], out ca[0, 1], out ca[0, 2]); Decode565(c1, out ca[1, 0], out ca[1, 1], out ca[1, 2]);
				for (int k = 0; k < 3; k++) { ca[2, k] = (2 * ca[0, k] + ca[1, k]) / 3; ca[3, k] = (ca[0, k] + 2 * ca[1, k]) / 3; }
				uint cbits = (uint) (s[p + 12] | (s[p + 13] << 8) | (s[p + 14] << 16) | (s[p + 15] << 24));
				for (int i = 0; i < 16; i++)
				{
					int x = bx * 4 + (i & 3), y = by * 4 + (i >> 2);
					if (x >= w || y >= h) continue;
					int q = (y * w + x) * 4, ci = (int) ((cbits >> (2 * i)) & 3);
					rgba[q] = (byte) ca[ci, 0]; rgba[q + 1] = (byte) ca[ci, 1]; rgba[q + 2] = (byte) ca[ci, 2];
					rgba[q + 3] = (byte) al[(int) ((abits >> (3 * i)) & 7)];
				}
			}
	}
	static int To565(int r, int g, int b) => ((r * 31 + 127) / 255 << 11) | ((g * 63 + 127) / 255 << 5) | ((b * 31 + 127) / 255);
	static byte[] EncodeDxt5(byte[] rgba, int w, int h)
	{
		int bw = (w + 3) / 4, bh = (h + 3) / 4;
		var o = new byte[bw * bh * 16];
		var px = new int[16, 4];
		var pal = new int[4, 3]; var al = new int[8];
		for (int by = 0; by < bh; by++)
			for (int bx = 0; bx < bw; bx++)
			{
				int amin = 255, amax = 0; int[] mn = { 255, 255, 255 }, mx = { 0, 0, 0 };
				for (int i = 0; i < 16; i++)
				{
					int x = Math.Min(bx * 4 + (i & 3), w - 1), y = Math.Min(by * 4 + (i >> 2), h - 1), q = (y * w + x) * 4;
					for (int k = 0; k < 4; k++) px[i, k] = rgba[q + k];
					amin = Math.Min(amin, px[i, 3]); amax = Math.Max(amax, px[i, 3]);
					for (int k = 0; k < 3; k++) { mn[k] = Math.Min(mn[k], px[i, k]); mx[k] = Math.Max(mx[k], px[i, k]); }
				}
				// inset the colour box by 1/16 (standard trick: less error than the raw extremes)
				for (int k = 0; k < 3; k++) { int ins = (mx[k] - mn[k]) >> 4; mn[k] = Math.Min(255, mn[k] + ins); mx[k] = Math.Max(0, mx[k] - ins); }
				int p = (by * bw + bx) * 16;
				// alpha: 8-level mode, a0 > a1
				int a0 = amax, a1 = amin;
				ulong abits = 0;
				if (a0 == a1) { if (a0 < 255) a0++; else a1--; }
				al[0] = a0; al[1] = a1; for (int i = 1; i < 7; i++) al[i + 1] = ((7 - i) * a0 + i * a1) / 7;
				for (int i = 0; i < 16; i++)
				{
					int best = 0, bd = int.MaxValue;
					for (int j = 0; j < 8; j++) { int d = Math.Abs(al[j] - px[i, 3]); if (d < bd) { bd = d; best = j; } }
					abits |= (ulong) best << (3 * i);
				}
				o[p] = (byte) a0; o[p + 1] = (byte) a1; for (int i = 0; i < 6; i++) o[p + 2 + i] = (byte) (abits >> (8 * i));
				// colour: 4-colour mode needs c0 > c1
				int c0 = To565(mx[0], mx[1], mx[2]), c1 = To565(mn[0], mn[1], mn[2]);
				uint cbits = 0;
				if (c0 != c1)
				{
					if (c0 < c1) { int tt = c0; c0 = c1; c1 = tt; }
					Decode565(c0, out pal[0, 0], out pal[0, 1], out pal[0, 2]); Decode565(c1, out pal[1, 0], out pal[1, 1], out pal[1, 2]);
					for (int k = 0; k < 3; k++) { pal[2, k] = (2 * pal[0, k] + pal[1, k]) / 3; pal[3, k] = (pal[0, k] + 2 * pal[1, k]) / 3; }
					for (int i = 0; i < 16; i++)
					{
						int best = 0, bd = int.MaxValue;
						for (int j = 0; j < 4; j++)
						{
							int dr = pal[j, 0] - px[i, 0], dg = pal[j, 1] - px[i, 1], db = pal[j, 2] - px[i, 2];
							int d = dr * dr * 3 + dg * dg * 6 + db * db;
							if (d < bd) { bd = d; best = j; }
						}
						cbits |= (uint) best << (2 * i);
					}
				}
				o[p + 8] = (byte) c0; o[p + 9] = (byte) (c0 >> 8); o[p + 10] = (byte) c1; o[p + 11] = (byte) (c1 >> 8);
				o[p + 12] = (byte) cbits; o[p + 13] = (byte) (cbits >> 8); o[p + 14] = (byte) (cbits >> 16); o[p + 15] = (byte) (cbits >> 24);
			}
		return o;
	}
	// Half size, rounded up to the DXT block (4): FNA's Texture2DReader computes the same (Vita, flag 0x40000000).
	internal static int HalfDim(int v) => Math.Max(4, ((v / 2) + 3) & ~3);
	// Resample w x h to hw x hh (box filter over the exact source footprint, premultiplied colour as XNA stores it).
	static byte[] Resample(byte[] src, int w, int h, int hw, int hh)
	{
		var d = new byte[hw * hh * 4];
		double sx = (double) w / hw, sy = (double) h / hh;
		for (int y = 0; y < hh; y++)
		{
			double y0 = y * sy, y1 = y0 + sy;
			for (int x = 0; x < hw; x++)
			{
				double x0 = x * sx, x1 = x0 + sx, acc0 = 0, acc1 = 0, acc2 = 0, acc3 = 0, wt = 0;
				for (int yy = (int) y0; yy < Math.Min(h, (int) Math.Ceiling(y1)); yy++)
				{
					double fy = Math.Min(y1, yy + 1) - Math.Max(y0, yy);
					for (int xx = (int) x0; xx < Math.Min(w, (int) Math.Ceiling(x1)); xx++)
					{
						double f = fy * (Math.Min(x1, xx + 1) - Math.Max(x0, xx));
						int q = (yy * w + xx) * 4;
						acc0 += src[q] * f; acc1 += src[q + 1] * f; acc2 += src[q + 2] * f; acc3 += src[q + 3] * f; wt += f;
					}
				}
				int o = (y * hw + x) * 4;
				d[o] = (byte) Math.Round(acc0 / wt); d[o + 1] = (byte) Math.Round(acc1 / wt); d[o + 2] = (byte) Math.Round(acc2 / wt); d[o + 3] = (byte) Math.Round(acc3 / wt);
			}
		}
		return d;
	}
	static void WritePng(string path, byte[] rgba, int w, int h, int cx, int cy, int cw, int ch)
	{
		cw = Math.Min(cw, w - cx); ch = Math.Min(ch, h - cy);
		var raw = new MemoryStream();
		for (int y = 0; y < ch; y++) { raw.WriteByte(0); raw.Write(rgba, ((cy + y) * w + cx) * 4, cw * 4); }
		var z = new MemoryStream();
		using (var zs = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.Fastest, true)) raw.WriteTo(zs);
		using var f = new BinaryWriter(File.Create(path));
		f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
		void Chunk(string type, byte[] data)
		{
			var tb = System.Text.Encoding.ASCII.GetBytes(type);
			f.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(data.Length)));
			f.Write(tb); f.Write(data);
			uint crc = 0xffffffff;
			foreach (var b in tb.Concat(data)) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xEDB88320u & (uint) -(int) (crc & 1)); }
			f.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(~crc));
		}
		var ihdr = new byte[13];
		System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, cw); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), ch);
		ihdr[8] = 8; ihdr[9] = 6;
		Chunk("IHDR", ihdr); Chunk("IDAT", z.ToArray()); Chunk("IEND", Array.Empty<byte>());
	}

	// xnbtex --half <plain XNB dir> <out dir> <min level-0 KiB> [preview dir]: every DXT5 Texture2D whose level 0 takes at
	// least that much is stored at half size (level 0 only, format int | 0x40000000; the XNB keeps the logical size). Other
	// files are copied. Input: the --decompress output (plain XNBs).
	static int HalfAll(string inDir, string outDir, int minKiB, string? preview)
	{
		long before = 0, after = 0; int n = 0, halved = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
		foreach (var path in Directory.EnumerateFiles(inDir, "*", SearchOption.AllDirectories))
		{
			var dst = Path.Combine(outDir, Path.GetRelativePath(inDir, path));
			Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
			var file = File.ReadAllBytes(path);
			n++;
			if (!path.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase) || (file[5] & 0xC0) != 0) { File.WriteAllBytes(dst, file); continue; }
			var r = new BinaryReader(new MemoryStream(file, 10, file.Length - 10));
			int cnt = Read7(r); var readers = new List<string>();
			for (int i = 0; i < cnt; i++) { readers.Add(r.ReadString()); r.ReadInt32(); }
			Read7(r); int t = Read7(r);
			long fmtPos = 10 + r.BaseStream.Position;
			if (t == 0 || !readers[t - 1].Contains("Texture2DReader")) { File.WriteAllBytes(dst, file); continue; }
			int fmt = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(), mips = r.ReadInt32();
			int len0 = r.ReadInt32();
			if (fmt != 6 || len0 < minKiB * 1024 || (w & 3) != 0 || (h & 3) != 0) { File.WriteAllBytes(dst, file); continue; }
			long dataPos = 10 + r.BaseStream.Position;
			long levelsEnd = dataPos + len0;
			for (int m = 1; m < mips; m++) { int l = BitConverter.ToInt32(file, (int) levelsEnd); levelsEnd += 4 + l; }
			var rgba = new byte[w * h * 4];
			DecodeDxt5(file, (int) dataPos, w, h, rgba);
			int hw = HalfDim(w), hh = HalfDim(h);
			var small = Resample(rgba, w, h, hw, hh);
			var enc = EncodeDxt5(small, hw, hh);
			if (preview != null && halved < 6)
			{
				Directory.CreateDirectory(preview);
				string nm = Path.GetFileNameWithoutExtension(path);
				var back = new byte[hw * hh * 4]; DecodeDxt5(enc, 0, hw, hh, back);
				WritePng(Path.Combine(preview, nm + "_full.png"), rgba, w, h, w / 4, h / 4, 512, 512);
				WritePng(Path.Combine(preview, nm + "_half.png"), back, hw, hh, hw / 4, hh / 4, 256, 256);
			}
			using (var o = new BinaryWriter(File.Create(dst)))
			{
				o.Write(file, 0, (int) fmtPos);
				o.Write(fmt | 0x40000000); o.Write(w); o.Write(h); o.Write(1);
				o.Write(enc.Length); o.Write(enc);
				o.Write(file, (int) levelsEnd, file.Length - (int) levelsEnd);
				o.Flush();
				long total = o.BaseStream.Length;
				o.Seek(6, SeekOrigin.Begin); o.Write((int) total);
			}
			before += levelsEnd - dataPos + 4; after += enc.Length + 4; halved++;
		}
		Console.WriteLine($"{n} files, {halved} DXT5 textures halved: {before / 1048576.0:F1} -> {after / 1048576.0:F1} MiB of texture data, {sw.Elapsed.TotalSeconds:F1} s");
		return 0;
	}

	// xnbtex --fit <plain XNB dir (after --half)> <out dir> <limit, e.g. 1.25> [preview dir]: vitaGL keeps a DXT texture in
	// a buffer of po2(w) x po2(h) (swizzled), so a 1224x1280 level takes 2048x2048: s26 (2026-12-18) the big textures
	// loaded took 142.5 MiB of graphics memory for 87.8 MiB of data. Each axis of a DXT5 texture's stored size that is at
	// most <limit> times the power of two below it is resampled down to that power of two (the texture keeps its logical
	// size: the game's coordinates are unchanged, the image is just stored smaller). Format int: bits 16-19 / 20-23 =
	// log2 of the stored width / height when snapped (0 = unchanged: half size if bit 30, else full), as FNA's
	// Texture2DReader reads it.
	static int Log2(int v) { int l = 0; while ((1 << (l + 1)) <= v) l++; return l; }
	static int FitAll(string inDir, string outDir, double limit, string? preview)
	{
		long before = 0, after = 0, allocBefore = 0, allocAfter = 0; int n = 0, fitted = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
		static long Alloc(int w, int h) { int pw = 1, ph = 1; while (pw < w) pw *= 2; while (ph < h) ph *= 2; return (long) (pw / 4) * (ph / 4) * 16; }
		foreach (var path in Directory.EnumerateFiles(inDir, "*", SearchOption.AllDirectories))
		{
			var dst = Path.Combine(outDir, Path.GetRelativePath(inDir, path));
			Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
			var file = File.ReadAllBytes(path);
			n++;
			if (!path.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase) || (file[5] & 0xC0) != 0) { File.WriteAllBytes(dst, file); continue; }
			var r = new BinaryReader(new MemoryStream(file, 10, file.Length - 10));
			int cnt = Read7(r); var readers = new List<string>();
			for (int i = 0; i < cnt; i++) { readers.Add(r.ReadString()); r.ReadInt32(); }
			Read7(r); int t = Read7(r);
			long fmtPos = 10 + r.BaseStream.Position;
			if (t == 0 || !readers[t - 1].Contains("Texture2DReader")) { File.WriteAllBytes(dst, file); continue; }
			int raw = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(), mips = r.ReadInt32();
			int len0 = r.ReadInt32();
			bool half = (raw & 0x40000000) != 0; int fmt = raw & 0xFFFF;
			int bw = half ? HalfDim(w) : w, bh = half ? HalfDim(h) : h;
			if (fmt != 6 || (raw & 0x0FFF0000) != 0 || (bw & 3) != 0 || (bh & 3) != 0 || len0 != (bw / 4) * (bh / 4) * 16) { File.WriteAllBytes(dst, file); continue; }
			int pw = 1 << Log2(bw), ph = 1 << Log2(bh);
			int nw = (bw != pw && bw <= limit * pw && pw >= 4) ? pw : bw;
			int nh = (bh != ph && bh <= limit * ph && ph >= 4) ? ph : bh;
			if ((nw == bw && nh == bh) || Alloc(nw, nh) >= Alloc(bw, bh)) { File.WriteAllBytes(dst, file); continue; }
			long dataPos = 10 + r.BaseStream.Position;
			long levelsEnd = dataPos + len0;
			for (int m = 1; m < mips; m++) { int l = BitConverter.ToInt32(file, (int) levelsEnd); levelsEnd += 4 + l; }
			var rgba = new byte[bw * bh * 4];
			DecodeDxt5(file, (int) dataPos, bw, bh, rgba);
			var small = Resample(rgba, bw, bh, nw, nh);
			var enc = EncodeDxt5(small, nw, nh);
			if (preview != null && fitted < 6)
			{
				Directory.CreateDirectory(preview);
				string nm = Path.GetFileNameWithoutExtension(path);
				var back = new byte[nw * nh * 4]; DecodeDxt5(enc, 0, nw, nh, back);
				WritePng(Path.Combine(preview, nm + "_before.png"), rgba, bw, bh, bw / 4, bh / 4, 256, 256);
				WritePng(Path.Combine(preview, nm + "_fit.png"), back, nw, nh, nw / 4, nh / 4, 256 * nw / bw, 256 * nh / bh);
			}
			int newRaw = raw | (nw != bw ? Log2(nw) << 16 : 0) | (nh != bh ? Log2(nh) << 20 : 0);
			using (var o = new BinaryWriter(File.Create(dst)))
			{
				o.Write(file, 0, (int) fmtPos);
				o.Write(newRaw); o.Write(w); o.Write(h); o.Write(1);
				o.Write(enc.Length); o.Write(enc);
				o.Write(file, (int) levelsEnd, file.Length - (int) levelsEnd);
				o.Flush();
				long total = o.BaseStream.Length;
				o.Seek(6, SeekOrigin.Begin); o.Write((int) total);
			}
			before += len0; after += enc.Length; allocBefore += Alloc(bw, bh); allocAfter += Alloc(nw, nh); fitted++;
		}
		Console.WriteLine($"{n} files, {fitted} DXT5 textures fitted to powers of two: data {before / 1048576.0:F1} -> {after / 1048576.0:F1} MiB, " +
			$"graphics memory {allocBefore / 1048576.0:F1} -> {allocAfter / 1048576.0:F1} MiB, {sw.Elapsed.TotalSeconds:F1} s");
		return 0;
	}

	/* --opaque <plain dir>: checks FNA's CMOpaqueMap (CM_OPAQUE_CORES) on the real textures: how many get a map, its
	 * memory, how much of each whole texture and of a grid of sub-rectangles gets a core, and that every texel
	 * inside a core really has alpha 255 (DXT5, decoded here independently). */
	static int OpaqueCheck(string inDir)
	{
		int n = 0, maps = 0, bad = 0, checks = 0; long tex = 0; double coreFrac = 0; int cores = 0;
		foreach (var path in Directory.EnumerateFiles(inDir, "*.xnb", SearchOption.AllDirectories))
		{
			var file = File.ReadAllBytes(path);
			if ((file[5] & 0xC0) != 0) continue;
			var r = new BinaryReader(new MemoryStream(file, 10, file.Length - 10));
			int cnt = Read7(r); var readers = new List<string>();
			for (int i = 0; i < cnt; i++) { readers.Add(r.ReadString()); r.ReadInt32(); }
			Read7(r); int t = Read7(r);
			if (t == 0 || !readers[t - 1].Contains("Texture2DReader")) continue;
			int fmt = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(), mips = r.ReadInt32();
			int len0 = r.ReadInt32();
			bool half = (fmt & 0x40000000) != 0; int lw = (fmt >> 16) & 15, lh = (fmt >> 20) & 15; fmt &= 0xFFFF;
			w = lw != 0 ? 1 << lw : half ? HalfDim(w) : w; h = lh != 0 ? 1 << lh : half ? HalfDim(h) : h;
			int dataPos = 10 + (int) r.BaseStream.Position;
			n++; tex++;
			var map = Microsoft.Xna.Framework.Graphics.CMOpaqueMap.Build(file, dataPos, len0, w, h, (Microsoft.Xna.Framework.Graphics.SurfaceFormat) fmt);
			if (map == null) continue;
			maps++;
			byte[] rgba = null;
			if (fmt == 6 && (w & 3) == 0 && (h & 3) == 0) { rgba = new byte[w * h * 4]; DecodeDxt5(file, dataPos, w, h, rgba); }
			for (int g = 1; g <= 4; g *= 2)
				for (int gy = 0; gy < g; gy++)
					for (int gx = 0; gx < g; gx++)
					{
						float u0 = gx / (float) g, v0 = gy / (float) g, u1 = (gx + 1) / (float) g, v1 = (gy + 1) / (float) g;
						if (!map.Core(u0, v0, u1, v1, out float cu0, out float cv0, out float cu1, out float cv1)) continue;
						cores++; coreFrac += (cu1 - cu0) * (cv1 - cv0) / ((u1 - u0) * (v1 - v0));
						if (cu0 < u0 || cv0 < v0 || cu1 > u1 || cv1 > v1) bad++;
						if (rgba == null) continue;
						// every texel the bilinear filter can read inside the core: texel centres within [cu0, cu1] plus one neighbour
						int x0 = (int) Math.Floor(cu0 * w - 0.5f), x1 = (int) Math.Ceiling(cu1 * w + 0.5f);
						int y0 = (int) Math.Floor(cv0 * h - 0.5f), y1 = (int) Math.Ceiling(cv1 * h + 0.5f);
						checks++;
						for (int y = Math.Max(0, y0); y < Math.Min(h, y1); y++)
							for (int x = Math.Max(0, x0); x < Math.Min(w, x1); x++)
								if (rgba[(y * w + x) * 4 + 3] != 255) { bad++; y = h; break; }
					}
		}
		Console.WriteLine($"{n} textures, {maps} with an opaque map ({Microsoft.Xna.Framework.Graphics.CMOpaqueMap.BytesUsed / 1024} KiB); {cores} cores over the test grid, mean {100 * coreFrac / Math.Max(1, cores):F0}% of their rectangle; {checks} checked texel by texel, {bad} wrong");
		return bad == 0 ? 0 : 1;
	}

	static int Main(string[] a)
	{
		if (a.Length == 2 && a[0] == "--opaque") return OpaqueCheck(a[1]);
		if (a.Length >= 4 && a[0] == "--fit") return FitAll(a[1], a[2], double.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture), a.Length > 4 ? a[4] : null);
		if (a.Length >= 4 && a[0] == "--half") return HalfAll(a[1], a[2], int.Parse(a[3]), a.Length > 4 ? a[4] : null);
		if (a.Length >= 3 && a[0] == "--pack") return Pack(a[1], a[2], a.Length > 3 ? a[3] : "");
		if (a.Length == 3 && a[0] == "--lz4") return Lz4All(a[1], a[2]);
		if (a.Length == 3 && a[0] == "--decompress") return DecompressAll(a[1], a[2]);
		var rows = new List<(string file, string fmt, int w, int h, int mips, long bytes, string alpha)>();
		int other = 0, bad = 0;
		foreach (var path in Directory.EnumerateFiles(a[0], "*.xnb", SearchOption.AllDirectories))
		{
			try
			{
				var d = Decompress(File.ReadAllBytes(path));
				var r = new BinaryReader(new MemoryStream(d));
				int n = Read7(r); var readers = new List<string>();
				for (int i = 0; i < n; i++) { readers.Add(r.ReadString()); r.ReadInt32(); }
				Read7(r); int t = Read7(r);
				if (t == 0 || !readers[t - 1].Contains("Texture2DReader")) { other++; continue; }
				int fmt = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(), mips = r.ReadInt32();
				string f = fmt >= 0 && fmt < Fmt.Length ? Fmt[fmt] : "fmt" + fmt;
				long bytes = 0; int lw = w, lh = h;
				for (int m = 0; m < Math.Max(1, mips); m++) { bytes += LevelBytes(f, lw, lh); lw = Math.Max(1, lw / 2); lh = Math.Max(1, lh / 2); }
				string alpha = "";
				if (f == "Color")
				{
					int len = r.ReadInt32(); var px = r.ReadBytes(len);
					int transparent = 0, partial = 0;
					for (int i = 3; i < px.Length; i += 4) { if (px[i] == 0) transparent++; else if (px[i] != 255) partial++; }
					alpha = partial > 0 ? "blend" : transparent > 0 ? "cutout" : "opaque";
				}
				rows.Add((Path.GetRelativePath(a[0], path), f, w, h, mips, bytes, alpha));
			}
			catch (Exception e) { bad++; Console.Error.WriteLine(path + ": " + e.Message); }
		}
		rows.Sort((x, y) => y.bytes.CompareTo(x.bytes));
		File.WriteAllLines(a[1], new[] { "file,format,w,h,mips,bytes,alpha" }.Concat(rows.Select(x => $"{x.file},{x.fmt},{x.w},{x.h},{x.mips},{x.bytes},{x.alpha}")));
		double M = 1 << 20;
		Console.WriteLine($"textures {rows.Count}, total {rows.Sum(x => x.bytes) / M:F1} MiB, other xnb {other}, unreadable {bad}");
		foreach (var g in rows.GroupBy(x => x.fmt + (x.alpha != "" ? "/" + x.alpha : "")).OrderByDescending(g => g.Sum(x => x.bytes)))
			Console.WriteLine($"  {g.Key,-14} {g.Count(),4} textures {g.Sum(x => x.bytes) / M,7:F1} MiB");
		var mipped = rows.Where(x => x.mips > 1).ToList();
		Console.WriteLine($"with mipmaps: {mipped.Count}, {mipped.Sum(x => x.bytes) / M:F1} MiB (mip levels: {mipped.Sum(x => x.bytes - LevelBytes(x.fmt, x.w, x.h)) / M:F1} MiB)");
		Console.WriteLine($"2048 wide or tall: {rows.Count(x => x.w >= 2048 || x.h >= 2048)}, {rows.Where(x => x.w >= 2048 || x.h >= 2048).Sum(x => x.bytes) / M:F1} MiB");
		foreach (var x in rows.Take(30)) Console.WriteLine($"  {x.bytes / M,6:F2} MiB {x.fmt,-6} {x.alpha,-7} {x.w,5}x{x.h,-5} mips {x.mips,2}  {x.file}");
		return 0;
	}
}

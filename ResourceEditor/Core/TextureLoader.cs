using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResourceEditor.Core
{
    /// <summary>Finds and decodes textures: png/jpg/bmp/tif (via WPF), tga, dds (BC1/BC2/BC3 and uncompressed 24/32 bit), pvr (uncompressed). Files may be .dvpl.</summary>
    public static class TextureLoader
    {
        private static readonly string[] Exts = { ".png", ".tga", ".dds", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".pvr" };
        private static readonly Dictionary<string, string[]> DirCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        public static void ClearCache() { DirCache.Clear(); }

        private static string[] ListDir(string folder)
        {
            string[] list;
            if (DirCache.TryGetValue(folder, out list)) return list;
            try { list = Directory.GetFiles(folder); }
            catch (Exception) { list = new string[0]; }
            DirCache[folder] = list;
            return list;
        }

        /// <summary>A path like "images/Name.tex" (relative to root) -> the real image file with the same name.</summary>
        public static string FindImage(string root, string texRelPath)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(texRelPath)) return null;

            string r = texRelPath.Replace('\\', '/');
            if (r.StartsWith("~res:/")) r = r.Substring(6);
            r = r.TrimStart('/');

            string full = System.IO.Path.Combine(root, r.Replace('/', System.IO.Path.DirectorySeparatorChar));
            string folder = System.IO.Path.GetDirectoryName(full);
            string file = System.IO.Path.GetFileName(full);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;

            string stem = file.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
                ? file.Substring(0, file.Length - 4)
                : System.IO.Path.GetFileNameWithoutExtension(file);
            string stemL = stem.ToLowerInvariant();

            string best = null;
            int bestRank = int.MaxValue;
            foreach (var f in ListDir(folder))
            {
                string low = System.IO.Path.GetFileName(f).ToLowerInvariant();
                if (low.EndsWith(".dvpl")) low = low.Substring(0, low.Length - 5);
                string ext = System.IO.Path.GetExtension(low);
                int rank = Array.IndexOf(Exts, ext);
                if (rank < 0) continue;
                string stemNoExt = low.Substring(0, low.Length - ext.Length);
                if (stemNoExt == stemL || stemNoExt.StartsWith(stemL + "."))
                {
                    if (rank < bestRank) { bestRank = rank; best = f; }
                }
            }
            return best;
        }

        /// <summary>Loads an image as a frozen BGRA bitmap; null if the format is not supported.</summary>
        public static BitmapSource Load(string path)
        {
            try
            {
                byte[] data = Dvpl.ReadAll(path);
                string low = path.ToLowerInvariant();
                if (low.EndsWith(".dvpl")) low = low.Substring(0, low.Length - 5);
                string ext = System.IO.Path.GetExtension(low);

                int w, h;
                byte[] bgra;
                switch (ext)
                {
                    case ".tga": bgra = DecodeTga(data, out w, out h); break;
                    case ".dds": bgra = DecodeDds(data, out w, out h); break;
                    case ".pvr": bgra = DecodePvr(data, out w, out h); break;
                    default: return DecodeWpf(data);
                }
                if (bgra == null) return null;
                return FromBgra(w, h, bgra);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static BitmapSource DecodeWpf(byte[] data)
        {
            using (var ms = new MemoryStream(data, false))
            {
                var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                conv.Freeze();
                return conv;
            }
        }

        public static BitmapSource FromBgra(int w, int h, byte[] bgra)
        {
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>Makes all pixels opaque (in PBR textures alpha often stores other data).</summary>
        public static BitmapSource ForceOpaque(BitmapSource src)
        {
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return FromBgra(w, h, px);
        }

        // ---------------- TGA ----------------

        private static byte[] DecodeTga(byte[] d, out int w, out int h)
        {
            w = h = 0;
            if (d.Length < 18) return null;
            int idLen = d[0], cmType = d[1], type = d[2];
            w = d[12] | (d[13] << 8);
            h = d[14] | (d[15] << 8);
            int bpp = d[16];
            int desc = d[17];
            if (cmType != 0 || (type != 2 && type != 10) || (bpp != 24 && bpp != 32) || w <= 0 || h <= 0) return null;

            int bytesPer = bpp / 8;
            var raw = new byte[w * h * 4];
            int p = 18 + idLen;
            int pixels = w * h;
            int o = 0;

            if (type == 2)
            {
                for (int i = 0; i < pixels; i++)
                {
                    if (p + bytesPer > d.Length) return null;
                    raw[o++] = d[p]; raw[o++] = d[p + 1]; raw[o++] = d[p + 2];
                    raw[o++] = bytesPer == 4 ? d[p + 3] : (byte)255;
                    p += bytesPer;
                }
            }
            else
            {
                int i = 0;
                while (i < pixels)
                {
                    if (p >= d.Length) return null;
                    int hdr = d[p++];
                    int cnt = (hdr & 0x7F) + 1;
                    if ((hdr & 0x80) != 0)
                    {
                        if (p + bytesPer > d.Length) return null;
                        byte b = d[p], g = d[p + 1], r = d[p + 2], a = bytesPer == 4 ? d[p + 3] : (byte)255;
                        p += bytesPer;
                        for (int k = 0; k < cnt && i < pixels; k++, i++) { raw[o++] = b; raw[o++] = g; raw[o++] = r; raw[o++] = a; }
                    }
                    else
                    {
                        for (int k = 0; k < cnt && i < pixels; k++, i++)
                        {
                            if (p + bytesPer > d.Length) return null;
                            raw[o++] = d[p]; raw[o++] = d[p + 1]; raw[o++] = d[p + 2];
                            raw[o++] = bytesPer == 4 ? d[p + 3] : (byte)255;
                            p += bytesPer;
                        }
                    }
                }
            }

            if ((desc & 0x20) == 0)
            {
                // origin in the lower left corner - flip vertically
                var flipped = new byte[raw.Length];
                int stride = w * 4;
                for (int y = 0; y < h; y++)
                    Buffer.BlockCopy(raw, (h - 1 - y) * stride, flipped, y * stride, stride);
                raw = flipped;
            }
            return raw;
        }

        // ---------------- DDS ----------------

        private static byte[] DecodeDds(byte[] d, out int w, out int h)
        {
            w = h = 0;
            if (d.Length < 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S' || d[3] != ' ') return null;

            h = BitConverter.ToInt32(d, 12);
            w = BitConverter.ToInt32(d, 16);
            uint pfFlags = BitConverter.ToUInt32(d, 80);
            uint fourCC = BitConverter.ToUInt32(d, 84);
            int rgbBits = BitConverter.ToInt32(d, 88);
            uint rMask = BitConverter.ToUInt32(d, 92);
            uint gMask = BitConverter.ToUInt32(d, 96);
            uint bMask = BitConverter.ToUInt32(d, 100);
            uint aMask = BitConverter.ToUInt32(d, 104);
            int off = 128;
            if (w <= 0 || h <= 0 || w > 16384 || h > 16384) return null;

            const uint DXT1 = 0x31545844, DXT3 = 0x33545844, DXT5 = 0x35545844, DX10 = 0x30315844;
            int kind = 0; // 1=BC1, 2=BC2, 3=BC3, 4=RGBA8, 5=BGRA8

            if ((pfFlags & 0x4) != 0) // has a fourCC
            {
                if (fourCC == DXT1) kind = 1;
                else if (fourCC == DXT3) kind = 2;
                else if (fourCC == DXT5) kind = 3;
                else if (fourCC == DX10)
                {
                    uint dxgi = BitConverter.ToUInt32(d, 128);
                    off = 148;
                    if (dxgi == 71 || dxgi == 72) kind = 1;
                    else if (dxgi == 74 || dxgi == 75) kind = 2;
                    else if (dxgi == 77 || dxgi == 78) kind = 3;
                    else if (dxgi == 28 || dxgi == 29) kind = 4;
                    else if (dxgi == 87 || dxgi == 91) kind = 5;
                }
            }
            else if ((pfFlags & 0x40) != 0 && (rgbBits == 32 || rgbBits == 24))
            {
                return DecodeDdsRaw(d, off, w, h, rgbBits, rMask, gMask, bMask, aMask);
            }

            if (kind == 0) return null;
            if (kind == 4 || kind == 5)
            {
                var o = new byte[w * h * 4];
                if (off + (long)w * h * 4 > d.Length) return null;
                for (int i = 0; i < w * h; i++)
                {
                    byte c0 = d[off + i * 4], c1 = d[off + i * 4 + 1], c2 = d[off + i * 4 + 2], c3 = d[off + i * 4 + 3];
                    if (kind == 4) { o[i * 4] = c2; o[i * 4 + 1] = c1; o[i * 4 + 2] = c0; o[i * 4 + 3] = c3; }
                    else { o[i * 4] = c0; o[i * 4 + 1] = c1; o[i * 4 + 2] = c2; o[i * 4 + 3] = c3; }
                }
                return o;
            }
            return DecodeBc(d, off, w, h, kind);
        }

        private static int MaskShift(uint mask)
        {
            if (mask == 0) return 0;
            int s = 0;
            while (((mask >> s) & 1) == 0) s++;
            return s;
        }

        private static byte[] DecodeDdsRaw(byte[] d, int off, int w, int h, int bits, uint rm, uint gm, uint bm, uint am)
        {
            int bytesPer = bits / 8;
            if (off + (long)w * h * bytesPer > d.Length) return null;
            int rs = MaskShift(rm), gs = MaskShift(gm), bs = MaskShift(bm), asft = MaskShift(am);
            var o = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                uint v = 0;
                for (int k = 0; k < bytesPer; k++) v |= (uint)d[off + i * bytesPer + k] << (8 * k);
                o[i * 4] = (byte)((v & bm) >> bs);
                o[i * 4 + 1] = (byte)((v & gm) >> gs);
                o[i * 4 + 2] = (byte)((v & rm) >> rs);
                o[i * 4 + 3] = am != 0 ? (byte)((v & am) >> asft) : (byte)255;
            }
            return o;
        }

        private static byte[] DecodeBc(byte[] d, int off, int w, int h, int kind)
        {
            int bw = (w + 3) / 4, bh = (h + 3) / 4;
            int blockSize = kind == 1 ? 8 : 16;
            if (off + (long)bw * bh * blockSize > d.Length) return null;

            var o = new byte[w * h * 4];
            var cr = new int[4]; var cg = new int[4]; var cb = new int[4]; var ca = new int[4];
            var alpha = new byte[16];

            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    int p = off + (by * bw + bx) * blockSize;
                    int cp = p;
                    for (int i = 0; i < 16; i++) alpha[i] = 255;

                    if (kind == 2)
                    {
                        for (int i = 0; i < 16; i++)
                        {
                            int nib = (d[p + i / 2] >> ((i % 2) * 4)) & 0xF;
                            alpha[i] = (byte)(nib * 17);
                        }
                        cp = p + 8;
                    }
                    else if (kind == 3)
                    {
                        int a0 = d[p], a1 = d[p + 1];
                        var av = new int[8];
                        av[0] = a0; av[1] = a1;
                        if (a0 > a1)
                        {
                            for (int i = 1; i <= 6; i++) av[i + 1] = ((7 - i) * a0 + i * a1) / 7;
                        }
                        else
                        {
                            for (int i = 1; i <= 4; i++) av[i + 1] = ((5 - i) * a0 + i * a1) / 5;
                            av[6] = 0; av[7] = 255;
                        }
                        ulong bits = 0;
                        for (int i = 0; i < 6; i++) bits |= (ulong)d[p + 2 + i] << (8 * i);
                        for (int i = 0; i < 16; i++) alpha[i] = (byte)av[(int)((bits >> (3 * i)) & 7)];
                        cp = p + 8;
                    }

                    int c0 = d[cp] | (d[cp + 1] << 8);
                    int c1 = d[cp + 2] | (d[cp + 3] << 8);
                    cr[0] = ((c0 >> 11) & 31) * 255 / 31; cg[0] = ((c0 >> 5) & 63) * 255 / 63; cb[0] = (c0 & 31) * 255 / 31; ca[0] = 255;
                    cr[1] = ((c1 >> 11) & 31) * 255 / 31; cg[1] = ((c1 >> 5) & 63) * 255 / 63; cb[1] = (c1 & 31) * 255 / 31; ca[1] = 255;
                    if (c0 > c1 || kind != 1)
                    {
                        cr[2] = (2 * cr[0] + cr[1]) / 3; cg[2] = (2 * cg[0] + cg[1]) / 3; cb[2] = (2 * cb[0] + cb[1]) / 3; ca[2] = 255;
                        cr[3] = (cr[0] + 2 * cr[1]) / 3; cg[3] = (cg[0] + 2 * cg[1]) / 3; cb[3] = (cb[0] + 2 * cb[1]) / 3; ca[3] = 255;
                    }
                    else
                    {
                        cr[2] = (cr[0] + cr[1]) / 2; cg[2] = (cg[0] + cg[1]) / 2; cb[2] = (cb[0] + cb[1]) / 2; ca[2] = 255;
                        cr[3] = 0; cg[3] = 0; cb[3] = 0; ca[3] = 0;
                    }

                    uint idx = BitConverter.ToUInt32(d, cp + 4);
                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        if (y >= h) break;
                        for (int px = 0; px < 4; px++)
                        {
                            int x = bx * 4 + px;
                            if (x >= w) break;
                            int ci = (int)((idx >> (2 * (py * 4 + px))) & 3);
                            int q = (y * w + x) * 4;
                            o[q] = (byte)cb[ci];
                            o[q + 1] = (byte)cg[ci];
                            o[q + 2] = (byte)cr[ci];
                            o[q + 3] = kind == 1 ? (byte)ca[ci] : alpha[py * 4 + px];
                        }
                    }
                }
            }
            return o;
        }

        // ---------------- PVR (uncompressed PVR3) ----------------

        private static byte[] DecodePvr(byte[] d, out int w, out int h)
        {
            w = h = 0;
            if (d.Length < 52) return null;
            uint version = BitConverter.ToUInt32(d, 0);
            if (version != 0x03525650) return null;

            uint pfLo = BitConverter.ToUInt32(d, 8);
            uint pfHi = BitConverter.ToUInt32(d, 12);
            h = BitConverter.ToInt32(d, 24);
            w = BitConverter.ToInt32(d, 28);
            uint metaSize = BitConverter.ToUInt32(d, 48);

            if (pfHi == 0 && pfLo < 64) return null; // compressed PVRTC formats are not supported
            if (w <= 0 || h <= 0) return null;

            // channel names (lowest byte first) and their bit depth
            var chans = new List<char>();
            int bpp = 0;
            for (int i = 0; i < 4; i++)
            {
                byte c = (byte)((pfLo >> (8 * i)) & 0xFF);
                byte b = (byte)((pfHi >> (8 * i)) & 0xFF);
                if (c == 0) continue;
                chans.Add((char)c);
                bpp += b;
            }
            string names = new string(chans.ToArray());

            int offset = 52 + (int)metaSize;
            int count = w * h;
            if (bpp != 8 && bpp != 16 && bpp != 32) return null;
            if (offset + (long)count * (bpp / 8) > d.Length) return null;

            var o = new byte[count * 4];
            if (bpp == 8 && names == "l")
            {
                for (int i = 0; i < count; i++)
                {
                    byte v = d[offset + i];
                    o[i * 4] = v; o[i * 4 + 1] = v; o[i * 4 + 2] = v; o[i * 4 + 3] = 255;
                }
            }
            else if (bpp == 32 && names == "rgba")
            {
                // r is in the high byte: in memory a,b,g,r  ->  BGRA = b,g,r,a
                for (int i = 0; i < count; i++)
                {
                    int s = offset + i * 4;
                    o[i * 4] = d[s + 1];      // B
                    o[i * 4 + 1] = d[s + 2];  // G
                    o[i * 4 + 2] = d[s + 3];  // R
                    o[i * 4 + 3] = d[s];      // A
                }
            }
            else if (bpp == 16 && names == "rgba")
            {
                for (int i = 0; i < count; i++)
                {
                    int v = d[offset + i * 2] | (d[offset + i * 2 + 1] << 8);
                    o[i * 4 + 2] = (byte)(((v >> 12) & 0xF) * 17);
                    o[i * 4 + 1] = (byte)(((v >> 8) & 0xF) * 17);
                    o[i * 4] = (byte)(((v >> 4) & 0xF) * 17);
                    o[i * 4 + 3] = (byte)((v & 0xF) * 17);
                }
            }
            else if (bpp == 16 && names == "rgb")
            {
                for (int i = 0; i < count; i++)
                {
                    int v = d[offset + i * 2] | (d[offset + i * 2 + 1] << 8);
                    o[i * 4 + 2] = (byte)(((v >> 11) & 0x1F) * 255 / 31);
                    o[i * 4 + 1] = (byte)(((v >> 5) & 0x3F) * 255 / 63);
                    o[i * 4] = (byte)((v & 0x1F) * 255 / 31);
                    o[i * 4 + 3] = 255;
                }
            }
            else return null;
            return o;
        }
    }
}

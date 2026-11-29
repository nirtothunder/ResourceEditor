using System;
using System.IO;
using System.IO.Compression;

namespace ResourceEditor.Core
{
    /// <summary>.dvpl - a file plus a 20-byte footer (originalSize, compressedSize, crc32, type, "DVPL").</summary>
    public static class Dvpl
    {
        private const int FooterSize = 20;

        public static bool IsDvpl(byte[] data)
        {
            if (data == null || data.Length < FooterSize) return false;
            int n = data.Length;
            return data[n - 4] == (byte)'D' && data[n - 3] == (byte)'V' && data[n - 2] == (byte)'P' && data[n - 1] == (byte)'L';
        }

        /// <summary>
        /// Unpacks DVPL: footer (20 bytes) = originalSize, compressedSize, crc32, type, "DVPL".
        /// Types: 0 raw, 1/2 LZ4 block, 3 zlib, 4 chunked LZ4 (block table inside the payload).
        /// </summary>
        public static byte[] Decompress(byte[] data)
        {
            if (!IsDvpl(data)) return data;

            int f = data.Length - FooterSize;
            uint originalSize = BitConverter.ToUInt32(data, f);
            uint compressedSize = BitConverter.ToUInt32(data, f + 4);
            uint type = BitConverter.ToUInt32(data, f + 12);
            int payloadLen = f;

            switch (type)
            {
                case 0:
                {
                    var res = new byte[Math.Min((long)originalSize, payloadLen)];
                    Buffer.BlockCopy(data, 0, res, 0, res.Length);
                    return res;
                }
                case 1:
                case 2:
                    if (originalSize > 1_500_000_000) throw new InvalidDataException("DVPL: size is too large");
                    return Lz4Block(data, payloadLen, (int)originalSize);

                case 3:
                {
                    using (var ms = new MemoryStream(data, 0, payloadLen, false))
                    using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionMode.Decompress))
                    using (var o = new MemoryStream())
                    {
                        z.CopyTo(o);
                        return o.ToArray();
                    }
                }

                case 4:
                    return UnpackChunked(data, payloadLen, originalSize);

                default:
                    throw new InvalidDataException("DVPL: unsupported type " + type);
            }
        }

        /// <summary>Type 4: uint32 count, then count 24-byte records (offset, 8 reserved, compressedSize, 4 reserved, uncompressedSize), then LZ4 blocks.</summary>
        private static byte[] UnpackChunked(byte[] data, int payloadLen, uint expectedSize)
        {
            if (payloadLen < 4) throw new InvalidDataException("DVPL type 4: missing block table");
            uint count = BitConverter.ToUInt32(data, 0);
            if (count < 1 || count > 1000000) throw new InvalidDataException("DVPL type 4: invalid block count " + count);

            long tableEnd = 4 + (long)count * 24;
            if (tableEnd > payloadLen) throw new InvalidDataException("DVPL type 4: block table is out of bounds");

            using (var o = new MemoryStream((int)Math.Min(expectedSize, int.MaxValue)))
            {
                for (uint i = 0; i < count; i++)
                {
                    int rec = 4 + (int)i * 24;
                    uint offset = BitConverter.ToUInt32(data, rec);
                    uint csize = BitConverter.ToUInt32(data, rec + 12);
                    uint usize = BitConverter.ToUInt32(data, rec + 20);
                    if (offset < tableEnd || csize == 0 || (long)offset + csize > payloadLen)
                        throw new InvalidDataException("DVPL type 4: invalid block #" + i);

                    var chunk = new byte[csize];
                    Buffer.BlockCopy(data, (int)offset, chunk, 0, (int)csize);
                    var raw = Lz4Block(chunk, chunk.Length, (int)usize);
                    o.Write(raw, 0, raw.Length);
                }
                if (o.Length != expectedSize) throw new InvalidDataException("DVPL type 4: total size mismatch");
                return o.ToArray();
            }
        }

        public static byte[] ReadAll(string path)
        {
            return Decompress(File.ReadAllBytes(path));
        }

        /// <summary>Decompresses a single LZ4 block (no frame header).</summary>
        public static byte[] Lz4Block(byte[] src, int srcLen, int outSize)
        {
            var dst = new byte[outSize];
            int s = 0, d = 0;

            while (s < srcLen)
            {
                int token = src[s++];

                int lit = token >> 4;
                if (lit == 15)
                {
                    int b;
                    do
                    {
                        if (s >= srcLen) throw new InvalidDataException("LZ4: truncated data");
                        b = src[s++];
                        lit += b;
                    } while (b == 255);
                }

                if (lit > 0)
                {
                    if (s + lit > srcLen || d + lit > outSize) throw new InvalidDataException("LZ4: out of bounds");
                    Buffer.BlockCopy(src, s, dst, d, lit);
                    s += lit;
                    d += lit;
                }

                if (s >= srcLen) break; // the last sequence contains only literals

                if (s + 2 > srcLen) throw new InvalidDataException("LZ4: truncated data");
                int offset = src[s] | (src[s + 1] << 8);
                s += 2;
                if (offset == 0 || offset > d) throw new InvalidDataException("LZ4: invalid offset");

                int ml = token & 15;
                if (ml == 15)
                {
                    int b;
                    do
                    {
                        if (s >= srcLen) throw new InvalidDataException("LZ4: truncated data");
                        b = src[s++];
                        ml += b;
                    } while (b == 255);
                }
                ml += 4;

                if (d + ml > outSize) throw new InvalidDataException("LZ4: out of bounds");
                int m = d - offset;
                for (int i = 0; i < ml; i++) dst[d++] = dst[m++];
            }

            if (d != outSize) throw new InvalidDataException("LZ4: decompressed size mismatch");
            return dst;
        }
    }
}

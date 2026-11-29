using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    public sealed class LandscapeData
    {
        public int Size;
        public int Step;
        public Point3D[] Positions;
        public Point[] Uv;
        public int[] Triangles;
    }

    /// <summary>
    /// DAVA landscape: .heightmap (uint32 size, uint32 blockSize, then size*size uint16 heights in blockSize x blockSize blocks),
    /// the extents come from the render object bbox (min xyz, max xyz).
    /// </summary>
    public static class LandscapeBuilder
    {
        private const double MaxHeightValue = 65535.0;

        /// <summary>Looks for a file relative to the root and several of its parents (also with the .dvpl suffix).</summary>
        public static string Resolve(string root, string rel)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(rel)) return null;
            string r = rel.Replace('\\', '/');
            if (r.StartsWith("~res:/")) r = r.Substring(6);
            r = r.TrimStart('/').Replace('/', System.IO.Path.DirectorySeparatorChar);

            string dir = root;
            for (int i = 0; i < 5 && !string.IsNullOrEmpty(dir); i++)
            {
                string p = System.IO.Path.Combine(dir, r);
                if (File.Exists(p)) return p;
                if (File.Exists(p + ".dvpl")) return p + ".dvpl";
                dir = System.IO.Path.GetDirectoryName(dir);
            }
            return null;
        }

        public static LandscapeData Build(string path, float[] bbox, int maxCells)
        {
            byte[] data = Dvpl.ReadAll(path);
            if (data.Length < 8) throw new InvalidDataException("Heightmap file is too small");

            int size = (int)BitConverter.ToUInt32(data, 0);
            int block = (int)BitConverter.ToUInt32(data, 4);
            if (size <= 0 || 8L + (long)size * size * 2 != data.Length)
            {
                size = (int)Math.Floor(Math.Sqrt(Math.Max(0, (data.Length - 8) / 2)));
                while (8L + (long)(size + 1) * (size + 1) * 2 <= data.Length) size++;
                while (size > 0 && 8L + (long)size * size * 2 > data.Length) size--;
                block = 0;
            }
            if (size < 2) throw new InvalidDataException("Could not determine the heightmap size");

            var raw = new ushort[size * size];
            for (int i = 0; i < raw.Length; i++) raw[i] = BitConverter.ToUInt16(data, 8 + i * 2);
            ushort[] heights = Detile(raw, size, block);

            double minX = -1, minY = -1, minZ = 0, maxX = 1, maxY = 1, maxZ = 1;
            if (bbox != null && bbox.Length >= 6)
            {
                minX = bbox[0]; minY = bbox[1]; minZ = bbox[2];
                maxX = bbox[3]; maxY = bbox[4]; maxZ = bbox[5];
            }

            int step = Math.Max(1, (int)Math.Ceiling((size - 1) / (double)Math.Max(8, maxCells)));
            var idx = new List<int>();
            for (int i = 0; i < size; i += step) idx.Add(i);
            if (idx[idx.Count - 1] != size - 1) idx.Add(size - 1);
            int w = idx.Count;

            double denom = size - 1;
            var pos = new Point3D[w * w];
            var uv = new Point[w * w];
            int k = 0;
            for (int ry = 0; ry < w; ry++)
            {
                int gy = idx[ry];
                double fy = gy / denom;
                double y = minY + fy * (maxY - minY);
                for (int rx = 0; rx < w; rx++)
                {
                    int gx = idx[rx];
                    double fx = gx / denom;
                    double x = minX + fx * (maxX - minX);
                    double z = minZ + (heights[gy * size + gx] / MaxHeightValue) * (maxZ - minZ);
                    pos[k] = new Point3D(x, y, z);
                    uv[k] = new Point(fx, fy);
                    k++;
                }
            }

            var tris = new List<int>((w - 1) * (w - 1) * 6);
            for (int r = 0; r < w - 1; r++)
            {
                int rowA = r * w, rowB = rowA + w;
                for (int c = 0; c < w - 1; c++)
                {
                    int i0 = rowA + c, i1 = i0 + 1, i2 = rowB + c + 1, i3 = rowB + c;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    tris.Add(i0); tris.Add(i2); tris.Add(i3);
                }
            }

            return new LandscapeData { Size = size, Step = step, Positions = pos, Uv = uv, Triangles = tris.ToArray() };
        }

        private static ushort[] Detile(ushort[] raw, int size, int block)
        {
            if (block <= 1 || block >= size || size % block != 0) return raw;

            var o = new ushort[size * size];
            int perRow = size / block;
            int idx = 0;
            for (int by = 0; by < perRow; by++)
                for (int bx = 0; bx < perRow; bx++)
                    for (int py = 0; py < block; py++)
                    {
                        int rowBase = (by * block + py) * size + bx * block;
                        for (int px = 0; px < block; px++) o[rowBase + px] = raw[idx++];
                    }
            return o;
        }
    }
}

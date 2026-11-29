using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Decoded PolygonGroup from .scg: vertices, normals, UV0, armor zones (HARD_JOINTINDEX), triangles.</summary>
    public sealed class PolygonGroupData
    {
        public ulong Id;
        public int VertexCount;
        public uint VertexFormat;
        public int PrimitiveType;

        public Point3D[] Positions;
        public Vector3D[] Normals;      // may be null
        public Point[] Uv0;             // may be null
        public float[] Zones;           // armor zone / hard joint per vertex (HARD_JOINTINDEX), may be null
        public int[] JointIdx;          // 4 joint palette indices per vertex (soft skinning), may be null
        public float[] JointW;          // 4 weights per vertex
        public int[] Triangles;         // triangle list (3 indices each)

        // attribute packing order as in DAVA: (format bit, size in bytes)
        private static readonly int[][] Layout =
        {
            new[] { 1 << 0, 12 },   // VERTEX
            new[] { 1 << 1, 12 },   // NORMAL
            new[] { 1 << 2, 4 },    // COLOR
            new[] { 1 << 3, 8 },    // TEXCOORD0
            new[] { 1 << 4, 8 },    // TEXCOORD1
            new[] { 1 << 5, 8 },    // TEXCOORD2
            new[] { 1 << 6, 8 },    // TEXCOORD3
            new[] { 1 << 7, 12 },   // TANGENT
            new[] { 1 << 8, 12 },   // BINORMAL
            new[] { 1 << 9, 4 },    // HARD_JOINTINDEX (armor zone number, float)
            new[] { 1 << 16, 12 },  // CUBETEXCOORD0
            new[] { 1 << 17, 12 },  // CUBETEXCOORD1
            new[] { 1 << 18, 12 },  // CUBETEXCOORD2
            new[] { 1 << 19, 12 },  // CUBETEXCOORD3
            new[] { 1 << 10, 16 },  // PIVOT4
            new[] { 1 << 12, 4 },   // FLEXIBILITY
            new[] { 1 << 13, 8 },   // ANGLE_SIN_COS
            new[] { 1 << 14, 16 },  // JOINTINDEX
            new[] { 1 << 15, 16 },  // JOINTWEIGHT
        };

        public static PolygonGroupData FromArchive(KeyedArchive a)
        {
            var pg = new PolygonGroupData();
            pg.Id = EntityNode.IdToULong(a.Get("#id"));
            pg.VertexCount = a.GetInt("vertexCount");
            pg.VertexFormat = (uint)a.GetLong("vertexFormat");
            pg.PrimitiveType = a.GetInt("rhi_primitiveType", 1);

            var vdata = a.Get("vertices") == null ? null : a.Get("vertices").Value as byte[];
            var idata = a.Get("indices") == null ? null : a.Get("indices").Value as byte[];
            if (vdata == null) throw new InvalidDataException("PolygonGroup has no vertices");

            // attribute offsets
            int stride = 0;
            int oVert = -1, oNorm = -1, oUv0 = -1, oHard = -1, oJI = -1, oJW = -1;
            foreach (var l in Layout)
            {
                if ((pg.VertexFormat & (uint)l[0]) == 0) continue;
                if (l[0] == (1 << 0)) oVert = stride;
                else if (l[0] == (1 << 1)) oNorm = stride;
                else if (l[0] == (1 << 3)) oUv0 = stride;
                else if (l[0] == (1 << 9)) oHard = stride;
                else if (l[0] == (1 << 14)) oJI = stride;
                else if (l[0] == (1 << 15)) oJW = stride;
                stride += l[1];
            }

            int count = pg.VertexCount;
            if (stride <= 0 || oVert < 0) throw new InvalidDataException("PolygonGroup has no vertex positions");
            if ((long)count * stride > vdata.Length) throw new InvalidDataException("PolygonGroup: not enough vertex data");

            pg.Positions = new Point3D[count];
            if (oNorm >= 0) pg.Normals = new Vector3D[count];
            if (oUv0 >= 0) pg.Uv0 = new Point[count];
            if (oHard >= 0) pg.Zones = new float[count];
            if (oJI >= 0 && oJW >= 0) { pg.JointIdx = new int[count * 4]; pg.JointW = new float[count * 4]; }

            for (int i = 0; i < count; i++)
            {
                int b = i * stride;
                pg.Positions[i] = new Point3D(
                    BitConverter.ToSingle(vdata, b + oVert),
                    BitConverter.ToSingle(vdata, b + oVert + 4),
                    BitConverter.ToSingle(vdata, b + oVert + 8));

                if (oNorm >= 0)
                    pg.Normals[i] = new Vector3D(
                        BitConverter.ToSingle(vdata, b + oNorm),
                        BitConverter.ToSingle(vdata, b + oNorm + 4),
                        BitConverter.ToSingle(vdata, b + oNorm + 8));

                if (oUv0 >= 0)
                    pg.Uv0[i] = new Point(
                        BitConverter.ToSingle(vdata, b + oUv0),
                        BitConverter.ToSingle(vdata, b + oUv0 + 4));

                if (oHard >= 0)
                    pg.Zones[i] = BitConverter.ToSingle(vdata, b + oHard);

                if (pg.JointIdx != null)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        pg.JointIdx[i * 4 + k] = (int)Math.Round(BitConverter.ToSingle(vdata, b + oJI + k * 4));
                        pg.JointW[i * 4 + k] = BitConverter.ToSingle(vdata, b + oJW + k * 4);
                    }
                }
            }

            // indices
            int indexCount = a.GetInt("indexCount");
            int indexFormat = a.GetInt("indexFormat");
            var raw = new int[0];
            if (idata != null && indexCount > 0)
            {
                int bytesPer = indexFormat == 1 ? 4 : 2;
                if ((long)indexCount * bytesPer > idata.Length) indexCount = idata.Length / bytesPer;
                raw = new int[indexCount];
                for (int i = 0; i < indexCount; i++)
                    raw[i] = indexFormat == 1 ? (int)BitConverter.ToUInt32(idata, i * 4) : BitConverter.ToUInt16(idata, i * 2);
            }

            pg.Triangles = BuildTriangles(raw, pg.PrimitiveType, count);
            return pg;
        }

        private static int[] BuildTriangles(int[] idx, int primitiveType, int vertexCount)
        {
            var res = new List<int>();
            if (primitiveType == 1) // TRIANGLELIST
            {
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    if (idx[i] < vertexCount && idx[i + 1] < vertexCount && idx[i + 2] < vertexCount)
                    {
                        res.Add(idx[i]); res.Add(idx[i + 1]); res.Add(idx[i + 2]);
                    }
                }
            }
            else if (primitiveType == 2) // TRIANGLESTRIP
            {
                for (int i = 2; i < idx.Length; i++)
                {
                    int a = idx[i - 2], b = idx[i - 1], c = idx[i];
                    if (a == b || b == c || a == c) continue;
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                    if (i % 2 == 0) { res.Add(a); res.Add(b); res.Add(c); }
                    else { res.Add(a); res.Add(c); res.Add(b); }
                }
            }
            // LINELIST (10) and others are not converted to triangles
            return res.ToArray();
        }
    }

    /// <summary>Scene geometry: PolygonGroups from .scg by id (decoded on demand).</summary>
    public sealed class GeometryStore
    {
        public string Path;
        private readonly Dictionary<ulong, KeyedArchive> _raw = new Dictionary<ulong, KeyedArchive>();
        private readonly Dictionary<ulong, PolygonGroupData> _cache = new Dictionary<ulong, PolygonGroupData>();

        public int Count { get { return _raw.Count; } }
        public IEnumerable<ulong> Ids { get { return _raw.Keys; } }

        public static GeometryStore Load(string path)
        {
            byte[] data = Dvpl.ReadAll(path);
            var g = new GeometryStore { Path = path };

            using (var ms = new MemoryStream(data, false))
            using (var r = new BinaryReader(ms))
            {
                var sig = r.ReadBytes(4);
                if (sig.Length != 4 || sig[0] != 'S' || sig[1] != 'C' || sig[2] != 'P' || sig[3] != 'G')
                    throw new InvalidDataException("Invalid geometry file signature (SCPG expected).");

                r.ReadInt32();                 // version
                int nodeCount = r.ReadInt32();
                r.ReadInt32();                 // duplicate of the node count

                for (int i = 0; i < nodeCount; i++)
                {
                    var a = KeyedArchive.Load(r);
                    if (a.GetString("##name") != "PolygonGroup") continue;
                    ulong id = EntityNode.IdToULong(a.Get("#id"));
                    g._raw[id] = a;
                }
            }
            return g;
        }

        public PolygonGroupData Get(ulong id)
        {
            PolygonGroupData pg;
            if (_cache.TryGetValue(id, out pg)) return pg;

            KeyedArchive a;
            if (_raw.TryGetValue(id, out a))
            {
                try { pg = PolygonGroupData.FromArchive(a); }
                catch (Exception) { pg = null; }
            }
            _cache[id] = pg;
            return pg;
        }

        /// <summary>Looks for the .scg next to the scene: the same name, with or without .dvpl.</summary>
        public static string FindFor(string scenePath)
        {
            string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(scenePath)) ?? ".";
            string name = System.IO.Path.GetFileName(scenePath);
            if (name.EndsWith(".dvpl", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 5);
            if (name.EndsWith(".sc2", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);

            string[] cands =
            {
                System.IO.Path.Combine(folder, name + ".scg.dvpl"),
                System.IO.Path.Combine(folder, name + ".scg")
            };
            foreach (var c in cands) if (File.Exists(c)) return c;
            return null;
        }
    }
}

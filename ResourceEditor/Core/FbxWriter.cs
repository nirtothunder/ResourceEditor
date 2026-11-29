using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ResourceEditor.Core
{
    /// <summary>A node of an FBX tree. Property values: int, long, double, bool, string, byte[] (raw), double[], int[], long[], float[].</summary>
    public sealed class FbxNode
    {
        public string Name;
        public List<object> Props = new List<object>();
        public List<FbxNode> Children = new List<FbxNode>();

        public FbxNode(string name, params object[] props)
        {
            Name = name;
            if (props != null) Props.AddRange(props);
        }

        public FbxNode Add(FbxNode child)
        {
            Children.Add(child);
            return child;
        }
    }

    /// <summary>Binary FBX 7.4 serializer (same layout as files written by Blender).</summary>
    public static class FbxBinary
    {
        public static byte[] Write(List<FbxNode> top, int version = 7400)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  "));
                w.Write((byte)0);
                w.Write((byte)0x1A);
                w.Write((byte)0);
                w.Write((uint)version);

                foreach (var n in top) WriteNode(w, ms, n);
                w.Write(new byte[13]);

                // footer
                w.Write(new byte[] { 0xFA, 0xBC, 0xAB, 0x09, 0xD0, 0xC8, 0xD4, 0x66, 0xB1, 0x76, 0xFB, 0x83, 0x1C, 0xF7, 0x26, 0x7E });
                w.Write(new byte[4]);
                long pad = (16 - (ms.Position % 16)) % 16;
                if (pad > 0) w.Write(new byte[pad]);
                w.Write((uint)version);
                w.Write(new byte[120]);
                w.Write(new byte[] { 0xF8, 0x5A, 0x8C, 0x6A, 0xDE, 0xF5, 0xD9, 0x7E, 0xEC, 0xE9, 0x0C, 0xE3, 0x75, 0x8F, 0x29, 0x0B });
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void WriteNode(BinaryWriter w, MemoryStream ms, FbxNode n)
        {
            long start = ms.Position;
            w.Write(0u);
            w.Write((uint)n.Props.Count);
            w.Write(0u);
            var nameBytes = Encoding.ASCII.GetBytes(n.Name);
            w.Write((byte)nameBytes.Length);
            w.Write(nameBytes);

            long propStart = ms.Position;
            foreach (var p in n.Props) WriteProp(w, p);
            uint propLen = (uint)(ms.Position - propStart);

            if (n.Children.Count > 0)
            {
                foreach (var c in n.Children) WriteNode(w, ms, c);
                w.Write(new byte[13]);
            }

            long end = ms.Position;
            ms.Position = start;
            w.Write((uint)end);
            w.Write((uint)n.Props.Count);
            w.Write(propLen);
            ms.Position = end;
        }

        private static void WriteProp(BinaryWriter w, object p)
        {
            if (p is bool) { w.Write((byte)'C'); w.Write((byte)((bool)p ? 1 : 0)); }
            else if (p is int) { w.Write((byte)'I'); w.Write((int)p); }
            else if (p is long) { w.Write((byte)'L'); w.Write((long)p); }
            else if (p is double) { w.Write((byte)'D'); w.Write((double)p); }
            else if (p is float) { w.Write((byte)'F'); w.Write((float)p); }
            else if (p is string)
            {
                var b = Encoding.UTF8.GetBytes((string)p);
                w.Write((byte)'S'); w.Write((uint)b.Length); w.Write(b);
            }
            else if (p is byte[])
            {
                var b = (byte[])p;
                w.Write((byte)'R'); w.Write((uint)b.Length); w.Write(b);
            }
            else if (p is double[])
            {
                var a = (double[])p;
                w.Write((byte)'d'); w.Write((uint)a.Length); w.Write(0u); w.Write((uint)(a.Length * 8));
                foreach (var x in a) w.Write(x);
            }
            else if (p is float[])
            {
                var a = (float[])p;
                w.Write((byte)'f'); w.Write((uint)a.Length); w.Write(0u); w.Write((uint)(a.Length * 4));
                foreach (var x in a) w.Write(x);
            }
            else if (p is int[])
            {
                var a = (int[])p;
                w.Write((byte)'i'); w.Write((uint)a.Length); w.Write(0u); w.Write((uint)(a.Length * 4));
                foreach (var x in a) w.Write(x);
            }
            else if (p is long[])
            {
                var a = (long[])p;
                w.Write((byte)'l'); w.Write((uint)a.Length); w.Write(0u); w.Write((uint)(a.Length * 8));
                foreach (var x in a) w.Write(x);
            }
            else throw new InvalidOperationException("Unsupported FBX property type: " + p.GetType());
        }
    }
}

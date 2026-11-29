using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ResourceEditor.Core
{
    /// <summary>
    /// Writes a KeyedArchive in the new format (version 2): a name table at the root, nested archives
    /// use the inherited table (version 0x0102). Verified by reading the result back with an independent reader.
    /// </summary>
    public static class KeyedArchiveV2Writer
    {
        private static bool IsString(VType t)
        {
            return t == VType.String || t == VType.WideString || t == VType.FastName || t == VType.FilePath;
        }

        private static void CollectVariant(Variant v, List<string> names, HashSet<string> seen)
        {
            if (IsString(v.Type))
            {
                Add((string)v.Value ?? "", names, seen);
            }
            else if (v.Type == VType.KeyedArchive)
            {
                Collect((KeyedArchive)v.Value, names, seen);
            }
            else if (v.Type == VType.Array)
            {
                foreach (var e in (List<Variant>)v.Value) CollectVariant(e, names, seen);
            }
        }

        private static void Add(string n, List<string> names, HashSet<string> seen)
        {
            if (seen.Add(n)) names.Add(n);
        }

        private static void Collect(KeyedArchive a, List<string> names, HashSet<string> seen)
        {
            foreach (var kv in a.Items)
            {
                Add(kv.Key, names, seen);
                CollectVariant(kv.Value, names, seen);
            }
        }

        public static byte[] WriteRoot(KeyedArchive root, Dictionary<string, uint> oldIds)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Collect(root, names, seen);

            var idmap = new Dictionary<string, uint>(StringComparer.Ordinal);
            var used = new HashSet<uint>();
            uint next = 1;
            if (oldIds != null)
            {
                foreach (var kv in oldIds) { used.Add(kv.Value); if (kv.Value >= next) next = kv.Value + 1; }
            }
            foreach (var n in names)
            {
                uint id;
                if (oldIds != null && oldIds.TryGetValue(n, out id)) { idmap[n] = id; continue; }
                while (used.Contains(next)) next++;
                idmap[n] = next;
                used.Add(next);
                next++;
            }

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((byte)'K'); w.Write((byte)'A');
                w.Write((ushort)2);
                w.Write((uint)names.Count);
                foreach (var n in names)
                {
                    var b = Encoding.UTF8.GetBytes(n);
                    w.Write((ushort)b.Length);
                    w.Write(b);
                }
                foreach (var n in names) w.Write(idmap[n]);
                WriteItems(w, root, idmap);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void WriteItems(BinaryWriter w, KeyedArchive a, Dictionary<string, uint> idmap)
        {
            w.Write((uint)a.Items.Count);
            foreach (var kv in a.Items)
            {
                w.Write(idmap[kv.Key]);
                w.Write((byte)kv.Value.Type);
                WriteValue(w, kv.Value, idmap);
            }
        }

        private static void WriteValue(BinaryWriter w, Variant v, Dictionary<string, uint> idmap)
        {
            switch (v.Type)
            {
                case VType.None: return;
                case VType.Boolean: w.Write((byte)((bool)v.Value ? 1 : 0)); return;
                case VType.Int8: w.Write((sbyte)v.Value); return;
                case VType.UInt8: w.Write((byte)v.Value); return;
                case VType.Int16: w.Write((short)v.Value); return;
                case VType.UInt16: w.Write((ushort)v.Value); return;
                case VType.Int32: w.Write((int)v.Value); return;
                case VType.UInt32: w.Write((uint)v.Value); return;
                case VType.Float: w.Write((float)v.Value); return;
                case VType.Float64: w.Write((double)v.Value); return;
                case VType.Int64: w.Write((long)v.Value); return;
                case VType.UInt64: w.Write((ulong)v.Value); return;

                case VType.String:
                case VType.WideString:
                case VType.FastName:
                case VType.FilePath:
                    w.Write(idmap[(string)v.Value ?? ""]);
                    return;

                case VType.ByteArray:
                {
                    var b = (byte[])v.Value;
                    w.Write((uint)b.Length);
                    w.Write(b);
                    return;
                }

                case VType.KeyedArchive:
                {
                    using (var ms = new MemoryStream())
                    using (var bw = new BinaryWriter(ms))
                    {
                        bw.Write((byte)'K'); bw.Write((byte)'A');
                        bw.Write((ushort)0x0102);
                        WriteItems(bw, (KeyedArchive)v.Value, idmap);
                        bw.Flush();
                        var b = ms.ToArray();
                        w.Write((uint)b.Length);
                        w.Write(b);
                    }
                    return;
                }

                case VType.Array:
                {
                    var list = (List<Variant>)v.Value;
                    w.Write((uint)list.Count);
                    foreach (var e in list)
                    {
                        w.Write((byte)e.Type);
                        WriteValue(w, e, idmap);
                    }
                    return;
                }

                default:
                {
                    var f = v.Value as float[];
                    if (f == null) throw new InvalidDataException("Cannot write type " + v.Type);
                    foreach (var x in f) w.Write(x);
                    return;
                }
            }
        }
    }
}

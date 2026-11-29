using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ResourceEditor.Core
{
    /// <summary>VariantType types (ids as in the DAVA format).</summary>
    public enum VType : byte
    {
        None = 0,
        Boolean = 1,
        Int32 = 2,
        Float = 3,
        String = 4,
        WideString = 5,
        ByteArray = 6,
        UInt32 = 7,
        KeyedArchive = 8,
        Int64 = 9,
        UInt64 = 10,
        Vector2 = 11,
        Vector3 = 12,
        Vector4 = 13,
        Matrix2 = 14,
        Matrix3 = 15,
        Matrix4 = 16,
        Color = 17,
        FastName = 18,
        AABBox3 = 19,
        FilePath = 20,
        Float64 = 21,
        Int8 = 22,
        UInt8 = 23,
        Int16 = 24,
        UInt16 = 25,
        Array = 27,
        Transform = 29
    }

    public sealed class Variant
    {
        public VType Type;
        public object Value;

        public Variant(VType type, object value)
        {
            Type = type;
            Value = value;
        }

        public bool IsFloatArray
        {
            get { return FloatCount(Type) > 0; }
        }

        private static int FloatCount(VType t)
        {
            switch (t)
            {
                case VType.Vector2: return 2;
                case VType.Vector3: return 3;
                case VType.Vector4: return 4;
                case VType.Matrix2: return 4;
                case VType.Matrix3: return 9;
                case VType.Matrix4: return 16;
                case VType.Color: return 4;
                case VType.AABBox3: return 6;
                case VType.Transform: return 10;
                default: return 0;
            }
        }

        internal static byte[] ReadExact(BinaryReader r, long len)
        {
            if (len < 0 || len > int.MaxValue) throw new InvalidDataException("Invalid data length in the archive");
            long left = r.BaseStream.Length - r.BaseStream.Position;
            if (len > left) throw new EndOfStreamException("Unexpected end of file");
            var b = r.ReadBytes((int)len);
            if (b.Length != len) throw new EndOfStreamException("Unexpected end of file");
            return b;
        }

        private static string DecodeString(byte[] b)
        {
            int z = Array.IndexOf(b, (byte)0);
            int n = z >= 0 ? z : b.Length;
            return Encoding.UTF8.GetString(b, 0, n);
        }

        /// <summary>table != null - a version 2 archive: strings are stored as indices into the name table.</summary>
        public static Variant ReadTyped(BinaryReader r, VType t, Dictionary<uint, string> table)
        {
            switch (t)
            {
                case VType.None: return new Variant(t, null);
                case VType.Boolean: return new Variant(t, r.ReadByte() != 0);
                case VType.Int8: return new Variant(t, r.ReadSByte());
                case VType.UInt8: return new Variant(t, r.ReadByte());
                case VType.Int16: return new Variant(t, r.ReadInt16());
                case VType.UInt16: return new Variant(t, r.ReadUInt16());
                case VType.Int32: return new Variant(t, r.ReadInt32());
                case VType.UInt32: return new Variant(t, r.ReadUInt32());
                case VType.Float: return new Variant(t, r.ReadSingle());
                case VType.Float64: return new Variant(t, r.ReadDouble());
                case VType.Int64: return new Variant(t, r.ReadInt64());
                case VType.UInt64: return new Variant(t, r.ReadUInt64());

                case VType.String:
                case VType.WideString:
                case VType.FastName:
                case VType.FilePath:
                {
                    var rt = t == VType.WideString ? VType.String : t;
                    if (table != null)
                    {
                        uint id = r.ReadUInt32();
                        string s;
                        if (!table.TryGetValue(id, out s))
                            throw new InvalidDataException("String with id " + id + " not found in the name table");
                        return new Variant(rt, s);
                    }
                    uint len = r.ReadUInt32();
                    return new Variant(rt, DecodeString(ReadExact(r, len)));
                }

                case VType.ByteArray:
                {
                    uint len = r.ReadUInt32();
                    return new Variant(t, ReadExact(r, len));
                }

                case VType.KeyedArchive:
                {
                    uint len = r.ReadUInt32();
                    var data = ReadExact(r, len);
                    using (var ms = new MemoryStream(data, false))
                    using (var br = new BinaryReader(ms))
                    {
                        return new Variant(t, KeyedArchive.Load(br, table));
                    }
                }

                case VType.Array:
                {
                    uint len = r.ReadUInt32();
                    var list = new List<Variant>();
                    for (uint i = 0; i < len; i++)
                    {
                        var et = (VType)r.ReadByte();
                        list.Add(ReadTyped(r, et, table));
                    }
                    return new Variant(t, list);
                }

                default:
                {
                    int n = FloatCount(t);
                    if (n > 0)
                    {
                        var f = new float[n];
                        for (int i = 0; i < n; i++) f[i] = r.ReadSingle();
                        return new Variant(t, f);
                    }
                    throw new InvalidDataException("Unknown VariantType: " + (int)t);
                }
            }
        }

        /// <summary>Writes in KeyedArchive v1 format (inline strings).</summary>
        public void Write(BinaryWriter w)
        {
            w.Write((byte)Type);
            switch (Type)
            {
                case VType.None: break;
                case VType.Boolean: w.Write((byte)((bool)Value ? 1 : 0)); break;
                case VType.Int8: w.Write((sbyte)Value); break;
                case VType.UInt8: w.Write((byte)Value); break;
                case VType.Int16: w.Write((short)Value); break;
                case VType.UInt16: w.Write((ushort)Value); break;
                case VType.Int32: w.Write((int)Value); break;
                case VType.UInt32: w.Write((uint)Value); break;
                case VType.Float: w.Write((float)Value); break;
                case VType.Float64: w.Write((double)Value); break;
                case VType.Int64: w.Write((long)Value); break;
                case VType.UInt64: w.Write((ulong)Value); break;
                case VType.String:
                case VType.FastName:
                case VType.FilePath:
                case VType.WideString:
                {
                    var b = Encoding.UTF8.GetBytes((string)Value ?? "");
                    w.Write((uint)b.Length);
                    w.Write(b);
                    break;
                }
                case VType.ByteArray:
                {
                    var b = (byte[])Value;
                    w.Write((uint)b.Length);
                    w.Write(b);
                    break;
                }
                case VType.KeyedArchive:
                {
                    using (var ms = new MemoryStream())
                    using (var bw = new BinaryWriter(ms))
                    {
                        ((KeyedArchive)Value).Save(bw);
                        bw.Flush();
                        var b = ms.ToArray();
                        w.Write((uint)b.Length);
                        w.Write(b);
                    }
                    break;
                }
                case VType.Array:
                {
                    var list = (List<Variant>)Value;
                    w.Write((uint)list.Count);
                    foreach (var e in list) e.Write(w);
                    break;
                }
                default:
                {
                    if (IsFloatArray)
                    {
                        foreach (var f in (float[])Value) w.Write(f);
                        break;
                    }
                    throw new InvalidDataException("Cannot write type " + Type);
                }
            }
        }

        public Variant Clone()
        {
            if (Value is KeyedArchive ka) return new Variant(Type, ka.Clone());
            if (Value is float[] fa) return new Variant(Type, (float[])fa.Clone());
            if (Value is byte[] ba) return new Variant(Type, (byte[])ba.Clone());
            if (Value is List<Variant> la) return new Variant(Type, la.Select(x => x.Clone()).ToList());
            return new Variant(Type, Value);
        }

        public override string ToString()
        {
            var ci = CultureInfo.InvariantCulture;
            if (Value == null) return "";
            if (Value is float[] f) return "(" + string.Join(", ", f.Select(x => x.ToString("0.#####", ci))) + ")";
            if (Value is byte[] b)
            {
                if (b.Length <= 8)
                    return "[" + b.Length + " bytes] " + BitConverter.ToString(b);
                return "[" + b.Length + " bytes]";
            }
            if (Value is KeyedArchive a) return "{" + a.Items.Count + " items}";
            if (Value is List<Variant> l) return "[" + l.Count + " items]";
            if (Value is float sf) return sf.ToString("0.#####", ci);
            if (Value is double d) return d.ToString("0.#####", ci);
            if (Value is bool bo) return bo ? "true" : "false";
            return Convert.ToString(Value, ci) ?? "";
        }
    }

    /// <summary>Equivalent of DAVA::KeyedArchive: string -> Variant dictionary. Reads versions 1, 2, 0x0102 (inherited) and 0xFF02 (empty).</summary>
    public sealed class KeyedArchive
    {
        public const ushort Version1 = 0x0001;
        public const ushort Version2 = 0x0002;
        public const ushort VersionInherit = 0x0102;
        public const ushort VersionEmpty = 0xFF02;

        public readonly Dictionary<string, Variant> Items = new Dictionary<string, Variant>(StringComparer.Ordinal);

        /// <summary>For a version 2 root archive: name -> id from its name table (kept so that saving reuses the same ids).</summary>
        public Dictionary<string, uint> StringIds;

        public bool Has(string key) { return Items.ContainsKey(key); }

        public Variant Get(string key)
        {
            Variant v;
            return Items.TryGetValue(key, out v) ? v : null;
        }

        public string GetString(string key, string def = "")
        {
            var v = Get(key);
            if (v == null) return def;
            return v.Value as string ?? def;
        }

        public long GetLong(string key, long def = 0)
        {
            var v = Get(key);
            if (v == null) return def;
            try
            {
                if (v.Value is string || v.Value is byte[] || v.Value is float[] || v.Value is KeyedArchive || v.Value is List<Variant>) return def;
                return Convert.ToInt64(v.Value, CultureInfo.InvariantCulture);
            }
            catch { return def; }
        }

        public int GetInt(string key, int def = 0) { return (int)GetLong(key, def); }
        public uint GetUInt(string key, uint def = 0) { return (uint)GetLong(key, def); }

        public KeyedArchive GetArchive(string key)
        {
            var v = Get(key);
            return v == null ? null : v.Value as KeyedArchive;
        }

        public List<Variant> GetArray(string key)
        {
            var v = Get(key);
            return v == null ? null : v.Value as List<Variant>;
        }

        public float[] GetFloats(string key)
        {
            var v = Get(key);
            return v == null ? null : v.Value as float[];
        }

        public void Set(string key, VType type, object value) { Items[key] = new Variant(type, value); }
        public void SetString(string key, string value) { Set(key, VType.String, value); }
        public void SetInt(string key, int value) { Set(key, VType.Int32, value); }
        public void SetUInt(string key, uint value) { Set(key, VType.UInt32, value); }
        public void SetArchive(string key, KeyedArchive value) { Set(key, VType.KeyedArchive, value); }

        /// <summary>Replace the value of a float array keeping its type.</summary>
        public void SetFloats(string key, float[] value)
        {
            var v = Get(key);
            if (v != null && v.IsFloatArray) v.Value = value;
        }

        // ---------- Reading ----------

        public static KeyedArchive Load(BinaryReader r, Dictionary<uint, string> parentTable = null)
        {
            var s = r.BaseStream;
            long start = s.Position;
            var h = r.ReadBytes(2);
            if (h.Length != 2) throw new EndOfStreamException("KeyedArchive: unexpected end of file");

            var a = new KeyedArchive();
            if (h[0] == (byte)'K' && h[1] == (byte)'A')
            {
                ushort ver = r.ReadUInt16();
                switch (ver)
                {
                    case Version1: ReadBodyV1(r, a); break;
                    case Version2: ReadBodyV2(r, a); break;
                    case VersionInherit: ReadBodyInherit(r, a, parentTable); break;
                    case VersionEmpty: break;
                    default:
                        throw new InvalidDataException("KeyedArchive: unknown version 0x" + ver.ToString("X4"));
                }
            }
            else
            {
                // the oldest format without a header: key/value pairs until the end of the stream
                if (start != 0) throw new InvalidDataException("KeyedArchive: invalid signature (KA expected)");
                s.Position = 0;
                while (s.Position < s.Length)
                {
                    var k = Variant.ReadTyped(r, (VType)r.ReadByte(), null);
                    var v = Variant.ReadTyped(r, (VType)r.ReadByte(), null);
                    a.Items[k.Value as string ?? ""] = v;
                }
            }
            return a;
        }

        private static void ReadBodyV1(BinaryReader r, KeyedArchive a)
        {
            uint count = r.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                var key = Variant.ReadTyped(r, (VType)r.ReadByte(), null);
                var val = Variant.ReadTyped(r, (VType)r.ReadByte(), null);
                a.Items[key.Value as string ?? ""] = val;
            }
        }

        private static void ReadBodyV2(BinaryReader r, KeyedArchive a)
        {
            uint n = r.ReadUInt32();
            long left = r.BaseStream.Length - r.BaseStream.Position;
            if (n > left) throw new InvalidDataException("KeyedArchive v2: invalid name count");

            var names = new string[n];
            for (uint i = 0; i < n; i++)
            {
                ushort len = r.ReadUInt16();
                names[i] = Encoding.UTF8.GetString(Variant.ReadExact(r, len));
            }

            var table = new Dictionary<uint, string>();
            a.StringIds = new Dictionary<string, uint>(StringComparer.Ordinal);
            for (uint i = 0; i < n; i++)
            {
                uint id = r.ReadUInt32();
                table[id] = names[i];
                a.StringIds[names[i]] = id;
            }

            ReadItems(r, a, table);
        }

        private static void ReadBodyInherit(BinaryReader r, KeyedArchive a, Dictionary<uint, string> parentTable)
        {
            if (parentTable == null)
                throw new InvalidDataException("KeyedArchive: inherited archive without a parent name table");
            ReadItems(r, a, parentTable);
        }

        private static void ReadItems(BinaryReader r, KeyedArchive a, Dictionary<uint, string> table)
        {
            uint count = r.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                uint kid = r.ReadUInt32();
                string key;
                if (!table.TryGetValue(kid, out key))
                    throw new InvalidDataException("Key with id " + kid + " not found in the name table");
                var t = (VType)r.ReadByte();
                a.Items[key] = Variant.ReadTyped(r, t, table);
            }
        }

        // ---------- Writing (v1) ----------

        public void Save(BinaryWriter w)
        {
            // the original saves keys in std::map order (ascending)
            var keys = Items.Keys.ToList();
            keys.Sort(string.CompareOrdinal);

            w.Write((byte)'K');
            w.Write((byte)'A');
            w.Write((ushort)1);
            w.Write((uint)keys.Count);
            foreach (var k in keys)
            {
                new Variant(VType.String, k).Write(w);
                Items[k].Write(w);
            }
        }

        public KeyedArchive Clone()
        {
            var c = new KeyedArchive();
            foreach (var kv in Items) c.Items[kv.Key] = kv.Value.Clone();
            return c;
        }
    }
}

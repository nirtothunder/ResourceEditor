using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ResourceEditor.Core
{
    public sealed class DataNodeInfo
    {
        public KeyedArchive Archive;
        public long FilePos;
        public string ClassName { get { return Archive.GetString("##name"); } }
    }

    /// <summary>
    /// Scene in SceneFileV2 format ("SFV2", .sc2). Supported:
    ///  - new format (versions 50+): after the header a single KeyedArchive v2 with #dataNodes / #hierarchy / #sceneComponents;
    ///  - classic format (versions 9..24): data nodes and the hierarchy are separate archives.
    /// Detected automatically from the content after the descriptor.
    /// Saving is supported only for the classic format.
    /// </summary>
    public sealed class Sc2Scene
    {
        public const int CurrentLegacyVersion = 24;
        public const int MinimalVersion = 9;

        public string Path;
        public int Version;
        public bool IsV2;              // new format (a single KA v2 body)
        public KeyedArchive Tags;
        public uint FileType;
        public readonly List<DataNodeInfo> DataNodes = new List<DataNodeInfo>();
        public KeyedArchive GlobalMaterial;
        public KeyedArchive SceneComponents;
        public readonly List<EntityNode> Roots = new List<EntityNode>();

        /// <summary>Original body of a new-format scene (unknown keys are preserved when saving).</summary>
        public KeyedArchive V2Body;

        private byte[] _prefix = new byte[0];
        private byte[] _tail = new byte[0];

        public IEnumerable<EntityNode> AllEntities()
        {
            foreach (var r in Roots)
            {
                yield return r;
                foreach (var d in r.Descendants()) yield return d;
            }
        }

        /// <summary>Materials (NMaterial) by id.</summary>
        public Dictionary<ulong, KeyedArchive> BuildMaterialIndex()
        {
            var res = new Dictionary<ulong, KeyedArchive>();
            foreach (var d in DataNodes)
            {
                if (!string.Equals(d.ClassName, "NMaterial", StringComparison.OrdinalIgnoreCase)) continue;
                ulong id = EntityNode.IdToULong(d.Archive.Get("#id"));
                res[id] = d.Archive;
            }
            return res;
        }

        // ---------- Creation ----------

        public static Sc2Scene CreateEmpty()
        {
            var s = new Sc2Scene();
            s.Version = CurrentLegacyVersion;
            s.Tags = new KeyedArchive();
            s.FileType = 0;

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(new byte[] { (byte)'S', (byte)'F', (byte)'V', (byte)'2' });
                w.Write(s.Version);
                w.Write(0); // nodeCount (fixed on save)
                s.Tags.Save(w);
                w.Write((uint)4); // descriptor.size
                w.Write(s.FileType);
                w.Write(0); // dataNodeCount
                w.Flush();
                s._prefix = ms.ToArray();
            }
            return s;
        }

        // ---------- Loading ----------

        public static Sc2Scene Load(string path)
        {
            byte[] data = Dvpl.ReadAll(path);

            if (data.Length > 0 && data.Length < 300 && System.Text.Encoding.ASCII.GetString(data).StartsWith("version https://git-lfs"))
                throw new InvalidDataException("This is not a scene but a Git LFS pointer. Download the real file (git lfs pull).");

            var s = new Sc2Scene();
            s.Path = path;

            using (var ms = new MemoryStream(data, false))
            using (var r = new BinaryReader(ms))
            {
                var sig = r.ReadBytes(4);
                if (sig.Length != 4 || sig[0] != 'S' || sig[1] != 'F' || sig[2] != 'V' || sig[3] != '2')
                    throw new InvalidDataException("Invalid file signature (SFV2 expected).");

                s.Version = r.ReadInt32();
                int nodeCount = r.ReadInt32();

                if (s.Version < MinimalVersion)
                    throw new InvalidDataException("Scene version " + s.Version + " is too old (minimum " + MinimalVersion + ").");

                s.Tags = new KeyedArchive();
                if (s.Version >= 14) s.Tags = KeyedArchive.Load(r);

                if (s.Version >= 10)
                {
                    uint size = r.ReadUInt32();
                    s.FileType = r.ReadUInt32();
                    if (size > 4) ms.Seek(size - 4, SeekOrigin.Current);
                }

                // New format: a "KA" archive with the scene body follows. Classic: an int32 data node count.
                bool newFormat = false;
                if (ms.Length - ms.Position >= 2)
                {
                    int b0 = data[ms.Position], b1 = data[ms.Position + 1];
                    newFormat = (b0 == 'K' && b1 == 'A');
                }

                if (newFormat)
                {
                    long bodyStart = ms.Position;
                    s._prefix = new byte[bodyStart];
                    Array.Copy(data, 0, s._prefix, 0, bodyStart);
                    LoadV2Body(r, s);
                }
                else
                {
                    LoadLegacyBody(ms, r, s, data, nodeCount);
                }
            }
            return s;
        }

        private static void LoadV2Body(BinaryReader r, Sc2Scene s)
        {
            s.IsV2 = true;
            var body = KeyedArchive.Load(r);
            s.V2Body = body;

            var dn = body.GetArray("#dataNodes");
            if (dn != null)
            {
                foreach (var v in dn)
                {
                    var a = v.Value as KeyedArchive;
                    if (a != null) s.DataNodes.Add(new DataNodeInfo { Archive = a, FilePos = 0 });
                }
            }

            var h = body.GetArray("#hierarchy");
            if (h != null)
            {
                foreach (var v in h)
                {
                    var a = v.Value as KeyedArchive;
                    if (a != null) s.Roots.Add(EntityNode.FromArchive(a, null));
                }
            }

            s.SceneComponents = body.GetArchive("#sceneComponents");
        }

        private static void LoadLegacyBody(MemoryStream ms, BinaryReader r, Sc2Scene s, byte[] data, int nodeCount)
        {
            if (s.Version >= 2)
            {
                int dataNodeCount = r.ReadInt32();
                for (int i = 0; i < dataNodeCount; i++)
                {
                    long pos = ms.Position;
                    var a = KeyedArchive.Load(r);
                    s.DataNodes.Add(new DataNodeInfo { Archive = a, FilePos = pos });
                }

                if (nodeCount > 0)
                {
                    long pos = ms.Position;
                    var a = KeyedArchive.Load(r);
                    if (a.GetString("##name") == "GlobalMaterial")
                    {
                        s.GlobalMaterial = a;
                        nodeCount--;
                    }
                    else
                    {
                        ms.Position = pos;
                    }
                }
            }

            long hierarchyStart = ms.Position;
            s._prefix = new byte[hierarchyStart];
            Array.Copy(data, 0, s._prefix, 0, hierarchyStart);

            for (int i = 0; i < nodeCount; i++)
                s.Roots.Add(ReadNode(r, null));

            long hierarchyEnd = ms.Position;
            s._tail = new byte[data.Length - hierarchyEnd];
            Array.Copy(data, hierarchyEnd, s._tail, 0, s._tail.Length);
        }

        private static EntityNode ReadNode(BinaryReader r, EntityNode parent)
        {
            var a = KeyedArchive.Load(r);
            var n = new EntityNode(a) { Parent = parent };
            int childCount = a.GetInt("#childrenCount", 0);
            for (int i = 0; i < childCount; i++)
                n.Children.Add(ReadNode(r, n));
            return n;
        }

        // ---------- Saving (classic format) ----------

        /// <summary>Serializes the scene. versionOverride (optional) replaces the version number in the file header.</summary>
        public byte[] Serialize(int? versionOverride = null)
        {
            if (IsV2) return SerializeV2(versionOverride);

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                var prefix = (byte[])_prefix.Clone();
                if (versionOverride.HasValue && prefix.Length >= 8)
                    Array.Copy(BitConverter.GetBytes(versionOverride.Value), 0, prefix, 4, 4);
                int header = Roots.Count + (GlobalMaterial != null ? 1 : 0);
                var hb = BitConverter.GetBytes(header);
                Array.Copy(hb, 0, prefix, 8, 4);
                w.Write(prefix);

                foreach (var r in Roots) WriteNode(w, r);

                w.Write(_tail);
                w.Flush();
                return ms.ToArray();
            }
        }

        private byte[] SerializeV2(int? versionOverride)
        {
            var body = V2Body ?? new KeyedArchive();

            var dn = new List<Variant>();
            foreach (var d in DataNodes) dn.Add(new Variant(VType.KeyedArchive, d.Archive));
            body.Items["#dataNodes"] = new Variant(VType.Array, dn);

            var hier = new List<Variant>();
            foreach (var r in Roots) hier.Add(new Variant(VType.KeyedArchive, SyncHierarchy(r)));
            body.Items["#hierarchy"] = new Variant(VType.Array, hier);

            var prefix = (byte[])_prefix.Clone();
            if (versionOverride.HasValue && prefix.Length >= 8)
                Array.Copy(BitConverter.GetBytes(versionOverride.Value), 0, prefix, 4, 4);

            byte[] bodyBytes = KeyedArchiveV2Writer.WriteRoot(body, body.StringIds);
            var res = new byte[prefix.Length + bodyBytes.Length];
            Array.Copy(prefix, 0, res, 0, prefix.Length);
            Array.Copy(bodyBytes, 0, res, prefix.Length, bodyBytes.Length);
            return res;
        }

        private static KeyedArchive SyncHierarchy(EntityNode n)
        {
            if (n.Children.Count > 0)
            {
                var list = new List<Variant>();
                foreach (var c in n.Children) list.Add(new Variant(VType.KeyedArchive, SyncHierarchy(c)));
                n.Archive.Items["#hierarchy"] = new Variant(VType.Array, list);
            }
            else
            {
                n.Archive.Items.Remove("#hierarchy");
            }
            return n.Archive;
        }

        private static void WriteNode(BinaryWriter w, EntityNode n)
        {
            n.Archive.SetInt("#childrenCount", n.Children.Count);
            n.Archive.Save(w);
            foreach (var c in n.Children) WriteNode(w, c);
        }

        public void Save(string path, int? versionOverride = null, bool keepPath = false)
        {
            byte[] bytes = Serialize(versionOverride);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            if (!keepPath) Path = path;
        }
    }
}

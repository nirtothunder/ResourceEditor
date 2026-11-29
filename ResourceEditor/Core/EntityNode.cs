using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Scene hierarchy node (Entity / LandscapeNode / Camera / LightNode ...).</summary>
    public sealed class EntityNode
    {
        public KeyedArchive Archive;
        public EntityNode Parent;

        /// <summary>Resources of an imported scene (set on the group node of an import; children inherit).</summary>
        public SceneAssets Assets;

        /// <summary>Baked animation transform (AnimationComponent): world = AnimOverride * local * parentWorld.</summary>
        public Matrix3D? AnimOverride;

        public SceneAssets FindAssets()
        {
            for (var n = this; n != null; n = n.Parent)
                if (n.Assets != null) return n.Assets;
            return null;
        }

        public IEnumerable<EntityNode> SelfAndDescendants()
        {
            yield return this;
            foreach (var d in Descendants()) yield return d;
        }
        public readonly List<EntityNode> Children = new List<EntityNode>();

        public EntityNode(KeyedArchive archive)
        {
            Archive = archive;
        }

        public string ClassName { get { return Archive.GetString("##name"); } }

        public string Name
        {
            get { return Archive.GetString("name"); }
            set { Archive.SetString("name", value ?? ""); }
        }

        public uint Id { get { return Archive.GetUInt("id"); } }
        public uint Flags { get { return Archive.GetUInt("flags", 2); } }

        public string DisplayName
        {
            get
            {
                string n = string.IsNullOrEmpty(Name) ? "(unnamed)" : Name;
                string c = ClassName;
                if (!string.IsNullOrEmpty(c) && c != "SceneNode") n += "   [" + c + "]";
                return n;
            }
        }

        /// <summary>v2 node: the children are stored in the "#hierarchy" array of the archive itself.</summary>
        public static EntityNode FromArchive(KeyedArchive a, EntityNode parent)
        {
            var n = new EntityNode(a) { Parent = parent };
            var list = a.GetArray("#hierarchy");
            if (list != null)
            {
                foreach (var v in list)
                {
                    var ca = v.Value as KeyedArchive;
                    if (ca != null) n.Children.Add(FromArchive(ca, n));
                }
            }
            return n;
        }

        private static KeyedArchive NewTransformComponent()
        {
            var tc = new KeyedArchive();
            tc.SetString("comp.typename", "TransformComponent");
            tc.Set("tc.localTranslation", VType.Vector3, new float[] { 0, 0, 0 });
            tc.Set("tc.localScale", VType.Vector3, new float[] { 1, 1, 1 });
            tc.Set("tc.localRotation", VType.Vector4, new float[] { 0, 0, 0, 1 });
            tc.Set("tc.worldTranslation", VType.Vector3, new float[] { 0, 0, 0 });
            tc.Set("tc.worldScale", VType.Vector3, new float[] { 1, 1, 1 });
            tc.Set("tc.worldRotation", VType.Vector4, new float[] { 0, 0, 0, 1 });
            return tc;
        }

        private static EntityNode NewEntity(string name, bool newFormat, params KeyedArchive[] components)
        {
            var a = new KeyedArchive();
            a.SetString("##name", "Entity");
            a.SetString("name", name);
            a.SetUInt("id", 0);
            if (newFormat)
            {
                a.SetUInt("flags", 0);
                a.Set("visibility", VType.UInt64, 0UL);
            }
            else
            {
                a.SetUInt("flags", 2); // NODE_VISIBLE
            }

            var comps = new KeyedArchive();
            comps.SetUInt("count", (uint)(components.Length + 1));
            for (int i = 0; i < components.Length; i++) comps.SetArchive(i.ToString("D4"), components[i]);
            comps.SetArchive(components.Length.ToString("D4"), NewTransformComponent());
            a.SetArchive("components", comps);
            return new EntityNode(a);
        }

        public static EntityNode CreateEmpty(string name, bool newFormat = true)
        {
            return NewEntity(name, newFormat);
        }

        public static readonly string[] LightTypeNames = { "Directional", "Spot", "Point", "Sky", "Ambient" };

        /// <summary>New light entity. type: 0 directional, 1 spot, 2 point, 3 sky, 4 ambient.</summary>
        public static EntityNode CreateLight(int type, string name, bool newFormat = true)
        {
            var lc = new KeyedArchive();
            lc.SetString("comp.typename", "LightComponent");
            var light = new KeyedArchive();
            light.SetString("##name", "Light");
            light.Set("ambColor.a", VType.Float, 1f);
            light.Set("ambColor.b", VType.Float, 0.5f);
            light.Set("ambColor.g", VType.Float, 0.5f);
            light.Set("ambColor.r", VType.Float, 0.5f);
            light.Set("color.a", VType.Float, 1f);
            light.Set("color.b", VType.Float, 1f);
            light.Set("color.g", VType.Float, 1f);
            light.Set("color.r", VType.Float, 1f);
            light.Set("falloffExponent", VType.Float, 4f);
            light.Set("flags", VType.UInt32, 1u);
            // game units: point lights use 4*PI / distance^falloff, so they need hundreds; a directional light is about 3
            light.Set("intensity", VType.Float, type == 2 || type == 1 ? 800f : (type == 0 ? 3f : 1f));
            light.Set("radius", VType.Float, type == 2 || type == 1 ? 15f : 8f);
            light.Set("type", VType.Int32, type);
            lc.SetArchive("lc.light", light);
            return NewEntity(name, newFormat, lc);
        }

        public static EntityNode CreateCamera(string name, bool newFormat = true)
        {
            var cc = new KeyedArchive();
            cc.SetString("comp.typename", "CameraComponent");
            var cam = new KeyedArchive();
            cam.SetString("##name", "Camera");
            Func<float, float, float, byte[]> v3 = (x, y, z) =>
            {
                var b = new byte[12];
                Buffer.BlockCopy(BitConverter.GetBytes(x), 0, b, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(y), 0, b, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(z), 0, b, 8, 4);
                return b;
            };
            cam.Set("cam.direction", VType.ByteArray, v3(0, 1, 0));
            cam.Set("cam.fov", VType.Float, 70f);
            cam.Set("cam.isOrtho", VType.Boolean, false);
            cam.Set("cam.left", VType.ByteArray, v3(-1, 0, 0));
            cam.Set("cam.orthoWidth", VType.Float, 35f);
            cam.Set("cam.position", VType.ByteArray, v3(0, 0, 0));
            cam.Set("cam.projMatrixOffset", VType.Vector2, new float[] { 0, 0 });
            cam.Set("cam.roll", VType.ByteArray, BitConverter.GetBytes(0f));
            cam.Set("cam.target", VType.ByteArray, v3(0, 10, 0));
            cam.Set("cam.up", VType.ByteArray, v3(0, 0, 1));
            cam.Set("cam.zfar", VType.Float, 5000f);
            cam.Set("cam.znear", VType.Float, 1f);
            cc.SetArchive("cc.camera", cam);
            cc.Set("cc.fov", VType.Float, 70f);
            cc.Set("cc.isOrtho", VType.Boolean, false);
            cc.Set("cc.left", VType.Vector3, new float[] { -1, 0, 0 });
            cc.Set("cc.link", VType.Boolean, true);
            cc.Set("cc.orthoWidth", VType.Float, 35f);
            cc.Set("cc.projMatrixOffset", VType.Vector2, new float[] { 0, 0 });
            cc.Set("cc.targetDistance", VType.Float, 10f);
            cc.Set("cc.up", VType.Vector3, new float[] { 0, 0, 1 });
            cc.Set("cc.update", VType.Boolean, false);
            cc.Set("cc.zfar", VType.Float, 5000f);
            cc.Set("cc.znear", VType.Float, 1f);
            return NewEntity(name, newFormat, cc);
        }

        // ---------- generic local transform (translation / rotation / scale) ----------

        public TRS GetLocalTRS()
        {
            var tc = FindTransform();
            if (tc == null) return new TRS();
            var lm = tc.GetFloats("tc.localMatrix");
            if (lm != null && lm.Length == 16) return MathUtil.Decompose(GetLocalMatrix());

            var r = new TRS();
            var t = tc.GetFloats("tc.localTranslation");
            var q = tc.GetFloats("tc.localRotation");
            var sc = tc.GetFloats("tc.localScale");
            if (t != null && t.Length >= 3) r.T = new double[] { t[0], t[1], t[2] };
            if (q != null && q.Length >= 4) r.Q = new double[] { q[0], q[1], q[2], q[3] };
            if (sc != null && sc.Length >= 3) r.S = new double[] { sc[0], sc[1], sc[2] };
            return r;
        }

        /// <summary>Sets the local transform and refreshes the stored world transform of this node and its descendants.</summary>
        public void SetLocalTRS(TRS t)
        {
            var tc = FindTransform();
            if (tc == null) return;

            var lm = tc.GetFloats("tc.localMatrix");
            if (lm != null && lm.Length == 16)
            {
                Matrix3D m = MathUtil.Compose(t);
                var f = new float[]
                {
                    (float)m.M11, (float)m.M12, (float)m.M13, (float)m.M14, (float)m.M21, (float)m.M22, (float)m.M23, (float)m.M24,
                    (float)m.M31, (float)m.M32, (float)m.M33, (float)m.M34, (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, (float)m.M44
                };
                tc.SetFloats("tc.localMatrix", f);
            }
            else
            {
                tc.Set("tc.localTranslation", VType.Vector3, new float[] { (float)t.T[0], (float)t.T[1], (float)t.T[2] });
                tc.Set("tc.localScale", VType.Vector3, new float[] { (float)t.S[0], (float)t.S[1], (float)t.S[2] });
                tc.Set("tc.localRotation", VType.Vector4, new float[] { (float)t.Q[0], (float)t.Q[1], (float)t.Q[2], (float)t.Q[3] });
            }
            UpdateWorldKeys();
        }

        /// <summary>World matrix without any animation override (used for the values stored in the file).</summary>
        public Matrix3D StaticWorldMatrix()
        {
            Matrix3D m = GetLocalMatrix();
            if (Parent != null) m = m * Parent.StaticWorldMatrix();
            return m;
        }

        public void UpdateWorldKeys()
        {
            foreach (var n in SelfAndDescendants())
            {
                var tc = n.FindTransform();
                if (tc == null) continue;
                Matrix3D w = n.StaticWorldMatrix();

                if (tc.GetFloats("tc.worldMatrix") != null)
                {
                    tc.SetFloats("tc.worldMatrix", new float[]
                    {
                        (float)w.M11, (float)w.M12, (float)w.M13, (float)w.M14, (float)w.M21, (float)w.M22, (float)w.M23, (float)w.M24,
                        (float)w.M31, (float)w.M32, (float)w.M33, (float)w.M34, (float)w.OffsetX, (float)w.OffsetY, (float)w.OffsetZ, (float)w.M44
                    });
                }
                else
                {
                    TRS d = MathUtil.Decompose(w);
                    tc.Set("tc.worldTranslation", VType.Vector3, new float[] { (float)d.T[0], (float)d.T[1], (float)d.T[2] });
                    tc.Set("tc.worldScale", VType.Vector3, new float[] { (float)d.S[0], (float)d.S[1], (float)d.S[2] });
                    tc.Set("tc.worldRotation", VType.Vector4, new float[] { (float)d.Q[0], (float)d.Q[1], (float)d.Q[2], (float)d.Q[3] });
                }
            }
        }

        public IEnumerable<EntityNode> Descendants()
        {
            foreach (var c in Children)
            {
                yield return c;
                foreach (var d in c.Descendants()) yield return d;
            }
        }

        // ---------- Components ----------

        public IEnumerable<KeyValuePair<string, KeyedArchive>> Components()
        {
            var comps = Archive.GetArchive("components");
            if (comps == null) yield break;
            uint count = comps.GetUInt("count");
            for (uint i = 0; i < count; i++)
            {
                string key = i.ToString("D4");
                var c = comps.GetArchive(key);
                if (c != null) yield return new KeyValuePair<string, KeyedArchive>(c.GetString("comp.typename", "?"), c);
            }
        }

        public KeyedArchive FindTransform()
        {
            foreach (var kv in Components())
                if (kv.Key == "TransformComponent") return kv.Value;
            return null;
        }

        public bool HasTransform { get { return FindTransform() != null; } }

        // ---------- Transform ----------

        private static Point3D P(float[] f)
        {
            return (f != null && f.Length >= 3) ? new Point3D(f[0], f[1], f[2]) : new Point3D(0, 0, 0);
        }

        public Point3D LocalTranslation
        {
            get
            {
                var tc = FindTransform();
                if (tc == null) return new Point3D(0, 0, 0);
                var m = tc.GetFloats("tc.localMatrix");
                if (m != null && m.Length >= 15) return new Point3D(m[12], m[13], m[14]);
                return P(tc.GetFloats("tc.localTranslation"));
            }
        }

        public Point3D WorldTranslation
        {
            get
            {
                Matrix3D m = ComputeWorldMatrix();
                return new Point3D(m.OffsetX, m.OffsetY, m.OffsetZ);
            }
        }

        public Vector3D LocalScale
        {
            get
            {
                var tc = FindTransform();
                var s = tc == null ? null : tc.GetFloats("tc.localScale");
                return (s != null && s.Length >= 3) ? new Vector3D(s[0], s[1], s[2]) : new Vector3D(1, 1, 1);
            }
        }

        /// <summary>Local matrix from the transform component (row vectors).</summary>
        public Matrix3D GetLocalMatrix()
        {
            var tc = FindTransform();
            if (tc == null) return Matrix3D.Identity;

            var lm = tc.GetFloats("tc.localMatrix");
            if (lm != null && lm.Length == 16)
            {
                return new Matrix3D(lm[0], lm[1], lm[2], lm[3], lm[4], lm[5], lm[6], lm[7],
                                    lm[8], lm[9], lm[10], lm[11], lm[12], lm[13], lm[14], lm[15]);
            }
            return FromTRS(tc.GetFloats("tc.localTranslation"), tc.GetFloats("tc.localScale"), tc.GetFloats("tc.localRotation"));
        }

        /// <summary>World matrix computed from the chain of local matrices (world = local * parentWorld).</summary>
        public Matrix3D ComputeWorldMatrix()
        {
            Matrix3D m = GetLocalMatrix();
            if (AnimOverride.HasValue) m = AnimOverride.Value * m;
            if (Parent != null) m = m * Parent.ComputeWorldMatrix();
            return m;
        }

        /// <summary>World matrix from the values stored in the file (row vectors, as in DAVA and WPF).</summary>
        public Matrix3D GetWorldMatrix()
        {
            var tc = FindTransform();
            if (tc == null) return Parent != null ? Parent.GetWorldMatrix() : Matrix3D.Identity;

            var wm = tc.GetFloats("tc.worldMatrix");
            if (wm != null && wm.Length == 16)
            {
                return new Matrix3D(wm[0], wm[1], wm[2], wm[3], wm[4], wm[5], wm[6], wm[7],
                                    wm[8], wm[9], wm[10], wm[11], wm[12], wm[13], wm[14], wm[15]);
            }
            return FromTRS(tc.GetFloats("tc.worldTranslation"), tc.GetFloats("tc.worldScale"), tc.GetFloats("tc.worldRotation"));
        }

        /// <summary>M = Scale * Rotation, translation in the last row (like TransformUtils::ToMatrix).</summary>
        public static Matrix3D FromTRS(float[] t, float[] s, float[] q)
        {
            double sx = 1, sy = 1, sz = 1;
            if (s != null && s.Length >= 3) { sx = s[0]; sy = s[1]; sz = s[2]; }
            double x = 0, y = 0, z = 0, w = 1;
            if (q != null && q.Length >= 4) { x = q[0]; y = q[1]; z = q[2]; w = q[3]; }

            double x2 = x + x, y2 = y + y, z2 = z + z;
            double xx = x * x2, xy = x * y2, xz = x * z2;
            double yy = y * y2, yz = y * z2, zz = z * z2;
            double wx = w * x2, wy = w * y2, wz = w * z2;

            double r00 = 1 - (yy + zz), r10 = xy - wz, r20 = xz + wy;
            double r01 = xy + wz, r11 = 1 - (xx + zz), r21 = yz - wx;
            double r02 = xz - wy, r12 = yz + wx, r22 = 1 - (xx + yy);

            double tx = 0, ty = 0, tz = 0;
            if (t != null && t.Length >= 3) { tx = t[0]; ty = t[1]; tz = t[2]; }

            return new Matrix3D(
                sx * r00, sx * r01, sx * r02, 0,
                sy * r10, sy * r11, sy * r12, 0,
                sz * r20, sz * r21, sz * r22, 0,
                tx, ty, tz, 1);
        }

        /// <summary>Move the local position; world positions of the node and its descendants shift by the same amount.</summary>
        public bool SetLocalTranslation(Point3D p)
        {
            var tc = FindTransform();
            if (tc == null) return false;

            Point3D old = LocalTranslation;
            var localDelta = new Vector3D(p.X - old.X, p.Y - old.Y, p.Z - old.Z);

            var lm = tc.GetFloats("tc.localMatrix");
            if (lm != null && lm.Length == 16)
            {
                lm[12] = (float)p.X; lm[13] = (float)p.Y; lm[14] = (float)p.Z;
            }
            else if (tc.Has("tc.localTranslation"))
            {
                tc.SetFloats("tc.localTranslation", new float[] { (float)p.X, (float)p.Y, (float)p.Z });
            }
            else
            {
                tc.Set("tc.localTranslation", VType.Vector3, new float[] { (float)p.X, (float)p.Y, (float)p.Z });
            }

            Vector3D worldDelta = localDelta;
            if (Parent != null)
            {
                Matrix3D pw = Parent.GetWorldMatrix();
                worldDelta = pw.Transform(localDelta);
            }
            ShiftWorld(worldDelta);
            return true;
        }

        private void ShiftWorld(Vector3D d)
        {
            var tc = FindTransform();
            if (tc != null)
            {
                var wm = tc.GetFloats("tc.worldMatrix");
                if (wm != null && wm.Length == 16)
                {
                    wm[12] += (float)d.X; wm[13] += (float)d.Y; wm[14] += (float)d.Z;
                }
                else
                {
                    var wt = tc.GetFloats("tc.worldTranslation");
                    if (wt != null && wt.Length >= 3)
                    {
                        tc.SetFloats("tc.worldTranslation", new float[] { wt[0] + (float)d.X, wt[1] + (float)d.Y, wt[2] + (float)d.Z });
                    }
                }
            }
            foreach (var c in Children) c.ShiftWorld(d);
        }

        // ---------- Geometry ----------

        public sealed class BatchInfo
        {
            public ulong DataSourceId;   // PolygonGroup id in .scg
            public ulong MaterialId;
            public int Lod;
            public int Switch;
            public int Index;
            public int[] Targets;   // joint palette of the batch (for skinned meshes), otherwise null
        }

        public static ulong IdToULong(Variant v)
        {
            if (v == null) return 0;
            var bs = v.Value as byte[];
            if (bs != null)
            {
                ulong r = 0;
                for (int i = 0; i < Math.Min(8, bs.Length); i++) r |= (ulong)bs[i] << (8 * i);
                return r;
            }
            try { return Convert.ToUInt64(v.Value); } catch { return 0; }
        }

        public IEnumerable<BatchInfo> RenderBatches()
        {
            foreach (var kv in Components())
            {
                if (kv.Key != "RenderComponent") continue;
                var ro = kv.Value.GetArchive("rc.renderObj");
                if (ro == null) continue;
                var batches = ro.GetArchive("ro.batches");
                if (batches == null) continue;

                var keys = new List<string>(batches.Items.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (var key in keys)
                {
                    var b = batches.GetArchive(key);
                    if (b == null || b.GetString("##name") != "RenderBatch") continue;

                    int idx;
                    if (!int.TryParse(key, out idx)) idx = 0;

                    var ds = b.Get("rb.datasource");
                    if (ds == null) continue;

                    int[] targets = null;
                    int tc = ro.GetInt("skinnedObject.batch" + idx + ".targetsCount", 0);
                    var td = ro.Get("skinnedObject.batch" + idx + ".targetsData");
                    var tb = td == null ? null : td.Value as byte[];
                    if (tc > 0 && tb != null && tb.Length >= tc * 4)
                    {
                        targets = new int[tc];
                        for (int ti = 0; ti < tc; ti++) targets[ti] = BitConverter.ToInt32(tb, ti * 4);
                    }

                    yield return new BatchInfo
                    {
                        DataSourceId = IdToULong(ds),
                        MaterialId = IdToULong(b.Get("rb.nmatname")),
                        Lod = ro.GetInt("rb" + idx + ".lodIndex", -1),
                        Switch = ro.GetInt("rb" + idx + ".switchIndex", -1),
                        Index = idx,
                        Targets = targets
                    };
                }
            }
        }

        public bool TryGetLandscape(out string hmap, out float[] bbox, out ulong matId)
        {
            hmap = null; bbox = null; matId = 0;
            foreach (var kv in Components())
            {
                if (kv.Key != "RenderComponent") continue;
                var ro = kv.Value.GetArchive("rc.renderObj");
                if (ro == null) continue;
                string h = ro.GetString("hmap");
                if (string.IsNullOrEmpty(h)) continue;

                hmap = h;
                matId = IdToULong(ro.Get("matname"));
                var bv = ro.Get("bbox");
                if (bv != null)
                {
                    var bs = bv.Value as byte[];
                    var fa = bv.Value as float[];
                    if (bs != null && bs.Length >= 24)
                    {
                        bbox = new float[6];
                        for (int i = 0; i < 6; i++) bbox[i] = BitConverter.ToSingle(bs, i * 4);
                    }
                    else if (fa != null && fa.Length >= 6) bbox = fa;
                }
                return true;
            }
            return false;
        }
    }
}

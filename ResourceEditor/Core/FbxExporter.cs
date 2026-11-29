using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Media3D;
using System.Xml.Linq;
using System.Globalization;

namespace ResourceEditor.Core
{
    public sealed class FbxExportOptions
    {
        public double Scale = 1.0;
        public bool YUp = true;
        public bool VehicleOrigins = true;
        public bool IncludeSkeleton = true;
        public bool IncludeAnimations = true;
        public bool AllClips = true;
        public int LodFilter = 0;
        public string VehicleXml;
    }

    /// <summary>
    /// Binary FBX 7.4 export without materials: meshes (with normals and UVs), optional skeleton + skin + animation stacks,
    /// and optional vehicle origins (hull / turret / gun / wheel pivots placed like in the Blender add-on).
    /// </summary>
    public static class FbxExporter
    {
        private sealed class Item
        {
            public EntityNode E;
            public string Name;
            public string Low;
            public PolygonGroupData Pg;
            public int[] Targets;
            public Matrix3D World;
            public AnimPlayer Player;
            public bool Skinned;
            public Point3D[] WPos;       // world positions (static items)
            public Vector3D[] WNrm;
            public Point3D Pivot;
        }

        private sealed class Ctx
        {
            public FbxExportOptions O;
            public List<FbxNode> Objects = new List<FbxNode>();
            public List<FbxNode> Conns = new List<FbxNode>();
            public Dictionary<string, int> Counts = new Dictionary<string, int>();
            public long NextId = 1000000;
            public Matrix3D C, Cinv;
        }

        private static string ObjName(string name, string cls)
        {
            return name + "\0\u0001" + cls;
        }

        private static long NewId(Ctx c, string cls)
        {
            int n;
            c.Counts.TryGetValue(cls, out n);
            c.Counts[cls] = n + 1;
            return c.NextId++;
        }

        private static FbxNode P(string name, string type, string label, string flags, params object[] vals)
        {
            var n = new FbxNode("P", name, type, label, flags);
            n.Props.AddRange(vals);
            return n;
        }

        private static void Conn(Ctx c, long child, long parent)
        {
            c.Conns.Add(new FbxNode("C", "OO", child, parent));
        }

        private static void ConnP(Ctx c, long child, long parent, string prop)
        {
            c.Conns.Add(new FbxNode("C", "OP", child, parent, prop));
        }

        // ---------- coordinate conversion ----------

        private static Matrix3D Conv(Ctx c, Matrix3D m)
        {
            Matrix3D r = c.O.YUp ? c.Cinv * m * c.C : m;
            r.OffsetX *= c.O.Scale; r.OffsetY *= c.O.Scale; r.OffsetZ *= c.O.Scale;
            return r;
        }

        private static Point3D CP(Ctx c, Point3D p)
        {
            double s = c.O.Scale;
            return c.O.YUp ? new Point3D(p.X * s, p.Z * s, -p.Y * s) : new Point3D(p.X * s, p.Y * s, p.Z * s);
        }

        private static Vector3D CV(Ctx c, Vector3D v)
        {
            return c.O.YUp ? new Vector3D(v.X, v.Z, -v.Y) : v;
        }

        private static double[] MatArray(Matrix3D m)
        {
            return new[]
            {
                m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.OffsetX, m.OffsetY, m.OffsetZ, m.M44
            };
        }

        private static FbxNode Props70(Ctx c, TRS t)
        {
            var eu = MathUtil.EulerFromQuat(t.Q);
            var p = new FbxNode("Properties70");
            p.Add(P("InheritType", "enum", "", "", 1));
            p.Add(P("Lcl Translation", "Lcl Translation", "", "A", t.T[0], t.T[1], t.T[2]));
            p.Add(P("Lcl Rotation", "Lcl Rotation", "", "A", eu[0], eu[1], eu[2]));
            p.Add(P("Lcl Scaling", "Lcl Scaling", "", "A", t.S[0], t.S[1], t.S[2]));
            return p;
        }

        // ---------- vehicle origins (rules of the Blender add-on) ----------

        private static List<Point3D> ParseTurretPositions(string xmlPath)
        {
            var res = new List<Point3D>();
            if (string.IsNullOrEmpty(xmlPath) || !File.Exists(xmlPath)) return res;
            try
            {
                using (var ms = new MemoryStream(Dvpl.ReadAll(xmlPath), false))
                {
                    var doc = XDocument.Load(ms);
                    var tp = doc.Root == null ? null : doc.Root.Element("hull");
                    tp = tp == null ? null : tp.Element("turretPositions");
                    if (tp == null) return res;
                    foreach (var t in tp.Elements())
                    {
                        var parts = t.Value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 3) continue;
                        double x, y, z;
                        if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                            res.Add(new Point3D(x, z, y));      // dava_to_blender: (x, z, y)
                    }
                }
            }
            catch (Exception) { }
            return res;
        }

        private static Point3D TurretPivot(Item it)
        {
            double zmin = it.WPos.Min(p => p.Z), zmax = it.WPos.Max(p => p.Z);
            double th = zmin + (zmax - zmin) * 0.1;
            var low = it.WPos.Where(p => p.Z <= th).ToList();
            if (low.Count == 0) low = it.WPos.ToList();
            return new Point3D(low.Average(p => p.X), low.Average(p => p.Y), zmin);
        }

        private static Point3D GunPivot(Item it)
        {
            double ymin = it.WPos.Min(p => p.Y), ymax = it.WPos.Max(p => p.Y);
            double th = ymin + (ymax - ymin) * 0.15;
            var back = it.WPos.Where(p => p.Y <= th).ToList();
            if (back.Count == 0) back = it.WPos.ToList();
            return new Point3D(back.Average(p => p.X), back.Average(p => p.Y), back.Average(p => p.Z));
        }

        private static void ApplyVehiclePivots(List<Item> items, string xmlPath)
        {
            var xml = ParseTurretPositions(xmlPath);

            // hull
            Point3D? hullPivot = null;
            var hull = items.FirstOrDefault(i => i.Low == "hull");
            if (hull != null)
            {
                double minX = hull.WPos.Min(p => p.X), maxX = hull.WPos.Max(p => p.X);
                double minY = hull.WPos.Min(p => p.Y), maxY = hull.WPos.Max(p => p.Y);
                hullPivot = new Point3D((minX + maxX) / 2, (minY + maxY) / 2, hull.WPos.Min(p => p.Z));
                hull.Pivot = hullPivot.Value;
            }
            if (hullPivot.HasValue)
                foreach (var it in items)
                    if (it.Low.StartsWith("hull_")) it.Pivot = hullPivot.Value;

            // turrets
            Func<Item, bool> isTurret = i => i.Low.StartsWith("turret_");
            var normal = items.Where(i => isTurret(i) && !i.Low.Contains("nc") && !i.Low.Contains("hide")).OrderBy(i => i.Low, StringComparer.Ordinal).ToList();
            var nc = items.Where(i => isTurret(i) && i.Low.Contains("nc") && !i.Low.Contains("hide")).OrderBy(i => i.Low, StringComparer.Ordinal).ToList();
            var hide = items.Where(i => isTurret(i) && i.Low.Contains("hide")).OrderBy(i => i.Low, StringComparer.Ordinal).ToList();

            var turretPivots = new Dictionary<string, Point3D>();
            for (int i = 0; i < normal.Count; i++)
            {
                normal[i].Pivot = i < xml.Count ? xml[i] : TurretPivot(normal[i]);
                turretPivots[normal[i].Low] = normal[i].Pivot;
            }
            for (int i = 0; i < nc.Count; i++)
                nc[i].Pivot = i < xml.Count ? xml[i] : TurretPivot(nc[i]);
            for (int i = 0; i < hide.Count; i++)
            {
                string b = hide[i].Low.Replace("_hide_elements", "").Replace("_hide", "");
                Point3D? found = null;
                foreach (var kv in turretPivots)
                    if (kv.Key.Contains(b) || b.Contains(kv.Key)) { found = kv.Value; break; }
                if (found.HasValue) hide[i].Pivot = found.Value;
                else if (i < xml.Count) hide[i].Pivot = xml[i];
                else if (turretPivots.Count > 0) hide[i].Pivot = turretPivots.Values.First();
                else hide[i].Pivot = TurretPivot(hide[i]);
            }

            // guns and masks
            var guns = items.Where(i => i.Low.StartsWith("gun_") && !i.Low.Contains("mask")).ToList();
            foreach (var g in guns) g.Pivot = GunPivot(g);
            foreach (var m in items.Where(i => i.Low.StartsWith("gun_") && i.Low.Contains("mask")))
            {
                string b = m.Low.Replace("_mask", "");
                string bs = b.Replace("gun_", "");
                foreach (var g in guns)
                {
                    string gs = g.Low.Replace("gun_", "");
                    if (g.Low == b || gs.Contains(bs) || bs.Contains(gs)) { m.Pivot = GunPivot(m); break; }
                }
            }

            // wheels: origin = center of the vertices
            foreach (var w in items.Where(i => i.Low.StartsWith("chassis_wheel") || i.Low.StartsWith("wheel")))
                w.Pivot = new Point3D(w.WPos.Average(p => p.X), w.WPos.Average(p => p.Y), w.WPos.Average(p => p.Z));
        }

        // ---------- main ----------

        public static string Export(string path, Sc2Scene scene, Func<EntityNode, GeometryStore> geoFor,
            Func<EntityNode, bool> isHidden, IList<AnimPlayer> players, FbxExportOptions o)
        {
            var c = new Ctx { O = o };
            c.C = new Matrix3D(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
            c.Cinv = new Matrix3D(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1);

            // 1) collect mesh items
            var items = new List<Item>();
            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in scene.AllEntities())
            {
                if (isHidden != null && isHidden(e)) continue;
                var geo = geoFor(e);
                if (geo == null) continue;
                AnimPlayer pl = players == null ? null : players.FirstOrDefault(p => p.Entity == e && !p.Hidden && p.Rig != null);
                Matrix3D world = e.StaticWorldMatrix();

                foreach (var b in e.RenderBatches())
                {
                    if (o.LodFilter >= 0 && !(b.Lod == -1 || b.Lod == o.LodFilter)) continue;
                    if (o.LodFilter >= 0 && !(b.Switch == -1 || b.Switch == 0)) continue;
                    var pg = geo.Get(b.DataSourceId);
                    if (pg == null || pg.Positions == null || pg.Triangles.Length == 0) continue;

                    string nm = string.IsNullOrEmpty(e.Name) ? "object" : e.Name;
                    int cnt;
                    names.TryGetValue(nm, out cnt);
                    names[nm] = cnt + 1;
                    string unique = cnt == 0 ? nm : nm + "_" + cnt;

                    var it = new Item
                    {
                        E = e, Name = unique, Low = nm.ToLowerInvariant(), Pg = pg, Targets = b.Targets, World = world, Player = pl,
                        Skinned = o.IncludeSkeleton && pl != null && b.Targets != null && (pg.JointIdx != null || pg.Zones != null)
                    };
                    items.Add(it);
                }
            }
            if (items.Count == 0) throw new InvalidOperationException("Nothing to export: no geometry (.scg) is loaded.");

            // 2) static items: world positions and pivots
            var statics = items.Where(i => !i.Skinned).ToList();
            foreach (var it in statics)
            {
                it.WPos = it.Pg.Positions.Select(p => it.World.Transform(p)).ToArray();
                it.WNrm = it.Pg.Normals == null ? null : it.Pg.Normals.Select(n =>
                {
                    var v = it.World.Transform(n);
                    if (v.Length > 1e-9) v.Normalize();
                    return v;
                }).ToArray();
                it.Pivot = new Point3D(it.World.OffsetX, it.World.OffsetY, it.World.OffsetZ);
            }
            if (o.VehicleOrigins && statics.Count > 0) ApplyVehiclePivots(statics, o.VehicleXml);

            // 3) skeletons
            var skeletons = new Dictionary<AnimPlayer, Skel>();
            foreach (var it in items.Where(i => i.Skinned))
            {
                if (!skeletons.ContainsKey(it.Player)) skeletons[it.Player] = BuildSkeleton(c, it.Player, it.World);
            }

            // 4) meshes
            foreach (var it in items)
            {
                if (it.Skinned) AddSkinnedMesh(c, it, skeletons[it.Player]);
                else AddStaticMesh(c, it);
            }

            // 5) animations
            if (o.IncludeAnimations)
            {
                foreach (var kv in skeletons) AddAnimations(c, kv.Key, kv.Value, o);
            }

            // 6) document
            var top = new List<FbxNode>();
            var hdr = new FbxNode("FBXHeaderExtension");
            hdr.Add(new FbxNode("FBXHeaderVersion", 1003));
            hdr.Add(new FbxNode("FBXVersion", 7400));
            hdr.Add(new FbxNode("EncryptionType", 0));
            hdr.Add(new FbxNode("Creator", "Resource Editor"));
            top.Add(hdr);
            top.Add(new FbxNode("FileId", new byte[] { 0x28, 0xB3, 0x2A, 0xEB, 0xB6, 0x24, 0xCC, 0xC2, 0xBF, 0xC8, 0xB0, 0x2A, 0xA9, 0x2B, 0xFC, 0xF1 }));
            top.Add(new FbxNode("CreationTime", "1970-01-01 10:00:00:000"));
            top.Add(new FbxNode("Creator", "Resource Editor"));

            var gs = new FbxNode("GlobalSettings");
            gs.Add(new FbxNode("Version", 1000));
            var gp = gs.Add(new FbxNode("Properties70"));
            gp.Add(P("UpAxis", "int", "Integer", "", o.YUp ? 1 : 2));
            gp.Add(P("UpAxisSign", "int", "Integer", "", 1));
            gp.Add(P("FrontAxis", "int", "Integer", "", o.YUp ? 2 : 1));
            gp.Add(P("FrontAxisSign", "int", "Integer", "", o.YUp ? 1 : -1));
            gp.Add(P("CoordAxis", "int", "Integer", "", 0));
            gp.Add(P("CoordAxisSign", "int", "Integer", "", 1));
            gp.Add(P("OriginalUpAxis", "int", "Integer", "", -1));
            gp.Add(P("OriginalUpAxisSign", "int", "Integer", "", 1));
            // the FBX unit factor is "centimeters per unit": the scene is in meters, so with Scale = 1 it is 100
            gp.Add(P("UnitScaleFactor", "double", "Number", "", 100.0 / o.Scale));
            gp.Add(P("OriginalUnitScaleFactor", "double", "Number", "", 100.0 / o.Scale));
            top.Add(gs);

            var docs = new FbxNode("Documents");
            docs.Add(new FbxNode("Count", 1));
            var doc = docs.Add(new FbxNode("Document", 1000000000L, "Scene", "Scene"));
            doc.Add(new FbxNode("Properties70")).Add(P("SourceObject", "object", "", ""));
            doc.Add(new FbxNode("RootNode", 0L));
            top.Add(docs);
            top.Add(new FbxNode("References"));

            var defs = new FbxNode("Definitions");
            defs.Add(new FbxNode("Version", 100));
            int total = 1;
            foreach (var kv in c.Counts) total += kv.Value;
            defs.Add(new FbxNode("Count", total));
            var gso = defs.Add(new FbxNode("ObjectType", "GlobalSettings"));
            gso.Add(new FbxNode("Count", 1));
            foreach (var kv in c.Counts)
            {
                var ot = defs.Add(new FbxNode("ObjectType", kv.Key));
                ot.Add(new FbxNode("Count", kv.Value));
            }
            top.Add(defs);

            var objs = new FbxNode("Objects");
            objs.Children.AddRange(c.Objects);
            top.Add(objs);

            var conns = new FbxNode("Connections");
            conns.Children.AddRange(c.Conns);
            top.Add(conns);

            var takes = new FbxNode("Takes");
            takes.Add(new FbxNode("Current", ""));
            top.Add(takes);

            File.WriteAllBytes(path, FbxBinary.Write(top));

            int meshes = items.Count, joints = skeletons.Values.Sum(s => s.Ids.Length);
            return meshes + " meshes" + (joints > 0 ? ", " + joints + " joints" : "") +
                   (o.IncludeAnimations && skeletons.Count > 0 ? ", animations" : "");
        }

        // ---------- meshes ----------

        private static FbxNode GeometryNode(Ctx c, long id, string name, Point3D[] pos, Vector3D[] nrm, System.Windows.Point[] uv, int[] tris)
        {
            var g = new FbxNode("Geometry", id, ObjName(name, "Geometry"), "Mesh");
            var v = new double[pos.Length * 3];
            for (int i = 0; i < pos.Length; i++) { v[i * 3] = pos[i].X; v[i * 3 + 1] = pos[i].Y; v[i * 3 + 2] = pos[i].Z; }
            g.Add(new FbxNode("GeometryVersion", 124));
            g.Add(new FbxNode("Vertices", v));

            var idx = new int[tris.Length];
            for (int i = 0; i < tris.Length; i += 3)
            {
                idx[i] = tris[i];
                idx[i + 1] = tris[i + 1];
                idx[i + 2] = -tris[i + 2] - 1;
            }
            g.Add(new FbxNode("PolygonVertexIndex", idx));

            if (nrm != null)
            {
                var n = new double[nrm.Length * 3];
                for (int i = 0; i < nrm.Length; i++) { n[i * 3] = nrm[i].X; n[i * 3 + 1] = nrm[i].Y; n[i * 3 + 2] = nrm[i].Z; }
                var ln = g.Add(new FbxNode("LayerElementNormal", 0));
                ln.Add(new FbxNode("Version", 101));
                ln.Add(new FbxNode("Name", ""));
                ln.Add(new FbxNode("MappingInformationType", "ByVertice"));
                ln.Add(new FbxNode("ReferenceInformationType", "Direct"));
                ln.Add(new FbxNode("Normals", n));
            }
            if (uv != null)
            {
                var u = new double[uv.Length * 2];
                for (int i = 0; i < uv.Length; i++) { u[i * 2] = uv[i].X; u[i * 2 + 1] = 1.0 - uv[i].Y; }
                var lu = g.Add(new FbxNode("LayerElementUV", 0));
                lu.Add(new FbxNode("Version", 101));
                lu.Add(new FbxNode("Name", "UVMap"));
                lu.Add(new FbxNode("MappingInformationType", "ByVertice"));
                lu.Add(new FbxNode("ReferenceInformationType", "Direct"));
                lu.Add(new FbxNode("UV", u));
            }
            var layer = g.Add(new FbxNode("Layer", 0));
            layer.Add(new FbxNode("Version", 100));
            if (nrm != null)
            {
                var le = layer.Add(new FbxNode("LayerElement"));
                le.Add(new FbxNode("Type", "LayerElementNormal"));
                le.Add(new FbxNode("TypedIndex", 0));
            }
            if (uv != null)
            {
                var le = layer.Add(new FbxNode("LayerElement"));
                le.Add(new FbxNode("Type", "LayerElementUV"));
                le.Add(new FbxNode("TypedIndex", 0));
            }
            return g;
        }

        private static FbxNode ModelNode(Ctx c, long id, string name, string kind, TRS t)
        {
            var m = new FbxNode("Model", id, ObjName(name, "Model"), kind);
            m.Add(new FbxNode("Version", 232));
            m.Add(Props70(c, t));
            m.Add(new FbxNode("MultiLayer", 0));
            m.Add(new FbxNode("MultiTake", 0));
            m.Add(new FbxNode("Shading", true));
            m.Add(new FbxNode("Culling", "CullingOff"));
            return m;
        }

        private static void AddStaticMesh(Ctx c, Item it)
        {
            var pos = new Point3D[it.WPos.Length];
            Vector3D[] nrm = it.WNrm == null ? null : new Vector3D[it.WNrm.Length];
            for (int i = 0; i < pos.Length; i++)
            {
                var local = new Point3D(it.WPos[i].X - it.Pivot.X, it.WPos[i].Y - it.Pivot.Y, it.WPos[i].Z - it.Pivot.Z);
                pos[i] = CP(c, local);
                if (nrm != null) nrm[i] = CV(c, it.WNrm[i]);
            }

            long gid = NewId(c, "Geometry");
            long mid = NewId(c, "Model");
            c.Objects.Add(GeometryNode(c, gid, it.Name, pos, nrm, it.Pg.Uv0, it.Pg.Triangles));

            var t = new TRS();
            var p = CP(c, it.Pivot);
            t.T = new[] { p.X, p.Y, p.Z };
            c.Objects.Add(ModelNode(c, mid, it.Name, "Mesh", t));
            Conn(c, mid, 0L);
            Conn(c, gid, mid);
        }

        // ---------- skeleton and skin ----------

        private sealed class Skel
        {
            public long[] Ids;
            public Matrix3D[] GlobalRig;      // scale-free global bind matrices (DAVA space, entity world included)
            public Matrix3D World;
            public SkeletonRig Rig;
        }

        private static Matrix3D Rigid(Matrix3D m) { return RigCurves.Rigid(m); }

        private static Matrix3D Inv(Matrix3D m) { return RigCurves.Inv(m); }

        private static Skel BuildSkeleton(Ctx c, AnimPlayer pl, Matrix3D world)
        {
            var rig = pl.Rig;
            int n = rig.Joints.Count;
            var s = new Skel { Ids = new long[n], GlobalRig = new Matrix3D[n], World = world, Rig = rig };

            // Bind pose without scale: the joint chain of these models carries a 0.01 (cm -> m) scale in the root,
            // which importers cannot keep in a rest pose. The uniform scale cancels in the skinning formula,
            // so the skinned result stays exactly the same.
            Matrix3D[] obj = rig.EvaluateObject(null, 0f);
            for (int i = 0; i < n; i++)
            {
                var j = rig.Joints[i];
                s.GlobalRig[i] = Rigid(obj[i] * world);
                Matrix3D localRig = j.Parent >= 0 ? s.GlobalRig[i] * Inv(s.GlobalRig[j.Parent]) : s.GlobalRig[i];

                long aid = NewId(c, "NodeAttribute");
                long mid = NewId(c, "Model");
                s.Ids[i] = mid;

                var attr = new FbxNode("NodeAttribute", aid, ObjName(j.Name, "NodeAttribute"), "LimbNode");
                attr.Add(new FbxNode("Properties70")).Add(P("Size", "double", "Number", "", 100.0));
                attr.Add(new FbxNode("TypeFlags", "Skeleton"));
                c.Objects.Add(attr);

                TRS t = MathUtil.Decompose(Conv(c, localRig));
                for (int k = 0; k < 3; k++) if (Math.Abs(Math.Abs(t.S[k]) - 1) < 1e-5) t.S[k] = Math.Sign(t.S[k]);   // snap to +-1, keep mirroring
                c.Objects.Add(ModelNode(c, mid, j.Name, "LimbNode", t));
                Conn(c, aid, mid);
                Conn(c, mid, j.Parent >= 0 ? s.Ids[j.Parent] : 0L);
            }
            return s;
        }

        private static void AddSkinnedMesh(Ctx c, Item it, Skel sk)
        {
            var pg = it.Pg;
            int n = pg.Positions.Length;
            var pos = new Point3D[n];
            Vector3D[] nrm = pg.Normals == null ? null : new Vector3D[n];
            for (int i = 0; i < n; i++)
            {
                pos[i] = CP(c, pg.Positions[i]);
                if (nrm != null) nrm[i] = CV(c, pg.Normals[i]);
            }

            long gid = NewId(c, "Geometry");
            long mid = NewId(c, "Model");
            c.Objects.Add(GeometryNode(c, gid, it.Name, pos, nrm, pg.Uv0, pg.Triangles));

            Matrix3D meshGlobal = Conv(c, it.World);
            c.Objects.Add(ModelNode(c, mid, it.Name, "Mesh", MathUtil.Decompose(meshGlobal)));
            Conn(c, mid, 0L);
            Conn(c, gid, mid);

            // weights per joint
            var weights = new Dictionary<int, List<KeyValuePair<int, double>>>();
            for (int v = 0; v < n; v++)
            {
                var list = new List<KeyValuePair<int, double>>();
                if (pg.JointIdx != null)
                {
                    double sum = 0;
                    for (int k = 0; k < 4; k++) sum += Math.Max(0, pg.JointW[v * 4 + k]);
                    if (sum > 1e-9)
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            double w = pg.JointW[v * 4 + k];
                            if (w <= 0) continue;
                            int pi = pg.JointIdx[v * 4 + k];
                            if (pi < 0 || pi >= it.Targets.Length) continue;
                            int joint = it.Targets[pi];
                            if (joint < 0 || joint >= sk.Ids.Length) continue;
                            list.Add(new KeyValuePair<int, double>(joint, w / sum));
                        }
                    }
                }
                else
                {
                    int pi = (int)Math.Round(pg.Zones[v]);
                    int joint = (pi >= 0 && pi < it.Targets.Length) ? it.Targets[pi] : -1;
                    if (joint >= 0 && joint < sk.Ids.Length) list.Add(new KeyValuePair<int, double>(joint, 1.0));
                }
                foreach (var kv in list)
                {
                    List<KeyValuePair<int, double>> l;
                    if (!weights.TryGetValue(kv.Key, out l)) { l = new List<KeyValuePair<int, double>>(); weights[kv.Key] = l; }
                    l.Add(new KeyValuePair<int, double>(v, kv.Value));
                }
            }

            long skinId = NewId(c, "Deformer");
            var skin = new FbxNode("Deformer", skinId, ObjName(it.Name + "_Skin", "Deformer"), "Skin");
            skin.Add(new FbxNode("Version", 101));
            skin.Add(new FbxNode("Link_DeformAcuracy", 50.0));
            c.Objects.Add(skin);
            Conn(c, skinId, gid);

            var poseNodes = new List<FbxNode>();
            foreach (var kv in weights.OrderBy(k => k.Key))
            {
                long cid = NewId(c, "Deformer");
                var cl = new FbxNode("Deformer", cid, ObjName(sk.Rig.Joints[kv.Key].Name, "SubDeformer"), "Cluster");
                cl.Add(new FbxNode("Version", 100));
                cl.Add(new FbxNode("UserData", "", ""));
                cl.Add(new FbxNode("Indexes", kv.Value.Select(x => x.Key).ToArray()));
                cl.Add(new FbxNode("Weights", kv.Value.Select(x => x.Value).ToArray()));
                cl.Add(new FbxNode("Transform", MatArray(meshGlobal)));
                cl.Add(new FbxNode("TransformLink", MatArray(Conv(c, sk.GlobalRig[kv.Key]))));
                c.Objects.Add(cl);
                Conn(c, cid, skinId);
                Conn(c, sk.Ids[kv.Key], cid);
            }
        }

        // ---------- animation ----------

        private static void AddAnimations(Ctx c, AnimPlayer pl, Skel sk, FbxExportOptions o)
        {
            var clipPaths = new List<string>();
            if (o.AllClips) clipPaths.AddRange(pl.Available);
            if (pl.ClipPath != null && !clipPaths.Any(p => string.Equals(p, pl.ClipPath, StringComparison.OrdinalIgnoreCase))) clipPaths.Insert(0, pl.ClipPath);

            foreach (var path in clipPaths)
            {
                AnimClip clip;
                try { clip = AnimClip.Load(path); } catch (Exception) { continue; }
                string stem = Path.GetFileName(path);
                if (stem.EndsWith(".dvpl", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 5);
                if (stem.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 5);

                long stackId = NewId(c, "AnimationStack");
                long layerId = NewId(c, "AnimationLayer");
                long stop = (long)Math.Round(clip.EffectiveDuration * 46186158000.0);
                var stack = new FbxNode("AnimationStack", stackId, ObjName(stem, "AnimStack"), "");
                var sp = stack.Add(new FbxNode("Properties70"));
                sp.Add(P("LocalStart", "KTime", "Time", "", 0L));
                sp.Add(P("LocalStop", "KTime", "Time", "", stop));
                sp.Add(P("ReferenceStart", "KTime", "Time", "", 0L));
                sp.Add(P("ReferenceStop", "KTime", "Time", "", stop));
                c.Objects.Add(stack);
                c.Objects.Add(new FbxNode("AnimationLayer", layerId, ObjName("BaseLayer", "AnimLayer"), ""));
                Conn(c, layerId, stackId);

                var rigidCache = new Dictionary<float, Matrix3D[]>();
                Func<float, Matrix3D[]> rigidAt = t =>
                {
                    Matrix3D[] r;
                    if (rigidCache.TryGetValue(t, out r)) return r;
                    Matrix3D[] obj = sk.Rig.EvaluateObject(clip, t);
                    r = new Matrix3D[obj.Length];
                    for (int q = 0; q < obj.Length; q++) r[q] = Rigid(obj[q] * sk.World);
                    rigidCache[t] = r;
                    return r;
                };

                for (int ji = 0; ji < sk.Rig.Joints.Count; ji++)
                {
                    var j = sk.Rig.Joints[ji];
                    AnimTrack track;
                    if (!clip.Tracks.TryGetValue(j.Uid, out track)) continue;

                    var times = new SortedSet<float>();
                    foreach (var ch in track.Channels) foreach (var t in ch.Times) times.Add((float)Math.Round(t, 5));
                    if (times.Count == 0) continue;

                    var tl = times.ToList();
                    int n = tl.Count;
                    var tx = new float[n]; var ty = new float[n]; var tz = new float[n];
                    var rx = new float[n]; var ry = new float[n]; var rz = new float[n];
                    double[] prevEuler = null;

                    for (int k = 0; k < n; k++)
                    {
                        Matrix3D[] g = rigidAt(tl[k]);
                        Matrix3D localRig = j.Parent >= 0 ? g[ji] * Inv(g[j.Parent]) : g[ji];

                        TRS d = MathUtil.Decompose(Conv(c, localRig));
                        var eu = MathUtil.EulerFromQuat(d.Q);
                        if (prevEuler != null)
                        {
                            for (int a2 = 0; a2 < 3; a2++)
                            {
                                while (eu[a2] - prevEuler[a2] > 180) eu[a2] -= 360;
                                while (eu[a2] - prevEuler[a2] < -180) eu[a2] += 360;
                            }
                        }
                        prevEuler = eu;

                        tx[k] = (float)d.T[0]; ty[k] = (float)d.T[1]; tz[k] = (float)d.T[2];
                        rx[k] = (float)eu[0]; ry[k] = (float)eu[1]; rz[k] = (float)eu[2];
                    }

                    var ktimes = tl.Select(t => (long)Math.Round(t * 46186158000.0)).ToArray();
                    AddCurveNode(c, layerId, sk.Ids[ji], "T", "Lcl Translation", ktimes, tx, ty, tz);
                    AddCurveNode(c, layerId, sk.Ids[ji], "R", "Lcl Rotation", ktimes, rx, ry, rz);
                }
            }
        }

        private static void AddCurveNode(Ctx c, long layerId, long modelId, string tag, string prop, long[] times, float[] x, float[] y, float[] z)
        {
            long cn = NewId(c, "AnimationCurveNode");
            var node = new FbxNode("AnimationCurveNode", cn, ObjName(tag, "AnimCurveNode"), "");
            var pp = node.Add(new FbxNode("Properties70"));
            pp.Add(P("d|X", "Number", "", "A", (double)x[0]));
            pp.Add(P("d|Y", "Number", "", "A", (double)y[0]));
            pp.Add(P("d|Z", "Number", "", "A", (double)z[0]));
            c.Objects.Add(node);
            Conn(c, cn, layerId);
            ConnP(c, cn, modelId, prop);

            float[][] vals = { x, y, z };
            string[] axes = { "d|X", "d|Y", "d|Z" };
            for (int a = 0; a < 3; a++)
            {
                long cid = NewId(c, "AnimationCurve");
                var cur = new FbxNode("AnimationCurve", cid, ObjName("", "AnimCurve"), "");
                cur.Add(new FbxNode("Default", (double)vals[a][0]));
                cur.Add(new FbxNode("KeyVer", 4008));
                cur.Add(new FbxNode("KeyTime", times));
                cur.Add(new FbxNode("KeyValueFloat", vals[a]));
                cur.Add(new FbxNode("KeyAttrFlags", new[] { 24836 }));
                cur.Add(new FbxNode("KeyAttrDataFloat", new float[] { 0, 0, 0, 0 }));
                cur.Add(new FbxNode("KeyAttrRefCount", new[] { times.Length }));
                c.Objects.Add(cur);
                ConnP(c, cid, cn, axes[a]);
            }
        }
    }
}

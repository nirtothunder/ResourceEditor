using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Wavefront OBJ export of the visible geometry (world transforms applied, Z-up like the source).</summary>
    public static class ObjExporter
    {
        private static string N(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        /// <summary>geometryFor: finds the geometry store of an entity (imported scenes have their own).</summary>
        public static int Export(Sc2Scene scene, Func<EntityNode, GeometryStore> geometryFor, string objPath, int lodFilter, out string report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Exported by Resource Editor");
            int vBase = 1, nBase = 1, tBase = 1, objects = 0, tris = 0;

            foreach (var e in scene.AllEntities())
            {
                var geo = geometryFor(e);
                if (geo == null) continue;
                Matrix3D w = e.ComputeWorldMatrix();
                int part = 0;

                foreach (var b in e.RenderBatches())
                {
                    if (lodFilter >= 0 && !(b.Lod == -1 || b.Lod == lodFilter)) continue;
                    var pg = geo.Get(b.DataSourceId);
                    if (pg == null || pg.Positions == null || pg.Triangles.Length == 0) continue;

                    string name = string.IsNullOrEmpty(e.Name) ? "object" : e.Name.Replace(' ', '_');
                    sb.AppendLine("o " + name + (part++ > 0 ? "_" + part : ""));

                    foreach (var p in pg.Positions)
                    {
                        Point3D q = w.Transform(p);
                        sb.AppendLine("v " + N(q.X) + " " + N(q.Y) + " " + N(q.Z));
                    }
                    bool hasUv = pg.Uv0 != null, hasN = pg.Normals != null;
                    if (hasUv)
                        foreach (var uv in pg.Uv0) sb.AppendLine("vt " + N(uv.X) + " " + N(1.0 - uv.Y));
                    if (hasN)
                        foreach (var n in pg.Normals)
                        {
                            Vector3D q = w.Transform(n);
                            if (q.Length > 1e-9) q.Normalize();
                            sb.AppendLine("vn " + N(q.X) + " " + N(q.Y) + " " + N(q.Z));
                        }

                    for (int i = 0; i + 2 < pg.Triangles.Length; i += 3)
                    {
                        sb.Append("f");
                        for (int k = 0; k < 3; k++)
                        {
                            int idx = pg.Triangles[i + k];
                            string v = (vBase + idx).ToString();
                            if (hasUv && hasN) sb.Append(" " + v + "/" + (tBase + idx) + "/" + (nBase + idx));
                            else if (hasUv) sb.Append(" " + v + "/" + (tBase + idx));
                            else if (hasN) sb.Append(" " + v + "//" + (nBase + idx));
                            else sb.Append(" " + v);
                        }
                        sb.AppendLine();
                        tris++;
                    }
                    vBase += pg.Positions.Length;
                    if (hasUv) tBase += pg.Uv0.Length;
                    if (hasN) nBase += pg.Normals.Length;
                    objects++;
                }
            }

            File.WriteAllText(objPath, sb.ToString(), new UTF8Encoding(false));
            report = objects + " objects, " + tris + " triangles";
            return objects;
        }
    }

    /// <summary>How bone paths and values are written to the Unity clip (they must match the FBX exported from the same skeleton).</summary>
    public sealed class UnityPathOptions
    {
        /// <summary>0 = full joint chain, 1 = skip the first N levels, 2 = joint name only.</summary>
        public int Mode;
        public int Skip = 1;
        public string Prefix = "";
        public bool WritePathList = true;
        /// <summary>Use the same scale as in the FBX export.</summary>
        public double Scale = 1.0;
        /// <summary>How the FBX (right-handed, Y-up) data is turned into Unity (left-handed) values:
        /// 0 = mirror X, 1 = mirror Z, 2 = rotate 180 degrees about Y (no mirror), 3 = none.</summary>
        public int AxisMode = 0;
        /// <summary>Key reduction tolerance (position in scene units * scale, rotation components). 0 = keep every key.</summary>
        public double Tolerance = 1e-4;
    }

    /// <summary>
    /// Exports a DAVA animation clip as a Unity AnimationClip (.anim, text YAML).
    /// The curves are built from the same scale-free skeleton as the FBX export, so they match the imported FBX bones.
    /// FBX (right-handed, Y-up) -> Unity (left-handed): x is mirrored.
    /// </summary>
    public static class UnityAnimExporter
    {
        private static string F(double v) { return v.ToString("0.#######", CultureInfo.InvariantCulture); }

        /// <summary>Curve paths written by the last export (for the .paths.txt report).</summary>
        public static readonly List<string> LastPaths = new List<string>();

        private static string BuildPath(List<string> names, UnityPathOptions o)
        {
            List<string> p = names;
            if (o.Mode == 2) p = new List<string> { names[names.Count - 1] };
            else if (o.Mode == 1 && o.Skip > 0)
            {
                var l = new List<string>();
                for (int i = Math.Min(o.Skip, names.Count - 1); i < names.Count; i++) l.Add(names[i]);
                p = l;
            }
            string path = string.Join("/", p);
            if (!string.IsNullOrEmpty(o.Prefix)) path = o.Prefix.Trim('/') + "/" + path;
            return path;
        }

        private static string V3(double[] v) { return "{x: " + F(v[0]) + ", y: " + F(v[1]) + ", z: " + F(v[2]) + "}"; }
        private static string V4(double[] v) { return "{x: " + F(v[0]) + ", y: " + F(v[1]) + ", z: " + F(v[2]) + ", w: " + F(v[3]) + "}"; }

        private static void WriteCurve(StringBuilder sb, string path, float[] t, double[][] v, List<int> keep, bool quat)
        {
            sb.AppendLine("  - curve:");
            sb.AppendLine("      serializedVersion: 2");
            sb.AppendLine("      m_Curve:");
            int dim = quat ? 4 : 3;
            for (int ki = 0; ki < keep.Count; ki++)
            {
                int i = keep[ki];
                var inS = new double[dim];
                var outS = new double[dim];
                if (keep.Count > 1)
                {
                    int pi = keep[Math.Max(0, ki - 1)], ni = keep[Math.Min(keep.Count - 1, ki + 1)];
                    double dtp = t[i] - t[pi], dtn = t[ni] - t[i];
                    for (int c = 0; c < dim; c++)
                    {
                        double sp = dtp > 1e-9 ? (v[i][c] - v[pi][c]) / dtp : 0;
                        double sn = dtn > 1e-9 ? (v[ni][c] - v[i][c]) / dtn : 0;
                        inS[c] = ki == 0 ? sn : sp;
                        outS[c] = ki == keep.Count - 1 ? sp : sn;
                    }
                }
                string w3 = quat ? "{x: 0.33333334, y: 0.33333334, z: 0.33333334, w: 0.33333334}" : "{x: 0.33333334, y: 0.33333334, z: 0.33333334}";
                sb.AppendLine("      - {serializedVersion: 3, time: " + F(t[i]) + ", value: " + (quat ? V4(v[i]) : V3(v[i])) +
                              ", inSlope: " + (quat ? V4(inS) : V3(inS)) + ", outSlope: " + (quat ? V4(outS) : V3(outS)) +
                              ", tangentMode: 136, weightedMode: 0, inWeight: " + w3 + ", outWeight: " + w3 + "}");
            }
            sb.AppendLine("      m_PreInfinity: 2");
            sb.AppendLine("      m_PostInfinity: 2");
            sb.AppendLine("      m_RotationOrder: 4");
            sb.AppendLine("    path: " + path);
        }

        public static string Export(AnimClip clip, SkeletonRig rig, string name, UnityPathOptions opts, Matrix3D world)
        {
            if (opts == null) opts = new UnityPathOptions();
            LastPaths.Clear();

            var pos = new StringBuilder();
            var rot = new StringBuilder();
            float maxT = 0;
            double tol = opts.Tolerance;

            foreach (var jc in RigCurves.Build(rig, clip, world, opts.Scale, true))
            {
                var names = new List<string>();
                for (int j = jc.Joint; j >= 0; j = rig.Joints[j].Parent)
                {
                    names.Insert(0, rig.Joints[j].Name);
                    if (rig.Joints[j].Parent < 0) break;
                }
                string path = BuildPath(names, opts);
                if (!LastPaths.Contains(path)) LastPaths.Add(path);

                int n = jc.Times.Length;
                var pv = new double[n][];
                var qv = new double[n][];
                double[] prev = null;
                for (int k = 0; k < n; k++)
                {
                    double tx = jc.T[k][0], ty = jc.T[k][1], tz = jc.T[k][2];
                    double qx = jc.Q[k][0], qy = jc.Q[k][1], qz = jc.Q[k][2], qw = jc.Q[k][3];
                    switch (opts.AxisMode)
                    {
                        case 0: pv[k] = new[] { -tx, ty, tz }; break;      // mirror X
                        case 1: pv[k] = new[] { tx, ty, -tz }; break;      // mirror Z
                        case 2: pv[k] = new[] { -tx, ty, -tz }; break;     // rotate 180 about Y
                        default: pv[k] = new[] { tx, ty, tz }; break;      // none
                    }
                    double[] q;
                    switch (opts.AxisMode)
                    {
                        case 0: q = new[] { qx, -qy, -qz, qw }; break;
                        case 1: q = new[] { -qx, -qy, qz, qw }; break;
                        case 2: q = new[] { -qx, qy, -qz, qw }; break;
                        default: q = new[] { qx, qy, qz, qw }; break;
                    }
                    if (prev != null && (q[0] * prev[0] + q[1] * prev[1] + q[2] * prev[2] + q[3] * prev[3]) < 0)
                        q = new[] { -q[0], -q[1], -q[2], -q[3] };
                    prev = q;
                    qv[k] = q;
                }
                if (jc.Times[n - 1] > maxT) maxT = jc.Times[n - 1];

                var keepP = tol > 0 ? RigCurves.Simplify(jc.Times, pv, tol * Math.Max(opts.Scale, 1e-6)) : Enumerable.Range(0, n).ToList();
                var keepQ = tol > 0 ? RigCurves.Simplify(jc.Times, qv, tol) : Enumerable.Range(0, n).ToList();
                WriteCurve(pos, path, jc.Times, pv, keepP, false);
                WriteCurve(rot, path, jc.Times, qv, keepQ, true);
            }

            var o = new StringBuilder();
            o.AppendLine("%YAML 1.1");
            o.AppendLine("%TAG !u! tag:unity3d.com,2011:");
            o.AppendLine("--- !u!74 &7400000");
            o.AppendLine("AnimationClip:");
            o.AppendLine("  m_ObjectHideFlags: 0");
            o.AppendLine("  m_CorrespondingSourceObject: {fileID: 0}");
            o.AppendLine("  m_PrefabInstance: {fileID: 0}");
            o.AppendLine("  m_PrefabAsset: {fileID: 0}");
            o.AppendLine("  m_Name: " + name);
            o.AppendLine("  serializedVersion: 7");
            o.AppendLine("  m_Legacy: 0");
            o.AppendLine("  m_Compressed: 0");
            o.AppendLine("  m_UseHighQualityCurve: 1");
            o.AppendLine(rot.Length > 0 ? "  m_RotationCurves:\n" + rot.ToString().TrimEnd() : "  m_RotationCurves: []");
            o.AppendLine("  m_CompressedRotationCurves: []");
            o.AppendLine("  m_EulerCurves: []");
            o.AppendLine(pos.Length > 0 ? "  m_PositionCurves:\n" + pos.ToString().TrimEnd() : "  m_PositionCurves: []");
            o.AppendLine("  m_ScaleCurves: []");
            o.AppendLine("  m_FloatCurves: []");
            o.AppendLine("  m_PPtrCurves: []");
            o.AppendLine("  m_SampleRate: 30");
            o.AppendLine("  m_WrapMode: 0");
            o.AppendLine("  m_Bounds:");
            o.AppendLine("    m_Center: {x: 0, y: 0, z: 0}");
            o.AppendLine("    m_Extent: {x: 0, y: 0, z: 0}");
            o.AppendLine("  m_ClipBindingConstant:");
            o.AppendLine("    genericBindings: []");
            o.AppendLine("    pptrCurveMapping: []");
            o.AppendLine("  m_AnimationClipSettings:");
            o.AppendLine("    serializedVersion: 2");
            o.AppendLine("    m_AdditiveReferencePoseClip: {fileID: 0}");
            o.AppendLine("    m_AdditiveReferencePoseTime: 0");
            o.AppendLine("    m_StartTime: 0");
            o.AppendLine("    m_StopTime: " + F(maxT > 0 ? maxT : clip.EffectiveDuration));
            o.AppendLine("    m_OrientationOffsetY: 0");
            o.AppendLine("    m_Level: 0");
            o.AppendLine("    m_CycleOffset: 0");
            o.AppendLine("    m_HasAdditiveReferencePose: 0");
            o.AppendLine("    m_LoopTime: 1");
            o.AppendLine("    m_LoopBlend: 0");
            o.AppendLine("    m_LoopBlendOrientation: 0");
            o.AppendLine("    m_LoopBlendPositionY: 0");
            o.AppendLine("    m_LoopBlendPositionXZ: 0");
            o.AppendLine("    m_KeepOriginalOrientation: 0");
            o.AppendLine("    m_KeepOriginalPositionY: 1");
            o.AppendLine("    m_KeepOriginalPositionXZ: 0");
            o.AppendLine("    m_HeightFromFeet: 0");
            o.AppendLine("    m_Mirror: 0");
            o.AppendLine("  m_EditorCurves: []");
            o.AppendLine("  m_EulerEditorCurves: []");
            o.AppendLine("  m_HasGenericRootTransform: 0");
            o.AppendLine("  m_HasMotionFloatCurves: 0");
            o.AppendLine("  m_Events: []");
            return o.ToString();
        }
    }
}

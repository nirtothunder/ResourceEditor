using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Resources that belong to one source scene (used when several .sc2 files are imported into one view).</summary>
    public sealed class SceneAssets
    {
        public string Name;
        public string ScenePath;
        public string TextureRoot;
        public Sc2Scene Scene;
        public GeometryStore Geometry;
        public MaterialLibrary Materials;
    }

    /// <summary>Baked node animation (AnimationData data node): keys of translation / rotation / scale.</summary>
    public sealed class NodeAnim
    {
        public float Duration;
        public Matrix3D InvPose = Matrix3D.Identity;
        public float[] Times;
        public float[][] Trans;
        public float[][] Rot;
        public float[][] Scale;

        private static float F(Variant v, float def)
        {
            if (v == null) return def;
            try
            {
                if (v.Value is float) return (float)v.Value;
                if (v.Value is double) return (float)(double)v.Value;
                if (v.Value is string || v.Value is byte[] || v.Value is float[] || v.Value is KeyedArchive) return def;
                return Convert.ToSingle(v.Value);
            }
            catch (Exception) { return def; }
        }

        public static NodeAnim FromArchive(KeyedArchive a)
        {
            int n = a.GetInt("keyCount", 0);
            if (n <= 0) return null;

            var r = new NodeAnim();
            r.Duration = F(a.Get("duration"), 0f);
            var ip = a.GetFloats("invPose");
            if (ip != null && ip.Length == 16)
                r.InvPose = new Matrix3D(ip[0], ip[1], ip[2], ip[3], ip[4], ip[5], ip[6], ip[7],
                                         ip[8], ip[9], ip[10], ip[11], ip[12], ip[13], ip[14], ip[15]);

            r.Times = new float[n];
            r.Trans = new float[n][];
            r.Rot = new float[n][];
            r.Scale = new float[n][];
            for (int i = 0; i < n; i++)
            {
                string p = "key_" + i + "_";
                r.Times[i] = F(a.Get(p + "time"), 0f);
                r.Trans[i] = a.GetFloats(p + "translation") ?? new float[] { 0, 0, 0 };
                r.Rot[i] = a.GetFloats(p + "rotation") ?? new float[] { 0, 0, 0, 1 };
                r.Scale[i] = a.GetFloats(p + "scale") ?? new float[] { 1, 1, 1 };
            }
            if (r.Duration <= 0.0001f) r.Duration = r.Times[n - 1];
            return r;
        }

        /// <summary>Returns animationTransform = invPose * keyMatrix (row-vector convention, as in the engine's AnimationSystem).</summary>
        public Matrix3D Evaluate(float t)
        {
            int n = Times.Length;
            int k0 = 0, k1 = 0;
            float f = 0;
            if (n > 1 && t > Times[0])
            {
                if (t >= Times[n - 1]) { k0 = k1 = n - 1; }
                else
                {
                    int lo = 0, hi = n - 1;
                    while (hi - lo > 1)
                    {
                        int mid = (lo + hi) / 2;
                        if (Times[mid] > t) hi = mid; else lo = mid;
                    }
                    k0 = lo; k1 = hi;
                    float d = Times[k1] - Times[k0];
                    f = d > 1e-6f ? (t - Times[k0]) / d : 0f;
                }
            }

            var tr = new float[3];
            var sc = new float[3];
            for (int i = 0; i < 3; i++)
            {
                tr[i] = Trans[k0][i] + (Trans[k1][i] - Trans[k0][i]) * f;
                sc[i] = Scale[k0][i] + (Scale[k1][i] - Scale[k0][i]) * f;
            }
            var q = Slerp(Rot[k0], Rot[k1], f);
            Matrix3D key = EntityNode.FromTRS(tr, sc, q);
            return InvPose * key;
        }

        private static float[] Slerp(float[] a, float[] b, float f)
        {
            double ax = a[0], ay = a[1], az = a[2], aw = a[3];
            double bx = b[0], by = b[1], bz = b[2], bw = b[3];
            double dot = ax * bx + ay * by + az * bz + aw * bw;
            if (dot < 0) { dot = -dot; bx = -bx; by = -by; bz = -bz; bw = -bw; }
            double s0, s1;
            if (dot > 0.9995) { s0 = 1 - f; s1 = f; }
            else
            {
                double th = Math.Acos(Math.Min(1.0, dot)), st = Math.Sin(th);
                s0 = Math.Sin((1 - f) * th) / st; s1 = Math.Sin(f * th) / st;
            }
            double x = s0 * ax + s1 * bx, y = s0 * ay + s1 * by, z = s0 * az + s1 * bz, w = s0 * aw + s1 * bw;
            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-9) len = 1;
            return new[] { (float)(x / len), (float)(y / len), (float)(z / len), (float)(w / len) };
        }
    }
}

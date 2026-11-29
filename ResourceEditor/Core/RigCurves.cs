using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Local translation / rotation keys of one joint, in the same space as the FBX export (scale-free skeleton).</summary>
    public sealed class JointCurve
    {
        public int Joint;
        public float[] Times;
        public double[][] T;   // {x, y, z}
        public double[][] Q;   // {x, y, z, w}, sign-continuous
    }

    public static class RigCurves
    {
        /// <summary>Removes the common uniform scale (cube root of |det|); mirroring and non-uniform parts stay.</summary>
        public static Matrix3D Rigid(Matrix3D m)
        {
            double det = m.M11 * (m.M22 * m.M33 - m.M23 * m.M32)
                       - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31)
                       + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);
            double s = Math.Pow(Math.Abs(det), 1.0 / 3.0);
            if (s < 1e-12) s = 1;
            return new Matrix3D(
                m.M11 / s, m.M12 / s, m.M13 / s, 0,
                m.M21 / s, m.M22 / s, m.M23 / s, 0,
                m.M31 / s, m.M32 / s, m.M33 / s, 0,
                m.OffsetX, m.OffsetY, m.OffsetZ, 1);
        }

        public static Matrix3D Inv(Matrix3D m)
        {
            if (m.HasInverse) m.Invert();
            return m;
        }

        public static Matrix3D Conv(Matrix3D m, double scale, bool yUp)
        {
            Matrix3D r = m;
            if (yUp)
            {
                var c = new Matrix3D(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
                var ci = new Matrix3D(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1);
                r = ci * m * c;
            }
            r.OffsetX *= scale; r.OffsetY *= scale; r.OffsetZ *= scale;
            return r;
        }

        /// <summary>Samples every animated joint at its own key times.</summary>
        public static List<JointCurve> Build(SkeletonRig rig, AnimClip clip, Matrix3D world, double scale, bool yUp)
        {
            var res = new List<JointCurve>();
            var cache = new Dictionary<float, Matrix3D[]>();
            Func<float, Matrix3D[]> rigidAt = t =>
            {
                Matrix3D[] r;
                if (cache.TryGetValue(t, out r)) return r;
                Matrix3D[] obj = rig.EvaluateObject(clip, t);
                r = new Matrix3D[obj.Length];
                for (int i = 0; i < obj.Length; i++) r[i] = Rigid(obj[i] * world);
                cache[t] = r;
                return r;
            };

            for (int ji = 0; ji < rig.Joints.Count; ji++)
            {
                var j = rig.Joints[ji];
                AnimTrack track;
                if (!clip.Tracks.TryGetValue(j.Uid, out track)) continue;

                var times = new SortedSet<float>();
                foreach (var ch in track.Channels) foreach (var t in ch.Times) times.Add((float)Math.Round(t, 5));
                if (times.Count == 0) continue;

                var tl = times.ToArray();
                var jc = new JointCurve { Joint = ji, Times = tl, T = new double[tl.Length][], Q = new double[tl.Length][] };
                double[] prevQ = null;
                for (int k = 0; k < tl.Length; k++)
                {
                    Matrix3D[] g = rigidAt(tl[k]);
                    Matrix3D local = j.Parent >= 0 ? g[ji] * Inv(g[j.Parent]) : g[ji];
                    TRS d = MathUtil.Decompose(Conv(local, scale, yUp));
                    double[] q = d.Q;
                    if (prevQ != null && (q[0] * prevQ[0] + q[1] * prevQ[1] + q[2] * prevQ[2] + q[3] * prevQ[3]) < 0)
                        q = new[] { -q[0], -q[1], -q[2], -q[3] };
                    prevQ = q;
                    jc.T[k] = d.T;
                    jc.Q[k] = q;
                }
                res.Add(jc);
            }
            return res;
        }

        /// <summary>Douglas-Peucker key reduction: keeps the keys needed to stay within tol of the original (linear interpolation).</summary>
        public static List<int> Simplify(float[] t, double[][] v, double tol)
        {
            int n = t.Length;
            var keep = new bool[n];
            keep[0] = true;
            keep[n - 1] = true;
            var stack = new Stack<int[]>();
            stack.Push(new[] { 0, n - 1 });
            while (stack.Count > 0)
            {
                var seg = stack.Pop();
                int a = seg[0], b = seg[1];
                if (b - a < 2) continue;
                double maxd = 0;
                int mi = -1;
                double dt = t[b] - t[a];
                for (int i = a + 1; i < b; i++)
                {
                    double f = dt > 1e-9 ? (t[i] - t[a]) / dt : 0;
                    double dev = 0;
                    for (int c = 0; c < v[i].Length; c++)
                    {
                        double e = Math.Abs(v[i][c] - (v[a][c] + (v[b][c] - v[a][c]) * f));
                        if (e > dev) dev = e;
                    }
                    if (dev > maxd) { maxd = dev; mi = i; }
                }
                if (maxd > tol && mi >= 0)
                {
                    keep[mi] = true;
                    stack.Push(new[] { a, mi });
                    stack.Push(new[] { mi, b });
                }
            }
            var res = new List<int>();
            for (int i = 0; i < n; i++) if (keep[i]) res.Add(i);

            // a curve that never changes needs a single key
            if (res.Count == 2)
            {
                bool same = true;
                for (int c = 0; c < v[0].Length; c++)
                    if (Math.Abs(v[0][c] - v[n - 1][c]) > tol) same = false;
                if (same) return new List<int> { 0 };
            }
            return res;
        }
    }
}

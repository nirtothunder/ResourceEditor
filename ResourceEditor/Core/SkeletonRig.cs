using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    public sealed class SkeletonJoint
    {
        public string Name;
        public string Uid;
        public int Parent;               // -1 = root
        public Matrix3D BindLocal;       // joint.bindPose (local, relative to the parent)
        public Matrix3D InvBind;         // joint.invBindPose (from object space to joint space)
        public double[] BindPos = new double[3];
        public double[] BindQuat = new double[] { 0, 0, 0, 1 };   // x,y,z,w
        public double BindScale = 1;
    }

    /// <summary>
    /// Skeleton (SkeletonComponent). The pose is computed as in SkeletonSystem:
    /// local = bind with animation channels on top; object = local * parentObject; final = invBind * object.
    /// </summary>
    public sealed class SkeletonRig
    {
        public readonly List<SkeletonJoint> Joints = new List<SkeletonJoint>();
        private readonly Dictionary<string, int> _byUid = new Dictionary<string, int>(StringComparer.Ordinal);

        public int Count { get { return Joints.Count; } }

        public static SkeletonRig FromEntity(EntityNode e)
        {
            KeyedArchive sk = null;
            foreach (var kv in e.Components())
                if (kv.Key == "SkeletonComponent") { sk = kv.Value; break; }
            if (sk == null) return null;

            var joints = sk.GetArchive("joints");
            if (joints == null) return null;

            uint count = sk.GetUInt("jointsCount", 0);
            if (count == 0) count = (uint)joints.Items.Count;

            var rig = new SkeletonRig();
            for (uint i = 0; i < count; i++)
            {
                var ja = joints.GetArchive(i.ToString("D4"));
                if (ja == null) break;

                var j = new SkeletonJoint();
                j.Name = ja.GetString("joint.name");
                j.Uid = ja.GetString("joint.uid");
                uint pi = ja.GetUInt("joint.parentIndex", 0xFFFFFF);
                j.Parent = (pi >= count) ? -1 : (int)pi;
                if (j.Parent >= (int)i) j.Parent = -1;

                j.BindLocal = ToMatrix(ja.GetFloats("joint.bindPose"));
                j.InvBind = ToMatrix(ja.GetFloats("joint.invBindPose"));
                Decompose(j);

                rig._byUid[j.Uid] = rig.Joints.Count;
                rig.Joints.Add(j);
            }
            return rig.Joints.Count > 0 ? rig : null;
        }

        private static Matrix3D ToMatrix(float[] m)
        {
            if (m == null || m.Length < 16) return Matrix3D.Identity;
            return new Matrix3D(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                                m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        }

        /// <summary>Decomposes the bind matrix (row vectors) into position, rotation and uniform scale.</summary>
        private static void Decompose(SkeletonJoint j)
        {
            Matrix3D m = j.BindLocal;
            j.BindPos[0] = m.OffsetX; j.BindPos[1] = m.OffsetY; j.BindPos[2] = m.OffsetZ;

            double sx = Math.Sqrt(m.M11 * m.M11 + m.M12 * m.M12 + m.M13 * m.M13);
            if (sx < 1e-12) sx = 1;
            j.BindScale = sx;

            // rows of the rotation matrix (row-vector); R_col = its transpose
            double a00 = m.M11 / sx, a01 = m.M12 / sx, a02 = m.M13 / sx;
            double a10 = m.M21 / sx, a11 = m.M22 / sx, a12 = m.M23 / sx;
            double a20 = m.M31 / sx, a21 = m.M32 / sx, a22 = m.M33 / sx;

            double r00 = a00, r01 = a10, r02 = a20;
            double r10 = a01, r11 = a11, r12 = a21;
            double r20 = a02, r21 = a12, r22 = a22;

            double x, y, z, w;
            double trace = r00 + r11 + r22;
            if (trace > 0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2;
                w = 0.25 * s;
                x = (r21 - r12) / s;
                y = (r02 - r20) / s;
                z = (r10 - r01) / s;
            }
            else if (r00 > r11 && r00 > r22)
            {
                double s = Math.Sqrt(1.0 + r00 - r11 - r22) * 2;
                w = (r21 - r12) / s;
                x = 0.25 * s;
                y = (r01 + r10) / s;
                z = (r02 + r20) / s;
            }
            else if (r11 > r22)
            {
                double s = Math.Sqrt(1.0 + r11 - r00 - r22) * 2;
                w = (r02 - r20) / s;
                x = (r01 + r10) / s;
                y = 0.25 * s;
                z = (r12 + r21) / s;
            }
            else
            {
                double s = Math.Sqrt(1.0 + r22 - r00 - r11) * 2;
                w = (r10 - r01) / s;
                x = (r02 + r20) / s;
                y = (r12 + r21) / s;
                z = 0.25 * s;
            }
            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-12) { x = y = z = 0; w = 1; len = 1; }
            j.BindQuat = new[] { x / len, y / len, z / len, w / len };
        }

        /// <summary>Object-space joint matrices (before the inverse bind) for time t; clip == null gives the bind pose.</summary>
        public Matrix3D[] EvaluateObject(AnimClip clip, float time)
        {
            int n = Joints.Count;
            var obj = new Matrix3D[n];
            var tmp = new float[4];

            for (int i = 0; i < n; i++)
            {
                var j = Joints[i];
                double[] pos = (double[])j.BindPos.Clone();
                double[] q = (double[])j.BindQuat.Clone();
                double scale = j.BindScale;

                AnimTrack track;
                if (clip != null && clip.Tracks.TryGetValue(j.Uid, out track))
                {
                    foreach (var ch in track.Channels)
                    {
                        ch.Evaluate(time, tmp);
                        if (ch.Target == 0) { pos[0] = tmp[0]; pos[1] = tmp[1]; pos[2] = tmp[2]; }
                        else if (ch.Target == 1) { q[0] = tmp[0]; q[1] = tmp[1]; q[2] = tmp[2]; q[3] = tmp[3]; }
                        else if (ch.Target == 2) { scale = tmp[0]; }
                    }
                }

                Matrix3D local = EntityNode.FromTRS(
                    new[] { (float)pos[0], (float)pos[1], (float)pos[2] },
                    new[] { (float)scale, (float)scale, (float)scale },
                    new[] { (float)q[0], (float)q[1], (float)q[2], (float)q[3] });

                obj[i] = j.Parent >= 0 ? local * obj[j.Parent] : local;
            }
            return obj;
        }

        /// <summary>Skinning matrices for time t (identity rest pose when clip == null).</summary>
        public Matrix3D[] EvaluateFinal(AnimClip clip, float time)
        {
            int n = Joints.Count;
            var obj = new Matrix3D[n];
            var fin = new Matrix3D[n];
            var tmp = new float[4];

            for (int i = 0; i < n; i++)
            {
                var j = Joints[i];
                double[] pos = (double[])j.BindPos.Clone();
                double[] q = (double[])j.BindQuat.Clone();
                double scale = j.BindScale;

                AnimTrack track;
                if (clip != null && clip.Tracks.TryGetValue(j.Uid, out track))
                {
                    foreach (var ch in track.Channels)
                    {
                        ch.Evaluate(time, tmp);
                        if (ch.Target == 0) { pos[0] = tmp[0]; pos[1] = tmp[1]; pos[2] = tmp[2]; }
                        else if (ch.Target == 1) { q[0] = tmp[0]; q[1] = tmp[1]; q[2] = tmp[2]; q[3] = tmp[3]; }
                        else if (ch.Target == 2) { scale = tmp[0]; }
                    }
                }

                Matrix3D local = EntityNode.FromTRS(
                    new[] { (float)pos[0], (float)pos[1], (float)pos[2] },
                    new[] { (float)scale, (float)scale, (float)scale },
                    new[] { (float)q[0], (float)q[1], (float)q[2], (float)q[3] });

                obj[i] = j.Parent >= 0 ? local * obj[j.Parent] : local;
                fin[i] = j.InvBind * obj[i];
            }
            return fin;
        }
    }
}

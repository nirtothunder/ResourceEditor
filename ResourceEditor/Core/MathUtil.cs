using System;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>Translation / rotation (quaternion x,y,z,w) / scale of a node, in the units stored in the scene.</summary>
    public sealed class TRS
    {
        public double[] T = { 0, 0, 0 };
        public double[] Q = { 0, 0, 0, 1 };
        public double[] S = { 1, 1, 1 };

        public TRS Clone()
        {
            return new TRS { T = (double[])T.Clone(), Q = (double[])Q.Clone(), S = (double[])S.Clone() };
        }
    }

    public static class MathUtil
    {
        /// <summary>Splits a row-vector matrix into translation, scale and rotation (handles a mirrored matrix by flipping X scale).</summary>
        public static TRS Decompose(Matrix3D m)
        {
            var r = new TRS();
            r.T = new[] { m.OffsetX, m.OffsetY, m.OffsetZ };

            double sx = Math.Sqrt(m.M11 * m.M11 + m.M12 * m.M12 + m.M13 * m.M13);
            double sy = Math.Sqrt(m.M21 * m.M21 + m.M22 * m.M22 + m.M23 * m.M23);
            double sz = Math.Sqrt(m.M31 * m.M31 + m.M32 * m.M32 + m.M33 * m.M33);
            if (sx < 1e-12) sx = 1e-12;
            if (sy < 1e-12) sy = 1e-12;
            if (sz < 1e-12) sz = 1e-12;

            double det = m.M11 * (m.M22 * m.M33 - m.M23 * m.M32)
                       - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31)
                       + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);
            if (det < 0) sx = -sx;

            r.S = new[] { sx, sy, sz };
            r.Q = QuatFromRows(
                m.M11 / sx, m.M12 / sx, m.M13 / sx,
                m.M21 / sy, m.M22 / sy, m.M23 / sy,
                m.M31 / sz, m.M32 / sz, m.M33 / sz);
            return r;
        }

        /// <summary>Quaternion from a row-vector rotation matrix (rows a0*, a1*, a2*).</summary>
        public static double[] QuatFromRows(double a00, double a01, double a02, double a10, double a11, double a12, double a20, double a21, double a22)
        {
            // R_col = transpose of the row matrix
            double r00 = a00, r01 = a10, r02 = a20;
            double r10 = a01, r11 = a11, r12 = a21;
            double r20 = a02, r21 = a12, r22 = a22;

            double x, y, z, w;
            double trace = r00 + r11 + r22;
            if (trace > 0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2;
                w = 0.25 * s; x = (r21 - r12) / s; y = (r02 - r20) / s; z = (r10 - r01) / s;
            }
            else if (r00 > r11 && r00 > r22)
            {
                double s = Math.Sqrt(1.0 + r00 - r11 - r22) * 2;
                w = (r21 - r12) / s; x = 0.25 * s; y = (r01 + r10) / s; z = (r02 + r20) / s;
            }
            else if (r11 > r22)
            {
                double s = Math.Sqrt(1.0 + r11 - r00 - r22) * 2;
                w = (r02 - r20) / s; x = (r01 + r10) / s; y = 0.25 * s; z = (r12 + r21) / s;
            }
            else
            {
                double s = Math.Sqrt(1.0 + r22 - r00 - r11) * 2;
                w = (r10 - r01) / s; x = (r02 + r20) / s; y = (r12 + r21) / s; z = 0.25 * s;
            }
            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-12) return new double[] { 0, 0, 0, 1 };
            return new[] { x / len, y / len, z / len, w / len };
        }

        /// <summary>Euler angles in degrees (rotation order: X first, then Y, then Z).</summary>
        public static double[] EulerFromQuat(double[] q)
        {
            double x = q[0], y = q[1], z = q[2], w = q[3];
            double sinr = 2 * (w * x + y * z), cosr = 1 - 2 * (x * x + y * y);
            double roll = Math.Atan2(sinr, cosr);
            double sinp = 2 * (w * y - z * x);
            double pitch = Math.Abs(sinp) >= 1 ? Math.Sign(sinp) * Math.PI / 2 : Math.Asin(sinp);
            double siny = 2 * (w * z + x * y), cosy = 1 - 2 * (y * y + z * z);
            double yaw = Math.Atan2(siny, cosy);
            const double k = 180.0 / Math.PI;
            return new[] { roll * k, pitch * k, yaw * k };
        }

        public static double[] QuatFromEuler(double xDeg, double yDeg, double zDeg)
        {
            const double k = Math.PI / 180.0 / 2.0;
            double cr = Math.Cos(xDeg * k), sr = Math.Sin(xDeg * k);
            double cp = Math.Cos(yDeg * k), sp = Math.Sin(yDeg * k);
            double cy = Math.Cos(zDeg * k), sy = Math.Sin(zDeg * k);
            return new[]
            {
                sr * cp * cy - cr * sp * sy,
                cr * sp * cy + sr * cp * sy,
                cr * cp * sy - sr * sp * cy,
                cr * cp * cy + sr * sp * sy
            };
        }

        public static double[] QuatFromAxisAngle(Vector3D axis, double radians)
        {
            axis.Normalize();
            double s = Math.Sin(radians / 2);
            return new[] { axis.X * s, axis.Y * s, axis.Z * s, Math.Cos(radians / 2) };
        }

        /// <summary>Row-vector matrix from translation / scale / quaternion.</summary>
        public static Matrix3D Compose(TRS t)
        {
            return EntityNode.FromTRS(
                new[] { (float)t.T[0], (float)t.T[1], (float)t.T[2] },
                new[] { (float)t.S[0], (float)t.S[1], (float)t.S[2] },
                new[] { (float)t.Q[0], (float)t.Q[1], (float)t.Q[2], (float)t.Q[3] });
        }
    }
}

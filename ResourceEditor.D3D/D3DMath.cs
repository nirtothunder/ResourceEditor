using System;

namespace ResourceEditor.D3D
{
    /// <summary>Row-major matrices with the row-vector convention (v * M), right-handed, depth 0..1 (Direct3D).</summary>
    internal static class D3DMath
    {
        public static float[] Identity()
        {
            return new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        }

        public static float[] Mul(float[] a, float[] b)
        {
            var r = new float[16];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                {
                    float s = 0;
                    for (int k = 0; k < 4; k++) s += a[i * 4 + k] * b[k * 4 + j];
                    r[i * 4 + j] = s;
                }
            return r;
        }

        private static float[] Norm(float[] v)
        {
            float l = (float)Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (l < 1e-12f) return new float[] { 0, 0, 1 };
            return new float[] { v[0] / l, v[1] / l, v[2] / l };
        }

        private static float[] Cross(float[] a, float[] b)
        {
            return new float[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        private static float Dot(float[] a, float[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        public static float[] LookAtRH(float[] eye, float[] target, float[] up)
        {
            float[] z = Norm(new[] { eye[0] - target[0], eye[1] - target[1], eye[2] - target[2] });
            float[] x = Cross(up, z);
            if (Dot(x, x) < 1e-10f) x = Cross(new float[] { 0, 1, 0 }, z);
            x = Norm(x);
            float[] y = Cross(z, x);
            return new float[]
            {
                x[0], y[0], z[0], 0,
                x[1], y[1], z[1], 0,
                x[2], y[2], z[2], 0,
                -Dot(x, eye), -Dot(y, eye), -Dot(z, eye), 1
            };
        }

        /// <summary>Perspective with a fixed HORIZONTAL field of view (like the WPF camera).</summary>
        public static float[] PerspectiveRH(float fovHorizontalDeg, float aspect, float near, float far)
        {
            float xs = 1f / (float)Math.Tan(fovHorizontalDeg * Math.PI / 360.0);
            float ys = xs * aspect;
            return new float[]
            {
                xs, 0, 0, 0,
                0, ys, 0, 0,
                0, 0, far / (near - far), -1,
                0, 0, near * far / (near - far), 0
            };
        }

        public static float[] OrthoRH(float width, float height, float near, float far)
        {
            return new float[]
            {
                2f / width, 0, 0, 0,
                0, 2f / height, 0, 0,
                0, 0, 1f / (near - far), 0,
                0, 0, near / (near - far), 1
            };
        }
    }
}

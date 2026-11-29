using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ResourceEditor.Core
{
    /// <summary>Animation channel: target (0 position, 1 orientation, 2 scale), key times and values.</summary>
    public sealed class AnimChannel
    {
        public int Target;       // 0 = position (3), 1 = orientation (4: x,y,z,w), 2 = scale (1)
        public int Dim;
        public bool Slerp;
        public float[] Times;
        public float[] Values;   // Times.Length * Dim

        /// <summary>Value at time t (like AnimationChannel::Evaluate in the engine).</summary>
        public void Evaluate(float t, float[] outData)
        {
            int n = Times.Length;
            if (n == 0) return;

            if (t <= Times[0] || n == 1) { Copy(0, outData); return; }
            if (t >= Times[n - 1]) { Copy(n - 1, outData); return; }

            // binary search for the first key with time > t
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Times[mid] > t) hi = mid; else lo = mid;
            }
            int k0 = lo, k1 = hi;
            float t0 = Times[k0], t1 = Times[k1];
            float f = t1 > t0 ? (t - t0) / (t1 - t0) : 0f;

            if (Slerp && Dim == 4)
            {
                SlerpQuat(k0, k1, f, outData);
            }
            else
            {
                for (int d = 0; d < Dim; d++)
                {
                    float v0 = Values[k0 * Dim + d], v1 = Values[k1 * Dim + d];
                    outData[d] = v0 + (v1 - v0) * f;
                }
            }
        }

        private void Copy(int k, float[] outData)
        {
            for (int d = 0; d < Dim; d++) outData[d] = Values[k * Dim + d];
        }

        private void SlerpQuat(int k0, int k1, float f, float[] o)
        {
            double ax = Values[k0 * 4], ay = Values[k0 * 4 + 1], az = Values[k0 * 4 + 2], aw = Values[k0 * 4 + 3];
            double bx = Values[k1 * 4], by = Values[k1 * 4 + 1], bz = Values[k1 * 4 + 2], bw = Values[k1 * 4 + 3];

            double dot = ax * bx + ay * by + az * bz + aw * bw;
            if (dot < 0) { dot = -dot; bx = -bx; by = -by; bz = -bz; bw = -bw; }

            double s0, s1;
            if (dot > 0.9995)
            {
                s0 = 1 - f; s1 = f;
            }
            else
            {
                double theta = Math.Acos(Math.Min(1.0, dot));
                double sinT = Math.Sin(theta);
                s0 = Math.Sin((1 - f) * theta) / sinT;
                s1 = Math.Sin(f * theta) / sinT;
            }

            double x = s0 * ax + s1 * bx, y = s0 * ay + s1 * by, z = s0 * az + s1 * bz, w = s0 * aw + s1 * bw;
            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-9) len = 1;
            o[0] = (float)(x / len); o[1] = (float)(y / len); o[2] = (float)(z / len); o[3] = (float)(w / len);
        }
    }

    public sealed class AnimTrack
    {
        public string Uid;
        public string Name;
        public readonly List<AnimChannel> Channels = new List<AnimChannel>();
    }

    /// <summary>
    /// DAVA animation (.anim, "DVAF"): a set of tracks keyed by node / joint uid.
    /// Channels: "DVAC" (float32) and "ACC2" (time and values as float32 / half / int8).
    /// </summary>
    public sealed class AnimClip
    {
        public string Path;
        public int Version;
        public float Duration;
        public readonly Dictionary<string, AnimTrack> Tracks = new Dictionary<string, AnimTrack>(StringComparer.Ordinal);
        public readonly List<KeyValuePair<string, float>> Markers = new List<KeyValuePair<string, float>>();

        /// <summary>Duration: from the header, or from the last key if the header has 0.</summary>
        public float EffectiveDuration
        {
            get
            {
                if (Duration > 0.0001f) return Duration;
                float m = 0;
                foreach (var t in Tracks.Values)
                    foreach (var c in t.Channels)
                        if (c.Times.Length > 0 && c.Times[c.Times.Length - 1] > m) m = c.Times[c.Times.Length - 1];
                return m;
            }
        }

        public static AnimClip Load(string path)
        {
            byte[] d = Dvpl.ReadAll(path);
            var clip = Parse(d);
            clip.Path = path;
            return clip;
        }

        // ---------- parsing ----------

        private static string ReadAlignedString(byte[] d, ref int p)
        {
            int start = p;
            while (p < d.Length && d[p] != 0) p++;
            string s = Encoding.UTF8.GetString(d, start, p - start);
            int len = p - start + 1;
            p = start + ((len + 3) & ~3);
            return s;
        }

        private static float Half(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, man = h & 0x3FF;
            double v;
            if (exp == 0) v = man * Math.Pow(2, -24);
            else if (exp == 31) v = man == 0 ? double.PositiveInfinity : double.NaN;
            else v = (1 + man / 1024.0) * Math.Pow(2, exp - 15);
            return (float)(sign == 1 ? -v : v);
        }

        public static AnimClip Parse(byte[] d)
        {
            if (d.Length < 24 || d[0] != 'D' || d[1] != 'V' || d[2] != 'A' || d[3] != 'F')
                throw new InvalidDataException("Not a DAVA animation (DVAF signature missing)");

            var clip = new AnimClip();
            clip.Version = (int)BitConverter.ToUInt32(d, 4);
            clip.Duration = BitConverter.ToSingle(d, 16);
            int nodeCount = (int)BitConverter.ToUInt32(d, 20);
            int p = 24;

            for (int i = 0; i < nodeCount; i++)
            {
                var track = new AnimTrack();
                track.Uid = ReadAlignedString(d, ref p);
                track.Name = ReadAlignedString(d, ref p);

                if (p + 8 > d.Length || d[p] != 'D' || d[p + 1] != 'V' || d[p + 2] != 'A' || d[p + 3] != 'T')
                    throw new InvalidDataException("Animation: expected a DVAT block at offset " + p);
                p += 4;
                int channels = (int)BitConverter.ToUInt32(d, p); p += 4;

                for (int c = 0; c < channels; c++)
                {
                    var ch = new AnimChannel();
                    ch.Target = d[p];
                    p += 4; // target + pad

                    string sig = Encoding.ASCII.GetString(d, p, 4);
                    p += 4;

                    if (sig == "DVAC")
                    {
                        ch.Dim = d[p];
                        int interp = d[p + 1];
                        int kc = (int)BitConverter.ToUInt32(d, p + 4);
                        p += 8;
                        ch.Slerp = (ch.Target == 1);
                        int stride = 4 * (ch.Dim + 1) + (interp == 3 ? 16 : 0);
                        ch.Times = new float[kc];
                        ch.Values = new float[kc * ch.Dim];
                        for (int k = 0; k < kc; k++)
                        {
                            ch.Times[k] = BitConverter.ToSingle(d, p);
                            for (int v = 0; v < ch.Dim; v++) ch.Values[k * ch.Dim + v] = BitConverter.ToSingle(d, p + 4 + v * 4);
                            p += stride;
                        }
                    }
                    else if (sig == "ACC2")
                    {
                        int timeKind = d[p], valKind = d[p + 1], keySize = d[p + 2];
                        int kc = (int)BitConverter.ToUInt32(d, p + 4);
                        p += 8;

                        ch.Dim = ch.Target == 0 ? 3 : ch.Target == 1 ? 4 : 1;
                        ch.Slerp = (ch.Target == 1);
                        int timeSize = timeKind == 1 ? 4 : 2;
                        int valSize = valKind == 1 ? 4 : valKind == 2 ? 2 : 1;
                        if (keySize != timeSize + ch.Dim * valSize)
                            throw new InvalidDataException("Animation ACC2: unexpected key size " + keySize);

                        ch.Times = new float[kc];
                        ch.Values = new float[kc * ch.Dim];
                        for (int k = 0; k < kc; k++)
                        {
                            int q = p;
                            ch.Times[k] = timeSize == 4 ? BitConverter.ToSingle(d, q) : Half(BitConverter.ToUInt16(d, q));
                            q += timeSize;
                            for (int v = 0; v < ch.Dim; v++)
                            {
                                float val;
                                if (valSize == 4) val = BitConverter.ToSingle(d, q);
                                else if (valSize == 2) val = Half(BitConverter.ToUInt16(d, q));
                                else val = ((sbyte)d[q]) / 127.0f;
                                ch.Values[k * ch.Dim + v] = val;
                                q += valSize;
                            }
                            p += keySize;
                        }
                    }
                    else
                    {
                        throw new InvalidDataException("Animation: unknown channel signature '" + sig + "'");
                    }
                    track.Channels.Add(ch);
                }
                clip.Tracks[track.Uid] = track;
            }

            if (p + 4 <= d.Length)
            {
                int marks = (int)BitConverter.ToUInt32(d, p); p += 4;
                for (int i = 0; i < marks && p < d.Length; i++)
                {
                    string id = ReadAlignedString(d, ref p);
                    if (p + 4 > d.Length) break;
                    clip.Markers.Add(new KeyValuePair<string, float>(id, BitConverter.ToSingle(d, p)));
                    p += 4;
                }
            }
            return clip;
        }
    }
}

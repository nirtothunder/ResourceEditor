using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace ResourceEditor.Core
{
    /// <summary>
    /// Armor thickness per zone from the vehicle XML (hull/armor, turrets0/&lt;turret&gt;/armor, .../guns/&lt;gun&gt;/armor).
    /// The zone number comes from the vertex HARD_JOINTINDEX: key armor_N.
    /// </summary>
    public sealed class ArmorData
    {
        public string Path;
        public Dictionary<string, double> Hull = new Dictionary<string, double>();
        public Dictionary<string, Dictionary<string, double>> Turrets = new Dictionary<string, Dictionary<string, double>>();
        public Dictionary<string, Dictionary<string, double>> Guns = new Dictionary<string, Dictionary<string, double>>();

        /// <summary>Maximum thickness (mm) over all zones - for a single color scale.</summary>
        public double MaxThickness
        {
            get
            {
                double m = 0;
                foreach (var d in AllSets())
                    foreach (var kv in d)
                        if (IsArmorKey(kv.Key) && kv.Value > m) m = kv.Value;
                return m;
            }
        }

        private IEnumerable<Dictionary<string, double>> AllSets()
        {
            yield return Hull;
            foreach (var t in Turrets.Values) yield return t;
            foreach (var g in Guns.Values) yield return g;
        }

        private static bool IsArmorKey(string k)
        {
            return k.StartsWith("armor_", StringComparison.OrdinalIgnoreCase) || k == "gun";
        }

        // ---------- Loading ----------

        public static ArmorData Load(string path)
        {
            byte[] bytes = Dvpl.ReadAll(path);
            XDocument doc;
            using (var ms = new MemoryStream(bytes, false))
                doc = XDocument.Load(ms);

            var root = doc.Root;
            var res = new ArmorData { Path = path };
            if (root == null) return res;

            var hull = root.Element("hull");
            if (hull != null) res.Hull = ParseArmorNode(hull.Element("armor"));

            var turrets0 = root.Element("turrets0");
            if (turrets0 != null)
            {
                foreach (var turret in turrets0.Elements())
                {
                    string tname = turret.Name.LocalName;
                    res.Turrets[tname] = ParseArmorNode(turret.Element("armor"));

                    var guns = turret.Element("guns");
                    if (guns != null)
                    {
                        foreach (var gun in guns.Elements())
                            res.Guns[gun.Name.LocalName] = ParseArmorNode(gun.Element("armor"));
                    }
                }
            }
            return res;
        }

        private static Dictionary<string, double> ParseArmorNode(XElement armor)
        {
            var res = new Dictionary<string, double>();
            if (armor == null) return res;

            foreach (var child in armor.Elements())
            {
                // text before nested tags, for example "105<vehicleDamageFactor>0.0</...>"
                string text = string.Concat(child.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
                double v;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) v = 0;
                res[child.Name.LocalName] = v;
            }
            return res;
        }

        // ---------- Matching with an entity ----------

        public static string DetectEntityType(string name)
        {
            string n = StripObjSuffix(name ?? "").ToLowerInvariant();
            if (n.StartsWith("hull")) return "hull";
            if (n.StartsWith("turret")) return "turret";
            if (n.StartsWith("gun")) return "gun";
            return "unknown";
        }

        private static string StripObjSuffix(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                string tail = name.Substring(dot + 1);
                if (tail.Length > 0 && tail.All(char.IsDigit)) return name.Substring(0, dot);
            }
            return name;
        }

        public Dictionary<string, double> ForEntity(string type, string name)
        {
            string ln = (name ?? "").ToLowerInvariant();
            if (type == "hull") return new Dictionary<string, double>(Hull);

            Dictionary<string, Dictionary<string, double>> set = null;
            if (type == "turret") set = Turrets;
            else if (type == "gun") set = Guns;
            if (set == null) return new Dictionary<string, double>();

            foreach (var kv in set)
            {
                string k = kv.Key.ToLowerInvariant();
                if (k == ln) return new Dictionary<string, double>(kv.Value);
                if (ln.Contains(k) || k.Contains(ln)) return new Dictionary<string, double>(kv.Value);
            }
            if (set.Count == 1) return new Dictionary<string, double>(set.Values.First());
            return new Dictionary<string, double>();
        }

        /// <summary>Thickness (mm) for each vertex by its zone; null if the entity has no armor data.</summary>
        public double[] ThicknessPerVertex(PolygonGroupData pg, string entityName)
        {
            if (pg.Zones == null) return null;
            string type = DetectEntityType(entityName);
            var armor = ForEntity(type, entityName);
            if (armor.Count == 0) return null;

            var res = new double[pg.Zones.Length];
            for (int i = 0; i < res.Length; i++)
            {
                int zone = (int)Math.Round(pg.Zones[i]);
                double t;
                if (armor.TryGetValue("armor_" + zone, out t)) res[i] = t;
                else if (type == "gun" && armor.TryGetValue("gun", out t)) res[i] = t;
                else res[i] = 0;
            }
            return res;
        }

        // ---------- Looking for the XML next to the scene ----------

        private static readonly string[] NationPrefixes =
        {
            "germany-", "ussr-", "usa-", "france-", "uk-", "china-", "japan-",
            "czech-", "poland-", "sweden-", "italy-", "other-"
        };

        private static readonly string[] Nations =
            { "germany", "ussr", "usa", "france", "uk", "china", "japan", "other" };

        private static string StripNationPrefix(string name)
        {
            string low = name.ToLowerInvariant();
            foreach (var p in NationPrefixes)
                if (low.StartsWith(p)) return name.Substring(p.Length);
            return name;
        }

        private static string FindDataRoot(string folder)
        {
            string cur = folder;
            for (int i = 0; i < 10; i++)
            {
                if (string.Equals(System.IO.Path.GetFileName(cur), "data", StringComparison.OrdinalIgnoreCase)) return cur;
                var parent = System.IO.Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || parent == cur) break;
                cur = parent;
            }
            cur = folder;
            for (int i = 0; i < 4; i++)
            {
                var parent = System.IO.Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || parent == cur) break;
                cur = parent;
            }
            return cur;
        }

        public static string FindForScene(string scenePath)
        {
            string full = System.IO.Path.GetFullPath(scenePath);
            string folder = System.IO.Path.GetDirectoryName(full) ?? ".";
            string baseName = System.IO.Path.GetFileName(full);
            if (baseName.EndsWith(".dvpl", StringComparison.OrdinalIgnoreCase)) baseName = baseName.Substring(0, baseName.Length - 5);
            if (baseName.EndsWith(".sc2", StringComparison.OrdinalIgnoreCase)) baseName = baseName.Substring(0, baseName.Length - 4);

            string shortName = StripNationPrefix(baseName);
            string dataRoot = FindDataRoot(folder);

            var cands = new List<string>
            {
                System.IO.Path.Combine(folder, baseName + ".xml.dvpl"),
                System.IO.Path.Combine(folder, baseName + ".xml"),
                System.IO.Path.Combine(folder, shortName + ".xml.dvpl"),
                System.IO.Path.Combine(folder, shortName + ".xml")
            };
            foreach (var nation in Nations)
            {
                string dir = System.IO.Path.Combine(dataRoot, "XML", "item_defs", "vehicles", nation);
                cands.Add(System.IO.Path.Combine(dir, shortName + ".xml.dvpl"));
                cands.Add(System.IO.Path.Combine(dir, shortName + ".xml"));
                cands.Add(System.IO.Path.Combine(dir, baseName + ".xml.dvpl"));
                cands.Add(System.IO.Path.Combine(dir, baseName + ".xml"));
            }
            foreach (var c in cands) if (File.Exists(c)) return c;
            return null;
        }

        // ---------- Palette: blue -> cyan -> green -> yellow -> red ----------

        public static Color ColorFor(double t01)
        {
            if (t01 < 0) t01 = 0;
            if (t01 > 1) t01 = 1;
            double hue = (1.0 - t01) * 240.0;   // 240 = blue, 0 = red
            return FromHsv(hue, 0.9, 1.0);
        }

        private static Color FromHsv(double h, double s, double v)
        {
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }

        /// <summary>Horizontal 256x1 gradient - sampled at u = thickness / max.</summary>
        public static BitmapSource MakeGradientBitmap()
        {
            const int w = 256;
            var pixels = new byte[w * 4];
            for (int i = 0; i < w; i++)
            {
                var c = ColorFor(i / (double)(w - 1));
                pixels[i * 4 + 0] = c.B;
                pixels[i * 4 + 1] = c.G;
                pixels[i * 4 + 2] = c.R;
                pixels[i * 4 + 3] = 255;
            }
            var bmp = BitmapSource.Create(w, 1, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            bmp.Freeze();
            return bmp;
        }
    }
}

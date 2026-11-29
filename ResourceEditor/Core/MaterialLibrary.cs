using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    /// <summary>
    /// Scene materials (NMaterial) -> WPF material with the albedo texture.
    /// Texture paths like "images/Name.tex" are looked up relative to the texture root (by default the scene folder).
    /// </summary>
    public sealed class MaterialLibrary
    {
        private static readonly string[] AlbedoSlots =
        {
            "basecolormap", "fulltiledtexture", "albedo", "colortexture", "tiletexture0", "texture0",
            "diffusetexture", "basecolortexture", "basetexture"
        };

        private static readonly string[] AlphaHints =
        {
            "transparent", "alphablend", "alpha_blend", "blend", "glass", "additive"
        };

        private static readonly string[] FoliageHints =
        {
            "speedtree", "spherical", "grass", "leaf", "foliage", "tree", "vegetation", "alphatest"
        };

        private readonly Dictionary<ulong, KeyedArchive> _mats;
        private readonly Dictionary<ulong, Material> _cache = new Dictionary<ulong, Material>();
        private readonly Dictionary<string, BitmapSource> _images = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        public string Root { get; private set; }
        public int TexturesLoaded { get; private set; }
        public readonly HashSet<string> Missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public MaterialLibrary(Sc2Scene scene, string textureRoot)
        {
            Root = textureRoot;
            _mats = scene.BuildMaterialIndex();
        }

        public int MaterialCount { get { return _mats.Count; } }

        public IEnumerable<KeyValuePair<ulong, KeyedArchive>> All() { return _mats; }

        public KeyedArchive GetNode(ulong id)
        {
            KeyedArchive n;
            return _mats.TryGetValue(id, out n) ? n : null;
        }

        /// <summary>Forgets the built WPF materials (after the material data was edited).</summary>
        public int Version { get; private set; }

        public void Invalidate()
        {
            _cache.Clear();
            _gpuTex.Clear();
            Version++;
        }

        /// <summary>First value of a property found on the material or its parents (blob [type][count][floats]), or null.</summary>
        public byte[] EffectiveProperty(ulong id, string name, out bool own)
        {
            own = true;
            var seen = new HashSet<ulong>();
            bool first = true;
            while (id != 0 && _mats.ContainsKey(id) && seen.Add(id))
            {
                var node = _mats[id];
                foreach (var src in new[] { node, node.GetArchive("configArchive_0") })
                {
                    if (src == null) continue;
                    var props = src.GetArchive("properties");
                    if (props == null) continue;
                    var v = props.Get(name);
                    if (v != null && v.Value is byte[]) { own = first; return (byte[])v.Value; }
                }
                first = false;
                var parent = node.Get("parentMaterialKey");
                id = parent == null ? 0 : EntityNode.IdToULong(parent);
            }
            return null;
        }

        /// <summary>Flags (defines) that are on for the material, merged over the parent chain (the child wins).</summary>
        public HashSet<string> EffectiveFlags(ulong id)
        {
            var chain = new List<KeyedArchive>();
            var seen = new HashSet<ulong>();
            while (id != 0 && _mats.ContainsKey(id) && seen.Add(id))
            {
                chain.Add(_mats[id]);
                var parent = _mats[id].Get("parentMaterialKey");
                id = parent == null ? 0 : EntityNode.IdToULong(parent);
            }
            var state = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                foreach (var src in new[] { chain[i].GetArchive("configArchive_0"), chain[i] })
                {
                    if (src == null) continue;
                    var f = src.GetArchive("flags");
                    if (f == null) continue;
                    foreach (var kv in f.Items) state[kv.Key] = f.GetInt(kv.Key) != 0;
                }
            }
            var res = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in state) if (kv.Value) res.Add(kv.Key);
            return res;
        }

        private readonly Dictionary<string, GpuTexture> _gpuTex = new Dictionary<string, GpuTexture>(StringComparer.OrdinalIgnoreCase);

        private GpuTexture LoadGpuTexture(string texPath, bool srgb)
        {
            if (string.IsNullOrEmpty(texPath)) return null;
            string key = texPath + (srgb ? "|s" : "|l");
            GpuTexture t;
            if (_gpuTex.TryGetValue(key, out t)) return t;
            var img = LoadImage(texPath);
            if (img != null)
            {
                int w = img.PixelWidth, h = img.PixelHeight;
                var px = new byte[w * h * 4];
                img.CopyPixels(px, w * 4, 0);
                t = new GpuTexture { Key = key, Width = w, Height = h, Bgra = px, Srgb = srgb };
            }
            _gpuTex[key] = t;
            return t;
        }

        private float[] PropValues(ulong id, string name, int dim, float[] def)
        {
            bool own;
            byte[] b = EffectiveProperty(id, name, out own);
            if (b == null || b.Length != 5 + 4 * dim || BitConverter.ToUInt32(b, 1) != 1) return def;
            var v = new float[dim];
            for (int i = 0; i < dim; i++) v[i] = BitConverter.ToSingle(b, 5 + 4 * i);
            return v;
        }

        private static bool HasAny(HashSet<string> set, params string[] names)
        {
            foreach (var n in names)
                foreach (var f in set)
                    if (string.Equals(f, n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Defines that are on for the material: template defaults + the material's flags (and the defines of enabled presets).</summary>
        public HashSet<string> ActiveDefines(ulong id)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            var tmpl = MaterialDefs.Instance.FindTemplate(ResolveFxName(id));
            if (tmpl != null) foreach (var d in tmpl.Defines) set.Add(d);
            foreach (var f in EffectiveFlags(id))
            {
                set.Add(f);
                if (tmpl != null)
                    foreach (var pr in tmpl.Presets)
                        if (string.Equals(pr.Key, f, StringComparison.OrdinalIgnoreCase))
                            foreach (var d in pr.Value) set.Add(d);
            }
            return set;
        }

        private float[] PropOrDefault(ulong id, ShaderDef sh, string name, int dim, float[] fallback)
        {
            var v = PropValues(id, name, dim, null);
            if (v != null) return v;
            if (sh != null)
            {
                foreach (var pd in sh.Props)
                    if (pd.Name == name && pd.Dim == dim) return pd.DefaultValues();
            }
            return fallback;
        }

        /// <summary>
        /// Material for the GPU renderer, following the original shaders: PBR materials (pbr shader: baseColorMap, baseNormalMap,
        /// baseRMMap, miscMap) and legacy materials (lit-materials: albedo with the specular mask in alpha, normalmap,
        /// inSpecularity, inGlossiness, metalFresnelReflectance). Emission only comes from the EMISSIVE_ALBEDO / EMISSIVE_COLOR defines.
        /// </summary>
        public GpuMaterial BuildGpuMaterial(ulong matId)
        {
            var m = new GpuMaterial();
            var defs = MaterialDefs.Instance;
            string fx = ResolveFxName(matId) ?? "";
            var tmpl = defs.FindTemplate(fx);
            var shader = defs.ShaderOf(tmpl);
            var tex = ResolveTextures(matId);
            var defines = ActiveDefines(matId);

            Func<string[], string> slot = names =>
            {
                foreach (var n in names)
                    foreach (var kv in tex)
                        if (string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(kv.Value)) return kv.Value;
                return null;
            };

            bool pbr;
            if (tmpl != null && tmpl.Shader != null) pbr = tmpl.Shader.IndexOf("pbr", StringComparison.OrdinalIgnoreCase) >= 0;
            else pbr = fx.IndexOf("pbr", StringComparison.OrdinalIgnoreCase) >= 0 || tex.ContainsKey("baseColorMap");
            m.ShadingModel = pbr ? 0 : 1;

            if (pbr)
            {
                m.BaseColor = LoadGpuTexture(slot(new[] { "baseColorMap", "albedo", "BC" }), true);
                m.Normal = LoadGpuTexture(slot(new[] { "baseNormalMap", "normalmap", "NM" }), false);
                m.RM = LoadGpuTexture(slot(new[] { "baseRMMap", "RM" }), false);
                m.Misc = LoadGpuTexture(slot(new[] { "miscMap", "MISC" }), false);
                m.BaseColorFactor = PropOrDefault(matId, shader, "baseColorFactor", 4, m.BaseColorFactor);
                m.RoughnessMetallicFactor = PropOrDefault(matId, shader, "roughnessMetallicFactor", 2, m.RoughnessMetallicFactor);
                // pbrUvScale / pbrUvOffset exist only with PBR_LIGHTMAP: they transform the SECOND uv set (lightmap), never the main one

                if (defines.Contains("EMISSIVE_ALBEDO"))
                {
                    m.EmissiveMode = 1;
                    m.EmissiveFactor = PropOrDefault(matId, shader, "emissiveAlbedoFactor", 1, new[] { 1f })[0];
                }
                else if (defines.Contains("EMISSIVE_COLOR"))
                {
                    m.EmissiveMode = 2;
                    m.Emissive = PropOrDefault(matId, shader, "emissiveColor", 3, new[] { 1f, 1f, 1f });
                }
            }
            else
            {
                m.BaseColor = LoadGpuTexture(slot(new[] { "albedo", "fullTiledTexture", "baseColorMap", "tileTexture0", "BC" }), false);
                m.Normal = LoadGpuTexture(slot(new[] { "normalmap", "baseNormalMap", "NM" }), false);
                m.Specularity = PropOrDefault(matId, shader, "inSpecularity", 1, new[] { 1f })[0];
                m.Glossiness = PropOrDefault(matId, shader, "inGlossiness", 1, new[] { 0.5f })[0];
                m.FresnelReflectance = PropOrDefault(matId, shader, "metalFresnelReflectance", 3, m.FresnelReflectance);
                m.NormalScale = PropOrDefault(matId, shader, "normalScale", 1, new[] { 1f })[0];
                if (defines.Contains("FLATALBEDO"))
                    m.BaseColorFactor = PropOrDefault(matId, shader, "flatColor", 4, m.BaseColorFactor);
            }

            m.AlphaTest = defines.Contains("ALPHATEST");
            m.AlphaBlend = defines.Contains("ALPHABLEND") || (NeedsAlpha(matId) && !m.AlphaTest);
            m.AlphaCutoff = defines.Contains("ALPHATESTVALUE") ? PropOrDefault(matId, shader, "alphatestThreshold", 1, new[] { 0.5f })[0] : 0.5f;
            return m;
        }

        /// <summary>Own + inherited textures of a material (slot -> path).</summary>
        public Dictionary<string, string> EffectiveTextures(ulong id) { return ResolveTextures(id); }

        // ---------- Parsing the material ----------

        private IEnumerable<KeyValuePair<string, string>> NodeTextures(KeyedArchive node)
        {
            var sources = new List<KeyedArchive>();
            var cfg = node.GetArchive("configArchive_0");
            if (cfg != null) sources.Add(cfg);
            sources.Add(node);

            foreach (var src in sources)
            {
                var t = src.GetArchive("textures");
                if (t == null) continue;
                foreach (var kv in t.Items)
                {
                    var s = kv.Value.Value as string;
                    if (s != null) yield return new KeyValuePair<string, string>(kv.Key, s);
                }
            }
        }

        private Dictionary<string, string> ResolveTextures(ulong id)
        {
            var res = new Dictionary<string, string>(StringComparer.Ordinal);
            var seen = new HashSet<ulong>();
            while (id != 0 && _mats.ContainsKey(id) && seen.Add(id))
            {
                var node = _mats[id];
                foreach (var kv in NodeTextures(node))
                    if (!res.ContainsKey(kv.Key)) res[kv.Key] = kv.Value;

                var parent = node.Get("parentMaterialKey");
                id = parent == null ? 0 : EntityNode.IdToULong(parent);
            }
            return res;
        }

        public string ResolveFxName(ulong id)
        {
            var seen = new HashSet<ulong>();
            while (id != 0 && _mats.ContainsKey(id) && seen.Add(id))
            {
                var node = _mats[id];
                string fx = node.GetString("fxName");
                if (!string.IsNullOrEmpty(fx)) return fx;
                var parent = node.Get("parentMaterialKey");
                id = parent == null ? 0 : EntityNode.IdToULong(parent);
            }
            return "";
        }

        /// <summary>True for blended / alpha-tested materials (their texture alpha is kept and they are drawn last).</summary>
        public bool NeedsAlpha(ulong matId)
        {
            string fx = ResolveFxName(matId).ToLowerInvariant();
            if (fx.Length == 0) return false;
            return AlphaHints.Any(h => fx.Contains(h)) || FoliageHints.Any(h => fx.Contains(h));
        }

        private static readonly string[] NotAlbedo = { "light", "normal", "misc", "rm", "mask", "detail", "cube", "env", "flow", "noise" };

        public string AlbedoPathFor(ulong matId)
        {
            var tex = ResolveTextures(matId);

            // exact slot names first (the PBR shader: baseColorMap)
            foreach (var cand in new[] { "baseColorMap", "albedo", "fullTiledTexture", "BC", "colorTexture", "tileTexture0", "diffuseTexture" })
                foreach (var kv in tex)
                    if (string.Equals(kv.Key, cand, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(kv.Value)) return kv.Value;

            // then a slot whose name contains one of the words, but never lightmaps / normal maps / misc / roughness-metallic maps
            foreach (var cand in AlbedoSlots)
                foreach (var kv in tex)
                {
                    string k = kv.Key.ToLowerInvariant();
                    if (!k.Contains(cand) || string.IsNullOrEmpty(kv.Value)) continue;
                    bool bad = false;
                    foreach (var n in NotAlbedo) if (k.Contains(n)) { bad = true; break; }
                    if (!bad) return kv.Value;
                }
            return null;
        }

        public Material Get(ulong matId)
        {
            Material m;
            if (_cache.TryGetValue(matId, out m)) return m;

            m = Build(matId);
            _cache[matId] = m;
            return m;
        }

        private Material Build(ulong matId)
        {
            string path = AlbedoPathFor(matId);
            if (path == null) return null;

            BitmapSource img = LoadImage(path);
            if (img == null) return null;

            bool keepAlpha = NeedsAlpha(matId);
            if (!keepAlpha)
            {
                string key = path + "|opaque";
                BitmapSource opaque;
                if (!_images.TryGetValue(key, out opaque))
                {
                    opaque = TextureLoader.ForceOpaque(img);
                    _images[key] = opaque;
                }
                img = opaque;
            }

            var brush = new ImageBrush(img)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1),
                Stretch = Stretch.Fill
            };
            brush.Freeze();

            var dm = new DiffuseMaterial(brush);
            dm.Freeze();
            return dm;
        }

        private BitmapSource LoadImage(string texRelPath)
        {
            BitmapSource img;
            if (_images.TryGetValue(texRelPath, out img)) return img;

            string file = TextureLoader.FindImage(Root, texRelPath);
            if (file != null) img = TextureLoader.Load(file);

            if (img != null) TexturesLoaded++;
            else Missing.Add(texRelPath);

            _images[texRelPath] = img;
            return img;
        }

        /// <summary>Material description for the Materials panel: name, shader, textures and whether they were found.</summary>
        public string Describe(ulong matId)
        {
            var sb = new System.Text.StringBuilder();
            KeyedArchive node;
            if (!_mats.TryGetValue(matId, out node))
            {
                sb.AppendLine("material #" + matId + " (not found in the scene)");
                return sb.ToString();
            }

            string name = node.GetString("materialName");
            sb.AppendLine("material: " + (string.IsNullOrEmpty(name) ? ("#" + matId) : name));
            string fx = ResolveFxName(matId);
            if (!string.IsNullOrEmpty(fx)) sb.AppendLine("  shader: " + fx);

            var tex = ResolveTextures(matId);
            foreach (var kv in tex.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string found = TextureLoader.FindImage(Root, kv.Value);
                sb.AppendLine("  " + kv.Key.PadRight(18) + kv.Value + (found != null ? "   ✓" : "   ✗ not found"));
            }
            return sb.ToString();
        }

        // ---------- Texture root ----------

        /// <summary>
        /// The folder that "images/..." paths are relative to: the nearest ancestor of the scene that has images / images_pbr,
        /// otherwise the scene folder itself.
        /// </summary>
        public static string DetectRoot(string scenePath)
        {
            string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(scenePath)) ?? ".";
            string dir = folder;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (HasImages(dir)) return dir;
                string data = System.IO.Path.Combine(dir, "Data");
                if (Directory.Exists(data) && HasImages(data)) return data;
                dir = System.IO.Path.GetDirectoryName(dir);
            }
            return folder;
        }

        private static bool HasImages(string dir)
        {
            try
            {
                return Directory.Exists(System.IO.Path.Combine(dir, "images")) ||
                       Directory.Exists(System.IO.Path.Combine(dir, "images_pbr"));
            }
            catch (Exception) { return false; }
        }
    }
}

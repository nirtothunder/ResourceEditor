using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ResourceEditor.Core
{
    public sealed class PropDef
    {
        public string Condition, Type, Name, Default, Comment;
        public int Dim
        {
            get
            {
                switch (Type)
                {
                    case "float": return 1;
                    case "float2": return 2;
                    case "float3": return 3;
                    case "float4": return 4;
                    default: return 0;
                }
            }
        }

        /// <summary>Default value parsed from the shader text, e.g. "float4(1.0, 1.0, 1.0, 1.0)" or "0.9".</summary>
        public float[] DefaultValues()
        {
            int dim = Dim;
            var res = new float[Math.Max(dim, 1)];
            if (string.IsNullOrEmpty(Default)) return res;
            string d = Default;
            int a = d.IndexOf('('), b = d.LastIndexOf(')');
            if (a >= 0 && b > a) d = d.Substring(a + 1, b - a - 1);
            var parts = d.Split(',');
            for (int i = 0; i < res.Length; i++)
            {
                double v;
                string t = parts[Math.Min(i, parts.Length - 1)].Trim().TrimEnd('f', 'F');
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) res[i] = (float)v;
            }
            return res;
        }
    }

    public sealed class SamplerDef
    {
        public string Condition, Type, Name, Comment;
    }

    public sealed class ShaderDef
    {
        public string Name;
        public List<PropDef> Props = new List<PropDef>();
        public List<SamplerDef> Samplers = new List<SamplerDef>();
    }

    public sealed class MaterialTemplate
    {
        public string Path;          // e.g. "PBR.material"
        public string Shader;        // e.g. "Default/pbr"
        public List<string> Defines = new List<string>();
        public List<KeyValuePair<string, List<string>>> Presets = new List<KeyValuePair<string, List<string>>>();
        public string DisplayName { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    /// <summary>
    /// Definitions of the engine materials (templates, shader properties and texture samplers with their
    /// activation conditions), extracted from the original game shaders. Drives the material editor.
    /// </summary>
    public sealed class MaterialDefs
    {
        public readonly Dictionary<string, ShaderDef> Shaders = new Dictionary<string, ShaderDef>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, MaterialTemplate> Templates = new Dictionary<string, MaterialTemplate>(StringComparer.OrdinalIgnoreCase);

        private static MaterialDefs _instance;

        public static MaterialDefs Instance
        {
            get
            {
                if (_instance == null) _instance = Load();
                return _instance;
            }
        }

        private static MaterialDefs Load()
        {
            var d = new MaterialDefs();
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ResourceEditor.MaterialDefs.txt"))
                {
                    if (s == null) return d;
                    using (var r = new StreamReader(s))
                    {
                        string line;
                        ShaderDef sh = null;
                        MaterialTemplate mt = null;
                        while ((line = r.ReadLine()) != null)
                        {
                            if (line.StartsWith("[SHADER "))
                            {
                                sh = new ShaderDef { Name = line.Substring(8, line.Length - 9) };
                                d.Shaders[sh.Name] = sh;
                                mt = null;
                            }
                            else if (line.StartsWith("[MATERIAL "))
                            {
                                mt = new MaterialTemplate { Path = line.Substring(10, line.Length - 11) };
                                d.Templates[mt.Path] = mt;
                                sh = null;
                            }
                            else if (sh != null && line.StartsWith("P|"))
                            {
                                var p = line.Split(new[] { '|' }, 6);
                                if (p.Length >= 5) sh.Props.Add(new PropDef { Condition = p[1], Type = p[2], Name = p[3], Default = p[4], Comment = p.Length > 5 ? p[5] : "" });
                            }
                            else if (sh != null && line.StartsWith("S|"))
                            {
                                var p = line.Split(new[] { '|' }, 5);
                                if (p.Length >= 4) sh.Samplers.Add(new SamplerDef { Condition = p[1], Type = p[2], Name = p[3], Comment = p.Length > 4 ? p[4] : "" });
                            }
                            else if (mt != null && line.StartsWith("shader=")) mt.Shader = line.Substring(7);
                            else if (mt != null && line.StartsWith("defines="))
                                mt.Defines = line.Substring(8).Split(',').Where(x => x.Length > 0).ToList();
                            else if (mt != null && line.StartsWith("preset="))
                            {
                                string v = line.Substring(7);
                                int c = v.IndexOf(':');
                                if (c > 0)
                                    mt.Presets.Add(new KeyValuePair<string, List<string>>(v.Substring(0, c), v.Substring(c + 1).Split(',').Where(x => x.Length > 0).ToList()));
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
            return d;
        }

        /// <summary>Finds the template of a material by its fxName ("~res:/Materials/PBR.material").</summary>
        public MaterialTemplate FindTemplate(string fxName)
        {
            if (string.IsNullOrEmpty(fxName)) return null;
            string k = fxName.Replace('\\', '/');
            int hash = k.IndexOf('#');
            if (hash > 0) k = k.Substring(0, hash);
            if (k.StartsWith("~res:/Materials/")) k = k.Substring("~res:/Materials/".Length);
            MaterialTemplate t;
            if (Templates.TryGetValue(k, out t)) return t;
            string file = System.IO.Path.GetFileName(k);
            return Templates.Values.FirstOrDefault(x => string.Equals(System.IO.Path.GetFileName(x.Path), file, StringComparison.OrdinalIgnoreCase));
        }

        public ShaderDef ShaderOf(MaterialTemplate t)
        {
            ShaderDef s;
            return (t != null && t.Shader != null && Shaders.TryGetValue(t.Shader, out s)) ? s : null;
        }

        // ---------- condition evaluation (#if expressions) ----------

        public static bool Eval(string cond, ISet<string> defines)
        {
            if (string.IsNullOrWhiteSpace(cond)) return true;
            try
            {
                var p = new Parser(cond, defines);
                return p.ParseOr() != 0;
            }
            catch (Exception) { return true; }
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;
            private readonly ISet<string> _def;

            public Parser(string s, ISet<string> def) { _s = s; _def = def; }

            private void Ws() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
            private bool Peek(string t) { Ws(); return string.CompareOrdinal(_s, _i, t, 0, t.Length) == 0; }
            private bool Take(string t) { if (Peek(t)) { _i += t.Length; return true; } return false; }

            public long ParseOr()
            {
                long v = ParseAnd();
                while (Take("||")) { long r = ParseAnd(); v = (v != 0 || r != 0) ? 1 : 0; }
                return v;
            }

            private long ParseAnd()
            {
                long v = ParseCmp();
                while (Take("&&")) { long r = ParseCmp(); v = (v != 0 && r != 0) ? 1 : 0; }
                return v;
            }

            private long ParseCmp()
            {
                long v = ParseUnary();
                while (true)
                {
                    if (Take("==")) { v = v == ParseUnary() ? 1 : 0; }
                    else if (Take("!=")) { v = v != ParseUnary() ? 1 : 0; }
                    else if (Take(">=")) { v = v >= ParseUnary() ? 1 : 0; }
                    else if (Take("<=")) { v = v <= ParseUnary() ? 1 : 0; }
                    else if (Peek(">") && !Peek(">>")) { Take(">"); v = v > ParseUnary() ? 1 : 0; }
                    else if (Peek("<") && !Peek("<<")) { Take("<"); v = v < ParseUnary() ? 1 : 0; }
                    else break;
                }
                return v;
            }

            private long ParseUnary()
            {
                Ws();
                if (Take("!")) return ParseUnary() == 0 ? 1 : 0;
                if (Take("("))
                {
                    long v = ParseOr();
                    Take(")");
                    return v;
                }
                Ws();
                int st = _i;
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
                if (_i == st) throw new FormatException();
                string tok = _s.Substring(st, _i - st);
                long n;
                if (long.TryParse(tok, out n)) return n;
                return _def.Contains(tok) ? 1 : 0;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using ResourceEditor.Core;

namespace ResourceEditor
{
    public sealed class PropRow
    {
        public string Key { get; set; }
        public string Type { get; set; }
        public string Value { get; set; }
    }

    /// <summary>Properties of the selected entity: name, transform, components, raw archive.</summary>
    public sealed class PropertiesPanel : ScrollViewer
    {
        private SceneDocument _doc;
        private EntityNode _node;
        private bool _updating;

        private TextBox _nameBox;
        private TextBox[] _tf = new TextBox[9];   // translation xyz, rotation xyz (degrees), scale xyz

        public PropertiesPanel()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Show(null, null);
        }

        public void Show(SceneDocument doc, EntityNode node)
        {
            _doc = doc;
            _node = node;
            Build();
        }

        /// <summary>Refresh values without rebuilding (after Undo/Redo/move).</summary>
        public void Refresh()
        {
            if (_node == null || _nameBox == null) return;
            _updating = true;
            _nameBox.Text = _node.Name;
            if (_tf[0] != null)
            {
                var t = _node.GetLocalTRS();
                var eu = MathUtil.EulerFromQuat(t.Q);
                for (int i = 0; i < 3; i++)
                {
                    _tf[i].Text = Fmt(t.T[i]);
                    _tf[3 + i].Text = Fmt(eu[i]);
                    _tf[6 + i].Text = Fmt(t.S[i]);
                }
            }
            _updating = false;
        }

        private static string Fmt(double v)
        {
            return v.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private void Build()
        {
            _nameBox = null;
            _tf = new TextBox[9];
            var root = new StackPanel { Margin = new Thickness(8) };
            Content = root;

            if (_node == null)
            {
                root.Children.Add(new TextBlock { Text = "Nothing selected", Opacity = 0.6 });
                return;
            }

            // --- General ---
            var general = new GroupBox { Header = "Entity", Margin = new Thickness(0, 0, 0, 8) };
            var g = new Grid { Margin = new Thickness(6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddLabel(g, 0, "Class");
            AddValue(g, 0, string.IsNullOrEmpty(_node.ClassName) ? "-" : _node.ClassName);

            AddLabel(g, 1, "Name");
            _nameBox = new TextBox { Text = _node.Name, Margin = new Thickness(0, 2, 0, 2) };
            _nameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) CommitName(); };
            _nameBox.LostFocus += (s, e) => CommitName();
            Grid.SetRow(_nameBox, 1); Grid.SetColumn(_nameBox, 1);
            g.Children.Add(_nameBox);

            AddLabel(g, 2, "Id");
            AddValue(g, 2, _node.Id.ToString(CultureInfo.InvariantCulture));

            AddLabel(g, 3, "Flags");
            AddValue(g, 3, "0x" + _node.Flags.ToString("X"));

            general.Content = g;
            root.Children.Add(general);

            // --- Transform ---
            if (_node.HasTransform)
            {
                var tr = new GroupBox { Header = "Transform (local)", Margin = new Thickness(0, 0, 0, 8) };
                var tg = new Grid { Margin = new Thickness(6) };
                tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                for (int c = 0; c < 3; c++) tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int r = 0; r < 3; r++) tg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                string[] labels = { "Translation", "Rotation (deg)", "Scale" };
                var t0 = _node.GetLocalTRS();
                var eu = MathUtil.EulerFromQuat(t0.Q);
                for (int r = 0; r < 3; r++)
                {
                    var lbl = new TextBlock { Text = labels[r], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
                    Grid.SetRow(lbl, r); Grid.SetColumn(lbl, 0);
                    tg.Children.Add(lbl);
                    for (int c = 0; c < 3; c++)
                    {
                        double v = r == 0 ? t0.T[c] : (r == 1 ? eu[c] : t0.S[c]);
                        var tb = MakeNum(Fmt(v), r, c + 1);
                        _tf[r * 3 + c] = tb;
                        tg.Children.Add(tb);
                    }
                }
                tr.Content = tg;
                root.Children.Add(tr);
            }

            // --- Readable descriptions of light, camera, effects, sound, animation ---
            AddDetails(root);

            // --- Components (raw data) ---
            foreach (var kv in _node.Components())
                root.Children.Add(MakeArchiveExpander("Component: " + kv.Key, kv.Value, false));

            // --- Raw archive ---
            root.Children.Add(MakeArchiveExpander("Archive (all keys)", _node.Archive, false));
        }

        private TextBox MakeNum(string text, int row, int col)
        {
            var tb = new TextBox { Text = text, Margin = new Thickness(2, 1, 2, 1) };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, col);
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) CommitTransform(); };
            tb.LostFocus += (s, e) => CommitTransform();
            return tb;
        }

        private static void AddLabel(Grid g, int row, string text)
        {
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(t, row); Grid.SetColumn(t, 0);
            g.Children.Add(t);
        }

        private static void AddValue(Grid g, int row, string text)
        {
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(t, row); Grid.SetColumn(t, 1);
            g.Children.Add(t);
        }

        private Expander MakeArchiveExpander(string header, KeyedArchive a, bool expanded)
        {
            var rows = new List<PropRow>();
            foreach (var key in a.Items.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var v = a.Items[key];
                rows.Add(new PropRow { Key = key, Type = v.Type.ToString(), Value = v.ToString() });
            }

            var lv = new ListView { ItemsSource = rows, MaxHeight = 260, Margin = new Thickness(0, 2, 0, 6) };
            var gv = new GridView();
            gv.Columns.Add(new GridViewColumn { Header = "Key", Width = 120, DisplayMemberBinding = new System.Windows.Data.Binding("Key") });
            gv.Columns.Add(new GridViewColumn { Header = "Type", Width = 70, DisplayMemberBinding = new System.Windows.Data.Binding("Type") });
            gv.Columns.Add(new GridViewColumn { Header = "Value", Width = 180, DisplayMemberBinding = new System.Windows.Data.Binding("Value") });
            lv.View = gv;

            return new Expander { Header = header, IsExpanded = expanded, Content = lv, Margin = new Thickness(0, 0, 0, 4) };
        }


        // ---------- Readable descriptions ----------

        private static readonly string[] LightTypes = { "Directional", "Spot", "Point", "Sky", "Ambient" };

        private void AddDetails(StackPanel root)
        {
            foreach (var kv in _node.Components())
            {
                switch (kv.Key)
                {
                    case "LightComponent": root.Children.Add(MakeLightEditor(kv.Value)); break;
                    case "ParticleEffectComponent": root.Children.Add(MakeEffectBox(kv.Value)); break;
                    case "CameraComponent": root.Children.Add(MakeCameraEditor(kv.Value)); break;
                    case "SoundComponent": root.Children.Add(MakeFlatBox("Sound", kv.Value, null)); break;
                    case "MotionComponent": root.Children.Add(MakeFlatBox("Motion (animation)", kv.Value, null)); break;
                    case "SkeletonComponent": root.Children.Add(MakeSkeletonBox(kv.Value)); break;
                }
            }
        }

        private static string F(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static float GetFloat(KeyedArchive a, string key, float def)
        {
            var v = a.Get(key);
            if (v == null) return def;
            try
            {
                if (v.Value is float) return (float)v.Value;
                if (v.Value is double) return (float)(double)v.Value;
                if (v.Value is string || v.Value is byte[] || v.Value is float[] || v.Value is KeyedArchive) return def;
                return Convert.ToSingle(v.Value, CultureInfo.InvariantCulture);
            }
            catch (Exception) { return def; }
        }

        private static GroupBox NewBox(string header, out Grid grid)
        {
            grid = new Grid { Margin = new Thickness(6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return new GroupBox { Header = header, Margin = new Thickness(0, 0, 0, 8), Content = grid };
        }

        private static void AddRow(Grid g, string label, string value)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Opacity = 0.7, Margin = new Thickness(0, 1, 6, 1), TextWrapping = TextWrapping.Wrap };
            var v = new TextBlock { Text = value, Margin = new Thickness(0, 1, 0, 1), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, row); Grid.SetColumn(l, 0);
            Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
        }

        private static void AddColorRow(Grid g, string label, float r, float gr, float b)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            byte rb = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(r * 255)));
            byte gb = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(gr * 255)));
            byte bb = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(b * 255)));

            var l = new TextBlock { Text = label, Opacity = 0.7, Margin = new Thickness(0, 1, 6, 1) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            sp.Children.Add(new System.Windows.Controls.Border
            {
                Width = 22, Height = 14, Margin = new Thickness(0, 0, 8, 0),
                BorderThickness = new Thickness(1),
                BorderBrush = System.Windows.Media.Brushes.Gray,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(rb, gb, bb))
            });
            sp.Children.Add(new TextBlock
            {
                Text = string.Format("{0}, {1}, {2}   #{3:X2}{4:X2}{5:X2}   ({6}, {7}, {8})", rb, gb, bb, rb, gb, bb, F(r), F(gr), F(b))
            });
            Grid.SetRow(l, row); Grid.SetColumn(l, 0);
            Grid.SetRow(sp, row); Grid.SetColumn(sp, 1);
            g.Children.Add(l); g.Children.Add(sp);
        }

        private static GroupBox MakeLightBox(KeyedArchive lc)
        {
            Grid g;
            var box = NewBox("Light", out g);
            var light = lc.GetArchive("lc.light");
            if (light == null)
            {
                AddRow(g, "Data", "no lc.light in the component");
                return box;
            }

            int type = light.GetInt("type", 2);
            AddRow(g, "Type", (type >= 0 && type < LightTypes.Length) ? LightTypes[type] : ("unknown (" + type + ")"));
            AddColorRow(g, "Color", GetFloat(light, "color.r", 1f), GetFloat(light, "color.g", 1f), GetFloat(light, "color.b", 1f));
            AddColorRow(g, "Ambient color", GetFloat(light, "ambColor.r", 0f), GetFloat(light, "ambColor.g", 0f), GetFloat(light, "ambColor.b", 0f));
            AddRow(g, "Intensity", F(GetFloat(light, "intensity", 1f)));
            AddRow(g, "Flags", "0x" + light.GetUInt("flags").ToString("X") + (((light.GetUInt("flags") & 1) != 0) ? "  (dynamic)" : ""));

            var rest = new List<KeyValuePair<string, string>>();
            Flatten(light, "", rest, 0);
            var shown = new HashSet<string> { "type", "color.r", "color.g", "color.b", "color.a", "ambColor.r", "ambColor.g", "ambColor.b", "ambColor.a", "intensity", "flags", "##name" };
            foreach (var kv in rest)
                if (!shown.Contains(kv.Key)) AddRow(g, kv.Key, kv.Value);
            return box;
        }

        private static GroupBox MakeEffectBox(KeyedArchive pe)
        {
            Grid g;
            var box = NewBox("Particle Effect", out g);

            var list = pe.GetArray("pe.emitters");
            AddRow(g, "Emitters", (list == null ? 0 : list.Count).ToString());

            if (list != null)
            {
                int i = 0;
                foreach (var v in list)
                {
                    var em = v.Value as KeyedArchive;
                    if (em == null) continue;
                    var data = em.GetArray("emitter.data");
                    var d0 = (data != null && data.Count > 0) ? data[0].Value as KeyedArchive : null;
                    string id = d0 == null ? "?" : d0.GetInt("emitter.id").ToString();
                    string q = d0 == null ? "" : d0.GetString("emitter.quality");

                    var pos = em.GetFloats("emitter.position");
                    var scl = em.GetFloats("emitter.scale");
                    string text = "id " + id + (string.IsNullOrEmpty(q) ? "" : "  [" + q + "]");
                    if (pos != null && pos.Length >= 3) text += "\nposition (" + F(pos[0]) + ", " + F(pos[1]) + ", " + F(pos[2]) + ")";
                    if (scl != null && scl.Length >= 3) text += "\nscale (" + F(scl[0]) + ", " + F(scl[1]) + ", " + F(scl[2]) + ")";
                    AddRow(g, "Emitter " + (i++), text);
                }
            }

            var rest = new List<KeyValuePair<string, string>>();
            foreach (var key in pe.Items.Keys)
            {
                if (key == "pe.emitters" || key == "comp.typename") continue;
                var vv = pe.Items[key];
                if (vv.Value is KeyedArchive || vv.Value is List<Variant>) continue;
                rest.Add(new KeyValuePair<string, string>(key, vv.ToString()));
            }
            rest.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (var kv in rest) AddRow(g, kv.Key, kv.Value);

            AddRow(g, "Texture / color",
                "not stored in the scene: the emitter only has an id. Particle parameters (sprites, colors, lifetime) are in the effect library, which is not inside the scene.");
            return box;
        }

        private static GroupBox MakeSkeletonBox(KeyedArchive sk)
        {
            Grid g;
            var box = NewBox("Skeleton", out g);
            var joints = sk.GetArchive("joints");
            uint count = sk.GetUInt("jointsCount", 0);
            if (count == 0 && joints != null) count = (uint)joints.Items.Count;
            AddRow(g, "Joints", count.ToString());

            if (joints != null)
            {
                var names = new List<string>();
                for (uint i = 0; i < count && i < 12; i++)
                {
                    var j = joints.GetArchive(i.ToString("D4"));
                    if (j != null) names.Add(j.GetString("joint.name"));
                }
                AddRow(g, "First joints", string.Join(", ", names) + (count > 12 ? ", ..." : ""));
            }
            AddRow(g, "Animation", "see the Animation tab on the right");
            return box;
        }

        private static GroupBox MakeFlatBox(string title, KeyedArchive comp, HashSet<string> skip)
        {
            Grid g;
            var box = NewBox(title, out g);
            var lines = new List<KeyValuePair<string, string>>();
            Flatten(comp, "", lines, 0);
            int shown = 0;
            foreach (var kv in lines)
            {
                if (kv.Key == "comp.typename") continue;
                if (skip != null && skip.Contains(kv.Key)) continue;
                AddRow(g, kv.Key, kv.Value);
                if (++shown >= 60) { AddRow(g, "...", "(the rest is in the raw data below)"); break; }
            }
            if (shown == 0) AddRow(g, "Data", "empty");
            return box;
        }

        private static void Flatten(KeyedArchive a, string prefix, List<KeyValuePair<string, string>> res, int depth)
        {
            var keys = new List<string>(a.Items.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var k in keys)
            {
                var v = a.Items[k];
                string name = prefix + k;
                var sub = v.Value as KeyedArchive;
                var arr = v.Value as List<Variant>;
                if (sub != null)
                {
                    if (depth < 3) Flatten(sub, name + ".", res, depth + 1);
                    else res.Add(new KeyValuePair<string, string>(name, v.ToString()));
                }
                else if (arr != null)
                {
                    for (int i = 0; i < arr.Count && i < 20; i++)
                    {
                        var ea = arr[i].Value as KeyedArchive;
                        if (ea != null && depth < 3) Flatten(ea, name + "[" + i + "].", res, depth + 1);
                        else res.Add(new KeyValuePair<string, string>(name + "[" + i + "]", arr[i].ToString()));
                    }
                    if (arr.Count > 20) res.Add(new KeyValuePair<string, string>(name, "... total " + arr.Count));
                }
                else
                {
                    res.Add(new KeyValuePair<string, string>(name, v.ToString()));
                }
            }
        }

        // ---------- Applying changes ----------

        private void CommitName()
        {
            if (_updating || _doc == null || _node == null || _nameBox == null) return;
            if (_nameBox.Text != _node.Name) _doc.Rename(_node, _nameBox.Text);
        }

        private static bool TryParse(string s, out double v)
        {
            return double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        private void CommitTransform()
        {
            if (_updating || _doc == null || _node == null || _tf[0] == null) return;
            var v = new double[9];
            for (int i = 0; i < 9; i++)
            {
                if (!TryParse(_tf[i].Text, out v[i])) { Refresh(); return; }
            }
            var old = _node.GetLocalTRS();
            var nw = new TRS
            {
                T = new[] { v[0], v[1], v[2] },
                Q = MathUtil.QuatFromEuler(v[3], v[4], v[5]),
                S = new[] { v[6], v[7], v[8] }
            };

            // keep the stored quaternion when the Euler angles were not changed (avoids tiny drift)
            var oldEuler = MathUtil.EulerFromQuat(old.Q);
            if (Math.Abs(oldEuler[0] - v[3]) < 1e-3 && Math.Abs(oldEuler[1] - v[4]) < 1e-3 && Math.Abs(oldEuler[2] - v[5]) < 1e-3) nw.Q = old.Q;

            bool same = true;
            for (int i = 0; i < 3; i++)
                if (Math.Abs(old.T[i] - nw.T[i]) > 1e-9 || Math.Abs(old.S[i] - nw.S[i]) > 1e-9) same = false;
            for (int i = 0; i < 4; i++)
                if (Math.Abs(old.Q[i] - nw.Q[i]) > 1e-9) same = false;
            if (same) return;
            _doc.SetTransform(_node, old, nw);
        }

        // ---------- editing of archives (undoable) ----------

        private void EditArchive(string title, KeyedArchive target, Action<KeyedArchive> mutate)
        {
            if (_updating || _doc == null) return;
            var old = target.Clone();
            var after = target.Clone();
            mutate(after);
            _doc.Edit(title, () => ReplaceItems(target, after), () => ReplaceItems(target, old));
        }

        private static void ReplaceItems(KeyedArchive target, KeyedArchive src)
        {
            target.Items.Clear();
            foreach (var kv in src.Items) target.Items[kv.Key] = kv.Value.Clone();
        }

        private TextBox AddFloatRow(Grid g, string label, double value, Action<double> commit)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Opacity = 0.7, Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
            var tb = new TextBox { Text = Fmt(value), Margin = new Thickness(0, 1, 0, 1) };
            string last = tb.Text;
            Action go = () =>
            {
                if (tb.Text == last) return;
                double v;
                if (!TryParse(tb.Text, out v)) { tb.Text = last; return; }
                last = tb.Text;
                commit(v);
            };
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) go(); };
            tb.LostFocus += (s, e) => go();
            Grid.SetRow(l, row); Grid.SetColumn(l, 0);
            Grid.SetRow(tb, row); Grid.SetColumn(tb, 1);
            g.Children.Add(l); g.Children.Add(tb);
            return tb;
        }

        private void AddColorEditor(Grid g, string label, KeyedArchive target, string prefix, string title)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Opacity = 0.7, Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };

            float r0 = GetFloat(target, prefix + ".r", 1f), g0 = GetFloat(target, prefix + ".g", 1f), b0 = GetFloat(target, prefix + ".b", 1f);
            Func<float, int> to255 = f => Math.Max(0, Math.Min(255, (int)Math.Round(f * 255)));

            var swatch = new System.Windows.Controls.Border
            {
                Width = 22, Height = 18, Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1),
                BorderBrush = System.Windows.Media.Brushes.Gray,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)to255(r0), (byte)to255(g0), (byte)to255(b0)))
            };
            var boxes = new TextBox[3];
            var vals = new[] { to255(r0), to255(g0), to255(b0) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            sp.Children.Add(swatch);
            for (int i = 0; i < 3; i++)
            {
                boxes[i] = new TextBox { Text = vals[i].ToString(), Width = 38, Margin = new Thickness(0, 0, 4, 0) };
                sp.Children.Add(boxes[i]);
            }
            var hex = new TextBox { Width = 70, Text = string.Format("#{0:X2}{1:X2}{2:X2}", vals[0], vals[1], vals[2]) };
            sp.Children.Add(hex);
            var pickBtn = new Button { Content = "Pick...", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(6, 0, 6, 0) };
            sp.Children.Add(pickBtn);

            Action<int, int, int> apply = (r, gg, b) =>
            {
                r = Math.Max(0, Math.Min(255, r)); gg = Math.Max(0, Math.Min(255, gg)); b = Math.Max(0, Math.Min(255, b));
                bool prev = _updating;
                _updating = true;
                boxes[0].Text = r.ToString(); boxes[1].Text = gg.ToString(); boxes[2].Text = b.ToString();
                hex.Text = string.Format("#{0:X2}{1:X2}{2:X2}", r, gg, b);
                swatch.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)r, (byte)gg, (byte)b));
                _updating = prev;
                EditArchive(title, target, a =>
                {
                    a.Set(prefix + ".r", VType.Float, r / 255f);
                    a.Set(prefix + ".g", VType.Float, gg / 255f);
                    a.Set(prefix + ".b", VType.Float, b / 255f);
                });
            };
            Action fromBoxes = () =>
            {
                int r, gg, b;
                if (int.TryParse(boxes[0].Text, out r) && int.TryParse(boxes[1].Text, out gg) && int.TryParse(boxes[2].Text, out b))
                {
                    if (r != vals[0] || gg != vals[1] || b != vals[2]) { vals[0] = r; vals[1] = gg; vals[2] = b; apply(r, gg, b); }
                }
            };
            Action openPicker = () =>
            {
                System.Windows.Media.Color picked;
                var cur = System.Windows.Media.Color.FromRgb((byte)vals[0], (byte)vals[1], (byte)vals[2]);
                if (ColorPickerWindow.Pick(Window.GetWindow(this), cur, false, out picked))
                {
                    vals[0] = picked.R; vals[1] = picked.G; vals[2] = picked.B;
                    apply(picked.R, picked.G, picked.B);
                }
            };
            pickBtn.Click += (s, e) => openPicker();
            swatch.MouseLeftButtonUp += (s, e) => openPicker();
            swatch.Cursor = System.Windows.Input.Cursors.Hand;
            foreach (var bx in boxes)
            {
                bx.KeyDown += (s, e) => { if (e.Key == Key.Enter) fromBoxes(); };
                bx.LostFocus += (s, e) => fromBoxes();
            }
            Action fromHex = () =>
            {
                string h = (hex.Text ?? "").Trim().TrimStart('#');
                if (h.Length != 6) return;
                int rgb;
                if (!int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return;
                int r = (rgb >> 16) & 255, gg = (rgb >> 8) & 255, b = rgb & 255;
                if (r != vals[0] || gg != vals[1] || b != vals[2]) { vals[0] = r; vals[1] = gg; vals[2] = b; apply(r, gg, b); }
            };
            hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) fromHex(); };
            hex.LostFocus += (s, e) => fromHex();

            Grid.SetRow(l, row); Grid.SetColumn(l, 0);
            Grid.SetRow(sp, row); Grid.SetColumn(sp, 1);
            g.Children.Add(l); g.Children.Add(sp);
        }

        private GroupBox MakeLightEditor(KeyedArchive lc)
        {
            Grid g;
            var box = NewBox("Light", out g);
            var light = lc.GetArchive("lc.light");
            if (light == null)
            {
                AddRow(g, "Data", "no lc.light in the component");
                return box;
            }

            // type
            int trow = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tl = new TextBlock { Text = "Type", Opacity = 0.7, Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
            var combo = new ComboBox { Margin = new Thickness(0, 1, 0, 1) };
            foreach (var n in LightTypes) combo.Items.Add(n);
            int type = light.GetInt("type", 2);
            combo.SelectedIndex = (type >= 0 && type < LightTypes.Length) ? type : 2;
            combo.SelectionChanged += (s, e) =>
            {
                if (_updating || combo.SelectedIndex < 0) return;
                int idx = combo.SelectedIndex;
                if (idx == light.GetInt("type", 2)) return;
                EditArchive("Light type", light, a => a.Set("type", VType.Int32, idx));
            };
            Grid.SetRow(tl, trow); Grid.SetColumn(tl, 0);
            Grid.SetRow(combo, trow); Grid.SetColumn(combo, 1);
            g.Children.Add(tl); g.Children.Add(combo);

            AddColorEditor(g, "Color", light, "color", "Light color");
            AddColorEditor(g, "Ambient color", light, "ambColor", "Light ambient color");
            AddFloatRow(g, "Intensity", GetFloat(light, "intensity", 1f), v => EditArchive("Light intensity", light, a => a.Set("intensity", VType.Float, (float)v)));
            AddFloatRow(g, "Radius", GetFloat(light, "radius", 8f), v => EditArchive("Light radius", light, a => a.Set("radius", VType.Float, (float)v)));
            AddFloatRow(g, "Falloff exponent", GetFloat(light, "falloffExponent", 4f), v => EditArchive("Light falloff", light, a => a.Set("falloffExponent", VType.Float, (float)v)));

            int frow = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var dyn = new CheckBox { Content = "Dynamic", IsChecked = (light.GetUInt("flags") & 1) != 0, Margin = new Thickness(0, 3, 0, 1) };
            dyn.Click += (s, e) =>
            {
                bool on = dyn.IsChecked == true;
                EditArchive("Light flags", light, a =>
                {
                    uint f = a.GetUInt("flags");
                    a.Set("flags", VType.UInt32, on ? (f | 1u) : (f & ~1u));
                });
            };
            Grid.SetRow(dyn, frow); Grid.SetColumn(dyn, 1);
            g.Children.Add(dyn);
            return box;
        }

        private GroupBox MakeCameraEditor(KeyedArchive cc)
        {
            Grid g;
            var box = NewBox("Camera", out g);
            var cam = cc.GetArchive("cc.camera");

            Action<string, string, float> setFloat = null;
            AddFloatRow(g, "Field of view", GetFloat(cc, "cc.fov", 70f), v => EditArchive("Camera FOV", cc, a =>
            {
                a.Set("cc.fov", VType.Float, (float)v);
                var c = a.GetArchive("cc.camera");
                if (c != null) c.Set("cam.fov", VType.Float, (float)v);
            }));
            AddFloatRow(g, "Near plane", GetFloat(cc, "cc.znear", 1f), v => EditArchive("Camera near", cc, a =>
            {
                a.Set("cc.znear", VType.Float, (float)v);
                var c = a.GetArchive("cc.camera");
                if (c != null) c.Set("cam.znear", VType.Float, (float)v);
            }));
            AddFloatRow(g, "Far plane", GetFloat(cc, "cc.zfar", 5000f), v => EditArchive("Camera far", cc, a =>
            {
                a.Set("cc.zfar", VType.Float, (float)v);
                var c = a.GetArchive("cc.camera");
                if (c != null) c.Set("cam.zfar", VType.Float, (float)v);
            }));
            AddFloatRow(g, "Ortho width", GetFloat(cc, "cc.orthoWidth", 35f), v => EditArchive("Camera ortho width", cc, a =>
            {
                a.Set("cc.orthoWidth", VType.Float, (float)v);
                var c = a.GetArchive("cc.camera");
                if (c != null) c.Set("cam.orthoWidth", VType.Float, (float)v);
            }));

            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var vv = cc.Get("cc.isOrtho");
            bool isOrtho = vv != null && vv.Value is bool && (bool)vv.Value;
            var chk = new CheckBox { Content = "Orthographic", IsChecked = isOrtho, Margin = new Thickness(0, 3, 0, 1) };
            chk.Click += (s, e) =>
            {
                bool on = chk.IsChecked == true;
                EditArchive("Camera projection", cc, a =>
                {
                    a.Set("cc.isOrtho", VType.Boolean, on);
                    var c = a.GetArchive("cc.camera");
                    if (c != null) c.Set("cam.isOrtho", VType.Boolean, on);
                });
            };
            Grid.SetRow(chk, row); Grid.SetColumn(chk, 1);
            g.Children.Add(chk);
            return box;
        }
    }
}

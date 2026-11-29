using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ResourceEditor.Core;

namespace ResourceEditor
{
    /// <summary>
    /// Material editor: name, shader (fxName), parent, flags, texture slots (with previews) and properties
    /// (float / vector / color). Every edit is undoable and is saved with the scene.
    /// </summary>
    public sealed class MaterialEditorPanel : ScrollViewer
    {
        private Func<EntityNode, int> _lodOf;
        private SceneDocument _doc;
        private MaterialLibrary _lib;
        private EntityNode _sel;
        private ulong _cur;
        private List<ulong> _ids = new List<ulong>();
        private bool _selfChange;
        private bool _building;

        private readonly ComboBox _combo = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        private readonly StackPanel _body = new StackPanel();

        private static readonly string[] KnownSlots =
        {
            "albedo", "baseColorMap", "normalmap", "normalMap", "roughnessMetallicMap", "emissiveMap", "miscMap",
            "detail", "tileTexture0", "fullTiledTexture", "lightmap", "alphamask", "cubemap"
        };

        public MaterialEditorPanel()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            var root = new StackPanel { Margin = new Thickness(8) };
            root.Children.Add(new TextBlock { Text = "Material", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) });
            root.Children.Add(_combo);
            root.Children.Add(_body);
            Content = root;
            _combo.SelectionChanged += (s, e) =>
            {
                if (_building || _combo.SelectedIndex < 0 || _combo.SelectedIndex >= _ids.Count) return;
                _cur = _ids[_combo.SelectedIndex];
                BuildBody();
            };
        }

        // ---------- binding ----------

        public void Bind(SceneDocument doc, MaterialLibrary lib, EntityNode selected, Func<EntityNode, int> lodOf = null)
        {
            _lodOf = lodOf;
            bool selChanged = !ReferenceEquals(_sel, selected);
            _doc = doc;
            _lib = lib;
            _sel = selected;
            FillCombo(selChanged);
            BuildBody();
        }

        /// <summary>Called when the document changed from somewhere else (undo / redo).</summary>
        public void OnDocChanged()
        {
            if (_selfChange) return;
            FillCombo(false);
            BuildBody();
        }

        private string NameOf(ulong id)
        {
            var n = _lib == null ? null : _lib.GetNode(id);
            string name = n == null ? "" : n.GetString("materialName");
            return string.IsNullOrEmpty(name) ? "#" + id : name;
        }

        private void FillCombo(bool useSelectionMaterial)
        {
            _building = true;
            _ids = new List<ulong>();
            var items = new List<string>();
            if (_lib != null)
            {
                var first = new List<ulong>();
                if (_sel != null)
                {
                    string hm; float[] bb; ulong lm;
                    if (_sel.TryGetLandscape(out hm, out bb, out lm)) first.Add(lm);
                    // the materials of the LOD that is shown first (editing another LOD's material changes nothing you can see)
                    int lod = _lodOf != null ? _lodOf(_sel) : -1;
                    foreach (var b in _sel.RenderBatches())
                    {
                        if (lod >= 0 && b.Lod != -1 && b.Lod != lod) continue;
                        if (!first.Contains(b.MaterialId)) first.Add(b.MaterialId);
                    }
                }
                foreach (var id in first)
                    if (_lib.GetNode(id) != null) { _ids.Add(id); items.Add("* " + NameOf(id)); }
                foreach (var kv in _lib.All().OrderBy(k => NameOf(k.Key), StringComparer.OrdinalIgnoreCase))
                    if (!first.Contains(kv.Key)) { _ids.Add(kv.Key); items.Add(NameOf(kv.Key)); }
            }
            _combo.ItemsSource = items;
            int idx = _ids.IndexOf(_cur);
            if (useSelectionMaterial && _sel != null && _ids.Count > 0 && items.Count > 0 && items[0].StartsWith("* ")) idx = 0;   // the selected object's own material
            if (idx < 0) idx = _ids.Count > 0 ? 0 : -1;
            _combo.SelectedIndex = idx;
            _cur = idx >= 0 ? _ids[idx] : 0;
            _building = false;
        }

        // ---------- editing helpers ----------

        private static void ReplaceItems(KeyedArchive target, KeyedArchive src)
        {
            target.Items.Clear();
            foreach (var kv in src.Items) target.Items[kv.Key] = kv.Value.Clone();
        }

        private void Edit(string title, KeyedArchive node, Action<KeyedArchive> mutate, bool rebuild)
        {
            if (_doc == null || node == null) return;
            var old = node.Clone();
            var after = node.Clone();
            mutate(after);
            var lib = _lib;
            _selfChange = true;
            try
            {
                _doc.Edit(title,
                    () => { ReplaceItems(node, after); if (lib != null) lib.Invalidate(); },
                    () => { ReplaceItems(node, old); if (lib != null) lib.Invalidate(); });
            }
            finally { _selfChange = false; }
            if (rebuild) BuildBody();
        }

        private static string F(double v) { return v.ToString("0.#####", CultureInfo.InvariantCulture); }

        private static bool TryNum(string s, out double v)
        {
            return double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        private static KeyedArchive Sub(KeyedArchive a, string key)
        {
            var s = a.GetArchive(key);
            if (s == null) { s = new KeyedArchive(); a.SetArchive(key, s); }
            return s;
        }

        // ---------- property blobs: [type u8][count u32][floats] ----------

        private static bool DecodeBlob(byte[] b, out int type, out float[] vals)
        {
            type = -1; vals = null;
            if (b == null || b.Length < 9) return false;
            type = b[0];
            int dim = type == 0 ? 1 : type == 1 ? 2 : type == 2 ? 3 : type == 3 ? 4 : 0;
            if (dim == 0) return false;
            uint count = BitConverter.ToUInt32(b, 1);
            if (count != 1 || b.Length != 5 + 4 * dim) return false;
            vals = new float[dim];
            for (int i = 0; i < dim; i++) vals[i] = BitConverter.ToSingle(b, 5 + 4 * i);
            return true;
        }

        private static byte[] EncodeBlob(int type, float[] vals)
        {
            var b = new byte[5 + 4 * vals.Length];
            b[0] = (byte)type;
            Buffer.BlockCopy(BitConverter.GetBytes(1u), 0, b, 1, 4);
            for (int i = 0; i < vals.Length; i++) Buffer.BlockCopy(BitConverter.GetBytes(vals[i]), 0, b, 5 + 4 * i, 4);
            return b;
        }

        // ---------- UI ----------

        private static GroupBox Box(string title, out StackPanel panel)
        {
            panel = new StackPanel { Margin = new Thickness(6) };
            return new GroupBox { Header = title, Margin = new Thickness(0, 0, 0, 8), Content = panel };
        }

        private static Grid Row2(string label, UIElement editor)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock { Text = label, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(editor, 1);
            g.Children.Add(l);
            g.Children.Add(editor);
            return g;
        }

        private TextBox CommitBox(string text, Action<string> commit)
        {
            var tb = new TextBox { Text = text ?? "" };
            string last = tb.Text;
            Action go = () => { if (tb.Text == last) return; last = tb.Text; commit(tb.Text); };
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) go(); };
            tb.LostFocus += (s, e) => go();
            return tb;
        }

        private bool _showInactive;

        private ISet<string> ActiveDefines(KeyedArchive node, MaterialTemplate tmpl)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (tmpl != null)
                foreach (var d in tmpl.Defines) set.Add(d);
            foreach (var f in _lib.EffectiveFlags(_cur))
            {
                set.Add(f);
                if (tmpl != null)
                    foreach (var pr in tmpl.Presets)
                        if (string.Equals(pr.Key, f, StringComparison.OrdinalIgnoreCase))
                            foreach (var d in pr.Value) set.Add(d);
            }
            return set;
        }

        private static string Pretty(string comment)
        {
            return string.IsNullOrEmpty(comment) ? "" : comment.TrimStart('/', ' ');
        }

        private void BuildBody()
        {
            _body.Children.Clear();
            if (_lib == null || _doc == null)
            {
                _body.Children.Add(new TextBlock { Text = "Open a scene to edit its materials.", Opacity = 0.6 });
                return;
            }
            var node = _lib.GetNode(_cur);
            if (node == null)
            {
                _body.Children.Add(new TextBlock { Text = "This scene has no materials.", Opacity = 0.6 });
                return;
            }

            var defs = MaterialDefs.Instance;
            string fxEff = _lib.ResolveFxName(_cur);
            var tmpl = defs.FindTemplate(fxEff);
            var shader = defs.ShaderOf(tmpl);
            var active = ActiveDefines(node, tmpl);

            // ---- general ----
            StackPanel basic;
            var bb = Box("General", out basic);
            basic.Children.Add(Row2("Name", CommitBox(node.GetString("materialName"),
                v => Edit("Material name", node, a => a.SetString("materialName", v), false))));

            var fxCombo = new ComboBox { IsEditable = true, Text = node.GetString("fxName") };
            foreach (var t in defs.Templates.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase))
                fxCombo.Items.Add("~res:/Materials/" + t.Path);
            string lastFx = fxCombo.Text;
            Action goFx = () =>
            {
                if (fxCombo.Text == lastFx) return;
                lastFx = fxCombo.Text;
                string v = fxCombo.Text;
                Edit("Material shader", node, a => { if (string.IsNullOrEmpty(v)) a.Items.Remove("fxName"); else a.SetString("fxName", v); }, true);
            };
            fxCombo.LostFocus += (s, e) => goFx();
            fxCombo.KeyDown += (s, e) => { if (e.Key == Key.Enter) goFx(); };
            fxCombo.DropDownClosed += (s, e) => goFx();
            basic.Children.Add(Row2("Material (fxName)", fxCombo));

            if (string.IsNullOrEmpty(node.GetString("fxName")) && !string.IsNullOrEmpty(fxEff))
                basic.Children.Add(new TextBlock { Text = "inherited: " + fxEff, Opacity = 0.6, Margin = new Thickness(110, 0, 0, 2) });
            basic.Children.Add(new TextBlock
            {
                Text = tmpl == null ? "Unknown material template: the shader parameters cannot be listed, only the raw data is editable."
                                    : "Shader: " + tmpl.Shader + "   (" + (shader == null ? 0 : shader.Props.Count) + " properties, " + (shader == null ? 0 : shader.Samplers.Count) + " texture slots)",
                Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(110, 0, 0, 4)
            });

            basic.Children.Add(Row2("Quality group", CommitBox(node.GetString("qualityGroup"),
                v => Edit("Material quality group", node, a => { if (string.IsNullOrEmpty(v)) a.Items.Remove("qualityGroup"); else a.SetString("qualityGroup", v); }, false))));

            var parent = new ComboBox();
            var parentIds = new List<ulong> { 0 };
            parent.Items.Add("(none)");
            foreach (var kv in _lib.All().OrderBy(k => NameOf(k.Key), StringComparer.OrdinalIgnoreCase))
                if (kv.Key != _cur) { parentIds.Add(kv.Key); parent.Items.Add(NameOf(kv.Key)); }
            ulong curParent = EntityNode.IdToULong(node.Get("parentMaterialKey"));
            int pi = parentIds.IndexOf(curParent);
            parent.SelectedIndex = pi >= 0 ? pi : 0;
            parent.SelectionChanged += (s, e) =>
            {
                if (_building || parent.SelectedIndex < 0) return;
                ulong np = parentIds[parent.SelectedIndex];
                if (np == curParent) return;
                curParent = np;
                Edit("Material parent", node, a =>
                {
                    var existing = a.Get("parentMaterialKey");
                    if (np == 0) { a.Items.Remove("parentMaterialKey"); return; }
                    if (existing != null && existing.Type == VType.UInt64) a.Set("parentMaterialKey", VType.UInt64, np);
                    else a.Set("parentMaterialKey", VType.ByteArray, BitConverter.GetBytes(np));
                }, true);
            };
            basic.Children.Add(Row2("Parent material", parent));
            _body.Children.Add(bb);

            // ---- presets / flags ----
            StackPanel flagsPanel;
            var fb = Box("Options (flags)", out flagsPanel);
            var ownFlags = node.GetArchive("flags");
            if (tmpl != null && tmpl.Presets.Count > 0)
            {
                foreach (var pr in tmpl.Presets)
                {
                    var preset = pr;
                    bool on = _lib.EffectiveFlags(_cur).Contains(preset.Key) || (preset.Value.Count > 0 && preset.Value.All(d => active.Contains(d)));
                    var cb = new CheckBox { Content = preset.Key + (preset.Value.Count > 0 ? "   (" + string.Join(", ", preset.Value) + ")" : ""), IsChecked = on, Margin = new Thickness(0, 2, 0, 2) };
                    cb.Click += (s, e) =>
                    {
                        bool v = cb.IsChecked == true;
                        Edit("Material option", node, a =>
                        {
                            var f = Sub(a, "flags");
                            f.Set(preset.Key, VType.Int32, v ? 1 : 0);
                            foreach (var d in preset.Value) f.Set(d, VType.Int32, v ? 1 : 0);
                        }, true);
                    };
                    flagsPanel.Children.Add(cb);
                }
            }
            var raw = new Expander { Header = "Raw flags", Margin = new Thickness(0, 6, 0, 0) };
            var rawPanel = new StackPanel();
            raw.Content = rawPanel;
            if (ownFlags != null)
            {
                foreach (var key in ownFlags.Items.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
                {
                    string fk = key;
                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var del = new Button { Content = "x", Width = 22, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove" };
                    DockPanel.SetDock(del, Dock.Right);
                    del.Click += (s, e) => Edit("Remove flag", node, a => Sub(a, "flags").Items.Remove(fk), true);
                    var val = CommitBox(ownFlags.GetInt(fk).ToString(), v =>
                    {
                        int iv;
                        if (int.TryParse(v, out iv)) Edit("Material flag", node, a => Sub(a, "flags").Set(fk, VType.Int32, iv), true);
                    });
                    val.Width = 60;
                    DockPanel.SetDock(val, Dock.Right);
                    row.Children.Add(del);
                    row.Children.Add(val);
                    row.Children.Add(new TextBlock { Text = fk, VerticalAlignment = VerticalAlignment.Center });
                    rawPanel.Children.Add(row);
                }
            }
            var addFlag = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var addFlagBtn = new Button { Content = "Add", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 1, 8, 1) };
            DockPanel.SetDock(addFlagBtn, Dock.Right);
            var flagName = new TextBox { ToolTip = "Flag (define) name" };
            addFlag.Children.Add(addFlagBtn);
            addFlag.Children.Add(flagName);
            addFlagBtn.Click += (s, e) =>
            {
                string n = (flagName.Text ?? "").Trim();
                if (n.Length == 0) return;
                Edit("Add flag", node, a => Sub(a, "flags").Set(n, VType.Int32, 1), true);
            };
            rawPanel.Children.Add(addFlag);
            flagsPanel.Children.Add(raw);
            _body.Children.Add(fb);

            // ---- textures ----
            StackPanel texPanel;
            var tb = Box("Textures", out texPanel);
            var chk = new CheckBox { Content = "Show slots that are disabled by the current options", IsChecked = _showInactive, Margin = new Thickness(0, 0, 0, 6) };
            chk.Click += (s, e) => { _showInactive = chk.IsChecked == true; BuildBody(); };
            texPanel.Children.Add(chk);

            var effTex = _lib.EffectiveTextures(_cur);
            var ownTex = node.GetArchive("textures");
            int thumbs = 0;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            if (shader != null)
            {
                foreach (var sd in shader.Samplers)
                {
                    if (listed.Contains(sd.Name)) continue;
                    bool isActive = MaterialDefs.Eval(sd.Condition, active);
                    if (!isActive && !_showInactive) continue;
                    listed.Add(sd.Name);
                    texPanel.Children.Add(TextureRow(node, sd.Name, Pretty(sd.Comment), isActive, effTex, ownTex, ref thumbs));
                }
            }
            // slots stored on the material that the shader list does not know
            var others = new List<string>();
            foreach (var k in effTex.Keys) if (!listed.Contains(k)) others.Add(k);
            if (ownTex != null) foreach (var k in ownTex.Items.Keys) if (!listed.Contains(k) && !others.Contains(k)) others.Add(k);
            if (others.Count > 0)
            {
                texPanel.Children.Add(new TextBlock { Text = "Other slots", Opacity = 0.65, Margin = new Thickness(0, 8, 0, 0) });
                foreach (var k in others.OrderBy(x => x, StringComparer.Ordinal))
                    texPanel.Children.Add(TextureRow(node, k, "", true, effTex, ownTex, ref thumbs));
            }
            var addTex = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var addTexBtn = new Button { Content = "Add slot", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 1, 8, 1) };
            DockPanel.SetDock(addTexBtn, Dock.Right);
            var slotCombo = new ComboBox { IsEditable = true };
            foreach (var k in KnownSlots) slotCombo.Items.Add(k);
            addTex.Children.Add(addTexBtn);
            addTex.Children.Add(slotCombo);
            addTexBtn.Click += (s, e) =>
            {
                string n = (slotCombo.Text ?? "").Trim();
                if (n.Length == 0) return;
                Edit("Add texture slot", node, a => { var t = Sub(a, "textures"); if (!t.Has(n)) t.SetString(n, ""); }, true);
            };
            texPanel.Children.Add(addTex);
            _body.Children.Add(tb);

            // ---- properties ----
            StackPanel propPanel;
            var pb = Box("Properties", out propPanel);
            var propListed = new HashSet<string>(StringComparer.Ordinal);
            if (shader != null)
            {
                foreach (var pd in shader.Props)
                {
                    if (propListed.Contains(pd.Name)) continue;
                    if (!MaterialDefs.Eval(pd.Condition, active)) continue;
                    propListed.Add(pd.Name);
                    propPanel.Children.Add(DefinedPropertyRow(node, pd));
                }
            }
            var ownProps = node.GetArchive("properties");
            if (ownProps != null)
            {
                var extra = ownProps.Items.Keys.Where(k => !propListed.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (extra.Count > 0)
                {
                    propPanel.Children.Add(new TextBlock { Text = "Other properties of this material", Opacity = 0.65, Margin = new Thickness(0, 8, 0, 2) });
                    foreach (var k in extra) propPanel.Children.Add(PropertyRow(node, k));
                }
            }
            propPanel.Children.Add(AddPropertyRow(node));
            _body.Children.Add(pb);

            _body.Children.Add(new TextBlock
            {
                Text = "Bold = set on this material, normal = inherited from the parent, dim = shader default. Edits are undoable (Ctrl+Z) and are saved with the scene.",
                Opacity = 0.6, TextWrapping = TextWrapping.Wrap
            });
        }

        private UIElement TextureRow(KeyedArchive node, string slot, string comment, bool isActive,
            Dictionary<string, string> effTex, KeyedArchive ownTex, ref int thumbs)
        {
            string ownPath = ownTex != null && ownTex.Has(slot) ? ownTex.GetString(slot) : null;
            string effPath;
            effTex.TryGetValue(slot, out effPath);
            string shown = ownPath ?? effPath ?? "";
            bool isOwn = ownPath != null;

            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4), Opacity = isActive ? 1.0 : 0.5 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var thumb = new System.Windows.Controls.Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
            if (thumbs < 14 && shown.Length > 0)
            {
                thumbs++;
                string file = TextureLoader.FindImage(_lib.Root, shown);
                if (file != null)
                {
                    var bmp = TextureLoader.Load(file);
                    if (bmp != null) thumb.Source = bmp;
                }
            }
            var thumbHost = new Border { Width = 46, Height = 46, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), Child = thumb };
            Grid.SetColumn(thumbHost, 0);
            grid.Children.Add(thumbHost);

            var right = new StackPanel();
            var head = new DockPanel();
            var reset = new Button { Content = "\u21BA", Width = 24, Margin = new Thickness(3, 0, 0, 0), ToolTip = "Use the inherited texture (remove the override)", IsEnabled = isOwn };
            var clear = new Button { Content = "\u2205", Width = 24, Margin = new Thickness(3, 0, 0, 0), ToolTip = "No texture in this slot" };
            DockPanel.SetDock(reset, Dock.Right);
            DockPanel.SetDock(clear, Dock.Right);
            reset.Click += (s, e) => Edit("Reset texture", node, a => { var t = Sub(a, "textures"); t.Items.Remove(slot); }, true);
            clear.Click += (s, e) => Edit("Clear texture", node, a => Sub(a, "textures").SetString(slot, ""), true);
            head.Children.Add(reset);
            head.Children.Add(clear);
            head.Children.Add(new TextBlock { Text = slot, FontWeight = isOwn ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            right.Children.Add(head);
            if (comment.Length > 0)
                right.Children.Add(new TextBlock { Text = comment, Opacity = 0.6, FontSize = 11, TextWrapping = TextWrapping.Wrap });

            var pathRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var browse = new Button { Content = "...", Width = 28, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Choose a texture file" };
            DockPanel.SetDock(browse, Dock.Right);
            var pathBox = CommitBox(shown, v => Edit("Material texture", node, a => Sub(a, "textures").SetString(slot, v), true));
            pathBox.Opacity = isOwn ? 1.0 : 0.75;
            if (!isOwn && effPath != null) pathBox.ToolTip = "inherited from the parent material";
            browse.Click += (s, e) =>
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Texture for " + slot,
                    Filter = "Images (*.dds;*.png;*.tga;*.jpg;*.tex;*.pvr)|*.dds;*.png;*.tga;*.jpg;*.jpeg;*.bmp;*.tex;*.pvr|All files|*.*",
                    InitialDirectory = Directory.Exists(_lib.Root) ? _lib.Root : null
                };
                if (dlg.ShowDialog() != true) return;
                string np = ToTexturePath(dlg.FileName);
                Edit("Material texture", node, a => Sub(a, "textures").SetString(slot, np), true);
            };
            pathRow.Children.Add(browse);
            pathRow.Children.Add(pathBox);
            right.Children.Add(pathRow);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            return grid;
        }

        private UIElement DefinedPropertyRow(KeyedArchive node, PropDef pd)
        {
            bool own;
            byte[] blob = _lib.EffectiveProperty(_cur, pd.Name, out own);
            int type; float[] vals;
            bool fromBlob = DecodeBlob(blob, out type, out vals);
            int dim = pd.Dim;

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var reset = new Button { Content = "\u21BA", Width = 24, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove the override on this material", IsEnabled = own && blob != null };
            DockPanel.SetDock(reset, Dock.Right);
            reset.Click += (s, e) => Edit("Reset property", node, a => Sub(a, "properties").Items.Remove(pd.Name), true);
            row.Children.Add(reset);

            var label = new TextBlock
            {
                Text = pd.Name, Width = 130, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = (own && blob != null) ? FontWeights.Bold : FontWeights.Normal,
                Opacity = blob == null ? 0.6 : 1.0,
                ToolTip = pd.Name + " (" + pd.Type + ")" + (pd.Comment.Length > 0 ? "\n" + Pretty(pd.Comment) : "") + (pd.Default.Length > 0 ? "\ndefault: " + pd.Default : "")
            };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);

            if (dim == 0)
            {
                row.Children.Add(new TextBlock { Text = "(" + pd.Type + " - not editable here)", Opacity = 0.6 });
                return row;
            }
            if (!fromBlob || vals.Length != dim)
            {
                vals = pd.DefaultValues();
                if (vals.Length != dim) { var f = new float[dim]; Array.Copy(vals, f, Math.Min(vals.Length, dim)); vals = f; }
                type = dim - 1;
            }

            bool isColor = dim >= 3 && (pd.Name.IndexOf("color", StringComparison.OrdinalIgnoreCase) >= 0 || pd.Name.IndexOf("tint", StringComparison.OrdinalIgnoreCase) >= 0);
            return BuildValueEditor(node, pd.Name, type, vals, row, isColor, blob == null ? 0.65 : 1.0);
        }

        private string ToTexturePath(string file)
        {
            try
            {
                string root = _lib.Root;
                if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                {
                    string full = Path.GetFullPath(file), r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                    if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                    {
                        string rel = full.Substring(r.Length).Replace('\\', '/');
                        string low = rel.ToLowerInvariant();
                        if (low.EndsWith(".dvpl")) rel = rel.Substring(0, rel.Length - 5);
                        int dot = rel.LastIndexOf('.');
                        if (dot > 0) rel = rel.Substring(0, dot) + ".tex";
                        return rel;
                    }
                }
            }
            catch (Exception) { }
            return file.Replace('\\', '/');
        }

        private UIElement PropertyRow(KeyedArchive node, string key)
        {
            var props = node.GetArchive("properties");
            var v = props.Get(key);
            var blob = v == null ? null : v.Value as byte[];
            int type; float[] vals;

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var del = new Button { Content = "x", Width = 22, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove the property" };
            DockPanel.SetDock(del, Dock.Right);
            del.Click += (s, e) => Edit("Remove property", node, a => Sub(a, "properties").Items.Remove(key), true);
            row.Children.Add(del);

            var label = new TextBlock { Text = key, Width = 130, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = key };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);

            if (!DecodeBlob(blob, out type, out vals))
            {
                row.Children.Add(new TextBlock { Text = blob == null ? "(unsupported)" : "[" + blob.Length + " bytes] " + BitConverter.ToString(blob), Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
                return row;
            }
            bool isColor = (type == 2 || type == 3) && (key.IndexOf("color", StringComparison.OrdinalIgnoreCase) >= 0 || key.IndexOf("tint", StringComparison.OrdinalIgnoreCase) >= 0);
            return BuildValueEditor(node, key, type, vals, row, isColor, 1.0);
        }

        /// <summary>Number boxes (and a color picker for colors) for a property value; edits are written to this material.</summary>
        private UIElement BuildValueEditor(KeyedArchive node, string key, int type, float[] vals, DockPanel row, bool isColor, double opacity)
        {
            var cur = (float[])vals.Clone();
            var boxes = new TextBox[vals.Length];
            Border swatch = null;

            Action<float[]> write = nv =>
            {
                cur = (float[])nv.Clone();
                var blobNew = EncodeBlob(type, cur);
                Edit("Material property", node, a => Sub(a, "properties").Set(key, VType.ByteArray, blobNew), false);
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, Opacity = opacity };
            Func<float, byte> b8 = f => (byte)Math.Max(0, Math.Min(255, (int)Math.Round(f * 255)));
            if (isColor)
            {
                swatch = new Border { Width = 24, Height = 18, Margin = new Thickness(0, 0, 6, 0), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                swatch.Background = new SolidColorBrush(Color.FromRgb(b8(cur[0]), b8(cur[1]), b8(cur[2])));
                Action pick = () =>
                {
                    Color start = Color.FromArgb(type == 3 ? b8(cur[3]) : (byte)255, b8(cur[0]), b8(cur[1]), b8(cur[2]));
                    Color res;
                    if (!ColorPickerWindow.Pick(Window.GetWindow(this), start, type == 3, out res)) return;
                    var nv = (float[])cur.Clone();
                    nv[0] = res.R / 255f; nv[1] = res.G / 255f; nv[2] = res.B / 255f;
                    if (type == 3) nv[3] = res.A / 255f;
                    write(nv);
                    for (int i = 0; i < nv.Length; i++) boxes[i].Text = F(nv[i]);
                    swatch.Background = new SolidColorBrush(Color.FromRgb(b8(nv[0]), b8(nv[1]), b8(nv[2])));
                };
                swatch.MouseLeftButtonUp += (s, e) => pick();
                sp.Children.Add(swatch);
                var pickBtn = new Button { Content = "Pick...", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 0, 6, 0) };
                pickBtn.Click += (s, e) => pick();
                sp.Children.Add(pickBtn);
            }
            for (int i = 0; i < vals.Length; i++)
            {
                int idx = i;
                var box = new TextBox { Text = F(vals[i]), Width = vals.Length == 1 ? 90 : 52, Margin = new Thickness(0, 0, 4, 0) };
                string last = box.Text;
                Action go = () =>
                {
                    if (box.Text == last) return;
                    double d;
                    if (!TryNum(box.Text, out d)) { box.Text = last; return; }
                    last = box.Text;
                    var nv = (float[])cur.Clone();
                    nv[idx] = (float)d;
                    write(nv);
                    if (swatch != null) swatch.Background = new SolidColorBrush(Color.FromRgb(b8(cur[0]), b8(cur[1]), b8(cur[2])));
                };
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) go(); };
                box.LostFocus += (s, e) => go();
                boxes[i] = box;
                sp.Children.Add(box);
            }
            row.Children.Add(sp);
            return row;
        }

        private UIElement AddPropertyRow(KeyedArchive node)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var row = new DockPanel();
            var add = new Button { Content = "Add", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 1, 8, 1) };
            DockPanel.SetDock(add, Dock.Right);
            var typeCombo = new ComboBox { Width = 70, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var t in new[] { "float", "vec2", "vec3", "vec4" }) typeCombo.Items.Add(t);
            typeCombo.SelectedIndex = 3;
            DockPanel.SetDock(typeCombo, Dock.Right);
            var nameBox = new ComboBox { IsEditable = true };
            foreach (var n in new[] { "baseColorFactor", "emissiveColor", "pbrUvOffset", "pbrUvScale", "uvOffset", "uvScale", "inGlossiness", "alphatestThreshold", "flatColor" })
                nameBox.Items.Add(n);
            row.Children.Add(add);
            row.Children.Add(typeCombo);
            row.Children.Add(nameBox);
            panel.Children.Add(row);
            add.Click += (s, e) =>
            {
                string n = (nameBox.Text ?? "").Trim();
                if (n.Length == 0) return;
                int type = typeCombo.SelectedIndex;
                int dim = type + 1;
                var vals = new float[dim];
                bool ones = n.IndexOf("scale", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("factor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (n.IndexOf("color", StringComparison.OrdinalIgnoreCase) >= 0 && n.IndexOf("emissive", StringComparison.OrdinalIgnoreCase) < 0);
                if (ones) for (int i = 0; i < dim; i++) vals[i] = 1f;
                var blob = EncodeBlob(type, vals);
                Edit("Add material property", node, a => { var p = Sub(a, "properties"); if (!p.Has(n)) p.Set(n, VType.ByteArray, blob); }, true);
            };
            return panel;
        }
    }
}

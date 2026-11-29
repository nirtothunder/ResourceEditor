using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ResourceEditor.Core;

namespace ResourceEditor
{
    public partial class MainWindow : Window
    {
        private sealed class DocTab
        {
            public SceneDocument Doc;
            public SceneViewport View;
            public TabItem Tab;
            public TextBlock Header;
        }

        private readonly List<DocTab> _tabs = new List<DocTab>();
        private readonly Dictionary<EntityNode, TreeViewItem> _itemMap = new Dictionary<EntityNode, TreeViewItem>();
        private readonly PropertiesPanel _props = new PropertiesPanel();
        private readonly LibraryPanel _library = new LibraryPanel();
        private readonly AnimationPanel _animPanel = new AnimationPanel();
        private readonly MaterialEditorPanel _matPanel = new MaterialEditorPanel();
        private readonly AppSettings _settings = AppSettings.Load();
        private int _toolMode;
        private bool _syncing;
        private bool _showGizmo = true;

        public MainWindow()
        {
            InitializeComponent();
            PropsHost.Content = _props;
            LibraryHost.Content = _library;
            AnimHost.Content = _animPanel;
            MaterialsHost.Content = _matPanel;
            _library.OpenRequested += p => OpenOrImport(p);

            _iconFlags[0] = _settings.ShowLights; _iconFlags[1] = _settings.ShowCameras; _iconFlags[2] = _settings.ShowEffects;
            _iconFlags[3] = _settings.ShowSounds; _iconFlags[4] = _settings.ShowSlots; _iconFlags[5] = _settings.ShowLandscape;
            BuildMenus();
            BuildToolbars();
            UpdateUiState();
        }

        private DocTab Active
        {
            get { return _tabs.FirstOrDefault(t => t.Tab == SceneTabs.SelectedItem); }
        }

        // ---------- Commands ----------

        private void Execute(string cmd, string title)
        {
            var a = Active;
            switch (cmd)
            {
                case "new": NewScene(); break;
                case "open": OpenDialog(); break;
                case "openProject": OpenProjectDialog(); break;
                case "save": if (a != null) SaveDoc(a.Doc, false); break;
                case "saveAs": if (a != null) SaveDoc(a.Doc, true); break;
                case "exit": Close(); break;
                case "undo": if (a != null) a.Doc.Undo(); break;
                case "redo": if (a != null) a.Doc.Redo(); break;
                case "addEntity": if (a != null) a.Doc.AddEntity(a.Doc.Selected); break;
                case "delete": if (a != null && a.Doc.Selected != null) a.Doc.Delete(a.Doc.Selected); break;
                case "fit": if (a != null) a.View.FitToScene(); break;
                case "focus": if (a != null) a.View.FocusSelected(); break;
                case "toggleGizmo": if (_gizmoItem != null) _gizmoItem.IsChecked = !_gizmoItem.IsChecked; break;
                case "attachScg": AttachGeometryDialog(); break;
                case "armorXml": LoadArmorDialog(); break;
                case "viewArmor": SetArmorMode(!(a != null && a.View.ArmorMode)); break;
                case "viewShaded": SetArmorMode(false); break;
                case "allLods": SetLod(a != null && a.View.AllLods ? 0 : -1); break;
                case "viewTextures": SetTexturesMode(!(a != null && a.View.TexturesMode)); break;
                case "texRoot": SetTextureRootDialog(); break;
                case "animToggle": ToggleAnimations(); break;
                case "settings": ShowSettings(); break;
                case "screenshot": TakeScreenshot(); break;
                case "addLight0": AddLightNode(0); break;
                case "addLight1": AddLightNode(1); break;
                case "addLight2": AddLightNode(2); break;
                case "addLight3": AddLightNode(3); break;
                case "addLight4": AddLightNode(4); break;
                case "addCamera": AddCameraNode(); break;
                case "addEmpty": AddEmptyNode(); break;
                case "import": ImportScenesDialog(); break;
                case "exportObj": ExportObj(); break;
                case "exportFbx": ExportFbx(); break;
                case "exportScene": ExportSceneDialog(); break;
                case "sendBlender": SendToBlender(); break;
                case "litMode":
                    _settings.LitMode = !_settings.LitMode; _settings.Save();
                    foreach (var t in _tabs) t.View.LitMode = _settings.LitMode;
                    StatusText.Text = _settings.LitMode ? "Lit mode: scene lights are used" : "Lit mode off (camera light)";
                    UpdateUiState();
                    break;
                case "lod0": SetLod(0); break;
                case "lod1": SetLod(1); break;
                case "lod2": SetLod(2); break;
                case "lod3": SetLod(3); break;
                case "lodAll": SetLod(-1); break;
                case "cameraLight": if (a != null) { a.View.CameraLight = !a.View.CameraLight; UpdateUiState(); } break;
                case "materialEditor": RightPanel.SelectedItem = MaterialsTab; UpdateMaterialsPanel(); break;
                case "help": ShowAbout(); break;
                default:
                    StatusText.Text = "\"" + title + "\" - not implemented in the C# version yet";
                    break;
            }
        }

        private void ShowAbout()
        {
            MessageBox.Show(this,
                "Resource Editor (C# / WPF)\n\n" +
                "Port of the DAVA Engine ResourceEditor.\n" +
                "Now: window and menus as in the original, .sc2 of any version (including v50+), .scg geometry, DVPL, " +
                "3D view with meshes, Armor mode (thickness per zone from the vehicle XML), skeletal and baked animations, scene tree, properties, Undo/Redo.\n" +
                "Saving new-format scenes, material editor, particle effects - planned.",
                "About", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ---------- Files ----------

        private void NewScene()
        {
            AddDoc(new SceneDocument(Sc2Scene.CreateEmpty()));
            StatusText.Text = "New scene created";
        }

        private void OpenDialog()
        {
            var dlg = new OpenFileDialog { Title = "Open Scene", Filter = "DAVA Scene (*.sc2;*.sc2.dvpl)|*.sc2;*.dvpl|All files|*.*", Multiselect = true };
            if (dlg.ShowDialog(this) == true)
                foreach (var f in dlg.FileNames) OpenScene(f);
        }

        private void OpenProjectDialog()
        {
            var dlg = new OpenFolderDialog { Title = "Open Project (resource folder)" };
            if (dlg.ShowDialog(this) == true)
            {
                _library.SetRoot(dlg.FolderName);
                StatusText.Text = "Project: " + dlg.FolderName;
            }
        }

        private void OpenScene(string path)
        {
            try
            {
                string full = System.IO.Path.GetFullPath(path);
                var existing = _tabs.FirstOrDefault(t => string.Equals(t.Doc.Scene.Path, full, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    SceneTabs.SelectedItem = existing.Tab;
                    return;
                }

                var scene = Sc2Scene.Load(full);
                var doc = new SceneDocument(scene);
                string note = "";

                string scg = GeometryStore.FindFor(full);
                if (scg != null)
                {
                    try { doc.Geometry = GeometryStore.Load(scg); }
                    catch (Exception gex) { note += "   [read error " + System.IO.Path.GetFileName(scg) + ": " + gex.Message + "]"; }
                }
                else
                {
                    note += "   [.scg geometry not found next to the scene: File → Attach Geometry...]";
                }

                doc.TextureRoot = MaterialLibrary.DetectRoot(full);
                doc.Materials = new MaterialLibrary(scene, doc.TextureRoot);

                string xml = ArmorData.FindForScene(full);
                if (xml != null)
                {
                    try { doc.Armor = ArmorData.Load(xml); note += "   [armor: " + System.IO.Path.GetFileName(xml) + "]"; }
                    catch (Exception aex) { note += "   [armor XML error: " + aex.Message + "]"; }
                }

                AddDoc(doc);
                var act = Active;
                StatusText.Text = "Opened: " + full + "   (scene version " + scene.Version + (scene.IsV2 ? ", new format" : "") + ")" + note +
                                  (act != null ? "   |   " + act.View.LastBuildInfo : "");
            }
            catch (Exception ex)
            {
                StatusText.Text = "Failed to open the scene";
                MessageBox.Show(this, "Could not open the scene:\n" + path + "\n\n" + ex.Message,
                    "Open Scene", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool SaveDoc(SceneDocument doc, bool forceDialog)
        {
            string path = doc.Scene.Path;
            if (forceDialog || string.IsNullOrEmpty(path))
            {
                var dlg = new SaveFileDialog
                {
                    Title = "Save Scene",
                    Filter = "DAVA Scene (*.sc2)|*.sc2",
                    FileName = doc.Title,
                    DefaultExt = ".sc2",
                    AddExtension = true
                };
                if (dlg.ShowDialog(this) != true) return false;
                path = dlg.FileName;
            }

            try
            {
                try
                {
                    // safety: keep a copy of the original file on the first overwrite
                    if (File.Exists(path) && !File.Exists(path + ".bak")) File.Copy(path, path + ".bak");
                }
                catch (Exception) { }

                doc.Save(path);
                var dt = _tabs.FirstOrDefault(t => t.Doc == doc);
                if (dt != null) UpdateTabTitle(dt);
                UpdateTitle();
                StatusText.Text = "Saved: " + path;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save the scene:\n" + ex.Message, "Save Scene",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private bool ConfirmClose(SceneDocument doc)
        {
            if (!doc.IsModified) return true;
            var r = MessageBox.Show(this, "Scene \"" + doc.Title + "\" was modified. Save changes?", "Scene was changed",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes) return SaveDoc(doc, false);
            return true;
        }

        // ---------- Scene tabs ----------

        private void AddDoc(SceneDocument doc)
        {
            var dt = new DocTab { Doc = doc };
            dt.View = new SceneViewport { ShowGizmo = _showGizmo };
            dt.View.ResourceRoot = doc.TextureRoot;
            ApplySettingsTo(dt.View);
            dt.View.ToolMode = _toolMode;
            dt.View.TransformCommitted += (n, oldT, newT) => doc.SetTransform(n, oldT, newT);
            dt.View.TransformPreview += n => { if (Active == dt) _props.Refresh(); };
            dt.View.SetContent(doc.Scene, doc.Geometry, doc.Armor, doc.Materials, doc.Selected);
            dt.View.EntityPicked += n => doc.Select(n);
            dt.View.FitToScene();

            dt.Header = new TextBlock { Text = doc.Title, VerticalAlignment = VerticalAlignment.Center };
            var close = new Button
            {
                Content = "✕",
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(8, 0, 0, 0),
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Focusable = false
            };
            close.Click += (s, e) => CloseTab(dt);
            var hp = new StackPanel { Orientation = Orientation.Horizontal };
            hp.Children.Add(dt.Header);
            hp.Children.Add(close);

            dt.Tab = new TabItem { Header = hp, Content = dt.View };

            doc.Changed += structural => OnDocChanged(dt, structural);
            doc.SelectionChanged += () => OnSelectionChanged(dt);

            _tabs.Add(dt);
            SceneTabs.Items.Add(dt.Tab);
            SceneTabs.Visibility = Visibility.Visible;
            EmptyHint.Visibility = Visibility.Collapsed;
            SceneTabs.SelectedItem = dt.Tab;
        }

        private void CloseTab(DocTab dt)
        {
            if (!ConfirmClose(dt.Doc)) return;
            _tabs.Remove(dt);
            SceneTabs.Items.Remove(dt.Tab);
            if (_tabs.Count == 0)
            {
                SceneTabs.Visibility = Visibility.Collapsed;
                EmptyHint.Visibility = Visibility.Visible;
                RebuildTree();
                _props.Show(null, null);
                InfoBox.Text = "";
                ParticlesBox.Text = "";
                UpdateTitle();
                UpdateUiState();
            }
        }

        private void UpdateTabTitle(DocTab dt)
        {
            dt.Header.Text = dt.Doc.Title + (dt.Doc.IsModified ? " *" : "");
        }

        private void UpdateTitle()
        {
            var a = Active;
            Title = a == null ? "Resource Editor" : "Resource Editor — " + a.Doc.Title + (a.Doc.IsModified ? " *" : "");
        }

        private void SceneTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, SceneTabs)) return;
            var a = Active;
            RebuildTree();
            _props.Show(a == null ? null : a.Doc, a == null ? null : a.Doc.Selected);
            UpdateInfo();
            UpdateMaterialsPanel();
            _animPanel.Bind(a == null ? null : a.View, a == null ? null : a.Doc.Selected);
            UpdateTitle();
            UpdateUiState();
        }

        private void OnDocChanged(DocTab dt, bool structural)
        {
            UpdateTabTitle(dt);
            dt.View.SetSelectedEntity(dt.Doc.Selected);
            dt.View.Rebuild();
            if (Active != dt) return;
            _matPanel.OnDocChanged();

            if (structural)
            {
                RebuildTree();
                _props.Show(dt.Doc, dt.Doc.Selected);
            }
            else
            {
                UpdateTreeHeaders();
                _props.Refresh();
            }
            UpdateInfo();
            UpdateTitle();
            UpdateUiState();
        }

        private void OnSelectionChanged(DocTab dt)
        {
            dt.View.SetSelectedEntity(dt.Doc.Selected);
            if (Active != dt) return;
            SelectInTree(dt.Doc.Selected);
            _props.Show(dt.Doc, dt.Doc.Selected);
            UpdateMaterialsPanel();
            _animPanel.Bind(dt.View, dt.Doc.Selected);
        }

        // ---------- Scene tree ----------

        private void RebuildTree()
        {
            _syncing = true;
            SceneTree.Items.Clear();
            _itemMap.Clear();
            var a = Active;
            if (a != null)
                foreach (var r in a.Doc.Scene.Roots)
                    SceneTree.Items.Add(MakeTreeItem(r));
            _syncing = false;
            if (a != null) SelectInTree(a.Doc.Selected);
        }

        private TreeViewItem MakeTreeItem(EntityNode n)
        {
            var it = new TreeViewItem { Header = n.DisplayName, Tag = n, IsExpanded = true };
            _itemMap[n] = it;

            var cm = new ContextMenu();
            var add = new MenuItem { Header = "Add Entity" };
            add.Click += (s, e) => Execute("addEntity", "Add Entity");
            var del = new MenuItem { Header = "Delete Selection" };
            del.Click += (s, e) => Execute("delete", "Delete Selection");
            cm.Items.Add(add);
            cm.Items.Add(del);
            it.ContextMenu = cm;
            it.PreviewMouseRightButtonDown += (s, e) =>
            {
                it.IsSelected = true;
                e.Handled = true;
            };

            foreach (var c in n.Children) it.Items.Add(MakeTreeItem(c));
            return it;
        }

        private void UpdateTreeHeaders()
        {
            foreach (var kv in _itemMap) kv.Value.Header = kv.Key.DisplayName;
        }

        private void SelectInTree(EntityNode n)
        {
            _syncing = true;
            try
            {
                if (n == null)
                {
                    var cur = SceneTree.SelectedItem as TreeViewItem;
                    if (cur != null) cur.IsSelected = false;
                }
                else
                {
                    TreeViewItem it;
                    if (_itemMap.TryGetValue(n, out it))
                    {
                        // expand parents
                        var p = it.Parent as TreeViewItem;
                        while (p != null) { p.IsExpanded = true; p = p.Parent as TreeViewItem; }
                        it.IsSelected = true;
                        it.BringIntoView();
                    }
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        private void SceneTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_syncing) return;
            var a = Active;
            if (a == null) return;
            var it = e.NewValue as TreeViewItem;
            var n = it == null ? null : it.Tag as EntityNode;
            if (n != null) a.Doc.Select(n);
        }

        private static void SetExpanded(ItemsControl c, bool v)
        {
            foreach (var o in c.Items)
            {
                var it = o as TreeViewItem;
                if (it == null) continue;
                it.IsExpanded = v;
                SetExpanded(it, v);
            }
        }

        private void ExpandAll_Click(object sender, RoutedEventArgs e) { SetExpanded(SceneTree, true); }
        private void CollapseAll_Click(object sender, RoutedEventArgs e) { SetExpanded(SceneTree, false); }

        // ---------- Scene info ----------

        private void UpdateInfo()
        {
            var a = Active;
            if (a == null) { InfoBox.Text = ""; return; }

            var s = a.Doc.Scene;
            var sb = new StringBuilder();
            sb.AppendLine("File:        " + (string.IsNullOrEmpty(s.Path) ? "(not saved)" : s.Path));
            sb.AppendLine("Version:     " + s.Version);
            sb.AppendLine("Tags:        " + (s.Tags != null && s.Tags.Items.Count > 0
                ? string.Join(", ", s.Tags.Items.Select(kv => kv.Key + "=" + kv.Value))
                : "-"));
            sb.AppendLine("Global material: " + (s.GlobalMaterial != null ? "yes" : "no"));
            sb.AppendLine();

            sb.AppendLine("Data nodes: " + s.DataNodes.Count);
            foreach (var g in s.DataNodes.GroupBy(d => d.ClassName).OrderByDescending(g => g.Count()))
                sb.AppendLine("  " + g.Key + ": " + g.Count());
            sb.AppendLine();

            var all = s.AllEntities().ToList();
            sb.AppendLine("Entities: " + all.Count);
            var comps = new Dictionary<string, int>();
            foreach (var e in all)
                foreach (var c in e.Components())
                {
                    int n;
                    comps.TryGetValue(c.Key, out n);
                    comps[c.Key] = n + 1;
                }
            sb.AppendLine("Components: " + comps.Values.Sum());
            foreach (var kv in comps.OrderByDescending(k => k.Value))
                sb.AppendLine("  " + kv.Key + ": " + kv.Value);

            sb.AppendLine();
            if (a.Doc.Geometry != null)
                sb.AppendLine("Geometry: " + System.IO.Path.GetFileName(a.Doc.Geometry.Path) + " (" + a.Doc.Geometry.Count + " PolygonGroup)");
            else
                sb.AppendLine("Geometry: not loaded");
            if (!string.IsNullOrEmpty(a.View.LastBuildInfo)) sb.AppendLine("Rendered: " + a.View.LastBuildInfo);

            var armor = a.Doc.Armor;
            if (armor != null)
            {
                sb.AppendLine();
                sb.AppendLine("Armor (XML): " + System.IO.Path.GetFileName(armor.Path));
                sb.AppendLine("Max thickness: " + armor.MaxThickness.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " mm");
                AppendArmorSet(sb, "hull", armor.Hull);
                foreach (var kv in armor.Turrets) AppendArmorSet(sb, "turret " + kv.Key, kv.Value);
                foreach (var kv in armor.Guns) AppendArmorSet(sb, "gun " + kv.Key, kv.Value);
            }

            if (a.Doc.Materials != null)
            {
                sb.AppendLine();
                sb.AppendLine("Textures: root " + a.Doc.TextureRoot);
                sb.AppendLine("  materials: " + a.Doc.Materials.MaterialCount + ", textures loaded: " + a.Doc.Materials.TexturesLoaded +
                              ", not found: " + a.Doc.Materials.Missing.Count);
                foreach (var m in a.Doc.Materials.Missing.Take(12)) sb.AppendLine("    missing: " + m);
                if (a.Doc.Materials.Missing.Count > 12) sb.AppendLine("    ...");
            }

            InfoBox.Text = sb.ToString();
            UpdateParticles();
        }

        private static void AppendArmorSet(StringBuilder sb, string title, Dictionary<string, double> set)
        {
            if (set == null || set.Count == 0) return;
            sb.AppendLine("  " + title + ":");
            var keys = set.Keys.OrderBy(k => ZoneOrder(k)).ThenBy(k => k, StringComparer.Ordinal);
            foreach (var k in keys)
                sb.AppendLine("    " + k.PadRight(16) + set[k].ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " mm");
        }

        private static int ZoneOrder(string key)
        {
            int n;
            if (key.StartsWith("armor_") && int.TryParse(key.Substring(6), out n)) return n;
            return 1000;
        }

        // ---------- Geometry and armor ----------

        private void AttachGeometryDialog()
        {
            var a = Active;
            if (a == null) return;
            var dlg = new OpenFileDialog { Title = "Attach Geometry", Filter = "DAVA geometry (*.scg;*.scg.dvpl)|*.scg;*.dvpl|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                a.Doc.Geometry = GeometryStore.Load(dlg.FileName);
                a.View.SetGeometry(a.Doc.Geometry);
                a.View.FitToScene();
                UpdateInfo();
                StatusText.Text = "Geometry: " + dlg.FileName + " - " + a.View.LastBuildInfo;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not read the geometry:\n" + ex.Message, "Attach Geometry",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool LoadArmorDialog()
        {
            var a = Active;
            if (a == null) return false;
            var dlg = new OpenFileDialog { Title = "Load Armor XML (vehicle file)", Filter = "Vehicle XML (*.xml;*.xml.dvpl)|*.xml;*.dvpl|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return false;
            try
            {
                a.Doc.Armor = ArmorData.Load(dlg.FileName);
                a.View.SetArmor(a.Doc.Armor);
                UpdateInfo();
                StatusText.Text = "Armor: " + dlg.FileName;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not read the armor XML:\n" + ex.Message, "Load Armor XML",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private void SetArmorMode(bool on)
        {
            var a = Active;
            if (a == null) { UpdateUiState(); return; }

            if (on && a.Doc.Armor == null)
            {
                if (!LoadArmorDialog()) { UpdateUiState(); return; }
            }
            a.View.ArmorMode = on;
            a.View.Rebuild();
            UpdateInfo();
            StatusText.Text = on ? "Mode: armor (color = thickness per zone from the XML)" : "Mode: normal";
            UpdateUiState();
        }

        private void SetTexturesMode(bool on)
        {
            var a = Active;
            if (a == null) { UpdateUiState(); return; }
            a.View.TexturesMode = on;
            a.View.Rebuild();
            UpdateInfo();
            StatusText.Text = on ? "Textures on   |   " + a.View.LastBuildInfo : "Textures off";
            UpdateUiState();
        }

        private void SetTextureRootDialog()
        {
            var a = Active;
            if (a == null) return;
            var dlg = new OpenFolderDialog
            {
                Title = "Texture root (the folder that contains images / images_pbr)",
                InitialDirectory = a.Doc.TextureRoot
            };
            if (dlg.ShowDialog(this) != true) return;

            TextureLoader.ClearCache();
            a.Doc.TextureRoot = dlg.FolderName;
            a.Doc.Materials = new MaterialLibrary(a.Doc.Scene, dlg.FolderName);
            a.View.TexturesMode = true;
            a.View.SetResourceRoot(dlg.FolderName);
            a.View.SetMaterials(a.Doc.Materials);
            UpdateInfo();
            StatusText.Text = "Texture root: " + dlg.FolderName + "   |   " + a.View.LastBuildInfo;
            UpdateUiState();
        }

        private void UpdateParticles()
        {
            var a = Active;
            if (a == null) { ParticlesBox.Text = ""; return; }

            var sb = new StringBuilder();
            int effects = 0, emitters = 0;
            var lines = new List<string>();
            foreach (var e in a.Doc.Scene.AllEntities())
            {
                foreach (var c in e.Components())
                {
                    if (c.Key != "ParticleEffectComponent") continue;
                    effects++;
                    var list = c.Value.GetArray("pe.emitters");
                    int n = list == null ? 0 : list.Count;
                    emitters += n;
                    lines.Add(e.Name + "  - emitters: " + n);
                    if (list != null)
                    {
                        foreach (var v in list)
                        {
                            var em = v.Value as KeyedArchive;
                            if (em == null) continue;
                            var data = em.GetArray("emitter.data");
                            var d0 = (data != null && data.Count > 0) ? data[0].Value as KeyedArchive : null;
                            string id = d0 == null ? "?" : d0.GetInt("emitter.id").ToString();
                            string q = d0 == null ? "" : d0.GetString("emitter.quality");
                            var pos = em.GetFloats("emitter.position");
                            string ps = (pos != null && pos.Length >= 3)
                                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.##}, {1:0.##}, {2:0.##})", pos[0], pos[1], pos[2])
                                : "";
                            lines.Add("    #" + id + (string.IsNullOrEmpty(q) ? "" : " [" + q + "]") + "  " + ps);
                        }
                    }
                }
            }

            sb.AppendLine("Effects in the scene: " + effects + ", emitters: " + emitters);
            sb.AppendLine();
            foreach (var l in lines) sb.AppendLine(l);
            if (effects > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Emitters in the scene are references (#id): the particle parameters are stored in");
                sb.AppendLine("a separate effect library, which is not inside the scene. For a preview");
                sb.AppendLine("that file is needed. In the 3D view an effect is shown as a purple icon.");
            }
            ParticlesBox.Text = sb.ToString();
        }

        // ---------- settings ----------

        public void ApplySettingsTo(SceneViewport v)
        {
            v.ShowLights = _settings.ShowLights;
            v.ShowCameras = _settings.ShowCameras;
            v.ShowEffects = _settings.ShowEffects;
            v.ShowSounds = _settings.ShowSounds;
            v.ShowSlots = _settings.ShowSlots;
            v.ShowLandscape = _settings.ShowLandscape;
            v.ShowGrid = _settings.ShowGrid;
            v.ShowAxes = _settings.ShowAxes;
            v.SoloAnimations = _settings.SoloAnimations;
            v.BlenderNavigation = _settings.BlenderNavigation;
            v.LitMode = _settings.LitMode;

            var q = new GpuQuality
            {
                Msaa = new[] { 1, 2, 4, 8 }[Math.Max(0, Math.Min(3, _settings.Antialiasing))],
                ShadowSize = new[] { 0, 1024, 2048, 4096, 8192 }[Math.Max(0, Math.Min(4, _settings.ShadowQuality))],
                ModelQuality = _settings.ModelQuality,
                TextureSkip = 2 - Math.Max(0, Math.Min(2, _settings.TextureQuality)),
                Anisotropy = new[] { 1, 4, 8, 16 }[Math.Max(0, Math.Min(3, _settings.AnisotropicFiltering))],
                FogQuality = _settings.FogQuality,
                DebugView = _settings.DebugView,
                TwoChannel = _settings.TwoChannelLayout
            };
            v.SetGraphics(q, _settings.LodTransition);

            if (_settings.UseGpu && !v.GpuActive)
            {
                string err;
                if (!v.TryEnableGpu(out err))
                {
                    StatusText.Text = "Direct3D renderer is not available: " + err;
                    _settings.UseGpu = false;
                }
            }
            else if (!_settings.UseGpu && v.GpuActive)
            {
                v.DisableGpu();
            }
        }

        private void ShowSettings()
        {
            var w = new SettingsWindow(_settings, () =>
            {
                _iconFlags[0] = _settings.ShowLights; _iconFlags[1] = _settings.ShowCameras; _iconFlags[2] = _settings.ShowEffects;
                _iconFlags[3] = _settings.ShowSounds; _iconFlags[4] = _settings.ShowSlots; _iconFlags[5] = _settings.ShowLandscape;
                foreach (var t in _tabs) { ApplySettingsTo(t.View); t.View.Rebuild(); }
                UpdateInfo();
                UpdateUiState();
            });
            w.Owner = this;
            w.ShowDialog();
        }

        // ---------- import of several scenes into the current one ----------

        private void ImportScenesDialog()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import scenes into the current scene",
                Filter = "DAVA scene (*.sc2;*.sc2.dvpl)|*.sc2;*.dvpl|All files|*.*",
                Multiselect = true
            };
            if (dlg.ShowDialog(this) != true) return;

            if (Active == null) NewScene();
            var a = Active;
            if (a == null) return;

            int ok = 0;
            var errors = new List<string>();
            foreach (var f in dlg.FileNames)
            {
                try { ImportScene(a, f); ok++; }
                catch (Exception ex) { errors.Add(System.IO.Path.GetFileName(f) + ": " + ex.Message); }
            }

            StatusText.Text = "Imported " + ok + " scene(s)" + (errors.Count > 0 ? ", " + errors.Count + " failed" : "") + "   |   " + a.View.LastBuildInfo;
            if (errors.Count > 0)
                MessageBox.Show(this, string.Join("\n", errors), "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
            a.View.FitToScene();
            UpdateInfo();
        }

        private void ImportScene(DocTab a, string path)
        {
            string full = System.IO.Path.GetFullPath(path);
            var sc = Sc2Scene.Load(full);

            string stem = System.IO.Path.GetFileName(full);
            if (stem.EndsWith(".dvpl", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 5);
            if (stem.EndsWith(".sc2", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 4);

            var assets = new SceneAssets { Name = stem, ScenePath = full, Scene = sc, TextureRoot = MaterialLibrary.DetectRoot(full) };
            string scg = GeometryStore.FindFor(full);
            if (scg != null)
            {
                try { assets.Geometry = GeometryStore.Load(scg); } catch (Exception) { }
            }
            assets.Materials = new MaterialLibrary(sc, assets.TextureRoot);

            var group = EntityNode.CreateEmpty(stem);
            group.Assets = assets;
            foreach (var r in sc.Roots)
            {
                r.Parent = group;
                group.Children.Add(r);
            }
            a.Doc.ImportGroup(group, a.Doc.Selected);
        }

        // ---------- export ----------

        private GeometryStore GeometryOf(DocTab a, EntityNode e)
        {
            var assets = e.FindAssets();
            return assets != null ? assets.Geometry : a.Doc.Geometry;
        }

        private void ExportSceneDialog()
        {
            var a = Active;
            if (a == null) return;
            if (a.Doc.HasImports)
            {
                MessageBox.Show(this, "This scene contains imported scenes and cannot be exported as one file yet.", "Export scene");
                return;
            }

            var opt = new ExportSceneWindow(a.Doc.Scene) { Owner = this };
            if (opt.ShowDialog() != true || !opt.Version.HasValue) return;

            var dlg = new SaveFileDialog
            {
                Title = "Export scene",
                Filter = "DAVA scene (*.sc2)|*.sc2",
                FileName = System.IO.Path.GetFileNameWithoutExtension(a.Doc.Title) + ".sc2"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                a.Doc.Scene.Save(dlg.FileName, opt.Version.Value, true);
                StatusText.Text = "Exported scene (version " + opt.Version.Value + "): " + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Export failed:\n" + ex.Message, "Export scene", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportFbx()
        {
            var a = Active;
            if (a == null) return;
            var win = new ExportFbxWindow(a.Doc.Armor != null ? a.Doc.Armor.Path : null) { Owner = this };
            if (win.ShowDialog() != true) return;
            var o = win.Result;
            o.LodFilter = a.View.LodFilter;

            var dlg = new SaveFileDialog
            {
                Title = "Export FBX",
                Filter = "FBX (*.fbx)|*.fbx",
                FileName = System.IO.Path.GetFileNameWithoutExtension(a.Doc.Title) + ".fbx"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string report = FbxExporter.Export(dlg.FileName, a.Doc.Scene, e => GeometryOf(a, e), e => a.View.IsEntityHidden(e), a.View.Players.ToList(), o);
                StatusText.Text = "Exported FBX (" + report + "): " + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "FBX export failed:\n" + ex.Message, "Export FBX", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportObj()
        {
            var a = Active;
            if (a == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "Export geometry to OBJ",
                Filter = "Wavefront OBJ (*.obj)|*.obj",
                FileName = System.IO.Path.GetFileNameWithoutExtension(a.Doc.Title) + ".obj"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string report;
                int n = ObjExporter.Export(a.Doc.Scene, e => GeometryOf(a, e), dlg.FileName, a.View.LodFilter, out report);
                StatusText.Text = "Exported " + report + ": " + dlg.FileName;
                if (n == 0) MessageBox.Show(this, "Nothing to export: no geometry (.scg) is loaded.", "Export OBJ");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Export failed:\n" + ex.Message, "Export OBJ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SendToBlender()
        {
            var a = Active;
            if (a == null) return;

            string blender = _settings.BlenderPath;
            if (string.IsNullOrEmpty(blender) || !System.IO.File.Exists(blender))
            {
                var dlg = new OpenFileDialog { Title = "Select blender.exe", Filter = "Blender (blender.exe)|blender.exe|All files|*.*" };
                if (dlg.ShowDialog(this) != true) return;
                blender = dlg.FileName;
                _settings.BlenderPath = blender;
                _settings.Save();
            }

            try
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ResourceEditor");
                System.IO.Directory.CreateDirectory(dir);
                string obj = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(a.Doc.Title) + ".obj");
                string report;
                int n = ObjExporter.Export(a.Doc.Scene, e => GeometryOf(a, e), obj, a.View.LodFilter, out report);
                if (n == 0)
                {
                    MessageBox.Show(this, "Nothing to send: no geometry (.scg) is loaded.", "Send to Blender");
                    return;
                }

                string py = System.IO.Path.Combine(dir, "import_to_blender.py");
                string objPy = obj.Replace("\\", "/");
                System.IO.File.WriteAllText(py,
                    "import bpy\n" +
                    "bpy.ops.wm.read_factory_settings(use_empty=True)\n" +
                    "try:\n" +
                    "    bpy.ops.wm.obj_import(filepath=r'" + objPy + "', forward_axis='Y', up_axis='Z')\n" +
                    "except Exception:\n" +
                    "    bpy.ops.import_scene.obj(filepath=r'" + objPy + "', axis_forward='Y', axis_up='Z')\n");

                Process.Start(new ProcessStartInfo
                {
                    FileName = blender,
                    Arguments = "--python \"" + py + "\"",
                    UseShellExecute = false
                });
                StatusText.Text = "Sent to Blender: " + report;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not start Blender:\n" + ex.Message, "Send to Blender", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ---------- creating objects ----------

        private DocTab EnsureDoc()
        {
            if (Active == null) NewScene();
            return Active;
        }

        private void AddLightNode(int type)
        {
            var a = EnsureDoc();
            if (a == null) return;
            var node = EntityNode.CreateLight(type, EntityNode.LightTypeNames[type] + " Light", a.Doc.Scene.IsV2);
            a.Doc.AddNode(node, null, a.View.TargetPoint);
            StatusText.Text = "Added " + EntityNode.LightTypeNames[type] + " light at the view target. Edit it in the Properties tab; G / R / S moves it.";
        }

        private void AddCameraNode()
        {
            var a = EnsureDoc();
            if (a == null) return;
            var node = EntityNode.CreateCamera("Camera", a.Doc.Scene.IsV2);
            a.Doc.AddNode(node, null, a.View.TargetPoint);
            StatusText.Text = "Added a camera at the view target.";
        }

        private void AddEmptyNode()
        {
            var a = EnsureDoc();
            if (a == null) return;
            var node = EntityNode.CreateEmpty("Entity", a.Doc.Scene.IsV2);
            a.Doc.AddNode(node, a.Doc.Selected, a.View.TargetPoint);
        }

        private void SetToolMode(int mode)
        {
            _toolMode = mode;
            foreach (var t in _tabs) t.View.SetToolMode(mode);
            StatusText.Text = mode == 0 ? "Select" : (mode == 1 ? "Move tool: drag an arrow (or press G)" : (mode == 2 ? "Rotate tool: drag a ring (or press R)" : "Scale tool: drag a handle (or press S)"));
        }

        private void ShowAddMenu()
        {
            var cm = new ContextMenu();
            Action<ItemsControl, string, string> add = (parent, header, cmd) =>
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (s, e) => Execute(cmd, header);
                parent.Items.Add(mi);
            };
            add(cm, "Empty", "addEmpty");
            var lights = new MenuItem { Header = "Light" };
            add(lights, "Point", "addLight2");
            add(lights, "Directional", "addLight0");
            add(lights, "Spot", "addLight1");
            add(lights, "Ambient", "addLight4");
            add(lights, "Sky", "addLight3");
            cm.Items.Add(lights);
            add(cm, "Camera", "addCamera");
            cm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        private void ToggleAnimations()
        {
            var a = Active;
            bool on = !(a == null || a.View.AnimationPlaying);
            foreach (var t in _tabs) t.View.AnimationPlaying = on;
            StatusText.Text = on ? "Animations: playing" : "Animations: paused";
            UpdateUiState();
        }

        private void SetLod(int lod)
        {
            var a = Active;
            if (a == null) return;
            a.View.LodFilter = lod;
            a.View.Rebuild();
            UpdateInfo();
            StatusText.Text = lod < 0 ? "All LODs shown" : "Showing LOD " + lod;
            UpdateUiState();
        }

        // which icons to show: lights, cameras, effects, sounds, slots, landscape
        private readonly bool[] _iconFlags = { true, true, true, true, true, true };

        private void SetIconFlag(int index, bool on)
        {
            _iconFlags[index] = on;
            _settings.ShowLights = _iconFlags[0]; _settings.ShowCameras = _iconFlags[1]; _settings.ShowEffects = _iconFlags[2];
            _settings.ShowSounds = _iconFlags[3]; _settings.ShowSlots = _iconFlags[4]; _settings.ShowLandscape = _iconFlags[5];
            _settings.Save();
            foreach (var t in _tabs)
            {
                ApplySettingsTo(t.View);
                t.View.Rebuild();
            }
            UpdateInfo();
        }

        private void UpdateMaterialsPanel()
        {
            var a = Active;
            if (a == null) { _matPanel.Bind(null, null, null); return; }
            var sel = a.Doc.Selected;
            var assets = sel == null ? null : sel.FindAssets();
            var lib = assets != null && assets.Materials != null ? assets.Materials : a.Doc.Materials;
            _matPanel.Bind(a.Doc, lib, sel, e => a.View.EffectiveLodFor(e));
        }

        // ---------- Drag&Drop, keys, closing ----------

        /// <summary>A scene file from the library or from a drop: added to the open scene (default) or opened in a new tab (Shift inverts).</summary>
        private void OpenOrImport(string path)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool add = _settings.AddToOpenScene ^ shift;
            if (add && Active != null)
            {
                try
                {
                    ImportScene(Active, path);
                    StatusText.Text = "Added to the open scene: " + System.IO.Path.GetFileName(path);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not add the scene:\n" + ex.Message, "Add scene", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                UpdateInfo();
                return;
            }
            OpenScene(path);
        }

        private void TakeScreenshot()
        {
            var a = Active;
            if (a == null) { StatusText.Text = "Open a scene first"; return; }

            string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "screenshots");
            try { Directory.CreateDirectory(dir); }
            catch (Exception)
            {
                dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ResourceEditor", "screenshots");
                try { Directory.CreateDirectory(dir); } catch (Exception) { }
            }
            string stem = System.IO.Path.GetFileNameWithoutExtension(a.Doc.Title);
            string file = System.IO.Path.Combine(dir, stem + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            string err;
            StatusText.Text = a.View.SaveScreenshot(file, out err) ? "Screenshot saved: " + file : "Screenshot failed: " + err;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null) return;
            foreach (var f in files)
            {
                if (Directory.Exists(f)) _library.SetRoot(f);
                else if (f.EndsWith(".sc2", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sc2.dvpl", StringComparison.OrdinalIgnoreCase)) OpenOrImport(f);
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                TakeScreenshot();
                e.Handled = true;
                return;
            }
            if (Keyboard.FocusedElement is TextBox) return;

            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Shift && Active != null && !Active.View.ModalActive)
            {
                ShowAddMenu();
                e.Handled = true;
                return;
            }
            if (Active != null && Active.View.HandleKey(e)) { e.Handled = true; return; }

            if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                Execute("delete", "Delete Selection");
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
            {
                Execute("focus", "Focus on Selection");
                e.Handled = true;
                return;
            }

            foreach (var g in _gestures)
            {
                if (g.Gesture.Matches(null, e))
                {
                    Execute(g.Cmd, g.Title);
                    e.Handled = true;
                    return;
                }
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            foreach (var dt in _tabs.ToList())
            {
                if (!ConfirmClose(dt.Doc))
                {
                    e.Cancel = true;
                    return;
                }
                dt.Doc.IsModified = false; // do not ask again
            }
        }
    }
}

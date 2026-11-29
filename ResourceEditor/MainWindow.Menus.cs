using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace ResourceEditor
{
    /// <summary>Menus and toolbars - the structure is taken from mainwindow.ui and the TArc modules of the original.</summary>
    public partial class MainWindow
    {
        private readonly List<(KeyGesture Gesture, string Cmd, string Title)> _gestures = new List<(KeyGesture, string, string)>();
        private readonly Dictionary<string, ToolBar> _toolbarMap = new Dictionary<string, ToolBar>();
        private readonly List<FrameworkElement> _needDoc = new List<FrameworkElement>();
        private MenuItem _miUndo, _miRedo, _miArmor, _miShaded, _miLods, _miTex, _miCamLight, _miAnim, _miLit;
        private readonly MenuItem[] _miLodItems = new MenuItem[5];
        private System.Windows.Controls.Primitives.ToggleButton _tbArmor, _tbTex, _tbAnim;
        private Button _tbUndo, _tbRedo;

        private static FrameworkElement Icon(string name, double size)
        {
            return IconProvider.Create(name, size);
        }

        private MenuItem MI(string header, string cmd, string gesture = null, string icon = null, bool needDoc = false)
        {
            var mi = new MenuItem { Header = header };
            if (gesture != null)
            {
                mi.InputGestureText = gesture;
                try
                {
                    var g = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(gesture);
                    _gestures.Add((g, cmd, header));
                }
                catch (Exception) { }
            }
            if (icon != null) mi.Icon = Icon(icon, 16);
            mi.Click += (s, e) => Execute(cmd, header);
            if (needDoc) _needDoc.Add(mi);
            return mi;
        }

        private static MenuItem Sub(string header, params object[] items)
        {
            var m = new MenuItem { Header = header };
            foreach (var o in items) m.Items.Add(o);
            return m;
        }

        private static Separator Sep() { return new Separator(); }

        private MenuItem IconToggle(string title, int index)
        {
            var mi = new MenuItem { Header = title, IsCheckable = true, IsChecked = true };
            mi.Click += (s, e) => SetIconFlag(index, mi.IsChecked);
            return mi;
        }

        private void BuildMenus()
        {
            // --- File ---
            var file = Sub("_File",
                MI("New Scene", "new", "Ctrl+N", "newscene"),
                MI("Open Scene...", "open", "Ctrl+O", "openscene"),
                MI("Open Scene Quickly", "openQuick"),
                MI("Open Project...", "openProject", "Ctrl+Shift+O", "openproject"),
                Sep(),
                MI("Attach Geometry (.scg)...", "attachScg", null, null, true),
                Sep(),
                MI("Save Scene", "save", "Ctrl+S", "savescene", true),
                MI("Save Scene As...", "saveAs", "Ctrl+Shift+S", "save_as", true),
                MI("Save To Folder With Children", "saveToFolder", null, "savescenetofolder"),
                Sep(),
                MI("Import Scenes (several .sc2)...", "import", null, "import"),
                MI("Screenshot (F5)", "screenshot", null, "screenshot", true),
                Sep(),
                MI("Export Scene (choose version)...", "exportScene", null, "export", true),
                MI("Export FBX (no materials)...", "exportFbx", null, "export", true),
                MI("Export Geometry to OBJ...", "exportObj", null, "export", true),
                MI("Send to Blender", "sendBlender", null, null, true),
                Sep(),
                MI("Exit", "exit"));

            // --- Edit ---
            _miUndo = MI("Undo", "undo", "Ctrl+Z", "edit_undo");
            _miRedo = MI("Redo", "redo", "Ctrl+Y", "edit_redo");
            var edit = Sub("_Edit",
                _miUndo,
                _miRedo,
                Sep(),
                MI("Add Entity", "addEntity", null, "add_green", true),
                Sub("Add",
                    MI("Empty", "addEmpty"),
                    Sub("Light",
                        MI("Point Light", "addLight2"),
                        MI("Directional Light", "addLight0"),
                        MI("Spot Light", "addLight1"),
                        MI("Ambient Light", "addLight4"),
                        MI("Sky Light", "addLight3")),
                    MI("Camera", "addCamera")),
                MI("Add Model", "addModel"),
                MI("Delete Selection", "delete", null, "remove", true),
                Sep(),
                MI("Place on landscape", "placeOnLand", null, "modify_placeonland"),
                MI("Enable snap to landscape", "snapToLand", null, "modify_snaptoland"),
                MI("Center Pivot Point", "centerPivot"),
                MI("Zero Pivot Point", "zeroPivot"),
                MI("Reset Transform", "resetTransform", null, "modify_reset"),
                MI("Lock Transform", "lockTransform"),
                MI("Unlock Transform", "unlockTransform"));

            // --- View ---
            var toolbarsMenu = new MenuItem { Header = "Toolbars" };
            toolbarsMenu.Tag = "toolbarsMenu";

            var dockMenu = Sub("Dock Windows");
            var miLeft = new MenuItem { Header = "Scene Tree / Library", IsCheckable = true, IsChecked = true };
            miLeft.Checked += (s, e) => { LeftPanel.Visibility = Visibility.Visible; LeftCol.Width = new GridLength(290); };
            miLeft.Unchecked += (s, e) => { LeftPanel.Visibility = Visibility.Collapsed; LeftCol.Width = new GridLength(0); };
            var miRight = new MenuItem { Header = "Properties / Scene Info / Editors", IsCheckable = true, IsChecked = true };
            miRight.Checked += (s, e) => { RightPanel.Visibility = Visibility.Visible; RightCol.Width = new GridLength(360); };
            miRight.Unchecked += (s, e) => { RightPanel.Visibility = Visibility.Collapsed; RightCol.Width = new GridLength(0); };
            dockMenu.Items.Add(miLeft);
            dockMenu.Items.Add(miRight);

            var gizmo = new MenuItem { Header = "Show Editor Gizmo", IsCheckable = true, IsChecked = true, InputGestureText = "F12" };
            gizmo.Checked += (s, e) => SetGizmo(true);
            gizmo.Unchecked += (s, e) => SetGizmo(false);
            try { _gestures.Add(((KeyGesture)new KeyGestureConverter().ConvertFromInvariantString("F12"), "toggleGizmo", "Show Editor Gizmo")); } catch (Exception) { }
            _gizmoItem = gizmo;

            var view = Sub("_View",
                toolbarsMenu,
                Sub("Light",
                    MI("Albedo", "lightAlbedo"),
                    MI("Ambient", "lightAmbient"),
                    MI("Diffuse", "lightDiffuse"),
                    MI("Specular", "lightSpecular")),
                dockMenu,
                Sep(),
                MI("Reset Camera", "fit", null, "camera", true),
                _miShaded = MI("Shaded", "viewShaded", null, null, true),
                _miAnim = MI("Animation Playing", "animToggle", "Alt+A", null, true),
                _miLit = MI("Lit Mode (scene lights)", "litMode", null, null, true),
                _miTex = MI("Textures", "viewTextures", "Ctrl+Shift+T", null, true),
                MI("Set Textures Root...", "texRoot", null, null, true),
                _miArmor = MI("Armor View", "viewArmor", "Ctrl+B", null, true),
                MI("Load Armor XML...", "armorXml", null, null, true),
                Sub("LOD",
                    _miLodItems[0] = MI("LOD 0", "lod0", null, null, true),
                    _miLodItems[1] = MI("LOD 1", "lod1", null, null, true),
                    _miLodItems[2] = MI("LOD 2", "lod2", null, null, true),
                    _miLodItems[3] = MI("LOD 3", "lod3", null, null, true),
                    _miLodItems[4] = MI("All LODs", "lodAll", null, null, true)),
                Sub("Show Icons",
                    IconToggle("Lights", 0), IconToggle("Cameras", 1), IconToggle("Effects", 2),
                    IconToggle("Sounds", 3), IconToggle("Slots", 4), IconToggle("Landscape", 5)),
                Sep(),
                MI("Focus on Selection", "focus", "F", null, true),
                Sep(),
                gizmo,
                MI("Show Lightmap Canvas", "lightmapCanvas"),
                MI("Show Static Occlusion", "showOcclusion"),
                MI("Enable Visibility System", "visibilitySystem", "Alt+Shift+V"));

            // --- Quality ---
            var quality = Sub("_Quality", Sep(), MI("Custom...", "qualityCustom"));

            // --- Scene ---
            var scene = Sub("_Scene",
                Sub("Landscape save",
                    MI("Save Heightmap as Image", "saveHeightmap"),
                    MI("Save Landscape Texture", "saveLandscapeTexture")),
                Sub("Visibility Check System",
                    MI("Enable Visibility System", "visibilitySystem", "Alt+Shift+V"),
                    MI("Refresh Visibility System", "visibilityRefresh", "Alt+R"),
                    Sep(),
                    MI("Fix Current Frame", "visibilityFix", "Alt+V"),
                    MI("Release Fixed Frame", "visibilityRelease", "Ctrl+Alt+V")),
                _miCamLight = MI("Camera Light", "cameraLight", "Alt+L", null, true),
                MI("Convert modified textures", "convertTextures", null, "reloadtextures"),
                Sep(),
                MI("Height Map Editor", "heightMapEditor", "Ctrl+E", "heightmapeditor"),
                MI("Tile Mask Editor", "tileMaskEditor", "Ctrl+T", "landscape"),
                MI("Not Passable Landscape", "notPassable", "Ctrl+A", "notpassableterrain"),
                MI("Ruler Tool", "rulerTool", "Ctrl+R", "rulertool"),
                MI("Custom Colors Editor", "customColors", null, "customcolors"),
                MI("WayEditor", "wayEditor"),
                MI("Bake waypoints", "bakeWaypoints"),
                Sep(),
                MI("Build Static Occlusion", "buildOcclusion"),
                MI("Invalidate Static Occlusion", "invalidateOcclusion"),
                Sep(),
                MI("Snap Camera To Landscape", "snapCamera", null, "snapcamera"),
                Sep(),
                MI("Validate scene", "validateScene"));

            // --- Tools ---
            var tools = Sub("_Tools",
                MI("Texture Converter", "textureConverter", "Alt+T", "reloadtextures"),
                MI("Material Editor", "materialEditor", "Ctrl+M", "materialeditor"),
                MI("Cubemap Editor", "cubemapEditor", null, "cubemap"),
                MI("ImageSplitter", "imageSplitter"),
                MI("Height Delta Tool", "heightDelta"),
                Sep(),
                MI("Settings...", "settings", "Ctrl+,", "settings"));

            // --- Help ---
            var help = Sub("_Help", MI("Resource Editor Help", "help", "F1"), MI("About...", "settings"));

            MainMenu.Items.Add(file);
            MainMenu.Items.Add(edit);
            MainMenu.Items.Add(view);
            MainMenu.Items.Add(quality);
            MainMenu.Items.Add(scene);
            MainMenu.Items.Add(tools);
            MainMenu.Items.Add(help);

            _toolbarsMenuItem = toolbarsMenu;
        }

        private MenuItem _gizmoItem;
        private MenuItem _toolbarsMenuItem;

        private void SetGizmo(bool on)
        {
            _showGizmo = on;
            foreach (var t in _tabs)
            {
                t.View.ShowGizmo = on;
                t.View.Rebuild();
            }
        }

        // ---------- Toolbars ----------

        private Button TB(string cmd, string tip, string icon, bool needDoc = false)
        {
            var b = new Button { ToolTip = tip, Content = Icon(icon, 20), Padding = new Thickness(3), Focusable = false };
            b.Click += (s, e) => Execute(cmd, tip);
            if (needDoc) _needDoc.Add(b);
            return b;
        }

        private ToolBar MakeToolbar(string name, int band, params object[] items)
        {
            var tb = new ToolBar { Band = band, BandIndex = band };
            foreach (var o in items) tb.Items.Add(o);
            Toolbars.ToolBars.Add(tb);
            _toolbarMap[name] = tb;
            return tb;
        }

        private void BuildToolbars()
        {
            _tbUndo = TB("undo", "Undo", "edit_undo");
            _tbRedo = TB("redo", "Redo", "edit_redo");

            MakeToolbar("Main Toolbar", 0,
                TB("new", "New Scene", "newscene"),
                TB("open", "Open Scene", "openscene"),
                TB("save", "Save Scene", "savescene", true),
                TB("openProject", "Open Project", "openproject"),
                new Separator(),
                _tbUndo,
                _tbRedo,
                new Separator(),
                TB("materialEditor", "Material Editor", "materialeditor"),
                TB("textureConverter", "Texture Converter", "reloadtextures"),
                new Separator(),
                TB("addEntity", "Add Entity", "add_green", true),
                TB("delete", "Delete Selection", "remove", true));

            // manipulation modes (Select/Move/Rotate/Scale) - toggle buttons
            var modes = new List<ToggleButton>();
            Func<string, string, string, int, ToggleButton> mode = (name, tip, icon, idx) =>
            {
                var t = new ToggleButton { ToolTip = tip, Content = Icon(icon, 20), Padding = new Thickness(3), Focusable = false };
                t.Click += (s, e) =>
                {
                    foreach (var m in modes) m.IsChecked = ReferenceEquals(m, t);
                    SetToolMode(idx);
                };
                modes.Add(t);
                return t;
            };
            var sel = mode("Select", "Select", "modify_select", 0);
            sel.IsChecked = true;

            MakeToolbar("Modification Toolbar", 1,
                sel,
                mode("Move", "Move (G)", "modify_move", 1),
                mode("Rotate", "Rotate (R)", "modify_rotate", 2),
                mode("Scale", "Scale (S)", "modify_scale", 3),
                new Separator(),
                TB("placeOnLand", "Place on landscape", "modify_placeonland"),
                TB("placeOnObj", "Place and align", "modify_placeonobj"),
                TB("snapToLand", "Enable snap to landscape", "modify_snaptoland"),
                TB("resetTransform", "Reset Transform", "modify_reset"));

            MakeToolbar("Landscape Toolbar", 1,
                TB("forceFirstLod", "Force first LOD on Landscape", "landscape"),
                TB("heightMapEditor", "Height Map Editor (Ctrl+E)", "heightmapeditor"),
                TB("tileMaskEditor", "Tile Mask Editor (Ctrl+T)", "landscapesettings"),
                TB("notPassable", "Not Passable Landscape (Ctrl+A)", "notpassableterrain"),
                TB("rulerTool", "Ruler Tool (Ctrl+R)", "rulertool"),
                TB("customColors", "Custom Colors Editor", "customcolors"),
                TB("wayEditor", "WayEditor", "object_select"));

            _tbArmor = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { IconProvider.Create("armor", 18), new TextBlock { Text = " Armor", VerticalAlignment = VerticalAlignment.Center } } },
                ToolTip = "Armor mode: color = thickness per zone (needs the vehicle XML)",
                Padding = new Thickness(6, 3, 6, 3),
                Focusable = false
            };
            _tbArmor.Click += (s, e) => SetArmorMode(_tbArmor.IsChecked == true);
            _needDoc.Add(_tbArmor);
            _tbTex = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { IconProvider.Create("textures", 18), new TextBlock { Text = " Textures", VerticalAlignment = VerticalAlignment.Center } } },
                ToolTip = "Show textures (texture root: View → Set Textures Root)",
                Padding = new Thickness(6, 3, 6, 3),
                Focusable = false
            };
            _tbTex.Click += (s, e) => SetTexturesMode(_tbTex.IsChecked == true);
            _needDoc.Add(_tbTex);
            _tbAnim = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = "▶ Animation",
                ToolTip = "Play / pause all animations (Alt+A)",
                Padding = new Thickness(6, 3, 6, 3),
                Focusable = false,
                IsChecked = true
            };
            _tbAnim.Click += (s, e) => ToggleAnimations();
            _needDoc.Add(_tbAnim);
            MakeToolbar("View Toolbar", 1, _tbAnim, _tbTex, _tbArmor);

            MakeToolbar("Scene Toolbar", 2,
                TB("convertTextures", "Convert modified textures", "reloadtextures"));

            MakeToolbar("Camera Toolbar", 2,
                TB("snapCamera", "Snap Camera To Landscape", "snapcamera"),
                TB("fit", "Reset Camera", "camera", true));

            // View -> Toolbars: visibility toggles
            foreach (var kv in _toolbarMap)
            {
                var bar = kv.Value;
                var mi = new MenuItem { Header = kv.Key, IsCheckable = true, IsChecked = true };
                mi.Checked += (s, e) => bar.Visibility = Visibility.Visible;
                mi.Unchecked += (s, e) => bar.Visibility = Visibility.Collapsed;
                _toolbarsMenuItem.Items.Add(mi);
            }
        }

        // ---------- Element state ----------

        private void UpdateUiState()
        {
            var a = Active;
            bool has = a != null;
            foreach (var el in _needDoc) el.IsEnabled = has;

            bool canUndo = has && a.Doc.CanUndo;
            bool canRedo = has && a.Doc.CanRedo;

            if (_miUndo != null)
            {
                _miUndo.IsEnabled = canUndo;
                _miUndo.Header = canUndo && a.Doc.UndoTitle != null ? "Undo " + a.Doc.UndoTitle : "Undo";
            }
            if (_miRedo != null)
            {
                _miRedo.IsEnabled = canRedo;
                _miRedo.Header = canRedo && a.Doc.RedoTitle != null ? "Redo " + a.Doc.RedoTitle : "Redo";
            }
            bool armorOn = has && a.View.ArmorMode;
            if (_miArmor != null) _miArmor.IsChecked = armorOn;
            if (_miShaded != null) _miShaded.IsChecked = has && !a.View.ArmorMode;
            for (int i = 0; i < _miLodItems.Length; i++)
            {
                if (_miLodItems[i] == null) continue;
                int want = i == 4 ? -1 : i;
                _miLodItems[i].IsChecked = has && a.View.LodFilter == want;
            }
            if (_miCamLight != null) _miCamLight.IsChecked = has && a.View.CameraLight;
            if (_miLit != null) _miLit.IsChecked = has && a.View.LitMode;
            bool animOn = has && a.View.AnimationPlaying;
            if (_miAnim != null) _miAnim.IsChecked = animOn;
            if (_tbAnim != null) _tbAnim.IsChecked = animOn;
            bool texOn = has && a.View.TexturesMode;
            if (_miTex != null) _miTex.IsChecked = texOn;
            if (_tbTex != null) _tbTex.IsChecked = texOn;
            if (_tbArmor != null) _tbArmor.IsChecked = armorOn;
            if (_tbUndo != null) _tbUndo.IsEnabled = canUndo;
            if (_tbRedo != null) _tbRedo.IsEnabled = canRedo;
        }
    }
}

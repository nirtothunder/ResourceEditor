using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ResourceEditor
{
    /// <summary>Settings dialog with tabs: General, Display, Animations, Blender, Controls, About.</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly AppSettings _s;
        private readonly Action _apply;

        private CheckBox _addToOpen, _grid, _axes, _blenderNav, _lit, _lights, _cameras, _effects, _sounds, _slots, _landscape, _solo, _hideAll;
        private TextBox _blenderPath;
        private CheckBox _useGpu, _lodTransition, _suspension;
        private ComboBox _twoCh, _debugView, _aa, _shadows, _modelQ, _textureQ, _aniso, _fogQ, _tankQ, _waterQ, _fxQ;

        public SettingsWindow(AppSettings settings, Action apply)
        {
            _s = settings;
            _apply = apply;

            Title = "Settings";
            Width = 640;
            Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var tabs = new TabControl { Margin = new Thickness(8) };
            tabs.Items.Add(new TabItem { Header = "General", Content = BuildGeneral() });
            tabs.Items.Add(new TabItem { Header = "Display", Content = BuildDisplay() });
            tabs.Items.Add(new TabItem { Header = "Graphics", Content = BuildGraphics() });
            tabs.Items.Add(new TabItem { Header = "Animations", Content = BuildAnimations() });
            tabs.Items.Add(new TabItem { Header = "Blender", Content = BuildBlender() });
            tabs.Items.Add(new TabItem { Header = "Controls", Content = BuildControls() });
            tabs.Items.Add(new TabItem { Header = "About", Content = BuildAbout() });

            var ok = new Button { Content = "OK", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var applyBtn = new Button { Content = "Apply", Width = 80, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
            ok.Click += (a, b) => { Commit(); DialogResult = true; };
            applyBtn.Click += (a, b) => Commit();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
            buttons.Children.Add(ok);
            buttons.Children.Add(applyBtn);
            buttons.Children.Add(cancel);

            var root = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            root.Children.Add(tabs);
            Content = root;
        }

        private static CheckBox Check(string text, bool value)
        {
            return new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 4, 0, 4) };
        }

        private UIElement BuildGeneral()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            _blenderNav = Check("Blender 3.6 style navigation (MMB orbit, Shift+MMB pan, Ctrl+MMB zoom, numpad views)", _s.BlenderNavigation);
            _lit = Check("Lit render mode (scene lights actually illuminate the models)", _s.LitMode);
            _addToOpen = Check("Dropped / double-clicked .sc2 files are ADDED to the open scene (hold Shift to open a new tab instead)", _s.AddToOpenScene);
            sp.Children.Add(_addToOpen);
            sp.Children.Add(_blenderNav);
            sp.Children.Add(_lit);
            return sp;
        }

        private UIElement BuildDisplay()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = "Icons in the 3D view", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
            _lights = Check("Lights", _s.ShowLights);
            _cameras = Check("Cameras", _s.ShowCameras);
            _effects = Check("Particle effects", _s.ShowEffects);
            _sounds = Check("Sounds", _s.ShowSounds);
            _slots = Check("Slots / hardpoints", _s.ShowSlots);
            _landscape = Check("Landscape", _s.ShowLandscape);
            _grid = Check("Grid", _s.ShowGrid);
            _axes = Check("Axes (red / green / blue lines at the origin)", _s.ShowAxes);
            _hideAll = Check("Hide all icons (fastest, use if the view lags)", false);
            _hideAll.Checked += (a, b) => { _lights.IsChecked = _cameras.IsChecked = _effects.IsChecked = _sounds.IsChecked = _slots.IsChecked = false; };
            foreach (var c in new[] { _lights, _cameras, _effects, _sounds, _slots, _landscape, _grid, _axes, _hideAll }) sp.Children.Add(c);
            return sp;
        }

        private static ComboBox Combo(string[] items, int selected)
        {
            var c = new ComboBox { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var i in items) c.Items.Add(i);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            return c;
        }

        private static void AddRow(Grid g, string label, UIElement editor, string note)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4) };
            Grid.SetRow(l, row); Grid.SetColumn(l, 0);
            Grid.SetRow(editor, row); Grid.SetColumn(editor, 1);
            g.Children.Add(l); g.Children.Add(editor);
            if (!string.IsNullOrEmpty(note))
            {
                var n = new TextBlock { Text = note, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 11 };
                Grid.SetRow(n, row); Grid.SetColumn(n, 2);
                g.Children.Add(n);
            }
        }

        private UIElement BuildGraphics()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var root = new StackPanel { Margin = new Thickness(16) };
            scroll.Content = root;

            _useGpu = new CheckBox
            {
                Content = "Use the Direct3D renderer (PBR, shadows, anti-aliasing)",
                IsChecked = _s.UseGpu,
                Margin = new Thickness(0, 0, 0, 4)
            };
            root.Children.Add(_useGpu);
            root.Children.Add(new TextBlock
            {
                Text = "Needs ResourceEditor.D3D.dll (and the files next to it) in the program folder or in a 'gpu' sub-folder. " +
                       "Without it the built-in WPF view is used. Options marked \"Direct3D\" only apply to the Direct3D renderer.",
                Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 0, 0, 10)
            });

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(g);

            _aa = Combo(new[] { "Off", "MSAA 2x", "MSAA 4x", "MSAA 8x" }, _s.Antialiasing);
            AddRow(g, "Anti-aliasing", _aa, "Direct3D");
            _shadows = Combo(new[] { "Off", "Low (1024)", "Medium (2048)", "High (4096)", "Ultra (8192)" }, _s.ShadowQuality);
            AddRow(g, "Shadows", _shadows, "Direct3D");
            _modelQ = Combo(new[] { "Low (base color only)", "Medium (PBR, no normal maps)", "High (full PBR)" }, _s.ModelQuality);
            AddRow(g, "Model quality", _modelQ, "Direct3D");
            _textureQ = Combo(new[] { "Quarter size", "Half size", "Full size" }, _s.TextureQuality);
            AddRow(g, "Texture quality", _textureQ, "Direct3D");
            _aniso = Combo(new[] { "Off", "4x", "8x", "16x" }, _s.AnisotropicFiltering);
            AddRow(g, "Anisotropic filtering", _aniso, "Direct3D");
            _fogQ = Combo(new[] { "Off", "Low", "High" }, _s.FogQuality);
            AddRow(g, "Fog quality", _fogQ, "Direct3D");

            _twoCh = Combo(new[] { "GA (green + alpha)", "AG (alpha + green, DXT5nm)", "RG (red + green)" }, _s.TwoChannelLayout);
            AddRow(g, "Two-channel textures", _twoCh, "Direct3D: how NM / RM / MISC pack their two values");
            _debugView = Combo(new[] { "Off", "Base color", "Normals", "Roughness", "Metallic", "Occlusion (MISC)", "Emissive (MISC)", "Shadow" }, _s.DebugView);
            AddRow(g, "PBR debug view", _debugView, "Direct3D: shows one channel to check the textures");

            _lodTransition = new CheckBox { Content = "LOD transition by view distance", IsChecked = _s.LodTransition, Margin = new Thickness(0, 4, 0, 4) };
            AddRow(g, "LOD transition", _lodTransition, "both renderers");

            _tankQ = Combo(new[] { "Low", "Medium", "High" }, _s.TankQuality);
            AddRow(g, "Tank quality", _tankQ, "saved, not used yet");
            _waterQ = Combo(new[] { "Low", "Medium", "High" }, _s.WaterQuality);
            AddRow(g, "Water quality", _waterQ, "saved, no water in the viewer yet");
            _fxQ = Combo(new[] { "Low", "Medium", "High" }, _s.EffectsQuality);
            AddRow(g, "Effects quality", _fxQ, "saved, effects are not rendered yet");
            _suspension = new CheckBox { Content = "Tank suspension", IsChecked = _s.TankSuspension, Margin = new Thickness(0, 4, 0, 4) };
            AddRow(g, "Suspension", _suspension, "saved, not implemented yet");
            return scroll;
        }

        private UIElement BuildAnimations()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            _solo = Check("Play only one animation among cloned objects", _s.SoloAnimations);
            sp.Children.Add(_solo);
            sp.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
                Margin = new Thickness(0, 8, 0, 0),
                Text = "Some models (for example tanks with idle / kill / shot) are stored as several clones of the same animated object, " +
                       "each with its own animation. With this option on, only one clone of every group is shown and played. " +
                       "Pick the animation in the Animation tab list: the selected one is shown, the others are hidden."
            });
            return sp;
        }

        private UIElement BuildBlender()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = "Path to blender.exe (used by File > Send to Blender)", Margin = new Thickness(0, 0, 0, 6) });
            var row = new DockPanel();
            var browse = new Button { Content = "Browse...", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
            DockPanel.SetDock(browse, Dock.Right);
            _blenderPath = new TextBox { Text = _s.BlenderPath ?? "" };
            row.Children.Add(browse);
            row.Children.Add(_blenderPath);
            browse.Click += (a, b) =>
            {
                var dlg = new OpenFileDialog { Title = "Select blender.exe", Filter = "Blender (blender.exe)|blender.exe|All files|*.*" };
                if (dlg.ShowDialog(this) == true) _blenderPath.Text = dlg.FileName;
            };
            sp.Children.Add(row);
            return sp;
        }

        private UIElement BuildControls()
        {
            return new TextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(16),
                FontFamily = new FontFamily("Consolas"),
                Text =
                    "Blender-style navigation\n" +
                    "------------------------\n" +
                    "Middle mouse drag ........ orbit\n" +
                    "Shift + middle drag ...... pan\n" +
                    "Ctrl + middle drag ....... zoom\n" +
                    "Mouse wheel .............. zoom\n" +
                    "Left click ............... select\n" +
                    "Numpad 1 / Ctrl+1 ........ front / back\n" +
                    "Numpad 3 / Ctrl+3 ........ right / left\n" +
                    "Numpad 7 / Ctrl+7 ........ top / bottom\n" +
                    "Numpad 4 6 8 2 .......... orbit by 15 degrees\n" +
                    "Numpad 5 ................. perspective / orthographic\n" +
                    "Numpad . or F ............ focus on selection\n" +
                    "Home ..................... frame all\n" +
                    "\nClassic mode: right drag = orbit, middle drag = pan.\n"
            };
        }

        private UIElement BuildAbout()
        {
            var grid = new Grid { Margin = new Thickness(24) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var avatarHost = new Border
            {
                Width = 128, Height = 128, CornerRadius = new CornerRadius(64), Margin = new Thickness(0, 0, 24, 0),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(0x30, 0x32, 0x38)), ClipToBounds = true
            };
            var fallback = new TextBlock { Text = "N", FontSize = 56, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            avatarHost.Child = fallback;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("https://avatars.githubusercontent.com/u/141561980?v=4", UriKind.Absolute);
                bmp.DecodePixelWidth = 256;
                bmp.EndInit();
                bmp.DownloadCompleted += (s, e) =>
                {
                    avatarHost.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    avatarHost.Child = null;
                };
                if (!bmp.IsDownloading)
                {
                    avatarHost.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    avatarHost.Child = null;
                }
            }
            catch (Exception) { }
            Grid.SetColumn(avatarHost, 0);
            grid.Children.Add(avatarHost);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = "Resource Editor", FontSize = 26, FontWeight = FontWeights.Bold });
            text.Children.Add(new TextBlock { Text = "C# / WPF port of the DAVA Engine ResourceEditor", Opacity = 0.8, Margin = new Thickness(0, 4, 0, 12) });
            text.Children.Add(new TextBlock { Text = "by nirtothunder", FontSize = 18 });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        private void Commit()
        {
            _s.BlenderNavigation = _blenderNav.IsChecked == true;
            _s.LitMode = _lit.IsChecked == true;
            _s.ShowLights = _lights.IsChecked == true;
            _s.ShowCameras = _cameras.IsChecked == true;
            _s.ShowEffects = _effects.IsChecked == true;
            _s.ShowSounds = _sounds.IsChecked == true;
            _s.ShowSlots = _slots.IsChecked == true;
            _s.ShowLandscape = _landscape.IsChecked == true;
            _s.SoloAnimations = _solo.IsChecked == true;
            _s.AddToOpenScene = _addToOpen.IsChecked == true;
            _s.ShowGrid = _grid.IsChecked == true;
            _s.ShowAxes = _axes.IsChecked == true;
            _s.UseGpu = _useGpu.IsChecked == true;
            _s.DebugView = _debugView.SelectedIndex;
            _s.TwoChannelLayout = _twoCh.SelectedIndex;
            _s.Antialiasing = _aa.SelectedIndex;
            _s.ShadowQuality = _shadows.SelectedIndex;
            _s.ModelQuality = _modelQ.SelectedIndex;
            _s.TextureQuality = _textureQ.SelectedIndex;
            _s.AnisotropicFiltering = _aniso.SelectedIndex;
            _s.FogQuality = _fogQ.SelectedIndex;
            _s.LodTransition = _lodTransition.IsChecked == true;
            _s.TankQuality = _tankQ.SelectedIndex;
            _s.WaterQuality = _waterQ.SelectedIndex;
            _s.EffectsQuality = _fxQ.SelectedIndex;
            _s.TankSuspension = _suspension.IsChecked == true;
            _s.BlenderPath = _blenderPath.Text ?? "";
            _s.Save();
            if (_apply != null) _apply();
        }
    }
}

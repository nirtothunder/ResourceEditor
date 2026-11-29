using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ResourceEditor.Core;

namespace ResourceEditor
{
    /// <summary>Options for the Unity .anim export: how the bone paths are built.</summary>
    public sealed class UnityExportWindow : Window
    {
        private readonly RadioButton _full = new RadioButton { Content = "Full joint chain (UnrealRoot/Root_M/Spine1_M/...)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        private readonly RadioButton _skip = new RadioButton { Content = "Skip the first N levels of the chain:", Margin = new Thickness(0, 2, 0, 2) };
        private readonly RadioButton _flat = new RadioButton { Content = "Joint name only (Spine1_M)", Margin = new Thickness(0, 2, 0, 2) };
        private readonly TextBox _skipN = new TextBox { Text = "1", Width = 40, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBox _prefix = new TextBox { Margin = new Thickness(0, 2, 0, 8) };
        private readonly CheckBox _list = new CheckBox { Content = "Also write a text list of the curve paths (.paths.txt)", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _scale = new TextBox { Text = "1", Width = 70 };
        private readonly ComboBox _axis = new ComboBox { Width = 330, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly CheckBox _reduce = new CheckBox { Content = "Reduce keys (much smaller file, difference below 0.1 mm / 0.01 degree)", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };

        public UnityPathOptions Result { get; private set; }

        private static double ParseScale(string t)
        {
            double v;
            if (double.TryParse((t ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) return v;
            return 1.0;
        }

        public UnityExportWindow()
        {
            Title = "Export to Unity - bone paths";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
                Text = "Unity shows \"(Missing!)\" when a curve path does not exist under the object that has the Animator. " +
                       "Choose the path style that matches the hierarchy of your model in Unity."
            });
            sp.Children.Add(_full);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_skip);
            row.Children.Add(_skipN);
            sp.Children.Add(row);
            sp.Children.Add(_flat);
            sp.Children.Add(new TextBlock { Text = "Prefix (name of the parent objects in Unity, optional, e.g. Armature):", Margin = new Thickness(0, 10, 0, 2) });
            sp.Children.Add(_prefix);
            sp.Children.Add(_list);
            sp.Children.Add(_reduce);
            _axis.Items.Add("Mirror X  (default)");
            _axis.Items.Add("Mirror Z");
            _axis.Items.Add("Rotate 180 degrees about Y (no mirror)");
            _axis.Items.Add("None");
            _axis.SelectedIndex = 0;
            sp.Children.Add(new TextBlock { Text = "Axis conversion into Unity (if the animation looks rotated / mirrored, try another):", Margin = new Thickness(0, 8, 0, 2), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(_axis);
            var srow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            srow.Children.Add(new TextBlock { Text = "Scale (the same as in the FBX export):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            srow.Children.Add(_scale);
            sp.Children.Add(srow);

            var ok = new Button { Content = "Export", Width = 80, IsDefault = true, Margin = new Thickness(0, 12, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, Margin = new Thickness(0, 12, 0, 0) };
            ok.Click += (a, b) =>
            {
                int n;
                if (!int.TryParse(_skipN.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 0) n = 1;
                Result = new UnityPathOptions
                {
                    Mode = _flat.IsChecked == true ? 2 : (_skip.IsChecked == true ? 1 : 0),
                    Skip = n,
                    Prefix = _prefix.Text ?? "",
                    WritePathList = _list.IsChecked == true,
                    Scale = ParseScale(_scale.Text),
                    AxisMode = Math.Max(0, _axis.SelectedIndex),
                    Tolerance = _reduce.IsChecked == true ? 1e-4 : 0
                };
                DialogResult = true;
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            sp.Children.Add(btns);
            Content = sp;
        }
    }

    /// <summary>Asks for the scene version number written to the header when exporting an .sc2.</summary>
    public sealed class ExportSceneWindow : Window
    {
        private readonly TextBox _version = new TextBox { Width = 80 };
        public int? Version { get; private set; }

        public ExportSceneWindow(Sc2Scene scene)
        {
            Title = "Export scene";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            _version.Text = scene.Version.ToString(CultureInfo.InvariantCulture);

            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
                Text = scene.IsV2
                    ? "The scene is written in the new format (KeyedArchive v2). The data is kept as is; only the version number in the file header is changed."
                    : "The scene is written in the classic format. The data is kept as is; only the version number in the file header is changed."
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "Scene version:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(_version);
            row.Children.Add(new TextBlock { Text = "  (source: " + scene.Version + ")", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
            sp.Children.Add(row);

            var ok = new Button { Content = "Export...", Width = 90, IsDefault = true, Margin = new Thickness(0, 14, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, Margin = new Thickness(0, 14, 0, 0) };
            ok.Click += (a, b) =>
            {
                int v;
                if (!int.TryParse(_version.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) || v < 1 || v > 9999)
                {
                    MessageBox.Show(this, "Enter a version number between 1 and 9999.", "Export scene");
                    return;
                }
                Version = v;
                DialogResult = true;
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            sp.Children.Add(btns);
            Content = sp;
        }
    }

    /// <summary>Options of the FBX export (no materials).</summary>
    public sealed class ExportFbxWindow : Window
    {
        private readonly TextBox _scale = new TextBox { Text = "1", Width = 80 };
        private readonly RadioButton _yUp = new RadioButton { Content = "Y-up (FBX standard: Unity, Blender import)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        private readonly RadioButton _zUp = new RadioButton { Content = "Z-up (as in DAVA / Blender scene)", Margin = new Thickness(0, 2, 0, 2) };
        private readonly CheckBox _vehicle = new CheckBox { Content = "Vehicle origins (hull / turret / gun / wheels pivots like the Blender add-on)", IsChecked = true, Margin = new Thickness(0, 8, 0, 2) };
        private readonly TextBox _xml = new TextBox { Margin = new Thickness(0, 2, 0, 0) };
        private readonly CheckBox _skeleton = new CheckBox { Content = "Skeleton and skin weights", IsChecked = true, Margin = new Thickness(0, 8, 0, 2) };
        private readonly CheckBox _anim = new CheckBox { Content = "Animations (one take per clip)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        private readonly RadioButton _allClips = new RadioButton { Content = "All clips found next to the scene", IsChecked = true, Margin = new Thickness(18, 2, 0, 2) };
        private readonly RadioButton _curClip = new RadioButton { Content = "Only the clip that is currently selected", Margin = new Thickness(18, 2, 0, 2) };

        public FbxExportOptions Result { get; private set; }

        public ExportFbxWindow(string vehicleXml)
        {
            Title = "Export FBX (no materials)";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            _xml.Text = vehicleXml ?? "";

            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
                Text = "Exports the visible geometry (the LOD that is shown) with normals and UVs. No materials or textures are written."
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "Scale:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(_scale);
            row.Children.Add(new TextBlock { Text = "  (1 = meters as in the scene, 100 = centimeters)", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
            sp.Children.Add(row);

            sp.Children.Add(new TextBlock { Text = "Up axis:", Margin = new Thickness(0, 8, 0, 2) });
            sp.Children.Add(_yUp);
            sp.Children.Add(_zUp);

            sp.Children.Add(_vehicle);
            sp.Children.Add(new TextBlock { Text = "Vehicle XML (turret positions, optional):", Margin = new Thickness(18, 2, 0, 0), Opacity = 0.8 });
            var xr = new DockPanel { Margin = new Thickness(18, 0, 0, 0) };
            var browse = new Button { Content = "...", Width = 28, Margin = new Thickness(6, 2, 0, 0) };
            DockPanel.SetDock(browse, Dock.Right);
            xr.Children.Add(browse);
            xr.Children.Add(_xml);
            sp.Children.Add(xr);
            browse.Click += (a, b) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Vehicle XML", Filter = "Vehicle XML (*.xml;*.xml.dvpl)|*.xml;*.dvpl|All files|*.*" };
                if (dlg.ShowDialog(this) == true) _xml.Text = dlg.FileName;
            };

            sp.Children.Add(_skeleton);
            sp.Children.Add(_anim);
            sp.Children.Add(_allClips);
            sp.Children.Add(_curClip);

            var ok = new Button { Content = "Export...", Width = 90, IsDefault = true, Margin = new Thickness(0, 14, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, Margin = new Thickness(0, 14, 0, 0) };
            ok.Click += (a, b) =>
            {
                double sc;
                if (!double.TryParse((_scale.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out sc) || sc <= 0)
                {
                    MessageBox.Show(this, "Scale must be a positive number.", "Export FBX");
                    return;
                }
                Result = new FbxExportOptions
                {
                    Scale = sc,
                    YUp = _yUp.IsChecked == true,
                    VehicleOrigins = _vehicle.IsChecked == true,
                    VehicleXml = _xml.Text,
                    IncludeSkeleton = _skeleton.IsChecked == true,
                    IncludeAnimations = _anim.IsChecked == true && _skeleton.IsChecked == true,
                    AllClips = _allClips.IsChecked == true
                };
                DialogResult = true;
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            sp.Children.Add(btns);
            Content = sp;
        }
    }
}

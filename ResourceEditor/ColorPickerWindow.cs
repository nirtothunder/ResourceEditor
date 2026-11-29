using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ResourceEditor
{
    /// <summary>Color picker like in common applications: saturation/value square, hue slider, RGB and hex fields, old/new preview.</summary>
    public sealed class ColorPickerWindow : Window
    {
        private double _h, _s, _v, _a = 1;
        private bool _lock;
        private readonly bool _hasAlpha;
        private readonly Color _old;

        private readonly Border _svBox = new Border { Width = 240, Height = 200, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = Cursors.Cross };
        private readonly Canvas _marker = new Canvas { IsHitTestVisible = false };
        private readonly Ellipse _ring = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2 };
        private readonly Ellipse _ring2 = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.Black, StrokeThickness = 1 };
        private readonly Slider _hue = new Slider { Minimum = 0, Maximum = 360, Width = 240, Margin = new Thickness(0, 8, 0, 4) };
        private readonly Slider _alpha = new Slider { Minimum = 0, Maximum = 255, Width = 240, Margin = new Thickness(0, 4, 0, 4) };
        private readonly TextBox _r = new TextBox { Width = 44 }, _g = new TextBox { Width = 44 }, _b = new TextBox { Width = 44 }, _hex = new TextBox { Width = 84 };
        private readonly Border _newSwatch = new Border { Width = 60, Height = 30, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        private readonly Border _oldSwatch = new Border { Width = 60, Height = 30, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };

        public Color Result { get; private set; }

        public ColorPickerWindow(Color initial, bool hasAlpha)
        {
            _old = initial;
            _hasAlpha = hasAlpha;
            Result = initial;
            Title = "Select color";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            // saturation / value square
            var grid = new Grid();
            var white = new Rectangle { Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) };
            var black = new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) };
            grid.Children.Add(white);
            grid.Children.Add(black);
            _marker.Children.Add(_ring2);
            _marker.Children.Add(_ring);
            grid.Children.Add(_marker);
            _svBox.Child = grid;
            _svBox.MouseLeftButtonDown += (s, e) => { _svBox.CaptureMouse(); PickSv(e.GetPosition(_svBox)); };
            _svBox.MouseMove += (s, e) => { if (_svBox.IsMouseCaptured) PickSv(e.GetPosition(_svBox)); };
            _svBox.MouseLeftButtonUp += (s, e) => _svBox.ReleaseMouseCapture();

            // hue slider background
            var hb = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            Color[] hs = { Colors.Red, Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta, Colors.Red };
            for (int i = 0; i < hs.Length; i++) hb.GradientStops.Add(new GradientStop(hs[i], i / 6.0));
            var hueHost = new Border { Background = hb, Height = 14, Width = 240, CornerRadius = new CornerRadius(3) };
            var hueGrid = new Grid();
            hueGrid.Children.Add(hueHost);
            hueGrid.Children.Add(_hue);

            _hue.ValueChanged += (s, e) => { if (_lock) return; _h = _hue.Value; Sync(null); };
            _alpha.ValueChanged += (s, e) => { if (_lock) return; _a = _alpha.Value / 255.0; Sync(null); };

            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(_svBox);
            root.Children.Add(hueGrid);
            if (hasAlpha)
            {
                root.Children.Add(new TextBlock { Text = "Alpha", Margin = new Thickness(0, 4, 0, 0) });
                root.Children.Add(_alpha);
            }

            var fields = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            fields.Children.Add(new TextBlock { Text = "R", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) });
            fields.Children.Add(_r);
            fields.Children.Add(new TextBlock { Text = "G", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 3, 0) });
            fields.Children.Add(_g);
            fields.Children.Add(new TextBlock { Text = "B", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 3, 0) });
            fields.Children.Add(_b);
            root.Children.Add(fields);

            var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            hexRow.Children.Add(new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            hexRow.Children.Add(_hex);
            var sw = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0) };
            sw.Children.Add(new TextBlock { Text = "old", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Opacity = 0.7 });
            sw.Children.Add(_oldSwatch);
            sw.Children.Add(new TextBlock { Text = "new", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0), Opacity = 0.7 });
            sw.Children.Add(_newSwatch);
            hexRow.Children.Add(sw);
            root.Children.Add(hexRow);

            Action fromRgb = () =>
            {
                if (_lock) return;
                int r, g, b;
                if (int.TryParse(_r.Text, out r) && int.TryParse(_g.Text, out g) && int.TryParse(_b.Text, out b))
                {
                    SetRgb((byte)Math.Max(0, Math.Min(255, r)), (byte)Math.Max(0, Math.Min(255, g)), (byte)Math.Max(0, Math.Min(255, b)));
                    Sync(_r);
                }
            };
            foreach (var tb in new[] { _r, _g, _b })
            {
                tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) fromRgb(); };
                tb.LostFocus += (s, e) => fromRgb();
            }
            Action fromHex = () =>
            {
                if (_lock) return;
                string t = (_hex.Text ?? "").Trim().TrimStart('#');
                int v;
                if (t.Length == 6 && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                {
                    SetRgb((byte)((v >> 16) & 255), (byte)((v >> 8) & 255), (byte)(v & 255));
                    Sync(_hex);
                }
            };
            _hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) fromHex(); };
            _hex.LostFocus += (s, e) => fromHex();

            var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 12, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, Margin = new Thickness(0, 12, 0, 0) };
            ok.Click += (s, e) => { DialogResult = true; };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            root.Children.Add(btns);
            Content = root;

            _oldSwatch.Background = new SolidColorBrush(Color.FromArgb(255, initial.R, initial.G, initial.B));
            SetRgb(initial.R, initial.G, initial.B);
            _a = initial.A / 255.0;
            Sync(null);
        }

        private void PickSv(Point p)
        {
            double w = _svBox.Width - 2, h = _svBox.Height - 2;
            _s = Math.Max(0, Math.Min(1, p.X / w));
            _v = 1 - Math.Max(0, Math.Min(1, p.Y / h));
            Sync(null);
        }

        private void SetRgb(byte r, byte g, byte b)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf)), d = max - min;
            double h = 0;
            if (d > 1e-9)
            {
                if (max == rf) h = 60 * (((gf - bf) / d) % 6);
                else if (max == gf) h = 60 * ((bf - rf) / d + 2);
                else h = 60 * ((rf - gf) / d + 4);
                if (h < 0) h += 360;
            }
            else h = _h;           // keep the hue of a grey color
            _h = h;
            _s = max <= 1e-9 ? 0 : d / max;
            _v = max;
        }

        private static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60.0) % 2 - 1)), m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        /// <summary>Updates all controls from (h, s, v, a); source is the control that triggered the change (left untouched).</summary>
        private void Sync(Control source)
        {
            _lock = true;
            Color c = FromHsv(_h, _s, _v);
            Result = Color.FromArgb((byte)Math.Round(_a * 255), c.R, c.G, c.B);

            _svBox.Background = new SolidColorBrush(FromHsv(_h, 1, 1));
            double w = _svBox.Width - 2, h = _svBox.Height - 2;
            Canvas.SetLeft(_ring, _s * w - 6); Canvas.SetTop(_ring, (1 - _v) * h - 6);
            Canvas.SetLeft(_ring2, _s * w - 7); Canvas.SetTop(_ring2, (1 - _v) * h - 7);
            if (source != _hue) _hue.Value = _h;
            if (_hasAlpha && source != _alpha) _alpha.Value = _a * 255;
            if (source != _r) _r.Text = c.R.ToString();
            if (source != _g) _g.Text = c.G.ToString();
            if (source != _b) _b.Text = c.B.ToString();
            if (source != _hex) _hex.Text = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
            _newSwatch.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            _lock = false;
        }

        public static bool Pick(Window owner, Color initial, bool hasAlpha, out Color result)
        {
            var w = new ColorPickerWindow(initial, hasAlpha) { Owner = owner };
            bool ok = w.ShowDialog() == true;
            result = ok ? w.Result : initial;
            return ok;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ResourceEditor.Core;

namespace ResourceEditor
{
    /// <summary>Animation panel: searchable clip list, play / pause, scrubbing, speed, export to Unity.</summary>
    public sealed class AnimationPanel : ScrollViewer
    {
        private SceneViewport _view;
        private EntityNode _selected;
        private AnimPlayer _cur;
        private List<AnimPlayer> _players = new List<AnimPlayer>();
        private List<string> _clipNames = new List<string>();
        private bool _updating;

        private readonly TextBlock _header = new TextBlock { FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        private readonly ListBox _list = new ListBox { MaxHeight = 140, Margin = new Thickness(0, 6, 0, 6) };
        private readonly TextBox _filter = new TextBox { Margin = new Thickness(0, 2, 0, 4), ToolTip = "Type part of an animation name to filter the list. Enter selects the first match." };
        private readonly ListBox _clips = new ListBox { Height = 170, Margin = new Thickness(0, 0, 0, 4) };
        private readonly Button _open = new Button { Content = "Open .anim file...", Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(6, 3, 6, 3) };
        private readonly Button _export = new Button { Content = "Export clip to Unity (.anim)...", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6, 3, 6, 3) };
        private readonly ToggleButton _play = new ToggleButton { Content = "Pause", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0) };
        private readonly ComboBox _speed = new ComboBox { Width = 70 };
        private readonly Slider _slider = new Slider { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 6, 0, 2) };
        private readonly TextBlock _time = new TextBlock();
        private readonly TextBlock _info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.85 };
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };

        public AnimationPanel()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            var root = new StackPanel { Margin = new Thickness(8) };
            root.Children.Add(_header);
            root.Children.Add(_list);
            root.Children.Add(new TextBlock { Text = "Animation (.anim) - type to search:" });
            root.Children.Add(_filter);
            root.Children.Add(_clips);
            root.Children.Add(_open);
            root.Children.Add(_export);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_play);
            row.Children.Add(new TextBlock { Text = "Speed:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            foreach (var s in new[] { "0.25x", "0.5x", "1x", "2x", "4x" }) _speed.Items.Add(s);
            _speed.SelectedIndex = 2;
            row.Children.Add(_speed);
            root.Children.Add(row);

            root.Children.Add(_slider);
            root.Children.Add(_time);
            root.Children.Add(_info);
            Content = root;

            _list.SelectionChanged += (s, e) => { if (!_updating) PickFromList(); };
            _filter.TextChanged += (s, e) => { if (!_updating) FillClipList(); };
            _filter.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && _clips.Items.Count > 0)
                {
                    _clips.SelectedIndex = _clips.Items.Count > 1 && ((string)_clips.Items[0]).StartsWith("(") ? 1 : 0;
                    e.Handled = true;
                }
            };
            _clips.SelectionChanged += (s, e) => { if (!_updating) OnClipChosen(); };
            _open.Click += (s, e) => OpenClip();
            _export.Click += (s, e) => ExportUnity();
            _play.Click += (s, e) => { if (_cur != null) { _cur.Playing = _play.IsChecked != true; UpdatePlayButton(); } };
            _speed.SelectionChanged += (s, e) =>
            {
                if (_updating || _cur == null) return;
                string t = (_speed.SelectedItem as string) ?? "1x";
                double v;
                if (double.TryParse(t.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) _cur.Rate = v;
            };
            _slider.ValueChanged += (s, e) =>
            {
                if (_updating || _cur == null || _view == null) return;
                _view.SetTime(_cur, _slider.Value);
                UpdateTimeText();
            };
            _timer.Tick += (s, e) => TickUi();
            _timer.Start();
            Refresh();
        }

        public void Bind(SceneViewport view, EntityNode selected)
        {
            if (!ReferenceEquals(_view, view))
            {
                if (_view != null) _view.PlayersChanged -= OnPlayersChanged;
                _view = view;
                if (_view != null) _view.PlayersChanged += OnPlayersChanged;
            }
            _selected = selected;
            Refresh();
        }

        private void OnPlayersChanged() { Refresh(); }

        private static string NameOf(EntityNode e)
        {
            return string.IsNullOrEmpty(e.Name) ? "(unnamed)" : e.Name;
        }

        private void Refresh()
        {
            _updating = true;
            try
            {
                _players = _view == null ? new List<AnimPlayer>() : _view.Players.ToList();

                AnimPlayer want = null;
                if (_selected != null) want = _players.FirstOrDefault(p => p.Entity == _selected);
                if (want == null && _cur != null) want = _players.FirstOrDefault(p => p.Entity == _cur.Entity);
                if (want == null) want = _players.FirstOrDefault(p => !p.Hidden) ?? (_players.Count > 0 ? _players[0] : null);
                _cur = want;

                _list.ItemsSource = _players.Select(p =>
                    NameOf(p.Entity) + (p.Clip != null ? "   [playing]" : "") + (p.Hidden ? "   (hidden clone)" : "")).ToList();
                if (_cur != null) _list.SelectedIndex = _players.IndexOf(_cur);

                if (_cur == null)
                {
                    _header.Text = _players.Count == 0 ? "No skeletons (SkeletonComponent) in the scene." : "";
                    _info.Text = "";
                    _time.Text = "";
                    _clipNames = new List<string>();
                    _clips.ItemsSource = null;
                    _slider.Maximum = 1; _slider.Value = 0;
                    SetEnabled(false);
                    return;
                }

                SetEnabled(true);
                _header.Text = NameOf(_cur.Entity) + "  -  joints: " + _cur.Rig.Count;

                _clipNames = new List<string> { "(no animation)" };
                foreach (var a in _cur.Available) _clipNames.Add(Path.GetFileName(a));
                if (_cur.ClipPath != null && !_cur.Available.Any(a => string.Equals(a, _cur.ClipPath, StringComparison.OrdinalIgnoreCase)))
                    _clipNames.Add(Path.GetFileName(_cur.ClipPath));
                FillClipList();

                _play.IsChecked = !_cur.Playing;
                UpdatePlayButton();

                string speedText = _cur.Rate.ToString("0.##", CultureInfo.InvariantCulture) + "x";
                int si = _speed.Items.IndexOf(speedText);
                _speed.SelectedIndex = si >= 0 ? si : 2;

                if (_cur.Clip != null)
                {
                    double dur = _cur.Clip.EffectiveDuration;
                    _slider.Maximum = dur > 0.001 ? dur : 1;
                    _slider.Value = Math.Min(_cur.Time, _slider.Maximum);

                    int matched = _cur.Rig.Joints.Count(j => _cur.Clip.Tracks.ContainsKey(j.Uid));
                    _info.Text = "File: " + Path.GetFileName(_cur.ClipPath) + "\n" +
                                 "Duration: " + dur.ToString("0.00", CultureInfo.InvariantCulture) + " s\n" +
                                 "Tracks: " + _cur.Clip.Tracks.Count + ", matched joints: " + matched + " of " + _cur.Rig.Count +
                                 (_cur.Clip.Markers.Count > 0 ? "\nMarkers: " + _cur.Clip.Markers.Count : "") +
                                 (_cur.Batches.Count == 0 && !_cur.Hidden ? "\nWarning: no skinned meshes for this skeleton (check LOD and the .scg geometry)." : "") +
                                 (_cur.Hidden ? "\nThis clone is hidden (solo mode). Select it in the list above to show it." : "");
                }
                else
                {
                    _slider.Maximum = 1; _slider.Value = 0;
                    _info.Text = _cur.Available.Count == 0
                        ? "No animations found next to the scene. Open a .anim file manually."
                        : "Pick an animation from the list.";
                }
                UpdateTimeText();
            }
            finally { _updating = false; }
        }

        private void SetEnabled(bool on)
        {
            _play.IsEnabled = _open.IsEnabled = _export.IsEnabled = _clips.IsEnabled = _filter.IsEnabled = _slider.IsEnabled = _speed.IsEnabled = on;
        }

        /// <summary>Fills the clip list with the names that contain the typed text (case-insensitive).</summary>
        private void FillClipList()
        {
            string f = (_filter.Text ?? "").Trim().ToLowerInvariant();
            var shown = _clipNames.Where((n, i) => i == 0 || f.Length == 0 || n.ToLowerInvariant().Contains(f)).ToList();

            bool prev = _updating;
            _updating = true;
            _clips.ItemsSource = shown;

            string current = null;
            if (_cur != null && _cur.ClipPath != null) current = Path.GetFileName(_cur.ClipPath);
            int idx = current == null ? 0 : shown.IndexOf(current);
            _clips.SelectedIndex = idx >= 0 ? idx : -1;
            if (_clips.SelectedItem != null) _clips.ScrollIntoView(_clips.SelectedItem);
            _updating = prev;
        }

        private void PickFromList()
        {
            int i = _list.SelectedIndex;
            if (i < 0 || i >= _players.Count) return;
            var p = _players[i];
            if (_view != null && p.Hidden) { _view.SoloSelect(p.Entity); return; }   // rebuild -> Refresh
            _cur = p;
            Refresh();
        }

        private void OnClipChosen()
        {
            if (_cur == null || _view == null) return;
            string name = _clips.SelectedItem as string;
            if (name == null) return;

            string path = null;
            if (!name.StartsWith("(no animation"))
                path = _cur.Available.FirstOrDefault(a => Path.GetFileName(a) == name) ?? _cur.ClipPath;
            _view.SetClip(_cur.Entity, path);
        }

        private void OpenClip()
        {
            if (_cur == null || _view == null) return;
            var dlg = new OpenFileDialog { Title = "Open animation", Filter = "DAVA animation (*.anim;*.anim.dvpl)|*.anim;*.dvpl|All files|*.*" };
            if (dlg.ShowDialog() == true) _view.SetClip(_cur.Entity, dlg.FileName);
        }

        private void ExportUnity()
        {
            if (_cur == null || _cur.Clip == null)
            {
                MessageBox.Show("Select an animation first.", "Export to Unity");
                return;
            }
            string stem = Path.GetFileNameWithoutExtension(_cur.ClipPath);
            if (stem.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) stem = Path.GetFileNameWithoutExtension(stem);
            var optWin = new UnityExportWindow { Owner = Window.GetWindow(this) };
            if (optWin.ShowDialog() != true) return;
            var opts = optWin.Result;

            var dlg = new SaveFileDialog { Title = "Export animation to Unity", Filter = "Unity AnimationClip (*.anim)|*.anim", FileName = stem + ".anim" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, UnityAnimExporter.Export(_cur.Clip, _cur.Rig, stem, opts, _cur.Entity.StaticWorldMatrix()));
                string note = "";
                if (opts.WritePathList)
                {
                    string list = Path.ChangeExtension(dlg.FileName, ".paths.txt");
                    File.WriteAllLines(list, UnityAnimExporter.LastPaths);
                    note = "\nCurve paths: " + list;
                }
                MessageBox.Show("Saved:\n" + dlg.FileName + note, "Export to Unity");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Export failed:\n" + ex.Message, "Export to Unity", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdatePlayButton()
        {
            _play.Content = (_cur != null && _cur.Playing) ? "Pause" : "Play";
        }

        private void UpdateTimeText()
        {
            if (_cur == null || _cur.Clip == null) { _time.Text = ""; return; }
            _time.Text = _cur.Time.ToString("0.00", CultureInfo.InvariantCulture) + " / " +
                         _cur.Clip.EffectiveDuration.ToString("0.00", CultureInfo.InvariantCulture) + " s";
        }

        private void TickUi()
        {
            if (_cur == null || _cur.Clip == null || _view == null || !_view.AnimationPlaying || !_cur.Playing) return;
            _updating = true;
            _slider.Value = Math.Min(_cur.Time, _slider.Maximum);
            UpdateTimeText();
            _updating = false;
        }
    }
}

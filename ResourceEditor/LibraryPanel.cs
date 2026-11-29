using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ResourceEditor
{
    /// <summary>Library: project folder tree with .sc2 scenes.</summary>
    public sealed class LibraryPanel : DockPanel
    {
        private readonly TreeView _tree = new TreeView();
        private readonly TextBlock _hint = new TextBlock { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap, Text = "No project folder selected.\nFile → Open Project..." };

        public event Action<string> OpenRequested;

        public LibraryPanel()
        {
            _tree.BorderThickness = new Thickness(0);
            _tree.MouseDoubleClick += OnDoubleClick;
            Children.Add(_hint);
            DockPanel.SetDock(_hint, Dock.Top);
            Children.Add(_tree);
        }

        public void SetRoot(string path)
        {
            _tree.Items.Clear();
            _hint.Visibility = Visibility.Collapsed;
            var root = MakeDirItem(path);
            root.IsExpanded = true;
            _tree.Items.Add(root);
        }

        private TreeViewItem MakeDirItem(string path)
        {
            string name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) name = path;
            var item = new TreeViewItem { Header = "📁 " + name, Tag = path };
            item.Items.Add(new TreeViewItem { Header = "…" }); // placeholder for lazy loading
            item.Expanded += OnExpanded;
            return item;
        }

        private void OnExpanded(object sender, RoutedEventArgs e)
        {
            var item = sender as TreeViewItem;
            if (item == null || e.OriginalSource != item) return;
            if (item.Items.Count == 1 && ((item.Items[0] as TreeViewItem)?.Tag == null))
            {
                item.Items.Clear();
                string path = item.Tag as string;
                try
                {
                    foreach (var d in Directory.GetDirectories(path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        var di = new DirectoryInfo(d);
                        if ((di.Attributes & FileAttributes.Hidden) != 0 || di.Name.StartsWith(".")) continue;
                        item.Items.Add(MakeDirItem(d));
                    }
                    foreach (var f in Directory.GetFiles(path, "*.sc2").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        item.Items.Add(new TreeViewItem { Header = "🧊 " + System.IO.Path.GetFileName(f), Tag = f });
                    }
                }
                catch (Exception)
                {
                    // no access to the folder - leave it empty
                }
            }
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var item = _tree.SelectedItem as TreeViewItem;
            if (item == null) return;
            string p = item.Tag as string;
            if (p != null && File.Exists(p) && p.EndsWith(".sc2", StringComparison.OrdinalIgnoreCase))
            {
                if (OpenRequested != null) OpenRequested(p);
                e.Handled = true;
            }
        }
    }
}

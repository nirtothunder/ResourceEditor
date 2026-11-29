using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResourceEditor
{
    /// <summary>
    /// Button icons. If Icons\name.png exists next to the program it is used (can be replaced without rebuilding),
    /// otherwise an emoji glyph is shown, so a button is never empty.
    /// </summary>
    public static class IconProvider
    {
        private static readonly Dictionary<string, string> Glyphs = new Dictionary<string, string>
        {
            { "newscene", "📄" }, { "openscene", "📂" }, { "savescene", "💾" }, { "save_as", "📥" },
            { "openproject", "🗂" }, { "savescenetofolder", "📦" },
            { "edit_undo", "↶" }, { "edit_redo", "↷" }, { "add_green", "➕" }, { "remove", "🗑" },
            { "modify_select", "⬚" }, { "modify_move", "✥" }, { "modify_rotate", "⟳" }, { "modify_scale", "⤢" },
            { "modify_placeonland", "⤓" }, { "modify_placeonobj", "⇩" }, { "modify_snaptoland", "🧲" }, { "modify_reset", "⟲" },
            { "expand_all", "⊞" }, { "collapse_all", "⊟" },
            { "materialeditor", "🎨" }, { "reloadtextures", "🖼" }, { "cubemap", "🧊" },
            { "landscape", "🏞" }, { "landscapesettings", "🗺" }, { "heightmapeditor", "⛰" },
            { "notpassableterrain", "⛔" }, { "rulertool", "📏" }, { "customcolors", "🖌" },
            { "object_select", "🧭" }, { "snapcamera", "🎯" }, { "camera", "🎥" },
            { "armor", "🛡" }, { "textures", "🖼" }, { "shaded", "◼" }
        };

        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        private static readonly FontFamily GlyphFont = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");

        public static string GlyphFor(string name)
        {
            string g;
            if (Glyphs.TryGetValue(name, out g)) return g;
            return string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
        }

        public static FrameworkElement Create(string name, double size)
        {
            ImageSource src = TryLoad(name);
            if (src != null)
                return new Image { Source = src, Width = size, Height = size };

            return new TextBlock
            {
                Text = GlyphFor(name),
                FontFamily = GlyphFont,
                FontSize = size * 0.8,
                MinWidth = size,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private static ImageSource TryLoad(string name)
        {
            ImageSource cached;
            if (Cache.TryGetValue(name, out cached)) return cached;

            ImageSource result = null;
            try
            {
                string path = System.IO.Path.Combine(AppContext.BaseDirectory, "Icons", name + ".png");
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    result = bmp;
                }
            }
            catch (Exception)
            {
                result = null; // broken file - use the emoji
            }
            Cache[name] = result;
            return result;
        }
    }
}

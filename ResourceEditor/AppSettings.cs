using System;
using System.IO;
using System.Text.Json;

namespace ResourceEditor
{
    /// <summary>Persistent application settings (stored in %AppData%\ResourceEditor\settings.json).</summary>
    public sealed class AppSettings
    {
        public string BlenderPath { get; set; } = "";
        public bool ShowLights { get; set; } = true;
        public bool ShowCameras { get; set; } = true;
        public bool ShowEffects { get; set; } = true;
        public bool ShowSounds { get; set; } = true;
        public bool ShowSlots { get; set; } = true;
        public bool ShowLandscape { get; set; } = true;
        public bool ShowGrid { get; set; } = false;
        public bool ShowAxes { get; set; } = false;
        public bool AddToOpenScene { get; set; } = true;   // dropped / double-clicked .sc2 files are added to the open scene
        public bool SoloAnimations { get; set; } = true;
        public bool BlenderNavigation { get; set; } = true;
        public bool LitMode { get; set; } = false;

        // ---- graphics ----
        public bool UseGpu { get; set; } = false;          // Direct3D renderer (needs ResourceEditor.D3D.dll next to the program)
        public int Antialiasing { get; set; } = 2;         // 0 off, 1 MSAA 2x, 2 MSAA 4x, 3 MSAA 8x
        public int ShadowQuality { get; set; } = 3;        // 0 off, 1 low, 2 medium, 3 high, 4 ultra
        public int ModelQuality { get; set; } = 2;         // 0 low, 1 medium, 2 high (PBR level)
        public int TextureQuality { get; set; } = 2;       // 0 quarter size, 1 half size, 2 full size
        public int AnisotropicFiltering { get; set; } = 2; // 0 off, 1 4x, 2 8x, 3 16x
        public int FogQuality { get; set; } = 1;           // 0 off, 1 low, 2 high
        public int TwoChannelLayout { get; set; } = 1;     // normal / RM / MISC textures: 0 GA, 1 AG, 2 RG
        public int DebugView { get; set; } = 0;            // PBR check: 0 off .. 7 shadow
        public bool LodTransition { get; set; } = false;   // choose the LOD by view distance
        public int TankQuality { get; set; } = 2;          // 0 low .. 2 high (stored; not used by the viewer yet)
        public int WaterQuality { get; set; } = 2;         // stored; no water in the viewer yet
        public int EffectsQuality { get; set; } = 2;       // stored; effects are not rendered yet
        public bool TankSuspension { get; set; } = true;   // stored; suspension animation is not implemented yet

        private static string FilePath
        {
            get
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ResourceEditor");
                return System.IO.Path.Combine(dir, "settings.json");
            }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null) return s;
                }
            }
            catch (Exception) { }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception) { }
        }
    }
}

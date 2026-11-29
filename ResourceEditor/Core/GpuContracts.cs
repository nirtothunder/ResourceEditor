using System;
using System.Collections.Generic;

namespace ResourceEditor
{
    // Data exchanged between the editor and the optional Direct3D renderer (ResourceEditor.D3D.dll).
    // Plain arrays only, so the renderer has no dependency on WPF.

    public sealed class GpuTexture
    {
        public string Key;
        public int Width, Height;
        public byte[] Bgra;          // straight alpha, top row first
        public bool Srgb;            // colour data (base color) -> sampled as sRGB
    }

    public sealed class GpuMaterial
    {
        public GpuTexture BaseColor, Normal, RM, Misc;       // BC / NM / RM / MISC of the game's PBR shader
        public float[] BaseColorFactor = { 1, 1, 1, 1 };
        public float[] RoughnessMetallicFactor = { 1, 1 };
        public float[] Emissive = { 0, 0, 0 };
        public float NormalScale = 1f;
        public float[] UvScale = { 1, 1 };
        public float[] UvOffset = { 0, 0 };
        public bool AlphaTest, AlphaBlend;
        public float AlphaCutoff = 0.5f;
        public bool Unlit;                                   // armor view: color comes from the UV gradient
        public GpuTexture Gradient;                          // 256x1 gradient used when Unlit
        public float[] FlatColor = { 0.74f, 0.75f, 0.78f };  // used when there is no base color texture
        public int ShadingModel;                             // 0 = PBR (pbr shader), 1 = legacy Blinn-Phong (lit-materials: tanks etc.)
        public float Specularity = 1f, Glossiness = 0.5f;    // legacy inSpecularity / inGlossiness
        public float[] FresnelReflectance = { 0.04f, 0.04f, 0.04f };   // legacy metalFresnelReflectance
        public int EmissiveMode;                             // 0 none, 1 base color * MISC mask, 2 emissiveColor * MISC mask (from the material defines)
        public float EmissiveFactor = 1f;
    }

    public sealed class GpuMesh
    {
        public object Id;            // stable identity for caching
        public float[] Pos;          // xyz per vertex
        public float[] Nrm;          // xyz per vertex (may be null)
        public float[] Uv;           // uv per vertex (may be null)
        public int[] Idx;            // triangle list
        public int Version;          // increase when Pos / Nrm changed (skinned meshes)
        public bool Dynamic;
    }

    public sealed class GpuDraw
    {
        public GpuMesh Mesh;
        public GpuMaterial Material;
        public float[] World;        // 16 floats, row-major, row-vector convention (translation in the last row)
        public bool Selected;
    }

    public sealed class GpuLight
    {
        public int Type;             // 0 directional, 1 spot, 2 point, 3 sky, 4 ambient
        public float[] Color = { 1, 1, 1 };
        public float Intensity = 1;
        public float[] Pos = { 0, 0, 0 };
        public float[] Dir = { 0, 0, -1 };
        public float Radius = 10;
        public float Falloff = 2;
    }

    public sealed class GpuCamera
    {
        public float[] Pos, Look, Up;
        public float FovDeg = 60;    // horizontal, like the WPF camera
        public float Near = 0.01f, Far = 10000;
        public bool Ortho;
        public float OrthoWidth = 10;
    }

    public sealed class GpuQuality
    {
        public int Msaa = 4;                 // 1, 2, 4, 8
        public int ShadowSize = 2048;        // 0 = shadows off
        public int ModelQuality = 2;         // 0 low (albedo only), 1 medium (PBR, no normal maps), 2 high (full PBR)
        public int TextureSkip = 0;          // number of top mip levels to drop (0 = full size)
        public int Anisotropy = 8;
        public int FogQuality = 0;           // 0 off, 1 low, 2 high
        public float FogDensity = 0.0025f;
        public int TwoChannel = 0;           // layout of two-channel textures: 0 GA, 1 AG, 2 RG
        public int DebugView = 0;            // 0 off, 1 base color, 2 normals, 3 roughness, 4 metallic, 5 occlusion, 6 emissive, 7 shadow
    }

    public sealed class GpuScene
    {
        public List<GpuDraw> Draws = new List<GpuDraw>();
        public List<GpuLight> Lights = new List<GpuLight>();
        public bool UseSceneLights;          // false: default sun + sky
        public float[] BoundsMin = { -10, -10, 0 };
        public float[] BoundsMax = { 10, 10, 10 };
        public int Revision;                 // changes when the set of draws changed
    }

    public interface IGpuRenderer : IDisposable
    {
        bool Initialize(out string error);
        void Resize(int width, int height);
        /// <summary>Renders the scene and writes BGRA8 pixels (stride bytes per row) to dest.</summary>
        bool Render(GpuScene scene, GpuCamera cam, GpuQuality quality, IntPtr dest, int stride, out string error);
    }
}

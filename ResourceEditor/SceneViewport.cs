using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ResourceEditor.Core;

namespace ResourceEditor
{
    /// <summary>Skinned batch: a mesh that is recomputed every frame.</summary>
    public sealed class SkinBatch
    {
        public GeometryModel3D Model;
        public MeshGeometry3D Mesh;
        public float[] PosF, NrmF;     // latest skinned positions / normals for the GPU renderer
        public int Version;
        public GpuMesh Gpu;
        public PolygonGroupData Pg;
        public int[] Targets;
    }

    /// <summary>Animation player for one skeleton (SkeletonComponent).</summary>
    public sealed class AnimPlayer
    {
        public EntityNode Entity;
        public SkeletonRig Rig;
        public AnimClip Clip;
        public string ClipPath;
        public double Time;
        public double Rate = 1.0;
        public bool Playing = true;
        public bool Hidden;
        public readonly List<SkinBatch> Batches = new List<SkinBatch>();
        public readonly List<string> Available = new List<string>();
    }

    /// <summary>
    /// 3D scene view (Z axis up, as in DAVA): meshes from .scg, Armor mode with thickness coloring,
    /// flat icons for entities without geometry. Camera: see Settings > Controls (Blender style or classic).
    /// </summary>
    public sealed class SceneViewport : Grid
    {
        private readonly Viewport3D _vp = new Viewport3D();
        private readonly PerspectiveCamera _cam = new PerspectiveCamera();
        private readonly DirectionalLight _headlight = new DirectionalLight(Colors.White, new Vector3D(0, 0, -1));
        private readonly ModelVisual3D _content = new ModelVisual3D();
        private readonly ModelVisual3D _extras = new ModelVisual3D();

        private readonly Dictionary<GeometryModel3D, EntityNode> _map = new Dictionary<GeometryModel3D, EntityNode>();
        private readonly Dictionary<EntityNode, List<GeometryModel3D>> _entityModels = new Dictionary<EntityNode, List<GeometryModel3D>>();
        private readonly Dictionary<GeometryModel3D, Material> _baseMat = new Dictionary<GeometryModel3D, Material>();
        private readonly Dictionary<PolygonGroupData, MeshGeometry3D> _meshCache = new Dictionary<PolygonGroupData, MeshGeometry3D>();

        private static readonly Material ShadedMat = Frozen(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(190, 192, 200))));
        private static readonly Material HighlightMat = MakeHighlight();
        private static readonly BitmapSource Gradient = ArmorData.MakeGradientBitmap();
        private static readonly Material ArmorMat = MakeArmorMaterial();

        private Point3D _target = new Point3D(0, 0, 0);
        private double _yaw = -0.9, _pitch = 0.45, _distance = 20;
        private Point _last, _downPos;
        private bool _rotating, _panning, _moved;
        private double _extent = 10;

        private Sc2Scene _scene;
        private GeometryStore _geometry;
        private ArmorData _armor;
        private EntityNode _selected;
        private MaterialLibrary _materials;

        private readonly Border _legend = new Border();
        private readonly TextBlock _legendMax = new TextBlock();
        private readonly TextBlock _hud = new TextBlock();

        public bool ShowGizmo = true;
        public bool ShowGrid = false;
        public bool ShowAxes = false;
        public bool ArmorMode;
        public bool TexturesMode = true;

        /// <summary>Which LOD to show: 0..N or -1 for all.</summary>
        public int LodFilter = 0;
        public bool AllLods
        {
            get { return LodFilter < 0; }
            set { LodFilter = value ? -1 : 0; }
        }

        // which icons to show (empty objects are not drawn)
        public bool ShowLights = true, ShowCameras = true, ShowEffects = true, ShowSounds = true, ShowSlots = true;
        public bool ShowLandscape = true;

        /// <summary>Resource root (used to find the landscape heightmap).</summary>
        public string ResourceRoot;

        // ---------- animations ----------
        private readonly Dictionary<EntityNode, AnimPlayer> _players = new Dictionary<EntityNode, AnimPlayer>();
        private readonly Dictionary<EntityNode, SkeletonRig> _rigCache = new Dictionary<EntityNode, SkeletonRig>();
        private readonly Dictionary<EntityNode, double> _timeCache = new Dictionary<EntityNode, double>();
        private readonly Dictionary<EntityNode, string> _clipChoice = new Dictionary<EntityNode, string>();
        private readonly Dictionary<string, AnimClip> _clipCache = new Dictionary<string, AnimClip>(StringComparer.OrdinalIgnoreCase);
        private List<string> _clipList;
        private DispatcherTimer _animTimer;
        private readonly Stopwatch _animClock = Stopwatch.StartNew();
        private double _lastTickSec;
        private readonly Dictionary<Material, Material> _tintCache = new Dictionary<Material, Material>();

        /// <summary>Global animation pause.</summary>
        public bool AnimationPlaying = true;
        public event Action PlayersChanged;
        public IEnumerable<AnimPlayer> Players { get { return _players.Values; } }

        // ---------- solo (clone groups), baked node animation, lighting, navigation ----------
        private sealed class NodePlayer
        {
            public EntityNode Entity;
            public NodeAnim Anim;
            public double Time;
            public double Rate = 1.0;
        }
        private readonly Dictionary<EntityNode, NodePlayer> _nodePlayers = new Dictionary<EntityNode, NodePlayer>();
        private readonly Dictionary<EntityNode, double> _nodeTime = new Dictionary<EntityNode, double>();
        private readonly Dictionary<Sc2Scene, Dictionary<ulong, NodeAnim>> _nodeAnimCache = new Dictionary<Sc2Scene, Dictionary<ulong, NodeAnim>>();
        private readonly Dictionary<string, EntityNode> _soloChoice = new Dictionary<string, EntityNode>();
        private readonly Dictionary<EntityNode, string> _soloKeyOf = new Dictionary<EntityNode, string>();
        private readonly ModelVisual3D _sceneLights = new ModelVisual3D();
        private readonly OrthographicCamera _ocam = new OrthographicCamera();
        private bool _ortho;
        private bool _zooming;

        // ---------- transform tools (Blender style: G / R / S, X Y Z, numeric input, gizmo handles) ----------
        /// <summary>0 select, 1 move, 2 rotate, 3 scale.</summary>
        public int ToolMode;
        public event Action<EntityNode, TRS, TRS> TransformCommitted;
        public event Action<EntityNode> TransformPreview;

        private enum ModalKind { None, Move, Rotate, Scale }
        private ModalKind _modal = ModalKind.None;
        private bool _modalFromGizmo;
        private EntityNode _mEntity;
        private TRS _mStart;
        private Matrix3D _mWorld0, _mParentInv;
        private Point _mStartMouse, _mLastMouse;
        private int _mAxis = -1;
        private bool _mPlane;
        private string _mNum = "";
        private double _mStartT;
        private Point3D _mStartHit;
        private bool _suppressPick;
        private bool _needExtrasRefresh;
        private readonly Dictionary<GeometryModel3D, int> _gizmoHandles = new Dictionary<GeometryModel3D, int>();

        public bool ModalActive { get { return _modal != ModalKind.None; } }

        // ---------- GPU (Direct3D) rendering ----------

        private sealed class GpuInfo
        {
            public MaterialLibrary Lib;
            public ulong MatId;
            public SkinBatch Skin;
            public bool Armor;
        }

        private IGpuRenderer _gpu;
        private WriteableBitmap _gpuBmp;
        private readonly System.Windows.Controls.Image _gpuImage = new System.Windows.Controls.Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private bool _gpuDirty = true;
        private int _gpuRevision;
        private Rect3D _gpuBounds = Rect3D.Empty;
        private readonly Dictionary<GeometryModel3D, GpuInfo> _gpuInfo = new Dictionary<GeometryModel3D, GpuInfo>();
        private readonly ConditionalWeakTable<MeshGeometry3D, GpuMesh> _gpuMeshes = new ConditionalWeakTable<MeshGeometry3D, GpuMesh>();
        private readonly Dictionary<string, GpuMaterial> _gpuMats = new Dictionary<string, GpuMaterial>();
        private static GpuMaterial _armorGpuMat;
        private static string _gpuDir;

        public GpuQuality GpuQualitySettings = new GpuQuality();

        /// <summary>Choose the LOD by the view distance.</summary>
        public bool AutoLod;

        public bool GpuActive { get { return _gpu != null; } }

        /// <summary>The LOD that is shown for the entity (honours the automatic LOD).</summary>
        public int EffectiveLodFor(EntityNode e)
        {
            int lod = LodFilter;
            if (AutoLod && lod > 0)
            {
                int mx = -1;
                foreach (var b in e.RenderBatches()) if (b.Lod > mx) mx = b.Lod;
                if (mx >= 0 && lod > mx) lod = mx;
            }
            return lod;
        }

        /// <summary>Saves what the view shows (without icons, HUD and gizmos) to a PNG file.</summary>
        public bool SaveScreenshot(string path, out string error)
        {
            error = null;
            double w = ActualWidth, h = ActualHeight;
            if (w < 8 || h < 8) { error = "the view has no size"; return false; }

            var ov = _overlay.Visibility; var hv = _hud.Visibility; var lv = _legend.Visibility;
            var extras = _extras.Content;
            try
            {
                _overlay.Visibility = Visibility.Collapsed;
                _hud.Visibility = Visibility.Collapsed;
                _legend.Visibility = lv == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
                _extras.Content = null;
                if (GpuActive) { _gpuDirty = true; RenderGpuIfNeeded(); }
                UpdateLayout();

                var rtb = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(this);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(path)) enc.Save(fs);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
            finally
            {
                _overlay.Visibility = ov; _hud.Visibility = hv; _legend.Visibility = lv;
                _extras.Content = extras;
            }
        }

        private void CheckAutoLod()
        {
            double r = _distance / Math.Max(1.0, _extent);
            int want = r < 1.3 ? 0 : (r < 2.6 ? 1 : (r < 5 ? 2 : 3));
            if (want != LodFilter) { LodFilter = want; Rebuild(); }
        }

        public void SetGraphics(GpuQuality q, bool autoLod)
        {
            GpuQualitySettings = q ?? new GpuQuality();
            AutoLod = autoLod;
            _gpuDirty = true;
        }

        private static Assembly ResolveGpuAssembly(object sender, ResolveEventArgs args)
        {
            try
            {
                if (_gpuDir == null) return null;
                string p = System.IO.Path.Combine(_gpuDir, new AssemblyName(args.Name).Name + ".dll");
                return File.Exists(p) ? Assembly.LoadFrom(p) : null;
            }
            catch (Exception) { return null; }
        }

        private static string FindGpuDll()
        {
            string b = AppContext.BaseDirectory;
            string[] cands =
            {
                System.IO.Path.Combine(b, "ResourceEditor.D3D.dll"),
                System.IO.Path.Combine(b, "gpu", "ResourceEditor.D3D.dll")
            };
            foreach (var c in cands) if (File.Exists(c)) return c;
            return null;
        }

        /// <summary>Loads the optional Direct3D renderer (ResourceEditor.D3D.dll) and switches this view to it.</summary>
        public bool TryEnableGpu(out string error)
        {
            error = null;
            if (_gpu != null) return true;
            try
            {
                string dll = FindGpuDll();
                if (dll == null)
                {
                    error = "ResourceEditor.D3D.dll was not found next to the program (or in its 'gpu' folder). Build the ResourceEditor.D3D project first.";
                    return false;
                }
                _gpuDir = System.IO.Path.GetDirectoryName(dll);
                AppDomain.CurrentDomain.AssemblyResolve -= ResolveGpuAssembly;
                AppDomain.CurrentDomain.AssemblyResolve += ResolveGpuAssembly;

                var asm = Assembly.LoadFrom(dll);
                Type type = null;
                foreach (var t in asm.GetTypes())
                    if (typeof(IGpuRenderer).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface) { type = t; break; }
                if (type == null) { error = "The renderer class was not found in ResourceEditor.D3D.dll."; return false; }

                var r = (IGpuRenderer)Activator.CreateInstance(type);
                string err;
                if (!r.Initialize(out err)) { error = err; r.Dispose(); return false; }

                _gpu = r;
                _gpuBmp = null;
                _gpuImage.Visibility = Visibility.Visible;
                Rebuild();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        public void DisableGpu()
        {
            if (_gpu == null) return;
            try { _gpu.Dispose(); } catch (Exception) { }
            _gpu = null;
            _gpuBmp = null;
            _gpuImage.Source = null;
            _gpuImage.Visibility = Visibility.Collapsed;
            Rebuild();
        }

        private static float[] MatToArray(Matrix3D m)
        {
            return new float[]
            {
                (float)m.M11, (float)m.M12, (float)m.M13, (float)m.M14, (float)m.M21, (float)m.M22, (float)m.M23, (float)m.M24,
                (float)m.M31, (float)m.M32, (float)m.M33, (float)m.M34, (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, (float)m.M44
            };
        }

        private GpuMesh ConvertMesh(MeshGeometry3D m)
        {
            var g = new GpuMesh { Id = m };
            int n = m.Positions.Count;
            g.Pos = new float[n * 3];
            for (int i = 0; i < n; i++) { var p = m.Positions[i]; g.Pos[i * 3] = (float)p.X; g.Pos[i * 3 + 1] = (float)p.Y; g.Pos[i * 3 + 2] = (float)p.Z; }
            if (m.Normals != null && m.Normals.Count == n)
            {
                g.Nrm = new float[n * 3];
                for (int i = 0; i < n; i++) { var v = m.Normals[i]; g.Nrm[i * 3] = (float)v.X; g.Nrm[i * 3 + 1] = (float)v.Y; g.Nrm[i * 3 + 2] = (float)v.Z; }
            }
            if (m.TextureCoordinates != null && m.TextureCoordinates.Count == n)
            {
                g.Uv = new float[n * 2];
                for (int i = 0; i < n; i++) { var t = m.TextureCoordinates[i]; g.Uv[i * 2] = (float)t.X; g.Uv[i * 2 + 1] = (float)t.Y; }
            }
            g.Idx = new int[m.TriangleIndices.Count];
            for (int i = 0; i < g.Idx.Length; i++) g.Idx[i] = m.TriangleIndices[i];
            return g;
        }

        private GpuMesh GetGpuMesh(MeshGeometry3D mesh, GpuInfo info)
        {
            if (info.Skin != null)
            {
                var sk = info.Skin;
                if (sk.Gpu == null) { sk.Gpu = ConvertMesh(mesh); sk.Gpu.Dynamic = true; }
                if (sk.PosF != null && sk.Gpu.Version != sk.Version)
                {
                    sk.Gpu.Pos = sk.PosF;
                    if (sk.NrmF != null) sk.Gpu.Nrm = sk.NrmF;
                    sk.Gpu.Version = sk.Version;
                }
                return sk.Gpu;
            }
            GpuMesh res;
            if (!_gpuMeshes.TryGetValue(mesh, out res))
            {
                res = ConvertMesh(mesh);
                _gpuMeshes.Add(mesh, res);
            }
            return res;
        }

        private GpuMaterial GetGpuMaterial(GpuInfo info)
        {
            if (info.Armor)
            {
                if (_armorGpuMat == null)
                {
                    var bmp = ArmorData.MakeGradientBitmap();
                    var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
                    bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
                    _armorGpuMat = new GpuMaterial { Unlit = true, Gradient = new GpuTexture { Key = "armor-gradient", Width = bmp.PixelWidth, Height = bmp.PixelHeight, Bgra = px } };
                }
                return _armorGpuMat;
            }
            if (info.Lib == null) return new GpuMaterial();
            string key = RuntimeHelpers.GetHashCode(info.Lib) + "|" + info.Lib.Version + "|" + info.MatId;
            GpuMaterial m;
            if (_gpuMats.TryGetValue(key, out m)) return m;
            try { m = info.Lib.BuildGpuMaterial(info.MatId); }
            catch (Exception) { m = new GpuMaterial(); }
            _gpuMats[key] = m;
            return m;
        }

        private GpuScene BuildGpuScene()
        {
            var sc = new GpuScene { Revision = _gpuRevision, UseSceneLights = _litMode };
            if (!_gpuBounds.IsEmpty)
            {
                sc.BoundsMin = new float[] { (float)_gpuBounds.X, (float)_gpuBounds.Y, (float)_gpuBounds.Z };
                sc.BoundsMax = new float[] { (float)(_gpuBounds.X + _gpuBounds.SizeX), (float)(_gpuBounds.Y + _gpuBounds.SizeY), (float)(_gpuBounds.Z + _gpuBounds.SizeZ) };
            }
            foreach (var kv in _entityModels)
            {
                bool sel = kv.Key == _selected;
                foreach (var gm in kv.Value)
                {
                    GpuInfo info;
                    if (!_gpuInfo.TryGetValue(gm, out info)) continue;
                    var mesh = gm.Geometry as MeshGeometry3D;
                    if (mesh == null) continue;
                    var mt = gm.Transform as MatrixTransform3D;
                    Matrix3D w = mt != null ? mt.Matrix : Matrix3D.Identity;
                    sc.Draws.Add(new GpuDraw { Mesh = GetGpuMesh(mesh, info), Material = GetGpuMaterial(info), World = MatToArray(w), Selected = sel });
                }
            }

            if (_litMode && _scene != null)
            {
                foreach (var e in _scene.AllEntities())
                {
                    if (sc.Lights.Count >= 8) break;
                    var lc = FindComponent(e, "LightComponent");
                    var light = lc == null ? null : lc.GetArchive("lc.light");
                    if (light == null) continue;
                    Matrix3D wm = e.ComputeWorldMatrix();
                    Color c = LightColor(e, Colors.White);
                    Vector3D dir = wm.Transform(new Vector3D(0, 0, -1));
                    if (dir.Length > 1e-9) dir.Normalize();
                    sc.Lights.Add(new GpuLight
                    {
                        Type = light.GetInt("type", 2),
                        Color = new float[] { c.R / 255f, c.G / 255f, c.B / 255f },
                        Intensity = GetF(light, "intensity", 1f),
                        Pos = new float[] { (float)wm.OffsetX, (float)wm.OffsetY, (float)wm.OffsetZ },
                        Dir = new float[] { (float)dir.X, (float)dir.Y, (float)dir.Z },
                        Radius = GetF(light, "radius", 10f),
                        Falloff = GetF(light, "falloffExponent", 2f)
                    });
                }
            }
            return sc;
        }

        private GpuCamera BuildGpuCamera()
        {
            Vector3D f = _cam.LookDirection; f.Normalize();
            return new GpuCamera
            {
                Pos = new float[] { (float)_cam.Position.X, (float)_cam.Position.Y, (float)_cam.Position.Z },
                Look = new float[] { (float)f.X, (float)f.Y, (float)f.Z },
                Up = new float[] { 0, 0, 1 },
                FovDeg = (float)_cam.FieldOfView,
                Near = (float)Math.Max(1e-5, _cam.NearPlaneDistance),
                Far = (float)Math.Max(10, _cam.FarPlaneDistance),
                Ortho = _ortho,
                OrthoWidth = (float)_ocam.Width
            };
        }

        private void RenderGpuIfNeeded()
        {
            if (_gpu == null || !_gpuDirty) return;
            int w = (int)ActualWidth, h = (int)ActualHeight;
            if (w < 2 || h < 2) return;
            try
            {
                if (_gpuBmp == null || _gpuBmp.PixelWidth != w || _gpuBmp.PixelHeight != h)
                {
                    _gpu.Resize(w, h);
                    _gpuBmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                    _gpuImage.Source = _gpuBmp;
                }
                string err;
                bool ok;
                _gpuBmp.Lock();
                try
                {
                    var gscene = BuildGpuScene();
                    ok = _gpu.Render(gscene, BuildGpuCamera(), GpuQualitySettings, _gpuBmp.BackBuffer, _gpuBmp.BackBufferStride, out err);
                    if (ok)
                    {
                        _gpuBmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
                        int nbc = 0, nnm = 0, nrm = 0, nms = 0;
                        foreach (var dr in gscene.Draws)
                        {
                            var mm = dr.Material;
                            if (mm == null) continue;
                            if (mm.BaseColor != null) nbc++;
                            if (mm.Normal != null) nnm++;
                            if (mm.RM != null) nrm++;
                            if (mm.Misc != null) nms++;
                        }
                        _hud.Text = LastBuildInfo + "   |   Direct3D: " + gscene.Draws.Count + " draws, textures BC " + nbc + ", NM " + nnm + ", RM " + nrm + ", MISC " + nms;
                    }
                }
                finally { _gpuBmp.Unlock(); }
                _gpuDirty = false;
                if (!ok) _hud.Text = "GPU renderer: " + err;
            }
            catch (Exception ex)
            {
                _gpuDirty = false;
                _hud.Text = "GPU renderer error: " + ex.Message;
            }
        }

        // ---------- CPU picking (the meshes are not in the WPF viewport when the GPU renderer is on) ----------

        private static bool RayTri(Point3D o, Vector3D d, Point3D a, Point3D b, Point3D c, out double t)
        {
            t = 0;
            Vector3D e1 = b - a, e2 = c - a;
            Vector3D p = Vector3D.CrossProduct(d, e2);
            double det = Vector3D.DotProduct(e1, p);
            if (Math.Abs(det) < 1e-14) return false;
            double inv = 1.0 / det;
            Vector3D tv = o - a;
            double u = Vector3D.DotProduct(tv, p) * inv;
            if (u < 0 || u > 1) return false;
            Vector3D q = Vector3D.CrossProduct(tv, e1);
            double v = Vector3D.DotProduct(d, q) * inv;
            if (v < 0 || u + v > 1) return false;
            t = Vector3D.DotProduct(e2, q) * inv;
            return t > 1e-9;
        }

        private static bool RayAabb(Point3D o, Vector3D d, Rect3D b)
        {
            if (b.IsEmpty) return false;
            double tmin = double.NegativeInfinity, tmax = double.PositiveInfinity;
            double[] oo = { o.X, o.Y, o.Z }, dd = { d.X, d.Y, d.Z };
            double[] lo = { b.X, b.Y, b.Z }, hi = { b.X + b.SizeX, b.Y + b.SizeY, b.Z + b.SizeZ };
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(dd[i]) < 1e-14)
                {
                    if (oo[i] < lo[i] || oo[i] > hi[i]) return false;
                    continue;
                }
                double t1 = (lo[i] - oo[i]) / dd[i], t2 = (hi[i] - oo[i]) / dd[i];
                if (t1 > t2) { double x = t1; t1 = t2; t2 = x; }
                if (t1 > tmin) tmin = t1;
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }
            return tmax > 0;
        }

        private void PickGpu(Point p)
        {
            Point3D ro; Vector3D rd;
            ScreenRay(p, out ro, out rd);
            EntityNode best = null;
            double bestT = double.MaxValue;

            foreach (var kv in _entityModels)
            {
                foreach (var gm in kv.Value)
                {
                    if (!_gpuInfo.ContainsKey(gm)) continue;
                    var mesh = gm.Geometry as MeshGeometry3D;
                    if (mesh == null) continue;
                    var mt = gm.Transform as MatrixTransform3D;
                    Matrix3D w = mt != null ? mt.Matrix : Matrix3D.Identity;
                    if (!w.HasInverse) continue;
                    Matrix3D inv = w;
                    inv.Invert();
                    Point3D lo = inv.Transform(ro);
                    Vector3D ld = inv.Transform(rd);
                    if (!RayAabb(lo, ld, mesh.Bounds)) continue;

                    var pos = mesh.Positions;
                    var idx = mesh.TriangleIndices;
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                    {
                        double t;
                        if (RayTri(lo, ld, pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]], out t) && t < bestT)
                        {
                            bestT = t;
                            best = kv.Key;
                        }
                    }
                }
            }
            if (EntityPicked != null) EntityPicked(best);
        }

        private HashSet<EntityNode> _hiddenSet = new HashSet<EntityNode>();

        /// <summary>True when the entity (or its parent) is a hidden clone (solo mode).</summary>
        public bool IsEntityHidden(EntityNode e)
        {
            return IsHiddenByChain(e, _hiddenSet);
        }

        /// <summary>The point the camera orbits around (new objects are created here).</summary>
        public Point3D TargetPoint { get { return _target; } }

        public void SetToolMode(int mode)
        {
            ToolMode = mode;
            RebuildExtras();
        }

        /// <summary>Show only one animated clone per group of identical objects.</summary>
        public bool SoloAnimations = true;

        /// <summary>Blender 3.6 style navigation (MMB orbit, Shift+MMB pan, Ctrl+MMB zoom).</summary>
        public bool BlenderNavigation = true;

        private bool _litMode;
        /// <summary>Lit mode: scene lights illuminate the models instead of the camera headlight.</summary>
        public bool LitMode
        {
            get { return _litMode; }
            set { _litMode = value; RebuildLights(); }
        }

        private bool _cameraLight = true;
        public bool CameraLight
        {
            get { return _cameraLight; }
            set { _cameraLight = value; UpdateHeadlight(); }
        }

        private void UpdateHeadlight()
        {
            _headlight.Color = (_cameraLight && !_litMode) ? Colors.White : Color.FromRgb(0, 0, 0);
        }

        private sealed class IconItem
        {
            public EntityNode Entity;
            public Point3D Pos;
            public Border El;
            public string Kind;
        }
        private readonly List<IconItem> _icons = new List<IconItem>();
        private readonly Canvas _overlay = new Canvas();
        private readonly Dictionary<string, MeshGeometry3D> _landscapeCache = new Dictionary<string, MeshGeometry3D>();
        private static readonly Material LandscapeMat = Frozen(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(120, 140, 95))));

        public event Action<EntityNode> EntityPicked;

        /// <summary>Status text: how many meshes were drawn / not found.</summary>
        public string LastBuildInfo { get; private set; }

        public SceneViewport()
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2b, 0x2d, 0x31));
            ClipToBounds = true;
            Focusable = true;

            _cam.FieldOfView = 60;
            _cam.NearPlaneDistance = 0.01;
            _cam.FarPlaneDistance = 100000;
            _vp.Camera = _cam;

            var lights = new Model3DGroup();
            lights.Children.Add(_headlight);
            _vp.Children.Add(new ModelVisual3D { Content = lights });
            _vp.Children.Add(_sceneLights);
            RebuildLights();
            _vp.Children.Add(_content);
            _vp.Children.Add(_extras);
            Children.Add(_gpuImage);
            _gpuImage.Visibility = Visibility.Collapsed;
            Children.Add(_vp);

            _overlay.Background = null;
            Children.Add(_overlay);
            SizeChanged += (s2, e2) => { UpdateOverlay(); _gpuDirty = true; };

            BuildLegend();
            _hud.Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
            _hud.Margin = new Thickness(8);
            _hud.VerticalAlignment = VerticalAlignment.Bottom;
            _hud.HorizontalAlignment = HorizontalAlignment.Left;
            _hud.IsHitTestVisible = false;
            Children.Add(_hud);

            _animTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _animTimer.Tick += OnAnimTick;
            _animTimer.Start();

            KeyDown += (s2, e2) => { if (HandleKey(e2)) e2.Handled = true; };
            MouseDown += OnMouseDown;
            MouseUp += OnMouseUp;
            MouseMove += OnMouseMove;
            MouseWheel += OnMouseWheel;
            UpdateCamera();
        }

        private static Material Frozen(Material m) { m.Freeze(); return m; }

        private static Material MakeHighlight()
        {
            var g = new MaterialGroup();
            g.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255, 170, 0))));
            g.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(110, 60, 0))));
            g.Freeze();
            return g;
        }

        private static Material MakeArmorMaterial()
        {
            var brush = new ImageBrush(Gradient);
            brush.ViewportUnits = BrushMappingMode.Absolute;
            brush.Freeze();
            var emissiveBrush = new ImageBrush(Gradient);
            emissiveBrush.ViewportUnits = BrushMappingMode.Absolute;
            emissiveBrush.Opacity = 0.55;
            emissiveBrush.Freeze();

            var g = new MaterialGroup();
            g.Children.Add(new DiffuseMaterial(brush));
            g.Children.Add(new EmissiveMaterial(emissiveBrush));
            g.Freeze();
            return g;
        }

        private void BuildLegend()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(new TextBlock { Text = "Armor thickness, mm", Foreground = Brushes.White, FontWeight = FontWeights.Bold });

            var bar = new Border { Height = 14, Width = 180, Margin = new Thickness(0, 4, 0, 2), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
            var lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i <= 8; i++) lg.GradientStops.Add(new GradientStop(ArmorData.ColorFor(i / 8.0), i / 8.0));
            bar.Background = lg;
            sp.Children.Add(bar);

            var labels = new DockPanel { Width = 180 };
            var min = new TextBlock { Text = "0", Foreground = Brushes.White };
            _legendMax.Foreground = Brushes.White;
            _legendMax.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(_legendMax, Dock.Right);
            labels.Children.Add(_legendMax);
            labels.Children.Add(min);
            sp.Children.Add(labels);

            _legend.Child = sp;
            _legend.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x20, 0x20, 0x24));
            _legend.CornerRadius = new CornerRadius(4);
            _legend.HorizontalAlignment = HorizontalAlignment.Right;
            _legend.VerticalAlignment = VerticalAlignment.Top;
            _legend.Margin = new Thickness(8);
            _legend.Visibility = Visibility.Collapsed;
            _legend.IsHitTestVisible = false;
            Children.Add(_legend);
        }

        // ---------- Data ----------

        public void SetContent(Sc2Scene scene, GeometryStore geometry, ArmorData armor, MaterialLibrary materials, EntityNode selected)
        {
            _scene = scene;
            _geometry = geometry;
            _armor = armor;
            _materials = materials;
            _selected = selected;
            _meshCache.Clear();
            Rebuild();
        }

        public void SetGeometry(GeometryStore geometry)
        {
            _geometry = geometry;
            _meshCache.Clear();
            Rebuild();
        }

        public void SetResourceRoot(string root)
        {
            ResourceRoot = root;
            _landscapeCache.Clear();
        }

        public void SetMaterials(MaterialLibrary lib)
        {
            _materials = lib;
            Rebuild();
        }

        public void SetArmor(ArmorData armor)
        {
            _armor = armor;
            Rebuild();
        }

        public void SetSelectedEntity(EntityNode n)
        {
            if (_selected == n) return;
            ApplyHighlight(_selected, false);
            _selected = n;
            ApplyHighlight(_selected, true);
            foreach (var it in _icons) StyleIcon(it, it.Entity == _selected);
            RebuildExtras();
            _gpuDirty = true;
        }

        /// <summary>Selection: the original material + a faint orange tint (the texture stays visible).</summary>
        private Material TintFor(Material baseMat)
        {
            Material t;
            if (_tintCache.TryGetValue(baseMat, out t)) return t;
            var g = new MaterialGroup();
            g.Children.Add(baseMat);
            g.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(70, 38, 0))));
            g.Freeze();
            _tintCache[baseMat] = g;
            return g;
        }

        private void ApplyHighlight(EntityNode n, bool on)
        {
            if (n == null) return;
            List<GeometryModel3D> list;
            if (!_entityModels.TryGetValue(n, out list)) return;
            foreach (var gm in list)
            {
                Material baseMat;
                if (!_baseMat.TryGetValue(gm, out baseMat)) baseMat = ShadedMat;
                gm.Material = on ? TintFor(baseMat) : baseMat;
                gm.BackMaterial = gm.Material;
            }
        }

        // ---------- Building ----------

        public void Rebuild()
        {
            foreach (var kv in _players) _timeCache[kv.Key] = kv.Value.Time;
            foreach (var kv in _nodePlayers) _nodeTime[kv.Key] = kv.Value.Time;
            _players.Clear();
            _nodePlayers.Clear();
            if (_scene != null) foreach (var ne in _scene.AllEntities()) ne.AnimOverride = null;
            _map.Clear();
            _entityModels.Clear();
            _baseMat.Clear();
            _gpuInfo.Clear();
            _icons.Clear();
            _overlay.Children.Clear();

            var meshGroup = new Model3DGroup();
            var transGroup = new Model3DGroup();
            int drawn = 0, missing = 0, texturedBatches = 0, landscapes = 0;
            var landscapeMissing = new List<string>();
            var noGeometry = new List<EntityNode>();
            bool useArmor = ArmorMode && _armor != null;
            double armorMax = useArmor ? Math.Max(1.0, _armor.MaxThickness) : 1.0;

            // groups of cloned animated objects: only one clone per group is shown
            var hidden = new HashSet<EntityNode>();
            _hiddenSet = hidden;
            _soloKeyOf.Clear();
            if (SoloAnimations && _scene != null)
            {
                var groups = new Dictionary<string, List<EntityNode>>();
                foreach (var ce in _scene.AllEntities())
                {
                    bool animated = false;
                    foreach (var ck in ce.Components())
                        if (ck.Key == "SkeletonComponent" || ck.Key == "MotionComponent") { animated = true; break; }
                    if (!animated) continue;

                    var ca = ce.FindAssets();
                    var sig = new System.Text.StringBuilder();
                    sig.Append(ca == null ? "main" : ca.ScenePath).Append('|');
                    foreach (var cb in ce.RenderBatches()) sig.Append(cb.DataSourceId).Append(',');
                    string gkey = sig.ToString();
                    if (gkey.EndsWith("|")) continue;

                    List<EntityNode> glist;
                    if (!groups.TryGetValue(gkey, out glist)) { glist = new List<EntityNode>(); groups[gkey] = glist; }
                    glist.Add(ce);
                }
                foreach (var g in groups)
                {
                    foreach (var m in g.Value) _soloKeyOf[m] = g.Key;
                    if (g.Value.Count < 2) continue;
                    EntityNode keep;
                    if (!_soloChoice.TryGetValue(g.Key, out keep) || !g.Value.Contains(keep))
                        keep = (_selected != null && g.Value.Contains(_selected)) ? _selected : g.Value[0];
                    _soloChoice[g.Key] = keep;
                    foreach (var m in g.Value) if (m != keep) hidden.Add(m);
                }
            }

            if (_scene != null)
            {
                foreach (var e in _scene.AllEntities())
                {
                    bool any = false;
                    List<GeometryModel3D> models = null;

                    var assets = e.FindAssets();
                    GeometryStore geo = assets != null ? assets.Geometry : _geometry;
                    MaterialLibrary mats = assets != null ? assets.Materials : _materials;
                    string resRoot = assets != null ? assets.TextureRoot : ResourceRoot;
                    string scenePath = assets != null ? assets.ScenePath : (_scene != null ? _scene.Path : null);

                    if (IsHiddenByChain(e, hidden))
                    {
                        if (geo != null)
                        {
                            var hp = GetPlayer(e, scenePath);
                            if (hp != null) hp.Hidden = true;
                        }
                        continue;
                    }

                    ApplyNodeAnim(e, assets);

                    // --- landscape ---
                    string hmap; float[] bbox; ulong landMat;
                    if (ShowLandscape && e.TryGetLandscape(out hmap, out bbox, out landMat))
                    {
                        string key = resRoot + "|" + hmap + "|" + (bbox == null ? "" : string.Join(",", bbox));
                        MeshGeometry3D lm;
                        if (!_landscapeCache.TryGetValue(key, out lm))
                        {
                            lm = null;
                            string file = LandscapeBuilder.Resolve(resRoot, hmap);
                            if (file != null)
                            {
                                try
                                {
                                    var ld = LandscapeBuilder.Build(file, bbox, 256);
                                    lm = new MeshGeometry3D
                                    {
                                        Positions = new Point3DCollection(ld.Positions),
                                        TriangleIndices = new Int32Collection(ld.Triangles),
                                        TextureCoordinates = new PointCollection(ld.Uv)
                                    };
                                    lm.Freeze();
                                }
                                catch (Exception) { lm = null; }
                            }
                            _landscapeCache[key] = lm;
                        }

                        if (lm != null)
                        {
                            Material lmat = LandscapeMat;
                            if (TexturesMode && mats != null)
                            {
                                var tm = mats.Get(landMat);
                                if (tm != null) lmat = tm;
                            }
                            var lgm = new GeometryModel3D(lm, lmat);
                            lgm.BackMaterial = lmat;
                            lgm.Transform = new MatrixTransform3D(e.ComputeWorldMatrix());
                            meshGroup.Children.Add(lgm);
                            _map[lgm] = e;
                            _baseMat[lgm] = lmat;
                            _gpuInfo[lgm] = new GpuInfo { Lib = mats, MatId = landMat };
                            if (models == null) { models = new List<GeometryModel3D>(); _entityModels[e] = models; }
                            models.Add(lgm);
                            any = true;
                            landscapes++;
                        }
                        else if (!landscapeMissing.Contains(hmap))
                        {
                            landscapeMissing.Add(hmap);
                        }
                    }

                    // --- meshes from .scg ---
                    if (geo != null)
                    {
                        AnimPlayer player = GetPlayer(e, scenePath);
                        int effLod = LodFilter;
                        if (AutoLod && LodFilter > 0)
                        {
                            int mx = -1;
                            foreach (var lb in e.RenderBatches()) if (lb.Lod > mx) mx = lb.Lod;
                            if (mx >= 0 && effLod > mx) effLod = mx;
                        }
                        foreach (var b in e.RenderBatches())
                        {
                            if (LodFilter >= 0)
                            {
                                bool lodOk = b.Lod == -1 || b.Lod == effLod;
                                bool swOk = b.Switch == -1 || b.Switch == 0;
                                if (!lodOk || !swOk) continue;
                            }

                            var pg = geo.Get(b.DataSourceId);
                            if (pg == null || pg.Positions == null || pg.Triangles.Length == 0) { missing++; continue; }

                            Material baseMat = ShadedMat;
                            MeshGeometry3D mesh = null;

                            if (useArmor)
                            {
                                var t = _armor.ThicknessPerVertex(pg, e.Name);
                                if (t != null)
                                {
                                    mesh = BuildMesh(pg, t, armorMax);
                                    baseMat = ArmorMat;
                                }
                            }
                            if (mesh == null)
                            {
                                if (!_meshCache.TryGetValue(pg, out mesh))
                                {
                                    mesh = BuildMesh(pg, null, 1);
                                    _meshCache[pg] = mesh;
                                }
                                if (TexturesMode && mats != null && pg.Uv0 != null)
                                {
                                    var tm = mats.Get(b.MaterialId);
                                    if (tm != null) { baseMat = tm; texturedBatches++; }
                                }
                            }

                            SkinBatch skinBatch = null;
                            if (player != null && player.Clip != null && b.Targets != null && !useArmor &&
                                (pg.JointIdx != null || pg.Zones != null))
                            {
                                var sm = new MeshGeometry3D();
                                sm.Positions = new Point3DCollection(pg.Positions);
                                sm.TriangleIndices = new Int32Collection(pg.Triangles);
                                if (pg.Normals != null) sm.Normals = new Vector3DCollection(pg.Normals);
                                if (pg.Uv0 != null) sm.TextureCoordinates = new PointCollection(pg.Uv0);
                                mesh = sm;
                                skinBatch = new SkinBatch { Mesh = sm, Pg = pg, Targets = b.Targets };
                            }

                            bool selected = e == _selected;
                            var gm = new GeometryModel3D(mesh, selected ? TintFor(baseMat) : baseMat);
                            gm.BackMaterial = gm.Material;
                            gm.Transform = new MatrixTransform3D(e.ComputeWorldMatrix());

                            if (skinBatch != null) { skinBatch.Model = gm; player.Batches.Add(skinBatch); }

                            bool needAlpha = TexturesMode && mats != null && baseMat != ShadedMat && !useArmor && mats.NeedsAlpha(b.MaterialId);
                            (needAlpha ? transGroup : meshGroup).Children.Add(gm);
                            _map[gm] = e;
                            _baseMat[gm] = baseMat;
                            _gpuInfo[gm] = new GpuInfo { Lib = mats, MatId = b.MaterialId, Skin = skinBatch, Armor = ReferenceEquals(baseMat, ArmorMat) };
                            if (models == null) { models = new List<GeometryModel3D>(); _entityModels[e] = models; }
                            models.Add(gm);
                            any = true;
                            drawn++;
                        }
                    }

                    if (!any && e.HasTransform) noGeometry.Add(e);
                }
            }

            foreach (var pl in _players.Values) ApplyPlayer(pl);
            if (PlayersChanged != null) PlayersChanged();

            // bounds from the real geometry
            Rect3D bounds = meshGroup.Children.Count > 0 ? meshGroup.Bounds : Rect3D.Empty;
            double ext = 10;
            if (!bounds.IsEmpty)
                ext = Math.Max(1, Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ)));
            _extent = ext;
            _gpuBounds = bounds;
            _boundsCenter = bounds.IsEmpty ? new Point3D(0, 0, 0)
                : new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);

            var group = new Model3DGroup();
            if (ShowGrid) group.Children.Add(BuildGrid(bounds.IsEmpty ? 10 : Math.Max(ext, Math.Abs(bounds.X) + bounds.SizeX), bounds));
            if (ShowGizmo && ShowAxes) group.Children.Add(BuildAxes(Math.Min(ext, 50)));
            if (!GpuActive)
            {
                group.Children.Add(meshGroup);
                group.Children.Add(transGroup);
            }   // transparent batches are drawn after the opaque ones
            _content.Content = group;
            RebuildLights();

            // flat icons (not 3D): lights, cameras, effects, sounds, slots. Empty objects are not drawn.
            if (ShowGizmo)
            {
                foreach (var e in noGeometry)
                {
                    string kind = KindOf(e);
                    if (kind == "node") continue;
                    if (kind == "light" && !ShowLights) continue;
                    if (kind == "camera" && !ShowCameras) continue;
                    if (kind == "effect" && !ShowEffects) continue;
                    if (kind == "sound" && !ShowSounds) continue;
                    if (kind == "slot" && !ShowSlots) continue;

                    var it = MakeIcon(e, kind, e.WorldTranslation);
                    _icons.Add(it);
                    _overlay.Children.Add(it.El);
                }
            }
            UpdateOverlay();
            RebuildExtras();
            _gpuRevision++;
            _gpuDirty = true;

            _legend.Visibility = useArmor ? Visibility.Visible : Visibility.Collapsed;
            _legendMax.Text = armorMax.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

            LastBuildInfo = "Meshes: " + drawn + (missing > 0 ? ", not found in .scg: " + missing : "") +
                            (_geometry == null ? "  (.scg geometry not loaded)" : "");
            if (landscapes > 0) LastBuildInfo += ", landscapes: " + landscapes;
            if (landscapeMissing.Count > 0) LastBuildInfo += ", missing heightmap: " + string.Join(", ", landscapeMissing);
            if (_icons.Count > 0) LastBuildInfo += ", icons: " + _icons.Count;
            if (!useArmor && TexturesMode && _materials != null)
                LastBuildInfo += ", textured: " + texturedBatches + ", textures loaded: " + _materials.TexturesLoaded +
                                 (_materials.Missing.Count > 0 ? ", not found: " + _materials.Missing.Count : "");
            _hud.Text = LastBuildInfo + (useArmor ? "   |   mode: armor" : "");
        }

        /// <summary>Extra 3D for the selection: light radius, camera frustum, box around the mesh.</summary>
        private void RebuildExtras()
        {
            _extras.Content = null;
            if (_selected == null || !ShowGizmo) return;

            var g = new Model3DGroup();
            double ext = Math.Max(1, _extent);
            string kind = KindOf(_selected);

            _needExtrasRefresh = ToolMode > 0 || kind == "light" || kind == "camera";
            if (kind == "light" || kind == "camera")
            {
                Material mat;
                var m = BuildMarker(_selected, Math.Max(_distance * 0.003, 1e-4), ext, out mat);
                var gm = new GeometryModel3D(m, mat);
                gm.BackMaterial = mat;
                g.Children.Add(gm);
            }

            List<GeometryModel3D> models;
            if (_entityModels.TryGetValue(_selected, out models) && models.Count > 0)
            {
                Rect3D r = Rect3D.Empty;
                foreach (var gm in models) r.Union(gm.Bounds);
                if (!r.IsEmpty && r.SizeX < ext * 20)
                {
                    double objSize = Math.Max(r.SizeX, Math.Max(r.SizeY, r.SizeZ));
                    double t = Math.Max(objSize * 0.0025, 1e-4);
                    var m = new MeshGeometry3D();
                    Point3D[] c =
                    {
                        new Point3D(r.X, r.Y, r.Z), new Point3D(r.X + r.SizeX, r.Y, r.Z),
                        new Point3D(r.X + r.SizeX, r.Y + r.SizeY, r.Z), new Point3D(r.X, r.Y + r.SizeY, r.Z),
                        new Point3D(r.X, r.Y, r.Z + r.SizeZ), new Point3D(r.X + r.SizeX, r.Y, r.Z + r.SizeZ),
                        new Point3D(r.X + r.SizeX, r.Y + r.SizeY, r.Z + r.SizeZ), new Point3D(r.X, r.Y + r.SizeY, r.Z + r.SizeZ)
                    };
                    int[][] edges =
                    {
                        new[] {0,1}, new[] {1,2}, new[] {2,3}, new[] {3,0},
                        new[] {4,5}, new[] {5,6}, new[] {6,7}, new[] {7,4},
                        new[] {0,4}, new[] {1,5}, new[] {2,6}, new[] {3,7}
                    };
                    foreach (var ed in edges) AddSegment(m, c[ed[0]], c[ed[1]], t);
                    var mat = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(255, 170, 0)));
                    var gm = new GeometryModel3D(m, mat);
                    gm.BackMaterial = mat;
                    g.Children.Add(gm);
                }
            }
            BuildGizmo(g);
            _extras.Content = g;
        }

        private static Vector3D AxisVec(int i)
        {
            return i == 0 ? new Vector3D(1, 0, 0) : (i == 1 ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, 1));
        }

        /// <summary>Move arrows / rotation rings / scale handles for the selected node (constant size on screen).</summary>
        private void BuildGizmo(Model3DGroup g)
        {
            _gizmoHandles.Clear();
            if (ToolMode <= 0 || _selected == null || !_selected.HasTransform) return;

            Matrix3D w = _selected.StaticWorldMatrix();
            var o = new Point3D(w.OffsetX, w.OffsetY, w.OffsetZ);
            double L = Math.Max(_distance * 0.12, 1e-3);
            Color[] cols = { Color.FromRgb(235, 70, 70), Color.FromRgb(90, 205, 90), Color.FromRgb(75, 115, 245) };

            for (int axis = 0; axis < 3; axis++)
            {
                var m = new MeshGeometry3D();
                Vector3D a = AxisVec(axis);
                if (ToolMode == 2)
                {
                    Vector3D u = AxisVec((axis + 1) % 3), v = AxisVec((axis + 2) % 3);
                    AddRing(m, o, u, v, L * 0.8, 48, L * 0.03);
                }
                else
                {
                    AddSegment(m, o, o + a * L, L * 0.03);
                    AddCube(m, o + a * L, L * (ToolMode == 3 ? 0.09 : 0.06));
                }
                m.Freeze();
                var mat = Glow(cols[axis]);
                var gm = new GeometryModel3D(m, mat);
                gm.BackMaterial = mat;
                _gizmoHandles[gm] = axis;
                g.Children.Add(gm);
            }
        }

        // ---------- modal transform ----------

        private void ScreenRay(Point p, out Point3D origin, out Vector3D dir)
        {
            double w = Math.Max(1, ActualWidth), h = Math.Max(1, ActualHeight);
            Vector3D f = _cam.LookDirection; f.Normalize();
            Vector3D right = Vector3D.CrossProduct(f, _cam.UpDirection); right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, f);
            double nx = (p.X - w / 2) / (w / 2), ny = (h / 2 - p.Y) / (w / 2);
            if (_ortho)
            {
                double half = _ocam.Width / 2;
                origin = _cam.Position + right * (nx * half) + up * (ny * half);
                dir = f;
            }
            else
            {
                double th = Math.Tan(_cam.FieldOfView * Math.PI / 360.0);
                origin = _cam.Position;
                dir = f + right * (nx * th) + up * (ny * th);
                dir.Normalize();
            }
        }

        private double AxisParam(Point mouse, Point3D p0, Vector3D axis)
        {
            Point3D ro; Vector3D rd;
            ScreenRay(mouse, out ro, out rd);
            Vector3D w0 = p0 - ro;
            double b = Vector3D.DotProduct(axis, rd), d = Vector3D.DotProduct(axis, w0), e = Vector3D.DotProduct(rd, w0);
            double denom = 1 - b * b;
            if (Math.Abs(denom) < 1e-6) return 0;
            return (b * e - d) / denom;
        }

        private bool RayPlane(Point mouse, Point3D planePoint, Vector3D normal, out Point3D hit)
        {
            Point3D ro; Vector3D rd;
            ScreenRay(mouse, out ro, out rd);
            double denom = Vector3D.DotProduct(rd, normal);
            if (Math.Abs(denom) < 1e-9) { hit = planePoint; return false; }
            double t = Vector3D.DotProduct(planePoint - ro, normal) / denom;
            hit = ro + rd * t;
            return true;
        }

        private Vector3D ViewNormal()
        {
            Vector3D look = _cam.LookDirection; look.Normalize();
            return -look;
        }

        private bool StartModal(ModalKind kind, bool fromGizmo, int axis)
        {
            var e = _selected;
            if (e == null || !e.HasTransform) return false;

            _modal = kind;
            _modalFromGizmo = fromGizmo;
            _mEntity = e;
            _mStart = e.GetLocalTRS();
            _mWorld0 = e.StaticWorldMatrix();

            Matrix3D pw = e.Parent != null ? e.Parent.StaticWorldMatrix() : Matrix3D.Identity;
            if (pw.HasInverse) pw.Invert(); else pw = Matrix3D.Identity;
            _mParentInv = pw;

            _mAxis = axis;
            _mPlane = false;
            _mNum = "";
            _mStartMouse = Mouse.GetPosition(this);
            _mLastMouse = _mStartMouse;
            ComputeBaselines();
            CaptureMouse();
            Focus();
            UpdateModalHud();
            return true;
        }

        private void ComputeBaselines()
        {
            var origin = new Point3D(_mWorld0.OffsetX, _mWorld0.OffsetY, _mWorld0.OffsetZ);
            if (_modal != ModalKind.Move) return;
            if (_mAxis >= 0 && !_mPlane) _mStartT = AxisParam(_mStartMouse, origin, AxisVec(_mAxis));
            else RayPlane(_mStartMouse, origin, (_mPlane && _mAxis >= 0) ? AxisVec(_mAxis) : ViewNormal(), out _mStartHit);
        }

        private bool TryNum(out double v)
        {
            v = 0;
            if (_mNum.Length == 0 || _mNum == "-" || _mNum == ".") return false;
            return double.TryParse(_mNum, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v);
        }

        private void UpdateModalHud()
        {
            string axis = _mAxis < 0 ? "" : ((_mPlane ? "plane " : "axis ") + "XYZ"[_mAxis]);
            string name = _modal == ModalKind.Move ? "Move" : (_modal == ModalKind.Rotate ? "Rotate" : "Scale");
            _hud.Text = name + (axis.Length > 0 ? "  [" + axis + "]" : "") + (_mNum.Length > 0 ? "  value: " + _mNum : "") +
                        "     (X/Y/Z axis, Shift+X/Y/Z plane, type a number, Enter / click = apply, Esc / right click = cancel)";
        }

        private void UpdateModal(Point mouse)
        {
            if (_modal == ModalKind.None || _mEntity == null) return;
            _mLastMouse = mouse;

            var origin = new Point3D(_mWorld0.OffsetX, _mWorld0.OffsetY, _mWorld0.OffsetZ);
            Matrix3D lin0 = _mWorld0;
            lin0.OffsetX = 0; lin0.OffsetY = 0; lin0.OffsetZ = 0;
            Matrix3D newWorld = _mWorld0;
            double num;
            bool hasNum = TryNum(out num);
            TRS result = _mStart.Clone();

            if (_modal == ModalKind.Move)
            {
                Vector3D delta = new Vector3D();
                if (hasNum) delta = AxisVec(_mAxis >= 0 ? _mAxis : 0) * num;
                else if (_mAxis >= 0 && !_mPlane)
                    delta = AxisVec(_mAxis) * (AxisParam(mouse, origin, AxisVec(_mAxis)) - _mStartT);
                else
                {
                    Point3D hit;
                    if (RayPlane(mouse, origin, (_mPlane && _mAxis >= 0) ? AxisVec(_mAxis) : ViewNormal(), out hit)) delta = hit - _mStartHit;
                }
                newWorld.OffsetX += delta.X; newWorld.OffsetY += delta.Y; newWorld.OffsetZ += delta.Z;
                Matrix3D local = newWorld * _mParentInv;
                result.T = new[] { local.OffsetX, local.OffsetY, local.OffsetZ };
            }
            else
            {
                Point c;
                bool haveCenter = ProjectToScreen(origin, out c);

                if (_modal == ModalKind.Rotate)
                {
                    Vector3D axis = _mAxis >= 0 ? AxisVec(_mAxis) : ViewNormal();
                    double angle;
                    if (hasNum) angle = num * Math.PI / 180.0;
                    else
                    {
                        if (!haveCenter) return;
                        double a0 = Math.Atan2(_mStartMouse.Y - c.Y, _mStartMouse.X - c.X);
                        double a1 = Math.Atan2(mouse.Y - c.Y, mouse.X - c.X);
                        double d = a1 - a0;
                        while (d > Math.PI) d -= 2 * Math.PI;
                        while (d < -Math.PI) d += 2 * Math.PI;
                        double sign = Vector3D.DotProduct(axis, ViewNormal()) >= 0 ? 1 : -1;
                        angle = -d * sign;
                    }
                    Matrix3D rd = MathUtil.Compose(new TRS { Q = MathUtil.QuatFromAxisAngle(axis, angle) });
                    Matrix3D lin = lin0 * rd;
                    lin.OffsetX = origin.X; lin.OffsetY = origin.Y; lin.OffsetZ = origin.Z;
                    TRS d2 = MathUtil.Decompose(lin * _mParentInv);
                    result.Q = d2.Q;
                    result.S = d2.S;
                }
                else
                {
                    double f;
                    if (hasNum) f = num;
                    else
                    {
                        if (!haveCenter) return;
                        double d0 = Math.Sqrt((_mStartMouse.X - c.X) * (_mStartMouse.X - c.X) + (_mStartMouse.Y - c.Y) * (_mStartMouse.Y - c.Y));
                        double d1 = Math.Sqrt((mouse.X - c.X) * (mouse.X - c.X) + (mouse.Y - c.Y) * (mouse.Y - c.Y));
                        f = d0 > 2 ? d1 / d0 : 1;
                    }
                    if (Math.Abs(f) < 1e-6) f = 1e-6;

                    if (_mAxis < 0)
                    {
                        result.S = new[] { _mStart.S[0] * f, _mStart.S[1] * f, _mStart.S[2] * f };
                    }
                    else
                    {
                        Vector3D a = AxisVec(_mAxis);
                        double k = f - 1;
                        Matrix3D sm = Matrix3D.Identity;
                        sm.M11 = 1 + k * a.X * a.X; sm.M12 = k * a.X * a.Y; sm.M13 = k * a.X * a.Z;
                        sm.M21 = k * a.Y * a.X; sm.M22 = 1 + k * a.Y * a.Y; sm.M23 = k * a.Y * a.Z;
                        sm.M31 = k * a.Z * a.X; sm.M32 = k * a.Z * a.Y; sm.M33 = 1 + k * a.Z * a.Z;
                        Matrix3D lin = lin0 * sm;
                        lin.OffsetX = origin.X; lin.OffsetY = origin.Y; lin.OffsetZ = origin.Z;
                        TRS d2 = MathUtil.Decompose(lin * _mParentInv);
                        result.Q = d2.Q;
                        result.S = d2.S;
                    }
                }
            }

            _mEntity.SetLocalTRS(result);
            UpdateSubtreeTransforms(_mEntity);
            RefreshIconPositions();
            RebuildExtras();
            UpdateModalHud();
            if (TransformPreview != null) TransformPreview(_mEntity);
        }

        private void FinishModal(bool commit)
        {
            if (_modal == ModalKind.None || _mEntity == null) return;
            var e = _mEntity;
            var start = _mStart;
            _modal = ModalKind.None;
            _mEntity = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            _hud.Text = LastBuildInfo ?? "";

            if (commit)
            {
                var now = e.GetLocalTRS();
                if (TransformCommitted != null) TransformCommitted(e, start, now);
            }
            else
            {
                e.SetLocalTRS(start);
                UpdateSubtreeTransforms(e);
                RefreshIconPositions();
                RebuildExtras();
                if (TransformPreview != null) TransformPreview(e);
            }
        }

        private void RefreshIconPositions()
        {
            foreach (var it in _icons) it.Pos = it.Entity.WorldTranslation;
            UpdateOverlay();
        }

        private bool HandleModalKey(KeyEventArgs e)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (e.Key)
            {
                case Key.Escape: FinishModal(false); return true;
                case Key.Enter: FinishModal(true); return true;
                case Key.X:
                case Key.Y:
                case Key.Z:
                {
                    int ax = e.Key == Key.X ? 0 : (e.Key == Key.Y ? 1 : 2);
                    if (shift) { _mPlane = true; _mAxis = ax; }
                    else { _mPlane = false; _mAxis = (_mAxis == ax && !_mPlane) ? -1 : ax; }
                    ComputeBaselines();
                    UpdateModal(_mLastMouse);
                    return true;
                }
                case Key.Back:
                    if (_mNum.Length > 0) _mNum = _mNum.Substring(0, _mNum.Length - 1);
                    UpdateModal(_mLastMouse);
                    return true;
                case Key.OemPeriod:
                case Key.Decimal:
                    if (!_mNum.Contains(".")) _mNum += ".";
                    UpdateModal(_mLastMouse);
                    return true;
                case Key.OemMinus:
                case Key.Subtract:
                    _mNum = _mNum.StartsWith("-") ? _mNum.Substring(1) : "-" + _mNum;
                    UpdateModal(_mLastMouse);
                    return true;
            }
            if (e.Key >= Key.D0 && e.Key <= Key.D9) { _mNum += (char)('0' + (e.Key - Key.D0)); UpdateModal(_mLastMouse); return true; }
            if (e.Key >= Key.NumPad0 && e.Key <= Key.NumPad9) { _mNum += (char)('0' + (e.Key - Key.NumPad0)); UpdateModal(_mLastMouse); return true; }
            return true;
        }

        private int HitGizmo(Point p)
        {
            if (_gizmoHandles.Count == 0) return -1;
            var hits = new List<GeometryModel3D>();
            VisualTreeHelper.HitTest(_vp, null,
                r =>
                {
                    var m = r as RayMeshGeometry3DHitTestResult;
                    if (m != null)
                    {
                        var gm = m.ModelHit as GeometryModel3D;
                        if (gm != null) hits.Add(gm);
                    }
                    return HitTestResultBehavior.Continue;
                },
                new PointHitTestParameters(p));
            foreach (var gm in hits)
            {
                int ax;
                if (_gizmoHandles.TryGetValue(gm, out ax)) return ax;
            }
            return -1;
        }

        // ---------- Animations ----------

        private readonly Dictionary<string, List<string>> _clipLists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private static void ScanForClips(string dir, int depth, Action<string> add, ref int budget)
        {
            if (depth < 0 || budget <= 0 || !Directory.Exists(dir)) return;
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    string low = f.ToLowerInvariant();
                    if (low.EndsWith(".anim") || low.EndsWith(".anim.dvpl")) { add(f); budget--; }
                }
                foreach (var d in Directory.GetDirectories(dir)) ScanForClips(d, depth - 1, add, ref budget);
            }
            catch (Exception) { }
        }

        private List<string> FindClips(string scenePath)
        {
            string cacheKey = scenePath ?? "";
            List<string> cached;
            if (_clipLists.TryGetValue(cacheKey, out cached)) return cached;

            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = f =>
            {
                string full;
                try { full = System.IO.Path.GetFullPath(f); } catch (Exception) { full = f; }
                if (seen.Add(full)) list.Add(full);
            };

            try
            {
                if (!string.IsNullOrEmpty(scenePath))
                {
                    string full = System.IO.Path.GetFullPath(scenePath);
                    string dir = System.IO.Path.GetDirectoryName(full);

                    // 1) the clips that the scene itself points to (MotionComponent, a path relative to the scene folder; may start with "..")
                    if (_scene != null && dir != null)
                    {
                        foreach (var e in _scene.AllEntities())
                        {
                            var assets = e.FindAssets();
                            string sp = assets != null ? assets.ScenePath : _scene.Path;
                            if (string.IsNullOrEmpty(sp)) continue;
                            if (!string.Equals(System.IO.Path.GetFullPath(sp), full, StringComparison.OrdinalIgnoreCase)) continue;
                            foreach (var kv in e.Components())
                            {
                                if (kv.Key != "MotionComponent") continue;
                                string rel = kv.Value.GetString("motion.filepath");
                                if (string.IsNullOrEmpty(rel)) continue;
                                string p = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                                if (File.Exists(p)) add(p);
                                else if (File.Exists(p + ".dvpl")) add(p + ".dvpl");
                            }
                        }
                    }

                    // 2) every clip below the scene folder
                    int budget = 600;
                    if (dir != null) ScanForClips(dir, 3, add, ref budget);

                    // 3) animation folders next to the scene folder (e.g. ..\Animations)
                    string parent = dir == null ? null : System.IO.Path.GetDirectoryName(dir);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    {
                        try { foreach (var f in Directory.GetFiles(parent)) { string low = f.ToLowerInvariant(); if (low.EndsWith(".anim") || low.EndsWith(".anim.dvpl")) add(f); } }
                        catch (Exception) { }
                        try
                        {
                            foreach (var d in Directory.GetDirectories(parent))
                                if (System.IO.Path.GetFileName(d).ToLowerInvariant().Contains("anim")) ScanForClips(d, 2, add, ref budget);
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            _clipLists[cacheKey] = list;
            return list;
        }

        private string AutoClip(EntityNode e, List<string> available, string scenePath)
        {
            // 1) path from MotionComponent (relative to the scene folder)
            string dir = !string.IsNullOrEmpty(scenePath)
                ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(scenePath)) : null;
            foreach (var kv in e.Components())
            {
                if (kv.Key != "MotionComponent") continue;
                string rel = kv.Value.GetString("motion.filepath");
                if (string.IsNullOrEmpty(rel) || dir == null) continue;
                string full = System.IO.Path.Combine(dir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                if (File.Exists(full)) return full;
                if (File.Exists(full + ".dvpl")) return full + ".dvpl";
            }

            // 2) a file whose name starts with the scene name (prefer loop / idle)
            if (!string.IsNullOrEmpty(scenePath) && available.Count > 0)
            {
                string stem = System.IO.Path.GetFileNameWithoutExtension(scenePath).ToLowerInvariant();
                string best = null;
                foreach (var f in available)
                {
                    string n = System.IO.Path.GetFileName(f).ToLowerInvariant();
                    if (!n.StartsWith(stem)) continue;
                    if (best == null) best = f;
                    if (n.Contains("loop") || n.Contains("idle")) { best = f; break; }
                }
                return best;
            }
            return null;
        }

        private AnimClip LoadClip(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            AnimClip c;
            if (_clipCache.TryGetValue(path, out c)) return c;
            try { c = AnimClip.Load(path); }
            catch (Exception) { c = null; }
            _clipCache[path] = c;
            return c;
        }

        private AnimPlayer GetPlayer(EntityNode e, string scenePath)
        {
            AnimPlayer p;
            if (_players.TryGetValue(e, out p)) return p;

            SkeletonRig rig;
            if (!_rigCache.TryGetValue(e, out rig))
            {
                rig = SkeletonRig.FromEntity(e);
                _rigCache[e] = rig;
            }
            if (rig == null) return null;

            p = new AnimPlayer { Entity = e, Rig = rig };
            double t;
            if (_timeCache.TryGetValue(e, out t)) p.Time = t;

            p.Available.AddRange(FindClips(scenePath));
            string path;
            if (!_clipChoice.TryGetValue(e, out path)) path = AutoClip(e, p.Available, scenePath);
            if (path != null)
            {
                p.Clip = LoadClip(path);
                p.ClipPath = p.Clip != null ? path : null;
            }
            foreach (var kv in e.Components())
            {
                if (kv.Key == "MotionComponent")
                {
                    double rate = GetF(kv.Value, "motion.playbackRate", 1f);
                    if (rate > 0.001) p.Rate = rate;
                }
            }
            _players[e] = p;
            return p;
        }

        // ---------- clone groups, baked node animation, lights ----------

        private static bool IsHiddenByChain(EntityNode e, HashSet<EntityNode> hidden)
        {
            if (hidden.Count == 0) return false;
            for (var n = e; n != null; n = n.Parent)
                if (hidden.Contains(n)) return true;
            return false;
        }

        /// <summary>Selects which clone of a group is shown (solo mode).</summary>
        public void SoloSelect(EntityNode e)
        {
            string key;
            if (!SoloAnimations || e == null || !_soloKeyOf.TryGetValue(e, out key)) return;
            EntityNode cur;
            if (_soloChoice.TryGetValue(key, out cur) && cur == e) return;
            _soloChoice[key] = e;
            Rebuild();
        }

        private NodeAnim GetNodeAnim(Sc2Scene sc, ulong id)
        {
            if (sc == null) return null;
            Dictionary<ulong, NodeAnim> map;
            if (!_nodeAnimCache.TryGetValue(sc, out map))
            {
                map = new Dictionary<ulong, NodeAnim>();
                foreach (var d in sc.DataNodes)
                {
                    if (!string.Equals(d.ClassName, "AnimationData", StringComparison.OrdinalIgnoreCase)) continue;
                    NodeAnim na = null;
                    try { na = NodeAnim.FromArchive(d.Archive); } catch (Exception) { }
                    if (na != null) map[EntityNode.IdToULong(d.Archive.Get("#id"))] = na;
                }
                _nodeAnimCache[sc] = map;
            }
            NodeAnim res;
            return map.TryGetValue(id, out res) ? res : null;
        }

        private void ApplyNodeAnim(EntityNode e, SceneAssets assets)
        {
            KeyedArchive comp = null;
            foreach (var kv in e.Components())
                if (kv.Key == "AnimationComponent") { comp = kv.Value; break; }
            if (comp == null) return;

            var sc = (assets != null && assets.Scene != null) ? assets.Scene : _scene;
            NodeAnim anim = GetNodeAnim(sc, (ulong)comp.GetLong("animation"));
            if (anim == null) return;

            NodePlayer p;
            if (!_nodePlayers.TryGetValue(e, out p))
            {
                p = new NodePlayer { Entity = e, Anim = anim };
                double t;
                if (_nodeTime.TryGetValue(e, out t)) p.Time = t;
                _nodePlayers[e] = p;
            }
            e.AnimOverride = anim.Evaluate((float)p.Time);
        }

        private void UpdateSubtreeTransforms(EntityNode root)
        {
            foreach (var n in root.SelfAndDescendants())
            {
                List<GeometryModel3D> models;
                if (!_entityModels.TryGetValue(n, out models)) continue;
                Matrix3D w = n.ComputeWorldMatrix();
                foreach (var gm in models) gm.Transform = new MatrixTransform3D(w);
            }
        }

        private void RebuildLights()
        {
            var g = new Model3DGroup();
            g.Children.Add(new AmbientLight(_litMode ? Color.FromRgb(0x34, 0x34, 0x38) : Color.FromRgb(0x70, 0x70, 0x70)));

            if (_litMode && _scene != null)
            {
                int count = 0;
                foreach (var e in _scene.AllEntities())
                {
                    if (count >= 8) break;
                    var lc = FindComponent(e, "LightComponent");
                    var light = lc == null ? null : lc.GetArchive("lc.light");
                    if (light == null) continue;

                    int type = light.GetInt("type", 2);
                    double inten = Math.Max(0.0, Math.Min(2.5, GetF(light, "intensity", 1f)));
                    Color baseC = LightColor(e, Colors.White);
                    Color c = Color.FromRgb(
                        (byte)Math.Min(255, baseC.R * inten),
                        (byte)Math.Min(255, baseC.G * inten),
                        (byte)Math.Min(255, baseC.B * inten));
                    Matrix3D wm = e.ComputeWorldMatrix();

                    if (type == 0)
                    {
                        Vector3D dir = wm.Transform(new Vector3D(0, 0, -1));
                        if (dir.Length < 1e-6) dir = new Vector3D(0, 0, -1);
                        dir.Normalize();
                        g.Children.Add(new DirectionalLight(c, dir));
                        count++;
                    }
                    else if (type == 3 || type == 4)
                    {
                        g.Children.Add(new AmbientLight(Color.FromRgb((byte)(c.R / 2), (byte)(c.G / 2), (byte)(c.B / 2))));
                    }
                    else
                    {
                        var pl = new PointLight(c, new Point3D(wm.OffsetX, wm.OffsetY, wm.OffsetZ));
                        pl.Range = Math.Max(1.0, _extent * 3);
                        pl.ConstantAttenuation = 1;
                        pl.LinearAttenuation = 0;
                        pl.QuadraticAttenuation = 0;
                        g.Children.Add(pl);
                        count++;
                    }
                }
                if (count == 0)
                    g.Children.Add(new DirectionalLight(Color.FromRgb(230, 230, 230), new Vector3D(-1, -1, -1)));
            }
            _sceneLights.Content = g;
            UpdateHeadlight();
        }

        public AnimPlayer GetPlayerFor(EntityNode e)
        {
            AnimPlayer p;
            return (e != null && _players.TryGetValue(e, out p)) ? p : null;
        }

        /// <summary>Choose the animation for a skeleton (null = reset).</summary>
        public void SetClip(EntityNode e, string path)
        {
            if (path == null) _clipChoice.Remove(e); else _clipChoice[e] = path;
            _timeCache[e] = 0;
            Rebuild();
        }

        public void SetTime(AnimPlayer p, double t)
        {
            p.Time = t;
            ApplyPlayer(p);
        }

        private void OnAnimTick(object sender, EventArgs ev)
        {
            RenderGpuIfNeeded();
            double now = _animClock.Elapsed.TotalSeconds;
            double dt = now - _lastTickSec;
            _lastTickSec = now;
            if (dt > 0.25) dt = 0.25;
            if (!AnimationPlaying || (_players.Count == 0 && _nodePlayers.Count == 0)) return;

            foreach (var np in _nodePlayers.Values)
            {
                double ndur = np.Anim.Duration;
                np.Time += dt * np.Rate;
                if (ndur > 0.0001 && np.Time >= ndur) np.Time = np.Time % ndur;
                np.Entity.AnimOverride = np.Anim.Evaluate((float)np.Time);
                UpdateSubtreeTransforms(np.Entity);
            }

            foreach (var p in _players.Values)
            {
                if (p.Clip == null || !p.Playing || p.Batches.Count == 0) continue;
                double dur = p.Clip.EffectiveDuration;
                p.Time += dt * p.Rate;
                if (dur > 0.0001 && p.Time >= dur) p.Time = p.Time % dur;
                ApplyPlayer(p);
            }
        }

        public void ApplyPlayer(AnimPlayer p)
        {
            if (p.Clip == null || p.Batches.Count == 0) return;
            Matrix3D[] fin = p.Rig.EvaluateFinal(p.Clip, (float)p.Time);

            foreach (var sb in p.Batches)
            {
                var pg = sb.Pg;
                int n = pg.Positions.Length;
                var outP = new Point3D[n];
                Vector3D[] outN = pg.Normals != null ? new Vector3D[n] : null;
                int[] targets = sb.Targets;

                for (int v = 0; v < n; v++)
                {
                    Point3D rp = pg.Positions[v];
                    Vector3D rn = pg.Normals != null ? pg.Normals[v] : new Vector3D();

                    if (pg.JointIdx != null)
                    {
                        double x = 0, y = 0, z = 0, nx = 0, ny = 0, nz = 0, wsum = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            double w = pg.JointW[v * 4 + k];
                            if (w <= 0) continue;
                            int pi = pg.JointIdx[v * 4 + k];
                            if (pi < 0 || pi >= targets.Length) continue;
                            int j = targets[pi];
                            if (j < 0 || j >= fin.Length) continue;

                            Point3D q = fin[j].Transform(rp);
                            x += w * q.X; y += w * q.Y; z += w * q.Z;
                            if (outN != null)
                            {
                                Vector3D qn = fin[j].Transform(rn);
                                nx += w * qn.X; ny += w * qn.Y; nz += w * qn.Z;
                            }
                            wsum += w;
                        }
                        if (wsum > 1e-6)
                        {
                            outP[v] = new Point3D(x / wsum, y / wsum, z / wsum);
                            if (outN != null) outN[v] = new Vector3D(nx / wsum, ny / wsum, nz / wsum);
                        }
                        else
                        {
                            outP[v] = rp;
                            if (outN != null) outN[v] = rn;
                        }
                    }
                    else
                    {
                        int pi = (int)Math.Round(pg.Zones[v]);
                        int j = (pi >= 0 && pi < targets.Length) ? targets[pi] : -1;
                        if (j >= 0 && j < fin.Length)
                        {
                            outP[v] = fin[j].Transform(rp);
                            if (outN != null) outN[v] = fin[j].Transform(rn);
                        }
                        else
                        {
                            outP[v] = rp;
                            if (outN != null) outN[v] = rn;
                        }
                    }
                }

                if (GpuActive)
                {
                    if (sb.PosF == null || sb.PosF.Length != n * 3) sb.PosF = new float[n * 3];
                    for (int v = 0; v < n; v++) { sb.PosF[v * 3] = (float)outP[v].X; sb.PosF[v * 3 + 1] = (float)outP[v].Y; sb.PosF[v * 3 + 2] = (float)outP[v].Z; }
                    if (outN != null)
                    {
                        if (sb.NrmF == null || sb.NrmF.Length != n * 3) sb.NrmF = new float[n * 3];
                        for (int v = 0; v < n; v++)
                        {
                            outN[v].Normalize();
                            sb.NrmF[v * 3] = (float)outN[v].X; sb.NrmF[v * 3 + 1] = (float)outN[v].Y; sb.NrmF[v * 3 + 2] = (float)outN[v].Z;
                        }
                    }
                    sb.Version++;
                    _gpuDirty = true;
                }
                else
                {
                    sb.Mesh.Positions = new Point3DCollection(outP);
                    if (outN != null)
                    {
                        for (int v = 0; v < n; v++) outN[v].Normalize();
                        sb.Mesh.Normals = new Vector3DCollection(outN);
                    }
                }
            }
        }

        private Point3D _boundsCenter = new Point3D(0, 0, 0);

        // ---------- Object icons ----------

        private static Color ColorFor(EntityNode e)
        {
            switch (e.ClassName)
            {
                case "LandscapeNode": return Color.FromRgb(90, 190, 90);
                default: return Color.FromRgb(120, 160, 220);
            }
        }

        private static string KindOf(EntityNode e)
        {
            bool light = false, camera = false, effect = false, sound = false, slot = false;
            foreach (var kv in e.Components())
            {
                switch (kv.Key)
                {
                    case "LightComponent": light = true; break;
                    case "CameraComponent": camera = true; break;
                    case "ParticleEffectComponent": effect = true; break;
                    case "SoundComponent": sound = true; break;
                    case "NewSlotComponent": slot = true; break;
                }
            }
            if (light) return "light";
            if (camera) return "camera";
            if (effect) return "effect";
            if (sound) return "sound";
            if (slot) return "slot";
            return "node";
        }

        private static KeyedArchive FindComponent(EntityNode e, string type)
        {
            foreach (var kv in e.Components())
                if (kv.Key == type) return kv.Value;
            return null;
        }

        private static Material Glow(Color c)
        {
            var m = new MaterialGroup();
            m.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
            m.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb((byte)(c.R / 2), (byte)(c.G / 2), (byte)(c.B / 2)))));
            m.Freeze();
            return m;
        }

        private static MeshGeometry3D BuildMarker(EntityNode e, double s, double sceneExtent, out Material mat)
        {
            var m = new MeshGeometry3D();
            Point3D p = e.WorldTranslation;
            string kind = KindOf(e);

            switch (kind)
            {
                case "light":
                {
                    var lc = FindComponent(e, "LightComponent");
                    var light = lc == null ? null : lc.GetArchive("lc.light");
                    Color col = Color.FromRgb(255, 220, 90);
                    int type = 2;
                    double radius = 0;
                    if (light != null)
                    {
                        float r = (float)Math.Min(1.0, Math.Max(0.0, GetF(light, "color.r", 1f)));
                        float g = (float)Math.Min(1.0, Math.Max(0.0, GetF(light, "color.g", 0.86f)));
                        float b = (float)Math.Min(1.0, Math.Max(0.0, GetF(light, "color.b", 0.35f)));
                        col = Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
                        type = light.GetInt("type", 2);
                        radius = GetF(light, "radius", 0f);
                    }
                    double rr = s * 1.4;
                    AddOcta(m, p, rr);
                    double t = s * 0.12;
                    double inner = rr * 1.5, outer = rr * 3.2;
                    Vector3D[] dirs =
                    {
                        new Vector3D(1, 0, 0), new Vector3D(-1, 0, 0), new Vector3D(0, 1, 0),
                        new Vector3D(0, -1, 0), new Vector3D(0, 0, 1), new Vector3D(0, 0, -1),
                        new Vector3D(1, 1, 1), new Vector3D(-1, 1, 1), new Vector3D(1, -1, 1), new Vector3D(-1, -1, 1),
                        new Vector3D(1, 1, -1), new Vector3D(-1, 1, -1), new Vector3D(1, -1, -1), new Vector3D(-1, -1, -1)
                    };
                    foreach (var d0 in dirs)
                    {
                        var d = d0; d.Normalize();
                        AddSegment(m, p + d * inner, p + d * outer, t);
                    }
                    if (type == 2 && radius > 0)
                    {
                        double R = Math.Min(radius, Math.Max(sceneExtent * 2, rr * 6));
                        AddRing(m, p, new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), R, 48, t * 0.7);
                        AddRing(m, p, new Vector3D(1, 0, 0), new Vector3D(0, 0, 1), R, 48, t * 0.7);
                        AddRing(m, p, new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), R, 48, t * 0.7);
                    }
                    mat = Glow(col);
                    return Freeze(m);
                }

                case "camera":
                {
                    var cc = FindComponent(e, "CameraComponent");
                    double fov = 60, L = s * 10;
                    Vector3D fwd = new Vector3D(0, 1, 0), up = new Vector3D(0, 0, 1);
                    if (cc != null)
                    {
                        fov = GetF(cc, "cc.fov", 60f);
                        var left = cc.GetFloats("cc.left");
                        var upv = cc.GetFloats("cc.up");
                        if (left != null && upv != null && left.Length >= 3 && upv.Length >= 3)
                        {
                            var lv = new Vector3D(left[0], left[1], left[2]);
                            var uv = new Vector3D(upv[0], upv[1], upv[2]);
                            var f = Vector3D.CrossProduct(lv, uv);
                            if (f.Length > 1e-6) { f.Normalize(); fwd = f; up = uv; }
                        }
                    }
                    if (fov < 5) fov = 5;
                    if (fov > 150) fov = 150;
                    Vector3D right = Vector3D.CrossProduct(fwd, up); right.Normalize();
                    Vector3D up2 = Vector3D.CrossProduct(right, fwd); up2.Normalize();
                    double hh = L * Math.Tan(fov * Math.PI / 360.0) * 0.6, hw = hh * 1.6;
                    Point3D c = p + fwd * L;
                    Point3D[] q =
                    {
                        c - right * hw - up2 * hh, c + right * hw - up2 * hh,
                        c + right * hw + up2 * hh, c - right * hw + up2 * hh
                    };
                    double t = s * 0.15;
                    for (int i = 0; i < 4; i++)
                    {
                        AddSegment(m, p, q[i], t);
                        AddSegment(m, q[i], q[(i + 1) % 4], t);
                    }
                    AddCube(m, p, s * 1.2);
                    mat = Glow(Color.FromRgb(240, 150, 60));
                    return Freeze(m);
                }

                case "effect":
                {
                    double r = s * 1.1, t = s * 0.14;
                    AddOcta(m, p, r);
                    AddSegment(m, p - new Vector3D(r * 2.4, 0, 0), p + new Vector3D(r * 2.4, 0, 0), t);
                    AddSegment(m, p - new Vector3D(0, r * 2.4, 0), p + new Vector3D(0, r * 2.4, 0), t);
                    AddSegment(m, p - new Vector3D(0, 0, r * 2.4), p + new Vector3D(0, 0, r * 2.4), t);
                    mat = Glow(Color.FromRgb(230, 90, 230));
                    return Freeze(m);
                }

                case "sound":
                {
                    double r = s * 0.9, t = s * 0.12;
                    AddOcta(m, p, r);
                    AddRing(m, p, new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), r * 2.2, 24, t);
                    AddRing(m, p, new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), r * 3.4, 24, t);
                    mat = Glow(Color.FromRgb(80, 210, 230));
                    return Freeze(m);
                }

                case "slot":
                {
                    double L = s * 2.4, t = s * 0.15;
                    AddSegment(m, p, p + new Vector3D(L, 0, 0), t);
                    AddSegment(m, p, p + new Vector3D(0, L, 0), t);
                    AddSegment(m, p, p + new Vector3D(0, 0, L), t);
                    AddCube(m, p, s * 0.5);
                    mat = Glow(Color.FromRgb(110, 220, 120));
                    return Freeze(m);
                }

                default:
                {
                    AddCube(m, p, s);
                    mat = new DiffuseMaterial(new SolidColorBrush(ColorFor(e)));
                    return Freeze(m);
                }
            }
        }

        private static MeshGeometry3D Freeze(MeshGeometry3D m)
        {
            m.Freeze();
            return m;
        }

        private static float GetF(KeyedArchive a, string key, float def)
        {
            var v = a.Get(key);
            if (v == null) return def;
            try
            {
                if (v.Value is float) return (float)v.Value;
                if (v.Value is double) return (float)(double)v.Value;
                if (v.Value is string || v.Value is byte[] || v.Value is float[] || v.Value is KeyedArchive) return def;
                return Convert.ToSingle(v.Value);
            }
            catch (Exception) { return def; }
        }

        private static void AddSegment(MeshGeometry3D m, Point3D a, Point3D b, double t)
        {
            Vector3D d = b - a;
            double len = d.Length;
            if (len < 1e-9) return;
            d /= len;
            Vector3D up = Math.Abs(d.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);
            Vector3D u = Vector3D.CrossProduct(d, up); u.Normalize(); u *= t;
            Vector3D v = Vector3D.CrossProduct(d, u); v.Normalize(); v *= t;
            Point3D[] c =
            {
                a - u - v, a + u - v, a + u + v, a - u + v,
                b - u - v, b + u - v, b + u + v, b - u + v
            };
            AddBox(m, c);
        }

        private static void AddRing(MeshGeometry3D m, Point3D c, Vector3D u, Vector3D v, double r, int n, double t)
        {
            Point3D prev = c + u * r;
            for (int i = 1; i <= n; i++)
            {
                double ang = 2 * Math.PI * i / n;
                Point3D cur = c + u * (r * Math.Cos(ang)) + v * (r * Math.Sin(ang));
                AddSegment(m, prev, cur, t);
                prev = cur;
            }
        }

        private static void AddOcta(MeshGeometry3D m, Point3D c, double r)
        {
            Point3D[] v =
            {
                new Point3D(c.X + r, c.Y, c.Z), new Point3D(c.X - r, c.Y, c.Z),
                new Point3D(c.X, c.Y + r, c.Z), new Point3D(c.X, c.Y - r, c.Z),
                new Point3D(c.X, c.Y, c.Z + r), new Point3D(c.X, c.Y, c.Z - r)
            };
            int[][] tris =
            {
                new[] {0, 2, 4}, new[] {2, 1, 4}, new[] {1, 3, 4}, new[] {3, 0, 4},
                new[] {2, 0, 5}, new[] {1, 2, 5}, new[] {3, 1, 5}, new[] {0, 3, 5}
            };
            foreach (var t in tris)
            {
                int b = m.Positions.Count;
                foreach (int i in t) m.Positions.Add(v[i]);
                m.TriangleIndices.Add(b); m.TriangleIndices.Add(b + 1); m.TriangleIndices.Add(b + 2);
            }
        }

        private static MeshGeometry3D BuildMesh(PolygonGroupData pg, double[] thickness, double maxThickness)
        {
            var m = new MeshGeometry3D();
            m.Positions = new Point3DCollection(pg.Positions);
            m.TriangleIndices = new Int32Collection(pg.Triangles);
            if (pg.Normals != null) m.Normals = new Vector3DCollection(pg.Normals);

            if (thickness == null && pg.Uv0 != null)
                m.TextureCoordinates = new PointCollection(pg.Uv0);

            if (thickness != null)
            {
                var uv = new PointCollection(thickness.Length);
                for (int i = 0; i < thickness.Length; i++)
                {
                    double u = thickness[i] / maxThickness;
                    if (u < 0) u = 0;
                    if (u > 1) u = 1;
                    // small margin from the edges so neighbouring pixels are not sampled
                    u = 0.002 + u * 0.996;
                    uv.Add(new Point(u, 0.5));
                }
                m.TextureCoordinates = uv;
            }
            m.Freeze();
            return m;
        }

        private static void AddCube(MeshGeometry3D m, Point3D c, double h)
        {
            Point3D[] v =
            {
                new Point3D(c.X - h, c.Y - h, c.Z - h), new Point3D(c.X + h, c.Y - h, c.Z - h),
                new Point3D(c.X + h, c.Y + h, c.Z - h), new Point3D(c.X - h, c.Y + h, c.Z - h),
                new Point3D(c.X - h, c.Y - h, c.Z + h), new Point3D(c.X + h, c.Y - h, c.Z + h),
                new Point3D(c.X + h, c.Y + h, c.Z + h), new Point3D(c.X - h, c.Y + h, c.Z + h)
            };
            AddBox(m, v);
        }

        private static void AddBox(MeshGeometry3D m, Point3D[] v)
        {
            int[][] faces =
            {
                new[] {0, 3, 2, 1}, new[] {4, 5, 6, 7}, new[] {0, 1, 5, 4},
                new[] {3, 7, 6, 2}, new[] {0, 4, 7, 3}, new[] {1, 2, 6, 5}
            };
            foreach (var f in faces)
            {
                int b = m.Positions.Count;
                foreach (int i in f) m.Positions.Add(v[i]);
                m.TriangleIndices.Add(b); m.TriangleIndices.Add(b + 1); m.TriangleIndices.Add(b + 2);
                m.TriangleIndices.Add(b); m.TriangleIndices.Add(b + 2); m.TriangleIndices.Add(b + 3);
            }
        }

        /// <summary>Grid in the XY plane (Z up) at the bottom of the model.</summary>
        private static GeometryModel3D BuildGrid(double extent, Rect3D bounds)
        {
            double step = 1;
            while (step * 20 < extent) step *= 10;
            while (step > 0.01 && step * 20 > extent * 4) step /= 10;
            int n = 20;
            double half = step * n;
            double t = step * 0.01;
            double z = bounds.IsEmpty ? 0 : bounds.Z;

            var m = new MeshGeometry3D();
            for (int i = -n; i <= n; i++)
            {
                double p = i * step;
                AddQuad(m, new Point3D(p - t, -half, z), new Point3D(p + t, -half, z), new Point3D(p + t, half, z), new Point3D(p - t, half, z));
                AddQuad(m, new Point3D(-half, p - t, z), new Point3D(half, p - t, z), new Point3D(half, p + t, z), new Point3D(-half, p + t, z));
            }
            var mat = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(0x4a, 0x4d, 0x55)));
            return new GeometryModel3D(m, mat) { BackMaterial = mat };
        }

        private static Model3DGroup BuildAxes(double extent)
        {
            double len = Math.Max(0.5, extent * 0.6);
            double t = len * 0.005;
            var g = new Model3DGroup();
            g.Children.Add(AxisBox(new Point3D(0, 0, 0), new Point3D(len, 0, 0), t, Color.FromRgb(220, 60, 60)));   // X
            g.Children.Add(AxisBox(new Point3D(0, 0, 0), new Point3D(0, len, 0), t, Color.FromRgb(60, 200, 60)));   // Y
            g.Children.Add(AxisBox(new Point3D(0, 0, 0), new Point3D(0, 0, len), t, Color.FromRgb(70, 110, 230)));  // Z (up)
            return g;
        }

        private static GeometryModel3D AxisBox(Point3D a, Point3D b, double t, Color col)
        {
            var m = new MeshGeometry3D();
            var min = new Point3D(Math.Min(a.X, b.X) - t, Math.Min(a.Y, b.Y) - t, Math.Min(a.Z, b.Z) - t);
            var max = new Point3D(Math.Max(a.X, b.X) + t, Math.Max(a.Y, b.Y) + t, Math.Max(a.Z, b.Z) + t);
            Point3D[] v =
            {
                new Point3D(min.X, min.Y, min.Z), new Point3D(max.X, min.Y, min.Z),
                new Point3D(max.X, max.Y, min.Z), new Point3D(min.X, max.Y, min.Z),
                new Point3D(min.X, min.Y, max.Z), new Point3D(max.X, min.Y, max.Z),
                new Point3D(max.X, max.Y, max.Z), new Point3D(min.X, max.Y, max.Z)
            };
            AddBox(m, v);
            var mat = new EmissiveMaterial(new SolidColorBrush(col));
            return new GeometryModel3D(m, mat) { BackMaterial = mat };
        }

        private static void AddQuad(MeshGeometry3D m, Point3D a, Point3D b, Point3D c, Point3D d)
        {
            int i = m.Positions.Count;
            m.Positions.Add(a); m.Positions.Add(b); m.Positions.Add(c); m.Positions.Add(d);
            m.TriangleIndices.Add(i); m.TriangleIndices.Add(i + 1); m.TriangleIndices.Add(i + 2);
            m.TriangleIndices.Add(i); m.TriangleIndices.Add(i + 2); m.TriangleIndices.Add(i + 3);
        }

        // ---------- Camera (Z up) ----------

        public void FitToScene()
        {
            _target = _boundsCenter;
            _distance = Math.Max(1, _extent * 1.6);
            _cam.NearPlaneDistance = Math.Max(0.001, _distance * 0.002);
            _cam.FarPlaneDistance = _distance * 200;
            UpdateCamera();
        }

        public void FocusSelected()
        {
            if (_selected == null) return;
            List<GeometryModel3D> list;
            if (_entityModels.TryGetValue(_selected, out list) && list.Count > 0)
            {
                Rect3D r = Rect3D.Empty;
                foreach (var gm in list) r.Union(gm.Bounds);
                if (!r.IsEmpty)
                {
                    _target = new Point3D(r.X + r.SizeX / 2, r.Y + r.SizeY / 2, r.Z + r.SizeZ / 2);
                    double size = Math.Max(0.1, Math.Max(r.SizeX, Math.Max(r.SizeY, r.SizeZ)));
                    _distance = size * 2.2;
                    UpdateCamera();
                    return;
                }
            }
            if (_selected.HasTransform)
            {
                _target = _selected.WorldTranslation;
                UpdateCamera();
            }
        }

        private void UpdateCamera()
        {
            double cp = Math.Cos(_pitch);
            var dir = new Vector3D(cp * Math.Cos(_yaw), cp * Math.Sin(_yaw), Math.Sin(_pitch));
            Point3D pos = _target + dir * _distance;
            var up = new Vector3D(0, 0, 1);

            _cam.Position = pos;
            _cam.LookDirection = -dir;
            _cam.UpDirection = up;
            // planes follow the zoom: close objects are not cut when you zoom in, far parts are not cut either
            _cam.NearPlaneDistance = Math.Max(1e-4, _distance * 0.001);
            _cam.FarPlaneDistance = Math.Max(_distance * 200, _extent * 6);

            _ocam.Position = pos;
            _ocam.LookDirection = -dir;
            _ocam.UpDirection = up;
            _ocam.Width = Math.Max(1e-4, 2 * _distance * Math.Tan(_cam.FieldOfView * Math.PI / 360.0));
            _ocam.NearPlaneDistance = Math.Max(0.001, _cam.NearPlaneDistance);
            _ocam.FarPlaneDistance = _cam.FarPlaneDistance;

            _vp.Camera = _ortho ? (Camera)_ocam : _cam;
            _headlight.Direction = -dir;
            UpdateOverlay();
            _gpuDirty = true;
            if (_needExtrasRefresh) RebuildExtras();
            if (AutoLod && LodFilter >= 0) CheckAutoLod();
        }

        private void SetView(double yaw, double pitch)
        {
            _yaw = yaw;
            _pitch = pitch;
            _ortho = true;
            UpdateCamera();
        }

        /// <summary>Blender-style numpad views. Returns true if the key was handled.</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (_modal != ModalKind.None) return HandleModalKey(e);

            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.None && _selected != null && _selected.HasTransform)
            {
                if (e.Key == Key.G) return StartModal(ModalKind.Move, false, -1);
                if (e.Key == Key.R) return StartModal(ModalKind.Rotate, false, -1);
                if (e.Key == Key.S) return StartModal(ModalKind.Scale, false, -1);
            }

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            const double step = 15.0 * Math.PI / 180.0;
            const double top = 1.5607;
            switch (e.Key)
            {
                case Key.NumPad1: SetView(ctrl ? Math.PI / 2 : -Math.PI / 2, 0); return true;   // front / back
                case Key.NumPad3: SetView(ctrl ? Math.PI : 0, 0); return true;                  // right / left
                case Key.NumPad7: SetView(-Math.PI / 2, ctrl ? -top : top); return true;        // top / bottom
                case Key.NumPad4: _yaw += step; _ortho = false; UpdateCamera(); return true;
                case Key.NumPad6: _yaw -= step; _ortho = false; UpdateCamera(); return true;
                case Key.NumPad8: _pitch = Math.Min(top, _pitch + step); _ortho = false; UpdateCamera(); return true;
                case Key.NumPad2: _pitch = Math.Max(-top, _pitch - step); _ortho = false; UpdateCamera(); return true;
                case Key.NumPad5: _ortho = !_ortho; UpdateCamera(); return true;
                case Key.Decimal: FocusSelected(); return true;
                case Key.Home: FitToScene(); return true;
            }
            return false;
        }

        // ---------- Icons over the 3D view ----------

        private bool ProjectToScreen(Point3D p, out Point screen)
        {
            screen = new Point();
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 2) return false;

            Vector3D f = _cam.LookDirection; f.Normalize();
            Vector3D right = Vector3D.CrossProduct(f, _cam.UpDirection); right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, f);

            Vector3D v = p - _cam.Position;
            if (_ortho)
            {
                double ox = Vector3D.DotProduct(v, right) / (_ocam.Width / 2);
                double oy = Vector3D.DotProduct(v, up) / (_ocam.Width / 2);
                screen = new Point(w / 2 + ox * (w / 2), h / 2 - oy * (w / 2));
                return Vector3D.DotProduct(v, f) > 0;
            }
            double z = Vector3D.DotProduct(v, f);
            if (z <= _cam.NearPlaneDistance) return false;

            double tanHalf = Math.Tan(_cam.FieldOfView * Math.PI / 360.0);
            double x = Vector3D.DotProduct(v, right) / (z * tanHalf);
            double y = Vector3D.DotProduct(v, up) / (z * tanHalf);
            screen = new Point(w / 2 + x * (w / 2), h / 2 - y * (w / 2));
            return true;
        }

        private void UpdateOverlay()
        {
            if (_icons.Count == 0) return;
            foreach (var it in _icons)
            {
                Point sp;
                if (ProjectToScreen(it.Pos, out sp) && sp.X > -20 && sp.Y > -20 && sp.X < ActualWidth + 20 && sp.Y < ActualHeight + 20)
                {
                    Canvas.SetLeft(it.El, sp.X - it.El.Width / 2);
                    Canvas.SetTop(it.El, sp.Y - it.El.Height / 2);
                    it.El.Visibility = Visibility.Visible;
                }
                else
                {
                    it.El.Visibility = Visibility.Collapsed;
                }
            }
        }

        private static string GlyphOf(string kind)
        {
            switch (kind)
            {
                case "light": return "💡";
                case "camera": return "🎥";
                case "effect": return "✨";
                case "sound": return "🔊";
                case "slot": return "📍";
                default: return "•";
            }
        }

        private static Color KindColor(string kind)
        {
            switch (kind)
            {
                case "light": return Color.FromRgb(255, 210, 70);
                case "camera": return Color.FromRgb(240, 150, 60);
                case "effect": return Color.FromRgb(230, 90, 230);
                case "sound": return Color.FromRgb(80, 210, 230);
                case "slot": return Color.FromRgb(110, 220, 120);
                default: return Color.FromRgb(150, 150, 150);
            }
        }

        private static Color LightColor(EntityNode e, Color def)
        {
            var lc = FindComponent(e, "LightComponent");
            var light = lc == null ? null : lc.GetArchive("lc.light");
            if (light == null) return def;
            double r = Math.Min(1.0, Math.Max(0.0, GetF(light, "color.r", 1f)));
            double g = Math.Min(1.0, Math.Max(0.0, GetF(light, "color.g", 0.86f)));
            double b = Math.Min(1.0, Math.Max(0.0, GetF(light, "color.b", 0.35f)));
            return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }

        private void StyleIcon(IconItem it, bool selected)
        {
            Color c = KindColor(it.Kind);
            if (it.Kind == "light") c = LightColor(it.Entity, c);
            it.El.BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(255, 170, 0) : c);
            it.El.BorderThickness = new Thickness(selected ? 3 : 1.5);
            it.El.Background = new SolidColorBrush(selected ? Color.FromArgb(0xE0, 60, 40, 0) : Color.FromArgb(0xB0, 20, 22, 26));
        }

        private IconItem MakeIcon(EntityNode e, string kind, Point3D pos)
        {
            var it = new IconItem { Entity = e, Pos = pos, Kind = kind };
            var tb = new TextBlock
            {
                Text = GlyphOf(kind),
                FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            it.El = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Child = tb,
                Cursor = Cursors.Hand,
                ToolTip = (string.IsNullOrEmpty(e.Name) ? "(unnamed)" : e.Name) + "  [" + kind + "]"
            };
            StyleIcon(it, e == _selected);

            it.El.MouseDown += (s, ev) => { if (ev.ChangedButton == MouseButton.Left) ev.Handled = true; };
            it.El.MouseUp += (s, ev) =>
            {
                if (ev.ChangedButton != MouseButton.Left) return;
                ev.Handled = true;
                if (EntityPicked != null) EntityPicked(e);
            };
            return it;
        }

        // ---------- Mouse ----------

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_modal != ModalKind.None)
            {
                if (e.ChangedButton == MouseButton.Left) { FinishModal(true); _suppressPick = true; }
                else if (e.ChangedButton == MouseButton.Right) FinishModal(false);
                e.Handled = true;
                return;
            }
            if (e.ChangedButton == MouseButton.Left && ToolMode > 0 && _selected != null && _selected.HasTransform)
            {
                int axis = HitGizmo(e.GetPosition(_vp));
                if (axis >= 0)
                {
                    StartModal(ToolMode == 1 ? ModalKind.Move : (ToolMode == 2 ? ModalKind.Rotate : ModalKind.Scale), true, axis);
                    e.Handled = true;
                    return;
                }
            }

            Focus();
            _last = e.GetPosition(this);
            _downPos = _last;
            _moved = false;
            var mods = Keyboard.Modifiers;

            if (e.ChangedButton == MouseButton.Middle)
            {
                if (BlenderNavigation)
                {
                    if ((mods & ModifierKeys.Shift) != 0) _panning = true;
                    else if ((mods & ModifierKeys.Control) != 0) _zooming = true;
                    else _rotating = true;
                }
                else _panning = true;
            }
            else if (e.ChangedButton == MouseButton.Right && !BlenderNavigation)
            {
                _rotating = true;
            }
            CaptureMouse();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_modal != ModalKind.None && _modalFromGizmo && e.ChangedButton == MouseButton.Left)
            {
                FinishModal(true);
                _suppressPick = true;
                return;
            }
            if (_suppressPick && e.ChangedButton == MouseButton.Left)
            {
                _suppressPick = false;
                if (!_rotating && !_panning && !_zooming && IsMouseCaptured) ReleaseMouseCapture();
                return;
            }
            if (e.ChangedButton == MouseButton.Left && !_moved)
                Pick(e.GetPosition(_vp));

            if (e.ChangedButton == MouseButton.Middle) { _rotating = false; _panning = false; _zooming = false; }
            else if (e.ChangedButton == MouseButton.Right) _rotating = false;
            if (!_rotating && !_panning && !_zooming) ReleaseMouseCapture();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_modal != ModalKind.None) { UpdateModal(e.GetPosition(this)); return; }

            Point p = e.GetPosition(this);
            if (Math.Abs(p.X - _downPos.X) > 3 || Math.Abs(p.Y - _downPos.Y) > 3) _moved = true;
            if (!_rotating && !_panning && !_zooming) return;

            double dx = p.X - _last.X, dy = p.Y - _last.Y;
            _last = p;

            if (_rotating)
            {
                _ortho = false;
                _yaw -= dx * 0.01;
                _pitch += dy * 0.01;
                double lim = Math.PI / 2 - 0.01;
                _pitch = Math.Max(-lim, Math.Min(lim, _pitch));
            }
            else if (_zooming)
            {
                _distance *= Math.Exp(dy * 0.01);
                _distance = Math.Max(0.0005, _distance);
            }
            else
            {
                Vector3D look = _cam.LookDirection; look.Normalize();
                Vector3D right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1)); right.Normalize();
                Vector3D up = Vector3D.CrossProduct(right, look);
                double k = _distance * 0.0015;
                _target = _target - right * (dx * k) + up * (dy * k);
            }
            UpdateCamera();
        }

        private void OnMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _distance *= e.Delta > 0 ? 0.88 : 1.0 / 0.88;
            _distance = Math.Max(0.0005, _distance);
            UpdateCamera();
        }

        private void Pick(Point p)
        {
            if (GpuActive) { PickGpu(p); return; }
            EntityNode hit = null;
            bool done = false;
            VisualTreeHelper.HitTest(_vp, null,
                r =>
                {
                    var m = r as RayMeshGeometry3DHitTestResult;
                    if (m == null) return HitTestResultBehavior.Continue;
                    var gm = m.ModelHit as GeometryModel3D;
                    EntityNode ent;
                    if (gm != null && _map.TryGetValue(gm, out ent)) { hit = ent; done = true; return HitTestResultBehavior.Stop; }
                    return HitTestResultBehavior.Continue;
                },
                new PointHitTestParameters(p));
            if (EntityPicked != null) EntityPicked(done ? hit : null);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace ResourceEditor.D3D
{
    /// <summary>
    /// Offscreen Direct3D 11 renderer: PBR, sun shadow map (PCF), alpha test / blend, MSAA, fog.
    /// The result is copied into the WPF bitmap that the editor shows.
    /// </summary>
    public sealed class D3DRenderer : IGpuRenderer
    {
        private ID3D11Device _dev;
        private ID3D11DeviceContext _ctx;
        private ID3D11VertexShader _vs, _vsShadow;
        private ID3D11PixelShader _ps, _psShadow;
        private ID3D11InputLayout _layout;
        private ID3D11Buffer _cbFrame, _cbObject;
        private ID3D11SamplerState _samp, _sampShadow;
        private ID3D11RasterizerState _rast;
        private ID3D11DepthStencilState _dsOn, _dsNoWrite;
        private ID3D11BlendState _blendOff, _blendAlpha;

        private int _w, _h, _msaa, _aniso = -1;
        private ID3D11Texture2D _rtMs, _rtResolve, _staging, _depth;
        private ID3D11RenderTargetView _rtv;
        private ID3D11DepthStencilView _dsv;

        private int _shadowSize;
        private ID3D11Texture2D _shadowTex;
        private ID3D11DepthStencilView _shadowDsv;
        private ID3D11ShaderResourceView _shadowSrv;

        private sealed class MeshGpu
        {
            public ID3D11Buffer Vb, Ib;
            public int IndexCount, VertexCount, Version;
        }

        private readonly Dictionary<object, MeshGpu> _meshes = new Dictionary<object, MeshGpu>();
        private readonly Dictionary<string, ID3D11ShaderResourceView> _textures = new Dictionary<string, ID3D11ShaderResourceView>();
        private int _lastRevision = -1;
        private ID3D11ShaderResourceView _white;

        // ---------- init ----------

        public bool Initialize(out string error)
        {
            error = null;
            try
            {
                FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
                var hr = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _dev, out FeatureLevel fl, out _ctx);
                if (hr.Failure || _dev == null) { error = "Could not create a Direct3D 11 device (HRESULT " + hr.Code.ToString("X") + ")."; return false; }

                Blob vsBlob, psBlob, vsSBlob, psSBlob, err;
                if (!CompileOk(Compiler.Compile(Shaders.Source, "VSMain", "pbr", "vs_5_0", out vsBlob, out err), err, out error)) return false;
                if (!CompileOk(Compiler.Compile(Shaders.Source, "PSMain", "pbr", "ps_5_0", out psBlob, out err), err, out error)) return false;
                if (!CompileOk(Compiler.Compile(Shaders.Source, "VSShadow", "pbr", "vs_5_0", out vsSBlob, out err), err, out error)) return false;
                if (!CompileOk(Compiler.Compile(Shaders.Source, "PSShadow", "pbr", "ps_5_0", out psSBlob, out err), err, out error)) return false;

                byte[] vsBytes = vsBlob.AsBytes();
                _vs = _dev.CreateVertexShader(vsBytes);
                _ps = _dev.CreatePixelShader(psBlob.AsBytes());
                _vsShadow = _dev.CreateVertexShader(vsSBlob.AsBytes());
                _psShadow = _dev.CreatePixelShader(psSBlob.AsBytes());

                var elements = new[]
                {
                    new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                    new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                    new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 24, 0)
                };
                _layout = _dev.CreateInputLayout(elements, vsBytes);

                _cbFrame = _dev.CreateBuffer(new BufferDescription(164 * 4, BindFlags.ConstantBuffer, ResourceUsage.Default));
                _cbObject = _dev.CreateBuffer(new BufferDescription(44 * 4, BindFlags.ConstantBuffer, ResourceUsage.Default));

                _rast = _dev.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid));
                _dsOn = _dev.CreateDepthStencilState(DepthStencilDescription.Default);
                _dsNoWrite = _dev.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual));
                _blendOff = _dev.CreateBlendState(BlendDescription.Opaque);
                _blendAlpha = _dev.CreateBlendState(BlendDescription.NonPremultiplied);

                _sampShadow = _dev.CreateSamplerState(new SamplerDescription
                {
                    Filter = Filter.ComparisonMinMagLinearMipPoint,
                    AddressU = TextureAddressMode.Border,
                    AddressV = TextureAddressMode.Border,
                    AddressW = TextureAddressMode.Border,
                    BorderColor = new Color4(1f, 1f, 1f, 1f),
                    ComparisonFunc = ComparisonFunction.LessEqual,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue
                });

                _white = CreateTexture(new byte[] { 255, 255, 255, 255 }, 1, 1, false);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private static bool CompileOk(SharpGen.Runtime.Result r, Blob err, out string error)
        {
            error = null;
            if (r.Success) return true;
            error = "Shader compile error: " + (err != null ? err.AsString() : r.Code.ToString("X"));
            return false;
        }

        private void EnsureSampler(int anisotropy)
        {
            if (_samp != null && _aniso == anisotropy) return;
            _samp?.Dispose();
            var d = new SamplerDescription
            {
                Filter = anisotropy > 1 ? Filter.Anisotropic : Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Wrap,
                MaxAnisotropy = (uint)Math.Max(1, anisotropy),
                ComparisonFunc = ComparisonFunction.Never,
                MinLOD = 0,
                MaxLOD = float.MaxValue
            };
            _samp = _dev.CreateSamplerState(d);
            _aniso = anisotropy;
        }

        // ---------- targets ----------

        public void Resize(int width, int height)
        {
            _w = Math.Max(2, width);
            _h = Math.Max(2, height);
            DisposeTargets();
        }

        private void DisposeTargets()
        {
            _rtv?.Dispose(); _dsv?.Dispose();
            _rtMs?.Dispose(); _rtResolve?.Dispose(); _staging?.Dispose(); _depth?.Dispose();
            _rtv = null; _dsv = null; _rtMs = null; _rtResolve = null; _staging = null; _depth = null;
        }

        private void EnsureTargets(int msaaWanted)
        {
            int msaa = 1;
            foreach (int c in new[] { 8, 4, 2 })
                if (c <= msaaWanted && _dev.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, (uint)c) > 0) { msaa = c; break; }

            if (_rtMs != null && _msaa == msaa) return;
            DisposeTargets();
            _msaa = msaa;

            _rtMs = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_w, Height = (uint)_h, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription((uint)msaa, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget
            });
            _depth = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_w, Height = (uint)_h, MipLevels = 1, ArraySize = 1,
                Format = Format.D32_Float,
                SampleDescription = new SampleDescription((uint)msaa, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil
            });
            _rtResolve = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_w, Height = (uint)_h, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.None
            });
            _staging = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_w, Height = (uint)_h, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });
            _rtv = _dev.CreateRenderTargetView(_rtMs);
            _dsv = _dev.CreateDepthStencilView(_depth);
        }

        private void EnsureShadow(int size)
        {
            if (size <= 0) return;
            if (_shadowTex != null && _shadowSize == size) return;
            _shadowDsv?.Dispose(); _shadowSrv?.Dispose(); _shadowTex?.Dispose();
            _shadowSize = size;
            _shadowTex = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)size, Height = (uint)size, MipLevels = 1, ArraySize = 1,
                Format = Format.R32_Typeless,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource
            });
            _shadowDsv = _dev.CreateDepthStencilView(_shadowTex, new DepthStencilViewDescription
            {
                Format = Format.D32_Float,
                ViewDimension = DepthStencilViewDimension.Texture2D
            });
            _shadowSrv = _dev.CreateShaderResourceView(_shadowTex, new ShaderResourceViewDescription
            {
                Format = Format.R32_Float,
                ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView { MipLevels = 1, MostDetailedMip = 0 }
            });
        }

        // ---------- textures ----------

        private ID3D11ShaderResourceView CreateTexture(byte[] bgra, int w, int h, bool srgb)
        {
            return CreateTexture(bgra, w, h, srgb, 0);
        }

        private ID3D11ShaderResourceView CreateTexture(byte[] bgra, int w, int h, bool srgb, int skip)
        {
            // mip chain (box filter)
            var levels = new List<byte[]>();
            var sizes = new List<int[]>();
            byte[] cur = bgra;
            int cw = w, ch = h;
            while (true)
            {
                levels.Add(cur);
                sizes.Add(new[] { cw, ch });
                if (cw == 1 && ch == 1) break;
                int nw = Math.Max(1, cw / 2), nh = Math.Max(1, ch / 2);
                var next = new byte[nw * nh * 4];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int x0 = Math.Min(cw - 1, x * 2), x1 = Math.Min(cw - 1, x * 2 + 1);
                            int y0 = Math.Min(ch - 1, y * 2), y1 = Math.Min(ch - 1, y * 2 + 1);
                            int s = cur[(y0 * cw + x0) * 4 + c] + cur[(y0 * cw + x1) * 4 + c] + cur[(y1 * cw + x0) * 4 + c] + cur[(y1 * cw + x1) * 4 + c];
                            next[(y * nw + x) * 4 + c] = (byte)((s + 2) / 4);
                        }
                cur = next; cw = nw; ch = nh;
            }

            int first = Math.Min(skip, levels.Count - 1);
            int count = levels.Count - first;
            var handles = new GCHandle[count];
            var data = new SubresourceData[count];
            try
            {
                for (int i = 0; i < count; i++)
                {
                    handles[i] = GCHandle.Alloc(levels[first + i], GCHandleType.Pinned);
                    data[i] = new SubresourceData(handles[i].AddrOfPinnedObject(), (uint)(sizes[first + i][0] * 4));
                }
                var tex = _dev.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)sizes[first][0], Height = (uint)sizes[first][1], MipLevels = (uint)count, ArraySize = 1,
                    Format = srgb ? Format.B8G8R8A8_UNorm_SRgb : Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource
                }, data);
                var srv = _dev.CreateShaderResourceView(tex);
                tex.Dispose();
                return srv;
            }
            finally
            {
                for (int i = 0; i < count; i++) if (handles[i].IsAllocated) handles[i].Free();
            }
        }

        private ID3D11ShaderResourceView GetTexture(GpuTexture t, int skip)
        {
            if (t == null || t.Bgra == null) return null;
            string key = t.Key + "|" + skip;
            ID3D11ShaderResourceView srv;
            if (_textures.TryGetValue(key, out srv)) return srv;
            try { srv = CreateTexture(t.Bgra, t.Width, t.Height, t.Srgb, skip); }
            catch (Exception) { srv = null; }
            _textures[key] = srv;
            return srv;
        }

        // ---------- meshes ----------

        private MeshGpu GetMesh(GpuMesh m)
        {
            int n = m.Pos.Length / 3;
            MeshGpu g;
            bool exists = _meshes.TryGetValue(m.Id, out g);
            if (exists && g.VertexCount == n && g.IndexCount == m.Idx.Length)
            {
                if (m.Dynamic && g.Version != m.Version)
                {
                    _ctx.UpdateSubresource(Interleave(m, n), g.Vb);
                    g.Version = m.Version;
                }
                return g;
            }
            if (exists) { g.Vb.Dispose(); g.Ib.Dispose(); }

            g = new MeshGpu { VertexCount = n, IndexCount = m.Idx.Length, Version = m.Version };
            g.Vb = _dev.CreateBuffer(Interleave(m, n), BindFlags.VertexBuffer);
            g.Ib = _dev.CreateBuffer(m.Idx, BindFlags.IndexBuffer);
            _meshes[m.Id] = g;
            return g;
        }

        private static float[] Interleave(GpuMesh m, int n)
        {
            var v = new float[n * 8];
            float[] nrm = m.Nrm;
            if (nrm == null || nrm.Length != n * 3) nrm = SmoothNormals(m, n);
            for (int i = 0; i < n; i++)
            {
                v[i * 8] = m.Pos[i * 3]; v[i * 8 + 1] = m.Pos[i * 3 + 1]; v[i * 8 + 2] = m.Pos[i * 3 + 2];
                v[i * 8 + 3] = nrm[i * 3]; v[i * 8 + 4] = nrm[i * 3 + 1]; v[i * 8 + 5] = nrm[i * 3 + 2];
                if (m.Uv != null && m.Uv.Length == n * 2) { v[i * 8 + 6] = m.Uv[i * 2]; v[i * 8 + 7] = m.Uv[i * 2 + 1]; }
            }
            return v;
        }

        private static float[] SmoothNormals(GpuMesh m, int n)
        {
            var r = new float[n * 3];
            for (int t = 0; t + 2 < m.Idx.Length; t += 3)
            {
                int a = m.Idx[t], b = m.Idx[t + 1], c = m.Idx[t + 2];
                float ux = m.Pos[b * 3] - m.Pos[a * 3], uy = m.Pos[b * 3 + 1] - m.Pos[a * 3 + 1], uz = m.Pos[b * 3 + 2] - m.Pos[a * 3 + 2];
                float vx = m.Pos[c * 3] - m.Pos[a * 3], vy = m.Pos[c * 3 + 1] - m.Pos[a * 3 + 1], vz = m.Pos[c * 3 + 2] - m.Pos[a * 3 + 2];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                foreach (int i in new[] { a, b, c }) { r[i * 3] += nx; r[i * 3 + 1] += ny; r[i * 3 + 2] += nz; }
            }
            for (int i = 0; i < n; i++)
            {
                float l = (float)Math.Sqrt(r[i * 3] * r[i * 3] + r[i * 3 + 1] * r[i * 3 + 1] + r[i * 3 + 2] * r[i * 3 + 2]);
                if (l < 1e-9f) { r[i * 3 + 2] = 1; continue; }
                r[i * 3] /= l; r[i * 3 + 1] /= l; r[i * 3 + 2] /= l;
            }
            return r;
        }

        // ---------- frame ----------

        public bool Render(GpuScene scene, GpuCamera cam, GpuQuality q, IntPtr dest, int stride, out string error)
        {
            error = null;
            try
            {
                if (_w < 2 || _h < 2) { error = "no size"; return false; }
                EnsureTargets(q.Msaa);
                EnsureSampler(q.Anisotropy);

                if (scene.Revision != _lastRevision) { _lastRevision = scene.Revision; PruneMeshes(scene); }

                // ---- camera ----
                float aspect = _w / (float)_h;
                float[] view = D3DMath.LookAtRH(cam.Pos, new[] { cam.Pos[0] + cam.Look[0], cam.Pos[1] + cam.Look[1], cam.Pos[2] + cam.Look[2] }, cam.Up);
                float near = Math.Max(1e-5f, cam.Near), far = Math.Max(near * 10, cam.Far);
                float[] proj = cam.Ortho
                    ? D3DMath.OrthoRH(cam.OrthoWidth, cam.OrthoWidth / aspect, -far, far)
                    : D3DMath.PerspectiveRH(cam.FovDeg, aspect, near, far);
                float[] viewProj = D3DMath.Mul(view, proj);

                // ---- lights ----
                float[] sunDir = Norm(0.45f, -0.55f, 0.70f);
                float[] sunColor = { 3.0f, 2.9f, 2.7f };
                float[] sky = { 0.50f, 0.60f, 0.78f }, ground = { 0.26f, 0.24f, 0.22f };
                var extra = new List<GpuLight>();
                bool haveSun = true;
                if (scene.UseSceneLights)
                {
                    haveSun = false;
                    sky = new[] { 0.25f, 0.27f, 0.30f }; ground = new[] { 0.12f, 0.11f, 0.10f };
                    foreach (var l in scene.Lights)
                    {
                        if (l.Type == 0 && !haveSun)
                        {
                            sunDir = Norm(-l.Dir[0], -l.Dir[1], -l.Dir[2]);
                            sunColor = new[] { l.Color[0] * l.Intensity, l.Color[1] * l.Intensity, l.Color[2] * l.Intensity };
                            haveSun = true;
                        }
                        else if (l.Type == 3 || l.Type == 4)
                        {
                            for (int i = 0; i < 3; i++) { sky[i] += l.Color[i] * l.Intensity * 0.5f; ground[i] += l.Color[i] * l.Intensity * 0.25f; }
                        }
                        else if (extra.Count < 8) extra.Add(l);
                    }
                    if (!haveSun) sunColor = new float[] { 0, 0, 0 };
                }

                // ---- sun shadow map ----
                float[] bmin = scene.BoundsMin, bmax = scene.BoundsMax;
                float[] center = { (bmin[0] + bmax[0]) / 2, (bmin[1] + bmax[1]) / 2, (bmin[2] + bmax[2]) / 2 };
                float radius = Math.Max(1f, (float)Math.Sqrt(Sq(bmax[0] - bmin[0]) + Sq(bmax[1] - bmin[1]) + Sq(bmax[2] - bmin[2])) / 2);
                float[] lightPos = { center[0] + sunDir[0] * radius * 3, center[1] + sunDir[1] * radius * 3, center[2] + sunDir[2] * radius * 3 };
                float[] lightView = D3DMath.LookAtRH(lightPos, center, new float[] { 0, 0, 1 });
                float[] lightProj = D3DMath.OrthoRH(radius * 2, radius * 2, 0.1f, radius * 6);
                float[] lightViewProj = D3DMath.Mul(lightView, lightProj);

                bool shadows = q.ShadowSize > 0 && haveSun && sunColor[0] + sunColor[1] + sunColor[2] > 0.001f;
                if (shadows) EnsureShadow(q.ShadowSize);

                var frame = new float[164];
                Array.Copy(viewProj, 0, frame, 0, 16);
                Array.Copy(lightViewProj, 0, frame, 16, 16);
                SetV4(frame, 32, cam.Pos[0], cam.Pos[1], cam.Pos[2], 1);
                SetV4(frame, 36, sunDir[0], sunDir[1], sunDir[2], radius * 0.0012f);
                SetV4(frame, 40, sunColor[0], sunColor[1], sunColor[2], shadows ? 1f : 0f);
                SetV4(frame, 44, sky[0], sky[1], sky[2], 1f);
                SetV4(frame, 48, ground[0], ground[1], ground[2], 1f);
                float fogDensity = q.FogQuality == 0 ? 0f : q.FogDensity / Math.Max(1f, radius * 0.05f) * (q.FogQuality == 1 ? 0.6f : 1.2f);
                SetV4(frame, 52, 0.17f, 0.18f, 0.20f, fogDensity);
                SetV4(frame, 56, q.ModelQuality, shadows ? q.ShadowSize : 1, q.ModelQuality >= 2 ? 1f : 0f, q.DebugView);
                for (int i = 0; i < extra.Count; i++)
                {
                    var l = extra[i];
                    SetV4(frame, 60 + i * 4, l.Pos[0], l.Pos[1], l.Pos[2], l.Radius);
                    SetV4(frame, 92 + i * 4, l.Color[0] * l.Intensity, l.Color[1] * l.Intensity, l.Color[2] * l.Intensity, l.Type);
                    SetV4(frame, 124 + i * 4, l.Dir[0], l.Dir[1], l.Dir[2], l.Falloff);
                }
                SetV4(frame, 156, extra.Count, 0, 0, 0);
                SetV4(frame, 160, q.TwoChannel, 0, 0, 0);
                _ctx.UpdateSubresource(frame, _cbFrame);

                // ---- sort ----
                var opaque = new List<GpuDraw>();
                var blended = new List<GpuDraw>();
                foreach (var d in scene.Draws)
                {
                    if (d.Mesh == null || d.Mesh.Pos == null || d.Mesh.Idx == null || d.Mesh.Idx.Length == 0) continue;
                    var m = d.Material ?? new GpuMaterial();
                    if (m.AlphaBlend && !m.AlphaTest && !m.Unlit) blended.Add(d); else opaque.Add(d);
                }
                blended.Sort((a, b) => Dist2(b, cam).CompareTo(Dist2(a, cam)));

                _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _ctx.IASetInputLayout(_layout);
                _ctx.RSSetState(_rast);
                _ctx.VSSetConstantBuffer(0, _cbFrame);
                _ctx.PSSetConstantBuffer(0, _cbFrame);
                _ctx.VSSetConstantBuffer(1, _cbObject);
                _ctx.PSSetConstantBuffer(1, _cbObject);
                _ctx.PSSetSampler(0, _samp);
                _ctx.PSSetSampler(1, _sampShadow);

                // ---- shadow pass ----
                if (shadows)
                {
                    _ctx.PSSetShaderResource(4, null);
                    ID3D11RenderTargetView none = null;
                    _ctx.OMSetRenderTargets(none, _shadowDsv);
                    _ctx.ClearDepthStencilView(_shadowDsv, DepthStencilClearFlags.Depth, 1f, 0);
                    _ctx.RSSetViewport(0, 0, _shadowSize, _shadowSize);
                    _ctx.OMSetDepthStencilState(_dsOn);
                    _ctx.OMSetBlendState(_blendOff);
                    _ctx.VSSetShader(_vsShadow);
                    _ctx.PSSetShader(_psShadow);
                    foreach (var d in opaque) DrawOne(d, q, true);
                }

                // ---- main pass ----
                _ctx.OMSetRenderTargets(_rtv, _dsv);
                _ctx.RSSetViewport(0, 0, _w, _h);
                _ctx.ClearRenderTargetView(_rtv, new Color4(0.169f, 0.176f, 0.192f, 1f));
                _ctx.ClearDepthStencilView(_dsv, DepthStencilClearFlags.Depth, 1f, 0);
                _ctx.VSSetShader(_vs);
                _ctx.PSSetShader(_ps);
                _ctx.PSSetShaderResource(4, shadows ? _shadowSrv : null);
                _ctx.OMSetDepthStencilState(_dsOn);
                _ctx.OMSetBlendState(_blendOff);
                foreach (var d in opaque) DrawOne(d, q, false);

                _ctx.OMSetDepthStencilState(_dsNoWrite);
                _ctx.OMSetBlendState(_blendAlpha);
                foreach (var d in blended) DrawOne(d, q, false);

                // ---- resolve and read back ----
                if (_msaa > 1) _ctx.ResolveSubresource(_rtResolve, 0, _rtMs, 0, Format.B8G8R8A8_UNorm);
                else _ctx.CopyResource(_rtResolve, _rtMs);
                _ctx.CopyResource(_staging, _rtResolve);

                var map = _ctx.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try { CopyRows(map.DataPointer, (int)map.RowPitch, dest, stride); }
                finally { _ctx.Unmap(_staging, 0); }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private unsafe void CopyRows(IntPtr src, int srcPitch, IntPtr dst, int dstStride)
        {
            byte* s = (byte*)src;
            byte* d = (byte*)dst;
            for (int y = 0; y < _h; y++)
            {
                uint* sp = (uint*)(s + (long)y * srcPitch);
                uint* dp = (uint*)(d + (long)y * dstStride);
                for (int x = 0; x < _w; x++) dp[x] = sp[x] | 0xFF000000u;
            }
        }

        private void DrawOne(GpuDraw d, GpuQuality q, bool shadowPass)
        {
            var m = d.Material ?? new GpuMaterial();
            var mesh = GetMesh(d.Mesh);

            var tBc = m.Unlit ? m.Gradient : m.BaseColor;
            var bc = GetTexture(tBc, m.Unlit ? 0 : q.TextureSkip);
            ID3D11ShaderResourceView nm = null, rm = null, ms = null;
            if (!shadowPass && !m.Unlit)
            {
                if (m.ShadingModel == 1 ? q.ModelQuality >= 1 : q.ModelQuality >= 2) nm = GetTexture(m.Normal, q.TextureSkip);
                if (q.ModelQuality >= 1) { rm = GetTexture(m.RM, q.TextureSkip); ms = GetTexture(m.Misc, q.TextureSkip); }
            }

            float flags = 0;
            if (bc != null) flags += 1;
            if (nm != null) flags += 2;
            if (rm != null) flags += 4;
            if (ms != null) flags += 8;
            if (m.AlphaTest) flags += 16;
            if (m.Unlit) flags += 32;
            if (d.Selected) flags += 64;
            if (m.AlphaBlend && !m.AlphaTest) flags += 128;

            var obj = new float[44];
            Array.Copy(d.World, 0, obj, 0, 16);
            SetV4(obj, 16, m.BaseColorFactor[0], m.BaseColorFactor[1], m.BaseColorFactor[2], m.BaseColorFactor[3]);
            SetV4(obj, 20, m.RoughnessMetallicFactor[0], m.RoughnessMetallicFactor[1], m.NormalScale, m.AlphaCutoff);
            SetV4(obj, 24, m.Emissive[0], m.Emissive[1], m.Emissive[2], flags);
            SetV4(obj, 28, m.UvScale[0], m.UvScale[1], m.UvOffset[0], m.UvOffset[1]);
            SetV4(obj, 32, m.FlatColor[0], m.FlatColor[1], m.FlatColor[2], 1);
            SetV4(obj, 36, m.ShadingModel, m.Specularity, m.Glossiness, m.EmissiveMode);
            SetV4(obj, 40, m.FresnelReflectance[0], m.FresnelReflectance[1], m.FresnelReflectance[2], m.EmissiveFactor);
            _ctx.UpdateSubresource(obj, _cbObject);

            _ctx.PSSetShaderResource(0, bc ?? _white);
            if (!shadowPass)
            {
                _ctx.PSSetShaderResource(1, nm ?? _white);
                _ctx.PSSetShaderResource(2, rm ?? _white);
                _ctx.PSSetShaderResource(3, ms ?? _white);
            }
            _ctx.IASetVertexBuffer(0, mesh.Vb, 32, 0);
            _ctx.IASetIndexBuffer(mesh.Ib, Format.R32_UInt, 0);
            _ctx.DrawIndexed((uint)mesh.IndexCount, 0, 0);
        }

        private void PruneMeshes(GpuScene scene)
        {
            var alive = new HashSet<object>();
            foreach (var d in scene.Draws) if (d.Mesh != null) alive.Add(d.Mesh.Id);
            foreach (var key in _meshes.Keys.Where(k => !alive.Contains(k)).ToList())
            {
                _meshes[key].Vb.Dispose();
                _meshes[key].Ib.Dispose();
                _meshes.Remove(key);
            }
        }

        private static float Dist2(GpuDraw d, GpuCamera c)
        {
            float x = d.World[12] - c.Pos[0], y = d.World[13] - c.Pos[1], z = d.World[14] - c.Pos[2];
            return x * x + y * y + z * z;
        }

        private static float Sq(float v) { return v * v; }

        private static float[] Norm(float x, float y, float z)
        {
            float l = (float)Math.Sqrt(x * x + y * y + z * z);
            if (l < 1e-9f) return new float[] { 0, 0, 1 };
            return new[] { x / l, y / l, z / l };
        }

        private static void SetV4(float[] a, int o, float x, float y, float z, float w)
        {
            a[o] = x; a[o + 1] = y; a[o + 2] = z; a[o + 3] = w;
        }

        public void Dispose()
        {
            try
            {
                foreach (var m in _meshes.Values) { m.Vb?.Dispose(); m.Ib?.Dispose(); }
                _meshes.Clear();
                foreach (var t in _textures.Values) t?.Dispose();
                _textures.Clear();
                _white?.Dispose();
                DisposeTargets();
                _shadowDsv?.Dispose(); _shadowSrv?.Dispose(); _shadowTex?.Dispose();
                _samp?.Dispose(); _sampShadow?.Dispose(); _rast?.Dispose();
                _dsOn?.Dispose(); _dsNoWrite?.Dispose(); _blendOff?.Dispose(); _blendAlpha?.Dispose();
                _cbFrame?.Dispose(); _cbObject?.Dispose();
                _layout?.Dispose(); _vs?.Dispose(); _ps?.Dispose(); _vsShadow?.Dispose(); _psShadow?.Dispose();
                _ctx?.Dispose(); _dev?.Dispose();
            }
            catch (Exception) { }
        }
    }
}

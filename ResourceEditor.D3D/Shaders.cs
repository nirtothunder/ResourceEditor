namespace ResourceEditor.D3D
{
    /// <summary>
    /// HLSL of the renderer, ported from the original game shaders:
    ///  - pbr-fp.sl / pbr-lighting.slh / pbr-utils.slh (PBR: GGX, Smith, Schlick, EnvBRDFApprox, emission only from the
    ///    EMISSIVE_ALBEDO / EMISSIVE_COLOR defines and the MISC alpha mask, occlusion from MISC, linear -> sRGB output),
    ///  - lit-materials-fp.sl / lighting.slh (legacy tank shader: albedo.a = specular mask, normal map RGB,
    ///    Blinn-Phong with inGlossiness / inSpecularity, metal Fresnel, point lights 4*PI / distance^falloff).
    /// Two-channel textures (normal, RM, MISC) are read as GA / AG / RG depending on the setting.
    /// </summary>
    internal static class Shaders
    {
        public const string Source = @"
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProj;
    row_major float4x4 LightViewProj;
    float4 CamPos;
    float4 SunDir;        // xyz: direction towards the light, w: shadow bias
    float4 SunColor;      // rgb: color * intensity, w: shadows enabled
    float4 SkyColor;      // rgb: ambient sky, w: ambient scale
    float4 GroundColor;
    float4 FogParams;     // rgb: color, w: density
    float4 Quality;       // x: model quality, y: shadow map size, z: normal maps on, w: debug view
    float4 LightPos[8];   // xyz: position, w: radius
    float4 LightCol[8];   // rgb: color * intensity, w: type
    float4 LightDir[8];   // xyz: direction, w: falloff exponent
    float4 LightCount;    // x: count
    float4 Quality2;      // x: two-channel layout (0 GA, 1 AG, 2 RG)
};

cbuffer Object : register(b1)
{
    row_major float4x4 World;
    float4 BaseColorFactor;
    float4 RmNormalCutoff;   // x roughness factor, y metallic factor, z normal scale, w alpha cutoff
    float4 EmissiveFlags;    // rgb emissive color, w flags
    float4 UvTransform;      // xy scale, zw offset
    float4 FlatColor;
    float4 Model;            // x shading model (0 PBR, 1 legacy), y inSpecularity, z inGlossiness, w emissive mode (0 none, 1 albedo, 2 color)
    float4 FresnelEmis;      // rgb metalFresnelReflectance, w emissive factor
};

Texture2D TexBC   : register(t0);
Texture2D TexNM   : register(t1);
Texture2D TexRM   : register(t2);
Texture2D TexMISC : register(t3);
Texture2D<float> ShadowMap : register(t4);
SamplerState Samp : register(s0);
SamplerComparisonState ShadowSamp : register(s1);

static const float PI = 3.14159265;
static const float INV_PI = 0.31830989;

struct VSIn { float3 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; };
struct VSOut
{
    float4 pos : SV_Position;
    float3 wpos : TEXCOORD0;
    float3 nrm : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float4 lpos : TEXCOORD3;
};

bool Flag(float flags, float bit) { return fmod(floor(flags / bit), 2.0) >= 1.0; }

float2 Ch2(float4 t)
{
    int m = (int)(Quality2.x + 0.5);
    if (m == 1) return t.ag;
    if (m == 2) return t.rg;
    return t.ga;
}

VSOut VSMain(VSIn i)
{
    VSOut o;
    float4 w = mul(float4(i.pos, 1.0), World);
    o.wpos = w.xyz;
    o.pos = mul(w, ViewProj);
    o.nrm = mul(float4(i.nrm, 0.0), World).xyz;
    o.uv = i.uv * UvTransform.xy + UvTransform.zw;
    o.lpos = mul(w, LightViewProj);
    return o;
}

// ---- shadow pass ----
struct VSShadowOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VSShadowOut VSShadow(VSIn i)
{
    VSShadowOut o;
    float4 w = mul(float4(i.pos, 1.0), World);
    o.pos = mul(w, LightViewProj);
    o.uv = i.uv * UvTransform.xy + UvTransform.zw;
    return o;
}
void PSShadow(VSShadowOut i)
{
    if (Flag(EmissiveFlags.w, 16.0))
    {
        float a = TexBC.SampleLevel(Samp, i.uv, 0).a * BaseColorFactor.a;
        clip(a - RmNormalCutoff.w);
    }
}

// ---- pbr-utils.slh ----
float3 F_Schlick(float3 f0, float VoH)
{
    float f = exp2(-5.55473 * VoH * VoH - 6.98316 * VoH);
    return f0 * (1.0 - f) + f;
}

float3 EnvBRDFApprox(float3 f0, float roughness, float NoV)
{
    const float4 c0 = float4(-1, -0.0275, -0.572, 0.022);
    const float4 c1 = float4(1, 0.0425, 1.04, -0.04);
    float4 r = roughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(NoV * -9.28)) * r.x + r.y;
    float2 AB = float2(-1.04, 1.04) * a004 + r.zw;
    return f0 * AB.x + AB.y;
}

float D_GGX(float NdotH, float roughness)
{
    roughness = max(roughness, 0.045);
    float r2 = roughness * roughness;
    float a = NdotH * r2;
    float k = r2 / (1.0 - NdotH * NdotH + a * a);
    return k * k * INV_PI;
}

float G_SmithGGX_1(float NdotV, float a2)
{
    return 2.0 * NdotV / (NdotV + sqrt(a2 + (1.0 - a2) * NdotV * NdotV));
}

float SpecularTerm(float3 N, float3 H, float NdotL, float NdotV, float roughness)
{
    float NdotH = saturate(dot(N, H));
    float D = D_GGX(NdotH, roughness);
    float alpha = roughness * roughness;
    float a2 = alpha * alpha;
    float V = G_SmithGGX_1(NdotL, a2) * G_SmithGGX_1(NdotV, a2) * 0.25 / NdotV;
    return D * V;
}

// getPointLightPBR / direct part of getPBR: light0 = color * intensity * NdotL
float3 DirectPBR(float3 N, float3 V, float3 L, float3 radiance, float3 diffuseColor, float3 F0, float rough)
{
    float3 H = normalize(V + L);
    float NdotV = max(dot(N, V), 0.0001);
    float NdotL = max(dot(N, L), 0.0001);
    float HdotV = saturate(dot(H, V));
    float3 light0 = radiance * NdotL;
    float3 F = F_Schlick(F0, HdotV);
    return light0 * diffuseColor * INV_PI + light0 * F * SpecularTerm(N, H, NdotL, NdotV, rough);
}

// lighting.slh point light: color * (smoothEdge * 4 * PI / distance^falloff)
float PointAttenuation(float dist, float radius, float falloff)
{
    float d = max(0.01, dist);
    float smoothEdge = 1.0 - smoothstep(radius * 0.95, radius, d);
    return smoothEdge * (4.0 * PI) / pow(d, falloff);
}

float ShadowFactor(float4 lpos, float3 N, float3 L)
{
    if (SunColor.w < 0.5) return 1.0;
    float3 p = lpos.xyz / lpos.w;
    float2 uv = float2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    if (uv.x < 0 || uv.x > 1 || uv.y < 0 || uv.y > 1 || p.z > 1) return 1.0;
    float texel = 1.0 / max(Quality.y, 1.0);
    float bias = SunDir.w * (1.0 + 2.0 * (1.0 - saturate(dot(N, L))));
    float sum = 0;
    [unroll] for (int y = -1; y <= 1; y++)
        [unroll] for (int x = -1; x <= 1; x++)
            sum += ShadowMap.SampleCmpLevelZero(ShadowSamp, uv + float2(x, y) * texel, p.z - bias);
    return sum / 9.0;
}

float3 LinearToSRGB3(float3 c)
{
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(c, 1.0 / 2.4) - 0.055;
    return float3(c.r > 0.0031308 ? hi.r : lo.r, c.g > 0.0031308 ? hi.g : lo.g, c.b > 0.0031308 ? hi.b : lo.b);
}

// lighting.slh BlinnPhong
float BlinnPhong(float NdotH, float glossiness, float specCutoff)
{
    float glossPower = pow(5000.0, glossiness);
    float specularNorm = (glossPower + 2.0) / 8.0;
    return pow(NdotH, glossPower) * specularNorm * specCutoff;
}

float4 PSMain(VSOut i) : SV_Target
{
    float flags = EmissiveFlags.w;

    // all texture samples and derivatives are taken before any branch
    float4 bcS = TexBC.Sample(Samp, i.uv);
    float4 nmS = TexNM.Sample(Samp, i.uv);
    float4 rmS = TexRM.Sample(Samp, i.uv);
    float4 msS = TexMISC.Sample(Samp, i.uv);
    float3 dp1 = ddx(i.wpos);
    float3 dp2 = ddy(i.wpos);
    float2 duv1 = ddx(i.uv);
    float2 duv2 = ddy(i.uv);

    float4 bc = Flag(flags, 1.0) ? bcS : float4(FlatColor.rgb, 1.0);
    float alpha = bc.a * BaseColorFactor.a;
    if (Flag(flags, 16.0)) clip(alpha - RmNormalCutoff.w);

    bool selected = Flag(flags, 64.0);

    // armor view: unlit gradient
    if (Flag(flags, 32.0))
    {
        float3 c = bc.rgb;
        if (selected) c = lerp(c, float3(1.0, 0.62, 0.1), 0.25);
        return float4(pow(saturate(c), 1.0 / 2.2), 1.0);
    }

    float3 N = normalize(i.nrm);
    float3 V = normalize(CamPos.xyz - i.wpos);
    float dist = length(CamPos.xyz - i.wpos);
    if (dot(N, V) < 0.0) N = -N;     // two-sided, independent of the triangle winding

    bool legacy = Model.x > 0.5;
    bool hasNM = Flag(flags, 2.0);

    // tangent frame from derivatives
    float3 dp2perp = cross(dp2, N), dp1perp = cross(N, dp1);
    float3 T = dp2perp * duv1.x + dp1perp * duv2.x;
    float3 B = dp2perp * duv1.y + dp1perp * duv2.y;
    float invmax = rsqrt(max(max(dot(T, T), dot(B, B)), 1e-12));

    float3 Nb = N;                    // geometric normal (kept for debug)
    if (hasNM)
    {
        float3 nt;
        if (legacy)
        {
            nt = nmS.rgb * 2.0 - 1.0;                       // lit-materials: RGB normal map
            nt = normalize(nt);
            nt.z = sqrt(saturate(1.0 - dot(nt.xy, nt.xy)));
            nt.xy *= RmNormalCutoff.z;
            nt = normalize(nt);
        }
        else
        {
            float2 xy = Ch2(nmS) * 2.0 - 1.0;               // pbr: two-channel normal map
            nt = float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
        }
        N = normalize(T * invmax * nt.x + B * invmax * nt.y + N * nt.z);
    }

    float3 Ls = normalize(SunDir.xyz);
    float sh = ShadowFactor(i.lpos, N, Ls);
    int dbg = (int)(Quality.w + 0.5);

    float3 color;

    if (!legacy)
    {
        // ================= PBR =================
        float3 baseColor = saturate(bc.rgb * BaseColorFactor.rgb);        // texture is sampled as sRGB -> linear
        float rough = 1.0 * RmNormalCutoff.x, metal = 0.0;
        if (Flag(flags, 4.0))
        {
            float2 rm = Ch2(rmS);
            rough = rm.x * RmNormalCutoff.x;
            metal = rm.y * RmNormalCutoff.y;
        }
        else { rough = 0.7 * RmNormalCutoff.x; metal = 0.0; }
        rough = saturate(rough);
        metal = saturate(metal);

        float ao = 1.0, emMask = 0.0;
        if (Flag(flags, 8.0))
        {
            float2 ms = Ch2(msS);
            ao = saturate(ms.x);
            emMask = ms.y;
        }

        float3 emission = float3(0, 0, 0);
        if (Model.w > 1.5) emission = emMask * EmissiveFlags.rgb;                       // EMISSIVE_COLOR
        else if (Model.w > 0.5) emission = baseColor * emMask * max(FresnelEmis.w, 0.0); // EMISSIVE_ALBEDO

        if (dbg == 1) return float4(LinearToSRGB3(baseColor), 1.0);
        if (dbg == 2) return float4(N * 0.5 + 0.5, 1.0);
        if (dbg == 3) return float4(rough, rough, rough, 1.0);
        if (dbg == 4) return float4(metal, metal, metal, 1.0);
        if (dbg == 5) return float4(ao, ao, ao, 1.0);
        if (dbg == 6) return float4(LinearToSRGB3(emission), 1.0);
        if (dbg == 7) return float4(sh, sh, sh, 1.0);

        float3 diffuseColor = lerp(baseColor, float3(0, 0, 0), metal);
        float3 F0 = lerp(float3(0.04, 0.04, 0.04), baseColor, metal);

        // direct sun
        color = DirectPBR(N, V, Ls, SunColor.rgb, diffuseColor, F0, rough) * sh;

        // point / spot lights: radiance = color * intensity * 4*PI / distance^falloff
        int count = (int)LightCount.x;
        [loop] for (int k = 0; k < count; k++)
        {
            float type = LightCol[k].w;
            float3 L;
            float att;
            if (type < 0.5) { L = normalize(-LightDir[k].xyz); att = 1.0; }
            else
            {
                float3 d = LightPos[k].xyz - i.wpos;
                float dd = length(d);
                L = d / max(dd, 1e-4);
                att = PointAttenuation(dd, LightPos[k].w, LightDir[k].w);
                if (type < 1.5) att *= saturate((dot(normalize(-LightDir[k].xyz), L) - 0.7) / 0.2);   // spot
            }
            color += DirectPBR(N, V, L, LightCol[k].rgb * att, diffuseColor, F0, rough);
        }

        // image based lighting replaced by a sky / ground hemisphere (the game uses environment cube maps)
        float NdotV = max(dot(N, V), 0.0001);
        float3 R = normalize(2.0 * NdotV * N - V);
        float3 irr = lerp(GroundColor.rgb, SkyColor.rgb, N.z * 0.5 + 0.5) * SkyColor.w;
        float3 refl = lerp(GroundColor.rgb, SkyColor.rgb, R.z * 0.5 + 0.5) * SkyColor.w;
        refl = lerp(refl, (SkyColor.rgb + GroundColor.rgb) * 0.5 * SkyColor.w, rough);
        float3 Fenv = EnvBRDFApprox(F0, rough, NdotV);
        color += (irr * diffuseColor + refl * Fenv) * ao;
        color += emission;

        if (selected) color = lerp(color, float3(1.0, 0.62, 0.1) * 2.0, 0.18);
        if (FogParams.w > 0.0) color = lerp(color, FogParams.rgb, saturate(1.0 - exp(-FogParams.w * dist)));
        return float4(LinearToSRGB3(color), Flag(flags, 128.0) ? alpha : 1.0);
    }
    else
    {
        // ================= legacy (lit-materials, normalized Blinn-Phong) =================
        float3 albedo = bc.rgb * BaseColorFactor.rgb;       // gamma space (no sRGB conversion in this shader)
        float specularSample = bc.a;
        float specularity = Model.y;
        float glossiness = Model.z;

        if (dbg == 1) return float4(saturate(albedo), 1.0);
        if (dbg == 2) return float4(N * 0.5 + 0.5, 1.0);
        if (dbg == 3 || dbg == 4) return float4(specularSample, specularSample, specularSample, 1.0);
        if (dbg == 5 || dbg == 6) return float4(0, 0, 0, 1.0);
        if (dbg == 7) return float4(sh, sh, sh, 1.0);

        float3 H = normalize(V + Ls);
        float NdotL = max(dot(N, Ls), 0.0);
        float NdotH = max(dot(N, H), 0.0);
        float NdotV = max(dot(N, V), 0.0);

        float3 diffuse = SunColor.rgb * (NdotL * INV_PI);

        int count = (int)LightCount.x;
        [loop] for (int k = 0; k < count; k++)
        {
            float type = LightCol[k].w;
            if (type < 0.5) { diffuse += LightCol[k].rgb * (max(dot(N, normalize(-LightDir[k].xyz)), 0.0) * INV_PI); }
            else
            {
                float3 d = LightPos[k].xyz - i.wpos;
                float dd = max(0.01, length(d));
                float cs = saturate(dot(N, d / dd));
                float att = PointAttenuation(dd, LightPos[k].w, LightDir[k].w);
                if (type < 1.5) att *= saturate((dot(normalize(-LightDir[k].xyz), d / dd) - 0.7) / 0.2);
                diffuse += LightCol[k].rgb * (att * cs);
            }
        }

        float3 fresnel = (1.0 - FresnelEmis.rgb) * pow(1.0 - NdotV, 5.0) + FresnelEmis.rgb;
        float specTerm = BlinnPhong(NdotH, glossiness * specularSample, NdotL * specularity);
        float3 specular = SunColor.rgb * specTerm * fresnel;

        diffuse *= lerp(0.35, 1.0, sh);
        specular *= sh;

        float3 amb = lerp(GroundColor.rgb, SkyColor.rgb, N.z * 0.5 + 0.5) * SkyColor.w * 0.35;
        color = (amb + diffuse) * albedo + specular;

        if (selected) color = lerp(color, float3(1.0, 0.62, 0.1), 0.25);
        if (FogParams.w > 0.0) color = lerp(color, FogParams.rgb, saturate(1.0 - exp(-FogParams.w * dist)));
        return float4(saturate(color), Flag(flags, 128.0) ? alpha : 1.0);
    }
}
";
    }
}

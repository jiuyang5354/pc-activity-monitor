// Shaders.hlsl
// Kora Mini HUD + Desktop Fusion Dock 1:1 WebGL Apple Liquid Glass shader (SM 5.0).
//
// Supports all 3 rendering passes in one unified shader with zero duplication:
//  - Pass A (HUD-only):    uFlags.x = 1, uFlags.y = 0 -> hudSdf + OverlayTex (t1)
//  - Pass B (Dock-only):   uFlags.x = 0, uFlags.y = 1 -> dockSdf + dropSdf lens + DockOverlayTex (t2)
//  - Pass C (smin Fusion): uFlags.x = 1, uFlags.y = 1 -> smin(hudSdf, dockSdf, mergeK) liquid bridge
//                          with BOTH OverlayTex (t1, squashed 1:1) & DockOverlayTex (t2) composited!
//
// Exact 1:1 optical parity with index.html:
//  - Real Snell's-law refraction (n = 1.5 squircle-dome slope, full 24..56 DIP rim bend)
//  - Full R/G/B chromatic dispersion + active Dock water-drop convex lens & blue side fringe
//  - Crystal-clear frost (uOpt1.w * dpiScale) via 17-tap dual-ring staggered Gaussian kernel
//  - 1.24x optical saturation boost + per-pixel adaptive refrLuma obsidian/crystal body tint
//  - Lower-lip meniscus + whiteSub cool edge + STRICTLY ZERO 360-deg perimeter border ring
//  - Localized 135-deg diagonal razor-thin specular filaments + prismatic caustic bevel glow
//  - Per-pixel bgLuma shadow + 1.80s cross-bridge water ripples + pointer liquid light pool
//  - PS_Luma 8x4 GPU HDR-normalized luminance probe (reused for both HUD & Dock)

cbuffer GlassParams : register(b0)
{
    // xy = active viewport size in physical px, z = DPI scale, w = mergeK in physical px
    float4 uRes;

    // xy = HUD pill center in viewport-local px, zw = HUD pill half-width / half-height px
    float4 uPillRect;

    // xy = valid min UV inside cropTex, zw = valid max UV inside cropTex
    float4 uCropBounds;

    // xy = (curW / capW, curH / capH), zw = (1 / capW, 1 / capH)
    float4 uCropScale;

    // xy = (1 / hudOvCapW, 1 / hudOvCapH), zw = (active hudOvW, active hudOvH)
    float4 uOverlayScale;

    // x = hdrMode (0=SDR, 1=HDR scRGB FP16, 2=HDR clamped SDR fallback),
    // y = sdrWhiteScale (e.g. 2.8 for 224 nits), z = hasHud (0 or 1), w = hasDock (0 or 1)
    float4 uColorParams;

    // x = squashX, y = squashY, z = hudCornerRadiusPx, w = hasDesktopTex (0 or 1)
    float4 uHudMeta;

    // x = refractStrengthDip (0..56), y = bevelWidthDip (4..24),
    // z = chromatic (0..0.55), w = frost (0..3.00)
    float4 uOpt1;

    // x = specular gain (0..1.40), y = bodyTint (0.04..0.40),
    // z = fallback lightness, w = secondary glass cornerRadiusPx (0 => full capsule halfSize.y)
    float4 uOpt2;

    // xy = pointer in viewport-local px, z = intensity 0..1, w = unused
    float4 uPointer;

    // 4 ripples: xy = center in viewport-local px, z = ageSec (0..1.8), w = amp
    float4 uRip[4];

    // xy = Dock capsule center in viewport-local px, zw = Dock half-width / half-height px
    float4 uDockRect;

    // Active Dock water-drop capsule: xy = center (viewport-local px), z = halfLen px, w = rad px
    float4 uDropA;

    // Trailing satellite droplet for smin split/merge: xy = center, z = halfLen px, w = rad px (0 when merged)
    float4 uDropB;

    // xy = (1 / dockOvCapW, 1 / dockOvCapH), zw = (active dockOvW, active dockOvH)
    float4 uDockOverlayScale;

    // xy = HUD overlay origin in viewport-local px, zw = Dock overlay origin in viewport-local px
    float4 uOverlayOrigins;

    // xy = monitor border rect center in viewport-local px, zw = half-width / half-height px
    float4 uEdgeWall;

    // x = edgeSmoothK px, y = pullBoost (0..1), z = activeEdge (0=off,1=Top,2=Bottom,3=Left,4=Right), w = edgeBlend (0..1)
    float4 uEdgeParams;
};

Texture2D    DesktopTex     : register(t0);
Texture2D    OverlayTex     : register(t1);
Texture2D    DockOverlayTex : register(t2);
SamplerState LinearClampSamp : register(s0);

struct VsOut
{
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

VsOut VS(uint id : SV_VertexID)
{
    float2 p = float2((id << 1) & 2, id & 2);
    VsOut o;
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.uv  = p;
    return o;
}

float sdRoundedBox(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float sdCapsule(float2 p, float4 cap)
{
    float2 q = p - cap.xy;
    q.x = max(abs(q.x) - cap.z, 0.0);
    return length(q) - cap.w;
}

// Smooth minimum (index.html lines 809-813) -> liquid surface-tension fusion neck!
float smin(float a, float b, float k)
{
    if (k <= 0.5) return min(a, b);
    float h = clamp(0.5 + 0.5 * (b - a) / k, 0.0, 1.0);
    return lerp(b, a, h) - k * h * (1.0 - h);
}

// Squircle-dome slope -> Snell's-law bend (n = 1.5, exact 1:1 port of index.html lines 816-824)
float snellBend(float x)
{
    float u = 1.0 - clamp(x, 0.0, 1.0);
    float u2 = u * u;
    float denom = pow(max(1e-4, 1.0 - u2 * u2), 0.75);
    float thetaI = atan(min((u2 * u) / denom, 7.5));
    float sinT = sin(thetaI) / 1.5;
    if (sinT >= 1.0) return sin(thetaI);
    return sin(thetaI - asin(sinT));
}

float evalHudSdf(float2 p)
{
    float2 halfSize = max(uPillRect.zw, float2(2.0, 2.0));
    float sx = max(0.75, uHudMeta.x);
    float sy = max(0.75, uHudMeta.y);
    float2 q = (p - uPillRect.xy) / float2(sx, sy);
    float r = min(uHudMeta.z, min(halfSize.x, halfSize.y));
    return sdRoundedBox(q, halfSize, r) * min(sx, sy);
}

float evalDockSdf(float2 p)
{
    float2 halfSize = max(uDockRect.zw, float2(2.0, 2.0));
    float r = (uOpt2.w > 0.5) ? min(uOpt2.w, min(halfSize.x, halfSize.y)) : halfSize.y;
    return sdRoundedBox(p - uDockRect.xy, halfSize, r);
}

float evalDropSdf(float2 p, float dpiScale)
{
    float d = sdCapsule(p, uDropA);
    if (uDropB.w > 0.5)
    {
        d = smin(d, sdCapsule(p, uDropB), 13.0 * dpiScale);
    }
    return d;
}

float evalEdgeWallSdf(float2 p)
{
    float edge = uEdgeParams.z;
    if (edge < 0.5) return 1e5;
    // +1.0px inset guarantees alpha == 0.0 far from the pill along the border, while smin pulls genuine concave fillets & liquid neck
    if (edge < 1.5) return (p.y - (uEdgeWall.y - uEdgeWall.w)) + 1.0;       // Top screen border
    if (edge < 2.5) return ((uEdgeWall.y + uEdgeWall.w) - p.y) + 1.0;       // Bottom border
    if (edge < 3.5) return (p.x - (uEdgeWall.x - uEdgeWall.z)) + 1.0;       // Left screen border
    return ((uEdgeWall.x + uEdgeWall.z) - p.x) + 1.0;                       // Right screen border
}

float evalHudWithEdgeSdf(float2 p)
{
    float dH = evalHudSdf(p);
    float kEdge = uEdgeParams.x * uEdgeParams.w;
    if (kEdge > 0.5 && uEdgeParams.z > 0.5)
    {
        float dW = evalEdgeWallSdf(p);
        dH = smin(dH, dW, kEdge);
    }
    return dH;
}

float sceneSdf(float2 p)
{
    bool hasHud = uColorParams.z > 0.5;
    bool hasDock = uColorParams.w > 0.5;
    float res = 1e5;
    if (hasHud && hasDock)
        res = smin(evalHudWithEdgeSdf(p), evalDockSdf(p), uRes.w);
    else if (hasHud)
        res = evalHudWithEdgeSdf(p);
    else if (hasDock)
        res = evalDockSdf(p);
    return res;
}

float2 sceneNormal(float2 p)
{
    float2 e = float2(1.0, 0.0);
    float gx = sceneSdf(p + e.xy) - sceneSdf(p - e.xy);
    float gy = sceneSdf(p + e.yx) - sceneSdf(p - e.yx);
    return normalize(float2(gx, gy) + 1e-5);
}

// Exact 1:1 port of index.html water ripple equation (age in seconds, 1.80s lifetime)
float rippleField(float2 p, float dpiScale)
{
    float w = 0.0;
    float speed = 235.0 * dpiScale;
    float invFreq = 0.24 / max(1.0, dpiScale);
    float band2 = 900.0 * dpiScale * dpiScale;
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float4 R = uRip[i];
        if (R.w > 0.005)
        {
            float dist = length(p - R.xy) - R.z * speed;
            w += R.w * exp(-R.z * 2.1) * sin(dist * invFreq) * exp(-(dist * dist) / band2);
        }
    }
    return w;
}

float3 linearToSrgb(float3 c)
{
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, 1e-6), 1.0 / 2.4) - 0.055;
    return lerp(lo, hi, step(0.0031308, c));
}

float3 srgbToLinear(float3 c)
{
    c = saturate(c);
    float3 lo = c / 12.92;
    float3 hi = pow((c + 0.055) / 1.055, 2.4);
    return lerp(lo, hi, step(0.04045, c));
}

float3 sampleDesktopRaw(float2 cropUv)
{
    float3 fb = lerp(float3(0.08, 0.10, 0.14), float3(0.92, 0.94, 0.97), uOpt2.z);
    float3 fbWork = (uColorParams.x > 0.5 && uColorParams.x < 1.5)
        ? srgbToLinear(fb) * max(1.0, uColorParams.y)
        : fb;
    float2 c = clamp(cropUv, uCropBounds.xy, uCropBounds.zw);
    float3 texCol = max(DesktopTex.Sample(LinearClampSamp, c).rgb, 0.0);
    return (uHudMeta.w < 0.5) ? fbWork : texCol;
}

float3 resolveDesktopSrgb(float3 raw)
{
    float3 res = saturate(raw);
    if (uColorParams.x > 0.5 && uColorParams.x < 1.5)
    {
        res = linearToSrgb(raw / max(1.0, uColorParams.y));
    }
    else if (uColorParams.x >= 1.5)
    {
        res = linearToSrgb(srgbToLinear(raw) / max(1.0, uColorParams.y));
    }
    return res;
}

// 17-tap dual-ring staggered Gaussian frost kernel (matches index.html frostPx radius cleanly)
float3 sampleBgFrost(float2 cropUv, float frostPx)
{
    float3 center = sampleDesktopRaw(cropUv);
    float3 acc = center;
    if (frostPx > 0.05)
    {
        float2 stepUv = frostPx * uCropScale.zw;
        acc = center * 0.24;

        const float wIn = 0.055;
        float2 rIn = stepUv * 0.50;
        float2 rInD = rIn * 0.70710678;
        acc += sampleDesktopRaw(cropUv + float2( rIn.x,   0.0))    * wIn;
        acc += sampleDesktopRaw(cropUv + float2(-rIn.x,   0.0))    * wIn;
        acc += sampleDesktopRaw(cropUv + float2(  0.0,   rIn.y))   * wIn;
        acc += sampleDesktopRaw(cropUv + float2(  0.0,  -rIn.y))   * wIn;
        acc += sampleDesktopRaw(cropUv + float2( rInD.x,  rInD.y)) * wIn;
        acc += sampleDesktopRaw(cropUv + float2(-rInD.x,  rInD.y)) * wIn;
        acc += sampleDesktopRaw(cropUv + float2( rInD.x, -rInD.y)) * wIn;
        acc += sampleDesktopRaw(cropUv + float2(-rInD.x, -rInD.y)) * wIn;

        const float wOut = 0.040;
        const float c22 = 0.92387953;
        const float s22 = 0.38268343;
        acc += sampleDesktopRaw(cropUv + float2( c22 * stepUv.x,  s22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2( s22 * stepUv.x,  c22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2(-s22 * stepUv.x,  c22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2(-c22 * stepUv.x,  s22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2(-c22 * stepUv.x, -s22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2(-s22 * stepUv.x, -c22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2( s22 * stepUv.x, -c22 * stepUv.y)) * wOut;
        acc += sampleDesktopRaw(cropUv + float2( c22 * stepUv.x, -s22 * stepUv.y)) * wOut;
    }

    return resolveDesktopSrgb(acc);
}

float4 PS(VsOut inp) : SV_TARGET
{
    float dpiScale = max(1.0, uRes.z);
    float invDpi = 1.0 / dpiScale;
    float2 p = inp.uv * uRes.xy;
    float2 cropUv = inp.uv * uCropScale.xy;

    bool hasHud = uColorParams.z > 0.5;
    bool hasDock = uColorParams.w > 0.5;

    float dHraw = hasHud ? evalHudSdf(p) : 1e5;
    float dH = hasHud ? evalHudWithEdgeSdf(p) : 1e5;
    float dD = hasDock ? evalDockSdf(p) : 1e5;
    float d = (hasHud && hasDock) ? smin(dH, dD, uRes.w) : min(dH, dD);

    // 1. Per-pixel bgLuma-adaptive soft feathered ambient + contact drop shadow (exact index.html lines 892-898)
    // Use raw pill/dock SDF for cast shadow so the infinite screen-border wall never casts a rectangular band across earPad.
    float3 bgSrgb = resolveDesktopSrgb(sampleDesktopRaw(cropUv));
    float bgLuma = dot(bgSrgb, float3(0.2126, 0.7152, 0.0722));
    float2 pShad = p - float2(0.0, 5.0 * dpiScale);
    float dShadH = hasHud ? evalHudSdf(pShad) : 1e5;
    float dShadD = hasDock ? evalDockSdf(pShad) : 1e5;
    float dShad = (hasHud && hasDock) ? smin(dShadH, dShadD, uRes.w) : min(dShadH, dShadD);
    float kEdge = uEdgeParams.x * uEdgeParams.w;
    float edgeMask = (kEdge > 0.5 && uEdgeParams.z > 0.5 && hasHud)
        ? smoothstep(kEdge * 1.15, kEdge * 0.15, dHraw)
        : 1.0;
    float shadAlpha = exp(-max(0.0, dShad) * 0.095 * invDpi) * smoothstep(22.0 * dpiScale, 0.0, max(0.0, dShad)) * lerp(0.32, 0.17, bgLuma);
    float contact = exp(-max(0.0, d) * 0.42 * invDpi) * smoothstep(6.0 * dpiScale, 0.0, max(0.0, d)) * lerp(0.16, 0.09, bgLuma) * edgeMask;
    float outsideAlpha = clamp((shadAlpha + contact) * smoothstep(-0.5, 1.5, d), 0.0, 0.45);
    float3 shadowCol = float3(0.03, 0.06, 0.12);

    // Sample BOTH HUD and Dock overlays unconditionally before early exit so derivatives stay uniform.
    float sx = max(0.75, uHudMeta.x);
    float sy = max(0.75, uHudMeta.y);
    float2 hudCentered = p - uPillRect.xy;
    float2 hudOvPx = (p - uOverlayOrigins.xy) + hudCentered * (float2(1.0 / sx, 1.0 / sy) - float2(1.0, 1.0));
    float hasHudOv = (hasHud ? 1.0 : 0.0) * step(0.5, uOverlayScale.z) * step(0.5, uOverlayScale.w);
    float2 hudOvMax = max(uOverlayScale.zw - float2(0.5, 0.5), float2(0.5, 0.5));
    float inHudOv = step(0.5, hudOvPx.x) * step(0.5, hudOvPx.y) * step(hudOvPx.x, hudOvMax.x) * step(hudOvPx.y, hudOvMax.y);
    float2 hudOvUv = clamp(hudOvPx, float2(0.5, 0.5), hudOvMax) * uOverlayScale.xy;
    float4 hudOvSample = OverlayTex.Sample(LinearClampSamp, hudOvUv) * (hasHudOv * inHudOv);

    float2 dockOvPx = p - uOverlayOrigins.zw;
    float hasDockOv = (hasDock ? 1.0 : 0.0) * step(0.5, uDockOverlayScale.z) * step(0.5, uDockOverlayScale.w);
    float2 dockOvMax = max(uDockOverlayScale.zw - float2(0.5, 0.5), float2(0.5, 0.5));
    float inDockOv = step(0.5, dockOvPx.x) * step(0.5, dockOvPx.y) * step(dockOvPx.x, dockOvMax.x) * step(dockOvPx.y, dockOvMax.y);
    float2 dockOvUv = clamp(dockOvPx, float2(0.5, 0.5), dockOvMax) * uDockOverlayScale.xy;
    float4 dockOvSample = DockOverlayTex.Sample(LinearClampSamp, dockOvUv) * (hasDockOv * inDockOv);

    if (d > 1.2)
    {
        return float4(shadowCol * outsideAlpha, outsideAlpha);
    }

    float aa = smoothstep(1.0, -0.7, d);
    float edgeDepth = max(0.0, -d);

    float bevel = max(4.0 * dpiScale, uOpt1.y * dpiScale);
    float u = clamp(edgeDepth / bevel, 0.0, 1.0);
    float sRim = 1.0 - u;
    float2 N = sceneNormal(p);

    // Live ripple perturbation on surface normal (propagates seamlessly across smin liquid neck!)
    float rip0 = rippleField(p, dpiScale);
    float2 ripGrad = float2(
        rippleField(p + float2(1.5, 0.0), dpiScale) - rip0,
        rippleField(p + float2(0.0, 1.5), dpiScale) - rip0);

    // 2. Real Snell's-law rim refraction + full R/G/B chromatic dispersion (exact index.html lines 916-942)
    float bend = snellBend(u);
    float2 dispDir = -N * (bend * (uOpt1.x * dpiScale)) + ripGrad * (14.0 * dpiScale);

    // Active Dock water-drop convex lens magnification + rim refraction (exact index.html lines 919-930!)
    float dd = (hasDock && uDropA.w > 0.5) ? evalDropSdf(p, dpiScale) : 1e5;
    float inDrop = (hasDock && uDropA.w > 0.5)
        ? (smoothstep(1.0, -1.0, dd) * smoothstep(1.0, -2.0, dD))
        : 0.0;
    float2 dN = float2(0.0, 0.0);
    if (inDrop > 0.01)
    {
        float du = clamp(-dd / (11.0 * dpiScale), 0.0, 1.0);
        float2 e = float2(1.0, 0.0);
        dN = normalize(float2(
            evalDropSdf(p + e.xy, dpiScale) - evalDropSdf(p - e.xy, dpiScale),
            evalDropSdf(p + e.yx, dpiScale) - evalDropSdf(p - e.yx, dpiScale)) + 1e-5);
        dispDir += -dN * (snellBend(du) * (uOpt1.x * dpiScale) * 0.72) * inDrop;
        // Gentle convex center magnification inside active water-drop capsule
        dispDir += (uDropA.xy - p) * (0.08 * inDrop);
    }

    float chrom = max(0.0, uOpt1.z);
    float2 uvR = cropUv + (dispDir * (1.0 + chrom)) * uCropScale.zw;
    float2 uvG = cropUv + dispDir * uCropScale.zw;
    float2 uvB = cropUv + (dispDir * max(0.0, 1.0 - chrom)) * uCropScale.zw;

    float frostPx = max(0.0, uOpt1.w) * dpiScale;
    float3 refr = sampleBgFrost(uvG, frostPx);
    if (chrom > 0.001 && (abs(dispDir.x) > 1e-4 || abs(dispDir.y) > 1e-4))
    {
        refr.r = sampleBgFrost(uvR, frostPx).r;
        refr.b = sampleBgFrost(uvB, frostPx).b;
    }

    // Gentle clarity / saturation boost matching Apple Liquid Glass (index.html line 946: 1.24x)
    float avg = (refr.r + refr.g + refr.b) * 0.3333333;
    refr = saturate(float3(avg, avg, avg) + (refr - float3(avg, avg, avg)) * 1.24);

    // 3. Per-pixel crystal-clear adaptive glass body tint (exact index.html lines 949-956!)
    float refrLuma = dot(refr, float3(0.2126, 0.7152, 0.0722));
    float lightMix = smoothstep(0.35, 0.75, refrLuma);
    float3 bodyTintCol = lerp(float3(0.07, 0.10, 0.16), float3(0.98, 0.99, 1.00), lightMix);
    float tintScale = clamp(uOpt2.y / 0.17, 0.25, 2.35);
    float tintA = clamp(lerp(0.14, 0.18, lightMix) * tintScale, 0.03, 0.48);
    float3 glass = lerp(refr, bodyTintCol, tintA);

    // Subtle lower-lip internal optical meniscus so crystal glass separates cleanly on pure #FFFFFF
    float meniscus = smoothstep(0.25, 0.95, N.y) * sRim * sRim * lerp(0.11, 0.13, refrLuma);
    glass = lerp(glass, float3(0.04, 0.08, 0.16), meniscus);

    // 4. Localized 135-deg diagonal razor-thin specular rim catchlights (STRICTLY ZERO 360-deg ring!)
    float specGain = max(0.0, uOpt2.x);
    float2 L = normalize(float2(-0.55, -0.84));
    float ndotl = dot(N, L);

    float2 hudHalf = max(uPillRect.zw * float2(sx, sy), float2(1.0, 1.0));
    float2 dockHalf = max(uDockRect.zw, float2(1.0, 1.0));
    float2 locUV = (dH < dD)
        ? saturate(((p - uPillRect.xy) / hudHalf) * 0.5 + 0.5)
        : saturate(((p - uDockRect.xy) / dockHalf) * 0.5 + 0.5);

    float diagTL = saturate((1.0 - locUV.x) * 0.65 + (1.0 - locUV.y) * 0.35);
    float diagBR = saturate(locUV.x * 0.65 + locUV.y * 0.35);

    float rimThin = exp(-pow((edgeDepth - 0.85 * dpiScale) / (0.75 * dpiScale), 2.0));
    float arc1 = pow(saturate((ndotl - 0.12) / 0.88), 0.7) * pow(saturate((diagTL - 0.30) / 0.70), 1.85);
    float arc2 = saturate((-ndotl - 0.16) / 0.84) * pow(saturate((diagBR - 0.36) / 0.64), 1.9);

    float whiteSub = smoothstep(0.65, 0.95, refrLuma)
                   * exp(-pow((edgeDepth - 1.55 * dpiScale) / (1.1 * dpiScale), 2.0))
                   * arc1 * 0.16;
    glass = lerp(glass, float3(0.12, 0.22, 0.36), whiteSub);

    float causticBand = u * sRim * sRim * 6.75;
    glass += float3(0.65, 0.90, 1.00) * (arc1 * causticBand * 0.12 * specGain);
    glass += float3(0.76, 0.82, 1.00) * (arc2 * causticBand * 0.09 * specGain);

    glass = lerp(glass, float3(1.00, 1.00, 1.00), clamp(rimThin * arc1 * 0.88 * specGain, 0.0, 0.96));
    glass = lerp(glass, float3(0.88, 0.96, 1.00), clamp(rimThin * arc2 * 0.52 * specGain, 0.0, 0.75));

    // 5. Active Dock water-drop luminous rim + blue chromatic side fringe (exact index.html lines 991-1000!)
    if (inDrop > 0.01)
    {
        float dropDepth = max(0.0, -dd);
        float dropEdge = exp(-pow((dropDepth - 0.9 * dpiScale) / (0.85 * dpiScale), 2.0));
        float dLit = saturate(dot(dN, L));
        float dOpp = saturate(dot(dN, -L));
        float sideFringe = pow(abs(dN.x), 2.5) * exp(-pow((dropDepth - 1.8 * dpiScale) / (1.5 * dpiScale), 2.0));
        glass = lerp(glass, float3(0.32, 0.58, 1.00), sideFringe * 0.32 * inDrop);
        glass = lerp(glass, float3(1.00, 1.00, 1.00), saturate((dropEdge * (dLit * 0.78 + dOpp * 0.34) + 0.08) * inDrop * specGain));
    }

    // 6. Pointer-reactive internal liquid illumination pool + local rim glint (exact index.html lines 1003-1009)
    if (uPointer.z > 0.01)
    {
        float pd = length(p - uPointer.xy) * invDpi;
        float pool = exp(-(pd * pd) / 4800.0) * uPointer.z;
        glass += float3(0.95, 0.98, 1.00) * (pool * 0.14);
        float nearRim = exp(-(pd * pd) / 2200.0) * rimThin * uPointer.z;
        glass = lerp(glass, float3(1.00, 1.00, 1.00), clamp(nearRim * 0.45, 0.0, 0.55));
    }

    // 7. Optical ripple specular sparkle
    glass += float3(0.85, 0.96, 1.00) * clamp(abs(rip0) * 0.14, 0.0, 0.25);
    glass = saturate(glass);

    // Porter-Duff premultiplied glass OVER shadow
    float3 premulShadow = shadowCol * outsideAlpha;
    float3 premulOut = glass * aa + premulShadow * (1.0 - aa);
    float outA = aa + outsideAlpha * (1.0 - aa);

    // Single-pass composite: Dock overlay clipped to Dock SDF, HUD overlay clipped to HUD SDF (HUD on top!)
    float dockClip = smoothstep(0.8, -0.6, dD);
    float4 dockOv = dockOvSample * dockClip;
    premulOut = dockOv.rgb + premulOut * (1.0 - dockOv.a);
    outA = dockOv.a + outA * (1.0 - dockOv.a);

    float hudClip = smoothstep(0.8, -0.6, dH);
    float4 hudOv = hudOvSample * hudClip;
    premulOut = hudOv.rgb + premulOut * (1.0 - hudOv.a);
    outA = hudOv.a + outA * (1.0 - hudOv.a);

    return float4(premulOut, outA);
}

// Lightweight 8x4 GPU luminance probe (reused for both HUD & Dock via uPillRect).
float4 PS_Luma(VsOut inp) : SV_TARGET
{
    float2 pillOrigin = uPillRect.xy - uPillRect.zw;
    float2 pillSize = uPillRect.zw * 2.0;
    float2 localPx = pillOrigin + inp.uv * pillSize;
    float2 cropUv = localPx * uCropScale.zw;
    float3 rgb = resolveDesktopSrgb(sampleDesktopRaw(cropUv));
    float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
    return float4(luma, luma, luma, 1.0);
}

using System;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
{
    public sealed record FitGrid(Vector3[] Vertices, Vector2[] UV, int[] Triangles);
    public static class FitSolver
    {
        public const int GridX = 20;
        public const int GridY = 24;

        private static float MapTorsoFrac(float frac, float srcWaist, float dstWaist, float maxSrcFrac)
        {
            float fNorm = Mathf.Clamp01(frac / Math.Max(0.2f, maxSrcFrac));
            float swNorm = Mathf.Clamp(srcWaist / Math.Max(0.2f, maxSrcFrac), 0.35f, 0.72f);
            float dw = Mathf.Clamp(dstWaist, 0.35f, 0.72f);

            float s0 = dw / swNorm;
            float s1 = (1f - dw) / (1f - swNorm);
            float sMid = 0.5f * (s0 + s1);

            if (fNorm <= swNorm)
            {
                float u = fNorm / swNorm;
                return dw * (u + 0.35f * u * (1f - u) * (s0 - sMid) / Math.Max(0.2f, s0));
            }
            else
            {
                float u = (fNorm - swNorm) / (1f - swNorm);
                return dw + (1f - dw) * (u + 0.35f * u * (1f - u) * (sMid - s1) / Math.Max(0.2f, s1));
            }
        }

        public static FitGrid Build(
            DirSilhouette src, DirSilhouette dst,
            float srcWaistFrac, float dstWaistFrac,
            Rot4 rot,
            float quadW, float quadH,
            bool flipX, float defaultStrength, TuningOverride tuning,
            Garment garment, string sourceType, RegionFit local = null)
        {
            float tuneOffX = 0f, tuneOffY = 0f, tuneScaleX = 1f, tuneScaleY = 1f, strength = defaultStrength, stiffness = 0f;
            if (tuning != null)
            {
                tuning.GetForRot(rot, defaultStrength, out tuneOffX, out tuneOffY, out tuneScaleX, out tuneScaleY, out strength, out stiffness);
                tuneScaleX = Mathf.Clamp(tuneScaleX, 0.5f, 1.8f);
                tuneScaleY = Mathf.Clamp(tuneScaleY, 0.5f, 1.8f);
            }
            if (local == null && garment != null && garment.PelvisEnd < 1f && src.HasLegs && !dst.HasLegs)
                local = new RegionFit { PelvisEnd = garment.PelvisEnd, HemArc = garment.HemArc };
            local ??= FitRules.Neutral;
            strength = Mathf.Clamp01(strength);
            stiffness = Mathf.Clamp01(stiffness);
            dstWaistFrac = Mathf.Clamp(dstWaistFrac + local.AnchorDelta, .39f, .67f);
            float dstCenterY = 0.5f * (dst.YTop + dst.YBot);
            bool bothHaveLegs = src.HasLegs && dst.HasLegs;
            bool legToBean = src.HasLegs && !dst.HasLegs;
            bool isSide = rot == Rot4.East || rot == Rot4.West;
            if (local.UniformScale > 0)
                return BuildProportional(src, dst, quadW, quadH, flipX,
                    isSide && src.SideArtDegrees != dst.SideArtDegrees ? src.SideArtDegrees : 0,
                    strength, local.UniformScale * MathF.Sqrt(tuneScaleX * tuneScaleY),
                    tuneOffX + Math.Clamp(local.OffsetX, -.2f, .2f),
                    tuneOffY + Math.Clamp(local.OffsetY, -.2f, .2f));
            int vxCount = GridX + 1;
            int vyCount = GridY + 1;
            int vertCount = vxCount * vyCount;

            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            // UV boundaries follow the art, not the destination texture rectangle.
            // Long continuous coats keep their hems, detached boots can stop at a verified gap.
            float cut = legToBean ? garment.Cut(sourceType, rot) : 1f;
            // A reviewed seam may also lie just below the hip (e.g. the gap above
            // a separate boot). Retain the full printed hem instead of squeezing
            // everything below the hip into the last few rows of a legless body.
            if (legToBean && local.PelvisEnd != 1)
                cut = Math.Min(cut, src.YTop + src.Height * Math.Clamp(local.PelvisEnd,.75f,1.4f));
            float maxSrcTorsoFrac = Mathf.Clamp((cut-src.YTop)/src.Height, .75f, 1f);
            float vMin = (1f - cut) * SmoothStep01(strength);
            src.Sample(.29f, out float center, out float radius);
            float half = Mathf.Clamp(radius * 1.45f, .145f, .345f);
            center = Mathf.Clamp(center, half + .07f, .93f - half);
            // Spend 14 of the 20 columns on the body. Guard bands need only 3 each.
            float Column(int i) => i < 3 ? (center-half)*i/3 :
                i > 17 ? Mathf.Lerp(center+half, 1, (i-17)/3f) :
                center + half*((i-10)/7f);
            float top = Mathf.Clamp(src.YTop - .04f, .06f, .6f);
            float bottom = Mathf.Clamp(src.YTop + src.Height*maxSrcTorsoFrac, top+.1f, 1-vMin-.025f);
            float Row(int i) => i < 5 ? Mathf.Lerp(1-vMin, bottom, i/5f) :
                i > 21 ? top*(24-i)/3f : Mathf.Lerp(bottom,top,(i-5)/16f);

            // Precompute strictly monotonic vertical mapping yRow[0..GridY] (top=0 -> bottom=1)
            // Note: iy=0 is bottom (v=vMin), iy=GridY is top (v=1, yImg=0)
            var vRow = new float[vyCount];
            var yRow = new float[vyCount];
            var fracRow = new float[vyCount];
            var dstFracRow = new float[vyCount];
            var ySrcRow = new float[vyCount];
            for (int iy = 0; iy < vyCount; iy++)
            {
                float v = 1f - Row(iy);
                vRow[iy] = v;
                float yImgSrc = 1f - v;
                ySrcRow[iy] = yImgSrc;
                float frac = (yImgSrc - src.YTop) / src.Height;
                fracRow[iy] = frac;

                float yImgDst;
                float dstFrac;
                if (frac < 0f)
                {
                    float topRatio = dst.YTop / Math.Max(0.05f, src.YTop);
                    yImgDst = dst.YTop + (yImgSrc-src.YTop) * Mathf.Clamp(topRatio, .55f, 1.45f);
                    dstFrac = frac;
                }
                else if (frac > maxSrcTorsoFrac)
                {
                    dstFrac = frac;
                    if (bothHaveLegs)
                    {
                        float legFrac = (yImgSrc - src.YBot) / src.LegHeight;
                        if (legFrac <= 1f)
                        {
                            yImgDst = dst.YBot + legFrac * dst.LegHeight;
                        }
                        else
                        {
                            float srcRem = Math.Max(0.03f, 1f - src.YFoot);
                            float dstRem = Math.Max(0.03f, 1f - dst.YFoot);
                            yImgDst = dst.YFoot + (yImgSrc - src.YFoot) * Mathf.Clamp(dstRem / srcRem, 0.45f, 1.45f);
                        }
                    }
                    else
                    {
                        float srcEnd = src.YTop + src.Height * maxSrcTorsoFrac;
                        float srcRem = Math.Max(0.04f, 1f - srcEnd);
                        float dstRem = Math.Max(0.04f, 1f - dst.YBot);
                        float rate = legToBean ? Mathf.Clamp(dstRem / srcRem, .38f, .95f)
                            : Mathf.Clamp(dst.Height / src.Height, .5f, 1.45f);
                        yImgDst = dst.YBot + (yImgSrc - srcEnd) * rate;
                    }
                }
                else
                {
                    dstFrac = MapTorsoFrac(frac, srcWaistFrac, dstWaistFrac, maxSrcTorsoFrac);
                    yImgDst = dst.YTop + dstFrac * dst.Height;
                }
                dstFracRow[iy] = dstFrac;

                float upper = 1f - SmoothStep01(frac/.28f);
                float hem = Math.Max(0, dstFrac - dstWaistFrac);
                yImgDst += upper * Mathf.Clamp(local.NeckOffset, -.08f, .08f)
                    + hem * dst.Height * (Mathf.Clamp(local.HemLength,.65f,1.45f)-1f);
                yImgDst = dstCenterY + (yImgDst - dstCenterY) * tuneScaleY + tuneOffY;
                // Keeping the bottom vertex fixed at 1 stretches the last printed texels up to 7x.
                // The mesh can move independently of its UVs, including past the original quad.
                yRow[iy] = Mathf.Lerp(yImgSrc, yImgDst, strength);
            }
            EnforceMonotonicDescending(yRow, -.45f, 1.45f, .001f);

            // Precompute average torso width ratio for uniform rigid expansion when stiffness > 0
            float avgRawScaleX = tuneScaleX;
            if (stiffness > 0.001f)
            {
                float sumScale = 0f;
                int countScale = 0;
                for (int s = 0; s < 5; s++)
                {
                    float fSample = 0.18f + 0.16f * s;
                    src.Sample(fSample, out _, out float sHw);
                    dst.Sample(fSample, out _, out float dHw);
                    sumScale += Mathf.Clamp((dHw / Math.Max(0.03f, sHw)) * tuneScaleX, 0.28f, 5.8f);
                    countScale++;
                }
                if (countScale > 0) avgRawScaleX = sumScale / countScale;
            }

            // Reference half-widths & torso core endpoints (decoupling spine/back from front bust in East/West)
            src.Sample(0.28f, out _, out float srcUpperRefHw);
            dst.Sample(0.75f, out _, out float dstHipRefHw);
            src.Sample(0.12f, out float srcCoreTop, out _);
            src.Sample(0.85f, out float srcCoreBot, out _);
            dst.Sample(0.12f, out float dstCoreTop, out _);
            dst.Sample(0.85f, out float dstCoreBot, out _);

            var rowSrcLeft = new float[vyCount];
            var rowSrcCore = new float[vyCount];
            var rowSrcRight = new float[vyCount];
            var rowDstLeft = new float[vyCount];
            var rowDstCore = new float[vyCount];
            var rowDstRight = new float[vyCount];
            var rawDstLeft = new float[vyCount];
            var rawDstRight = new float[vyCount];
            var rowBandFade = new float[vyCount];

            for (int iy = 0; iy < vyCount; iy++)
            {
                float frac = fracRow[iy];
                float dstFrac = dstFracRow[iy];
                float yImgSrc = ySrcRow[iy];

                float srcCx, srcHw, dstCx, dstHw;
                float bandFade = 1f;
                if (frac > 1f && bothHaveLegs && !garment.Loose)
                {
                    float legFrac = (yImgSrc - src.YBot) / src.LegHeight;
                    src.SampleLeg(legFrac, out srcCx, out srcHw);
                    dst.SampleLeg(legFrac, out dstCx, out dstHw);
                    bandFade = legFrac <= 1f ? 1f : SmoothStep01(1f - (legFrac - 1f) * 1.6f);
                }
                else
                {
                    src.Sample(frac, out srcCx, out srcHw);
                    dst.Sample(dstFrac, out dstCx, out dstHw);
                    if (legToBean && dstFrac > 0.78f)
                    {
                        float hipT = SmoothStep01(Mathf.Clamp01((dstFrac - 0.78f) / 0.22f));
                        dstHw = Mathf.Max(dstHw, Mathf.Lerp(dstHw, dstHipRefHw * 0.92f, hipT));
                    }
                    if (frac < 0f) bandFade = SmoothStep01(1f + frac * 1.15f);
                    else if (frac > 1f) bandFade = SmoothStep01(1f - (frac - 1f) * 0.55f);
                }

                float effSrcHw = srcHw;
                if (frac < 0.24f)
                {
                    float neckT = SmoothStep01(frac / 0.24f);
                    effSrcHw = Mathf.Max(srcHw, Mathf.Lerp(srcUpperRefHw * 0.76f, srcHw, neckT));
                }

                // Vanilla 128x128 garments sit ~0.008 inside Human Body's thick black outline;
                // add a subtle cloth clearance margin when expanding onto a wider/curvier target.
                float drape = garment.Loose ? SmoothStep01((frac - srcWaistFrac)/.42f) : 0;
                if (legToBean && cut == 1)
                    drape = Math.Max(drape, SmoothStep01((frac-.79f)/.21f));
                if (drape > 0)
                {
                    src.Sample(.74f, out float sx, out float sw);
                    dst.Sample(.74f, out float dx, out float dw);
                    // Use a stable hip reference below the waist. Ankle width is not skirt width.
                    effSrcHw = Mathf.Lerp(effSrcHw, sw, drape);
                    dstHw = Mathf.Lerp(dstHw, dw, drape);
                    srcCx = Mathf.Lerp(srcCx, sx, drape);
                    dstCx = Mathf.Lerp(dstCx, dx, drape);
                }
                float dstHalfSpan = dstHw * tuneScaleX * local.Width(dstFrac, dstWaistFrac);
                float easeMargin = (isSide ? .0035f : .003f) + .0085f*SmoothStep01((dstHalfSpan/Math.Max(.025f,effSrcHw)-.72f)/.38f);
                float sl = srcCx - effSrcHw;
                float sr = srcCx + effSrcHw;
                float dCenter = dstCx + tuneOffX;
                float dl = dCenter - (dstHalfSpan + easeMargin);
                float dr = dCenter + (dstHalfSpan + easeMargin);

                float sc, dc;
                if (isSide)
                {
                    dl = dCenter - (dCenter-dl)*Math.Clamp(local.BackDepth,.7f,1.4f);
                    dr = dCenter + (dr-dCenter)*Math.Clamp(local.FrontDepth,.7f,1.4f);
                    float tfSrc = Mathf.Clamp01((frac - 0.12f) / 0.73f);
                    float tfDst = Mathf.Clamp01((dstFrac - 0.12f) / 0.73f);
                    float sSpan = Math.Max(0.04f, sr - sl);
                    float dSpan = Math.Max(0.04f, dr - dl);
                    sc = Mathf.Clamp(Mathf.Lerp(srcCoreTop, srcCoreBot, tfSrc), sl + 0.25f * sSpan, sr - 0.25f * sSpan);
                    dc = Mathf.Clamp(Mathf.Lerp(dstCoreTop + tuneOffX, dstCoreBot + tuneOffX, tfDst), dl + 0.25f * dSpan, dr - 0.25f * dSpan);
                }
                else
                {
                    sc = srcCx;
                    dc = dCenter;
                }

                rowSrcLeft[iy] = sl;
                rowSrcCore[iy] = sc;
                rowSrcRight[iy] = sr;
                rowDstLeft[iy] = dl;
                rowDstCore[iy] = dc;
                rowDstRight[iy] = dr;
                rawDstLeft[iy] = dl;
                rawDstRight[iy] = dr;
                rowBandFade[iy] = bandFade;
            }

            // In East/West side view, garments drawn for a busty source race naturally drape downward
            // from the front bust peak rather than vacuum-sealing into the concave underbust skin crease.
            if (isSide)
            {
                for (int iy = vyCount - 2; iy >= 0; iy--)
                {
                    if (fracRow[iy] >= 0.25f && fracRow[iy] <= 0.85f)
                    {
                        float dy = Math.Max(0.01f, ySrcRow[iy] - ySrcRow[iy + 1]);
                        float drapedFront = rowSrcRight[iy + 1] - dy * 0.52f;
                        if (rowSrcRight[iy] < drapedFront)
                            rowSrcRight[iy] = drapedFront;
                    }
                }
            }

            // Light 1-pass smoothing on source edges preserves concave waist minima while removing 1px jitter;
            // envelope-guarded smoothing on target edges prevents shaving inward below convex shoulders/busts.
            SmoothVerticalRows(rowSrcLeft, passes: 1);
            SmoothVerticalRows(rowSrcCore, passes: 3);
            SmoothVerticalRows(rowSrcRight, passes: 1);
            SmoothVerticalRows(rowDstLeft, passes: 2);
            SmoothVerticalRows(rowDstCore, passes: 3);
            SmoothVerticalRows(rowDstRight, passes: 2);
            for (int iy = 0; iy < vyCount; iy++)
            {
                if (dstFracRow[iy] >= 0.05f && dstFracRow[iy] <= 0.95f)
                {
                    if (rowDstLeft[iy] > rawDstLeft[iy]) rowDstLeft[iy] = rawDstLeft[iy];
                    if (rowDstRight[iy] < rawDstRight[iy]) rowDstRight[iy] = rawDstRight[iy];
                }
            }
            SmoothVerticalRows(rowBandFade, passes: 3);

            var xCol = new float[vxCount];
            var xSmoothTmp = new float[vxCount];
            for (int iy = 0; iy < vyCount; iy++)
            {
                float v = vRow[iy];
                float yFinal = yRow[iy];
                float sl = rowSrcLeft[iy];
                float sc = rowSrcCore[iy];
                float sr = rowSrcRight[iy];
                float dl = rowDstLeft[iy];
                float dc = rowDstCore[iy];
                float dr = rowDstRight[iy];
                float bandFade = rowBandFade[iy];

                float sLeftW = Math.Max(0.020f, sc - sl);
                float sRightW = Math.Max(0.020f, sr - sc);
                float dLeftW = Math.Max(0.020f, dc - dl);
                float dRightW = Math.Max(0.020f, dr - dc);

                float rawScaleL = Mathf.Clamp(dLeftW / sLeftW, 0.28f, 5.8f);
                float rawScaleR = Mathf.Clamp(dRightW / sRightW, 0.28f, 5.8f);
                float scaleL = rawScaleL;
                float scaleR = rawScaleR;
                if (stiffness > 0.001f)
                {
                    float protoL = rawScaleL < tuneScaleX ? tuneScaleX : Mathf.Max(rawScaleL * 0.88f, avgRawScaleX);
                    float protoR = rawScaleR < tuneScaleX ? tuneScaleX : Mathf.Max(rawScaleR * 0.88f, avgRawScaleX);
                    scaleL = Mathf.Clamp(Mathf.Lerp(rawScaleL, protoL, stiffness), 0.28f, 5.8f);
                    scaleR = Mathf.Clamp(Mathf.Lerp(rawScaleR, protoR, stiffness), 0.28f, 5.8f);
                }
                float shiftX = dc - sc;

                for (int ix = 0; ix < vxCount; ix++)
                {
                    float u = Column(ix);
                    float xImgSrc = u;

                    float distFromCore, sideSpan, scaleX, sign;
                    if (xImgSrc < sc)
                    {
                        distFromCore = sc - xImgSrc;
                        sideSpan = sLeftW;
                        scaleX = scaleL;
                        sign = -1f;
                    }
                    else
                    {
                        distFromCore = xImgSrc - sc;
                        sideSpan = sRightW;
                        scaleX = scaleR;
                        sign = 1f;
                    }

                    float plateauRadius = Math.Max(0.030f, sideSpan * 1.05f);
                    float transW = Math.Max(0.030f, plateauRadius * 0.43f);
                    // When expanding (scaleX >= 1), damp outer sleeves/cloaks to prevent bell-ballooning;
                    // when shrinking (scaleX < 1), shrink outer bust/pocket overhangs proportionally with the body!
                    float outerScale = scaleX >= 1f
                        ? Mathf.Clamp(1f / MathF.Pow(scaleX, 0.72f), 0.46f, 0.96f)
                        : Mathf.Max(0.38f, scaleX * 0.95f);
                    if (stiffness > 0.001f)
                    {
                        outerScale = Mathf.Lerp(outerScale, 1f, stiffness * 0.65f);
                    }

                    // At large size ratios the full torso must still expand. Outside the
                    // body, shorten the transition to avoid inflating sleeves and ribbons.
                    transW /= Math.Max(1f, scaleX*.58f);
                    float excess = MathF.Max(0f, distFromCore - plateauRadius);
                    float mappedDist = excess <= 0f
                        ? distFromCore * scaleX
                        : plateauRadius * scaleX
                          + outerScale * excess
                          + (scaleX - outerScale) * transW * (1f - MathF.Exp(-excess / transW));

                    float radialFade = excess <= 0f
                        ? 1f
                        : 1f / (1f + MathF.Pow(excess / Math.Max(0.10f, plateauRadius * 1.7f), 2.2f));


                    float xMapped = dc + sign * mappedDist;
                    float xShiftOnly = xImgSrc + shiftX * radialFade;
                    float xTarget = Mathf.Lerp(xShiftOnly, xMapped, bandFade);

                    xCol[ix] = Mathf.Lerp(xImgSrc, xTarget, strength);
                }

                if (isSide && strength > 0)
                {
                    xSmoothTmp[0] = xCol[0];
                    xSmoothTmp[vxCount - 1] = xCol[vxCount - 1];
                    for (int ix = 1; ix < vxCount - 1; ix++)
                        xSmoothTmp[ix] = Mathf.Lerp(xCol[ix], Mathf.Lerp(xCol[ix-1], xCol[ix+1],
                            (Column(ix)-Column(ix-1))/(Column(ix+1)-Column(ix-1))), .25f*strength);
                    Array.Copy(xSmoothTmp, xCol, vxCount);
                }

                // Enforce strict monotonic increase in xImg as ix increases (guarantees dx > 0 everywhere)
                EnforceMonotonicAscending(xCol, -.5f, 1.5f, .002f);

                float worldZ = ((1f - yFinal) - 0.5f) * quadH;
                for (int ix = 0; ix < vxCount; ix++)
                {
                    float u = Column(ix);
                    float worldX = (xCol[ix] - 0.5f) * quadW;
                    if (flipX) worldX = -worldX;

                    int idx = iy * vxCount + ix;
                    verts[idx] = new Vector3(worldX, 0f, worldZ);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            var tris = BuildTriangles(flipX);

            // For an attached stocking, follow a curved seam instead of
            // slicing the print on a horizontal line. Limit the shift to the lower panel.
            if (legToBean && local.PelvisEnd < 1 && local.HemArc != 0)
            {
                src.Sample(maxSrcTorsoFrac, out float mid, out float span);
                float lift = Math.Clamp(local.HemArc, 0, .04f) * SmoothStep01(strength);
                for (int i=0; i<vertCount; i++)
                {
                    float r = Math.Clamp((uvs[i].x-mid)/Math.Max(.07f,span),-1f,1f);
                    float delta = r*r*lift*SmoothStep01(1-(uvs[i].y-vMin)/.14f);
                    uvs[i].y += delta;
                }
            }
            if (strength > 0)
                ShapeRelaxation.Apply(verts, uvs, tris, vxCount, quadW, quadH, flipX, src,
                    garment, local, stiffness, strength);
            if (isSide && strength > 0 && src.SideArtDegrees != 0 &&
                src.SideArtDegrees != dst.SideArtDegrees)
                AlignSideSource(dst, verts, quadW, quadH, flipX, src.SideArtDegrees * strength);
            return new FitGrid(verts, uvs, tris);
        }

        private static int[] BuildTriangles(bool flipX)
        {
            const int vxCount = GridX + 1;
            var tris = new int[GridX * GridY * 6];
            int t = 0;
            for (int iy = 0; iy < GridY; iy++)
            {
                for (int ix = 0; ix < GridX; ix++)
                {
                    int bl = iy * vxCount + ix;
                    int br = bl + 1;
                    int tl = bl + vxCount;
                    int tr = tl + 1;

                    if (!flipX)
                    {
                        tris[t++] = bl; tris[t++] = tl; tris[t++] = tr;
                        tris[t++] = bl; tris[t++] = tr; tris[t++] = br;
                    }
                    else
                    {
                        tris[t++] = bl; tris[t++] = tr; tris[t++] = tl;
                        tris[t++] = bl; tris[t++] = br; tris[t++] = tr;
                    }
                }
            }
            return tris;
        }

        // Preserve the native illustration, including the skirt or plate below
        // the torso. In particular, the hip of a legged wearer is not the
        // bottom of a legless source. Register at the upper torso, then perform
        // a single world-space translation, rotation and uniform scale.
        private static FitGrid BuildProportional(DirSilhouette src, DirSilhouette dst,
            float width, float height, bool flipped, float degrees, float strength,
            float multiplier, float offX, float offY)
        {
            const float pivot = .12f;
            src.Sample(pivot, out float sourceX, out _);
            dst.Sample(pivot, out float targetX, out _);
            float sourceY = src.YTop + pivot * src.Height;
            float targetY = dst.YTop + pivot * dst.Height;
            float px = (Mathf.Lerp(sourceX, targetX + offX, strength) - .5f) * width;
            float pz = (.5f - Mathf.Lerp(sourceY, targetY + offY, strength)) * height;
            float scale = Mathf.Lerp(1f, Math.Clamp(multiplier, .45f, 1.8f), strength);
            float radians = degrees * strength * (MathF.PI / 180f);
            float c = MathF.Cos(radians) * scale, s = MathF.Sin(radians) * scale;
            var vertices = new Vector3[(GridX + 1) * (GridY + 1)];
            var uv = new Vector2[vertices.Length];
            for (int row = 0; row <= GridY; row++)
            for (int col = 0; col <= GridX; col++)
            {
                int index = row * (GridX + 1) + col;
                float u = (float)col / GridX, v = (float)row / GridY;
                float x = (u - sourceX) * width, z = (v - 1f + sourceY) * height;
                float worldX = px + c*x - s*z;
                vertices[index] = new Vector3(flipped ? -worldX : worldX, 0, pz + s*x + c*z);
                uv[index] = new Vector2(u, v);
            }
            return new FitGrid(vertices, uv, BuildTriangles(flipped));
        }

        // Apply one rigid correction to the fitted garment, not the wearer or its UVs.
        // The mid-torso pivot keeps the collar registered while the hem swings
        // into alignment. West has already been mirrored by the base mesh.
        private static void AlignSideSource(DirSilhouette dst, Vector3[] vertices,
            float width, float height, bool flipped, float degrees)
        {
            const float pivot = .49f;
            dst.Sample(pivot, out float center, out _);
            float sign = flipped ? -1f : 1f;
            float px = (center - .5f) * width * sign;
            float pz = (.5f - dst.YTop - pivot * dst.Height) * height;
            float angle = degrees * sign * (MathF.PI / 180f);
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            for (int i = 0; i < vertices.Length; i++)
            {
                float x = vertices[i].x - px, z = vertices[i].z - pz;
                vertices[i].x = px + c*x - s*z;
                vertices[i].z = pz + s*x + c*z;
            }
        }

        private static float SmoothStep01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        private static void SmoothVerticalRows(float[] arr, int passes)
        {
            int n = arr.Length;
            if (n < 3 || passes <= 0)
                return;

            for (int p = 0; p < passes; p++)
            {
                float prev = arr[0];
                arr[0] = 0.75f * arr[0] + 0.25f * arr[1];
                for (int i = 1; i < n - 1; i++)
                {
                    float cur = arr[i];
                    arr[i] = 0.25f * prev + 0.50f * cur + 0.25f * arr[i + 1];
                    prev = cur;
                }
                arr[n - 1] = 0.25f * prev + 0.75f * arr[n - 1];
            }
        }

        private static void EnforceMonotonicAscending(float[] arr, float lo, float hi, float minStep)
        {
            int n = arr.Length;
            arr[0] = Mathf.Clamp(arr[0], lo, hi - minStep * (n - 1));
            for (int i = 1; i < n; i++)
                if (arr[i] < arr[i - 1] + minStep) arr[i] = arr[i - 1] + minStep;
            if (arr[n - 1] > hi)
            {
                arr[n - 1] = hi;
                for (int i = n - 2; i >= 0; i--)
                    if (arr[i] > arr[i + 1] - minStep) arr[i] = arr[i + 1] - minStep;
            }
        }

        private static void EnforceMonotonicDescending(float[] arr, float lo, float hi, float minStep)
        {
            int n = arr.Length;
            arr[0] = Mathf.Clamp(arr[0], lo + minStep * (n - 1), hi);
            for (int i = 1; i < n; i++)
                if (arr[i] > arr[i - 1] - minStep) arr[i] = arr[i - 1] - minStep;
            if (arr[n - 1] < lo)
            {
                arr[n - 1] = lo;
                for (int i = n - 2; i >= 0; i--)
                    if (arr[i] < arr[i + 1] + minStep) arr[i] = arr[i + 1] + minStep;
            }
        }
    }
}

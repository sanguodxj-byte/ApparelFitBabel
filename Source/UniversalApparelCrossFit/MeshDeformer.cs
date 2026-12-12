using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace UniversalApparelCrossFit
{
    public readonly struct MeshCacheKey : IEquatable<MeshCacheKey>
    {
        public readonly string SrcRace;
        public readonly string SrcBt;
        public readonly string DstRace;
        public readonly string DstBt;
        public readonly string TuningKey;
        public readonly int StrengthBucket;
        public readonly int QuadWBucket;
        public readonly int QuadHBucket;

        public MeshCacheKey(string srcRace, string srcBt, string dstRace, string dstBt, string tuningKey, float strength, float quadW, float quadH)
        {
            SrcRace = srcRace ?? "";
            SrcBt = srcBt ?? "";
            DstRace = dstRace ?? "";
            DstBt = dstBt ?? "";
            TuningKey = tuningKey ?? "";
            StrengthBucket = Mathf.RoundToInt(Mathf.Clamp01(strength) * 100f);
            QuadWBucket = Mathf.RoundToInt(quadW * 100f);
            QuadHBucket = Mathf.RoundToInt(quadH * 100f);
        }

        public bool Equals(MeshCacheKey other) =>
            StrengthBucket == other.StrengthBucket &&
            QuadWBucket == other.QuadWBucket &&
            QuadHBucket == other.QuadHBucket &&
            SrcRace == other.SrcRace &&
            SrcBt == other.SrcBt &&
            DstRace == other.DstRace &&
            DstBt == other.DstBt &&
            TuningKey == other.TuningKey;

        public override bool Equals(object obj) => obj is MeshCacheKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(SrcRace, SrcBt, DstRace, DstBt, TuningKey, StrengthBucket, QuadWBucket, QuadHBucket);
    }

    public static class MeshDeformer
    {
        private const int GridX = 16;
        private const int GridY = 24;
        private const float DefaultQuadSize = 1.5f;

        private static readonly Dictionary<MeshCacheKey, GraphicMeshSet> Cache = new();

        public static int CachedPairCount => Cache.Count;

        public static void ClearCache()
        {
            Cache.Clear();
        }

        public static GraphicMeshSet GetOrBuild(
            string apparelDefName,
            RaceProfile srcRace, string srcBt, BodyTypeSilhouette srcSil,
            RaceProfile dstRace, string dstBt, BodyTypeSilhouette dstSil,
            float strength, float baseQuadW = 0f, float baseQuadH = 0f)
        {
            float drawW = baseQuadW > 0.1f ? baseQuadW : DefaultQuadSize * Math.Max(0.5f, dstRace.DrawScaleX);
            float drawH = baseQuadH > 0.1f ? baseQuadH : DefaultQuadSize * Math.Max(0.5f, dstRace.DrawScaleZ);

            var tuning = ProfileDatabase.ResolveTuning(apparelDefName, dstRace.DefName, dstBt, out string tuningKey, srcRace.DefName);

            var key = new MeshCacheKey(srcRace.DefName, srcBt, dstRace.DefName, dstBt, tuningKey, strength, drawW, drawH);
            if (Cache.TryGetValue(key, out var existing))
                return existing;

            Mesh mNorth = BuildDeformedQuad(srcSil.ForRot(Rot4.North), dstSil.ForRot(Rot4.North), Rot4.North, drawW, drawH, flipX: false, strength, tuning);
            Mesh mEast  = BuildDeformedQuad(srcSil.ForRot(Rot4.East),  dstSil.ForRot(Rot4.East),  Rot4.East,  drawW, drawH, flipX: false, strength, tuning);
            Mesh mSouth = BuildDeformedQuad(srcSil.ForRot(Rot4.South), dstSil.ForRot(Rot4.South), Rot4.South, drawW, drawH, flipX: false, strength, tuning);
            Mesh mWest  = BuildDeformedQuad(srcSil.ForRot(Rot4.West),  dstSil.ForRot(Rot4.West),  Rot4.West,  drawW, drawH, flipX: true,  strength, tuning);

            var meshSet = new GraphicMeshSet(mNorth, mEast, mSouth, mWest);
            Cache[key] = meshSet;
            return meshSet;
        }

        private static Mesh BuildDeformedQuad(
            DirSilhouette src, DirSilhouette dst,
            Rot4 rot,
            float quadW, float quadH,
            bool flipX, float defaultStrength, TuningOverride tuning)
        {
            float tuneOffX = 0f, tuneOffY = 0f, tuneScaleX = 1f, tuneScaleY = 1f, strength = defaultStrength;
            if (tuning != null)
            {
                tuning.GetForRot(rot, defaultStrength, out tuneOffX, out tuneOffY, out tuneScaleX, out tuneScaleY, out strength);
                tuneScaleX = Mathf.Clamp(tuneScaleX, 0.5f, 1.8f);
                tuneScaleY = Mathf.Clamp(tuneScaleY, 0.5f, 1.8f);
            }
            float dstCenterY = 0.5f * (dst.YTop + dst.YBot);
            int vxCount = GridX + 1;
            int vyCount = GridY + 1;
            int vertCount = vxCount * vyCount;

            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var norms = new Vector3[vertCount];

            // Precompute strictly monotonic vertical mapping yRow[0..GridY] (top=0 -> bottom=1)
            // Note: iy=0 is v=0 (bottom, yImg=1), iy=GridY is v=1 (top, yImg=0)
            var yRow = new float[vyCount];
            var fracRow = new float[vyCount];
            for (int iy = 0; iy < vyCount; iy++)
            {
                float v = (float)iy / GridY;
                float yImgSrc = 1f - v;
                float frac = (yImgSrc - src.YTop) / src.Height;
                fracRow[iy] = frac;

                float yImgDst;
                if (frac < 0f)
                {
                    float topRatio = dst.YTop / Math.Max(0.05f, src.YTop);
                    yImgDst = yImgSrc * Mathf.Clamp(topRatio, 0.7f, 1.3f);
                }
                else if (frac > 1f)
                {
                    float srcRem = Math.Max(0.04f, 1f - src.YBot);
                    float dstRem = Math.Max(0.04f, 1f - dst.YBot);
                    yImgDst = dst.YBot + (yImgSrc - src.YBot) * Mathf.Clamp(dstRem / srcRem, 0.45f, 1.45f);
                }
                else
                {
                    yImgDst = dst.YTop + frac * dst.Height;
                }

                yImgDst = dstCenterY + (yImgDst - dstCenterY) * tuneScaleY + tuneOffY;

                float vGuard = SmoothStep01(Mathf.Min(yImgSrc, 1f - yImgSrc) / 0.04f);
                yRow[iy] = Mathf.Clamp(Mathf.Lerp(yImgSrc, yImgDst, strength * vGuard), 0.002f, 0.998f);
            }
            // Enforce strict monotonic decrease in yImg as iy increases (guarantees dy > 0 everywhere)
            EnforceMonotonicDescending(yRow, 0.002f, 0.998f, 0.004f);

            var xCol = new float[vxCount];
            for (int iy = 0; iy < vyCount; iy++)
            {
                float v = (float)iy / GridY;
                float yFinal = yRow[iy];
                float frac = fracRow[iy];

                src.Sample(frac, out float srcCx, out float srcHw);
                dst.Sample(frac, out float dstCx, out float dstHw);

                float scaleX = Mathf.Clamp((dstHw / Math.Max(0.03f, srcHw)) * tuneScaleX, 0.32f, 3.2f);
                float shiftX = (dstCx + tuneOffX) - srcCx;

                float bandFade = 1f;
                if (frac < 0f) bandFade = Mathf.Clamp01(1f + frac * 1.5f);
                else if (frac > 1f) bandFade = Mathf.Clamp01(1f - (frac - 1f) * 1.2f);

                float plateauRadius = Math.Max(0.035f, srcHw * 1.04f);
                float transW = Math.Max(0.035f, srcHw * 0.45f);
                float outerScale = scaleX >= 1f
                    ? Mathf.Clamp(1f / MathF.Pow(scaleX, 0.72f), 0.46f, 0.96f)
                    : Mathf.Max(0.72f, MathF.Sqrt(scaleX));

                for (int ix = 0; ix < vxCount; ix++)
                {
                    float u = (float)ix / GridX;
                    float xImgSrc = u;

                    float delta = xImgSrc - srcCx;
                    float distFromCenter = MathF.Abs(delta);
                    float sign = delta >= 0f ? 1f : -1f;
                    float excess = MathF.Max(0f, distFromCenter - plateauRadius);

                    // C1-continuous, strictly monotonic radial displacement: exact torso fit inside plateauRadius,
                    // smoothly decaying marginal stretch to outerScale on wide cloaks/sleeves to prevent bell-ballooning.
                    float mappedDist = excess <= 0f
                        ? distFromCenter * scaleX
                        : plateauRadius * scaleX
                          + outerScale * excess
                          + (scaleX - outerScale) * transW * (1f - MathF.Exp(-excess / transW));

                    float radialFade = excess <= 0f
                        ? 1f
                        : 1f / (1f + MathF.Pow(excess / Math.Max(0.10f, srcHw * 1.8f), 2.2f));
                    float hGuard = SmoothStep01(Mathf.Min(xImgSrc, 1f - xImgSrc) / 0.045f);

                    float xMapped = (dstCx + tuneOffX) + sign * mappedDist;
                    float xShiftOnly = xImgSrc + shiftX * radialFade;
                    float xTarget = Mathf.Lerp(xShiftOnly, xMapped, bandFade);

                    xCol[ix] = Mathf.Clamp(Mathf.Lerp(xImgSrc, xTarget, strength * hGuard), 0.002f, 0.998f);
                }
                // Enforce strict monotonic increase in xImg as ix increases (guarantees dx > 0 everywhere)
                EnforceMonotonicAscending(xCol, 0.002f, 0.998f, 0.004f);

                float worldZ = ((1f - yFinal) - 0.5f) * quadH;
                for (int ix = 0; ix < vxCount; ix++)
                {
                    float u = (float)ix / GridX;
                    float worldX = (xCol[ix] - 0.5f) * quadW;
                    if (flipX) worldX = -worldX;

                    int idx = iy * vxCount + ix;
                    verts[idx] = new Vector3(worldX, 0f, worldZ);
                    uvs[idx] = new Vector2(u, v);
                    norms[idx] = Vector3.up;
                }
            }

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

            var mesh = new Mesh
            {
                name = $"HACF_Quad_{(flipX ? "W" : "N")}",
                vertices = verts,
                uv = uvs,
                normals = norms,
                triangles = tris
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static float SmoothStep01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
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

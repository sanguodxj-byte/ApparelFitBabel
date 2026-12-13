using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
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

        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(SrcRace);
            hc.Add(SrcBt);
            hc.Add(DstRace);
            hc.Add(DstBt);
            hc.Add(TuningKey);
            hc.Add(StrengthBucket);
            hc.Add(QuadWBucket);
            hc.Add(QuadHBucket);
            return hc.ToHashCode();
        }
    }

    public static class MeshDeformer
    {
        private const float DefaultQuadSize = 1.5f;

        private sealed class DeformedMeshMeta
        {
            public readonly int MeshId;
            public readonly Vector2 QuadSize;
            public readonly bool Flipped;
            public readonly Vector3[] RestVertices;
            public readonly Vector2[] UVs;
            public readonly int[] Triangles;

            public DeformedMeshMeta(int meshId, Vector2 quadSize, bool flipped, Vector3[] restVertices, Vector2[] uvs, int[] triangles)
            {
                MeshId = meshId;
                QuadSize = quadSize;
                Flipped = flipped;
                RestVertices = restVertices;
                UVs = uvs;
                Triangles = triangles;
            }
        }

        private static readonly Dictionary<MeshCacheKey, GraphicMeshSet> Cache = new();
        private static readonly ConditionalWeakTable<Mesh, DeformedMeshMeta> MeshMetaTable = new();
        private static readonly FieldInfo MeshPoolMetaField = AccessTools.Field(typeof(MeshPool), "meshMetaData");
        private static int nextMeshId;

        public static int CachedPairCount => Cache.Count;

        public static void ClearCache()
        {
            foreach (var set in Cache.Values) ReleaseMetadata(set);
            Cache.Clear();
        }

        internal static void InvalidateTuning(string key)
        {
            string prefix = key + "|";
            var removed = new List<MeshCacheKey>();
            foreach (var pair in Cache)
                if (pair.Key.TuningKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    removed.Add(pair.Key);
            foreach (var cacheKey in removed)
            {
                ReleaseMetadata(Cache[cacheKey]);
                Cache.Remove(cacheKey);
            }
        }

        private static void ReleaseMetadata(GraphicMeshSet set)
        {
            if (set == null) return;
            try
            {
                if (MeshPoolMetaField?.GetValue(null) is not Dictionary<Mesh, MeshPool.MeshMetaData> meta) return;
                for (int i = 0; i < 4; i++)
                {
                    Mesh mesh = set.MeshAt(new Rot4(i));
                    if (mesh != null) meta.Remove(mesh);
                }
            }
            catch (Exception) { }
        }

        public static bool TryGetDeformedMeshInfo(
            Mesh mesh,
            out int meshId,
            out Vector2 quadSize,
            out bool flipped,
            out Vector3[] restVertices,
            out Vector2[] uvs,
            out int[] triangles)
        {
            if (mesh != null && MeshMetaTable.TryGetValue(mesh, out DeformedMeshMeta meta))
            {
                meshId = meta.MeshId;
                quadSize = meta.QuadSize;
                flipped = meta.Flipped;
                restVertices = meta.RestVertices;
                uvs = meta.UVs;
                triangles = meta.Triangles;
                return true;
            }

            meshId = 0;
            quadSize = default;
            flipped = false;
            restVertices = null;
            uvs = null;
            triangles = null;
            return false;
        }

        public static int GetDeformedMeshId(Mesh mesh)
        {
            return mesh != null && MeshMetaTable.TryGetValue(mesh, out DeformedMeshMeta meta)
                ? meta.MeshId
                : 0;
        }

        internal static GraphicMeshSet GetOrBuild(in FitPlan plan, float strength, float baseQuadW, float baseQuadH)
        {
            var (apparelDefName, srcRace, srcBt, srcSil, dstRace, dstBt, dstSil, tuning, tuningKey, garment, regions) = plan;
            float drawW = baseQuadW > 0.1f ? baseQuadW : DefaultQuadSize * Math.Max(0.5f, dstRace.DrawScaleX);
            float drawH = baseQuadH > 0.1f ? baseQuadH : DefaultQuadSize * Math.Max(0.5f, dstRace.DrawScaleZ);

            tuningKey += "|" + garment.Kind;
            if (regions != null || garment.Cuts != null || garment.PelvisEnd < 1f) tuningKey += "|" + apparelDefName;
            var key = new MeshCacheKey(srcRace.DefName, srcBt, dstRace.DefName, dstBt, tuningKey, strength, drawW, drawH);
            if (Cache.TryGetValue(key, out var existing))
                return existing;

            Mesh mNorth = BuildDeformedQuad(srcSil.ForRot(Rot4.North), dstSil.ForRot(Rot4.North), srcSil.WaistFrac, dstSil.WaistFrac, Rot4.North, drawW, drawH, flipX: false, strength, tuning, garment, srcBt, regions);
            Mesh mEast  = BuildDeformedQuad(srcSil.ForRot(Rot4.East),  dstSil.ForRot(Rot4.East),  srcSil.WaistFrac, dstSil.WaistFrac, Rot4.East,  drawW, drawH, flipX: false, strength, tuning, garment, srcBt, regions);
            Mesh mSouth = BuildDeformedQuad(srcSil.ForRot(Rot4.South), dstSil.ForRot(Rot4.South), srcSil.WaistFrac, dstSil.WaistFrac, Rot4.South, drawW, drawH, flipX: false, strength, tuning, garment, srcBt, regions);
            Mesh mWest  = BuildDeformedQuad(srcSil.ForRot(Rot4.West),  dstSil.ForRot(Rot4.West),  srcSil.WaistFrac, dstSil.WaistFrac, Rot4.West,  drawW, drawH, flipX: true,  strength, tuning, garment, srcBt, regions);

            var meshSet = new GraphicMeshSet(mNorth, mEast, mSouth, mWest);
            Cache[key] = meshSet;
            return meshSet;
        }

        private static Mesh BuildDeformedQuad(
            DirSilhouette src, DirSilhouette dst, float srcWaistFrac, float dstWaistFrac, Rot4 rot,
            float quadW, float quadH, bool flipX, float defaultStrength,
            TuningOverride tuning, Garment garment, string sourceType, FitTarget regions)
        {
            FitGrid grid = FitSolver.Build(src, dst, srcWaistFrac, dstWaistFrac, rot,
                quadW, quadH, flipX, defaultStrength, tuning, garment,
                sourceType, regions?.For(rot));
            var verts = grid.Vertices;
            var uvs = grid.UV;
            var tris = grid.Triangles;
            var norms = new Vector3[verts.Length];
            Array.Fill(norms, Vector3.up);
            int meshId = Interlocked.Increment(ref nextMeshId);
            var quadSize = new Vector2(quadW, quadH);
            var mesh = new Mesh
            {
                name = $"HACF_Quad_{(flipX ? "W" : "N")}_{meshId}",
                vertices = verts,
                uv = uvs,
                normals = norms,
                triangles = tris
            };
            mesh.RecalculateBounds();
            MeshPool.EnsureMetaDataCached(mesh, quadSize, flipX);
            MeshMetaTable.Add(mesh, new DeformedMeshMeta(meshId, quadSize, flipX, verts, uvs, tris));
            return mesh;
        }
    }
}

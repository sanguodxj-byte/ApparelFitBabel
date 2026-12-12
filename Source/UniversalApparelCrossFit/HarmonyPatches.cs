using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace UniversalApparelCrossFit
{
    public static class HarmonyPatches
    {
        private static readonly Dictionary<int, string> ApparelFallbackBodyType = new();

        public static void ApplyAll(Harmony harmony)
        {
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            TryPatchHarCanWear(harmony);
        }

        public static void ClearFallbackCache()
        {
            ApparelFallbackBodyType.Clear();
        }

        /// <summary>
        /// Clears deformed mesh &amp; fallback caches and forces all spawned humanlike pawns
        /// (and their portraits) to immediately rebuild apparel graphics so toggling any race
        /// reverts to or applies cross-fit without needing a reload.
        /// </summary>
        public static void RefreshActivePawnGraphics()
        {
            MeshDeformer.ClearCache();
            ApparelFallbackBodyType.Clear();

            if (Current.ProgramState != ProgramState.Playing || Find.Maps == null)
            {
                return;
            }

            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                var pawns = maps[m]?.mapPawns?.AllPawnsSpawned;
                if (pawns == null) continue;

                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    if (p?.RaceProps?.Humanlike != true) continue;

                    p.Drawer?.renderer?.SetAllGraphicsDirty();
                    PortraitsCache.SetDirty(p);
                }
            }
        }

        private static void TryPatchHarCanWear(Harmony harmony)
        {
            try
            {
                Type rrsType = AccessTools.TypeByName("AlienRace.RaceRestrictionSettings");
                if (rrsType == null)
                {
                    Log.Message("[UniversalApparelCrossFit] AlienRace.RaceRestrictionSettings not found (HAR not active); skipping CanWear patch.");
                    return;
                }

                MethodInfo canWear = AccessTools.Method(rrsType, "CanWear", new[] { typeof(ThingDef), typeof(ThingDef) });
                if (canWear != null)
                {
                    var postfix = new HarmonyMethod(typeof(HarmonyPatches), nameof(CanWear_Postfix));
                    harmony.Patch(canWear, postfix: postfix);
                    Log.Message("[UniversalApparelCrossFit] Patched AlienRace.RaceRestrictionSettings.CanWear for cross-race apparel.");
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[UniversalApparelCrossFit] Could not patch HAR CanWear: {ex.Message}");
            }
        }

        public static void CanWear_Postfix(ThingDef apparel, ThingDef race, ref bool __result)
        {
            if (__result || !CrossFitMod.Settings.UnlockCrossRaceWearing)
                return;
            if (apparel == null || race == null || !ProfileDatabase.Loaded)
                return;
            if (!CrossFitMod.Settings.IsRaceAdaptationEnabled(race.defName))
                return;

            string srcRace = ProfileDatabase.ResolveApparelSourceRace(apparel);
            if (srcRace != null && ProfileDatabase.HasRaceProfile(race))
            {
                __result = true;
            }
        }

        [HarmonyPatch(typeof(ApparelGraphicRecordGetter), nameof(ApparelGraphicRecordGetter.TryGetGraphicApparel))]
        public static class Patch_TryGetGraphicApparel
        {
            private static bool _inFallback;

            public static void Postfix(Apparel apparel, BodyTypeDef bodyType, bool forStatue, ref ApparelGraphicRecord rec, ref bool __result)
            {
                if (_inFallback || !CrossFitMod.Settings.EnableMeshDeformation || apparel?.def == null || !ProfileDatabase.Loaded)
                    return;

                Pawn wearer = apparel.Wearer;
                if (wearer?.def != null && !CrossFitMod.Settings.IsRaceAdaptationEnabled(wearer.def.defName))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return;
                }

                string srcRaceName = ProfileDatabase.ResolveApparelSourceRace(apparel.def);
                if (srcRaceName == null || !ProfileDatabase.Races.TryGetValue(srcRaceName, out var srcRace))
                    return;

                if (__result && rec.graphic != null && !IsMissingTexture(rec.graphic))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return;
                }

                foreach (string candBtName in srcRace.AdultBodyTypes)
                {
                    if (bodyType != null && string.Equals(candBtName, bodyType.defName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    BodyTypeDef candBt = DefDatabase<BodyTypeDef>.GetNamedSilentFail(candBtName);
                    if (candBt == null) continue;

                    _inFallback = true;
                    try
                    {
                        if (ApparelGraphicRecordGetter.TryGetGraphicApparel(apparel, candBt, forStatue, out ApparelGraphicRecord fallbackRec)
                            && fallbackRec.graphic != null
                            && !IsMissingTexture(fallbackRec.graphic))
                        {
                            rec = fallbackRec;
                            __result = true;
                            ApparelFallbackBodyType[apparel.thingIDNumber] = candBtName;
                            return;
                        }
                    }
                    finally
                    {
                        _inFallback = false;
                    }
                }
            }

            private static bool IsMissingTexture(Graphic g)
            {
                try
                {
                    return g.MatSingle == BaseContent.BadMat;
                }
                catch
                {
                    return false;
                }
            }
        }

        [HarmonyPatch(typeof(PawnRenderNode_Apparel), nameof(PawnRenderNode_Apparel.MeshSetFor))]
        public static class Patch_ApparelMeshSetFor
        {
            public static void Postfix(PawnRenderNode_Apparel __instance, Pawn pawn, ref GraphicMeshSet __result)
            {
                if (__result == null || !CrossFitMod.Settings.EnableMeshDeformation || !ProfileDatabase.Loaded)
                    return;
                if (pawn?.def == null || pawn.story?.bodyType == null)
                    return;
                if (!CrossFitMod.Settings.IsRaceAdaptationEnabled(pawn.def.defName))
                    return;

                Apparel apparel = __instance.apparel;
                if (apparel?.def?.apparel == null)
                    return;

                var layers = apparel.def.apparel.layers;
                if (layers == null || layers.Count == 0)
                    return;
                bool hasTorsoLayer = false;
                for (int i = 0; i < layers.Count; i++)
                {
                    var l = layers[i];
                    if (l == ApparelLayerDefOf.OnSkin || l == ApparelLayerDefOf.Middle || l == ApparelLayerDefOf.Shell)
                    {
                        hasTorsoLayer = true;
                        break;
                    }
                }
                if (!hasTorsoLayer || ProfileDatabase.ShouldSkipApparelDeform(apparel.def))
                    return;

                string dstRaceName = pawn.def.defName;
                string srcRaceName = ProfileDatabase.ResolveApparelSourceRace(apparel.def);
                if (string.IsNullOrEmpty(srcRaceName))
                    return;

                if (!ProfileDatabase.Races.TryGetValue(srcRaceName, out var srcRace) ||
                    !ProfileDatabase.Races.TryGetValue(dstRaceName, out var dstRace))
                    return;

                string dstBtName = pawn.story.bodyType.defName;
                if (!dstRace.TryGetBodyType(dstBtName, out string resolvedDstBt, out var dstSil))
                    return;

                string preferredSrcBt = ApparelFallbackBodyType.TryGetValue(apparel.thingIDNumber, out string fb)
                    ? fb
                    : dstBtName;
                if (!srcRace.TryGetBodyType(preferredSrcBt, out string resolvedSrcBt, out var srcSil))
                    return;

                // Skip when BOTH race AND race-owned bodyType match identically (unless an explicit target-race override exists)
                if (string.Equals(srcRaceName, dstRaceName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(resolvedSrcBt, resolvedDstBt, StringComparison.OrdinalIgnoreCase)
                    && !ProfileDatabase.HasExplicitTargetRaceTuning(apparel.def.defName, dstRaceName))
                    return;

                float baseW = 0f;
                float baseH = 0f;
                try
                {
                    Mesh southMesh = __result.MeshAt(Rot4.South);
                    if (southMesh != null)
                    {
                        Vector3 bSize = southMesh.bounds.size;
                        if (bSize.x > 0.1f && bSize.z > 0.1f)
                        {
                            baseW = bSize.x;
                            baseH = bSize.z;
                        }
                    }
                }
                catch { }

                __result = MeshDeformer.GetOrBuild(
                    apparel.def.defName,
                    srcRace, resolvedSrcBt, srcSil,
                    dstRace, resolvedDstBt, dstSil,
                    CrossFitMod.Settings.DeformStrength,
                    baseW, baseH);
            }
        }
    }
}

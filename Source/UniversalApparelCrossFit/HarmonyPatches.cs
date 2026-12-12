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
            Patch_TryGetGraphicApparel.ClearVariants();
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
            Patch_TryGetGraphicApparel.ClearVariants();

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
            if (__result || apparel == null || race == null)
                return;
            // Leave the original HAR verdict intact, including in AllLoadedRaces mode.
            if (FitRules.NativeOnlyForWearer(race.defName, apparel))
                return;
            if (!CrossFitMod.Settings.UnlockCrossRaceWearing || race.race == null ||
                !race.race.Humanlike || !apparel.IsApparel)
                return;

            // If user explicitly turned wearing restrictions back ON for the wearer race, respect native HAR rules
            if (CrossFitMod.Settings.IsRaceRestricted(race.defName))
                return;

            // Also respect native HAR rules if the apparel's owning race has restrictions turned ON
            string srcRace = ProfileDatabase.Loaded ? ProfileDatabase.ResolveApparelSourceRace(apparel) : null;
            if (!string.IsNullOrEmpty(srcRace))
            {
                if (CrossFitMod.Settings.IsRaceRestricted(srcRace))
                    return;
            }
            else if (apparel.modContentPack != null && !apparel.modContentPack.IsCoreMod)
            {
                var modRaces = ActiveRaceCatalog.GetLoadedRacesForMod(apparel.modContentPack);
                for (int i = 0; i < modRaces.Count; i++)
                {
                    if (CrossFitMod.Settings.IsRaceRestricted(modRaces[i]))
                        return;
                }
            }

            // When scope is AdaptedRacesOnly, only unlock between profiled races with adaptation enabled
            if (CrossFitMod.Settings.UnlockScope == CrossRaceUnlockScope.AdaptedRacesOnly)
            {
                if (!ProfileDatabase.Loaded)
                    return;
                if (!ProfileDatabase.HasRaceProfile(race) || !CrossFitMod.Settings.IsRaceAdaptationEnabled(race.defName))
                    return;
                if (string.IsNullOrEmpty(srcRace)
                    || !ProfileDatabase.Races.ContainsKey(srcRace)
                    || !CrossFitMod.Settings.IsRaceAdaptationEnabled(srcRace))
                    return;
            }

            // Default (AllLoadedRaces): unlock remaining eligible pairs.
            __result = true;
        }

        [HarmonyPatch(typeof(ApparelGraphicRecordGetter), nameof(ApparelGraphicRecordGetter.TryGetGraphicApparel))]
        public static class Patch_TryGetGraphicApparel
        {
            private static bool _inFallback;

            /// <summary>
            /// Pre-resolves bodyType fallback silently via ContentFinder(reportFailure: false) BEFORE vanilla
            /// GraphicDatabase.Get logs a red "Failed to find any textures at ..._Male" error when a Male/Hulk/Fat
            /// pawn wears Female-only (or single-bodyType) HAR apparel.
            /// </summary>
            public static bool Prefix(Apparel apparel, ref BodyTypeDef bodyType, out bool __state,
                bool forStatue, ref ApparelGraphicRecord rec, ref bool __result)
            {
                __state = false;
                if (_inFallback || !CrossFitMod.Settings.EnableMeshDeformation || apparel?.def?.apparel == null || bodyType == null || !ProfileDatabase.Loaded)
                    return true;

                Pawn wearer = apparel.Wearer;
                if (wearer?.def != null && (FitRules.NativeOnlyForWearer(wearer.def.defName, apparel.def)
                    || !CrossFitMod.Settings.IsRaceAdaptationEnabled(wearer.def.defName)))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return true;
                }

                string wornPath = apparel.WornGraphicPath;
                if (string.IsNullOrEmpty(wornPath))
                    return true;

                ApparelLayerDef lastLayer = apparel.def.apparel.LastLayer;
                if (lastLayer == ApparelLayerDefOf.Overhead
                    || lastLayer == ApparelLayerDefOf.EyeCover
                    || apparel.RenderAsPack()
                    || wornPath == BaseContent.PlaceholderImagePath
                    || wornPath == BaseContent.PlaceholderGearImagePath)
                {
                    return true;
                }

                string srcRaceName = ProfileDatabase.ResolveApparelSourceRace(apparel.def);
                if (srcRaceName == null || !ProfileDatabase.Races.TryGetValue(srcRaceName, out var srcRace))
                    return true;

                // Bind the actual variant before both the graphic and the mesh are resolved.
                // Only switch to an existing complete set. Partial/style-specific sprites
                // and non-torso graphics retain the original fallback code.
                ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                if (wearer?.def != null && wearer.DevelopmentalStage.Adult() &&
                    apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult) &&
                    CrossFitMod.Settings.DeformStrength > 0 &&
                    srcRaceName != wearer.def.defName && !ProfileDatabase.ShouldSkipApparelDeform(apparel.def) &&
                    apparel.def.apparel.layers?.Exists(l => l == ApparelLayerDefOf.OnSkin ||
                        l == ApparelLayerDefOf.Middle || l == ApparelLayerDefOf.Shell) == true &&
                    ProfileDatabase.Races.TryGetValue(wearer.def.defName, out var targetRace) &&
                    targetRace.Profiles.TryGetValue(bodyType.defName, out var target))
                {
                    string chosen = FitRules.Select(apparel.def.defName, srcRace, targetRace.DefName,
                        bodyType.defName, target, name => HasCompleteVariant(wornPath, name));
                    // Some HAR garments ship a single unsuffixed Graphic_Multi.
                    // Only use the catalogued fallback if a style hasn't provided a native variant.
                    var shared = FitRules.For(apparel.def.defName).SharedSource;
                    if (chosen == null && shared != null && srcRace.Profiles.ContainsKey(shared) &&
                        !HasAnyApparelTexture(wornPath + "_" + bodyType.defName) &&
                        HasThreeDirections(wornPath))
                    {
                        Shader shader = ShaderDatabase.Cutout;
                        if (!forStatue)
                        {
                            if (apparel.StyleDef?.graphicData?.shaderType != null)
                                shader = apparel.StyleDef.graphicData.shaderType.Shader;
                            else if (apparel.StyleDef?.UseWornGraphicMask ?? apparel.def.apparel.useWornGraphicMask)
                                shader = ShaderDatabase.CutoutComplex;
                        }
                        var g = GraphicDatabase.Get<Graphic_Multi>(wornPath,shader,apparel.def.graphicData.drawSize,apparel.DrawColor);
                        rec = new ApparelGraphicRecord(g,apparel);
                        ApparelFallbackBodyType[apparel.thingIDNumber] = shared;
                        __state = true;
                        __result = true;
                        return false;
                    }
                    if (chosen != null && chosen != bodyType.defName)
                    {
                        bodyType = DefDatabase<BodyTypeDef>.GetNamedSilentFail(chosen);
                        ApparelFallbackBodyType[apparel.thingIDNumber] = chosen;
                        __state = true;
                        return true;
                    }
                }

                if (HasAnyApparelTexture(wornPath + "_" + bodyType.defName))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return true;
                }

                bool isChildOnly = !apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult)
                    && apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Child);
                if (isChildOnly)
                {
                    if (BodyTypeDefOf.Child != null && bodyType != BodyTypeDefOf.Child
                        && HasAnyApparelTexture(wornPath + "_" + BodyTypeDefOf.Child.defName))
                    {
                        bodyType = BodyTypeDefOf.Child;
                        ApparelFallbackBodyType[apparel.thingIDNumber] = BodyTypeDefOf.Child.defName;
                        __state = true;
                    }
                    return true;
                }

                foreach (string candBtName in srcRace.AdultBodyTypes)
                {
                    if (string.Equals(candBtName, bodyType.defName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    BodyTypeDef candBt = DefDatabase<BodyTypeDef>.GetNamedSilentFail(candBtName);
                    if (candBt != null && HasAnyApparelTexture(wornPath + "_" + candBtName))
                    {
                        bodyType = candBt;
                        ApparelFallbackBodyType[apparel.thingIDNumber] = candBtName;
                        __state = true;
                        return true;
                    }
                }

                string[] commonFallbacks = { "Female", "Thin", "Male" };
                for (int i = 0; i < commonFallbacks.Length; i++)
                {
                    string candBtName = commonFallbacks[i];
                    if (string.Equals(candBtName, bodyType.defName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    BodyTypeDef candBt = DefDatabase<BodyTypeDef>.GetNamedSilentFail(candBtName);
                    if (candBt != null && HasAnyApparelTexture(wornPath + "_" + candBtName))
                    {
                        bodyType = candBt;
                        ApparelFallbackBodyType[apparel.thingIDNumber] = candBtName;
                        __state = true;
                        return true;
                    }
                }
                return true;
            }

            public static void Postfix(Apparel apparel, BodyTypeDef bodyType, bool forStatue, ref ApparelGraphicRecord rec, ref bool __result, bool __state)
            {
                if (_inFallback || !CrossFitMod.Settings.EnableMeshDeformation || apparel?.def == null || !ProfileDatabase.Loaded)
                    return;

                Pawn wearer = apparel.Wearer;
                if (wearer?.def != null && (FitRules.NativeOnlyForWearer(wearer.def.defName, apparel.def)
                    || !CrossFitMod.Settings.IsRaceAdaptationEnabled(wearer.def.defName)))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return;
                }

                string srcRaceName = ProfileDatabase.ResolveApparelSourceRace(apparel.def);
                if (srcRaceName == null || !ProfileDatabase.Races.TryGetValue(srcRaceName, out var srcRace))
                    return;

                if (__result && rec.graphic != null && !IsMissingTexture(rec.graphic))
                {
                    if (!__state)
                    {
                        ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    }
                    return;
                }

                // For Child bodyType on child-only apparel, do not fall back to unrelated Adult sprites
                bool isChildOnly = apparel.def.apparel != null
                    && !apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult)
                    && apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Child);
                if (isChildOnly && bodyType != BodyTypeDefOf.Child && BodyTypeDefOf.Child != null)
                {
                    _inFallback = true;
                    try
                    {
                        if (ApparelGraphicRecordGetter.TryGetGraphicApparel(apparel, BodyTypeDefOf.Child, forStatue, out ApparelGraphicRecord childRec)
                            && childRec.graphic != null
                            && !IsMissingTexture(childRec.graphic))
                        {
                            rec = childRec;
                            __result = true;
                            ApparelFallbackBodyType[apparel.thingIDNumber] = BodyTypeDefOf.Child.defName;
                            return;
                        }
                    }
                    finally
                    {
                        _inFallback = false;
                    }
                }
                if (isChildOnly)
                    return;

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

            private static readonly Dictionary<string,bool> CompleteVariants = new(StringComparer.OrdinalIgnoreCase);

            internal static void ClearVariants() => CompleteVariants.Clear();

            private static bool HasThreeDirections(string key) =>
                ContentFinder<Texture2D>.Get(key + "_south", reportFailure: false) != null &&
                ContentFinder<Texture2D>.Get(key + "_east", reportFailure: false) != null &&
                ContentFinder<Texture2D>.Get(key + "_north", reportFailure: false) != null;

            private static bool HasCompleteVariant(string path, string name)
            {
                string key = path + "_" + name;
                if (!CompleteVariants.TryGetValue(key, out bool ok))
                {
                    ok = DefDatabase<BodyTypeDef>.GetNamedSilentFail(name) != null && HasThreeDirections(key);
                    CompleteVariants[key] = ok;
                }
                return ok;
            }

            private static bool HasAnyApparelTexture(string basePath)
            {
                return ContentFinder<Texture2D>.Get(basePath + "_south", reportFailure: false) != null
                    || ContentFinder<Texture2D>.Get(basePath, reportFailure: false) != null
                    || ContentFinder<Texture2D>.Get(basePath + "_north", reportFailure: false) != null
                    || ContentFinder<Texture2D>.Get(basePath + "_east", reportFailure: false) != null
                    || ContentFinder<Texture2D>.Get(basePath + "_west", reportFailure: false) != null;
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

                if (FitRules.NativeOnlyForWearer(pawn.def.defName, apparel.def))
                {
                    ApparelFallbackBodyType.Remove(apparel.thingIDNumber);
                    return;
                }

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

                float defaultStiffness = ProfileDatabase.ResolveDefaultStiffness(apparel.def, pawn);

                __result = MeshDeformer.GetOrBuild(
                    apparel.def.defName,
                    srcRace, resolvedSrcBt, srcSil,
                    dstRace, resolvedDstBt, dstSil,
                    CrossFitMod.Settings.DeformStrength,
                    baseW, baseH, defaultStiffness);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
{
    public static class HarmonyPatches
    {
        public static void ApplyAll(Harmony harmony)
        {
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            TryPatchHarCanWear(harmony);
        }

        public static void ClearFallbackCache()
        {
            FitPlanResolver.Clear();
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
            ClearFallbackCache();
            RefreshPawns(null);
        }

        internal static void RefreshTuning(UserTuningEntry entry, bool remove = false)
        {
            ProfileDatabase.UpdateUserTuning(entry, remove);
            MeshDeformer.InvalidateTuning(ProfileDatabase.UserKey(entry));
            RefreshPawns(entry);
        }

        private static void RefreshPawns(UserTuningEntry scope)
        {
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
                    if (p?.RaceProps?.Humanlike != true || (scope != null && !Matches(p, scope))) continue;

                    p.Drawer?.renderer?.SetAllGraphicsDirty();
                    PortraitsCache.SetDirty(p);
                }
            }
        }

        private static bool Matches(Pawn pawn, UserTuningEntry scope)
        {
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            string race = pawn.def.defName;
            if (!string.IsNullOrEmpty(scope.TargetRaceDefName) &&
                !string.Equals(scope.TargetRaceDefName, race, comparison)) return false;
            string requested = pawn.story?.bodyType?.defName;
            if (!string.IsNullOrEmpty(scope.BodyTypeDefName) && !string.Equals(scope.BodyTypeDefName, requested, comparison)
                && (!ProfileDatabase.Races.TryGetValue(race, out var profile) ||
                    !profile.TryGetBodyType(requested, out var body, out _) || !string.Equals(scope.BodyTypeDefName, body, comparison)))
                return false;
            var worn = pawn.apparel?.WornApparel;
            if (worn == null || worn.Count == 0) return false;
            if (string.IsNullOrEmpty(scope.ApparelDefName)) return true;
            foreach (var item in worn)
                if (string.Equals(scope.ApparelDefName, item.def.defName, comparison)) return true;
            return false;
        }

        private static void TryPatchHarCanWear(Harmony harmony)
        {
            try
            {
                Type rrsType = AccessTools.TypeByName("AlienRace.RaceRestrictionSettings");
                if (rrsType == null)
                {
                    Log.Message("[ApparelFitBabel] AlienRace.RaceRestrictionSettings not found (HAR not active); skipping CanWear patch.");
                    return;
                }

                MethodInfo canWear = AccessTools.Method(rrsType, "CanWear", new[] { typeof(ThingDef), typeof(ThingDef) });
                if (canWear != null)
                {
                    var postfix = new HarmonyMethod(typeof(HarmonyPatches), nameof(CanWear_Postfix));
                    harmony.Patch(canWear, postfix: postfix);
                    Log.Message("[ApparelFitBabel] Patched AlienRace.RaceRestrictionSettings.CanWear for cross-race apparel.");
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Could not patch HAR CanWear: {ex.Message}");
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
            [ThreadStatic] private static bool _inFallback;

            /// <summary>
            /// Pre-resolves bodyType fallback silently via ContentFinder(reportFailure: false) BEFORE vanilla
            /// GraphicDatabase.Get logs a red "Failed to find any textures at ..._Male" error when a Male/Hulk/Fat
            /// pawn wears Female-only (or single-bodyType) HAR apparel.
            /// </summary>
            public static bool Prefix(Apparel apparel, ref BodyTypeDef bodyType, out string __state,
                bool forStatue, ref ApparelGraphicRecord rec, ref bool __result)
            {
                __state = null;
                if (_inFallback || bodyType == null || apparel == null) return true;
                Pawn wearer = apparel.Wearer;
                if (!forStatue) FitPlanResolver.Forget(apparel);
                if (!FitPlanResolver.TrySource(apparel, wearer, out var srcRace)) return true;
                __state = bodyType.defName;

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

                if (wearer?.def != null && wearer.DevelopmentalStage.Adult() &&
                    apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult) &&
                    CrossFitMod.Settings.DeformStrength > 0 && srcRace.DefName != wearer.def.defName &&
                    FitPlanResolver.TryTarget(apparel.def, wearer, bodyType.defName, out var targetRace,
                        out var targetBody, out var target))
                {
                    string chosen = FitRules.Select(apparel.def.defName, srcRace, targetRace.DefName,
                        targetBody, target, name => HasCompleteVariant(wornPath, name));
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
                        if (!forStatue) FitPlanResolver.Bind(apparel, __state, shared);
                        __result = true;
                        return false;
                    }
                    if (chosen != null && chosen != bodyType.defName)
                    {
                        bodyType = DefDatabase<BodyTypeDef>.GetNamedSilentFail(chosen);
                        if (!forStatue) FitPlanResolver.Bind(apparel, __state, chosen);
                        return true;
                    }
                }

                if (HasAnyApparelTexture(wornPath + "_" + bodyType.defName))
                {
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
                        if (!forStatue) FitPlanResolver.Bind(apparel, __state, BodyTypeDefOf.Child.defName);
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
                        if (!forStatue) FitPlanResolver.Bind(apparel, __state, candBtName);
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
                        if (!forStatue) FitPlanResolver.Bind(apparel, __state, candBtName);
                        return true;
                    }
                }
                return true;
            }

            public static void Postfix(Apparel apparel, BodyTypeDef bodyType, bool forStatue, ref ApparelGraphicRecord rec, ref bool __result, string __state)
            {
                if (_inFallback || __state == null || !FitPlanResolver.TrySource(apparel, apparel?.Wearer, out var srcRace))
                    return;
                if (__result && rec.graphic != null && !IsMissingTexture(rec.graphic)) return;
                if (!forStatue) FitPlanResolver.Forget(apparel);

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
                            if (!forStatue) FitPlanResolver.Bind(apparel, __state, BodyTypeDefOf.Child.defName);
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
                            if (!forStatue) FitPlanResolver.Bind(apparel, __state, candBtName);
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
                if (__result == null || !FitPlanResolver.TryResolve(__instance.apparel, pawn, out var plan)) return;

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

                __result = MeshDeformer.GetOrBuild(plan, CrossFitMod.Settings.DeformStrength, baseW, baseH);
            }
        }
    }
}

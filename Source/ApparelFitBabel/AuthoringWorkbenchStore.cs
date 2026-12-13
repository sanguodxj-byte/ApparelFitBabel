using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
{
    /// <summary>
    /// Explicit contributor authoring manager used ONLY inside `Dialog_CrossFitTuning`.
    /// Never runs automatically at startup or during pawn rendering.
    /// Produces and persists pure-numeric static JSON discovery bricks in Config/ApparelFitBabel/AuthoredProfiles.json.
    /// </summary>
    public static class AuthoringWorkbenchStore
    {
        private static readonly string[] StandardAdultBodyTypes = { "Thin", "Female", "Male", "Hulk", "Fat" };

        public static int CountAuthoredBricks()
        {
            CrossFitTuningExporter.HasAnyAuthoredBricks(
                out var races, out var pkgs, out var appOwners, out var garments, out var skips);
            return races.Count + pkgs.Count + appOwners.Count + garments.Count + skips.Count;
        }

        public static void RegisterAuthoredPackageBinding(string packageId, string sourceRaceDefName, bool persist = false)
        {
            if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(sourceRaceDefName))
                return;
            string key = packageId.Trim().ToLowerInvariant();
            if (key.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase))
                return;
            ProfileDatabase.PkgToRace[key] = sourceRaceDefName;
            ProfileDatabase.AuthoredPkgToRaceKeys.Add(key);
            if (persist) SaveAuthoredProfilesToDisk();
        }

        public static void RegisterAuthoredApparelOwner(string apparelDefName, string sourceRaceDefName, bool persist = false)
        {
            if (string.IsNullOrWhiteSpace(apparelDefName) || string.IsNullOrWhiteSpace(sourceRaceDefName))
                return;
            ProfileDatabase.ApparelOwner[apparelDefName] = sourceRaceDefName;
            ProfileDatabase.AuthoredApparelOwnerKeys.Add(apparelDefName);
            if (persist) SaveAuthoredProfilesToDisk();
        }

        public static void RegisterAuthoredSkipApparel(string apparelDefName, bool persist = false)
        {
            if (string.IsNullOrWhiteSpace(apparelDefName))
                return;
            ProfileDatabase.SkipDeformApparel.Add(apparelDefName);
            ProfileDatabase.AuthoredSkipDeformApparel.Add(apparelDefName);
            if (persist) SaveAuthoredProfilesToDisk();
        }

        /// <summary>
        /// Explicitly extracts a pure-numeric RaceProfile for the chosen humanlike race ThingDef
        /// when the user clicks "Author Race Profile" in the workbench.
        /// </summary>
        public static bool TryAuthorRaceFromDef(ThingDef raceDef, out RaceProfile profile, out string error)
        {
            profile = null;
            error = string.Empty;
            if (raceDef?.race == null || !raceDef.race.Humanlike || string.IsNullOrEmpty(raceDef.defName))
            {
                error = "Not a valid humanlike race ThingDef.";
                return false;
            }
            if (string.Equals(raceDef.defName, "Human", StringComparison.OrdinalIgnoreCase))
            {
                error = "Vanilla Human is built-in and does not need authoring.";
                return false;
            }

            ExtractHarMetadata(raceDef, out Vector2 drawSize, out List<string> harBodyTypes, out List<string> bodyPathHints);
            if (harBodyTypes.Count == 0)
                harBodyTypes.AddRange(StandardAdultBodyTypes);

            var alphaMap = new Dictionary<string, (byte[,] s, byte[,] e, byte[,] n)>(StringComparer.OrdinalIgnoreCase);
            var hashBuilder = new StringBuilder();

            foreach (string bt in harBodyTypes)
            {
                if (string.Equals(bt, "Child", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(bt, "Baby", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (TryFindRaceBodyTextures(raceDef, bt, bodyPathHints, out var sTex, out var eTex, out var nTex))
                {
                    byte[,] sa = AuthoringProfileExtractor.ReadTextureAlphaTopDown(sTex);
                    byte[,] ea = AuthoringProfileExtractor.ReadTextureAlphaTopDown(eTex);
                    byte[,] na = AuthoringProfileExtractor.ReadTextureAlphaTopDown(nTex);
                    if (sa != null && ea != null && na != null)
                    {
                        alphaMap[bt] = (sa, ea, na);
                        if (hashBuilder.Length > 0) hashBuilder.Append('-');
                        hashBuilder.Append(bt).Append(':').Append(AuthoringProfileExtractor.ComputeArtShapeHash(sa, ea, na));
                    }
                }
            }

            if (alphaMap.Count == 0)
            {
                error = $"Could not locate 3-direction body textures for {raceDef.defName}.";
                return false;
            }

            var rp = new RaceProfile
            {
                DefName = raceDef.defName,
                Label = !string.IsNullOrWhiteSpace(raceDef.label) ? GenText.CapitalizeFirst(raceDef.label.Trim()) : raceDef.defName,
                PackageId = raceDef.modContentPack?.PackageId?.ToLowerInvariant() ?? "",
                ModName = raceDef.modContentPack?.Name?.Trim() ?? "",
                DrawScaleX = drawSize.x > 0.1f ? (float)Math.Round(drawSize.x, 4) : 1f,
                DrawScaleZ = drawSize.y > 0.1f ? (float)Math.Round(drawSize.y, 4) : 1f,
                ArtShapeHash = ToShortHexHash(hashBuilder.ToString()),
                IsAuthored = true
            };

            foreach (string bt in harBodyTypes)
            {
                if (!alphaMap.TryGetValue(bt, out var grids)) continue;
                BodyTypeSilhouette sil = AuthoringProfileExtractor.ExtractBranchSilhouettes(grids.s, grids.e, grids.n, raceDef.defName);
                if (sil != null)
                {
                    rp.AdultBodyTypes.Add(bt);
                    rp.Profiles[bt] = sil;
                }
            }

            if (rp.Profiles.Count == 0)
            {
                error = $"Silhouette extraction yielded 0 valid body types for {raceDef.defName}.";
                return false;
            }

            ProfileDatabase.Races[rp.DefName] = rp;
            if (!string.IsNullOrEmpty(rp.PackageId) && raceDef.modContentPack != null &&
                !raceDef.modContentPack.IsCoreMod && !raceDef.modContentPack.IsOfficialMod)
            {
                RegisterAuthoredPackageBinding(rp.PackageId, rp.DefName, persist: false);
            }

            SaveAuthoredProfilesToDisk();
            ActiveRaceCatalog.InvalidateCache();
            HarmonyPatches.RefreshActivePawnGraphics();
            profile = rp;
            return true;
        }

        /// <summary>
        /// Infers the single default source race for an apparel mod package (`1 packageId -> 1 SourceRace`):
        /// 1. Existing ApparelOwner / PkgToRace
        /// 2. Same-package humanlike race
        /// 3. HAR raceRestriction (apparelList / whiteApparelList) or modDependencies mother HAR race
        /// 4. Generic Human proportion fallback ("Human")
        /// </summary>
        public static string InferPackageSourceRace(ThingDef apparelDef)
        {
            if (apparelDef == null) return "Human";
            string existing = ProfileDatabase.ResolveApparelSourceRace(apparelDef);
            if (!string.IsNullOrEmpty(existing)) return existing;

            var pack = apparelDef.modContentPack;
            if (pack == null || pack.IsCoreMod || pack.IsOfficialMod) return "Human";

            var sameModRaces = ActiveRaceCatalog.GetLoadedRacesForMod(pack);
            if (sameModRaces.Count > 0) return sameModRaces[0];

            List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (allDefs != null)
            {
                for (int i = 0; i < allDefs.Count; i++)
                {
                    ThingDef rd = allDefs[i];
                    if (rd?.race == null || !rd.race.Humanlike || rd.IsCorpse || string.Equals(rd.defName, "Human", StringComparison.OrdinalIgnoreCase))
                        continue;

                    object alienRace = GetMemberValue(rd, "alienRace");
                    object restriction = GetMemberValue(alienRace, "raceRestriction");
                    if (restriction == null) continue;

                    foreach (string listField in new[] { "apparelList", "whiteApparelList" })
                    {
                        if (GetMemberValue(restriction, listField) is not IEnumerable list) continue;
                        foreach (object item in list)
                        {
                            ThingDef ad = item as ThingDef ?? (item is string s ? DefDatabase<ThingDef>.GetNamedSilentFail(s) : null);
                            if (ad?.modContentPack != null && string.Equals(ad.modContentPack.PackageId, pack.PackageId, StringComparison.OrdinalIgnoreCase))
                                return rd.defName;
                        }
                    }
                }
            }

            var deps = pack.ModMetaData?.Dependencies;
            if (deps != null)
            {
                for (int d = 0; d < deps.Count; d++)
                {
                    string depPkg = deps[d]?.packageId?.ToLowerInvariant();
                    if (!string.IsNullOrEmpty(depPkg) &&
                        ProfileDatabase.PkgToRace.TryGetValue(depPkg, out string depRace) &&
                        !string.IsNullOrEmpty(depRace) &&
                        !string.Equals(depRace, "Human", StringComparison.OrdinalIgnoreCase))
                    {
                        return depRace;
                    }
                }
            }

            return "Human";
        }

        /// <summary>
        /// Explicitly binds an apparel's package (`1 packageId -> 1 SourceRace`) and extracts static numeric
        /// garment metadata (`kind`, `sharedSource`, shoe `cuts`, connected-stocking `pelvisEnd`/`hemArc`)
        /// when the contributor clicks "Author Apparel / Package" in the workbench.
        /// </summary>
        public static bool TryAuthorApparelAndPackage(
            ThingDef apparelDef,
            string sourceRaceDefName,
            out string resultSummary,
            out string error)
        {
            resultSummary = string.Empty;
            error = string.Empty;
            if (apparelDef?.apparel == null || string.IsNullOrEmpty(apparelDef.defName))
            {
                error = "Invalid apparel ThingDef.";
                return false;
            }

            string srcName = !string.IsNullOrWhiteSpace(sourceRaceDefName)
                ? sourceRaceDefName.Trim()
                : InferPackageSourceRace(apparelDef);

            if (!ProfileDatabase.Races.TryGetValue(srcName, out RaceProfile srcRace))
            {
                ThingDef srcRaceTd = DefDatabase<ThingDef>.GetNamedSilentFail(srcName);
                if (srcRaceTd == null || !TryAuthorRaceFromDef(srcRaceTd, out srcRace, out error))
                {
                    if (string.IsNullOrEmpty(error))
                        error = $"Source race '{srcName}' has no profile yet. Extract that race profile first.";
                    return false;
                }
            }

            var pack = apparelDef.modContentPack;
            if (pack != null && !pack.IsCoreMod && !pack.IsOfficialMod && !string.IsNullOrEmpty(pack.PackageId))
            {
                RegisterAuthoredPackageBinding(pack.PackageId, srcRace.DefName, persist: false);
            }

            string wornPath = apparelDef.apparel.wornGraphicPath;
            if (string.IsNullOrEmpty(wornPath))
            {
                SaveAuthoredProfilesToDisk();
                resultSummary = $"{apparelDef.defName} -> {srcRace.DefName}";
                return true;
            }

            if (AuthoringProfileExtractor.HasSemanticNonTorsoName(apparelDef.defName, wornPath))
            {
                RegisterAuthoredSkipApparel(apparelDef.defName, persist: true);
                HarmonyPatches.RefreshActivePawnGraphics();
                resultSummary = $"{apparelDef.defName}: non-torso skipDeform";
                return true;
            }

            var variants = new Dictionary<string, (byte[,] south, byte[,] east, byte[,] north)>(StringComparer.OrdinalIgnoreCase);
            string sharedUnsuffixedBt = null;
            var candidateBts = new List<string>(srcRace.AdultBodyTypes);
            foreach (string stdBt in StandardAdultBodyTypes)
                if (!candidateBts.Contains(stdBt)) candidateBts.Add(stdBt);

            for (int i = 0; i < candidateBts.Count; i++)
            {
                string bt = candidateBts[i];
                if (!srcRace.Profiles.ContainsKey(bt)) continue;
                if (TryLoadThreeDirAlpha($"{wornPath}_{bt}", out var sa, out var ea, out var na))
                    variants[bt] = (sa, ea, na);
            }

            if (variants.Count == 0 && TryLoadThreeDirAlpha(wornPath, out var usa, out var uea, out var una))
            {
                string primaryBt = srcRace.AdultBodyTypes.Count > 0 ? srcRace.AdultBodyTypes[0] : null;
                if (primaryBt == null)
                    foreach (string k in srcRace.Profiles.Keys) { primaryBt = k; break; }
                if (!string.IsNullOrEmpty(primaryBt))
                {
                    sharedUnsuffixedBt = primaryBt;
                    variants[primaryBt] = (usa, uea, una);
                }
            }

            if (variants.Count > 0)
            {
                foreach (var kv in variants)
                {
                    if (srcRace.TryGetBodyType(kv.Key, out _, out var ownerSil))
                    {
                        if (AuthoringProfileExtractor.IsNonTorsoByGeometry(kv.Value.south, kv.Value.east, ownerSil))
                        {
                            RegisterAuthoredSkipApparel(apparelDef.defName, persist: true);
                            HarmonyPatches.RefreshActivePawnGraphics();
                            resultSummary = $"{apparelDef.defName}: geometric non-torso skipDeform";
                            return true;
                        }
                        break;
                    }
                }

                Garment g = AuthoringProfileExtractor.AnalyzeGarment(apparelDef.defName, wornPath, srcRace, variants, sharedUnsuffixedBt);
                if (g != null)
                {
                    FitRules.Current.Garments[apparelDef.defName] = g;
                    SaveAuthoredProfilesToDisk();
                    HarmonyPatches.RefreshActivePawnGraphics();
                    resultSummary = $"{apparelDef.defName} ({srcRace.DefName}, kind={g.Kind}" +
                                    (g.Cuts != null ? ", shoeCuts" : (g.PelvisEnd < 1f ? $", pelvisEnd={g.PelvisEnd:F2}" : "")) + ")";
                    return true;
                }
            }

            SaveAuthoredProfilesToDisk();
            HarmonyPatches.RefreshActivePawnGraphics();
            resultSummary = $"{apparelDef.defName} -> {srcRace.DefName}";
            return true;
        }

        public static void SaveAuthoredProfilesToDisk()
        {
            string path = ProfileDatabase.TryGetAuthoredProfilesPath();
            if (string.IsNullOrEmpty(path)) return;

            CrossFitTuningExporter.HasAnyAuthoredBricks(
                out var races, out var pkgs, out var appOwners, out var garments, out var skips);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("schemaVersion", 4);
                    CrossFitTuningExporter.WriteDiscoveryBricksFields(writer, races, pkgs, appOwners, garments, skips);
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(path, ms.ToArray());
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Could not save AuthoredProfiles.json: {ex.Message}");
            }
        }

        private static void ExtractHarMetadata(ThingDef raceDef, out Vector2 drawSize, out List<string> bodyTypes, out List<string> pathHints)
        {
            drawSize = Vector2.one;
            bodyTypes = new List<string>();
            pathHints = new List<string>();

            try
            {
                object alienRaceObj = GetMemberValue(raceDef, "alienRace");
                if (alienRaceObj == null) return;

                object genSettings = GetMemberValue(alienRaceObj, "generalSettings");
                object partGen = GetMemberValue(genSettings, "alienPartGenerator");
                if (partGen != null)
                {
                    if (GetMemberValue(partGen, "customDrawSize") is Vector2 cds && cds.x > 0.1f && cds.y > 0.1f)
                        drawSize = cds;

                    if (GetMemberValue(partGen, "bodyTypes") is IEnumerable btEnum)
                    {
                        foreach (object item in btEnum)
                        {
                            string btName = (item as Def)?.defName ?? item?.ToString();
                            if (!string.IsNullOrWhiteSpace(btName) && !bodyTypes.Contains(btName))
                                bodyTypes.Add(btName);
                        }
                    }
                }

                object graphicPaths = GetMemberValue(alienRaceObj, "graphicPaths");
                if (graphicPaths != null)
                    CollectGraphicPathStrings(GetMemberValue(graphicPaths, "body"), pathHints);
            }
            catch { }
        }

        private static void CollectGraphicPathStrings(object bodyPathObj, List<string> sink)
        {
            if (bodyPathObj == null) return;
            if (bodyPathObj is string s)
            {
                if (!string.IsNullOrWhiteSpace(s) && !sink.Contains(s))
                    sink.Add(s.Trim().TrimEnd('/'));
                return;
            }
            foreach (string member in new[] { "path", "Path", "graphicPath" })
            {
                if (GetMemberValue(bodyPathObj, member) is string ms && !string.IsNullOrWhiteSpace(ms))
                {
                    string clean = ms.Trim().TrimEnd('/');
                    if (!sink.Contains(clean)) sink.Add(clean);
                }
            }
            if (bodyPathObj is IEnumerable enumerable)
            {
                foreach (object child in enumerable)
                    CollectGraphicPathStrings(child, sink);
            }
        }

        private static bool TryFindRaceBodyTextures(
            ThingDef raceDef,
            string bodyType,
            List<string> pathHints,
            out Texture2D south,
            out Texture2D east,
            out Texture2D north)
        {
            south = null; east = null; north = null;
            for (int i = 0; i < pathHints.Count; i++)
            {
                string hint = pathHints[i];
                if (TryGetThreeDirTextures($"{hint}/Naked_{bodyType}", out south, out east, out north) ||
                    TryGetThreeDirTextures($"{hint}_{bodyType}", out south, out east, out north) ||
                    TryGetThreeDirTextures(hint, out south, out east, out north))
                {
                    return true;
                }
            }

            var holder = raceDef.modContentPack?.GetContentHolder<Texture2D>();
            if (holder?.contentList != null)
            {
                string targetSuffix = $"naked_{bodyType.ToLowerInvariant()}_south";
                string altSuffix = $"_{bodyType.ToLowerInvariant()}_south";
                string bestBase = null;

                foreach (string key in holder.contentList.Keys)
                {
                    string norm = key.Replace('\\', '/');
                    string low = norm.ToLowerInvariant();
                    if (low.EndsWith(targetSuffix))
                    {
                        bestBase = norm.Substring(0, norm.Length - "_south".Length);
                        break;
                    }
                    if (bestBase == null && low.Contains("bod") && low.EndsWith(altSuffix))
                        bestBase = norm.Substring(0, norm.Length - "_south".Length);
                }

                if (bestBase != null && TryGetThreeDirTextures(bestBase, out south, out east, out north))
                    return true;
            }

            return false;
        }

        private static bool TryLoadThreeDirAlpha(string basePath, out byte[,] sa, out byte[,] ea, out byte[,] na)
        {
            sa = null; ea = null; na = null;
            if (!TryGetThreeDirTextures(basePath, out var st, out var et, out var nt))
                return false;

            sa = AuthoringProfileExtractor.ReadTextureAlphaTopDown(st);
            ea = AuthoringProfileExtractor.ReadTextureAlphaTopDown(et);
            na = AuthoringProfileExtractor.ReadTextureAlphaTopDown(nt);
            return sa != null && ea != null && na != null;
        }

        private static bool TryGetThreeDirTextures(string basePath, out Texture2D south, out Texture2D east, out Texture2D north)
        {
            south = ContentFinder<Texture2D>.Get(basePath + "_south", reportFailure: false);
            east = ContentFinder<Texture2D>.Get(basePath + "_east", reportFailure: false);
            north = ContentFinder<Texture2D>.Get(basePath + "_north", reportFailure: false);
            return south != null && east != null && north != null;
        }

        private static object GetMemberValue(object target, string memberName)
        {
            if (target == null) return null;
            Type t = target.GetType();
            FieldInfo fi = AccessTools.Field(t, memberName);
            if (fi != null) return fi.GetValue(target);
            PropertyInfo pi = AccessTools.Property(t, memberName);
            return pi != null ? pi.GetValue(target) : null;
        }

        private static string ToShortHexHash(string s)
        {
            uint h = 2166136261u;
            for (int i = 0; i < s.Length; i++)
            {
                unchecked
                {
                    h ^= s[i];
                    h *= 16777619u;
                }
            }
            return h.ToString("x8");
        }
    }
}

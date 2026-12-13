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
    [StaticConstructorOnStartup]
    internal static class BabelStartupBootstrap
    {
        static BabelStartupBootstrap()
        {
            try
            {
                RuntimeAutoCatalog.InitializeOnStartup();
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Runtime auto-catalog startup warning: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Discovers unprofiled HAR races (43rd+), binds third-party apparel packages via 1-package-to-1-race
    /// resolution, lazily analyzes uncataloged garments (kind, shoe cuts, leg-to-bean bifurcation crop),
    /// and caches pure numeric profiles in Config/ApparelFitBabel/AutoExtractedCache.json.
    /// </summary>
    public static class RuntimeAutoCatalog
    {
        private static readonly string[] StandardAdultBodyTypes = { "Thin", "Female", "Male", "Hulk", "Fat" };
        private static readonly HashSet<string> AnalyzedApparelDefs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, RaceProfile> CachedAutoRaces = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Garment> CachedAutoGarments = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> CachedAutoSkip = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> CachedAutoPkgToRace = new(StringComparer.OrdinalIgnoreCase);
        private static bool cacheDirty;

        public static int AutoExtractedRaceCount
        {
            get
            {
                int c = 0;
                foreach (var rp in ProfileDatabase.Races.Values)
                    if (rp.IsAutoExtracted) c++;
                return c;
            }
        }

        public static int AutoAnalyzedGarmentCount
        {
            get
            {
                int c = 0;
                foreach (var g in FitRules.Current.Garments.Values)
                    if (g.IsAutoExtracted) c++;
                return c;
            }
        }

        public static int CountUploadableAutoBricks(string focusRaceDef = null, string focusApparelDef = null)
        {
            int count = 0;
            if (!string.IsNullOrEmpty(focusRaceDef))
            {
                if (ProfileDatabase.Races.TryGetValue(focusRaceDef, out var rp) && rp.IsAutoExtracted)
                    count++;
            }
            else
            {
                count += AutoExtractedRaceCount;
            }

            if (!string.IsNullOrEmpty(focusApparelDef))
            {
                if (FitRules.Current.Garments.TryGetValue(focusApparelDef, out var g) && g.IsAutoExtracted)
                    count++;
                else if (ProfileDatabase.AutoSkipDeformApparel.Contains(focusApparelDef))
                    count++;
            }
            else
            {
                count += AutoAnalyzedGarmentCount + ProfileDatabase.AutoSkipDeformApparel.Count;
            }

            count += ProfileDatabase.AutoPkgToRaceKeys.Count;
            return count;
        }

        public static void InitializeOnStartup()
        {
            if (!ProfileDatabase.Loaded) return;
            AnalyzedApparelDefs.Clear();
            LoadAutoCacheFromDisk();

            if (CrossFitMod.Settings == null || CrossFitMod.Settings.AutoExtractNewRaces)
            {
                RunDiscoveryAndAutoExtract(forceRescanTextures: false);
            }
            ActiveRaceCatalog.InvalidateCache();
        }

        public static void ReloadAllDatabasesAndAutoExtract(bool forceRescanTextures = false)
        {
            if (string.IsNullOrEmpty(ProfileDatabase.ModRootDir)) return;
            AnalyzedApparelDefs.Clear();
            if (forceRescanTextures)
            {
                CachedAutoRaces.Clear();
                CachedAutoGarments.Clear();
                CachedAutoSkip.Clear();
                CachedAutoPkgToRace.Clear();
            }

            ProfileDatabase.Load(ProfileDatabase.ModRootDir);
            if (CrossFitMod.Settings != null)
                ProfileDatabase.ApplyUserTunings(CrossFitMod.Settings.CustomTunings);

            if (!forceRescanTextures)
                LoadAutoCacheFromDisk();

            if (CrossFitMod.Settings == null || CrossFitMod.Settings.AutoExtractNewRaces)
                RunDiscoveryAndAutoExtract(forceRescanTextures);

            ActiveRaceCatalog.InvalidateCache();
            HarmonyPatches.RefreshActivePawnGraphics();
        }

        public static void RunDiscoveryAndAutoExtract(bool forceRescanTextures = false)
        {
            List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (allDefs == null || allDefs.Count == 0) return;

            int newRaces = 0;
            int newPackages = 0;

            // 1. Discover & auto-extract silhouettes for any unprofiled loaded humanlike race
            for (int i = 0; i < allDefs.Count; i++)
            {
                ThingDef td = allDefs[i];
                if (td?.race == null || !td.race.Humanlike || td.IsCorpse || string.IsNullOrEmpty(td.defName))
                    continue;

                string pkgId = td.modContentPack?.PackageId?.ToLowerInvariant() ?? "";

                if (ProfileDatabase.Races.TryGetValue(td.defName, out var existingRp) && !existingRp.IsAutoExtracted)
                {
                    if (!string.IsNullOrEmpty(pkgId) && td.modContentPack != null && !td.modContentPack.IsCoreMod && !td.modContentPack.IsOfficialMod)
                    {
                        if (!ProfileDatabase.PkgToRace.ContainsKey(pkgId))
                        {
                            ProfileDatabase.PkgToRace[pkgId] = td.defName;
                        }
                    }
                    continue;
                }

                if (TryAutoExtractRaceProfile(td, forceRescanTextures, out RaceProfile extracted))
                {
                    ProfileDatabase.Races[extracted.DefName] = extracted;
                    CachedAutoRaces[extracted.DefName] = extracted;
                    newRaces++;

                    if (!string.IsNullOrEmpty(pkgId) && td.modContentPack != null && !td.modContentPack.IsCoreMod && !td.modContentPack.IsOfficialMod)
                    {
                        RegisterAutoPackageBinding(pkgId, extracted.DefName, ref newPackages);
                    }
                    cacheDirty = true;
                }
            }

            // 2. Package-level (1 packageId -> 1 sourceRace) apparel auto-binding
            // Step 2a: HAR raceRestriction.apparelList / whiteApparelList claims addon wardrobe packages
            BindPackagesFromHarRestrictions(allDefs, ref newPackages);

            // Step 2b: Mod dependencies & generic Human-proportioned apparel packages
            BindRemainingApparelPackages(allDefs, ref newPackages);

            // 3. Apply cached auto-analyzed garments & skipDeform entries (without clobbering curated rules)
            foreach (string sk in CachedAutoSkip)
            {
                if (!ProfileDatabase.SkipDeformApparel.Contains(sk))
                {
                    ProfileDatabase.SkipDeformApparel.Add(sk);
                    ProfileDatabase.AutoSkipDeformApparel.Add(sk);
                }
            }
            foreach (var kv in CachedAutoGarments)
            {
                if (!FitRules.Current.Garments.ContainsKey(kv.Key))
                {
                    FitRules.Current.Garments[kv.Key] = kv.Value;
                }
            }

            if (cacheDirty)
                SaveAutoCacheToDisk();

            if (newRaces > 0 || newPackages > 0)
            {
                Log.Message($"[ApparelFitBabel] Auto-paired {newRaces} new race profile(s) and {newPackages} third-party apparel package(s).");
            }
        }

        /// <summary>
        /// Lazily scans an uncataloged apparel ThingDef once on first wear to detect non-torso props,
        /// garment kind (shirt/coat/dress/armor/cape), shared unsuffixed textures, transparent shoe cuts,
        /// and connected-stocking two-leg bifurcation (PelvisEnd + HemArc for legless bean wearers).
        /// </summary>
        public static void EnsureGarmentAnalyzed(ThingDef apparelDef, RaceProfile srcRace)
        {
            if (apparelDef == null || srcRace == null || string.IsNullOrEmpty(apparelDef.defName))
                return;
            if (CrossFitMod.Settings != null && !CrossFitMod.Settings.AutoExtractNewRaces)
                return;

            string defName = apparelDef.defName;
            if (!AnalyzedApparelDefs.Add(defName))
                return;

            // Never override curated shipped/community garment rules or Core/DLC cataloged items
            if (FitRules.Current.Garments.ContainsKey(defName) || ProfileDatabase.SkipDeformApparel.Contains(defName))
                return;
            if (apparelDef.modContentPack != null && (apparelDef.modContentPack.IsCoreMod || apparelDef.modContentPack.IsOfficialMod))
                return;

            string wornPath = apparelDef.apparel?.wornGraphicPath;
            if (string.IsNullOrEmpty(wornPath))
                return;

            if (RuntimeSilhouetteExtractor.HasSemanticNonTorsoName(defName, wornPath))
            {
                RegisterAutoSkipApparel(defName, persist: true);
                return;
            }

            // Gather available 3-dir adult variants on the Unity main thread
            var variants = new Dictionary<string, (byte[,] south, byte[,] east, byte[,] north)>(StringComparer.OrdinalIgnoreCase);
            string sharedUnsuffixedBt = null;

            var candidateBts = new List<string>(srcRace.AdultBodyTypes);
            foreach (string stdBt in StandardAdultBodyTypes)
            {
                if (!candidateBts.Contains(stdBt))
                    candidateBts.Add(stdBt);
            }

            for (int i = 0; i < candidateBts.Count; i++)
            {
                string bt = candidateBts[i];
                if (!srcRace.Profiles.ContainsKey(bt)) continue;
                if (TryLoadThreeDirAlpha($"{wornPath}_{bt}", out var sa, out var ea, out var na))
                {
                    variants[bt] = (sa, ea, na);
                }
            }

            if (variants.Count == 0 && TryLoadThreeDirAlpha(wornPath, out var usa, out var uea, out var una))
            {
                string primaryBt = srcRace.AdultBodyTypes.Count > 0
                    ? srcRace.AdultBodyTypes[0]
                    : null;
                if (primaryBt == null)
                {
                    foreach (string k in srcRace.Profiles.Keys) { primaryBt = k; break; }
                }
                if (!string.IsNullOrEmpty(primaryBt))
                {
                    sharedUnsuffixedBt = primaryBt;
                    variants[primaryBt] = (usa, uea, una);
                }
            }

            if (variants.Count == 0)
                return;

            // Geometric non-torso check on the first available variant
            foreach (var kv in variants)
            {
                if (srcRace.TryGetBodyType(kv.Key, out _, out var ownerSil))
                {
                    if (RuntimeSilhouetteExtractor.IsNonTorsoByGeometry(kv.Value.south, kv.Value.east, ownerSil))
                    {
                        RegisterAutoSkipApparel(defName, persist: true);
                        return;
                    }
                    break;
                }
            }

            Garment analyzed = RuntimeSilhouetteExtractor.AnalyzeGarment(defName, wornPath, srcRace, variants, sharedUnsuffixedBt);
            if (analyzed != null)
            {
                FitRules.Current.Garments[defName] = analyzed;
                CachedAutoGarments[defName] = analyzed;
                SaveAutoCacheToDisk();
            }
        }

        public static void RegisterAutoPackageBinding(string packageId, string sourceRaceDefName, ref int counter)
        {
            if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(sourceRaceDefName))
                return;
            string key = packageId.Trim().ToLowerInvariant();
            if (ProfileDatabase.PkgToRace.ContainsKey(key))
                return;

            ProfileDatabase.PkgToRace[key] = sourceRaceDefName;
            ProfileDatabase.AutoPkgToRaceKeys.Add(key);
            CachedAutoPkgToRace[key] = sourceRaceDefName;
            cacheDirty = true;
            counter++;
        }

        public static void RegisterAutoSkipApparel(string apparelDefName, bool persist = false)
        {
            if (string.IsNullOrWhiteSpace(apparelDefName)) return;
            if (ProfileDatabase.SkipDeformApparel.Add(apparelDefName))
            {
                ProfileDatabase.AutoSkipDeformApparel.Add(apparelDefName);
                CachedAutoSkip.Add(apparelDefName);
                if (persist) SaveAutoCacheToDisk();
                else cacheDirty = true;
            }
        }

        private static bool TryAutoExtractRaceProfile(ThingDef raceDef, bool forceRescan, out RaceProfile profile)
        {
            profile = null;
            if (raceDef == null) return false;

            ExtractHarMetadata(raceDef, out Vector2 drawSize, out List<string> harBodyTypes, out List<string> bodyPathHints);
            if (harBodyTypes.Count == 0)
            {
                harBodyTypes.AddRange(StandardAdultBodyTypes);
            }

            var texMap = new Dictionary<string, (Texture2D s, Texture2D e, Texture2D n)>(StringComparer.OrdinalIgnoreCase);
            foreach (string bt in harBodyTypes)
            {
                if (string.Equals(bt, "Child", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(bt, "Baby", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (TryFindRaceBodyTextures(raceDef, bt, bodyPathHints, out var sTex, out var eTex, out var nTex))
                {
                    texMap[bt] = (sTex, eTex, nTex);
                }
            }

            if (texMap.Count == 0)
                return false;

            // Read alpha grids and compute composite geometric shape hash
            var alphaMap = new Dictionary<string, (byte[,] s, byte[,] e, byte[,] n)>(StringComparer.OrdinalIgnoreCase);
            var hashBuilder = new StringBuilder();
            foreach (var kv in texMap)
            {
                byte[,] sa = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(kv.Value.s);
                byte[,] ea = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(kv.Value.e);
                byte[,] na = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(kv.Value.n);
                if (sa == null || ea == null || na == null) continue;

                alphaMap[kv.Key] = (sa, ea, na);
                if (hashBuilder.Length > 0) hashBuilder.Append('-');
                hashBuilder.Append(kv.Key).Append(':').Append(RuntimeSilhouetteExtractor.ComputeArtShapeHash(sa, ea, na));
            }

            if (alphaMap.Count == 0)
                return false;

            string compositeHash = ToShortHexHash(hashBuilder.ToString());

            // Reuse persisted auto-cache if upstream sprite proportions have not changed
            if (!forceRescan &&
                CachedAutoRaces.TryGetValue(raceDef.defName, out var cached) &&
                cached != null &&
                cached.Profiles.Count > 0 &&
                string.Equals(cached.ArtShapeHash, compositeHash, StringComparison.OrdinalIgnoreCase))
            {
                cached.IsAutoExtracted = true;
                profile = cached;
                return true;
            }

            var rp = new RaceProfile
            {
                DefName = raceDef.defName,
                Label = !string.IsNullOrWhiteSpace(raceDef.label) ? GenText.CapitalizeFirst(raceDef.label.Trim()) : raceDef.defName,
                PackageId = raceDef.modContentPack?.PackageId?.ToLowerInvariant() ?? "",
                ModName = raceDef.modContentPack?.Name?.Trim() ?? "",
                DrawScaleX = drawSize.x > 0.1f ? (float)Math.Round(drawSize.x, 4) : 1f,
                DrawScaleZ = drawSize.y > 0.1f ? (float)Math.Round(drawSize.y, 4) : 1f,
                ArtShapeHash = compositeHash,
                IsAutoExtracted = true
            };

            foreach (string bt in harBodyTypes)
            {
                if (!alphaMap.TryGetValue(bt, out var grids)) continue;
                BodyTypeSilhouette sil = RuntimeSilhouetteExtractor.ExtractBranchSilhouettes(grids.s, grids.e, grids.n, raceDef.defName);
                if (sil != null)
                {
                    rp.AdultBodyTypes.Add(bt);
                    rp.Profiles[bt] = sil;
                }
            }

            if (rp.Profiles.Count == 0)
                return false;

            profile = rp;
            return true;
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
                {
                    CollectGraphicPathStrings(GetMemberValue(graphicPaths, "body"), pathHints);
                }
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

            // 1. Try HAR graphicPaths hints first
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

            // 2. Scan the race mod's own loaded Texture2D holder for Naked_<BodyType>_south/east/north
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
                    {
                        bestBase = norm.Substring(0, norm.Length - "_south".Length);
                    }
                }

                if (bestBase != null && TryGetThreeDirTextures(bestBase, out south, out east, out north))
                    return true;
            }

            return false;
        }

        private static void BindPackagesFromHarRestrictions(List<ThingDef> allDefs, ref int newPackages)
        {
            for (int i = 0; i < allDefs.Count; i++)
            {
                ThingDef raceDef = allDefs[i];
                if (raceDef?.race == null || !raceDef.race.Humanlike || raceDef.IsCorpse) continue;
                if (!ProfileDatabase.Races.ContainsKey(raceDef.defName)) continue;
                if (string.Equals(raceDef.defName, "Human", StringComparison.OrdinalIgnoreCase)) continue;

                object alienRace = GetMemberValue(raceDef, "alienRace");
                object restriction = GetMemberValue(alienRace, "raceRestriction");
                if (restriction == null) continue;

                foreach (string listField in new[] { "apparelList", "whiteApparelList" })
                {
                    if (GetMemberValue(restriction, listField) is not IEnumerable list) continue;
                    foreach (object item in list)
                    {
                        ThingDef appDef = item as ThingDef;
                        if (appDef == null && item is string appDefName && !string.IsNullOrEmpty(appDefName))
                            appDef = DefDatabase<ThingDef>.GetNamedSilentFail(appDefName);

                        var pack = appDef?.modContentPack;
                        if (pack == null || pack.IsCoreMod || pack.IsOfficialMod || string.IsNullOrEmpty(pack.PackageId))
                            continue;

                        RegisterAutoPackageBinding(pack.PackageId, raceDef.defName, ref newPackages);
                    }
                }
            }
        }

        private static void BindRemainingApparelPackages(List<ThingDef> allDefs, ref int newPackages)
        {
            var modsWithTorsoApparel = new Dictionary<string, ModContentPack>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allDefs.Count; i++)
            {
                ThingDef td = allDefs[i];
                var pack = td?.modContentPack;
                if (td == null || !td.IsApparel || pack == null || pack.IsCoreMod || pack.IsOfficialMod)
                    continue;
                string pkg = pack.PackageId?.ToLowerInvariant();
                if (string.IsNullOrEmpty(pkg) || ProfileDatabase.PkgToRace.ContainsKey(pkg) || modsWithTorsoApparel.ContainsKey(pkg))
                    continue;

                if (!ProfileDatabase.ShouldSkipApparelDeform(td))
                {
                    modsWithTorsoApparel[pkg] = pack;
                }
            }

            foreach (var kv in modsWithTorsoApparel)
            {
                string pkg = kv.Key;
                ModContentPack pack = kv.Value;
                string matchedMotherRace = null;

                var deps = pack.ModMetaData?.Dependencies;
                if (deps != null)
                {
                    for (int d = 0; d < deps.Count; d++)
                    {
                        string depPkg = deps[d]?.packageId?.ToLowerInvariant();
                        if (!string.IsNullOrEmpty(depPkg) &&
                            ProfileDatabase.PkgToRace.TryGetValue(depPkg, out string depRace) &&
                            !string.IsNullOrEmpty(depRace) &&
                            !string.Equals(depRace, "Human", StringComparison.OrdinalIgnoreCase) &&
                            ProfileDatabase.Races.ContainsKey(depRace))
                        {
                            matchedMotherRace = depRace;
                            break;
                        }
                    }
                }

                // 1 packageId -> 1 sourceRace: either the dependent HAR mother race, or standard Human proportion
                string ownerRace = matchedMotherRace ?? (ProfileDatabase.Races.ContainsKey("Human") ? "Human" : null);
                if (!string.IsNullOrEmpty(ownerRace))
                {
                    RegisterAutoPackageBinding(pkg, ownerRace, ref newPackages);
                }
            }
        }

        private static bool TryLoadThreeDirAlpha(string basePath, out byte[,] sa, out byte[,] ea, out byte[,] na)
        {
            sa = null; ea = null; na = null;
            if (!TryGetThreeDirTextures(basePath, out var st, out var et, out var nt))
                return false;

            sa = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(st);
            ea = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(et);
            na = RuntimeSilhouetteExtractor.ReadTextureAlphaTopDown(nt);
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

        private static string GetAutoCacheFilePath()
        {
            string dir = ProfileDatabase.TryGetConfigSubDir("");
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "AutoExtractedCache.json");
        }

        private static void LoadAutoCacheFromDisk()
        {
            CachedAutoRaces.Clear();
            CachedAutoGarments.Clear();
            CachedAutoSkip.Clear();
            CachedAutoPkgToRace.Clear();

            string path = GetAutoCacheFilePath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("pkgToRace", out var pkgEl) && pkgEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in pkgEl.EnumerateObject())
                    {
                        string k = p.Name.ToLowerInvariant();
                        string v = p.Value.GetString() ?? "";
                        if (!string.IsNullOrEmpty(v))
                            CachedAutoPkgToRace[k] = v;
                    }
                }

                if (root.TryGetProperty("skipDeform", out var skipEl) && skipEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in skipEl.EnumerateArray())
                    {
                        string s = item.GetString();
                        if (!string.IsNullOrEmpty(s)) CachedAutoSkip.Add(s);
                    }
                }

                if (root.TryGetProperty("races", out var racesEl) && racesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in racesEl.EnumerateObject())
                    {
                        var rp = ProfileDatabase.ParseRaceProfileElement(prop.Name, prop.Value, isAutoExtracted: true);
                        if (rp != null && rp.Profiles.Count > 0)
                            CachedAutoRaces[rp.DefName] = rp;
                    }
                }

                if (root.TryGetProperty("garments", out var gEl) && gEl.ValueKind == JsonValueKind.Object)
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    foreach (var prop in gEl.EnumerateObject())
                    {
                        var g = JsonSerializer.Deserialize<Garment>(prop.Value.GetRawText(), opts);
                        if (g != null)
                            CachedAutoGarments[prop.Name] = g with { IsAutoExtracted = true };
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Could not read AutoExtractedCache.json: {ex.Message}");
            }
        }

        public static void SaveAutoCacheToDisk()
        {
            cacheDirty = false;
            string path = GetAutoCacheFilePath();
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("schemaVersion", 4);
                    CrossFitTuningExporter.WriteDiscoveryBricksFields(
                        writer,
                        CachedAutoRaces.Values,
                        CachedAutoPkgToRace,
                        CachedAutoGarments,
                        CachedAutoSkip);
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(path, ms.ToArray());
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Could not save AutoExtractedCache.json: {ex.Message}");
            }
        }
    }
}

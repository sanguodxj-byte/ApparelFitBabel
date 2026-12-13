using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace ApparelFitBabel
{
    public sealed class LoadedRaceEntry
    {
        public readonly string DefName;
        public readonly string DisplayName;
        public readonly string SourceModName;
        public readonly bool IsCore;
        public readonly bool HasProfile;
        public readonly bool IsAutoExtracted;
        public readonly int LoadOrder;
        public readonly int BodyTypeCount;
        public readonly string BodyTypesSummary;
        public readonly string SearchKey;

        public LoadedRaceEntry(
            string defName,
            string displayName,
            string sourceModName,
            bool isCore,
            bool hasProfile,
            bool isAutoExtracted,
            int loadOrder,
            int bodyTypeCount,
            string bodyTypesSummary)
        {
            DefName = defName ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? DefName : displayName;
            SourceModName = sourceModName ?? string.Empty;
            IsCore = isCore;
            HasProfile = hasProfile;
            IsAutoExtracted = isAutoExtracted;
            LoadOrder = loadOrder;
            BodyTypeCount = bodyTypeCount;
            BodyTypesSummary = bodyTypesSummary ?? string.Empty;
            SearchKey = $"{DisplayName} {DefName} {SourceModName}".ToLowerInvariant();
        }
    }

    /// <summary>
    /// Discovers currently loaded humanlike race ThingDefs (curated, auto-extracted, and unprofiled),
    /// sorted with Core first and then by mod load order and display name.
    /// </summary>
    public static class ActiveRaceCatalog
    {
        private static List<LoadedRaceEntry> cachedProfiledEntries;
        private static List<LoadedRaceEntry> cachedAllEntries;
        private static Dictionary<string, List<string>> cachedModPkgToRaces;

        public static void InvalidateCache()
        {
            cachedProfiledEntries = null;
            cachedAllEntries = null;
            cachedModPkgToRaces = null;
        }

        public static IReadOnlyList<LoadedRaceEntry> GetAllLoadedHumanlikeRaces()
        {
            if (cachedAllEntries != null)
            {
                return cachedAllEntries;
            }
            BuildCaches();
            return cachedAllEntries ?? (IReadOnlyList<LoadedRaceEntry>)Array.Empty<LoadedRaceEntry>();
        }

        public static IReadOnlyList<LoadedRaceEntry> GetLoadedProfiledRaces()
        {
            if (cachedProfiledEntries != null)
            {
                return cachedProfiledEntries;
            }
            BuildCaches();
            return cachedProfiledEntries ?? (IReadOnlyList<LoadedRaceEntry>)Array.Empty<LoadedRaceEntry>();
        }

        public static IReadOnlyList<string> GetLoadedRacesForMod(ModContentPack mod)
        {
            if (mod == null || string.IsNullOrEmpty(mod.PackageId))
            {
                return Array.Empty<string>();
            }
            if (cachedModPkgToRaces == null)
            {
                BuildCaches();
            }
            if (cachedModPkgToRaces != null
                && cachedModPkgToRaces.TryGetValue(mod.PackageId.ToLowerInvariant(), out var list))
            {
                return list;
            }
            return Array.Empty<string>();
        }

        private static void BuildCaches()
        {
            List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (allDefs == null || allDefs.Count == 0)
            {
                cachedAllEntries = new List<LoadedRaceEntry>();
                cachedProfiledEntries = new List<LoadedRaceEntry>();
                cachedModPkgToRaces = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allList = new List<LoadedRaceEntry>(64);
            var profiledList = new List<LoadedRaceEntry>(64);
            var modMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < allDefs.Count; i++)
            {
                ThingDef td = allDefs[i];
                if (td?.race == null || !td.race.Humanlike || td.IsCorpse)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(td.defName) || !seen.Add(td.defName))
                {
                    continue;
                }

                RaceProfile profile = null;
                bool hasProfile = ProfileDatabase.Loaded && ProfileDatabase.Races.TryGetValue(td.defName, out profile);
                bool isAuto = hasProfile && profile != null && profile.IsAutoExtracted;

                string displayName = ResolveRaceDisplayName(td, profile);
                bool isCore = td == ThingDefOf.Human || (td.modContentPack != null && td.modContentPack.IsCoreMod);
                string sourceMod = ResolveSourceModName(td, profile, isCore);
                int loadOrder = isCore ? -1 : (td.modContentPack?.loadOrder ?? int.MaxValue);
                int btCount = profile != null ? profile.Profiles.Count : 0;
                string bodyTypesSummary = profile != null
                    ? (profile.AdultBodyTypes.Count > 0
                        ? string.Join(", ", profile.AdultBodyTypes)
                        : string.Join(", ", profile.Profiles.Keys))
                    : "-";

                var entry = new LoadedRaceEntry(
                    td.defName,
                    displayName,
                    sourceMod,
                    isCore,
                    hasProfile,
                    isAuto,
                    loadOrder,
                    btCount,
                    bodyTypesSummary);

                allList.Add(entry);
                if (hasProfile)
                {
                    profiledList.Add(entry);
                }

                string pkgId = td.modContentPack?.PackageId?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(pkgId))
                {
                    if (!modMap.TryGetValue(pkgId, out var rList))
                    {
                        rList = new List<string>();
                        modMap[pkgId] = rList;
                    }
                    rList.Add(td.defName);
                }
            }

            int CompareEntries(LoadedRaceEntry a, LoadedRaceEntry b)
            {
                int coreCmp = b.IsCore.CompareTo(a.IsCore);
                if (coreCmp != 0) return coreCmp;

                int orderCmp = a.LoadOrder.CompareTo(b.LoadOrder);
                if (orderCmp != 0) return orderCmp;

                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            }

            allList.Sort(CompareEntries);
            profiledList.Sort(CompareEntries);

            cachedAllEntries = allList;
            cachedProfiledEntries = profiledList;
            cachedModPkgToRaces = modMap;
        }

        private static string ResolveRaceDisplayName(ThingDef td, RaceProfile profile)
        {
            if (!string.IsNullOrWhiteSpace(td.label))
            {
                return GenText.CapitalizeFirst(td.label.Trim());
            }
            if (!string.IsNullOrWhiteSpace(profile?.Label))
            {
                return profile.Label.Trim();
            }
            return td.defName ?? string.Empty;
        }

        private static string ResolveSourceModName(ThingDef td, RaceProfile profile, bool isCore)
        {
            if (isCore)
            {
                return "RimWorld Core";
            }
            if (!string.IsNullOrWhiteSpace(td.modContentPack?.Name))
            {
                return td.modContentPack.Name.Trim();
            }
            if (!string.IsNullOrWhiteSpace(profile?.ModName))
            {
                return profile.ModName.Trim();
            }
            return td.modContentPack?.PackageId ?? string.Empty;
        }
    }
}

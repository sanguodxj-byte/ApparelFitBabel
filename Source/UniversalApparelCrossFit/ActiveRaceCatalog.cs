using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace UniversalApparelCrossFit
{
    public sealed class LoadedRaceEntry
    {
        public readonly string DefName;
        public readonly string DisplayName;
        public readonly string SourceModName;
        public readonly bool IsCore;
        public readonly int LoadOrder;
        public readonly int BodyTypeCount;
        public readonly string BodyTypesSummary;
        public readonly string SearchKey;

        public LoadedRaceEntry(
            string defName,
            string displayName,
            string sourceModName,
            bool isCore,
            int loadOrder,
            int bodyTypeCount,
            string bodyTypesSummary)
        {
            DefName = defName ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? DefName : displayName;
            SourceModName = sourceModName ?? string.Empty;
            IsCore = isCore;
            LoadOrder = loadOrder;
            BodyTypeCount = bodyTypeCount;
            BodyTypesSummary = bodyTypesSummary ?? string.Empty;
            SearchKey = $"{DisplayName} {DefName} {SourceModName}".ToLowerInvariant();
        }
    }

    /// <summary>
    /// Discovers all currently loaded humanlike race ThingDefs that have a matching profile
    /// in ProfileDatabase, sorted with Core first and then by mod load order and display name.
    /// </summary>
    public static class ActiveRaceCatalog
    {
        private static List<LoadedRaceEntry> cachedEntries;

        public static void InvalidateCache()
        {
            cachedEntries = null;
        }

        public static IReadOnlyList<LoadedRaceEntry> GetLoadedProfiledRaces()
        {
            if (cachedEntries != null)
            {
                return cachedEntries;
            }

            List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (allDefs == null || allDefs.Count == 0 || !ProfileDatabase.Loaded)
            {
                return Array.Empty<LoadedRaceEntry>();
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<LoadedRaceEntry>(ProfileDatabase.Races.Count);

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

                if (!ProfileDatabase.Races.TryGetValue(td.defName, out RaceProfile profile))
                {
                    continue;
                }

                string displayName = ResolveRaceDisplayName(td, profile);
                bool isCore = td == ThingDefOf.Human || (td.modContentPack != null && td.modContentPack.IsCoreMod);
                string sourceMod = ResolveSourceModName(td, profile, isCore);
                int loadOrder = isCore ? -1 : (td.modContentPack?.loadOrder ?? int.MaxValue);
                string bodyTypesSummary = profile.AdultBodyTypes.Count > 0
                    ? string.Join(", ", profile.AdultBodyTypes)
                    : string.Join(", ", profile.Profiles.Keys);

                list.Add(new LoadedRaceEntry(
                    td.defName,
                    displayName,
                    sourceMod,
                    isCore,
                    loadOrder,
                    profile.Profiles.Count,
                    bodyTypesSummary));
            }

            list.Sort((a, b) =>
            {
                int coreCmp = b.IsCore.CompareTo(a.IsCore);
                if (coreCmp != 0) return coreCmp;

                int orderCmp = a.LoadOrder.CompareTo(b.LoadOrder);
                if (orderCmp != 0) return orderCmp;

                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            });

            cachedEntries = list;
            return cachedEntries;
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

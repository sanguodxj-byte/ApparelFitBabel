using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
{
    /// <summary>
    /// Serializes contributor-authored tuning overrides (all 5 apparel-first fallback tiers)
    /// and workbench-authored race/package/garment discovery bricks (Schema v3 &amp; Schema v4)
    /// for local export and community submission.
    /// </summary>
    public static class CrossFitTuningExporter
    {
        public static string ExportTuningOverridesJson(IReadOnlyList<UserTuningEntry> entries, bool indented = true)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
            {
                WriteTuningOverridesObject(writer, entries, communitySafeOnly: false);
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string ExportCombinedBundleJson(IReadOnlyList<UserTuningEntry> entries, bool includeAuthoredBricks, bool indented = true)
        {
            if (!includeAuthoredBricks ||
                !HasAnyAuthoredBricks(out var races, out var pkgs, out var appOwners, out var garments, out var skips))
            {
                return ExportTuningOverridesJson(entries, indented);
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 4);
                WriteDiscoveryBricksFields(writer, races, pkgs, appOwners, garments, skips);
                var validEntries = FilterNonNeutral(entries);
                if (validEntries.Count > 0)
                {
                    writer.WritePropertyName("tuningOverrides");
                    WriteTuningOverridesObject(writer, validEntries, communitySafeOnly: false);
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string BuildSubmissionPayloadJson(
            IReadOnlyList<UserTuningEntry> entries,
            string submitter,
            string note)
        {
            return BuildSubmissionPayloadJson(entries, submitter, note, includeAuthoredBricks: false, out _);
        }

        public static string BuildSubmissionPayloadJson(
            IReadOnlyList<UserTuningEntry> entries,
            string submitter,
            string note,
            bool includeAuthoredBricks,
            out int totalItemCount)
        {
            var validEntries = FilterUploadableRules(entries);
            List<RaceProfile> races = null;
            Dictionary<string, string> pkgs = null;
            Dictionary<string, string> appOwners = null;
            Dictionary<string, Garment> garments = null;
            List<string> skips = null;

            bool hasBricks = includeAuthoredBricks &&
                             HasAnyAuthoredBricks(out races, out pkgs, out appOwners, out garments, out skips);
            if (!hasBricks)
            {
                races = new List<RaceProfile>();
                pkgs = new Dictionary<string, string>();
                appOwners = new Dictionary<string, string>();
                garments = new Dictionary<string, Garment>();
                skips = new List<string>();
            }

            // Use Schema v3 whenever there are 0 authored bricks AND all rules are leaf rules
            // (preserving 100% compatibility with existing v3 Worker deployments), and Schema v4 otherwise.
            bool allLeafRules = validEntries.Count > 0 && AreAllLeafApparelRules(validEntries);
            bool useV4 = hasBricks || (!allLeafRules && validEntries.Count > 0);

            int brickCount = hasBricks ? (races.Count + pkgs.Count + appOwners.Count + garments.Count + skips.Count) : 0;
            totalItemCount = validEntries.Count + brickCount;
            string summary = BuildCombinedSummary(validEntries, races, pkgs, garments);

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", useV4 ? 4 : 3);
                writer.WriteString("modVersion", "1.7");
                writer.WriteString("submitter", string.IsNullOrWhiteSpace(submitter) ? "Anonymous" : submitter.Trim());
                writer.WriteString("note", note?.Trim() ?? string.Empty);
                writer.WriteNumber("entryCount", totalItemCount);
                writer.WriteString("summary", summary);

                if (hasBricks)
                {
                    WriteDiscoveryBricksFields(writer, races, pkgs, appOwners, garments, skips);
                }

                if (validEntries.Count > 0 || !useV4)
                {
                    writer.WritePropertyName("tuningOverrides");
                    WriteTuningOverridesObject(writer, validEntries, communitySafeOnly: true);
                }

                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string SaveExportToDisk(IReadOnlyList<UserTuningEntry> entries, bool includeAuthoredBricks = false)
        {
            string dir = Path.Combine(GenFilePaths.ConfigFolderPath, "ApparelFitBabel", "ExportedTunings");
            Directory.CreateDirectory(dir);
            string prefix = includeAuthoredBricks ? "babel_bundle" : "tuning_override";
            string fileName = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.json";
            string fullPath = Path.Combine(dir, fileName);
            string json = ExportCombinedBundleJson(entries, includeAuthoredBricks, indented: true);
            if (File.Exists(fullPath))
                fullPath = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(fileName)}_{Guid.NewGuid():N}.json");
            using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(json);
            return fullPath;
        }

        public static bool HasAnyAuthoredBricks(
            out List<RaceProfile> authoredRaces,
            out Dictionary<string, string> authoredPkgs,
            out Dictionary<string, string> authoredAppOwners,
            out Dictionary<string, Garment> authoredGarments,
            out List<string> authoredSkips)
        {
            authoredRaces = new List<RaceProfile>();
            authoredPkgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            authoredAppOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            authoredGarments = new Dictionary<string, Garment>(StringComparer.OrdinalIgnoreCase);
            authoredSkips = new List<string>();

            foreach (var rp in ProfileDatabase.Races.Values)
            {
                if (rp != null && rp.IsAuthored && rp.Profiles.Count > 0 &&
                    !string.Equals(rp.DefName, "Human", StringComparison.OrdinalIgnoreCase))
                {
                    authoredRaces.Add(rp);
                }
            }

            foreach (string pkg in ProfileDatabase.AuthoredPkgToRaceKeys)
            {
                if (!pkg.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase) &&
                    ProfileDatabase.PkgToRace.TryGetValue(pkg, out string rName) &&
                    !string.IsNullOrEmpty(rName))
                {
                    authoredPkgs[pkg] = rName;
                }
            }

            foreach (string appDef in ProfileDatabase.AuthoredApparelOwnerKeys)
            {
                if (ProfileDatabase.ApparelOwner.TryGetValue(appDef, out string rName) && !string.IsNullOrEmpty(rName))
                    authoredAppOwners[appDef] = rName;
            }

            foreach (var kv in FitRules.Current.Garments)
            {
                if (kv.Value != null && kv.Value.IsAuthored)
                    authoredGarments[kv.Key] = kv.Value;
            }

            foreach (string sk in ProfileDatabase.AuthoredSkipDeformApparel)
            {
                if (!string.IsNullOrEmpty(sk))
                    authoredSkips.Add(sk);
            }

            authoredRaces.Sort((a, b) => string.Compare(a.DefName, b.DefName, StringComparison.OrdinalIgnoreCase));
            authoredSkips.Sort(StringComparer.OrdinalIgnoreCase);

            return authoredRaces.Count > 0 || authoredPkgs.Count > 0 || authoredAppOwners.Count > 0 ||
                   authoredGarments.Count > 0 || authoredSkips.Count > 0;
        }

        internal static void WriteDiscoveryBricksFields(
            Utf8JsonWriter writer,
            IEnumerable<RaceProfile> races,
            IReadOnlyDictionary<string, string> pkgToRace,
            IReadOnlyDictionary<string, string> apparelOwner,
            IReadOnlyDictionary<string, Garment> garments,
            IEnumerable<string> skipDeform)
        {
            var raceList = new List<RaceProfile>();
            if (races != null)
            {
                foreach (var r in races)
                    if (r != null && r.Profiles.Count > 0) raceList.Add(r);
            }
            if (raceList.Count > 0)
            {
                writer.WritePropertyName("races");
                writer.WriteStartObject();
                foreach (var rp in raceList)
                {
                    writer.WritePropertyName(rp.DefName);
                    WriteRaceProfileJson(writer, rp);
                }
                writer.WriteEndObject();
            }

            if (pkgToRace != null && pkgToRace.Count > 0)
            {
                writer.WritePropertyName("pkgToRace");
                writer.WriteStartObject();
                var sortedPkgs = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in pkgToRace)
                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                        sortedPkgs[kv.Key.ToLowerInvariant()] = kv.Value;
                foreach (var kv in sortedPkgs)
                    writer.WriteString(kv.Key, kv.Value);
                writer.WriteEndObject();
            }

            if (apparelOwner != null && apparelOwner.Count > 0)
            {
                writer.WritePropertyName("apparelOwner");
                writer.WriteStartObject();
                var sortedOwners = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in apparelOwner)
                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                        sortedOwners[kv.Key] = kv.Value;
                foreach (var kv in sortedOwners)
                    writer.WriteString(kv.Key, kv.Value);
                writer.WriteEndObject();
            }

            if (garments != null && garments.Count > 0)
            {
                writer.WritePropertyName("garments");
                writer.WriteStartObject();
                var sortedGarments = new SortedDictionary<string, Garment>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in garments)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        sortedGarments[kv.Key] = kv.Value;
                foreach (var kv in sortedGarments)
                {
                    writer.WritePropertyName(kv.Key);
                    WriteGarmentJson(writer, kv.Value);
                }
                writer.WriteEndObject();
            }

            var skipList = new List<string>();
            if (skipDeform != null)
            {
                foreach (string s in skipDeform)
                    if (!string.IsNullOrEmpty(s)) skipList.Add(s);
            }
            if (skipList.Count > 0)
            {
                skipList.Sort(StringComparer.OrdinalIgnoreCase);
                writer.WritePropertyName("skipDeform");
                writer.WriteStartArray();
                foreach (string s in skipList) writer.WriteStringValue(s);
                writer.WriteEndArray();
            }
        }

        private static void WriteRaceProfileJson(Utf8JsonWriter writer, RaceProfile rp)
        {
            writer.WriteStartObject();
            writer.WriteString("defName", rp.DefName);
            writer.WriteString("label", rp.Label ?? rp.DefName);
            if (!string.IsNullOrEmpty(rp.PackageId))
                writer.WriteString("packageId", rp.PackageId.ToLowerInvariant());
            if (!string.IsNullOrEmpty(rp.ModName))
                writer.WriteString("modName", rp.ModName);
            if (!string.IsNullOrEmpty(rp.ArtShapeHash))
                writer.WriteString("artShapeHash", rp.ArtShapeHash);

            writer.WritePropertyName("customDrawSize");
            writer.WriteStartArray();
            writer.WriteNumberValue(Round4(rp.DrawScaleX));
            writer.WriteNumberValue(Round4(rp.DrawScaleZ));
            writer.WriteEndArray();

            writer.WritePropertyName("adultBodyTypes");
            writer.WriteStartArray();
            foreach (string bt in rp.AdultBodyTypes)
                writer.WriteStringValue(bt);
            writer.WriteEndArray();

            writer.WritePropertyName("profiles");
            writer.WriteStartObject();
            foreach (var kv in rp.Profiles)
            {
                writer.WritePropertyName(kv.Key);
                writer.WriteStartObject();
                if (kv.Value.South != null) { writer.WritePropertyName("south"); WriteDirSilJson(writer, kv.Value.South); }
                if (kv.Value.East != null) { writer.WritePropertyName("east"); WriteDirSilJson(writer, kv.Value.East); }
                if (kv.Value.North != null) { writer.WritePropertyName("north"); WriteDirSilJson(writer, kv.Value.North); }
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        private static void WriteDirSilJson(Utf8JsonWriter writer, DirSilhouette d)
        {
            writer.WriteStartObject();
            writer.WriteNumber("yTop", Round4(d.YTop));
            writer.WriteNumber("yBot", Round4(d.YBot));
            WriteFloatArrayProp(writer, "cx", d.Cx);
            WriteFloatArrayProp(writer, "hw", d.Hw);
            if (d.HasLegs)
            {
                writer.WriteNumber("yFoot", Round4(d.YFoot));
                WriteFloatArrayProp(writer, "legCx", d.LegCx);
                WriteFloatArrayProp(writer, "legHw", d.LegHw);
            }
            writer.WriteEndObject();
        }

        private static void WriteFloatArrayProp(Utf8JsonWriter writer, string name, float[] arr)
        {
            writer.WritePropertyName(name);
            writer.WriteStartArray();
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                    writer.WriteNumberValue(Round4(arr[i]));
            }
            writer.WriteEndArray();
        }

        private static void WriteGarmentJson(Utf8JsonWriter writer, Garment g)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", string.IsNullOrEmpty(g.Kind) ? "shirt" : g.Kind);
            if (!string.IsNullOrEmpty(g.SharedSource))
                writer.WriteString("sharedSource", g.SharedSource);
            if (g.Cuts != null && g.Cuts.Count > 0)
            {
                writer.WritePropertyName("cuts");
                writer.WriteStartObject();
                foreach (var kv in g.Cuts)
                {
                    if (kv.Value == null || kv.Value.Length != 3) continue;
                    WriteFloatArrayProp(writer, kv.Key, kv.Value);
                }
                writer.WriteEndObject();
            }
            if (g.PelvisEnd < 0.9995f)
            {
                writer.WriteNumber("pelvisEnd", Round4(g.PelvisEnd));
                if (g.HemArc > 0.0005f)
                    writer.WriteNumber("hemArc", Round4(g.HemArc));
            }
            writer.WriteEndObject();
        }

        public static List<UserTuningEntry> FilterNonNeutral(IReadOnlyList<UserTuningEntry> entries)
        {
            var result = new List<UserTuningEntry>();
            if (entries == null) return result;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e != null && !e.IsNeutral && (!string.IsNullOrEmpty(e.TargetRaceDefName) || !string.IsNullOrEmpty(e.ApparelDefName)))
                {
                    result.Add(e);
                }
            }
            return result;
        }

        /// <summary>
        /// Filters rules eligible for community upload across all 5 apparel-first fallback tiers:
        /// - Tier 1: Apparel + TargetRace + BodyType
        /// - Tier 2: Apparel + TargetRace (default across bodyTypes)
        /// - Tier 3: Apparel (global default across wearing races)
        /// - Tier 4: HAR TargetRace + BodyType (excludes overwriting built-in vanilla Human race base)
        /// - Tier 5: HAR TargetRace default
        /// </summary>
        public static List<UserTuningEntry> FilterUploadableRules(IReadOnlyList<UserTuningEntry> entries)
        {
            var result = new List<UserTuningEntry>();
            if (entries == null) return result;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null || e.IsNeutral) continue;
                bool hasApp = !string.IsNullOrWhiteSpace(e.ApparelDefName);
                bool hasRace = !string.IsNullOrWhiteSpace(e.TargetRaceDefName);
                if (!hasApp && !hasRace) continue;
                // Disallow invalid (Apparel="", Race="", BodyType="Thin") orphan bodyType without race
                if (!hasRace && !string.IsNullOrWhiteSpace(e.BodyTypeDefName)) continue;
                // Protect vanilla Human's global race-level base tuning from community overwrite
                if (!hasApp && string.Equals(e.TargetRaceDefName, "Human", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(e);
            }
            return result;
        }

        public static List<UserTuningEntry> FilterUploadableLeafRules(IReadOnlyList<UserTuningEntry> entries)
        {
            var result = new List<UserTuningEntry>();
            if (entries == null) return result;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e != null && !e.IsNeutral &&
                    !string.IsNullOrWhiteSpace(e.ApparelDefName) &&
                    !string.IsNullOrWhiteSpace(e.TargetRaceDefName) &&
                    !string.IsNullOrWhiteSpace(e.BodyTypeDefName))
                {
                    result.Add(e);
                }
            }
            return result;
        }

        private static bool AreAllLeafApparelRules(IReadOnlyList<UserTuningEntry> entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (string.IsNullOrWhiteSpace(e.ApparelDefName) ||
                    string.IsNullOrWhiteSpace(e.TargetRaceDefName) ||
                    string.IsNullOrWhiteSpace(e.BodyTypeDefName))
                    return false;
            }
            return true;
        }

        private static string BuildCombinedSummary(
            List<UserTuningEntry> entries,
            List<RaceProfile> races,
            Dictionary<string, string> pkgs,
            Dictionary<string, Garment> garments)
        {
            var parts = new List<string>(4);
            if (races != null && races.Count > 0)
                parts.Add(races.Count == 1 ? $"Race:{races[0].DefName}" : $"{races.Count} Races ({races[0].DefName}+)");
            if (pkgs != null && pkgs.Count > 0)
                parts.Add($"{pkgs.Count} PkgBindings");
            if (garments != null && garments.Count > 0)
                parts.Add($"{garments.Count} Garments");
            if (entries != null && entries.Count > 0)
                parts.Add(entries.Count == 1 ? entries[0].BuildDisplayLabel() : $"{entries[0].BuildDisplayLabel()} (+{entries.Count - 1})");

            return parts.Count > 0 ? string.Join(" · ", parts) : "Empty";
        }

        private static void WriteTuningOverridesObject(Utf8JsonWriter writer, IReadOnlyList<UserTuningEntry> rawEntries, bool communitySafeOnly)
        {
            var entries = communitySafeOnly ? FilterUploadableRules(rawEntries) : FilterNonNeutral(rawEntries);

            var raceGroups = new SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, UserTuningEntry> bts)>(StringComparer.OrdinalIgnoreCase);
            var appGroups = new SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, UserTuningEntry> bts)> byRace)>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (string.IsNullOrEmpty(e.ApparelDefName))
                {
                    if (string.IsNullOrEmpty(e.TargetRaceDefName)) continue;
                    if (!raceGroups.TryGetValue(e.TargetRaceDefName, out var grp))
                        grp = (null, new SortedDictionary<string, UserTuningEntry>(StringComparer.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(e.BodyTypeDefName))
                        grp.def = e;
                    else
                        grp.bts[e.BodyTypeDefName] = e;
                    raceGroups[e.TargetRaceDefName] = grp;
                }
                else
                {
                    if (!appGroups.TryGetValue(e.ApparelDefName, out var agrp))
                        agrp = (null, new SortedDictionary<string, (UserTuningEntry, SortedDictionary<string, UserTuningEntry>)>(StringComparer.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(e.TargetRaceDefName))
                    {
                        agrp.def = e;
                    }
                    else
                    {
                        if (!agrp.byRace.TryGetValue(e.TargetRaceDefName, out var rgrp))
                            rgrp = (null, new SortedDictionary<string, UserTuningEntry>(StringComparer.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(e.BodyTypeDefName))
                            rgrp.def = e;
                        else
                            rgrp.bts[e.BodyTypeDefName] = e;
                        agrp.byRace[e.TargetRaceDefName] = rgrp;
                    }
                    appGroups[e.ApparelDefName] = agrp;
                }
            }

            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 3);

            if (raceGroups.Count > 0)
            {
                writer.WritePropertyName("races");
                writer.WriteStartObject();
                foreach (var kv in raceGroups)
                {
                    writer.WritePropertyName(kv.Key);
                    WriteRaceNode(writer, kv.Value.def, kv.Value.bts);
                }
                writer.WriteEndObject();
            }

            if (appGroups.Count > 0)
            {
                writer.WritePropertyName("apparel");
                writer.WriteStartObject();
                foreach (var kv in appGroups)
                {
                    writer.WritePropertyName(kv.Key);
                    writer.WriteStartObject();
                    if (kv.Value.def != null)
                    {
                        writer.WritePropertyName("default");
                        WriteTuningValues(writer, kv.Value.def);
                    }
                    if (kv.Value.byRace.Count > 0)
                    {
                        writer.WritePropertyName("byTargetRace");
                        writer.WriteStartObject();
                        foreach (var rkv in kv.Value.byRace)
                        {
                            writer.WritePropertyName(rkv.Key);
                            WriteRaceNode(writer, rkv.Value.def, rkv.Value.bts);
                        }
                        writer.WriteEndObject();
                    }
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        private static void WriteRaceNode(
            Utf8JsonWriter writer,
            UserTuningEntry defEntry,
            SortedDictionary<string, UserTuningEntry> bodyTypes)
        {
            writer.WriteStartObject();
            if (defEntry != null)
            {
                writer.WritePropertyName("default");
                WriteTuningValues(writer, defEntry);
            }
            if (bodyTypes.Count > 0)
            {
                writer.WritePropertyName("bodyTypes");
                writer.WriteStartObject();
                foreach (var btKv in bodyTypes)
                {
                    writer.WritePropertyName(btKv.Key);
                    WriteTuningValues(writer, btKv.Value);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }

        private static void WriteTuningValues(Utf8JsonWriter writer, UserTuningEntry e)
        {
            writer.WriteStartObject();
            if (Mathf.Abs(e.OffsetX) >= 0.0005f) writer.WriteNumber("offsetX", Round4(e.OffsetX));
            if (Mathf.Abs(e.OffsetY) >= 0.0005f) writer.WriteNumber("offsetY", Round4(e.OffsetY));
            if (Mathf.Abs(e.ScaleX - 1f) >= 0.0005f) writer.WriteNumber("scaleX", Round4(e.ScaleX));
            if (Mathf.Abs(e.ScaleY - 1f) >= 0.0005f) writer.WriteNumber("scaleY", Round4(e.ScaleY));
            if (e.HasStrength) writer.WriteNumber("strength", Round4(e.Strength));
            if (e.HasStiffness) writer.WriteNumber("stiffness", Round4(e.Stiffness));
            WriteDirTuning(writer, "south", e.South);
            WriteDirTuning(writer, "east", e.East);
            WriteDirTuning(writer, "north", e.North);
            writer.WriteEndObject();
        }

        private static void WriteDirTuning(Utf8JsonWriter writer, string propName, UserDirTuning d)
        {
            var values = d?.ToDirTuning();
            if (values == null) return;
            writer.WritePropertyName(propName);
            writer.WriteStartObject();
            if (values.OffsetX is float ox) writer.WriteNumber("offsetX", Round4(ox));
            if (values.OffsetY is float oy) writer.WriteNumber("offsetY", Round4(oy));
            if (values.ScaleX is float sx) writer.WriteNumber("scaleX", sx == 1f ? 1 : Round4(sx));
            if (values.ScaleY is float sy) writer.WriteNumber("scaleY", sy == 1f ? 1 : Round4(sy));
            if (values.Strength is float strength) writer.WriteNumber("strength", Round4(strength));
            if (values.Stiffness is float stiffness) writer.WriteNumber("stiffness", Round4(stiffness));
            writer.WriteEndObject();
        }

        private static double Round4(float val) => Math.Round(val, 4);
    }
}

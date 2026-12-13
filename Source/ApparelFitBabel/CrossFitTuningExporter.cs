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
    /// Serializes user-authored tuning overrides into minimal schema-v3 JSON compatible with
    /// Common/CrossFitProfiles/tuning_overrides.json, and builds community submission payloads.
    /// </summary>
    public static class CrossFitTuningExporter
    {
        public static string ExportTuningOverridesJson(IReadOnlyList<UserTuningEntry> entries, bool indented = true)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
            {
                WriteTuningOverridesObject(writer, entries);
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string BuildSubmissionPayloadJson(
            IReadOnlyList<UserTuningEntry> entries,
            string submitter,
            string note)
        {
            var validEntries = FilterUploadableLeafRules(entries);
            string summary = BuildSummary(validEntries);

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 3);
                writer.WriteString("modVersion", "1.7");
                writer.WriteString("submitter", string.IsNullOrWhiteSpace(submitter) ? "Anonymous" : submitter.Trim());
                writer.WriteString("note", note?.Trim() ?? string.Empty);
                writer.WriteNumber("entryCount", validEntries.Count);
                writer.WriteString("summary", summary);
                writer.WritePropertyName("tuningOverrides");
                WriteTuningOverridesObject(writer, validEntries, leafApparelOnly: true);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string SaveExportToDisk(IReadOnlyList<UserTuningEntry> entries)
        {
            string dir = Path.Combine(GenFilePaths.ConfigFolderPath, "ApparelFitBabel", "ExportedTunings");
            Directory.CreateDirectory(dir);
            string fileName = $"tuning_override_{DateTime.Now:yyyyMMdd_HHmmss}.json";
            string fullPath = Path.Combine(dir, fileName);
            string json = ExportTuningOverridesJson(entries, indented: true);
            if (File.Exists(fullPath))
                fullPath = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(fileName)}_{Guid.NewGuid():N}.json");
            using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(json);
            return fullPath;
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
        /// Filters strictly to community-uploadable leaf rules:
        /// single TargetRace + single BodyType + single Apparel only (no race-level or default rules).
        /// </summary>
        public static List<UserTuningEntry> FilterUploadableLeafRules(IReadOnlyList<UserTuningEntry> entries)
        {
            var result = new List<UserTuningEntry>();
            if (entries == null) return result;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e != null
                    && !e.IsNeutral
                    && !string.IsNullOrWhiteSpace(e.ApparelDefName)
                    && !string.IsNullOrWhiteSpace(e.TargetRaceDefName)
                    && !string.IsNullOrWhiteSpace(e.BodyTypeDefName))
                {
                    result.Add(e);
                }
            }
            return result;
        }

        private static string BuildSummary(List<UserTuningEntry> entries)
        {
            if (entries.Count == 0) return "Empty";
            if (entries.Count == 1) return entries[0].BuildDisplayLabel();
            return $"{entries[0].BuildDisplayLabel()} (+{entries.Count - 1} more)";
        }

        private static void WriteTuningOverridesObject(Utf8JsonWriter writer, IReadOnlyList<UserTuningEntry> rawEntries, bool leafApparelOnly = false)
        {
            var entries = leafApparelOnly ? FilterUploadableLeafRules(rawEntries) : FilterNonNeutral(rawEntries);

            // Group race-level entries: race -> (default, bodyTypes)
            var raceGroups = new SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, UserTuningEntry> bts)>(StringComparer.OrdinalIgnoreCase);
            // Group apparel-level entries: apparel -> (default, byTargetRace -> (default, bodyTypes))
            var appGroups = new SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, (UserTuningEntry def, SortedDictionary<string, UserTuningEntry> bts)> byRace)>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (string.IsNullOrEmpty(e.ApparelDefName))
                {
                    if (string.IsNullOrEmpty(e.TargetRaceDefName)) continue;
                    if (!raceGroups.TryGetValue(e.TargetRaceDefName, out var grp))
                    {
                        grp = (null, new SortedDictionary<string, UserTuningEntry>(StringComparer.OrdinalIgnoreCase));
                    }
                    if (string.IsNullOrEmpty(e.BodyTypeDefName))
                        grp.def = e;
                    else
                        grp.bts[e.BodyTypeDefName] = e;
                    raceGroups[e.TargetRaceDefName] = grp;
                }
                else
                {
                    if (!appGroups.TryGetValue(e.ApparelDefName, out var agrp))
                    {
                        agrp = (null, new SortedDictionary<string, (UserTuningEntry, SortedDictionary<string, UserTuningEntry>)>(StringComparer.OrdinalIgnoreCase));
                    }
                    if (string.IsNullOrEmpty(e.TargetRaceDefName))
                    {
                        agrp.def = e;
                    }
                    else
                    {
                        if (!agrp.byRace.TryGetValue(e.TargetRaceDefName, out var rgrp))
                        {
                            rgrp = (null, new SortedDictionary<string, UserTuningEntry>(StringComparer.OrdinalIgnoreCase));
                        }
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
            if (values.ScaleX is float sx) writer.WriteNumber("scaleX", Round4(sx));
            if (values.ScaleY is float sy) writer.WriteNumber("scaleY", Round4(sy));
            if (values.Strength is float strength) writer.WriteNumber("strength", Round4(strength));
            if (values.Stiffness is float stiffness) writer.WriteNumber("stiffness", Round4(stiffness));
            writer.WriteEndObject();
        }

        private static double Round4(float val) => Math.Round(val, 4);
    }
}

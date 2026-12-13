using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RimWorld;
using Verse;

namespace ApparelFitBabel
{
    public sealed class DirSilhouette
    {
        internal float SideArtDegrees { get; set; }
        public float YTop { get; set; }
        public float YBot { get; set; }
        public float[] Cx { get; set; } = Array.Empty<float>();
        public float[] Hw { get; set; } = Array.Empty<float>();

        // Optional lower-leg silhouette [YBot..YFoot] for legged races (socks, boots, stockings, leg-rings)
        public float YFoot { get; set; }
        public float[] LegCx { get; set; } = Array.Empty<float>();
        public float[] LegHw { get; set; } = Array.Empty<float>();

        public float Height => Math.Max(0.05f, YBot - YTop);
        public bool HasLegs => YFoot > YBot + 0.03f && LegCx.Length >= 2 && LegHw.Length >= 2;
        public float LegHeight => Math.Max(0.03f, YFoot - YBot);

        public void Sample(float frac, out float cx, out float hw)
        {
            int n = Cx.Length;
            if (n == 0)
            {
                cx = 0.5f;
                hw = 0.12f;
                return;
            }
            float f = Math.Clamp(frac, 0f, 1f) * (n - 1);
            int i0 = Math.Clamp((int)MathF.Floor(f), 0, n - 1);
            int i1 = Math.Clamp(i0 + 1, 0, n - 1);
            float t = f - i0;
            cx = Cx[i0] * (1f - t) + Cx[i1] * t;
            hw = Hw[i0] * (1f - t) + Hw[i1] * t;
        }

        public void SampleLeg(float legFrac, out float cx, out float hw)
        {
            int n = LegCx.Length;
            if (n == 0)
            {
                Sample(1f, out cx, out hw);
                return;
            }
            float f = Math.Clamp(legFrac, 0f, 1f) * (n - 1);
            int i0 = Math.Clamp((int)MathF.Floor(f), 0, n - 1);
            int i1 = Math.Clamp(i0 + 1, 0, n - 1);
            float t = f - i0;
            cx = LegCx[i0] * (1f - t) + LegCx[i1] * t;
            hw = LegHw[i0] * (1f - t) + LegHw[i1] * t;
        }
    }

    public sealed class BodyTypeSilhouette
    {
        public DirSilhouette South { get; set; }
        public DirSilhouette East { get; set; }
        public DirSilhouette North { get; set; }
        public float WaistFrac { get; set; } = 0.52f;

        public DirSilhouette ForRot(Rot4 rot)
        {
            if (rot == Rot4.North) return North ?? South;
            if (rot == Rot4.East || rot == Rot4.West) return East ?? South;
            return South;
        }

        public void ComputeWaistAnchor()
        {
            float[] shw = South?.Hw;
            if (shw == null || shw.Length < 20)
            {
                WaistFrac = 0.52f;
                return;
            }
            int n = shw.Length;
            int cPeak = 4;
            for (int i = 5; i <= 11 && i < n; i++)
                if (shw[i] > shw[cPeak]) cPeak = i;
            int hPeak = 14;
            for (int i = 15; i <= 21 && i < n; i++)
                if (shw[i] > shw[hPeak]) hPeak = i;

            int wLo = Math.Max(8, cPeak + 1);
            int wHi = Math.Min(17, hPeak - 1);
            if (wHi >= wLo)
            {
                int wIdx = wLo;
                for (int i = wLo + 1; i <= wHi; i++)
                    if (shw[i] < shw[wIdx]) wIdx = i;
                float refPeak = Math.Min(shw[cPeak], shw[hPeak]);
                if (shw[wIdx] < refPeak * 0.94f)
                {
                    WaistFrac = Math.Clamp((float)wIdx / (n - 1), 0.42f, 0.64f);
                    return;
                }
            }
            WaistFrac = 0.52f;
        }
    }

    public sealed class RaceProfile
    {
        public string DefName { get; set; } = "";
        public string Label { get; set; } = "";
        public string PackageId { get; set; } = "";
        public string ModName { get; set; } = "";
        public float DrawScaleX { get; set; } = 1f;
        public float DrawScaleZ { get; set; } = 1f;
        public string ArtShapeHash { get; set; } = "";
        public bool IsAutoExtracted { get; set; }
        public List<string> AdultBodyTypes { get; } = new();
        public Dictionary<string, BodyTypeSilhouette> Profiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TryGetBodyType(string bodyTypeName, out string resolvedBt, out BodyTypeSilhouette sil)
        {
            if (!string.IsNullOrEmpty(bodyTypeName) && Profiles.TryGetValue(bodyTypeName, out sil))
            {
                resolvedBt = bodyTypeName;
                return true;
            }
            foreach (string bt in AdultBodyTypes)
            {
                if (Profiles.TryGetValue(bt, out sil))
                {
                    resolvedBt = bt;
                    return true;
                }
            }
            foreach (var kv in Profiles)
            {
                resolvedBt = kv.Key;
                sil = kv.Value;
                return true;
            }
            resolvedBt = null;
            sil = null;
            return false;
        }
    }

    public sealed class DirTuning
    {
        public float? OffsetX { get; set; }
        public float? OffsetY { get; set; }
        public float? ScaleX { get; set; }
        public float? ScaleY { get; set; }
        public float? Strength { get; set; }
        public float? Stiffness { get; set; }
    }

    public sealed class TuningOverride
    {
        public float OffsetX { get; set; } = 0f;
        public float OffsetY { get; set; } = 0f;
        public float ScaleX { get; set; } = 1f;
        public float ScaleY { get; set; } = 1f;
        public float? Strength { get; set; }
        public float? Stiffness { get; set; }
        public DirTuning South { get; set; }
        public DirTuning East { get; set; }
        public DirTuning North { get; set; }

        public void GetForRot(Rot4 rot, float defaultStrength, out float offX, out float offY, out float scaleX, out float scaleY, out float strength, out float stiffness)
        {
            DirTuning d = rot == Rot4.North ? North : (rot == Rot4.East || rot == Rot4.West ? East : South);
            offX = d?.OffsetX ?? OffsetX;
            offY = d?.OffsetY ?? OffsetY;
            scaleX = d?.ScaleX ?? ScaleX;
            scaleY = d?.ScaleY ?? ScaleY;
            strength = d?.Strength ?? Strength ?? defaultStrength;
            stiffness = d?.Stiffness ?? Stiffness ?? 0f;
        }
    }

    /// <summary>
    /// Race-owned tuning node: BodyType branches strictly belong to their parent Race.
    /// </summary>
    public sealed class RaceTuningNode
    {
        public TuningOverride Default { get; set; }
        public Dictionary<string, TuningOverride> BodyTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Apparel-level fine-tuning node (highest priority over Race-level).
    /// </summary>
    public sealed class ApparelTuningNode
    {
        public TuningOverride Default { get; set; }
        public Dictionary<string, RaceTuningNode> ByTargetRace { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static class ProfileDatabase
    {
        public static readonly Dictionary<string, RaceProfile> Races = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, string> ApparelOwner = new(StringComparer.OrdinalIgnoreCase);
        public static readonly HashSet<string> SkipDeformApparel = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, string> PkgToRace = new(StringComparer.OrdinalIgnoreCase);
        public static readonly HashSet<string> AutoPkgToRaceKeys = new(StringComparer.OrdinalIgnoreCase);
        public static readonly HashSet<string> AutoSkipDeformApparel = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, RaceTuningNode> RaceTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, ApparelTuningNode> ApparelTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, RaceTuningNode> UserRaceTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, ApparelTuningNode> UserApparelTunings = new(StringComparer.OrdinalIgnoreCase);
        public static bool Loaded { get; private set; }
        public static string LoadedPath { get; private set; } = "";
        public static string ModRootDir { get; private set; } = "";

        public static string TryGetConfigSubDir(string subFolder)
        {
            try
            {
                string cfgRoot = GenFilePaths.ConfigFolderPath;
                if (string.IsNullOrEmpty(cfgRoot)) return null;
                return Path.Combine(cfgRoot, "ApparelFitBabel", subFolder);
            }
            catch
            {
                return null;
            }
        }

        public static void Load(string modRootDir)
        {
            Loaded = false;
            ModRootDir = modRootDir ?? "";
            try { FitRules.Load(modRootDir); }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Agent rules disabled: {ex.Message}");
            }
            Races.Clear();
            ApparelOwner.Clear();
            SkipDeformApparel.Clear();
            PkgToRace.Clear();
            AutoPkgToRaceKeys.Clear();
            AutoSkipDeformApparel.Clear();
            RaceTunings.Clear();
            ApparelTunings.Clear();

            string jsonPath = Path.Combine(modRootDir, "Common", "CrossFitProfiles", "race_profiles.json");
            LoadedPath = jsonPath;
            if (!File.Exists(jsonPath))
            {
                Log.Warning($"[ApparelFitBabel] Profile DB not found at {jsonPath}");
                return;
            }

            try
            {
                MergeRaceProfilesJson(jsonPath, isAutoExtracted: false, overwriteExisting: true);
                LoadTuningOverrides(Path.Combine(modRootDir, "Common", "CrossFitProfiles", "tuning_overrides.json"));

                // Tier 2 Overlay: Community Cloud Sync Cache (if downloaded by player)
                string commDir = TryGetConfigSubDir("CommunityCache");
                if (!string.IsNullOrEmpty(commDir) && Directory.Exists(commDir))
                {
                    FitRules.MergeOverlay(Path.Combine(commDir, "fit_rules.json"));
                    string commProfiles = Path.Combine(commDir, "race_profiles.json");
                    if (File.Exists(commProfiles))
                        MergeRaceProfilesJson(commProfiles, isAutoExtracted: false, overwriteExisting: true);
                    string commTunings = Path.Combine(commDir, "tuning_overrides.json");
                    if (File.Exists(commTunings))
                        LoadTuningOverrides(commTunings);
                }

                Loaded = true;
                Log.Message($"[ApparelFitBabel] Loaded static zero-texture DB: {Races.Count} races, {ApparelOwner.Count} apparel mappings ({SkipDeformApparel.Count} non-torso skip), {RaceTunings.Count} race nodes, {ApparelTunings.Count} apparel nodes.");
            }
            catch (Exception ex)
            {
                Log.Error($"[ApparelFitBabel] Failed to load profile DB: {ex}");
            }
        }

        public static void MergeRaceProfilesJson(string jsonPath, bool isAutoExtracted, bool overwriteExisting)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            if (root.TryGetProperty("pkgToRace", out var pkgEl) && pkgEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in pkgEl.EnumerateObject())
                {
                    string pkgKey = p.Name.ToLowerInvariant();
                    string val = p.Value.GetString() ?? "";
                    if (string.IsNullOrEmpty(val)) continue;
                    if (overwriteExisting || !PkgToRace.ContainsKey(pkgKey))
                    {
                        PkgToRace[pkgKey] = val;
                        if (isAutoExtracted) AutoPkgToRaceKeys.Add(pkgKey);
                        else AutoPkgToRaceKeys.Remove(pkgKey);
                    }
                }
            }

            if (root.TryGetProperty("apparelOwner", out var appEl) && appEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in appEl.EnumerateObject())
                {
                    if (overwriteExisting || !ApparelOwner.ContainsKey(p.Name))
                        ApparelOwner[p.Name] = p.Value.GetString() ?? "";
                }
            }

            if (root.TryGetProperty("skipDeform", out var skipEl) && skipEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in skipEl.EnumerateArray())
                {
                    string s = item.GetString();
                    if (!string.IsNullOrEmpty(s))
                    {
                        if (isAutoExtracted && !SkipDeformApparel.Contains(s))
                            AutoSkipDeformApparel.Add(s);
                        else if (!isAutoExtracted)
                            AutoSkipDeformApparel.Remove(s);
                        SkipDeformApparel.Add(s);
                    }
                }
            }

            if (root.TryGetProperty("races", out var racesEl) && racesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var rProp in racesEl.EnumerateObject())
                {
                    var rObj = rProp.Value;
                    string defName = rObj.TryGetProperty("defName", out var dn) ? (dn.GetString() ?? rProp.Name) : rProp.Name;
                    if (!overwriteExisting && Races.ContainsKey(defName))
                        continue;

                    RaceProfile rp = ParseRaceProfileElement(defName, rObj, isAutoExtracted);
                    if (rp != null && rp.Profiles.Count > 0)
                        Races[rp.DefName] = rp;
                }
            }
        }

        internal static RaceProfile ParseRaceProfileElement(string fallbackName, JsonElement rObj, bool isAutoExtracted)
        {
            var rp = new RaceProfile
            {
                DefName = rObj.TryGetProperty("defName", out var dn) ? (dn.GetString() ?? fallbackName) : fallbackName,
                Label = rObj.TryGetProperty("label", out var lb) ? (lb.GetString() ?? fallbackName) : fallbackName,
                PackageId = rObj.TryGetProperty("packageId", out var pk) ? (pk.GetString() ?? "").ToLowerInvariant() : "",
                ModName = rObj.TryGetProperty("modName", out var mn) ? (mn.GetString() ?? "") : "",
                ArtShapeHash = rObj.TryGetProperty("artShapeHash", out var ah) ? (ah.GetString() ?? "") : "",
                IsAutoExtracted = isAutoExtracted
            };

            if (rObj.TryGetProperty("customDrawSize", out var ds) && ds.ValueKind == JsonValueKind.Array && ds.GetArrayLength() >= 2)
            {
                rp.DrawScaleX = ds[0].GetSingle();
                rp.DrawScaleZ = ds[1].GetSingle();
            }

            if (rObj.TryGetProperty("adultBodyTypes", out var bts) && bts.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in bts.EnumerateArray())
                {
                    string s = b.GetString();
                    if (!string.IsNullOrEmpty(s)) rp.AdultBodyTypes.Add(s);
                }
            }

            if (rObj.TryGetProperty("profiles", out var profs) && profs.ValueKind == JsonValueKind.Object)
            {
                foreach (var btProp in profs.EnumerateObject())
                {
                    var btsil = new BodyTypeSilhouette
                    {
                        South = ParseDir(btProp.Value, "south"),
                        East = ParseDir(btProp.Value, "east"),
                        North = ParseDir(btProp.Value, "north"),
                    };
                    if (btsil.South != null)
                    {
                        if (btsil.East != null &&
                            FitRules.Current.SourceSideDegrees?.TryGetValue(rp.DefName, out float degrees) == true &&
                            float.IsFinite(degrees) && Math.Abs(degrees) <= 30f)
                            btsil.East.SideArtDegrees = degrees;
                        btsil.ComputeWaistAnchor();
                        rp.Profiles[btProp.Name] = btsil;
                    }
                }
            }
            return rp;
        }

        private static void LoadTuningOverrides(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("races", out var racesEl) && racesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in racesEl.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.Object)
                            MergeRaceTuningNode(RaceTunings, p.Name, p.Value);
                }

                if (root.TryGetProperty("apparel", out var appEl) && appEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in appEl.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.Object)
                            MergeApparelTuningNode(ApparelTunings, p.Name, p.Value);
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[ApparelFitBabel] Failed to parse tuning_overrides.json: {ex.Message}");
            }
        }

        private static void MergeRaceTuningNode(Dictionary<string, RaceTuningNode> targetMap, string raceKey, JsonElement el)
        {
            var parsed = ParseRaceTuningNode(el);
            if (!targetMap.TryGetValue(raceKey, out var existing))
            {
                targetMap[raceKey] = parsed;
                return;
            }
            if (parsed.Default != null) existing.Default = parsed.Default;
            foreach (var kv in parsed.BodyTypes)
                existing.BodyTypes[kv.Key] = kv.Value;
        }

        private static void MergeApparelTuningNode(Dictionary<string, ApparelTuningNode> targetMap, string appKey, JsonElement el)
        {
            var parsed = ParseApparelTuningNode(el);
            if (!targetMap.TryGetValue(appKey, out var existing))
            {
                targetMap[appKey] = parsed;
                return;
            }
            if (parsed.Default != null) existing.Default = parsed.Default;
            foreach (var rkv in parsed.ByTargetRace)
            {
                if (!existing.ByTargetRace.TryGetValue(rkv.Key, out var exRace))
                {
                    existing.ByTargetRace[rkv.Key] = rkv.Value;
                }
                else
                {
                    if (rkv.Value.Default != null) exRace.Default = rkv.Value.Default;
                    foreach (var bkv in rkv.Value.BodyTypes)
                        exRace.BodyTypes[bkv.Key] = bkv.Value;
                }
            }
        }

        private static RaceTuningNode ParseRaceTuningNode(JsonElement el)
        {
            var node = new RaceTuningNode();
            if (el.TryGetProperty("default", out var defEl) && defEl.ValueKind == JsonValueKind.Object)
                node.Default = ParseTuning(defEl);

            if (el.TryGetProperty("bodyTypes", out var btsEl) && btsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var btProp in btsEl.EnumerateObject())
                    if (btProp.Value.ValueKind == JsonValueKind.Object)
                        node.BodyTypes[btProp.Name] = ParseTuning(btProp.Value);
            }
            return node;
        }

        private static ApparelTuningNode ParseApparelTuningNode(JsonElement el)
        {
            var node = new ApparelTuningNode();
            if (el.TryGetProperty("default", out var defEl) && defEl.ValueKind == JsonValueKind.Object)
                node.Default = ParseTuning(defEl);

            if (el.TryGetProperty("byTargetRace", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var rProp in trEl.EnumerateObject())
                    if (rProp.Value.ValueKind == JsonValueKind.Object)
                        node.ByTargetRace[rProp.Name] = ParseRaceTuningNode(rProp.Value);
            }
            return node;
        }

        private static DirTuning ParseDirTuning(JsonElement parent, string key)
        {
            if (!parent.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object)
                return null;
            var dt = new DirTuning();
            if (el.TryGetProperty("offsetX", out var ox) && ox.ValueKind == JsonValueKind.Number) dt.OffsetX = ox.GetSingle();
            if (el.TryGetProperty("offsetY", out var oy) && oy.ValueKind == JsonValueKind.Number) dt.OffsetY = oy.GetSingle();
            if (el.TryGetProperty("scaleX", out var sx) && sx.ValueKind == JsonValueKind.Number) dt.ScaleX = sx.GetSingle();
            if (el.TryGetProperty("scaleY", out var sy) && sy.ValueKind == JsonValueKind.Number) dt.ScaleY = sy.GetSingle();
            if (el.TryGetProperty("strength", out var st) && st.ValueKind == JsonValueKind.Number) dt.Strength = st.GetSingle();
            if (el.TryGetProperty("stiffness", out var sf) && sf.ValueKind == JsonValueKind.Number) dt.Stiffness = sf.GetSingle();
            return dt;
        }

        private static TuningOverride ParseTuning(JsonElement el)
        {
            var t = new TuningOverride();
            if (el.TryGetProperty("offsetX", out var ox) && ox.ValueKind == JsonValueKind.Number) t.OffsetX = ox.GetSingle();
            if (el.TryGetProperty("offsetY", out var oy) && oy.ValueKind == JsonValueKind.Number) t.OffsetY = oy.GetSingle();
            if (el.TryGetProperty("scaleX", out var sx) && sx.ValueKind == JsonValueKind.Number) t.ScaleX = sx.GetSingle();
            if (el.TryGetProperty("scaleY", out var sy) && sy.ValueKind == JsonValueKind.Number) t.ScaleY = sy.GetSingle();
            if (el.TryGetProperty("strength", out var st) && st.ValueKind == JsonValueKind.Number) t.Strength = st.GetSingle();
            if (el.TryGetProperty("stiffness", out var sf) && sf.ValueKind == JsonValueKind.Number) t.Stiffness = sf.GetSingle();
            t.South = ParseDirTuning(el, "south");
            t.East = ParseDirTuning(el, "east");
            t.North = ParseDirTuning(el, "north");
            return t;
        }

        public static void ApplyUserTunings(IReadOnlyList<UserTuningEntry> entries)
        {
            UserRaceTunings.Clear();
            UserApparelTunings.Clear();

            if (entries == null) return;
            foreach (var entry in entries)
                if (entry != null && !entry.IsNeutral) UpdateUserTuning(entry);
        }

        internal static void UpdateUserTuning(UserTuningEntry entry, bool remove = false)
        {
            string race = entry.TargetRaceDefName;
            string apparel = entry.ApparelDefName;
            string body = entry.BodyTypeDefName;
            TuningOverride value = remove || entry.IsNeutral ? null : entry.ToRuntimeTuning();
            var races = UserRaceTunings;
            if (!string.IsNullOrEmpty(apparel))
            {
                if (!UserApparelTunings.TryGetValue(apparel, out var app))
                {
                    if (value == null) return;
                    UserApparelTunings[apparel] = app = new ApparelTuningNode();
                }
                if (string.IsNullOrEmpty(race))
                {
                    app.Default = value;
                    return;
                }
                races = app.ByTargetRace;
            }
            if (string.IsNullOrEmpty(race)) return;
            if (!races.TryGetValue(race, out var node))
            {
                if (value == null) return;
                races[race] = node = new RaceTuningNode();
            }
            if (string.IsNullOrEmpty(body)) node.Default = value;
            else if (value == null) node.BodyTypes.Remove(body);
            else node.BodyTypes[body] = value;
            if (node.Default == null && node.BodyTypes.Count == 0) races.Remove(race);
        }

        public static bool ShouldSkipApparelDeform(ThingDef apparelDef)
        {
            if (apparelDef == null) return true;
            if (!string.IsNullOrEmpty(apparelDef.defName) && SkipDeformApparel.Contains(apparelDef.defName))
                return true;

            var app = apparelDef.apparel;
            if (app == null) return true;

            if (!app.developmentalStageFilter.Has(DevelopmentalStage.Adult)
                && !app.developmentalStageFilter.Has(DevelopmentalStage.Child))
                return true;

            var layers = app.layers;
            if (layers != null && layers.Contains(ApparelLayerDefOf.Overhead))
                return true;

            var bpgs = app.bodyPartGroups;
            if (bpgs != null && bpgs.Count > 0 && !bpgs.Contains(BodyPartGroupDefOf.Torso))
                return true;

            return false;
        }

        internal static string UserKey(UserTuningEntry entry)
        {
            string race = entry.TargetRaceDefName;
            string apparel = entry.ApparelDefName;
            string key = string.IsNullOrEmpty(apparel) ? $"race:{race}" :
                string.IsNullOrEmpty(race) ? $"app:{apparel}" : $"app:{apparel}/{race}";
            if (!string.IsNullOrEmpty(race) && !string.IsNullOrEmpty(entry.BodyTypeDefName))
                key += "/" + entry.BodyTypeDefName;
            return $"u:{key}";
        }

        public static TuningOverride ResolveTuning(
            string apparelDefName,
            string dstRace, string dstBt,
            out string matchedKey,
            string srcRace = null, string requestedBody = null)
        {
            bool isNativeRace = !string.IsNullOrEmpty(srcRace)
                && !string.IsNullOrEmpty(dstRace)
                && string.Equals(srcRace, dstRace, StringComparison.OrdinalIgnoreCase);

            TuningOverride userMatch = ResolveFromMaps(
                UserApparelTunings, UserRaceTunings,
                "u:",
                apparelDefName, dstRace, dstBt,
                allowUnscopedApparelDefault: !isNativeRace,
                allowRaceFallback: true,
                out matchedKey, requestedBody);
            if (userMatch != null)
            {
                return userMatch;
            }

            return ResolveFromMaps(
                ApparelTunings, RaceTunings,
                string.Empty,
                apparelDefName, dstRace, dstBt,
                allowUnscopedApparelDefault: !isNativeRace,
                allowRaceFallback: !isNativeRace,
                out matchedKey, requestedBody);
        }

        private static TuningOverride ResolveFromMaps(
            Dictionary<string, ApparelTuningNode> appMap,
            Dictionary<string, RaceTuningNode> raceMap,
            string keyPrefix,
            string apparelDefName,
            string dstRace, string dstBt,
            bool allowUnscopedApparelDefault,
            bool allowRaceFallback,
            out string matchedKey, string requestedBody = null)
        {
            if (!string.IsNullOrEmpty(apparelDefName) && appMap.TryGetValue(apparelDefName, out var appNode))
            {
                if (!string.IsNullOrEmpty(dstRace) && appNode.ByTargetRace.TryGetValue(dstRace, out var trNode))
                {
                    if (!string.IsNullOrEmpty(requestedBody) && requestedBody != dstBt &&
                        trNode.BodyTypes.TryGetValue(requestedBody, out var exact))
                    {
                        matchedKey = $"{keyPrefix}app:{apparelDefName}/{dstRace}/{requestedBody}";
                        return exact;
                    }
                    if (!string.IsNullOrEmpty(dstBt) && trNode.BodyTypes.TryGetValue(dstBt, out var trBt))
                    {
                        matchedKey = $"{keyPrefix}app:{apparelDefName}/{dstRace}/{dstBt}";
                        return trBt;
                    }
                    if (trNode.Default != null)
                    {
                        matchedKey = $"{keyPrefix}app:{apparelDefName}/{dstRace}";
                        return trNode.Default;
                    }
                }
                if (allowUnscopedApparelDefault && appNode.Default != null)
                {
                    matchedKey = $"{keyPrefix}app:{apparelDefName}";
                    return appNode.Default;
                }
            }

            if (allowRaceFallback && !string.IsNullOrEmpty(dstRace) && raceMap.TryGetValue(dstRace, out var raceNode))
            {
                if (!string.IsNullOrEmpty(requestedBody) && requestedBody != dstBt &&
                    raceNode.BodyTypes.TryGetValue(requestedBody, out var exact))
                {
                    matchedKey = $"{keyPrefix}race:{dstRace}/{requestedBody}";
                    return exact;
                }
                if (!string.IsNullOrEmpty(dstBt) && raceNode.BodyTypes.TryGetValue(dstBt, out var rBt))
                {
                    matchedKey = $"{keyPrefix}race:{dstRace}/{dstBt}";
                    return rBt;
                }
                if (raceNode.Default != null)
                {
                    matchedKey = $"{keyPrefix}race:{dstRace}";
                    return raceNode.Default;
                }
            }

            matchedKey = "";
            return null;
        }

        private static DirSilhouette ParseDir(JsonElement parent, string key)
        {
            if (!parent.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object)
                return null;
            var dir = new DirSilhouette
            {
                YTop = el.GetProperty("yTop").GetSingle(),
                YBot = el.GetProperty("yBot").GetSingle(),
                Cx = ReadFloatArray(el.GetProperty("cx")),
                Hw = ReadFloatArray(el.GetProperty("hw")),
            };
            if (el.TryGetProperty("yFoot", out var yfEl) && yfEl.ValueKind == JsonValueKind.Number &&
                el.TryGetProperty("legCx", out var lcxEl) && lcxEl.ValueKind == JsonValueKind.Array &&
                el.TryGetProperty("legHw", out var lhwEl) && lhwEl.ValueKind == JsonValueKind.Array)
            {
                dir.YFoot = yfEl.GetSingle();
                dir.LegCx = ReadFloatArray(lcxEl);
                dir.LegHw = ReadFloatArray(lhwEl);
            }
            return dir;
        }

        private static float[] ReadFloatArray(JsonElement arr)
        {
            int len = arr.GetArrayLength();
            var res = new float[len];
            int i = 0;
            foreach (var v in arr.EnumerateArray())
                res[i++] = v.GetSingle();
            return res;
        }

        public static string ResolveApparelSourceRace(ThingDef apparelDef)
        {
            if (apparelDef == null) return null;
            if (ApparelOwner.TryGetValue(apparelDef.defName, out string race) && Races.ContainsKey(race))
                return race;

            var pack = apparelDef.modContentPack;
            if (pack != null && (pack.IsCoreMod || pack.IsOfficialMod) && Races.ContainsKey("Human"))
                return "Human";

            string pkg = pack?.PackageId?.ToLowerInvariant();
            if (!string.IsNullOrEmpty(pkg) && PkgToRace.TryGetValue(pkg, out string pkgRace) && Races.ContainsKey(pkgRace))
                return pkgRace;

            return null;
        }

        public static bool HasRaceProfile(ThingDef raceDef)
        {
            return raceDef != null && Races.ContainsKey(raceDef.defName);
        }
    }
}

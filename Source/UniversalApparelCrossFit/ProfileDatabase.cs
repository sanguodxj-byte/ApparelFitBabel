using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RimWorld;
using Verse;

namespace UniversalApparelCrossFit
{
    public sealed class DirSilhouette
    {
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

        public void GetForRot(Rot4 rot, float defaultStrength, float defaultStiffness, out float offX, out float offY, out float scaleX, out float scaleY, out float strength, out float stiffness)
        {
            DirTuning d = rot == Rot4.North ? North : (rot == Rot4.East || rot == Rot4.West ? East : South);
            offX = d?.OffsetX ?? OffsetX;
            offY = d?.OffsetY ?? OffsetY;
            scaleX = d?.ScaleX ?? ScaleX;
            scaleY = d?.ScaleY ?? ScaleY;
            strength = d?.Strength ?? Strength ?? defaultStrength;
            stiffness = d?.Stiffness ?? Stiffness ?? defaultStiffness;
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
        public static readonly Dictionary<string, RaceTuningNode> RaceTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, ApparelTuningNode> ApparelTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, RaceTuningNode> UserRaceTunings = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, ApparelTuningNode> UserApparelTunings = new(StringComparer.OrdinalIgnoreCase);
        public static int UserTuningRevision { get; private set; }

        public static bool Loaded { get; private set; }
        public static string LoadedPath { get; private set; } = "";

        public static void Load(string modRootDir) => Load(modRootDir, false);

        public static void Load(string modRootDir, bool offline)
        {
            Loaded = false;
            try { FitRules.Load(modRootDir); }
            catch (Exception ex) when (!offline)
            {
                Log.Warning($"[UniversalApparelCrossFit] Agent rules disabled: {ex.Message}");
            }
            Races.Clear();
            ApparelOwner.Clear();
            SkipDeformApparel.Clear();
            PkgToRace.Clear();
            RaceTunings.Clear();
            ApparelTunings.Clear();

            string jsonPath = Path.Combine(modRootDir, "Common", "CrossFitProfiles", "race_profiles.json");
            LoadedPath = jsonPath;
            if (!File.Exists(jsonPath))
            {
                Log.Warning($"[UniversalApparelCrossFit] Profile DB not found at {jsonPath}");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                var root = doc.RootElement;

                if (root.TryGetProperty("pkgToRace", out var pkgEl) && pkgEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in pkgEl.EnumerateObject())
                        PkgToRace[p.Name.ToLowerInvariant()] = p.Value.GetString() ?? "";
                }

                if (root.TryGetProperty("apparelOwner", out var appEl) && appEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in appEl.EnumerateObject())
                        ApparelOwner[p.Name] = p.Value.GetString() ?? "";
                }

                if (root.TryGetProperty("skipDeform", out var skipEl) && skipEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in skipEl.EnumerateArray())
                    {
                        string s = item.GetString();
                        if (!string.IsNullOrEmpty(s))
                            SkipDeformApparel.Add(s);
                    }
                }

                if (root.TryGetProperty("races", out var racesEl) && racesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var rProp in racesEl.EnumerateObject())
                    {
                        var rObj = rProp.Value;
                        var rp = new RaceProfile
                        {
                            DefName = rObj.TryGetProperty("defName", out var dn) ? (dn.GetString() ?? rProp.Name) : rProp.Name,
                            Label = rObj.TryGetProperty("label", out var lb) ? (lb.GetString() ?? rProp.Name) : rProp.Name,
                            PackageId = rObj.TryGetProperty("packageId", out var pk) ? (pk.GetString() ?? "").ToLowerInvariant() : "",
                            ModName = rObj.TryGetProperty("modName", out var mn) ? (mn.GetString() ?? "") : ""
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
                                    btsil.ComputeWaistAnchor();
                                    rp.Profiles[btProp.Name] = btsil;
                                }
                            }
                        }

                        if (rp.Profiles.Count > 0)
                            Races[rp.DefName] = rp;
                    }
                }

                LoadTuningOverrides(Path.Combine(modRootDir, "Common", "CrossFitProfiles", "tuning_overrides.json"));
                Loaded = true;
                if (!offline) Log.Message($"[UniversalApparelCrossFit] Loaded static zero-texture DB: {Races.Count} races, {ApparelOwner.Count} apparel mappings ({SkipDeformApparel.Count} non-torso skip), {RaceTunings.Count} race nodes, {ApparelTunings.Count} apparel nodes.");
            }
            catch (Exception ex)
            {
                if (offline) throw;
                Log.Error($"[UniversalApparelCrossFit] Failed to load profile DB: {ex}");
            }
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
                            RaceTunings[p.Name] = ParseRaceTuningNode(p.Value);
                }

                if (root.TryGetProperty("apparel", out var appEl) && appEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in appEl.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.Object)
                            ApparelTunings[p.Name] = ParseApparelTuningNode(p.Value);
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[UniversalApparelCrossFit] Failed to parse tuning_overrides.json: {ex.Message}");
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
            UserTuningRevision++;

            if (entries == null) return;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null || e.IsNeutral) continue;
                TuningOverride rt = e.ToRuntimeTuning();

                if (string.IsNullOrEmpty(e.ApparelDefName))
                {
                    if (string.IsNullOrEmpty(e.TargetRaceDefName)) continue;
                    if (!UserRaceTunings.TryGetValue(e.TargetRaceDefName, out var rNode))
                    {
                        rNode = new RaceTuningNode();
                        UserRaceTunings[e.TargetRaceDefName] = rNode;
                    }
                    if (string.IsNullOrEmpty(e.BodyTypeDefName))
                        rNode.Default = rt;
                    else
                        rNode.BodyTypes[e.BodyTypeDefName] = rt;
                }
                else
                {
                    if (!UserApparelTunings.TryGetValue(e.ApparelDefName, out var aNode))
                    {
                        aNode = new ApparelTuningNode();
                        UserApparelTunings[e.ApparelDefName] = aNode;
                    }
                    if (string.IsNullOrEmpty(e.TargetRaceDefName))
                    {
                        aNode.Default = rt;
                    }
                    else
                    {
                        if (!aNode.ByTargetRace.TryGetValue(e.TargetRaceDefName, out var trNode))
                        {
                            trNode = new RaceTuningNode();
                            aNode.ByTargetRace[e.TargetRaceDefName] = trNode;
                        }
                        if (string.IsNullOrEmpty(e.BodyTypeDefName))
                            trNode.Default = rt;
                        else
                            trNode.BodyTypes[e.BodyTypeDefName] = rt;
                    }
                }
            }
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

        /// <summary>
        /// Returns silhouette-preservation stiffness [0..1] for heavy armor and child apparel so rigid
        /// plates, mech frames, and child outfits preserve their original prototype rather than being
        /// over-squeezed onto slender silhouettes.
        /// </summary>
        public static float ResolveDefaultStiffness(ThingDef apparelDef, Pawn pawn)
        {
            if (apparelDef?.apparel == null) return 0f;

            bool isChildWearer = pawn?.story?.bodyType == BodyTypeDefOf.Child;
            bool isChildOnlyApparel = !apparelDef.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult)
                && apparelDef.apparel.developmentalStageFilter.Has(DevelopmentalStage.Child);
            if (isChildWearer || isChildOnlyApparel)
                return 0.62f;

            float sharp = 0f;
            float blunt = 0f;
            try
            {
                sharp = apparelDef.GetStatValueAbstract(StatDefOf.ArmorRating_Sharp);
                blunt = apparelDef.GetStatValueAbstract(StatDefOf.ArmorRating_Blunt);
            }
            catch { }

            string dn = apparelDef.defName ?? string.Empty;
            var tags = apparelDef.apparel.tags;
            bool hasUltraTag = ContainsAnyIgnoreCase(dn, "Cataphract", "Bulgasal", "Myeongil", "Exosuit", "SiegeArmor", "HeavyPower", "MechArmor", "PowerArmorHeavy");
            bool hasHeavyTag = ContainsAnyIgnoreCase(dn, "PowerArmor", "Marine", "Recon", "Plate", "Carapace", "Powered", "HeavyArmor");
            bool hasArmorWord = ContainsAnyIgnoreCase(dn, "Armor", "Armour");

            if (tags != null)
            {
                for (int i = 0; i < tags.Count; i++)
                {
                    string t = tags[i];
                    if (string.IsNullOrEmpty(t)) continue;
                    if (ContainsAnyIgnoreCase(t, "Cataphract", "Mech", "Siege"))
                        hasUltraTag = true;
                    if (ContainsAnyIgnoreCase(t, "SpacerMilitary", "PrestigeCombatGear", "RoyalCombatGear", "PowerArmor", "HeavyArmor", "EVA"))
                        hasHeavyTag = true;
                }
            }

            if (sharp >= 1.0f || (hasUltraTag && sharp >= 0.55f))
                return 0.70f;

            if (sharp >= 0.72f || blunt >= 0.45f || (hasHeavyTag && sharp >= 0.35f) || (hasArmorWord && sharp >= 0.45f))
                return 0.58f;

            return 0f;
        }

        private static bool ContainsAnyIgnoreCase(string text, params string[] needles)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < needles.Length; i++)
            {
                if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static bool HasExplicitTargetRaceTuning(string apparelDefName, string dstRace)
        {
            if (string.IsNullOrEmpty(dstRace)) return false;

            if (!string.IsNullOrEmpty(apparelDefName))
            {
                if (UserApparelTunings.TryGetValue(apparelDefName, out var uApp) && uApp.ByTargetRace.ContainsKey(dstRace))
                    return true;
                if (ApparelTunings.TryGetValue(apparelDefName, out var bApp) && bApp.ByTargetRace.ContainsKey(dstRace))
                    return true;
            }

            return UserRaceTunings.ContainsKey(dstRace);
        }

        /// <summary>
        /// Hierarchical priority (User overrides take priority over built-in tuning_overrides.json):
        /// 1. apparel[apparelDef].byTargetRace[dstRace].bodyTypes[dstBt]
        /// 2. apparel[apparelDef].byTargetRace[dstRace].default
        /// 3. apparel[apparelDef].default (skipped when srcRace == dstRace so native wearers are never corrupted)
        /// 4. races[dstRace].bodyTypes[dstBt]
        /// 5. races[dstRace].default
        /// </summary>
        public static TuningOverride ResolveTuning(
            string apparelDefName,
            string dstRace, string dstBt,
            out string matchedKey,
            string srcRace = null)
        {
            bool isNativeRace = !string.IsNullOrEmpty(srcRace)
                && !string.IsNullOrEmpty(dstRace)
                && string.Equals(srcRace, dstRace, StringComparison.OrdinalIgnoreCase);

            TuningOverride userMatch = ResolveFromMaps(
                UserApparelTunings, UserRaceTunings,
                $"u{UserTuningRevision}:",
                apparelDefName, dstRace, dstBt,
                allowUnscopedApparelDefault: !isNativeRace,
                allowRaceFallback: true,
                out matchedKey);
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
                out matchedKey);
        }

        public static TuningOverride ResolveBuiltInTuning(
            string apparelDefName,
            string dstRace, string dstBt,
            out string matchedKey)
        {
            return ResolveFromMaps(
                ApparelTunings, RaceTunings,
                string.Empty,
                apparelDefName, dstRace, dstBt,
                allowUnscopedApparelDefault: true,
                allowRaceFallback: true,
                out matchedKey);
        }

        private static TuningOverride ResolveFromMaps(
            Dictionary<string, ApparelTuningNode> appMap,
            Dictionary<string, RaceTuningNode> raceMap,
            string keyPrefix,
            string apparelDefName,
            string dstRace, string dstBt,
            bool allowUnscopedApparelDefault,
            bool allowRaceFallback,
            out string matchedKey)
        {
            if (!string.IsNullOrEmpty(apparelDefName) && appMap.TryGetValue(apparelDefName, out var appNode))
            {
                if (!string.IsNullOrEmpty(dstRace) && appNode.ByTargetRace.TryGetValue(dstRace, out var trNode))
                {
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

            string pkg = apparelDef.modContentPack?.PackageId?.ToLowerInvariant();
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

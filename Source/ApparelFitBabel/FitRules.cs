using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Verse;

namespace ApparelFitBabel;

// All lengths are in normalized texture space.
public sealed record RegionFit
{
    public float NeckWidth { get; init; } = 1;
    public float NeckOffset { get; init; }
    public float ShoulderWidth { get; init; } = 1;
    public float ChestWidth { get; init; } = 1;
    public float WaistWidth { get; init; } = 1;
    // An opt-in similarity transform uses one scale for the entire outfit.
    // Its only directional refinements are registration offsets, not shape edits.
    internal float UniformScale { get; init; }
    public float OffsetX { get; init; }
    public float OffsetY { get; init; }
    public float HipWidth { get; init; } = 1;
    public float HemWidth { get; init; } = 1;
    public float HemLength { get; init; } = 1;
    public float FrontDepth { get; init; } = 1;
    public float BackDepth { get; init; } = 1;
    public float RegionStiffness { get; init; } = 1;
    // Optional reviewed crop at a sewn hem for art with stockings attached.
    // Never applied on a target with visible legs.
    public float PelvisEnd { get; init; } = 1;
    public float HemArc { get; init; }
    public float AnchorDelta { get; init; } // waist height, fraction of torso

    internal float Width(float f, float waist)
    {
        static float Between(float a, float b, float t) => a + (b-a)*Math.Clamp(t, 0, 1);
        float w = f < .16f ? Between(NeckWidth, ShoulderWidth, f/.16f)
            : f < .31f ? Between(ShoulderWidth, ChestWidth, (f-.16f)/.15f)
            : f < waist ? Between(ChestWidth, WaistWidth, (f-.31f)/(waist-.31f))
            : f < .79f ? Between(WaistWidth, HipWidth, (f-waist)/(.79f-waist))
            : Between(HipWidth, HemWidth, (f-.79f)/.21f);
        return Math.Clamp(w, .65f, 1.55f);
    }
}

public sealed record FitTarget
{
    public string PreferredSourceBodyType { get; init; }
    public RegionFit South { get; init; }
    public RegionFit East { get; init; }
    public RegionFit North { get; init; }
    public float UniformScale { get; init; }
    public RegionFit For(Rot4 r)
    {
        var fit = r == Rot4.North ? North : r == Rot4.South ? South : East;
        return UniformScale > 0 ? (fit ?? FitRules.Neutral) with { UniformScale = this.UniformScale } : fit;
    }
}

public sealed record Garment
{
    public string SharedSource { get; init; }
    public string Kind { get; init; } = "shirt";
    // Only validated transparent gaps may exclude detached leg pieces.
    public Dictionary<string,float[]> Cuts { get; init; }
    // Optional garment-level leg-to-bean bifurcation crop (applied only when wearing on legless bean targets
    // and no explicit per-target RegionFit override exists).
    public float PelvisEnd { get; init; } = 1f;
    public float HemArc { get; init; }
    [JsonIgnore] public bool IsAutoExtracted { get; init; }

    public float Cut(string bt, Rot4 rot)
    {
        if (Cuts == null || !Cuts.TryGetValue(bt, out var c) || c?.Length != 3) return 1;
        float y = c[rot == Rot4.South ? 0 : rot == Rot4.North ? 2 : 1];
        return y > .45f && y < 1 ? y : 1;
    }
    public bool Loose => Kind is "coat" or "dress" or "cape";
}

public sealed class FitRules
{
    public Dictionary<string,float> SourceSideDegrees { get; init; } = new();
    public Dictionary<string,Garment> Garments { get; init; } = new();
    public Dictionary<string,FitTarget> Targets { get; init; } = new();
    public static FitRules Current { get; private set; } = new();
    private static readonly Garment Basic = new();
    public static readonly RegionFit Neutral = new();

    // Body type names can be shared across races. The wearer and apparel owner determine eligibility.
    public static bool NativeOnly(string wearerRace, string sourceRace, bool? officialApparel = null) =>
        string.Equals(wearerRace, "Human", StringComparison.OrdinalIgnoreCase) &&
        !(officialApparel ?? string.Equals(sourceRace, "Human", StringComparison.OrdinalIgnoreCase));

    public static bool NativeOnlyForWearer(string wearerRace, ThingDef apparel)
    {
        if (!string.Equals(wearerRace, "Human", StringComparison.OrdinalIgnoreCase)) return false;
        var pack = apparel?.modContentPack;
        if (pack != null) return NativeOnly(wearerRace, null, pack.IsCoreMod || pack.IsOfficialMod);
        return NativeOnly(wearerRace, ProfileDatabase.ResolveApparelSourceRace(apparel));
    }

    public static void Load(string root)
    {
        Current = new();
        string path = Path.Combine(root, "Common", "CrossFitProfiles", "fit_rules.json");
        if (!File.Exists(path)) return;
        var rules = JsonSerializer.Deserialize<FitRules>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (rules?.Garments == null || rules.Targets == null) throw new InvalidDataException("Invalid fit_rules.json");
        Current = rules;
    }

    public static void MergeOverlay(string overlayJsonPath)
    {
        if (!File.Exists(overlayJsonPath)) return;
        try
        {
            var overlay = JsonSerializer.Deserialize<FitRules>(File.ReadAllText(overlayJsonPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (overlay == null) return;
            if (overlay.SourceSideDegrees != null)
            {
                foreach (var kv in overlay.SourceSideDegrees)
                    Current.SourceSideDegrees[kv.Key] = kv.Value;
            }
            if (overlay.Garments != null)
            {
                foreach (var kv in overlay.Garments)
                    Current.Garments[kv.Key] = kv.Value;
            }
            if (overlay.Targets != null)
            {
                foreach (var kv in overlay.Targets)
                    Current.Targets[kv.Key] = kv.Value;
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"[ApparelFitBabel] Failed to merge community fit_rules overlay: {ex.Message}");
        }
    }

    public static Garment For(string def) =>
        Current.Garments.GetValueOrDefault(def ?? "") ?? Basic;
    public static FitTarget Override(string def, string race, string bt) =>
        Current.Targets.GetValueOrDefault($"{def}/{race}/{bt}");

    // Compare normalized art geometry, not HAR body-type names or world draw scales.
    // Retain a matching artwork unless the alternative has a meaningful advantage.
    public static string Select(string def, RaceProfile owner, string race, string bt,
        BodyTypeSilhouette target, Func<string,bool> available, string preferred = null)
    {
        if (NativeOnly(race, owner.DefName)) return null;
        if (race == owner.DefName || bt == "Child" || bt == "Baby") return bt;
        preferred ??= Override(def, race, bt)?.PreferredSourceBodyType;
        if (preferred != null && owner.AdultBodyTypes.Contains(preferred) &&
            owner.Profiles.ContainsKey(preferred) && available(preferred)) return preferred;
        float best = float.PositiveInfinity;
        string selected = null;
        foreach (string name in owner.AdultBodyTypes)
        {
            if (!owner.Profiles.TryGetValue(name, out var source) || !available(name)) continue;
            float cost = .4f * Distance(source.South, target.South)
                + .4f * Distance(source.East ?? source.South, target.East ?? target.South)
                + .2f * Distance(source.North ?? source.South, target.North ?? target.South)
                + (name == bt ? 0 : .11f);
            if (cost < best) { selected = name; best = cost; }
        }
        return selected;
    }

    private static float Distance(DirSilhouette s, DirSilhouette d)
    {
        float vertical = MathF.Log(d.Height / s.Height);
        // Uniform rescaling keeps the print intact. Prefer an artwork whose
        // width and height can change by the same factor, even across names.
        float error = .26f * MathF.Abs(vertical) + (s.HasLegs == d.HasLegs ? 0 : .08f);
        for (int i=1; i<=9; i++)
        {
            s.Sample(i*.1f, out float sx, out float sw);
            d.Sample(i*.1f, out float dx, out float dw);
            float scale = MathF.Log(Math.Max(.025f,dw) / Math.Max(.025f,sw));
            error += (.45f*MathF.Abs(scale) + .55f*MathF.Abs(scale-vertical)
                + .22f*Math.Max(0, -scale-.22f) + .5f*MathF.Abs(dx-sx))/9;
        }
        return error;
    }
}

using System;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace ApparelFitBabel;

internal readonly record struct FitPlan(string Apparel, RaceProfile Source, string SourceBody,
    BodyTypeSilhouette SourceShape, RaceProfile Target, string TargetBody, BodyTypeSilhouette TargetShape,
    TuningOverride Tuning, string TuningKey, Garment Garment, FitTarget Regions);

internal static class FitPlanResolver
{
    private sealed record Variant(Pawn Wearer, string Requested, string Path, string Selected);
    private static readonly ConditionalWeakTable<Apparel, Variant> Variants = new();

    internal static void Clear() => Variants.Clear();
    internal static void Forget(Apparel apparel) => Variants.Remove(apparel);

    internal static void Bind(Apparel apparel, string requested, string selected)
    {
        if (apparel.Wearer is Pawn pawn)
            Variants.AddOrUpdate(apparel, new Variant(pawn, requested, apparel.WornGraphicPath, selected));
    }

    internal static bool TrySource(Apparel apparel, Pawn wearer, out RaceProfile source)
    {
        source = null;
        if (apparel?.def?.apparel == null || !ProfileDatabase.Loaded || !CrossFitMod.Settings.EnableMeshDeformation)
            return false;
        if (wearer?.def != null && (FitRules.NativeOnlyForWearer(wearer.def.defName, apparel.def)
            || !CrossFitMod.Settings.IsRaceAdaptationEnabled(wearer.def.defName))) return false;
        var owner = ProfileDatabase.ResolveApparelSourceRace(apparel.def);
        if (owner == null || !ProfileDatabase.Races.TryGetValue(owner, out source))
            return false;

        RuntimeAutoCatalog.EnsureGarmentAnalyzed(apparel.def, source);
        return !ProfileDatabase.ShouldSkipApparelDeform(apparel.def);
    }

    internal static bool TryTarget(ThingDef apparel, Pawn pawn, string requested,
        out RaceProfile target, out string body, out BodyTypeSilhouette shape)
    {
        target = null;
        body = null;
        shape = null;
        return pawn?.def != null && requested != null && !ProfileDatabase.ShouldSkipApparelDeform(apparel)
            && apparel.apparel.layers?.Exists(static l => l == ApparelLayerDefOf.OnSkin ||
                l == ApparelLayerDefOf.Middle || l == ApparelLayerDefOf.Shell) == true
            && ProfileDatabase.Races.TryGetValue(pawn.def.defName, out target)
            && target.TryGetBodyType(requested, out body, out shape);
    }

    internal static TuningOverride ResolveDraft(string apparel, string race, string requested)
    {
        var def = string.IsNullOrEmpty(apparel) ? null : DefDatabase<ThingDef>.GetNamedSilentFail(apparel);
        string source = ProfileDatabase.ResolveApparelSourceRace(def);
        string body = requested;
        if (!string.IsNullOrEmpty(requested) && !string.IsNullOrEmpty(race) &&
            ProfileDatabase.Races.TryGetValue(race, out var profile) &&
            profile.TryGetBodyType(requested, out var resolved, out _)) body = resolved;
        return ProfileDatabase.ResolveTuning(apparel, race, body, out _, source, requested);
    }

    internal static bool TryResolve(Apparel apparel, Pawn pawn, out FitPlan plan)
    {
        plan = default;
        string requested = pawn?.story?.bodyType?.defName;
        if (!TrySource(apparel, pawn, out var source) ||
            !TryTarget(apparel.def, pawn, requested, out var target, out var body, out var shape)) return false;

        string selected = requested;
        if (Variants.TryGetValue(apparel, out var variant) && variant.Wearer == pawn &&
            variant.Requested == requested && variant.Path == apparel.WornGraphicPath)
            selected = variant.Selected;
        if (!source.TryGetBodyType(selected, out string sourceBody, out var sourceShape)) return false;
        string name = apparel.def.defName;
        var tuning = ProfileDatabase.ResolveTuning(name, target.DefName, body, out string key, source.DefName, requested);
        if (source == target && string.Equals(sourceBody, body, StringComparison.OrdinalIgnoreCase) && tuning == null)
            return false;
        plan = new(name, source, sourceBody, sourceShape, target, body, shape, tuning, key,
            FitRules.For(name), FitRules.Override(name, target.DefName, body));
        return true;
    }
}

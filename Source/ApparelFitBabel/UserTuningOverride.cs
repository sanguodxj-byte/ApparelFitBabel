using System;
using UnityEngine;
using Verse;

namespace ApparelFitBabel
{
    public sealed class UserDirTuning : IExposable
    {
        public bool HasOverride = false;
        public bool HasOffsetX;
        public float OffsetX = 0f;
        public bool HasOffsetY;
        public float OffsetY = 0f;
        public bool HasScaleX;
        public float ScaleX = 1f;
        public bool HasScaleY;
        public float ScaleY = 1f;
        public bool HasStrength = false;
        public float Strength = 1f;
        public bool HasStiffness;
        public float Stiffness = 1f;

        public bool IsNeutral => !HasOverride || !(HasOffsetX || HasOffsetY || HasScaleX || HasScaleY || HasStrength || HasStiffness);

        public void Reset() => CopyFrom(null);

        public void CopyFrom(DirTuning src)
        {
            HasOffsetX = src?.OffsetX != null;
            HasOffsetY = src?.OffsetY != null;
            HasScaleX = src?.ScaleX != null;
            HasScaleY = src?.ScaleY != null;
            HasStrength = src?.Strength != null;
            HasStiffness = src?.Stiffness != null;
            HasOverride = HasOffsetX || HasOffsetY || HasScaleX || HasScaleY || HasStrength || HasStiffness;
            OffsetX = src?.OffsetX ?? 0f;
            OffsetY = src?.OffsetY ?? 0f;
            ScaleX = src?.ScaleX ?? 1f;
            ScaleY = src?.ScaleY ?? 1f;
            Strength = src?.Strength ?? 1f;
            Stiffness = src?.Stiffness ?? 1f;
        }

        public DirTuning ToDirTuning() => IsNeutral ? null : new DirTuning
        {
            OffsetX = HasOffsetX ? OffsetX : null,
            OffsetY = HasOffsetY ? OffsetY : null,
            ScaleX = HasScaleX ? ScaleX : null,
            ScaleY = HasScaleY ? ScaleY : null,
            Strength = HasStrength ? Strength : null,
            Stiffness = HasStiffness ? Stiffness : null
        };

        public void ExposeData()
        {
            Scribe_Values.Look(ref HasOverride, "HasOverride", false);
            Scribe_Values.Look(ref OffsetX, "OffsetX", 0f);
            Scribe_Values.Look(ref OffsetY, "OffsetY", 0f);
            Scribe_Values.Look(ref ScaleX, "ScaleX", 1f);
            Scribe_Values.Look(ref ScaleY, "ScaleY", 1f);
            Scribe_Values.Look(ref HasOffsetX, "HasOffsetX", false);
            Scribe_Values.Look(ref HasOffsetY, "HasOffsetY", false);
            Scribe_Values.Look(ref HasScaleX, "HasScaleX", false);
            Scribe_Values.Look(ref HasScaleY, "HasScaleY", false);
            Scribe_Values.Look(ref HasStrength, "HasStrength", false);
            Scribe_Values.Look(ref Strength, "Strength", 1f);
            Scribe_Values.Look(ref HasStiffness, "HasStiffness", false);
            Scribe_Values.Look(ref Stiffness, "Stiffness", 1f);
        }
    }

    /// <summary>
    /// A single user-authored tuning override targeting either:
    /// - Race / BodyType level (ApparelDefName is empty)
    /// - Apparel level (ApparelDefName is non-empty, optionally scoped to TargetRaceDefName / BodyTypeDefName)
    /// Maps 1:1 to Common/CrossFitProfiles/tuning_overrides.json (schema v3).
    /// </summary>
    public sealed class UserTuningEntry : IExposable
    {
        public string ApparelDefName = string.Empty;
        public string TargetRaceDefName = string.Empty;
        public string BodyTypeDefName = string.Empty;

        public float OffsetX = 0f;
        public float OffsetY = 0f;
        public float ScaleX = 1f;
        public float ScaleY = 1f;
        public bool HasStrength = false;
        public float Strength = 1f;
        public bool HasStiffness;
        public float Stiffness = 1f;

        public UserDirTuning South = new();
        public UserDirTuning East = new();
        public UserDirTuning North = new();

        public string GetCompositeKey()
        {
            return $"{ApparelDefName ?? ""}|{TargetRaceDefName ?? ""}|{BodyTypeDefName ?? ""}";
        }

        public bool IsNeutral =>
            Mathf.Abs(OffsetX) < 0.0005f
            && Mathf.Abs(OffsetY) < 0.0005f
            && Mathf.Abs(ScaleX - 1f) < 0.0005f
            && Mathf.Abs(ScaleY - 1f) < 0.0005f
            && !HasStrength && !HasStiffness
            && (South == null || South.IsNeutral)
            && (East == null || East.IsNeutral)
            && (North == null || North.IsNeutral);

        public void ResetValues()
        {
            OffsetX = 0f;
            OffsetY = 0f;
            ScaleX = 1f;
            ScaleY = 1f;
            HasStiffness = false;
            Stiffness = 1f;
            HasStrength = false;
            Strength = 1f;
            (South ??= new UserDirTuning()).Reset();
            (East ??= new UserDirTuning()).Reset();
            (North ??= new UserDirTuning()).Reset();
        }

        public void CopyValuesFrom(TuningOverride src)
        {
            if (src == null)
            {
                ResetValues();
                return;
            }
            OffsetX = src.OffsetX;
            OffsetY = src.OffsetY;
            ScaleX = src.ScaleX;
            ScaleY = src.ScaleY;
            HasStiffness = src.Stiffness.HasValue;
            Stiffness = src.Stiffness ?? 1f;
            HasStrength = src.Strength.HasValue;
            Strength = src.Strength ?? 1f;
            (South ??= new UserDirTuning()).CopyFrom(src.South);
            (East ??= new UserDirTuning()).CopyFrom(src.East);
            (North ??= new UserDirTuning()).CopyFrom(src.North);
        }

        public TuningOverride ToRuntimeTuning()
        {
            return new TuningOverride
            {
                OffsetX = OffsetX,
                OffsetY = OffsetY,
                ScaleX = ScaleX,
                ScaleY = ScaleY,
                Stiffness = HasStiffness ? Stiffness : null,
                Strength = HasStrength ? Strength : null,
                South = South?.ToDirTuning(),
                East = East?.ToDirTuning(),
                North = North?.ToDirTuning()
            };
        }

        public string BuildDisplayLabel()
        {
            string racePart = string.IsNullOrEmpty(TargetRaceDefName) ? "*" : TargetRaceDefName;
            string btPart = string.IsNullOrEmpty(BodyTypeDefName) ? "default" : BodyTypeDefName;
            if (string.IsNullOrEmpty(ApparelDefName))
            {
                return $"{racePart} / {btPart}";
            }
            return $"{ApparelDefName} -> {racePart} / {btPart}";
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref ApparelDefName, "ApparelDefName", string.Empty);
            Scribe_Values.Look(ref TargetRaceDefName, "TargetRaceDefName", string.Empty);
            Scribe_Values.Look(ref BodyTypeDefName, "BodyTypeDefName", string.Empty);
            Scribe_Values.Look(ref OffsetX, "OffsetX", 0f);
            Scribe_Values.Look(ref OffsetY, "OffsetY", 0f);
            Scribe_Values.Look(ref ScaleX, "ScaleX", 1f);
            Scribe_Values.Look(ref ScaleY, "ScaleY", 1f);
            Scribe_Values.Look(ref HasStrength, "HasStrength", false);
            Scribe_Values.Look(ref Strength, "Strength", 1f);
            Scribe_Values.Look(ref HasStiffness, "HasStiffness", false);
            Scribe_Values.Look(ref Stiffness, "Stiffness", 1f);
            Scribe_Deep.Look(ref South, "South");
            Scribe_Deep.Look(ref East, "East");
            Scribe_Deep.Look(ref North, "North");
            South ??= new UserDirTuning();
            East ??= new UserDirTuning();
            North ??= new UserDirTuning();
        }
    }
}

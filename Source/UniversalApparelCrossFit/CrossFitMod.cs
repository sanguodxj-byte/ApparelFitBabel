using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace UniversalApparelCrossFit
{
    public enum CrossRaceUnlockScope
    {
        AllLoadedRaces = 0,
        AdaptedRacesOnly = 1
    }

    public sealed class CrossFitSettings : ModSettings
    {
        public bool EnableMeshDeformation = true;
        public bool UnlockCrossRaceWearing = true;
        public CrossRaceUnlockScope UnlockScope = CrossRaceUnlockScope.AllLoadedRaces;
        public float DeformStrength = 1.0f;
        public List<string> DisabledRaces = new();
        public List<string> RestrictedRaces = new();
        public List<UserTuningEntry> CustomTunings = new();
        public string LastSubmitterName = string.Empty;

        private HashSet<string> disabledRaceSet;
        private HashSet<string> restrictedRaceSet;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref EnableMeshDeformation, "EnableMeshDeformation", true);
            Scribe_Values.Look(ref UnlockCrossRaceWearing, "UnlockCrossRaceWearing", true);
            Scribe_Values.Look(ref UnlockScope, "UnlockScope", CrossRaceUnlockScope.AllLoadedRaces);
            Scribe_Values.Look(ref DeformStrength, "DeformStrength", 1.0f);
            Scribe_Collections.Look(ref DisabledRaces, "DisabledRaces", LookMode.Value);
            Scribe_Collections.Look(ref RestrictedRaces, "RestrictedRaces", LookMode.Value);
            Scribe_Collections.Look(ref CustomTunings, "CustomTunings", LookMode.Deep);
            Scribe_Values.Look(ref LastSubmitterName, "LastSubmitterName", string.Empty);

            if (DisabledRaces == null)
            {
                DisabledRaces = new List<string>();
            }
            if (RestrictedRaces == null)
            {
                RestrictedRaces = new List<string>();
            }
            if (CustomTunings == null)
            {
                CustomTunings = new List<UserTuningEntry>();
            }

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                RebuildDisabledRaceSet();
                RebuildRestrictedRaceSet();
                PruneNeutralTunings();
                ProfileDatabase.ApplyUserTunings(CustomTunings);
            }
        }

        private void EnsureRestrictedRaceSet()
        {
            if (restrictedRaceSet == null)
            {
                RebuildRestrictedRaceSet();
            }
        }

        public void RebuildRestrictedRaceSet()
        {
            restrictedRaceSet ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            restrictedRaceSet.Clear();

            if (RestrictedRaces == null)
            {
                RestrictedRaces = new List<string>();
                return;
            }

            var deduped = new List<string>(RestrictedRaces.Count);
            for (int i = 0; i < RestrictedRaces.Count; i++)
            {
                string defName = RestrictedRaces[i];
                if (!string.IsNullOrWhiteSpace(defName) && restrictedRaceSet.Add(defName))
                {
                    deduped.Add(defName);
                }
            }
            RestrictedRaces = deduped;
        }

        /// <summary>
        /// Returns true if the player has explicitly turned native apparel wearing restrictions
        /// back ON for this loaded race. Default is false (cross-race wearing unlocked).
        /// </summary>
        public bool IsRaceRestricted(string raceDefName)
        {
            if (string.IsNullOrEmpty(raceDefName))
            {
                return false;
            }
            EnsureRestrictedRaceSet();
            return restrictedRaceSet.Contains(raceDefName);
        }

        public bool SetRaceRestricted(string raceDefName, bool restricted)
        {
            if (string.IsNullOrEmpty(raceDefName))
            {
                return false;
            }

            EnsureRestrictedRaceSet();
            if (restricted)
            {
                if (!restrictedRaceSet.Add(raceDefName))
                {
                    return false;
                }
                RestrictedRaces.Add(raceDefName);
                return true;
            }
            else
            {
                if (!restrictedRaceSet.Remove(raceDefName))
                {
                    return false;
                }
                RestrictedRaces.RemoveAll(r => string.Equals(r, raceDefName, StringComparison.OrdinalIgnoreCase));
                return true;
            }
        }

        public bool SetRacesRestricted(IEnumerable<string> raceDefNames, bool restricted)
        {
            if (raceDefNames == null)
            {
                return false;
            }

            bool changed = false;
            foreach (string defName in raceDefNames)
            {
                if (SetRaceRestricted(defName, restricted))
                {
                    changed = true;
                }
            }
            return changed;
        }

        private void EnsureDisabledRaceSet()
        {
            if (disabledRaceSet == null)
            {
                RebuildDisabledRaceSet();
            }
        }

        public void RebuildDisabledRaceSet()
        {
            disabledRaceSet ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            disabledRaceSet.Clear();

            if (DisabledRaces == null)
            {
                DisabledRaces = new List<string>();
                return;
            }

            var deduped = new List<string>(DisabledRaces.Count);
            for (int i = 0; i < DisabledRaces.Count; i++)
            {
                string defName = DisabledRaces[i];
                if (!string.IsNullOrWhiteSpace(defName) && disabledRaceSet.Add(defName))
                {
                    deduped.Add(defName);
                }
            }
            DisabledRaces = deduped;
        }

        public bool IsRaceAdaptationEnabled(string raceDefName)
        {
            if (string.IsNullOrEmpty(raceDefName))
            {
                return true;
            }
            EnsureDisabledRaceSet();
            return !disabledRaceSet.Contains(raceDefName);
        }

        public bool SetRaceAdaptationEnabled(string raceDefName, bool enabled)
        {
            if (string.IsNullOrEmpty(raceDefName))
            {
                return false;
            }

            EnsureDisabledRaceSet();
            if (enabled)
            {
                if (!disabledRaceSet.Remove(raceDefName))
                {
                    return false;
                }
                DisabledRaces.RemoveAll(r => string.Equals(r, raceDefName, StringComparison.OrdinalIgnoreCase));
                return true;
            }
            else
            {
                if (!disabledRaceSet.Add(raceDefName))
                {
                    return false;
                }
                DisabledRaces.Add(raceDefName);
                return true;
            }
        }

        public bool SetRacesAdaptationEnabled(IEnumerable<string> raceDefNames, bool enabled)
        {
            if (raceDefNames == null)
            {
                return false;
            }

            bool changed = false;
            foreach (string defName in raceDefNames)
            {
                if (SetRaceAdaptationEnabled(defName, enabled))
                {
                    changed = true;
                }
            }
            return changed;
        }

        public UserTuningEntry FindTuning(string compositeKey)
        {
            if (string.IsNullOrEmpty(compositeKey) || CustomTunings == null) return null;
            for (int i = 0; i < CustomTunings.Count; i++)
            {
                var e = CustomTunings[i];
                if (e != null && string.Equals(e.GetCompositeKey(), compositeKey, StringComparison.OrdinalIgnoreCase))
                    return e;
            }
            return null;
        }

        public void UpsertTuning(UserTuningEntry entry)
        {
            if (entry == null) return;
            CustomTunings ??= new List<UserTuningEntry>();
            string key = entry.GetCompositeKey();
            for (int i = 0; i < CustomTunings.Count; i++)
            {
                if (CustomTunings[i] != null && string.Equals(CustomTunings[i].GetCompositeKey(), key, StringComparison.OrdinalIgnoreCase))
                {
                    CustomTunings[i] = entry;
                    return;
                }
            }
            CustomTunings.Add(entry);
        }

        public void RemoveTuning(string compositeKey)
        {
            if (string.IsNullOrEmpty(compositeKey) || CustomTunings == null) return;
            CustomTunings.RemoveAll(e => e == null || string.Equals(e.GetCompositeKey(), compositeKey, StringComparison.OrdinalIgnoreCase));
        }

        public void PruneNeutralTunings()
        {
            CustomTunings?.RemoveAll(e => e == null || e.IsNeutral);
        }

        public void ResetDefaults()
        {
            EnableMeshDeformation = true;
            UnlockCrossRaceWearing = true;
            UnlockScope = CrossRaceUnlockScope.AllLoadedRaces;
            DeformStrength = 1.0f;
            DisabledRaces.Clear();
            disabledRaceSet?.Clear();
            RestrictedRaces.Clear();
            restrictedRaceSet?.Clear();
            CustomTunings.Clear();
            ProfileDatabase.ApplyUserTunings(CustomTunings);
        }
    }

    public sealed class CrossFitMod : Mod
    {
        public static CrossFitMod Instance { get; private set; }
        public static CrossFitSettings Settings { get; private set; }

        private Vector2 raceListScrollPos = Vector2.zero;
        private string searchFilter = string.Empty;
        private readonly List<LoadedRaceEntry> filteredBuffer = new();

        private static readonly Color RowStripeColor = new(1f, 1f, 1f, 0.045f);
        private static readonly Color StatusActiveColor = new(0.62f, 0.90f, 0.68f);
        private static readonly Color StatusDisabledColor = new(0.92f, 0.50f, 0.48f);
        private static readonly Color ExternalModColor = new(0.62f, 0.86f, 0.96f);
        private static readonly Color CoreModColor = new(0.75f, 0.78f, 0.82f);
        private static readonly Color MutedTextColor = new(0.72f, 0.74f, 0.78f);
        private static readonly Color DividerColor = new(1f, 1f, 1f, 0.22f);

        public CrossFitMod(ModContentPack content) : base(content)
        {
            Instance = this;
            Settings = GetSettings<CrossFitSettings>();
            ProfileDatabase.Load(content.RootDir);
            ProfileDatabase.ApplyUserTunings(Settings.CustomTunings);
            CrossFitSubmitClient.LoadConfig(content.RootDir);
            var harmony = new Harmony("sanguo.universalapparelcrossfit");
            HarmonyPatches.ApplyAll(harmony);
        }

        public override string SettingsCategory()
        {
            return TranslateSafe("HACF_Category", "Universal Apparel Cross-Fit");
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            float y = inRect.y;
            float width = inRect.width;
            Color prevColor = GUI.color;
            GameFont prevFont = Text.Font;
            TextAnchor prevAnchor = Text.Anchor;
            bool prevWordWrap = Text.WordWrap;

            bool prevEnableDeform = Settings.EnableMeshDeformation;
            bool prevUnlockWear = Settings.UnlockCrossRaceWearing;
            CrossRaceUnlockScope prevUnlockScope = Settings.UnlockScope;
            float prevStrength = Settings.DeformStrength;
            bool needRefresh = false;

            // Row 1: Master enable toggle (left) + Reset Defaults button (right)
            const float resetBtnW = 138f;
            Rect enableRect = new(inRect.x, y, width - resetBtnW - 14f, 28f);
            Widgets.CheckboxLabeled(
                enableRect,
                TranslateSafe("HACF_EnableMeshDeformation", "Enable Runtime Mesh Vertex Deformation"),
                ref Settings.EnableMeshDeformation);
            TooltipHandler.TipRegion(
                enableRect,
                TranslateSafe("HACF_EnableMeshDeformation_Desc", "Master switch for runtime apparel mesh deformation. When disabled, all pawns use vanilla apparel meshes."));

            Rect resetRect = new(inRect.xMax - resetBtnW, y, resetBtnW, 28f);
            if (Widgets.ButtonText(resetRect, TranslateSafe("HACF_ResetDefaults", "Reset Defaults")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                Settings.ResetDefaults();
                searchFilter = string.Empty;
                needRefresh = true;
            }
            y += 32f;

            // Row 2: Unlock cross-race wearing (left) + Scope dropdown (middle) + Tuning Workbench button (right)
            float tuneBtnW = Prefs.DevMode ? 195f : 0f;
            const float scopeBtnW = 152f;
            const float row2Gap = 8f;
            Rect unlockRect = new(inRect.x, y, Mathf.Max(180f, width - tuneBtnW - scopeBtnW - row2Gap * 2f), 26f);
            Widgets.CheckboxLabeled(
                unlockRect,
                TranslateSafe("HACF_UnlockCrossRaceWearing", "Unlock Cross-Race Apparel Restrictions"),
                ref Settings.UnlockCrossRaceWearing);
            TooltipHandler.TipRegion(
                unlockRect,
                TranslateSafe("HACF_UnlockCrossRaceWearing_Desc", "Unlock cross-race apparel for eligible pairs. Humans wearing third-party apparel always use the original rules and graphics."));

            Rect scopeBtnRect = new(inRect.xMax - tuneBtnW - scopeBtnW - row2Gap, y - 1f, scopeBtnW, 28f);
            if (!Settings.UnlockCrossRaceWearing)
            {
                GUI.color = MutedTextColor;
            }
            string scopeLabel = Settings.UnlockScope == CrossRaceUnlockScope.AllLoadedRaces
                ? TranslateSafe("HACF_UnlockScope_All", "All Races Apparel")
                : TranslateSafe("HACF_UnlockScope_Adapted", "Adapted Races Only");
            if (Widgets.ButtonText(scopeBtnRect, $"{scopeLabel} ▾") && Settings.UnlockCrossRaceWearing)
            {
                var options = new List<FloatMenuOption>
                {
                    new(
                        TranslateSafe("HACF_UnlockScope_All", "All Races Apparel"),
                        () =>
                        {
                            if (Settings.UnlockScope != CrossRaceUnlockScope.AllLoadedRaces)
                            {
                                Settings.UnlockScope = CrossRaceUnlockScope.AllLoadedRaces;
                                HarmonyPatches.RefreshActivePawnGraphics();
                            }
                        }),
                    new(
                        TranslateSafe("HACF_UnlockScope_Adapted", "Adapted Races Only"),
                        () =>
                        {
                            if (Settings.UnlockScope != CrossRaceUnlockScope.AdaptedRacesOnly)
                            {
                                Settings.UnlockScope = CrossRaceUnlockScope.AdaptedRacesOnly;
                                HarmonyPatches.RefreshActivePawnGraphics();
                            }
                        })
                };
                Find.WindowStack.Add(new FloatMenu(options));
            }
            GUI.color = prevColor;
            TooltipHandler.TipRegion(
                scopeBtnRect,
                TranslateSafe("HACF_UnlockScope_Desc", "All Races covers loaded humanlike races. Adapted Races Only requires enabled profiles.\nBoth leave third-party apparel on humans unchanged."));

            // Release players only need the switches. Keep legacy debugging tools and
            // existing saved settings available to developers without exposing agent rules.
            if (Prefs.DevMode)
            {
                Rect tuneBtnRect = new(inRect.xMax - tuneBtnW, y - 1f, tuneBtnW, 28f);
                if (Widgets.ButtonText(tuneBtnRect, TranslateSafe("HACF_OpenTuningWorkbench", "Tuning & Community Upload")))
                {
                    SoundDefOf.Click.PlayOneShotOnCamera();
                    Find.WindowStack.Add(new Dialog_CrossFitTuning(Settings));
                }
                TooltipHandler.TipRegion(
                    tuneBtnRect,
                    TranslateSafe("HACF_OpenTuningWorkbench_Desc", "Open the live parameter tuning workbench to fine-tune offsets/scales per race or apparel and upload parameters to GitHub."));
                y += 30f;

                // Row 3: Global deformation strength slider (0% ~ 100%)
                Rect sliderRect = new(inRect.x, y, width, 30f);
                if (!Settings.EnableMeshDeformation)
                {
                    GUI.color = MutedTextColor;
                }
                string sliderLabel = $"{TranslateSafe("HACF_DeformStrength", "Deformation Strength")}: {Settings.DeformStrength:P0}";
                float nextStrength = Widgets.HorizontalSlider(
                    sliderRect,
                    Settings.DeformStrength,
                    0f,
                    1f,
                    middleAlignment: false,
                    label: sliderLabel,
                    leftAlignedLabel: "0%",
                    rightAlignedLabel: "100%",
                    roundTo: 0.05f);
                if (Settings.EnableMeshDeformation)
                {
                    Settings.DeformStrength = nextStrength;
                }
                GUI.color = prevColor;
                TooltipHandler.TipRegion(
                    sliderRect,
                    TranslateSafe("HACF_DeformStrength_Desc", "Controls how strongly apparel vertices deform from source silhouette to target race silhouette."));
                y += 36f;

            }
            else y += 30f;

            // Row 4: Compact runtime stats strip
            Rect statsRect = new(inRect.x, y, width, 20f);
            Text.Font = GameFont.Tiny;
            GUI.color = MutedTextColor;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(
                statsRect,
                TranslateSafe(
                    "HACF_RuntimeStats",
                    "Loaded Race Profiles: {0}  ·  Mapped Apparel Defs: {1}  ·  Cached Mesh Pairs: {2}",
                    ProfileDatabase.Races.Count,
                    ProfileDatabase.ApparelOwner.Count,
                    MeshDeformer.CachedPairCount));
            GUI.color = prevColor;
            Text.Font = prevFont;
            Text.Anchor = TextAnchor.UpperLeft;
            y += 24f;

            // Section divider
            GUI.color = DividerColor;
            Widgets.DrawLineHorizontal(inRect.x, y, width);
            GUI.color = prevColor;
            y += 10f;

            // Race list section header (shows ALL loaded humanlike races for restriction & adaptation control)
            IReadOnlyList<LoadedRaceEntry> allLoadedRaces = ActiveRaceCatalog.GetAllLoadedHumanlikeRaces();
            int enabledCount = 0;
            int restrictedCount = 0;
            for (int i = 0; i < allLoadedRaces.Count; i++)
            {
                if (allLoadedRaces[i].HasProfile && Settings.IsRaceAdaptationEnabled(allLoadedRaces[i].DefName))
                {
                    enabledCount++;
                }
                if (Settings.IsRaceRestricted(allLoadedRaces[i].DefName))
                {
                    restrictedCount++;
                }
            }

            Rect headerLeftRect = new(inRect.x, y, width * 0.58f, 24f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            Widgets.Label(
                headerLeftRect,
                TranslateSafe(
                    "HACF_RaceListHeader",
                    "Loaded Races ({0} Total · {1} Adapted · {2} Restricted)",
                    allLoadedRaces.Count,
                    enabledCount,
                    restrictedCount));

            Rect headerRightRect = new(inRect.x + width * 0.58f, y, width * 0.42f, 24f);
            Text.Anchor = TextAnchor.MiddleRight;
            Text.Font = GameFont.Tiny;
            GUI.color = MutedTextColor;
            Widgets.Label(
                headerRightRect,
                TranslateSafe("HACF_RaceListHint", "All races unlocked by default; toggle restriction per race"));
            GUI.color = prevColor;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            y += 26f;

            // Toolbar: Search filter (left) + Unlock All / Enable All / Disable All (right)
            const float toolbarH = 26f;
            const float batchBtnW = 86f;
            const float btnGap = 5f;
            float searchW = Mathf.Max(140f, width - (batchBtnW * 3f + btnGap * 3f + 8f));

            Rect searchRect = new(inRect.x, y, searchW, toolbarH);
            string newSearch = Widgets.TextField(searchRect, searchFilter ?? string.Empty);
            if (newSearch != searchFilter)
            {
                searchFilter = newSearch;
                raceListScrollPos = Vector2.zero;
            }
            if (string.IsNullOrEmpty(searchFilter))
            {
                Text.Font = GameFont.Tiny;
                GUI.color = new Color(0.65f, 0.67f, 0.72f, 0.85f);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(
                    new Rect(searchRect.x + 8f, searchRect.y, searchRect.width - 14f, searchRect.height),
                    TranslateSafe("HACF_SearchPlaceholder", "Filter by race name, defName, or mod..."));
                GUI.color = prevColor;
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
            }
            else
            {
                Rect clearRect = new(searchRect.xMax - 22f, searchRect.y + 3f, 20f, 20f);
                if (Widgets.ButtonText(clearRect, "×", drawBackground: false))
                {
                    SoundDefOf.Click.PlayOneShotOnCamera();
                    searchFilter = string.Empty;
                    raceListScrollPos = Vector2.zero;
                }
            }

            // Build filtered list
            filteredBuffer.Clear();
            string query = string.IsNullOrWhiteSpace(searchFilter) ? null : searchFilter.Trim().ToLowerInvariant();
            for (int i = 0; i < allLoadedRaces.Count; i++)
            {
                LoadedRaceEntry entry = allLoadedRaces[i];
                if (query == null || entry.SearchKey.Contains(query))
                {
                    filteredBuffer.Add(entry);
                }
            }

            Rect unlockAllRect = new(inRect.xMax - batchBtnW * 3f - btnGap * 2f, y, batchBtnW, toolbarH);
            if (Widgets.ButtonText(unlockAllRect, TranslateSafe("HACF_UnlockAll", "Unlock All")))
            {
                SoundDefOf.Checkbox_TurnedOn.PlayOneShotOnCamera();
                if (Settings.SetRacesRestricted(EnumerateDefNames(filteredBuffer), false))
                {
                    needRefresh = true;
                }
            }

            Rect enableAllRect = new(inRect.xMax - batchBtnW * 2f - btnGap, y, batchBtnW, toolbarH);
            if (Widgets.ButtonText(enableAllRect, TranslateSafe("HACF_EnableAll", "Enable All")))
            {
                SoundDefOf.Checkbox_TurnedOn.PlayOneShotOnCamera();
                if (Settings.SetRacesAdaptationEnabled(EnumerateDefNames(filteredBuffer), true))
                {
                    needRefresh = true;
                }
            }

            Rect disableAllRect = new(inRect.xMax - batchBtnW, y, batchBtnW, toolbarH);
            if (Widgets.ButtonText(disableAllRect, TranslateSafe("HACF_DisableAll", "Disable All")))
            {
                SoundDefOf.Checkbox_TurnedOff.PlayOneShotOnCamera();
                if (Settings.SetRacesAdaptationEnabled(EnumerateDefNames(filteredBuffer), false))
                {
                    needRefresh = true;
                }
            }
            y += toolbarH + 8f;

            // Scrollable bordered list of loaded races
            float listHeight = Mathf.Max(140f, inRect.yMax - y);
            Rect listOuterRect = new(inRect.x, y, width, listHeight);
            Widgets.DrawMenuSection(listOuterRect);

            Rect listInnerRect = listOuterRect.ContractedBy(6f);
            if (filteredBuffer.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = MutedTextColor;
                string emptyMsg = allLoadedRaces.Count == 0
                    ? TranslateSafe("HACF_NoLoadedRaces", "No loaded humanlike races detected.")
                    : TranslateSafe("HACF_NoMatchingRaces", "No races match the current filter.");
                Widgets.Label(listInnerRect, emptyMsg);
                GUI.color = prevColor;
                Text.Anchor = prevAnchor;
                Text.Font = prevFont;
                Text.WordWrap = prevWordWrap;
            }
            else
            {
                const float rowHeight = 36f;
                float viewHeight = filteredBuffer.Count * rowHeight;
                bool hasScrollbar = viewHeight > listInnerRect.height + 0.5f;
                Rect viewRect = new(0f, 0f, listInnerRect.width - (hasScrollbar ? 18f : 2f), viewHeight);

                Widgets.BeginScrollView(listInnerRect, ref raceListScrollPos, viewRect);
                try
                {
                    Text.WordWrap = false;
                    string statusActiveText = TranslateSafe("HACF_Status_Active", "Adapted");
                    string statusDisabledText = TranslateSafe("HACF_Status_Disabled", "No Deform");
                    string statusUnprofiledText = TranslateSafe("HACF_Status_Unprofiled", "No Profile");
                    string statusGlobalOffText = TranslateSafe("HACF_Status_GlobalOff", "Off");
                    string restrictOnText = TranslateSafe("HACF_Restrict_On", "Restricted");
                    string restrictOffText = TranslateSafe("HACF_Restrict_Off", "Unlocked");

                    for (int i = 0; i < filteredBuffer.Count; i++)
                    {
                        LoadedRaceEntry entry = filteredBuffer[i];
                        Rect rowRect = new(0f, i * rowHeight, viewRect.width, rowHeight);

                        if ((i & 1) == 1)
                        {
                            Widgets.DrawBoxSolid(rowRect, RowStripeColor);
                        }

                        Widgets.DrawHighlightIfMouseover(rowRect);

                        bool raceEnabled = entry.HasProfile && Settings.IsRaceAdaptationEnabled(entry.DefName);
                        bool raceRestricted = Settings.IsRaceRestricted(entry.DefName);

                        const float checkPadLeft = 10f;
                        const float checkSize = 22f;
                        const float restrictBtnW = 92f;
                        const float statusW = 74f;
                        float modW = Mathf.Min(185f, viewRect.width * 0.26f);
                        float nameX = rowRect.x + checkPadLeft + checkSize + 8f;
                        float nameW = Mathf.Max(80f, viewRect.width - nameX - modW - statusW - restrictBtnW - 26f);

                        // Left side: Mesh Adaptation checkbox + Name + Mod + Adaptation Status
                        Rect adaptZoneRect = new(rowRect.x, rowRect.y, rowRect.width - restrictBtnW - 10f, rowHeight);

                        Widgets.CheckboxDraw(
                            rowRect.x + checkPadLeft,
                            rowRect.y + (rowHeight - checkSize) * 0.5f,
                            raceEnabled,
                            disabled: !entry.HasProfile,
                            size: checkSize);

                        Rect nameRect = new(nameX, rowRect.y, nameW, rowHeight);
                        Text.Anchor = TextAnchor.MiddleLeft;
                        Text.Font = GameFont.Small;
                        GUI.color = (!entry.HasProfile || raceEnabled) ? Color.white : MutedTextColor;
                        Widgets.Label(nameRect, entry.DisplayName.Truncate(nameW));

                        Rect modRect = new(nameRect.xMax + 6f, rowRect.y, modW, rowHeight);
                        Text.Font = GameFont.Tiny;
                        Text.Anchor = TextAnchor.MiddleLeft;
                        GUI.color = entry.IsCore ? CoreModColor : ExternalModColor;
                        Widgets.Label(modRect, entry.SourceModName.Truncate(modW));

                        Rect statusRect = new(modRect.xMax + 4f, rowRect.y, statusW, rowHeight);
                        Text.Anchor = TextAnchor.MiddleRight;
                        Text.Font = GameFont.Tiny;
                        if (!entry.HasProfile)
                        {
                            GUI.color = MutedTextColor;
                            Widgets.Label(statusRect, statusUnprofiledText);
                        }
                        else if (!raceEnabled)
                        {
                            GUI.color = StatusDisabledColor;
                            Widgets.Label(statusRect, statusDisabledText);
                        }
                        else if (!Settings.EnableMeshDeformation)
                        {
                            GUI.color = MutedTextColor;
                            Widgets.Label(statusRect, statusGlobalOffText);
                        }
                        else
                        {
                            GUI.color = StatusActiveColor;
                            Widgets.Label(statusRect, statusActiveText);
                        }

                        // Right side: Per-race wearing restriction toggle button (default: Unlocked)
                        Rect restrictRect = new(rowRect.xMax - restrictBtnW - 6f, rowRect.y + 5f, restrictBtnW, rowHeight - 10f);
                        GUI.color = !Settings.UnlockCrossRaceWearing
                            ? MutedTextColor
                            : (raceRestricted ? StatusDisabledColor : StatusActiveColor);
                        Text.Font = GameFont.Tiny;
                        if (Widgets.ButtonText(restrictRect, raceRestricted ? restrictOnText : restrictOffText))
                        {
                            bool nextRestricted = !raceRestricted;
                            if (Settings.SetRaceRestricted(entry.DefName, nextRestricted))
                            {
                                (nextRestricted ? SoundDefOf.Checkbox_TurnedOff : SoundDefOf.Checkbox_TurnedOn).PlayOneShotOnCamera();
                                needRefresh = true;
                            }
                        }
                        TooltipHandler.TipRegion(
                            restrictRect,
                            TranslateSafe(
                                "HACF_RestrictBtnTip",
                                "Toggle wearing restriction for {0}.\nUnlocked (default): cross-race apparel allowed.\nRestricted: restores native HAR wearing restrictions for this race.",
                                entry.DisplayName));

                        GUI.color = prevColor;
                        Text.Font = GameFont.Small;
                        Text.Anchor = TextAnchor.UpperLeft;

                        // Hover tooltip on adaptation area
                        string tip = TranslateSafe(
                            "HACF_RaceRowTip",
                            "{0} ({1})\nSource Mod: {2}\nBody Types: {3}\nClick row to toggle mesh adaptation; use the right button to re-enable native wearing restrictions.",
                            entry.DisplayName,
                            entry.DefName,
                            entry.SourceModName,
                            entry.BodyTypesSummary);
                        TooltipHandler.TipRegion(adaptZoneRect, tip);

                        if (entry.HasProfile && Widgets.ButtonInvisible(adaptZoneRect))
                        {
                            bool nextEnabled = !raceEnabled;
                            if (Settings.SetRaceAdaptationEnabled(entry.DefName, nextEnabled))
                            {
                                (nextEnabled ? SoundDefOf.Checkbox_TurnedOn : SoundDefOf.Checkbox_TurnedOff).PlayOneShotOnCamera();
                                needRefresh = true;
                            }
                        }
                    }
                }
                finally
                {
                    GUI.color = prevColor;
                    Text.Font = prevFont;
                    Text.Anchor = prevAnchor;
                    Text.WordWrap = prevWordWrap;
                    Widgets.EndScrollView();
                }
            }

            if (needRefresh
                || Settings.EnableMeshDeformation != prevEnableDeform
                || Settings.UnlockCrossRaceWearing != prevUnlockWear
                || Settings.UnlockScope != prevUnlockScope
                || !Mathf.Approximately(Settings.DeformStrength, prevStrength))
            {
                HarmonyPatches.RefreshActivePawnGraphics();
            }
        }

        private static IEnumerable<string> EnumerateDefNames(List<LoadedRaceEntry> entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                yield return entries[i].DefName;
            }
        }

        private static string TranslateSafe(string key, string fallback)
        {
            return LanguageDatabase.activeLanguage != null && key.CanTranslate()
                ? key.Translate().ToString()
                : fallback;
        }

        private static string TranslateSafe(string key, string fallback, params NamedArgument[] args)
        {
            if (LanguageDatabase.activeLanguage != null && key.CanTranslate())
            {
                return key.Translate(args).ToString();
            }
            var raw = new object[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                raw[i] = args[i].arg;
            }
            return string.Format(fallback, raw);
        }
    }
}

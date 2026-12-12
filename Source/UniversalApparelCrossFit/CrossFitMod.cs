using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace UniversalApparelCrossFit
{
    public sealed class CrossFitSettings : ModSettings
    {
        public bool EnableMeshDeformation = true;
        public bool UnlockCrossRaceWearing = true;
        public float DeformStrength = 1.0f;
        public List<string> DisabledRaces = new();
        public List<UserTuningEntry> CustomTunings = new();
        public string LastSubmitterName = string.Empty;

        private HashSet<string> disabledRaceSet;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref EnableMeshDeformation, "EnableMeshDeformation", true);
            Scribe_Values.Look(ref UnlockCrossRaceWearing, "UnlockCrossRaceWearing", true);
            Scribe_Values.Look(ref DeformStrength, "DeformStrength", 1.0f);
            Scribe_Collections.Look(ref DisabledRaces, "DisabledRaces", LookMode.Value);
            Scribe_Collections.Look(ref CustomTunings, "CustomTunings", LookMode.Deep);
            Scribe_Values.Look(ref LastSubmitterName, "LastSubmitterName", string.Empty);

            if (DisabledRaces == null)
            {
                DisabledRaces = new List<string>();
            }
            if (CustomTunings == null)
            {
                CustomTunings = new List<UserTuningEntry>();
            }

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                RebuildDisabledRaceSet();
                PruneNeutralTunings();
                ProfileDatabase.ApplyUserTunings(CustomTunings);
            }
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
            DeformStrength = 1.0f;
            DisabledRaces.Clear();
            disabledRaceSet?.Clear();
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

            // Row 2: Unlock cross-race wearing (left) + Tuning & Community Upload Workbench button (right)
            const float tuneBtnW = 210f;
            Rect unlockRect = new(inRect.x, y, width - tuneBtnW - 14f, 26f);
            Widgets.CheckboxLabeled(
                unlockRect,
                TranslateSafe("HACF_UnlockCrossRaceWearing", "Unlock Cross-Race Apparel Wearing (HAR CanWear)"),
                ref Settings.UnlockCrossRaceWearing);
            TooltipHandler.TipRegion(
                unlockRect,
                TranslateSafe("HACF_UnlockCrossRaceWearing_Desc", "Allows profiled races with adaptation enabled to wear apparel from other races. Disabled races always follow vanilla/HAR restrictions."));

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

            // Race list section header
            IReadOnlyList<LoadedRaceEntry> allLoadedRaces = ActiveRaceCatalog.GetLoadedProfiledRaces();
            int enabledCount = 0;
            for (int i = 0; i < allLoadedRaces.Count; i++)
            {
                if (Settings.IsRaceAdaptationEnabled(allLoadedRaces[i].DefName))
                {
                    enabledCount++;
                }
            }

            Rect headerLeftRect = new(inRect.x, y, width * 0.56f, 24f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            Widgets.Label(
                headerLeftRect,
                TranslateSafe(
                    "HACF_RaceListHeader",
                    "Loaded & Supported Races ({0} / {1} Enabled)",
                    enabledCount,
                    allLoadedRaces.Count));

            Rect headerRightRect = new(inRect.x + width * 0.56f, y, width * 0.44f, 24f);
            Text.Anchor = TextAnchor.MiddleRight;
            Text.Font = GameFont.Tiny;
            GUI.color = MutedTextColor;
            Widgets.Label(
                headerRightRect,
                TranslateSafe("HACF_RaceListHint", "Click a race to toggle (disabled falls back to vanilla logic)"));
            GUI.color = prevColor;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            y += 26f;

            // Toolbar: Search filter (left) + Enable All / Disable All (right)
            const float toolbarH = 26f;
            const float batchBtnW = 92f;
            const float btnGap = 6f;
            float searchW = Mathf.Max(140f, width - (batchBtnW * 2f + btnGap * 2f + 10f));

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

            // Scrollable bordered list of loaded & supported races
            float listHeight = Mathf.Max(140f, inRect.yMax - y);
            Rect listOuterRect = new(inRect.x, y, width, listHeight);
            Widgets.DrawMenuSection(listOuterRect);

            Rect listInnerRect = listOuterRect.ContractedBy(6f);
            if (filteredBuffer.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = MutedTextColor;
                string emptyMsg = allLoadedRaces.Count == 0
                    ? TranslateSafe("HACF_NoLoadedRaces", "No loaded humanlike races with cross-fit profiles detected.")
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
                    string statusActiveText = TranslateSafe("HACF_Status_Active", "Enabled");
                    string statusDisabledText = TranslateSafe("HACF_Status_Disabled", "Disabled (Vanilla)");
                    string statusGlobalOffText = TranslateSafe("HACF_Status_GlobalOff", "Globally Off");

                    for (int i = 0; i < filteredBuffer.Count; i++)
                    {
                        LoadedRaceEntry entry = filteredBuffer[i];
                        Rect rowRect = new(0f, i * rowHeight, viewRect.width, rowHeight);

                        if ((i & 1) == 1)
                        {
                            Widgets.DrawBoxSolid(rowRect, RowStripeColor);
                        }

                        Widgets.DrawHighlightIfMouseover(rowRect);

                        bool raceEnabled = Settings.IsRaceAdaptationEnabled(entry.DefName);

                        const float checkPadLeft = 10f;
                        const float checkSize = 24f;
                        float statusW = 122f;
                        float modW = Mathf.Min(230f, viewRect.width * 0.34f);
                        float nameX = rowRect.x + checkPadLeft + checkSize + 10f;
                        float nameW = Mathf.Max(80f, viewRect.width - nameX - modW - statusW - 22f);

                        // Checkbox visual
                        Widgets.CheckboxDraw(
                            rowRect.x + checkPadLeft,
                            rowRect.y + (rowHeight - checkSize) * 0.5f,
                            raceEnabled,
                            disabled: false,
                            size: checkSize);

                        // Race Display Name
                        Rect nameRect = new(nameX, rowRect.y, nameW, rowHeight);
                        Text.Anchor = TextAnchor.MiddleLeft;
                        Text.Font = GameFont.Small;
                        GUI.color = raceEnabled ? Color.white : MutedTextColor;
                        Widgets.Label(nameRect, entry.DisplayName.Truncate(nameW));

                        // Source Mod label (GCF color coding)
                        Rect modRect = new(nameRect.xMax + 6f, rowRect.y, modW, rowHeight);
                        Text.Font = GameFont.Tiny;
                        Text.Anchor = TextAnchor.MiddleLeft;
                        if (!raceEnabled)
                        {
                            GUI.color = MutedTextColor;
                        }
                        else
                        {
                            GUI.color = entry.IsCore ? CoreModColor : ExternalModColor;
                        }
                        Widgets.Label(modRect, entry.SourceModName.Truncate(modW));

                        // Status Badge (Bodyphysics color coding)
                        Rect statusRect = new(modRect.xMax + 6f, rowRect.y, statusW, rowHeight);
                        Text.Anchor = TextAnchor.MiddleRight;
                        Text.Font = GameFont.Tiny;
                        if (!raceEnabled)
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

                        GUI.color = prevColor;
                        Text.Font = GameFont.Small;
                        Text.Anchor = TextAnchor.UpperLeft;

                        // Hover tooltip
                        string tip = TranslateSafe(
                            "HACF_RaceRowTip",
                            "{0} ({1})\nSource Mod: {2}\nBody Types: {3}\nClick to toggle apparel adaptation. When disabled, this race uses vanilla/HAR logic.",
                            entry.DisplayName,
                            entry.DefName,
                            entry.SourceModName,
                            entry.BodyTypesSummary);
                        TooltipHandler.TipRegion(rowRect, tip);

                        if (Widgets.ButtonInvisible(rowRect))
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

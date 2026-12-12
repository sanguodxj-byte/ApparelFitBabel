using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace UniversalApparelCrossFit
{
    /// <summary>
    /// Interactive live parameter tuning &amp; community submission workbench.
    /// Allows players to fine-tune offset/scale/strength per race, bodyType, or apparel
    /// with live in-game preview, copy/export standard schema-v3 JSON, and upload directly
    /// to GitHub via the configured Cloudflare Worker relay.
    /// </summary>
    public sealed class Dialog_CrossFitTuning : Window
    {
        private enum DirTab
        {
            Global = 0,
            South = 1,
            East = 2,
            North = 3
        }

        private readonly CrossFitSettings settings;
        private string selectedRaceDef = string.Empty;
        private string selectedBodyType = string.Empty;
        private string selectedApparelDef = string.Empty;
        private DirTab activeTab = DirTab.Global;

        private readonly List<Apparel> pickedPawnApparel = new();
        private UserTuningEntry currentDraft = new();
        private Vector2 savedListScrollPos = Vector2.zero;

        private string submitNote = string.Empty;
        private Task<SubmitResult> activeSubmitTask;
        private SubmitResult lastSubmitResult;
        private string statusBannerText = string.Empty;
        private Color statusBannerColor = Color.white;

        private static readonly Color RowStripeColor = new(1f, 1f, 1f, 0.045f);
        private static readonly Color ActiveTabBg = new(0.24f, 0.34f, 0.48f, 0.90f);
        private static readonly Color MutedTextColor = new(0.72f, 0.74f, 0.78f);
        private static readonly Color DividerColor = new(1f, 1f, 1f, 0.22f);
        private static readonly Color SuccessColor = new(0.62f, 0.90f, 0.68f);
        private static readonly Color ErrorColor = new(0.92f, 0.50f, 0.48f);
        private static readonly Color AccentColor = new(0.62f, 0.86f, 0.96f);

        public Dialog_CrossFitTuning(CrossFitSettings settings)
        {
            this.settings = settings;
            doCloseX = true;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            draggable = true;
            forcePause = false;

            if (!TryPickSelectedPawn(silent: true))
            {
                var races = ActiveRaceCatalog.GetLoadedProfiledRaces();
                if (races.Count > 0)
                {
                    selectedRaceDef = races[0].DefName;
                    if (ProfileDatabase.Races.TryGetValue(selectedRaceDef, out var rp) && rp.AdultBodyTypes.Count > 0)
                    {
                        selectedBodyType = rp.AdultBodyTypes[0];
                    }
                }
            }

            LoadDraftForCurrentTarget();
        }

        public override Vector2 InitialSize => new(860f, 620f);

        public override void DoWindowContents(Rect inRect)
        {
            PollSubmitTask();

            float y = inRect.y;
            float w = inRect.width;
            Color prevColor = GUI.color;
            GameFont prevFont = Text.Font;
            TextAnchor prevAnchor = Text.Anchor;

            // Title row
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(inRect.x, y, w - 180f, 32f), T("HACF_Tune_Title", "Apparel Cross-Fit Tuning & Community Upload"));
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;

            // Pick Selected Pawn button (top-right)
            Rect pickBtnRect = new(inRect.xMax - 170f, y + 2f, 146f, 28f);
            if (Widgets.ButtonText(pickBtnRect, T("HACF_Tune_PickPawn", "Pick Selected Pawn")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                if (TryPickSelectedPawn(silent: false))
                {
                    LoadDraftForCurrentTarget();
                }
            }
            y += 38f;

            GUI.color = DividerColor;
            Widgets.DrawLineHorizontal(inRect.x, y, w);
            GUI.color = prevColor;
            y += 10f;

            // Two-column main layout: Left = target selectors + sliders (56%), Right = saved rules + upload (44%)
            const float colGap = 16f;
            float leftW = Mathf.Floor((w - colGap) * 0.57f);
            float rightW = w - leftW - colGap;
            float bodyH = inRect.yMax - y - 42f;

            Rect leftRect = new(inRect.x, y, leftW, bodyH);
            Rect rightRect = new(leftRect.xMax + colGap, y, rightW, bodyH);

            DrawLeftEditor(leftRect);
            DrawRightRulesAndSubmit(rightRect);

            // Bottom action bar
            float barY = inRect.yMax - 32f;
            DrawBottomActionBar(new Rect(inRect.x, barY, w, 32f));

            GUI.color = prevColor;
            Text.Font = prevFont;
            Text.Anchor = prevAnchor;
        }

        public override void PostClose()
        {
            base.PostClose();
            settings.PruneNeutralTunings();
            ProfileDatabase.ApplyUserTunings(settings.CustomTunings);
            HarmonyPatches.RefreshActivePawnGraphics();
            CrossFitMod.Instance?.WriteSettings();
        }

        private void DrawLeftEditor(Rect rect)
        {
            float y = rect.y;
            float w = rect.width;
            Color prevColor = GUI.color;

            // Target selectors: Race / BodyType / Apparel Scope
            const float labelW = 86f;
            const float rowH = 28f;

            // 1. Target Race
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_Race", "Target Race"));
            string raceDisplay = ResolveRaceLabel(selectedRaceDef);
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, w - labelW, rowH), raceDisplay))
            {
                OpenRaceDropdown();
            }
            y += rowH + 6f;

            // 2. BodyType
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_BodyType", "Body Type"));
            string btDisplay = string.IsNullOrEmpty(selectedBodyType)
                ? T("HACF_Tune_AllBodyTypes", "(All Body Types / Race Default)")
                : selectedBodyType;
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, w - labelW, rowH), btDisplay))
            {
                OpenBodyTypeDropdown();
            }
            y += rowH + 6f;

            // 3. Apparel Scope
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_Apparel", "Apparel"));
            string appDisplay = string.IsNullOrEmpty(selectedApparelDef)
                ? T("HACF_Tune_AllApparel", "(All Apparel / Race Level)")
                : ResolveApparelLabel(selectedApparelDef);
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, w - labelW, rowH), appDisplay))
            {
                OpenApparelDropdown();
            }
            Text.Anchor = TextAnchor.UpperLeft;
            y += rowH + 10f;

            // Direction Tabs (Global / South / East / North)
            const float tabH = 26f;
            float tabW = (w - 9f) * 0.25f;
            DrawDirTab(new Rect(rect.x, y, tabW, tabH), DirTab.Global, T("HACF_Tune_TabGlobal", "Global"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 1f, y, tabW, tabH), DirTab.South, T("HACF_Tune_TabSouth", "South"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 2f, y, tabW, tabH), DirTab.East, T("HACF_Tune_TabEast", "Side (E/W)"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 3f, y, tabW, tabH), DirTab.North, T("HACF_Tune_TabNorth", "North"));
            y += tabH + 8f;

            // Slider container box
            Rect boxRect = new(rect.x, y, w, Mathf.Max(220f, rect.yMax - y));
            Widgets.DrawMenuSection(boxRect);
            Rect inner = boxRect.ContractedBy(10f);
            float sy = inner.y;
            float sw = inner.width;
            bool changed = false;

            if (activeTab == DirTab.Global)
            {
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetX", "Offset X"), ref currentDraft.OffsetX, -0.25f, 0.25f, 0.002f, "F3");
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetY", "Offset Y"), ref currentDraft.OffsetY, -0.25f, 0.25f, 0.002f, "F3");
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleX", "Scale X"), ref currentDraft.ScaleX, 0.60f, 1.60f, 0.01f, "F2");
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleY", "Scale Y"), ref currentDraft.ScaleY, 0.60f, 1.60f, 0.01f, "F2");

                bool prevHasStr = currentDraft.HasStrength;
                Widgets.CheckboxLabeled(new Rect(inner.x, sy, sw, 24f), T("HACF_Tune_OverrideStrength", "Override Deformation Strength"), ref currentDraft.HasStrength);
                if (currentDraft.HasStrength != prevHasStr) changed = true;
                sy += 28f;

                if (!currentDraft.HasStrength) GUI.color = MutedTextColor;
                float strVal = currentDraft.Strength;
                bool strChanged = DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_Strength", "Strength"), ref strVal, 0f, 1f, 0.05f, "P0", disabled: !currentDraft.HasStrength);
                if (strChanged && currentDraft.HasStrength)
                {
                    currentDraft.Strength = strVal;
                    changed = true;
                }
                GUI.color = prevColor;
            }
            else
            {
                UserDirTuning dir = GetActiveDirTuning();
                bool prevHas = dir.HasOverride;
                Widgets.CheckboxLabeled(new Rect(inner.x, sy, sw, 24f), T("HACF_Tune_EnableDirOverride", "Enable Independent Override for This Facing"), ref dir.HasOverride);
                if (dir.HasOverride != prevHas) changed = true;
                sy += 28f;

                bool disabled = !dir.HasOverride;
                if (disabled) GUI.color = MutedTextColor;
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetX", "Offset X"), ref dir.OffsetX, -0.25f, 0.25f, 0.002f, "F3", disabled);
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetY", "Offset Y"), ref dir.OffsetY, -0.25f, 0.25f, 0.002f, "F3", disabled);
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleX", "Scale X"), ref dir.ScaleX, 0.60f, 1.60f, 0.01f, "F2", disabled);
                changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleY", "Scale Y"), ref dir.ScaleY, 0.60f, 1.60f, 0.01f, "F2", disabled);

                bool prevHasStr = dir.HasStrength;
                Widgets.CheckboxLabeled(new Rect(inner.x, sy, sw, 24f), T("HACF_Tune_OverrideStrength", "Override Deformation Strength"), ref dir.HasStrength, disabled: disabled);
                if (!disabled && dir.HasStrength != prevHasStr) changed = true;
                sy += 26f;

                if (!disabled && dir.HasStrength)
                {
                    changed |= DrawFloatSlider(inner.x, ref sy, sw, T("HACF_Tune_Strength", "Strength"), ref dir.Strength, 0f, 1f, 0.05f, "P0", disabled: false);
                }
                GUI.color = prevColor;
            }

            if (changed)
            {
                CommitDraftLive();
            }
        }

        private void DrawRightRulesAndSubmit(Rect rect)
        {
            float y = rect.y;
            float w = rect.width;
            Color prevColor = GUI.color;

            // Header: Custom Tunings List
            List<UserTuningEntry> validRules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(rect.x, y, w, 24f), T("HACF_Tune_SavedListHeader", "Modified Rules ({0})", validRules.Count));
            y += 26f;

            // Reserve space at bottom for submitter/note/status
            const float submitMetaH = 154f;
            float listH = Mathf.Max(120f, rect.yMax - y - submitMetaH - 8f);
            Rect listOuter = new(rect.x, y, w, listH);
            Widgets.DrawMenuSection(listOuter);

            Rect listInner = listOuter.ContractedBy(5f);
            if (validRules.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                Text.Font = GameFont.Tiny;
                GUI.color = MutedTextColor;
                Widgets.Label(listInner, T("HACF_Tune_NoRulesYet", "Adjust any slider on the left to record a custom tuning rule."));
                GUI.color = prevColor;
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
            }
            else
            {
                const float rowH = 30f;
                float viewH = validRules.Count * rowH;
                Rect viewRect = new(0f, 0f, listInner.width - (viewH > listInner.height ? 16f : 2f), viewH);
                Widgets.BeginScrollView(listInner, ref savedListScrollPos, viewRect);
                try
                {
                    string currentKey = currentDraft.GetCompositeKey();
                    for (int i = 0; i < validRules.Count; i++)
                    {
                        UserTuningEntry entry = validRules[i];
                        Rect rowRect = new(0f, i * rowH, viewRect.width, rowH);
                        bool isCurrent = string.Equals(entry.GetCompositeKey(), currentKey, StringComparison.OrdinalIgnoreCase);

                        if (isCurrent)
                            Widgets.DrawBoxSolid(rowRect, ActiveTabBg);
                        else if ((i & 1) == 1)
                            Widgets.DrawBoxSolid(rowRect, RowStripeColor);

                        Widgets.DrawHighlightIfMouseover(rowRect);

                        Rect delRect = new(rowRect.xMax - 24f, rowRect.y + 3f, 22f, 24f);
                        if (Widgets.ButtonText(delRect, "×", drawBackground: false))
                        {
                            SoundDefOf.Click.PlayOneShotOnCamera();
                            settings.RemoveTuning(entry.GetCompositeKey());
                            ProfileDatabase.ApplyUserTunings(settings.CustomTunings);
                            HarmonyPatches.RefreshActivePawnGraphics();
                            if (isCurrent) LoadDraftForCurrentTarget();
                            break;
                        }

                        Rect labelRect = new(rowRect.x + 8f, rowRect.y, rowRect.width - 34f, rowH);
                        Text.Anchor = TextAnchor.MiddleLeft;
                        Text.Font = GameFont.Tiny;
                        GUI.color = isCurrent ? Color.white : AccentColor;
                        Widgets.Label(labelRect, entry.BuildDisplayLabel().Truncate(labelRect.width));
                        GUI.color = prevColor;

                        if (Widgets.ButtonInvisible(labelRect))
                        {
                            SoundDefOf.Click.PlayOneShotOnCamera();
                            selectedRaceDef = entry.TargetRaceDefName;
                            selectedBodyType = entry.BodyTypeDefName;
                            selectedApparelDef = entry.ApparelDefName;
                            LoadDraftForCurrentTarget();
                        }
                    }
                }
                finally
                {
                    GUI.color = prevColor;
                    Text.Font = GameFont.Small;
                    Text.Anchor = TextAnchor.UpperLeft;
                    Widgets.EndScrollView();
                }
            }

            y = listOuter.yMax + 10f;

            // Community submission metadata panel
            Rect metaBox = new(rect.x, y, w, rect.yMax - y);
            Widgets.DrawMenuSection(metaBox);
            Rect mi = metaBox.ContractedBy(8f);
            float my = mi.y;

            Text.Font = GameFont.Tiny;
            GUI.color = MutedTextColor;
            Widgets.Label(new Rect(mi.x, my, mi.width, 18f), T("HACF_Tune_SubmitterLabel", "Nickname (Optional)"));
            GUI.color = prevColor;
            my += 18f;
            Text.Font = GameFont.Small;
            settings.LastSubmitterName = Widgets.TextField(new Rect(mi.x, my, mi.width, 24f), settings.LastSubmitterName ?? string.Empty);
            my += 28f;

            Text.Font = GameFont.Tiny;
            GUI.color = MutedTextColor;
            Widgets.Label(new Rect(mi.x, my, mi.width, 18f), T("HACF_Tune_NoteLabel", "Tuning Note (Optional)"));
            GUI.color = prevColor;
            my += 18f;
            Text.Font = GameFont.Small;
            submitNote = Widgets.TextField(new Rect(mi.x, my, mi.width, 24f), submitNote ?? string.Empty);
            my += 28f;

            // Status banner / Issue link
            if (!string.IsNullOrEmpty(statusBannerText))
            {
                Text.Font = GameFont.Tiny;
                GUI.color = statusBannerColor;
                float linkW = !string.IsNullOrEmpty(lastSubmitResult?.IssueUrl) ? 74f : 0f;
                Widgets.Label(new Rect(mi.x, my, mi.width - linkW - 4f, 34f), statusBannerText);
                GUI.color = prevColor;
                if (linkW > 0f && Widgets.ButtonText(new Rect(mi.xMax - linkW, my + 2f, linkW, 24f), T("HACF_Tune_OpenIssue", "View")))
                {
                    Application.OpenURL(lastSubmitResult.IssueUrl);
                }
                Text.Font = GameFont.Small;
            }
            else if (!CrossFitSubmitClient.IsEndpointConfigured)
            {
                Text.Font = GameFont.Tiny;
                GUI.color = MutedTextColor;
                Widgets.Label(new Rect(mi.x, my, mi.width, 34f), T("HACF_Tune_EndpointHint", "Upload endpoint not configured yet (submit_config.json). Local copy & export are ready to use."));
                GUI.color = prevColor;
                Text.Font = GameFont.Small;
            }
        }

        private void DrawBottomActionBar(Rect bar)
        {
            const float gap = 8f;
            float btnW = 122f;
            float uploadW = 190f;

            // Reset current target
            if (Widgets.ButtonText(new Rect(bar.x, bar.y, btnW, bar.height), T("HACF_Tune_ResetCurrent", "Reset Current")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                settings.RemoveTuning(currentDraft.GetCompositeKey());
                ProfileDatabase.ApplyUserTunings(settings.CustomTunings);
                HarmonyPatches.RefreshActivePawnGraphics();
                LoadDraftForCurrentTarget();
                SetBanner(T("HACF_Tune_ResetDone", "Restored current target to default."), MutedTextColor);
            }

            // Copy JSON
            float x2 = bar.x + btnW + gap;
            if (Widgets.ButtonText(new Rect(x2, bar.y, btnW, bar.height), T("HACF_Tune_CopyJson", "Copy JSON")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                var rules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
                if (rules.Count == 0)
                {
                    SetBanner(T("HACF_Tune_NothingToExport", "No modified tuning parameters to export yet."), ErrorColor);
                }
                else
                {
                    GUIUtility.systemCopyBuffer = CrossFitTuningExporter.ExportTuningOverridesJson(rules);
                    SetBanner(T("HACF_Tune_CopiedJson", "Copied {0} tuning rule(s) as JSON to clipboard.", rules.Count), SuccessColor);
                }
            }

            // Export File
            float x3 = x2 + btnW + gap;
            if (Widgets.ButtonText(new Rect(x3, bar.y, btnW, bar.height), T("HACF_Tune_ExportFile", "Export JSON")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                var rules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
                if (rules.Count == 0)
                {
                    SetBanner(T("HACF_Tune_NothingToExport", "No modified tuning parameters to export yet."), ErrorColor);
                }
                else
                {
                    try
                    {
                        string path = CrossFitTuningExporter.SaveExportToDisk(rules);
                        SetBanner(T("HACF_Tune_ExportedFile", "Exported to: {0}", path), SuccessColor);
                    }
                    catch (Exception ex)
                    {
                        SetBanner(ex.Message, ErrorColor);
                    }
                }
            }

            // Upload to Community (Cloudflare Worker -> GitHub)
            bool isUploading = activeSubmitTask != null && !activeSubmitTask.IsCompleted;
            Rect uploadRect = new(bar.xMax - uploadW, bar.y, uploadW, bar.height);
            string uploadLabel = isUploading
                ? T("HACF_Tune_Uploading", "Uploading...")
                : T("HACF_Tune_UploadCommunity", "Upload to Community");

            if (Widgets.ButtonText(uploadRect, uploadLabel, active: !isUploading))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                StartCommunityUpload();
            }
        }

        private void StartCommunityUpload()
        {
            var rules = CrossFitTuningExporter.FilterUploadableLeafRules(settings.CustomTunings);
            if (rules.Count == 0)
            {
                SetBanner(
                    T("HACF_Tune_UploadLeafOnly", "Community upload only accepts single-bodyType single-apparel rules (select a specific Target Race, Body Type, and Apparel)."),
                    ErrorColor);
                return;
            }

            string payload = CrossFitTuningExporter.BuildSubmissionPayloadJson(rules, settings.LastSubmitterName, submitNote);
            lastSubmitResult = null;
            SetBanner(T("HACF_Tune_Uploading", "Uploading parameters to community server..."), AccentColor);
            activeSubmitTask = CrossFitSubmitClient.SubmitAsync(payload);
        }

        private void PollSubmitTask()
        {
            if (activeSubmitTask == null || !activeSubmitTask.IsCompleted) return;

            SubmitResult res = activeSubmitTask.Result;
            activeSubmitTask = null;
            lastSubmitResult = res;

            if (res.Success)
            {
                SoundDefOf.Checkbox_TurnedOn.PlayOneShotOnCamera();
                string msg = res.IssueNumber > 0
                    ? T("HACF_Tune_UploadSuccessIssue", "Uploaded successfully! GitHub Issue #{0}", res.IssueNumber)
                    : T("HACF_Tune_UploadSuccess", "Uploaded successfully! Thank you for contributing.");
                SetBanner(msg, SuccessColor);
            }
            else if (res.Message == "ENDPOINT_NOT_CONFIGURED")
            {
                SoundDefOf.ClickReject.PlayOneShotOnCamera();
                var rules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
                GUIUtility.systemCopyBuffer = CrossFitTuningExporter.ExportTuningOverridesJson(rules);
                SetBanner(T("HACF_Tune_UploadNotConfigured", "Upload endpoint not configured yet. JSON has been copied to clipboard."), ErrorColor);
            }
            else
            {
                SoundDefOf.ClickReject.PlayOneShotOnCamera();
                SetBanner(T("HACF_Tune_UploadFailed", "Upload failed: {0}", res.Message), ErrorColor);
            }
        }

        private void SetBanner(string text, Color color)
        {
            statusBannerText = text;
            statusBannerColor = color;
        }

        private void DrawDirTab(Rect r, DirTab tab, string label)
        {
            bool active = activeTab == tab;
            if (active)
            {
                Widgets.DrawBoxSolid(r, ActiveTabBg);
            }
            if (Widgets.ButtonText(r, label, drawBackground: !active))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                activeTab = tab;
            }
        }

        private UserDirTuning GetActiveDirTuning()
        {
            return activeTab switch
            {
                DirTab.South => currentDraft.South ??= new UserDirTuning(),
                DirTab.East => currentDraft.East ??= new UserDirTuning(),
                DirTab.North => currentDraft.North ??= new UserDirTuning(),
                _ => null
            };
        }

        private static bool DrawFloatSlider(
            float x, ref float y, float width,
            string title, ref float val,
            float min, float max, float roundTo,
            string fmt, bool disabled = false)
        {
            Rect r = new(x, y, width, 30f);
            string label = $"{title}: {val.ToString(fmt)}";
            float next = Widgets.HorizontalSlider(
                r,
                val,
                min,
                max,
                middleAlignment: false,
                label: label,
                leftAlignedLabel: min.ToString(fmt),
                rightAlignedLabel: max.ToString(fmt),
                roundTo: roundTo);
            y += 38f;
            if (disabled || Mathf.Abs(next - val) < 0.0001f)
            {
                return false;
            }
            val = next;
            return true;
        }

        private bool TryPickSelectedPawn(bool silent)
        {
            pickedPawnApparel.Clear();
            if (Current.ProgramState != ProgramState.Playing || Find.Selector == null)
            {
                if (!silent) SetBanner(T("HACF_Tune_NoPawnSelected", "No humanlike colonist is currently selected."), ErrorColor);
                return false;
            }

            Pawn pawn = Find.Selector.SingleSelectedThing as Pawn;
            if (pawn?.def == null || pawn.RaceProps?.Humanlike != true)
            {
                if (!silent) SetBanner(T("HACF_Tune_NoPawnSelected", "No humanlike colonist is currently selected."), ErrorColor);
                return false;
            }

            if (!ProfileDatabase.Races.ContainsKey(pawn.def.defName))
            {
                if (!silent) SetBanner(T("HACF_Tune_RaceNotProfiled", "Selected pawn's race ({0}) has no cross-fit profile.", pawn.def.defName), ErrorColor);
                return false;
            }

            selectedRaceDef = pawn.def.defName;
            selectedBodyType = pawn.story?.bodyType?.defName ?? string.Empty;
            selectedApparelDef = string.Empty;

            if (pawn.apparel?.WornApparel != null)
            {
                foreach (Apparel ap in pawn.apparel.WornApparel)
                {
                    var layers = ap?.def?.apparel?.layers;
                    if (layers == null) continue;
                    for (int i = 0; i < layers.Count; i++)
                    {
                        var l = layers[i];
                        if (l == ApparelLayerDefOf.OnSkin || l == ApparelLayerDefOf.Middle || l == ApparelLayerDefOf.Shell)
                        {
                            pickedPawnApparel.Add(ap);
                            break;
                        }
                    }
                }
            }

            if (!silent)
            {
                SetBanner(T("HACF_Tune_PickedPawn", "Picked {0} ({1} / {2})", pawn.LabelShortCap, ResolveRaceLabel(selectedRaceDef), selectedBodyType), SuccessColor);
            }
            return true;
        }

        private void LoadDraftForCurrentTarget()
        {
            string key = $"{selectedApparelDef ?? ""}|{selectedRaceDef ?? ""}|{selectedBodyType ?? ""}";
            UserTuningEntry existing = settings.FindTuning(key);
            if (existing != null)
            {
                currentDraft = existing;
                return;
            }

            currentDraft = new UserTuningEntry
            {
                ApparelDefName = selectedApparelDef ?? string.Empty,
                TargetRaceDefName = selectedRaceDef ?? string.Empty,
                BodyTypeDefName = selectedBodyType ?? string.Empty
            };

            // Seed sliders from built-in tuning_overrides.json if an exact or parent baseline exists
            TuningOverride builtIn = ProfileDatabase.ResolveBuiltInTuning(selectedApparelDef, selectedRaceDef, selectedBodyType, out _);
            if (builtIn != null)
            {
                currentDraft.CopyValuesFrom(builtIn);
            }
        }

        private void CommitDraftLive()
        {
            settings.UpsertTuning(currentDraft);
            ProfileDatabase.ApplyUserTunings(settings.CustomTunings);
            HarmonyPatches.RefreshActivePawnGraphics();
        }

        private void OpenRaceDropdown()
        {
            var opts = new List<FloatMenuOption>();
            var races = ActiveRaceCatalog.GetLoadedProfiledRaces();
            for (int i = 0; i < races.Count; i++)
            {
                LoadedRaceEntry r = races[i];
                opts.Add(new FloatMenuOption($"{r.DisplayName} ({r.DefName})", () =>
                {
                    selectedRaceDef = r.DefName;
                    selectedBodyType = ProfileDatabase.Races.TryGetValue(r.DefName, out var rp) && rp.AdultBodyTypes.Count > 0
                        ? rp.AdultBodyTypes[0]
                        : string.Empty;
                    LoadDraftForCurrentTarget();
                }));
            }
            if (opts.Count > 0) Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void OpenBodyTypeDropdown()
        {
            var opts = new List<FloatMenuOption>
            {
                new(T("HACF_Tune_AllBodyTypes", "(All Body Types / Race Default)"), () =>
                {
                    selectedBodyType = string.Empty;
                    LoadDraftForCurrentTarget();
                })
            };
            if (!string.IsNullOrEmpty(selectedRaceDef) && ProfileDatabase.Races.TryGetValue(selectedRaceDef, out var rp))
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string bt in rp.AdultBodyTypes)
                {
                    if (seen.Add(bt))
                    {
                        string captured = bt;
                        opts.Add(new FloatMenuOption(captured, () =>
                        {
                            selectedBodyType = captured;
                            LoadDraftForCurrentTarget();
                        }));
                    }
                }
                foreach (string bt in rp.Profiles.Keys)
                {
                    if (seen.Add(bt))
                    {
                        string captured = bt;
                        opts.Add(new FloatMenuOption(captured, () =>
                        {
                            selectedBodyType = captured;
                            LoadDraftForCurrentTarget();
                        }));
                    }
                }
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void OpenApparelDropdown()
        {
            var opts = new List<FloatMenuOption>
            {
                new(T("HACF_Tune_AllApparel", "(All Apparel / Race Level)"), () =>
                {
                    selectedApparelDef = string.Empty;
                    LoadDraftForCurrentTarget();
                })
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pickedPawnApparel.Count; i++)
            {
                ThingDef def = pickedPawnApparel[i]?.def;
                if (def == null || !seen.Add(def.defName)) continue;
                string captured = def.defName;
                opts.Add(new FloatMenuOption($"[Worn] {ResolveApparelLabel(captured)}", () =>
                {
                    selectedApparelDef = captured;
                    LoadDraftForCurrentTarget();
                }));
            }

            // Also include any apparel already present in user custom tunings
            for (int i = 0; i < settings.CustomTunings.Count; i++)
            {
                string appDef = settings.CustomTunings[i]?.ApparelDefName;
                if (string.IsNullOrEmpty(appDef) || !seen.Add(appDef)) continue;
                string captured = appDef;
                opts.Add(new FloatMenuOption(ResolveApparelLabel(captured), () =>
                {
                    selectedApparelDef = captured;
                    LoadDraftForCurrentTarget();
                }));
            }

            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private static string ResolveRaceLabel(string defName)
        {
            if (string.IsNullOrEmpty(defName)) return "-";
            ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (td != null && !string.IsNullOrWhiteSpace(td.label))
                return $"{GenText.CapitalizeFirst(td.label.Trim())} ({defName})";
            if (ProfileDatabase.Races.TryGetValue(defName, out var rp) && !string.IsNullOrWhiteSpace(rp.Label))
                return $"{rp.Label} ({defName})";
            return defName;
        }

        private static string ResolveApparelLabel(string defName)
        {
            if (string.IsNullOrEmpty(defName)) return "-";
            ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (td != null && !string.IsNullOrWhiteSpace(td.label))
                return $"{GenText.CapitalizeFirst(td.label.Trim())} ({defName})";
            return defName;
        }

        private static string T(string key, string fallback)
        {
            return LanguageDatabase.activeLanguage != null && key.CanTranslate()
                ? key.Translate().ToString()
                : fallback;
        }

        private static string T(string key, string fallback, params NamedArgument[] args)
        {
            if (LanguageDatabase.activeLanguage != null && key.CanTranslate())
                return key.Translate(args).ToString();
            var raw = new object[args.Length];
            for (int i = 0; i < args.Length; i++) raw[i] = args[i].arg;
            return string.Format(fallback, raw);
        }
    }
}

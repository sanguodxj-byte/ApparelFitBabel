using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace ApparelFitBabel
{
    /// <summary>
    /// Separate Authoring &amp; Community Upload Workbench (strictly isolated from normal gameplay runtime).
    /// Supports authoring new race-bodyType silhouettes, binding new apparel packages (`1 packageId -&gt; 1 SourceRace`),
    /// and editing/uploading all 5 apparel-first step-by-step fallback tuning tiers:
    ///   1. Apparel x TargetRace x BodyType
    ///   2. Apparel x TargetRace Default
    ///   3. Apparel Global Default
    ///   4. TargetRace x BodyType Fallback
    ///   5. TargetRace Default Fallback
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
        private string selectedApparelDef = string.Empty;
        private string selectedRaceDef = string.Empty;
        private string selectedBodyType = string.Empty;
        private string activeInheritedKey = string.Empty;
        private DirTab activeTab = DirTab.Global;

        private readonly List<Apparel> pickedPawnApparel = new();
        private UserTuningEntry currentDraft = new();
        private Vector2 savedListScrollPos = Vector2.zero;

        private bool includeAuthoredBricks = true;
        private string submitNote = string.Empty;
        private Task<SubmitResult> activeSubmitTask;
        private string uploadSnapshot;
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
                var races = ActiveRaceCatalog.GetAllLoadedHumanlikeRaces();
                if (races.Count > 0)
                {
                    selectedRaceDef = races[0].DefName;
                    if (ProfileDatabase.Races.TryGetValue(selectedRaceDef, out var rp) && rp.AdultBodyTypes.Count > 0)
                        selectedBodyType = rp.AdultBodyTypes[0];
                }
            }

            LoadDraftForCurrentTarget();
        }

        public override Vector2 InitialSize => new(880f, 650f);

        public override void DoWindowContents(Rect inRect)
        {
            PollSubmitTask();

            float y = inRect.y;
            float w = inRect.width;
            Color prevColor = GUI.color;
            GameFont prevFont = Text.Font;
            TextAnchor prevAnchor = Text.Anchor;

            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(inRect.x, y, w - 180f, 32f), T("HACF_Tune_Title", "Apparel Fit: Tower of Babel - Authoring & Upload"));
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;

            Rect pickBtnRect = new(inRect.xMax - 170f, y + 2f, 146f, 28f);
            if (Widgets.ButtonText(pickBtnRect, T("HACF_Tune_PickPawn", "Pick Selected Pawn")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                if (TryPickSelectedPawn(silent: false))
                    LoadDraftForCurrentTarget();
            }
            y += 38f;

            GUI.color = DividerColor;
            Widgets.DrawLineHorizontal(inRect.x, y, w);
            GUI.color = prevColor;
            y += 10f;

            const float colGap = 16f;
            float leftW = Mathf.Floor((w - colGap) * 0.58f);
            float rightW = w - leftW - colGap;
            float bodyH = inRect.yMax - y - 42f;

            Rect leftRect = new(inRect.x, y, leftW, bodyH);
            Rect rightRect = new(leftRect.xMax + colGap, y, rightW, bodyH);

            DrawLeftEditor(leftRect);
            DrawRightRulesAndSubmit(rightRect);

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
            CrossFitMod.Instance?.WriteSettings();
        }

        private void DrawLeftEditor(Rect rect)
        {
            float y = rect.y;
            float w = rect.width;
            Color prevColor = GUI.color;

            const float labelW = 82f;
            const float rowH = 27f;
            const float actionBtnW = 106f;

            // 1. Apparel Scope FIRST (Apparel-first step-by-step fallback!)
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_Apparel", "1. Apparel"));
            ThingDef selAppTd = !string.IsNullOrEmpty(selectedApparelDef)
                ? DefDatabase<ThingDef>.GetNamedSilentFail(selectedApparelDef)
                : null;
            bool showAuthorAppBtn = selAppTd != null && selAppTd.modContentPack != null &&
                                    !selAppTd.modContentPack.IsCoreMod && !selAppTd.modContentPack.IsOfficialMod;
            float appDropW = w - labelW - (showAuthorAppBtn ? actionBtnW + 4f : 0f);
            string appDisplay = string.IsNullOrEmpty(selectedApparelDef)
                ? T("HACF_Tune_AllApparel", "(All Apparel / Race Fallback)")
                : ResolveApparelLabel(selectedApparelDef);
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, appDropW, rowH), appDisplay))
            {
                OpenApparelDropdown();
            }
            if (showAuthorAppBtn)
            {
                Rect authorAppRect = new(rect.x + labelW + appDropW + 4f, y, actionBtnW, rowH);
                string ownerRace = ProfileDatabase.ResolveApparelSourceRace(selAppTd);
                string btnLabel = string.IsNullOrEmpty(ownerRace)
                    ? T("HACF_Tune_AuthorApparelBtn", "Author Pack")
                    : $"{ownerRace}".Truncate(actionBtnW - 14f);
                GUI.color = string.IsNullOrEmpty(ownerRace) ? AccentColor : SuccessColor;
                if (Widgets.ButtonText(authorAppRect, btnLabel))
                {
                    OpenAuthorApparelSourceMenu(selAppTd);
                }
                GUI.color = prevColor;
                TooltipHandler.TipRegion(
                    authorAppRect,
                    T("HACF_Tune_AuthorApparelTip", "Bind this apparel package to its single source race (1 package -> 1 race) and extract garment cut/hem metadata for upload."));
            }
            y += rowH + 5f;

            // 2. Target Race (can be All Target Races when specific Apparel is selected!)
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_Race", "2. Race"));
            ThingDef selRaceTd = !string.IsNullOrEmpty(selectedRaceDef)
                ? DefDatabase<ThingDef>.GetNamedSilentFail(selectedRaceDef)
                : null;
            bool isRaceUnprofiled = !string.IsNullOrEmpty(selectedRaceDef) && !ProfileDatabase.Races.ContainsKey(selectedRaceDef);
            bool showAuthorRaceBtn = selRaceTd != null && !string.Equals(selectedRaceDef, "Human", StringComparison.OrdinalIgnoreCase) &&
                                     (isRaceUnprofiled || (ProfileDatabase.Races.TryGetValue(selectedRaceDef, out var curRp) && curRp.IsAuthored));
            float raceDropW = w - labelW - (showAuthorRaceBtn ? actionBtnW + 4f : 0f);
            string raceDisplay = string.IsNullOrEmpty(selectedRaceDef)
                ? T("HACF_Tune_AllRaces", "(All Races / Apparel Global Default)")
                : ResolveRaceLabel(selectedRaceDef);
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, raceDropW, rowH), raceDisplay))
            {
                OpenRaceDropdown();
            }
            if (showAuthorRaceBtn)
            {
                Rect authorRaceRect = new(rect.x + labelW + raceDropW + 4f, y, actionBtnW, rowH);
                GUI.color = isRaceUnprofiled ? AccentColor : SuccessColor;
                string rBtnText = isRaceUnprofiled
                    ? T("HACF_Tune_AuthorRaceBtn", "Extract Race")
                    : T("HACF_Tune_ReAuthorRaceBtn", "Re-Extract");
                if (Widgets.ButtonText(authorRaceRect, rBtnText))
                {
                    SoundDefOf.Click.PlayOneShotOnCamera();
                    AuthorSelectedRaceNow(selRaceTd);
                }
                GUI.color = prevColor;
                TooltipHandler.TipRegion(
                    authorRaceRect,
                    T("HACF_Tune_AuthorRaceTip", "Extract 3-direction numeric body silhouettes for this race (stripping baked tails, zero texture export) so it pairs with all apparel."));
            }
            y += rowH + 5f;

            // 3. Body Type
            Widgets.Label(new Rect(rect.x, y, labelW, rowH), T("HACF_Tune_BodyType", "3. BodyType"));
            bool bodyTypeDisabled = string.IsNullOrEmpty(selectedRaceDef);
            if (bodyTypeDisabled) GUI.color = MutedTextColor;
            string btDisplay = string.IsNullOrEmpty(selectedBodyType)
                ? T("HACF_Tune_AllBodyTypes", "(All Body Types / Default Fallback)")
                : selectedBodyType;
            if (Widgets.ButtonText(new Rect(rect.x + labelW, y, w - labelW, rowH), btDisplay, active: !bodyTypeDisabled))
            {
                OpenBodyTypeDropdown();
            }
            GUI.color = prevColor;
            y += rowH + 4f;

            // Active Fallback Tier Strip
            Text.Font = GameFont.Tiny;
            GUI.color = AccentColor;
            string tierDesc = DescribeCurrentFallbackTier();
            string hitSuffix = string.IsNullOrEmpty(activeInheritedKey) ? "" : $"  ·  {activeInheritedKey}";
            Widgets.Label(new Rect(rect.x, y, w, 18f), (tierDesc + hitSuffix).Truncate(w));
            GUI.color = prevColor;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            y += 22f;

            const float tabH = 26f;
            float tabW = (w - 9f) * 0.25f;
            DrawDirTab(new Rect(rect.x, y, tabW, tabH), DirTab.Global, T("HACF_Tune_TabGlobal", "Global"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 1f, y, tabW, tabH), DirTab.South, T("HACF_Tune_TabSouth", "South"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 2f, y, tabW, tabH), DirTab.East, T("HACF_Tune_TabEast", "Side (E/W)"));
            DrawDirTab(new Rect(rect.x + (tabW + 3f) * 3f, y, tabW, tabH), DirTab.North, T("HACF_Tune_TabNorth", "North"));
            y += tabH + 8f;

            Rect boxRect = new(rect.x, y, w, Mathf.Max(200f, rect.yMax - y));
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
                changed |= DrawDirectionSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetX", "Offset X"), ref dir.OffsetX, ref dir.HasOffsetX, currentDraft.OffsetX, -0.25f, 0.25f, 0.002f, "F3", disabled);
                changed |= DrawDirectionSlider(inner.x, ref sy, sw, T("HACF_Tune_OffsetY", "Offset Y"), ref dir.OffsetY, ref dir.HasOffsetY, currentDraft.OffsetY, -0.25f, 0.25f, 0.002f, "F3", disabled);
                changed |= DrawDirectionSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleX", "Scale X"), ref dir.ScaleX, ref dir.HasScaleX, currentDraft.ScaleX, 0.60f, 1.60f, 0.01f, "F2", disabled);
                changed |= DrawDirectionSlider(inner.x, ref sy, sw, T("HACF_Tune_ScaleY", "Scale Y"), ref dir.ScaleY, ref dir.HasScaleY, currentDraft.ScaleY, 0.60f, 1.60f, 0.01f, "F2", disabled);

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

        private string DescribeCurrentFallbackTier()
        {
            bool hasApp = !string.IsNullOrEmpty(selectedApparelDef);
            bool hasRace = !string.IsNullOrEmpty(selectedRaceDef);
            bool hasBt = !string.IsNullOrEmpty(selectedBodyType);

            if (hasApp && hasRace && hasBt)
                return T("HACF_Tune_Tier1", "Priority [1/5]: Apparel x Race x BodyType");
            if (hasApp && hasRace)
                return T("HACF_Tune_Tier2", "Fallback [2/5]: Apparel x Race Default");
            if (hasApp)
                return T("HACF_Tune_Tier3", "Fallback [3/5]: Apparel Global Default");
            if (hasRace && hasBt)
                return T("HACF_Tune_Tier4", "Fallback [4/5]: Race x BodyType");
            return T("HACF_Tune_Tier5", "Fallback [5/5]: Race Default");
        }

        private void AuthorSelectedRaceNow(ThingDef raceTd)
        {
            if (AuthoringWorkbenchStore.TryAuthorRaceFromDef(raceTd, out var rp, out string err))
            {
                if (string.IsNullOrEmpty(selectedBodyType) && rp.AdultBodyTypes.Count > 0)
                    selectedBodyType = rp.AdultBodyTypes[0];
                LoadDraftForCurrentTarget();
                SetBanner(T("HACF_Tune_AuthoredRaceOk", "Authored race {0} ({1} body types).", rp.DefName, rp.Profiles.Count), SuccessColor);
            }
            else
            {
                SetBanner(err, ErrorColor);
            }
        }

        private void OpenAuthorApparelSourceMenu(ThingDef appTd)
        {
            var opts = new List<FloatMenuOption>();
            string inferred = AuthoringWorkbenchStore.InferPackageSourceRace(appTd);
            opts.Add(new FloatMenuOption(
                T("HACF_Tune_AuthorAppAutoOpt", "Auto-Bind Package -> {0} (Recommended)", inferred),
                () => ExecuteAuthorApparel(appTd, inferred)));

            var allRaces = ActiveRaceCatalog.GetAllLoadedHumanlikeRaces();
            for (int i = 0; i < allRaces.Count; i++)
            {
                string rName = allRaces[i].DefName;
                if (string.Equals(rName, inferred, StringComparison.OrdinalIgnoreCase)) continue;
                string display = allRaces[i].DisplayName;
                opts.Add(new FloatMenuOption($"{display} ({rName})", () => ExecuteAuthorApparel(appTd, rName)));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void ExecuteAuthorApparel(ThingDef appTd, string sourceRace)
        {
            SoundDefOf.Click.PlayOneShotOnCamera();
            if (AuthoringWorkbenchStore.TryAuthorApparelAndPackage(appTd, sourceRace, out string summary, out string err))
            {
                LoadDraftForCurrentTarget();
                SetBanner(T("HACF_Tune_AuthoredAppOk", "Authored: {0}", summary), SuccessColor);
            }
            else
            {
                SetBanner(err, ErrorColor);
            }
        }

        private void DrawRightRulesAndSubmit(Rect rect)
        {
            float y = rect.y;
            float w = rect.width;
            Color prevColor = GUI.color;

            List<UserTuningEntry> validRules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
            int authoredBricksCount = AuthoringWorkbenchStore.CountAuthoredBricks();

            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(rect.x, y, w, 24f), T("HACF_Tune_SavedListHeader", "Modified Rules ({0})", validRules.Count));
            y += 26f;

            float submitMetaH = authoredBricksCount > 0 ? 182f : 154f;
            float listH = Mathf.Max(110f, rect.yMax - y - submitMetaH - 8f);
            Rect listOuter = new(rect.x, y, w, listH);
            Widgets.DrawMenuSection(listOuter);

            Rect listInner = listOuter.ContractedBy(5f);
            if (validRules.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                Text.Font = GameFont.Tiny;
                GUI.color = MutedTextColor;
                string hint = authoredBricksCount > 0
                    ? T("HACF_Tune_AuthoredBricksReadyHint", "{0} authored race/apparel item(s) ready to upload below, or drag sliders to add tuning.", authoredBricksCount)
                    : T("HACF_Tune_NoRulesYet", "Select Apparel / Race / BodyType and adjust sliders, or author a new race/apparel pack.");
                Widgets.Label(listInner, hint);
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
                            RemoveRule(entry);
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
                            selectedApparelDef = entry.ApparelDefName;
                            selectedRaceDef = entry.TargetRaceDefName;
                            selectedBodyType = entry.BodyTypeDefName;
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

            Rect metaBox = new(rect.x, y, w, rect.yMax - y);
            Widgets.DrawMenuSection(metaBox);
            Rect mi = metaBox.ContractedBy(8f);
            float my = mi.y;

            if (authoredBricksCount > 0)
            {
                Text.Font = GameFont.Tiny;
                GUI.color = AccentColor;
                Widgets.CheckboxLabeled(
                    new Rect(mi.x, my, mi.width, 22f),
                    T("HACF_Tune_IncludeAuthoredBricks", "Include newly authored race/apparel profiles ({0})", authoredBricksCount),
                    ref includeAuthoredBricks);
                GUI.color = prevColor;
                Text.Font = GameFont.Small;
                my += 26f;
            }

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
            Widgets.Label(new Rect(mi.x, my, mi.width, 18f), T("HACF_Tune_NoteLabel", "Authoring Note (Optional)"));
            GUI.color = prevColor;
            my += 18f;
            Text.Font = GameFont.Small;
            submitNote = Widgets.TextField(new Rect(mi.x, my, mi.width, 24f), submitNote ?? string.Empty);
            my += 28f;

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

            if (Widgets.ButtonText(new Rect(bar.x, bar.y, btnW, bar.height), T("HACF_Tune_ResetCurrent", "Reset Current")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                RemoveRule(currentDraft);
                SetBanner(T("HACF_Tune_ResetDone", "Restored current target to fallback default."), MutedTextColor);
            }

            float x2 = bar.x + btnW + gap;
            if (Widgets.ButtonText(new Rect(x2, bar.y, btnW, bar.height), T("HACF_Tune_CopyJson", "Copy JSON")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                var rules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
                int brickCnt = includeAuthoredBricks ? AuthoringWorkbenchStore.CountAuthoredBricks() : 0;
                if (rules.Count == 0 && brickCnt == 0)
                {
                    SetBanner(T("HACF_Tune_NothingToExport", "No modified tuning parameters or authored profiles to export yet."), ErrorColor);
                }
                else
                {
                    GUIUtility.systemCopyBuffer = CrossFitTuningExporter.ExportCombinedBundleJson(rules, brickCnt > 0);
                    SetBanner(T("HACF_Tune_CopiedJson", "Copied {0} item(s) as JSON to clipboard.", rules.Count + brickCnt), SuccessColor);
                }
            }

            float x3 = x2 + btnW + gap;
            if (Widgets.ButtonText(new Rect(x3, bar.y, btnW, bar.height), T("HACF_Tune_ExportFile", "Export JSON")))
            {
                SoundDefOf.Click.PlayOneShotOnCamera();
                var rules = CrossFitTuningExporter.FilterNonNeutral(settings.CustomTunings);
                int brickCnt = includeAuthoredBricks ? AuthoringWorkbenchStore.CountAuthoredBricks() : 0;
                if (rules.Count == 0 && brickCnt == 0)
                {
                    SetBanner(T("HACF_Tune_NothingToExport", "No modified tuning parameters or authored profiles to export yet."), ErrorColor);
                }
                else
                {
                    try
                    {
                        string path = CrossFitTuningExporter.SaveExportToDisk(rules, brickCnt > 0);
                        SetBanner(T("HACF_Tune_ExportedFile", "Exported to: {0}", path), SuccessColor);
                    }
                    catch (Exception ex)
                    {
                        SetBanner(ex.Message, ErrorColor);
                    }
                }
            }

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
            var rules = CrossFitTuningExporter.FilterUploadableRules(settings.CustomTunings);
            bool hasBricks = includeAuthoredBricks && AuthoringWorkbenchStore.CountAuthoredBricks() > 0;
            if (rules.Count == 0 && !hasBricks)
            {
                SetBanner(
                    T("HACF_Tune_NothingUploadable", "Author a new race/apparel profile or adjust tuning parameters (excluding Human global race base) before uploading."),
                    ErrorColor);
                return;
            }

            string payload = CrossFitTuningExporter.BuildSubmissionPayloadJson(
                rules,
                settings.LastSubmitterName,
                submitNote,
                includeAuthoredBricks: hasBricks,
                out _);
            uploadSnapshot = CrossFitTuningExporter.ExportCombinedBundleJson(rules, hasBricks);
            lastSubmitResult = null;
            SetBanner(T("HACF_Tune_Uploading", "Uploading to community server..."), AccentColor);
            activeSubmitTask = CrossFitSubmitClient.SubmitAsync(payload);
        }

        private void PollSubmitTask()
        {
            if (activeSubmitTask == null || !activeSubmitTask.IsCompleted) return;

            SubmitResult res = activeSubmitTask.Result;
            activeSubmitTask = null;
            lastSubmitResult = res;
            string submitted = uploadSnapshot;
            uploadSnapshot = null;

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
                GUIUtility.systemCopyBuffer = submitted;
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
                Widgets.DrawBoxSolid(r, ActiveTabBg);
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

        private static bool DrawDirectionSlider(float x, ref float y, float width, string title,
            ref float value, ref bool specified, float inherited, float min, float max, float step, string format, bool disabled)
        {
            float displayed = specified && !disabled ? value : inherited;
            if (!DrawFloatSlider(x, ref y, width, title, ref displayed, min, max, step, format, disabled)) return false;
            value = displayed;
            specified = true;
            return true;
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
                return false;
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

            selectedRaceDef = pawn.def.defName;
            selectedBodyType = pawn.story?.bodyType?.defName ?? string.Empty;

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

            // Apparel-first: default to the pawn's outermost worn torso apparel if present!
            selectedApparelDef = pickedPawnApparel.Count > 0
                ? pickedPawnApparel[pickedPawnApparel.Count - 1].def.defName
                : string.Empty;

            if (!silent)
            {
                if (!ProfileDatabase.Races.ContainsKey(selectedRaceDef))
                {
                    SetBanner(T("HACF_Tune_RaceNotProfiledHint", "Picked {0} ({1}). Click 'Extract Race' next to Race to author its body silhouette.", pawn.LabelShortCap, selectedRaceDef), AccentColor);
                }
                else
                {
                    SetBanner(T("HACF_Tune_PickedPawn", "Picked {0} ({1} / {2})", pawn.LabelShortCap, ResolveRaceLabel(selectedRaceDef), selectedBodyType), SuccessColor);
                }
            }
            return true;
        }

        private void LoadDraftForCurrentTarget()
        {
            if (string.IsNullOrEmpty(selectedRaceDef))
                selectedBodyType = string.Empty;

            currentDraft = new UserTuningEntry
            {
                ApparelDefName = selectedApparelDef ?? string.Empty,
                TargetRaceDefName = selectedRaceDef ?? string.Empty,
                BodyTypeDefName = selectedBodyType ?? string.Empty
            };

            currentDraft.CopyValuesFrom(
                FitPlanResolver.ResolveDraft(selectedApparelDef, selectedRaceDef, selectedBodyType, out activeInheritedKey));
        }

        private void RemoveRule(UserTuningEntry entry)
        {
            settings.RemoveTuning(entry.GetCompositeKey());
            HarmonyPatches.RefreshTuning(entry, remove: true);
            LoadDraftForCurrentTarget();
        }

        private void CommitDraftLive()
        {
            if (currentDraft.IsNeutral) settings.RemoveTuning(currentDraft.GetCompositeKey());
            else settings.UpsertTuning(currentDraft);
            HarmonyPatches.RefreshTuning(currentDraft);
            FitPlanResolver.ResolveDraft(selectedApparelDef, selectedRaceDef, selectedBodyType, out activeInheritedKey);
        }

        private void OpenApparelDropdown()
        {
            var opts = new List<FloatMenuOption>
            {
                new(T("HACF_Tune_AllApparel", "(All Apparel / Race Fallback)"), () =>
                {
                    selectedApparelDef = string.Empty;
                    if (string.IsNullOrEmpty(selectedRaceDef))
                    {
                        var allRaces = ActiveRaceCatalog.GetAllLoadedHumanlikeRaces();
                        if (allRaces.Count > 0) selectedRaceDef = allRaces[0].DefName;
                    }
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

            for (int i = 0; i < settings.CustomTunings.Count; i++)
            {
                string appDef = settings.CustomTunings[i]?.ApparelDefName;
                if (string.IsNullOrEmpty(appDef) || !seen.Add(appDef)) continue;
                string captured = appDef;
                opts.Add(new FloatMenuOption($"[Edited] {ResolveApparelLabel(captured)}", () =>
                {
                    selectedApparelDef = captured;
                    LoadDraftForCurrentTarget();
                }));
            }

            // Include loaded torso apparel from active mods so contributors can author any outfit directly
            List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (allDefs != null)
            {
                var extra = new List<ThingDef>();
                for (int i = 0; i < allDefs.Count; i++)
                {
                    ThingDef td = allDefs[i];
                    if (td == null || !td.IsApparel || string.IsNullOrEmpty(td.defName) || seen.Contains(td.defName))
                        continue;
                    var layers = td.apparel?.layers;
                    if (layers == null || !layers.Exists(static l => l == ApparelLayerDefOf.OnSkin || l == ApparelLayerDefOf.Middle || l == ApparelLayerDefOf.Shell))
                        continue;
                    extra.Add(td);
                }
                extra.Sort((a, b) => string.Compare(a.label ?? a.defName, b.label ?? b.defName, StringComparison.CurrentCultureIgnoreCase));
                int cap = Math.Min(extra.Count, 250);
                for (int i = 0; i < cap; i++)
                {
                    string captured = extra[i].defName;
                    string modTag = extra[i].modContentPack?.Name;
                    string prefix = string.IsNullOrEmpty(modTag) ? "" : $"[{modTag.Truncate(56f)}] ";
                    opts.Add(new FloatMenuOption($"{prefix}{ResolveApparelLabel(captured)}", () =>
                    {
                        selectedApparelDef = captured;
                        LoadDraftForCurrentTarget();
                    }));
                }
            }

            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void OpenRaceDropdown()
        {
            var opts = new List<FloatMenuOption>();

            // When a specific Apparel is selected, allow Tier 3: Apparel Global Default (all wearing races)!
            if (!string.IsNullOrEmpty(selectedApparelDef))
            {
                opts.Add(new FloatMenuOption(T("HACF_Tune_AllRaces", "(All Races / Apparel Global Default)"), () =>
                {
                    selectedRaceDef = string.Empty;
                    selectedBodyType = string.Empty;
                    LoadDraftForCurrentTarget();
                }));
            }

            var races = ActiveRaceCatalog.GetAllLoadedHumanlikeRaces();
            for (int i = 0; i < races.Count; i++)
            {
                LoadedRaceEntry r = races[i];
                bool hasProf = ProfileDatabase.Races.TryGetValue(r.DefName, out var rp);
                string tag = !hasProf
                    ? $" [{T("HACF_Status_Unprofiled", "No Profile")}]"
                    : (rp.IsAuthored ? " [Authored]" : "");
                opts.Add(new FloatMenuOption($"{r.DisplayName} ({r.DefName}){tag}", () =>
                {
                    selectedRaceDef = r.DefName;
                    selectedBodyType = ProfileDatabase.Races.TryGetValue(r.DefName, out var prof) && prof.AdultBodyTypes.Count > 0
                        ? prof.AdultBodyTypes[0]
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
                new(T("HACF_Tune_AllBodyTypes", "(All Body Types / Default Fallback)"), () =>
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

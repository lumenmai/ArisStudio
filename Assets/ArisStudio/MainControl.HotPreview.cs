using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio
{
    public partial class MainControl : MonoBehaviour
    {
        public void ApplyHotPreview(string scriptName, string rawContent, int targetLine,
            string userName = null, string userCallName = null)
        {
            ClearPendingDelayedCues();
            CancelScenarioLine();
            InvalidateScenarioStartup();
            hasReachedEndCommand = false;

            isPlaying = false;
            isWaitingL2dTimeline = false;
            isWaitingScenarioVideo = false;
            isSelecting = false;
            isBanner = false;
            isBannerClosing = false;
            autoAdvanceAt = null;
            autoSelectEnabled = true;
            optionShowScriptOnSelection = DefaultShowScriptOnSelection;
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;

            if (isAuto)
            {
                isAuto = false;
            }
            SyncAutoButtonUi(false);

            SetTextAreaVisibleImmediate(false);

            selectButton?.Initialize();
            if (label != null) label.gameObject.SetActive(false);
            if (banner != null)
            {
                banner.CloseBannerImmediate();
            }
            end?.Clear();
            subtitleOverlay?.Clear();
            textArea?.ResetScriptLanguage();
            textArea?.ResetScriptTextOverrides(isVideoExport: false);
            skipPopupTitle = string.Empty;
            skipPopupSummary = string.Empty;
            SetSessionPlayerNames(userName, userCallName);
            dialogueLog?.Clear();
            if (IsDialogueLogOpen)
            {
                dialogueLog?.Close();
            }
            CloseTransientPanels();
            ResetUiVisibility();

            sprFactory?.SprCommand("s hideD all");
            sprFactory?.ResetPreviewBindings();
            sprFactory?.SprCommand("spr autolayout off");
            imageFactory?.ResetPreviewBackground();
            imageFactory?.ImageCommand("cover clear");
            bgSprFactory?.HideAllForHotPreview();
            screenEffectFactory?.Initialize();
            cameraController?.Initialize();
            screenFilterEffect?.Initialize();
            bgFxFactory?.Initialize();
            transitionController?.Initialize();
            videoFactory?.ResetForHotPreview();
            soundFactory?.ResetBgmForReplay();
            soundFactory?.StopVoice();
            soundFactory?.SoundCommand("se stop");

            currentScriptName = scriptName ?? string.Empty;

            var normalizedContent = (rawContent ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var rawLines = normalizedContent.Split('\n');
            var processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
            localizedScriptFields = null;
            textsData = processed.ExpandedLines ?? Array.Empty<string>();
            var trackMap = Aris.Compiler.ScriptPreprocessorCore.AnimationTrackMap(textsData);
            if (sprFactory != null) sprFactory.AnimationTracks = trackMap;
            if (bgSprFactory != null) bgSprFactory.AnimationTracks = trackMap;
            textsLength = textsData.Length;
            scenarioLines = processed.ScenarioLines;
            disabledSelections.Clear();
            ScenarioScriptVersion++;
            totalSourceLines = rawLines.Length;
            expandedToSourceLine = processed.ExpandedToSourceLine ?? Array.Empty<int>();

            if (processed.Diagnostics != null && processed.Diagnostics.Count > 0)
            {
                foreach (var diagnostic in processed.Diagnostics)
                {
                    if (string.IsNullOrEmpty(diagnostic)) continue;
                    Debug.LogWarning(diagnostic);
                }
            }

            var newLoadsStarted = PreLoadIncremental(textsData, processed.ImplicitPreloadCommands, rawLines);

            if (textsLength == 0)
            {
                runLineNumber = 0;
                currentSourceLineNumber = targetLine > 0 ? targetLine : 0;
                return;
            }

            var clampedTargetLine = targetLine > 0 ? targetLine : 1;
            var jumpIdx = ResolveScenarioSourceLine(clampedTargetLine);
            if (jumpIdx < 0) jumpIdx = GetScenarioLine(textsLength - 1).Start;
            runLineNumber = jumpIdx;
            UpdateCurrentSourceLineNumber(jumpIdx, clampedTargetLine);

            hotPreviewCoroutine = StartCoroutine(
                ApplyHotPreviewCoroutine(scheduleSessionVersion, jumpIdx, clampedTargetLine, newLoadsStarted));
        }

        private IEnumerator ApplyHotPreviewCoroutine(
            int expectedSessionVersion,
            int jumpIdx,
            int fallbackLine,
            int newLoadsStarted)
        {
            if (newLoadsStarted > 0 || !AreAllPreloadedAssetsReady())
            {
                yield return WaitForPreloadedAssetsRoutine(expectedSessionVersion, 5.0f);
            }
            else
            {
                yield return null;
            }

            if (expectedSessionVersion != scheduleSessionVersion)
            {
                yield break;
            }

            hotPreviewCoroutine = null;

            if (textsData == null || textsLength == 0 || jumpIdx < 0 || jumpIdx >= textsLength)
            {
                yield break;
            }

            if (jumpIdx > 0)
            {
                ReplayStageStateBeforeLine(jumpIdx);
            }

            runLineNumber = jumpIdx;
            UpdateCurrentSourceLineNumber(jumpIdx, fallbackLine);
            ApplyDialogueDisplayMode();
            BeginScenarioLine(standalonePreview: true);
            ExecuteScenarioLineCommands(MaxCommandsPerFrame);
        }

        private bool knownReplayTime;

        private void ReplayStageStateBeforeLine(int exclusiveEndIndex)
        {
            CancelScenarioLine();
            if (exclusiveEndIndex < textsLength) exclusiveEndIndex = GetScenarioLine(exclusiveEndIndex).Start;
            if (textsData == null || exclusiveEndIndex <= 0)
            {
                return;
            }

            ResetScriptPlayerNames();

            // Persistent FX/filter commands are collected and replayed in source order after the main pass,
            // so `fx clear` / `filter clear` correctly cancel earlier `fx show` lines.
            var fxReplayCommands = new List<string>();
            var delayedOffsets = new List<(float remaining, string command, SprFactory.PortraitEntry entrance,
                bool timedSwitch, int order, string[] fields, int textBatch)>();
            int nextOrder = 0, textBatch = 0;
            void SortReplayCues()
            {
                // Delays started by Update run before older coroutines resuming
                // that frame. Commands registered together keep source order.
                delayedOffsets.Sort((a, b) => a.remaining != b.remaining
                    ? a.remaining.CompareTo(b.remaining) : a.textBatch != b.textBatch
                    ? b.textBatch.CompareTo(a.textBatch) : a.order.CompareTo(b.order));
            }
            var seReplay = soundFactory?.BeginSeReplay();
            void ReplaySound(string command, string[] tokens)
            {
                if (tokens.Length < 2) return;
                var verb = tokens[1].ToLowerInvariant();
                if (verb == "vol" || verb == "v") soundFactory?.SoundCommand(command);
                else seReplay?.Apply(tokens);
            }
            void AdvanceOffsets(float seconds)
            {
                seReplay?.Advance(seconds);
                soundFactory?.se?.AdvanceChannelVolumes(seconds);
                imageFactory?.AdvancePictures(seconds);
                imageFactory?.AdvanceTransforms(seconds);
                imageFactory?.AdvanceOpacity(seconds);
                textArea?.AdvanceBackgroundOpacity(seconds);
                sprFactory?.AdvancePreviewShakes(seconds);
            }
            bool IsVisualProperty(string command)
            {
                var parts = CommandTokenizer.SplitValues(command);
                if (parts.Length < 2) return false;
                var kind = ScenarioAdvanceRules.Keyword(command);
                var action = parts[1].ToLowerInvariant();
                if (action == "reset" && (kind == "cam" || kind == "camera" || kind == "bg")) return true;
                if (parts.Length < 3) return false;
                if ((kind == "bg" || kind == "cover") && (action == "offset" || action == "scale" ||
                    (kind == "bg" ? action == "scroll" : action == "move" || action == "pos"))) return true;
                return kind == "text" ? parts[1].Equals("bgAlpha", StringComparison.OrdinalIgnoreCase) :
                    (kind == "bg" || kind == "cover") && Aris.Compiler.ScriptPreprocessorCore.IsImageProperty(parts[1]);
            }
            var dialogueIndex = -1;
            var dialogueHidden = false;
            bool IsDialogueVisibility(string[] words)
            {
                if (words.Length < 2) return false;
                if (words[0].Equals("text", StringComparison.OrdinalIgnoreCase))
                    return words[1].Equals("hide", StringComparison.OrdinalIgnoreCase);
                if (!words[0].Equals("ui", StringComparison.OrdinalIgnoreCase)) return false;
                if (words.Length > 2 && !words[2].Equals("text", StringComparison.OrdinalIgnoreCase) &&
                    !words[2].Equals("all", StringComparison.OrdinalIgnoreCase)) return false;
                switch (words[1].ToLowerInvariant())
                {
                    case "hide": case "hided": case "show": case "showd": return true;
                    default: return false;
                }
            }
            void ReplayLocation(string command, string[] fields) =>
                label?.SetLabelText(command, fields != null && fields.Length > 0 ? fields[0] : null);
            bool ClearsLocation(string[] words) =>
                words.Length >= 2 && words[0].Equals("ui", StringComparison.OrdinalIgnoreCase) &&
                (words[1].Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 words[1].Equals("hided", StringComparison.OrdinalIgnoreCase)) &&
                (words.Length == 2 || words[2].Equals("all", StringComparison.OrdinalIgnoreCase));
            void ApplyDialogueVisibility(string[] words)
            {
                if (words[0].Equals("text", StringComparison.OrdinalIgnoreCase)) dialogueIndex = -1;
                else dialogueHidden = words[1].StartsWith("hide", StringComparison.OrdinalIgnoreCase);
            }
            void DispatchOffset(string command, SprFactory.PortraitEntry entrance)
            {
                var head = ScenarioAdvanceRules.Keyword(command);
                if (head == "text" || head == "ui")
                {
                    var words = CommandTokenizer.SplitValues(command);
                    if (IsDialogueVisibility(words))
                    {
                        ApplyDialogueVisibility(words);
                        return;
                    }
                }
                if (head == "se")
                {
                    ReplaySound(command, CommandTokenizer.SplitValues(command));
                    return;
                }
                if (IsVisualProperty(command))
                {
                    if (ScenarioAdvanceRules.Keyword(command) == "text") textArea?.TextCommand(command);
                    else if (ScenarioAdvanceRules.Keyword(command) == "cam" || ScenarioAdvanceRules.Keyword(command) == "camera")
                    {
                        cameraController?.CameraCommand(command);
                        cameraController?.SnapActiveTransitionsToEnd();
                    }
                    else imageFactory?.ImageCommand(command);
                    return;
                }
                // A cue that already fired belongs to the reconstructed state. Future
                // entrances keep their original show/slide animation and beat order.
                if (knownReplayTime && IsShortAction(PortraitCueVerb(command)))
                {
                    InterruptReplayFall(command);
                    return;
                }
                if (IsReplayablePortraitCue(command))
                {
                    ReplaySpriteCommand(command, CommandTokenizer.SplitValues(command),
                        ScenarioAdvanceRules.Keyword(command) == "spr", IsImplicitPortraitCommand(command), entrance, afterUpdate: true);
                    return;
                }
                if (ScenarioAdvanceRules.Keyword(command) == "pic") imageFactory?.RunPicture(command);
                else sprFactory?.SprCommand(IsImplicitPortraitCommand(command) ? "s " + command : command);
            }
            bool SchedulesLayout(string line)
            {
                if (!knownReplayTime || sprFactory == null) return false;
                if (sprFactory.IsTimedLayout(line)) return true;
                if (!sprFactory.AutoLayoutMoves) return false;
                var action = PortraitCueVerb(line);
                if (action == "show" || action == "showd" || action == "al" || action == "ar")
                    return SprFactory.SplitSpriteOperands(line).Length == (IsImplicitPortraitCommand(line) ? 2 : 3);
                return action == "hide" || action == "hided" || action == "dl" || action == "dr";
            }
            void AdvanceOffsetCues(float seconds, float elapsed, bool explicitWait)
            {
                float advanced = 0, locationStart = 0;
                float portraitElapsed = 0, movementElapsed = 0;
                float fallElapsed = 0, trackElapsed = 0;
                void AdvanceTracks(float to)
                {
                    if (!explicitWait || !(to > trackElapsed)) return;
                    sprFactory?.ReplayAnimationWait(to - trackElapsed);
                    trackElapsed = to;
                }
                void AdvanceMoves(float to)
                {
                    if (to <= movementElapsed || float.IsInfinity(to)) return;
                    if (replayCoordinateMoves.Count != 0 || (sprFactory != null && sprFactory.ReplayLayoutMoving))
                        sprFactory?.AdvancePreviewMoves(to - movementElapsed);
                    movementElapsed = to;
                }
                void AdvancePortraits(float to, bool beforeUpdate = false)
                {
                    if (knownReplayTime)
                    {
                        // Round the cumulative timestamp, not each gap between
                        // unrelated visual cues. Extra splits must not add ticks.
                        int rate = VideoExportController.ExportFrameRate;
                        float sample = rate > 0 ? (float)(Math.Round((double)to * rate) / rate) : to;
                        while (sprFactory != null && fallElapsed < sample)
                        {
                            var untilExit = sprFactory.NextLayoutDeparture(rate);
                            // A direct line can still interrupt on the boundary.
                            // A delayed cue runs after that frame's completion.
                            var remaining = sample - fallElapsed;
                            if (untilExit > remaining + 1e-6f ||
                                (beforeUpdate && untilExit >= remaining - 1e-6f)) break;
                            fallElapsed = Mathf.Min(sample, fallElapsed + untilExit);
                            // The completion callback runs after SprMove.Update.
                            // Only subsequent frames belong to the new layout.
                            var throughExit = Mathf.Min(seconds, fallElapsed + (rate > 0 ? 1f / rate : 0f));
                            AdvanceMoves(throughExit);
                            AdvanceTracks(throughExit);
                            sprFactory.AdvanceReplayFalls(untilExit);
                        }
                        if (sample > fallElapsed || !beforeUpdate)
                            sprFactory?.AdvanceReplayFalls(sample - fallElapsed, beforeUpdate);
                        fallElapsed = sample;
                    }
                    // Exported waits consume whole frames. Sample a redirected move at
                    // that same frame on replay, without retiming scale or brightness.
                    AdvanceMoves(to);
                    float propertyTime = Math.Min(elapsed, to);
                    if (propertyTime > portraitElapsed) sprFactory?.AdvancePortraitTweens(propertyTime - portraitElapsed);
                    portraitElapsed = propertyTime;
                }
                if (delayedOffsets.Count > 1) SortReplayCues();
                for (int pending = 0; pending < delayedOffsets.Count;)
                {
                    var cue = delayedOffsets[pending];
                    // Update can run the next line before a yielding delay resumes
                    // on this same frame. Keep the due switch alive until then.
                    if (cue.timedSwitch && !float.IsInfinity(seconds) &&
                        Math.Abs(cue.remaining - seconds) <= 1e-7f)
                    {
                        pending++;
                        continue;
                    }
                    // 0.3f - 0.1f can exceed 0.2f by one ULP. A due hide must precede
                    // the next explicit show. Keep unrelated cue deadlines unchanged.
                    if (cue.remaining > seconds && (cue.remaining - seconds > 1e-7f ||
                        !IsDialogueVisibility(CommandTokenizer.SplitValues(cue.command)) &&
                        !(VideoExportController.ExportFrameRate > 0 && IsCoordinateCue(cue.command)))) break;
                    delayedOffsets.RemoveAt(pending);
                    var dispatchTime = Math.Min(seconds, cue.remaining);
                    // Replacing the plate resets its tween. Do not split any
                    // other channel or consume the first tick on dispatch.
                    if (cue.timedSwitch && ScenarioAdvanceRules.Keyword(cue.command) == "text")
                    {
                        ReplayTextCommand(cue.command, CommandTokenizer.SplitValues(cue.command));
                        continue;
                    }
                    if (cue.timedSwitch && ScenarioAdvanceRules.Keyword(cue.command) == "ui")
                    {
                        label?.SnapActiveTransitionsToEnd();
                        continue;
                    }
                    if (ScenarioAdvanceRules.Keyword(cue.command) == "label")
                    {
                        ReplayLocation(cue.command, cue.fields);
                        locationStart = dispatchTime;
                        continue;
                    }
                    AdvanceOffsets(dispatchTime - advanced);
                    if (IsReplayablePortraitCue(cue.command) || cue.timedSwitch) AdvancePortraits(dispatchTime);
                    // A track that starts halfway through a wait must consume
                    // only the remainder. A cleared or hidden track stops here.
                    if (cue.timedSwitch || IsReplayablePortraitCue(cue.command))
                    {
                        // SkeletonAnimation.Update precedes positive delayed
                        // dispatch. The first frame after a jump supplies one
                        // Update too. Charge that tick to the preceding clip.
                        var rate = VideoExportController.ExportFrameRate;
                        var trackTime = cue.timedSwitch && rate > 0 ? dispatchTime + 1f / rate : dispatchTime;
                        AdvanceTracks(Math.Min(knownReplayTime ? seconds : elapsed, trackTime));
                        // Positive layout cues run after SprMove.Update. Charge
                        // that tick to the previous position, never to the new path.
                        if (SchedulesLayout(cue.command))
                            AdvanceMoves(Math.Min(seconds, dispatchTime + (rate > 0 ? 1f / rate : 0f)));
                    }
                    DispatchOffset(cue.command, cue.entrance);
                    advanced = dispatchTime;
                }
                if (knownReplayTime) label?.ReplayWait(seconds - locationStart);
                AdvanceOffsets(seconds - advanced);
                AdvancePortraits(seconds, beforeUpdate: true);
                AdvanceTracks(knownReplayTime ? seconds : elapsed);
                for (int i = 0; i < delayedOffsets.Count; i++)
                {
                    var cue = delayedOffsets[i];
                    var remaining = cue.remaining - seconds;
                    if (cue.timedSwitch)
                    {
                        var fps = VideoExportController.ExportFrameRate;
                        remaining = fps > 0 ? (float)(Math.Round((double)remaining * fps) / fps) :
                            remaining <= 1e-7f ? 0f : remaining;
                    }
                    cue.remaining = remaining;
                    delayedOffsets[i] = cue;
                }
            }
            string pendingL2dTalk = null;
            bgFxFactory?.Initialize();

            var limit = Math.Min(exclusiveEndIndex, textsData.Length);
            var replayIndices = compiledScript != null && compiledScript.Instructions.Count == textsData.Length
                ? compiledScript.ComputeReplayPathBefore(limit)
                : null;
            var stepCount = replayIndices != null ? replayIndices.Count : limit;
            var targetRow = limit < textsLength ? GetScenarioLine(limit) : default;
            var resumeMotion = limit < textsLength && KeepsDialogueDuringMotion(targetRow);
            var replayDialogue = resumeMotion || limit < textsLength &&
                (targetRow.Owner == ScenarioAdvanceOwner.Selection || compiledScript?.Instructions[limit].Opcode == "end");
            replayCoordinateMoves.Clear();
            imageFactory?.BeginTransformReplay();
            try
            {
                var rows = new List<ScenarioLineInfo>();
                var visitedRows = new HashSet<int>();
                for (var step = 0; step < stepCount; step++)
                {
                    var index = replayIndices != null ? replayIndices[step] : step;
                    if (index < 0 || index >= limit) continue;
                    var row = GetScenarioLine(index);
                    if (visitedRows.Add(row.Start)) rows.Add(row);
                }
                // Unknown dwell times used to replay these switches at their
                // source line. Only schedule deadlines we can place on the
                // actual replay path, never on skipped branches.
                var windows = new double[rows.Count];
                var known = double.PositiveInfinity;
                for (int i = rows.Count - 1; i >= 0; --i)
                {
                    var history = rows[i];
                    if (history.Owner == ScenarioAdvanceOwner.Wait)
                        known += ScenarioAdvanceRules.ReplayWaitSeconds(history.WaitSeconds, VideoExportController.ExportFrameRate);
                    else if (history.Owner != ScenarioAdvanceOwner.Immediate) known = 0;
                    windows[i] = known;
                }
                for (int rowIndex = 0; rowIndex < rows.Count; ++rowIndex)
                {
                    var row = rows[rowIndex];
                    // A click between this record and the target has no known
                    // duration. Keep the legacy departure / final-pose rule there.
                    knownReplayTime = double.IsPositiveInfinity(windows[rowIndex]);
                    if (sprFactory != null) sprFactory.ReplayingKnownTime = knownReplayTime;
                    int[] order = null;
                    PrepareBackgroundRecord(row);
                    if (resumeMotion && row.Transition is ScenarioTransitionTiming transition &&
                        (TransitionController.IsBackgroundOverlap(transition.CoverType) ||
                         TransitionController.IsBackgroundOverlap(transition.RevealType)))
                        dialogueIndex = -1;
                    var portraits = sprFactory?.PlanPortraitEntries(textsData, row, out order);
                    if (row.Transition.HasValue) { imageFactory?.FinishBackgroundFade(); imageFactory?.FinishOpacity(); textArea?.AdvanceBackgroundOpacity(float.PositiveInfinity); sprFactory?.AdvancePreviewShakes(float.PositiveInfinity); sprFactory?.AdvancePortraitTweens(float.PositiveInfinity); soundFactory?.se?.AdvanceChannelVolumes(float.PositiveInfinity); }
                    var hasDoneSubtitle = false;
                    var phaseCommands = row.Transition.HasValue ? 1 : 0;
                    for (var cursor = row.Start + phaseCommands; cursor < row.End - phaseCommands && cursor < limit; cursor++)
                    {
                        var i = order?[cursor - row.Start] ?? cursor;
                        var trimmed = textsData[i].Trim();
                        if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                        if (trimmed.StartsWith("=", StringComparison.Ordinal))
                        {
                            pendingL2dTalk = null;
                            continue;
                        }
                        var tokens = CommandTokenizer.SplitValues(trimmed);
                        if (tokens.Length == 0) continue;
                        try
                        {
                            hasDoneSubtitle |= Aris.Compiler.ScriptPreprocessorCore.SubtitleAdvance(trimmed) == "done";
                            string leaf = null;
                            if (ScenarioAdvanceRules.IsDelayed(trimmed) && ScenarioAdvanceRules.TryGetDelayedLeaf(trimmed, out var innerLeaf))
                                leaf = innerLeaf;
                            if (knownReplayTime && leaf != null && ScenarioAdvanceRules.Keyword(leaf) == "beat" &&
                                sprFactory != null && sprFactory.HasLoadedSpr("beat"))
                            {
                                // In a delayed leaf the loaded name beat is a valid
                                // shorthand. Structural beat: remains a record marker.
                                var explicitLine = "s " + leaf;
                                var action = PortraitCueVerb(explicitLine);
                                if (IsFallVerb(action) || IsShortAction(action) || action == "idle" || action == "empty")
                                    leaf = explicitLine;
                            }
                            var location = knownReplayTime && ScenarioAdvanceRules.Keyword(leaf ?? trimmed) == "label";
                            var locationFields = location && localizedScriptFields != null && i < localizedScriptFields.Length
                                ? localizedScriptFields[i] : null;
                            if (location && leaf == null)
                            {
                                ReplayLocation(trimmed, locationFields);
                                continue;
                            }
                            if (knownReplayTime && ClearsLocation(tokens)) label?.SnapActiveTransitionsToEnd();
                            var clearPlate = knownReplayTime && leaf != null && ScenarioAdvanceRules.Keyword(leaf) == "ui" &&
                                ClearsLocation(CommandTokenizer.SplitValues(leaf));
                            var verb = leaf == null ? null : PortraitCueVerb(leaf);
                            var timedFall = knownReplayTime && IsFallVerb(verb);
                            var timedText = knownReplayTime && leaf != null && IsTimedTextSetting(leaf);
                            var timedSwitch = timedText || location || timedFall || knownReplayTime && (leaf != null && sprFactory != null && sprFactory.IsTimedLayout(leaf) ||
                                IsShortAction(verb) || verb == "state" ||
                                (verb == "z" && IsValidPortraitLayer(leaf)) ||
                                verb == "show" || verb == "showd" || verb == "hide" || verb == "hided") ||
                                verb != null && IsTimedPortraitSwitch(leaf, verb);
                            if (leaf != null &&
                                (ScenarioAdvanceRules.Keyword(leaf) == "pic" || ScenarioAdvanceRules.Keyword(leaf) == "se" || IsVisualProperty(leaf) ||
                                 clearPlate || timedSwitch || IsPortraitShake(leaf) || IsReplayablePortraitCue(leaf) ||
                                 (resumeMotion && IsDialogueVisibility(CommandTokenizer.SplitValues(leaf)))))
                            {
                                bool entering = IsDelayedEntrance(leaf);
                                var entrance = timedFall || entering ? portraits?[i - row.Start] : null;
                                float delay = 0;
                                long ticks = 0;
                                var fps = VideoExportController.ExportFrameRate;
                                var inner = trimmed;
                                while (ScenarioAdvanceRules.IsDelayed(inner) &&
                                       ScenarioAdvanceRules.TryReadDelay(inner, out var duration, out inner))
                                {
                                    // Positive delayed shakes resume after Update. Their first rendered
                                    // offset therefore lands one frame after the delay coroutine resumes.
                                    if ((timedSwitch || clearPlate) && fps > 0)
                                        ticks += ScenarioAdvanceRules.ReplayDelayFrames(duration, fps);
                                    if (!timedSwitch || fps <= 0)
                                        delay += fps > 0 && duration > 0 && (IsShakeCommand(leaf) || IsReplayablePortraitCue(leaf))
                                            ? ScenarioAdvanceRules.ReplayWaitSeconds(duration, fps) : duration;
                                }
                                if (clearPlate)
                                {
                                    // The plate follows the frame clock even when jumping
                                    // to dialogue. Leave menu and text on their old path.
                                    var at = fps > 0 ? (float)((double)ticks / fps) : delay;
                                    if (at <= 0) label?.SnapActiveTransitionsToEnd();
                                    else delayedOffsets.Add((at, leaf, null, true, nextOrder++, null, 0));
                                    if (!resumeMotion) continue;
                                }
                                if (timedSwitch && fps > 0) delay = (float)((double)ticks / fps);
                                // Delayed coordinate changes also run after SprMove.Update. Their
                                // sampled start therefore includes the dispatch frame.
                                if (delay > 0 && VideoExportController.ExportFrameRate > 0 &&
                                    (IsShakeCommand(leaf) || IsCoordinateCue(leaf)))
                                    delay += 1f / VideoExportController.ExportFrameRate;
                                if (location && delay <= 0)
                                {
                                    ReplayLocation(leaf, locationFields);
                                    continue;
                                }
                                if (timedSwitch && (delay > windows[rowIndex] + 1e-7 || delay <= 0))
                                {
                                    ReplayStageStateLine(trimmed, tokens, fxReplayCommands, ref pendingL2dTalk, portraits?[i - row.Start]);
                                    continue;
                                }
                                if (delay <= 0) DispatchOffset(leaf, entrance);
                                else
                                {
                                    delayedOffsets.Add((delay, leaf, entrance, timedSwitch, nextOrder++, locationFields,
                                        timedText ? textBatch : 0));
                                }
                                continue;
                            }
                            if (tokens[0].Equals("se", StringComparison.OrdinalIgnoreCase))
                            {
                                ReplaySound(trimmed, tokens);
                                continue;
                            }
                            if (tokens.Length >= 2 && tokens[0].Equals("video", StringComparison.OrdinalIgnoreCase) &&
                                tokens[1].Equals("play", StringComparison.OrdinalIgnoreCase)) seReplay?.Apply(new[] { "se", "stop" });
                            ReplayStageStateLine(trimmed, tokens, fxReplayCommands, ref pendingL2dTalk, portraits?[i - row.Start]);
                            if (replayDialogue)
                            {
                                switch (tokens[0].ToLowerInvariant())
                                {
                                    case "t": case "txt": case "tc": case "th":
                                        dialogueIndex = i;
                                        dialogueHidden = false;
                                        break;
                                    case "st": case "stm": case "str":
                                        // Clearing or fading subtitle slots does not hide boxed dialogue.
                                        if (resumeMotion && tokens.Length > 1 && (tokens[1].Equals("clear", StringComparison.OrdinalIgnoreCase) ||
                                            tokens[1].Equals("fadeout", StringComparison.OrdinalIgnoreCase)) &&
                                            !CommandTokenizer.Tokenize(trimmed)[1].IsQuoted) break;
                                        dialogueIndex = -1;
                                        break;
                                    case "banner": case "banner2": case "nextepisode":
                                    case "end" when tokens.Length > 1 && !tokens[1].Equals("clear", StringComparison.OrdinalIgnoreCase):
                                        dialogueIndex = -1;
                                        break;
                                    case "button" when !Aris.Compiler.ScriptPreprocessorCore.SelectionShowsScript(trimmed, optionShowScriptOnSelection):
                                    case "buttons" when !Aris.Compiler.ScriptPreprocessorCore.SelectionShowsScript(trimmed, optionShowScriptOnSelection):
                                        dialogueIndex = -1;
                                        break;
                                    case "text": case "ui":
                                        if (IsDialogueVisibility(tokens)) ApplyDialogueVisibility(tokens);
                                        break;
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning($"{FormatSourceLinePrefix(i)}ReplayStageStateBeforeLine error for '{trimmed}': {e.Message}");
                        }
                    }
                    if (row.Owner == ScenarioAdvanceOwner.Immediate) continue;
                    // A completed subtitle has a known duration, unlike a user click.
                    var done = (row.Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0 &&
                        row.Owner == ScenarioAdvanceOwner.Text && subtitleOverlay != null && hasDoneSubtitle;
                    var elapsed = row.Owner == ScenarioAdvanceOwner.Wait ? row.WaitSeconds :
                        done ? subtitleOverlay.BlockingDuration() : float.PositiveInfinity;
                    AdvanceOffsetCues(float.IsInfinity(elapsed) ? elapsed :
                        ScenarioAdvanceRules.ReplayWaitSeconds(elapsed, VideoExportController.ExportFrameRate), elapsed,
                        row.Owner == ScenarioAdvanceOwner.Wait);
                    if (elapsed > 0) textBatch++;
                    if (done) subtitleOverlay.CompleteTyping(blockingOnly: true);
                    if (float.IsInfinity(elapsed))
                    {
                        imageFactory?.FinishBackgroundFade();
                        imageFactory?.FinishOpacity();
                        subtitleOverlay?.CompleteTyping();
                        FinishReplayCoordinateMoves();
                    }
                    else
                    {
                        imageFactory?.ReplayBackgroundWait(elapsed);
                        subtitleOverlay?.ReplayWait(elapsed);
                    }
                }
            }
            finally
            {
                sprFactory?.EndAnimationReplay();
                finishReplayFalls = knownReplayTime;
                knownReplayTime = false;
                imageFactory?.EndTransformReplay();
            }
            seReplay?.Restore();

            if (imageFactory != null && imageFactory.HasBackgroundFade)
                ResolveBackgroundFadeAtStart(limit);

            ApplyDialogueDisplayMode();

            // Retain temporary hides across a jump so a later ui show can reveal the same text.
            if (dialogueIndex >= 0 && (!dialogueHidden || resumeMotion) && textArea != null)
            {
                var fields = localizedScriptFields != null && dialogueIndex < localizedScriptFields.Length
                    ? localizedScriptFields[dialogueIndex] : null;
                if (TrySplitDialogueTokens(textsData[dialogueIndex], fields, out var dialogue))
                {
                    RestoreTextAreaCanvasGroupForDialogue();
                    textArea.SetText(dialogue[1], dialogue[3], dialogue[5], addToLog: false);
                    textArea.PlayAllText();
                    if (dialogueHidden) ApplyUiHide("text", immediate: true);
                }
            }

            if (delayedOffsets.Count > 1) SortReplayCues();
            foreach (var cue in delayedOffsets)
            {
                var fps = VideoExportController.ExportFrameRate;
                if (cue.timedSwitch)
                {
                    ResumeTimedSwitch(cue.command, cue.remaining, fps, cue.entrance, cue.fields,
                        cue.textBatch < textBatch && ScenarioAdvanceRules.Keyword(cue.command) == "text");
                    continue;
                }
                // Live scheduling will supply the post-Update frame itself.
                bool coordinate = fps > 0 && IsCoordinateCue(cue.command);
                var remaining = fps > 0 && (IsShakeCommand(cue.command) || coordinate)
                    ? Mathf.Max(0, cue.remaining - 1f / fps) : cue.remaining;
                if (coordinate && remaining <= 1e-7f)
                {
                    // The target line still runs before this frame's delayed movement.
                    pendingDelayedCues.Add(new PendingDelayedCue { SubCommand = cue.command, LinePrefix = string.Empty,
                        Portrait = cue.entrance, AfterReplayUpdate = true });
                    continue;
                }
                HandleDelayedCommand("at " + remaining.ToString("R", CultureInfo.InvariantCulture) + " " + cue.command,
                    string.Empty, cue.entrance, null, plateScheduled: finishReplayFalls &&
                        ScenarioAdvanceRules.Keyword(cue.command) == "ui" && ClearsLocation(CommandTokenizer.SplitValues(cue.command)));
            }
            ReplayFxCommands(fxReplayCommands);

            if (!string.IsNullOrEmpty(pendingL2dTalk))
            {
                bgSprFactory?.BgSprCommand(pendingL2dTalk);
                voiceTriggeredInCurrentBeat = true;
            }
        }

        // A target can point at a label or at any command in a beat. Only look
        // ahead while this fade can still be interrupted by a static change.
        private void ResolveBackgroundFadeAtStart(int start)
        {
            var waitsBeforeChange = false;
            if (compiledScript?.Instructions.Count == textsLength)
            {
                for (var i = start; i < textsLength;)
                {
                    var row = GetScenarioLine(i);
                    if (row.Transition.HasValue) break;
                    for (; i < row.End; i++)
                    {
                        var command = compiledScript.Instructions[i];
                        if (command.Opcode != "bg" || command.Args.Length == 0) continue;
                        switch (command.Args[0].ToLowerInvariant())
                        {
                            case "alpha": case "hl": return;
                            case "change":
                                // A later wait runs normally from the restored timer.
                                // An immediate change must not pick up a startup frame.
                                if (!waitsBeforeChange) imageFactory.FreezeBackgroundFade();
                                return;
                            case "show": case "hide": case "showd": case "hided":
                            case "set": case "fade": case "crossfade": case "reveal":
                                imageFactory.FinishBackgroundFade();
                                return;
                        }
                    }
                    if (row.Owner == ScenarioAdvanceOwner.Wait) waitsBeforeChange = true;
                    else if (row.Owner != ScenarioAdvanceOwner.Immediate) break;
                }
            }
            imageFactory.FinishBackgroundFade();
        }

        // Replays one already-tokenized source line onto the persistent stage state.
        private void ReplayStageStateLine(
            string trimmed,
            string[] tokens,
            List<string> fxReplayCommands,
            ref string pendingL2dTalk,
            SprFactory.PortraitEntry portrait)
        {
            if (TryExtractZmcAnchor(tokens[0], out _))
            {
                HandleZmcCommand(trimmed, forceInstant: true);
                return;
            }

            var cmd = tokens[0].ToLowerInvariant();
            switch (cmd)
            {
                case "pic": imageFactory?.RunPicture(trimmed); break;
                case "bg":
                    ReplayBgCommand(trimmed, tokens);
                    break;

                case "spinebg":
                    bgSprFactory?.SpineBgCommand(trimmed);
                    break;

                case "cover":
                    if (tokens.Length >= 2 && (tokens[1].Equals("offset", StringComparison.OrdinalIgnoreCase) ||
                        tokens[1].Equals("move", StringComparison.OrdinalIgnoreCase) ||
                        tokens[1].Equals("scale", StringComparison.OrdinalIgnoreCase) ||
                        (tokens.Length >= 4 && Aris.Compiler.ScriptPreprocessorCore.IsImageProperty(tokens[1])))) imageFactory?.ImageCommand(trimmed);
                    else ReplayCoverCommand(tokens);
                    break;

                case "bgs":
                case "l2d":
                {
                    var l2dVerb = tokens.Length >= 2 ? tokens[1].ToLowerInvariant() : string.Empty;
                    // A later track operation must see the talk entries first.
                    if (pendingL2dTalk != null && (l2dVerb == "anim" || l2dVerb == "state" ||
                        l2dVerb == "trackclear" || l2dVerb == "cleartrack" || l2dVerb == "pat"))
                    {
                        bgSprFactory?.BgSprCommand(pendingL2dTalk);
                        pendingL2dTalk = null;
                        voiceTriggeredInCurrentBeat = true;
                    }
                    if (l2dVerb == "talk" || l2dVerb == "act")
                    {
                        pendingL2dTalk = trimmed;
                    }
                    else if (l2dVerb == "wait" || l2dVerb == "hide" || l2dVerb == "clear" ||
                             l2dVerb == "idle" || l2dVerb == "show" || l2dVerb == "start" ||
                             l2dVerb == "pat" || l2dVerb == "anim" || l2dVerb == "state" ||
                             l2dVerb == "act")
                    {
                        pendingL2dTalk = null;
                    }
                    ReplayL2dCommand(trimmed, tokens);
                    break;
                }

                case "bgm":
                    ReplayBgmCommand(trimmed, tokens);
                    break;

                case "amb":
                case "ambience":
                    ReplayAmbienceCommand(tokens);
                    break;

                case "option":
                    HandleOptionCommand(tokens, logToConsole: false);
                    break;

                case "auto":
                    if (tokens.Length >= 3 && tokens[1].Equals("select", StringComparison.OrdinalIgnoreCase))
                    {
                        var flag = tokens[2].ToLowerInvariant();
                        if (flag == "on" || flag == "true") autoSelectEnabled = true;
                        else if (flag == "off" || flag == "false") autoSelectEnabled = false;
                    }
                    break;

                case "spr":
                    ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: true, isImplicitSCommand: false, portrait);
                    break;

                case "s":
                    ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: false, portrait);
                    break;

                case "text":
                    ReplayTextCommand(trimmed, tokens);
                    break;

                case "txt":
                case "t":
                case "tc":
                    ClearSubtitleIfNotFadingOut();
                    pendingL2dTalk = null;
                    break;

                case "th":
                    ClearSubtitleIfNotFadingOut();
                    if (tokens.Length > 1)
                    {
                        sprFactory?.TextWithHl(tokens[1]);
                    }
                    pendingL2dTalk = null;
                    break;

                case "end":
                    subtitleOverlay?.Clear();
                    if (tokens.Length > 1 && (tokens[1].Equals("finish", StringComparison.OrdinalIgnoreCase) ||
                        tokens[1].Equals("continue", StringComparison.OrdinalIgnoreCase)) &&
                        !CommandTokenizer.Tokenize(trimmed).Exists(t => !t.IsQuoted && t.Value.Equals("keepbgm", StringComparison.OrdinalIgnoreCase)))
                        soundFactory?.SoundCommand("bgm stop");
                    pendingL2dTalk = null;
                    break;
                case "st": case "stm": case "str":
                    HandleSubtitleCommand(trimmed, tokens[0].ToLowerInvariant() == "stm" ? TextAnchor.MiddleCenter :
                        tokens[0].ToLowerInvariant() == "str" ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft, replay: true);
                    pendingL2dTalk = null;
                    break;
                case "wait":
                    if (tokens.Length > 1 && float.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                        seconds > 0 && !float.IsInfinity(seconds))
                    {
                        // Actor tracks are advanced at dispatch boundaries above.
                        // Independent Spine backgrounds retain their own clock.
                        bgSprFactory?.ReplayAnimationWait(seconds);
                    }
                    pendingL2dTalk = null;
                    break;
                case "script" when ScenarioAdvanceRules.IsScriptSwitch(trimmed):
                case "changetxt":
                case "jump":
                    pendingL2dTalk = null;
                    break;
                case "button":
                case "buttons":
                case "banner":
                case "banner2":
                case "nextepisode":
                    subtitleOverlay?.Clear();
                    pendingL2dTalk = null;
                    break;

                case "user":
                    HandleUserCommand(trimmed);
                    break;

                case "curtain":
                    screenEffectFactory?.ScreenEffectCommand(trimmed);
                    screenEffectFactory?.curtain?.SnapActiveTransitionsToEnd();
                    break;

                case "smoke":
                case "dust":
                case "snow":
                case "rain":
                    if (tokens.Length >= 2 &&
                        (tokens[1].Equals("show", StringComparison.OrdinalIgnoreCase) ||
                         tokens[1].Equals("hide", StringComparison.OrdinalIgnoreCase)))
                    {
                        screenEffectFactory?.ScreenEffectCommand(trimmed);
                    }
                    break;

                case "speedline":
                    if (tokens.Length >= 2 &&
                        (tokens[1].Equals("show", StringComparison.OrdinalIgnoreCase) ||
                         tokens[1].Equals("hide", StringComparison.OrdinalIgnoreCase)))
                    {
                        screenEffectFactory?.ScreenEffectCommand(trimmed);
                    }
                    break;

                case "screen":
                    if (tokens.Length >= 2)
                    {
                        var sub = tokens[1].ToLowerInvariant();
                        if (sub == "smoke" || sub == "dust" || sub == "snow" || sub == "rain")
                        {
                            if (tokens.Length >= 3 &&
                                (tokens[2].Equals("show", StringComparison.OrdinalIgnoreCase) ||
                                 tokens[2].Equals("hide", StringComparison.OrdinalIgnoreCase)))
                            {
                                screenEffectFactory?.ScreenEffectCommand(trimmed);
                            }
                        }
                        else if (sub == "speedline")
                        {
                            if (tokens.Length >= 3 &&
                                (tokens[2].Equals("show", StringComparison.OrdinalIgnoreCase) ||
                                 tokens[2].Equals("hide", StringComparison.OrdinalIgnoreCase)))
                            {
                                screenEffectFactory?.ScreenEffectCommand(trimmed);
                            }
                        }
                    }
                    break;

                case "cam":
                case "camera":
                    if (tokens.Length >= 2 && !tokens[1].Equals("shake", StringComparison.OrdinalIgnoreCase))
                    {
                        cameraController?.CameraCommand(trimmed);
                        cameraController?.SnapActiveTransitionsToEnd();
                    }
                    break;

                case "load":
                case "char":
                case "target":
                case "bookmark":
                case "loop":
                case "label":
                case "voice":
                case "transition":
                case "trans":
                case "ui":
                    break;

                case "video":
                    if (tokens.Length >= 2)
                    {
                        var videoVerb = tokens[1].ToLowerInvariant();
                        if (videoVerb == "play")
                        {
                            StopAudioForScenarioVideo();
                            pendingL2dTalk = null;
                        }
                        else if (videoVerb == "v" || videoVerb == "vol")
                        {
                            videoFactory?.VideoCommand(trimmed);
                        }
                    }
                    break;

                case "timeline":
                case "timelinens":
                case "touch":
                case "question":
                    break;

                case "at":
                case "delay":
                    if (ScenarioAdvanceRules.TryGetDelayedLeaf(trimmed, out var subCommand) &&
                        !ScenarioAdvanceRules.IsForbiddenDelayedCommand(subCommand))
                    {
                        var subTokens = CommandTokenizer.SplitValues(subCommand);
                        if (subTokens.Length > 0)
                            ReplayStageStateLine(subCommand, subTokens, fxReplayCommands, ref pendingL2dTalk, portrait);
                    }
                    break;

                case "fx":
                case "bgfx":
                case "filter":
                    // Collected in source order so `fx show wave` / `filter ...` and their
                    // later clears cancel each other exactly as they would during live playback.
                    fxReplayCommands.Add(trimmed);
                    break;

                default:
                    if (tokens.Length >= 2)
                    {
                        ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: true, portrait);
                    }
                    break;
            }
        }

        private void ReplayFxCommands(List<string> fxCommands)
        {
            if (fxCommands == null || fxCommands.Count == 0) return;

            // Any wave/tvnoise left over from an earlier live playback is cleared here; the replayed
            // fx show lines below re-assert exactly the state that was active before the target line.
            screenFilterEffect?.FilterCommand("filter clear 0");

            foreach (var raw in fxCommands)
            {
                var tokens = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 2) continue;

                var cmd = tokens[0].ToLowerInvariant();
                if (cmd == "filter")
                {
                    ReplayFilterCommand(raw, tokens);
                    continue;
                }

                var action = tokens[1].ToLowerInvariant();
                if (action == "show" && tokens.Length >= 3)
                {
                    var key = tokens[2].Trim().ToLowerInvariant();
                    // One-shot presets are skipped on replay; only persistent FX state is rebuilt.
                    if (key.StartsWith("ui_fx_", StringComparison.Ordinal)) key = key.Substring(6);
                    if (key.StartsWith("bg_", StringComparison.Ordinal)) key = key.Substring(3);
                    if (key == "waveshort" || key == "waveshort_f" || key == "flash" || key == "flash_sound") continue;
                }

                bgFxFactory?.FxCommand(raw);
            }
        }

        private void ReplayBgCommand(string trimmed, string[] tokens)
        {
            if (tokens.Length < 2) return;
            var bgAction = tokens[1].ToLowerInvariant();
            if (Aris.Compiler.ScriptPreprocessorCore.IsImageProperty(bgAction)) { imageFactory?.ImageCommand(trimmed); return; }
            if (bgAction == "spine")
            {
                bgSprFactory?.SpineBgCommand(trimmed);
                return;
            }

            if (bgAction == "set" || bgAction == "reveal" || bgAction == "fade" || bgAction == "crossfade" || bgAction == "change")
            {
                if (tokens.Length >= 3)
                {
                    bgSprFactory?.HideActiveAllL2d();
                    if (bgAction == "reveal" || bgAction == "change")
                    {
                        imageFactory?.ImageCommand($"bg {bgAction} `{tokens[2]}`");
                        return;
                    }
                    // A completed switch owns a fresh layer. Only change inherits the prior tint.
                    imageFactory?.ImageCommand($"bg set {CommandTokenizer.TargetToken(tokens[2])}");
                }
            }
            else if (bgAction == "show" || bgAction == "showd")
            {
                bgSprFactory?.HideActiveAllL2d();
                imageFactory?.ImageCommand(bgAction == "show" ? "bg show" : "bg showD");
            }
            else if (bgAction == "hide" || bgAction == "hided")
            {
                bgSprFactory?.HideActiveAllL2d();
                imageFactory?.ImageCommand(bgAction == "hide" ? "bg hide" : "bg hideD");
            }
            else if (bgAction == "scale" || bgAction == "offset" || bgAction == "scroll" || bgAction == "reset")
            {
                imageFactory?.ImageCommand(trimmed);
            }
        }

        private void ReplayCoverCommand(string[] tokens)
        {
            if (tokens.Length < 2) return;
            var coverAction = tokens[1].ToLowerInvariant();
            // Quote only the reconstructed target. Test numeric overloads on the
            // original values just like ImageFactory does during playback.
            var target = tokens.Length > 2 ? CommandTokenizer.TargetToken(tokens[2]) : "";
            var tail = tokens.Length > 3 ? " " + string.Join(" ", tokens, 3, tokens.Length - 3) : "";
            switch (coverAction)
            {
                case "set":
                case "setd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand(tokens.Length >= 4 ? $"cover set {target} 0" : $"cover setD {target}");
                    }
                    break;
                case "add":
                case "addd":
                    if (tokens.Length >= 3) imageFactory?.ImageCommand($"cover addD {target}{tail}");
                    break;
                case "show":
                case "showd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand($"cover showD {target}{tail}");
                    }
                    else
                    {
                        imageFactory?.ImageCommand("cover showD");
                    }
                    break;
                case "hide":
                case "hided":
                    imageFactory?.ImageCommand(tokens.Length >= 3 ? $"cover hideD {target}" : "cover hideD");
                    break;
                case "pos":
                    if (tokens.Length >= 4)
                    {
                        var args = tokens.Length >= 5 && !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                            ? $"{target} {tokens[3]} {tokens[4]} 0"
                            : $"{target} {tokens[3]} 0";
                        imageFactory?.ImageCommand($"cover pos {args}");
                    }
                    break;
                case "clear":
                    imageFactory?.ImageCommand("cover clear");
                    break;
            }
        }

        private void ReplayFilterCommand(string raw, string[] tokens)
        {
            if (tokens.Length < 2 || screenFilterEffect == null) return;
            var sub = tokens[1].ToLowerInvariant();
            if (sub == "flash" || sub == "waveshort") return;

            screenFilterEffect.FilterCommand(raw);
            screenFilterEffect.SnapActiveTransitionsToEnd();
        }

        private void ReplayL2dCommand(string trimmed, string[] tokens)
        {
            if (tokens.Length < 2) return;
            var l2dVerb = tokens[1].ToLowerInvariant();
            if (l2dVerb == "wait")
            {
                // Pre-target l2d wait implies the intro timeline already settled before the target line.
                bgSprFactory?.SkipActiveTimeline();
                return;
            }

            if (l2dVerb == "talk" || l2dVerb == "act")
            {
                return;
            }

            if (l2dVerb == "pat")
            {
                bgSprFactory?.BgSprCommand(trimmed);
                return;
            }

            if (l2dVerb == "show" || l2dVerb == "start")
            {
                bgSprFactory?.BgSprCommand(trimmed);
                if (!HasL2dBgPresetToken(tokens) && bgSprFactory != null && bgSprFactory.HasActiveL2d())
                {
                    sprFactory?.SprCommand("s hideD all");
                }
                return;
            }

            if (l2dVerb == "hide" || l2dVerb == "clear" ||
                l2dVerb == "anim" || l2dVerb == "state" ||
                l2dVerb == "trackclear" || l2dVerb == "cleartrack" ||
                l2dVerb == "skin" || l2dVerb == "move" ||
                l2dVerb == "scale" || l2dVerb == "idle" ||
                l2dVerb == "bind" || l2dVerb == "unbind" ||
                l2dVerb == "autobgm" || l2dVerb == "autovoice" ||
                l2dVerb == "bindvoice" || l2dVerb == "unbindvoice")
            {
                bgSprFactory?.BgSprCommand(trimmed);
            }
        }

        private void ReplayBgmCommand(string original, string[] tokens)
        {
            if (tokens.Length < 2 || soundFactory == null) return;
            var bgmAction = tokens[1].ToLowerInvariant();
            switch (bgmAction)
            {
                case "set":
                case "crossfade":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.ReplayScenarioBgm(tokens[2]);
                    }
                    break;

                case "duck":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand(string.Join(" ", tokens));
                    }
                    break;

                case "play":
                    soundFactory.SoundCommand("bgm play");
                    break;

                case "stop":
                    soundFactory.SoundCommand("bgm stop");
                    break;

                case "loop":
                case "once":
                    var replay = tokens.Length > 2
                        ? $"bgm {bgmAction} {string.Join(" ", tokens, 2, tokens.Length - 2)}"
                        : $"bgm {bgmAction}";
                    // Joining decoded tokens can turn "A full" or A "full" into A full.
                    // Let the same raw command as live playback decide any such candidate.
                    soundFactory.SoundCommand(bgmAction == "loop" && Aris.Compiler.ScriptPreprocessorCore.HasLiteralFullSuffix(replay)
                        ? original : replay);
                    break;

                case "v":
                case "vol":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand($"bgm {bgmAction} {tokens[2]}");
                    }
                    break;

                case "fade":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand($"bgm fade {tokens[2]} 0");
                    }
                    break;

                case "pause":
                    soundFactory.SoundCommand("bgm pause");
                    break;

                case "down":
                    soundFactory.SoundCommand("bgm stop");
                    break;

                default:
                    soundFactory.SoundCommand($"bgm set {tokens[1]}");
                    soundFactory.SoundCommand("bgm play");
                    break;
            }
        }

        private void ReplayAmbienceCommand(string[] tokens)
        {
            if (tokens == null || tokens.Length < 2 || soundFactory == null) return;
            var action = tokens[1].ToLowerInvariant();
            switch (action)
            {
                case "play":
                case "set":
                case "crossfade":
                    if (tokens.Length >= 3)
                    {
                        var volPart = tokens.Length >= 5 ? $" {tokens[4]}" : string.Empty;
                        soundFactory.AmbienceCommand($"amb play {tokens[2]} 0{volPart}");
                    }
                    break;

                case "stop":
                    soundFactory.AmbienceCommand("amb stop 0");
                    break;

                case "pause":
                case "resume":
                    soundFactory.AmbienceCommand($"amb {action}");
                    break;

                case "fade":
                case "v":
                case "vol":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.AmbienceCommand($"amb vol {tokens[2]} 0");
                    }
                    break;
            }
        }

        // Immediate commands can cancel a tween before its first tick (e.g. x after movexy).
        private readonly HashSet<string> replayCoordinateMoves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void FinishReplayCoordinateMoves()
        {
            foreach (var id in replayCoordinateMoves) sprFactory.SnapPreviewMove(id);
            replayCoordinateMoves.Clear();
        }

        private static bool IsImplicitPortraitCommand(string line) =>
            !ScenarioVocabulary.BuiltInCommandKeywords.Contains(ScenarioAdvanceRules.Keyword(line));

        private bool IsCoordinateCue(string command)
        {
            switch (PortraitCueVerb(command))
            {
                case "move": case "movex": case "movey": case "movexy": case "offset": return true;
                default: return false;
            }
        }

        private bool KeepsDialogueDuringMotion(ScenarioLineInfo row)
        {
            if (row.Transition.HasValue) return false;
            if (row.Owner == ScenarioAdvanceOwner.Wait) return true;
            if (row.Owner != ScenarioAdvanceOwner.Immediate) return false;
            for (var i = row.Start; i < row.End; i++)
            {
                if (!ScenarioAdvanceRules.TryGetDelayedLeaf(textsData[i], out var leaf)) continue;
                switch (PortraitCueVerb(leaf))
                {
                    case "move": case "movex": case "movey": case "movexy": case "offset":
                    case "pos": case "slot": case "x": case "y": return true;
                }
            }
            return false;
        }

        private bool IsDelayedEntrance(string line) => IsReplayablePortraitCue(line, true);

        private string PortraitCueVerb(string line)
        {
            var head = ScenarioAdvanceRules.Keyword(line);
            if (head == "pic" || (head != "s" && head != "spr" && !IsImplicitPortraitCommand(line))) return null;
            var words = SprFactory.SplitSpriteOperands(line);
            if (words.Length < (head == "s" || head == "spr" ? 3 : 2)) return null;
            var verb = words[head == "s" ? 2 : 1].ToLowerInvariant();
            if (head == "s" && sprFactory != null)
            {
                sprFactory.ReadSpriteOperands(words, false, out _, out var resolved);
                verb = resolved.ToLowerInvariant();
            }
            return verb;
        }

        private static bool IsShortAction(string verb) =>
            verb == "jump" || verb == "hophop" || verb == "greeting" || verb == "stiff" || verb == "shake";

        // Historical gestures are not re-played. Only their cancellation of
        // the old body's pending Auto / held pose survives the jump.
        private void InterruptReplayFall(string line)
        {
            var words = SprFactory.SplitSpriteOperands(line);
            if (IsImplicitPortraitCommand(line)) sprFactory?.InterruptReplayFall(words[0]);
            else if (sprFactory != null)
            {
                sprFactory.ReadSpriteOperands(words, ScenarioAdvanceRules.Keyword(line) == "spr", out var id, out _);
                sprFactory.InterruptReplayFall(id);
            }
        }

        private static bool IsFallVerb(string verb)
        {
            switch (verb)
            {
                case "falldownl": case "falldownr": case "falldownleft": case "falldownright":
                case "falldownlkeep": case "falldownrkeep": case "falldownleftkeep": case "falldownrightkeep":
                case "falldownlauto": case "falldownrauto": case "falldownleftauto": case "falldownrightauto":
                    return true;
                default: return false;
            }
        }

        private static bool IsValidPortraitLayer(string command)
        {
            var tokens = SprFactory.SplitSpriteOperands(command);
            int slot = IsImplicitPortraitCommand(command) ? 2 : 3;
            return tokens.Length == slot + 1 && (tokens[slot].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                float.TryParse(tokens[slot], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) && float.IsFinite(z));
        }

        private static bool IsTimedPortraitSwitch(string line, string verb)
        {
            var tokens = SprFactory.SplitSpriteOperands(line);
            int start = IsImplicitPortraitCommand(line) ? 2 : 3;
            int count = tokens.Length - start;
            switch (verb)
            {
                case "close": case "back":
                    return count == 0 || count == 1 && tokens[start] == "0";
                case "closed": case "backd": case "idle": case "empty":
                    return count == 0;
                case "signal": case "comm": case "hologram":
                case "silhouette": case "black": case "whitesilhouette": case "white": case "glitch":
                    if (count == 0) return true;
                    if (count != 1) return false;
                    switch (tokens[start].ToLowerInvariant())
                    {
                        case "on": case "true": case "1": case "off": case "false": case "0": return true;
                        default: return false;
                    }
                case "spine":
                case "trackclear":
                    if (count < 1) return false;
                    var args = Aris.Compiler.ScriptPreprocessorCore.AnimationTokens(string.Join(" ", tokens, start, count));
                    if (args.Length < 1 || string.IsNullOrWhiteSpace(args[0])) return false;
                    if (verb == "spine") return Aris.Compiler.ScriptPreprocessorCore.AnimationOptions(args, 1, false, out _, out _);
                    return args.Length == 1 && (args[0].Equals("all", StringComparison.OrdinalIgnoreCase) ||
                        args[0].StartsWith("track=", StringComparison.OrdinalIgnoreCase) &&
                        Aris.Compiler.ScriptPreprocessorCore.TryAnimationTrack(args[0], out _));
                case "skin": return count == 1;
                case "filter":
                    if (count == 0) return true;
                    if (count == 2 && (!float.TryParse(tokens[start + 1], NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var intensity) || float.IsInfinity(intensity) || float.IsNaN(intensity))) return false;
                    if (count < 1 || count > 2) return false;
                    switch (tokens[start].ToLowerInvariant())
                    {
                        case "gray": case "grey": case "grayscale": case "1":
                        case "sepia": case "nostalgia": case "2":
                        case "none": case "off": case "clear": case "reset": case "normal": case "0": return true;
                        default: return false;
                    }
                default: return false;
            }
        }

        private bool IsReplayablePortraitCue(string line, bool entranceOnly = false)
        {
            var verb = PortraitCueVerb(line);
            if (verb == null) return false;
            if (SprFactory.IsEntrance(verb)) return true;
            if (entranceOnly) return false;
            switch (verb)
            {
                case "hide": case "hided": case "dl": case "dr":
                case "move": case "movex": case "movey": case "movexy": case "offset":
                case "pos": case "slot": case "x": case "y": case "z":
                case "alpha": case "hl": case "scale": case "state": case "emo": case "emoinit": return true;
                default: return verb.StartsWith("falldown", StringComparison.Ordinal);
            }
        }

        private static bool IsPortraitShake(string line)
        {
            var head = ScenarioAdvanceRules.Keyword(line);
            if (head != "s" && head != "spr" && !IsImplicitPortraitCommand(line)) return false;
            var words = SprFactory.SplitSpriteOperands(line);
            int index = head == "s" ? 2 : 1;
            if (words.Length <= index) return false;
            switch (words[index].ToLowerInvariant())
            {
                case "shakex": case "shakey": case "shakerandom": return true;
                default: return false;
            }
        }

        private static bool IsShakeCommand(string line) => IsPortraitShake(line) ||
            (ScenarioAdvanceRules.Keyword(line) == "pic" &&
             Aris.Compiler.ScriptPreprocessorCore.TryPicture(line, out var pic) && pic.Action.StartsWith("shake", StringComparison.Ordinal));

        private void ReplaySpriteCommand(string trimmed, string[] tokens, bool isOldSprSyntax, bool isImplicitSCommand, SprFactory.PortraitEntry portrait, bool afterUpdate = false)
        {
            if (sprFactory == null) return;

            if (knownReplayTime && tokens.Length > (isImplicitSCommand ? 1 : 2) &&
                IsFallVerb(tokens[isImplicitSCommand || isOldSprSyntax ? 1 : 2].ToLowerInvariant()))
            {
                sprFactory.SprCommand(isImplicitSCommand ? "s " + trimmed : trimmed, portrait);
                return;
            }
            if (knownReplayTime && IsShortAction(PortraitCueVerb(trimmed)))
            {
                InterruptReplayFall(trimmed);
                return;
            }
            // Rebuilding an @ move as legacy "s id move" loses its row and scale semantics.
            if (isOldSprSyntax && Aris.Compiler.ScriptPreprocessorCore.TrySlotMove(trimmed, out var slotMove))
            {
                sprFactory.SprCommand(trimmed, portrait);
                replayCoordinateMoves.Add(slotMove[2]);
                return;
            }
            // SprFactory splits numeric operands literally. SplitValues would silently
            // turn an invalid quoted speed into a valid number only during jump replay.
            var verbIndex = isOldSprSyntax || isImplicitSCommand ? 1 : 2;
            if (isOldSprSyntax && trimmed.IndexOf('@') >= 0 && tokens.Length > 1 &&
                SprFactory.IsEntrance(tokens[1].ToLowerInvariant()))
                tokens = SprFactory.SplitSpriteOperands(trimmed);
            if (tokens.Length > verbIndex && (tokens[verbIndex].Equals("spine", StringComparison.OrdinalIgnoreCase) ||
                tokens[verbIndex].Equals("trackclear", StringComparison.OrdinalIgnoreCase) || IsPortraitShake(trimmed)))
            {
                sprFactory.SprCommand(isImplicitSCommand ? "s " + trimmed : trimmed, portrait);
                return;
            }
            if (tokens.Length > verbIndex && (tokens[verbIndex].Equals("movey", StringComparison.OrdinalIgnoreCase) ||
                tokens[verbIndex].Equals("movexy", StringComparison.OrdinalIgnoreCase) ||
                tokens[verbIndex].Equals("movex", StringComparison.OrdinalIgnoreCase) || tokens[verbIndex].Equals("move", StringComparison.OrdinalIgnoreCase)))
                tokens = SprFactory.SplitSpriteOperands(trimmed);

            if (!isImplicitSCommand)
            {
                if (tokens.Length < 2) return;
                if (sprFactory.IsLayoutCommand(tokens, isOldSprSyntax))
                {
                    bool settle = tokens[1] == "layout" && (!knownReplayTime || !sprFactory.IsTimedLayout(trimmed));
                    sprFactory.SprCommand(settle ? "spr layout 0" : trimmed);
                    return;
                }
                if (tokens.Length < 3) return;
                sprFactory.ReadSpriteOperands(tokens, isOldSprSyntax, out var id, out var verb);
                ReplayNormalizedSpriteAction(id, verb.ToLowerInvariant(), tokens, 3, portrait, afterUpdate);
                return;
            }

            if (tokens.Length < 2) return;
            ReplayNormalizedSpriteAction(tokens[0], tokens[1].ToLowerInvariant(), tokens, 2, portrait, afterUpdate);
        }

        private void ReplayNormalizedSpriteAction(string id, string verb, string[] tokens, int argStart, SprFactory.PortraitEntry portrait, bool afterUpdate)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(verb)) return;

            var targetId = CommandTokenizer.TargetToken(id);
            switch (verb)
            {
                case "emo":
                case "emoinit":
                    break;
                case "jump":
                case "hophop":
                case "greeting":
                case "stiff":
                case "shake":
                    break;

                case "ar":
                case "al":
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"s {targetId} {verb} {tokens[argStart]}"
                        : $"s {targetId} {verb}", portrait);
                    sprFactory.SnapPreviewMove(id);
                    break;

                case "show":
                case "showd":
                    if (knownReplayTime) sprFactory.ReplayVisibility(id, true, afterUpdate);
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"spr showD {targetId} {tokens[argStart]}"
                        : $"spr showD {targetId}", portrait);
                    break;

                case "empty":
                case "idle":
                    sprFactory.SprCommand($"s {targetId} empty");
                    break;

                case "falldownlkeep":
                case "falldownrkeep":
                case "falldownleftkeep":
                case "falldownrightkeep":
                    sprFactory.SprCommand($"s {targetId} {verb}");
                    sprFactory.SnapActiveTransitionsToEnd();
                    break;

                case "falldownl":
                case "falldownr":
                case "falldownleft":
                case "falldownright":
                    if (Aris.Compiler.ScriptPreprocessorCore.IsDisappearingSpriteVerb(verb,
                            tokens.Length > argStart ? tokens[argStart] : null))
                        sprFactory.ReplayDeparture(id);
                    else
                    {
                        sprFactory.SprCommand($"s {targetId} {verb}");
                        sprFactory.SnapActiveTransitionsToEnd();
                    }
                    break;

                case "hide":
                    sprFactory.ReplayHide(id, knownReplayTime);
                    break;

                case "hided":
                    if (knownReplayTime) sprFactory.ReplayVisibility(id, false, afterUpdate);
                    sprFactory.SprCommand($"spr hideD {targetId}");
                    break;

                case "dl":
                case "dr":
                case "falldownlauto":
                case "falldownrauto":
                case "falldownleftauto":
                case "falldownrightauto":
                    sprFactory.ReplayDeparture(id);
                    break;

                case "move":
                case "movex":
                    if (Aris.Compiler.ScriptPreprocessorCore.TryReadMoveX(tokens, argStart, out _, out _))
                    {
                        sprFactory.SprCommand($"s {targetId} move " + string.Join(" ", tokens, argStart, tokens.Length - argStart));
                        replayCoordinateMoves.Add(id);
                    }
                    break;

                case "offset":
                    if (Aris.Compiler.ScriptPreprocessorCore.TryReadOffset(tokens, argStart, out _, out _, out _))
                    {
                        sprFactory.SprCommand($"s {targetId} offset " + string.Join(" ", tokens, argStart, tokens.Length - argStart));
                        replayCoordinateMoves.Add(id);
                    }
                    break;

                case "movexy":
                    if (Aris.Compiler.ScriptPreprocessorCore.TryReadMoveXY(tokens, argStart, out _, out _, out _, out _))
                    {
                        sprFactory.SprCommand($"s {targetId} movexy " + string.Join(" ", tokens, argStart, tokens.Length - argStart));
                        replayCoordinateMoves.Add(id);
                    }
                    break;

                case "movey":
                    if (Aris.Compiler.ScriptPreprocessorCore.TryReadMoveY(tokens, argStart, out _, out _, out _))
                    {
                        sprFactory.SprCommand($"s {targetId} movey " + string.Join(" ", tokens, argStart, tokens.Length - argStart));
                        replayCoordinateMoves.Add(id);
                    }
                    break;

                case "close":
                case "closed":
                    // Jump replay: land instantly, never replay the 0.7s zoom animation.
                    sprFactory.SprCommand($"s {targetId} closeD");
                    break;

                case "back":
                case "backd":
                    sprFactory.SprCommand($"s {targetId} backD");
                    break;

                case "pos":
                case "slot":
                case "x":
                case "y":
                case "z":
                case "state":
                case "skin":
                case "scale":
                case "hl":
                case "alpha":
                case "signal":
                case "comm":
                case "hologram":
                case "glitch":
                case "silhouette":
                case "black":
                case "whitesilhouette":
                case "white":
                case "filter":
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"s {targetId} {verb} {string.Join(" ", tokens, argStart, tokens.Length - argStart)}"
                        : $"s {targetId} {verb}", portrait);
                    break;
            }
        }

        // Schedule only the five text settings with verified playback.
        // Other forms retain their previous replay and diagnostic behavior.
        private static bool IsTimedTextSetting(string command)
        {
            if (ScenarioAdvanceRules.Keyword(command) != "text") return false;
            var parts = command.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return false;
            var op = parts[1].ToLowerInvariant();
            if (op == "font")
            {
                var name = TextArea.ExtractCommandRemainderAfterSecondToken(command);
                return name.Length > 0 && name[0] != '"' && name[0] != '\'' &&
                    name[name.Length - 1] != '"' && name[name.Length - 1] != '\'';
            }
            if (parts.Length != 3) return false;
            var value = parts[2].ToLowerInvariant();
            switch (op)
            {
                case "mode": return value == "auto" || value == "box" || value == "frameless";
                case "lang": return value == "zh" || value == "ja";
                case "size": return value == "small" || value == "big" || value == "medium" ||
                    (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size > 0);
                case "interval": return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var interval) && !float.IsInfinity(interval) && !float.IsNaN(interval);
                default: return false;
            }
        }

        private void ReplayTextCommand(string command, string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (tokens[1].Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                switch (tokens[2].ToLowerInvariant())
                {
                    case "auto":
                        dialogueDisplayMode = DialogueDisplayMode.Auto;
                        break;
                    case "box":
                        dialogueDisplayMode = DialogueDisplayMode.Box;
                        break;
                    case "frameless":
                        dialogueDisplayMode = DialogueDisplayMode.Frameless;
                        break;
                }
            }
            else if (tokens[1].Equals("size", StringComparison.OrdinalIgnoreCase))
            {
                textArea?.TextCommand($"text size {tokens[2]}");
            }
            else if (tokens[1].Equals("interval", StringComparison.OrdinalIgnoreCase))
            {
                textArea?.TextCommand($"text interval {tokens[2]}");
            }
            else if (tokens[1].Equals("lang", StringComparison.OrdinalIgnoreCase))
            {
                textArea?.TextCommand($"text lang {tokens[2]}");
            }
            else if (tokens[1].Equals("font", StringComparison.OrdinalIgnoreCase) || tokens[1].Equals("bgAlpha", StringComparison.OrdinalIgnoreCase))
            {
                textArea?.TextCommand(command);
            }
        }

        private void ApplyDialogueDisplayMode()
        {
            textArea?.SetFramelessMode(dialogueDisplayMode == DialogueDisplayMode.Frameless);
        }
    }
}

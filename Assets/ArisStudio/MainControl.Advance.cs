using System;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio
{
    public partial class MainControl
    {
        internal enum ScenarioAdvanceCause
        {
            Immediate, Wait, Input, Auto, ExportInput, FastForward,
            TransitionComplete, TransitionUnavailable, TransitionCancelled, TitleComplete,
            Selection, SelectionUnavailable, TouchHit, ExportTouch,
            QuestionSelected, QuestionExhausted, VideoComplete,
            TimelineStopped, TimelineSkip, TimelineUnavailable, L2dComplete, EndingComplete, Jump
        }

        internal readonly struct ScenarioLineToken : IEquatable<ScenarioLineToken>
        {
            internal readonly int Session;
            internal readonly long Sequence;
            internal readonly int ScriptVersion;
            internal readonly int SourceLine;

            internal ScenarioLineToken(int session, long sequence, int scriptVersion, int sourceLine)
            {
                Session = session;
                Sequence = sequence;
                ScriptVersion = scriptVersion;
                SourceLine = sourceLine;
            }

            public bool Equals(ScenarioLineToken other) => Session == other.Session && Sequence == other.Sequence;
        }

        private sealed class ActiveScenarioLine
        {
            internal ScenarioLineInfo Info;
            internal int[] CommandOrder;
            internal int CommandAt(int index) => CommandOrder?[index - Info.Start] ?? index;
            internal SprFactory.PortraitEntry[] PortraitEntries;
            internal SprFactory.PortraitEntry PortraitAt(int index) => PortraitEntries?[index - Info.Start];
            internal ScenarioLineToken Token;
            internal ScenarioAdvanceOwner Owner;
            internal double EnteredAt;
            internal int EnteredFrame;
            internal int NextCommand;
            internal double ReadyAt;
            internal bool Executing;
            internal bool StandalonePreview;
            internal ScenarioAdvanceCause? PendingCause;
            internal int? PendingTarget;
            internal Action Detach;
            internal Action TickInteraction;
            internal Action OnCommitted;
            internal bool SkipTransitionAnimation;
            internal bool TransitionUnavailable;
            internal int CoveredFrame;
            internal double CoveredAt;
            internal string OverlapId;
            internal Texture2D OverlapTexture;
            internal bool PreparingOverlap;
            internal int OverlapStaticCommand = -1;
            internal double CoverStartedAt;
        }

        private ScenarioLineInfo[] scenarioLines = Array.Empty<ScenarioLineInfo>();
        private ActiveScenarioLine activeScenarioLine;
        private long scenarioEntrySequence;
        internal int ScenarioScriptVersion { get; private set; }
        private bool scenarioLoadInProgress;

        internal ScenarioLineToken CurrentScenarioLineToken => activeScenarioLine?.Token ?? default;
        internal bool HasActiveScenarioLine => activeScenarioLine != null;

        internal bool TryGetReadyScenarioChoice(out ScenarioLineToken token)
        {
            token = CurrentScenarioLineToken;
            return TryGetActiveScenarioLine(token, out var line) &&
                   line.Owner == ScenarioAdvanceOwner.Selection && !line.Executing && !line.PendingCause.HasValue;
        }

        private bool IsScenarioTextTyping => isTyping || (subtitleOverlay != null && subtitleOverlay.IsBlocking);
        private static double ScenarioClock => VideoExportController.HasFrameClock
            ? VideoExportController.FrameTime
            : Time.realtimeSinceStartupAsDouble;
        private static int ScenarioFrame => VideoExportController.HasFrameClock
            ? VideoExportController.FrameNumber
            : Time.frameCount;

        private ScenarioLineInfo GetScenarioLine(int index)
        {
            if (index >= 0 && index < scenarioLines.Length) return scenarioLines[index];
            var source = GetSourceLineNumber(index);
            return new ScenarioLineInfo(index, index + 1, source, source, 0f, ScenarioLineMarkers.None,
                ScenarioAdvanceRules.GetOwner(textsData[index]), -1);
        }

        private int ResolveScenarioSourceLine(int source)
        {
            var bestStart = -1;
            var bestSpan = int.MaxValue;
            for (var index = 0; index < textsLength;)
            {
                var line = GetScenarioLine(index);
                if (line.SourceStart <= source && line.SourceEnd >= source)
                {
                    var span = line.SourceEnd - line.SourceStart;
                    if (bestStart < 0 || span < bestSpan)
                    {
                        bestStart = line.Start;
                        bestSpan = span;
                    }
                }
                else if (bestStart < 0 && line.SourceStart > source)
                {
                    bestStart = line.Start;
                }
                index = line.End;
            }
            return bestStart;
        }

        // Only a compiled beat spans several source lines. Standalone author cues
        // (including a ZMC followed by a wait or dialogue) retain explicit reset semantics.
        private void PrepareBackgroundRecord(ScenarioLineInfo info)
        {
            if (info.SourceStart == info.SourceEnd || cameraController == null) return;
            for (int i = info.Start; i < info.End; i++)
            {
                if (ScenarioAdvanceRules.TryGetDelayedLeaf(textsData[i], out var command) &&
                    TryExtractZmcAnchor(ScenarioAdvanceRules.Keyword(command), out _)) return;
            }
            cameraController.ResetScenarioZoom();
        }

        private void BeginScenarioLine(bool standalonePreview = false)
        {
            var info = GetScenarioLine(runLineNumber);
            var line = new ActiveScenarioLine
            {
                Info = info,
                Token = new ScenarioLineToken(scheduleSessionVersion, ++scenarioEntrySequence, ScenarioScriptVersion, info.SourceStart),
                Owner = info.Owner,
                EnteredAt = ScenarioClock,
                EnteredFrame = ScenarioFrame,
                Executing = true,
                NextCommand = info.Start,
                StandalonePreview = standalonePreview
            };
            if (!info.Transition.HasValue) PrepareBackgroundRecord(info);
            line.PortraitEntries = sprFactory?.PlanPortraitEntries(textsData, info, out line.CommandOrder);
            line.CoverStartedAt = line.EnteredAt;
            if (info.Transition is ScenarioTransitionTiming phases &&
                (TransitionController.IsBackgroundOverlap(phases.CoverType) || TransitionController.IsBackgroundOverlap(phases.RevealType)))
            {
                FindOverlapTarget(line);
                line.PreparingOverlap = true;
            }
            activeScenarioLine = line;
            if (info.Transition.HasValue) currentSourceLineNumber = info.SourceStart;
            autoAdvanceAt = null;
            isPlaying = false;

        }

        private int ExecuteScenarioLineCommands(int budget)
        {
            var line = activeScenarioLine;
            if (line.Info.Transition is ScenarioTransitionTiming timing)
                return ExecuteStagedTransition(line, timing);
            var limit = line.NextCommand + Math.Min(budget, line.Info.End - line.NextCommand);
            var executed = 0;
            while (line.NextCommand < limit && activeScenarioLine == line)
            {
                var command = textsData[line.CommandAt(line.NextCommand)].Trim();
                if (waitForSkippedScenarioBgm && soundFactory != null &&
                    ScenarioAdvanceRules.TryGetDelayedLeaf(command, out var leaf) &&
                    soundFactory.IsBgmCommandWaitingForLoad(leaf))
                {
                    // Leave the command at the head of the line until the independent audio request finishes.
                    break;
                }
                runLineNumber = line.CommandAt(line.NextCommand++);
                ExecuteScenarioCommand(command, portrait: line.PortraitAt(runLineNumber));
                executed++;
            }
            if (activeScenarioLine != line || line.NextCommand < line.Info.End) return executed;
            if (line.StandalonePreview) sprFactory?.TracePreviewQueues(line.Info.SourceStart);

            runLineNumber = line.Info.End;
            currentSourceLineNumber = line.Info.SourceStart;
            line.Executing = false;
            line.ReadyAt = ScenarioFrame == line.EnteredFrame ? line.EnteredAt : ScenarioClock;
            isPlaying = false;

            if (line.Owner == ScenarioAdvanceOwner.Immediate)
                TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Immediate);
            else if (line.Owner == ScenarioAdvanceOwner.Loop && !line.PendingCause.HasValue)
                TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Jump);
            return executed;
        }

        // An official record carries one BGName. Multiple replacements or an author's
        // independent fade have no single target. Execute them in source order at handover.
        private void FindOverlapTarget(ActiveScenarioLine line)
        {
            for (var i = line.Info.Start + 1; i < line.Info.End - 1; i++)
            {
                var t = CommandTokenizer.SplitValues(textsData[i]);
                if (t.Length < 2) continue;
                string target;
                var isStatic = false;
                var spine = t[0] == "spinebg" ? 1 : t[0] == "bg" && t[1] == "spine" ? 2 : -1;
                if (spine >= 0)
                {
                    if (t.Length <= spine || t[spine] == "anims" || t[spine] == "anim") continue;
                    var id = t[spine] == "show" ? spine + 1 : spine;
                    target = t[spine] != "hide" && t.Length > id ? t[id] : null;
                }
                else if (t[0] == "bg")
                {
                    switch (t[1])
                    {
                        case "set":
                        case "change":
                            isStatic = t.Length == 3 || (t.Length == 4 &&
                                float.TryParse(t[3], NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out var seconds) && seconds == 0f);
                            target = isStatic ? t[2] : null;
                            break;
                        case "reveal": case "crossfade": case "fade": case "show": case "hide": case "showD": case "hideD":
                            target = null;
                            break;
                        default: continue;
                    }
                }
                else if ((t[0] == "l2d" || t[0] == "bgs") && (t[1] == "show" || t[1] == "hide" || t[1] == "start"))
                    target = null;
                else continue;

                if (target == null || line.OverlapId != null)
                {
                    line.OverlapId = null;
                    line.OverlapStaticCommand = -1;
                    return;
                }
                line.OverlapId = target;
                if (isStatic) line.OverlapStaticCommand = i;
            }
        }

        private void SuppressOverlapDialogue()
        {
            SetTextAreaVisibleImmediate(false);
            subtitleOverlay?.Clear();
            selectButton?.Initialize();
        }

        private int ExecuteStagedTransition(ActiveScenarioLine line, ScenarioTransitionTiming timing)
        {
            var frame = ScenarioFrame;
            var now = ScenarioClock;
            var revealIndex = line.Info.End - 1;
            // The table supplies distinct Out/In prefab names for HorSwipe_M. An authored
            // two-duration beat repeats one type and stretches its animation to those durations.
            float? ParticleAge(double elapsed) =>
                string.Equals(timing.CoverType, timing.RevealType, StringComparison.OrdinalIgnoreCase) ? (float?)null : (float)elapsed;
            if (line.NextCommand == line.Info.Start)
            {
                if (line.PreparingOverlap)
                {
                    if (imageFactory != null && imageFactory.IsBackgroundLoading(line.OverlapId)) return 0;
                    imageFactory?.TryGetBackgroundTexture(line.OverlapId, out line.OverlapTexture);
                    line.CoverStartedAt = now;
                    line.PreparingOverlap = false;
                    if (TransitionController.IsBackgroundOverlap(timing.CoverType)) SuppressOverlapDialogue();
                }
                var elapsed = now - line.CoverStartedAt;
                var progress = TransitionProgress(elapsed, timing.CoverSeconds, line.SkipTransitionAnimation);
                line.TransitionUnavailable |= transitionController == null ||
                    !transitionController.DrawStagedTransition(timing.CoverType, false, Mathf.Clamp01(progress), ParticleAge(elapsed), line.OverlapTexture);
                if (!PhaseFinished(progress, timing.CoverType, timing.CoverSeconds, line.SkipTransitionAnimation)) return 0;

                // Wait before dispatching any stage changes, so a skipped-to BGM that is
                // still loading cannot split the batch across two covered frames.
                if (soundFactory != null)
                {
                    for (var i = line.Info.Start + 1; i < revealIndex; i++)
                        if (soundFactory.IsBgmCommandWaitingForLoad(textsData[i])) return 0;
                }

                // The outgoing background retains its framing until the covered handover.
                PrepareBackgroundRecord(line.Info);
                line.CoveredAt = now;
                line.CoveredFrame = frame;
                line.NextCommand++;
                while (line.NextCommand < revealIndex && activeScenarioLine == line)
                {
                    runLineNumber = line.CommandAt(line.NextCommand++);
                    var command = runLineNumber == line.OverlapStaticCommand
                        ? $"bg set `{line.OverlapId}` 0" : textsData[runLineNumber].Trim();
                    ExecuteScenarioCommand(command, portrait: line.PortraitAt(runLineNumber));
                }
                if (activeScenarioLine == line)
                {
                    if (TransitionController.IsBackgroundOverlap(timing.CoverType) &&
                        TransitionController.IsBackgroundOverlap(timing.RevealType))
                        imageFactory?.ClearStagedOverlap();
                    if (TransitionController.IsBackgroundOverlap(timing.RevealType))
                    {
                        SuppressOverlapDialogue();
                        imageFactory?.TryGetBackgroundTexture(line.OverlapId, out line.OverlapTexture);
                        line.TransitionUnavailable |= transitionController == null ||
                            !transitionController.DrawStagedTransition(timing.RevealType, true, 0f, 0f, line.OverlapTexture);
                    }
                    currentSourceLineNumber = line.Info.SourceStart;
                    if (line.StandalonePreview) sprFactory?.TracePreviewQueues(line.Info.SourceStart);
                    Debug.Log($"[ScenarioTransition] L{line.Info.SourceStart} session={line.Token.Session} " +
                              $"entry={line.Token.Sequence} out={timing.CoverType} in={timing.RevealType} phase=Covered frame={frame} " +
                              $"elapsed={now - line.EnteredAt:F6} commands={revealIndex - line.Info.Start - 1}");
                }
                return revealIndex - line.Info.Start;
            }

            // The frame that dispatches the batch always renders fully covered, even
            // when either duration is zero or playback is fast-forwarded.
            if (frame == line.CoveredFrame) return 0;
            if (TransitionController.IsBackgroundOverlap(timing.CoverType) && !TransitionController.IsBackgroundOverlap(timing.RevealType))
                imageFactory?.ClearStagedOverlap();
            var revealElapsed = now - line.CoveredAt;
            var reveal = TransitionProgress(revealElapsed, timing.RevealSeconds, line.SkipTransitionAnimation);
            if (!PhaseFinished(reveal, timing.RevealType, timing.RevealSeconds, line.SkipTransitionAnimation))
            {
                line.TransitionUnavailable |= transitionController == null ||
                    !transitionController.DrawStagedTransition(timing.RevealType, true, Mathf.Clamp01(reveal), ParticleAge(revealElapsed), line.OverlapTexture);
                return 0;
            }

            transitionController?.ClearStagedTransition();
            line.NextCommand = runLineNumber = line.Info.End;
            line.Executing = false;
            TryCompleteScenarioLine(line.Token, line.TransitionUnavailable
                ? ScenarioAdvanceCause.TransitionUnavailable : ScenarioAdvanceCause.TransitionComplete);
            return 1;
        }

        private static float TransitionProgress(double elapsed, float duration, bool skip) =>
            skip || duration == 0f ? 1f : (float)elapsed / duration;

        // NGUI Once samples the endpoint at factor == 1 and completes on the next update.
        private static bool PhaseFinished(float factor, string type, float duration, bool skip) =>
            skip || duration == 0f || (TransitionController.IsBackgroundOverlap(type) ? factor > 1f : factor >= 1f);

        internal bool RegisterScenarioLineCleanup(ScenarioLineToken token, Action detach)
        {
            if (!TryGetActiveScenarioLine(token, out var line)) return false;
            line.Detach += detach;
            return true;
        }

        private bool TryGetActiveScenarioLine(ScenarioLineToken token, out ActiveScenarioLine line)
        {
            line = activeScenarioLine;
            return line != null && line.Token.Equals(token) && token.Session == scheduleSessionVersion;
        }

        internal bool TryCompleteScenarioLine(ScenarioLineToken token, ScenarioAdvanceCause cause, int? optionalTarget = null)
        {
            if (!TryGetActiveScenarioLine(token, out var line) || line.PendingCause.HasValue ||
                !CanCompleteScenarioLine(line.Owner, cause) ||
                (optionalTarget.HasValue &&
                 ((cause != ScenarioAdvanceCause.Jump && cause != ScenarioAdvanceCause.Selection &&
                   cause != ScenarioAdvanceCause.QuestionSelected) || !IsScenarioLineDestination(optionalTarget.Value))))
                return false;

            line.PendingCause = cause;
            line.PendingTarget = optionalTarget;
            return true;
        }

        private bool IsScenarioLineDestination(int target)
        {
            return target >= 0 && target <= textsLength &&
                   (target == textsLength || GetScenarioLine(target).Start == target);
        }

        private static bool CanCompleteScenarioLine(ScenarioAdvanceOwner owner, ScenarioAdvanceCause cause)
        {
            switch (owner)
            {
                case ScenarioAdvanceOwner.Immediate: return cause == ScenarioAdvanceCause.Immediate;
                case ScenarioAdvanceOwner.Wait: return cause == ScenarioAdvanceCause.Wait || cause == ScenarioAdvanceCause.FastForward;
                case ScenarioAdvanceOwner.Manual:
                case ScenarioAdvanceOwner.Text:
                    return cause == ScenarioAdvanceCause.Input || cause == ScenarioAdvanceCause.Auto ||
                           cause == ScenarioAdvanceCause.FastForward || cause == ScenarioAdvanceCause.ExportInput;
                case ScenarioAdvanceOwner.Transition:
                    return cause == ScenarioAdvanceCause.TransitionComplete || cause == ScenarioAdvanceCause.TransitionUnavailable ||
                           cause == ScenarioAdvanceCause.TransitionCancelled;
                case ScenarioAdvanceOwner.Title: return cause == ScenarioAdvanceCause.TitleComplete;
                case ScenarioAdvanceOwner.Selection:
                    return cause == ScenarioAdvanceCause.Selection || cause == ScenarioAdvanceCause.SelectionUnavailable;
                case ScenarioAdvanceOwner.Touch:
                    return cause == ScenarioAdvanceCause.TouchHit || cause == ScenarioAdvanceCause.ExportTouch;
                case ScenarioAdvanceOwner.Question:
                    return cause == ScenarioAdvanceCause.QuestionSelected || cause == ScenarioAdvanceCause.QuestionExhausted;
                case ScenarioAdvanceOwner.Video: return cause == ScenarioAdvanceCause.VideoComplete;
                case ScenarioAdvanceOwner.Timeline:
                    return cause == ScenarioAdvanceCause.TimelineStopped || cause == ScenarioAdvanceCause.TimelineSkip ||
                           cause == ScenarioAdvanceCause.TimelineUnavailable;
                case ScenarioAdvanceOwner.L2d: return cause == ScenarioAdvanceCause.L2dComplete;
                case ScenarioAdvanceOwner.End: return cause == ScenarioAdvanceCause.EndingComplete;
                case ScenarioAdvanceOwner.Loop: return cause == ScenarioAdvanceCause.Jump;
                default: return false;
            }
        }

        private void CancelScenarioLine(bool cancelPresentation = true)
        {
            var line = activeScenarioLine;
            activeScenarioLine = null;
            autoAdvanceAt = null;
            var hadVideo = isWaitingScenarioVideo;
            var hadL2d = isWaitingL2dTimeline;
            var hadBanner = isBanner;
            isSelecting = false;
            isBanner = false;
            isBannerClosing = false;
            isWaitingL2dTimeline = false;
            isWaitingScenarioVideo = false;
            line?.Detach?.Invoke();
            if (line?.Info.Transition.HasValue == true) transitionController?.ClearStagedTransition();
            textArea?.FinishTypingIfActive();
            if (!cancelPresentation) return;
            if (hadVideo) videoFactory?.SnapActiveTransitionsToEnd();
            if (hadL2d) bgSprFactory?.SkipActiveTimeline();
            if (hadBanner) banner?.CloseBannerImmediate();
            if (line?.Owner == ScenarioAdvanceOwner.Transition && !line.Info.Transition.HasValue)
                transitionController?.Initialize();
            if (line?.Owner == ScenarioAdvanceOwner.End) end?.Initialize();
        }

        private bool CommitScenarioLine()
        {
            var line = activeScenarioLine;
            if (line == null || line.Executing || !line.PendingCause.HasValue ||
                line.Token.Session != scheduleSessionVersion)
                return false;

            var destination = line.PendingTarget ?? line.Info.End;
            if (!IsScenarioLineDestination(destination)) return false;
            var cause = line.PendingCause.Value;
            CancelScenarioLine(false);
            if (cause == ScenarioAdvanceCause.VideoComplete)
                screenEffectFactory?.ResumeVisibleWeather();
            line.OnCommitted?.Invoke();
            var continueAfterTyping = cause == ScenarioAdvanceCause.Auto &&
                (line.Info.Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0;
            if (!continueAfterTyping &&
                (line.Owner == ScenarioAdvanceOwner.Text || line.Owner == ScenarioAdvanceOwner.Manual ||
                 line.Owner == ScenarioAdvanceOwner.Selection))
                StopPreviousBeatVoice();

            var ending = line.Owner == ScenarioAdvanceOwner.End;
            var terminalEnding = ending && hasReachedEndCommand;
            if (ending && !terminalEnding) SetTextAreaVisibleImmediate(false);
            runLineNumber = terminalEnding ? textsLength : destination;
            if (runLineNumber >= textsLength && !line.StandalonePreview) soundFactory?.se?.StopScenarioSounds();
            var shouldContinueStandalone =
                cause == ScenarioAdvanceCause.Input ||
                cause == ScenarioAdvanceCause.FastForward ||
                cause == ScenarioAdvanceCause.Selection ||
                cause == ScenarioAdvanceCause.QuestionSelected ||
                cause == ScenarioAdvanceCause.TouchHit;
            isPlaying = !terminalEnding &&
                        !(line.StandalonePreview && !isAuto && !shouldContinueStandalone);
            var frame = ScenarioFrame;
            Debug.Log($"[ScenarioAdvance] L{line.Info.SourceStart} session={line.Token.Session} entry={line.Token.Sequence} " +
                      $"cause={cause} owner={line.Owner} next={runLineNumber} " +
                      $"elapsed={ScenarioClock - line.EnteredAt:F6} frame={frame} enteredFrame={line.EnteredFrame}");
            return true;
        }

        private void CheckScenarioLineCompletion()
        {
            var line = activeScenarioLine;
            if (line == null || line.Executing || line.PendingCause.HasValue) return;
            switch (line.Owner)
            {
                case ScenarioAdvanceOwner.Question:
                case ScenarioAdvanceOwner.Touch:
                    line.TickInteraction?.Invoke();
                    break;
                case ScenarioAdvanceOwner.Wait:
                    // Compare in the script duration's precision. For example, 24 frames
                    // at 30 fps must satisfy a wait parsed as the float 0.8.
                    if ((float)(ScenarioClock - line.ReadyAt) >= line.Info.WaitSeconds)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Wait);
                    break;
                case ScenarioAdvanceOwner.Text:
                case ScenarioAdvanceOwner.Manual:
                    if (IsScenarioTextTyping)
                    {
                        autoAdvanceAt = null;
                        break;
                    }
                    if ((line.Info.Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0 && line.Owner == ScenarioAdvanceOwner.Text)
                    {
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Auto);
                        break;
                    }
                    if ((line.Info.Markers & ScenarioLineMarkers.ExplicitInput) != 0)
                    {
                        if (!VideoExportController.HasFrameClock) break;
                        var exportNow = ScenarioClock;
                        var exportVoiceBusy = soundFactory != null && soundFactory.IsVoiceBusy;
                        if (exportVoiceBusy)
                        {
                            autoAdvanceAt = null;
                        }
                        else if (!autoAdvanceAt.HasValue)
                        {
                            autoAdvanceAt = exportNow + autoSeconds;
                        }
                        if (autoAdvanceAt.HasValue && exportNow >= autoAdvanceAt.Value)
                            TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.ExportInput);
                        break;
                    }
                    if (!isAuto) break;
                    var now = ScenarioClock;
                    var voiceBusy = soundFactory != null && soundFactory.IsVoiceBusy;
                    if (voiceBusy)
                    {
                        autoAdvanceAt = null;
                    }
                    else if (!autoAdvanceAt.HasValue)
                    {
                        autoAdvanceAt = now + autoSeconds;
                    }
                    if (autoAdvanceAt.HasValue && now >= autoAdvanceAt.Value)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Auto);
                    break;
                case ScenarioAdvanceOwner.Title:
                    if (banner == null || (isBannerClosing && !banner.HasActiveTransition))
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.TitleComplete);
                    else if (banner.IsIntroFinished && !banner.IsAutoClosing && !isBannerClosing)
                        CloseScenarioTitle(line.Token, !HasCommandAfterTitle(line.Info.End));
                    break;
                case ScenarioAdvanceOwner.Video:
                    if (videoFactory == null || !videoFactory.HasActiveTransition)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.VideoComplete);
                    break;
                case ScenarioAdvanceOwner.L2d:
                    if (bgSprFactory == null || !bgSprFactory.IsAnyTimelinePlaying())
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.L2dComplete);
                    break;
                case ScenarioAdvanceOwner.End:
                    if (end == null || !end.IsPlayingSequence)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.EndingComplete);
                    break;
            }
        }

        private bool HasCommandAfterTitle(int start)
        {
            // Preprocessing preserves blank lines, including a final newline.
            for (var i = start; i < textsLength; ++i)
            {
                var command = textsData[i].TrimStart();
                if (command.Length != 0 && !command.StartsWith("//", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private void CloseScenarioTitle(ScenarioLineToken token, bool immediate)
        {
            if (banner == null || immediate || isBannerClosing)
            {
                banner?.CloseBannerImmediate();
                TryCompleteScenarioLine(token, ScenarioAdvanceCause.TitleComplete);
                return;
            }
            banner.CloseBanner();
            isBannerClosing = banner.HasActiveTransition;
            if (!isBannerClosing) TryCompleteScenarioLine(token, ScenarioAdvanceCause.TitleComplete);
        }

        private void RunScenarioTransition(string command)
        {
            var line = activeScenarioLine;
            if (line == null || !line.Executing || line.Owner != ScenarioAdvanceOwner.Transition)
            {
                transitionController?.TransitionCommand(command, sourceLinePrefix: FormatCurrentSourceLinePrefix());
                return;
            }
            if (ScenarioAdvanceRules.GetOwner(command) != ScenarioAdvanceOwner.Transition)
            {
                transitionController?.TransitionCommand(command, sourceLinePrefix: FormatCurrentSourceLinePrefix());
                return;
            }

            var token = line.Token;
            if (transitionController == null)
            {
                TryCompleteScenarioLine(token, ScenarioAdvanceCause.TransitionUnavailable);
                return;
            }
            var sourceLinePrefix = FormatCurrentSourceLinePrefix();
            transitionController.TransitionCommand(command, result =>
            {
                switch (result)
                {
                    case ScreenEffect.TransitionController.Result.Completed:
                        TryCompleteScenarioLine(token, ScenarioAdvanceCause.TransitionComplete);
                        break;
                    case ScreenEffect.TransitionController.Result.Unavailable:
                        TryCompleteScenarioLine(token, ScenarioAdvanceCause.TransitionUnavailable);
                        break;
                    case ScreenEffect.TransitionController.Result.Cancelled:
                        TryCompleteScenarioLine(token, ScenarioAdvanceCause.TransitionCancelled);
                        break;
                }
            }, sourceLinePrefix);
            RegisterScenarioLineCleanup(token, transitionController.DetachCompletion);
        }

        internal void CancelVideoExportPlayback()
        {
            InvalidateScenarioStartup();
            CancelScenarioLine();
            ClearPendingDelayedCues();
            isPlaying = false;
        }

        private void OnDestroy()
        {
            CancelScenarioLine();
            UiImages.Dispose();
        }
    }
}

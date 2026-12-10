using System;
using System.Globalization;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio
{
    // Later entries take precedence within a row. The interactive owners precede positive
    // waits in the official predicate. The visual owners below Wait have a local tie-break.
    internal enum ScenarioAdvanceOwner
    {
        Immediate,
        Text,
        Transition,
        L2d,
        Video,
        Timeline,
        Wait,
        Manual,
        Title,
        Selection,
        Touch,
        Question,
        End,
        Loop
    }

    internal static class ScenarioAdvanceRules
    {
        internal static string Keyword(string command)
        {
            var words = (command ?? string.Empty).TrimStart();
            var end = words.IndexOfAny(new[] { ' ', '\t' });
            return (end < 0 ? words : words.Substring(0, end)).ToLowerInvariant();
        }

        internal static ScenarioAdvanceOwner GetOwner(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return ScenarioAdvanceOwner.Immediate;
            if (command.StartsWith("=", StringComparison.Ordinal)) return ScenarioAdvanceOwner.Manual;
            var keyword = Keyword(command);
            var verb = Keyword(command.TrimStart().Substring(keyword.Length));
            switch (keyword)
            {
                case "next": return ScenarioAdvanceOwner.Manual;
                case "txt":
                case "t":
                case "tc":
                case "th": return ScenarioAdvanceOwner.Text;
                case "st":
                case "stm":
                case "str": return verb == "clear" ? ScenarioAdvanceOwner.Immediate : ScenarioAdvanceOwner.Text;
                case "trans":
                case "transition":
                    return verb == "clear" || verb == "reset" ? ScenarioAdvanceOwner.Immediate : ScenarioAdvanceOwner.Transition;
                case "banner":
                case "banner2":
                case "nextepisode": return ScenarioAdvanceOwner.Title;
                case "button":
                case "buttons": return ScenarioAdvanceOwner.Selection;
                case "touch": return ScenarioAdvanceOwner.Touch;
                case "question": return ScenarioAdvanceOwner.Question;
                case "timeline":
                case "timelinens": return ScenarioAdvanceOwner.Timeline;
                case "video": return verb == "play" ? ScenarioAdvanceOwner.Video : ScenarioAdvanceOwner.Immediate;
                case "bgs":
                case "l2d": return verb == "wait" ? ScenarioAdvanceOwner.L2d : ScenarioAdvanceOwner.Immediate;
                case "end": return verb == "finish" || verb == "continue" ? ScenarioAdvanceOwner.End : ScenarioAdvanceOwner.Immediate;
                case "jump":
                case "loop": return ScenarioAdvanceOwner.Loop;
                default: return ScenarioAdvanceOwner.Immediate;
            }
        }

        internal static bool IsDelayed(string command)
        {
            var keyword = Keyword(command);
            return keyword == "at" || keyword == "delay";
        }

        internal static bool TryReadDelay(string command, out float seconds, out string inner)
        {
            seconds = 0f;
            return ScriptPreprocessor.TrySplitDelayedCommand(command, out _, out var duration, out inner) &&
                   float.TryParse(duration, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                   !float.IsNaN(seconds) && !float.IsInfinity(seconds);
        }

        internal static bool TryGetDelayedLeaf(string command, out string leaf)
        {
            leaf = command;
            while (IsDelayed(leaf))
                if (!TryReadDelay(leaf, out _, out leaf)) return false;
            return true;
        }

        internal static bool ReleasesVideo(string command)
        {
            if (!TryGetDelayedLeaf(command, out var leaf) || Keyword(leaf) != "video") return false;
            var verb = Keyword(leaf.TrimStart().Substring("video".Length));
            return verb == "resume" || verb == "stop" || verb == "hide";
        }

        internal static bool IsForbiddenDelayedCommand(string command)
        {
            if (!TryGetDelayedLeaf(command, out command)) return true;
            if (GetOwner(command) != ScenarioAdvanceOwner.Immediate) return true;
            switch (Keyword(command))
            {
                case "beat:":
                case "wait":
                case "target":
                case "bookmark":
                case "changetxt":
                case "load":
                case "char":
                case "end":
                    return true;
                default:
                    return false;
            }
        }
    }

    public partial class MainControl
    {
        internal enum ScenarioAdvanceCause
        {
            Immediate, Wait, Input, Auto, ExportInput, FastForward,
            TransitionComplete, TransitionUnavailable, TransitionCancelled, TitleComplete,
            Selection, SelectionUnavailable, TouchHit, ExportTouch, TouchUnavailable,
            QuestionSelected, QuestionUnavailable, VideoComplete,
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
            internal Action OnCommitted;
            internal bool SkipTransitionAnimation;
            internal bool TransitionUnavailable;
            internal int CoveredFrame;
            internal double CoveredAt;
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

        private bool IsScenarioTextTyping => isTyping || (subtitleOverlay != null && subtitleOverlay.IsTyping);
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
            for (var index = 0; index < textsLength;)
            {
                var line = GetScenarioLine(index);
                if (line.SourceEnd >= source) return line.Start;
                index = line.End;
            }
            return -1;
        }

        private void BeginScenarioLine(bool standalonePreview = false)
        {
            var info = GetScenarioLine(runLineNumber);
            var line = new ActiveScenarioLine
            {
                Info = info,
                PortraitEntries = sprFactory?.PlanPortraitEntries(textsData, info),
                Token = new ScenarioLineToken(scheduleSessionVersion, ++scenarioEntrySequence, ScenarioScriptVersion, info.SourceStart),
                Owner = info.Owner,
                EnteredAt = ScenarioClock,
                EnteredFrame = ScenarioFrame,
                Executing = true,
                NextCommand = info.Start,
                StandalonePreview = standalonePreview
            };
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
                var command = textsData[line.NextCommand].Trim();
                if (waitForSkippedScenarioBgm && soundFactory != null &&
                    ScenarioAdvanceRules.TryGetDelayedLeaf(command, out var leaf) &&
                    soundFactory.IsBgmCommandWaitingForLoad(leaf))
                {
                    // Leave the command at the head of the line until the independent audio request finishes.
                    break;
                }
                runLineNumber = line.NextCommand++;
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

        private int ExecuteStagedTransition(ActiveScenarioLine line, ScenarioTransitionTiming timing)
        {
            var frame = ScenarioFrame;
            var now = ScenarioClock;
            var revealIndex = line.Info.End - 1;
            if (line.NextCommand == line.Info.Start)
            {
                var progress = TransitionProgress(now - line.EnteredAt, timing.CoverSeconds, line.SkipTransitionAnimation);
                line.TransitionUnavailable |= transitionController == null ||
                    !transitionController.DrawStagedTransition(timing.CoverType, false, progress);
                if (progress < 1f) return 0;

                // Wait before dispatching any stage changes, so a skipped-to BGM that is
                // still loading cannot split the batch across two covered frames.
                if (soundFactory != null)
                {
                    for (var i = line.Info.Start + 1; i < revealIndex; i++)
                        if (soundFactory.IsBgmCommandWaitingForLoad(textsData[i])) return 0;
                }

                line.CoveredAt = now;
                line.CoveredFrame = frame;
                line.NextCommand++;
                while (line.NextCommand < revealIndex && activeScenarioLine == line)
                {
                    runLineNumber = line.NextCommand++;
                    ExecuteScenarioCommand(textsData[runLineNumber].Trim(), portrait: line.PortraitAt(runLineNumber));
                }
                if (activeScenarioLine == line)
                {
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
            var reveal = TransitionProgress(now - line.CoveredAt, timing.RevealSeconds, line.SkipTransitionAnimation);
            if (reveal < 1f)
            {
                line.TransitionUnavailable |= transitionController == null ||
                    !transitionController.DrawStagedTransition(timing.RevealType, true, reveal);
                return 0;
            }

            line.NextCommand = runLineNumber = line.Info.End;
            line.Executing = false;
            TryCompleteScenarioLine(line.Token, line.TransitionUnavailable
                ? ScenarioAdvanceCause.TransitionUnavailable : ScenarioAdvanceCause.TransitionComplete);
            return 1;
        }

        private static float TransitionProgress(double elapsed, float duration, bool skip) =>
            skip || duration == 0f ? 1f : Mathf.Clamp01((float)elapsed / duration);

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
                    return cause == ScenarioAdvanceCause.TouchHit || cause == ScenarioAdvanceCause.ExportTouch ||
                           cause == ScenarioAdvanceCause.TouchUnavailable;
                case ScenarioAdvanceOwner.Question:
                    return cause == ScenarioAdvanceCause.QuestionSelected || cause == ScenarioAdvanceCause.QuestionUnavailable;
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
            line.OnCommitted?.Invoke();
            var continueAfterTyping = cause == ScenarioAdvanceCause.Auto &&
                (line.Info.Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0;
            if (!continueAfterTyping &&
                (line.Owner == ScenarioAdvanceOwner.Text || line.Owner == ScenarioAdvanceOwner.Manual ||
                 line.Owner == ScenarioAdvanceOwner.Selection))
                StopPreviousBeatVoice();

            runLineNumber = line.Owner == ScenarioAdvanceOwner.End ? textsLength : destination;
            isPlaying = line.Owner != ScenarioAdvanceOwner.End &&
                        !(line.StandalonePreview && line.Owner == ScenarioAdvanceOwner.Immediate && !isAuto);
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
                        if (VideoExportController.HasFrameClock && (float)(ScenarioClock - line.ReadyAt) >= autoSeconds)
                            TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.ExportInput);
                        break;
                    }
                    if (!isAuto) break;
                    var now = ScenarioClock;
                    if (!autoAdvanceAt.HasValue && (soundFactory == null || !soundFactory.IsScenarioVoicePlaying))
                        autoAdvanceAt = now + autoSeconds;
                    if (autoAdvanceAt.HasValue && now >= autoAdvanceAt.Value)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.Auto);
                    break;
                case ScenarioAdvanceOwner.Title:
                    if (banner == null || (isBannerClosing && !banner.HasActiveTransition))
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.TitleComplete);
                    else if (isAuto && banner.IsIntroFinished && !banner.IsAutoClosing && !isBannerClosing)
                        CloseScenarioTitle(line.Token, false);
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

        private void CompleteUnavailableScenarioOwner()
        {
            var line = activeScenarioLine;
            if (line == null) return;
            switch (line.Owner)
            {
                case ScenarioAdvanceOwner.Touch: TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.TouchUnavailable); break;
                case ScenarioAdvanceOwner.Question: TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.QuestionUnavailable); break;
                case ScenarioAdvanceOwner.Timeline: TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.TimelineUnavailable); break;
            }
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
        }
    }
}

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
        public void ApplyHotPreview(string scriptName, string rawContent, int targetLine)
        {
            if (cliAutoStartCoroutine != null)
            {
                StopCoroutine(cliAutoStartCoroutine);
                cliAutoStartCoroutine = null;
            }

            if (hotPreviewCoroutine != null)
            {
                StopCoroutine(hotPreviewCoroutine);
                hotPreviewCoroutine = null;
            }

            cliAutoStartPending = false;
            cliAutoEnablePending = false;
            cliStartLinePending = 0;
            cliStartTargetPending = null;
            ClearPendingDelayedCues();
            scheduleSessionVersion++;

            isPlaying = false;
            isWaiting = false;
            waitTimer = 0f;
            waitSeconds = 0f;
            isWaitingL2dTimeline = false;
            isWaitingScenarioVideo = false;
            isSelecting = false;
            isBanner = false;
            isBannerClosing = false;
            autoTimer = 0f;
            autoWaitVoice = true;
            autoSelectEnabled = false;
            optionShowScriptOnSelection = false;
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;

            if (isAuto)
            {
                isAuto = false;
            }
            SyncAutoButtonUi(false);

            if (textArea != null)
            {
                if (isTyping)
                {
                    textArea.PlayAllText();
                }
                SetTextAreaVisibleImmediate(false);
            }
            isTyping = false;

            selectButton?.Initialize();
            if (label != null) label.gameObject.SetActive(false);
            if (banner != null)
            {
                banner.CloseBannerImmediate();
            }
            end?.Clear();
            subtitleOverlay?.Clear();
            dialogueLog?.Clear();
            if (IsDialogueLogOpen)
            {
                dialogueLog?.Close();
            }
            CloseTransientPanels();
            ResetUiVisibility();

            sprFactory?.SprCommand("s hideD all");
            sprFactory?.SprCommand("spr autolayout off");
            imageFactory?.ImageCommand("bg hideD");
            imageFactory?.ImageCommand("cover clear");
            bgSprFactory?.HideAllForHotPreview();
            screenEffectFactory?.Initialize();
            cameraController?.Initialize();
            screenFilterEffect?.Initialize();
            bgFxFactory?.Initialize();
            transitionController?.Initialize();
            videoFactory?.VideoCommand("video stop");
            soundFactory?.ResetBgmForReplay();
            soundFactory?.StopVoice();
            soundFactory?.SoundCommand("se stop");

            currentScriptName = scriptName ?? string.Empty;

            var normalizedContent = (rawContent ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var rawLines = normalizedContent.Split('\n');
            var processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
            textsData = processed.ExpandedLines ?? Array.Empty<string>();
            textsLength = textsData.Length;
            expandedToSourceLine = processed.ExpandedToSourceLine ?? Array.Empty<int>();

            if (processed.Diagnostics != null && processed.Diagnostics.Count > 0)
            {
                foreach (var diagnostic in processed.Diagnostics)
                {
                    if (string.IsNullOrEmpty(diagnostic)) continue;
                    Debug.LogWarning(diagnostic);
                }
            }

            var newLoadsStarted = PreLoadIncremental(textsData, processed.ImplicitPreloadCommands);

            if (textsLength == 0)
            {
                runLineNumber = 0;
                currentSourceLineNumber = targetLine > 0 ? targetLine : 0;
                return;
            }

            var clampedTargetLine = targetLine > 0 ? targetLine : 1;
            var jumpIdx = -1;
            for (var i = 0; i < textsLength; i++)
            {
                var srcLine = GetSourceLineNumber(i);
                if (srcLine >= clampedTargetLine)
                {
                    jumpIdx = i;
                    break;
                }
            }

            if (jumpIdx < 0)
            {
                jumpIdx = textsLength - 1;
            }

            jumpIdx = Mathf.Clamp(jumpIdx, 0, textsLength - 1);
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
            if (newLoadsStarted > 0)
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

            var targetSrcLine = GetSourceLineNumber(jumpIdx);
            runLineNumber = jumpIdx;
            UpdateCurrentSourceLineNumber(jumpIdx, fallbackLine);
            ApplyDialogueDisplayMode();
            isPlaying = true;

            if (targetSrcLine > 0)
            {
                var guard = 0;
                while (runLineNumber < textsLength &&
                       GetSourceLineNumber(runLineNumber) == targetSrcLine &&
                       isPlaying &&
                       !isWaiting &&
                       !isWaitingL2dTimeline &&
                       !isWaitingScenarioVideo &&
                       !isTyping &&
                       (subtitleOverlay == null || !subtitleOverlay.IsTyping) &&
                       !isSelecting &&
                       !isBanner &&
                       guard < MaxCommandsPerFrame)
                {
                    RunText(textsData[runLineNumber].Trim());
                    guard++;
                }
                isPlaying = false;
                currentSourceLineNumber = targetSrcLine;
            }
            else
            {
                RunText(textsData[runLineNumber].Trim());
                isPlaying = false;
            }
        }

        private void ReplayStageStateBeforeLine(int exclusiveEndIndex)
        {
            if (textsData == null || exclusiveEndIndex <= 0)
            {
                return;
            }

            // Persistent FX/filter commands are collected and replayed in source order after the main pass,
            // so `fx clear` / `filter clear` correctly cancel earlier `fx show` lines.
            var fxReplayCommands = new List<string>();
            string pendingL2dTalk = null;
            bgFxFactory?.Initialize();

            var limit = Math.Min(exclusiveEndIndex, textsData.Length);
            var replayIndices = compiledScript != null && compiledScript.Instructions.Count == textsData.Length
                ? compiledScript.ComputeReplayPathBefore(limit)
                : null;
            var stepCount = replayIndices != null ? replayIndices.Count : limit;

            for (var step = 0; step < stepCount; step++)
            {
                var i = replayIndices != null ? replayIndices[step] : step;
                if (i < 0 || i >= limit) continue;

                var rawLine = textsData[i];
                if (string.IsNullOrWhiteSpace(rawLine))
                {
                    continue;
                }

                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (trimmed.StartsWith("=", StringComparison.Ordinal))
                {
                    pendingL2dTalk = null;
                    continue;
                }

                var tokens = CommandTokenizer.SplitValues(trimmed);
                if (tokens.Length == 0)
                {
                    continue;
                }

                try
                {
                    ReplayStageStateLine(trimmed, tokens, fxReplayCommands, ref pendingL2dTalk, 0);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"{FormatSourceLinePrefix(i)}ReplayStageStateBeforeLine error for '{trimmed}': {e.Message}");
                }
            }

            ApplyDialogueDisplayMode();

            ReplayFxCommands(fxReplayCommands);

            if (!string.IsNullOrEmpty(pendingL2dTalk))
            {
                bgSprFactory?.BgSprCommand(pendingL2dTalk);
                voiceTriggeredInCurrentBeat = true;
            }
        }

        // Matches ScriptPreprocessor's delayed-wrapper expansion depth; deeper nesting is dropped.
        private const int MaxReplayDelayedNesting = 4;

        // Replays one already-tokenized source line onto the persistent stage state.
        // Delayed wrappers (`at <sec> <inner>` / `delay <sec> <inner>`, possibly nested) recurse
        // back into this dispatcher, so a hot-preview jump keeps every persistent change a delayed
        // cue would have made; transient cues (se / voice / cam / transition / video / wait ...)
        // stay skipped exactly as in the non-delayed replay path.
        private void ReplayStageStateLine(
            string trimmed,
            string[] tokens,
            List<string> fxReplayCommands,
            ref string pendingL2dTalk,
            int delayedNestingDepth)
        {
            if (TryExtractZmcAnchor(tokens[0], out _))
            {
                HandleZmcCommand(trimmed, forceInstant: true);
                return;
            }

            var cmd = tokens[0].ToLowerInvariant();
            switch (cmd)
            {
                case "bg":
                    ReplayBgCommand(trimmed, tokens);
                    break;

                case "spinebg":
                    bgSprFactory?.SpineBgCommand(trimmed);
                    break;

                case "cover":
                    ReplayCoverCommand(tokens);
                    break;

                case "bgs":
                case "l2d":
                {
                    var l2dVerb = tokens.Length >= 2 ? tokens[1].ToLowerInvariant() : string.Empty;
                    if (l2dVerb == "talk")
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
                    ReplayBgmCommand(tokens);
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
                    ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: true, isImplicitSCommand: false);
                    break;

                case "s":
                    ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: false);
                    break;

                case "text":
                    ReplayTextCommand(tokens);
                    break;

                case "txt":
                case "t":
                case "tc":
                    sprFactory?.DimAllActiveCharacters();
                    pendingL2dTalk = null;
                    break;

                case "th":
                    if (tokens.Length > 1)
                    {
                        sprFactory?.TextWithHl(tokens[1]);
                    }
                    pendingL2dTalk = null;
                    break;

                case "end":
                case "changetxt":
                case "wait":
                case "jump":
                case "st":
                case "stm":
                case "str":
                case "button":
                case "buttons":
                case "banner":
                case "banner2":
                case "nextepisode":
                    pendingL2dTalk = null;
                    break;

                case "load":
                case "char":
                case "target":
                case "bookmark":
                case "loop":
                case "user":
                case "label":
                case "screen":
                case "curtain":
                case "speedline":
                case "smoke":
                case "dust":
                case "snow":
                case "rain":
                case "se":
                case "voice":
                case "cam":
                case "camera":
                case "transition":
                case "trans":
                case "ui":
                    break;

                case "video":
                    if (tokens.Length >= 2 && tokens[1].Equals("play", StringComparison.OrdinalIgnoreCase))
                    {
                        soundFactory?.StopForScenarioVideo();
                        bgSprFactory?.StopActiveTalkVoice();
                    }
                    break;

                case "at":
                case "delay":
                    // `at <sec> <inner>` / `delay <sec> <inner>` are deferred wrappers, not stage state.
                    // Unwrap them and re-dispatch the inner command so a hot-preview jump past a
                    // delayed persistent change (`at 0.3 s aru state 05`, `at 0.5 fx show rain`,
                    // `delay 0.2 bgm play ...`) still lands on the state live playback would have.
                    ReplayDelayedSubCommands(trimmed, fxReplayCommands, ref pendingL2dTalk, delayedNestingDepth);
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
                        ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: true);
                    }
                    break;
            }
        }

        private void ReplayDelayedSubCommands(
            string trimmed,
            List<string> fxReplayCommands,
            ref string pendingL2dTalk,
            int delayedNestingDepth)
        {
            if (delayedNestingDepth >= MaxReplayDelayedNesting)
            {
                return;
            }

            if (!TrySplitReplayDelayedCommand(trimmed, out var subCommand))
            {
                return;
            }

            if (IsBlockedDelayedSubCommand(subCommand))
            {
                // Same guard rail as live playback: flow-control / blocking sub commands are
                // rejected inside at/delay, so replay must not apply them either.
                return;
            }

            var subTokens = CommandTokenizer.SplitValues(subCommand);
            if (subTokens.Length == 0)
            {
                return;
            }

            ReplayStageStateLine(subCommand, subTokens, fxReplayCommands, ref pendingL2dTalk, delayedNestingDepth + 1);
        }

        // Mirrors ScriptPreprocessor.TrySplitDelayedCommand for already-expanded script lines:
        // splits `<at|delay> <sec> <inner>`, and rejects malformed wrappers defensively so a
        // typo like `at` or `at 0.3` can never be replayed as if it were stage state.
        private static bool TrySplitReplayDelayedCommand(string line, out string subCommand)
        {
            subCommand = string.Empty;
            if (string.IsNullOrWhiteSpace(line))
            {
                return false;
            }

            var keywordEnd = 0;
            while (keywordEnd < line.Length && !char.IsWhiteSpace(line[keywordEnd]))
            {
                keywordEnd++;
            }

            var keyword = line.Substring(0, keywordEnd);
            if (!keyword.Equals("at", StringComparison.OrdinalIgnoreCase) &&
                !keyword.Equals("delay", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var i = keywordEnd;
            while (i < line.Length && char.IsWhiteSpace(line[i]))
            {
                i++;
            }
            if (i >= line.Length)
            {
                return false;
            }

            var secStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]))
            {
                i++;
            }

            var secStr = line.Substring(secStart, i - secStart);
            if (!float.TryParse(secStr, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                return false;
            }

            while (i < line.Length && char.IsWhiteSpace(line[i]))
            {
                i++;
            }
            if (i >= line.Length)
            {
                return false;
            }

            subCommand = line.Substring(i).Trim();
            return subCommand.Length > 0;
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
                    ReplayFilterCommand(tokens);
                    continue;
                }

                var action = tokens[1].ToLowerInvariant();
                if (action == "show" && tokens.Length >= 3)
                {
                    var key = tokens[2].Trim().ToLowerInvariant();
                    // One-shot presets are skipped on replay; only persistent FX state is rebuilt.
                    if (key == "waveshort" || key == "flash" || key == "flash_sound") continue;
                }

                bgFxFactory?.FxCommand(raw);

                if (action == "clear" || action == "reset" || (action == "hide" && tokens.Length < 3))
                {
                    // fx clear also drops the filter-bridged presets (wave/tvnoise); keep the filter in sync.
                    screenFilterEffect?.FilterCommand("filter clear 0");
                }
            }
        }

        private void ReplayBgCommand(string trimmed, string[] tokens)
        {
            if (tokens.Length < 2) return;
            var bgAction = tokens[1].ToLowerInvariant();
            if (bgAction == "spine")
            {
                bgSprFactory?.SpineBgCommand(trimmed);
                return;
            }

            if (bgAction == "set" || bgAction == "fade" || bgAction == "crossfade" || bgAction == "change")
            {
                if (tokens.Length >= 3)
                {
                    bgSprFactory?.HideActiveAllL2d();
                    imageFactory?.ImageCommand($"bg change {tokens[2]}");
                    imageFactory?.ImageCommand("bg showD");
                }
            }
            else if (bgAction == "show" || bgAction == "showd")
            {
                bgSprFactory?.HideActiveAllL2d();
                imageFactory?.ImageCommand("bg showD");
            }
            else if (bgAction == "hide" || bgAction == "hided")
            {
                bgSprFactory?.HideActiveAllL2d();
                imageFactory?.ImageCommand("bg hideD");
            }
        }

        private void ReplayCoverCommand(string[] tokens)
        {
            if (tokens.Length < 2) return;
            var coverAction = tokens[1].ToLowerInvariant();
            switch (coverAction)
            {
                case "set":
                case "setd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand($"cover setD {tokens[2]}");
                    }
                    break;
                case "add":
                case "addd":
                case "show":
                case "showd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand($"cover showD {string.Join(" ", tokens, 2, tokens.Length - 2)}");
                    }
                    else
                    {
                        imageFactory?.ImageCommand("cover showD");
                    }
                    break;
                case "hide":
                case "hided":
                    imageFactory?.ImageCommand(tokens.Length >= 3 ? $"cover hideD {tokens[2]}" : "cover hideD");
                    break;
                case "pos":
                case "move":
                    if (tokens.Length >= 4)
                    {
                        var args = tokens.Length >= 5 && !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                            ? $"{tokens[2]} {tokens[3]} {tokens[4]} 0"
                            : $"{tokens[2]} {tokens[3]} 0";
                        imageFactory?.ImageCommand($"cover pos {args}");
                    }
                    break;
                case "scale":
                    if (tokens.Length >= 3)
                    {
                        var args = tokens.Length >= 4 && !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                            ? $"{tokens[2]} {tokens[3]} 0"
                            : $"{tokens[2]} 0";
                        imageFactory?.ImageCommand($"cover scale {args}");
                    }
                    break;
                case "clear":
                    imageFactory?.ImageCommand("cover clear");
                    break;
            }
        }

        private void ReplayFilterCommand(string[] tokens)
        {
            if (tokens.Length < 2 || screenFilterEffect == null) return;
            var sub = tokens[1].ToLowerInvariant();
            if (sub == "flash" || sub == "waveshort") return;

            if (sub == "clear" || sub == "reset")
            {
                screenFilterEffect.FilterCommand("filter clear 0");
                return;
            }

            if (sub == "bg" || sub == "back")
            {
                if (tokens.Length < 3) return;
                var bgSub = tokens[2].ToLowerInvariant();
                if (bgSub == "clear" || bgSub == "reset")
                {
                    screenFilterEffect.FilterCommand("filter bg clear 0");
                    return;
                }
                if (bgSub == "tint")
                {
                    var colorTok = tokens.Length >= 4 ? tokens[3] : "red";
                    var intTok = tokens.Length >= 5 ? tokens[4] : "0.7";
                    screenFilterEffect.FilterCommand($"filter bg tint {colorTok} {intTok} 0");
                    return;
                }
                var bgVal = tokens.Length >= 4 ? tokens[3] : (bgSub == "red" ? "0.7" : "1");
                screenFilterEffect.FilterCommand($"filter bg {bgSub} {bgVal} 0");
                return;
            }

            if (sub == "tint")
            {
                var colorTok = tokens.Length >= 3 ? tokens[2] : "red";
                var intTok = tokens.Length >= 4 ? tokens[3] : "0.7";
                screenFilterEffect.FilterCommand($"filter tint {colorTok} {intTok} 0");
                return;
            }

            var val = tokens.Length >= 3 ? tokens[2] : (sub == "red" || sub == "wave" ? "0.7" : "1");
            screenFilterEffect.FilterCommand($"filter {sub} {val} 0");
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
                l2dVerb == "skin" || l2dVerb == "move" ||
                l2dVerb == "scale" || l2dVerb == "idle" ||
                l2dVerb == "bind" || l2dVerb == "unbind" ||
                l2dVerb == "autobgm")
            {
                bgSprFactory?.BgSprCommand(trimmed);
            }
        }

        private void ReplayBgmCommand(string[] tokens)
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
                    soundFactory.SoundCommand(tokens.Length > 2
                        ? $"bgm {bgmAction} {string.Join(" ", tokens, 2, tokens.Length - 2)}"
                        : $"bgm {bgmAction}");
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
                        soundFactory.SoundCommand($"bgm vol {tokens[2]}");
                    }
                    break;

                case "pause":
                    soundFactory.SoundCommand("bgm pause");
                    break;

                case "down":
                    soundFactory.SoundCommand("bgm vol 0");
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

                case "v":
                case "vol":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.AmbienceCommand($"amb vol {tokens[2]} 0");
                    }
                    break;
            }
        }

        private void ReplaySpriteCommand(string trimmed, string[] tokens, bool isOldSprSyntax, bool isImplicitSCommand)
        {
            if (sprFactory == null) return;

            if (isOldSprSyntax)
            {
                if (tokens.Length < 2) return;
                var v = tokens[1].ToLowerInvariant();
                if (v == "layout")
                {
                    sprFactory.SprCommand("spr layout 0");
                    return;
                }
                if (v == "autolayout")
                {
                    if (tokens.Length >= 3)
                    {
                        sprFactory.SprCommand(trimmed);
                    }
                    return;
                }
                if (tokens.Length < 3) return;
                ReplayNormalizedSpriteAction(tokens[2], v, tokens, 3);
                return;
            }

            if (!isImplicitSCommand)
            {
                if (tokens.Length < 2) return;
                var t1 = tokens[1].ToLowerInvariant();
                if (t1 == "layout")
                {
                    sprFactory.SprCommand("spr layout 0");
                    return;
                }
                if (t1 == "autolayout")
                {
                    if (tokens.Length >= 3)
                    {
                        sprFactory.SprCommand(trimmed);
                    }
                    return;
                }
                if ((t1 == "hide" || t1 == "hided") &&
                    tokens.Length >= 3 &&
                    tokens[2].Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    sprFactory.SprCommand("s hideD all");
                    return;
                }
                if (tokens.Length < 3) return;
                ReplayNormalizedSpriteAction(tokens[1], tokens[2].ToLowerInvariant(), tokens, 3);
                return;
            }

            if (tokens.Length < 2) return;
            ReplayNormalizedSpriteAction(tokens[0], tokens[1].ToLowerInvariant(), tokens, 2);
        }

        private void ReplayNormalizedSpriteAction(string id, string verb, string[] tokens, int argStart)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(verb)) return;

            switch (verb)
            {
                case "emo":
                case "emoinit":
                case "jump":
                case "hophop":
                case "greeting":
                case "stiff":
                case "shake":
                case "shakex":
                case "shakey":
                    break;

                case "show":
                case "showd":
                case "ar":
                case "al":
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"spr showD {id} {tokens[argStart]}"
                        : $"spr showD {id}");
                    break;

                case "hide":
                case "hided":
                case "dl":
                case "dr":
                case "falldownl":
                case "falldownr":
                case "falldownleft":
                case "falldownright":
                case "falldownlauto":
                case "falldownrauto":
                case "falldownleftauto":
                case "falldownrightauto":
                    sprFactory.SprCommand($"spr hideD {id}");
                    break;

                case "move":
                case "movex":
                    if (tokens.Length > argStart)
                    {
                        sprFactory.SprCommand($"s {id} x {tokens[argStart]}");
                    }
                    break;

                case "movey":
                    if (tokens.Length > argStart)
                    {
                        sprFactory.SprCommand($"s {id} y {tokens[argStart]}");
                    }
                    break;

                case "close":
                case "closed":
                    // Jump replay: land instantly, never replay the 0.7s zoom animation.
                    sprFactory.SprCommand($"s {id} closeD");
                    break;

                case "back":
                case "backd":
                    sprFactory.SprCommand($"s {id} backD");
                    break;

                case "pos":
                case "slot":
                case "x":
                case "y":
                case "z":
                case "state":
                case "skin":
                case "hl":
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
                        ? $"s {id} {verb} {string.Join(" ", tokens, argStart, tokens.Length - argStart)}"
                        : $"s {id} {verb}");
                    break;
            }
        }

        private void ReplayTextCommand(string[] tokens)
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
        }

        private void ApplyDialogueDisplayMode()
        {
            var frameless = dialogueDisplayMode == DialogueDisplayMode.Frameless ||
                            (dialogueDisplayMode == DialogueDisplayMode.Auto &&
                             bgSprFactory != null &&
                             bgSprFactory.HasActiveL2d());
            textArea?.SetFramelessMode(frameless);
        }
    }
}

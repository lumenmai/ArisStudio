using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio
{
    public partial class MainControl : MonoBehaviour
    {
        private sealed class PendingDelayedCue
        {
            public int Id;
            public string SubCommand;
            public string LinePrefix;
            public Coroutine Routine;
        }

        private int nextDelayedCueId;
        private readonly List<PendingDelayedCue> pendingDelayedCues = new List<PendingDelayedCue>();

        private void HandleDelayedCommand(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var trimmed = text.Trim();
            var i = 0;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var secStart = i;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            var secStr = trimmed.Substring(secStart, i - secStart);
            if (!float.TryParse(secStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var delaySeconds))
            {
                debugConsole?.PrintLog($"<color=yellow>Invalid delay seconds in command: {text}</color>");
                return;
            }

            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var subCommand = trimmed.Substring(i).Trim();
            if (string.IsNullOrEmpty(subCommand)) return;

            var linePrefix = FormatCurrentSourceLinePrefix();
            if (IsBlockedDelayedSubCommand(subCommand))
            {
                var msg = $"{linePrefix}Ignored blocking/flow-control command inside at/delay: '{subCommand}'";
                Debug.LogWarning(msg);
                debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                return;
            }

            if (delaySeconds <= 0f)
            {
                ExecuteDelayedSubCommand(subCommand, linePrefix);
                return;
            }

            var cue = new PendingDelayedCue
            {
                Id = ++nextDelayedCueId,
                SubCommand = subCommand,
                LinePrefix = linePrefix
            };
            pendingDelayedCues.Add(cue);
            cue.Routine = StartCoroutine(RunDelayedCommandCoroutine(cue.Id, delaySeconds, subCommand, scheduleSessionVersion, linePrefix));
        }

        private void ClearPendingDelayedCues()
        {
            for (var i = 0; i < pendingDelayedCues.Count; i++)
            {
                var cue = pendingDelayedCues[i];
                if (cue != null && cue.Routine != null)
                {
                    StopCoroutine(cue.Routine);
                }
            }
            pendingDelayedCues.Clear();
        }

        private void FlushPendingDelayedCues()
        {
            if (pendingDelayedCues.Count == 0) return;

            var snapshot = new PendingDelayedCue[pendingDelayedCues.Count];
            pendingDelayedCues.CopyTo(snapshot, 0);
            pendingDelayedCues.Clear();

            for (var i = 0; i < snapshot.Length; i++)
            {
                var cue = snapshot[i];
                if (cue == null) continue;
                if (cue.Routine != null)
                {
                    StopCoroutine(cue.Routine);
                }
                ExecuteDelayedSubCommand(cue.SubCommand, cue.LinePrefix);
            }
        }

        private static bool IsBlockedDelayedSubCommand(string subCommand)
        {
            if (string.IsNullOrWhiteSpace(subCommand)) return true;
            var trimmed = subCommand.TrimStart();
            if (trimmed.StartsWith("=", StringComparison.Ordinal)) return true;

            var tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return true;

            var cmd = tokens[0].ToLowerInvariant();
            switch (cmd)
            {
                case "wait":
                case "jump":
                case "loop":
                case "bookmark":
                case "target":
                case "changetxt":
                case "end":
                case "t":
                case "txt":
                case "tc":
                case "th":
                case "st":
                case "stm":
                case "str":
                case "button":
                case "buttons":
                case "banner":
                case "banner2":
                case "nextepisode":
                case "load":
                case "char":
                    return true;

                case "l2d":
                case "bgs":
                    return tokens.Length >= 2 && tokens[1].Equals("wait", StringComparison.OrdinalIgnoreCase);

                default:
                    return false;
            }
        }

        private void ExecuteDelayedSubCommand(string subCommand, string sourceLinePrefix)
        {
            // Snapshot and restore main playback loop state so async delayed cues never corrupt blocking/line flow.
            var savedPlaying = isPlaying;
            var savedWaiting = isWaiting;
            var savedWaitingL2d = isWaitingL2dTimeline;
            var savedSelecting = isSelecting;
            var savedBanner = isBanner;
            var savedLine = runLineNumber;
            var savedVoiceFlag = voiceTriggeredInCurrentBeat;

            try
            {
                ParseTextIntoCommand(subCommand);
            }
            catch (Exception e)
            {
                debugConsole?.PrintLog($"{sourceLinePrefix}{e.Message}");
                if (!string.IsNullOrEmpty(sourceLinePrefix))
                {
                    Debug.LogError($"{sourceLinePrefix}Delayed command exception for '{subCommand}': {e}");
                }
                else
                {
                    Debug.LogException(e);
                }
            }
            finally
            {
                isPlaying = savedPlaying;
                isWaiting = savedWaiting;
                isWaitingL2dTimeline = savedWaitingL2d;
                isSelecting = savedSelecting;
                isBanner = savedBanner;
                runLineNumber = savedLine;
                voiceTriggeredInCurrentBeat = savedVoiceFlag;
            }
        }

        private IEnumerator RunDelayedCommandCoroutine(int cueId, float delaySeconds, string subCommand, int expectedSessionVersion, string sourceLinePrefix)
        {
            var elapsed = 0f;
            while (elapsed < delaySeconds)
            {
                if (expectedSessionVersion != scheduleSessionVersion) yield break;
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (expectedSessionVersion != scheduleSessionVersion) yield break;

            for (var i = 0; i < pendingDelayedCues.Count; i++)
            {
                if (pendingDelayedCues[i].Id == cueId)
                {
                    pendingDelayedCues.RemoveAt(i);
                    break;
                }
            }

            ExecuteDelayedSubCommand(subCommand, sourceLinePrefix);
        }

        #region UI Visibility

        private CanvasGroup EnsureTextAreaCanvasGroup()
        {
            if (textArea == null) return null;
            if (textAreaCanvasGroup == null)
            {
                textAreaCanvasGroup = textArea.GetComponent<CanvasGroup>() ?? textArea.gameObject.AddComponent<CanvasGroup>();
            }
            return textAreaCanvasGroup;
        }

        private CanvasGroup EnsureMenuCanvasGroup()
        {
            if (menuGo == null) return null;
            if (menuCanvasGroup == null)
            {
                menuCanvasGroup = menuGo.GetComponent<CanvasGroup>() ?? menuGo.AddComponent<CanvasGroup>();
            }
            return menuCanvasGroup;
        }

        private void StopTextAreaFade()
        {
            if (textAreaFadeCoroutine != null)
            {
                StopCoroutine(textAreaFadeCoroutine);
                textAreaFadeCoroutine = null;
            }
        }

        private void StopMenuFade()
        {
            if (menuFadeCoroutine != null)
            {
                StopCoroutine(menuFadeCoroutine);
                menuFadeCoroutine = null;
            }
        }

        private void RestoreTextAreaCanvasGroupForDialogue()
        {
            StopTextAreaFade();
            var cg = EnsureTextAreaCanvasGroup();
            if (cg != null)
            {
                cg.alpha = 1f;
                cg.interactable = true;
                cg.blocksRaycasts = true;
            }
        }

        private void SetTextAreaVisibleImmediate(bool visible)
        {
            StopTextAreaFade();
            if (textArea == null) return;
            var cg = EnsureTextAreaCanvasGroup();
            if (visible)
            {
                textArea.gameObject.SetActive(true);
                if (cg != null)
                {
                    cg.alpha = 1f;
                    cg.interactable = true;
                    cg.blocksRaycasts = true;
                }
            }
            else
            {
                if (cg != null)
                {
                    cg.alpha = 0f;
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
                textArea.gameObject.SetActive(false);
            }
        }

        private void SetMenuVisibleImmediate(bool visible)
        {
            StopMenuFade();
            if (menuGo == null) return;
            var cg = EnsureMenuCanvasGroup();
            if (visible)
            {
                menuGo.SetActive(true);
                if (cg != null)
                {
                    cg.alpha = 1f;
                    cg.interactable = true;
                    cg.blocksRaycasts = true;
                }
            }
            else
            {
                if (cg != null)
                {
                    cg.alpha = 0f;
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
                menuGo.SetActive(false);
            }
        }

        private void FadeTextAreaVisibility(bool show, float duration)
        {
            if (textArea == null) return;
            if (duration <= 0f || !isActiveAndEnabled)
            {
                SetTextAreaVisibleImmediate(show);
                return;
            }

            StopTextAreaFade();
            var cg = EnsureTextAreaCanvasGroup();
            if (cg == null)
            {
                textArea.gameObject.SetActive(show);
                return;
            }

            if (show)
            {
                if (!textArea.gameObject.activeSelf)
                {
                    cg.alpha = 0f;
                    textArea.gameObject.SetActive(true);
                }
                cg.interactable = true;
                cg.blocksRaycasts = true;
                textAreaFadeCoroutine = StartCoroutine(FadeCanvasGroupRoutine(cg, textArea.gameObject, 1f, duration, deactivateOnEnd: false, isTextArea: true));
            }
            else
            {
                cg.interactable = false;
                cg.blocksRaycasts = false;
                if (!textArea.gameObject.activeSelf)
                {
                    cg.alpha = 0f;
                    return;
                }
                textAreaFadeCoroutine = StartCoroutine(FadeCanvasGroupRoutine(cg, textArea.gameObject, 0f, duration, deactivateOnEnd: true, isTextArea: true));
            }
        }

        private void FadeMenuVisibility(bool show, float duration)
        {
            if (menuGo == null) return;
            if (duration <= 0f || !isActiveAndEnabled)
            {
                SetMenuVisibleImmediate(show);
                return;
            }

            StopMenuFade();
            var cg = EnsureMenuCanvasGroup();
            if (cg == null)
            {
                menuGo.SetActive(show);
                return;
            }

            if (show)
            {
                if (!menuGo.activeSelf)
                {
                    cg.alpha = 0f;
                    menuGo.SetActive(true);
                }
                cg.interactable = true;
                cg.blocksRaycasts = true;
                menuFadeCoroutine = StartCoroutine(FadeCanvasGroupRoutine(cg, menuGo, 1f, duration, deactivateOnEnd: false, isTextArea: false));
            }
            else
            {
                cg.interactable = false;
                cg.blocksRaycasts = false;
                if (!menuGo.activeSelf)
                {
                    cg.alpha = 0f;
                    return;
                }
                menuFadeCoroutine = StartCoroutine(FadeCanvasGroupRoutine(cg, menuGo, 0f, duration, deactivateOnEnd: true, isTextArea: false));
            }
        }

        private IEnumerator FadeCanvasGroupRoutine(
            CanvasGroup cg,
            GameObject targetGo,
            float targetAlpha,
            float duration,
            bool deactivateOnEnd,
            bool isTextArea)
        {
            var startAlpha = cg != null ? cg.alpha : (deactivateOnEnd ? 1f : 0f);
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (cg == null || targetGo == null) break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                cg.alpha = Mathf.Lerp(startAlpha, targetAlpha, t);
                yield return null;
            }

            if (cg != null)
            {
                cg.alpha = targetAlpha;
                if (!deactivateOnEnd)
                {
                    cg.interactable = true;
                    cg.blocksRaycasts = true;
                }
            }

            if (deactivateOnEnd && targetGo != null)
            {
                targetGo.SetActive(false);
            }

            if (isTextArea)
            {
                textAreaFadeCoroutine = null;
            }
            else
            {
                menuFadeCoroutine = null;
            }
        }

        private void ResetUiVisibility()
        {
            StopTextAreaFade();
            StopMenuFade();
            topBarPopup?.ResetAll();
            uiMenuHidden = false;
            uiTextHidden = false;
            uiHotkeyHidden = false;
            uiTextWasActiveBeforeHide = false;
            uiTextWasActiveBeforeHotkey = false;
            uiLabelWasActiveBeforeHotkey = false;
            l2dAutoHidUi = false;

            if (menuGo != null)
            {
                SetMenuVisibleImmediate(true);
            }
            var cg = EnsureTextAreaCanvasGroup();
            if (cg != null)
            {
                cg.alpha = 1f;
                cg.interactable = true;
                cg.blocksRaycasts = true;
            }
        }

        public void UiCommand(string text)
        {
            var tokens = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var action = tokens[1].ToLowerInvariant();
            var scope = tokens.Length >= 3 ? tokens[2].ToLowerInvariant() : "all";

            switch (action)
            {
                case "hide":
                    l2dAutoHidUi = false;
                    ApplyUiHide(scope, immediate: false);
                    break;
                case "hided":
                    l2dAutoHidUi = false;
                    ApplyUiHide(scope, immediate: true);
                    break;
                case "show":
                    l2dAutoHidUi = false;
                    ApplyUiShow(scope, immediate: false);
                    break;
                case "showd":
                    l2dAutoHidUi = false;
                    ApplyUiShow(scope, immediate: true);
                    break;
                case "toggle":
                    ToggleUiVisibility();
                    break;
            }
        }

        public void SetL2dAutoHideUi(bool hide)
        {
            if (hide)
            {
                l2dAutoHidUi = true;
                ApplyUiHide("all", immediate: false);
            }
            else if (l2dAutoHidUi)
            {
                l2dAutoHidUi = false;
                uiTextWasActiveBeforeHide = false;
                ApplyUiShow("all", immediate: false);
            }
        }

        public void ToggleUiVisibility()
        {
            if (topBarPopup != null)
            {
                if (topBarPopup.IsFrontUiHidden)
                {
                    topBarPopup.RestoreFrontUi(playSfx: true);
                    debugConsole?.PrintLog("UI Restored");
                }
                else
                {
                    soundFactory?.PlayUiClickSfx();
                    topBarPopup.HideFrontUi();
                    debugConsole?.PrintLog("UI Hidden (Press H to restore)");
                }
                return;
            }

            if (!uiHotkeyHidden)
            {
                uiHotkeyHidden = true;
                uiTextWasActiveBeforeHotkey = textArea != null && textArea.gameObject.activeSelf;
                uiLabelWasActiveBeforeHotkey = label != null && label.gameObject.activeSelf;

                FadeMenuVisibility(false, UiFadeDuration);
                FadeTextAreaVisibility(false, UiFadeDuration);
                if (label != null) label.gameObject.SetActive(false);

                debugConsole?.PrintLog("UI Hidden (Press H to restore)");
            }
            else
            {
                uiHotkeyHidden = false;

                if (menuGo != null && !uiMenuHidden)
                {
                    FadeMenuVisibility(true, UiFadeDuration);
                }
                if (textArea != null && uiTextWasActiveBeforeHotkey && !uiTextHidden)
                {
                    FadeTextAreaVisibility(true, UiFadeDuration);
                }
                if (label != null && uiLabelWasActiveBeforeHotkey)
                {
                    label.gameObject.SetActive(true);
                }

                debugConsole?.PrintLog("UI Restored");
            }
        }

        private void ApplyUiHide(string scope, bool immediate)
        {
            if (scope == "all" || scope == "menu")
            {
                uiMenuHidden = true;
                if (immediate)
                {
                    SetMenuVisibleImmediate(false);
                }
                else
                {
                    FadeMenuVisibility(false, UiFadeDuration);
                }
            }

            if (scope == "all" || scope == "text")
            {
                if (textArea != null && textArea.gameObject.activeSelf)
                {
                    uiTextWasActiveBeforeHide = true;
                    if (immediate)
                    {
                        SetTextAreaVisibleImmediate(false);
                    }
                    else
                    {
                        FadeTextAreaVisibility(false, UiFadeDuration);
                    }
                }
                uiTextHidden = true;
            }

            if (scope == "all" && label != null)
            {
                label.gameObject.SetActive(false);
            }
        }

        private void ApplyUiShow(string scope, bool immediate)
        {
            if (scope == "all")
            {
                uiHotkeyHidden = false;
            }

            if (scope == "all" || scope == "menu")
            {
                uiMenuHidden = false;
                if (menuGo != null && !uiHotkeyHidden)
                {
                    if (immediate)
                    {
                        SetMenuVisibleImmediate(true);
                    }
                    else
                    {
                        FadeMenuVisibility(true, UiFadeDuration);
                    }
                }
            }

            if (scope == "all" || scope == "text")
            {
                uiTextHidden = false;
                if (textArea != null && uiTextWasActiveBeforeHide && !uiHotkeyHidden)
                {
                    if (immediate)
                    {
                        SetTextAreaVisibleImmediate(true);
                    }
                    else
                    {
                        FadeTextAreaVisibility(true, UiFadeDuration);
                    }
                    uiTextWasActiveBeforeHide = false;
                }
            }
        }

        #endregion

        private struct SubtitleNumericToken
        {
            public float FloatVal;
            public int IntVal;
            public bool IsInt;
            public bool HasSignOrDecimal;
            public bool AppearedAfterMode;
        }

        private void HandleSubtitleCommand(string text, TextAnchor defaultAlignment)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var i = 0;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return;

            var remainder = text.Substring(i).Trim();
            if (remainder.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                subtitleOverlay?.Clear();
                return;
            }

            var remTokens = remainder.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (remTokens.Length >= 1 && remTokens[0].Equals("fadeout", StringComparison.OrdinalIgnoreCase))
            {
                var dur = 2.0f;
                if (remTokens.Length >= 2 &&
                    float.TryParse(remTokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDur))
                {
                    dur = parsedDur;
                }

                subtitleOverlay?.FadeOut(dur);
                return;
            }

            var backtickIdx = text.IndexOf('`', i);
            var doubleQuoteIdx = text.IndexOf('"', i);
            var openIdx = -1;
            var quoteChar = '\0';

            if (backtickIdx >= 0 && (doubleQuoteIdx < 0 || backtickIdx < doubleQuoteIdx))
            {
                openIdx = backtickIdx;
                quoteChar = '`';
            }
            else if (doubleQuoteIdx >= 0)
            {
                openIdx = doubleQuoteIdx;
                quoteChar = '"';
            }

            if (openIdx < 0)
            {
                return;
            }

            OnEnterNewDialogueBeat();

            var closeIdx = -1;
            string content;
            if (quoteChar == '`')
            {
                closeIdx = text.IndexOf('`', openIdx + 1);
                content = closeIdx >= 0
                    ? text.Substring(openIdx + 1, closeIdx - openIdx - 1)
                    : text.Substring(openIdx + 1);
            }
            else
            {
                var sb = new StringBuilder();
                for (var p = openIdx + 1; p < text.Length; p++)
                {
                    if (text[p] == '\\' && p + 1 < text.Length && (text[p + 1] == '"' || text[p + 1] == '\\'))
                    {
                        sb.Append(text[++p]);
                        continue;
                    }
                    if (text[p] == '"')
                    {
                        closeIdx = p;
                        break;
                    }
                    sb.Append(text[p]);
                }
                content = sb.ToString();
            }

            var headerPart = text.Substring(i, openIdx - i).Trim();
            var trailerPart = closeIdx >= 0 && closeIdx + 1 < text.Length ? text.Substring(closeIdx + 1).Trim() : string.Empty;
            var combinedMeta = string.IsNullOrEmpty(trailerPart)
                ? headerPart
                : (string.IsNullOrEmpty(headerPart) ? trailerPart : headerPart + " " + trailerPart);
            var headerTokens = string.IsNullOrEmpty(combinedMeta)
                ? Array.Empty<string>()
                : combinedMeta.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            var alignment = defaultAlignment;
            var isCenteredLayout = defaultAlignment == TextAnchor.MiddleCenter;
            var x = 0f;
            var y = 0f;
            var mode = "instant";
            var fontSize = 46;
            var slotIndex = -1;
            var clearExisting = false;
            var hasExplicitX = false;
            var hasExplicitY = false;
            var hasExplicitSize = false;
            var sawMode = false;
            var numericTokens = new List<SubtitleNumericToken>();

            foreach (var rawTok in headerTokens)
            {
                var eqIdx = rawTok.IndexOf('=');
                if (eqIdx > 0 && eqIdx < rawTok.Length - 1)
                {
                    var key = rawTok.Substring(0, eqIdx).Trim().ToLowerInvariant();
                    var val = rawTok.Substring(eqIdx + 1).Trim();
                    if (key == "x" && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedX))
                    {
                        x = parsedX;
                        hasExplicitX = true;
                        continue;
                    }
                    if (key == "y" && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedY))
                    {
                        y = parsedY;
                        hasExplicitY = true;
                        continue;
                    }
                    if (key == "size" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize) && parsedSize > 0)
                    {
                        fontSize = parsedSize;
                        hasExplicitSize = true;
                        continue;
                    }
                    if (key == "slot" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSlot))
                    {
                        slotIndex = Mathf.Clamp(parsedSlot, 0, 9);
                        continue;
                    }
                    if (key == "align" || key == "alignment")
                    {
                        switch (val.ToLowerInvariant())
                        {
                            case "left":
                            case "l":
                                alignment = TextAnchor.MiddleLeft;
                                break;
                            case "center":
                            case "middle":
                            case "c":
                            case "m":
                                alignment = TextAnchor.MiddleCenter;
                                break;
                            case "right":
                            case "r":
                                alignment = TextAnchor.MiddleRight;
                                break;
                        }
                        continue;
                    }
                    if (key == "clear" || key == "replace")
                    {
                        var lowerClear = val.ToLowerInvariant();
                        clearExisting = lowerClear == "true" || lowerClear == "1" || lowerClear == "on" || lowerClear == "yes";
                        continue;
                    }
                    if (key == "mode")
                    {
                        var lowerMode = val.ToLowerInvariant();
                        if (lowerMode == "instant" || lowerMode == "serial" || lowerMode == "smooth")
                        {
                            mode = lowerMode;
                            sawMode = true;
                            continue;
                        }
                    }
                }

                var lowerTok = rawTok.ToLowerInvariant();
                if (lowerTok == "instant" || lowerTok == "serial" || lowerTok == "smooth")
                {
                    mode = lowerTok;
                    sawMode = true;
                    continue;
                }
                if (lowerTok == "solo" || lowerTok == "replace")
                {
                    clearExisting = true;
                    continue;
                }

                if (float.TryParse(rawTok, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatVal))
                {
                    var isInt = int.TryParse(rawTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal);
                    var hasSignOrDecimal = rawTok[0] == '+' || rawTok[0] == '-' || rawTok.IndexOf('.') >= 0;
                    numericTokens.Add(new SubtitleNumericToken
                    {
                        FloatVal = floatVal,
                        IntVal = intVal,
                        IsInt = isInt,
                        HasSignOrDecimal = hasSignOrDecimal,
                        AppearedAfterMode = sawMode
                    });
                }
            }

            if (!isCenteredLayout)
            {
                var numIdx = 0;
                if (!hasExplicitX && numIdx < numericTokens.Count)
                {
                    x = numericTokens[numIdx++].FloatVal;
                }
                if (!hasExplicitY && numIdx < numericTokens.Count)
                {
                    y = numericTokens[numIdx++].FloatVal;
                }
                if (!hasExplicitSize && numIdx < numericTokens.Count)
                {
                    var sizeTok = numericTokens[numIdx];
                    var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                    if (candidateSize > 0)
                    {
                        fontSize = candidateSize;
                    }
                }
            }
            else
            {
                if (!hasExplicitX) x = 0f;
                if (!hasExplicitY && !hasExplicitSize)
                {
                    if (numericTokens.Count >= 2)
                    {
                        y = numericTokens[0].FloatVal;
                        var sizeTok = numericTokens[1];
                        var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                        if (candidateSize > 0)
                        {
                            fontSize = candidateSize;
                        }
                    }
                    else if (numericTokens.Count == 1)
                    {
                        var tok = numericTokens[0];
                        var isSizeToken = tok.AppearedAfterMode &&
                                          !tok.HasSignOrDecimal &&
                                          tok.IsInt &&
                                          tok.IntVal >= 12 &&
                                          tok.IntVal <= 120;
                        if (isSizeToken)
                        {
                            fontSize = tok.IntVal;
                        }
                        else
                        {
                            y = tok.FloatVal;
                        }
                    }
                }
                else if (!hasExplicitY && numericTokens.Count >= 1)
                {
                    y = numericTokens[0].FloatVal;
                }
                else if (!hasExplicitSize && numericTokens.Count >= 1)
                {
                    var sizeTok = numericTokens[0];
                    var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                    if (candidateSize > 0)
                    {
                        fontSize = candidateSize;
                    }
                }
            }

            if (textArea != null)
            {
                if (isTyping)
                {
                    textArea.PlayAllText();
                }
                if (textArea.gameObject.activeSelf)
                {
                    SetTextAreaVisibleImmediate(false);
                }
            }

            subtitleOverlay?.ShowSubtitle(x, y, alignment, mode, fontSize, content, slotIndex, clearExisting);
            dialogueLog?.AddDialogue(string.Empty, string.Empty, content);
            isPlaying = false;
        }

        #region Official Script Extensions (ZMC / User / Option / Auto UI)

        private static bool HasL2dBgPresetToken(string[] l2dTokens)
        {
            if (l2dTokens == null || l2dTokens.Length < 4) return false;
            for (var i = 3; i < l2dTokens.Length; i++)
            {
                var tok = l2dTokens[i];
                if (tok.Equals("bg", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("preset=bg", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryExtractZmcAnchor(string firstToken, out string anchor)
        {
            anchor = null;
            if (string.IsNullOrEmpty(firstToken)) return false;

            var semiIdx = firstToken.IndexOf(';');
            var head = semiIdx >= 0 ? firstToken.Substring(0, semiIdx) : firstToken;
            if (head.StartsWith("#", StringComparison.Ordinal))
            {
                head = head.Substring(1);
            }

            var lower = head.ToLowerInvariant();
            switch (lower)
            {
                case "zmc":
                case "zmlt":
                case "zmlb":
                case "zmrt":
                case "zmrb":
                    anchor = lower;
                    return true;
                default:
                    return false;
            }
        }

        private void HandleZmcCommand(string trimmed, bool forceInstant)
        {
            if (cameraController == null || string.IsNullOrWhiteSpace(trimmed)) return;

            // Support both official semicolon syntax (`#zmc;move;posX,posY;sizeX;dur`)
            // and ArisStudio whitespace syntax (`zmc instant posX posY sizeX` / `zmc move posX,posY sizeX dur`).
            var isSemicolonFormat = trimmed.IndexOf(';') >= 0;
            var rawParts = isSemicolonFormat
                ? trimmed.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                : trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (rawParts.Length == 0 || !TryExtractZmcAnchor(rawParts[0].Trim(), out var anchor)) return;

            var instant = forceInstant;
            var smooth = false;
            var duration = 1.0f;
            var posX = 0f;
            var posY = 0f;
            var sizeX = OfficialScenarioSpace.ReferenceDesignWidth;

            var idx = 1;
            if (idx < rawParts.Length)
            {
                var modeTok = rawParts[idx].Trim().ToLowerInvariant();
                if (modeTok == "instant" || modeTok == "set" || modeTok == "snap")
                {
                    instant = true;
                    duration = 0f;
                    idx++;
                }
                else if (modeTok == "smooth" || modeTok == "ease")
                {
                    smooth = true;
                    if (!forceInstant) instant = false;
                    idx++;
                }
                else if (modeTok == "move" || modeTok == "slide" || modeTok == "linear")
                {
                    smooth = false;
                    if (!forceInstant) instant = false;
                    idx++;
                }
                else if (modeTok == "reset")
                {
                    idx++;
                    var resetDur = 0.5f;
                    var resetSmooth = false;
                    for (var r = idx; r < rawParts.Length; r++)
                    {
                        var rTok = rawParts[r].Trim();
                        if (rTok.Equals("smooth", StringComparison.OrdinalIgnoreCase) ||
                            rTok.Equals("ease", StringComparison.OrdinalIgnoreCase))
                        {
                            resetSmooth = true;
                        }
                        else if (float.TryParse(rTok, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedResetDur))
                        {
                            resetDur = NormalizeZmcDuration(parsedResetDur, isSemicolonFormat);
                        }
                    }
                    if (forceInstant || resetDur <= 0f)
                    {
                        cameraController.ApplyZmc("zmc", true, 0f, 0f, 0f, OfficialScenarioSpace.ReferenceDesignWidth, resetSmooth);
                    }
                    else
                    {
                        cameraController.ApplyZmc("zmc", false, resetDur, 0f, 0f, OfficialScenarioSpace.ReferenceDesignWidth, resetSmooth);
                    }
                    return;
                }
            }

            // Collect remaining numeric args (splitting comma-separated `posX,posY` pairs) and optional smooth/linear keywords.
            var nums = new List<float>(4);
            for (var p = idx; p < rawParts.Length; p++)
            {
                var part = rawParts[p].Trim();
                if (string.IsNullOrEmpty(part)) continue;
                if (part.Equals("smooth", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("ease", StringComparison.OrdinalIgnoreCase))
                {
                    smooth = true;
                    continue;
                }
                if (part.Equals("linear", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("slide", StringComparison.OrdinalIgnoreCase))
                {
                    smooth = false;
                    continue;
                }
                var subParts = part.Split(',');
                for (var s = 0; s < subParts.Length; s++)
                {
                    var valStr = subParts[s].Trim();
                    if (float.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    {
                        nums.Add(num);
                    }
                }
            }

            if (nums.Count >= 2)
            {
                posX = nums[0];
                posY = nums[1];
            }
            if (nums.Count >= 3)
            {
                sizeX = nums[2];
            }
            if (nums.Count >= 4)
            {
                duration = NormalizeZmcDuration(nums[3], isSemicolonFormat);
                if (duration <= 0f) instant = true;
            }
            else if (instant)
            {
                duration = 0f;
            }

            if (forceInstant)
            {
                instant = true;
                duration = 0f;
            }

            cameraController.ApplyZmc(anchor, instant, duration, posX, posY, sizeX, smooth);
        }

        private static float NormalizeZmcDuration(float rawDuration, bool isSemicolonFormat)
        {
            if (rawDuration <= 0f) return 0f;
            // Official semicolon syntax sometimes specifies duration in milliseconds (e.g. 500, 1000).
            if (isSemicolonFormat && rawDuration > 30f)
            {
                return rawDuration / 1000f;
            }
            return rawDuration;
        }

        private void HandleUserCommand(string trimmed)
        {
            if (string.IsNullOrWhiteSpace(trimmed)) return;
            var i = 0;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var keyStart = i;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            var key = trimmed.Substring(keyStart, i - keyStart).ToLowerInvariant();
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var value = trimmed.Substring(i).Trim();
            if (value.Length >= 2 &&
                ((value[0] == '`' && value[value.Length - 1] == '`') ||
                 (value[0] == '"' && value[value.Length - 1] == '"')))
            {
                value = value.Substring(1, value.Length - 2).Trim();
            }

            if (string.IsNullOrEmpty(value)) return;

            if (key == "name" || key == "username")
            {
                PlayerUserName = value;
                debugConsole?.PrintLog($"User Name: <color=lime>{PlayerUserName}</color>");
            }
            else if (key == "callname" || key == "call")
            {
                PlayerCallName = value;
                debugConsole?.PrintLog($"User CallName: <color=lime>{PlayerCallName}</color>");
            }
        }

        private void HandleOptionCommand(string[] tokens, bool logToConsole)
        {
            if (tokens == null || tokens.Length < 3) return;
            if (tokens[1].Equals("showscript", StringComparison.OrdinalIgnoreCase))
            {
                var flag = tokens[2].ToLowerInvariant();
                if (flag == "on" || flag == "true")
                {
                    optionShowScriptOnSelection = true;
                    if (logToConsole) debugConsole?.PrintLog("Option ShowScript: <color=lime>ON</color>");
                }
                else if (flag == "off" || flag == "false")
                {
                    optionShowScriptOnSelection = false;
                    if (logToConsole) debugConsole?.PrintLog("Option ShowScript: <color=lime>OFF</color>");
                }
            }
        }

        private void HandleSkipMetadataCommand(string trimmed, bool logToConsole)
        {
            if (string.IsNullOrWhiteSpace(trimmed)) return;
            var i = 0;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var keyStart = i;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            var key = trimmed.Substring(keyStart, i - keyStart).ToLowerInvariant();
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var value = trimmed.Substring(i).Trim();
            if (value.Length >= 2 &&
                ((value[0] == '`' && value[value.Length - 1] == '`') ||
                 (value[0] == '"' && value[value.Length - 1] == '"')))
            {
                value = value.Substring(1, value.Length - 2).Trim();
            }

            value = value.Replace("<br>", "\n").Replace("\\n", "\n");
            if (string.IsNullOrWhiteSpace(value)) return;

            if (key == "title")
            {
                skipPopupTitle = value;
                if (logToConsole) debugConsole?.PrintLog($"Skip Title: <color=lime>{skipPopupTitle}</color>");
            }
            else if (key == "summary")
            {
                skipPopupSummary = value;
                if (logToConsole) debugConsole?.PrintLog("Skip Summary updated.");
            }
        }

        public string GetSkipPopupTitle()
        {
            var raw = !string.IsNullOrWhiteSpace(skipPopupTitle)
                ? skipPopupTitle
                : (!string.IsNullOrWhiteSpace(currentScriptName) ? currentScriptName : "跳过剧情");
            return RichText.StringExt.PreprocessScenarioText(raw, out _, out _);
        }

        public string GetSkipPopupSummary()
        {
            var raw = !string.IsNullOrWhiteSpace(skipPopupSummary)
                ? skipPopupSummary
                : "确定要跳过当前剧情并直接前往结尾吗？";
            return RichText.StringExt.PreprocessScenarioText(raw, out _, out _);
        }

        public void SkipToScenarioEnd()
        {
            SetAuto(false);
            SyncAutoButtonUi(false);

            FlushPendingDelayedCues();
            SnapActiveStageTransitions(includeEnding: false);

            isWaiting = false;
            isWaitingScenarioVideo = false;
            waitTimer = 0f;
            if (isWaitingL2dTimeline)
            {
                bgSprFactory?.SkipActiveTimeline();
                isWaitingL2dTimeline = false;
            }

            if (isSelecting)
            {
                isSelecting = false;
                selectButton?.Initialize();
            }

            if (isBanner)
            {
                isBannerClosing = false;
                isBanner = false;
                banner?.CloseBannerImmediate();
            }

            subtitleOverlay?.Clear();
            if (isTyping)
            {
                textArea?.PlayAllText();
                isTyping = false;
            }

            StopPreviousBeatVoice();
            RestoreFrontUiForDialogueBeat();

            if (TryFindSkipTargetLine(out var skipTargetLine))
            {
                runLineNumber = skipTargetLine;
                UpdateCurrentSourceLineNumber(skipTargetLine, currentSourceLineNumber);
                isPlaying = true;
                debugConsole?.PrintLog("Skip: <color=lime>target skip</color>");
                return;
            }

            var endLine = FindNextEndCommandLine(Mathf.Max(0, runLineNumber));
            if (endLine < 0)
            {
                endLine = FindNextEndCommandLine(0);
            }

            if (endLine >= 0)
            {
                SetTextAreaVisibleImmediate(false);
                if (label != null) label.gameObject.SetActive(false);
                runLineNumber = endLine;
                UpdateCurrentSourceLineNumber(endLine, currentSourceLineNumber);
                isPlaying = true;
                debugConsole?.PrintLog($"Skip: <color=lime>end (line {endLine})</color>");
                return;
            }

            // No target skip and no end command: smoothly finish at script end.
            SetTextAreaVisibleImmediate(false);
            if (label != null) label.gameObject.SetActive(false);
            runLineNumber = textsLength;
            isPlaying = false;
            hasReachedEndCommand = true;
            debugConsole?.PrintLog("Skip: <color=lime>reached end of script</color>");
        }

        private bool TryFindSkipTargetLine(out int targetLine)
        {
            return targetList.TryGetValue("skip", out targetLine);
        }

        private int FindNextEndCommandLine(int startIndex)
        {
            if (textsData == null || textsLength <= 0)
            {
                return -1;
            }

            for (var i = Mathf.Clamp(startIndex, 0, textsLength); i < textsLength; i++)
            {
                var line = textsData[i]?.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }

                if (line.StartsWith("end ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("end\t", StringComparison.OrdinalIgnoreCase))
                {
                    var tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 2 && tokens[1].Equals("clear", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return i;
                }
            }

            return -1;
        }

        private void SyncTextAreaAutoSecondsUi(float seconds)
        {
            textArea?.SetAutoSecondsFromScript(seconds);
        }

        #endregion
    }
}

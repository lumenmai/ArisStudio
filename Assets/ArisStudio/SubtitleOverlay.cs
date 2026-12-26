using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using ArisStudio.Core;
using ArisStudio.Spr;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class SubtitleOverlay : MonoBehaviour, ISnappableStageModule
    {
        public const int MaxSlots = 10;

        private const float DefaultTypingInterval = 0.04f;
        private const float LineIntervalTime = 0.20f;
        private const float SmoothFadeDuration = 2.0f;
        private const float HorizontalEdgeMargin = 40f;
        private const float VerticalEdgeMargin = 40f;
        private const float MinSlotWidth = 240f;
        private const float DefaultSlotWidth = 1600f;
        private const float DefaultSlotHeight = 120f;
        private const int DefaultFontSize = 46;
        private const float OfficialViewportWidth = 2960f;
        private const float OfficialViewportHeight = 1440f;
        // Official Label_Screen prefab: Outline8 #29415A (2, 2) NGUI units, UseLocalizeFont JP 0.95x.
        private const float OfficialStmOutlineNgui = 2.0f;
        private const float OfficialStmRubyOutlineNgui = 1.2f;
        private const float StageSubtitleOutlinePx = 1.5f;
        private const float StageSubtitleRubyOutlinePx = 1.2f;
        private const float JapaneseFontScale = 0.95f;
        // The 11010/567 letter comparison places NGUI's body ink above UGUI's middle anchor.
        private const float StmBodyRaisePerEm = 20f / 64f;
        private const float JapaneseStmBodyRaisePerEm = 14f / 64f;
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";
        private const string RubyContainerObjectName = "RubyOverlayContainer";
        private static readonly Color OfficialStrokeColor = new Color(41f / 255f, 65f / 255f, 90f / 255f, 1f);

        private sealed class SubtitleSlot
        {
            public int Index;
            public GameObject Root;
            public RectTransform Rect;
            public CanvasGroup CanvasGroup;
            public Text Text;
            public Outline8Effect Outline;
            public RectTransform RubyContainer;
            public readonly List<Text> RubyPool = new List<Text>();
            public readonly StringBuilder RevealBuilder = new StringBuilder(128);
            public string SourceText;
            public PreparsedRichText Preparsed = PreparsedRichText.Empty;
            public Coroutine ActiveCoroutine;
            public bool InUse;
            public bool IsTyping;
            public bool Independent;
            public float ReplaySeconds;
            public bool IsFadingIn;
            public long ActivationOrder;
            public bool IsStm;
            public bool TopPivot;
            public bool UsesJapaneseReferenceFont;
            public bool HasInlineSize;
            public int StmOriginalFontSize;
            public float StmLineStepNgui;
            public float StmTextScale = 1f;
            public Vector2 StmPosition;
            public float StmScale;
            public int RevealedVisibleCount;
        }

        private GameObject overlayRoot;
        private RectTransform overlayRect;
        private CanvasGroup rootCanvasGroup;
        private RectTransform cachedParentCanvasRect;
        private bool parentCanvasRectSearched;
        private readonly SubtitleSlot[] slots = new SubtitleSlot[MaxSlots];
        private readonly TextGenerator stmLineStepGenerator = new TextGenerator();

        private Font currentFont;
        private bool currentFontIsJapaneseReference;
        private Func<float> getTypingInterval;
        private Coroutine fadeOutCoroutine;

        private bool initialized;
        private bool isFadingOut;
        private long activationCounter;
        private int uiLayer;

        public bool IsTyping => HasTyping(false);
        public bool IsBlocking => HasTyping(true);

        internal float BlockingDuration()
        {
            var longest = 0f;
            foreach (var slot in slots)
            {
                if (slot == null || slot.Independent) continue;
                if (slot.IsFadingIn) longest = Mathf.Max(longest, SmoothFadeDuration);
                if (!slot.IsTyping) continue;
                var text = slot.Preparsed;
                var duration = text.GetInlinePauseAt(0);
                var interval = ResolveTypingInterval();
                for (var i = 0; i < text.VisibleLength; i++)
                {
                    if (i + 1 < text.VisibleLength)
                        duration += interval + (text.GetVisibleChar(i) == '\n' ? LineIntervalTime : 0f);
                    duration += text.GetInlinePauseAt(i + 1);
                }
                longest = Mathf.Max(longest, duration);
            }
            return longest;
        }

        internal void ReplayWait(float seconds)
        {
            foreach (var slot in slots)
                if (slot != null && (slot.IsTyping || slot.IsFadingIn)) slot.ReplaySeconds += seconds;
        }

        private bool HasTyping(bool blockingOnly)
        {
            foreach (var slot in slots)
                if (slot != null && (!blockingOnly || !slot.Independent) && (slot.IsTyping || slot.IsFadingIn))
                    return true;
            return false;
        }

        public bool IsFadingOut => isFadingOut;
        public bool IsVisible => overlayRoot != null && overlayRoot.activeSelf;
        public bool HasActiveTransition => IsTyping || isFadingOut;

        private void OnDisable()
        {
            StopAllSlotCoroutines();
            StopFadeOutCoroutine();
        }

        private void OnDestroy()
        {
            ((IDisposable)stmLineStepGenerator).Dispose();
        }

        private void LateUpdate()
        {
            if (!IsVisible) return;

            var fit = GetStmFit();
            foreach (var slot in slots)
            {
                if (slot == null || !slot.InUse || !slot.IsStm || Mathf.Approximately(slot.StmScale, fit)) continue;

                ApplyStmLayout(slot, fit);
                UpdateSlotRubyOverlays(slot, slot.RevealedVisibleCount);
            }
        }

        public void SnapActiveTransitionsToEnd()
        {
            if (isFadingOut)
            {
                Clear();
                return;
            }

            CompleteTyping();
        }

        public void Initialize(Transform frontSideRoot, Font initialFont, Func<float> typingIntervalProvider = null)
        {
            getTypingInterval = typingIntervalProvider;

            if (initialFont != null)
            {
                currentFont = initialFont;
            }
            else if (currentFont == null)
            {
                currentFont = ResolveFallbackFont();
            }

            if (initialized && overlayRoot != null)
            {
                SetFont(currentFont);
                return;
            }

            if (frontSideRoot == null)
            {
                Debug.LogWarning("[SubtitleOverlay] Initialize skipped because frontSideRoot is null.");
                return;
            }

            BuildUi(frontSideRoot);
            initialized = true;
        }

        public void ShowSubtitle(float x, float y, bool centered, string mode, int fontSize, string content)
        {
            ShowSubtitle(
                x,
                y,
                centered ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft,
                mode,
                fontSize,
                content,
                slotIndex: -1,
                clearExisting: false);
        }

        public void Show(
            float x,
            float y,
            bool centered,
            string mode,
            int fontSize,
            string content,
            int slotIndex = -1,
            bool clearExisting = false)
        {
            ShowSubtitle(
                x,
                y,
                centered ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft,
                mode,
                fontSize,
                content,
                slotIndex,
                clearExisting);
        }

        public void Show(
            float x,
            float y,
            TextAnchor alignment,
            string mode,
            int fontSize,
            string content,
            int slotIndex = -1,
            bool clearExisting = false)
        {
            ShowSubtitle(x, y, alignment, mode, fontSize, content, slotIndex, clearExisting);
        }

        public void ShowSubtitle(
            float x,
            float y,
            TextAnchor alignment,
            string mode,
            int fontSize,
            string content,
            int slotIndex = -1,
            bool clearExisting = false,
            bool isStm = false, bool independent = false)
        {
            if (overlayRoot == null || overlayRect == null || rootCanvasGroup == null)
            {
                return;
            }

            if (isFadingOut || clearExisting)
            {
                Clear();
            }

            if (isStm && fontSize <= 0)
            {
                if (fontSize < 0) Debug.LogWarning($"[Subtitle] Skipping stm with negative size {fontSize}.");
                return;
            }

            if (!overlayRoot.activeSelf)
            {
                overlayRoot.SetActive(true);
            }

            rootCanvasGroup.alpha = 1f;

            var slot = AcquireSlot(slotIndex);
            if (slot == null)
            {
                return;
            }

            StopSlotCoroutine(slot);
            slot.IsTyping = false;
            slot.IsFadingIn = false;
            slot.InUse = true;
            slot.ActivationOrder = ++activationCounter;
            slot.Independent = independent;
            slot.ReplaySeconds = 0f;
            slot.IsStm = isStm;
            slot.UsesJapaneseReferenceFont = currentFontIsJapaneseReference;
            slot.StmPosition = new Vector2(x, y);
            slot.RevealedVisibleCount = 0;
            HideSlotRubyOverlays(slot);

            if (!slot.Root.activeSelf)
            {
                slot.Root.SetActive(true);
            }
            slot.Rect.SetAsLastSibling();

            // Keep the calibrated middle-aligned glyph baseline. The outer rect is anchored
            // at the top of the full explicit line box, including the hidden tail during typing.
            slot.TopPivot = isStm && (alignment == TextAnchor.UpperLeft || alignment == TextAnchor.UpperRight);
            slot.Text.alignment = slot.TopPivot
                ? (alignment == TextAnchor.UpperRight ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft)
                : alignment;
            var resolvedSize = isStm ? Mathf.Min(fontSize, 256) : (fontSize > 0 ? fontSize : DefaultFontSize);
            slot.StmOriginalFontSize = resolvedSize;
            slot.Text.fontSize = resolvedSize;
            if (currentFont != null && slot.Text.font != currentFont)
            {
                TextArea.ApplyFont(slot.Text, currentFont, FontStyle.Normal);
            }

            var targetFont = slot.Text.font != null ? slot.Text.font : currentFont;
            var substituted = StringExt.SubstitutePlaceholders(content ?? string.Empty);
            var dashed = TextArea.NormalizeConnectedDashes(substituted, targetFont);
            slot.SourceText = StringExt.PreprocessScenarioText(dashed, out var pauses, out var ruby, skipPlaceholderSubstitution: true);
            slot.HasInlineSize = slot.SourceText.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) >= 0;

            if (isStm)
            {
                ApplyStmLayout(slot, GetStmFit());
            }
            else
            {
                ApplySlotLayout(slot, x, y, alignment);
            }

            var preparsed = PreparsedRichText.FromProcessed(TextArea.WrapCjkSpaces(slot.Text, slot.SourceText), pauses, ruby);
            if (!isStm && preparsed.RubySpans.Count > 0)
            {
                var probe = slot.Text.cachedTextGeneratorForLayout;
                preparsed = TextArea.WrapPhoneticBlocks(preparsed, probe, slot.Text.GetGenerationSettings(slot.Rect.sizeDelta));
            }
            slot.Preparsed = preparsed;

            var normalizedMode = string.IsNullOrWhiteSpace(mode)
                ? "instant"
                : mode.Trim().ToLowerInvariant();

            switch (normalizedMode)
            {
                case "serial":
                    slot.CanvasGroup.alpha = 1f;
                    if (preparsed.VisibleLength <= 0 || !gameObject.activeInHierarchy)
                    {
                        slot.Text.text = preparsed.ProcessedText;
                        slot.IsTyping = false;
                        UpdateSlotRubyOverlays(slot, int.MaxValue);
                    }
                    else
                    {
                        slot.IsTyping = true;
                        slot.ActiveCoroutine = StartCoroutine(SerialTypeRoutine(slot));
                    }
                    break;

                case "smooth":
                    slot.Text.text = preparsed.ProcessedText;
                    UpdateSlotRubyOverlays(slot, int.MaxValue);
                    if (!gameObject.activeInHierarchy)
                    {
                        slot.CanvasGroup.alpha = 1f;
                        slot.IsFadingIn = false;
                    }
                    else
                    {
                        slot.CanvasGroup.alpha = 0f;
                        slot.IsFadingIn = true;
                        slot.ActiveCoroutine = StartCoroutine(SmoothFadeRoutine(slot));
                    }
                    break;

                default:
                    slot.Text.text = preparsed.ProcessedText;
                    slot.CanvasGroup.alpha = 1f;
                    UpdateSlotRubyOverlays(slot, int.MaxValue);
                    break;
            }
        }

        public void CompleteTyping(bool blockingOnly = false)
        {
            for (var i = 0; i < MaxSlots; i++)
            {
                var slot = slots[i];
                if (slot == null || (blockingOnly && slot.Independent) || (!slot.IsTyping && !slot.IsFadingIn))
                {
                    continue;
                }

                StopSlotCoroutine(slot);
                slot.IsTyping = false;
                slot.IsFadingIn = false;

                if (slot.Text != null)
                {
                    slot.Text.text = slot.Preparsed.ProcessedText;
                }

                if (slot.CanvasGroup != null)
                {
                    slot.CanvasGroup.alpha = 1f;
                }

                UpdateSlotRubyOverlays(slot, int.MaxValue);
            }
        }

        public void FadeOut(float duration = 2.0f)
        {
            if (overlayRoot == null || !overlayRoot.activeSelf || rootCanvasGroup == null)
            {
                Clear();
                return;
            }

            if (duration <= 0f || !gameObject.activeInHierarchy)
            {
                Clear();
                return;
            }

            StopAllSlotCoroutines();
            for (var i = 0; i < MaxSlots; i++)
            {
                var slot = slots[i];
                if (slot != null)
                {
                    slot.IsTyping = false;
                    slot.IsFadingIn = false;
                }
            }

            StopFadeOutCoroutine();
            isFadingOut = true;
            fadeOutCoroutine = StartCoroutine(FadeOutRoutine(duration));
        }

        public void Clear()
        {
            StopAllSlotCoroutines();
            StopFadeOutCoroutine();
            isFadingOut = false;

            for (var i = 0; i < MaxSlots; i++)
            {
                var slot = slots[i];
                if (slot == null) continue;

                slot.InUse = false;
                slot.IsTyping = false;
                slot.IsFadingIn = false;
                slot.ActivationOrder = 0;
                slot.SourceText = null;
                slot.Preparsed = PreparsedRichText.Empty;
                HideSlotRubyOverlays(slot);

                if (slot.Text != null)
                {
                    slot.Text.text = string.Empty;
                }

                if (slot.CanvasGroup != null)
                {
                    slot.CanvasGroup.alpha = 1f;
                }

                if (slot.Root != null && slot.Root.activeSelf)
                {
                    slot.Root.SetActive(false);
                }
            }

            if (rootCanvasGroup != null)
            {
                rootCanvasGroup.alpha = 1f;
            }

            if (overlayRoot != null && overlayRoot.activeSelf)
            {
                overlayRoot.SetActive(false);
            }
        }

        public void SetFont(Font font, bool isJapaneseReference = false, bool updateActiveSlots = true)
        {
            if (font == null)
            {
                return;
            }

            currentFont = font;
            currentFontIsJapaneseReference = isJapaneseReference;
            if (!updateActiveSlots) return;

            for (var i = 0; i < MaxSlots; i++)
            {
                var slot = slots[i];
                if (slot == null) continue;
                slot.UsesJapaneseReferenceFont = isJapaneseReference;

                if (slot.Text != null)
                {
                    TextArea.ApplyFont(slot.Text, font, FontStyle.Normal);
                    if (slot.InUse && !slot.IsStm)
                    {
                        var display = TextArea.WrapCjkSpaces(slot.Text, slot.SourceText);
                        var updated = PreparsedRichText.FromProcessed(display, slot.Preparsed.PauseMap, slot.Preparsed.RubySpans);
                        if (updated.RubySpans.Count > 0)
                        {
                            var probe = slot.Text.cachedTextGeneratorForLayout;
                            updated = TextArea.WrapPhoneticBlocks(updated, probe, slot.Text.GetGenerationSettings(slot.Rect.sizeDelta));
                        }
                        if (updated.ProcessedText != slot.Preparsed.ProcessedText)
                        {
                            slot.Preparsed = updated;
                            slot.Text.text = slot.IsTyping
                                ? slot.Preparsed.RevealWithHiddenTail(slot.RevealedVisibleCount, slot.RevealBuilder)
                                : updated.ProcessedText;
                        }
                    }
                }

                for (var r = 0; r < slot.RubyPool.Count; r++)
                {
                    if (slot.RubyPool[r] != null)
                    {
                        TextArea.ApplyFont(slot.RubyPool[r], font, FontStyle.Normal);
                    }
                }

                if (slot.InUse && slot.IsStm)
                {
                    ApplyStmLayout(slot, GetStmFit());
                    UpdateSlotRubyOverlays(slot, slot.RevealedVisibleCount);
                }
                else if (slot.InUse && slot.Preparsed.RubySpans.Count > 0)
                {
                    UpdateSlotRubyOverlays(slot, slot.RevealedVisibleCount);
                }
            }
        }

        private SubtitleSlot AcquireSlot(int explicitSlotIndex)
        {
            if (explicitSlotIndex >= 0 && explicitSlotIndex < MaxSlots)
            {
                return GetOrCreateSlot(explicitSlotIndex);
            }

            for (var i = 0; i < MaxSlots; i++)
            {
                if (slots[i] == null)
                {
                    return GetOrCreateSlot(i);
                }

                if (!slots[i].InUse)
                {
                    return slots[i];
                }
            }

            // All 10 official slots are active; recycle the earliest activated slot.
            var oldestIdx = 0;
            var oldestOrder = slots[0].ActivationOrder;
            for (var i = 1; i < MaxSlots; i++)
            {
                if (slots[i].ActivationOrder < oldestOrder)
                {
                    oldestOrder = slots[i].ActivationOrder;
                    oldestIdx = i;
                }
            }

            return slots[oldestIdx];
        }

        private SubtitleSlot GetOrCreateSlot(int index)
        {
            if (slots[index] != null)
            {
                return slots[index];
            }

            var textGo = new GameObject($"SubtitleSlot_{index}", typeof(RectTransform));
            textGo.layer = uiLayer;

            var rt = textGo.GetComponent<RectTransform>();
            rt.SetParent(overlayRect, false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(DefaultSlotWidth, DefaultSlotHeight);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = Vector3.one;

            var cg = textGo.AddComponent<CanvasGroup>();
            cg.alpha = 1f;
            cg.interactable = false;
            cg.blocksRaycasts = false;

            var txt = textGo.AddComponent<Text>();
            txt.text = string.Empty;
            TextArea.ApplyFont(txt, currentFont, FontStyle.Normal);
            txt.fontSize = DefaultFontSize;
            txt.lineSpacing = 1.3f;
            txt.color = Color.white;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.supportRichText = true;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;

            var outline8 = textGo.AddComponent<Outline8Effect>();
            outline8.effectColor = OfficialStrokeColor;
            outline8.effectDistance = new Vector2(1.5f, 1.5f);
            outline8.useGraphicAlpha = true;

            textGo.SetActive(false);

            var slot = new SubtitleSlot
            {
                Index = index,
                Root = textGo,
                Rect = rt,
                CanvasGroup = cg,
                Text = txt,
                Outline = outline8
            };
            slots[index] = slot;
            return slot;
        }

        // JP NGUI applies its language scale before printed-size ceil and ResizeFreely even rounding.
        private static int StmLineStep(int size)
        {
            var height = Mathf.Max(2, Mathf.CeilToInt((size + 28) * 0.95f));
            return height + (height & 1);
        }

        private float GetStmFit()
        {
            GetCanvasDimensions(out var width, out var height);
            return Mathf.Min(width / OfficialViewportWidth, height / OfficialViewportHeight);
        }

        private void ApplyStmLayout(SubtitleSlot slot, float fit)
        {
            slot.StmScale = fit;
            slot.Text.horizontalOverflow = HorizontalWrapMode.Overflow;
            var alignment = slot.Text.alignment;
            slot.Rect.pivot = new Vector2(IsCenterAlignment(alignment) ? 0.5f : IsRightAlignment(alignment) ? 1f : 0f, slot.TopPivot ? 1f : 0.5f);
            var clampedSize = Mathf.Clamp(slot.StmOriginalFontSize > 0 ? slot.StmOriginalFontSize : slot.Text.fontSize, 1, 256);
            var language = slot.UsesJapaneseReferenceFont ? JapaneseFontScale : 1f;
            // With inline <size>, apply JP 0.95x to the inherited em only so explicit spans stay at author NGUI size.
            var textScale = slot.UsesJapaneseReferenceFont && slot.HasInlineSize ? 1f : language;
            slot.Text.fontSize = slot.UsesJapaneseReferenceFont && slot.HasInlineSize
                ? Mathf.Max(1, Mathf.RoundToInt(clampedSize * JapaneseFontScale))
                : clampedSize;
            var stepNgui = StmLineStep(clampedSize);
            slot.StmLineStepNgui = stepNgui;
            slot.StmTextScale = textScale;

            var bodyRaisePerEm = slot.UsesJapaneseReferenceFont ? JapaneseStmBodyRaisePerEm : StmBodyRaisePerEm;
            var bodyRaise = new Vector2(0f, clampedSize * bodyRaisePerEm);
            slot.Rect.anchoredPosition = (slot.StmPosition + bodyRaise) * fit;
            slot.Rect.sizeDelta = new Vector2(DefaultSlotWidth / textScale, DefaultSlotHeight / textScale);
            var lineScale = slot.Text.font != null
                ? TextArea.CalibrateLineStep(slot.Text, stmLineStepGenerator, stepNgui / textScale, out _)
                : 1f;
            slot.Rect.localScale = new Vector3(fit * textScale, fit * textScale * lineScale, 1f);
            var height = DefaultSlotHeight;
            if (slot.TopPivot)
            {
                var rows = 1;
                foreach (var ch in slot.SourceText) if (ch == '\n') rows++;
                height = rows * stepNgui;
            }
            slot.Rect.sizeDelta = new Vector2(DefaultSlotWidth / textScale, height / (textScale * lineScale));
            if (slot.Outline != null)
            {
                slot.Outline.effectDistance = new Vector2(
                    OfficialStmOutlineNgui / textScale,
                    OfficialStmOutlineNgui / (textScale * lineScale));
            }
        }

        private void ApplySlotLayout(SubtitleSlot slot, float x, float y, TextAnchor alignment)
        {
            // A pooled slot can be reused by st/str after a fitted stm label.
            slot.Text.horizontalOverflow = HorizontalWrapMode.Wrap;
            slot.Text.lineSpacing = 1.3f;
            slot.StmTextScale = 1f;
            slot.StmLineStepNgui = 0f;
            slot.Rect.localScale = Vector3.one;
            slot.Rect.sizeDelta = new Vector2(DefaultSlotWidth, DefaultSlotHeight);
            if (slot.Outline != null)
            {
                slot.Outline.effectDistance = new Vector2(StageSubtitleOutlinePx, StageSubtitleOutlinePx);
            }

            GetCanvasDimensions(out var canvasWidth, out var canvasHeight);
            TextArea.GetHorizontalSafeAreaInsets(canvasWidth, out var safeLeftInset, out var safeRightInset);
            GetVerticalSafeAreaInsets(canvasHeight, out var safeBottomInset, out var safeTopInset);

            if (alignment == TextAnchor.UpperLeft)
            {
                // Legacy bottom text uses the 1920 x 1080 authoring canvas.
                slot.Rect.pivot = new Vector2(0f, 1f);
                slot.Rect.sizeDelta = new Vector2(Mathf.Max(1f, canvasWidth - 400f), 400f);
                slot.Rect.anchoredPosition = new Vector2(-canvasWidth / 2f + 200f + x, -canvasHeight / 2f + 400f + y);
                return;
            }

            var minX = -canvasWidth * 0.5f + safeLeftInset + HorizontalEdgeMargin;
            var maxX = canvasWidth * 0.5f - safeRightInset - HorizontalEdgeMargin;
            var usableWidth = Mathf.Max(MinSlotWidth, maxX - minX);

            var minY = -canvasHeight * 0.5f + safeBottomInset + VerticalEdgeMargin;
            var maxY = canvasHeight * 0.5f - safeTopInset - VerticalEdgeMargin;
            var clampedY = minY <= maxY ? Mathf.Clamp(y, minY, maxY) : y;

            var slotHeight = slot.Rect.sizeDelta.y > 1f ? slot.Rect.sizeDelta.y : DefaultSlotHeight;
            if (IsRightAlignment(alignment))
            {
                var minRightX = Mathf.Min(maxX, minX + MinSlotWidth);
                var clampedX = Mathf.Clamp(x, minRightX, maxX);
                var availableWidth = Mathf.Max(MinSlotWidth, clampedX - minX);
                slot.Rect.pivot = new Vector2(1f, 0.5f);
                slot.Rect.sizeDelta = new Vector2(availableWidth, slotHeight);
                slot.Rect.anchoredPosition = new Vector2(clampedX, clampedY);
            }
            else if (IsCenterAlignment(alignment))
            {
                var safeCenterX = (safeLeftInset - safeRightInset) * 0.5f;
                float targetX;
                float availableWidth;
                if (Mathf.Approximately(x, 0f))
                {
                    targetX = safeCenterX;
                    availableWidth = usableWidth;
                }
                else
                {
                    var minCenterX = Mathf.Min(safeCenterX, minX + MinSlotWidth * 0.5f);
                    var maxCenterX = Mathf.Max(safeCenterX, maxX - MinSlotWidth * 0.5f);
                    targetX = Mathf.Clamp(x, minCenterX, maxCenterX);
                    var halfSpan = Mathf.Min(targetX - minX, maxX - targetX);
                    availableWidth = Mathf.Max(MinSlotWidth, halfSpan * 2f);
                }

                slot.Rect.pivot = new Vector2(0.5f, 0.5f);
                slot.Rect.sizeDelta = new Vector2(availableWidth, slotHeight);
                slot.Rect.anchoredPosition = new Vector2(targetX, clampedY);
            }
            else
            {
                var maxLeftX = Mathf.Max(minX, maxX - MinSlotWidth);
                var clampedX = Mathf.Clamp(x, minX, maxLeftX);
                var availableWidth = Mathf.Max(MinSlotWidth, maxX - clampedX);
                slot.Rect.pivot = new Vector2(0f, 0.5f);
                slot.Rect.sizeDelta = new Vector2(availableWidth, slotHeight);
                slot.Rect.anchoredPosition = new Vector2(clampedX, clampedY);
            }
        }

        private static bool IsCenterAlignment(TextAnchor alignment)
        {
            return alignment == TextAnchor.UpperCenter ||
                   alignment == TextAnchor.MiddleCenter ||
                   alignment == TextAnchor.LowerCenter;
        }

        private static bool IsRightAlignment(TextAnchor alignment)
        {
            return alignment == TextAnchor.UpperRight ||
                   alignment == TextAnchor.MiddleRight ||
                   alignment == TextAnchor.LowerRight;
        }

        private void GetCanvasDimensions(out float width, out float height)
        {
            if (cachedParentCanvasRect == null && !parentCanvasRectSearched && overlayRect != null)
            {
                parentCanvasRectSearched = true;
                var parentCanvas = overlayRect.GetComponentInParent<Canvas>();
                if (parentCanvas != null)
                {
                    cachedParentCanvasRect = parentCanvas.GetComponent<RectTransform>();
                }
            }

            if (cachedParentCanvasRect != null &&
                cachedParentCanvasRect.rect.width > 1f &&
                cachedParentCanvasRect.rect.height > 1f)
            {
                width = cachedParentCanvasRect.rect.width;
                height = cachedParentCanvasRect.rect.height;
                return;
            }

            if (overlayRect != null &&
                overlayRect.rect.width > 1f &&
                overlayRect.rect.height > 1f)
            {
                width = overlayRect.rect.width;
                height = overlayRect.rect.height;
                return;
            }

            width = 1920f;
            height = 1080f;
        }

        private static void GetVerticalSafeAreaInsets(float canvasHeight, out float bottomInset, out float topInset)
        {
            bottomInset = 0f;
            topInset = 0f;
            var sh = Screen.height;
            if (sh <= 0 || canvasHeight <= 0f)
            {
                return;
            }

            var safe = Screen.safeArea;
            if (safe.height <= 0f || (safe.yMin <= 0.5f && safe.yMax >= sh - 0.5f))
            {
                return;
            }

            bottomInset = Mathf.Max(0f, (safe.yMin / sh) * canvasHeight);
            topInset = Mathf.Max(0f, ((sh - safe.yMax) / sh) * canvasHeight);
        }

        private IEnumerator SerialTypeRoutine(SubtitleSlot slot)
        {
            var preparsed = slot.Preparsed;
            var totalLength = preparsed.VisibleLength;
            var initialInterval = ResolveTypingInterval();

            if (initialInterval <= 0f && !preparsed.HasPauseAtOrAfter(0))
            {
                slot.Text.text = preparsed.ProcessedText;
                UpdateSlotRubyOverlays(slot, int.MaxValue);
                slot.IsTyping = false;
                slot.ActiveCoroutine = null;
                yield break;
            }

            var currentPos = 0;
            var timer = 0f;
            float nextDelay;
            var initialPause = preparsed.GetInlinePauseAt(0);
            if (initialPause <= 0f && totalLength > 0)
            {
                currentPos = 1;
                if (currentPos >= totalLength && preparsed.GetInlinePauseAt(currentPos) <= 0f)
                {
                    slot.Text.text = preparsed.ProcessedText;
                    UpdateSlotRubyOverlays(slot, int.MaxValue);
                    slot.IsTyping = false;
                    slot.ActiveCoroutine = null;
                    yield break;
                }

                slot.RevealedVisibleCount = currentPos;
                slot.Text.text = preparsed.RevealWithHiddenTail(currentPos, slot.RevealBuilder);
                if (preparsed.HasRubyEndInRange(0, currentPos))
                {
                    UpdateSlotRubyOverlays(slot, currentPos);
                }

                var firstChar = preparsed.GetVisibleChar(0);
                var firstBaseDelay = firstChar == '\n'
                    ? initialInterval + LineIntervalTime
                    : initialInterval;
                nextDelay = currentPos >= totalLength
                    ? preparsed.GetInlinePauseAt(currentPos)
                    : firstBaseDelay + preparsed.GetInlinePauseAt(currentPos);
            }
            else
            {
                nextDelay = initialPause;
                slot.Text.text = preparsed.RevealWithHiddenTail(0, slot.RevealBuilder);
            }

            yield return null;

            while (currentPos < totalLength || (currentPos == totalLength && nextDelay > 0f))
            {
                preparsed = slot.Preparsed;
                var interval = ResolveTypingInterval();
                if (interval <= 0f && !preparsed.HasPauseAtOrAfter(currentPos))
                {
                    slot.Text.text = preparsed.ProcessedText;
                    break;
                }

                timer += VideoExportController.ScenarioRenderDelta + slot.ReplaySeconds;
                slot.ReplaySeconds = 0f;
                var prevPos = currentPos;
                var revealedAny = false;
                var finishedTrailingPause = false;
                while (currentPos <= totalLength)
                {
                    var requiredDelay = nextDelay;
                    if (requiredDelay > 0f && timer < requiredDelay)
                    {
                        break;
                    }

                    if (requiredDelay > 0f)
                    {
                        timer -= requiredDelay;
                    }

                    if (currentPos >= totalLength)
                    {
                        nextDelay = 0f;
                        finishedTrailingPause = true;
                        break;
                    }

                    var revealedChar = preparsed.GetVisibleChar(currentPos);
                    currentPos++;
                    revealedAny = true;

                    if (currentPos >= totalLength)
                    {
                        var tailPause = preparsed.GetInlinePauseAt(totalLength);
                        if (tailPause > 0f)
                        {
                            nextDelay = tailPause;
                        }
                        else
                        {
                            nextDelay = 0f;
                            finishedTrailingPause = true;
                        }
                        break;
                    }

                    var baseDelay = revealedChar == '\n'
                        ? interval + LineIntervalTime
                        : interval;
                    nextDelay = baseDelay + preparsed.GetInlinePauseAt(currentPos);
                }

                if (revealedAny)
                {
                    slot.RevealedVisibleCount = currentPos;
                    slot.Text.text = currentPos >= totalLength
                        ? preparsed.ProcessedText
                        : preparsed.RevealWithHiddenTail(currentPos, slot.RevealBuilder);
                    if (currentPos >= totalLength)
                    {
                        UpdateSlotRubyOverlays(slot, int.MaxValue);
                    }
                    else if (preparsed.HasRubyEndInRange(prevPos, currentPos))
                    {
                        UpdateSlotRubyOverlays(slot, currentPos);
                    }
                }

                if (finishedTrailingPause)
                {
                    break;
                }

                yield return null;
            }

            slot.Text.text = preparsed.ProcessedText;
            UpdateSlotRubyOverlays(slot, int.MaxValue);
            slot.IsTyping = false;
            slot.ActiveCoroutine = null;
        }

        private IEnumerator SmoothFadeRoutine(SubtitleSlot slot)
        {
            var elapsed = 0f;
            while (elapsed < SmoothFadeDuration)
            {
                elapsed += VideoExportController.ScenarioRenderDelta + slot.ReplaySeconds;
                slot.ReplaySeconds = 0f;
                var progress = Mathf.Clamp01(elapsed / SmoothFadeDuration);
                if (slot.CanvasGroup != null)
                {
                    slot.CanvasGroup.alpha = OfficialScenarioSpace.EaseOutQuad(progress);
                }
                yield return null;
            }

            if (slot.CanvasGroup != null)
            {
                slot.CanvasGroup.alpha = 1f;
            }
            slot.IsFadingIn = false;
            slot.ActiveCoroutine = null;
        }

        private IEnumerator FadeOutRoutine(float duration)
        {
            var startAlpha = rootCanvasGroup != null ? rootCanvasGroup.alpha : 1f;
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioRenderDelta;
                var progress = Mathf.Clamp01(elapsed / duration);
                var eased = OfficialScenarioSpace.EaseOutQuad(progress);
                if (rootCanvasGroup != null)
                {
                    rootCanvasGroup.alpha = Mathf.Lerp(startAlpha, 0f, eased);
                }

                yield return null;
            }

            Clear();
        }

        private void EnsureSlotRubyContainer(SubtitleSlot slot)
        {
            if (slot.RubyContainer != null || slot.Text == null)
            {
                return;
            }

            var go = new GameObject(RubyContainerObjectName, typeof(RectTransform));
            go.layer = slot.Root.layer;
            go.transform.SetParent(slot.Text.transform, false);

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = slot.Rect.pivot;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;
            slot.RubyContainer = rt;
        }

        private Text GetOrCreateSlotRubyText(SubtitleSlot slot, int poolIndex)
        {
            EnsureSlotRubyContainer(slot);
            while (slot.RubyPool.Count <= poolIndex)
            {
                var go = new GameObject($"RubyItem_{slot.RubyPool.Count}", typeof(RectTransform), typeof(Text));
                go.layer = slot.Root.layer;
                go.transform.SetParent(slot.RubyContainer, false);

                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(240f, 36f);
                rt.localScale = Vector3.one;

                var txt = go.GetComponent<Text>();
                TextArea.ApplyFont(txt, slot.Text.font, FontStyle.Normal);
                txt.alignment = TextAnchor.LowerCenter;
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.color = Color.white;
                txt.supportRichText = false;
                txt.raycastTarget = false;

                var outline8 = go.AddComponent<Outline8Effect>();
                outline8.effectColor = OfficialStrokeColor;
                outline8.effectDistance = new Vector2(1.2f, 1.2f);
                outline8.useGraphicAlpha = true;

                go.SetActive(false);
                slot.RubyPool.Add(txt);
            }

            return slot.RubyPool[poolIndex];
        }

        private static void HideSlotRubyOverlays(SubtitleSlot slot)
        {
            if (slot == null) return;
            for (var i = 0; i < slot.RubyPool.Count; i++)
            {
                if (slot.RubyPool[i] != null && slot.RubyPool[i].gameObject.activeSelf)
                {
                    slot.RubyPool[i].gameObject.SetActive(false);
                }
            }
        }

        private void UpdateSlotRubyOverlays(SubtitleSlot slot, int revealedVisibleCount)
        {
            var rubySpans = slot?.Preparsed?.RubySpans;
            if (rubySpans == null || rubySpans.Count == 0 || slot.Text == null)
            {
                HideSlotRubyOverlays(slot);
                return;
            }
            slot.RevealedVisibleCount = revealedVisibleCount;

            var currentText = slot.Text.text;
            if (string.IsNullOrEmpty(currentText))
            {
                HideSlotRubyOverlays(slot);
                return;
            }

            var extents = slot.Rect.rect.size;
            if (extents.x <= 1f || extents.y <= 1f)
            {
                extents = slot.Rect.sizeDelta;
            }
            if (extents.x <= 1f || extents.y <= 1f)
            {
                HideSlotRubyOverlays(slot);
                return;
            }

            // Separate layout probing from draw cache so later ruby glyphs never invalidate pre-repack body UVs.
            var gen = slot.Text.cachedTextGeneratorForLayout;
            var settings = slot.Text.GetGenerationSettings(extents);
            gen.Populate(currentText, settings);

            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0)
            {
                HideSlotRubyOverlays(slot);
                return;
            }

            EnsureSlotRubyContainer(slot);
            if (slot.RubyContainer != null)
            {
                slot.RubyContainer.pivot = slot.Rect.pivot;
            }

            var ppu = slot.Text.pixelsPerUnit > 0f ? slot.Text.pixelsPerUnit : 1f;
            var effectiveBodySize = slot.Text.fontSize;
            var lines = gen.lines;
            var lineCount = gen.lineCount;

            var activeIdx = 0;
            for (var i = 0; i < rubySpans.Count; i++)
            {
                var span = rubySpans[i];
                if (revealedVisibleCount < span.EndVisibleIndex)
                {
                    continue;
                }

                var startRaw = slot.Preparsed.GetRawIndex(span.StartVisibleIndex);
                var endRaw = slot.Preparsed.GetRawIndex(span.EndVisibleIndex - 1);
                if (startRaw < 0 || endRaw < 0 || startRaw >= charCount || endRaw >= charCount)
                {
                    continue;
                }

                var startInfo = chars[startRaw];
                var endInfo = chars[endRaw];
                var leftX = startInfo.cursorPos.x / ppu;
                var rightX = (endInfo.cursorPos.x + endInfo.charWidth) / ppu;
                var centerX = Mathf.Abs(startInfo.cursorPos.y - endInfo.cursorPos.y) > effectiveBodySize * ppu * 0.5f
                    ? (startInfo.cursorPos.x + startInfo.charWidth * 0.5f) / ppu
                    : (leftX + rightX) * 0.5f;

                var row = 0;
                var rowHeight = (float)effectiveBodySize;
                var topY = startInfo.cursorPos.y / ppu;
                if (lines != null && lineCount > 0)
                {
                    for (var li = lineCount - 1; li >= 0; li--)
                    {
                        if (startRaw >= lines[li].startCharIdx)
                        {
                            row = li;
                            topY = lines[li].topY / ppu;
                            rowHeight = lines[li].height / ppu;
                            break;
                        }
                    }
                }

                var rubyText = GetOrCreateSlotRubyText(slot, activeIdx++);
                rubyText.text = span.RubyText;
                TextArea.ApplyFont(rubyText, slot.Text.font, FontStyle.Normal);
                var baseWidth = Mathf.Max(startInfo.charWidth / ppu, rightX - leftX);
                var rubyOutline = rubyText.GetComponent<Outline8Effect>();
                if (slot.IsStm)
                {
                    var language = slot.UsesJapaneseReferenceFont ? JapaneseFontScale : 1f;
                    var textScale = slot.StmTextScale > 0f ? slot.StmTextScale : 1f;
                    var originalSize = Mathf.Clamp(slot.StmOriginalFontSize > 0 ? slot.StmOriginalFontSize : effectiveBodySize, 1, 256);
                    var rubyUnit = language / textScale;
                    var available = row == 0 || slot.StmLineStepNgui <= 0f
                        ? float.PositiveInfinity
                        : Mathf.Max(4f,
                            (slot.StmLineStepNgui - originalSize * language) / language
                            - Mathf.Max(4f, effectiveBodySize * 0.075f) * textScale / language);
                    TextArea.FitPhoneticLabel(rubyText, originalSize, originalSize, rubyUnit, baseWidth, language, available);
                    if (rubyOutline != null)
                    {
                        rubyOutline.effectDistance = new Vector2(
                            OfficialStmRubyOutlineNgui / language,
                            OfficialStmRubyOutlineNgui / language);
                    }
                }
                else
                {
                    var available = row == 0 || lines == null || row >= lineCount
                        ? float.PositiveInfinity
                        : Mathf.Max(4f, (lines[row - 1].height / ppu) - effectiveBodySize - Mathf.Max(4f, effectiveBodySize * 0.075f));
                    TextArea.FitPhoneticLabel(rubyText, effectiveBodySize, effectiveBodySize, 1f, baseWidth, 1f, available);
                    if (rubyOutline != null)
                    {
                        rubyOutline.effectDistance = new Vector2(StageSubtitleRubyOutlinePx, StageSubtitleRubyOutlinePx);
                    }
                }

                rubyText.color = slot.Text.color;
                var rubyY = TextArea.ResolveRubyY(
                    rubyText, slot.Text, gen, startInfo, endInfo, effectiveBodySize, topY + 1f,
                    forceGlyphAnchor: true, rowHeightOverride: rowHeight);
                rubyText.rectTransform.localPosition = new Vector3(centerX, rubyY, 0f);
                if (!rubyText.gameObject.activeSelf)
                {
                    rubyText.gameObject.SetActive(true);
                }
            }

            for (var i = activeIdx; i < slot.RubyPool.Count; i++)
            {
                if (slot.RubyPool[i] != null && slot.RubyPool[i].gameObject.activeSelf)
                {
                    slot.RubyPool[i].gameObject.SetActive(false);
                }
            }
        }

        private float ResolveTypingInterval()
        {
            if (getTypingInterval == null)
            {
                return DefaultTypingInterval;
            }

            var interval = getTypingInterval.Invoke();
            return float.IsNaN(interval) || float.IsInfinity(interval)
                ? DefaultTypingInterval
                : Mathf.Max(0f, interval);
        }

        private void StopSlotCoroutine(SubtitleSlot slot)
        {
            if (slot != null && slot.ActiveCoroutine != null)
            {
                StopCoroutine(slot.ActiveCoroutine);
                slot.ActiveCoroutine = null;
            }
        }

        private void StopAllSlotCoroutines()
        {
            for (var i = 0; i < MaxSlots; i++)
            {
                StopSlotCoroutine(slots[i]);
            }
        }

        private void StopFadeOutCoroutine()
        {
            if (fadeOutCoroutine != null)
            {
                StopCoroutine(fadeOutCoroutine);
                fadeOutCoroutine = null;
            }
        }

        private void BuildUi(Transform frontSideRoot)
        {
            uiLayer = frontSideRoot.gameObject.layer;

            overlayRoot = new GameObject("SubtitleOverlay", typeof(RectTransform));
            overlayRoot.layer = uiLayer;
            overlayRect = overlayRoot.GetComponent<RectTransform>();
            overlayRect.SetParent(frontSideRoot, false);
            overlayRect.anchorMin = Vector2.zero;
            overlayRect.anchorMax = Vector2.one;
            overlayRect.pivot = new Vector2(0.5f, 0.5f);
            overlayRect.offsetMin = Vector2.zero;
            overlayRect.offsetMax = Vector2.zero;
            overlayRect.localScale = Vector3.one;

            rootCanvasGroup = overlayRoot.AddComponent<CanvasGroup>();
            rootCanvasGroup.alpha = 1f;
            rootCanvasGroup.interactable = false;
            rootCanvasGroup.blocksRaycasts = false;

            PlaceOverlayInSiblingOrder(frontSideRoot, overlayRect);

            cachedParentCanvasRect = null;
            parentCanvasRectSearched = false;

            overlayRoot.SetActive(false);
        }

        private static void PlaceOverlayInSiblingOrder(Transform frontSideRoot, RectTransform overlayRt)
        {
            overlayRt.SetAsLastSibling();

            var textArea = frontSideRoot.Find("TextArea");
            if (textArea != null)
            {
                overlayRt.SetSiblingIndex(textArea.GetSiblingIndex() + 1);
                return;
            }

            var curtain = frontSideRoot.Find("Curtain");
            if (curtain != null)
            {
                overlayRt.SetSiblingIndex(curtain.GetSiblingIndex());
                return;
            }

            var menu = frontSideRoot.Find("Menu");
            if (menu != null)
            {
                overlayRt.SetSiblingIndex(menu.GetSiblingIndex());
            }
        }

        private static Font ResolveFallbackFont()
        {
            var rounded = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            if (rounded != null)
            {
                return rounded;
            }

            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
    }
}

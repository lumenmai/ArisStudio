using System;
using System.Collections;
using System.Collections.Generic;
using ArisStudio.Spr;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class SubtitleOverlay : MonoBehaviour
    {
        private const float DefaultTypingInterval = 0.04f;
        private const float LineIntervalTime = 0.20f;
        private const float SmoothFadeDuration = 2.0f;
        private const float SubtitleWidth = 1560f;
        private const int DefaultFontSize = 46;
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";
        private static readonly Color OfficialStrokeColor = new Color(41f / 255f, 65f / 255f, 90f / 255f, 1f);

        private GameObject overlayRoot;
        private RectTransform subtitleRect;
        private Text subtitleText;
        private CanvasGroup subtitleCanvasGroup;

        private Font currentFont;
        private Func<float> getTypingInterval;
        private Coroutine activeCoroutine;

        private bool initialized;
        private bool isTyping;
        private bool isFading;
        private bool isFadingOut;
        private string fullContent = string.Empty;

        public bool IsTyping => isTyping || isFading;
        public bool IsVisible => overlayRoot != null && overlayRoot.activeSelf;

        private void OnDisable()
        {
            StopActiveCoroutine();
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
            if (overlayRoot == null || subtitleText == null || subtitleRect == null || subtitleCanvasGroup == null)
            {
                return;
            }

            StopActiveCoroutine();
            isTyping = false;
            isFading = false;
            isFadingOut = false;

            if (!overlayRoot.activeSelf)
            {
                overlayRoot.SetActive(true);
            }

            if (centered)
            {
                subtitleRect.pivot = new Vector2(0.5f, 0.5f);
                subtitleRect.sizeDelta = new Vector2(1600f, subtitleRect.sizeDelta.y);
                subtitleRect.anchoredPosition = new Vector2(0f, y);
                subtitleText.alignment = TextAnchor.MiddleCenter;
            }
            else
            {
                float clampedX = Mathf.Clamp(x, -920f, 720f);
                float availableWidth = Mathf.Clamp(920f - clampedX, 240f, 1600f);
                subtitleRect.pivot = new Vector2(0f, 0.5f);
                subtitleRect.sizeDelta = new Vector2(availableWidth, subtitleRect.sizeDelta.y);
                subtitleRect.anchoredPosition = new Vector2(clampedX, y);
                subtitleText.alignment = TextAnchor.MiddleLeft;
            }
            subtitleText.fontSize = fontSize > 0 ? fontSize : DefaultFontSize;
            if (currentFont != null && subtitleText.font != currentFont)
            {
                subtitleText.font = currentFont;
            }

            var normalizedContent = string.IsNullOrEmpty(content)
                ? string.Empty
                : content.Replace("<br>", "\n");
            normalizedContent = StringExt.SubstitutePlaceholders(normalizedContent);
            var targetFont = subtitleText.font != null ? subtitleText.font : currentFont;
            normalizedContent = TextArea.NormalizeConnectedDashes(normalizedContent, targetFont);
            normalizedContent = StringExt.PreprocessScenarioText(normalizedContent, out var pauseMap, out _);
            fullContent = normalizedContent;

            var normalizedMode = string.IsNullOrWhiteSpace(mode)
                ? "instant"
                : mode.Trim().ToLowerInvariant();

            switch (normalizedMode)
            {
                case "serial":
                    subtitleCanvasGroup.alpha = 1f;
                    var totalLength = normalizedContent.RichTextLength();
                    if (totalLength <= 0 || !gameObject.activeInHierarchy)
                    {
                        subtitleText.text = normalizedContent;
                        isTyping = false;
                    }
                    else
                    {
                        subtitleText.text = string.Empty;
                        isTyping = true;
                        activeCoroutine = StartCoroutine(SerialTypeRoutine(normalizedContent, totalLength, pauseMap));
                    }
                    break;

                case "smooth":
                    subtitleText.text = normalizedContent;
                    if (!gameObject.activeInHierarchy)
                    {
                        subtitleCanvasGroup.alpha = 1f;
                        isFading = false;
                    }
                    else
                    {
                        subtitleCanvasGroup.alpha = 0f;
                        isFading = true;
                        activeCoroutine = StartCoroutine(SmoothFadeRoutine());
                    }
                    break;

                default:
                    subtitleText.text = normalizedContent;
                    subtitleCanvasGroup.alpha = 1f;
                    break;
            }
        }

        public void CompleteTyping()
        {
            if (!IsTyping)
            {
                return;
            }

            if (isFadingOut)
            {
                Clear();
                return;
            }

            StopActiveCoroutine();
            isTyping = false;
            isFading = false;

            if (subtitleText != null)
            {
                subtitleText.text = fullContent;
            }

            if (subtitleCanvasGroup != null)
            {
                subtitleCanvasGroup.alpha = 1f;
            }
        }

        public void FadeOut(float duration = 2.0f)
        {
            if (overlayRoot == null || !overlayRoot.activeSelf || subtitleCanvasGroup == null)
            {
                Clear();
                return;
            }

            if (duration <= 0f || !gameObject.activeInHierarchy)
            {
                Clear();
                return;
            }

            StopActiveCoroutine();
            isTyping = false;
            isFading = true;
            isFadingOut = true;
            activeCoroutine = StartCoroutine(FadeOutRoutine(duration));
        }

        public void Clear()
        {
            StopActiveCoroutine();
            isTyping = false;
            isFading = false;
            isFadingOut = false;
            fullContent = string.Empty;

            if (subtitleText != null)
            {
                subtitleText.text = string.Empty;
            }

            if (subtitleCanvasGroup != null)
            {
                subtitleCanvasGroup.alpha = 1f;
            }

            if (overlayRoot != null && overlayRoot.activeSelf)
            {
                overlayRoot.SetActive(false);
            }
        }

        public void SetFont(Font font)
        {
            if (font == null)
            {
                return;
            }

            currentFont = font;
            if (subtitleText != null)
            {
                subtitleText.font = font;
            }
        }

        private IEnumerator SerialTypeRoutine(string text, int totalLength, Dictionary<int, float> pauseMap)
        {
            var currentPos = 0;
            var timer = 0f;
            var initialInterval = ResolveTypingInterval();
            var nextDelay = initialInterval + GetInlinePauseAt(pauseMap, 0);

            if (initialInterval <= 0f && !HasPauseAtOrAfter(pauseMap, 0))
            {
                subtitleText.text = text;
                isTyping = false;
                activeCoroutine = null;
                yield break;
            }

            subtitleText.text = text.RichTextRevealWithHiddenTail(0);

            while (currentPos < totalLength)
            {
                var interval = ResolveTypingInterval();
                if (interval <= 0f && !HasPauseAtOrAfter(pauseMap, currentPos))
                {
                    subtitleText.text = text;
                    break;
                }

                timer += Time.deltaTime;
                var revealedAny = false;
                while (currentPos < totalLength)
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

                    var revealedChar = text.RichTextCharAt(currentPos);
                    currentPos++;
                    revealedAny = true;

                    var baseDelay = revealedChar == '\n'
                        ? Mathf.Max(interval, LineIntervalTime)
                        : interval;
                    nextDelay = baseDelay + GetInlinePauseAt(pauseMap, currentPos);
                }

                if (revealedAny)
                {
                    subtitleText.text = text.RichTextRevealWithHiddenTail(currentPos);
                }

                if (currentPos >= totalLength)
                {
                    break;
                }

                yield return null;
            }

            subtitleText.text = text;
            isTyping = false;
            activeCoroutine = null;
        }

        private static float GetInlinePauseAt(Dictionary<int, float> pauseMap, int visibleIndex)
        {
            if (pauseMap != null && pauseMap.TryGetValue(visibleIndex, out var pauseSec) && pauseSec > 0f)
            {
                return pauseSec;
            }

            return 0f;
        }

        private static bool HasPauseAtOrAfter(Dictionary<int, float> pauseMap, int visibleIndex)
        {
            if (pauseMap == null || pauseMap.Count == 0)
            {
                return false;
            }

            foreach (var kv in pauseMap)
            {
                if (kv.Key >= visibleIndex && kv.Value > 0f)
                {
                    return true;
                }
            }

            return false;
        }

        private IEnumerator SmoothFadeRoutine()
        {
            var elapsed = 0f;
            while (elapsed < SmoothFadeDuration)
            {
                elapsed += Time.deltaTime;
                var progress = Mathf.Clamp01(elapsed / SmoothFadeDuration);
                subtitleCanvasGroup.alpha = OfficialScenarioSpace.EaseOutQuad(progress);
                yield return null;
            }

            subtitleCanvasGroup.alpha = 1f;
            isFading = false;
            activeCoroutine = null;
        }

        private IEnumerator FadeOutRoutine(float duration)
        {
            var startAlpha = subtitleCanvasGroup != null ? subtitleCanvasGroup.alpha : 1f;
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var progress = Mathf.Clamp01(elapsed / duration);
                var eased = OfficialScenarioSpace.EaseOutQuad(progress);
                if (subtitleCanvasGroup != null)
                {
                    subtitleCanvasGroup.alpha = Mathf.Lerp(startAlpha, 0f, eased);
                }

                yield return null;
            }

            Clear();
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

        private void StopActiveCoroutine()
        {
            if (activeCoroutine != null)
            {
                StopCoroutine(activeCoroutine);
                activeCoroutine = null;
            }
        }

        private void BuildUi(Transform frontSideRoot)
        {
            var uiLayer = frontSideRoot.gameObject.layer;

            overlayRoot = new GameObject("SubtitleOverlay", typeof(RectTransform));
            overlayRoot.layer = uiLayer;
            var overlayRt = overlayRoot.GetComponent<RectTransform>();
            overlayRt.SetParent(frontSideRoot, false);
            overlayRt.anchorMin = Vector2.zero;
            overlayRt.anchorMax = Vector2.one;
            overlayRt.pivot = new Vector2(0.5f, 0.5f);
            overlayRt.offsetMin = Vector2.zero;
            overlayRt.offsetMax = Vector2.zero;
            overlayRt.localScale = Vector3.one;

            var rootCanvasGroup = overlayRoot.AddComponent<CanvasGroup>();
            rootCanvasGroup.interactable = false;
            rootCanvasGroup.blocksRaycasts = false;

            PlaceOverlayInSiblingOrder(frontSideRoot, overlayRt);

            var textGo = new GameObject("SubtitleText", typeof(RectTransform));
            textGo.layer = uiLayer;
            subtitleRect = textGo.GetComponent<RectTransform>();
            subtitleRect.SetParent(overlayRt, false);
            subtitleRect.anchorMin = new Vector2(0.5f, 0.5f);
            subtitleRect.anchorMax = new Vector2(0.5f, 0.5f);
            subtitleRect.pivot = new Vector2(0.5f, 0.5f);
            subtitleRect.sizeDelta = new Vector2(SubtitleWidth, 120f);
            subtitleRect.anchoredPosition = Vector2.zero;
            subtitleRect.localScale = Vector3.one;

            subtitleCanvasGroup = textGo.AddComponent<CanvasGroup>();
            subtitleCanvasGroup.alpha = 1f;
            subtitleCanvasGroup.interactable = false;
            subtitleCanvasGroup.blocksRaycasts = false;

            subtitleText = textGo.AddComponent<Text>();
            subtitleText.text = string.Empty;
            subtitleText.font = currentFont;
            subtitleText.fontSize = DefaultFontSize;
            subtitleText.lineSpacing = 1.3f;
            subtitleText.color = Color.white;
            subtitleText.alignment = TextAnchor.MiddleCenter;
            subtitleText.supportRichText = true;
            subtitleText.horizontalOverflow = HorizontalWrapMode.Wrap;
            subtitleText.verticalOverflow = VerticalWrapMode.Overflow;
            subtitleText.raycastTarget = false;

            var outline8 = textGo.AddComponent<Outline8Effect>();
            outline8.effectColor = OfficialStrokeColor;
            outline8.effectDistance = new Vector2(1.5f, 1.5f);
            outline8.useGraphicAlpha = true;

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

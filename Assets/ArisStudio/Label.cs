using ArisStudio.Core;
using RichText;
using UnityEngine;
using UiAsset = ArisStudio.ScreenEffect.EffectPng.Asset;
using UnityEngine.UI;

namespace ArisStudio
{
    public class Label : MonoBehaviour, ISnappableStageModule
    {
        private const float TotalDuration = 3.5f;
        private const float PeakAlpha = 240f / 255f;
        private const float OfficialSkewDegrees = 10f;

        private static readonly Color BaBgColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 0.98f);
        private static readonly Color BaLineColor = new Color(1f, 1f, 1f, 0.39f);
        private static readonly Color OfficialTextOutlineColor = new Color(4f / 255f, 24f / 255f, 57f / 255f, PeakAlpha);
        private static readonly Vector2 OfficialTextOutlineDistance = new Vector2(0.75f, 0.75f);

        public Text labelText;

        public bool HasActiveTransition => showing;

        private CanvasGroup canvasGroup;
        private bool styleApplied;
        private bool showing;
        private bool japaneseLayout;
        private float t;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private Rect lastSafeArea;

        private void Awake()
        {
            EnsureCanvasGroup();
            ApplyStyle();
        }

        private void OnEnable()
        {
            ApplyTopLeftSafeAreaAnchor(force: true);
        }

        private void OnDisable()
        {
            showing = false;
            t = 0f;
        }

        private void Update()
        {
            ApplyTopLeftSafeAreaAnchor(force: false);
            if (!showing) return;

            EnsureCanvasGroup();
            t += VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;

            if (t < TotalDuration)
            {
                var factor = ScenarioUiDataLibrary.PlaceAlphaCurve.Evaluate(Mathf.Clamp01(t / TotalDuration));
                canvasGroup.alpha = Mathf.Lerp(0f, PeakAlpha, factor);
                return;
            }

            canvasGroup.alpha = 0f;
            t = 0f;
            showing = false;
            gameObject.SetActive(false);
        }

        public void SnapActiveTransitionsToEnd()
        {
            if (!showing) return;

            EnsureCanvasGroup();
            canvasGroup.alpha = 0f;
            t = 0f;
            showing = false;
            gameObject.SetActive(false);
        }

        public void SetLabelText(string text) => SetLabelText(text, null);

        internal void SetLabelText(string text, string localized)
        {
            EnsureCanvasGroup();
            ApplyStyle();
            ApplyTopLeftSafeAreaAnchor(force: true);

            if (labelText != null)
            {
                var rawLabel = localized ?? ExtractLabelText(text);
                var normalized = rawLabel.Replace("#n", "\n").Replace("<br>", "\n");
                labelText.text = StringExt.PreprocessScenarioText(normalized, out _, out _);
            }

            t = 0f;
            canvasGroup.alpha = 0f;
            showing = true;
            gameObject.SetActive(true);
        }

        private void EnsureCanvasGroup()
        {
            if (canvasGroup != null) return;

            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
            {
                canvasGroup = gameObject.AddComponent<CanvasGroup>();
            }
        }

        internal void SetScenarioFont(Font font, bool hasDedicatedBoldFace)
        {
            ApplyStyle();
            if (labelText == null) return;
            TextArea.ApplyFont(labelText, font, hasDedicatedBoldFace ? FontStyle.Normal : FontStyle.Bold);
            japaneseLayout = hasDedicatedBoldFace;
            ApplyTopLeftSafeAreaAnchor(force: true);
        }

        private void ApplyStyle()
        {
            if (styleApplied) return;

            var rootImage = GetComponent<UnityEngine.UI.Image>();
            if (rootImage != null)
            {
                var owner = FindObjectOfType<MainControl>(true);
                if (owner != null) owner.UiImages.Bind(rootImage, UiAsset.Common_Bg_Raius10px);
                rootImage.type = UnityEngine.UI.Image.Type.Sliced;
                rootImage.fillCenter = true;
                rootImage.color = BaBgColor;

                var skew = GetComponent<UiSkewEffect>() ?? gameObject.AddComponent<UiSkewEffect>();
                skew.SkewDegrees = OfficialSkewDegrees;
            }

            if (labelText != null)
            {
                TextArea.ApplyFont(labelText, labelText.font, FontStyle.Bold);
                labelText.color = Color.white;
                labelText.supportRichText = true;
                labelText.alignment = TextAnchor.MiddleLeft;
                labelText.horizontalOverflow = HorizontalWrapMode.Overflow;
                labelText.verticalOverflow = VerticalWrapMode.Overflow;
                // Apply tracking to the source glyph quads before Outline8 duplicates their vertices.
                TextTrackingEffect.Apply(labelText, 0f);

                var legacyOutlines = labelText.GetComponents<Outline>();
                for (var i = 0; i < legacyOutlines.Length; i++)
                {
                    if (legacyOutlines[i] != null)
                    {
                        legacyOutlines[i].enabled = false;
                    }
                }

                var outline8 = labelText.GetComponent<Outline8Effect>() ?? labelText.gameObject.AddComponent<Outline8Effect>();
                outline8.effectColor = OfficialTextOutlineColor;
                outline8.effectDistance = OfficialTextOutlineDistance;
                outline8.useGraphicAlpha = true;
            }

            // Hide legacy spliced right-side Edge to eliminate the seam when using UiSkewEffect.
            var edgeImage = FindChildImage("Edge");
            if (edgeImage != null)
            {
                edgeImage.gameObject.SetActive(false);
            }

            var lineImage = FindChildImage("Line");
            if (lineImage != null)
            {
                lineImage.color = BaLineColor;
                var lineRect = lineImage.rectTransform;
                if (lineRect != null)
                {
                    lineRect.anchorMin = lineRect.anchorMax = new Vector2(0, .5f);
                }
            }

            ApplyTopLeftSafeAreaAnchor(force: true);
            styleApplied = true;
        }

        private void ApplyTopLeftSafeAreaAnchor(bool force)
        {
            var sw = Screen.width;
            var sh = Screen.height;
            var safe = Screen.safeArea;
            if (!force && sw == lastScreenWidth && sh == lastScreenHeight && safe == lastSafeArea)
            {
                return;
            }

            lastScreenWidth = sw;
            lastScreenHeight = sh;
            lastSafeArea = safe;

            var rootRect = GetComponent<RectTransform>();
            if (rootRect == null) return;

            ResolveCanvasSize(out var canvasWidth, out var canvasHeight);
            TextArea.GetHorizontalSafeAreaInsets(canvasWidth, out var safeLeftInset, out var safeRightInset);
            var safeTopInset = GetTopSafeAreaInset(canvasHeight);

            float width = canvasWidth - safeLeftInset - safeRightInset;
            float height = canvasHeight - safeTopInset;
            float fit = Mathf.Min(width / 2960f, height / 1440f);
            if (fit <= 0) return;
            // Place is offset from the center of the Fit viewport by (-1480, 720).
            float left = safeLeftInset + (width - 2960f * fit) * .5f;
            float top = safeTopInset + (height - 1440f * fit) * .5f;
            rootRect.anchorMin = rootRect.anchorMax = new Vector2(0, 1);
            rootRect.pivot = new Vector2(0, .5f);
            float bleed = 14f * fit;
            rootRect.anchoredPosition = new Vector2(left - bleed, -top - 246f * fit);
            rootRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 98f * fit);
            if (labelText == null) return;
            float scale = TextArea.SetLabelEm(labelText, japaneseLayout ? 62f * .95f * fit : 47f);
            TextTrackingEffect.Apply(labelText, japaneseLayout ? -.95f * fit / scale : -.75f);
            var group = GetComponent<HorizontalLayoutGroup>();
            if (group != null)
            {
                group.childAlignment = TextAnchor.MiddleLeft;
                group.childScaleWidth = true;
                group.padding.left = Mathf.RoundToInt(84f * fit + bleed);
                group.padding.right = Mathf.RoundToInt(80f * fit);
                // MiddleLeft's JP text baseline is about one screen pixel lower at 1080p.
                group.padding.top = Mathf.RoundToInt((japaneseLayout ? 5f : 8f) * fit);
                LayoutRebuilder.MarkLayoutForRebuild(rootRect);
            }
            var line = FindChildImage("Line");
            if (line != null)
            {
                line.rectTransform.sizeDelta = new Vector2(9, 53) * (fit / scale);
                line.rectTransform.anchoredPosition = new Vector2(-30, 5) * (fit / scale);
            }
        }

        private static float GetTopSafeAreaInset(float canvasHeight)
        {
            var sh = Screen.height;
            if (sh <= 0 || canvasHeight <= 0f)
            {
                return 0f;
            }

            var safe = Screen.safeArea;
            if (safe.height <= 0f || safe.yMax >= sh - 0.5f)
            {
                return 0f;
            }

            return Mathf.Max(0f, ((sh - safe.yMax) / sh) * canvasHeight);
        }

        private void ResolveCanvasSize(out float width, out float height)
        {
            var parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas != null)
            {
                var canvasRect = parentCanvas.GetComponent<RectTransform>();
                if (canvasRect != null && canvasRect.rect.width > 1f && canvasRect.rect.height > 1f)
                {
                    width = canvasRect.rect.width;
                    height = canvasRect.rect.height;
                    return;
                }
            }

            var parentRect = transform.parent as RectTransform;
            if (parentRect != null && parentRect.rect.width > 1f && parentRect.rect.height > 1f)
            {
                width = parentRect.rect.width;
                height = parentRect.rect.height;
                return;
            }

            width = 1920f;
            height = 1080f;
        }

        private UnityEngine.UI.Image FindChildImage(string childName)
        {
            var directChild = transform.Find(childName);
            if (directChild != null)
            {
                var directImage = directChild.GetComponent<UnityEngine.UI.Image>();
                if (directImage != null) return directImage;
            }

            var childImages = GetComponentsInChildren<UnityEngine.UI.Image>(true);
            for (var i = 0; i < childImages.Length; i++)
            {
                var img = childImages[i];
                if (img.transform != transform && img.gameObject.name == childName)
                {
                    return img;
                }
            }

            return null;
        }

        private static string ExtractLabelText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var parts = text.Split('`');
            return parts.Length >= 2 ? parts[1] : text;
        }
    }
}

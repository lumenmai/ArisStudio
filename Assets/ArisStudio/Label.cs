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

        private static readonly Color BaBgColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 250f / 255f);
        private static readonly Color BaLineColor = new Color(1f, 1f, 1f, 100f / 255f);
        private static readonly Color OfficialTextOutlineColor = new Color(4f / 255f, 24f / 255f, 57f / 255f, PeakAlpha);
        private static readonly Vector2 OfficialTextOutlineDistance = Vector2.one;

        public Text labelText;

        public bool HasActiveTransition => showing;

        private Material plateMaterial, ruleMaterial, inkMaterial;
        private UnityEngine.UI.Image rule;
        private Text stroke;
        private Outline8Effect outline;
        private bool styleApplied;
        private bool showing;
        private bool restoredThisFrame;
        private bool japaneseLayout;
        private float t;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private Rect lastSafeArea;

        private void Awake()
        {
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
            if (restoredThisFrame)
            {
                restoredThisFrame = false;
                return;
            }
            AdvanceTime(VideoExportController.ScenarioRenderDelta);
        }

        internal void ReplayWait(float seconds)
        {
            if (!showing || seconds <= 0) return;
            // Replay already sampled the target frame. Its Update must not
            // charge another tick. A new label on that line owns a fresh clock.
            AdvanceTime(seconds);
            restoredThisFrame = showing;
        }

        private void AdvanceTime(float seconds)
        {
            if (!showing) return;
            t += seconds;

            if (t < TotalDuration)
            {
                var factor = ScenarioUiDataLibrary.PlaceAlphaCurve.Evaluate(Mathf.Clamp01(t / TotalDuration));
                SetAlpha(PeakAlpha * Mathf.Clamp01(factor));
                return;
            }

            SnapActiveTransitionsToEnd();
        }

        public void SnapActiveTransitionsToEnd()
        {
            if (!showing) return;

            SetAlpha(0f);
            t = 0f;
            showing = false;
            gameObject.SetActive(false);
        }

        public void SetLabelText(string text) => SetLabelText(text, null);

        internal void SetLabelText(string text, string localized)
        {
            ApplyStyle();
            gameObject.SetActive(true);

            if (labelText != null)
            {
                var rawLabel = localized ?? ExtractLabelText(text);
                var normalized = rawLabel.Replace("#n", "\n").Replace("<br>", "\n");
                labelText.text = StringExt.PreprocessScenarioText(normalized, out _, out _);
            }

            t = 0f;
            SetAlpha(0f);
            restoredThisFrame = false;
            showing = true;
            ApplyTopLeftSafeAreaAnchor(force: true);
        }

        // UIDrawCall linearizes the product of tween and widget alpha.
        // Keep the glyph GrabPass separate from the eight overlapping outline quads.
        private void SetAlpha(float alpha)
        {
            if (plateMaterial != null) plateMaterial.SetFloat("_VertexAlpha", alpha * BaBgColor.a);
            if (ruleMaterial != null) ruleMaterial.SetFloat("_VertexAlpha", alpha * BaLineColor.a);
            if (labelText != null) labelText.canvasRenderer.SetAlpha(alpha);
            if (outline != null)
            {
                var color = OfficialTextOutlineColor;
                // UGUI accumulates overlapping dark copies in sRGB. Convert the
                // remaining background light per copy, before the white glyph pass.
                // UILabel.ApplyShadow also multiplies by the source glyph alpha.
                color.a = 1f - Mathf.LinearToGammaSpace(1f - Mathf.GammaToLinearSpace(alpha * alpha * color.a));
                outline.effectColor = color;
            }
        }

        private void OnDestroy()
        {
            if (plateMaterial != null) Destroy(plateMaterial);
            if (ruleMaterial != null) Destroy(ruleMaterial);
            if (inkMaterial != null) Destroy(inkMaterial);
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

            var layout = GetComponent<HorizontalLayoutGroup>();
            if (layout != null) layout.enabled = false;
            var fitter = GetComponent<ContentSizeFitter>();
            if (fitter != null) fitter.enabled = false;
            var shader = Resources.Load<Shader>("DialogueGradient");
            plateMaterial = new Material(shader);
            ruleMaterial = new Material(shader);
            inkMaterial = new Material(shader);
            inkMaterial.SetFloat("_Glyph", 1);
            var rootImage = GetComponent<UnityEngine.UI.Image>();
            if (rootImage != null)
            {
                var owner = FindObjectOfType<MainControl>(true);
                if (owner != null) owner.UiImages.Bind(rootImage, UiAsset.Common_Bg_Raius10px);
                rootImage.type = UnityEngine.UI.Image.Type.Sliced;
                rootImage.fillCenter = true;
                rootImage.color = BaBgColor;
                rootImage.material = plateMaterial;

                var skew = GetComponent<UiSkewEffect>() ?? gameObject.AddComponent<UiSkewEffect>();
                skew.SkewDegrees = OfficialSkewDegrees;
            }

            if (labelText != null)
            {
                var textFitter = labelText.GetComponent<ContentSizeFitter>();
                if (textFitter != null) textFitter.enabled = false;
                labelText.material = inkMaterial;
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

                stroke = new GameObject("Place outline", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
                stroke.rectTransform.SetParent(transform, false);
                stroke.rectTransform.SetSiblingIndex(labelText.rectTransform.GetSiblingIndex());
                stroke.raycastTarget = false;
                stroke.color = Color.white;
                stroke.alignment = labelText.alignment;
                stroke.horizontalOverflow = labelText.horizontalOverflow;
                stroke.verticalOverflow = labelText.verticalOverflow;
                TextTrackingEffect.Apply(stroke, 0);
                stroke.GetComponent<TextTrackingEffect>().ExcludeLineBreakQuads = true;
                outline = stroke.gameObject.AddComponent<Outline8Effect>();
                outline.OutlineOnly = true;
            }

            // Hide legacy spliced right-side Edge to eliminate the seam when using UiSkewEffect.
            var edgeImage = FindChildImage("Edge");
            if (edgeImage != null)
            {
                edgeImage.gameObject.SetActive(false);
            }

            rule = FindChildImage("Line");
            if (rule != null)
            {
                rule.color = BaLineColor;
                rule.material = ruleMaterial;
                rule.rectTransform.SetParent(transform, false);
            }
            SetAlpha(0);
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
            // BG_R anchors to Label_Place: left -618, right +80, top +23, bottom -15.
            if (labelText == null || labelText.font == null) return;
            rootRect.localScale = Vector3.one * fit;
            rootRect.anchoredPosition = new Vector2(left + (84 - 618) * fit, -top - (250 - 4) * fit);
            float language = japaneseLayout ? .95f : 1f;
            float scale = TextArea.SetLabelEm(labelText, 62 * language);
            TextTrackingEffect.Apply(labelText, -language / scale);
            var tracking = labelText.GetComponent<TextTrackingEffect>();
            tracking.ExcludeLineBreakQuads = true;
            tracking.CalculateLayoutInputHorizontal();
            float widthNgui = tracking.preferredWidth * scale;
            int lines = Mathf.Max(1, labelText.cachedTextGeneratorForLayout.lineCount);
            float heightNgui = 60 * lines;
            rootRect.sizeDelta = new Vector2(widthNgui + 618 + 80, heightNgui + 23 + 15);

            stroke.text = labelText.text;
            stroke.font = labelText.font;
            stroke.fontStyle = labelText.fontStyle;
            stroke.fontSize = labelText.fontSize;
            TextTrackingEffect.Apply(stroke, -language / scale);
            outline.effectDistance = OfficialTextOutlineDistance / scale;
            // Align the visible centre of each face with the JP capture.
            Position(labelText);
            Position(stroke);
            void Position(Text text)
            {
                var rect = text.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, .5f);
                rect.localScale = Vector3.one * scale;
                rect.sizeDelta = new Vector2(widthNgui, heightNgui) / scale;
                rect.anchoredPosition = new Vector2(618, -4 + (japaneseLayout ? 3f : 7f));
                if (text.font.lineHeight > 0 && text.font.fontSize > 0)
                    text.lineSpacing = 60f * text.font.fontSize / (text.font.lineHeight * 62 * language);
            }
            if (rule != null)
            {
                const float ruleScale = 1.00080013f;
                var rect = rule.rectTransform;
                rect.anchorMin = rect.anchorMax = new Vector2(0, .5f);
                rect.pivot = Vector2.one * .5f;
                rect.localScale = Vector3.one * ruleScale;
                rect.sizeDelta = new Vector2(9, 53);
                rect.anchoredPosition = new Vector2(618 - 84 + 42, 246 - 248) + new Vector2(8, 3) * ruleScale;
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

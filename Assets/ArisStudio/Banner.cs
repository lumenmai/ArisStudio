using System;
using System.Collections;
using System.Collections.Generic;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    // Default to centred title tracking. The right-aligned ending uses a two-unit negative advance.
    internal sealed class TitleTracking : BaseMeshEffect
    {
        internal float Spacing = -1f;
        internal float Alignment = .5f;

        public override void ModifyMesh(VertexHelper mesh)
        {
            var count = mesh.currentVertCount / 4;
            var vertex = new UIVertex();
            for (int i = 0; i < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                vertex.position.x += (i / 4 - (count - 1) * Alignment) * Spacing;
                mesh.SetUIVertex(vertex, i);
            }
        }
    }

    public class Banner : MonoBehaviour, ISnappableStageModule
    {
        // Official Blue Archive UIAni_Scenario_Title & UIAni_Scenario_NextEpisode timings
        private const float TitleIntroDuration = 3.000f;
        private const float TitleFadeOutDuration = 0.500f;
        private const float NextEpisodeTotalDuration = 3.350f;

        private float fit = 1f;
        private float TitleFrameInsetPx => 50f * fit;
        private float TitleFramePpuMultiplier => 1f / fit;
        private float BorderInsetPx => TitleFrameInsetPx;
        private const float BorderThicknessPx = 2f;
        private readonly EffectPng pattern = new EffectPng(EffectPng.Asset.Scenario_Title_Deco);
        private RectTransform design;
        private RawImage leftPattern, rightPattern;
        private Action<float> applyTail;

        private const string RubyOverlayContainerName = "RuntimeBannerRubyContainer";

        private static readonly Color DimBaseRgb = new Color(.10471f, .11547f, .12264f, 1f); // Title/Dim
        private static readonly Color OfficialMainTitleColor = new Color(70f / 255f, 99f / 255f, 153f / 255f, 1f); // #466399
        private static readonly Color OfficialSubtitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664, alpha driven by Label_Number
        private static readonly Color NumberLineOfficialColor = new Color(1f, 228f / 255f, 1f / 255f, 230f / 255f); // #FFE401
        public GameObject blur, menu, textArea;

        [Header("Banner1")] public GameObject b1;
        public Text t1;

        [Header("Banner2")] public GameObject b2;
        public Text t21, t22;

        public bool IsIntroFinished { get; private set; }
        public bool IsAutoClosing { get; private set; }
        public bool HasActiveTransition => sequenceCoroutine != null || fadeOutCoroutine != null;

        private CanvasGroup canvasGroup;
        private MainControl cachedMainControl;
        private ScreenFilterEffect screenFilterEffect;
        private Coroutine sequenceCoroutine;
        private Coroutine fadeOutCoroutine;
        private Action snapActiveSequenceAction;

        private bool isNextEpisodeMode;
        private Action nextEpisodeOnCompleted;
        private bool bannerActivatedScreenBlur;
        private bool hasSavedMenuState;
        private bool menuWasActiveBeforeBanner;

        private readonly List<GameObject> runtimeObjects = new List<GameObject>();
        private readonly List<KeyValuePair<GameObject, bool>> hiddenBlurChildren = new List<KeyValuePair<GameObject, bool>>();
        private List<RubySpan> t1RubySpans = new List<RubySpan>();
        private List<RubySpan> t21RubySpans = new List<RubySpan>();
        private List<RubySpan> t22RubySpans = new List<RubySpan>();

        private RectTransform activeDecoFrameRect;
        private RectTransform activeFallbackBorderRoot;
        private int lastSafeScreenWidth;
        private int lastSafeScreenHeight;
        private Rect lastSafeArea;

        private Material linearFrame, linearDim, linearLabel;
        private Material linearOverlay, linearTexture, linearStripe;
        private readonly EffectPng titleFramePng = new EffectPng(EffectPng.Asset.Scenario_Title_Frame);
        private RectTransform activeFrameRoot;
        private Sprite titleFrameSprite;
        internal void SetDataPath(string root)
        {
            pattern.Load(root, RefreshPattern);
            titleFramePng.Load(root, RefreshTitleFrame);
        }

        private void RefreshTitleFrame()
        {
            if (titleFrameSprite != null) Destroy(titleFrameSprite);
            titleFrameSprite = null;
            if (activeFrameRoot != null)
                ApplyTitleFrame(activeFrameRoot, titleFramePng.Texture != null ? GetOrCreateTitleFrameSprite() : null);
        }

        private void Awake()
        {
            EnsureCanvasGroup();
            // Shared GrabPass performs linear blending in the gamma project.
            var shader = Resources.Load<Shader>("DialogueGradient");
            if (shader != null)
            {
                linearOverlay = new Material(shader);
                // On wide stages the corner patterns can leave the centre clear.
                // Prevent UGUI batching the stripe into the plate's GrabPass.
                linearStripe = new Material(shader);
                linearTexture = new Material(shader);
                linearTexture.SetFloat("_TextureRGB", 1);
                linearFrame = new Material(linearTexture);
                linearFrame.SetFloat("_Additive", 1);
                linearDim = new Material(shader);
                // Keep the glyph GrabPass separate from the underline.
                linearLabel = new Material(shader);
                linearLabel.SetFloat("_Glyph", 1);
            }
            ApplySafeAreaLayout(force: true);
        }

        private void OnEnable()
        {
            ApplySafeAreaLayout(force: true);
        }

        private void Update()
        {
            if (IsBannerActive())
            {
                ApplySafeAreaLayout(force: false);
                if (activeFrameRoot != null) titleFramePng.Retry();
                pattern.Retry();
            }
        }

        private void RefreshPattern()
        {
            foreach (var image in new[] { leftPattern, rightPattern })
            {
                if (!image) continue;
                image.texture = pattern.Texture;
                image.enabled = image.texture != null;
            }
        }

        private void OnDisable()
        {
            CloseBannerImmediate();
        }

        private void OnDestroy()
        {
            ClearBannerScreenBlur();

            pattern.Dispose();
            if (linearOverlay != null) Destroy(linearOverlay);
            if (linearStripe != null) Destroy(linearStripe);
            if (linearTexture != null) Destroy(linearTexture);
            titleFramePng.Dispose();

            if (linearFrame != null) Destroy(linearFrame);
            if (linearDim != null) Destroy(linearDim);
            if (linearLabel != null) Destroy(linearLabel);

            if (titleFrameSprite != null)
            {
                Destroy(titleFrameSprite);
                titleFrameSprite = null;
            }

        }

        public void SnapActiveTransitionsToEnd()
        {
            if (fadeOutCoroutine != null)
            {
                CloseBannerImmediate();
                return;
            }

            if (sequenceCoroutine != null)
            {
                StopSequenceCoroutine();
                var snapAction = snapActiveSequenceAction;
                snapActiveSequenceAction = null;
                snapAction?.Invoke();
            }
        }

        public void SetBanner1Text(string text) => SetBanner1Text(text, null);

        internal void SetBanner1Text(string text, string[] fields)
        {
            PrepareForNewBanner(isNextEpisode: false, onCompleted: null);

            if (t1 != null)
            {
                var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
                var raw = fields != null && fields.Length > 0 ? fields[0] : tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
                t1.text = PreprocessBannerText(raw, out t1RubySpans);
            }

            if (gameObject.activeInHierarchy)
            {
                sequenceCoroutine = StartCoroutine(PlaySequence(useBanner2: false));
            }
            else
            {
                ShowStaticTitleFallback(useBanner2: false);
            }
        }

        public void SetBanner2Text(string text) => SetBanner2Text(text, null);

        internal void SetBanner2Text(string text, string[] fields)
        {
            PrepareForNewBanner(isNextEpisode: false, onCompleted: null);

            var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
            var rawSub = fields != null && fields.Length > 0 ? fields[0] : tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
            var rawTitle = fields != null && fields.Length > 1 ? fields[1] : tt != null && tt.Length >= 4 ? tt[3] : string.Empty;
            // A legacy one-field banner2 has a main title only. An explicit empty second field still counts.
            if (fields != null ? fields.Length == 1 : tt?.Length == 3)
            {
                rawTitle = rawSub;
                rawSub = string.Empty;
            }
            if (t21 != null) t21.text = PreprocessBannerText(rawSub, out t21RubySpans);
            if (t22 != null) t22.text = PreprocessBannerText(rawTitle, out t22RubySpans);

            if (gameObject.activeInHierarchy)
            {
                sequenceCoroutine = StartCoroutine(PlaySequence(useBanner2: true));
            }
            else
            {
                ShowStaticTitleFallback(useBanner2: true);
            }
        }

        public void SetNextEpisode(string command, Texture2D previewBg, Action onCompleted) =>
            SetNextEpisode(command, previewBg, onCompleted, null);

        internal void SetNextEpisode(string command, Texture2D previewBg, Action onCompleted, string[] fields)
        {
            PrepareForNewBanner(isNextEpisode: true, onCompleted: onCompleted);

            ParseNextEpisodeTexts(command, out var useBanner2, out var arg1, out var arg2);
            if (fields != null && fields.Length > 0) arg1 = fields[0];
            if (fields != null && fields.Length > 1) arg2 = fields[1];
            if (useBanner2)
            {
                if (t21 != null) t21.text = PreprocessBannerText(arg1, out t21RubySpans);
                if (t22 != null) t22.text = PreprocessBannerText(arg2, out t22RubySpans);
            }
            else
            {
                if (t1 != null) t1.text = PreprocessBannerText(arg1, out t1RubySpans);
            }

            if (gameObject.activeInHierarchy)
            {
                sequenceCoroutine = StartCoroutine(PlaySequence(useBanner2, previewBg));
            }
            else
            {
                var cb = nextEpisodeOnCompleted;
                nextEpisodeOnCompleted = null;
                CloseBannerImmediate();
                IsIntroFinished = true;
                cb?.Invoke();
            }
        }

        public void CloseBanner()
        {
            if (isNextEpisodeMode)
            {
                // Clicking skips NextEpisode immediately without double-invoking completion callback.
                nextEpisodeOnCompleted = null;
                CloseBannerImmediate();
                IsIntroFinished = true;
                return;
            }

            if (IsBannerActive() && gameObject.activeInHierarchy)
            {
                StopSequenceCoroutine();
                snapActiveSequenceAction = null;
                if (fadeOutCoroutine == null)
                {
                    fadeOutCoroutine = StartCoroutine(FadeOutRoutine());
                }

                return;
            }

            CloseBannerImmediate();
        }

        private MainControl ResolveMainControl()
        {
            if (cachedMainControl == null)
            {
                cachedMainControl = FindObjectOfType<MainControl>(true);
            }
            return cachedMainControl;
        }

        private bool ShouldKeepMenuHiddenAfterBanner()
        {
            if (VideoExportController.IsActive && VideoExportController.ActiveHideUiMenu) return true;
            var mc = ResolveMainControl();
            return mc != null && (mc.IsUiMenuHiddenByScript || mc.IsFrontUiHidden);
        }

        public void CloseBannerImmediate()
        {
            StopSequenceCoroutine();
            CancelFadeOut();
            snapActiveSequenceAction = null;
            nextEpisodeOnCompleted = null;

            ClearBannerScreenBlur();

            activeFrameRoot = null;
            activeDecoFrameRect = null;
            activeFallbackBorderRoot = null;
            for (var i = 0; i < runtimeObjects.Count; i++)
            {
                if (runtimeObjects[i] != null)
                {
                    runtimeObjects[i].SetActive(false);
                    Destroy(runtimeObjects[i]);
                }
            }
            runtimeObjects.Clear();
            t1RubySpans.Clear();
            t21RubySpans.Clear();
            t22RubySpans.Clear();

            RestoreHiddenBlurChildren();
            design = null;
            leftPattern = rightPattern = null;
            applyTail = null;

            if (blur != null) blur.SetActive(false);
            if (b1 != null) b1.SetActive(false);
            if (b2 != null) b2.SetActive(false);

            var keepHidden = ShouldKeepMenuHiddenAfterBanner();
            if (hasSavedMenuState)
            {
                if (menu != null) menu.SetActive(menuWasActiveBeforeBanner && !keepHidden);
                hasSavedMenuState = false;
            }
            else if (menu != null && IsBannerActive() && !keepHidden)
            {
                menu.SetActive(true);
            }

            EnsureCanvasGroup().alpha = 1f;
            isNextEpisodeMode = false;
            IsAutoClosing = false;
        }

        private void PrepareForNewBanner(bool isNextEpisode, Action onCompleted)
        {
            // Preserve original pre-banner menu visibility across back-to-back banner invocations.
            var preservedHasMenu = hasSavedMenuState;
            var preservedMenuWasActive = menuWasActiveBeforeBanner;

            CloseBannerImmediate();

            if (preservedHasMenu)
            {
                hasSavedMenuState = true;
                menuWasActiveBeforeBanner = preservedMenuWasActive;
            }
            else if (menu != null)
            {
                var mc = ResolveMainControl();
                var scriptHidden = mc != null && (mc.IsUiMenuHiddenByScript || mc.IsFrontUiHidden);
                hasSavedMenuState = true;
                menuWasActiveBeforeBanner = menu.activeSelf && !scriptHidden;
            }

            if (textArea != null) textArea.SetActive(false);
            if (menu != null) menu.SetActive(false);
            if (b1 != null) b1.SetActive(false);
            if (b2 != null) b2.SetActive(false);
            if (blur != null) blur.SetActive(false);

            EnsureCanvasGroup().alpha = 1f;
            ApplySafeAreaLayout(force: true);
            isNextEpisodeMode = isNextEpisode;
            IsAutoClosing = isNextEpisode;
            IsIntroFinished = false;
            nextEpisodeOnCompleted = onCompleted;
        }

        private static class Normal
        {
            internal static readonly AnimationCurve Dim = Curve((11, 0.899999976f, 0f));
            internal static readonly AnimationCurve Frame = Curve((0, 0.100000001f, 0f), (23, 0.400000006f, 0f));
            internal static readonly AnimationCurve Plate = Curve((9, 0.100000001f, 0f), (28, 0.5f, 2.00490212f), (33, 0.90196079f, 0.500625789f), (75, 1f, 0f), (180, 1f, 0f));
            internal static readonly AnimationCurve Pattern = Curve((14, 0.100000001f, 0f), (38, 1f, 0f));
            internal static readonly AnimationCurve Group = Curve((0, 1f, 0f));
            internal static readonly AnimationCurve Number = Curve((20, 0.0799999982f, 0f), (28, 0.761481345f, 1.34634161f), (61, 1f, 0f));
            internal static readonly AnimationCurve Title = Curve((0, 0.0862745121f, 0f), (38, 0.100000001f, 0.0645905361f), (51, 0.899999976f, 0.64864862f), (75, 1f, 0f));
            internal static readonly AnimationCurve Height = Curve((9, 0.00999999978f, 0f), (14, 0.600000024f, 3.04673648f), (28, 0.974799871f, 0.208552793f), (43, 1f, 0f));
            internal static readonly AnimationCurve Labels = Curve((38, 0.949999988f, 0f), (51, 1f, 0.0295774601f), (180, 1.01999998f, 0f));
        }

        private static class Next
        {
            internal static readonly AnimationCurve Dim = Curve((17, 0.00200000009f, 0f), (28, 0.899999976f, 0.026144322f), (35, 0.90196079f, 0f));
            internal static readonly AnimationCurve Plate = Curve((17, 0.00392156886f, 0f), (22, 0.320030004f, 2.44919801f), (39, 0.90196079f, 0.346020699f), (90, 1f, 0f));
            internal static readonly AnimationCurve Pattern = Curve((28, 0.00200000009f, 0f), (55, 1f, 0f));
            internal static readonly AnimationCurve Frame = Curve((17, 0.00200000009f, 0f), (35, 0.400000006f, 0.155863658f), (174, 0.501960814f, 0f), (189, 0.0196078438f, 0f));
            internal static readonly AnimationCurve Group = Curve((174, 1f, 0f), (189, 0.00200000009f, 0f));
            internal static readonly AnimationCurve Black = Curve((0, 1f, 0f), (174, 0.200000003f, 0f), (191, 0.800000012f, 1.84615457f), (200, 1f, 0f));
            internal static readonly AnimationCurve Number = Curve((39, 0.00392156886f, 0f), (55, 1f, 0f), (174, 1f, 0f), (189, 0.0196078438f, 0f));
            internal static readonly AnimationCurve Title = Curve((39, 0.00200000009f, 0f), (55, 0.899999976f, 0.470588177f), (90, 1f, 0f), (102, 1f, 0f), (162, 1f, 0f), (174, 1f, 0f), (190, 0.00392156886f, 0f));
            internal static readonly AnimationCurve Height = Curve((17, 0.00999999978f, 0f), (22, 0.600000024f, 3.21599984f), (35, 0.974799871f, 0.252001286f), (46, 1f, 0f));
            internal static readonly AnimationCurve Zoom = Curve((11, 1.79999995f, 0f), (17, 1.10000002f, -1.41176498f), (28, 1f, 0f));
            internal static readonly AnimationCurve Labels = Curve((0, 1f, 0f), (39, 0.949999988f, 0f), (55, 0.988013387f, 0.0266666673f), (174, 1.00999999f, 0f));
            internal static readonly AnimationCurve Shutter = Curve((0, 0f, 0f), (11, 78.1047363f, 551.327576f), (34, 1410f, 0f));
        }
        // AnimationClip keys are authored at 60 Hz. Unity tangents are in units per second.
        internal static AnimationCurve Curve(params (int frame, float value, float slope)[] keys)
        {
            return new AnimationCurve(Array.ConvertAll(keys,
                k => new Keyframe(k.frame / 60f, k.value, k.slope, k.slope)));
        }

        private RectTransform Node(string name, Transform parent, float width = 0f, float height = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.sizeDelta = new Vector2(width, height);
            return rt;
        }

        private RawImage Pattern(RectTransform parent, bool right)
        {
            var rt = Node(right ? "Right" : "Left", parent, right ? 1409 : 1408, 400);
            rt.pivot = new Vector2(0, .5f);
            rt.anchorMin = rt.anchorMax = new Vector2(right ? 1f : 0f, .5f);
            rt.anchoredPosition = new Vector2(right ? 1 : 0, 0);
            if (right) rt.localScale = new Vector3(-1, 1, 1);
            var image = rt.gameObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            image.material = linearTexture;
            return image;
        }

        private Text Label(RectTransform parent, Text source, bool number, float y)
        {
            var rt = Node(number ? "Label_Number" : "Label_Title", parent, 2960, number ? 62 : 110);
            rt.anchoredPosition = Vector2.up * y;
            var label = rt.gameObject.AddComponent<Text>();
            var jp = source.font != null && source.font == RuntimeFontResolver.JapaneseRegular;
            var face = jp ? RuntimeFontResolver.JapaneseBold : null;
            TextArea.ApplyFont(label, face ?? source.font, face != null ? FontStyle.Normal : FontStyle.Bold);
            var rounded = source.font != null && source.font == Resources.Load<Font>("ResourceHanRoundedCN-Bold");
            // Same Han text at F125: the rounded face advances 5% farther
            // and sits lower. Keep this correction separate from JP localization.
            var size = number ? 64 : 115;
            var rise = jp ? (number ? 2f : 6f) : rounded ? (number ? 5f : 12f) : 0f;
            rt.anchoredPosition += Vector2.up * rise;
            // Legacy Text sizes are integers. With inline sizes, change only
            // the inherited em so the transform leaves the author's runs intact.
            var explicitSize = (jp || rounded) && source.text.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) >= 0;
            label.fontSize = explicitSize ? Mathf.RoundToInt(size * .95f) : size;
            rt.localScale = Vector3.one * ((jp || rounded) && !explicitSize ? .95f : 1f);
            // JP Windows: default ink on both cards measures B=99/152. Only
            // compensate the base tint, before UGUI resolves explicit <color> tags.
            var ink = number ? OfficialSubtitleColor : OfficialMainTitleColor;
            ink.b -= 1f / 255f;
            label.color = ink;
            label.raycastTarget = false;
            label.alignment = TextAnchor.MiddleCenter;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.supportRichText = true;
            label.text = source.text;
            if (!number) rt.gameObject.AddComponent<TitleTracking>();
            label.material = linearLabel;
            return label;
        }

        private Action<float, float> BuildTitle(bool two, Texture2D previewBg)
        {
            var next = isNextEpisodeMode;
            var preview = CreatePreviewBackground(previewBg);
            if (preview != null) preview.color = Color.white;
            var dim = CreateDimOverlay(transform.childCount);
            dim.material = linearDim;
            var frame = CreateBorderFrame(transform.childCount);
            design = Node("BG", transform);
            runtimeObjects.Add(design.gameObject);
            ApplySafeAreaLayout(true);
            var plateRt = Node("BG_Title", design, -2 * 56, 400);
            plateRt.anchorMin = new Vector2(0, .5f);
            plateRt.anchorMax = new Vector2(1, .5f);
            var plate = plateRt.gameObject.AddComponent<UnityEngine.UI.Image>();
            plate.raycastTarget = false;
            plate.material = linearOverlay;
            // Pattern is a sibling, but its four anchors follow BG_Title's bounds.
            var patternRt = Node("Pattern", design, plateRt.sizeDelta.x, 400);
            patternRt.anchorMin = plateRt.anchorMin;
            patternRt.anchorMax = plateRt.anchorMax;
            leftPattern = Pattern(patternRt, false);
            rightPattern = Pattern(patternRt, true);
            RefreshPattern();
            var labels = Node("LabelSet", design);
            var spans = two ? t22RubySpans : t1RubySpans;
            var showNumber = two && !string.IsNullOrEmpty(t21.text);
            var title = Label(labels, two ? t22 : t1, false, showNumber ? -65 : spans.Count > 0 ? -25 : 0);
            var titleRuby = CreateRubyOverlaysForText(title, spans);
            Text number = null;
            List<Text> numberRuby = null;
            UnityEngine.UI.Image line = null;
            if (showNumber)
            {
                number = Label(labels, t21, true, 123 - 62 * .5f);
                numberRuby = CreateRubyOverlaysForText(number, t21RubySpans);
                var stripe = Node("Sprite_Line", labels, number.preferredWidth * number.transform.localScale.x + 18, 10);
                stripe.anchoredPosition = Vector2.up * (123 - 54 + 5);
                stripe.SetAsFirstSibling();
                line = stripe.gameObject.AddComponent<UnityEngine.UI.Image>();
                line.material = linearStripe;
                line.color = NumberLineOfficialColor;
                line.raycastTarget = false;
            }
            // Effect is active F11–180 / F19–201, but neither JP capture has a
            // visible particle pass. Do not overlay synthetic UGUI flares.
            RectTransform top = null, bottom = null;
            UnityEngine.UI.Image black = null;
            if (next)
            {
                CreateBlackBars(out top, out bottom);
                black = CreateBlackOverlay();
                black.material = linearOverlay;
            }

            return (time, root) =>
            {
                float Sample(AnimationCurve normal, AnimationCurve episode) =>
                    (next ? episode : normal).Evaluate(time);
                var group = root * (next ? Next.Group.Evaluate(time) : 1f);
                design.gameObject.SetActive(next || time >= 14f / 60f);
                // The animated .9 alpha falls halfway between two Color32
                // codes. Supply it directly to avoid a full-screen brightness step.
                var darkness = root * Sample(Normal.Dim, Next.Dim);
                if (linearDim != null) linearDim.SetFloat("_VertexAlpha", darkness);
                else SetGraphicAlpha(dim, darkness);
                frame.alpha = root * Sample(Normal.Frame, Next.Frame);
                plateRt.localScale = new Vector3(1, Sample(Normal.Height, Next.Height), 1);
                patternRt.localScale = plateRt.localScale;
                SetGraphicAlpha(plate, group * Sample(Normal.Plate, Next.Plate));
                var opacity = group * Sample(Normal.Pattern, Next.Pattern) * (230f / 255f);
                SetGraphicAlpha(leftPattern, opacity);
                SetGraphicAlpha(rightPattern, opacity);
                labels.localScale = Vector3.one * Sample(Normal.Labels, Next.Labels);
                SetGraphicAlphaWithRuby(title, titleRuby, group * Sample(Normal.Title, Next.Title));
                if (number != null)
                {
                    var a = group * Sample(Normal.Number, Next.Number);
                    SetGraphicAlphaWithRuby(number, numberRuby, a);
                    SetGraphicAlpha(line, a * NumberLineOfficialColor.a);
                }
                if (!next) return;
                if (preview != null)
                {
                    // UIBackgroundExtender.Refresh on the safe viewport, before animated zoom.
                    var rect = design.rect;
                    var ratio = Mathf.Min(13f / 6f, rect.width / rect.height);
                    var extender = Mathf.Max(1f, Mathf.Max(ratio / (2960f / 1440f), (4f / 3f) / ratio));
                    // A full-width editor viewport may exceed the JP client limit of 13:6.
                    var cover = Mathf.Max(rect.width / 3162f, rect.height / 2222f);
                    preview.rectTransform.sizeDelta = new Vector2(3162, 2222) * (fit * Mathf.Max(cover, extender));
                    preview.rectTransform.localScale = Vector3.one * Next.Zoom.Evaluate(time);
                }
                var half = design.rect.height * fit * .5f;
                ApplyBlackBars(top, bottom, 1f - Next.Shutter.Evaluate(time) * fit / half);
                black.gameObject.SetActive(time >= 174f / 60f);
                SetGraphicAlpha(black, Next.Black.Evaluate(time));
            };
        }

        private void ShowStaticTitleFallback(bool useBanner2)
        {
            BuildTitle(useBanner2, null)(TitleIntroDuration, 1f);
            IsIntroFinished = true;
        }

        private IEnumerator PlaySequence(bool useBanner2, Texture2D previewBg = null)
        {
            var next = isNextEpisodeMode;
            var duration = next ? NextEpisodeTotalDuration : TitleIntroDuration;
            var sample = BuildTitle(useBanner2, previewBg);
            var blurred = false;
            var elapsed = 0f;
            void Apply(float time)
            {
                var blurNow = next ? time >= 6f / 60f && time < 28f / 60f : time < duration;
                if (blurred != blurNow)
                {
                    if (blurNow) ActivateBlurVisual();
                    else DeactivateBlurVisual();
                    blurred = blurNow;
                }
                sample(time, 1f);
            }
            void Finish()
            {
                elapsed = duration;
                Apply(duration);
                snapActiveSequenceAction = null;
                sequenceCoroutine = null;
                IsIntroFinished = true;
                if (!next) return;
                var callback = nextEpisodeOnCompleted;
                CloseBannerImmediate();
                callback?.Invoke();
            }
            snapActiveSequenceAction = Finish;
            applyTail = alpha => sample(Mathf.Min(elapsed, duration), alpha);
            while (elapsed + .00001f < duration)
            {
                Apply(elapsed);
                yield return null;
                elapsed += GetDeltaTime();
            }
            Finish();
        }

        private IEnumerator FadeOutRoutine()
        {
            DeactivateBlurVisual();
            var elapsed = 0f;
            while (elapsed + .00001f < TitleFadeOutDuration)
            {
                elapsed += GetDeltaTime();
                var t = Mathf.Clamp01(elapsed / TitleFadeOutDuration);
                applyTail?.Invoke(1f - .98f * t * t);
                yield return null;
            }
            fadeOutCoroutine = null;
            CloseBannerImmediate();
        }

        private void StopSequenceCoroutine()
        {
            if (sequenceCoroutine != null)
            {
                StopCoroutine(sequenceCoroutine);
                sequenceCoroutine = null;
            }
        }

        private void CancelFadeOut()
        {
            if (fadeOutCoroutine != null)
            {
                StopCoroutine(fadeOutCoroutine);
                fadeOutCoroutine = null;
            }

            EnsureCanvasGroup().alpha = 1f;
        }

        private bool IsBannerActive()
        {
            return (blur != null && blur.activeSelf) ||
                   (b1 != null && b1.activeSelf) ||
                   (b2 != null && b2.activeSelf) ||
                   bannerActivatedScreenBlur ||
                   runtimeObjects.Count > 0 ||
                   sequenceCoroutine != null;
        }

        private CanvasGroup EnsureCanvasGroup()
        {
            if (canvasGroup != null) return canvasGroup;

            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
            {
                canvasGroup = gameObject.AddComponent<CanvasGroup>();
            }

            return canvasGroup;
        }

        private void ActivateBlurVisual()
        {
            // Capture Back only. Dim, the preview image and lettering are drawn later.
            var filter = ResolveScreenFilterEffect();
            if (filter != null && filter.isActiveAndEnabled)
            {
                if (blur != null && blur.activeSelf)
                {
                    blur.SetActive(false);
                }

                filter.SetTitleBlur(true);
                bannerActivatedScreenBlur = true;
                return;
            }

            if (blur != null)
            {
                HideLegacyBlurChildren();
                blur.SetActive(true);
            }
        }

        private void DeactivateBlurVisual()
        {
            if (blur != null)
            {
                blur.SetActive(false);
            }

            ClearBannerScreenBlur();
        }

        private void ClearBannerScreenBlur()
        {
            if (!bannerActivatedScreenBlur) return;

            var filter = ResolveScreenFilterEffect();
            if (filter != null) filter.SetTitleBlur(false);
            bannerActivatedScreenBlur = false;
        }

        private static float GetDeltaTime()
        {
            return VideoExportController.ScenarioRenderDelta;
        }

        private static string PreprocessBannerText(string raw, out List<RubySpan> rubySpans)
        {
            if (string.IsNullOrEmpty(raw))
            {
                rubySpans = new List<RubySpan>();
                return string.Empty;
            }

            var normalized = raw.Replace("#n", "\n").Replace("<br>", "\n");
            return StringExt.PreprocessScenarioText(normalized, out _, out rubySpans);
        }

        private List<Text> CreateRubyOverlaysForText(Text targetText, List<RubySpan> rubySpans)
        {
            if (targetText == null || rubySpans == null || rubySpans.Count == 0)
            {
                return null;
            }

            var currentText = targetText.text;
            if (string.IsNullOrEmpty(currentText))
            {
                return null;
            }

            var targetRt = targetText.rectTransform;
            if (targetRt == null) return null;

            LayoutRebuilder.ForceRebuildLayoutImmediate(targetRt);
            if (targetRt.parent is RectTransform parentRt)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            }
            Canvas.ForceUpdateCanvases();

            var extents = targetRt.rect.size;
            if (extents.x <= 1f || extents.y <= 1f)
            {
                extents = new Vector2(
                    Mathf.Max(extents.x, targetText.preferredWidth),
                    Mathf.Max(extents.y, targetText.preferredHeight));
            }
            if (extents.x <= 1f || extents.y <= 1f)
            {
                return null;
            }

            var gen = targetText.cachedTextGeneratorForLayout;
            var settings = targetText.GetGenerationSettings(extents);
            gen.Populate(currentText, settings);

            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0)
            {
                return null;
            }

            var containerGo = new GameObject(RubyOverlayContainerName, typeof(RectTransform));
            containerGo.layer = targetText.gameObject.layer;
            var containerRt = containerGo.GetComponent<RectTransform>();
            containerRt.SetParent(targetText.transform, false);
            containerRt.anchorMin = Vector2.zero;
            containerRt.anchorMax = Vector2.one;
            containerRt.pivot = targetRt.pivot;
            containerRt.offsetMin = Vector2.zero;
            containerRt.offsetMax = Vector2.zero;
            containerRt.localScale = Vector3.one;
            runtimeObjects.Add(containerGo);

            var ppu = targetText.pixelsPerUnit > 0f ? targetText.pixelsPerUnit : 1f;
            var effectiveBodySize = targetText.fontSize;
            var tracking = targetText.GetComponent<TitleTracking>();
            var japanese = targetText.font == RuntimeFontResolver.JapaneseBold;
            var language = japanese || targetText.font == RuntimeFontResolver.DefaultBold ? .95f : 1f;
            var rubyUnit = language / targetRt.localScale.x;
            var lines = gen.lines;
            var lineCount = gen.lineCount;

            var createdItems = new List<Text>(rubySpans.Count);
            for (var i = 0; i < rubySpans.Count; i++)
            {
                var span = rubySpans[i];
                if (string.IsNullOrEmpty(span.RubyText) || span.EndVisibleIndex <= span.StartVisibleIndex)
                {
                    continue;
                }

                var startRaw = StringExt.MapVisibleIndexToRawIndex(currentText, span.StartVisibleIndex);
                var endRaw = StringExt.MapVisibleIndexToRawIndex(currentText, span.EndVisibleIndex - 1);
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

                if (tracking != null)
                {
                    var midpoint = (span.StartVisibleIndex + span.EndVisibleIndex - 1) * .5f;
                    centerX += (midpoint - (gen.vertexCount / 4 - 1) * tracking.Alignment) * tracking.Spacing;
                }
                var topY = startInfo.cursorPos.y / ppu;
                if (lines != null && lineCount > 0)
                {
                    for (var li = lineCount - 1; li >= 0; li--)
                    {
                        if (startRaw >= lines[li].startCharIdx)
                        {
                            topY = lines[li].topY / ppu;
                            break;
                        }
                    }
                }

                var itemGo = new GameObject($"RubyItem_{i}", typeof(RectTransform), typeof(Text));
                itemGo.layer = targetText.gameObject.layer;
                var itemRt = itemGo.GetComponent<RectTransform>();
                itemRt.SetParent(containerRt, false);
                itemRt.anchorMin = new Vector2(0.5f, 0.5f);
                itemRt.anchorMax = new Vector2(0.5f, 0.5f);
                itemRt.pivot = new Vector2(0.5f, 0f);
                itemRt.localScale = Vector3.one;

                var rubyText = itemGo.GetComponent<Text>();
                rubyText.text = span.RubyText;
                rubyText.material = linearOverlay;
                TextArea.ApplyFont(rubyText, targetText.font, TextArea.GetSemanticFontStyle(targetText));
                rubyText.alignment = TextAnchor.LowerCenter;
                rubyText.horizontalOverflow = HorizontalWrapMode.Overflow;
                rubyText.verticalOverflow = VerticalWrapMode.Overflow;
                rubyText.color = targetText.color;
                rubyText.supportRichText = false;
                rubyText.raycastTarget = false;

                // Label_Title uses the fitted 115-unit label, independent of
                // author-specified inline sizes. Label_Number is a plain UILabel.
                if (tracking != null)
                {
                    var width = rightX - leftX + tracking.Spacing * (span.EndVisibleIndex - span.StartVisibleIndex - 1);
                    TextArea.FitPhoneticLabel(rubyText, 115, 115, rubyUnit, width, japanese ? .95f : 1f);
                }
                else rubyText.fontSize = Mathf.Max(16, Mathf.RoundToInt(effectiveBodySize * .38f));
                // UGUI preferredHeight includes the face's leading. Anchor to
                // the actual glyphs of this row, including enlarged inline runs.
                var rubyY = TextArea.ResolveRubyY(rubyText, targetText, gen, startInfo, endInfo, effectiveBodySize,
                    tracking != null ? topY : topY + 2f);
                itemRt.localPosition = new Vector3(centerX, rubyY, 0f);

                createdItems.Add(rubyText);
            }

            return createdItems.Count > 0 ? createdItems : null;
        }

        private void ApplySafeAreaLayout(bool force)
        {
            var sw = Screen.width;
            var sh = Screen.height;
            var safe = Screen.safeArea;
            if (!force && sw == lastSafeScreenWidth && sh == lastSafeScreenHeight && safe == lastSafeArea)
            {
                return;
            }

            lastSafeScreenWidth = sw;
            lastSafeScreenHeight = sh;
            lastSafeArea = safe;

            GetSafeAreaInsets(out var safeLeft, out var safeRight, out var safeBottom, out var safeTop);

            ResolveCanvasSize(out var width, out var height);
            width -= safeLeft + safeRight;
            height -= safeBottom + safeTop;
            fit = Mathf.Max(0.0001f, Mathf.Min(width / 2960f, height / 1440f));
            if (linearFrame != null)
                linearFrame.SetFloat("_FramePixelsPerUnit", fit * sw / (width + safeLeft + safeRight));
            if (design != null)
            {
                design.anchoredPosition = new Vector2(safeLeft - safeRight, safeBottom - safeTop) * .5f;
                design.sizeDelta = new Vector2(width, height) / fit;
                design.localScale = Vector3.one * fit;
            }

            if (activeDecoFrameRect != null)
            {
                activeDecoFrameRect.GetComponent<UnityEngine.UI.Image>().pixelsPerUnitMultiplier = TitleFramePpuMultiplier;
                activeDecoFrameRect.offsetMin = new Vector2(TitleFrameInsetPx + safeLeft, TitleFrameInsetPx + safeBottom);
                activeDecoFrameRect.offsetMax = new Vector2(-(TitleFrameInsetPx + safeRight), -(TitleFrameInsetPx + safeTop));
            }

            if (activeFallbackBorderRoot != null)
            {
                ApplyFallbackBorderStripOffsets(activeFallbackBorderRoot, safeLeft, safeRight, safeBottom, safeTop);
            }
        }

        private void GetSafeAreaInsets(out float leftInset, out float rightInset, out float bottomInset, out float topInset)
        {
            leftInset = 0f;
            rightInset = 0f;
            bottomInset = 0f;
            topInset = 0f;

            var sw = Screen.width;
            var sh = Screen.height;
            if (sw <= 0 || sh <= 0) return;

            var safe = Screen.safeArea;
            if (safe.width <= 0f || safe.height <= 0f) return;

            ResolveCanvasSize(out var canvasWidth, out var canvasHeight);
            if (safe.xMin > 0.5f)
            {
                leftInset = Mathf.Max(0f, (safe.xMin / sw) * canvasWidth);
            }
            if (safe.xMax < sw - 0.5f)
            {
                rightInset = Mathf.Max(0f, ((sw - safe.xMax) / sw) * canvasWidth);
            }
            if (safe.yMin > 0.5f)
            {
                bottomInset = Mathf.Max(0f, (safe.yMin / sh) * canvasHeight);
            }
            if (safe.yMax < sh - 0.5f)
            {
                topInset = Mathf.Max(0f, ((sh - safe.yMax) / sh) * canvasHeight);
            }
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

        private void HideLegacyBlurChildren()
        {
            if (blur == null || hiddenBlurChildren.Count > 0) return;

            HideLegacyBlurChild(blur.transform.Find("Image"));
            HideLegacyBlurChild(blur.transform.Find("BannerLine"));
        }

        private void HideLegacyBlurChild(Transform child)
        {
            if (child == null) return;
            var go = child.gameObject;
            hiddenBlurChildren.Add(new KeyValuePair<GameObject, bool>(go, go.activeSelf));
            go.SetActive(false);
        }

        private void RestoreHiddenBlurChildren()
        {
            for (var i = 0; i < hiddenBlurChildren.Count; i++)
            {
                var entry = hiddenBlurChildren[i];
                if (entry.Key != null)
                {
                    entry.Key.SetActive(entry.Value);
                }
            }
            hiddenBlurChildren.Clear();
        }

        private ScreenFilterEffect ResolveScreenFilterEffect()
        {
            if (screenFilterEffect != null) return screenFilterEffect;

            var mainCam = Camera.main;
            if (mainCam != null)
            {
                screenFilterEffect = mainCam.GetComponent<ScreenFilterEffect>();
            }

            if (screenFilterEffect == null)
            {
                screenFilterEffect = FindObjectOfType<ScreenFilterEffect>(true);
            }

            return screenFilterEffect;
        }

        private RawImage CreatePreviewBackground(Texture2D previewBg)
        {
            if (previewBg == null) return null;

            var maskGo = new GameObject("RuntimeNextEpBgMask", typeof(RectTransform), typeof(RectMask2D));
            maskGo.layer = gameObject.layer;
            var maskRt = maskGo.GetComponent<RectTransform>();
            maskRt.SetParent(transform, false);
            maskRt.anchorMin = Vector2.zero;
            maskRt.anchorMax = Vector2.one;
            maskRt.offsetMin = Vector2.zero;
            maskRt.offsetMax = Vector2.zero;
            maskRt.SetSiblingIndex(0);
            runtimeObjects.Add(maskGo);

            var imgGo = new GameObject("RuntimeNextEpBgImage", typeof(RectTransform), typeof(RawImage));
            imgGo.layer = gameObject.layer;
            var imgRt = imgGo.GetComponent<RectTransform>();
            imgRt.SetParent(maskRt, false);
            imgRt.anchorMin = imgRt.anchorMax = Vector2.one * .5f;
            imgRt.offsetMin = Vector2.zero;
            imgRt.offsetMax = Vector2.zero;
            imgRt.pivot = new Vector2(0.5f, 0.5f);

            var raw = imgGo.GetComponent<RawImage>();
            raw.texture = previewBg;
            raw.raycastTarget = false;
            raw.color = new Color(1f, 1f, 1f, 0f);

            return raw;
        }

        private UnityEngine.UI.Image CreateDimOverlay(int siblingIndex)
        {
            var dimGo = new GameObject("RuntimeBannerDim", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            dimGo.layer = gameObject.layer;
            var rt = dimGo.GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.SetSiblingIndex(siblingIndex);

            var img = dimGo.GetComponent<UnityEngine.UI.Image>();
            img.raycastTarget = false;
            img.color = DimBaseRgb;
            runtimeObjects.Add(dimGo);
            return img;
        }

        private CanvasGroup CreateBorderFrame(int siblingIndex)
        {
            var frameGo = new GameObject("RuntimeBannerDeco", typeof(RectTransform), typeof(CanvasGroup));
            frameGo.layer = gameObject.layer;
            var frameRt = frameGo.GetComponent<RectTransform>();
            frameRt.SetParent(transform, false);
            frameRt.anchorMin = Vector2.zero;
            frameRt.anchorMax = Vector2.one;
            frameRt.offsetMin = Vector2.zero;
            frameRt.offsetMax = Vector2.zero;
            frameRt.SetSiblingIndex(siblingIndex);

            var cg = frameGo.GetComponent<CanvasGroup>();
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;

            var titleFrame = GetOrCreateTitleFrameSprite();
            activeFrameRoot = frameRt;
            ApplyTitleFrame(frameRt, titleFrame);
            runtimeObjects.Add(frameGo);
            return cg;
        }

        private void ApplyTitleFrame(RectTransform frameRt, Sprite titleFrame)
        {
            // Keep the animated group and its current alpha across texture changes.
            foreach (Transform child in frameRt)
            {
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }

            GetSafeAreaInsets(out var safeLeft, out var safeRight, out var safeBottom, out var safeTop);
            if (titleFrame != null)
            {
                var decoGo = new GameObject("ScenarioTitleFrame", typeof(RectTransform), typeof(UnityEngine.UI.Image));
                decoGo.layer = gameObject.layer;
                var decoRt = decoGo.GetComponent<RectTransform>();
                decoRt.SetParent(frameRt, false);
                decoRt.anchorMin = Vector2.zero;
                decoRt.anchorMax = Vector2.one;
                decoRt.offsetMin = new Vector2(TitleFrameInsetPx + safeLeft, TitleFrameInsetPx + safeBottom);
                decoRt.offsetMax = new Vector2(-(TitleFrameInsetPx + safeRight), -(TitleFrameInsetPx + safeTop));
                activeDecoFrameRect = decoRt;
                activeFallbackBorderRoot = null;

                var img = decoGo.GetComponent<UnityEngine.UI.Image>();
                img.sprite = titleFrame;
                img.type = UnityEngine.UI.Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = TitleFramePpuMultiplier;
                img.color = Color.white;
                img.raycastTarget = false;

                img.material = linearFrame;
            }
            else
            {
                CreateBorderStrip(frameRt, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f),
                    new Vector2(BorderInsetPx + safeLeft, -(BorderInsetPx + safeTop + BorderThicknessPx)),
                    new Vector2(-(BorderInsetPx + safeRight), -(BorderInsetPx + safeTop)));
                CreateBorderStrip(frameRt, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(BorderInsetPx + safeLeft, BorderInsetPx + safeBottom),
                    new Vector2(-(BorderInsetPx + safeRight), BorderInsetPx + safeBottom + BorderThicknessPx));
                CreateBorderStrip(frameRt, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f),
                    new Vector2(BorderInsetPx + safeLeft, BorderInsetPx + safeBottom),
                    new Vector2(BorderInsetPx + safeLeft + BorderThicknessPx, -(BorderInsetPx + safeTop)));
                CreateBorderStrip(frameRt, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f),
                    new Vector2(-(BorderInsetPx + safeRight + BorderThicknessPx), BorderInsetPx + safeBottom),
                    new Vector2(-(BorderInsetPx + safeRight), -(BorderInsetPx + safeTop)));
                activeDecoFrameRect = null;
                activeFallbackBorderRoot = frameRt;
            }
        }

        private void ApplyFallbackBorderStripOffsets(RectTransform frameRt, float safeLeft, float safeRight, float safeBottom, float safeTop)
        {
            var top = frameRt.Find("Top") as RectTransform;
            if (top != null)
            {
                top.offsetMin = new Vector2(BorderInsetPx + safeLeft, -(BorderInsetPx + safeTop + BorderThicknessPx));
                top.offsetMax = new Vector2(-(BorderInsetPx + safeRight), -(BorderInsetPx + safeTop));
            }

            var bottom = frameRt.Find("Bottom") as RectTransform;
            if (bottom != null)
            {
                bottom.offsetMin = new Vector2(BorderInsetPx + safeLeft, BorderInsetPx + safeBottom);
                bottom.offsetMax = new Vector2(-(BorderInsetPx + safeRight), BorderInsetPx + safeBottom + BorderThicknessPx);
            }

            var left = frameRt.Find("Left") as RectTransform;
            if (left != null)
            {
                left.offsetMin = new Vector2(BorderInsetPx + safeLeft, BorderInsetPx + safeBottom);
                left.offsetMax = new Vector2(BorderInsetPx + safeLeft + BorderThicknessPx, -(BorderInsetPx + safeTop));
            }

            var right = frameRt.Find("Right") as RectTransform;
            if (right != null)
            {
                right.offsetMin = new Vector2(-(BorderInsetPx + safeRight + BorderThicknessPx), BorderInsetPx + safeBottom);
                right.offsetMax = new Vector2(-(BorderInsetPx + safeRight), -(BorderInsetPx + safeTop));
            }
        }

        private Sprite GetOrCreateTitleFrameSprite() => titleFramePng.GetOrCreateSprite(ref titleFrameSprite);

        private static void CreateBorderStrip(Transform parent, string stripName, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            var go = new GameObject(stripName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            go.layer = parent.gameObject.layer;
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;

            var img = go.GetComponent<UnityEngine.UI.Image>();
            img.color = Color.white;
            img.raycastTarget = false;
        }

        private void CreateBlackBars(out RectTransform bgTop, out RectTransform bgBottom)
        {
            bgTop = CreateBlackBar("RuntimeBannerBgTop");
            bgBottom = CreateBlackBar("RuntimeBannerBgBottom");
            ApplyBlackBars(bgTop, bgBottom, 1f);
        }

        private RectTransform CreateBlackBar(string barName)
        {
            var go = new GameObject(barName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            go.layer = gameObject.layer;
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.SetAsLastSibling();

            var img = go.GetComponent<UnityEngine.UI.Image>();
            img.color = Color.black;
            img.raycastTarget = false;
            runtimeObjects.Add(go);
            return rt;
        }

        private static void ApplyBlackBars(RectTransform bgTop, RectTransform bgBottom, float closeProgress)
        {
            var c = Mathf.Clamp01(closeProgress);
            var visible = c > 0.0001f;
            var halfSpan = 0.5f * c;

            if (bgTop != null)
            {
                if (bgTop.gameObject.activeSelf != visible) bgTop.gameObject.SetActive(visible);
                if (visible)
                {
                    bgTop.anchorMin = new Vector2(0f, 1f - halfSpan);
                    bgTop.anchorMax = new Vector2(1f, 1f);
                    bgTop.offsetMin = Vector2.zero;
                    bgTop.offsetMax = Vector2.zero;
                }
            }

            if (bgBottom != null)
            {
                if (bgBottom.gameObject.activeSelf != visible) bgBottom.gameObject.SetActive(visible);
                if (visible)
                {
                    bgBottom.anchorMin = new Vector2(0f, 0f);
                    bgBottom.anchorMax = new Vector2(1f, halfSpan);
                    bgBottom.offsetMin = Vector2.zero;
                    bgBottom.offsetMax = Vector2.zero;
                }
            }
        }

        private UnityEngine.UI.Image CreateBlackOverlay()
        {
            var go = new GameObject("RuntimeBannerBgBlack", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            go.layer = gameObject.layer;
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.SetAsLastSibling();

            var img = go.GetComponent<UnityEngine.UI.Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = false;
            go.SetActive(false);
            runtimeObjects.Add(go);
            return img;
        }

        private static void SetGraphicAlpha(Graphic graphic, float alpha)
        {
            if (graphic == null) return;
            var c = graphic.color;
            c.a = Mathf.Clamp01(alpha);
            graphic.color = c;
        }

        private static void SetGraphicAlphaWithRuby(Graphic graphic, List<Text> rubyItems, float alpha)
        {
            SetGraphicAlpha(graphic, alpha);
            if (rubyItems == null) return;

            for (var i = 0; i < rubyItems.Count; i++)
            {
                SetGraphicAlpha(rubyItems[i], alpha);
            }
        }

        private static void ParseNextEpisodeTexts(string command, out bool useBanner2, out string arg1, out string arg2)
        {
            useBanner2 = false;
            arg1 = string.Empty;
            arg2 = string.Empty;
            if (string.IsNullOrWhiteSpace(command)) return;

            var quoted = new List<string>(2);
            var idx = 0;
            while (idx < command.Length)
            {
                var open = command.IndexOf('`', idx);
                if (open < 0) break;
                var close = command.IndexOf('`', open + 1);
                if (close < 0)
                {
                    quoted.Add(command.Substring(open + 1));
                    break;
                }

                quoted.Add(command.Substring(open + 1, close - open - 1));
                idx = close + 1;
            }

            if (quoted.Count >= 2)
            {
                useBanner2 = true;
                arg1 = quoted[0];
                arg2 = quoted[1];
                return;
            }

            if (quoted.Count == 1)
            {
                useBanner2 = false;
                arg1 = quoted[0];
                return;
            }

            // Fallback for unpreprocessed raw command
            var parts = command.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var fallbackTokens = new List<string>();
            for (var i = 1; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("bg=", StringComparison.OrdinalIgnoreCase)) continue;
                fallbackTokens.Add(parts[i].Trim('"'));
            }

            if (fallbackTokens.Count >= 2)
            {
                useBanner2 = true;
                arg1 = fallbackTokens[0];
                arg2 = string.Join(" ", fallbackTokens, 1, fallbackTokens.Count - 1);
            }
            else if (fallbackTokens.Count == 1)
            {
                arg1 = fallbackTokens[0];
            }
        }
    }
}

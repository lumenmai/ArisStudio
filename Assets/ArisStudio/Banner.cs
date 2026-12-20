using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class Banner : MonoBehaviour, ISnappableStageModule
    {
        // Official Blue Archive UIAni_Scenario_Title & UIAni_Scenario_NextEpisode timings
        private const float TitleIntroDuration = 3.000f;
        private const float TitleFadeOutDuration = 0.500f;
        private const float NextEpisodeTotalDuration = 3.350f;

        private const float BarMidCloseRatio = 0.9446f; // (1410 - 78.105) / 1410
        private const float BorderInsetPx = 28f;
        private const float BorderThicknessPx = 2f;
        private const float BannerBarSideInsetPx = 46f;
        private const float TitleFrameInsetPx = 37.5f; // Official 50px @ 1440p -> 37.5px @ 1080p
        private const float TitleFramePpuMultiplier = 4f / 3f; // Scale 1440p 9-slice border accurately for 1080p
        private const float TitleEffectStartTime = 0.1833f;
        private const float NextEpisodeEffectStartTime = 0.317f; // Official UIAni_Scenario_NextEpisode particle start
        private const float PatternMaxAlpha = 0.90f;
        private const float OfficialPatternWidth1080p = 1056f; // Official 1408px @ 1440p -> 1056px @ 1080p
        private const int OfficialMainTitleFontSize = 82;
        private const int OfficialSubtitleFontSize = 46;
        private const float OfficialBannerBarHeight = 290f;

        private const string AdditiveShaderResourceName = "ArisStudioUiAdditive";
        private const string AdditiveShaderName = "ArisStudio/UIAdditive";
        private const string RubyOverlayContainerName = "RuntimeBannerRubyContainer";

        private static readonly Color DimBaseRgb = new Color(27f / 255f, 29f / 255f, 31f / 255f, 1f); // #1B1D1F
        private static readonly Color OfficialMainTitleColor = new Color(70f / 255f, 99f / 255f, 153f / 255f, 1f); // #466399
        private static readonly Color OfficialSubtitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 0.502f); // #2D4664 @ 0.502
        private static readonly Color NumberLineOfficialColor = new Color(1f, 228f / 255f, 1f / 255f, 0.90f); // #FFE401 @ 0.90
        private static readonly Color LoopTriangleColor = new Color(230f / 255f, 206f / 255f, 64f / 255f, 1f); // #E6CE40
        private static readonly Color[] BurstTrianglePalette =
        {
            new Color(64f / 255f, 230f / 255f, 196f / 255f, 1f), // #40E6C4 mint
            new Color(237f / 255f, 220f / 255f, 121f / 255f, 1f), // #EDDC79 yellow
            new Color(214f / 255f, 78f / 255f, 148f / 255f, 1f), // #D64E94 pink
            new Color(113f / 255f, 62f / 255f, 176f / 255f, 1f), // #713EB0 purple
        };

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
        private readonly Dictionary<Transform, Vector3> savedLocalScales = new Dictionary<Transform, Vector3>();
        private readonly Dictionary<Graphic, Color> savedGraphicColors = new Dictionary<Graphic, Color>();
        private readonly Dictionary<CanvasGroup, float> savedCanvasGroupAlphas = new Dictionary<CanvasGroup, float>();
        private List<RubySpan> t1RubySpans = new List<RubySpan>();
        private List<RubySpan> t21RubySpans = new List<RubySpan>();
        private List<RubySpan> t22RubySpans = new List<RubySpan>();

        private RectTransform activeDecoFrameRect;
        private RectTransform activeFallbackBorderRoot;
        private int lastSafeScreenWidth;
        private int lastSafeScreenHeight;
        private Rect lastSafeArea;

        private Material uiAdditiveMaterial;
        private readonly EffectPng titleFramePng = new EffectPng(EffectPng.Asset.Scenario_Title_Frame);
        private readonly EffectPng fxLinePng = new EffectPng(EffectPng.Asset.FX_TEX_Gra_W_Line_01);
        private readonly EffectPng fxTrianglePng = new EffectPng(EffectPng.Asset.FX_TEX_Triangle_02);
        private RectTransform activeFrameRoot;
        private Sprite titleFrameSprite;
        private Sprite fxLineSprite;
        private Sprite fxTriangleSprite;
        private TitleEffectRig activeEffectRig;

        internal void SetDataPath(string root)
        {
            titleFramePng.Load(root, RefreshTitleFrame);
            fxLinePng.Load(root, RefreshFxLine);
            fxTrianglePng.Load(root, RefreshFxTriangle);
        }

        private void RefreshTitleFrame()
        {
            if (titleFrameSprite != null) Destroy(titleFrameSprite);
            titleFrameSprite = null;
            if (activeFrameRoot != null)
                ApplyTitleFrame(activeFrameRoot, titleFramePng.Texture != null ? GetOrCreateTitleFrameSprite() : null);
        }

        private void RefreshFxLine()
        {
            if (fxLineSprite != null) Destroy(fxLineSprite);
            fxLineSprite = null;
            activeEffectRig?.SetLineSprite(fxLinePng.Texture != null ? GetOrCreateFxLineSprite() : null);
        }

        private void RefreshFxTriangle()
        {
            if (fxTriangleSprite != null) Destroy(fxTriangleSprite);
            fxTriangleSprite = null;
            activeEffectRig?.SetTriangleSprite(fxTrianglePng.Texture != null ? GetOrCreateFxTriangleSprite() : null);
        }

        private void Awake()
        {
            EnsureCanvasGroup();
            ApplyOfficialBannerVisualStyle();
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
                if (activeEffectRig != null && sequenceCoroutine != null)
                {
                    fxLinePng.Retry();
                    fxTrianglePng.Retry();
                }
            }
        }

        private void ApplyOfficialBannerVisualStyle()
        {
            ApplyBannerBarHeight(b1);
            ApplyBannerBarHeight(b2);
            ApplyOfficialPatternStyle(b1);
            ApplyOfficialPatternStyle(b2);

            ApplyMainTitleStyle(t1);
            ApplyMainTitleStyle(t22);

            if (t21 != null)
            {
                t21.fontSize = OfficialSubtitleFontSize;
                TextArea.ApplyFont(t21, t21.font, FontStyle.Bold);
                t21.color = OfficialSubtitleColor;
                t21.supportRichText = true;
                t21.verticalOverflow = VerticalWrapMode.Overflow;
            }
        }

        private static void ApplyBannerBarHeight(GameObject barGo)
        {
            if (barGo == null) return;
            var rt = barGo.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.sizeDelta = new Vector2(rt.sizeDelta.x, OfficialBannerBarHeight);
            }
        }

        private static void ApplyOfficialPatternStyle(GameObject panel)
        {
            var patternImages = CollectPatternImages(panel);
            for (var i = 0; i < patternImages.Count; i++)
            {
                var img = patternImages[i];
                if (img == null) continue;
                var rt = img.rectTransform;
                if (rt == null) continue;

                rt.sizeDelta = new Vector2(OfficialPatternWidth1080p, rt.sizeDelta.y);

                var isRightPattern =
                    img.name.Equals("BannerEdge2", StringComparison.OrdinalIgnoreCase) ||
                    img.name.IndexOf("Right", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isRightPattern)
                {
                    // Official Pattern/Right uses mFlip = 1 (pure horizontal flip) rather than 180-degree Z rotation.
                    rt.anchorMin = new Vector2(1f, 0f);
                    rt.anchorMax = new Vector2(1f, 1f);
                    rt.pivot = new Vector2(0f, 0.5f);
                    rt.anchoredPosition = Vector2.zero;
                    rt.localRotation = Quaternion.identity;
                    var s = rt.localScale;
                    var sx = Mathf.Abs(s.x) > 0.0001f ? Mathf.Abs(s.x) : 1f;
                    var sy = Mathf.Abs(s.y) > 0.0001f ? Mathf.Abs(s.y) : 1f;
                    var sz = Mathf.Abs(s.z) > 0.0001f ? Mathf.Abs(s.z) : 1f;
                    rt.localScale = new Vector3(-sx, sy, sz);
                }
            }
        }

        private static void ApplyMainTitleStyle(Text txt)
        {
            if (txt == null) return;
            txt.fontSize = OfficialMainTitleFontSize;
            TextArea.ApplyFont(txt, txt.font, FontStyle.Bold);
            txt.color = OfficialMainTitleColor;
            txt.supportRichText = true;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
        }

        private void OnDisable()
        {
            CloseBannerImmediate();
        }

        private void OnDestroy()
        {
            ClearBannerScreenBlur(0f);

            titleFramePng.Dispose();
            fxLinePng.Dispose();
            fxTrianglePng.Dispose();

            if (uiAdditiveMaterial != null)
            {
                Destroy(uiAdditiveMaterial);
                uiAdditiveMaterial = null;
            }

            if (titleFrameSprite != null)
            {
                Destroy(titleFrameSprite);
                titleFrameSprite = null;
            }

            if (fxLineSprite != null)
            {
                Destroy(fxLineSprite);
                fxLineSprite = null;
            }

            if (fxTriangleSprite != null)
            {
                Destroy(fxTriangleSprite);
                fxTriangleSprite = null;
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
                sequenceCoroutine = StartCoroutine(PlayTitleSequence(useBanner2: false));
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
            if (t21 != null) t21.text = PreprocessBannerText(rawSub, out t21RubySpans);
            if (t22 != null) t22.text = PreprocessBannerText(rawTitle, out t22RubySpans);

            if (gameObject.activeInHierarchy)
            {
                sequenceCoroutine = StartCoroutine(PlayTitleSequence(useBanner2: true));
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
                sequenceCoroutine = StartCoroutine(PlayNextEpisodeSequence(useBanner2, previewBg));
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
                activeEffectRig?.SetVisible(false);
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

            ClearBannerScreenBlur(0f);

            activeEffectRig = null;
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
            RestoreSavedVisualState();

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
            ApplyOfficialBannerVisualStyle();
            ApplySafeAreaLayout(force: true);
            isNextEpisodeMode = isNextEpisode;
            IsAutoClosing = isNextEpisode;
            IsIntroFinished = false;
            nextEpisodeOnCompleted = onCompleted;
        }

        private void ShowStaticTitleFallback(bool useBanner2)
        {
            var panel = useBanner2 ? b2 : b1;
            if (panel != null)
            {
                DisableAnimators(panel);
                panel.SetActive(true);
                if (useBanner2)
                {
                    CreateRubyOverlaysForText(t21, t21RubySpans);
                    CreateRubyOverlaysForText(t22, t22RubySpans);
                }
                else
                {
                    CreateRubyOverlaysForText(t1, t1RubySpans);
                }
            }
            ActivateBlurVisual(0f);
            IsIntroFinished = true;
        }

        private IEnumerator PlayTitleSequence(bool useBanner2)
        {
            var panel = useBanner2 ? b2 : b1;
            var titleText = useBanner2 ? t22 : t1;
            var numberGroup = useBanner2 ? ResolveLabelNumberGroup() : null;
            var numberText = useBanner2 ? t21 : null;
            var labelSetTransform = ResolveLabelSetTransform(useBanner2);

            if (panel != null)
            {
                DisableAnimators(panel);
                panel.SetActive(true);
            }

            // Activate full-stage blur (or UI Blur.shader fallback) at 0.000s
            ActivateBlurVisual(0.18f);

            var dimSibling = blur != null && blur.transform.parent == transform
                ? blur.transform.GetSiblingIndex() + 1
                : 0;
            var dimImage = CreateDimOverlay(dimSibling);
            var decoGroup = CreateBorderFrame(dimImage.transform.GetSiblingIndex() + 1);
            var effectSibling = panel != null && panel.transform.parent == transform
                ? panel.transform.GetSiblingIndex() + 1
                : decoGroup.transform.GetSiblingIndex() + 1;
            var effectRig = CreateTitleEffectRig(effectSibling, TitleEffectStartTime, TitleIntroDuration);
            activeEffectRig = effectRig;

            var patternImages = CollectPatternImages(panel);
            for (var i = 0; i < patternImages.Count; i++)
            {
                SaveGraphicColorIfNeeded(patternImages[i]);
            }

            if (useBanner2)
            {
                ApplyOfficialNumberLineColor();
            }

            var panelGroup = panel != null ? EnsurePanelCanvasGroup(panel) : null;
            var basePanelScale = panel != null ? GetOrSaveLocalScale(panel.transform) : Vector3.one;
            var baseLabelSetScale = labelSetTransform != null ? GetOrSaveLocalScale(labelSetTransform) : Vector3.one;
            if (titleText != null) SaveGraphicColorIfNeeded(titleText);
            if (numberText != null) SaveGraphicColorIfNeeded(numberText);
            if (numberGroup != null) SaveCanvasGroupAlphaIfNeeded(numberGroup);
            if (panelGroup != null) SaveCanvasGroupAlphaIfNeeded(panelGroup);

            var titleRubyItems = CreateRubyOverlaysForText(titleText, useBanner2 ? t22RubySpans : t1RubySpans);
            var numberRubyItems = useBanner2 ? CreateRubyOverlaysForText(numberText, t21RubySpans) : null;

            snapActiveSequenceAction = () =>
            {
                if (bannerActivatedScreenBlur)
                {
                    SetScreenBlur(ResolveScreenFilterEffect(), 1.0f, 0f);
                }

                ApplyTitleFrame(
                    TitleIntroDuration,
                    dimImage,
                    decoGroup,
                    panel,
                    panelGroup,
                    basePanelScale,
                    patternImages,
                    effectRig,
                    labelSetTransform,
                    baseLabelSetScale,
                    numberGroup,
                    numberText,
                    numberRubyItems,
                    titleText,
                    titleRubyItems);
                IsIntroFinished = true;
            };

            // Initial t=0.000s state
            ApplyTitleFrame(
                0f,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                patternImages,
                effectRig,
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                numberRubyItems,
                titleText,
                titleRubyItems);

            var elapsed = 0f;
            while (elapsed < TitleIntroDuration)
            {
                yield return null;
                elapsed += GetDeltaTime();
                ApplyTitleFrame(
                    Mathf.Min(elapsed, TitleIntroDuration),
                    dimImage,
                    decoGroup,
                    panel,
                    panelGroup,
                    basePanelScale,
                    patternImages,
                    effectRig,
                    labelSetTransform,
                    baseLabelSetScale,
                    numberGroup,
                    numberText,
                    numberRubyItems,
                    titleText,
                    titleRubyItems);
            }

            ApplyTitleFrame(
                TitleIntroDuration,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                patternImages,
                effectRig,
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                numberRubyItems,
                titleText,
                titleRubyItems);

            snapActiveSequenceAction = null;
            IsIntroFinished = true;
            sequenceCoroutine = null;
        }

        private static void ApplyTitleFrame(
            float t,
            UnityEngine.UI.Image dimImage,
            CanvasGroup decoGroup,
            GameObject panel,
            CanvasGroup panelGroup,
            Vector3 basePanelScale,
            List<UnityEngine.UI.Image> patternImages,
            TitleEffectRig effectRig,
            Transform labelSetTransform,
            Vector3 baseLabelSetScale,
            CanvasGroup numberGroup,
            Text numberText,
            List<Text> numberRubyItems,
            Text titleText,
            List<Text> titleRubyItems)
        {
            // Dim (#1B1D1F): alpha 0 -> 0.90 (0.000..0.1833s), holds 0.90
            var dimAlpha = t < 0.1833f
                ? Mathf.Lerp(0f, 0.90f, t / 0.1833f)
                : 0.90f;
            SetImageAlpha(dimImage, DimBaseRgb, dimAlpha);

            // Deco (Scenario_Title_Frame 9-slice, 37.5px inset): alpha 0.10 -> 0.40 (0.000..0.3833s), holds 0.40
            if (decoGroup != null)
            {
                decoGroup.alpha = t < 0.3833f
                    ? Mathf.Lerp(0.10f, 0.40f, t / 0.3833f)
                    : 0.40f;
            }

            // BG_Title (b1 or b2): scaleY 0.01 (@0.150s) -> 0.60 (@0.2333s) -> 0.9748 (@0.4667s) -> 1.00 (@0.7167s)
            float scaleY;
            if (t < 0.150f)
            {
                scaleY = 0.01f;
            }
            else if (t < 0.2333f)
            {
                scaleY = Mathf.Lerp(0.01f, 0.60f, (t - 0.150f) / (0.2333f - 0.150f));
            }
            else if (t < 0.4667f)
            {
                scaleY = Mathf.Lerp(0.60f, 0.9748f, (t - 0.2333f) / (0.4667f - 0.2333f));
            }
            else if (t < 0.7167f)
            {
                scaleY = Mathf.Lerp(0.9748f, 1.00f, (t - 0.4667f) / (0.7167f - 0.4667f));
            }
            else
            {
                scaleY = 1.00f;
            }

            if (panel != null)
            {
                panel.transform.localScale = new Vector3(basePanelScale.x, basePanelScale.y * scaleY, basePanelScale.z);
            }

            // Panel CanvasGroup alpha: 0.10 (@0.150s) -> 0.50 (@0.4667s) -> 0.902 (@0.550s) -> 1.00 (@1.250s)
            float panelAlpha;
            if (t < 0.150f)
            {
                panelAlpha = 0f;
            }
            else if (t < 0.4667f)
            {
                panelAlpha = Mathf.Lerp(0.10f, 0.50f, (t - 0.150f) / (0.4667f - 0.150f));
            }
            else if (t < 0.550f)
            {
                panelAlpha = Mathf.Lerp(0.50f, 0.902f, (t - 0.4667f) / (0.550f - 0.4667f));
            }
            else if (t < 1.250f)
            {
                panelAlpha = Mathf.Lerp(0.902f, 1.00f, (t - 0.550f) / (1.250f - 0.550f));
            }
            else
            {
                panelAlpha = 1.00f;
            }

            if (panelGroup != null)
            {
                panelGroup.alpha = panelAlpha;
            }

            // Title/BG/Pattern/Left|Right independent alpha: 0.2333s: 0.10 -> 0.6333s: 1.00, capped by official mColor.a = 0.90
            if (patternImages != null && patternImages.Count > 0)
            {
                float patternTrack;
                if (t < 0.2333f)
                {
                    patternTrack = 0.10f;
                }
                else if (t < 0.6333f)
                {
                    patternTrack = Mathf.Lerp(0.10f, 1.00f, (t - 0.2333f) / (0.6333f - 0.2333f));
                }
                else
                {
                    patternTrack = 1.00f;
                }

                var patternAlpha = patternTrack * PatternMaxAlpha;
                for (var i = 0; i < patternImages.Count; i++)
                {
                    SetGraphicAlpha(patternImages[i], patternAlpha);
                }
            }

            // Official 7-emitter FX_UI_Scenario_New_Particles: active [0.1833s, 3.000s)
            effectRig?.UpdateAtTime(t);

            // Official BG/LabelSet slow push-in scale: 0.95 (@0.6333s) -> 1.00 (@0.850s) -> 1.02 (@3.000s)
            // Applied uniformly to the entire label group (main title + chapter subtitle + #FFE401 line).
            if (labelSetTransform != null)
            {
                float labelSetScale;
                if (t < 0.6333f)
                {
                    labelSetScale = 0.95f;
                }
                else if (t < 0.850f)
                {
                    labelSetScale = Mathf.Lerp(0.95f, 1.00f, (t - 0.6333f) / (0.850f - 0.6333f));
                }
                else
                {
                    labelSetScale = Mathf.Lerp(1.00f, 1.02f, Mathf.Clamp01((t - 0.850f) / (TitleIntroDuration - 0.850f)));
                }
                labelSetTransform.localScale = baseLabelSetScale * labelSetScale;
            }

            // Label_Number (t21 / Line, if b2): alpha 0.08 (@0.3333s) -> 0.761 (@0.4667s) -> 1.00 (@1.0167s)
            if (numberGroup != null || numberText != null)
            {
                float numberAlpha;
                if (t < 0.3333f)
                {
                    numberAlpha = 0f;
                }
                else if (t < 0.4667f)
                {
                    numberAlpha = Mathf.Lerp(0.08f, 0.761f, (t - 0.3333f) / (0.4667f - 0.3333f));
                }
                else if (t < 1.0167f)
                {
                    numberAlpha = Mathf.Lerp(0.761f, 1.00f, (t - 0.4667f) / (1.0167f - 0.4667f));
                }
                else
                {
                    numberAlpha = 1.00f;
                }

                if (numberGroup != null)
                {
                    numberGroup.alpha = numberAlpha;
                }
                else
                {
                    SetGraphicAlphaWithRuby(numberText, numberRubyItems, numberAlpha * OfficialSubtitleColor.a);
                }
            }

            // Label_Title (t1 or t22): alpha 0.10 (@0.6333s) -> 0.90 (@0.850s) -> 1.00 (@1.250s)
            if (titleText != null)
            {
                float titleAlpha;
                if (t < 0.6333f)
                {
                    titleAlpha = 0f;
                }
                else if (t < 0.850f)
                {
                    titleAlpha = Mathf.Lerp(0.10f, 0.90f, (t - 0.6333f) / (0.850f - 0.6333f));
                }
                else if (t < 1.250f)
                {
                    titleAlpha = Mathf.Lerp(0.90f, 1.00f, (t - 0.850f) / (1.250f - 0.850f));
                }
                else
                {
                    titleAlpha = 1.00f;
                }
                SetGraphicAlphaWithRuby(titleText, titleRubyItems, titleAlpha);
            }
        }

        private IEnumerator PlayNextEpisodeSequence(bool useBanner2, Texture2D previewBg)
        {
            var panel = useBanner2 ? b2 : b1;
            var titleText = useBanner2 ? t22 : t1;
            var numberGroup = useBanner2 ? ResolveLabelNumberGroup() : null;
            var numberText = useBanner2 ? t21 : null;
            var labelSetTransform = ResolveLabelSetTransform(useBanner2);

            if (panel != null)
            {
                DisableAnimators(panel);
                panel.SetActive(true);
            }

            // Layer order (back -> front):
            // 1. Optional BG_Image preview (index 0)
            // 2. Blur (scene child, fallback only)
            // 3. Dim (after Blur)
            // 4. Deco (after Dim)
            // 5. b1 / b2 (scene children)
            // 6. 7-emitter TitleEffectRig particles (after b1 / b2)
            // 7. BG_Top & BG_Bottom black shutter bars (near top)
            // 8. BG_Black full-screen fade overlay (very top)
            var previewImage = CreatePreviewBackground(previewBg);
            var dimSibling = blur != null && blur.transform.parent == transform
                ? blur.transform.GetSiblingIndex() + 1
                : (previewImage != null ? 1 : 0);
            var dimImage = CreateDimOverlay(dimSibling);
            var decoGroup = CreateBorderFrame(dimImage.transform.GetSiblingIndex() + 1);
            var effectSibling = panel != null && panel.transform.parent == transform
                ? panel.transform.GetSiblingIndex() + 1
                : decoGroup.transform.GetSiblingIndex() + 1;
            var effectRig = CreateTitleEffectRig(effectSibling, NextEpisodeEffectStartTime, NextEpisodeTotalDuration);
            activeEffectRig = effectRig;
            CreateBlackBars(out var bgTop, out var bgBottom);
            var bgBlack = CreateBlackOverlay();

            var patternImages = CollectPatternImages(panel);
            for (var i = 0; i < patternImages.Count; i++)
            {
                SaveGraphicColorIfNeeded(patternImages[i]);
            }

            if (useBanner2)
            {
                ApplyOfficialNumberLineColor();
            }

            var panelGroup = panel != null ? EnsurePanelCanvasGroup(panel) : null;
            var basePanelScale = panel != null ? GetOrSaveLocalScale(panel.transform) : Vector3.one;
            var baseLabelSetScale = labelSetTransform != null ? GetOrSaveLocalScale(labelSetTransform) : Vector3.one;
            if (titleText != null) SaveGraphicColorIfNeeded(titleText);
            if (numberText != null) SaveGraphicColorIfNeeded(numberText);
            if (numberGroup != null) SaveCanvasGroupAlphaIfNeeded(numberGroup);
            if (panelGroup != null) SaveCanvasGroupAlphaIfNeeded(panelGroup);

            var titleRubyItems = CreateRubyOverlaysForText(titleText, useBanner2 ? t22RubySpans : t1RubySpans);
            var numberRubyItems = useBanner2 ? CreateRubyOverlaysForText(numberText, t21RubySpans) : null;

            snapActiveSequenceAction = () =>
            {
                var cb = nextEpisodeOnCompleted;
                nextEpisodeOnCompleted = null;
                CloseBannerImmediate();
                IsIntroFinished = true;
                cb?.Invoke();
            };

            var blurActivated = false;
            var blurDeactivated = false;

            ApplyNextEpisodeFrame(
                0f,
                bgTop,
                bgBottom,
                previewImage,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                patternImages,
                effectRig,
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                numberRubyItems,
                titleText,
                titleRubyItems,
                bgBlack);

            var elapsed = 0f;
            while (elapsed < NextEpisodeTotalDuration)
            {
                yield return null;
                elapsed += GetDeltaTime();
                var t = Mathf.Min(elapsed, NextEpisodeTotalDuration);

                // Brief blur active 0.100..0.4667s
                if (!blurActivated && t >= 0.100f)
                {
                    blurActivated = true;
                    ActivateBlurVisual(0.08f);
                }

                if (!blurDeactivated && t >= 0.4667f)
                {
                    blurDeactivated = true;
                    DeactivateBlurVisual(0.10f);
                }

                ApplyNextEpisodeFrame(
                    t,
                    bgTop,
                    bgBottom,
                    previewImage,
                    dimImage,
                    decoGroup,
                    panel,
                    panelGroup,
                    basePanelScale,
                    patternImages,
                    effectRig,
                    labelSetTransform,
                    baseLabelSetScale,
                    numberGroup,
                    numberText,
                    numberRubyItems,
                    titleText,
                    titleRubyItems,
                    bgBlack);
            }

            ApplyNextEpisodeFrame(
                NextEpisodeTotalDuration,
                bgTop,
                bgBottom,
                previewImage,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                patternImages,
                effectRig,
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                numberRubyItems,
                titleText,
                titleRubyItems,
                bgBlack);

            var completedCallback = nextEpisodeOnCompleted;
            nextEpisodeOnCompleted = null;
            snapActiveSequenceAction = null;
            sequenceCoroutine = null;
            CloseBannerImmediate();
            IsIntroFinished = true;
            completedCallback?.Invoke();
        }

        private static void ApplyNextEpisodeFrame(
            float t,
            RectTransform bgTop,
            RectTransform bgBottom,
            RawImage previewImage,
            UnityEngine.UI.Image dimImage,
            CanvasGroup decoGroup,
            GameObject panel,
            CanvasGroup panelGroup,
            Vector3 basePanelScale,
            List<UnityEngine.UI.Image> patternImages,
            TitleEffectRig effectRig,
            Transform labelSetTransform,
            Vector3 baseLabelSetScale,
            CanvasGroup numberGroup,
            Text numberText,
            List<Text> numberRubyItems,
            Text titleText,
            List<Text> titleRubyItems,
            UnityEngine.UI.Image bgBlack)
        {
            // 0.000..0.5667s: BG_Top & BG_Bottom open from closed (1.0 -> 0.9446 @0.1833s -> 0.0 @0.5667s)
            float barClose;
            if (t < 0.1833f)
            {
                barClose = Mathf.Lerp(1.0f, BarMidCloseRatio, t / 0.1833f);
            }
            else if (t < 0.5667f)
            {
                barClose = Mathf.Lerp(BarMidCloseRatio, 0.0f, (t - 0.1833f) / (0.5667f - 0.1833f));
            }
            else
            {
                barClose = 0.0f;
            }
            ApplyBlackBars(bgTop, bgBottom, barClose);

            // 0.1833..0.4667s: Optional BG_Image preview scale 1.80 -> 1.10 (@0.2833s) -> 1.00 (@0.4667s), alpha 0 -> 1 (0.1833..0.2833s)
            if (previewImage != null)
            {
                float bgScale;
                if (t < 0.1833f)
                {
                    bgScale = 1.80f;
                }
                else if (t < 0.2833f)
                {
                    bgScale = Mathf.Lerp(1.80f, 1.10f, (t - 0.1833f) / (0.2833f - 0.1833f));
                }
                else if (t < 0.4667f)
                {
                    bgScale = Mathf.Lerp(1.10f, 1.00f, (t - 0.2833f) / (0.4667f - 0.2833f));
                }
                else
                {
                    bgScale = 1.00f;
                }
                previewImage.transform.localScale = new Vector3(bgScale, bgScale, 1f);

                float bgAlpha;
                if (t < 0.1833f)
                {
                    bgAlpha = 0f;
                }
                else if (t < 0.2833f)
                {
                    bgAlpha = Mathf.Lerp(0f, 1f, (t - 0.1833f) / (0.2833f - 0.1833f));
                }
                else
                {
                    bgAlpha = 1f;
                }
                previewImage.color = new Color(1f, 1f, 1f, bgAlpha);
            }

            // 0.2833..0.5833s: Dim (#1B1D1F) alpha 0.002 -> 0.90 (@0.4667s) -> 0.902 (@0.5833s), holds until 3.350s
            float dimAlpha;
            if (t < 0.2833f)
            {
                dimAlpha = 0f;
            }
            else if (t < 0.4667f)
            {
                dimAlpha = Mathf.Lerp(0.002f, 0.90f, (t - 0.2833f) / (0.4667f - 0.2833f));
            }
            else if (t < 0.5833f)
            {
                dimAlpha = Mathf.Lerp(0.90f, 0.902f, (t - 0.4667f) / (0.5833f - 0.4667f));
            }
            else
            {
                dimAlpha = 0.902f;
            }
            SetImageAlpha(dimImage, DimBaseRgb, dimAlpha);

            // 0.2833..3.150s: Deco alpha 0.002 (@0.2833s) -> 0.40 (@0.5833s) -> 0.502 (@2.900s) -> 0.02 (@3.150s)
            if (decoGroup != null)
            {
                float decoAlpha;
                if (t < 0.2833f)
                {
                    decoAlpha = 0f;
                }
                else if (t < 0.5833f)
                {
                    decoAlpha = Mathf.Lerp(0.002f, 0.40f, (t - 0.2833f) / (0.5833f - 0.2833f));
                }
                else if (t < 2.900f)
                {
                    decoAlpha = Mathf.Lerp(0.40f, 0.502f, (t - 0.5833f) / (2.900f - 0.5833f));
                }
                else if (t < 3.150f)
                {
                    decoAlpha = Mathf.Lerp(0.502f, 0.02f, (t - 2.900f) / (3.150f - 2.900f));
                }
                else
                {
                    decoAlpha = 0f;
                }
                decoGroup.alpha = decoAlpha;
            }

            // 0.2833..0.7667s: BG_Title scaleY 0.01 (@0.2833s) -> 0.60 (@0.3667s) -> 0.9748 (@0.5833s) -> 1.00 (@0.7667s)
            float scaleY;
            if (t < 0.2833f)
            {
                scaleY = 0.01f;
            }
            else if (t < 0.3667f)
            {
                scaleY = Mathf.Lerp(0.01f, 0.60f, (t - 0.2833f) / (0.3667f - 0.2833f));
            }
            else if (t < 0.5833f)
            {
                scaleY = Mathf.Lerp(0.60f, 0.9748f, (t - 0.3667f) / (0.5833f - 0.3667f));
            }
            else if (t < 0.7667f)
            {
                scaleY = Mathf.Lerp(0.9748f, 1.00f, (t - 0.5833f) / (0.7667f - 0.5833f));
            }
            else
            {
                scaleY = 1.00f;
            }

            if (panel != null)
            {
                panel.transform.localScale = new Vector3(basePanelScale.x, basePanelScale.y * scaleY, basePanelScale.z);
            }

            // Panel alpha: 0.004 (@0.2833s) -> 0.32 (@0.3667s) -> 0.902 (@0.650s) -> 1.00 (@1.500s), fade 1.0 -> 0.0 (2.900..3.150s)
            float panelAlpha;
            if (t < 0.2833f)
            {
                panelAlpha = 0f;
            }
            else if (t < 0.3667f)
            {
                panelAlpha = Mathf.Lerp(0.004f, 0.32f, (t - 0.2833f) / (0.3667f - 0.2833f));
            }
            else if (t < 0.650f)
            {
                panelAlpha = Mathf.Lerp(0.32f, 0.902f, (t - 0.3667f) / (0.650f - 0.3667f));
            }
            else if (t < 1.500f)
            {
                panelAlpha = Mathf.Lerp(0.902f, 1.00f, (t - 0.650f) / (1.500f - 0.650f));
            }
            else if (t < 2.900f)
            {
                panelAlpha = 1.00f;
            }
            else if (t < 3.150f)
            {
                panelAlpha = Mathf.Lerp(1.00f, 0.0f, (t - 2.900f) / (3.150f - 2.900f));
            }
            else
            {
                panelAlpha = 0f;
            }

            if (panelGroup != null)
            {
                panelGroup.alpha = panelAlpha;
            }

            // Official UIAni_Scenario_NextEpisode Pattern Left|Right alpha track: 0.4667s (0.10) -> 0.9167s (1.00), capped by PatternMaxAlpha (0.90)
            if (patternImages != null && patternImages.Count > 0)
            {
                float patternTrack;
                if (t < 0.4667f)
                {
                    patternTrack = 0.10f;
                }
                else if (t < 0.9167f)
                {
                    patternTrack = Mathf.Lerp(0.10f, 1.00f, (t - 0.4667f) / (0.9167f - 0.4667f));
                }
                else
                {
                    patternTrack = 1.00f;
                }

                var patternAlpha = patternTrack * PatternMaxAlpha;
                for (var i = 0; i < patternImages.Count; i++)
                {
                    SetGraphicAlpha(patternImages[i], patternAlpha);
                }
            }

            // Official 7-emitter FX_UI_Scenario_New_Particles in NextEpisode: active [0.317s, 3.350s)
            effectRig?.UpdateAtTime(t);

            // 0.650..3.150s: LabelSet scale 0.95 (@0.650s) -> 0.988 (@0.9167s) -> 1.01 (@2.900s)
            if (labelSetTransform != null)
            {
                float labelScale;
                if (t < 0.650f)
                {
                    labelScale = 0.95f;
                }
                else if (t < 0.9167f)
                {
                    labelScale = Mathf.Lerp(0.95f, 0.988f, (t - 0.650f) / (0.9167f - 0.650f));
                }
                else if (t < 2.900f)
                {
                    labelScale = Mathf.Lerp(0.988f, 1.01f, (t - 0.9167f) / (2.900f - 0.9167f));
                }
                else
                {
                    labelScale = 1.01f;
                }
                labelSetTransform.localScale = baseLabelSetScale * labelScale;
            }

            // Label_Number & Label_Title alpha: 0.003 (@0.650s) -> 1.00 (@0.9167s), hold until 2.900s, fade 1.00 -> 0.0 (2.900..3.150s)
            float labelAlpha;
            if (t < 0.650f)
            {
                labelAlpha = 0f;
            }
            else if (t < 0.9167f)
            {
                labelAlpha = Mathf.Lerp(0.003f, 1.00f, (t - 0.650f) / (0.9167f - 0.650f));
            }
            else if (t < 2.900f)
            {
                labelAlpha = 1.00f;
            }
            else if (t < 3.150f)
            {
                labelAlpha = Mathf.Lerp(1.00f, 0.0f, (t - 2.900f) / (3.150f - 2.900f));
            }
            else
            {
                labelAlpha = 0f;
            }

            if (numberGroup != null)
            {
                numberGroup.alpha = labelAlpha;
            }
            else if (numberText != null)
            {
                SetGraphicAlphaWithRuby(numberText, numberRubyItems, labelAlpha * OfficialSubtitleColor.a);
            }

            if (titleText != null)
            {
                SetGraphicAlphaWithRuby(titleText, titleRubyItems, labelAlpha);
            }

            // 2.900..3.350s: Full-screen BG_Black alpha 0.20 (@2.900s) -> 0.80 (@3.1833s) -> 1.00 (@3.3333s), hold 3.3333..3.350s
            if (bgBlack != null)
            {
                if (t < 2.900f)
                {
                    if (bgBlack.gameObject.activeSelf) bgBlack.gameObject.SetActive(false);
                }
                else
                {
                    if (!bgBlack.gameObject.activeSelf) bgBlack.gameObject.SetActive(true);
                    float blackAlpha;
                    if (t < 3.1833f)
                    {
                        blackAlpha = Mathf.Lerp(0.20f, 0.80f, (t - 2.900f) / (3.1833f - 2.900f));
                    }
                    else if (t < 3.3333f)
                    {
                        blackAlpha = Mathf.Lerp(0.80f, 1.00f, (t - 3.1833f) / (3.3333f - 3.1833f));
                    }
                    else
                    {
                        blackAlpha = 1.00f;
                    }
                    bgBlack.color = new Color(0f, 0f, 0f, blackAlpha);
                }
            }
        }

        private IEnumerator FadeOutRoutine()
        {
            var cg = EnsureCanvasGroup();
            var startAlpha = cg.alpha;

            if (bannerActivatedScreenBlur)
            {
                SetScreenBlur(ResolveScreenFilterEffect(), 0f, TitleFadeOutDuration);
            }

            var elapsed = 0f;
            while (elapsed < TitleFadeOutDuration)
            {
                elapsed += GetDeltaTime();
                var progress = Mathf.Clamp01(elapsed / TitleFadeOutDuration);
                cg.alpha = startAlpha * (1f - progress * progress);
                yield return null;
            }

            cg.alpha = 0f;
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

        private static CanvasGroup EnsurePanelCanvasGroup(GameObject panel)
        {
            var cg = panel.GetComponent<CanvasGroup>();
            if (cg == null)
            {
                cg = panel.AddComponent<CanvasGroup>();
            }
            return cg;
        }

        private CanvasGroup ResolveLabelNumberGroup()
        {
            if (t21 == null) return null;
            var parent = t21.transform.parent;
            if (parent != null && b2 != null && parent.gameObject != b2 && string.Equals(parent.name, "Line", StringComparison.OrdinalIgnoreCase))
            {
                return parent.GetComponent<CanvasGroup>() ?? parent.gameObject.AddComponent<CanvasGroup>();
            }
            return null;
        }

        private Transform ResolveLabelSetTransform(bool useBanner2)
        {
            if (useBanner2)
            {
                if (b2 != null)
                {
                    var textContainer = b2.transform.Find("Text");
                    if (textContainer != null) return textContainer;
                }
                return t22 != null ? t22.transform : null;
            }

            return t1 != null ? t1.transform : null;
        }

        private void ActivateBlurVisual(float filterDuration)
        {
            // Prefer single-source Dual Kawase full-stage blur via ScreenFilterEffect (blurs BG + characters + L2D cleanly)
            // and fall back to UI Blur.shader only when ScreenFilterEffect is unavailable.
            var filter = ResolveScreenFilterEffect();
            if (filter != null && filter.isActiveAndEnabled)
            {
                if (blur != null && blur.activeSelf)
                {
                    blur.SetActive(false);
                }

                SetScreenBlur(filter, 1.0f, filterDuration);
                bannerActivatedScreenBlur = true;
                return;
            }

            if (blur != null)
            {
                HideLegacyBlurChildren();
                blur.SetActive(true);
            }
        }

        private void DeactivateBlurVisual(float filterDuration)
        {
            if (blur != null)
            {
                blur.SetActive(false);
            }

            ClearBannerScreenBlur(filterDuration);
        }

        private void ClearBannerScreenBlur(float filterDuration)
        {
            if (!bannerActivatedScreenBlur) return;

            SetScreenBlur(ResolveScreenFilterEffect(), 0f, filterDuration);
            bannerActivatedScreenBlur = false;
        }

        private static void SetScreenBlur(ScreenFilterEffect filter, float intensity, float duration)
        {
            if (filter == null) return;

            var clampedIntensity = Mathf.Clamp01(intensity);
            var safeDuration = filter.isActiveAndEnabled ? Mathf.Max(0f, duration) : 0f;
            filter.FilterCommand(string.Format(
                CultureInfo.InvariantCulture,
                "filter blur {0:0.####} {1:0.####}",
                clampedIntensity,
                safeDuration));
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

            var gen = targetText.cachedTextGenerator;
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
            var effectiveBodySize = gen.fontSizeUsedForBestFit > 0 ? gen.fontSizeUsedForBestFit : targetText.fontSize;
            var rubyFontSize = Mathf.Max(16, Mathf.RoundToInt(effectiveBodySize * 0.38f));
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
                var centerX = Mathf.Abs(startInfo.cursorPos.y - endInfo.cursorPos.y) > effectiveBodySize * 0.5f
                    ? (startInfo.cursorPos.x + startInfo.charWidth * 0.5f) / ppu
                    : (leftX + rightX) * 0.5f;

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
                itemRt.sizeDelta = new Vector2(280f, rubyFontSize + 12f);
                itemRt.localScale = Vector3.one;

                var rubyText = itemGo.GetComponent<Text>();
                rubyText.text = span.RubyText;
                TextArea.ApplyFont(rubyText, targetText.font, TextArea.GetSemanticFontStyle(targetText));
                rubyText.fontSize = rubyFontSize;
                rubyText.alignment = TextAnchor.LowerCenter;
                rubyText.horizontalOverflow = HorizontalWrapMode.Overflow;
                rubyText.verticalOverflow = VerticalWrapMode.Overflow;
                rubyText.color = targetText.color;
                rubyText.supportRichText = false;
                rubyText.raycastTarget = false;

                var rubyY = TextArea.ResolveRubyY(rubyText, targetText, gen, startInfo, endInfo, effectiveBodySize, topY + 2f);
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

            ApplySafeAreaToBannerBar(b1, safeLeft, safeRight, safeBottom, safeTop);
            ApplySafeAreaToBannerBar(b2, safeLeft, safeRight, safeBottom, safeTop);

            if (activeDecoFrameRect != null)
            {
                activeDecoFrameRect.offsetMin = new Vector2(TitleFrameInsetPx + safeLeft, TitleFrameInsetPx + safeBottom);
                activeDecoFrameRect.offsetMax = new Vector2(-(TitleFrameInsetPx + safeRight), -(TitleFrameInsetPx + safeTop));
            }

            if (activeFallbackBorderRoot != null)
            {
                ApplyFallbackBorderStripOffsets(activeFallbackBorderRoot, safeLeft, safeRight, safeBottom, safeTop);
            }
        }

        private static void ApplySafeAreaToBannerBar(GameObject barGo, float safeLeft, float safeRight, float safeBottom, float safeTop)
        {
            if (barGo == null) return;
            var rt = barGo.GetComponent<RectTransform>();
            if (rt == null) return;

            var sideTotal = BannerBarSideInsetPx * 2f + safeLeft + safeRight;
            rt.sizeDelta = new Vector2(-sideTotal, OfficialBannerBarHeight);
            rt.anchoredPosition = new Vector2((safeLeft - safeRight) * 0.5f, (safeBottom - safeTop) * 0.5f);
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

        private static void DisableAnimators(GameObject root)
        {
            if (root == null) return;
            var animators = root.GetComponentsInChildren<Animator>(true);
            for (var i = 0; i < animators.Length; i++)
            {
                if (animators[i] != null)
                {
                    animators[i].enabled = false;
                }
            }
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

            var imgGo = new GameObject("RuntimeNextEpBgImage", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
            imgGo.layer = gameObject.layer;
            var imgRt = imgGo.GetComponent<RectTransform>();
            imgRt.SetParent(maskRt, false);
            imgRt.anchorMin = Vector2.zero;
            imgRt.anchorMax = Vector2.one;
            imgRt.offsetMin = Vector2.zero;
            imgRt.offsetMax = Vector2.zero;
            imgRt.pivot = new Vector2(0.5f, 0.5f);

            var raw = imgGo.GetComponent<RawImage>();
            raw.texture = previewBg;
            raw.raycastTarget = false;
            raw.color = new Color(1f, 1f, 1f, 0f);

            var fitter = imgGo.GetComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            fitter.aspectRatio = previewBg.height > 0 ? (float)previewBg.width / previewBg.height : (16f / 9f);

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
            img.color = new Color(DimBaseRgb.r, DimBaseRgb.g, DimBaseRgb.b, 0f);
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

                var additiveMat = GetOrCreateAdditiveMaterial();
                if (additiveMat != null)
                {
                    img.material = additiveMat;
                }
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

        private static void ApplyFallbackBorderStripOffsets(RectTransform frameRt, float safeLeft, float safeRight, float safeBottom, float safeTop)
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

        private Material GetOrCreateAdditiveMaterial()
        {
            if (uiAdditiveMaterial != null) return uiAdditiveMaterial;

            var shader = Resources.Load<Shader>(AdditiveShaderResourceName) ?? Shader.Find(AdditiveShaderName);
            if (shader == null) return null;

            uiAdditiveMaterial = new Material(shader)
            {
                name = "RuntimeArisStudioUiAdditive"
            };
            return uiAdditiveMaterial;
        }

        private Sprite GetOrCreateTitleFrameSprite() => titleFramePng.GetOrCreateSprite(ref titleFrameSprite);

        private Sprite GetOrCreateFxLineSprite() => fxLinePng.GetOrCreateSprite(ref fxLineSprite);

        private Sprite GetOrCreateFxTriangleSprite() => fxTrianglePng.GetOrCreateSprite(ref fxTriangleSprite);

        private static List<UnityEngine.UI.Image> CollectPatternImages(GameObject panel)
        {
            var result = new List<UnityEngine.UI.Image>(2);
            if (panel == null) return result;

            var images = panel.GetComponentsInChildren<UnityEngine.UI.Image>(true);
            for (var i = 0; i < images.Length; i++)
            {
                var img = images[i];
                if (img == null || img.gameObject == panel) continue;

                var imgName = img.name;
                if (imgName.StartsWith("BannerEdge", StringComparison.OrdinalIgnoreCase) ||
                    imgName.IndexOf("Pattern", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(img);
                }
            }

            return result;
        }

        private void ApplyOfficialNumberLineColor()
        {
            var lineImg = ResolveNumberLineImage();
            if (lineImg == null) return;

            SaveGraphicColorIfNeeded(lineImg);
            lineImg.color = NumberLineOfficialColor;
        }

        private UnityEngine.UI.Image ResolveNumberLineImage()
        {
            if (b2 != null)
            {
                var lineTr = b2.transform.Find("Text/Line") ?? b2.transform.Find("Text/Sprite_Line") ?? b2.transform.Find("Sprite_Line");
                if (lineTr != null)
                {
                    var img = lineTr.GetComponent<UnityEngine.UI.Image>();
                    if (img != null) return img;
                }
            }

            if (t21 != null && t21.transform.parent != null && (b2 == null || t21.transform.parent.gameObject != b2))
            {
                return t21.transform.parent.GetComponent<UnityEngine.UI.Image>();
            }

            return null;
        }

        private TitleEffectRig CreateTitleEffectRig(int siblingIndex, float effectStartTime, float effectEndTime)
        {
            var lineSprite = GetOrCreateFxLineSprite();
            var triSprite = GetOrCreateFxTriangleSprite();
            // Keep the timeline even while both requests are pending. Only available emitters create images.

            var rootGo = new GameObject("RuntimeBannerEffect", typeof(RectTransform));
            rootGo.layer = gameObject.layer;
            var rootRt = rootGo.GetComponent<RectTransform>();
            rootRt.SetParent(transform, false);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            rootRt.SetSiblingIndex(siblingIndex);
            rootGo.SetActive(false);
            runtimeObjects.Add(rootGo);

            return new TitleEffectRig(rootRt, lineSprite, triSprite, GetOrCreateAdditiveMaterial(), effectStartTime, effectEndTime);
        }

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
            var halfSpan = 0.505f * c;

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

        private Vector3 GetOrSaveLocalScale(Transform tr)
        {
            if (savedLocalScales.TryGetValue(tr, out var saved))
            {
                return saved;
            }

            saved = tr.localScale;
            savedLocalScales[tr] = saved;
            return saved;
        }

        private void SaveGraphicColorIfNeeded(Graphic graphic)
        {
            if (graphic == null || savedGraphicColors.ContainsKey(graphic)) return;
            savedGraphicColors[graphic] = graphic.color;
        }

        private void SaveCanvasGroupAlphaIfNeeded(CanvasGroup cg)
        {
            if (cg == null || savedCanvasGroupAlphas.ContainsKey(cg)) return;
            savedCanvasGroupAlphas[cg] = cg.alpha;
        }

        private void RestoreSavedVisualState()
        {
            foreach (var kv in savedLocalScales)
            {
                if (kv.Key != null)
                {
                    kv.Key.localScale = kv.Value;
                }
            }

            foreach (var kv in savedGraphicColors)
            {
                if (kv.Key != null)
                {
                    kv.Key.color = kv.Value;
                }
            }

            foreach (var kv in savedCanvasGroupAlphas)
            {
                if (kv.Key != null)
                {
                    kv.Key.alpha = kv.Value;
                }
            }
        }

        private static void SetImageAlpha(UnityEngine.UI.Image img, Color baseRgb, float alpha)
        {
            if (img == null) return;
            img.color = new Color(baseRgb.r, baseRgb.g, baseRgb.b, Mathf.Clamp01(alpha));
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

        private sealed class TitleEffectRig
        {
            private const float FlareHeightPx = 264f;
            private const float SweepStartOffset = 0.0167f;
            private const float SweepLifetime = 0.70f;
            private const float CenterStartOffset = 0.0767f;
            private const float CenterLifetime = 1.20f;
            private const float LoopStartOffset = 0.10f;
            private const float BurstStartOffset = 0.16f;

            private static readonly Color SweepColorStart = new Color(0.78f, 0.92f, 1.00f, 1f);
            private static readonly Color SweepColorMid = new Color(0.00f, 0.29f, 0.65f, 1f);
            private static readonly Color CenterColorMid = new Color(0.26f, 0.82f, 0.92f, 1f);
            private static readonly Color CenterColorEnd = new Color(0.00f, 0.18f, 0.42f, 1f);

            private struct TriangleParticle
            {
                public RectTransform Rect;
                public UnityEngine.UI.Image Image;
                public float SpawnTime;
                public float Lifetime;
                public Vector2 StartPos;
                public Vector2 InitialVelocity;
                public float Drag;
                public float BaseSize;
                public float StartAngleDeg;
                public float AngularVelocityDeg;
                public Color BaseColor;
                public float StrobeStartU;
                public float StrobeFrequency;
                public float StrobePhase;
            }

            private readonly RectTransform root;
            private readonly float startTime;
            private readonly float endTime;
            private readonly float sweepStartTime;
            private readonly float centerStartTime;
            private readonly float loopStartTime;
            private readonly float burstStartTime;
            private readonly Material additiveMat;
            private RectTransform flareRightRt;
            private UnityEngine.UI.Image flareRightImg;
            private RectTransform flareLeftRt;
            private UnityEngine.UI.Image flareLeftImg;
            private RectTransform flareCenterRt;
            private UnityEngine.UI.Image flareCenterImg;
            private readonly List<TriangleParticle> triangles = new List<TriangleParticle>(56);

            public TitleEffectRig(
                RectTransform rootRt,
                Sprite lineSprite,
                Sprite triangleSprite,
                Material additiveMat,
                float effectStartTime,
                float effectEndTime)
            {
                root = rootRt;
                startTime = effectStartTime;
                endTime = effectEndTime;
                sweepStartTime = startTime + SweepStartOffset;
                centerStartTime = startTime + CenterStartOffset;
                loopStartTime = startTime + LoopStartOffset;
                burstStartTime = startTime + BurstStartOffset;

                this.additiveMat = additiveMat;
                SetLineSprite(lineSprite);
                SetTriangleSprite(triangleSprite);
            }

            public void SetLineSprite(Sprite lineSprite)
            {
                if (root == null) return;
                RemoveParticle(flareRightRt);
                RemoveParticle(flareLeftRt);
                RemoveParticle(flareCenterRt);
                flareRightRt = flareLeftRt = flareCenterRt = null;
                flareRightImg = flareLeftImg = flareCenterImg = null;

                // Emitters 1 & 2: Flare (2) right-sweep & Flare (3) left-sweep
                // Emitter 3: Flare (center) (1) stationary wide cyan glow bar
                if (lineSprite != null)
                {
                    CreateParticleImage(root, "Flare_Right", lineSprite, additiveMat, out flareRightRt, out flareRightImg);
                    CreateParticleImage(root, "Flare_Left", lineSprite, additiveMat, out flareLeftRt, out flareLeftImg);
                    CreateParticleImage(root, "Flare_Center", lineSprite, additiveMat, out flareCenterRt, out flareCenterImg);
                    // Flare images must stay behind triangles even if their request finishes last.
                    flareCenterRt.SetAsFirstSibling();
                    flareLeftRt.SetAsFirstSibling();
                    flareRightRt.SetAsFirstSibling();
                }
            }

            public void SetTriangleSprite(Sprite triangleSprite)
            {
                if (root == null) return;
                foreach (var particle in triangles) RemoveParticle(particle.Rect);
                triangles.Clear();
                if (triangleSprite != null)
                {
                    // Deterministic PRNG guarantees identical visual playback in live play and offline video export.
                    var rng = new System.Random(20210204);

                    // Emitters 4 & 5: Tri_particle_1 Loop Left (-375px) & Right (+375px)
                    BuildLoopTriangles(rng, -1f, -375f, "TriLoop_L", triangleSprite, additiveMat);
                    BuildLoopTriangles(rng, 1f, 375f, "TriLoop_R", triangleSprite, additiveMat);

                    // Emitters 6 & 7: Tri_particle_1 Left (-300px) & Right (+300px)
                    BuildBurstTriangles(rng, -1f, -300f, "TriBurst_L", triangleSprite, additiveMat);
                    BuildBurstTriangles(rng, 1f, 300f, "TriBurst_R", triangleSprite, additiveMat);
                }
            }

            private static void RemoveParticle(RectTransform rect)
            {
                if (rect == null) return;
                rect.gameObject.SetActive(false);
                Destroy(rect.gameObject);
            }

            public void SetVisible(bool visible)
            {
                if (root != null && root.gameObject.activeSelf != visible)
                {
                    root.gameObject.SetActive(visible);
                }
            }

            public void UpdateAtTime(float t)
            {
                if (root == null) return;

                var active = t >= startTime && t < endTime;
                if (root.gameObject.activeSelf != active)
                {
                    root.gameObject.SetActive(active);
                }

                if (!active) return;

                UpdateSweepFlare(flareRightRt, flareRightImg, t, 1f);
                UpdateSweepFlare(flareLeftRt, flareLeftImg, t, -1f);
                UpdateCenterFlare(flareCenterRt, flareCenterImg, t);
                UpdateTriangles(t);
            }

            private void BuildLoopTriangles(
                System.Random rng,
                float direction,
                float originX,
                string prefix,
                Sprite sprite,
                Material additiveMat)
            {
                var idx = 0;
                for (var burst = 0; burst < 7; burst++)
                {
                    var burstTime = loopStartTime + burst * 0.30f;
                    var count = rng.Next(1, 3); // 1-2 triangles every 0.30s over 2.0s
                    for (var k = 0; k < count; k++)
                    {
                        var spawnTime = burstTime + NextRange(rng, 0f, 0.06f);
                        var maxLife = Mathf.Max(0.25f, endTime - 0.02f - spawnTime);
                        var life = Mathf.Min(NextRange(rng, 0.85f, 1.20f), maxLife);

                        CreateParticleImage(root, $"{prefix}_{idx++}", sprite, additiveMat, out var rt, out var img);
                        triangles.Add(new TriangleParticle
                        {
                            Rect = rt,
                            Image = img,
                            SpawnTime = spawnTime,
                            Lifetime = life,
                            StartPos = new Vector2(originX + NextRange(rng, -45f, 45f), NextRange(rng, -95f, 95f)),
                            InitialVelocity = new Vector2(direction * NextRange(rng, 85f, 175f), NextRange(rng, -28f, 28f)),
                            Drag = 1.15f,
                            BaseSize = NextRange(rng, 7f, 18f),
                            StartAngleDeg = NextRange(rng, 0f, 360f),
                            AngularVelocityDeg = NextRange(rng, -110f, 110f),
                            BaseColor = LoopTriangleColor,
                            StrobeStartU = 0.65f,
                            StrobeFrequency = NextRange(rng, 36f, 54f),
                            StrobePhase = NextRange(rng, 0f, Mathf.PI * 2f),
                        });
                    }
                }
            }

            private void BuildBurstTriangles(
                System.Random rng,
                float direction,
                float originX,
                string prefix,
                Sprite sprite,
                Material additiveMat)
            {
                var idx = 0;
                for (var burst = 0; burst < 2; burst++)
                {
                    var burstTime = burstStartTime + burst * 0.09f;
                    for (var k = 0; k < 7; k++)
                    {
                        var spawnTime = burstTime + NextRange(rng, 0f, 0.025f);
                        var life = NextRange(rng, 0.75f, 1.25f);
                        var color = BurstTrianglePalette[rng.Next(BurstTrianglePalette.Length)];

                        CreateParticleImage(root, $"{prefix}_{idx++}", sprite, additiveMat, out var rt, out var img);
                        triangles.Add(new TriangleParticle
                        {
                            Rect = rt,
                            Image = img,
                            SpawnTime = spawnTime,
                            Lifetime = life,
                            StartPos = new Vector2(originX + NextRange(rng, -35f, 35f), NextRange(rng, -85f, 85f)),
                            InitialVelocity = new Vector2(direction * NextRange(rng, 520f, 980f), NextRange(rng, -190f, 190f)),
                            Drag = 3.80f,
                            BaseSize = NextRange(rng, 10f, 22f),
                            StartAngleDeg = NextRange(rng, 0f, 360f),
                            AngularVelocityDeg = NextRange(rng, -240f, 240f),
                            BaseColor = color,
                            StrobeStartU = 0.60f,
                            StrobeFrequency = NextRange(rng, 38f, 58f),
                            StrobePhase = NextRange(rng, 0f, Mathf.PI * 2f),
                        });
                    }
                }
            }

            private void UpdateSweepFlare(RectTransform rt, UnityEngine.UI.Image img, float t, float direction)
            {
                if (rt == null || img == null) return;

                var age = t - sweepStartTime;
                if (age < 0f || age >= SweepLifetime)
                {
                    if (rt.gameObject.activeSelf) rt.gameObject.SetActive(false);
                    return;
                }

                if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
                var u = age / SweepLifetime;
                var widthEase = 1f - (1f - u) * (1f - u);
                var travelEase = 1f - Mathf.Pow(1f - u, 2.8f);

                var width = Mathf.Lerp(540f, 920f, widthEase);
                var posX = direction * Mathf.Lerp(60f, 780f, travelEase);
                rt.anchoredPosition = new Vector2(posX, 0f);
                rt.sizeDelta = new Vector2(width, FlareHeightPx);

                var rgb = u < 0.45f
                    ? Color.Lerp(SweepColorStart, SweepColorMid, u / 0.45f)
                    : Color.Lerp(SweepColorMid, Color.black, (u - 0.45f) / 0.55f);

                var fadeIn = u < 0.06f ? (u / 0.06f) : 1f;
                var fadeOut = Mathf.Pow(1f - u, 1.4f);
                var alpha = Mathf.Clamp01(fadeIn * fadeOut * 0.85f);
                img.color = new Color(rgb.r, rgb.g, rgb.b, alpha);
            }

            private void UpdateCenterFlare(RectTransform rt, UnityEngine.UI.Image img, float t)
            {
                if (rt == null || img == null) return;

                var age = t - centerStartTime;
                if (age < 0f || age >= CenterLifetime)
                {
                    if (rt.gameObject.activeSelf) rt.gameObject.SetActive(false);
                    return;
                }

                if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
                var u = age / CenterLifetime;
                var expandEase = 1f - Mathf.Pow(1f - u, 3f);

                var width = Mathf.Lerp(1100f, 1520f, expandEase);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(width, FlareHeightPx);

                var rgb = u < 0.35f
                    ? Color.Lerp(Color.white, CenterColorMid, u / 0.35f)
                    : Color.Lerp(CenterColorMid, CenterColorEnd, (u - 0.35f) / 0.65f);

                var fadeIn = u < 0.08f ? (u / 0.08f) : 1f;
                var fadeOut = Mathf.Pow(1f - u, 1.6f);
                var alpha = Mathf.Clamp01(fadeIn * fadeOut * 0.70f);
                img.color = new Color(rgb.r, rgb.g, rgb.b, alpha);
            }

            private void UpdateTriangles(float t)
            {
                for (var i = 0; i < triangles.Count; i++)
                {
                    var p = triangles[i];
                    if (p.Rect == null || p.Image == null) continue;

                    var age = t - p.SpawnTime;
                    if (age < 0f || age >= p.Lifetime)
                    {
                        if (p.Rect.gameObject.activeSelf) p.Rect.gameObject.SetActive(false);
                        continue;
                    }

                    if (!p.Rect.gameObject.activeSelf) p.Rect.gameObject.SetActive(true);

                    var u = age / p.Lifetime;
                    // Analytical exponential drag displacement for framerate-independent motion.
                    var travelFactor = (1f - Mathf.Exp(-p.Drag * age)) / p.Drag;
                    p.Rect.anchoredPosition = p.StartPos + p.InitialVelocity * travelFactor;

                    var size = p.BaseSize * Mathf.Lerp(1.0f, 0.19f, u);
                    p.Rect.sizeDelta = new Vector2(size, size);
                    p.Rect.localRotation = Quaternion.Euler(0f, 0f, p.StartAngleDeg + p.AngularVelocityDeg * travelFactor);

                    float alpha;
                    if (u < 0.08f)
                    {
                        alpha = u / 0.08f;
                    }
                    else if (u < p.StrobeStartU)
                    {
                        alpha = 1f;
                    }
                    else
                    {
                        var tailU = (u - p.StrobeStartU) / (1f - p.StrobeStartU);
                        var envelope = 1f - tailU;
                        var strobe = 0.22f + 0.78f * (0.5f + 0.5f * Mathf.Sin(tailU * p.StrobeFrequency + p.StrobePhase));
                        alpha = envelope * strobe;
                    }

                    p.Image.color = new Color(p.BaseColor.r, p.BaseColor.g, p.BaseColor.b, Mathf.Clamp01(alpha));
                }
            }

            private static void CreateParticleImage(
                RectTransform parent,
                string name,
                Sprite sprite,
                Material additiveMat,
                out RectTransform rt,
                out UnityEngine.UI.Image img)
            {
                var go = new GameObject(name, typeof(RectTransform), typeof(UnityEngine.UI.Image));
                go.layer = parent.gameObject.layer;
                rt = go.GetComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = Vector2.zero;

                img = go.GetComponent<UnityEngine.UI.Image>();
                img.sprite = sprite;
                img.type = UnityEngine.UI.Image.Type.Simple;
                img.preserveAspect = false;
                img.raycastTarget = false;
                img.color = new Color(1f, 1f, 1f, 0f);
                if (additiveMat != null)
                {
                    img.material = additiveMat;
                }

                go.SetActive(false);
            }

            private static float NextRange(System.Random rng, float min, float max)
            {
                return min + (float)rng.NextDouble() * (max - min);
            }
        }
    }
}

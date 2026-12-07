using System;
using System.Collections;
using System.Collections.Generic;
using ArisStudio.ScreenEffect;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class Banner : MonoBehaviour
    {
        // Official Blue Archive UIAni_Scenario_Title & UIAni_Scenario_NextEpisode timings
        private const float TitleIntroDuration = 3.000f;
        private const float TitleFadeOutDuration = 0.500f;
        private const float NextEpisodeTotalDuration = 3.350f;

        private const float BarMidCloseRatio = 0.9446f; // (1410 - 78.105) / 1410
        private const float BorderInsetPx = 28f;
        private const float BorderThicknessPx = 2f;

        private static readonly Color DimBaseRgb = new Color(27f / 255f, 29f / 255f, 31f / 255f, 1f); // #1B1D1F

        public GameObject blur, menu, textArea;

        [Header("Banner1")] public GameObject b1;
        public Text t1;

        [Header("Banner2")] public GameObject b2;
        public Text t21, t22;

        public bool IsIntroFinished { get; private set; }
        public bool IsAutoClosing { get; private set; }

        private CanvasGroup canvasGroup;
        private ScreenFilterEffect screenFilterEffect;
        private Coroutine sequenceCoroutine;
        private Coroutine fadeOutCoroutine;

        private bool isNextEpisodeMode;
        private Action nextEpisodeOnCompleted;
        private bool bannerActivatedBgBlur;
        private bool hasSavedMenuState;
        private bool menuWasActiveBeforeBanner;

        private readonly List<GameObject> runtimeObjects = new List<GameObject>();
        private readonly List<KeyValuePair<GameObject, bool>> hiddenBlurChildren = new List<KeyValuePair<GameObject, bool>>();
        private readonly Dictionary<Transform, Vector3> savedLocalScales = new Dictionary<Transform, Vector3>();
        private readonly Dictionary<Graphic, float> savedGraphicAlphas = new Dictionary<Graphic, float>();
        private readonly Dictionary<CanvasGroup, float> savedCanvasGroupAlphas = new Dictionary<CanvasGroup, float>();

        private void Awake()
        {
            EnsureCanvasGroup();
        }

        private void OnDisable()
        {
            CloseBannerImmediate();
        }

        private void OnDestroy()
        {
            if (bannerActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, 0f);
                bannerActivatedBgBlur = false;
            }
        }

        public void SetBanner1Text(string text)
        {
            PrepareForNewBanner(isNextEpisode: false, onCompleted: null);

            if (t1 != null)
            {
                var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
                t1.text = tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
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

        public void SetBanner2Text(string text)
        {
            PrepareForNewBanner(isNextEpisode: false, onCompleted: null);

            var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
            if (t21 != null) t21.text = tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
            if (t22 != null) t22.text = tt != null && tt.Length >= 4 ? tt[3] : string.Empty;

            if (gameObject.activeInHierarchy)
            {
                sequenceCoroutine = StartCoroutine(PlayTitleSequence(useBanner2: true));
            }
            else
            {
                ShowStaticTitleFallback(useBanner2: true);
            }
        }

        public void SetNextEpisode(string command, Texture2D previewBg, Action onCompleted)
        {
            PrepareForNewBanner(isNextEpisode: true, onCompleted: onCompleted);

            ParseNextEpisodeTexts(command, out var useBanner2, out var arg1, out var arg2);
            if (useBanner2)
            {
                if (t21 != null) t21.text = arg1;
                if (t22 != null) t22.text = arg2;
            }
            else
            {
                if (t1 != null) t1.text = arg1;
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
                if (fadeOutCoroutine == null)
                {
                    fadeOutCoroutine = StartCoroutine(FadeOutRoutine());
                }

                return;
            }

            CloseBannerImmediate();
        }

        public void CloseBannerImmediate()
        {
            StopSequenceCoroutine();
            CancelFadeOut();
            nextEpisodeOnCompleted = null;

            if (bannerActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, 0f);
                bannerActivatedBgBlur = false;
            }

            for (var i = 0; i < runtimeObjects.Count; i++)
            {
                if (runtimeObjects[i] != null)
                {
                    runtimeObjects[i].SetActive(false);
                    Destroy(runtimeObjects[i]);
                }
            }
            runtimeObjects.Clear();

            RestoreHiddenBlurChildren();
            RestoreSavedVisualState();

            if (blur != null) blur.SetActive(false);
            if (b1 != null) b1.SetActive(false);
            if (b2 != null) b2.SetActive(false);

            if (hasSavedMenuState)
            {
                if (menu != null) menu.SetActive(menuWasActiveBeforeBanner);
                hasSavedMenuState = false;
            }
            else if (menu != null && IsBannerActive())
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
                hasSavedMenuState = true;
                menuWasActiveBeforeBanner = menu.activeSelf;
            }

            if (textArea != null) textArea.SetActive(false);
            if (menu != null) menu.SetActive(false);
            if (b1 != null) b1.SetActive(false);
            if (b2 != null) b2.SetActive(false);
            if (blur != null) blur.SetActive(false);

            EnsureCanvasGroup().alpha = 1f;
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
            }
            if (blur != null) blur.SetActive(true);
            IsIntroFinished = true;
        }

        private IEnumerator PlayTitleSequence(bool useBanner2)
        {
            var panel = useBanner2 ? b2 : b1;
            var titleText = useBanner2 ? t22 : t1;
            var numberGroup = useBanner2 ? ResolveLabelNumberGroup() : null;
            var numberText = useBanner2 ? t21 : null;

            if (panel != null)
            {
                DisableAnimators(panel);
                panel.SetActive(true);
            }

            // Activate blur + background filter blur at 0.000s
            ActivateBlurVisual(0.18f);

            var dimSibling = blur != null && blur.transform.parent == transform
                ? blur.transform.GetSiblingIndex() + 1
                : 0;
            var dimImage = CreateDimOverlay(dimSibling);
            var decoGroup = CreateBorderFrame(dimImage.transform.GetSiblingIndex() + 1);

            var panelGroup = panel != null ? EnsurePanelCanvasGroup(panel) : null;
            var basePanelScale = panel != null ? GetOrSaveLocalScale(panel.transform) : Vector3.one;
            var baseTitleScale = titleText != null ? GetOrSaveLocalScale(titleText.transform) : Vector3.one;
            if (titleText != null) SaveGraphicAlphaIfNeeded(titleText);
            if (numberText != null) SaveGraphicAlphaIfNeeded(numberText);
            if (numberGroup != null) SaveCanvasGroupAlphaIfNeeded(numberGroup);
            if (panelGroup != null) SaveCanvasGroupAlphaIfNeeded(panelGroup);

            // Initial t=0.000s state
            ApplyTitleFrame(
                0f,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                numberGroup,
                numberText,
                titleText,
                baseTitleScale);

            var elapsed = 0f;
            while (elapsed < TitleIntroDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;
                ApplyTitleFrame(
                    Mathf.Min(elapsed, TitleIntroDuration),
                    dimImage,
                    decoGroup,
                    panel,
                    panelGroup,
                    basePanelScale,
                    numberGroup,
                    numberText,
                    titleText,
                    baseTitleScale);
            }

            ApplyTitleFrame(
                TitleIntroDuration,
                dimImage,
                decoGroup,
                panel,
                panelGroup,
                basePanelScale,
                numberGroup,
                numberText,
                titleText,
                baseTitleScale);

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
            CanvasGroup numberGroup,
            Text numberText,
            Text titleText,
            Vector3 baseTitleScale)
        {
            // Dim (#1B1D1F): alpha 0 -> 0.90 (0.000..0.1833s), holds 0.90
            var dimAlpha = t < 0.1833f
                ? Mathf.Lerp(0f, 0.90f, t / 0.1833f)
                : 0.90f;
            SetImageAlpha(dimImage, DimBaseRgb, dimAlpha);

            // Deco (28px inset, 2px white frame): alpha 0.10 -> 0.40 (0.000..0.3833s), holds 0.40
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
                    SetGraphicAlpha(numberText, numberAlpha);
                }
            }

            // Label_Title (t1 or t22): scale 0.95 (@0.6333s) -> 1.00 (@0.850s) -> 1.02 (@3.000s)
            //                          alpha 0.10 (@0.6333s) -> 0.90 (@0.850s) -> 1.00 (@1.250s)
            if (titleText != null)
            {
                float titleScale;
                if (t < 0.6333f)
                {
                    titleScale = 0.95f;
                }
                else if (t < 0.850f)
                {
                    titleScale = Mathf.Lerp(0.95f, 1.00f, (t - 0.6333f) / (0.850f - 0.6333f));
                }
                else
                {
                    titleScale = Mathf.Lerp(1.00f, 1.02f, Mathf.Clamp01((t - 0.850f) / (TitleIntroDuration - 0.850f)));
                }
                titleText.transform.localScale = baseTitleScale * titleScale;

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
                SetGraphicAlpha(titleText, titleAlpha);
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
            // 2. Blur (scene child)
            // 3. Dim (after Blur)
            // 4. Deco (after Dim)
            // 5. b1 / b2 (scene children)
            // 6. BG_Top & BG_Bottom black shutter bars (near top)
            // 7. BG_Black full-screen fade overlay (very top)
            var previewImage = CreatePreviewBackground(previewBg);
            var dimSibling = blur != null && blur.transform.parent == transform
                ? blur.transform.GetSiblingIndex() + 1
                : (previewImage != null ? 1 : 0);
            var dimImage = CreateDimOverlay(dimSibling);
            var decoGroup = CreateBorderFrame(dimImage.transform.GetSiblingIndex() + 1);
            CreateBlackBars(out var bgTop, out var bgBottom);
            var bgBlack = CreateBlackOverlay();

            var panelGroup = panel != null ? EnsurePanelCanvasGroup(panel) : null;
            var basePanelScale = panel != null ? GetOrSaveLocalScale(panel.transform) : Vector3.one;
            var baseLabelSetScale = labelSetTransform != null ? GetOrSaveLocalScale(labelSetTransform) : Vector3.one;
            if (titleText != null) SaveGraphicAlphaIfNeeded(titleText);
            if (numberText != null) SaveGraphicAlphaIfNeeded(numberText);
            if (numberGroup != null) SaveCanvasGroupAlphaIfNeeded(numberGroup);
            if (panelGroup != null) SaveCanvasGroupAlphaIfNeeded(panelGroup);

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
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                titleText,
                bgBlack);

            var elapsed = 0f;
            while (elapsed < NextEpisodeTotalDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;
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
                    labelSetTransform,
                    baseLabelSetScale,
                    numberGroup,
                    numberText,
                    titleText,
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
                labelSetTransform,
                baseLabelSetScale,
                numberGroup,
                numberText,
                titleText,
                bgBlack);

            var completedCallback = nextEpisodeOnCompleted;
            nextEpisodeOnCompleted = null;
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
            Transform labelSetTransform,
            Vector3 baseLabelSetScale,
            CanvasGroup numberGroup,
            Text numberText,
            Text titleText,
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
                SetGraphicAlpha(numberText, labelAlpha);
            }

            if (titleText != null)
            {
                SetGraphicAlpha(titleText, labelAlpha);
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

            if (bannerActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, TitleFadeOutDuration);
            }

            var elapsed = 0f;
            while (elapsed < TitleFadeOutDuration)
            {
                elapsed += Time.deltaTime;
                cg.alpha = Mathf.Lerp(startAlpha, 0f, Mathf.Clamp01(elapsed / TitleFadeOutDuration));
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
            if (blur != null)
            {
                HideLegacyBlurChildren();
                blur.SetActive(true);
            }

            var filter = ResolveScreenFilterEffect();
            if (filter != null)
            {
                filter.SetBgBlur(1.0f, filterDuration);
                bannerActivatedBgBlur = true;
            }
        }

        private void DeactivateBlurVisual(float filterDuration)
        {
            if (blur != null)
            {
                blur.SetActive(false);
            }

            if (bannerActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, filterDuration);
                bannerActivatedBgBlur = false;
            }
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

            CreateBorderStrip(frameRt, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(BorderInsetPx, -(BorderInsetPx + BorderThicknessPx)),
                new Vector2(-BorderInsetPx, -BorderInsetPx));
            CreateBorderStrip(frameRt, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(BorderInsetPx, BorderInsetPx),
                new Vector2(-BorderInsetPx, BorderInsetPx + BorderThicknessPx));
            CreateBorderStrip(frameRt, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(BorderInsetPx, BorderInsetPx),
                new Vector2(BorderInsetPx + BorderThicknessPx, -BorderInsetPx));
            CreateBorderStrip(frameRt, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f),
                new Vector2(-(BorderInsetPx + BorderThicknessPx), BorderInsetPx),
                new Vector2(-BorderInsetPx, -BorderInsetPx));

            runtimeObjects.Add(frameGo);
            return cg;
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

        private void SaveGraphicAlphaIfNeeded(Graphic graphic)
        {
            if (graphic == null || savedGraphicAlphas.ContainsKey(graphic)) return;
            savedGraphicAlphas[graphic] = graphic.color.a;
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

            foreach (var kv in savedGraphicAlphas)
            {
                if (kv.Key != null)
                {
                    SetGraphicAlpha(kv.Key, kv.Value);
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

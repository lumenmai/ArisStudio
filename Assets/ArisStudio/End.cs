using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class End : MonoBehaviour, ISnappableStageModule
    {
        private const string StampSfxFileName = "UI_Stamp_ST_01.wav";
        private const float EndingBgmFadeDurationSeconds = 1.2f;

        // Official UIScenarioEnding sequential timings (TIMING_SELECTION_ENDING_BGM_AUDIT.md)
        private const float FrontUiFadeDuration = 0.50f;
        private const float ToBeContinuedTotalDuration = 2.50f;
        private const float OfficialFinishTotalDuration = 3.667f; // Official default: 0.667s + 3.000s (1.200s stamp hold)
        private const float ExtendedFinishTotalDuration = 5.80f; // Extended/slow mode: 1.000s + 4.800s (3.000s stamp hold)

        private const float OfficialFinishStampPhaseOffset = 0.667f;
        private const float ExtendedFinishStampPhaseOffset = 1.000f;
        private const float OfficialFinishStampHoldDuration = 1.200f;
        private const float ExtendedFinishStampHoldDuration = 3.000f;
        private const float StampAfterimageStartOffset = 0.483f;
        private const float StampAlphaStartOffset = 0.550f;
        private const float StampScaleStartOffset = 0.633f;
        private const float StampImpactOffset = 0.817f; // Exact impact/rebound frame when stamp hits 0.9x
        private const float StampSettleOffset = 0.900f; // Rebound settles to 1.0x
        private const float FinishFadeOutDuration = 0.400f;
        private const float FinishBarsCloseLead = 0.067f;
        private const float FinishBarsCloseMidOffset = 0.250f;
        private const float FinishBlackHoldDuration = 0.500f;

        // Official ToBeContinued text right slide-in scaled 1440p -> 1080p (0.75x):
        // 2404 -> 1321.576 @ 0.4833s -> 1270 @ 0.650s  =>  +850.5px -> +38.68px -> 0px
        private const float ContinueSlideStartOffsetX = 850.5f;
        private const float ContinueSlideMidOffsetX = 38.68f;
        private const float BarMidCloseRatio = 0.9446f; // (1410 - 78.105) / 1410
        private const float DimTargetAlpha = 0.90f;
        private const float BorderInsetPx = 28f;
        private const float BorderThicknessPx = 2f;
        private const float FrameBlackOverscanPx = 16f;
        private const int OfficialEndTextFontSize = 67; // Official 90px @ 1440p -> 67.5px @ 1080p

        private static readonly Color DimBaseRgb = new Color(27f / 255f, 29f / 255f, 31f / 255f, 1f); // #1B1D1F
        private static readonly Color OfficialEndTextShadowColor = new Color(0f, 0f, 0f, 0.80f);
        private static readonly Vector2 OfficialEndTextShadowDistance = new Vector2(3.75f, -3.75f);

        public GameObject endFinish, endContinue;
        public Text endText;

        public bool IsPlayingSequence => endingCoroutine != null;
        public bool IsOverlayActive =>
            (endFinish != null && endFinish.activeInHierarchy) ||
            (endContinue != null && endContinue.activeInHierarchy);
        internal Transform OverlayContainer =>
            endFinish != null ? endFinish.transform.parent
            : (endContinue != null ? endContinue.transform.parent : null);
        public bool HasActiveTransition => endingCoroutine != null;
        public float LastTriggeredTotalDurationSeconds { get; private set; }

        private SoundFactory soundFactory;
        private ScreenFilterEffect screenFilterEffect;
        private Coroutine endingCoroutine;
        private Action snapToEndAction;
        private bool endingActivatedScreenBlur;
        private bool hasSavedContinueTemplate;
        private string savedContinueTemplateText;

        private Transform cachedFrontSide;
        private GameObject cachedTextAreaGo;
        private GameObject cachedSelectButtonGo;
        private GameObject cachedMenuGo;
        private GameObject cachedLabelGo;

        private struct FadedForegroundGroup
        {
            public CanvasGroup Group;
            public bool OriginalInteractable;
            public bool OriginalBlocksRaycasts;
        }

        private readonly List<GameObject> runtimeObjects = new List<GameObject>();
        private readonly List<FadedForegroundGroup> fadedForegroundGroups = new List<FadedForegroundGroup>();
        private Transform elevatedMenuTransform;
        private int elevatedMenuOriginalSiblingIndex = -1;
        private readonly Dictionary<RectTransform, Vector2> savedAnchoredPositions = new Dictionary<RectTransform, Vector2>();
        private readonly Dictionary<Transform, Vector3> savedLocalScales = new Dictionary<Transform, Vector3>();
        private readonly EffectPng frameBlack = new EffectPng(EffectPng.Asset.Scenario_Frame_Black);
        private Sprite frameBlackSprite;
        private RectTransform activeFrameRoot;

        private readonly EffectPng finishStamp = new EffectPng(EffectPng.Asset.Scenario_Complete);
        private Sprite finishSprite;
        private UnityEngine.UI.Image stampAfterimage;

        internal void SetDataPath(string root)
        {
            frameBlack.Load(root, RefreshFrameBlack);
            finishStamp.Load(root, RefreshStamp);
        }

        private void RefreshStamp()
        {
            if (finishSprite != null) Destroy(finishSprite);
            finishSprite = null;
            if (finishStamp.Texture != null) finishStamp.GetOrCreateSprite(ref finishSprite);
            // Clear the override on root change to reveal the original fallback artwork.
            var stamp = endFinish != null ? endFinish.transform.Find("FinishImage") : null;
            if (stamp != null && stamp.TryGetComponent<UnityEngine.UI.Image>(out var image))
                image.overrideSprite = finishSprite;
            if (stampAfterimage != null) stampAfterimage.overrideSprite = finishSprite;
        }

        private void RefreshFrameBlack()
        {
            if (frameBlackSprite != null) Destroy(frameBlackSprite);
            frameBlackSprite = null;
            if (activeFrameRoot != null)
                ApplyFrameBlack(activeFrameRoot, frameBlack.Texture != null ? GetOrCreateFrameBlackSprite() : null);
        }

        private void Update()
        {
            if (activeFrameRoot != null && IsPlayingSequence) frameBlack.Retry();
            if (endFinish != null && endFinish.activeInHierarchy && IsPlayingSequence) finishStamp.Retry();
        }

        private void Awake()
        {
            ApplyOfficialEndTextStyles();
        }

        public void Configure(SoundFactory sf)
        {
            soundFactory = sf;
        }

        public void Initialize()
        {
            Clear();
        }

        public void SnapActiveTransitionsToEnd()
        {
            if (endingCoroutine == null) return;

            StopCoroutine(endingCoroutine);
            endingCoroutine = null;

            var snapAction = snapToEndAction;
            snapToEndAction = null;
            snapAction?.Invoke();
        }

        public void EndCommand(string endCommand)
        {
            if (string.IsNullOrWhiteSpace(endCommand)) return;

            ExtractFinishTextAndOutsideCommand(endCommand, out var finishTitle, out var outsideCommand);
            var tokens = outsideCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var keepBgm = false;
            var mute = false;
            var useExtended = false;
            for (var i = 2; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("keepbgm", StringComparison.OrdinalIgnoreCase))
                {
                    keepBgm = true;
                }
                else if (tokens[i].Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    mute = true;
                }
                else if (tokens[i].Equals("extended", StringComparison.OrdinalIgnoreCase) ||
                         tokens[i].Equals("slow", StringComparison.OrdinalIgnoreCase))
                {
                    useExtended = true;
                }
                else if (tokens[i].Equals("official", StringComparison.OrdinalIgnoreCase))
                {
                    useExtended = false;
                }
            }

            var sf = ResolveSoundFactory();
            switch (tokens[1].ToLowerInvariant())
            {
                case "finish":
                {
                    Clear();
                    LastTriggeredTotalDurationSeconds =
                        FrontUiFadeDuration + (useExtended ? ExtendedFinishTotalDuration : OfficialFinishTotalDuration);
                    var processedTitle = PreprocessEndText(finishTitle);
                    var finishText = ResolveFinishText();
                    ApplyOfficialEndTextStyle(finishText);
                    if (finishText != null) finishText.text = processedTitle;

                    sf?.StopVoice();
                    if (!keepBgm)
                    {
                        sf?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
                    }

                    if (isActiveAndEnabled)
                    {
                        endingCoroutine = StartCoroutine(PlayFinishSequence(processedTitle, mute, useExtended));
                    }
                    else if (endFinish != null)
                    {
                        DisableAnimators(endFinish);
                        endFinish.SetActive(true);
                    }
                    break;
                }

                case "continue":
                {
                    Clear();
                    LastTriggeredTotalDurationSeconds = FrontUiFadeDuration + ToBeContinuedTotalDuration;
                    ApplyContinueTextContent();

                    sf?.StopVoice();
                    if (!keepBgm)
                    {
                        sf?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
                    }

                    if (isActiveAndEnabled)
                    {
                        endingCoroutine = StartCoroutine(PlayContinueSequence());
                    }
                    else if (endContinue != null)
                    {
                        DisableAnimators(endContinue);
                        endContinue.SetActive(true);
                    }
                    break;
                }

                case "clear":
                    Clear();
                    break;
            }
        }

        public void Clear()
        {
            if (endingCoroutine != null)
            {
                StopCoroutine(endingCoroutine);
                endingCoroutine = null;
            }
            snapToEndAction = null;
            LastTriggeredTotalDurationSeconds = 0f;

            ClearEndingScreenBlur(0f);

            activeFrameRoot = null;
            for (var i = 0; i < runtimeObjects.Count; i++)
            {
                if (runtimeObjects[i] != null)
                {
                    runtimeObjects[i].SetActive(false);
                    Destroy(runtimeObjects[i]);
                }
            }
            runtimeObjects.Clear();

            ResetSceneEndVisuals(endContinue);
            ResetSceneEndVisuals(endFinish);

            if (endContinue != null) endContinue.SetActive(false);
            if (endFinish != null) endFinish.SetActive(false);

            RestoreForegroundUi();
        }

        private void OnDestroy()
        {
            ClearEndingScreenBlur(0f);

            if (activeFrameRoot != null) activeFrameRoot.gameObject.SetActive(false);
            frameBlack.Dispose();
            finishStamp.Dispose();
            if (finishSprite != null) Destroy(finishSprite);
            if (frameBlackSprite != null)
            {
                Destroy(frameBlackSprite);
                frameBlackSprite = null;
            }
        }

        private IEnumerator PlayContinueSequence()
        {
            UnityEngine.UI.Image dimImage = null;
            Text continueText = null;
            RectTransform textRect = null;
            var baseTextPos = Vector2.zero;
            CanvasGroup frameGroup = null;
            RectTransform bgTop = null;
            RectTransform bgBottom = null;

            snapToEndAction = () =>
            {
                SnapForegroundUiHiddenImmediate();
                if (endContinue == null)
                {
                    ClearEndingScreenBlur(0f);
                    return;
                }

                DisableAnimators(endContinue);
                ApplyContinueTextContent();
                endContinue.SetActive(true);

                if (dimImage == null)
                {
                    dimImage = ResolveOrCreateDimImage(endContinue);
                }
                if (dimImage != null) dimImage.gameObject.SetActive(true);

                if (continueText == null)
                {
                    continueText = ResolveContinueText();
                }
                if (continueText != null)
                {
                    continueText.gameObject.SetActive(true);
                    textRect = continueText.rectTransform;
                    baseTextPos = GetOrSaveAnchoredPosition(textRect);
                }

                if (frameGroup == null)
                {
                    frameGroup = CreateBorderFrame(endContinue.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
                }

                if (bgTop == null || bgBottom == null)
                {
                    CreateBlackBars(endContinue.transform, out bgTop, out bgBottom);
                }

                SetImageAlpha(dimImage, DimBaseRgb, DimTargetAlpha);
                SetGraphicAlpha(continueText, 0f);
                if (frameGroup != null) frameGroup.alpha = 0.80f;
                if (textRect != null) textRect.anchoredPosition = baseTextPos;
                ApplyBlackBars(bgTop, bgBottom, 1f);
                ClearEndingScreenBlur(0f);
            };

            yield return FadeForegroundUiRoutine();

            if (endContinue == null)
            {
                snapToEndAction = null;
                endingCoroutine = null;
                yield break;
            }

            DisableAnimators(endContinue);
            ApplyContinueTextContent();
            endContinue.SetActive(true);

            dimImage = ResolveOrCreateDimImage(endContinue);
            if (dimImage != null) dimImage.gameObject.SetActive(true);
            continueText = ResolveContinueText();
            if (continueText != null) continueText.gameObject.SetActive(true);
            textRect = continueText != null ? continueText.rectTransform : null;
            baseTextPos = textRect != null ? GetOrSaveAnchoredPosition(textRect) : Vector2.zero;

            frameGroup = CreateBorderFrame(endContinue.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
            CreateBlackBars(endContinue.transform, out bgTop, out bgBottom);

            SetImageAlpha(dimImage, DimBaseRgb, 0f);
            SetGraphicAlpha(continueText, 0f);
            if (frameGroup != null) frameGroup.alpha = 0f;
            if (textRect != null) textRect.anchoredPosition = new Vector2(baseTextPos.x + ContinueSlideStartOffsetX, baseTextPos.y);
            ApplyBlackBars(bgTop, bgBottom, 0f);

            var blurTriggered = false;
            var elapsed = 0f;
            while (elapsed < ToBeContinuedTotalDuration)
            {
                if (!blurTriggered)
                {
                    blurTriggered = true;
                    ActivateBgBlur(0.333f);
                }

                // 0.000..0.333s: Dim fade 0 -> 0.90
                var dimAlpha = elapsed < 0.333f
                    ? Mathf.Lerp(0f, DimTargetAlpha, Mathf.Clamp01(elapsed / 0.333f))
                    : DimTargetAlpha;
                SetImageAlpha(dimImage, DimBaseRgb, dimAlpha);

                // 0.333..0.650s: text right slide-in + alpha 0 -> 1; 0.650..1.483s hold; 1.483..1.733s fade out
                float slideOffsetX;
                if (elapsed < 0.333f)
                {
                    slideOffsetX = ContinueSlideStartOffsetX;
                }
                else if (elapsed < 0.4833f)
                {
                    slideOffsetX = Mathf.Lerp(ContinueSlideStartOffsetX, ContinueSlideMidOffsetX, (elapsed - 0.333f) / (0.4833f - 0.333f));
                }
                else if (elapsed < 0.650f)
                {
                    slideOffsetX = Mathf.Lerp(ContinueSlideMidOffsetX, 0f, (elapsed - 0.4833f) / (0.650f - 0.4833f));
                }
                else
                {
                    slideOffsetX = 0f;
                }

                if (textRect != null)
                {
                    textRect.anchoredPosition = new Vector2(baseTextPos.x + slideOffsetX, baseTextPos.y);
                }

                float textAlpha;
                if (elapsed < 0.333f)
                {
                    textAlpha = 0f;
                }
                else if (elapsed < 0.4833f)
                {
                    textAlpha = Mathf.Lerp(0f, 1f, (elapsed - 0.333f) / (0.4833f - 0.333f));
                }
                else if (elapsed < 1.483f)
                {
                    textAlpha = 1f;
                }
                else if (elapsed < 1.733f)
                {
                    textAlpha = Mathf.Lerp(1f, 0f, (elapsed - 1.483f) / 0.250f);
                }
                else
                {
                    textAlpha = 0f;
                }
                SetGraphicAlpha(continueText, textAlpha);

                // Official UIAni_Scenario_ToBeContinued: Target/Frame fades 0 -> 0.80 (0.333..0.650s)
                // and holds 0.80 through text fade-out (1.483..1.733s) until black shutters cover it (1.900..2.500s).
                if (frameGroup != null)
                {
                    float frameAlpha;
                    if (elapsed < 0.333f)
                    {
                        frameAlpha = 0f;
                    }
                    else if (elapsed < 0.650f)
                    {
                        frameAlpha = Mathf.Lerp(0f, 0.80f, (elapsed - 0.333f) / (0.650f - 0.333f));
                    }
                    else
                    {
                        frameAlpha = 0.80f;
                    }
                    frameGroup.alpha = frameAlpha;
                }

                // 1.900..2.500s: top & bottom black bars close completely to black
                float barClose;
                if (elapsed < 1.900f)
                {
                    barClose = 0f;
                }
                else if (elapsed < 2.150f)
                {
                    barClose = Mathf.Lerp(0f, BarMidCloseRatio, (elapsed - 1.900f) / 0.250f);
                }
                else
                {
                    barClose = Mathf.Lerp(BarMidCloseRatio, 1f, Mathf.Clamp01((elapsed - 2.150f) / 0.350f));
                }
                ApplyBlackBars(bgTop, bgBottom, barClose);

                yield return null;
                elapsed += GetDeltaTime();
            }

            SetImageAlpha(dimImage, DimBaseRgb, DimTargetAlpha);
            SetGraphicAlpha(continueText, 0f);
            if (frameGroup != null) frameGroup.alpha = 0.80f;
            if (textRect != null) textRect.anchoredPosition = baseTextPos;
            ApplyBlackBars(bgTop, bgBottom, 1f);
            ClearEndingScreenBlur(0f);
            snapToEndAction = null;
            endingCoroutine = null;
        }

        private IEnumerator PlayFinishSequence(string finishTitle, bool mute, bool useExtended)
        {
            var stampPhaseOffset = useExtended ? ExtendedFinishStampPhaseOffset : OfficialFinishStampPhaseOffset;
            var stampHoldDuration = useExtended ? ExtendedFinishStampHoldDuration : OfficialFinishStampHoldDuration;
            var totalDuration = useExtended ? ExtendedFinishTotalDuration : OfficialFinishTotalDuration;

            var afterimageStart = stampPhaseOffset + StampAfterimageStartOffset;
            var stampAlphaStart = stampPhaseOffset + StampAlphaStartOffset;
            var stampScaleStart = stampPhaseOffset + StampScaleStartOffset;
            var stampImpactTime = stampPhaseOffset + StampImpactOffset;
            var stampSettleTime = stampPhaseOffset + StampSettleOffset;

            var afterimageKey1 = afterimageStart + 0.167f;
            var afterimageKey2 = afterimageStart + 0.250f;
            var fadeOutStart = stampSettleTime + stampHoldDuration;
            var fadeOutEnd = fadeOutStart + FinishFadeOutDuration;
            var barsCloseStart = fadeOutStart + FinishBarsCloseLead;
            var barsCloseMid = barsCloseStart + FinishBarsCloseMidOffset;
            var barsCloseEnd = fadeOutEnd;
            var expectedTotal = fadeOutEnd + FinishBlackHoldDuration;
            if (Mathf.Abs(expectedTotal - totalDuration) > 0.01f)
            {
                totalDuration = expectedTotal;
            }

            UnityEngine.UI.Image dimImage = null;
            Text titleText = null;
            UnityEngine.UI.Image stampImage = null;
            var baseStampScale = Vector3.one;
            CanvasGroup frameGroup = null;
            UnityEngine.UI.Image afterimage = null;
            RectTransform bgTop = null;
            RectTransform bgBottom = null;

            snapToEndAction = () =>
            {
                SnapForegroundUiHiddenImmediate();
                if (endFinish == null)
                {
                    ClearEndingScreenBlur(0f);
                    return;
                }

                DisableAnimators(endFinish);
                if (titleText == null) titleText = ResolveFinishText();
                ApplyOfficialEndTextStyle(titleText);
                if (titleText != null) titleText.text = finishTitle;
                endFinish.SetActive(true);

                if (dimImage == null)
                {
                    dimImage = ResolveOrCreateDimImage(endFinish);
                }
                if (dimImage != null) dimImage.gameObject.SetActive(true);
                if (titleText != null) titleText.gameObject.SetActive(true);

                if (stampImage == null)
                {
                    var st = endFinish.transform.Find("FinishImage");
                    stampImage = st != null ? st.GetComponent<UnityEngine.UI.Image>() : null;
                }
                if (stampImage != null)
                {
                    stampImage.gameObject.SetActive(true);
                    baseStampScale = GetOrSaveLocalScale(stampImage.transform);
                }

                if (frameGroup == null)
                {
                    frameGroup = CreateBorderFrame(endFinish.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
                }

                if (bgTop == null || bgBottom == null)
                {
                    CreateBlackBars(endFinish.transform, out bgTop, out bgBottom);
                }

                SetImageAlpha(dimImage, DimBaseRgb, DimTargetAlpha);
                SetGraphicAlpha(titleText, 0f);
                if (frameGroup != null) frameGroup.alpha = 0f;
                if (stampImage != null)
                {
                    stampImage.transform.localScale = baseStampScale;
                    SetGraphicAlpha(stampImage, 0f);
                }
                if (afterimage != null) SetGraphicAlpha(afterimage, 0f);
                ApplyBlackBars(bgTop, bgBottom, 1f);
                ClearEndingScreenBlur(0f);
            };

            yield return FadeForegroundUiRoutine();

            if (endFinish == null)
            {
                snapToEndAction = null;
                endingCoroutine = null;
                yield break;
            }

            DisableAnimators(endFinish);
            titleText = ResolveFinishText();
            ApplyOfficialEndTextStyle(titleText);
            if (titleText != null) titleText.text = finishTitle;
            endFinish.SetActive(true);

            dimImage = ResolveOrCreateDimImage(endFinish);
            if (dimImage != null) dimImage.gameObject.SetActive(true);
            if (titleText != null) titleText.gameObject.SetActive(true);
            var stampTransform = endFinish.transform.Find("FinishImage");
            stampImage = stampTransform != null ? stampTransform.GetComponent<UnityEngine.UI.Image>() : null;
            if (stampImage != null) stampImage.gameObject.SetActive(true);
            baseStampScale = stampImage != null ? GetOrSaveLocalScale(stampImage.transform) : Vector3.one;

            frameGroup = CreateBorderFrame(endFinish.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
            afterimage = CreateStampAfterimage(stampImage);
            CreateBlackBars(endFinish.transform, out bgTop, out bgBottom);

            SetImageAlpha(dimImage, DimBaseRgb, 0f);
            SetGraphicAlpha(titleText, 0f);
            if (frameGroup != null) frameGroup.alpha = 0f;
            if (stampImage != null)
            {
                stampImage.transform.localScale = baseStampScale * 2.5f;
                SetGraphicAlpha(stampImage, 0f);
            }
            if (afterimage != null)
            {
                afterimage.transform.localScale = baseStampScale * 2.7f;
                SetGraphicAlpha(afterimage, 0f);
            }
            ApplyBlackBars(bgTop, bgBottom, 0f);

            var sf = ResolveSoundFactory();
            var blurTriggered = false;
            var blurClearedAtBlack = false;
            var stampSfxPlayed = false;
            var elapsed = 0f;
            while (elapsed < totalDuration)
            {
                // 0.083..0.500s: full-stage blur + dark Dim fade 0 -> 0.90
                if (!blurTriggered && elapsed >= 0.083f)
                {
                    blurTriggered = true;
                    ActivateBgBlur(0.417f);
                }

                float dimAlpha;
                if (elapsed < 0.083f)
                {
                    dimAlpha = 0f;
                }
                else if (elapsed < 0.417f)
                {
                    dimAlpha = Mathf.Lerp(0f, 0.80f, (elapsed - 0.083f) / (0.417f - 0.083f));
                }
                else if (elapsed < 0.500f)
                {
                    dimAlpha = Mathf.Lerp(0.80f, DimTargetAlpha, (elapsed - 0.417f) / (0.500f - 0.417f));
                }
                else
                {
                    dimAlpha = DimTargetAlpha;
                }
                SetImageAlpha(dimImage, DimBaseRgb, dimAlpha);

                // Subtle frame 0.167..0.500s: 0 -> 0.40, hold, fade out over fadeOutStart..fadeOutEnd
                if (frameGroup != null)
                {
                    float frameAlpha;
                    if (elapsed < 0.167f)
                    {
                        frameAlpha = 0f;
                    }
                    else if (elapsed < 0.500f)
                    {
                        frameAlpha = Mathf.Lerp(0f, 0.40f, (elapsed - 0.167f) / (0.500f - 0.167f));
                    }
                    else if (elapsed < fadeOutStart)
                    {
                        frameAlpha = 0.40f;
                    }
                    else if (elapsed < fadeOutEnd)
                    {
                        frameAlpha = Mathf.Lerp(0.40f, 0f, (elapsed - fadeOutStart) / FinishFadeOutDuration);
                    }
                    else
                    {
                        frameAlpha = 0f;
                    }
                    frameGroup.alpha = frameAlpha;
                }

                // 0.500..0.667s: title fade in; hold until fadeOutStart; fade out over fadeOutStart..fadeOutEnd
                float titleAlpha;
                if (elapsed < 0.500f)
                {
                    titleAlpha = 0f;
                }
                else if (elapsed < 0.667f)
                {
                    titleAlpha = Mathf.Lerp(0f, 1f, (elapsed - 0.500f) / (0.667f - 0.500f));
                }
                else if (elapsed < fadeOutStart)
                {
                    titleAlpha = 1f;
                }
                else if (elapsed < fadeOutEnd)
                {
                    titleAlpha = Mathf.Lerp(1f, 0f, (elapsed - fadeOutStart) / FinishFadeOutDuration);
                }
                else
                {
                    titleAlpha = 0f;
                }
                SetGraphicAlpha(titleText, titleAlpha);

                // Stamp slam (2.5x -> 0.9x @ stampImpactTime -> 1.0x @ stampSettleTime), hold, fade out
                if (stampImage != null)
                {
                    float stampScale;
                    if (elapsed < stampScaleStart)
                    {
                        stampScale = 2.5f;
                    }
                    else if (elapsed < stampImpactTime)
                    {
                        stampScale = Mathf.Lerp(2.5f, 0.9f, (elapsed - stampScaleStart) / (stampImpactTime - stampScaleStart));
                    }
                    else if (elapsed < stampSettleTime)
                    {
                        stampScale = Mathf.Lerp(0.9f, 1.0f, (elapsed - stampImpactTime) / (stampSettleTime - stampImpactTime));
                    }
                    else
                    {
                        stampScale = 1.0f;
                    }
                    stampImage.transform.localScale = baseStampScale * stampScale;

                    float stampAlpha;
                    if (elapsed < stampAlphaStart)
                    {
                        stampAlpha = 0f;
                    }
                    else if (elapsed < stampImpactTime)
                    {
                        stampAlpha = Mathf.Lerp(0f, 1f, (elapsed - stampAlphaStart) / (stampImpactTime - stampAlphaStart));
                    }
                    else if (elapsed < fadeOutStart)
                    {
                        stampAlpha = 1f;
                    }
                    else if (elapsed < fadeOutEnd)
                    {
                        stampAlpha = Mathf.Lerp(1f, 0f, (elapsed - fadeOutStart) / FinishFadeOutDuration);
                    }
                    else
                    {
                        stampAlpha = 0f;
                    }
                    SetGraphicAlpha(stampImage, stampAlpha);
                }

                // Soft stamp afterimage clone (afterimageStart..stampSettleTime): pre-impact ghost + brief expanding fade on impact
                if (afterimage != null)
                {
                    float afterScale;
                    float afterAlpha;
                    if (elapsed < afterimageStart || elapsed >= stampSettleTime)
                    {
                        afterScale = 1.25f;
                        afterAlpha = 0f;
                    }
                    else if (elapsed < afterimageKey1)
                    {
                        var u = (elapsed - afterimageStart) / (afterimageKey1 - afterimageStart);
                        afterScale = Mathf.Lerp(2.7f, 2.367f, u);
                        afterAlpha = Mathf.Lerp(0.02f, 0.30f, u);
                    }
                    else if (elapsed < afterimageKey2)
                    {
                        var u = (elapsed - afterimageKey1) / (afterimageKey2 - afterimageKey1);
                        afterScale = Mathf.Lerp(2.367f, 2.2f, u);
                        afterAlpha = Mathf.Lerp(0.30f, 0.20f, u);
                    }
                    else if (elapsed < stampImpactTime)
                    {
                        var u = (elapsed - afterimageKey2) / (stampImpactTime - afterimageKey2);
                        afterScale = Mathf.Lerp(2.2f, 1.1f, u);
                        afterAlpha = Mathf.Lerp(0.20f, 0.24f, u);
                    }
                    else
                    {
                        var u = (elapsed - stampImpactTime) / (stampSettleTime - stampImpactTime);
                        afterScale = Mathf.Lerp(1.1f, 1.28f, u);
                        afterAlpha = Mathf.Lerp(0.24f, 0f, u);
                    }

                    afterimage.transform.localScale = baseStampScale * afterScale;
                    SetGraphicAlpha(afterimage, afterAlpha);
                }

                // Trigger stamp SFX at exact 0.9x impact/rebound frame (1.484s official default / 1.817s extended)
                if (!mute && !stampSfxPlayed && elapsed >= stampImpactTime)
                {
                    stampSfxPlayed = true;
                    sf?.PlayOneShotSeFromData(StampSfxFileName, 1f);
                }

                // Top & bottom black bars close completely; followed by 0.50s pure black hold
                float barClose;
                if (elapsed < barsCloseStart)
                {
                    barClose = 0f;
                }
                else if (elapsed < barsCloseMid)
                {
                    barClose = Mathf.Lerp(0f, BarMidCloseRatio, (elapsed - barsCloseStart) / FinishBarsCloseMidOffset);
                }
                else if (elapsed < barsCloseEnd)
                {
                    barClose = Mathf.Lerp(BarMidCloseRatio, 1f, (elapsed - barsCloseMid) / (barsCloseEnd - barsCloseMid));
                }
                else
                {
                    barClose = 1f;
                }
                ApplyBlackBars(bgTop, bgBottom, barClose);

                if (!blurClearedAtBlack && elapsed >= fadeOutEnd && endingActivatedScreenBlur)
                {
                    blurClearedAtBlack = true;
                    ClearEndingScreenBlur(0f);
                }

                yield return null;
                elapsed += GetDeltaTime();
            }

            SetImageAlpha(dimImage, DimBaseRgb, DimTargetAlpha);
            SetGraphicAlpha(titleText, 0f);
            if (frameGroup != null) frameGroup.alpha = 0f;
            if (stampImage != null)
            {
                stampImage.transform.localScale = baseStampScale;
                SetGraphicAlpha(stampImage, 0f);
            }
            if (afterimage != null) SetGraphicAlpha(afterimage, 0f);
            ApplyBlackBars(bgTop, bgBottom, 1f);
            ClearEndingScreenBlur(0f);
            snapToEndAction = null;
            endingCoroutine = null;
        }

        private IEnumerator FadeForegroundUiRoutine()
        {
            var targets = CollectActiveForegroundTargets();
            for (var i = 0; i < targets.Count; i++)
            {
                var cg = targets[i].Key;
                if (cg != null)
                {
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
            }

            var elapsed = 0f;
            while (elapsed < FrontUiFadeDuration)
            {
                var u = Mathf.Clamp01(elapsed / FrontUiFadeDuration);
                var eased = u * u; // Official frontUITween 0.50s Ease-In quadratic (1 -> 0)
                for (var i = 0; i < targets.Count; i++)
                {
                    var cg = targets[i].Key;
                    if (cg != null)
                    {
                        cg.alpha = Mathf.Lerp(targets[i].Value, 0f, eased);
                    }
                }

                yield return null;
                elapsed += GetDeltaTime();
            }

            for (var i = 0; i < targets.Count; i++)
            {
                if (targets[i].Key != null)
                {
                    targets[i].Key.alpha = 0f;
                }
            }
        }

        private List<KeyValuePair<CanvasGroup, float>> CollectActiveForegroundTargets()
        {
            var targets = new List<KeyValuePair<CanvasGroup, float>>(4);
            var seen = new HashSet<CanvasGroup>();

            var frontSide = ResolveFrontSideRoot();
            CollectForegroundTarget(ResolveCachedForegroundObject<TextArea>(ref cachedTextAreaGo, frontSide, "TextArea"), seen, targets);
            CollectForegroundTarget(ResolveCachedForegroundObject<SelectButton>(ref cachedSelectButtonGo, frontSide, "SelectButton"), seen, targets);
            CollectForegroundTarget(ResolveCachedChildObject(ref cachedMenuGo, frontSide, "Menu"), seen, targets);
            CollectForegroundTarget(ResolveCachedForegroundObject<Label>(ref cachedLabelGo, frontSide, "Label"), seen, targets);
            return targets;
        }

        private void SnapForegroundUiHiddenImmediate()
        {
            var targets = CollectActiveForegroundTargets();
            for (var i = 0; i < targets.Count; i++)
            {
                if (targets[i].Key != null)
                {
                    targets[i].Key.alpha = 0f;
                    targets[i].Key.interactable = false;
                    targets[i].Key.blocksRaycasts = false;
                }
            }

            for (var i = 0; i < fadedForegroundGroups.Count; i++)
            {
                var cg = fadedForegroundGroups[i].Group;
                if (cg != null)
                {
                    cg.alpha = 0f;
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
            }
        }

        private static GameObject ResolveCachedForegroundObject<T>(ref GameObject cached, Transform frontSide, string childName) where T : Component
        {
            if (cached != null) return cached;

            if (frontSide != null)
            {
                var child = frontSide.Find(childName);
                if (child != null)
                {
                    cached = child.gameObject;
                    return cached;
                }
            }

            var found = FindObjectOfType<T>(true);
            if (found != null)
            {
                cached = found.gameObject;
            }

            return cached;
        }

        private static GameObject ResolveCachedChildObject(ref GameObject cached, Transform frontSide, string childName)
        {
            if (cached != null) return cached;

            if (frontSide != null)
            {
                var child = frontSide.Find(childName);
                if (child != null)
                {
                    cached = child.gameObject;
                }
            }

            return cached;
        }

        private void CollectForegroundTarget(GameObject go, HashSet<CanvasGroup> seen, List<KeyValuePair<CanvasGroup, float>> targets)
        {
            if (go == null || !go.activeInHierarchy) return;
            var cg = go.GetComponent<CanvasGroup>() ?? go.AddComponent<CanvasGroup>();
            if (!seen.Add(cg)) return;

            targets.Add(new KeyValuePair<CanvasGroup, float>(cg, cg.alpha));
            var alreadyTracked = false;
            for (var i = 0; i < fadedForegroundGroups.Count; i++)
            {
                if (fadedForegroundGroups[i].Group == cg)
                {
                    alreadyTracked = true;
                    break;
                }
            }
            if (!alreadyTracked)
            {
                fadedForegroundGroups.Add(new FadedForegroundGroup
                {
                    Group = cg,
                    OriginalInteractable = cg.interactable,
                    OriginalBlocksRaycasts = cg.blocksRaycasts
                });
            }
        }

        public void RestoreMenuAfterEnding()
        {
            if (VideoExportController.IsActive) return;

            var frontSide = ResolveFrontSideRoot();
            var menuGo = ResolveCachedChildObject(ref cachedMenuGo, frontSide, "Menu");
            if (menuGo == null) return;

            var menuCg = menuGo.GetComponent<CanvasGroup>();
            var restoredFromList = false;
            if (menuCg != null)
            {
                for (var i = fadedForegroundGroups.Count - 1; i >= 0; i--)
                {
                    if (fadedForegroundGroups[i].Group == menuCg)
                    {
                        menuCg.alpha = 1f;
                        menuCg.interactable = fadedForegroundGroups[i].OriginalInteractable;
                        menuCg.blocksRaycasts = fadedForegroundGroups[i].OriginalBlocksRaycasts;
                        fadedForegroundGroups.RemoveAt(i);
                        restoredFromList = true;
                        break;
                    }
                }
            }

            if (!restoredFromList && menuGo.activeInHierarchy && menuCg != null)
            {
                menuCg.alpha = 1f;
                menuCg.interactable = true;
                menuCg.blocksRaycasts = true;
            }
            else if (!menuGo.activeSelf)
            {
                menuGo.SetActive(true);
                if (menuCg != null)
                {
                    menuCg.alpha = 1f;
                    menuCg.interactable = true;
                    menuCg.blocksRaycasts = true;
                }
            }

            // Ensure Menu sits above the End black shutters so mouse-only users always have a visible exit.
            var endContainer = endFinish != null ? endFinish.transform.parent
                : (endContinue != null ? endContinue.transform.parent : null);
            if (endContainer != null && menuGo.transform.parent == endContainer.parent)
            {
                var menuIdx = menuGo.transform.GetSiblingIndex();
                var endIdx = endContainer.GetSiblingIndex();
                if (menuIdx < endIdx)
                {
                    if (elevatedMenuTransform == null)
                    {
                        elevatedMenuTransform = menuGo.transform;
                        elevatedMenuOriginalSiblingIndex = menuIdx;
                    }
                    menuGo.transform.SetSiblingIndex(endIdx);
                }
            }
        }

        private void RestoreForegroundUi()
        {
            if (elevatedMenuTransform != null && elevatedMenuOriginalSiblingIndex >= 0)
            {
                var parent = elevatedMenuTransform.parent;
                if (parent != null)
                {
                    var clamped = Mathf.Clamp(elevatedMenuOriginalSiblingIndex, 0, Math.Max(0, parent.childCount - 1));
                    elevatedMenuTransform.SetSiblingIndex(clamped);
                }
            }
            elevatedMenuTransform = null;
            elevatedMenuOriginalSiblingIndex = -1;

            for (var i = 0; i < fadedForegroundGroups.Count; i++)
            {
                var entry = fadedForegroundGroups[i];
                if (entry.Group != null)
                {
                    entry.Group.alpha = 1f;
                    entry.Group.interactable = entry.OriginalInteractable;
                    entry.Group.blocksRaycasts = entry.OriginalBlocksRaycasts;
                }
            }
            fadedForegroundGroups.Clear();
        }

        private Transform ResolveFrontSideRoot()
        {
            if (cachedFrontSide != null) return cachedFrontSide;

            if (endFinish != null && endFinish.transform.parent != null && endFinish.transform.parent.parent != null)
            {
                cachedFrontSide = endFinish.transform.parent.parent;
                return cachedFrontSide;
            }

            if (endContinue != null && endContinue.transform.parent != null && endContinue.transform.parent.parent != null)
            {
                cachedFrontSide = endContinue.transform.parent.parent;
                return cachedFrontSide;
            }

            var frontGo = GameObject.Find("FrontSide");
            cachedFrontSide = frontGo != null ? frontGo.transform : null;
            return cachedFrontSide;
        }

        private SoundFactory ResolveSoundFactory()
        {
            if (soundFactory == null)
            {
                soundFactory = FindObjectOfType<SoundFactory>(true);
            }

            return soundFactory;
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

        private void ActivateBgBlur(float duration)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return;

            // Official EndUI/*/Target/Blur blurs the entire stage (BG + characters + L2D) via Main Camera ScreenFilterEffect.
            SetScreenBlur(filter, 1.0f, duration);
            endingActivatedScreenBlur = true;
        }

        private void ClearEndingScreenBlur(float duration)
        {
            if (!endingActivatedScreenBlur) return;

            SetScreenBlur(ResolveScreenFilterEffect(), 0f, duration);
            endingActivatedScreenBlur = false;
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

        private Text ResolveContinueText()
        {
            return endContinue != null ? endContinue.GetComponentInChildren<Text>(true) : null;
        }

        private Text ResolveFinishText()
        {
            if (endText != null) return endText;
            return endFinish != null ? endFinish.GetComponentInChildren<Text>(true) : null;
        }

        internal void SetScenarioFont(Font font)
        {
            TextArea.ApplyFont(ResolveContinueText(), font, FontStyle.Bold);
            TextArea.ApplyFont(ResolveFinishText(), font, FontStyle.Bold);
        }

        private void ApplyOfficialEndTextStyles()
        {
            ApplyOfficialEndTextStyle(ResolveContinueText());
            ApplyOfficialEndTextStyle(ResolveFinishText());
        }

        private void ApplyContinueTextContent()
        {
            var continueText = ResolveContinueText();
            if (continueText == null) return;

            ApplyOfficialEndTextStyle(continueText);
            if (!hasSavedContinueTemplate)
            {
                savedContinueTemplateText = continueText.text ?? string.Empty;
                hasSavedContinueTemplate = true;
            }

            continueText.text = PreprocessEndText(savedContinueTemplateText);
        }

        private static void ApplyOfficialEndTextStyle(Text txt)
        {
            if (txt == null) return;

            txt.fontSize = OfficialEndTextFontSize;
            TextArea.ApplyFont(txt, txt.font, FontStyle.Bold);
            txt.supportRichText = true;
            txt.verticalOverflow = VerticalWrapMode.Overflow;

            var shadow = FindNonOutlineShadow(txt.gameObject) ?? txt.gameObject.AddComponent<Shadow>();
            shadow.effectColor = OfficialEndTextShadowColor;
            shadow.effectDistance = OfficialEndTextShadowDistance;
            shadow.useGraphicAlpha = true;
            shadow.enabled = true;
        }

        private static Shadow FindNonOutlineShadow(GameObject target)
        {
            if (target == null) return null;
            var shadows = target.GetComponents<Shadow>();
            for (var i = 0; i < shadows.Length; i++)
            {
                if (shadows[i] != null && !(shadows[i] is Outline))
                {
                    return shadows[i];
                }
            }

            return null;
        }

        private static string PreprocessEndText(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            var normalized = raw.Replace("#n", "\n").Replace("<br>", "\n");
            return StringExt.PreprocessScenarioText(normalized, out _, out _);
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

        private UnityEngine.UI.Image ResolveOrCreateDimImage(GameObject parent)
        {
            var existing = parent.transform.Find("Image");
            var existingImg = existing != null ? existing.GetComponent<UnityEngine.UI.Image>() : null;
            if (existingImg != null)
            {
                existingImg.transform.SetAsFirstSibling();
                return existingImg;
            }

            var dimGo = new GameObject("RuntimeEndDim", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            dimGo.layer = parent.layer;
            var rt = dimGo.GetComponent<RectTransform>();
            rt.SetParent(parent.transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.SetAsFirstSibling();

            var img = dimGo.GetComponent<UnityEngine.UI.Image>();
            img.raycastTarget = false;
            img.color = new Color(DimBaseRgb.r, DimBaseRgb.g, DimBaseRgb.b, 0f);
            runtimeObjects.Add(dimGo);
            return img;
        }

        private CanvasGroup CreateBorderFrame(Transform parent, int siblingIndex)
        {
            var frameGo = new GameObject("RuntimeEndFrame", typeof(RectTransform), typeof(CanvasGroup));
            frameGo.layer = parent.gameObject.layer;
            var frameRt = frameGo.GetComponent<RectTransform>();
            frameRt.SetParent(parent, false);
            frameRt.anchorMin = Vector2.zero;
            frameRt.anchorMax = Vector2.one;
            frameRt.offsetMin = Vector2.zero;
            frameRt.offsetMax = Vector2.zero;
            frameRt.SetSiblingIndex(siblingIndex);

            var cg = frameGo.GetComponent<CanvasGroup>();
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;

            var vignetteSprite = GetOrCreateFrameBlackSprite();
            activeFrameRoot = frameRt;
            ApplyFrameBlack(frameRt, vignetteSprite);
            runtimeObjects.Add(frameGo);
            return cg;
        }

        private static void ApplyFrameBlack(RectTransform frameRt, Sprite vignetteSprite)
        {
            // Keep the animated group and its current alpha when a web texture arrives or the root changes.
            foreach (Transform child in frameRt)
            {
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }

            if (vignetteSprite != null)
            {
                var vignetteGo = new GameObject("ScenarioFrameBlack", typeof(RectTransform), typeof(UnityEngine.UI.Image));
                vignetteGo.layer = frameRt.gameObject.layer;
                var vignetteRt = vignetteGo.GetComponent<RectTransform>();
                vignetteRt.SetParent(frameRt, false);
                vignetteRt.anchorMin = Vector2.zero;
                vignetteRt.anchorMax = Vector2.one;
                vignetteRt.offsetMin = new Vector2(-FrameBlackOverscanPx, -FrameBlackOverscanPx);
                vignetteRt.offsetMax = new Vector2(FrameBlackOverscanPx, FrameBlackOverscanPx);

                var img = vignetteGo.GetComponent<UnityEngine.UI.Image>();
                img.sprite = vignetteSprite;
                img.type = UnityEngine.UI.Image.Type.Simple;
                img.preserveAspect = false;
                img.color = Color.white;
                img.raycastTarget = false;
            }
            else
            {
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
            }
        }

        private Sprite GetOrCreateFrameBlackSprite() => frameBlack.GetOrCreateSprite(ref frameBlackSprite);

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

        private void CreateBlackBars(Transform parent, out RectTransform bgTop, out RectTransform bgBottom)
        {
            bgTop = CreateBlackBar(parent, "RuntimeBgTop");
            bgBottom = CreateBlackBar(parent, "RuntimeBgBottom");
            ApplyBlackBars(bgTop, bgBottom, 0f);
        }

        private RectTransform CreateBlackBar(Transform parent, string barName)
        {
            var go = new GameObject(barName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            go.layer = parent.gameObject.layer;
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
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
            var halfSpan = 0.505f * c;
            if (bgTop != null)
            {
                bgTop.anchorMin = new Vector2(0f, 1f - halfSpan);
                bgTop.anchorMax = new Vector2(1f, 1f);
                bgTop.offsetMin = Vector2.zero;
                bgTop.offsetMax = Vector2.zero;
            }

            if (bgBottom != null)
            {
                bgBottom.anchorMin = new Vector2(0f, 0f);
                bgBottom.anchorMax = new Vector2(1f, halfSpan);
                bgBottom.offsetMin = Vector2.zero;
                bgBottom.offsetMax = Vector2.zero;
            }
        }

        private UnityEngine.UI.Image CreateStampAfterimage(UnityEngine.UI.Image sourceStamp)
        {
            if (sourceStamp == null || sourceStamp.transform.parent == null) return null;

            var cloneGo = new GameObject("RuntimeStampAfterimage", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            cloneGo.layer = sourceStamp.gameObject.layer;

            var srcRt = sourceStamp.rectTransform;
            var dstRt = cloneGo.GetComponent<RectTransform>();
            dstRt.SetParent(sourceStamp.transform.parent, false);
            dstRt.anchorMin = srcRt.anchorMin;
            dstRt.anchorMax = srcRt.anchorMax;
            dstRt.pivot = srcRt.pivot;
            dstRt.anchoredPosition = srcRt.anchoredPosition;
            dstRt.sizeDelta = srcRt.sizeDelta;
            dstRt.localRotation = srcRt.localRotation;
            dstRt.localScale = GetOrSaveLocalScale(sourceStamp.transform);
            dstRt.SetSiblingIndex(sourceStamp.transform.GetSiblingIndex());

            var img = cloneGo.GetComponent<UnityEngine.UI.Image>();
            img.sprite = sourceStamp.sprite;
            img.overrideSprite = finishSprite;
            stampAfterimage = img;
            img.type = sourceStamp.type;
            img.preserveAspect = sourceStamp.preserveAspect;
            img.material = sourceStamp.material;
            img.raycastTarget = false;
            img.color = new Color(1f, 1f, 1f, 0f);

            runtimeObjects.Add(cloneGo);
            return img;
        }

        private void ResetSceneEndVisuals(GameObject root)
        {
            if (root == null) return;

            var dimTransform = root.transform.Find("Image");
            if (dimTransform != null)
            {
                var dimImg = dimTransform.GetComponent<UnityEngine.UI.Image>();
                SetImageAlpha(dimImg, DimBaseRgb, 0f);
            }

            var texts = root.GetComponentsInChildren<Text>(true);
            for (var i = 0; i < texts.Length; i++)
            {
                var txt = texts[i];
                if (txt == null) continue;
                SetGraphicAlpha(txt, 1f);
                if (savedAnchoredPositions.TryGetValue(txt.rectTransform, out var savedPos))
                {
                    txt.rectTransform.anchoredPosition = savedPos;
                }
            }

            var stampTransform = root.transform.Find("FinishImage");
            if (stampTransform != null)
            {
                if (savedLocalScales.TryGetValue(stampTransform, out var savedScale))
                {
                    stampTransform.localScale = savedScale;
                }
                var stampImg = stampTransform.GetComponent<UnityEngine.UI.Image>();
                SetGraphicAlpha(stampImg, 1f);
            }
        }

        private Vector2 GetOrSaveAnchoredPosition(RectTransform rt)
        {
            if (savedAnchoredPositions.TryGetValue(rt, out var saved))
            {
                return saved;
            }

            saved = rt.anchoredPosition;
            savedAnchoredPositions[rt] = saved;
            return saved;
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

        private static void ExtractFinishTextAndOutsideCommand(string endCommand, out string finishTitle, out string outsideCommand)
        {
            var firstTick = endCommand.IndexOf('`');
            if (firstTick < 0)
            {
                finishTitle = string.Empty;
                outsideCommand = endCommand;
                return;
            }

            var secondTick = endCommand.IndexOf('`', firstTick + 1);
            if (secondTick > firstTick)
            {
                finishTitle = endCommand.Substring(firstTick + 1, secondTick - firstTick - 1);
                outsideCommand = endCommand.Remove(firstTick, secondTick - firstTick + 1);
            }
            else
            {
                finishTitle = endCommand.Substring(firstTick + 1);
                outsideCommand = endCommand.Substring(0, firstTick);
            }
        }
    }
}

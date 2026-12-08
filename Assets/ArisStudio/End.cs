using System;
using System.Collections;
using System.Collections.Generic;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class End : MonoBehaviour
    {
        private const string StampSfxFileName = "UI_Stamp_ST_01.wav";
        private const float StampSfxDelaySeconds = 1.817f; // Exact impact frame when stamp hits 0.9x (1.000s End + 0.817s)
        private const float EndingBgmFadeDurationSeconds = 1.2f;

        // Official UIScenarioEnding sequential timings (TIMING_SELECTION_ENDING_BGM_AUDIT.md)
        private const float FrontUiFadeDuration = 0.50f;
        private const float ToBeContinuedTotalDuration = 2.50f;
        private const float FinishTotalDuration = 5.80f;

        // Official ToBeContinued text right slide-in scaled 1440p -> 1080p (0.75x):
        // 2404 -> 1321.576 @ 0.4833s -> 1270 @ 0.650s  =>  +850.5px -> +38.68px -> 0px
        private const float ContinueSlideStartOffsetX = 850.5f;
        private const float ContinueSlideMidOffsetX = 38.68f;
        private const float BarMidCloseRatio = 0.9446f; // (1410 - 78.105) / 1410
        private const float DimTargetAlpha = 0.90f;
        private const float BorderInsetPx = 28f;
        private const float BorderThicknessPx = 2f;
        private const float FrameBlackOverscanPx = 16f;
        private const string FrameBlackResourceName = "Scenario_Frame_Black";

        private static readonly Color DimBaseRgb = new Color(27f / 255f, 29f / 255f, 31f / 255f, 1f); // #1B1D1F

        public GameObject endFinish, endContinue;
        public Text endText;

        private SoundFactory soundFactory;
        private ScreenFilterEffect screenFilterEffect;
        private Coroutine endingCoroutine;
        private bool endingActivatedBgBlur;

        private readonly List<GameObject> runtimeObjects = new List<GameObject>();
        private readonly List<CanvasGroup> fadedForegroundGroups = new List<CanvasGroup>();
        private readonly Dictionary<RectTransform, Vector2> savedAnchoredPositions = new Dictionary<RectTransform, Vector2>();
        private readonly Dictionary<Transform, Vector3> savedLocalScales = new Dictionary<Transform, Vector3>();
        private Sprite frameBlackSprite;

        public void Configure(SoundFactory sf)
        {
            soundFactory = sf;
        }

        public void Initialize()
        {
            Clear();
        }

        public void EndCommand(string endCommand)
        {
            if (string.IsNullOrWhiteSpace(endCommand)) return;

            ExtractFinishTextAndOutsideCommand(endCommand, out var finishTitle, out var outsideCommand);
            var tokens = outsideCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var keepBgm = false;
            var mute = false;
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
            }

            switch (tokens[1].ToLowerInvariant())
            {
                case "finish":
                    Clear();
                    if (endText != null) endText.text = finishTitle;

                    soundFactory?.StopVoice();
                    if (!keepBgm)
                    {
                        soundFactory?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
                    }

                    if (isActiveAndEnabled)
                    {
                        endingCoroutine = StartCoroutine(PlayFinishSequence(finishTitle, mute));
                    }
                    else if (endFinish != null)
                    {
                        DisableAnimators(endFinish);
                        endFinish.SetActive(true);
                    }
                    break;

                case "continue":
                    Clear();

                    soundFactory?.StopVoice();
                    if (!keepBgm)
                    {
                        soundFactory?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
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

            if (endingActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, 0f);
                endingActivatedBgBlur = false;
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

            ResetSceneEndVisuals(endContinue);
            ResetSceneEndVisuals(endFinish);

            if (endContinue != null) endContinue.SetActive(false);
            if (endFinish != null) endFinish.SetActive(false);

            RestoreForegroundUi();
        }

        private void OnDestroy()
        {
            if (endingActivatedBgBlur)
            {
                ResolveScreenFilterEffect()?.SetBgBlur(0f, 0f);
                endingActivatedBgBlur = false;
            }

            if (frameBlackSprite != null)
            {
                Destroy(frameBlackSprite);
                frameBlackSprite = null;
            }
        }

        private IEnumerator PlayContinueSequence()
        {
            yield return FadeForegroundUiRoutine();

            if (endContinue == null)
            {
                endingCoroutine = null;
                yield break;
            }

            DisableAnimators(endContinue);
            endContinue.SetActive(true);

            var dimImage = ResolveOrCreateDimImage(endContinue);
            if (dimImage != null) dimImage.gameObject.SetActive(true);
            var continueText = endContinue.GetComponentInChildren<Text>(true);
            if (continueText != null) continueText.gameObject.SetActive(true);
            var textRect = continueText != null ? continueText.rectTransform : null;
            var baseTextPos = textRect != null ? GetOrSaveAnchoredPosition(textRect) : Vector2.zero;

            var frameGroup = CreateBorderFrame(endContinue.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
            CreateBlackBars(endContinue.transform, out var bgTop, out var bgBottom);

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

                // Border fade 0 -> 0.80 (0.333..0.650s), hold (0.650..1.483s), fade out (1.483..1.733s)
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
                    else if (elapsed < 1.483f)
                    {
                        frameAlpha = 0.80f;
                    }
                    else if (elapsed < 1.733f)
                    {
                        frameAlpha = Mathf.Lerp(0.80f, 0f, (elapsed - 1.483f) / 0.250f);
                    }
                    else
                    {
                        frameAlpha = 0f;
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
                elapsed += Time.deltaTime;
            }

            SetImageAlpha(dimImage, DimBaseRgb, DimTargetAlpha);
            SetGraphicAlpha(continueText, 0f);
            if (frameGroup != null) frameGroup.alpha = 0f;
            if (textRect != null) textRect.anchoredPosition = baseTextPos;
            ApplyBlackBars(bgTop, bgBottom, 1f);
            endingCoroutine = null;
        }

        private IEnumerator PlayFinishSequence(string finishTitle, bool mute)
        {
            yield return FadeForegroundUiRoutine();

            if (endFinish == null)
            {
                endingCoroutine = null;
                yield break;
            }

            DisableAnimators(endFinish);
            if (endText != null) endText.text = finishTitle;
            endFinish.SetActive(true);

            var dimImage = ResolveOrCreateDimImage(endFinish);
            if (dimImage != null) dimImage.gameObject.SetActive(true);
            var titleText = endText != null ? endText : endFinish.GetComponentInChildren<Text>(true);
            if (titleText != null) titleText.gameObject.SetActive(true);
            var stampTransform = endFinish.transform.Find("FinishImage");
            var stampImage = stampTransform != null ? stampTransform.GetComponent<UnityEngine.UI.Image>() : null;
            if (stampImage != null) stampImage.gameObject.SetActive(true);
            var baseStampScale = stampImage != null ? GetOrSaveLocalScale(stampImage.transform) : Vector3.one;

            var frameGroup = CreateBorderFrame(endFinish.transform, dimImage != null ? dimImage.transform.GetSiblingIndex() + 1 : 0);
            var afterimage = CreateStampAfterimage(stampImage);
            CreateBlackBars(endFinish.transform, out var bgTop, out var bgBottom);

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

            var blurTriggered = false;
            var blurClearedAtBlack = false;
            var stampSfxPlayed = false;
            var elapsed = 0f;
            while (elapsed < FinishTotalDuration)
            {
                // 0.083..0.500s: blur + dark Dim fade 0 -> 0.90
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

                // Subtle frame 0.167..0.500s: 0 -> 0.40, hold, fade out 4.900..5.300s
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
                    else if (elapsed < 4.900f)
                    {
                        frameAlpha = 0.40f;
                    }
                    else if (elapsed < 5.300f)
                    {
                        frameAlpha = Mathf.Lerp(0.40f, 0f, (elapsed - 4.900f) / (5.300f - 4.900f));
                    }
                    else
                    {
                        frameAlpha = 0f;
                    }
                    frameGroup.alpha = frameAlpha;
                }

                // 0.500..0.667s: title fade in; 0.667..4.900s hold (incl. 0.667..1.000s breathing + 1.900..4.900s stamp hold); 4.900..5.300s fade out
                float titleAlpha;
                if (elapsed < 0.500f)
                {
                    titleAlpha = 0f;
                }
                else if (elapsed < 0.667f)
                {
                    titleAlpha = Mathf.Lerp(0f, 1f, (elapsed - 0.500f) / (0.667f - 0.500f));
                }
                else if (elapsed < 4.900f)
                {
                    titleAlpha = 1f;
                }
                else if (elapsed < 5.300f)
                {
                    titleAlpha = Mathf.Lerp(1f, 0f, (elapsed - 4.900f) / (5.300f - 4.900f));
                }
                else
                {
                    titleAlpha = 0f;
                }
                SetGraphicAlpha(titleText, titleAlpha);

                // 1.483..1.900s: stamp slam (2.5x -> 0.9x @ 1.817s -> 1.0x @ 1.900s), 1.900..4.900s (3.00s) hold, 4.900..5.300s fade out
                if (stampImage != null)
                {
                    float stampScale;
                    if (elapsed < 1.633f)
                    {
                        stampScale = 2.5f;
                    }
                    else if (elapsed < 1.817f)
                    {
                        stampScale = Mathf.Lerp(2.5f, 0.9f, (elapsed - 1.633f) / (1.817f - 1.633f));
                    }
                    else if (elapsed < 1.900f)
                    {
                        stampScale = Mathf.Lerp(0.9f, 1.0f, (elapsed - 1.817f) / (1.900f - 1.817f));
                    }
                    else
                    {
                        stampScale = 1.0f;
                    }
                    stampImage.transform.localScale = baseStampScale * stampScale;

                    float stampAlpha;
                    if (elapsed < 1.550f)
                    {
                        stampAlpha = 0f;
                    }
                    else if (elapsed < 1.817f)
                    {
                        stampAlpha = Mathf.Lerp(0f, 1f, (elapsed - 1.550f) / (1.817f - 1.550f));
                    }
                    else if (elapsed < 4.900f)
                    {
                        stampAlpha = 1f;
                    }
                    else if (elapsed < 5.300f)
                    {
                        stampAlpha = Mathf.Lerp(1f, 0f, (elapsed - 4.900f) / (5.300f - 4.900f));
                    }
                    else
                    {
                        stampAlpha = 0f;
                    }
                    SetGraphicAlpha(stampImage, stampAlpha);
                }

                // Soft stamp afterimage clone (1.483..1.900s): pre-impact ghost + brief expanding fade on impact
                if (afterimage != null)
                {
                    float afterScale;
                    float afterAlpha;
                    if (elapsed < 1.483f || elapsed >= 1.900f)
                    {
                        afterScale = 1.25f;
                        afterAlpha = 0f;
                    }
                    else if (elapsed < 1.650f)
                    {
                        var u = (elapsed - 1.483f) / (1.650f - 1.483f);
                        afterScale = Mathf.Lerp(2.7f, 2.367f, u);
                        afterAlpha = Mathf.Lerp(0.02f, 0.30f, u);
                    }
                    else if (elapsed < 1.733f)
                    {
                        var u = (elapsed - 1.650f) / (1.733f - 1.650f);
                        afterScale = Mathf.Lerp(2.367f, 2.2f, u);
                        afterAlpha = Mathf.Lerp(0.30f, 0.20f, u);
                    }
                    else if (elapsed < 1.817f)
                    {
                        var u = (elapsed - 1.733f) / (1.817f - 1.733f);
                        afterScale = Mathf.Lerp(2.2f, 1.1f, u);
                        afterAlpha = Mathf.Lerp(0.20f, 0.24f, u);
                    }
                    else
                    {
                        var u = (elapsed - 1.817f) / (1.900f - 1.817f);
                        afterScale = Mathf.Lerp(1.1f, 1.28f, u);
                        afterAlpha = Mathf.Lerp(0.24f, 0f, u);
                    }

                    afterimage.transform.localScale = baseStampScale * afterScale;
                    SetGraphicAlpha(afterimage, afterAlpha);
                }

                // 1.817s: trigger stamp SFX at exact 0.9x impact frame
                if (!mute && !stampSfxPlayed && elapsed >= StampSfxDelaySeconds)
                {
                    stampSfxPlayed = true;
                    soundFactory?.PlayOneShotSeFromData(StampSfxFileName, 1f);
                }

                // 4.967..5.300s: top & bottom black bars close completely; 5.300..5.800s: 0.50s pure black hold
                float barClose;
                if (elapsed < 4.967f)
                {
                    barClose = 0f;
                }
                else if (elapsed < 5.217f)
                {
                    barClose = Mathf.Lerp(0f, BarMidCloseRatio, (elapsed - 4.967f) / 0.250f);
                }
                else if (elapsed < 5.300f)
                {
                    barClose = Mathf.Lerp(BarMidCloseRatio, 1f, (elapsed - 5.217f) / (5.300f - 5.217f));
                }
                else
                {
                    barClose = 1f;
                }
                ApplyBlackBars(bgTop, bgBottom, barClose);

                if (!blurClearedAtBlack && elapsed >= 5.300f && endingActivatedBgBlur)
                {
                    blurClearedAtBlack = true;
                    ResolveScreenFilterEffect()?.SetBgBlur(0f, 0f);
                    endingActivatedBgBlur = false;
                }

                yield return null;
                elapsed += Time.deltaTime;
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
            endingCoroutine = null;
        }

        private IEnumerator FadeForegroundUiRoutine()
        {
            var targets = new List<KeyValuePair<CanvasGroup, float>>();
            var seen = new HashSet<CanvasGroup>();

            var frontSide = ResolveFrontSideRoot();
            CollectForegroundTarget(ResolveForegroundObject<TextArea>(frontSide, "TextArea"), seen, targets);
            CollectForegroundTarget(ResolveForegroundObject<SelectButton>(frontSide, "SelectButton"), seen, targets);
            CollectForegroundTarget(frontSide != null ? frontSide.Find("Menu")?.gameObject : null, seen, targets);
            CollectForegroundTarget(ResolveForegroundObject<Label>(frontSide, "Label"), seen, targets);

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
                elapsed += Time.deltaTime;
            }

            for (var i = 0; i < targets.Count; i++)
            {
                if (targets[i].Key != null)
                {
                    targets[i].Key.alpha = 0f;
                }
            }
        }

        private static GameObject ResolveForegroundObject<T>(Transform frontSide, string childName) where T : Component
        {
            var found = FindObjectOfType<T>(true);
            if (found != null)
            {
                return found.gameObject;
            }

            if (frontSide != null)
            {
                var child = frontSide.Find(childName);
                if (child != null)
                {
                    return child.gameObject;
                }
            }

            return null;
        }

        private void CollectForegroundTarget(GameObject go, HashSet<CanvasGroup> seen, List<KeyValuePair<CanvasGroup, float>> targets)
        {
            if (go == null || !go.activeInHierarchy) return;
            var cg = go.GetComponent<CanvasGroup>() ?? go.AddComponent<CanvasGroup>();
            if (!seen.Add(cg)) return;

            targets.Add(new KeyValuePair<CanvasGroup, float>(cg, cg.alpha));
            if (!fadedForegroundGroups.Contains(cg))
            {
                fadedForegroundGroups.Add(cg);
            }
        }

        private void RestoreForegroundUi()
        {
            for (var i = 0; i < fadedForegroundGroups.Count; i++)
            {
                if (fadedForegroundGroups[i] != null)
                {
                    fadedForegroundGroups[i].alpha = 1f;
                }
            }
            fadedForegroundGroups.Clear();
        }

        private Transform ResolveFrontSideRoot()
        {
            if (endFinish != null && endFinish.transform.parent != null && endFinish.transform.parent.parent != null)
            {
                return endFinish.transform.parent.parent;
            }

            if (endContinue != null && endContinue.transform.parent != null && endContinue.transform.parent.parent != null)
            {
                return endContinue.transform.parent.parent;
            }

            var frontGo = GameObject.Find("FrontSide");
            return frontGo != null ? frontGo.transform : null;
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

            filter.SetBgBlur(1.0f, duration);
            endingActivatedBgBlur = true;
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
            if (vignetteSprite != null)
            {
                var vignetteGo = new GameObject("ScenarioFrameBlack", typeof(RectTransform), typeof(UnityEngine.UI.Image));
                vignetteGo.layer = parent.gameObject.layer;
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
                // Fallback border only when Scenario_Frame_Black is unavailable in Resources.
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

            runtimeObjects.Add(frameGo);
            return cg;
        }

        private Sprite GetOrCreateFrameBlackSprite()
        {
            if (frameBlackSprite != null) return frameBlackSprite;

            var tex = Resources.Load<Texture2D>(FrameBlackResourceName);
            if (tex == null) return null;

            frameBlackSprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f);
            return frameBlackSprite;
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

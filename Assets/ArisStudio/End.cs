using System;
using System.Collections;
using System.Collections.Generic;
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
        private const float OfficialFinishTotalDuration = (40 + 180) / 60f;
        private const float ExtendedFinishTotalDuration = (60 + 180 + 108) / 60f;
        private const int OfficialEndTextFontSize = 90;

        private static readonly Color DimBaseRgb = new Color(27f / 255f, 29f / 255f, 31f / 255f, 1f); // #1B1D1F
        private static readonly Color OfficialEndTextShadowColor = new Color(0f, 0f, 0f, 0.80f);
        private static readonly Vector2 OfficialEndTextShadowDistance = new Vector2(5f, -5f);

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
            var tokens = outsideCommand.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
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
                        endingCoroutine = StartCoroutine(PlayEndingSequence(true, mute, useExtended));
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
                        endingCoroutine = StartCoroutine(PlayEndingSequence(false));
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

            ReleaseEndingCapture();

            stampAfterimage = null;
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
            ReleaseEndingCapture();
            if (endingDim != null) Destroy(endingDim);
            if (endingFrame != null) Destroy(endingFrame);
            if (endingGlyph != null) Destroy(endingGlyph);
            if (stampMaterial != null) Destroy(stampMaterial);
            if (echoMaterial != null) Destroy(echoMaterial);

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

        // UIAni_Scenario_ToBeContinued. Original 60 Hz keys and slopes per second.
        private static class ContinueClip
        {
            internal static readonly AnimationCurve Dim = Banner.Curve((0, .002f, 0f), (20, .90196079f, 0f));
            internal static readonly AnimationCurve Frame = Banner.Curve((20, .002f, 0f), (39, .8f, 0f), (89, .8f, 0f));
            internal static readonly AnimationCurve Text = Banner.Curve((20, .002f, 0f), (29, 1f, 0f), (89, 1f, 0f), (104, .00392156886f, 0f));
            internal static readonly AnimationCurve X = Banner.Curve((20, 2404f, 0f), (29, 1321.5760498f, -651.48712158f), (39, 1270f, 0f), (89, 1270f, 0f));
            internal static readonly AnimationCurve Top = Banner.Curve((114, 3104f, 0f), (129, 78.10473633f, -525.36425781f), (150, -.7f, 0f));
            internal static readonly AnimationCurve Bottom = Banner.Curve((114, -1410f, 0f), (129, -78.10473633f, 525.36407471f), (150, .7f, 0f));
        }

        // UIAni_Scenario_End then UIAni_Scenario_Stamp. Keys use local
        // 60 Hz frames, slopes are per second. Frame is held during Stamp.
        private static class FinishClip
        {
            internal static readonly AnimationCurve Dim = Banner.Curve((5, .02f, 0f), (25, .8f, .959999323f), (30, .9f, 0f));
            internal static readonly AnimationCurve Frame = Banner.Curve((10, .02f, 0f), (30, .4f, 0f));
            internal static readonly AnimationCurve Title = Banner.Curve((30, .02f, 0f), (40, 1f, 0f));
            internal static readonly AnimationCurve Scale = Banner.Curve((38, 2.5f, 0f), (49, .9f, 0f), (54, 1f, 0f));
            internal static readonly AnimationCurve Stamp = Banner.Curve((33, .02f, 0f), (49, 1f, 0f));
            internal static readonly AnimationCurve EchoScale = Banner.Curve((29, 2.7f, 0f), (44, 2.2f, -4.799999714f), (49, 1.1f, 0f));
            internal static readonly AnimationCurve Echo = Banner.Curve((29, .02f, 0f), (39, .3f, 0f), (44, .2f, 0f));
            internal static readonly AnimationCurve Fade = Banner.Curve((126, 1f, 0f), (150, .02f, 0f));
            internal static readonly AnimationCurve Shutter = Banner.Curve((130, 1410f, 0f), (145, 78.10473633f, -945.65570068f), (150, -.7f, 0f), (180, -.7f, 0f));
        }

        private static void DrawStamp(UnityEngine.UI.Image image, float fit, float scale, float alpha)
        {
            if (image == null) return;
            var rect = image.rectTransform;
            rect.anchoredPosition = new Vector2(1200f - 1480f, 720f - 442.00003f) * fit;
            rect.localScale = Vector3.one * (fit * scale);
            SetGraphicAlpha(image, alpha);
        }

        private Material endingDim, endingFrame, endingGlyph, stampMaterial, echoMaterial;
        private bool japaneseTitle, roundedTitle = true;
        private bool endingCaptured;
        private bool useContinueReference = true;
        private static readonly Color EndingTint = new Color(.1047080755f, .1154681295f, .1226415038f);

        private void ReleaseEndingCapture()
        {
            if (!endingCaptured) return;
            if (screenFilterEffect != null) screenFilterEffect.SetTitleBlur(false);
            endingCaptured = false;
        }

        private IEnumerator PlayEndingSequence(bool finish, bool mute = false, bool extended = false)
        {
            var overlay = finish ? endFinish : endContinue;
            RectTransform top = null, bottom = null;
            void Close()
            {
                if (overlay != null)
                {
                    DisableAnimators(overlay);
                    overlay.SetActive(true);
                    if (top == null) CreateBlackBars(overlay.transform, out top, out bottom);
                    ApplyBlackBars(top, bottom, 1f);
                }
                ReleaseEndingCapture();
            }
            snapToEndAction = () => { SnapForegroundUiHiddenImmediate(); Close(); };

            // One clock across both phases, including fractional ticks at odd export rates.
            var elapsed = 0.0;
            var targets = BeginForegroundFade();
            while (elapsed + 1e-6 < FrontUiFadeDuration)
            {
                FadeForeground(targets, (float)elapsed);
                yield return null;
                elapsed += GetDeltaTime();
            }
            FinishForegroundFade(targets);
            elapsed -= FrontUiFadeDuration;
            if (overlay == null)
            {
                endingCoroutine = null;
                snapToEndAction = null;
                yield break;
            }

            DisableAnimators(overlay);
            overlay.SetActive(true);
            var root = (RectTransform)overlay.transform;
            var dim = ResolveOrCreateDimImage(overlay);
            var label = finish ? ResolveFinishText() : ResolveContinueText();
            var shader = Resources.Load<Shader>("DialogueGradient");
            if (endingDim == null && shader != null)
            {
                endingDim = new Material(shader);
                endingFrame = new Material(shader);
                endingFrame.SetFloat("_TextureRGB", 1f);
                endingGlyph = new Material(shader);
                endingGlyph.SetFloat("_Glyph", 1f);
            }
            dim.material = endingDim;
            dim.gameObject.SetActive(true);
            var frame = CreateBorderFrame(root, dim.transform.GetSiblingIndex() + 1);
            UnityEngine.UI.Image stamp = null;
            if (finish)
            {
                var node = root.Find("FinishImage");
                if (node != null && node.TryGetComponent(out stamp))
                {
                    stamp.gameObject.SetActive(true);
                    stamp.rectTransform.sizeDelta = new Vector2(254, 252);
                    stamp.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 15f);
                    // Separate GrabPass materials keep the two overlapping images independent.
                    if (stampMaterial == null && endingFrame != null)
                    {
                        stampMaterial = new Material(endingFrame);
                        echoMaterial = new Material(endingFrame);
                    }
                    stamp.material = stampMaterial;
                    stampAfterimage = CreateStampAfterimage(stamp);
                    stampAfterimage.material = echoMaterial;
                }
            }

            var labelScale = 1f;
            var lineAdvance = (float)OfficialEndTextFontSize;
            Text[] rows = null;
            float[] rowOffsets = null;
            var bearing = Vector2.zero;
            if (label != null)
            {
                label.gameObject.SetActive(true);
                label.transform.SetAsLastSibling();
                var face = (finish ? japaneseTitle : useContinueReference) ? RuntimeFontResolver.JapaneseBold : null;
                var rounded = finish && roundedTitle && label.font == RuntimeFontResolver.DefaultBold;
                var explicitSize = label.text.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) >= 0;
                if (face != null || rounded)
                {
                    lineAdvance *= .95f;
                    if (!explicitSize) labelScale = .95f;
                    bearing = rounded ? new Vector2(0, 8f) : new Vector2(3f, 4f);
                }
                if (face != null) TextArea.ApplyFont(label, face, FontStyle.Normal);
                label.material = endingGlyph;
                label.fontSize = explicitSize && (face != null || rounded) ? Mathf.RoundToInt(.95f * OfficialEndTextFontSize) : OfficialEndTextFontSize;
                label.alignment = TextAnchor.MiddleRight;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                if (label.TryGetComponent<ContentSizeFitter>(out var fitter)) fitter.enabled = false;
                label.rectTransform.sizeDelta = new Vector2(870f, OfficialEndTextFontSize);
                // ResizeFreely with BottomRight pivot grows upwards. Separate
                // meshes reset the negative tracking at every explicit break.
                if (finish && label.text.Contains("\n"))
                {
                    var lines = PreparsedRichText.SplitRows(label.text);
                    rows = new Text[lines.Length - 1];
                    rowOffsets = new float[rows.Length];
                    label.text = lines[lines.Length - 1];
                    var previousHeight = EndingRowHeight(label.text, lineAdvance);
                    var offset = 0f;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var row = Instantiate(label, label.transform.parent, false);
                        runtimeObjects.Add(row.gameObject);
                        row.text = lines[rows.Length - 1 - i];
                        // Explicitly enlarged rows need space on both sides of their centre.
                        var height = EndingRowHeight(row.text, lineAdvance);
                        offset += (previousHeight + height) * .5f;
                        rowOffsets[i] = offset;
                        previousHeight = height;
                        var tracking = row.GetComponent<TitleTracking>();
                        tracking.Spacing = -2f;
                        tracking.Alignment = 1f;
                        rows[i] = row;
                    }
                }
            }

            CreateBlackBars(root, out top, out bottom);
            top.anchorMin = new Vector2(0, .5f);
            top.anchorMax = Vector2.one;
            bottom.anchorMin = Vector2.zero;
            bottom.anchorMax = new Vector2(1, .5f);
            var filter = ResolveScreenFilterEffect();
            var stampStart = extended ? 60 : 40;
            var soundPlayed = false;
            var duration = LastTriggeredTotalDurationSeconds - FrontUiFadeDuration;
            while (elapsed + 1e-6 < duration)
            {
                var f = (float)(elapsed * 60);
                // Preserve both extended holds without slowing the impact or the exit.
                var local = f - stampStart;
                // Hold after the F55 sound event, never between impact and sound.
                if (extended && local > 55) local = Mathf.Max(55, local - 108);
                var t = f / 60f;
                var s = local / 60f;
                var fit = Mathf.Min(root.rect.width / 2960f, root.rect.height / 1440f);
                var blur = finish ? f >= 5 && local < 150 : f >= 20;
                if (blur && !endingCaptured && filter != null)
                {
                    filter.SetTitleBlur(true);
                    endingCaptured = true;
                }
                if (!blur) ReleaseEndingCapture();

                var darkness = finish ? (f < 5 ? 0f : FinishClip.Dim.Evaluate(t)) : ContinueClip.Dim.Evaluate(t);
                if (!finish && blur)
                {
                    // Only Continue captures an already darkened frame.
                    var a = Mathf.GammaToLinearSpace(darkness);
                    darkness = Mathf.LinearToGammaSpace(1f - (1f - a) * (1f - a));
                }
                SetImageAlpha(dim, EndingTint, darkness);
                if (endingDim != null) endingDim.SetFloat("_VertexAlpha", darkness);
                frame.alpha = finish ? FinishClip.Frame.Evaluate(t) : ContinueClip.Frame.Evaluate(t);
                ((RectTransform)frame.transform).sizeDelta = new Vector2(0, 220f * fit);
                if (label != null)
                {
                    var rt = label.rectTransform;
                    rt.localScale = Vector3.one * (labelScale * fit);
                    var anchor = finish ? new Vector2(1000.00006f, -494.00003f)
                        : new Vector2(ContinueClip.X.Evaluate(t), -530f);
                    rt.anchoredPosition = (new Vector2(-1480, 720) + anchor + bearing) * fit;
                    var alpha = finish
                        ? (f < 30 ? 0f : FinishClip.Title.Evaluate(t) * FinishClip.Fade.Evaluate(s))
                        : ContinueClip.Text.Evaluate(t);
                    SetGraphicAlpha(label, alpha);
                    if (rows != null)
                    {
                        for (int i = 0; i < rows.Length; i++)
                        {
                            var row = rows[i];
                            row.rectTransform.localScale = rt.localScale;
                            row.rectTransform.anchoredPosition = rt.anchoredPosition + Vector2.up * (rowOffsets[i] * fit);
                            SetGraphicAlpha(row, alpha);
                        }
                    }
                }
                if (finish)
                {
                    DrawStamp(stamp, fit, FinishClip.Scale.Evaluate(s),
                        local < 0 ? 0f : FinishClip.Stamp.Evaluate(s) * FinishClip.Fade.Evaluate(s));
                    DrawStamp(stampAfterimage, fit, FinishClip.EchoScale.Evaluate(s),
                        local >= 29 && local < 49 ? FinishClip.Echo.Evaluate(s) : 0f);
                    if (!mute && !soundPlayed && local >= 55)
                    {
                        soundPlayed = true;
                        ResolveSoundFactory()?.PlayOneShotSeFromData(StampSfxFileName, .9f);
                    }
                }
                var upper = finish ? FinishClip.Shutter.Evaluate(s) : ContinueClip.Top.Evaluate(t);
                var lower = finish ? -upper : ContinueClip.Bottom.Evaluate(t);
                top.offsetMin = Vector2.up * (upper * fit);
                bottom.offsetMax = Vector2.up * (lower * fit);
                yield return null;
                elapsed += GetDeltaTime();
            }
            Close();
            snapToEndAction = null;
            endingCoroutine = null;
        }

        private List<KeyValuePair<CanvasGroup, float>> BeginForegroundFade()
        {
            var targets = CollectActiveForegroundTargets();
            for (var i = 0; i < targets.Count; i++)
            {
                var cg = targets[i].Key;
                if (cg != null)
                {
                    // Disable pointer hits immediately, then defer interactable to after the alpha fade.
                    cg.blocksRaycasts = false;
                }
            }

            return targets;
        }

        private static void FadeForeground(List<KeyValuePair<CanvasGroup, float>> targets, float elapsed)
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
        }

        private static void FinishForegroundFade(List<KeyValuePair<CanvasGroup, float>> targets)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                if (targets[i].Key != null)
                {
                    targets[i].Key.alpha = 0f;
                    targets[i].Key.interactable = false;
                    targets[i].Key.blocksRaycasts = false;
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

        private void RestoreForegroundUi()
        {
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
            // The English caption has its own JP bold face in both default languages.
            // Keep an explicit script font instead of replacing it at playback.
            roundedTitle = font == RuntimeFontResolver.Default;
            japaneseTitle = font == RuntimeFontResolver.JapaneseRegular;
            useContinueReference = roundedTitle || japaneseTitle;
            TextArea.ApplyFont(ResolveContinueText(), font, FontStyle.Bold);
            TextArea.ApplyFont(ResolveFinishText(), font, FontStyle.Bold);
        }

        private void ApplyOfficialEndTextStyles()
        {
            foreach (var label in new[] { ResolveContinueText(), ResolveFinishText() })
            {
                if (label == null) continue;
                var tracking = label.gameObject.AddComponent<TitleTracking>();
                tracking.Spacing = -2f;
                tracking.Alignment = 1f;
                ApplyOfficialEndTextStyle(label);
            }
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

        private void ApplyFrameBlack(RectTransform frameRt, Sprite vignetteSprite)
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
                vignetteRt.offsetMin = vignetteRt.offsetMax = Vector2.zero;
                var img = vignetteGo.GetComponent<UnityEngine.UI.Image>();
                img.material = endingFrame;
                img.sprite = vignetteSprite;
                img.type = UnityEngine.UI.Image.Type.Simple;
                img.preserveAspect = false;
                img.color = Color.white;
                img.raycastTarget = false;
            }
        }

        private Sprite GetOrCreateFrameBlackSprite() => frameBlack.GetOrCreateSprite(ref frameBlackSprite);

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
            dstRt.SetSiblingIndex(sourceStamp.transform.GetSiblingIndex() + 1);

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

        private static float EndingRowHeight(string row, float height)
        {
            foreach (System.Text.RegularExpressions.Match tag in System.Text.RegularExpressions.Regex.Matches(
                row, @"<size=\s*([0-9]+)\s*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                if (int.TryParse(tag.Groups[1].Value, out var size)) height = Mathf.Max(height, size);
            return height;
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

using System;
using System.Collections;
using System.Collections.Generic;
using ArisStudio.Core;
using RichText;
using UnityEngine;
using UiAsset = ArisStudio.ScreenEffect.EffectPng.Asset;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ArisStudio
{
    public class SelectButton : MonoBehaviour
    {
        public MainControl mainControl;
        public AudioSource selectSound;

        [Header("B1")] public Button button1;
        public Text text1;

        [Header("B2")] public Button button21;
        public Text text21;
        public Button button22;
        public Text text22;

        [Header("B3")] public Button button31;
        public Text text31;
        public Button button32;
        public Text text32;
        public Button button33;
        public Text text33;

        private bool isSelecting;
        public bool IsSelecting => isSelecting;
        public int OptionCount => optionTargets.Count;
        public bool IsSenseiReplyOnly
        {
            get
            {
                if (optionTargets.Count == 0) return false;
                for (var i = 0; i < optionTargets.Count; i++)
                {
                    if (string.IsNullOrEmpty(optionTargets[i]) ||
                        !optionTargets[i].StartsWith("__sensei_", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                return true;
            }
        }
        private bool staticTextLayoutsConfigured;
        private GameObject autoTimerRoot;
        private UnityEngine.UI.Image autoTimerBgImage;
        private RectTransform autoTimerBgRect;
        private UnityEngine.UI.Image autoTimerFillImage;
        private Text autoTimerLabel;
        private Coroutine autoSelectCoroutine;
        private Coroutine appearAnimationCoroutine;
        private Coroutine selectAnimationCoroutine;
        private Font currentFont;
        private Sound.SoundFactory cachedSoundFactory;
        private RectTransform cachedParentCanvasRect;
        private bool parentCanvasRectSearched;
        private RectTransform panelRectTransform;
        private CanvasGroup panelCanvasGroup;
        private Vector2 panelBaseAnchoredPos;
        private bool hasPanelBasePos;
        private bool lastKnownAutoActive;
        private bool isForcedAutoSelect;
        private int forcedAutoSelectOptionIndex;

        public int ForcedAutoSelectOptionIndex => isForcedAutoSelect ? forcedAutoSelectOptionIndex : 0;


        private sealed class OptionRubyHost
        {
            public RectTransform Container;
            public readonly List<Text> Pool = new List<Text>();
            public Text TargetLabel;
            public PreparsedRichText Preparsed = PreparsedRichText.Empty;
        }

        private readonly Dictionary<Button, OptionRubyHost> optionRubyHosts = new Dictionary<Button, OptionRubyHost>();
        private readonly List<string> optionTargets = new List<string>();
        private readonly List<string> optionLabels = new List<string>();
        private readonly List<Button> activeButtons = new List<Button>();
        private readonly List<Vector3> activeBaseScales = new List<Vector3>();
        private readonly List<Button> dynamicButtons = new List<Button>();
        private readonly List<Text> dynamicTexts = new List<Text>();

        // Official Blue Archive client constants (1080p pixel-aligned UISelectionElement):
        // - ConstCommonExcel.SelectionWaitTime = 2000ms (2.0s)
        // - UIAni_Scale_Select = 0.25s (0.80 -> 0.962 @ 0.067s -> 1.00 @ 0.25s) + 0.06s stagger
        // - Selected feedback: TweenScale 0.35s Ease-Out (1.0 -> 1.12), TweenAlpha 0.55s exact 7-keyframe curve (from=1.0, to=0.0)
        // - InactiveAlpha = 0.70 -> quick fade out (0.15s)
        private const float WaitSelectTime = 2.0f;
        private const float AppearDuration = 0.25f;
        private const float AppearMidTime = 0.067f;
        private const float StaggerTweenDelay = 0.06f;
        private const float SelectScaleDuration = 0.35f;
        private const float SelectAlphaDuration = 0.55f;
        private const float UnselectedFadeDuration = 0.15f;
        private const float InactiveAlpha = 0.70f;
        private const float OfficialButtonSkewDegrees = 10f;
        private const float OfficialButtonWidth = 1539f;
        private const float OfficialButtonHeight = 123f;
        private const float OfficialButtonMinSideMargin = 64f;
        private const float OfficialButtonSpacing = 151.2f;
        private const float OfficialButtonCenterY = 95.25f;

        private const float DynamicDefaultSpacing = OfficialButtonSpacing;
        private const float DynamicMaxSpan = 720f;
        private const float DynamicCenterY = OfficialButtonCenterY;
        private const float TextHorizontalPadding = 48f;
        private const float TextVerticalPadding = 6f;
        private const float FallbackMaxTextWidth = 1443f;
        private const float FallbackMaxTextHeight = 106f;
        private const int BestFitMinSize = 28;
        private const int BestFitMaxSize = 51;
        private const int AutoTimerLabelFontSize = 34;
        private const string OfficialLeftAccentName = "OfficialLeftAccent";
        private const string OfficialRightAccentName = "OfficialRightAccent";
        private const string AutoTimerObjectName = "UIScenarioAutoTimer";
        private const string OptionRubyContainerName = "OptionRubyOverlayContainer";
        private static readonly Color OfficialButtonBaseColor = new Color(1f, 1f, 1f, 0.98f);
        private static readonly Color OfficialAccentColor = new Color(0.873f, 0.968f, 1f, 0.851f);
        private static readonly Color OfficialOptionTextColor = new Color(0.1608f, 0.2549f, 0.3529f, 1f);
        private static readonly Color OfficialAutoLabelColor = new Color(75f / 255f, 33f / 255f, 22f / 255f, 1f);
        private const float OfficialAccentWidth = 297.75f;
        private const float OfficialAccentHeight = 103.5f;
        private const float OfficialAccentSideInset = 6f;
        private const float OfficialAccentBottomInset = 15f;
        private const float OfficialAccentTopInset = 2f;
        private static readonly Vector2 AutoTimerSize = new Vector2(216f, 60f);
        private static readonly Vector2 AutoTimerRingOnlySize = new Vector2(56f, 56f);
        private static readonly Vector2 AutoTimerAnchoredPos = new Vector2(16f, -4f);
        private const float ButtonColorFadeDuration = 0.08f;
        private static readonly Color HoverHighlightColor = new Color(0.90f, 0.96f, 1.00f, 1f);
        private static readonly Color PressedHighlightColor = new Color(0.80f, 0.89f, 0.96f, 1f);

        private void Awake()
        {
            if (selectSound != null)
            {
                selectSound.playOnAwake = false;
                selectSound.Stop();
                selectSound.clip = null;
            }
            ConfigureStaticButtonTextLayouts();
            EnsurePanelComponents();
        }

        private void OnDisable()
        {
            HideAutoTimer();
            ResetPanelTransformAndAlpha();
        }

        private void OnTransformParentChanged()
        {
            cachedParentCanvasRect = null;
            parentCanvasRectSearched = false;
        }

        public void NotifyAutoStateChanged(bool isAutoActive, bool isAutoSelectAllowed)
        {
            lastKnownAutoActive = isAutoActive;

            if (!isSelecting || VideoExportController.IsActive || activeButtons.Count == 0)
            {
                return;
            }

            if (isForcedAutoSelect)
            {
                // Script-forced countdown (buttonS): never cancel on Auto toggle, only update AUTO badge visibility.
                if (autoSelectCoroutine != null)
                {
                    ApplyAutoTimerModeVisuals(isAutoActive);
                }
                return;
            }

            if (isAutoActive && isAutoSelectAllowed)
            {
                if (autoSelectCoroutine == null && isActiveAndEnabled)
                {
                    autoSelectCoroutine = StartCoroutine(WaitAndSelect(1, WaitSelectTime * activeButtons.Count, showAutoLabel: true));
                }
            }
            else
            {
                CancelAutoSelectCountdown();
            }
        }

        private void CancelAutoSelectCountdown()
        {
            if (autoSelectCoroutine != null)
            {
                StopCoroutine(autoSelectCoroutine);
                autoSelectCoroutine = null;
            }

            HideAutoTimer();
        }

        private Sound.SoundFactory ResolveSoundFactory()
        {
            if (cachedSoundFactory == null)
            {
                cachedSoundFactory = FindObjectOfType<Sound.SoundFactory>(true);
            }

            return cachedSoundFactory;
        }

        private void Update()
        {
            if (!isSelecting || VideoExportController.IsActive) return;
            if (mainControl != null && mainControl.ShouldBlockChoiceHotkeys) return;
            if (EventSystem.current != null &&
                EventSystem.current.currentSelectedGameObject != null &&
                EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null)
            {
                return;
            }

            var maxHotkeyCount = Mathf.Min(optionTargets.Count, 9);
            for (var i = 0; i < maxHotkeyCount; i++)
            {
                if (optionTargets[i] != string.Empty && Input.GetKeyDown(KeyCode.Alpha1 + i))
                {
                    Select(i + 1);
                    return;
                }
            }
        }

        public void Select(int i)
        {
            if (!VideoExportController.IsActive && mainControl != null && mainControl.ShouldBlockChoiceHotkeys) return;
            SelectInternal(i);
        }

        internal void SelectInternal(int i)
        {
            if (!isSelecting || i < 1 || i > optionTargets.Count) return;

            ClearChoiceEventSystemSelection();
            isSelecting = false;
            if (autoSelectCoroutine != null)
            {
                StopCoroutine(autoSelectCoroutine);
                autoSelectCoroutine = null;
            }
            HideAutoTimer();

            if (appearAnimationCoroutine != null)
            {
                StopCoroutine(appearAnimationCoroutine);
                appearAnimationCoroutine = null;
                ResetPanelTransformAndAlpha();
                for (var b = 0; b < activeButtons.Count; b++)
                {
                    var btn = activeButtons[b];
                    if (btn == null) continue;
                    var baseScale = b < activeBaseScales.Count ? activeBaseScales[b] : Vector3.one;
                    btn.transform.localScale = baseScale;
                }
            }

            if (selectAnimationCoroutine != null)
            {
                StopCoroutine(selectAnimationCoroutine);
                selectAnimationCoroutine = null;
            }

            ResolveSoundFactory()?.PlayUiClickSfx();

            SetActiveButtonsClickAnimating(true);
            selectAnimationCoroutine = StartCoroutine(SelectAndWait(i, mainControl.CurrentScenarioLineToken, GetOptionText(i - 1)));
        }

        private string GetOptionText(int index)
        {
            if (index >= 0 && index < optionLabels.Count && !string.IsNullOrEmpty(optionLabels[index]))
            {
                return optionLabels[index];
            }

            if (index >= 0 && index < activeButtons.Count && activeButtons[index] != null)
            {
                var label = activeButtons[index].GetComponentInChildren<Text>(true);
                if (label != null)
                {
                    return label.text;
                }
            }

            return string.Empty;
        }

        private IEnumerator WaitAndSelect(int i, float duration, bool showAutoLabel)
        {
            var targetIndex = i - 1;
            var targetButton = targetIndex >= 0 && targetIndex < activeButtons.Count ? activeButtons[targetIndex] : null;
            ShowAutoTimerOnButton(targetButton, showAutoLabel);

            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (!isSelecting)
                {
                    HideAutoTimer();
                    autoSelectCoroutine = null;
                    yield break;
                }

                if (autoTimerFillImage != null)
                {
                    autoTimerFillImage.fillAmount = Mathf.Clamp01(1f - elapsed / duration);
                }

                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
            }

            if (autoTimerFillImage != null)
            {
                autoTimerFillImage.fillAmount = 0f;
            }

            HideAutoTimer();
            autoSelectCoroutine = null;
            if (isSelecting)
            {
                SelectInternal(i);
            }
        }

        private IEnumerator PlayAppearAnimation()
        {
            EnsurePanelComponents();
            ResetPanelTransformAndAlpha();
            SetActiveButtonsClickAnimating(true);

            // Standard centered options use official UIAni_Scale_Select (0.25s: 0.80 -> 0.962 -> 1.00) + 0.06s stagger,
            // with full alpha (no spurious 0->1 fade) and no expand SFX.
            for (var i = 0; i < activeButtons.Count; i++)
            {
                var btn = activeButtons[i];
                if (btn == null) continue;

                var cg = btn.GetComponent<CanvasGroup>();
                if (cg != null)
                {
                    cg.alpha = 1f;
                }

                var baseScale = i < activeBaseScales.Count ? activeBaseScales[i] : Vector3.one;
                btn.transform.localScale = baseScale * 0.80f;
            }

            // Refresh option Ruby positions once the activated buttons are laid out.
            RefreshActiveOptionRubyOverlays();

            var maxDelay = activeButtons.Count > 1 ? (activeButtons.Count - 1) * StaggerTweenDelay : 0f;
            var totalDuration = maxDelay + AppearDuration;
            var elapsed = 0f;
            while (elapsed < totalDuration)
            {
                for (var i = 0; i < activeButtons.Count; i++)
                {
                    var btn = activeButtons[i];
                    if (btn == null) continue;

                    var baseScale = i < activeBaseScales.Count ? activeBaseScales[i] : Vector3.one;
                    var localElapsed = elapsed - i * StaggerTweenDelay;
                    if (localElapsed <= 0f)
                    {
                        btn.transform.localScale = baseScale * 0.80f;
                    }
                    else if (localElapsed < AppearDuration)
                    {
                        btn.transform.localScale = baseScale * EvaluateScaleSelectFactor(localElapsed);
                    }
                    else
                    {
                        btn.transform.localScale = baseScale;
                    }
                }

                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
            }

            RestoreActiveButtonsScaleAndAlpha();
            SetActiveButtonsClickAnimating(false);
            appearAnimationCoroutine = null;
        }

        private static float EvaluateScaleSelectFactor(float localElapsed)
        {
            if (localElapsed <= 0f)
            {
                return 0.80f;
            }

            if (localElapsed < AppearMidTime)
            {
                return Mathf.Lerp(0.80f, 0.962f, Mathf.Clamp01(localElapsed / AppearMidTime));
            }

            if (localElapsed < AppearDuration)
            {
                return Mathf.Lerp(0.962f, 1.00f, Mathf.Clamp01((localElapsed - AppearMidTime) / (AppearDuration - AppearMidTime)));
            }

            return 1.00f;
        }

        private void RestoreActiveButtonsScaleAndAlpha()
        {
            for (var i = 0; i < activeButtons.Count; i++)
            {
                var btn = activeButtons[i];
                if (btn == null) continue;
                var baseScale = i < activeBaseScales.Count ? activeBaseScales[i] : Vector3.one;
                btn.transform.localScale = baseScale;
                var cg = btn.GetComponent<CanvasGroup>();
                if (cg != null) cg.alpha = 1f;
            }
        }

        public void PlayExpandSfx()
        {
            ResolveSoundFactory()?.PlayUiExpandSfx();
        }

        private void EnsurePanelComponents()
        {
            if (panelRectTransform == null)
            {
                panelRectTransform = GetComponent<RectTransform>();
            }

            if (panelRectTransform != null && !hasPanelBasePos)
            {
                panelBaseAnchoredPos = panelRectTransform.anchoredPosition;
                hasPanelBasePos = true;
            }

            if (panelCanvasGroup == null)
            {
                panelCanvasGroup = GetComponent<CanvasGroup>() ?? gameObject.AddComponent<CanvasGroup>();
            }
        }

        private void ResetPanelTransformAndAlpha()
        {
            if (panelRectTransform != null && hasPanelBasePos)
            {
                panelRectTransform.anchoredPosition = panelBaseAnchoredPos;
            }

            if (panelCanvasGroup != null)
            {
                panelCanvasGroup.alpha = 1f;
            }
        }

        private static float EvaluateSelectedFlashAlpha(float elapsed)
        {
            var u = Mathf.Clamp01(elapsed / SelectAlphaDuration);
            var factor = ScenarioUiDataLibrary.SelectBlinkCurve.Evaluate(u);
            return Mathf.Lerp(1.0f, 0.0f, factor);
        }

        private IEnumerator SelectAndWait(int i, MainControl.ScenarioLineToken token, string choiceText)
        {
            var index = i - 1;
            var targetName = optionTargets[index];
            var clickedButton = index >= 0 && index < activeButtons.Count ? activeButtons[index] : null;
            var baseScale = index >= 0 && index < activeBaseScales.Count ? activeBaseScales[index] : Vector3.one;

            var unselectedGroups = new List<CanvasGroup>();
            for (var b = 0; b < activeButtons.Count; b++)
            {
                var btn = activeButtons[b];
                if (btn == null || b == index) continue;
                var cg = btn.GetComponent<CanvasGroup>() ?? btn.gameObject.AddComponent<CanvasGroup>();
                cg.alpha = InactiveAlpha;
                unselectedGroups.Add(cg);
            }

            if (clickedButton != null)
            {
                var canvasGroup = clickedButton.GetComponent<CanvasGroup>() ?? clickedButton.gameObject.AddComponent<CanvasGroup>();
                canvasGroup.alpha = 1f;

                var buttonTransform = clickedButton.transform;
                var expandScale = baseScale * 1.12f;

                var elapsed = 0f;
                while (elapsed < SelectAlphaDuration)
                {
                    var scaleT = Mathf.Clamp01(elapsed / SelectScaleDuration);
                    var scaleEaseOut = 1f - (1f - scaleT) * (1f - scaleT);
                    buttonTransform.localScale = Vector3.Lerp(baseScale, expandScale, scaleEaseOut);
                    canvasGroup.alpha = EvaluateSelectedFlashAlpha(elapsed);

                    var unT = Mathf.Clamp01(elapsed / UnselectedFadeDuration);
                    var unAlpha = InactiveAlpha * (1f - unT);
                    for (var u = 0; u < unselectedGroups.Count; u++)
                    {
                        unselectedGroups[u].alpha = unAlpha;
                    }

                    yield return null;
                    elapsed += VideoExportController.ScenarioRenderDelta;
                }

                buttonTransform.localScale = baseScale;
                canvasGroup.alpha = 1f;
            }

            for (var u = 0; u < unselectedGroups.Count; u++)
            {
                unselectedGroups[u].alpha = 1f;
            }

            ResetActiveButtonsInteractionState();
            selectAnimationCoroutine = null;
            mainControl.SetSelect(token, targetName, choiceText);
            Initialize();
        }

        public void SetFont(Font f)
        {
            if (f == null) return;

            currentFont = f;
            TextArea.ApplyFont(text1, f, FontStyle.Normal);
            TextArea.ApplyFont(text21, f, FontStyle.Normal);
            TextArea.ApplyFont(text22, f, FontStyle.Normal);
            TextArea.ApplyFont(text31, f, FontStyle.Normal);
            TextArea.ApplyFont(text32, f, FontStyle.Normal);
            TextArea.ApplyFont(text33, f, FontStyle.Normal);

            for (var i = 0; i < dynamicTexts.Count; i++)
            {
                if (dynamicTexts[i] != null)
                {
                    TextArea.ApplyFont(dynamicTexts[i], f, FontStyle.Normal);
                }
            }

            if (autoTimerLabel != null)
            {
                TextArea.ApplyFont(autoTimerLabel, f, FontStyle.BoldAndItalic);
            }

            foreach (var kv in optionRubyHosts)
            {
                var host = kv.Value;
                if (host?.TargetLabel != null && host.TargetLabel.gameObject.activeInHierarchy)
                    host.TargetLabel.text = TextArea.WrapCjkSpaces(host.TargetLabel, host.Preparsed.ProcessedText);
                var pool = host?.Pool;
                if (pool == null) continue;
                for (var i = 0; i < pool.Count; i++)
                {
                    if (pool[i] != null)
                    {
                        TextArea.ApplyFont(pool[i], f, FontStyle.Normal);
                    }
                }
            }
        }

        public void Initialize()
        {
            ConfigureStaticButtonTextLayouts();
            isSelecting = false;
            isForcedAutoSelect = false;
            forcedAutoSelectOptionIndex = 0;
            CancelAutoSelectCountdown();

            if (appearAnimationCoroutine != null)
            {
                StopCoroutine(appearAnimationCoroutine);
                appearAnimationCoroutine = null;
                ResetPanelTransformAndAlpha();
                for (var b = 0; b < activeButtons.Count; b++)
                {
                    var btn = activeButtons[b];
                    if (btn == null) continue;
                    var baseScale = b < activeBaseScales.Count ? activeBaseScales[b] : Vector3.one;
                    btn.transform.localScale = baseScale;
                }
            }

            if (selectAnimationCoroutine != null)
            {
                StopCoroutine(selectAnimationCoroutine);
                selectAnimationCoroutine = null;
            }

            ResetPanelTransformAndAlpha();
            ResetVisualButtons();
        }

        private void ResetVisualButtons()
        {
            optionTargets.Clear();
            optionLabels.Clear();
            activeButtons.Clear();
            activeBaseScales.Clear();

            ResetButtonVisualState(button1);
            ResetButtonVisualState(button21);
            ResetButtonVisualState(button22);
            ResetButtonVisualState(button31);
            ResetButtonVisualState(button32);
            ResetButtonVisualState(button33);

            for (var i = 0; i < dynamicButtons.Count; i++)
            {
                ResetButtonVisualState(dynamicButtons[i]);
            }
        }

        private void ResetButtonVisualState(Button btn)
        {
            if (btn == null) return;

            HideOptionRubyOverlays(btn);
            btn.gameObject.SetActive(false);
            var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>();
            if (hoverEffect != null)
            {
                hoverEffect.SetBaseScale(Vector3.one);
                hoverEffect.ResetInteractionState();
            }

            btn.transform.localScale = Vector3.one;
            var canvasGroup = btn.GetComponent<CanvasGroup>();
            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
            }
        }

        public bool SelectCommandWithSelect(int i, string selectCommand) => SelectCommandWithSelect(i, selectCommand, null);

        internal bool SelectCommandWithSelect(int i, string selectCommand, string[] fields)
        {
            var forcedCountdown = IsForcedScriptCountdownCommand(selectCommand);
            var showAutoLabel = forcedCountdown ? lastKnownAutoActive : true;
            if (!forcedCountdown)
            {
                lastKnownAutoActive = true;
            }

            return SelectCommandWithSelectInternal(i, selectCommand, forcedCountdown, showAutoLabel, fields);
        }

        public bool SelectCommandWithSelect(int i, string selectCommand, bool isAutoActive)
        {
            lastKnownAutoActive = isAutoActive;
            var forcedCountdown = IsForcedScriptCountdownCommand(selectCommand);
            return SelectCommandWithSelectInternal(i, selectCommand, forcedCountdown, showAutoLabel: isAutoActive);
        }

        private bool SelectCommandWithSelectInternal(int i, string selectCommand, bool forcedCountdown, bool showAutoLabel, string[] fields = null)
        {
            if (!SelectCommand(selectCommand, fields))
            {
                return false;
            }

            isForcedAutoSelect = forcedCountdown;
            forcedAutoSelectOptionIndex = (forcedCountdown && i >= 1 && i <= optionTargets.Count) ? i : 0;
            if (!VideoExportController.IsActive && i >= 1 && i <= optionTargets.Count && isActiveAndEnabled)
            {
                var duration = forcedCountdown ? WaitSelectTime : WaitSelectTime * activeButtons.Count;
                autoSelectCoroutine = StartCoroutine(WaitAndSelect(i, duration, showAutoLabel));
            }
            return true;
        }

        private static bool IsForcedScriptCountdownCommand(string selectCommand)
        {
            if (string.IsNullOrWhiteSpace(selectCommand))
            {
                return false;
            }

            var trimmed = selectCommand.TrimStart();
            if (!trimmed.StartsWith("buttonS", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return trimmed.Length == 7 || char.IsWhiteSpace(trimmed[7]) || trimmed[7] == '`';
        }

        public bool SelectCommand(string selectCommand) => SelectCommand(selectCommand, null);

        internal bool SelectCommand(string selectCommand, string[] fields)
        {
            Initialize();

            if (string.IsNullOrEmpty(selectCommand))
            {
                Debug.LogWarning("[ArisStudio] Malformed button command: empty command.");
                return false;
            }

            var l = selectCommand.Split('`');
            if (fields != null)
                for (int j = 0; j < fields.Length; j++) l[4*j+1] = fields[j];
            var optionCount = (l.Length - 1) / 4;
            if (optionCount <= 0)
            {
                Debug.LogWarning($"[ArisStudio] Malformed button command (0 options): {selectCommand}");
                return false;
            }

            ApplyAdaptiveButtonLayoutToStaticButtons();

            switch (optionCount)
            {
                case 1:
                    RegisterLegacyOption(button1, text1, l[1], l[3]);
                    break;
                case 2:
                    RegisterLegacyOption(button21, text21, l[1], l[3]);
                    RegisterLegacyOption(button22, text22, l[5], l[7]);
                    break;
                case 3:
                    RegisterLegacyOption(button31, text31, l[1], l[3]);
                    RegisterLegacyOption(button32, text32, l[5], l[7]);
                    RegisterLegacyOption(button33, text33, l[9], l[11]);
                    break;
                default:
                    SetupDynamicOptions(l, optionCount);
                    break;
            }

            if (activeButtons.Count == 0)
            {
                Debug.LogWarning($"[ArisStudio] Button command activated 0 buttons: {selectCommand}");
                return false;
            }

            isSelecting = true;
            RefreshActiveOptionRubyOverlays();
            if (isActiveAndEnabled)
            {
                appearAnimationCoroutine = StartCoroutine(PlayAppearAnimation());
            }
            return true;
        }

        private static PreparsedRichText ParseOptionText(string optionText)
        {
            if (string.IsNullOrEmpty(optionText))
            {
                return PreparsedRichText.Empty;
            }

            return PreparsedRichText.Parse(optionText);
        }

        private void RegisterLegacyOption(Button btn, Text label, string optionText, string targetName)
        {
            if (btn == null || label == null) return;

            var preparsed = ParseOptionText(optionText);
            var formattedText = preparsed.ProcessedText;
            BindOptionRubyHost(btn, label, preparsed);

            btn.transform.localScale = Vector3.one;
            var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>();
            if (hoverEffect != null)
            {
                hoverEffect.SetBaseScale(Vector3.one);
                hoverEffect.ResetInteractionState();
            }
            var canvasGroup = btn.GetComponent<CanvasGroup>();
            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
            }
            btn.gameObject.SetActive(true);

            optionTargets.Add(targetName);
            optionLabels.Add(formattedText);
            activeButtons.Add(btn);
            activeBaseScales.Add(Vector3.one);
        }

        private void SetupDynamicOptions(string[] tokens, int optionCount)
        {
            if (button1 == null) return;

            EnsureDynamicButtonPool(optionCount);

            var buttonWidth = ResolveAdaptiveButtonWidth(out var centerOffsetX);
            var totalSpan = (optionCount - 1) * DynamicDefaultSpacing;
            var scale = totalSpan > DynamicMaxSpan ? Mathf.Clamp(DynamicMaxSpan / totalSpan, 0.55f, 1f) : 1f;
            var spacing = DynamicDefaultSpacing * scale;
            var startY = DynamicCenterY + (optionCount - 1) * spacing * 0.5f;
            var baseScale = Vector3.one * scale;

            for (var i = 0; i < optionCount; i++)
            {
                var btn = dynamicButtons[i];
                var label = dynamicTexts[i];
                if (btn == null || label == null) continue;

                var rt = btn.GetComponent<RectTransform>();
                var preparsed = ParseOptionText(tokens[1 + i * 4]);
                var formattedText = preparsed.ProcessedText;

                BindOptionRubyHost(btn, label, preparsed);
                rt.sizeDelta = new Vector2(buttonWidth, OfficialButtonHeight);
                rt.anchoredPosition = new Vector2(centerOffsetX, startY - i * spacing);
                rt.localScale = baseScale;
                var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>();
                if (hoverEffect != null)
                {
                    hoverEffect.SetBaseScale(baseScale);
                    hoverEffect.ResetInteractionState();
                }
                var canvasGroup = btn.GetComponent<CanvasGroup>();
                if (canvasGroup != null)
                {
                    canvasGroup.alpha = 1f;
                }
                btn.gameObject.SetActive(true);

                optionTargets.Add(tokens[3 + i * 4]);
                optionLabels.Add(formattedText);
                activeButtons.Add(btn);
                activeBaseScales.Add(baseScale);
            }
        }

        private void EnsureDynamicButtonPool(int requiredCount)
        {
            while (dynamicButtons.Count < requiredCount)
            {
                var cloneIndex = dynamicButtons.Count + 1;
                var cloneGo = Instantiate(button1.gameObject, button1.transform.parent);
                cloneGo.name = $"SelectButtonDynamic_{cloneIndex}";
                cloneGo.SetActive(false);

                var clonedTimer = cloneGo.transform.Find(AutoTimerObjectName);
                if (clonedTimer != null)
                {
                    Destroy(clonedTimer.gameObject);
                }

                var btn = cloneGo.GetComponent<Button>();
                var txt = cloneGo.GetComponentInChildren<Text>(true);
                if (txt != null)
                {
                    var clonedRuby = txt.transform.Find(OptionRubyContainerName);
                    if (clonedRuby != null)
                    {
                        Destroy(clonedRuby.gameObject);
                    }

                    if (currentFont != null)
                    {
                        TextArea.ApplyFont(txt, currentFont, FontStyle.Normal);
                    }

                    ConfigureButtonTextLayout(txt);
                }

                // Replace persistent scene-serialized onClick calls (which point to Select(1)).
                btn.onClick = new Button.ButtonClickedEvent();
                var capturedIndex = cloneIndex;
                btn.onClick.AddListener(() => Select(capturedIndex));

                ConfigureButtonInteraction(btn);
                ApplyOfficialButtonVisuals(btn, txt);

                dynamicButtons.Add(btn);
                dynamicTexts.Add(txt);
            }
        }

        private void ConfigureStaticButtonTextLayouts()
        {
            if (staticTextLayoutsConfigured) return;
            staticTextLayoutsConfigured = true;

            ConfigureButtonTextLayout(text1);
            ConfigureButtonTextLayout(text21);
            ConfigureButtonTextLayout(text22);
            ConfigureButtonTextLayout(text31);
            ConfigureButtonTextLayout(text32);
            ConfigureButtonTextLayout(text33);

            ConfigureButtonInteraction(button1);
            ConfigureButtonInteraction(button21);
            ConfigureButtonInteraction(button22);
            ConfigureButtonInteraction(button31);
            ConfigureButtonInteraction(button32);
            ConfigureButtonInteraction(button33);

            ApplyOfficialButtonVisuals(button1, text1);
            ApplyOfficialButtonVisuals(button21, text21);
            ApplyOfficialButtonVisuals(button22, text22);
            ApplyOfficialButtonVisuals(button31, text31);
            ApplyOfficialButtonVisuals(button32, text32);
            ApplyOfficialButtonVisuals(button33, text33);

            ApplyOfficialStaticButtonPositions();
        }

        private float GetParentCanvasWidth()
        {
            if (cachedParentCanvasRect == null && !parentCanvasRectSearched)
            {
                parentCanvasRectSearched = true;
                var parentCanvas = GetComponentInParent<Canvas>();
                if (parentCanvas != null)
                {
                    cachedParentCanvasRect = parentCanvas.GetComponent<RectTransform>();
                }
            }

            if (cachedParentCanvasRect != null && cachedParentCanvasRect.rect.width > 1f)
            {
                return cachedParentCanvasRect.rect.width;
            }

            var parentRect = transform.parent as RectTransform;
            if (parentRect != null && parentRect.rect.width > 1f)
            {
                return parentRect.rect.width;
            }

            return 1920f;
        }

        private float ResolveAdaptiveButtonWidth(out float centerOffsetX)
        {
            var canvasWidth = GetParentCanvasWidth();
            TextArea.GetHorizontalSafeAreaInsets(canvasWidth, out var safeLeftInset, out var safeRightInset);
            var availableWidth = Mathf.Max(320f, canvasWidth - safeLeftInset - safeRightInset);
            centerOffsetX = (safeLeftInset - safeRightInset) * 0.5f;
            var maxSafeButtonWidth = Mathf.Max(320f, availableWidth - OfficialButtonMinSideMargin * 2f);
            return Mathf.Min(OfficialButtonWidth, maxSafeButtonWidth);
        }

        private void ApplyAdaptiveButtonLayoutToStaticButtons()
        {
            var width = ResolveAdaptiveButtonWidth(out var centerOffsetX);
            SetButtonLayout(button1, centerOffsetX, OfficialButtonCenterY, width);
            SetButtonLayout(button21, centerOffsetX, OfficialButtonCenterY + OfficialButtonSpacing * 0.5f, width);
            SetButtonLayout(button22, centerOffsetX, OfficialButtonCenterY - OfficialButtonSpacing * 0.5f, width);
            SetButtonLayout(button31, centerOffsetX, OfficialButtonCenterY + OfficialButtonSpacing, width);
            SetButtonLayout(button32, centerOffsetX, OfficialButtonCenterY, width);
            SetButtonLayout(button33, centerOffsetX, OfficialButtonCenterY - OfficialButtonSpacing, width);
        }

        private void ApplyOfficialStaticButtonPositions()
        {
            ApplyAdaptiveButtonLayoutToStaticButtons();
        }

        private static void SetButtonLayout(Button btn, float x, float y, float width)
        {
            if (btn == null) return;
            var rt = btn.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.sizeDelta = new Vector2(width, OfficialButtonHeight);
                rt.anchoredPosition = new Vector2(x, y);
            }
        }

        private void ApplyOfficialButtonVisuals(Button btn, Text label)
        {
            if (btn == null) return;
            var btnRect = btn.GetComponent<RectTransform>();
            if (btnRect != null)
            {
                var width = ResolveAdaptiveButtonWidth(out _);
                btnRect.sizeDelta = new Vector2(width, OfficialButtonHeight);
            }

            ApplyButtonSkin(btn, label);
        }

        internal void ApplyButtonSkin(Button btn, Text label)
        {
            var bgImage = btn.GetComponent<UnityEngine.UI.Image>();
            if (bgImage != null)
            {
                mainControl.UiImages.Bind(bgImage, UiAsset.Common_Bg_Raius5px_Shadow);
                bgImage.type = UnityEngine.UI.Image.Type.Sliced;
                bgImage.fillCenter = true;
                bgImage.color = OfficialButtonBaseColor;

                var bgSkew = btn.GetComponent<UiSkewEffect>() ?? btn.gameObject.AddComponent<UiSkewEffect>();
                bgSkew.SkewDegrees = OfficialButtonSkewDegrees;
            }

            var leftAccent = EnsureAccentChild(btn.transform, OfficialLeftAccentName, isRight: false);
            var rightAccent = EnsureAccentChild(btn.transform, OfficialRightAccentName, isRight: true);
            if (leftAccent != null) leftAccent.transform.SetSiblingIndex(0);
            if (rightAccent != null) rightAccent.transform.SetSiblingIndex(1);

            if (label != null)
            {
                label.color = OfficialOptionTextColor;
                if (label.transform.parent == btn.transform)
                {
                    label.transform.SetAsLastSibling();
                }
            }
        }

        private UnityEngine.UI.Image EnsureAccentChild(Transform parent, string childName, bool isRight)
        {
            var existing = parent.Find(childName);
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
            }
            else
            {
                go = new GameObject(childName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
                go.transform.SetParent(parent, false);
            }

            var rt = go.GetComponent<RectTransform>();
            var anchorX = isRight ? 1f : 0f;
            rt.anchorMin = new Vector2(anchorX, 0.5f);
            rt.anchorMax = new Vector2(anchorX, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(OfficialAccentWidth, OfficialAccentHeight);
            var centerX = OfficialAccentSideInset + OfficialAccentWidth * 0.5f;
            var centerY = (OfficialAccentBottomInset - OfficialAccentTopInset) * 0.5f;
            rt.anchoredPosition = new Vector2(isRight ? -centerX : centerX, centerY);
            // Mirror right accent with (-1, -1, 1) matching official flip=3 around the centered pivot.
            rt.localScale = isRight ? new Vector3(-1f, -1f, 1f) : Vector3.one;

            var img = go.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(img, UiAsset.Common_MailBox_NormalBg);
            img.type = UnityEngine.UI.Image.Type.Simple;
            img.preserveAspect = false;
            img.color = OfficialAccentColor;
            img.raycastTarget = false;

            var accentSkew = go.GetComponent<UiSkewEffect>() ?? go.AddComponent<UiSkewEffect>();
            accentSkew.SkewDegrees = OfficialButtonSkewDegrees;
            return img;
        }

        private void EnsureAutoTimerWidget()
        {
            if (autoTimerRoot != null) return;
            autoTimerRoot = BuildAutoTimer(transform, out autoTimerFillImage, out autoTimerLabel, out autoTimerBgImage, out autoTimerBgRect);
            autoTimerRoot.SetActive(false);
        }

        internal GameObject BuildAutoTimer(Transform parent, out UnityEngine.UI.Image fill, out Text label,
            out UnityEngine.UI.Image background, out RectTransform timerBg)
        {
            var root = new GameObject(AutoTimerObjectName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            root.transform.SetParent(parent, false);

            var rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0f, 1f);
            rootRect.anchorMax = new Vector2(0f, 1f);
            rootRect.pivot = new Vector2(0f, 0.5f);
            rootRect.sizeDelta = AutoTimerSize;
            rootRect.anchoredPosition = AutoTimerAnchoredPos;
            rootRect.localScale = Vector3.one;

            background = root.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(background, UiAsset.Common_AutoBg);
            background.type = UnityEngine.UI.Image.Type.Sliced;
            background.fillCenter = true;
            background.color = Color.white;
            background.raycastTarget = false;

            var labelGo = new GameObject("AutoLabel", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(root.transform, false);
            var labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(24f, 0f);
            labelRect.offsetMax = new Vector2(-60f, 0f);

            label = labelGo.GetComponent<Text>();
            label.text = "AUTO";
            TextArea.ApplyFont(label, ResolveAutoTimerFont(), FontStyle.BoldAndItalic);
            label.fontSize = AutoTimerLabelFontSize;
            label.alignment = TextAnchor.MiddleLeft;
            label.color = OfficialAutoLabelColor;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;

            var timerBgGo = new GameObject("TimerBg", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            timerBgGo.transform.SetParent(root.transform, false);
            timerBg = timerBgGo.GetComponent<RectTransform>();
            timerBg.anchorMin = new Vector2(1f, 0.5f);
            timerBg.anchorMax = new Vector2(1f, 0.5f);
            timerBg.pivot = new Vector2(0.5f, 0.5f);
            timerBg.sizeDelta = new Vector2(44f, 44f);
            timerBg.anchoredPosition = new Vector2(-32f, 0f);

            var timerBgImg = timerBgGo.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(timerBgImg, UiAsset.Common_AutoTimerBg);
            timerBgImg.type = UnityEngine.UI.Image.Type.Simple;
            timerBgImg.color = Color.white;
            timerBgImg.raycastTarget = false;

            var timerFillGo = new GameObject("TimerFill", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            timerFillGo.transform.SetParent(timerBgGo.transform, false);
            var timerFillRect = timerFillGo.GetComponent<RectTransform>();
            timerFillRect.anchorMin = new Vector2(0.5f, 0.5f);
            timerFillRect.anchorMax = new Vector2(0.5f, 0.5f);
            timerFillRect.pivot = new Vector2(0.5f, 0.5f);
            timerFillRect.sizeDelta = new Vector2(32f, 32f);
            timerFillRect.anchoredPosition = Vector2.zero;

            fill = timerFillGo.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(fill, UiAsset.Common_AutoTimer);
            fill.type = UnityEngine.UI.Image.Type.Filled;
            fill.fillMethod = UnityEngine.UI.Image.FillMethod.Radial360;
            fill.fillOrigin = (int)UnityEngine.UI.Image.Origin360.Top;
            fill.fillClockwise = false;
            fill.fillAmount = 1f;
            fill.color = OfficialAutoLabelColor;
            fill.raycastTarget = false;

            return root;
        }

        private Font ResolveAutoTimerFont()
        {
            if (currentFont != null) return currentFont;
            if (text1 != null && text1.font != null) return text1.font;
            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        private void ShowAutoTimerOnButton(Button targetButton, bool showAutoLabel)
        {
            if (targetButton == null) return;
            EnsureAutoTimerWidget();
            if (autoTimerRoot == null) return;

            autoTimerRoot.transform.SetParent(targetButton.transform, false);
            autoTimerRoot.transform.SetAsLastSibling();

            var rootRect = autoTimerRoot.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0f, 1f);
            rootRect.anchorMax = new Vector2(0f, 1f);
            rootRect.pivot = new Vector2(0f, 0.5f);
            rootRect.anchoredPosition = AutoTimerAnchoredPos;
            rootRect.localScale = Vector3.one;

            if (autoTimerLabel != null && currentFont != null)
            {
                TextArea.ApplyFont(autoTimerLabel, currentFont, FontStyle.BoldAndItalic);
            }

            ApplyAutoTimerModeVisuals(showAutoLabel);

            if (autoTimerFillImage != null)
            {
                autoTimerFillImage.fillAmount = 1f;
            }

            autoTimerRoot.SetActive(true);
        }

        private void ApplyAutoTimerModeVisuals(bool showAutoLabel)
        {
            if (autoTimerRoot == null) return;

            var rootRect = autoTimerRoot.GetComponent<RectTransform>();
            if (showAutoLabel)
            {
                if (rootRect != null) rootRect.sizeDelta = AutoTimerSize;
                if (autoTimerBgImage != null) autoTimerBgImage.enabled = true;
                if (autoTimerLabel != null) autoTimerLabel.gameObject.SetActive(true);
                if (autoTimerBgRect != null)
                {
                    autoTimerBgRect.anchorMin = new Vector2(1f, 0.5f);
                    autoTimerBgRect.anchorMax = new Vector2(1f, 0.5f);
                    autoTimerBgRect.anchoredPosition = new Vector2(-32f, 0f);
                }
            }
            else
            {
                // Non-AUTO forced countdown (buttonS with Auto off): show only the radial countdown ring.
                if (rootRect != null) rootRect.sizeDelta = AutoTimerRingOnlySize;
                if (autoTimerBgImage != null) autoTimerBgImage.enabled = false;
                if (autoTimerLabel != null) autoTimerLabel.gameObject.SetActive(false);
                if (autoTimerBgRect != null)
                {
                    autoTimerBgRect.anchorMin = new Vector2(0.5f, 0.5f);
                    autoTimerBgRect.anchorMax = new Vector2(0.5f, 0.5f);
                    autoTimerBgRect.anchoredPosition = Vector2.zero;
                }
            }
        }

        internal void ShowExportAutoCountdown(int optionIndex, float remainingRatio, bool showAutoLabel = true)
        {
            if (!isSelecting || optionIndex < 1 || optionIndex > activeButtons.Count)
            {
                HideAutoTimer();
                return;
            }

            var targetButton = activeButtons[optionIndex - 1];
            if (targetButton == null)
            {
                HideAutoTimer();
                return;
            }

            if (autoTimerRoot == null || !autoTimerRoot.activeSelf || autoTimerRoot.transform.parent != targetButton.transform)
            {
                ShowAutoTimerOnButton(targetButton, showAutoLabel);
            }

            if (autoTimerFillImage != null)
            {
                autoTimerFillImage.fillAmount = Mathf.Clamp01(remainingRatio);
            }
        }

        internal void HideExportAutoCountdown()
        {
            HideAutoTimer();
        }

        private void HideAutoTimer()
        {
            if (autoTimerRoot == null) return;

            autoTimerRoot.SetActive(false);
            if (autoTimerRoot.transform.parent != transform)
            {
                autoTimerRoot.transform.SetParent(transform, false);
            }
        }

        private void ClearChoiceEventSystemSelection()
        {
            var es = EventSystem.current;
            if (es == null) return;
            var selected = es.currentSelectedGameObject;
            if (selected != null && selected.transform.IsChildOf(transform))
            {
                es.SetSelectedGameObject(null);
            }
        }

        private static void ConfigureButtonInteraction(Button btn)
        {
            if (btn == null) return;

            btn.navigation = new Navigation { mode = Navigation.Mode.None };

            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = HoverHighlightColor;
            colors.pressedColor = PressedHighlightColor;
            colors.fadeDuration = ButtonColorFadeDuration;
            btn.colors = colors;

            var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>() ?? btn.gameObject.AddComponent<SelectButtonHoverEffect>();
            hoverEffect.SetBaseScale(Vector3.one);
        }

        private void SetActiveButtonsClickAnimating(bool active)
        {
            for (var i = 0; i < activeButtons.Count; i++)
            {
                var btn = activeButtons[i];
                if (btn == null) continue;

                var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>();
                if (hoverEffect != null)
                {
                    hoverEffect.SetClickAnimating(active);
                }
            }
        }

        private void ResetActiveButtonsInteractionState()
        {
            for (var i = 0; i < activeButtons.Count; i++)
            {
                var btn = activeButtons[i];
                if (btn == null) continue;

                var hoverEffect = btn.GetComponent<SelectButtonHoverEffect>();
                if (hoverEffect != null)
                {
                    hoverEffect.ResetInteractionState();
                }
            }
        }

        private static void ConfigureButtonTextLayout(Text label)
        {
            if (label == null) return;

            label.fontSize = BestFitMaxSize;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = BestFitMinSize;
            label.resizeTextMaxSize = BestFitMaxSize;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.lineSpacing = 1.0f;
            label.color = OfficialOptionTextColor;

            var rt = label.rectTransform;
            if (rt == null) return;

            if (rt.anchorMin == Vector2.zero && rt.anchorMax == Vector2.one)
            {
                rt.offsetMin = new Vector2(TextHorizontalPadding, TextVerticalPadding + 8f);
                rt.offsetMax = new Vector2(-TextHorizontalPadding, -TextVerticalPadding);
            }
            else
            {
                rt.sizeDelta = new Vector2(
                    Mathf.Min(rt.sizeDelta.x, FallbackMaxTextWidth),
                    Mathf.Min(rt.sizeDelta.y, FallbackMaxTextHeight));
            }
        }

        private void BindOptionRubyHost(Button btn, Text label, PreparsedRichText preparsed)
        {
            if (btn == null || label == null) return;

            if (!optionRubyHosts.TryGetValue(btn, out var host))
            {
                host = new OptionRubyHost { TargetLabel = label };
                optionRubyHosts[btn] = host;
            }

            host.TargetLabel = label;
            host.Preparsed = preparsed ?? PreparsedRichText.Empty;
            label.text = TextArea.WrapCjkSpaces(label, host.Preparsed.ProcessedText);
            if (host.Preparsed.RubySpans.Count == 0)
            {
                HideOptionRubyOverlays(btn);
            }
        }

        private void EnsureOptionRubyContainer(OptionRubyHost host)
        {
            if (host == null || host.Container != null || host.TargetLabel == null)
            {
                return;
            }

            var existing = host.TargetLabel.transform.Find(OptionRubyContainerName);
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
            }
            else
            {
                go = new GameObject(OptionRubyContainerName, typeof(RectTransform));
                go.layer = host.TargetLabel.gameObject.layer;
                go.transform.SetParent(host.TargetLabel.transform, false);
            }

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = host.TargetLabel.rectTransform.pivot;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;
            host.Container = rt;
        }

        private Text GetOrCreateOptionRubyText(OptionRubyHost host, int poolIndex)
        {
            EnsureOptionRubyContainer(host);
            while (host.Pool.Count <= poolIndex)
            {
                var go = new GameObject($"OptionRuby_{host.Pool.Count}", typeof(RectTransform), typeof(Text));
                go.layer = host.TargetLabel.gameObject.layer;
                go.transform.SetParent(host.Container, false);

                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(240f, 32f);
                rt.localScale = Vector3.one;

                var txt = go.GetComponent<Text>();
                TextArea.ApplyFont(txt, currentFont != null ? currentFont : host.TargetLabel.font, FontStyle.Normal);
                txt.alignment = TextAnchor.LowerCenter;
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.color = OfficialOptionTextColor;
                txt.supportRichText = false;
                txt.raycastTarget = false;

                go.SetActive(false);
                host.Pool.Add(txt);
            }

            return host.Pool[poolIndex];
        }

        private void HideOptionRubyOverlays(Button btn)
        {
            if (btn == null || !optionRubyHosts.TryGetValue(btn, out var host) || host == null)
            {
                return;
            }

            for (var i = 0; i < host.Pool.Count; i++)
            {
                if (host.Pool[i] != null && host.Pool[i].gameObject.activeSelf)
                {
                    host.Pool[i].gameObject.SetActive(false);
                }
            }
        }

        private void RefreshActiveOptionRubyOverlays()
        {
            for (var i = 0; i < activeButtons.Count; i++)
            {
                var btn = activeButtons[i];
                if (btn == null || !optionRubyHosts.TryGetValue(btn, out var host) || host == null)
                {
                    continue;
                }

                UpdateOptionRubyOverlays(host);
            }
        }

        private void UpdateOptionRubyOverlays(OptionRubyHost host)
        {
            var rubySpans = host?.Preparsed?.RubySpans;
            if (rubySpans == null || rubySpans.Count == 0 || host.TargetLabel == null)
            {
                if (host != null)
                {
                    for (var i = 0; i < host.Pool.Count; i++)
                    {
                        if (host.Pool[i] != null && host.Pool[i].gameObject.activeSelf)
                        {
                            host.Pool[i].gameObject.SetActive(false);
                        }
                    }
                }
                return;
            }

            var label = host.TargetLabel;
            var currentText = label.text;
            if (string.IsNullOrEmpty(currentText))
            {
                return;
            }

            var extents = label.rectTransform.rect.size;
            if (extents.x <= 1f || extents.y <= 1f)
            {
                var parentRt = label.transform.parent as RectTransform;
                if (parentRt != null && parentRt.sizeDelta.x > 1f && parentRt.sizeDelta.y > 1f)
                {
                    extents = new Vector2(
                        Mathf.Max(64f, parentRt.sizeDelta.x - TextHorizontalPadding * 2f),
                        Mathf.Max(32f, parentRt.sizeDelta.y - TextVerticalPadding * 2f - 8f));
                }
                else
                {
                    return;
                }
            }

            var gen = label.cachedTextGenerator;
            var settings = label.GetGenerationSettings(extents);
            gen.Populate(currentText, settings);

            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0)
            {
                return;
            }

            var ppu = label.pixelsPerUnit > 0f ? label.pixelsPerUnit : 1f;
            var effectiveBodySize = gen.fontSizeUsedForBestFit > 0 ? gen.fontSizeUsedForBestFit : label.fontSize;
            var rubyFontSize = Mathf.Max(14, Mathf.RoundToInt(effectiveBodySize * 0.40f));
            var lines = gen.lines;
            var lineCount = gen.lineCount;

            var activeIdx = 0;
            for (var i = 0; i < rubySpans.Count; i++)
            {
                var span = rubySpans[i];
                var startRaw = host.Preparsed.GetRawIndex(span.StartVisibleIndex);
                var endRaw = host.Preparsed.GetRawIndex(span.EndVisibleIndex - 1);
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

                var rubyText = GetOrCreateOptionRubyText(host, activeIdx++);
                rubyText.text = span.RubyText;
                TextArea.ApplyFont(rubyText, currentFont != null ? currentFont : label.font, FontStyle.Normal);
                rubyText.fontSize = rubyFontSize;
                rubyText.color = label.color;
                var rubyY = TextArea.ResolveRubyY(rubyText, label, gen, startInfo, endInfo, effectiveBodySize, topY + 1f);
                rubyText.rectTransform.localPosition = new Vector3(centerX, rubyY, 0f);
                if (!rubyText.gameObject.activeSelf)
                {
                    rubyText.gameObject.SetActive(true);
                }
            }

            for (var i = activeIdx; i < host.Pool.Count; i++)
            {
                if (host.Pool[i] != null && host.Pool[i].gameObject.activeSelf)
                {
                    host.Pool[i].gameObject.SetActive(false);
                }
            }
        }

        internal sealed class SelectButtonHoverEffect : MonoBehaviour,
            IPointerEnterHandler,
            IPointerExitHandler,
            IPointerDownHandler,
            IPointerUpHandler
        {
            private const float HoverScaleMultiplier = 1.025f;
            private const float PressScaleMultiplier = 0.96f;
            private const float ScaleLerpSpeed = 18f;

            private Vector3 baseScale = Vector3.one;
            private bool isHovered;
            private bool isPressed;
            private bool isAnimatingClick;

            public void SetBaseScale(Vector3 scale)
            {
                baseScale = scale;
            }

            public void SetClickAnimating(bool active)
            {
                isAnimatingClick = active;
            }

            public void ResetInteractionState()
            {
                isHovered = false;
                isPressed = false;
                isAnimatingClick = false;
                transform.localScale = baseScale;
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                isHovered = true;
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                isHovered = false;
                isPressed = false;
            }

            public void OnPointerDown(PointerEventData eventData)
            {
                if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
                isPressed = true;
            }

            public void OnPointerUp(PointerEventData eventData)
            {
                if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
                isPressed = false;
            }

            private void Update()
            {
                if (isAnimatingClick || VideoExportController.IsActive) return;

                var targetMultiplier = isPressed ? PressScaleMultiplier : (isHovered ? HoverScaleMultiplier : 1f);
                var targetScale = baseScale * targetMultiplier;
                transform.localScale = Vector3.Lerp(transform.localScale, targetScale, Time.unscaledDeltaTime * ScaleLerpSpeed);
            }

            private void OnDisable()
            {
                isHovered = false;
                isPressed = false;
                isAnimatingClick = false;
                transform.localScale = baseScale;
            }
        }
    }
}

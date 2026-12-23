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
        private AutoTimerVisual autoTimerVisual;
        private Coroutine autoSelectCoroutine;
        private Coroutine appearAnimationCoroutine;
        private Coroutine selectAnimationCoroutine;
        private Font currentFont;
        private Sound.SoundFactory cachedSoundFactory;
        private RectTransform cachedParentCanvasRect;
        private bool parentCanvasRectSearched;
        private float choicePixelsPerUnit;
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
            public int ChosenSizeNgui = LabelSize;
            public float LabelScale = 1f;
        }

        private readonly Dictionary<Button, OptionRubyHost> optionRubyHosts = new Dictionary<Button, OptionRubyHost>();
        private readonly List<string> optionTargets = new List<string>();
        private readonly List<string> optionLabels = new List<string>();
        private readonly List<Button> activeButtons = new List<Button>();
        private readonly List<Vector3> activeBaseScales = new List<Vector3>();
        private readonly List<Button> dynamicButtons = new List<Button>();
        private readonly List<Text> dynamicTexts = new List<Text>();

        // Official Blue Archive client constants (UISelectionElement, 2960 × 1440 design units):
        // - ConstCommonExcel.SelectionWaitTime = 2000ms (2.0s)
        // - UIAni_Scale_Select = 0.25s (0.80 -> 0.962 @ 0.067s -> 1.00 @ 0.25s) (all buttons together)
        // - Selected feedback: TweenScale 0.35s Ease-Out (1.0 -> 1.12), TweenAlpha 0.55s exact 7-keyframe curve (from=1.0, to=0.0)
        private const float WaitSelectTime = 2.0f;
        private const float AppearDuration = 0.25f;
        private const float AppearMidTime = 4f / 60f;
        private const float AppearMidScale = 0.961741f;
        private const float SelectScaleDuration = 0.35f;
        private const float SelectAlphaDuration = 0.55f;
        private const float OfficialButtonSkewDegrees = 10f;
        // Select/Grid and UISelectionElement/Slot_BG. Only the parent is fitted to the canvas.
        private const float ButtonWidth = 2052f;
        private const float ButtonHeight = 164f;
        private const float FaceOffsetY = -8f;
        private const float RowPitch = 201.59f;
        private const float GridCenterY = 127f;
        private const float DynamicMaxSpan = 960f; // Existing multi-row limit in design units.
        private const int LabelSize = 68;
        private static readonly Vector2 LabelBox = new Vector2(1844f, 72f);
        // Official UIScenarioAutoTimer constants (2960 x 1440 NGUI units, parented under Slot_BG center):
        // - Ordinary: root (-878, 84), TimerBg 54x54; Question: root (-602, 84), TimerBg 54x52
        // - Label_Auto: (-32, 0), 45 Bold+Italic (JP x0.95), mSpacingX=-1, #4B2116, ResizeFreely
        // - BG (Common_AutoBg, 82x71 sliced L36/R40): anchored to Label_Auto left -30 / right +91, height 72, Y +1
        // - TimerBg (Common_AutoTimerBg): anchored to Label_Auto right +10..+64 (width 54), Y 0
        // - Timer (Common_AutoTimer): 38x38 centered on TimerBg + (0, +2), Radial360 Top clockwise erase, #4B2116
        internal static readonly Vector2 OfficialOrdinaryTimerRootPos = new Vector2(-878f, 84f);
        internal static readonly Vector2 OfficialQuestionTimerRootPos = new Vector2(-602f, 84f);
        private static readonly Vector2 OfficialRingOnlyTimerRootPos = new Vector2(-967f, 84f);
        private static readonly Vector2 AutoTimerLabelPos = new Vector2(-32f, 0f);
        private const int AutoTimerLabelFontSize = 45;
        private const float AutoTimerLabelTracking = -1f;
        private const float AutoTimerDefaultOrdinaryLabelWidth = 120f;
        private const float AutoTimerDefaultQuestionLabelWidth = 114f;
        private const float AutoTimerBgLeftPad = 30f;
        private const float AutoTimerBgRightPad = 91f;
        private const float AutoTimerBgHeight = 72f;
        private const float AutoTimerBgOffsetY = 1f;
        private const float AutoTimerRingGapLeft = 10f;
        private const float AutoTimerRingWidth = 54f;
        private const float AutoTimerOrdinaryRingHeight = 54f;
        private const float AutoTimerQuestionRingHeight = 52f;
        private const float AutoTimerFillSize = 38f;
        private const float AutoTimerFillOffsetY = 2f;
        private const string OfficialLeftAccentName = "OfficialLeftAccent";
        private const string OfficialRightAccentName = "OfficialRightAccent";
        private const string AutoTimerObjectName = "UIScenarioAutoTimer";
        private const string OptionRubyContainerName = "OptionRubyOverlayContainer";
        private static readonly Color OfficialButtonBaseColor = new Color(1f, 1f, 1f, 0.98f);
        private static readonly Color OfficialAccentColor = new Color(0.873f, 0.968f, 1f, 0.851f);
        private static readonly Color OfficialOptionTextColor = new Color(0.1608f, 0.2549f, 0.3529f, 1f);
        private static readonly Color OfficialAutoLabelColor = new Color(75f / 255f, 33f / 255f, 22f / 255f, 1f);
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

                if (autoTimerVisual?.FillImage != null)
                {
                    autoTimerVisual.FillImage.fillAmount = Mathf.Clamp01(1f - elapsed / duration);
                }

                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
            }

            if (autoTimerVisual?.FillImage != null)
            {
                autoTimerVisual.FillImage.fillAmount = 0f;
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

            // UIScenarioSelection enables every element in the same frame.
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

            var elapsed = 0f;
            while (elapsed < AppearDuration)
            {
                var scale = EvaluateScaleSelectFactor(elapsed);
                for (var i = 0; i < activeButtons.Count; i++)
                {
                    var btn = activeButtons[i];
                    if (btn == null) continue;

                    var baseScale = i < activeBaseScales.Count ? activeBaseScales[i] : Vector3.one;
                    btn.transform.localScale = baseScale * scale;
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
                return Mathf.Lerp(0.80f, AppearMidScale, Mathf.Clamp01(localElapsed / AppearMidTime));
            }

            if (localElapsed < AppearDuration)
            {
                return Mathf.Lerp(AppearMidScale, 1.00f, Mathf.Clamp01((localElapsed - AppearMidTime) / (AppearDuration - AppearMidTime)));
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

            // Only the selected element plays its tweens. Keep the other buttons visible until cleanup.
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

                    yield return null;
                    elapsed += VideoExportController.ScenarioRenderDelta;
                }

                canvasGroup.alpha = EvaluateSelectedFlashAlpha(SelectAlphaDuration);
            }

            // SetSelect queues the advance. The registered line cleanup removes all buttons at commit.
            selectAnimationCoroutine = null;
            mainControl.SetSelect(token, targetName, choiceText);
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

            if (autoTimerVisual != null)
            {
                RefreshAutoTimerVisual(autoTimerVisual, f, autoTimerVisual.ShowAutoLabel);
            }

            foreach (var kv in optionRubyHosts)
            {
                var host = kv.Value;
                if (host?.TargetLabel != null && host.TargetLabel.gameObject.activeInHierarchy)
                    FitOptionText(host.TargetLabel, host.Preparsed, out host.ChosenSizeNgui, out host.LabelScale);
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
            RefreshActiveOptionRubyOverlays();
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

            FitChoicePanel();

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
            choicePixelsPerUnit = optionRubyHosts[activeButtons[0]].TargetLabel.pixelsPerUnit;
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

            var totalSpan = (optionCount - 1) * RowPitch;
            var scale = totalSpan > DynamicMaxSpan ? Mathf.Clamp(DynamicMaxSpan / totalSpan, 0.55f, 1f) : 1f;
            var spacing = RowPitch * scale;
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
                rt.anchoredPosition = RowPosition(i, optionCount, spacing);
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
                        // Destroy is deferred until the end of the frame. Don't reuse this clone.
                        clonedRuby.SetParent(null, false);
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

            ApplyOfficialButtonVisuals(button1, text1, 0, 1);
            ApplyOfficialButtonVisuals(button21, text21, 0, 2);
            ApplyOfficialButtonVisuals(button22, text22, 1, 2);
            ApplyOfficialButtonVisuals(button31, text31, 0, 3);
            ApplyOfficialButtonVisuals(button32, text32, 1, 3);
            ApplyOfficialButtonVisuals(button33, text33, 2, 3);
        }

        private void LateUpdate()
        {
            // The centered scene panel is fixed-size, so resizing its canvas need not resize it.
            if (!isSelecting && selectAnimationCoroutine == null) return;
            FitChoicePanel();
            if (activeButtons.Count == 0) return;
            float ppu = optionRubyHosts[activeButtons[0]].TargetLabel.pixelsPerUnit;
            if (!Mathf.Approximately(ppu, choicePixelsPerUnit))
            {
                choicePixelsPerUnit = ppu;
                foreach (var btn in activeButtons)
                {
                    var host = optionRubyHosts[btn];
                    FitOptionText(host.TargetLabel, host.Preparsed, out host.ChosenSizeNgui, out host.LabelScale);
                }
                RefreshActiveOptionRubyOverlays();
            }
        }

        private void FitChoicePanel()
        {
            EnsurePanelComponents();
            if (panelRectTransform == null) return;
            if (cachedParentCanvasRect == null && !parentCanvasRectSearched)
            {
                parentCanvasRectSearched = true;
                cachedParentCanvasRect = GetComponentInParent<Canvas>()?.transform as RectTransform;
            }
            var parent = cachedParentCanvasRect ?? transform.parent as RectTransform;
            if (parent == null) return;
            var size = parent.rect.size;
            TextArea.GetHorizontalSafeAreaInsets(size.x, out var left, out var right);
            float fit = Mathf.Min((size.x - left - right) / Spr.OfficialScenarioSpace.ReferenceDesignWidth,
                size.y / Spr.OfficialScenarioSpace.ReferenceDesignHeight);
            if (fit <= 0) return;
            var pos = panelBaseAnchoredPos + Vector2.right * ((left - right) * .5f);
            if (panelRectTransform.anchoredPosition != pos) panelRectTransform.anchoredPosition = pos;
            if (!Mathf.Approximately(panelRectTransform.localScale.x, fit))
                panelRectTransform.localScale = new Vector3(fit, fit, 1);
        }

        private static Vector2 RowPosition(int index, int count, float pitch = RowPitch) =>
            new Vector2(0, GridCenterY + ((count - 1) * .5f - index) * pitch);

        private void ApplyOfficialButtonVisuals(Button btn, Text label, int index = 0, int count = 1)
        {
            if (btn == null) return;
            var rect = (RectTransform)btn.transform;
            // Scale around the grid point. The face, including its bottom shadow, sits below it.
            rect.pivot = new Vector2(.5f, .5f - FaceOffsetY / ButtonHeight);
            rect.sizeDelta = new Vector2(ButtonWidth, ButtonHeight);
            rect.anchoredPosition = RowPosition(index, count);
            ApplyButtonSkin(btn, label, true);
        }

        internal void ApplyButtonSkin(Button btn, Text label, bool ordinary = false)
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

            var leftAccent = EnsureAccentChild(btn.transform, OfficialLeftAccentName, false, ordinary);
            var rightAccent = EnsureAccentChild(btn.transform, OfficialRightAccentName, true, ordinary);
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

        private UnityEngine.UI.Image EnsureAccentChild(Transform parent, string childName, bool isRight, bool ordinary)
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
            rt.pivot = new Vector2(.5f, .5f);
            if (ordinary)
            {
                rt.anchorMin = rt.anchorMax = rt.pivot;
                rt.sizeDelta = new Vector2(397f, 138f);
                rt.anchoredPosition = isRight ? new Vector2(816.2001f, 6.9f) : new Vector2(-814.6f, 7.2f);
            }
            else
            {
                // Official UIQuestionSelectionElement/Slot_BG (1500×164, 2960×1440 Fit):
                // Left Texture: pivot=Left at (-737, 7), 397×138 -> center (-538.5, 7)
                // Right Texture (1): pivot=Right at (+739, 7), 397×138 -> center (+540.5, 7)
                rt.anchorMin = rt.anchorMax = rt.pivot;
                rt.sizeDelta = new Vector2(397f, 138f);
                rt.anchoredPosition = isRight ? new Vector2(540.5f, 7f) : new Vector2(-538.5f, 7f);
            }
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

        internal sealed class AutoTimerVisual
        {
            public GameObject Root;
            public RectTransform RootRect;
            public UnityEngine.UI.Image BgImage;
            public RectTransform BgRect;
            public RectTransform TimerBgRect;
            public UnityEngine.UI.Image FillImage;
            public Text Label;
            public bool IsQuestion;
            public bool ShowAutoLabel = true;
        }

        private void EnsureAutoTimerWidget()
        {
            if (autoTimerVisual != null) return;
            autoTimerVisual = BuildAutoTimer(transform, isQuestion: false);
            autoTimerVisual.Root.SetActive(false);
        }

        internal AutoTimerVisual BuildAutoTimer(Transform parent, bool isQuestion)
        {
            var root = new GameObject(AutoTimerObjectName, typeof(RectTransform));
            root.transform.SetParent(parent, false);

            var rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0.5f, 0.5f);
            rootRect.anchorMax = new Vector2(0.5f, 0.5f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.sizeDelta = Vector2.zero;
            rootRect.anchoredPosition = isQuestion ? OfficialQuestionTimerRootPos : OfficialOrdinaryTimerRootPos;
            rootRect.localScale = Vector3.one;

            // Depth 20: Common_AutoBg (sliced L=36, R=40, T=0, B=0)
            var bgGo = new GameObject("BG", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            bgGo.transform.SetParent(root.transform, false);
            var bgRect = bgGo.GetComponent<RectTransform>();
            bgRect.anchorMin = new Vector2(0.5f, 0.5f);
            bgRect.anchorMax = new Vector2(0.5f, 0.5f);
            bgRect.pivot = new Vector2(0.5f, 0.5f);
            bgRect.localScale = Vector3.one;

            var bgImage = bgGo.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(bgImage, UiAsset.Common_AutoBg);
            bgImage.type = UnityEngine.UI.Image.Type.Sliced;
            bgImage.fillCenter = true;
            bgImage.color = Color.white;
            bgImage.raycastTarget = false;

            // Depth 21: TimerBg (Common_AutoTimerBg 54x54 ordinary / 54x52 question)
            var timerBgGo = new GameObject("TimerBg", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            timerBgGo.transform.SetParent(root.transform, false);
            var timerBgRect = timerBgGo.GetComponent<RectTransform>();
            timerBgRect.anchorMin = new Vector2(0.5f, 0.5f);
            timerBgRect.anchorMax = new Vector2(0.5f, 0.5f);
            timerBgRect.pivot = new Vector2(0.5f, 0.5f);
            timerBgRect.sizeDelta = new Vector2(AutoTimerRingWidth, isQuestion ? AutoTimerQuestionRingHeight : AutoTimerOrdinaryRingHeight);
            timerBgRect.localScale = Vector3.one;

            var timerBgImg = timerBgGo.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(timerBgImg, UiAsset.Common_AutoTimerBg);
            timerBgImg.type = UnityEngine.UI.Image.Type.Simple;
            timerBgImg.color = Color.white;
            timerBgImg.raycastTarget = false;

            // Depth 22: Timer (Common_AutoTimer 38x38 @ (0, +2), clockwise erase from 12 o'clock)
            var timerFillGo = new GameObject("Timer", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            timerFillGo.transform.SetParent(timerBgGo.transform, false);
            var timerFillRect = timerFillGo.GetComponent<RectTransform>();
            timerFillRect.anchorMin = new Vector2(0.5f, 0.5f);
            timerFillRect.anchorMax = new Vector2(0.5f, 0.5f);
            timerFillRect.pivot = new Vector2(0.5f, 0.5f);
            timerFillRect.sizeDelta = new Vector2(AutoTimerFillSize, AutoTimerFillSize);
            timerFillRect.anchoredPosition = new Vector2(0f, AutoTimerFillOffsetY);
            timerFillRect.localScale = Vector3.one;

            var fill = timerFillGo.GetComponent<UnityEngine.UI.Image>();
            mainControl.UiImages.Bind(fill, UiAsset.Common_AutoTimer);
            fill.type = UnityEngine.UI.Image.Type.Filled;
            fill.fillMethod = UnityEngine.UI.Image.FillMethod.Radial360;
            fill.fillOrigin = (int)UnityEngine.UI.Image.Origin360.Top;
            fill.fillClockwise = false;
            fill.fillAmount = 1f;
            fill.color = OfficialAutoLabelColor;
            fill.raycastTarget = false;

            // Depth 22: Label_Auto ("AUTO", 45 Bold+Italic, mSpacingX=-1, #4B2116)
            var labelGo = new GameObject("Label_Auto", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(root.transform, false);
            var labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = new Vector2(0.5f, 0.5f);
            labelRect.anchorMax = new Vector2(0.5f, 0.5f);
            labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.sizeDelta = new Vector2(isQuestion ? AutoTimerDefaultQuestionLabelWidth : AutoTimerDefaultOrdinaryLabelWidth, 60f);
            labelRect.anchoredPosition = AutoTimerLabelPos;
            labelRect.localScale = Vector3.one;

            var label = labelGo.GetComponent<Text>();
            label.text = "AUTO";
            label.fontSize = AutoTimerLabelFontSize;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = OfficialAutoLabelColor;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.supportRichText = false;
            label.raycastTarget = false;
            TextTrackingEffect.Apply(label, AutoTimerLabelTracking);

            var visual = new AutoTimerVisual
            {
                Root = root,
                RootRect = rootRect,
                BgImage = bgImage,
                BgRect = bgRect,
                TimerBgRect = timerBgRect,
                FillImage = fill,
                Label = label,
                IsQuestion = isQuestion,
                ShowAutoLabel = true,
            };
            RefreshAutoTimerVisual(visual, ResolveAutoTimerFont(), showAutoLabel: true);
            return visual;
        }

        internal void RefreshAutoTimerVisual(AutoTimerVisual visual, Font baseFont, bool showAutoLabel)
        {
            if (visual == null || visual.Root == null) return;
            visual.ShowAutoLabel = showAutoLabel;

            var resolvedBase = baseFont != null ? baseFont : ResolveAutoTimerFont();
            bool isJapanese = mainControl != null && mainControl.textArea != null && mainControl.textArea.IsJapaneseReferenceFontActive;
            float languageScale = isJapanese ? 0.95f : 1f;

            var jpBold = mainControl?.textArea?.ActiveJapaneseBoldFace;
            if (visual.Label != null)
            {
                if (jpBold != null)
                {
                    TextArea.ApplyFont(visual.Label, jpBold, FontStyle.Italic);
                }
                else
                {
                    TextArea.ApplyFont(visual.Label, resolvedBase, FontStyle.BoldAndItalic);
                }
                visual.Label.fontSize = AutoTimerLabelFontSize;
                visual.Label.rectTransform.anchoredPosition = AutoTimerLabelPos;
                visual.Label.rectTransform.localScale = new Vector3(languageScale, languageScale, 1f);
                TextTrackingEffect.Apply(visual.Label, AutoTimerLabelTracking);
            }

            Font measureFont = visual.Label != null ? visual.Label.font : (jpBold != null ? jpBold : resolvedBase);
            FontStyle measureStyle = visual.Label != null ? visual.Label.fontStyle : (jpBold != null ? FontStyle.Italic : FontStyle.BoldAndItalic);
            float measuredWidth = MeasureAutoLabelWidthNgui(measureFont, measureStyle, languageScale, visual.IsQuestion);
            float halfLabelW = measuredWidth * 0.5f;
            float ringHeight = visual.IsQuestion ? AutoTimerQuestionRingHeight : AutoTimerOrdinaryRingHeight;

            if (showAutoLabel)
            {
                visual.RootRect.anchoredPosition = visual.IsQuestion ? OfficialQuestionTimerRootPos : OfficialOrdinaryTimerRootPos;
                visual.RootRect.localScale = Vector3.one;

                float bgLeft = AutoTimerLabelPos.x - halfLabelW - AutoTimerBgLeftPad;
                float bgRight = AutoTimerLabelPos.x + halfLabelW + AutoTimerBgRightPad;
                if (visual.BgImage != null) visual.BgImage.enabled = true;
                if (visual.BgRect != null)
                {
                    visual.BgRect.sizeDelta = new Vector2(bgRight - bgLeft, AutoTimerBgHeight);
                    visual.BgRect.anchoredPosition = new Vector2((bgLeft + bgRight) * 0.5f, AutoTimerBgOffsetY);
                }

                if (visual.Label != null) visual.Label.gameObject.SetActive(true);
                if (visual.TimerBgRect != null)
                {
                    float ringLeft = AutoTimerLabelPos.x + halfLabelW + AutoTimerRingGapLeft;
                    visual.TimerBgRect.sizeDelta = new Vector2(AutoTimerRingWidth, ringHeight);
                    visual.TimerBgRect.anchoredPosition = new Vector2(ringLeft + AutoTimerRingWidth * 0.5f, 0f);
                }
            }
            else
            {
                // Non-AUTO forced countdown (buttonS with Auto off): show only the official radial countdown ring.
                visual.RootRect.anchoredPosition = OfficialRingOnlyTimerRootPos;
                visual.RootRect.localScale = Vector3.one;
                if (visual.BgImage != null) visual.BgImage.enabled = false;
                if (visual.Label != null) visual.Label.gameObject.SetActive(false);
                if (visual.TimerBgRect != null)
                {
                    visual.TimerBgRect.sizeDelta = new Vector2(AutoTimerRingWidth, ringHeight);
                    visual.TimerBgRect.anchoredPosition = Vector2.zero;
                }
            }
        }

        private static float MeasureAutoLabelWidthNgui(Font font, FontStyle style, float languageScale, bool isQuestion)
        {
            float fallback = isQuestion ? AutoTimerDefaultQuestionLabelWidth : AutoTimerDefaultOrdinaryLabelWidth;
            if (font == null) return fallback;
            var settings = new TextGenerationSettings
            {
                font = font,
                fontSize = AutoTimerLabelFontSize,
                fontStyle = style,
                scaleFactor = 1f,
                lineSpacing = 1f,
                richText = false,
                resizeTextForBestFit = false,
                textAnchor = TextAnchor.MiddleCenter,
                horizontalOverflow = HorizontalWrapMode.Overflow,
                verticalOverflow = VerticalWrapMode.Overflow,
                generationExtents = Vector2.zero,
                pivot = new Vector2(0.5f, 0.5f),
                updateBounds = false,
            };
            var generator = new TextGenerator();
            float rawWidth = generator.GetPreferredWidth("AUTO", settings);
            if (rawWidth <= 1f) return fallback;
            // "AUTO" has 3 inter-character tracking gaps of mSpacingX = -1.
            float trackedWidth = Mathf.Max(1f, rawWidth + 3f * AutoTimerLabelTracking);
            return trackedWidth * languageScale;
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
            if (autoTimerVisual?.Root == null) return;

            autoTimerVisual.Root.transform.SetParent(targetButton.transform, false);
            autoTimerVisual.Root.transform.SetAsLastSibling();

            RefreshAutoTimerVisual(autoTimerVisual, currentFont, showAutoLabel);

            if (autoTimerVisual.FillImage != null)
            {
                autoTimerVisual.FillImage.fillAmount = 1f;
            }

            autoTimerVisual.Root.SetActive(true);
        }

        private void ApplyAutoTimerModeVisuals(bool showAutoLabel)
        {
            if (autoTimerVisual == null) return;
            RefreshAutoTimerVisual(autoTimerVisual, currentFont, showAutoLabel);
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

            if (autoTimerVisual?.Root == null || !autoTimerVisual.Root.activeSelf ||
                autoTimerVisual.Root.transform.parent != targetButton.transform)
            {
                ShowAutoTimerOnButton(targetButton, showAutoLabel);
            }
            else if (autoTimerVisual.ShowAutoLabel != showAutoLabel)
            {
                ApplyAutoTimerModeVisuals(showAutoLabel);
            }

            if (autoTimerVisual?.FillImage != null)
            {
                autoTimerVisual.FillImage.fillAmount = Mathf.Clamp01(remainingRatio);
            }
        }

        internal void HideExportAutoCountdown()
        {
            HideAutoTimer();
        }

        private void HideAutoTimer()
        {
            if (autoTimerVisual?.Root == null) return;

            autoTimerVisual.Root.SetActive(false);
            if (autoTimerVisual.Root.transform.parent != transform)
            {
                autoTimerVisual.Root.transform.SetParent(transform, false);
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

        private static void ConfigureButtonTextLayout(Text label)
        {
            if (label == null) return;

            label.fontSize = LabelSize;
            label.resizeTextForBestFit = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.lineSpacing = 1f;
            label.color = OfficialOptionTextColor;
            var rt = label.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(.5f, .5f);
            rt.anchoredPosition = new Vector2(0, 4);
            rt.sizeDelta = LabelBox;
        }

        private void FitOptionText(Text label, PreparsedRichText parsed, out int chosenSizeNgui, out float labelScale)
        {
            bool jp = mainControl.textArea != null && mainControl.textArea.IsJapaneseReferenceFontActive;
            float languageScale = jp ? .95f : 1f;
            label.fontSize = LabelSize;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.text = TextArea.WrapCjkSpaces(label, parsed.ProcessedText);
            int largestSpan = 0;
            foreach (System.Text.RegularExpressions.Match tag in
                     System.Text.RegularExpressions.Regex.Matches(label.text, @"(?i)<size=(\d+)>"))
            {
                if (int.TryParse(tag.Groups[1].Value, out int spanSize))
                    largestSpan = Mathf.Max(largestSpan, spanSize);
            }
            bool sized = largestSpan > 0;
            // MXPhoneticText retries in two-unit steps. Let explicit size spans shrink with
            // the whole run, or their absolute UGUI sizes could overflow at every step.
            var generator = label.cachedTextGeneratorForLayout;
            float scale = 1f;
            chosenSizeNgui = LabelSize;
            for (int size = LabelSize; size >= 2; size -= 2)
            {
                chosenSizeNgui = size;
                scale = sized ? (float)size / LabelSize : TextArea.SetLabelEm(label, size * languageScale);
                if (sized)
                {
                    label.fontSize = Mathf.RoundToInt(LabelSize * languageScale);
                    label.rectTransform.localScale = Vector3.one * scale;
                }
                var box = LabelBox / scale;
                // Tracking is applied after UGUI layout. Include its width when testing
                // a single line, without widening the actual hit area.
                float tracking = languageScale / scale;
                float gaps = Mathf.Max(0, parsed.VisibleLength - 1);
                float width = generator.GetPreferredWidth(label.text, label.GetGenerationSettings(Vector2.zero))
                    / label.pixelsPerUnit;
                label.rectTransform.sizeDelta = box;
                if (width - gaps * tracking <= box.x && label.text.IndexOf('\n') < 0)
                {
                    // UGUI includes leading in preferredHeight. Compare the em for a single
                    // line so that a larger tagged word never ends up smaller than the default.
                    label.horizontalOverflow = HorizontalWrapMode.Overflow;
                    if (largestSpan <= box.y) break;
                    continue;
                }
                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                var settings = label.GetGenerationSettings(box);
                if (generator.GetPreferredHeight(label.text, settings) / label.pixelsPerUnit <= box.y) break;
            }
            labelScale = scale;
            TextTrackingEffect.Apply(label, -languageScale / scale);
            // JP 11020: all four sampled lines with a final full stop have the same
            // optical bearing and baseline delta from UGUI. Scale it with the face.
            bool fullStop = jp && parsed.GetVisibleChar(parsed.VisibleLength - 1) == '。'
                && label.horizontalOverflow == HorizontalWrapMode.Overflow;
            float em = label.fontSize * scale;
            label.rectTransform.anchoredPosition = new Vector2(fullStop ? em / 6f : 0, 4f + (jp ? .04f * em : 0));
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
            FitOptionText(label, host.Preparsed, out host.ChosenSizeNgui, out host.LabelScale);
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

            var extents = label.rectTransform.sizeDelta;
            if (extents.x <= 1f || extents.y <= 1f) return;

            var gen = label.cachedTextGeneratorForLayout;
            var settings = label.GetGenerationSettings(extents);
            gen.Populate(currentText, settings);

            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0)
            {
                return;
            }

            var ppu = label.pixelsPerUnit > 0f ? label.pixelsPerUnit : 1f;
            var effectiveBodySize = label.fontSize;
            var jp = mainControl != null && mainControl.textArea != null && mainControl.textArea.IsJapaneseReferenceFontActive;
            var languageScale = jp ? .95f : 1f;
            var labelScale = Mathf.Max(0.05f, host.LabelScale);
            var rubyUnit = languageScale / labelScale;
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
                var spanWidth = Mathf.Max(startInfo.charWidth / ppu, rightX - leftX);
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
                            var first = lines[li].startCharIdx;
                            var last = li + 1 < lineCount ? lines[li + 1].startCharIdx : gen.characterCountVisible;
                            float middle = (startRaw + Mathf.Min(endRaw, last - 1)) * .5f;
                            float tracking = -languageScale / labelScale;
                            centerX += (middle - (first + last - 1) * .5f) * tracking;
                            break;
                        }
                    }
                }

                var rubyText = GetOrCreateOptionRubyText(host, activeIdx++);
                rubyText.text = span.RubyText;
                TextArea.ApplyFont(rubyText, currentFont != null ? currentFont : label.font, FontStyle.Normal);
                rubyText.color = label.color;
                TextArea.FitPhoneticLabel(rubyText, host.ChosenSizeNgui, LabelSize, rubyUnit, spanWidth, languageScale);
                var rubyY = TextArea.ResolveRubyY(rubyText, label, gen, startInfo, endInfo, effectiveBodySize, topY + 1f, true);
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

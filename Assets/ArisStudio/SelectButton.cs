using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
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
        private bool staticTextLayoutsConfigured;
        private Coroutine autoSelectCoroutine;
        private Coroutine selectAnimationCoroutine;
        private Font currentFont;

        public event Action<string> OnOptionSelected;

        private readonly List<string> optionTargets = new List<string>();
        private readonly List<string> optionLabels = new List<string>();
        private readonly List<Button> activeButtons = new List<Button>();
        private readonly List<Vector3> activeBaseScales = new List<Vector3>();
        private readonly List<Button> dynamicButtons = new List<Button>();
        private readonly List<Text> dynamicTexts = new List<Text>();

        private const float WaitSelectTime = 3f;
        private const float SelectPressDuration = 0.06f;
        private const float SelectExpandFadeDuration = 0.22f;
        private const float DynamicDefaultSpacing = 125f;
        private const float DynamicMaxSpan = 680f;
        private const float DynamicCenterY = 100f;
        private const float TextHorizontalPadding = 40f;
        private const float TextVerticalPadding = 6f;
        private const float FallbackMaxTextWidth = 1260f;
        private const float FallbackMaxTextHeight = 88f;
        private const int BestFitMinSize = 26;
        private const int BestFitMaxSize = 40;
        private const float ButtonColorFadeDuration = 0.08f;
        private static readonly Color HoverHighlightColor = new Color(0.90f, 0.96f, 1.00f, 1f);
        private static readonly Color PressedHighlightColor = new Color(0.80f, 0.89f, 0.96f, 1f);

        private void Awake()
        {
            ConfigureStaticButtonTextLayouts();
        }

        private void Update()
        {
            if (!isSelecting) return;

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
            if (!isSelecting || i < 1 || i > optionTargets.Count) return;

            isSelecting = false;
            if (autoSelectCoroutine != null)
            {
                StopCoroutine(autoSelectCoroutine);
                autoSelectCoroutine = null;
            }

            if (selectAnimationCoroutine != null)
            {
                StopCoroutine(selectAnimationCoroutine);
                selectAnimationCoroutine = null;
            }

            var selectedText = GetOptionText(i - 1);
            if (!string.IsNullOrEmpty(selectedText))
            {
                OnOptionSelected?.Invoke(selectedText);
            }

            if (selectSound != null)
            {
                selectSound.Play();
            }

            SetActiveButtonsClickAnimating(true);
            selectAnimationCoroutine = StartCoroutine(SelectAndWait(i));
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

        private IEnumerator WaitAndSelect(int i)
        {
            yield return new WaitForSeconds(WaitSelectTime);
            autoSelectCoroutine = null;
            Select(i);
        }

        private IEnumerator SelectAndWait(int i)
        {
            var index = i - 1;
            var targetName = optionTargets[index];
            var clickedButton = index >= 0 && index < activeButtons.Count ? activeButtons[index] : null;
            var baseScale = index >= 0 && index < activeBaseScales.Count ? activeBaseScales[index] : Vector3.one;

            if (clickedButton != null)
            {
                var canvasGroup = clickedButton.GetComponent<CanvasGroup>() ?? clickedButton.gameObject.AddComponent<CanvasGroup>();
                canvasGroup.alpha = 1f;

                var buttonTransform = clickedButton.transform;
                var pressScale = baseScale * 0.96f;
                var expandScale = baseScale * 1.08f;

                var elapsed = 0f;
                while (elapsed < SelectPressDuration)
                {
                    elapsed += Time.unscaledDeltaTime;
                    var t = Mathf.Clamp01(elapsed / SelectPressDuration);
                    buttonTransform.localScale = Vector3.Lerp(baseScale, pressScale, t);
                    yield return null;
                }

                elapsed = 0f;
                while (elapsed < SelectExpandFadeDuration)
                {
                    elapsed += Time.unscaledDeltaTime;
                    var t = Mathf.Clamp01(elapsed / SelectExpandFadeDuration);
                    var easeOut = 1f - (1f - t) * (1f - t);
                    buttonTransform.localScale = Vector3.Lerp(pressScale, expandScale, easeOut);
                    canvasGroup.alpha = 1f - easeOut;
                    yield return null;
                }

                buttonTransform.localScale = baseScale;
                canvasGroup.alpha = 1f;
            }

            ResetActiveButtonsInteractionState();
            selectAnimationCoroutine = null;
            mainControl.SetSelect(targetName);
            Initialize();
        }

        public void SetFont(Font f)
        {
            if (f == null) return;

            currentFont = f;
            if (text1 != null) text1.font = f;
            if (text21 != null) text21.font = f;
            if (text22 != null) text22.font = f;
            if (text31 != null) text31.font = f;
            if (text32 != null) text32.font = f;
            if (text33 != null) text33.font = f;

            for (var i = 0; i < dynamicTexts.Count; i++)
            {
                if (dynamicTexts[i] != null)
                {
                    dynamicTexts[i].font = f;
                }
            }
        }

        public void Initialize()
        {
            ConfigureStaticButtonTextLayouts();
            isSelecting = false;
            if (autoSelectCoroutine != null)
            {
                StopCoroutine(autoSelectCoroutine);
                autoSelectCoroutine = null;
            }

            if (selectAnimationCoroutine != null)
            {
                StopCoroutine(selectAnimationCoroutine);
                selectAnimationCoroutine = null;
            }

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

        private static void ResetButtonVisualState(Button btn)
        {
            if (btn == null) return;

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

        public bool SelectCommandWithSelect(int i, string selectCommand)
        {
            if (!SelectCommand(selectCommand))
            {
                return false;
            }

            autoSelectCoroutine = StartCoroutine(WaitAndSelect(i));
            return true;
        }

        public bool SelectCommand(string selectCommand)
        {
            Initialize();

            if (string.IsNullOrEmpty(selectCommand))
            {
                Debug.LogWarning("[ArisStudio] Malformed button command: empty command.");
                return false;
            }

            var l = selectCommand.Split('`');
            var optionCount = (l.Length - 1) / 4;
            if (optionCount <= 0)
            {
                Debug.LogWarning($"[ArisStudio] Malformed button command (0 options): {selectCommand}");
                return false;
            }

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
            return true;
        }

        private static string FormatOptionText(string optionText)
        {
            return string.IsNullOrEmpty(optionText) ? string.Empty : optionText.Replace("<br>", "\n");
        }

        private void RegisterLegacyOption(Button btn, Text label, string optionText, string targetName)
        {
            if (btn == null || label == null) return;

            var formattedText = FormatOptionText(optionText);
            label.text = formattedText;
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
                var formattedText = FormatOptionText(tokens[1 + i * 4]);

                label.text = formattedText;
                rt.anchoredPosition = new Vector2(0f, startY - i * spacing);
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

                var btn = cloneGo.GetComponent<Button>();
                var txt = cloneGo.GetComponentInChildren<Text>(true);
                if (txt != null)
                {
                    if (currentFont != null)
                    {
                        txt.font = currentFont;
                    }

                    ConfigureButtonTextLayout(txt);
                }

                // Replace persistent scene-serialized onClick calls (which point to Select(1)).
                btn.onClick = new Button.ButtonClickedEvent();
                var capturedIndex = cloneIndex;
                btn.onClick.AddListener(() => Select(capturedIndex));

                ConfigureButtonInteraction(btn);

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
        }

        private static void ConfigureButtonInteraction(Button btn)
        {
            if (btn == null) return;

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

            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = BestFitMinSize;
            label.resizeTextMaxSize = BestFitMaxSize;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.lineSpacing = 1.0f;

            var rt = label.rectTransform;
            if (rt == null) return;

            if (rt.anchorMin == Vector2.zero && rt.anchorMax == Vector2.one)
            {
                rt.offsetMin = new Vector2(TextHorizontalPadding, TextVerticalPadding);
                rt.offsetMax = new Vector2(-TextHorizontalPadding, -TextVerticalPadding);
            }
            else
            {
                rt.sizeDelta = new Vector2(
                    Mathf.Min(rt.sizeDelta.x, FallbackMaxTextWidth),
                    Mathf.Min(rt.sizeDelta.y, FallbackMaxTextHeight));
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
                if (isAnimatingClick) return;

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
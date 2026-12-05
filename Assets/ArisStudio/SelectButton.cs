using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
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
        private Font currentFont;

        private readonly List<string> optionTargets = new List<string>();
        private readonly List<Button> activeButtons = new List<Button>();
        private readonly List<Vector3> activeBaseScales = new List<Vector3>();
        private readonly List<Button> dynamicButtons = new List<Button>();
        private readonly List<Text> dynamicTexts = new List<Text>();

        private const float WaitSelectTime = 3f;
        private const float SelectWaitTime = 0.3f;
        private const float DynamicDefaultSpacing = 125f;
        private const float DynamicMaxSpan = 680f;
        private const float DynamicCenterY = 100f;
        private const float TextHorizontalPadding = 40f;
        private const float TextVerticalPadding = 6f;
        private const float FallbackMaxTextWidth = 1260f;
        private const float FallbackMaxTextHeight = 88f;
        private const int BestFitMinSize = 26;
        private const int BestFitMaxSize = 40;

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

            selectSound.Play();
            StartCoroutine(SelectAndWait(i));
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
            if (index >= 0 && index < activeButtons.Count && activeButtons[index] != null)
            {
                activeButtons[index].transform.localScale = activeBaseScales[index] * 0.9f;
            }

            yield return new WaitForSeconds(SelectWaitTime);

            var targetName = optionTargets[index];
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

            ResetVisualButtons();
        }

        private void ResetVisualButtons()
        {
            optionTargets.Clear();
            activeButtons.Clear();
            activeBaseScales.Clear();

            button1.gameObject.SetActive(false);
            button21.gameObject.SetActive(false);
            button22.gameObject.SetActive(false);
            button31.gameObject.SetActive(false);
            button32.gameObject.SetActive(false);
            button33.gameObject.SetActive(false);

            button1.transform.localScale = Vector3.one;
            button21.transform.localScale = Vector3.one;
            button22.transform.localScale = Vector3.one;
            button31.transform.localScale = Vector3.one;
            button32.transform.localScale = Vector3.one;
            button33.transform.localScale = Vector3.one;

            for (var i = 0; i < dynamicButtons.Count; i++)
            {
                if (dynamicButtons[i] != null)
                {
                    dynamicButtons[i].gameObject.SetActive(false);
                    dynamicButtons[i].transform.localScale = Vector3.one;
                }
            }
        }

        public void SelectCommandWithSelect(int i, string selectCommand)
        {
            SelectCommand(selectCommand);
            autoSelectCoroutine = StartCoroutine(WaitAndSelect(i));
        }

        public void SelectCommand(string selectCommand)
        {
            Initialize();

            var l = selectCommand.Split('`');
            var optionCount = (l.Length - 1) / 4;
            if (optionCount <= 0) return;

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

            isSelecting = true;
        }

        private void RegisterLegacyOption(Button btn, Text label, string optionText, string targetName)
        {
            label.text = optionText;
            btn.transform.localScale = Vector3.one;
            btn.gameObject.SetActive(true);

            optionTargets.Add(targetName);
            activeButtons.Add(btn);
            activeBaseScales.Add(Vector3.one);
        }

        private void SetupDynamicOptions(string[] tokens, int optionCount)
        {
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
                var rt = btn.GetComponent<RectTransform>();

                label.text = tokens[1 + i * 4];
                rt.anchoredPosition = new Vector2(0f, startY - i * spacing);
                rt.localScale = baseScale;
                btn.gameObject.SetActive(true);

                optionTargets.Add(tokens[3 + i * 4]);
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
    }
}
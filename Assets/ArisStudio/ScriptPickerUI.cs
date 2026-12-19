using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    using UiImage = UnityEngine.UI.Image;

    public class ScriptPickerUI : MonoBehaviour
    {
        private const string PlaceholderText = "Enter or select script (0Txt)...";
        private const string EmptyMatchText = "No matching script in 0Txt";
        private const string ArrowDownGlyph = "▼";
        private const string ArrowUpGlyph = "▲";

        private const float InputBarWidth = 720f;
        private const float InputBarHeight = 84f;
        private const float InputBarPosY = 290f;
        private const float ToggleButtonWidth = 68f;
        private const float InputTextLeftPadding = 18f;
        private const float InputTextRightPadding = 78f;
        private const float InputTextVerticalPadding = 6f;

        private const float ActionRowPosY = 140f;
        private const float ActionButtonWidth = 340f;
        private const float ActionButtonHeight = 76f;
        private const float ActionButtonOffsetX = 190f;
        private const float CenteredActionButtonWidth = 400f;

        private const float PopupPosY = 206f;
        private const float PopupWidth = 720f;
        private const float PopupRowHeight = 52f;
        private const float PopupVerticalPadding = 16f;
        private const float PopupMinHeight = 68f;
        private const float PopupMaxHeight = 340f;

        private static readonly Color ToggleNormalColor = new Color(220f / 255f, 234f / 255f, 245f / 255f, 1f);
        private static readonly Color ToggleHoverColor = new Color(197f / 255f, 222f / 255f, 242f / 255f, 1f);
        private static readonly Color TogglePressedColor = new Color(176f / 255f, 210f / 255f, 238f / 255f, 1f);
        private static readonly Color ToggleDividerColor = new Color(168f / 255f, 196f / 255f, 220f / 255f, 1f);
        private static readonly Color DarkSlateTextColor = new Color(43f / 255f, 61f / 255f, 82f / 255f, 1f);

        private static readonly Color PopupBorderColor = new Color(74f / 255f, 116f / 255f, 158f / 255f, 1f);
        private static readonly Color PopupShadowColor = new Color(24f / 255f, 38f / 255f, 54f / 255f, 0.25f);
        private static readonly Color RowNormalColor = Color.white;
        private static readonly Color RowHoverColor = new Color(234f / 255f, 243f / 255f, 250f / 255f, 1f);
        private static readonly Color RowPressedColor = new Color(212f / 255f, 231f / 255f, 247f / 255f, 1f);
        private static readonly Color RowSelectedColor = new Color(220f / 255f, 234f / 255f, 245f / 255f, 1f);
        private static readonly Color RowSelectedHoverColor = new Color(197f / 255f, 222f / 255f, 242f / 255f, 1f);
        private static readonly Color RowSelectedTextColor = new Color(31f / 255f, 58f / 255f, 86f / 255f, 1f);
        private static readonly Color MutedEmptyTextColor = new Color(110f / 255f, 129f / 255f, 150f / 255f, 1f);

        private MainControl mainControl;
        private InputField loadTxtInputField;
        private Transform settingRunTransform;
        private Button dropdownToggleButton;
        private Text dropdownToggleArrowText;
        private Button browseButton;

        private GameObject comboBlockerGo;
        private RectTransform popupContainerRect;
        private ScrollRect popupScrollRect;
        private RectTransform popupContentRect;

        private Func<string> getTxtRootPath;
        private Action playClickSfx;
        private TextArea subscribedTextArea;

        private readonly List<string> scriptEntries = new List<string>();
        private readonly List<string> currentPopupEntries = new List<string>();
        private readonly List<GameObject> popupRowObjects = new List<GameObject>();
        private readonly List<RowBinding> popupRowBindings = new List<RowBinding>();

        private bool isInitialized;
        private bool suppressInputFilter;
        private bool isPopupOpen;
        private bool showAllInOpenPopup;

        private sealed class RowBinding
        {
            public string Entry;
            public Button Button;
            public Text Label;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const int OfnExplorer = 0x00080000;
        private const int OfnFileMustExist = 0x00001000;
        private const int OfnPathMustExist = 0x00000800;
        private const int OfnNoChangeDir = 0x00000008;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public IntPtr lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
#endif

        public void Initialize(
            MainControl owner,
            InputField inputField,
            GameObject settingArea,
            Func<string> txtRootPathProvider,
            Action clickSfxCallback)
        {
            if (isInitialized)
            {
                return;
            }

            mainControl = owner;
            loadTxtInputField = inputField;
            getTxtRootPath = txtRootPathProvider;
            playClickSfx = clickSfxCallback;

            settingRunTransform = ResolveSettingRunTransform(settingArea, inputField);
            if (settingRunTransform == null)
            {
                return;
            }

            isInitialized = true;

            RemoveLegacyScriptDropdown(settingRunTransform);
            BuildAndLayoutControls(settingRunTransform);

            if (loadTxtInputField != null)
            {
                loadTxtInputField.onValueChanged.AddListener(OnInputFieldChanged);
            }

            subscribedTextArea = mainControl != null && mainControl.textArea != null
                ? mainControl.textArea
                : FindObjectOfType<TextArea>(true);
            if (subscribedTextArea != null)
            {
                subscribedTextArea.OnUiFontChanged += ApplyFontToControls;
            }

            var watcher = settingRunTransform.GetComponent<SettingRunActivationWatcher>() ??
                          settingRunTransform.gameObject.AddComponent<SettingRunActivationWatcher>();
            watcher.SetCallbacks(RefreshScriptList, ClosePopup);

            RefreshScriptList();
        }

        public void RefreshScriptList()
        {
            RefreshScriptEntries();

            if (isPopupOpen)
            {
                var entriesToShow = showAllInOpenPopup
                    ? scriptEntries
                    : FilterEntries(loadTxtInputField != null ? loadTxtInputField.text : string.Empty);
                PopulatePopupRows(entriesToShow);
            }

            SyncDropdownToInput(loadTxtInputField != null ? loadTxtInputField.text : string.Empty);
        }

        public void SyncDropdownToInput(string inputValue)
        {
            SyncPlaceholderVisibility();
            UpdatePopupRowHighlights(inputValue);
        }

        public void SyncDropdownToText(string inputValue)
        {
            SyncDropdownToInput(inputValue);
        }

        public bool IsPopupOpen => isPopupOpen;
        public int LastEscapeConsumedFrame { get; private set; } = -1;

        private void Update()
        {
            if (isPopupOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                LastEscapeConsumedFrame = Time.frameCount;
                ClosePopup();
            }
        }

        private void OnDestroy()
        {
            if (loadTxtInputField != null)
            {
                loadTxtInputField.onValueChanged.RemoveListener(OnInputFieldChanged);
            }

            if (subscribedTextArea != null)
            {
                subscribedTextArea.OnUiFontChanged -= ApplyFontToControls;
                subscribedTextArea = null;
            }
        }

        private void BuildAndLayoutControls(Transform settingRun)
        {
            ConfigureInputFieldAndToggle(settingRun);
            LayoutActionButtons(settingRun);
            BuildSearchablePopup(settingRun);
            ApplyFontToControls(ResolveUiFont());
        }

        private void ConfigureInputFieldAndToggle(Transform settingRun)
        {
            if (loadTxtInputField == null)
            {
                return;
            }

            var inputRt = loadTxtInputField.GetComponent<RectTransform>();
            if (inputRt != null)
            {
                inputRt.anchorMin = new Vector2(0.5f, 0.5f);
                inputRt.anchorMax = new Vector2(0.5f, 0.5f);
                inputRt.pivot = new Vector2(0.5f, 1f);
                inputRt.anchoredPosition = new Vector2(0f, InputBarPosY);
                inputRt.sizeDelta = new Vector2(InputBarWidth, InputBarHeight);
                inputRt.localScale = Vector3.one;
            }

            var uiFont = ResolveUiFont();
            ConfigureInputTextElement(loadTxtInputField.textComponent, uiFont, HorizontalWrapMode.Overflow, null);

            var placeholderText = loadTxtInputField.placeholder as Text;
            if (placeholderText != null)
            {
                placeholderText.gameObject.SetActive(true);
                ConfigureInputTextElement(placeholderText, uiFont, HorizontalWrapMode.Wrap, PlaceholderText);
            }
            else if (loadTxtInputField.placeholder != null)
            {
                loadTxtInputField.placeholder.gameObject.SetActive(true);
            }

            SyncPlaceholderVisibility();

            BuildDockedToggleButton(loadTxtInputField.transform, uiFont);

            // Keep InputField before ActionButtons and ScreenSetting for predictable draw order.
            if (inputRt != null && inputRt.parent == settingRun)
            {
                inputRt.SetSiblingIndex(0);
            }
        }

        private static void ConfigureInputTextElement(
            Text textElement,
            Font uiFont,
            HorizontalWrapMode horizontalOverflow,
            string overrideText)
        {
            if (textElement == null)
            {
                return;
            }

            var rt = textElement.rectTransform;
            if (rt != null)
            {
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = new Vector2(InputTextLeftPadding, InputTextVerticalPadding);
                rt.offsetMax = new Vector2(-InputTextRightPadding, -InputTextVerticalPadding);
                rt.localScale = Vector3.one;
            }

            if (uiFont != null)
            {
                TextArea.ApplyFont(textElement, uiFont);
            }

            textElement.resizeTextForBestFit = false;
            textElement.fontSize = 32;
            textElement.alignment = TextAnchor.MiddleLeft;
            textElement.horizontalOverflow = horizontalOverflow;
            textElement.verticalOverflow = VerticalWrapMode.Overflow;

            if (overrideText != null)
            {
                textElement.text = overrideText;
            }
        }

        private void BuildDockedToggleButton(Transform inputFieldTransform, Font uiFont)
        {
            var existingToggleTf = inputFieldTransform.Find("DropdownToggleButton");
            GameObject toggleGo;
            if (existingToggleTf != null)
            {
                toggleGo = existingToggleTf.gameObject;
            }
            else
            {
                toggleGo = new GameObject("DropdownToggleButton", typeof(RectTransform), typeof(UiImage), typeof(Button));
                toggleGo.transform.SetParent(inputFieldTransform, false);
            }

            var toggleRt = toggleGo.GetComponent<RectTransform>();
            toggleRt.anchorMin = new Vector2(1f, 0f);
            toggleRt.anchorMax = new Vector2(1f, 1f);
            toggleRt.pivot = new Vector2(1f, 0.5f);
            toggleRt.anchoredPosition = Vector2.zero;
            toggleRt.sizeDelta = new Vector2(ToggleButtonWidth, 0f);
            toggleRt.localScale = Vector3.one;
            toggleRt.SetAsLastSibling();

            var toggleBg = toggleGo.GetComponent<UiImage>();
            toggleBg.color = Color.white;
            toggleBg.raycastTarget = true;

            dropdownToggleButton = toggleGo.GetComponent<Button>();
            dropdownToggleButton.targetGraphic = toggleBg;
            dropdownToggleButton.transition = Selectable.Transition.ColorTint;
            dropdownToggleButton.navigation = new Navigation { mode = Navigation.Mode.None };
            dropdownToggleButton.colors = new ColorBlock
            {
                normalColor = ToggleNormalColor,
                highlightedColor = ToggleHoverColor,
                pressedColor = TogglePressedColor,
                selectedColor = ToggleNormalColor,
                disabledColor = ToggleNormalColor,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            dropdownToggleButton.onClick = new Button.ButtonClickedEvent();
            dropdownToggleButton.onClick.AddListener(OnToggleButtonClicked);

            var dividerTf = toggleGo.transform.Find("LeftDivider");
            GameObject dividerGo;
            if (dividerTf != null)
            {
                dividerGo = dividerTf.gameObject;
            }
            else
            {
                dividerGo = new GameObject("LeftDivider", typeof(RectTransform), typeof(UiImage));
                dividerGo.transform.SetParent(toggleGo.transform, false);
            }

            var dividerRt = dividerGo.GetComponent<RectTransform>();
            dividerRt.anchorMin = new Vector2(0f, 0f);
            dividerRt.anchorMax = new Vector2(0f, 1f);
            dividerRt.pivot = new Vector2(0f, 0.5f);
            dividerRt.anchoredPosition = Vector2.zero;
            dividerRt.sizeDelta = new Vector2(1.5f, 0f);
            dividerRt.localScale = Vector3.one;

            var dividerImg = dividerGo.GetComponent<UiImage>();
            dividerImg.color = ToggleDividerColor;
            dividerImg.raycastTarget = false;

            var arrowTf = toggleGo.transform.Find("ArrowText");
            GameObject arrowGo;
            if (arrowTf != null)
            {
                arrowGo = arrowTf.gameObject;
            }
            else
            {
                arrowGo = new GameObject("ArrowText", typeof(RectTransform), typeof(Text));
                arrowGo.transform.SetParent(toggleGo.transform, false);
            }

            var arrowRt = arrowGo.GetComponent<RectTransform>();
            arrowRt.anchorMin = Vector2.zero;
            arrowRt.anchorMax = Vector2.one;
            arrowRt.pivot = new Vector2(0.5f, 0.5f);
            arrowRt.offsetMin = Vector2.zero;
            arrowRt.offsetMax = Vector2.zero;
            arrowRt.localScale = Vector3.one;

            dropdownToggleArrowText = arrowGo.GetComponent<Text>();
            if (uiFont != null)
            {
                TextArea.ApplyFont(dropdownToggleArrowText, uiFont);
            }
            dropdownToggleArrowText.text = ArrowDownGlyph;
            dropdownToggleArrowText.fontSize = 24;
            dropdownToggleArrowText.alignment = TextAnchor.MiddleCenter;
            dropdownToggleArrowText.color = DarkSlateTextColor;
            dropdownToggleArrowText.horizontalOverflow = HorizontalWrapMode.Overflow;
            dropdownToggleArrowText.verticalOverflow = VerticalWrapMode.Overflow;
            dropdownToggleArrowText.raycastTarget = false;
        }

        private void LayoutActionButtons(Transform settingRun)
        {
            var loadButtonTf = settingRun.Find("LoadTxtButton");
            if (loadButtonTf == null)
            {
                return;
            }

            var isBrowseSupported = IsWindowsPlatform();
            var loadRt = loadButtonTf.GetComponent<RectTransform>();
            if (loadRt != null)
            {
                loadRt.anchorMin = new Vector2(0.5f, 0.5f);
                loadRt.anchorMax = new Vector2(0.5f, 0.5f);
                loadRt.pivot = new Vector2(0.5f, 0.5f);
                loadRt.anchoredPosition = isBrowseSupported
                    ? new Vector2(-ActionButtonOffsetX, ActionRowPosY)
                    : new Vector2(0f, ActionRowPosY);
                loadRt.sizeDelta = isBrowseSupported
                    ? new Vector2(ActionButtonWidth, ActionButtonHeight)
                    : new Vector2(CenteredActionButtonWidth, ActionButtonHeight);
                loadRt.localScale = Vector3.one;
            }

            var existingBrowseTf = settingRun.Find("BrowseButton");
            GameObject browseGo;
            if (existingBrowseTf != null)
            {
                browseGo = existingBrowseTf.gameObject;
            }
            else
            {
                browseGo = Instantiate(loadButtonTf.gameObject, settingRun);
                browseGo.name = "BrowseButton";
            }

            browseGo.transform.SetSiblingIndex(loadButtonTf.GetSiblingIndex() + 1);

            var browseRt = browseGo.GetComponent<RectTransform>();
            if (browseRt != null)
            {
                browseRt.anchorMin = new Vector2(0.5f, 0.5f);
                browseRt.anchorMax = new Vector2(0.5f, 0.5f);
                browseRt.pivot = new Vector2(0.5f, 0.5f);
                browseRt.anchoredPosition = new Vector2(ActionButtonOffsetX, ActionRowPosY);
                browseRt.sizeDelta = new Vector2(ActionButtonWidth, ActionButtonHeight);
                browseRt.localScale = Vector3.one;
            }

            var browseLabel = browseGo.GetComponentInChildren<Text>(true);
            if (browseLabel != null)
            {
                browseLabel.gameObject.name = "BrowseButtonText";
                browseLabel.text = "Browse...";
            }

            browseButton = browseGo.GetComponent<Button>();
            if (browseButton != null)
            {
                // Clear persistent scene-serialized onClick cloned from LoadTxtButton.
                browseButton.onClick = new Button.ButtonClickedEvent();
                browseButton.onClick.AddListener(OnBrowseButtonClicked);
            }

            browseGo.SetActive(isBrowseSupported);
        }

        private void BuildSearchablePopup(Transform settingRun)
        {
            var existingBlocker = settingRun.Find("ScriptComboBlocker");
            if (existingBlocker != null)
            {
                Destroy(existingBlocker.gameObject);
            }

            comboBlockerGo = new GameObject("ScriptComboBlocker", typeof(RectTransform), typeof(UiImage), typeof(Button));
            comboBlockerGo.transform.SetParent(settingRun, false);
            comboBlockerGo.transform.SetAsLastSibling();

            // Stretch across the entire canvas while staying centered on SettingRun.
            var blockerRt = comboBlockerGo.GetComponent<RectTransform>();
            blockerRt.anchorMin = Vector2.zero;
            blockerRt.anchorMax = Vector2.one;
            blockerRt.pivot = new Vector2(0.5f, 0.5f);
            blockerRt.anchoredPosition = Vector2.zero;
            blockerRt.sizeDelta = new Vector2(4000f, 4000f);
            blockerRt.localScale = Vector3.one;

            var blockerImg = comboBlockerGo.GetComponent<UiImage>();
            blockerImg.color = new Color(0f, 0f, 0f, 0f);
            blockerImg.raycastTarget = true;

            var blockerBtn = comboBlockerGo.GetComponent<Button>();
            blockerBtn.transition = Selectable.Transition.None;
            blockerBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            blockerBtn.onClick.AddListener(ClosePopup);

            var popupGo = new GameObject(
                "ScriptComboPopup",
                typeof(RectTransform),
                typeof(UiImage),
                typeof(Shadow),
                typeof(Outline),
                typeof(ScrollRect));
            popupGo.transform.SetParent(comboBlockerGo.transform, false);

            popupContainerRect = popupGo.GetComponent<RectTransform>();
            popupContainerRect.anchorMin = new Vector2(0.5f, 0.5f);
            popupContainerRect.anchorMax = new Vector2(0.5f, 0.5f);
            popupContainerRect.pivot = new Vector2(0.5f, 1f);
            popupContainerRect.anchoredPosition = new Vector2(0f, PopupPosY);
            popupContainerRect.sizeDelta = new Vector2(PopupWidth, PopupMinHeight);
            popupContainerRect.localScale = Vector3.one;

            var popupBg = popupGo.GetComponent<UiImage>();
            popupBg.color = Color.white;
            popupBg.raycastTarget = true;

            var popupShadow = popupGo.GetComponent<Shadow>();
            popupShadow.effectColor = PopupShadowColor;
            popupShadow.effectDistance = new Vector2(0f, -4f);

            var popupOutline = popupGo.GetComponent<Outline>();
            popupOutline.effectColor = PopupBorderColor;
            popupOutline.effectDistance = new Vector2(2f, -2f);

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(UiImage), typeof(RectMask2D));
            viewportGo.transform.SetParent(popupGo.transform, false);

            var viewportRt = viewportGo.GetComponent<RectTransform>();
            viewportRt.anchorMin = Vector2.zero;
            viewportRt.anchorMax = Vector2.one;
            viewportRt.pivot = new Vector2(0.5f, 0.5f);
            viewportRt.offsetMin = new Vector2(8f, 8f);
            viewportRt.offsetMax = new Vector2(-8f, -8f);
            viewportRt.localScale = Vector3.one;

            var viewportImg = viewportGo.GetComponent<UiImage>();
            viewportImg.color = Color.clear;
            viewportImg.raycastTarget = true;

            var contentGo = new GameObject(
                "Content",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);

            popupContentRect = contentGo.GetComponent<RectTransform>();
            popupContentRect.anchorMin = new Vector2(0f, 1f);
            popupContentRect.anchorMax = new Vector2(1f, 1f);
            popupContentRect.pivot = new Vector2(0.5f, 1f);
            popupContentRect.anchoredPosition = Vector2.zero;
            popupContentRect.sizeDelta = Vector2.zero;
            popupContentRect.localScale = Vector3.one;

            var layoutGroup = contentGo.GetComponent<VerticalLayoutGroup>();
            layoutGroup.childAlignment = TextAnchor.UpperLeft;
            layoutGroup.childControlWidth = true;
            layoutGroup.childControlHeight = true;
            layoutGroup.childForceExpandWidth = true;
            layoutGroup.childForceExpandHeight = false;
            layoutGroup.spacing = 0f;
            layoutGroup.padding = new RectOffset(0, 0, 0, 0);

            var sizeFitter = contentGo.GetComponent<ContentSizeFitter>();
            sizeFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            sizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            popupScrollRect = popupGo.GetComponent<ScrollRect>();
            popupScrollRect.viewport = viewportRt;
            popupScrollRect.content = popupContentRect;
            popupScrollRect.horizontal = false;
            popupScrollRect.vertical = true;
            popupScrollRect.movementType = ScrollRect.MovementType.Clamped;
            popupScrollRect.inertia = true;
            popupScrollRect.decelerationRate = 0.135f;
            popupScrollRect.scrollSensitivity = 35f;

            comboBlockerGo.SetActive(false);
        }

        private void OnToggleButtonClicked()
        {
            playClickSfx?.Invoke();

            if (isPopupOpen)
            {
                ClosePopup();
                return;
            }

            RefreshScriptEntries();
            showAllInOpenPopup = true;
            OpenPopup(scriptEntries);
        }

        private void OnInputFieldChanged(string value)
        {
            if (suppressInputFilter)
            {
                return;
            }

            if (settingRunTransform == null || !settingRunTransform.gameObject.activeInHierarchy)
            {
                return;
            }

            RefreshScriptEntries();

            var rawValue = value ?? string.Empty;
            var trimmed = rawValue.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                showAllInOpenPopup = true;
                OpenPopup(scriptEntries);
                return;
            }

            var matches = FilterEntries(trimmed);
            if (matches.Count == 0 && (trimmed.IndexOf(':') >= 0 || trimmed.IndexOf('\\') >= 0))
            {
                ClosePopup();
                return;
            }

            showAllInOpenPopup = false;
            OpenPopup(matches);
        }

        private void OpenPopup(IReadOnlyList<string> entriesToShow)
        {
            if (comboBlockerGo == null || popupContainerRect == null)
            {
                return;
            }

            PopulatePopupRows(entriesToShow);

            isPopupOpen = true;
            comboBlockerGo.SetActive(true);
            comboBlockerGo.transform.SetAsLastSibling();
            popupContainerRect.SetAsLastSibling();

            if (dropdownToggleArrowText != null)
            {
                dropdownToggleArrowText.text = ArrowUpGlyph;
            }

            Canvas.ForceUpdateCanvases();
            if (popupContentRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(popupContentRect);
            }
            Canvas.ForceUpdateCanvases();

            if (popupScrollRect != null)
            {
                popupScrollRect.verticalNormalizedPosition = 1f;
            }
        }

        private void ClosePopup()
        {
            isPopupOpen = false;
            showAllInOpenPopup = false;

            if (comboBlockerGo != null && comboBlockerGo.activeSelf)
            {
                comboBlockerGo.SetActive(false);
            }

            if (dropdownToggleArrowText != null)
            {
                dropdownToggleArrowText.text = ArrowDownGlyph;
            }
        }

        private void PopulatePopupRows(IReadOnlyList<string> entriesToShow)
        {
            if (popupContentRect == null || popupContainerRect == null)
            {
                return;
            }

            ClearPopupRows();
            currentPopupEntries.Clear();

            var uiFont = ResolveUiFont();

            if (entriesToShow == null || entriesToShow.Count == 0)
            {
                CreateMutedEmptyRow(uiFont);
                popupContainerRect.sizeDelta = new Vector2(
                    PopupWidth,
                    Mathf.Clamp(PopupRowHeight + PopupVerticalPadding, PopupMinHeight, PopupMaxHeight));
                return;
            }

            for (var i = 0; i < entriesToShow.Count; i++)
            {
                var entry = entriesToShow[i];
                currentPopupEntries.Add(entry);
                CreateCandidateRow(entry, uiFont);
            }

            var targetHeight = Mathf.Clamp(
                entriesToShow.Count * PopupRowHeight + PopupVerticalPadding,
                PopupMinHeight,
                PopupMaxHeight);
            popupContainerRect.sizeDelta = new Vector2(PopupWidth, targetHeight);

            UpdatePopupRowHighlights(loadTxtInputField != null ? loadTxtInputField.text : string.Empty);
        }

        private void CreateCandidateRow(string entry, Font uiFont)
        {
            var rowGo = new GameObject(
                "ScriptOptionRow",
                typeof(RectTransform),
                typeof(LayoutElement),
                typeof(UiImage),
                typeof(Button));
            rowGo.transform.SetParent(popupContentRect, false);
            popupRowObjects.Add(rowGo);

            var layoutElement = rowGo.GetComponent<LayoutElement>();
            layoutElement.minHeight = PopupRowHeight;
            layoutElement.preferredHeight = PopupRowHeight;
            layoutElement.flexibleHeight = 0f;

            var rowBg = rowGo.GetComponent<UiImage>();
            rowBg.color = Color.white;
            rowBg.raycastTarget = true;

            var button = rowGo.GetComponent<Button>();
            button.targetGraphic = rowBg;
            button.transition = Selectable.Transition.ColorTint;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => OnPopupItemClicked(entry));

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(rowGo.transform, false);

            var labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.pivot = new Vector2(0.5f, 0.5f);
            labelRt.offsetMin = new Vector2(16f, 0f);
            labelRt.offsetMax = new Vector2(-16f, 0f);
            labelRt.localScale = Vector3.one;

            var label = labelGo.GetComponent<Text>();
            if (uiFont != null)
            {
                TextArea.ApplyFont(label, uiFont);
            }
            label.text = entry;
            label.fontSize = 26;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 18;
            label.resizeTextMaxSize = 26;
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.color = DarkSlateTextColor;
            label.raycastTarget = false;

            popupRowBindings.Add(new RowBinding
            {
                Entry = entry,
                Button = button,
                Label = label
            });
        }

        private void CreateMutedEmptyRow(Font uiFont)
        {
            var rowGo = new GameObject("EmptyMatchRow", typeof(RectTransform), typeof(LayoutElement));
            rowGo.transform.SetParent(popupContentRect, false);
            popupRowObjects.Add(rowGo);

            var layoutElement = rowGo.GetComponent<LayoutElement>();
            layoutElement.minHeight = PopupRowHeight;
            layoutElement.preferredHeight = PopupRowHeight;
            layoutElement.flexibleHeight = 0f;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(rowGo.transform, false);

            var labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.pivot = new Vector2(0.5f, 0.5f);
            labelRt.offsetMin = new Vector2(16f, 0f);
            labelRt.offsetMax = new Vector2(-16f, 0f);
            labelRt.localScale = Vector3.one;

            var label = labelGo.GetComponent<Text>();
            if (uiFont != null)
            {
                TextArea.ApplyFont(label, uiFont);
            }
            label.text = EmptyMatchText;
            label.fontSize = 24;
            label.fontStyle = FontStyle.Italic;
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.color = MutedEmptyTextColor;
            label.raycastTarget = false;
        }

        private void ClearPopupRows()
        {
            for (var i = 0; i < popupRowObjects.Count; i++)
            {
                if (popupRowObjects[i] != null)
                {
                    Destroy(popupRowObjects[i]);
                }
            }

            popupRowObjects.Clear();
            popupRowBindings.Clear();
        }

        private void UpdatePopupRowHighlights(string inputValue)
        {
            var normalizedInput = Normalize0TxtMatchName(inputValue);
            var font = ResolveUiFont();

            for (var i = 0; i < popupRowBindings.Count; i++)
            {
                var binding = popupRowBindings[i];
                if (binding == null || binding.Button == null || binding.Label == null)
                {
                    continue;
                }

                var isSelected = !string.IsNullOrEmpty(normalizedInput) &&
                                 string.Equals(binding.Entry, normalizedInput, StringComparison.OrdinalIgnoreCase);

                binding.Button.colors = new ColorBlock
                {
                    normalColor = isSelected ? RowSelectedColor : RowNormalColor,
                    highlightedColor = isSelected ? RowSelectedHoverColor : RowHoverColor,
                    pressedColor = RowPressedColor,
                    selectedColor = isSelected ? RowSelectedColor : RowNormalColor,
                    disabledColor = RowNormalColor,
                    colorMultiplier = 1f,
                    fadeDuration = 0.06f
                };

                binding.Label.color = isSelected ? RowSelectedTextColor : DarkSlateTextColor;
                TextArea.ApplyFont(binding.Label, font, isSelected ? FontStyle.Bold : FontStyle.Normal);
            }
        }

        private void OnPopupItemClicked(string item)
        {
            SetInputFieldText(item);
            ClosePopup();
            playClickSfx?.Invoke();
        }

        private void OnBrowseButtonClicked()
        {
            ClosePopup();
            playClickSfx?.Invoke();

            var txtRootDir = getTxtRootPath?.Invoke();
            var selectedPath = OpenWindowsFileDialog(txtRootDir);
            if (string.IsNullOrEmpty(selectedPath))
            {
                return;
            }

            if (TryConvertTo0TxtRelativeName(selectedPath, txtRootDir, out var relativeName))
            {
                RefreshScriptEntries();
                SetInputFieldText(relativeName);
                SyncDropdownToInput(relativeName);
            }
            else
            {
                var fullPath = Path.GetFullPath(selectedPath);
                SetInputFieldText(fullPath);
                SyncDropdownToInput(string.Empty);
            }

            mainControl?.LoadTextData();
        }

        private void SetInputFieldText(string value)
        {
            if (loadTxtInputField == null)
            {
                return;
            }

            suppressInputFilter = true;
            try
            {
                loadTxtInputField.text = value;
                SyncPlaceholderVisibility();
            }
            finally
            {
                suppressInputFilter = false;
            }
        }

        private void SyncPlaceholderVisibility()
        {
            if (loadTxtInputField == null)
            {
                return;
            }

            if (loadTxtInputField.placeholder != null)
            {
                loadTxtInputField.placeholder.enabled = string.IsNullOrEmpty(loadTxtInputField.text);
            }

            loadTxtInputField.ForceLabelUpdate();
        }

        private void RefreshScriptEntries()
        {
            scriptEntries.Clear();
            var scanned = ScanTxtScripts(getTxtRootPath?.Invoke());
            scriptEntries.AddRange(scanned);
        }

        private List<string> FilterEntries(string query)
        {
            var normalizedQuery = (query ?? string.Empty).Trim().Trim('"').Replace('\\', '/');
            if (string.IsNullOrEmpty(normalizedQuery))
            {
                return new List<string>(scriptEntries);
            }

            var results = new List<string>();
            for (var i = 0; i < scriptEntries.Count; i++)
            {
                if (scriptEntries[i].IndexOf(normalizedQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(scriptEntries[i]);
                }
            }

            return results;
        }

        private Font ResolveUiFont()
        {
            if (mainControl != null && mainControl.textArea != null && mainControl.textArea.UiFont != null)
            {
                return mainControl.textArea.UiFont;
            }

            if (subscribedTextArea != null && subscribedTextArea.UiFont != null)
            {
                return subscribedTextArea.UiFont;
            }

            var textArea = FindObjectOfType<TextArea>(true);
            if (textArea != null && textArea.UiFont != null)
            {
                return textArea.UiFont;
            }

            if (loadTxtInputField != null && loadTxtInputField.textComponent != null)
            {
                return loadTxtInputField.textComponent.font;
            }

            return null;
        }

        private void ApplyFontToControls(Font font)
        {
            var targetFont = font ?? ResolveUiFont();
            if (targetFont == null)
            {
                return;
            }

            if (loadTxtInputField != null)
            {
                if (loadTxtInputField.textComponent != null)
                {
                    TextArea.ApplyFont(loadTxtInputField.textComponent, targetFont);
                }

                if (loadTxtInputField.placeholder is Text placeholderText)
                {
                    TextArea.ApplyFont(placeholderText, targetFont);
                }
            }

            if (dropdownToggleArrowText != null)
            {
                TextArea.ApplyFont(dropdownToggleArrowText, targetFont);
            }

            for (var i = 0; i < popupRowBindings.Count; i++)
            {
                var binding = popupRowBindings[i];
                if (binding != null && binding.Label != null)
                {
                    TextArea.ApplyFont(binding.Label, targetFont);
                }
            }
        }

        private static string Normalize0TxtMatchName(string inputValue)
        {
            var trimmed = (inputValue ?? string.Empty).Trim().Trim('"');
            if (string.IsNullOrEmpty(trimmed) || Path.IsPathRooted(trimmed))
            {
                return string.Empty;
            }

            var normalized = trimmed.Replace('\\', '/');
            if (normalized.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring(0, normalized.Length - 4);
            }

            return normalized;
        }

        private static void RemoveLegacyScriptDropdown(Transform settingRun)
        {
            var legacyDropdown = settingRun.Find("ScriptDropdown");
            if (legacyDropdown != null)
            {
                Destroy(legacyDropdown.gameObject);
            }
        }

        private static List<string> ScanTxtScripts(string txtRootDir)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(txtRootDir) || !Directory.Exists(txtRootDir))
            {
                return results;
            }

            var rootFull = Path.GetFullPath(txtRootDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootPrefixWithSep = rootFull + Path.DirectorySeparatorChar;

            string[] files;
            try
            {
                var scripts = new List<string>(Directory.GetFiles(rootFull, "*.txt", SearchOption.AllDirectories));
                scripts.AddRange(Directory.GetFiles(rootFull, "*.asb", SearchOption.AllDirectories));
                files = scripts.ToArray();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ScriptPickerUI] Failed to scan 0Txt directory: {e.Message}");
                return results;
            }

            for (var i = 0; i < files.Length; i++)
            {
                var fullFile = Path.GetFullPath(files[i]);
                if (!fullFile.StartsWith(rootPrefixWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var rel = fullFile.Substring(rootPrefixWithSep.Length).Replace('\\', '/');
                if (rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    rel = rel.Substring(0, rel.Length - 4);
                }

                if (!string.IsNullOrEmpty(rel))
                {
                    results.Add(rel);
                }
            }

            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        private static bool TryConvertTo0TxtRelativeName(string selectedFilePath, string txtRootDir, out string relativeName)
        {
            relativeName = null;
            if (string.IsNullOrEmpty(selectedFilePath) || string.IsNullOrEmpty(txtRootDir))
            {
                return false;
            }

            if (!selectedFilePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
                !selectedFilePath.EndsWith(".asb", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                var rootFull = Path.GetFullPath(txtRootDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var rootPrefix = rootFull + Path.DirectorySeparatorChar;
                var fileFull = Path.GetFullPath(selectedFilePath);

                if (!fileFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var rel = fileFull.Substring(rootPrefix.Length).Replace('\\', '/');
                if (rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    rel = rel.Substring(0, rel.Length - 4);
                }

                if (string.IsNullOrEmpty(rel))
                {
                    return false;
                }

                relativeName = rel;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Transform ResolveSettingRunTransform(GameObject settingArea, InputField inputField)
        {
            if (settingArea != null)
            {
                var direct = settingArea.transform.Find("SettingContent/SettingRun") ??
                             settingArea.transform.Find("SettingRun");
                if (direct != null)
                {
                    return direct;
                }

                var found = FindChildRecursive(settingArea.transform, "SettingRun");
                if (found != null)
                {
                    return found;
                }
            }

            return inputField != null ? inputField.transform.parent : null;
        }

        private static Transform FindChildRecursive(Transform root, string targetName)
        {
            if (root == null)
            {
                return null;
            }

            for (var i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (string.Equals(child.name, targetName, StringComparison.Ordinal))
                {
                    return child;
                }

                var nested = FindChildRecursive(child, targetName);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static bool IsWindowsPlatform()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            return true;
#else
            return false;
#endif
        }

        private static string OpenWindowsFileDialog(string txtRootDir)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            const int maxFileChars = 4096;
            const string filterString = "ArisStudio Script (*.txt, *.asb)\0*.txt;*.asb\0All Files (*.*)\0*.*\0\0";

            var fileBuffer = IntPtr.Zero;
            var filterBuffer = IntPtr.Zero;

            try
            {
                fileBuffer = Marshal.AllocHGlobal(maxFileChars * sizeof(char));
                Marshal.Copy(new short[maxFileChars], 0, fileBuffer, maxFileChars);

                var filterChars = filterString.ToCharArray();
                filterBuffer = Marshal.AllocHGlobal(filterChars.Length * sizeof(char));
                Marshal.Copy(filterChars, 0, filterBuffer, filterChars.Length);

                string initialDir = null;
                if (!string.IsNullOrEmpty(txtRootDir) && Directory.Exists(txtRootDir))
                {
                    initialDir = Path.GetFullPath(txtRootDir);
                }

                var ofn = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = filterBuffer,
                    nFilterIndex = 1,
                    lpstrFile = fileBuffer,
                    nMaxFile = maxFileChars,
                    lpstrInitialDir = initialDir,
                    lpstrTitle = "Select ArisStudio Script",
                    lpstrDefExt = "txt",
                    Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir
                };

                if (!GetOpenFileNameW(ref ofn))
                {
                    return null;
                }

                var selected = Marshal.PtrToStringUni(fileBuffer);
                return string.IsNullOrEmpty(selected) ? null : selected;
            }
            finally
            {
                if (fileBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(fileBuffer);
                }

                if (filterBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(filterBuffer);
                }
            }
#else
            return null;
#endif
        }

        private sealed class SettingRunActivationWatcher : MonoBehaviour
        {
            private Action onEnabledCallback;
            private Action onDisabledCallback;

            public void SetCallbacks(Action onEnabled, Action onDisabled)
            {
                onEnabledCallback = onEnabled;
                onDisabledCallback = onDisabled;
            }

            private void OnEnable()
            {
                onEnabledCallback?.Invoke();
            }

            private void OnDisable()
            {
                onDisabledCallback?.Invoke();
            }
        }
    }
}

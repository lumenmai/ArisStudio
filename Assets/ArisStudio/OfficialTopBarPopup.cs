using System.Collections.Generic;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class OfficialTopBarPopup : MonoBehaviour
    {
        private const string OfficialPopupBg20ResourceName = "Common_Bg_Raius20px";
        private const string OfficialPopupBg10ResourceName = "Common_Bg_Raius10px";
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";
        private const float OfficialSkewDegrees = 10f;

        private static readonly Vector4 PopupBg20Border = new Vector4(20f, 20f, 20f, 20f);
        private static readonly Vector4 PopupBg10Border = new Vector4(11f, 11f, 11f, 11f);

        private static readonly Color MenuPressedBgColor = new Color(21f / 255f, 55f / 255f, 87f / 255f, 1f); // #153757
        private static readonly Color MenuPopupBgColor = new Color(1f, 1f, 1f, 0.94f);
        private static readonly Color MenuItemNormalColor = new Color(44f / 255f, 69f / 255f, 100f / 255f, 1f); // #2C4564
        private static readonly Color MenuItemHoverColor = new Color(59f / 255f, 90f / 255f, 128f / 255f, 1f);
        private static readonly Color MenuItemPressedColor = new Color(29f / 255f, 49f / 255f, 74f / 255f, 1f);

        private static readonly Color ModalBackdropColor = new Color(14f / 255f, 24f / 255f, 38f / 255f, 0.65f);
        private static readonly Color ModalCardBgColor = new Color(245f / 255f, 248f / 255f, 252f / 255f, 0.99f); // #F5F8FC
        private static readonly Color ModalHeaderBgColor = new Color(232f / 255f, 239f / 255f, 247f / 255f, 1f); // #E8EFF7
        private static readonly Color ModalDividerColor = new Color(204f / 255f, 217f / 255f, 232f / 255f, 1f);
        private static readonly Color ModalYellowAccentColor = new Color(1f, 228f / 255f, 1f / 255f, 1f); // #FFE401
        private static readonly Color ModalTitleColor = new Color(44f / 255f, 69f / 255f, 100f / 255f, 1f); // #2C4564
        private static readonly Color ModalBodyColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color CancelBtnNormalColor = new Color(226f / 255f, 234f / 255f, 243f / 255f, 1f);
        private static readonly Color CancelBtnHoverColor = new Color(212f / 255f, 223f / 255f, 236f / 255f, 1f);
        private static readonly Color CancelBtnPressedColor = new Color(192f / 255f, 206f / 255f, 224f / 255f, 1f);
        private static readonly Color ConfirmBtnNormalColor = new Color(84f / 255f, 200f / 255f, 248f / 255f, 1f); // #54C8F8
        private static readonly Color ConfirmBtnHoverColor = new Color(110f / 255f, 212f / 255f, 252f / 255f, 1f);
        private static readonly Color ConfirmBtnPressedColor = new Color(58f / 255f, 174f / 255f, 224f / 255f, 1f);
        private static readonly Color ConfirmBtnTextColor = new Color(24f / 255f, 49f / 255f, 79f / 255f, 1f);

        private MainControl mainControl;
        private SettingMenu settingMenu;
        private GameObject settingArea;
        private SoundFactory soundFactory;
        private Transform frontSideRoot;
        private Transform menuTransform;

        private Button menuButton;
        private UnityEngine.UI.Image menuButtonImage;
        private Text menuButtonLabel;
        private bool hasSavedMenuButtonVisuals;
        private Color savedMenuButtonImageColor;
        private ColorBlock savedMenuButtonColors;
        private Color savedMenuButtonLabelColor;

        private GameObject menuPopupRoot;
        private RectTransform menuPopupPanelRect;
        private GameObject showUiBtnRoot;
        private GameObject skipPopupRoot;
        private Text skipPopupTitleText;
        private Text skipPopupSummaryText;
        private ScrollRect skipPopupScrollRect;

        private Sprite popupBgSprite;
        private Sprite buttonBgSprite;
        private Font currentFont;
        private readonly List<Text> managedTexts = new List<Text>();

        private bool initialized;
        private bool isFrontUiHidden;
        private bool textAreaWasActiveBeforeHide;
        private bool labelWasActiveBeforeHide;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private Rect lastSafeArea;

        public bool IsMenuPopupOpen => menuPopupRoot != null && menuPopupRoot.activeSelf;
        public bool IsSkipPopupOpen => skipPopupRoot != null && skipPopupRoot.activeSelf;
        public bool IsFrontUiHidden => isFrontUiHidden;
        public bool IsAnyModalOrMenuOpen => IsMenuPopupOpen || IsSkipPopupOpen;

        public void Initialize(SettingMenu ownerSettingMenu, GameObject ownerSettingArea, MainControl ownerMainControl = null)
        {
            settingMenu = ownerSettingMenu;
            settingArea = ownerSettingArea;
            if (ownerMainControl != null)
            {
                mainControl = ownerMainControl;
            }
            else if (mainControl == null)
            {
                mainControl = FindObjectOfType<MainControl>(true);
            }

            if (menuTransform == null)
            {
                menuTransform = ownerSettingMenu != null ? ownerSettingMenu.transform : transform;
            }

            if (frontSideRoot == null)
            {
                frontSideRoot = menuTransform != null && menuTransform.parent != null
                    ? menuTransform.parent
                    : GameObject.Find("FrontSide")?.transform;
            }

            if (currentFont == null)
            {
                var textArea = mainControl != null ? mainControl.textArea : FindObjectOfType<TextArea>(true);
                currentFont = textArea != null && textArea.ActiveFont != null
                    ? textArea.ActiveFont
                    : ResolveFallbackFont();
            }

            CacheMenuButtonRefs();

            if (!initialized && frontSideRoot != null)
            {
                EnsureSpritesLoaded();
                BuildMenuPopup();
                BuildShowUiButton();
                BuildSkipPopup();
                initialized = true;
            }

            mainControl?.RegisterTopBarPopup(this);
        }

        private void OnDestroy()
        {
            RestoreMenuButtonVisuals();
            if (popupBgSprite != null)
            {
                Destroy(popupBgSprite);
                popupBgSprite = null;
            }
            if (buttonBgSprite != null && buttonBgSprite != popupBgSprite)
            {
                Destroy(buttonBgSprite);
                buttonBgSprite = null;
            }
        }

        private void Update()
        {
            if (VideoExportController.IsActive)
            {
                if (IsMenuPopupOpen) CloseMenuPopup();
                if (IsSkipPopupOpen) CloseSkipPopup();
                return;
            }

            if (IsMenuPopupOpen)
            {
                UpdateMenuPopupPosition(force: false);

                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.H))
                {
                    OnClickHide();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.S))
                {
                    OnClickSet();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.L))
                {
                    OnClickLog();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.K))
                {
                    OnClickSkip();
                    return;
                }
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (IsSkipPopupOpen)
                {
                    PlayUiClick();
                    CloseSkipPopup();
                    return;
                }

                if (IsMenuPopupOpen)
                {
                    PlayUiClick();
                    CloseMenuPopup();
                    return;
                }

                if (isFrontUiHidden)
                {
                    RestoreFrontUi(playSfx: true);
                }
            }
        }

        public void SetFont(Font font)
        {
            if (font == null) return;
            currentFont = font;
            for (var i = 0; i < managedTexts.Count; i++)
            {
                if (managedTexts[i] != null)
                {
                    managedTexts[i].font = font;
                }
            }
        }

        public void ToggleMenuPopup()
        {
            EnsureInitialized();
            if (IsSkipPopupOpen)
            {
                CloseSkipPopup();
            }

            if (IsMenuPopupOpen)
            {
                CloseMenuPopup();
            }
            else
            {
                OpenMenuPopup();
            }
        }

        public void OpenMenuPopup()
        {
            EnsureInitialized();
            if (menuPopupRoot == null) return;

            if (settingArea != null && settingArea.activeSelf)
            {
                settingArea.SetActive(false);
            }

            if (IsSkipPopupOpen)
            {
                CloseSkipPopup();
            }

            if (menuTransform != null && menuPopupRoot.transform.parent == menuTransform.parent)
            {
                // Keep MenuPopupBackdrop immediately behind Menu so MenuButton stays directly clickable.
                var menuIdx = menuTransform.GetSiblingIndex();
                var popupIdx = menuPopupRoot.transform.GetSiblingIndex();
                if (popupIdx > menuIdx)
                {
                    menuPopupRoot.transform.SetSiblingIndex(menuIdx);
                }
            }

            UpdateMenuPopupPosition(force: true);
            menuPopupRoot.SetActive(true);
            ApplyMenuButtonOpenState(true);
        }

        public void CloseMenuPopup()
        {
            if (menuPopupRoot != null && menuPopupRoot.activeSelf)
            {
                menuPopupRoot.SetActive(false);
            }

            ApplyMenuButtonOpenState(false);
        }

        public void OpenSkipPopup()
        {
            EnsureInitialized();
            CloseMenuPopup();

            if (skipPopupRoot == null) return;

            if (mainControl != null)
            {
                mainControl.SetAuto(false);
                SyncAutoButtonUiOff();
            }

            if (skipPopupTitleText != null)
            {
                skipPopupTitleText.text = mainControl != null
                    ? mainControl.GetSkipPopupTitle()
                    : "跳过剧情";
            }

            if (skipPopupSummaryText != null)
            {
                skipPopupSummaryText.text = mainControl != null
                    ? mainControl.GetSkipPopupSummary()
                    : "确定要跳过当前剧情并直接前往结尾吗？";
            }

            skipPopupRoot.SetActive(true);
            if (skipPopupScrollRect != null)
            {
                Canvas.ForceUpdateCanvases();
                skipPopupScrollRect.verticalNormalizedPosition = 1f;
            }
        }

        public void CloseSkipPopup()
        {
            if (skipPopupRoot != null && skipPopupRoot.activeSelf)
            {
                skipPopupRoot.SetActive(false);
            }
        }

        public void HideFrontUi()
        {
            EnsureInitialized();
            CloseMenuPopup();
            CloseSkipPopup();

            if (isFrontUiHidden) return;

            isFrontUiHidden = true;
            var ta = mainControl != null ? mainControl.textArea : FindObjectOfType<TextArea>(true);
            var lb = mainControl != null ? mainControl.label : FindObjectOfType<Label>(true);

            textAreaWasActiveBeforeHide = ta != null && ta.gameObject.activeSelf;
            labelWasActiveBeforeHide = lb != null && lb.gameObject.activeSelf;

            if (menuTransform != null)
            {
                menuTransform.gameObject.SetActive(false);
            }

            if (ta != null)
            {
                ta.gameObject.SetActive(false);
            }

            if (lb != null)
            {
                lb.gameObject.SetActive(false);
            }

            if (showUiBtnRoot != null)
            {
                showUiBtnRoot.SetActive(true);
            }
        }

        public void RestoreFrontUi(bool playSfx)
        {
            if (showUiBtnRoot != null && showUiBtnRoot.activeSelf)
            {
                showUiBtnRoot.SetActive(false);
            }

            if (!isFrontUiHidden) return;

            isFrontUiHidden = false;
            if (playSfx)
            {
                PlayUiClick();
            }

            var ta = mainControl != null ? mainControl.textArea : FindObjectOfType<TextArea>(true);
            var lb = mainControl != null ? mainControl.label : FindObjectOfType<Label>(true);

            if (menuTransform != null && (mainControl == null || !mainControl.IsUiMenuHiddenByScript))
            {
                menuTransform.gameObject.SetActive(true);
            }

            if (ta != null && textAreaWasActiveBeforeHide && (mainControl == null || !mainControl.IsUiTextHiddenByScript))
            {
                ta.gameObject.SetActive(true);
            }

            if (lb != null && labelWasActiveBeforeHide)
            {
                lb.gameObject.SetActive(true);
            }

            textAreaWasActiveBeforeHide = false;
            labelWasActiveBeforeHide = false;
        }

        public void ResetAll()
        {
            CloseMenuPopup();
            CloseSkipPopup();
            if (showUiBtnRoot != null && showUiBtnRoot.activeSelf)
            {
                showUiBtnRoot.SetActive(false);
            }

            isFrontUiHidden = false;
            textAreaWasActiveBeforeHide = false;
            labelWasActiveBeforeHide = false;
        }

        private void EnsureInitialized()
        {
            if (!initialized)
            {
                Initialize(settingMenu, settingArea, mainControl);
            }
        }

        private void CacheMenuButtonRefs()
        {
            if (menuTransform == null || menuButton != null) return;

            var btnTr = menuTransform.Find("MenuButton");
            if (btnTr == null) return;

            menuButton = btnTr.GetComponent<Button>();
            menuButtonImage = btnTr.GetComponent<UnityEngine.UI.Image>();
            menuButtonLabel = btnTr.GetComponentInChildren<Text>(true);

            if (!hasSavedMenuButtonVisuals)
            {
                if (menuButtonImage != null) savedMenuButtonImageColor = menuButtonImage.color;
                if (menuButton != null) savedMenuButtonColors = menuButton.colors;
                if (menuButtonLabel != null) savedMenuButtonLabelColor = menuButtonLabel.color;
                hasSavedMenuButtonVisuals = true;
            }
        }

        private void ApplyMenuButtonOpenState(bool isOpen)
        {
            CacheMenuButtonRefs();
            if (!hasSavedMenuButtonVisuals) return;

            if (isOpen)
            {
                if (menuButtonImage != null)
                {
                    menuButtonImage.color = MenuPressedBgColor;
                }

                if (menuButton != null)
                {
                    var colors = savedMenuButtonColors;
                    colors.normalColor = Color.white;
                    colors.highlightedColor = new Color(1.08f, 1.08f, 1.08f, 1f);
                    colors.pressedColor = new Color(0.9f, 0.9f, 0.9f, 1f);
                    colors.selectedColor = Color.white;
                    menuButton.colors = colors;
                }

                if (menuButtonLabel != null)
                {
                    menuButtonLabel.color = Color.white;
                }
            }
            else
            {
                RestoreMenuButtonVisuals();
            }
        }

        private void RestoreMenuButtonVisuals()
        {
            if (!hasSavedMenuButtonVisuals) return;
            if (menuButtonImage != null) menuButtonImage.color = savedMenuButtonImageColor;
            if (menuButton != null) menuButton.colors = savedMenuButtonColors;
            if (menuButtonLabel != null) menuButtonLabel.color = savedMenuButtonLabelColor;
        }

        private void EnsureSpritesLoaded()
        {
            if (popupBgSprite == null)
            {
                popupBgSprite = LoadSlicedSprite(OfficialPopupBg20ResourceName, PopupBg20Border)
                                ?? LoadSlicedSprite(OfficialPopupBg10ResourceName, PopupBg10Border);
            }

            if (buttonBgSprite == null)
            {
                buttonBgSprite = LoadSlicedSprite(OfficialPopupBg10ResourceName, PopupBg10Border) ?? popupBgSprite;
            }
        }

        private static Sprite LoadSlicedSprite(string resourceName, Vector4 border)
        {
            var tex = Resources.Load<Texture2D>(resourceName);
            if (tex == null) return null;

            var clamped = border;
            if (clamped.x + clamped.z >= tex.width)
            {
                clamped.x = 0f;
                clamped.z = 0f;
            }
            if (clamped.y + clamped.w >= tex.height)
            {
                clamped.y = 0f;
                clamped.w = 0f;
            }

            return Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                clamped);
        }

        private void BuildMenuPopup()
        {
            var uiLayer = frontSideRoot.gameObject.layer;

            menuPopupRoot = new GameObject("MenuPopupRoot", typeof(RectTransform));
            menuPopupRoot.layer = uiLayer;
            var rootRt = menuPopupRoot.GetComponent<RectTransform>();
            rootRt.SetParent(frontSideRoot, false);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            rootRt.localScale = Vector3.one;

            if (menuTransform != null && menuTransform.parent == frontSideRoot)
            {
                rootRt.SetSiblingIndex(menuTransform.GetSiblingIndex());
            }

            // Full-screen transparent click catcher to dismiss MenuPopup when clicking outside.
            var backdropGo = new GameObject("MenuPopupBackdrop", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            backdropGo.layer = uiLayer;
            var backdropRt = backdropGo.GetComponent<RectTransform>();
            backdropRt.SetParent(rootRt, false);
            backdropRt.anchorMin = Vector2.zero;
            backdropRt.anchorMax = Vector2.one;
            backdropRt.offsetMin = Vector2.zero;
            backdropRt.offsetMax = Vector2.zero;

            var backdropImg = backdropGo.GetComponent<UnityEngine.UI.Image>();
            backdropImg.color = new Color(0f, 0f, 0f, 0f);
            backdropImg.raycastTarget = true;

            var backdropBtn = backdropGo.GetComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.onClick.AddListener(CloseMenuPopup);

            // Dropdown card container positioned beneath MENU button.
            var panelGo = new GameObject("MenuPopup", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            panelGo.layer = uiLayer;
            menuPopupPanelRect = panelGo.GetComponent<RectTransform>();
            menuPopupPanelRect.SetParent(rootRt, false);
            menuPopupPanelRect.anchorMin = new Vector2(1f, 1f);
            menuPopupPanelRect.anchorMax = new Vector2(1f, 1f);
            menuPopupPanelRect.pivot = new Vector2(1f, 1f);
            menuPopupPanelRect.sizeDelta = new Vector2(216f, 272f);
            menuPopupPanelRect.localScale = Vector3.one;

            var panelImg = panelGo.GetComponent<UnityEngine.UI.Image>();
            if (popupBgSprite != null)
            {
                panelImg.sprite = popupBgSprite;
                panelImg.type = UnityEngine.UI.Image.Type.Sliced;
                panelImg.fillCenter = true;
            }
            panelImg.color = MenuPopupBgColor;
            panelImg.raycastTarget = true;

            var panelSkew = panelGo.AddComponent<UiSkewEffect>();
            panelSkew.SkewDegrees = OfficialSkewDegrees;

            var panelShadow = panelGo.AddComponent<Shadow>();
            panelShadow.effectColor = new Color(16f / 255f, 33f / 255f, 48f / 255f, 0.25f);
            panelShadow.effectDistance = new Vector2(0f, -4f);

            // 4 vertical skewed deep-blue buttons: HIDE / SET / LOG / SKIP.
            var buttonLabels = new[] { "HIDE", "SET", "LOG", "SKIP" };
            var buttonActions = new UnityEngine.Events.UnityAction[]
            {
                OnClickHide,
                OnClickSet,
                OnClickLog,
                OnClickSkip
            };

            const float panelHeight = 272f;
            const float topPad = 14f;
            const float btnHeight = 54f;
            const float btnGap = 10f;
            const float btnWidth = 180f;
            var tanSkew = Mathf.Tan(OfficialSkewDegrees * Mathf.Deg2Rad);

            for (var i = 0; i < buttonLabels.Length; i++)
            {
                var y = -(topPad + i * (btnHeight + btnGap));
                // Follow the outer 10° skewed parallelogram centerline so left/right margins stay uniform.
                var btnCenterYFromPanelCenter = (panelHeight * 0.5f) - (topPad + i * (btnHeight + btnGap) + btnHeight * 0.5f);
                var xOffset = btnCenterYFromPanelCenter * tanSkew;
                CreateMenuPopupButton(
                    menuPopupPanelRect,
                    $"Btn_{buttonLabels[i]}",
                    buttonLabels[i],
                    new Vector2(xOffset, y),
                    new Vector2(btnWidth, btnHeight),
                    buttonActions[i]);
            }

            UpdateMenuPopupPosition(force: true);
            menuPopupRoot.SetActive(false);
        }

        private void CreateMenuPopupButton(
            Transform parent,
            string objName,
            string label,
            Vector2 anchoredPos,
            Vector2 size,
            UnityEngine.Events.UnityAction onClick)
        {
            var uiLayer = parent.gameObject.layer;
            var btnGo = new GameObject(objName, typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            btnGo.layer = uiLayer;
            var rt = btnGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;

            var img = btnGo.GetComponent<UnityEngine.UI.Image>();
            if (buttonBgSprite != null)
            {
                img.sprite = buttonBgSprite;
                img.type = UnityEngine.UI.Image.Type.Sliced;
                img.fillCenter = true;
            }
            img.color = Color.white;

            var skew = btnGo.AddComponent<UiSkewEffect>();
            skew.SkewDegrees = OfficialSkewDegrees;

            var btn = btnGo.GetComponent<Button>();
            var cb = btn.colors;
            cb.normalColor = MenuItemNormalColor;
            cb.highlightedColor = MenuItemHoverColor;
            cb.pressedColor = MenuItemPressedColor;
            cb.selectedColor = MenuItemNormalColor;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            txtGo.layer = uiLayer;
            var txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.SetParent(rt, false);
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;

            var txt = txtGo.GetComponent<Text>();
            txt.text = label;
            txt.font = currentFont != null ? currentFont : ResolveFallbackFont();
            txt.fontSize = 26;
            txt.fontStyle = FontStyle.Bold;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = Color.white;
            txt.raycastTarget = false;
            managedTexts.Add(txt);
        }

        private void BuildShowUiButton()
        {
            var uiLayer = frontSideRoot.gameObject.layer;

            showUiBtnRoot = new GameObject("ShowUIBtn", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            showUiBtnRoot.layer = uiLayer;
            var rt = showUiBtnRoot.GetComponent<RectTransform>();
            rt.SetParent(frontSideRoot, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;

            // Place above PlayButton so clicking anywhere restores UI without advancing dialogue.
            var playBtn = frontSideRoot.Find("PlayButton");
            if (playBtn != null)
            {
                rt.SetSiblingIndex(playBtn.GetSiblingIndex() + 1);
            }

            var img = showUiBtnRoot.GetComponent<UnityEngine.UI.Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;

            var btn = showUiBtnRoot.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => RestoreFrontUi(playSfx: true));

            showUiBtnRoot.SetActive(false);
        }

        private void BuildSkipPopup()
        {
            var uiLayer = frontSideRoot.gameObject.layer;

            skipPopupRoot = new GameObject("UIPopup_ScenarioSkip", typeof(RectTransform));
            skipPopupRoot.layer = uiLayer;
            var rootRt = skipPopupRoot.GetComponent<RectTransform>();
            rootRt.SetParent(frontSideRoot, false);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            rootRt.localScale = Vector3.one;

            var debugTr = frontSideRoot.Find("DebugConsole");
            if (debugTr != null)
            {
                rootRt.SetSiblingIndex(debugTr.GetSiblingIndex());
            }
            else
            {
                rootRt.SetAsLastSibling();
            }

            // Dimmed modal backdrop.
            var backdropGo = new GameObject("DimBackdrop", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            backdropGo.layer = uiLayer;
            var backdropRt = backdropGo.GetComponent<RectTransform>();
            backdropRt.SetParent(rootRt, false);
            backdropRt.anchorMin = Vector2.zero;
            backdropRt.anchorMax = Vector2.one;
            backdropRt.offsetMin = Vector2.zero;
            backdropRt.offsetMax = Vector2.zero;

            var backdropImg = backdropGo.GetComponent<UnityEngine.UI.Image>();
            backdropImg.color = ModalBackdropColor;
            backdropImg.raycastTarget = true;

            var backdropBtn = backdropGo.GetComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.onClick.AddListener(() =>
            {
                PlayUiClick();
                CloseSkipPopup();
            });

            // Centered modal card.
            var cardGo = new GameObject("ModalCard", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            cardGo.layer = uiLayer;
            var cardRt = cardGo.GetComponent<RectTransform>();
            cardRt.SetParent(rootRt, false);
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.sizeDelta = new Vector2(960f, 580f);
            cardRt.anchoredPosition = Vector2.zero;
            cardRt.localScale = Vector3.one;

            var cardImg = cardGo.GetComponent<UnityEngine.UI.Image>();
            if (popupBgSprite != null)
            {
                cardImg.sprite = popupBgSprite;
                cardImg.type = UnityEngine.UI.Image.Type.Sliced;
                cardImg.fillCenter = true;
            }
            cardImg.color = ModalCardBgColor;
            cardImg.raycastTarget = true;

            var cardShadow = cardGo.AddComponent<Shadow>();
            cardShadow.effectColor = new Color(0f, 0f, 0f, 0.35f);
            cardShadow.effectDistance = new Vector2(0f, -8f);

            // Header strip.
            var headerGo = new GameObject("Header", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            headerGo.layer = uiLayer;
            var headerRt = headerGo.GetComponent<RectTransform>();
            headerRt.SetParent(cardRt, false);
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.anchoredPosition = Vector2.zero;
            headerRt.sizeDelta = new Vector2(0f, 92f);

            var headerImg = headerGo.GetComponent<UnityEngine.UI.Image>();
            headerImg.color = ModalHeaderBgColor;
            headerImg.raycastTarget = false;

            // Header bottom hairline.
            var dividerGo = new GameObject("HeaderDivider", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            dividerGo.layer = uiLayer;
            var dividerRt = dividerGo.GetComponent<RectTransform>();
            dividerRt.SetParent(headerRt, false);
            dividerRt.anchorMin = new Vector2(0f, 0f);
            dividerRt.anchorMax = new Vector2(1f, 0f);
            dividerRt.pivot = new Vector2(0.5f, 0f);
            dividerRt.anchoredPosition = Vector2.zero;
            dividerRt.sizeDelta = new Vector2(0f, 2f);
            var dividerImg = dividerGo.GetComponent<UnityEngine.UI.Image>();
            dividerImg.color = ModalDividerColor;
            dividerImg.raycastTarget = false;

            // Title text.
            var titleGo = new GameObject("TitleText", typeof(RectTransform), typeof(Text));
            titleGo.layer = uiLayer;
            var titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.SetParent(headerRt, false);
            titleRt.anchorMin = new Vector2(0f, 0f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.offsetMin = new Vector2(72f, 18f);
            titleRt.offsetMax = new Vector2(-72f, -10f);

            skipPopupTitleText = titleGo.GetComponent<Text>();
            skipPopupTitleText.text = "跳过剧情";
            skipPopupTitleText.font = currentFont != null ? currentFont : ResolveFallbackFont();
            skipPopupTitleText.fontSize = 36;
            skipPopupTitleText.fontStyle = FontStyle.Bold;
            skipPopupTitleText.alignment = TextAnchor.MiddleCenter;
            skipPopupTitleText.color = ModalTitleColor;
            skipPopupTitleText.resizeTextForBestFit = true;
            skipPopupTitleText.resizeTextMinSize = 24;
            skipPopupTitleText.resizeTextMaxSize = 36;
            skipPopupTitleText.raycastTarget = false;
            managedTexts.Add(skipPopupTitleText);

            // Yellow decorative accent bar below title.
            var accentGo = new GameObject("YellowAccentLine", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            accentGo.layer = uiLayer;
            var accentRt = accentGo.GetComponent<RectTransform>();
            accentRt.SetParent(headerRt, false);
            accentRt.anchorMin = new Vector2(0.5f, 0f);
            accentRt.anchorMax = new Vector2(0.5f, 0f);
            accentRt.pivot = new Vector2(0.5f, 0f);
            accentRt.anchoredPosition = new Vector2(0f, 8f);
            accentRt.sizeDelta = new Vector2(80f, 5f);

            var accentImg = accentGo.GetComponent<UnityEngine.UI.Image>();
            accentImg.color = ModalYellowAccentColor;
            accentImg.raycastTarget = false;
            var accentSkew = accentGo.AddComponent<UiSkewEffect>();
            accentSkew.SkewDegrees = OfficialSkewDegrees;

            // Top-right close X button.
            var closeBtnGo = new GameObject("CloseButton", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            closeBtnGo.layer = uiLayer;
            var closeBtnRt = closeBtnGo.GetComponent<RectTransform>();
            closeBtnRt.SetParent(headerRt, false);
            closeBtnRt.anchorMin = new Vector2(1f, 0.5f);
            closeBtnRt.anchorMax = new Vector2(1f, 0.5f);
            closeBtnRt.pivot = new Vector2(1f, 0.5f);
            closeBtnRt.anchoredPosition = new Vector2(-18f, 0f);
            closeBtnRt.sizeDelta = new Vector2(52f, 52f);

            var closeBtnImg = closeBtnGo.GetComponent<UnityEngine.UI.Image>();
            closeBtnImg.color = new Color(0f, 0f, 0f, 0f);
            var closeBtn = closeBtnGo.GetComponent<Button>();
            closeBtn.transition = Selectable.Transition.None;
            closeBtn.onClick.AddListener(() =>
            {
                PlayUiClick();
                CloseSkipPopup();
            });

            // Font-independent geometric "×" icon (two crisp ±45° bars)
            CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarA", 45f);
            CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarB", -45f);

            // Scrollable summary area.
            var scrollGo = new GameObject("SummaryScrollView", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.layer = uiLayer;
            var scrollRt = scrollGo.GetComponent<RectTransform>();
            scrollRt.SetParent(cardRt, false);
            scrollRt.anchorMin = new Vector2(0f, 0f);
            scrollRt.anchorMax = new Vector2(1f, 1f);
            scrollRt.offsetMin = new Vector2(44f, 118f);
            scrollRt.offsetMax = new Vector2(-44f, -112f);

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(RectMask2D));
            viewportGo.layer = uiLayer;
            var viewportRt = viewportGo.GetComponent<RectTransform>();
            viewportRt.SetParent(scrollRt, false);
            viewportRt.anchorMin = Vector2.zero;
            viewportRt.anchorMax = Vector2.one;
            viewportRt.offsetMin = Vector2.zero;
            viewportRt.offsetMax = Vector2.zero;

            var viewportImg = viewportGo.GetComponent<UnityEngine.UI.Image>();
            viewportImg.color = new Color(1f, 1f, 1f, 0.55f);
            viewportImg.raycastTarget = true;

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.layer = uiLayer;
            var contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.SetParent(viewportRt, false);
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(24, 24, 20, 20);
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var summaryGo = new GameObject("SummaryText", typeof(RectTransform), typeof(Text));
            summaryGo.layer = uiLayer;
            var summaryRt = summaryGo.GetComponent<RectTransform>();
            summaryRt.SetParent(contentRt, false);
            summaryRt.anchorMin = new Vector2(0f, 1f);
            summaryRt.anchorMax = new Vector2(1f, 1f);
            summaryRt.pivot = new Vector2(0.5f, 1f);

            skipPopupSummaryText = summaryGo.GetComponent<Text>();
            skipPopupSummaryText.text = string.Empty;
            skipPopupSummaryText.font = currentFont != null ? currentFont : ResolveFallbackFont();
            skipPopupSummaryText.fontSize = 30;
            skipPopupSummaryText.lineSpacing = 1.38f;
            skipPopupSummaryText.alignment = TextAnchor.UpperLeft;
            skipPopupSummaryText.color = ModalBodyColor;
            skipPopupSummaryText.supportRichText = true;
            skipPopupSummaryText.horizontalOverflow = HorizontalWrapMode.Wrap;
            skipPopupSummaryText.verticalOverflow = VerticalWrapMode.Overflow;
            skipPopupSummaryText.raycastTarget = false;
            managedTexts.Add(skipPopupSummaryText);

            skipPopupScrollRect = scrollGo.GetComponent<ScrollRect>();
            skipPopupScrollRect.viewport = viewportRt;
            skipPopupScrollRect.content = contentRt;
            skipPopupScrollRect.horizontal = false;
            skipPopupScrollRect.vertical = true;
            skipPopupScrollRect.movementType = ScrollRect.MovementType.Clamped;
            skipPopupScrollRect.scrollSensitivity = 36f;

            // Footer buttons: Cancel / Confirm Skip.
            CreateModalActionButton(
                cardRt,
                "CancelButton",
                "取消",
                new Vector2(-175f, 24f),
                new Vector2(280f, 70f),
                CancelBtnNormalColor,
                CancelBtnHoverColor,
                CancelBtnPressedColor,
                ModalTitleColor,
                () =>
                {
                    PlayUiClick();
                    CloseSkipPopup();
                });

            CreateModalActionButton(
                cardRt,
                "ConfirmSkipButton",
                "确认跳过",
                new Vector2(175f, 24f),
                new Vector2(280f, 70f),
                ConfirmBtnNormalColor,
                ConfirmBtnHoverColor,
                ConfirmBtnPressedColor,
                ConfirmBtnTextColor,
                () =>
                {
                    PlayUiClick();
                    CloseSkipPopup();
                    mainControl?.SkipToScenarioEnd();
                });

            skipPopupRoot.SetActive(false);
        }

        private void CreateModalActionButton(
            Transform parent,
            string objName,
            string label,
            Vector2 anchoredPos,
            Vector2 size,
            Color normalColor,
            Color hoverColor,
            Color pressedColor,
            Color textColor,
            UnityEngine.Events.UnityAction onClick)
        {
            var uiLayer = parent.gameObject.layer;
            var btnGo = new GameObject(objName, typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(Button));
            btnGo.layer = uiLayer;
            var rt = btnGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;

            var img = btnGo.GetComponent<UnityEngine.UI.Image>();
            if (buttonBgSprite != null)
            {
                img.sprite = buttonBgSprite;
                img.type = UnityEngine.UI.Image.Type.Sliced;
                img.fillCenter = true;
            }
            img.color = Color.white;

            var skew = btnGo.AddComponent<UiSkewEffect>();
            skew.SkewDegrees = OfficialSkewDegrees;

            var btn = btnGo.GetComponent<Button>();
            var cb = btn.colors;
            cb.normalColor = normalColor;
            cb.highlightedColor = hoverColor;
            cb.pressedColor = pressedColor;
            cb.selectedColor = normalColor;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            txtGo.layer = uiLayer;
            var txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.SetParent(rt, false);
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;

            var txt = txtGo.GetComponent<Text>();
            txt.text = label;
            txt.font = currentFont != null ? currentFont : ResolveFallbackFont();
            txt.fontSize = 30;
            txt.fontStyle = FontStyle.Bold;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = textColor;
            txt.raycastTarget = false;
            managedTexts.Add(txt);
        }

        private void UpdateMenuPopupPosition(bool force)
        {
            if (menuPopupPanelRect == null) return;

            var sw = Screen.width;
            var sh = Screen.height;
            var safe = Screen.safeArea;
            if (!force && sw == lastScreenWidth && sh == lastScreenHeight && safe == lastSafeArea)
            {
                return;
            }

            lastScreenWidth = sw;
            lastScreenHeight = sh;
            lastSafeArea = safe;

            var canvasWidth = ResolveCanvasWidth();
            TextArea.GetHorizontalSafeAreaInsets(canvasWidth, out _, out var safeRightInset);
            // Compensate for the 272px skewed card's top-right overhang (+24px) so it aligns with MENU's right edge.
            menuPopupPanelRect.anchoredPosition = new Vector2(-52f - safeRightInset, -120f);
        }

        private float ResolveCanvasWidth()
        {
            var canvas = frontSideRoot != null ? frontSideRoot.GetComponentInParent<Canvas>() : GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                var rt = canvas.GetComponent<RectTransform>();
                if (rt != null && rt.rect.width > 1f)
                {
                    return rt.rect.width;
                }
            }

            return 1920f;
        }

        private void OnClickHide()
        {
            PlayUiClick();
            HideFrontUi();
        }

        private void OnClickSet()
        {
            PlayUiClick();
            CloseMenuPopup();
            if (settingArea != null)
            {
                settingArea.SetActive(true);
            }
        }

        private void OnClickLog()
        {
            PlayUiClick();
            CloseMenuPopup();
            if (mainControl != null)
            {
                mainControl.ToggleDialogueLog();
            }
            else
            {
                FindObjectOfType<DialogueLog>(true)?.Toggle();
            }
        }

        private void OnClickSkip()
        {
            PlayUiClick();
            OpenSkipPopup();
        }

        private void SyncAutoButtonUiOff()
        {
            if (menuTransform == null) return;
            var defaultBtn = menuTransform.Find("Auto/Default");
            var selectBtn = menuTransform.Find("Auto/Select");
            if (defaultBtn != null) defaultBtn.gameObject.SetActive(true);
            if (selectBtn != null) selectBtn.gameObject.SetActive(false);
        }

        private void PlayUiClick()
        {
            if (soundFactory == null)
            {
                soundFactory = FindObjectOfType<SoundFactory>(true);
            }

            soundFactory?.PlayUiClickSfx();
        }

        private static void CreateCloseCrossBar(Transform parent, int uiLayer, string name, float angleDeg)
        {
            var barGo = new GameObject(name, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            barGo.layer = uiLayer;
            var barRt = barGo.GetComponent<RectTransform>();
            barRt.SetParent(parent, false);
            barRt.anchorMin = new Vector2(0.5f, 0.5f);
            barRt.anchorMax = new Vector2(0.5f, 0.5f);
            barRt.pivot = new Vector2(0.5f, 0.5f);
            barRt.anchoredPosition = Vector2.zero;
            barRt.sizeDelta = new Vector2(26f, 4f);
            barRt.localRotation = Quaternion.Euler(0f, 0f, angleDeg);
            barRt.localScale = Vector3.one;

            var barImg = barGo.GetComponent<UnityEngine.UI.Image>();
            barImg.color = ModalTitleColor;
            barImg.raycastTarget = false;
        }

        private static Font ResolveFallbackFont()
        {
            var rounded = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            if (rounded != null) return rounded;
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
    }
}

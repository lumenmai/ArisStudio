using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UI.Image;

namespace ArisStudio
{
    /// <summary>
    /// Runtime-only skin that upgrades the legacy <c>SettingArea</c> panel to the official
    /// blue/white slanted popup language shared by <see cref="OfficialTopBarPopup"/> and
    /// <see cref="DialogueLog"/>.
    ///
    /// Important: the scene asset is never touched. Every control that the scene serializes
    /// (script loading input, language/font dropdown, autoplay sliders, volume/FPS/resolution
    /// controls, debug/preview buttons, export hooks and their persistent onClick bindings)
    /// keeps its GameObject, its components and its event wiring; this module only re-parents
    /// the two layout containers, repaints graphics, and adds decoration + a close button.
    /// </summary>
    [DisallowMultipleComponent]
    public class OfficialSettingAreaSkin : MonoBehaviour
    {
        // Official slice resources, same set used by the top bar popup and the dialogue log.
        private const string OfficialPopupBgResourceName = "Common_Popup_Bg";
        private const string OfficialPopupBg20ResourceName = "Common_Bg_Raius20px";
        private const string OfficialPopupBg10ResourceName = "Common_Bg_Raius10px";
        private const string OfficialBtnBgResourceName = "Common_Btn_BG";
        private const string OfficialListInboxResourceName = "Common_List_Inbox";
        private const string OfficialCloseIconResourceName = "Common_Icon_Close";
        private const string OfficialCircleBtnResourceName = "Common_Btn_Circle_W";
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";

        private const float OfficialSkewDegrees = 10f;
        private const float SliceScale1440To1080 = 4f / 3f;

        private const float CardWidth = 1812f;
        private const float CardHeight = 1044f;
        private const float HeaderHeight = 108f;
        private const float HeaderAccentWidth = 216f;
        private const float HeaderAccentHeight = 7.5f;
        private const float CardPaddingX = 42f;
        private const float CardPaddingBottom = 40f;
        private const float RailWidth = 340f;
        private const float RailGap = 26f;
        private const float RailRowHeight = 76f;
        private const float RailRowGap = 10f;
        private const float RailGroupGap = 26f;
        private const float CloseButtonSize = 72f;

        private static readonly Vector4 PopupBgBorder = new Vector4(48f, 65f, 48f, 145f);
        private static readonly Vector4 PopupBg20Border = new Vector4(22f, 22f, 22f, 22f);
        private static readonly Vector4 PopupBg10Border = new Vector4(11f, 11f, 11f, 11f);
        private static readonly Vector4 BtnBgBorder = new Vector4(30f, 35f, 30f, 30f);
        private static readonly Vector4 ListInboxBorder = new Vector4(35f, 30f, 35f, 8f);

        private static readonly Color BackdropColor = new Color(0f, 0f, 0f, 0.871f);
        private static readonly Color HeaderTitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color HeaderAccentColor = new Color(1f, 238f / 255f, 0f, 1f); // #FFEE00
        private static readonly Color DeepNavyColor = new Color(21f / 255f, 55f / 255f, 87f / 255f, 1f); // #153757
        private static readonly Color PrimaryBlueColor = new Color(84f / 255f, 200f / 255f, 248f / 255f, 1f); // #54C8F8
        private static readonly Color RailFillColor = new Color(238f / 255f, 244f / 255f, 250f / 255f, 1f); // #EEF4FA
        private static readonly Color RailSelectedColor = new Color(208f / 255f, 234f / 255f, 250f / 255f, 1f); // #D0EAFA
        private static readonly Color ButtonIdleColor = new Color(1f, 1f, 1f, 1f);
        private static readonly Color ButtonHoverColor = new Color(226f / 255f, 243f / 255f, 253f / 255f, 1f);
        private static readonly Color ButtonPressedColor = new Color(197f / 255f, 227f / 255f, 248f / 255f, 1f);
        private static readonly Color BodyTextColor = new Color(55f / 255f, 57f / 255f, 60f / 255f, 1f); // #37393C
        private static readonly Color PlaceholderTextColor = new Color(140f / 255f, 158f / 255f, 176f / 255f, 1f);
        private static readonly Color TrackColor = new Color(214f / 255f, 227f / 255f, 240f / 255f, 1f);
        private static readonly Color HandleColor = new Color(84f / 255f, 200f / 255f, 248f / 255f, 1f);
        private static readonly Color InputFieldFillColor = new Color(247f / 255f, 250f / 255f, 253f / 255f, 1f);

        private sealed class RailButtonBinding
        {
            public Button Button;
            public UiImage Background;
            public Text Label;
            public UiImage Marker;
            public Transform Panel;
            public float RowTop;
        }

        private readonly List<RailButtonBinding> railButtons = new List<RailButtonBinding>();
        private readonly List<Sprite> ownedRuntimeSprites = new List<Sprite>();

        private MainControl mainControl;
        private SettingMenu settingMenu;

        private Font currentFont;
        private Font fallbackFont;

        private RectTransform rootRect;
        private RectTransform cardRect;
        private RectTransform railRect;
        private RectTransform contentWellRect;
        private RectTransform sidebarRect;
        private UiImage rootImage;

        private Transform sidebar;
        private Transform settingSet;
        private Transform runPanel;
        private Transform soundPanel;
        private Transform textPanel;
        private Transform dataPanel;

        private Text titleText;
        private Button closeButton;
        private UiImage closeIconImage;

        private Sprite popupBgSprite;
        private Sprite radius20Sprite;
        private Sprite radius10Sprite;
        private Sprite buttonBgSprite;
        private Sprite listInboxSprite;
        private Sprite closeIconSprite;
        private Sprite circleSprite;

        private InputField[] cachedInputFields;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private bool built;
        private bool lastRunActive = true;
        private bool lastSoundActive;
        private bool lastTextActive;
        private bool lastDataActive;

        public void Initialize(MainControl owner, SettingMenu ownerSettingMenu, Font font)
        {
            mainControl = owner;
            settingMenu = ownerSettingMenu;
            if (font != null)
            {
                currentFont = font;
            }

            EnsureSpritesLoaded();
            EnsureBuilt();
        }

        private void OnEnable()
        {
            // The scene opens SettingArea on load, so OnEnable can fire before Initialize();
            // once built, every re-open re-applies fonts and highlight state because the layout
            // helpers of neighbouring modules (script picker, screen settings) may have run again.
            if (!built)
            {
                return;
            }

            StylePanels(gameObject.layer);
            ApplyFontsToHierarchy();
            ApplyLayout(force: true);
            RefreshTabHighlight(force: true);
        }

        /// <summary>
        /// Re-applies the official styling to every control below the panels. Called again after
        /// late builders (script picker controls, screen-setting rows) have created their objects.
        /// </summary>
        public void RefreshStyles()
        {
            if (!built)
            {
                EnsureBuilt();
                return;
            }

            StylePanels(gameObject.layer);
            ApplyFontsToHierarchy();
        }

        private void Update()
        {
            if (!built)
            {
                return;
            }

            ApplyLayout(force: false);
            RefreshTabHighlight(force: false);

            if (VideoExportController.IsActive)
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape) && !IsAnyInputFieldFocused())
            {
                RequestClose();
            }
        }

        public void SetFont(Font font)
        {
            if (font == null)
            {
                return;
            }

            currentFont = font;
            if (built)
            {
                ApplyFontsToHierarchy();
            }
        }

        private void EnsureSpritesLoaded()
        {
            if (popupBgSprite == null) popupBgSprite = LoadOwnedSprite(OfficialPopupBgResourceName, PopupBgBorder);
            if (radius20Sprite == null) radius20Sprite = LoadOwnedSprite(OfficialPopupBg20ResourceName, PopupBg20Border);
            if (radius10Sprite == null) radius10Sprite = LoadOwnedSprite(OfficialPopupBg10ResourceName, PopupBg10Border);
            if (buttonBgSprite == null) buttonBgSprite = LoadOwnedSprite(OfficialBtnBgResourceName, BtnBgBorder);
            if (listInboxSprite == null) listInboxSprite = LoadOwnedSprite(OfficialListInboxResourceName, ListInboxBorder);
            if (closeIconSprite == null) closeIconSprite = LoadOwnedSprite(OfficialCloseIconResourceName, Vector4.zero);
            if (circleSprite == null) circleSprite = LoadOwnedSprite(OfficialCircleBtnResourceName, Vector4.zero);
        }

        private Sprite LoadOwnedSprite(string resourceName, Vector4 border)
        {
            var texture = Resources.Load<Texture2D>(resourceName);
            if (texture == null)
            {
                return null;
            }

            var clamped = border;
            if (clamped.x + clamped.z >= texture.width)
            {
                clamped.x = 0f;
                clamped.z = 0f;
            }
            if (clamped.y + clamped.w >= texture.height)
            {
                clamped.y = 0f;
                clamped.w = 0f;
            }

            var sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                clamped);

            ownedRuntimeSprites.Add(sprite);
            return sprite;
        }

        private void OnDestroy()
        {
            for (var i = 0; i < ownedRuntimeSprites.Count; i++)
            {
                if (ownedRuntimeSprites[i] != null)
                {
                    Destroy(ownedRuntimeSprites[i]);
                }
            }
            ownedRuntimeSprites.Clear();
        }

        private void EnsureBuilt()
        {
            if (built)
            {
                return;
            }

            rootRect = transform as RectTransform;
            if (rootRect == null)
            {
                return;
            }

            var uiLayer = gameObject.layer;

            BuildBackdrop(uiLayer);
            BuildCard(uiLayer);
            BuildHeader(uiLayer);
            BuildBody(uiLayer);
            BuildRail(uiLayer);
            BuildContentWell(uiLayer);

            built = true;

            cachedInputFields = GetComponentsInChildren<InputField>(true);
            ApplyFontsToHierarchy();
            ApplyLayout(force: true);
            RefreshTabHighlight(force: true);
        }

        private void BuildBackdrop(int uiLayer)
        {
            StretchFull(rootRect);

            rootImage = GetComponent<UiImage>();
            if (rootImage == null)
            {
                rootImage = gameObject.AddComponent<UiImage>();
            }

            // The legacy panel painted a full 1024x720 sprite together with an Outline.
            // Both are replaced by the official darkened scrim; the Outline would otherwise
            // draw a stray frame around the whole screen.
            rootImage.sprite = null;
            rootImage.type = UiImage.Type.Simple;
            rootImage.color = BackdropColor;
            rootImage.raycastTarget = true;

            var outline = GetComponent<Outline>();
            if (outline != null)
            {
                outline.enabled = false;
            }

            var backdropButton = GetComponent<Button>();
            if (backdropButton == null)
            {
                backdropButton = gameObject.AddComponent<Button>();
                backdropButton.transition = Selectable.Transition.None;
                backdropButton.navigation = new Navigation { mode = Navigation.Mode.None };
                backdropButton.onClick.AddListener(RequestClose);
            }
        }

        private void BuildCard(int uiLayer)
        {
            var cardGo = CreateUiObject("OfficialSettingCard", rootRect, uiLayer, out cardRect);
            cardRect.anchorMin = new Vector2(0.5f, 0.5f);
            cardRect.anchorMax = new Vector2(0.5f, 0.5f);
            cardRect.pivot = new Vector2(0.5f, 0.5f);
            cardRect.sizeDelta = new Vector2(CardWidth, CardHeight);
            cardRect.anchoredPosition = Vector2.zero;

            var cardImage = cardGo.AddComponent<UiImage>();
            var frameSprite = popupBgSprite != null ? popupBgSprite : (radius20Sprite != null ? radius20Sprite : radius10Sprite);
            if (frameSprite != null)
            {
                cardImage.sprite = frameSprite;
                cardImage.type = UiImage.Type.Sliced;
                cardImage.fillCenter = true;
                cardImage.pixelsPerUnitMultiplier = SliceScale1440To1080;
            }
            cardImage.color = Color.white;
            cardImage.raycastTarget = true;
        }

        private void BuildHeader(int uiLayer)
        {
            var headerGo = CreateUiObject("Header", cardRect, uiLayer, out var headerRect);
            headerRect.anchorMin = new Vector2(0f, 1f);
            headerRect.anchorMax = new Vector2(1f, 1f);
            headerRect.pivot = new Vector2(0.5f, 1f);
            headerRect.offsetMin = new Vector2(0f, -HeaderHeight);
            headerRect.offsetMax = Vector2.zero;

            // Slanted official accent bars behind the title, on the header's left edge.
            CreateSkewedBar(headerRect, uiLayer, "SlantAccentA", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(150f, 74f), new Vector2(72f, 0f), PrimaryBlueColor);
            CreateSkewedBar(headerRect, uiLayer, "SlantAccentB", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(58f, 74f), new Vector2(168f, 0f),
                new Color(DeepNavyColor.r, DeepNavyColor.g, DeepNavyColor.b, 0.18f));

            var titleGo = CreateUiObject("Title", headerRect, uiLayer, out var titleRect);
            titleRect.anchorMin = Vector2.zero;
            titleRect.anchorMax = Vector2.one;
            titleRect.pivot = new Vector2(0.5f, 0.5f);
            titleRect.offsetMin = new Vector2(112f, HeaderAccentHeight + 4f);
            titleRect.offsetMax = new Vector2(-112f, -2f);

            titleText = titleGo.AddComponent<Text>();
            titleText.text = "设置";
            TextArea.ApplyFont(titleText, ResolveFont(), FontStyle.Bold);
            titleText.fontSize = 52;
            titleText.color = HeaderTitleColor;
            titleText.alignment = TextAnchor.MiddleCenter;
            titleText.horizontalOverflow = HorizontalWrapMode.Overflow;
            titleText.verticalOverflow = VerticalWrapMode.Overflow;
            titleText.raycastTarget = false;

            var accentGo = CreateUiObject("HeaderAccentLine", headerRect, uiLayer, out var accentRect);
            accentRect.anchorMin = new Vector2(0.5f, 0f);
            accentRect.anchorMax = new Vector2(0.5f, 0f);
            accentRect.pivot = new Vector2(0.5f, 0f);
            accentRect.sizeDelta = new Vector2(HeaderAccentWidth, HeaderAccentHeight);
            accentRect.anchoredPosition = new Vector2(0f, 4f);
            var accentImage = accentGo.AddComponent<UiImage>();
            accentImage.color = HeaderAccentColor;
            accentImage.raycastTarget = false;
            EnsureSkewComponent(accentGo, OfficialSkewDegrees);

            BuildCloseButton(headerRect, uiLayer);
        }

        private void BuildCloseButton(RectTransform headerRect, int uiLayer)
        {
            var closeGo = CreateUiObject("CloseButton", headerRect, uiLayer, out var closeRect);
            closeRect.anchorMin = new Vector2(1f, 0.5f);
            closeRect.anchorMax = new Vector2(1f, 0.5f);
            closeRect.pivot = new Vector2(1f, 0.5f);
            closeRect.sizeDelta = new Vector2(CloseButtonSize, CloseButtonSize);
            closeRect.anchoredPosition = new Vector2(-28f, 0f);

            var hitImage = closeGo.AddComponent<UiImage>();
            hitImage.color = new Color(0f, 0f, 0f, 0f);
            hitImage.raycastTarget = true;

            closeButton = closeGo.AddComponent<Button>();
            closeButton.navigation = new Navigation { mode = Navigation.Mode.None };
            closeButton.onClick.AddListener(RequestClose);

            if (closeIconSprite != null)
            {
                var iconGo = CreateUiObject("Icon", closeRect, uiLayer, out var iconRect);
                iconRect.anchorMin = new Vector2(0.5f, 0.5f);
                iconRect.anchorMax = new Vector2(0.5f, 0.5f);
                iconRect.pivot = new Vector2(0.5f, 0.5f);
                iconRect.sizeDelta = new Vector2(48f, 49.5f);
                iconRect.anchoredPosition = Vector2.zero;

                closeIconImage = iconGo.AddComponent<UiImage>();
                closeIconImage.sprite = closeIconSprite;
                closeIconImage.color = Color.white;
                closeIconImage.preserveAspect = true;
                closeIconImage.raycastTarget = false;

                closeButton.targetGraphic = closeIconImage;
                closeButton.transition = Selectable.Transition.ColorTint;
                var colors = closeButton.colors;
                colors.normalColor = DeepNavyColor;
                colors.highlightedColor = new Color(44f / 255f, 88f / 255f, 132f / 255f, 1f);
                colors.pressedColor = new Color(14f / 255f, 38f / 255f, 62f / 255f, 1f);
                colors.selectedColor = DeepNavyColor;
                colors.fadeDuration = 0.06f;
                closeButton.colors = colors;
            }
            else
            {
                closeButton.transition = Selectable.Transition.None;
                CreateCloseCrossBar(closeRect, uiLayer, "CrossBarA", 45f);
                CreateCloseCrossBar(closeRect, uiLayer, "CrossBarB", -45f);
            }
        }

        private void BuildBody(int uiLayer)
        {
            var bodyGo = CreateUiObject("Body", cardRect, uiLayer, out var bodyRect);
            StretchWithPadding(bodyRect, CardPaddingX, CardPaddingX, HeaderHeight + 14f, CardPaddingBottom);
            // Container only: no graphic, so clicks fall through to the card face.
            var bodyImage = bodyGo.AddComponent<UiImage>();
            bodyImage.color = new Color(0f, 0f, 0f, 0f);
            bodyImage.raycastTarget = false;

            var rail = CreateUiObject("Rail", bodyRect, uiLayer, out railRect);
            railRect.anchorMin = new Vector2(0f, 0f);
            railRect.anchorMax = new Vector2(0f, 1f);
            railRect.pivot = new Vector2(0f, 0.5f);
            railRect.sizeDelta = new Vector2(RailWidth, 0f);
            railRect.anchoredPosition = Vector2.zero;
            var railImage = rail.AddComponent<UiImage>();
            if (radius10Sprite != null)
            {
                railImage.sprite = radius10Sprite;
                railImage.type = UiImage.Type.Sliced;
                railImage.pixelsPerUnitMultiplier = SliceScale1440To1080;
            }
            railImage.color = RailFillColor;
            railImage.raycastTarget = true;

            var well = CreateUiObject("ContentWell", bodyRect, uiLayer, out contentWellRect);
            contentWellRect.anchorMin = new Vector2(0f, 0f);
            contentWellRect.anchorMax = new Vector2(1f, 1f);
            contentWellRect.pivot = new Vector2(0.5f, 0.5f);
            contentWellRect.offsetMin = new Vector2(RailWidth + RailGap, 0f);
            contentWellRect.offsetMax = Vector2.zero;
            var wellImage = well.AddComponent<UiImage>();
            if (listInboxSprite != null)
            {
                wellImage.sprite = listInboxSprite;
                wellImage.type = UiImage.Type.Sliced;
                wellImage.fillCenter = true;
                wellImage.pixelsPerUnitMultiplier = SliceScale1440To1080;
                wellImage.color = Color.white;
            }
            else
            {
                wellImage.color = new Color(0.93f, 0.95f, 0.97f, 1f);
            }
            wellImage.raycastTarget = true;
        }

        private void BuildRail(int uiLayer)
        {
            sidebar = transform.Find("SettingSelectButton");
            if (sidebar == null)
            {
                return;
            }

            sidebar.SetParent(railRect, false);
            sidebarRect = sidebar as RectTransform;
            if (sidebarRect != null)
            {
                StretchWithPadding(sidebarRect, 14f, 14f, 18f, 18f);
                sidebarRect.localScale = Vector3.one;
            }

            var sidebarImage = sidebar.GetComponent<UiImage>();
            if (sidebarImage != null)
            {
                sidebarImage.sprite = null;
                sidebarImage.color = new Color(0f, 0f, 0f, 0f);
                sidebarImage.raycastTarget = false;
            }

            var rowTop = 0f;
            for (var i = 0; i < sidebar.childCount; i++)
            {
                var child = sidebar.GetChild(i);
                if (child.name == "OpenPreViewButton")
                {
                    // Separate the tab group from the action group.
                    if (rowTop > 0f)
                    {
                        rowTop += RailGroupGap - RailRowGap;
                    }
                }

                var binding = StyleRailButton(child, uiLayer, ref rowTop);
                if (binding != null)
                {
                    railButtons.Add(binding);
                }
            }

            runPanel = FindPanel("SettingRun");
            soundPanel = FindPanel("SettingSound");
            textPanel = FindPanel("SettingText");
            dataPanel = FindPanel("SettingData");
        }

        private Transform FindPanel(string panelName)
        {
            var direct = transform.Find("SettingSet/" + panelName);
            if (direct != null)
            {
                return direct;
            }

            return FindChildRecursive(transform, panelName);
        }

        private RailButtonBinding StyleRailButton(Transform child, int uiLayer, ref float rowTop)
        {
            var button = child.GetComponent<Button>();
            if (button == null)
            {
                return null;
            }

            var rect = child as RectTransform;
            if (rect != null)
            {
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = new Vector2(1f, 1f);
                rect.pivot = new Vector2(0.5f, 1f);
                rect.sizeDelta = new Vector2(0f, RailRowHeight);
                rect.anchoredPosition = new Vector2(0f, -rowTop);
                rect.localScale = Vector3.one;
            }

            var background = child.GetComponent<UiImage>();
            if (background == null)
            {
                background = child.gameObject.AddComponent<UiImage>();
            }

            if (buttonBgSprite != null)
            {
                background.sprite = buttonBgSprite;
                background.type = UiImage.Type.Sliced;
                background.pixelsPerUnitMultiplier = SliceScale1440To1080;
                background.fillCenter = true;
            }
            background.color = ButtonIdleColor;
            background.raycastTarget = true;

            button.targetGraphic = background;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = ButtonHoverColor;
            colors.pressedColor = ButtonPressedColor;
            colors.selectedColor = Color.white;
            colors.disabledColor = new Color(1f, 1f, 1f, 0.5f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.08f;
            button.colors = colors;

            var label = child.GetComponentInChildren<Text>(true);
            if (label != null)
            {
                var labelRect = label.rectTransform;
                labelRect.anchorMin = new Vector2(0f, 0f);
                labelRect.anchorMax = new Vector2(1f, 1f);
                labelRect.pivot = new Vector2(0.5f, 0.5f);
                labelRect.offsetMin = new Vector2(34f, 0f);
                labelRect.offsetMax = new Vector2(-16f, 0f);
                labelRect.localScale = Vector3.one;
                label.alignment = TextAnchor.MiddleLeft;
                TextArea.ApplyFont(label, label.font, FontStyle.Bold);
                label.fontSize = 34;
                label.color = HeaderTitleColor;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.raycastTarget = false;
            }

            // Slanted official selection marker on the left edge of the active tab.
            var markerGo = CreateUiObject("SelectedMarker", child, uiLayer, out var markerRect);
            markerRect.anchorMin = new Vector2(0f, 0.5f);
            markerRect.anchorMax = new Vector2(0f, 0.5f);
            markerRect.pivot = new Vector2(0f, 0.5f);
            markerRect.sizeDelta = new Vector2(10f, RailRowHeight - 22f);
            markerRect.anchoredPosition = new Vector2(10f, 0f);
            var markerImage = markerGo.AddComponent<UiImage>();
            markerImage.color = HeaderAccentColor;
            markerImage.raycastTarget = false;
            EnsureSkewComponent(markerGo, OfficialSkewDegrees);
            markerGo.SetActive(false);

            rowTop += RailRowHeight + RailRowGap;

            return new RailButtonBinding
            {
                Button = button,
                Background = background,
                Label = label,
                Marker = markerImage,
                Panel = ResolvePanelForButton(child.name),
                RowTop = rowTop
            };
        }

        private Transform ResolvePanelForButton(string buttonName)
        {
            switch (buttonName)
            {
                case "SettingRunButton":
                    return FindPanel("SettingRun");
                case "SettingSoundButton":
                    return FindPanel("SettingSound");
                case "SettingTextButton":
                    return FindPanel("SettingText");
                case "SettingDataButton":
                    return FindPanel("SettingData");
                default:
                    return null;
            }
        }

        private void BuildContentWell(int uiLayer)
        {
            settingSet = transform.Find("SettingSet");
            if (settingSet == null)
            {
                settingSet = FindChildRecursive(transform, "SettingSet");
            }

            if (settingSet == null)
            {
                return;
            }

            settingSet.SetParent(contentWellRect, false);
            var setRect = settingSet as RectTransform;
            if (setRect != null)
            {
                StretchWithPadding(setRect, 26f, 26f, 22f, 22f);
                setRect.localScale = Vector3.one;
            }

            runPanel = runPanel != null ? runPanel : settingSet.Find("SettingRun");
            soundPanel = soundPanel != null ? soundPanel : settingSet.Find("SettingSound");
            textPanel = textPanel != null ? textPanel : settingSet.Find("SettingText");
            dataPanel = dataPanel != null ? dataPanel : settingSet.Find("SettingData");

            StretchPanel(runPanel);
            StretchPanel(soundPanel);
            StretchPanel(textPanel);
            StretchPanel(dataPanel);

            StylePanels(uiLayer);
        }

        private static void StretchPanel(Transform panel)
        {
            if (panel is RectTransform rect)
            {
                StretchFull(rect);
                rect.localScale = Vector3.one;
            }
        }

        private void StylePanels(int uiLayer)
        {
            if (runPanel != null) StylePanelContents(runPanel, uiLayer);
            if (soundPanel != null) StylePanelContents(soundPanel, uiLayer);
            if (textPanel != null) StylePanelContents(textPanel, uiLayer);
            if (dataPanel != null) StylePanelContents(dataPanel, uiLayer);
        }

        private void StylePanelContents(Transform panel, int uiLayer)
        {
            var graphics = panel.GetComponentsInChildren<UiImage>(true);
            for (var i = 0; i < graphics.Length; i++)
            {
                StylePanelImage(graphics[i]);
            }

            var buttons = panel.GetComponentsInChildren<Button>(true);
            for (var i = 0; i < buttons.Length; i++)
            {
                StylePanelButton(buttons[i]);
            }

            var sliders = panel.GetComponentsInChildren<Slider>(true);
            for (var i = 0; i < sliders.Length; i++)
            {
                StyleSlider(sliders[i]);
            }

            StyleSelectableFields(panel);
        }

        /// <summary>
        /// Paints the dropdown / text-entry fields as official rounded faces. Their own components
        /// and template wiring are untouched, only the background graphic is repainted.
        /// </summary>
        private void StyleSelectableFields(Transform panel)
        {
            var dropdowns = panel.GetComponentsInChildren<Dropdown>(true);
            for (var i = 0; i < dropdowns.Length; i++)
            {
                var dropdown = dropdowns[i];
                if (dropdown == null)
                {
                    continue;
                }

                StyleFieldBackground(dropdown.GetComponent<UiImage>());
                if (dropdown.captionText != null)
                {
                    TextArea.ApplyFont(dropdown.captionText, ResolveFont());
                    dropdown.captionText.color = BodyTextColor;
                }
                if (dropdown.itemText != null)
                {
                    TextArea.ApplyFont(dropdown.itemText, ResolveFont());
                    dropdown.itemText.color = BodyTextColor;
                }
            }

            var inputFields = panel.GetComponentsInChildren<InputField>(true);
            for (var i = 0; i < inputFields.Length; i++)
            {
                var field = inputFields[i];
                if (field == null)
                {
                    continue;
                }

                StyleFieldBackground(field.GetComponent<UiImage>());
                if (field.textComponent != null)
                {
                    TextArea.ApplyFont(field.textComponent, ResolveFont());
                    field.textComponent.color = BodyTextColor;
                }
            }
        }

        private void StyleFieldBackground(UiImage image)
        {
            if (image == null)
            {
                return;
            }

            if (radius10Sprite != null)
            {
                image.sprite = radius10Sprite;
                image.type = UiImage.Type.Sliced;
                image.pixelsPerUnitMultiplier = SliceScale1440To1080;
                image.fillCenter = true;
            }
            else
            {
                image.sprite = null;
                image.type = UiImage.Type.Simple;
            }
            image.color = InputFieldFillColor;
        }

        private void StylePanelImage(UiImage image)
        {
            if (image == null)
            {
                return;
            }

            var name = image.gameObject.name;
            switch (name)
            {
                case "Background":
                    if (image.transform.parent != null && image.transform.parent.GetComponent<Slider>() != null)
                    {
                        image.sprite = radius10Sprite;
                        image.type = radius10Sprite != null ? UiImage.Type.Sliced : UiImage.Type.Simple;
                        image.pixelsPerUnitMultiplier = SliceScale1440To1080;
                        image.color = TrackColor;
                    }
                    break;

                case "Fill":
                    image.sprite = null;
                    image.type = UiImage.Type.Simple;
                    image.color = PrimaryBlueColor;
                    break;

                case "Handle":
                    if (circleSprite != null)
                    {
                        image.sprite = circleSprite;
                        image.type = UiImage.Type.Simple;
                        image.preserveAspect = false;
                    }
                    image.color = HandleColor;
                    break;

                case "Arrow":
                    image.color = PrimaryBlueColor;
                    break;

                case "Item Background":
                    image.sprite = null;
                    image.color = new Color(0.96f, 0.96f, 0.96f, 1f);
                    break;

                case "Item Checkmark":
                    image.color = PrimaryBlueColor;
                    break;
            }
        }

        private void StyleSlider(Slider slider)
        {
            if (slider == null)
            {
                return;
            }

            var handleArea = slider.transform.Find("Handle Slide Area");
            var handle = handleArea != null ? handleArea.Find("Handle") as RectTransform : null;
            if (handle != null)
            {
                // Handles inherit a vertical stretch from the legacy layout; centre them so the
                // 30x30 official circle keeps its aspect instead of becoming a tall bar.
                handle.anchorMin = new Vector2(handle.anchorMin.x, 0.5f);
                handle.anchorMax = new Vector2(handle.anchorMax.x, 0.5f);
                handle.sizeDelta = new Vector2(30f, 30f);
                var handleImage = handle.GetComponent<UiImage>();
                if (handleImage != null)
                {
                    if (circleSprite != null)
                    {
                        handleImage.sprite = circleSprite;
                        handleImage.type = UiImage.Type.Simple;
                    }
                    handleImage.color = HandleColor;
                }
            }

            var fillArea = slider.transform.Find("Fill Area");
            var fill = fillArea != null ? fillArea.Find("Fill") : null;
            if (fill != null)
            {
                var fillImage = fill.GetComponent<UiImage>();
                if (fillImage != null)
                {
                    fillImage.sprite = null;
                    fillImage.color = PrimaryBlueColor;
                }
            }
        }

        private void StylePanelButton(Button button)
        {
            if (button == null || IsInsideTemplateOrPopup(button.transform))
            {
                return;
            }

            var image = button.GetComponent<UiImage>();
            if (image == null)
            {
                return;
            }

            var isPrimary = IsPrimaryButtonName(button.gameObject.name);

            if (buttonBgSprite != null)
            {
                image.sprite = buttonBgSprite;
                image.type = UiImage.Type.Sliced;
                image.pixelsPerUnitMultiplier = SliceScale1440To1080;
                image.fillCenter = true;
            }
            image.color = isPrimary
                ? PrimaryBlueColor
                : new Color(228f / 255f, 238f / 255f, 248f / 255f, 1f);
            image.raycastTarget = true;

            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = ButtonHoverColor;
            colors.pressedColor = ButtonPressedColor;
            colors.selectedColor = Color.white;
            colors.fadeDuration = 0.08f;
            button.colors = colors;

            var label = button.GetComponentInChildren<Text>(true);
            if (label != null)
            {
                TextArea.ApplyFont(label, ResolveFont());
                label.color = isPrimary ? DeepNavyColor : HeaderTitleColor;
                TextArea.ApplyFont(label, label.font, FontStyle.Bold);
            }
        }

        private static bool IsPrimaryButtonName(string name)
        {
            return name == "LoadTxtButton" || name == "SetLocalDataPathButton";
        }

        private static bool IsInsideTemplateOrPopup(Transform transform)
        {
            for (var current = transform; current != null; current = current.parent)
            {
                var name = current.name;
                if (name == "Template" || name == "Item" ||
                    name.IndexOf("Popup", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                if (name == "SettingRun" || name == "SettingSound" ||
                    name == "SettingText" || name == "SettingData")
                {
                    return false;
                }
            }

            return false;
        }

        private void RefreshTabHighlight(bool force)
        {
            if (runPanel == null && soundPanel == null && textPanel == null && dataPanel == null)
            {
                return;
            }

            var runActive = runPanel != null && runPanel.gameObject.activeSelf;
            var soundActive = soundPanel != null && soundPanel.gameObject.activeSelf;
            var textActive = textPanel != null && textPanel.gameObject.activeSelf;
            var dataActive = dataPanel != null && dataPanel.gameObject.activeSelf;

            if (!force &&
                runActive == lastRunActive &&
                soundActive == lastSoundActive &&
                textActive == lastTextActive &&
                dataActive == lastDataActive)
            {
                return;
            }

            lastRunActive = runActive;
            lastSoundActive = soundActive;
            lastTextActive = textActive;
            lastDataActive = dataActive;

            for (var i = 0; i < railButtons.Count; i++)
            {
                var binding = railButtons[i];
                var isSelected = binding.Panel != null && binding.Panel.gameObject.activeSelf;
                if (binding.Background != null)
                {
                    binding.Background.color = isSelected ? RailSelectedColor : ButtonIdleColor;
                }
                if (binding.Label != null)
                {
                    binding.Label.color = isSelected ? DeepNavyColor : HeaderTitleColor;
                }
                if (binding.Marker != null && binding.Marker.gameObject.activeSelf != isSelected)
                {
                    binding.Marker.gameObject.SetActive(isSelected);
                }
            }
        }

        private void ApplyLayout(bool force)
        {
            if (rootRect == null || cardRect == null)
            {
                return;
            }

            var width = Screen.width;
            var height = Screen.height;
            if (!force && width == lastScreenWidth && height == lastScreenHeight)
            {
                return;
            }

            lastScreenWidth = width;
            lastScreenHeight = height;

            // SettingArea stretches over the FrontSide canvas, so its rect already reflects
            // the 16:9 reference resolution (1920x1080) after the CanvasScaler is applied.
            var availableWidth = rootRect.rect.width;
            var availableHeight = rootRect.rect.height;
            if (availableWidth <= 1f || availableHeight <= 1f)
            {
                cardRect.localScale = Vector3.one;
                return;
            }

            var scale = Mathf.Min((availableWidth - 64f) / CardWidth, (availableHeight - 48f) / CardHeight);
            scale = Mathf.Clamp(scale, 0.3f, 1f);
            cardRect.localScale = new Vector3(scale, scale, 1f);
        }

        private void ApplyFontsToHierarchy()
        {
            if (!built)
            {
                return;
            }

            var font = ResolveFont();

            if (titleText != null)
            {
                TextArea.ApplyFont(titleText, font, FontStyle.Bold);
            }

            var texts = GetComponentsInChildren<Text>(true);
            for (var i = 0; i < texts.Length; i++)
            {
                var text = texts[i];
                if (text == null)
                {
                    continue;
                }

                TextArea.ApplyFont(text, font);

                if (text.gameObject.name == "Placeholder")
                {
                    text.color = PlaceholderTextColor;
                }
            }
        }

        private Font ResolveFont()
        {
            if (currentFont == null && mainControl != null && mainControl.textArea != null)
            {
                currentFont = mainControl.textArea.UiFont;
            }

            if (currentFont != null)
            {
                return currentFont;
            }

            if (fallbackFont == null)
            {
                fallbackFont = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            }

            return fallbackFont != null ? fallbackFont : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        private bool IsAnyInputFieldFocused()
        {
            if (cachedInputFields == null || cachedInputFields.Length == 0)
            {
                cachedInputFields = GetComponentsInChildren<InputField>(true);
            }

            for (var i = 0; i < cachedInputFields.Length; i++)
            {
                if (cachedInputFields[i] != null && cachedInputFields[i].isFocused)
                {
                    return true;
                }
            }

            return false;
        }

        private void RequestClose()
        {
            if (!gameObject.activeSelf)
            {
                return;
            }

            if (settingMenu != null)
            {
                settingMenu.ChangeMenuState();
                return;
            }

            gameObject.SetActive(false);
        }

        private static Transform FindChildRecursive(Transform root, string targetName)
        {
            if (root == null)
            {
                return null;
            }

            if (root.name == targetName)
            {
                return root;
            }

            for (var i = 0; i < root.childCount; i++)
            {
                var found = FindChildRecursive(root.GetChild(i), targetName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static void EnsureSkewComponent(GameObject go, float degrees)
        {
            if (go == null)
            {
                return;
            }

            var skew = go.GetComponent<UiSkewEffect>() ?? go.AddComponent<UiSkewEffect>();
            skew.SkewDegrees = degrees;
        }

        private static GameObject CreateUiObject(string name, Transform parent, int layer, out RectTransform rect)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = layer;
            rect = go.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.localScale = Vector3.one;
            return go;
        }

        private static void CreateSkewedBar(
            Transform parent,
            int layer,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 size,
            Vector2 position,
            Color color)
        {
            var go = CreateUiObject(name, parent, layer, out var rect);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.sizeDelta = size;
            rect.anchoredPosition = position;

            var image = go.AddComponent<UiImage>();
            image.color = color;
            image.raycastTarget = false;
            EnsureSkewComponent(go, OfficialSkewDegrees);
        }

        private static void CreateCloseCrossBar(Transform parent, int layer, string name, float angleDeg)
        {
            var go = CreateUiObject(name, parent, layer, out var rect);
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(28f, 4f);
            rect.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

            var image = go.AddComponent<UiImage>();
            image.color = DeepNavyColor;
            image.raycastTarget = false;
        }

        private static void StretchFull(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static void StretchWithPadding(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }
    }
}

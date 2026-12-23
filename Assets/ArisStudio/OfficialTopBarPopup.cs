using System.Collections;
using System.Collections.Generic;
using ArisStudio.Core;
using ArisStudio.Sound;
using ArisStudio.ScreenEffect;
using UnityEngine;
using UnityEngine.EventSystems;
using UiAsset = ArisStudio.ScreenEffect.EffectPng.Asset;
using UnityEngine.UI;
using UiImage = UnityEngine.UI.Image;

namespace ArisStudio
{
    public class OfficialTopBarPopup : MonoBehaviour
    {
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";

        private const float OfficialSkewDegrees = 10f;
        private const float SliceScale1440To1080 = 4f / 3f;
        private const float UiHideFadeDuration = 0.50f;
        private const float AutoCardFlashDuration = 0.50f;
        // Official FX_UI_Button_Auto "line" animation: UV.x scrolls 0.0 -> 4.0 over 10.0s.
        private const float AutoFlowScrollCyclesPerSecond = 0.4f;
        private const float AutoLineHdrScale = 11.98431f;
        private const float AutoCardHdrScale = 5.99f;
        private const float TopBarButtonWidth = 284f;
        private const float TopBarButtonHeight = 122f;
        // Official FrontUI/Top/MenuPopup (2960 x 1440 Fit NGUI units):
        // Sprite 722x198 @ (145, -54), 4 buttons 151x142 @ x = -106 / +61 / +228 / +398
        // (relative to panel center: -251 / -84 / +83 / +253).
        private const float MenuPopupWidth = 722f;
        private const float MenuPopupHeight = 198f;
        private const float MenuIconBtnWidth = 151f;
        private const float MenuIconBtnHeight = 142f;
        private const float MenuIconOffsetY = 4f;
        private const float MenuPopupGapFromButton = 14f;
        private const float MenuPopupScreenMargin = 16f;

        private static readonly Color TopButtonInactiveTextColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color MenuOpenBgColor = new Color(21f / 255f, 55f / 255f, 87f / 255f, 0.902f); // #153757 a=0.902
        private static readonly Color AutoActiveBgColor = new Color(246f / 255f, 233f / 255f, 75f / 255f, 1f); // #F6E94B
        private static readonly Color AutoActiveTextColor = new Color(75f / 255f, 33f / 255f, 22f / 255f, 1f); // #4B2116
        private static readonly Color AutoFlowLineColor = new Color(1f, 0.85332f, 0.45755f, 1f); // #FFDA75 (official startColor)
        private static readonly Color AutoCardFlashColor = new Color(1f, 246f / 255f, 138f / 255f, 1f); // #FFF68A (official ColorOverLifetime)

        private static readonly Color MenuPopupBgColor = new Color(1f, 1f, 1f, 0.784f);
        private static readonly Color MenuItemNormalColor = new Color(44f / 255f, 69f / 255f, 100f / 255f, 1f); // #2C4564
        private static readonly Color MenuItemHoverColor = new Color(59f / 255f, 90f / 255f, 128f / 255f, 1f);
        private static readonly Color MenuItemPressedColor = new Color(29f / 255f, 49f / 255f, 74f / 255f, 1f);

        private static readonly Color ModalBackdropColor = new Color(0f, 0f, 0f, 0.72f);
        private static readonly Color ModalYellowAccentColor = new Color(1f, 238f / 255f, 0f, 1f); // #FFEE00
        private static readonly Color ModalTitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color ModalBodyColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color CloseIconNormalColor = new Color(21f / 255f, 55f / 255f, 87f / 255f, 1f); // #153757
        private static readonly Color CloseIconHoverColor = new Color(44f / 255f, 88f / 255f, 132f / 255f, 1f);
        private static readonly Color CloseIconPressedColor = new Color(14f / 255f, 38f / 255f, 62f / 255f, 1f);
        private static readonly Color CancelBtnNormalColor = new Color(226f / 255f, 234f / 255f, 243f / 255f, 1f);
        private static readonly Color CancelBtnHoverColor = new Color(212f / 255f, 223f / 255f, 236f / 255f, 1f);
        private static readonly Color CancelBtnPressedColor = new Color(192f / 255f, 206f / 255f, 224f / 255f, 1f);
        private static readonly Color ConfirmBtnNormalColor = new Color(84f / 255f, 200f / 255f, 248f / 255f, 1f); // #54C8F8
        private static readonly Color ConfirmBtnHoverColor = new Color(110f / 255f, 212f / 255f, 252f / 255f, 1f);
        private static readonly Color ConfirmBtnPressedColor = new Color(58f / 255f, 174f / 255f, 224f / 255f, 1f);
        private static readonly Color ConfirmBtnTextColor = new Color(24f / 255f, 49f / 255f, 79f / 255f, 1f);

        private struct HiddenUiTarget
        {
            public GameObject TargetObject;
            public CanvasGroup CanvasGroup;
            public float StartAlpha;
            public float RestoreAlpha;
            public bool RestoreInteractable;
            public bool RestoreBlocksRaycasts;
            public bool CheckMenuScriptHidden;
            public bool CheckTextScriptHidden;
        }

        private MainControl mainControl;
        private SettingMenu settingMenu;
        private GameObject settingArea;
        private SoundFactory soundFactory;
        private Transform frontSideRoot;
        private Transform menuTransform;

        private Button menuButton;
        private RectTransform menuButtonRect;
        private UiImage menuButtonImage;
        private Text menuButtonLabel;
        private bool topBarButtonsStyled;
        private Vector2 topBarCanvasSize;
        private Rect topBarSafeArea;

        private GameObject autoSelectGo;
        private AutoButtonFlowGraphic autoFlowCardGraphic;
        private AutoButtonFlowGraphic autoFlowLineGraphic;
        private bool wasAutoSelectActive;
        private float autoCardFlashElapsed = AutoCardFlashDuration;
        private float autoFlowScrollElapsed;

        private GameObject menuPopupRoot;
        private RectTransform menuPopupPanelRect;
        private GameObject showUiBtnRoot;
        private GameObject skipPopupRoot;
        private Text skipPopupTitleText;
        private Text skipPopupSummaryText;
        private ScrollRect skipPopupScrollRect;

        private UiEffectImages uiImages => mainControl.UiImages;
        private readonly EffectPng line = new EffectPng(UiAsset.FX_TEX_Gra_W_06b);
        private readonly EffectPng card = new EffectPng(EffectPng.Asset.FX_TEX_Gra_L_01_clamp);

        private Texture2D lineFallback;
        private Texture2D cardFallback;

        internal void SetDataPath(string root)
        {
            card.Load(root, RefreshCard);
            line.Load(root, RefreshLine);
        }

        private static Texture2D CreateFlowFallback(bool ribbon)
        {
            // The card only samples a vertical profile. The ribbon repeats along its length.
            int width = ribbon ? 256 : 1;
            int height = ribbon ? 32 : 128;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = ribbon ? "Fallback_AutoRibbon" : "Fallback_AutoWipe",
                wrapMode = ribbon ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; ++y)
            {
                float v = (float)y / (height - 1);
                float crossSection = Mathf.SmoothStep(1f, 0f, Mathf.Abs(2f * v - 1f));
                float wipe = Mathf.SmoothStep(1f, 0f, Mathf.Abs(v - .32f) / .32f);
                for (int x = 0; x < width; ++x)
                {
                    float u = (x + .5f) / width;
                    float streak = Mathf.SmoothStep(1f, 0f, Mathf.Abs(u - .5f) / .31f);
                    float value = ribbon ? .78f * streak * crossSection : .86f * wipe;
                    pixels[y * width + x] = new Color(value, value, value, 1f);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static void ReleaseFlowFallback(ref Texture2D texture)
        {
            if (texture != null) Destroy(texture);
            texture = null;
        }

        private void RefreshLine()
        {
            if (autoFlowLineGraphic == null) return;
            if (line.Texture == null && lineFallback == null) lineFallback = CreateFlowFallback(true);
            autoFlowLineGraphic.Configure(AutoButtonFlowGraphic.FlowMesh.BorderRibbon,
                line.Texture != null ? line.Texture : lineFallback,
                AutoFlowLineColor, AutoLineHdrScale, false, false, false, true);
            if (line.Texture != null) ReleaseFlowFallback(ref lineFallback);
        }

        private void RefreshCard()
        {
            if (autoFlowCardGraphic == null) return;
            if (card.Texture == null && cardFallback == null) cardFallback = CreateFlowFallback(false);
            // Keep the current wipe tint and material UV offset on a late download.
            autoFlowCardGraphic.Configure(AutoButtonFlowGraphic.FlowMesh.CardFace,
                card.Texture != null ? card.Texture : cardFallback,
                autoFlowCardGraphic.color, AutoCardHdrScale, false, true, true, false);
            if (card.Texture != null) ReleaseFlowFallback(ref cardFallback);
        }

        private readonly List<Text> managedTexts = new List<Text>();
        private readonly List<Text> topButtonLabels = new List<Text>(3);
        private readonly List<HiddenUiTarget> hiddenUiTargets = new List<HiddenUiTarget>();

        private Font currentFont;
        private Coroutine uiFadeCoroutine;
        private bool initialized;
        private bool isFrontUiHidden;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private Vector2 lastMenuPopupCanvasSize;
        private Rect lastSafeArea;

        public bool IsMenuPopupOpen => menuPopupRoot != null && menuPopupRoot.activeSelf;
        public bool IsSkipPopupOpen => skipPopupRoot != null && skipPopupRoot.activeSelf;
        public bool IsFrontUiHidden => isFrontUiHidden;
        public bool IsAnyModalOrMenuOpen => IsMenuPopupOpen || IsSkipPopupOpen;
        internal static int LastHotkeyConsumedFrame { get; private set; } = -1;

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
                currentFont = textArea != null && textArea.UiFont != null
                    ? textArea.UiFont
                    : ResolveFallbackFont();
            }

            if (mainControl == null) return;
            SetDataPath(mainControl.EffectDataRoot);
            StyleTopBarButtons();

            if (!initialized && frontSideRoot != null)
            {
                BuildMenuPopup();
                BuildShowUiButton();
                BuildSkipPopup();
                initialized = true;
            }

            mainControl?.RegisterTopBarPopup(this);
        }

        private void OnDestroy()
        {
            StopUiFadeCoroutine();
            SnapHiddenTargetsRestored();

            if (autoFlowLineGraphic != null) autoFlowLineGraphic.enabled = false;
            if (autoFlowCardGraphic != null) autoFlowCardGraphic.enabled = false;
            line.Dispose();
            card.Dispose();
            ReleaseFlowFallback(ref lineFallback);
            ReleaseFlowFallback(ref cardFallback);
            autoFlowCardGraphic = null;
            autoFlowLineGraphic = null;
        }

        private void Update()
        {
            UpdateTopBarLayout();
            UpdateAutoButtonFx();

            if (VideoExportController.IsActive)
            {
                if (IsMenuPopupOpen) CloseMenuPopup();
                if (IsSkipPopupOpen) CloseSkipPopup();
                return;
            }

            if (IsMenuPopupOpen)
            {
                UpdateMenuPopupPosition(force: false);
            }

            if (OtherShortcut.LastHotkeyConsumedFrame == Time.frameCount)
            {
                return;
            }

            if (IsInputFieldFocused())
            {
                return;
            }

            if (mainControl != null && (mainControl.IsDialogueLogOpen || mainControl.IsDebugConsoleOpen))
            {
                return;
            }

            if (settingArea != null && settingArea.activeSelf)
            {
                return;
            }

            if (IsMenuPopupOpen)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.H))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    OnClickHide();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.S))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    OnClickSet();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.L))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    OnClickLog();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.K))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    OnClickSkip();
                    return;
                }
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (IsSkipPopupOpen)
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    PlayUiClick();
                    CloseSkipPopup();
                    return;
                }

                if (IsMenuPopupOpen)
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    PlayUiClick();
                    CloseMenuPopup();
                    return;
                }

                if (isFrontUiHidden)
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    RestoreFrontUi(playSfx: true);
                }
            }
        }

        private static bool IsInputFieldFocused()
        {
            return EventSystem.current != null &&
                   EventSystem.current.currentSelectedGameObject != null &&
                   EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null;
        }

        public void SetFont(Font font)
        {
            if (font == null) return;
            currentFont = font;
            foreach (var label in topButtonLabels)
                ApplyTopButtonFont(label, font);
            for (var i = 0; i < managedTexts.Count; i++)
            {
                if (managedTexts[i] != null)
                {
                    TextArea.ApplyFont(managedTexts[i], font);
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
                // Keep MenuPopupBackdrop immediately behind Menu so MenuButton stays directly clickable,
                // even when Menu is reordered dynamically.
                var menuIdx = menuTransform.GetSiblingIndex();
                var popupIdx = menuPopupRoot.transform.GetSiblingIndex();
                if (popupIdx > menuIdx)
                {
                    menuPopupRoot.transform.SetSiblingIndex(menuIdx);
                }
                else if (popupIdx < menuIdx - 1)
                {
                    menuPopupRoot.transform.SetSiblingIndex(menuIdx - 1);
                }
            }

            ClearNonInputSelection();
            UpdateTopBarLayout();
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

            StopUiFadeCoroutine();
            isFrontUiHidden = true;

            CaptureVisibleUiTargetsForHide();

            for (var i = 0; i < hiddenUiTargets.Count; i++)
            {
                var cg = hiddenUiTargets[i].CanvasGroup;
                if (cg != null)
                {
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
            }

            if (showUiBtnRoot != null)
            {
                showUiBtnRoot.SetActive(true);
            }

            if (gameObject.activeInHierarchy && hiddenUiTargets.Count > 0)
            {
                uiFadeCoroutine = StartCoroutine(FadeHiddenTargetsRoutine(hiding: true));
            }
            else
            {
                for (var i = 0; i < hiddenUiTargets.Count; i++)
                {
                    if (hiddenUiTargets[i].CanvasGroup != null)
                    {
                        hiddenUiTargets[i].CanvasGroup.alpha = 0f;
                    }
                }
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

            StopUiFadeCoroutine();

            for (var i = 0; i < hiddenUiTargets.Count; i++)
            {
                var target = hiddenUiTargets[i];
                if (!ShouldRestoreTarget(target) || target.CanvasGroup == null) continue;
                target.StartAlpha = target.CanvasGroup.alpha;
                target.CanvasGroup.interactable = target.RestoreInteractable;
                target.CanvasGroup.blocksRaycasts = target.RestoreBlocksRaycasts;
                hiddenUiTargets[i] = target;
            }

            if (gameObject.activeInHierarchy && hiddenUiTargets.Count > 0)
            {
                uiFadeCoroutine = StartCoroutine(FadeHiddenTargetsRoutine(hiding: false));
            }
            else
            {
                SnapHiddenTargetsRestored();
            }
        }

        public void ResetAll()
        {
            CloseMenuPopup();
            CloseSkipPopup();
            if (showUiBtnRoot != null && showUiBtnRoot.activeSelf)
            {
                showUiBtnRoot.SetActive(false);
            }

            StopUiFadeCoroutine();
            isFrontUiHidden = false;
            SnapHiddenTargetsRestored();
        }

        private void EnsureInitialized()
        {
            if (!initialized)
            {
                Initialize(settingMenu, settingArea, mainControl);
            }
        }

        private void CaptureVisibleUiTargetsForHide()
        {
            hiddenUiTargets.Clear();

            var ta = mainControl != null ? mainControl.textArea : FindObjectOfType<TextArea>(true);
            var lb = mainControl != null ? mainControl.label : FindObjectOfType<Label>(true);
            var subtitleOverlayGo = frontSideRoot != null ? frontSideRoot.Find("SubtitleOverlay")?.gameObject : null;
            var selectBtn = mainControl != null && mainControl.selectButton != null
                ? mainControl.selectButton
                : FindObjectOfType<SelectButton>(true);

            TryAddHideTarget(menuTransform != null ? menuTransform.gameObject : null, checkMenuHidden: true, checkTextHidden: false);
            TryAddHideTarget(ta != null ? ta.gameObject : null, checkMenuHidden: false, checkTextHidden: true);
            TryAddHideTarget(lb != null ? lb.gameObject : null, checkMenuHidden: false, checkTextHidden: false);
            TryAddHideTarget(subtitleOverlayGo, checkMenuHidden: false, checkTextHidden: false);

            if (selectBtn != null && selectBtn.gameObject.activeInHierarchy && HasVisibleSelectionButtons(selectBtn))
            {
                TryAddHideTarget(selectBtn.gameObject, checkMenuHidden: false, checkTextHidden: false);
            }

            if (mainControl != null && mainControl.ActiveInteractionRoot != null)
            {
                TryAddHideTarget(mainControl.ActiveInteractionRoot, checkMenuHidden: false, checkTextHidden: false);
            }
        }

        private void TryAddHideTarget(GameObject go, bool checkMenuHidden, bool checkTextHidden)
        {
            if (go == null || !go.activeInHierarchy) return;

            var existingCg = go.GetComponent<CanvasGroup>();
            if (existingCg != null && existingCg.alpha <= 0.001f)
            {
                return;
            }

            var cg = existingCg != null ? existingCg : go.AddComponent<CanvasGroup>();
            hiddenUiTargets.Add(new HiddenUiTarget
            {
                TargetObject = go,
                CanvasGroup = cg,
                StartAlpha = cg.alpha,
                RestoreAlpha = 1f,
                RestoreInteractable = cg.interactable,
                RestoreBlocksRaycasts = cg.blocksRaycasts,
                CheckMenuScriptHidden = checkMenuHidden,
                CheckTextScriptHidden = checkTextHidden
            });
        }

        private static bool HasVisibleSelectionButtons(SelectButton selectBtn)
        {
            if (selectBtn == null) return false;
            if (selectBtn.IsSelecting) return true;

            var childButtons = selectBtn.GetComponentsInChildren<Button>(false);
            for (var i = 0; i < childButtons.Length; i++)
            {
                if (childButtons[i] != null && childButtons[i].gameObject != selectBtn.gameObject)
                {
                    return true;
                }
            }

            return false;
        }

        private bool ShouldRestoreTarget(HiddenUiTarget target)
        {
            if (target.TargetObject == null || target.CanvasGroup == null) return false;
            if (target.CheckMenuScriptHidden && mainControl != null && mainControl.IsUiMenuHiddenByScript) return false;
            if (target.CheckTextScriptHidden && mainControl != null && mainControl.IsUiTextHiddenByScript) return false;
            return true;
        }

        private IEnumerator FadeHiddenTargetsRoutine(bool hiding)
        {
            var elapsed = 0f;
            while (elapsed < UiHideFadeDuration)
            {
                var dt = VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;
                elapsed += dt;
                var t = Mathf.Clamp01(elapsed / UiHideFadeDuration);

                for (var i = 0; i < hiddenUiTargets.Count; i++)
                {
                    var target = hiddenUiTargets[i];
                    if (target.CanvasGroup == null) continue;
                    if (!hiding && !ShouldRestoreTarget(target)) continue;

                    var targetAlpha = hiding ? 0f : target.RestoreAlpha;
                    target.CanvasGroup.alpha = Mathf.Lerp(target.StartAlpha, targetAlpha, t);
                }

                yield return null;
            }

            for (var i = 0; i < hiddenUiTargets.Count; i++)
            {
                var target = hiddenUiTargets[i];
                if (target.CanvasGroup == null) continue;
                if (!hiding && !ShouldRestoreTarget(target)) continue;

                target.CanvasGroup.alpha = hiding ? 0f : target.RestoreAlpha;
                if (!hiding)
                {
                    target.CanvasGroup.interactable = target.RestoreInteractable;
                    target.CanvasGroup.blocksRaycasts = target.RestoreBlocksRaycasts;
                }
            }

            if (!hiding)
            {
                hiddenUiTargets.Clear();
            }

            uiFadeCoroutine = null;
        }

        private void StopUiFadeCoroutine()
        {
            if (uiFadeCoroutine != null)
            {
                StopCoroutine(uiFadeCoroutine);
                uiFadeCoroutine = null;
            }
        }

        private void SnapHiddenTargetsRestored()
        {
            for (var i = 0; i < hiddenUiTargets.Count; i++)
            {
                var target = hiddenUiTargets[i];
                if (!ShouldRestoreTarget(target)) continue;
                target.CanvasGroup.alpha = target.RestoreAlpha;
                target.CanvasGroup.interactable = target.RestoreInteractable;
                target.CanvasGroup.blocksRaycasts = target.RestoreBlocksRaycasts;
            }

            hiddenUiTargets.Clear();
        }

        private void UpdateTopBarLayout()
        {
            if (!(menuTransform is RectTransform menu)) return;
            var canvasSize = ResolveCanvasSize();
            if (topBarCanvasSize == canvasSize && topBarSafeArea == Screen.safeArea) return;
            topBarCanvasSize = canvasSize;
            topBarSafeArea = Screen.safeArea;
            TextArea.GetHorizontalSafeAreaInsets(canvasSize.x, out var left, out var right);
            GetVerticalSafeAreaInsets(canvasSize.y, out var top, out var bottom);
            var scale = Mathf.Min((canvasSize.x - left - right) / 2960f, (canvasSize.y - top - bottom) / 1440f);
            menu.anchorMin = menu.anchorMax = menu.pivot = Vector2.one;
            menu.anchoredPosition = new Vector2(-right, -top);
            menu.localScale = new Vector3(scale, scale, 1f);
        }

        private void StyleTopBarButtons()
        {
            if (menuTransform == null) return;

            var menuRt = menuTransform as RectTransform;
            if (menuRt != null && menuRt.sizeDelta.x < 476f)
            {
                menuRt.sizeDelta = new Vector2(476f, menuRt.sizeDelta.y);
            }

            var btnTr = menuTransform.Find("MenuButton");
            if (btnTr != null)
            {
                menuButton = btnTr.GetComponent<Button>();
                menuButtonRect = btnTr as RectTransform;
                menuButtonImage = btnTr.GetComponent<UiImage>();
                menuButtonLabel = btnTr.GetComponentInChildren<Text>(true);

                if (!topBarButtonsStyled)
                {
                    if (menuButtonRect != null)
                    {
                        menuButtonRect.anchorMin = menuButtonRect.anchorMax = Vector2.one;
                        menuButtonRect.pivot = new Vector2(0.5f, 0.5f);
                        menuButtonRect.sizeDelta = new Vector2(TopBarButtonWidth, TopBarButtonHeight);
                        menuButtonRect.anchoredPosition = new Vector2(-178f, -101.4f);
                    }

                    EnsureSkewComponent(btnTr.gameObject, OfficialSkewDegrees);
                    menuButtonLabel = EnsureTopBarButtonLabel(
                        btnTr,
                        menuButtonLabel,
                        "MENU",
                        TopButtonInactiveTextColor,
                        addOutline8: false);

                    ApplyMenuButtonOpenState(IsMenuPopupOpen);
                }
            }

            if (!topBarButtonsStyled)
            {
                StyleAutoButtonState("Auto/Default", isActiveState: false);
                StyleAutoButtonState("Auto/Select", isActiveState: true);
                topBarButtonsStyled = true;
            }
        }

        private void StyleAutoButtonState(string childPath, bool isActiveState)
        {
            var tr = menuTransform.Find(childPath);
            if (tr == null) return;

            var rt = tr as RectTransform;
            if (rt != null)
            {
                rt.anchorMin = rt.anchorMax = Vector2.one;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(TopBarButtonWidth, TopBarButtonHeight);
                rt.anchoredPosition = new Vector2(-472.4f, -101.1f);
            }

            var img = tr.GetComponent<UiImage>();
            if (img != null)
            {
                uiImages.Bind(img, UiAsset.Common_Bg_Raius5px_Shadow);
                img.type = UiImage.Type.Sliced;
                img.fillCenter = true;
                img.pixelsPerUnitMultiplier = 1f;
                img.color = isActiveState ? AutoActiveBgColor : Color.white;
            }

            var btn = tr.GetComponent<Button>();
            if (btn != null)
            {
                var cb = btn.colors;
                cb.normalColor = Color.white;
                cb.highlightedColor = isActiveState
                    ? new Color(1f, 1f, 0.92f, 1f)
                    : new Color(0.95f, 0.97f, 1f, 1f);
                cb.pressedColor = new Color(0.86f, 0.88f, 0.90f, 1f);
                cb.selectedColor = Color.white;
                cb.fadeDuration = 0.06f;
                btn.colors = cb;
            }

            EnsureSkewComponent(tr.gameObject, OfficialSkewDegrees);

            if (isActiveState)
            {
                autoSelectGo = tr.gameObject;

                // Disable legacy rotating-material glow nodes so official FX_UI_Button_Auto renders cleanly.
                DisableChildIfPresent(tr, "Light1");
                DisableChildIfPresent(tr, "Light2");

                BuildAutoActiveDecorAndFx(tr);
            }
            else
            {
                EnsureTopBarButtonLabel(
                    tr,
                    tr.GetComponentInChildren<Text>(true),
                    "AUTO",
                    TopButtonInactiveTextColor,
                    addOutline8: false);
            }
        }

        private void BuildAutoActiveDecorAndFx(Transform autoSelectTransform)
        {
            var uiLayer = autoSelectTransform.gameObject.layer;

            // 1. Right-side yellow pattern decor clipped to the skewed card face.
            var decorMask = CreateAutoCardClipMask(autoSelectTransform, "AutoPatternMask", uiLayer);
            var patGo = new GameObject("PatternDecor", typeof(RectTransform), typeof(UiImage));
            patGo.layer = uiLayer;
            var patRt = patGo.GetComponent<RectTransform>();
            patRt.SetParent(decorMask, false);
            patRt.anchorMin = new Vector2(0.5f, 0.5f);
            patRt.anchorMax = new Vector2(0.5f, 0.5f);
            patRt.pivot = new Vector2(0.5f, 0.5f);
            patRt.sizeDelta = new Vector2(189f, 105f);
            patRt.anchoredPosition = new Vector2(48.5f, 5.8f);
            patRt.localScale = Vector3.one;

            var patImg = patGo.GetComponent<UiImage>();
            uiImages.Bind(patImg, UiAsset.Common_Btn_Normal_Y_S_Pt);
            patImg.color = Color.white;
            patImg.preserveAspect = false;
            patImg.raycastTarget = false;

            // NGUI label depth 42 sits above both the depth-33 decoration and FX.
            var label = EnsureTopBarButtonLabel(
                autoSelectTransform,
                autoSelectTransform.Find("Label")?.GetComponent<Text>(),
                "AUTO",
                AutoActiveTextColor,
                addOutline8: true);

            // 3. Official FX_UI_Button_Auto layer, both nodes of the retail prefab:
            //    fx_card = FX_MESH_UI_Side_2 + FX_TEX_Gra_L_01_clamp (0.5s activation wipe)
            //    line    = FX_MESH_UI_Side_1 + FX_TEX_Gra_W_06b (two symmetric golden streaks
            //              chasing each other around the 10 deg skewed perimeter, forever).
            var flowRootGo = new GameObject("AutoFlowFx", typeof(RectTransform));
            flowRootGo.layer = uiLayer;
            var flowRootRt = flowRootGo.GetComponent<RectTransform>();
            flowRootRt.SetParent(autoSelectTransform, false);
            flowRootRt.anchorMin = flowRootRt.anchorMax = new Vector2(0.5f, 0.5f);
            flowRootRt.sizeDelta = new Vector2(2f * 0.93461f * 140f * 1.11f, 2f * 0.381543f * 140f);
            flowRootRt.anchoredPosition = new Vector2(0f, 5.6f);
            flowRootRt.localScale = Vector3.one;
            label.transform.SetAsLastSibling();

            autoFlowCardGraphic = CreateAutoFlowGraphic(flowRootRt, "FxCard");
            autoFlowCardGraphic.color = Color.clear;
            autoFlowLineGraphic = CreateAutoFlowGraphic(flowRootRt, "FxLine");
            RefreshCard();
            RefreshLine();

            autoCardFlashElapsed = 0f;
            autoFlowScrollElapsed = 0f;
        }

        private static AutoButtonFlowGraphic CreateAutoFlowGraphic(RectTransform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;

            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;

            return go.AddComponent<AutoButtonFlowGraphic>();
        }

        private RectTransform CreateAutoCardClipMask(Transform parent, string name, int uiLayer)
        {
            var existing = parent.Find(name);
            if (existing != null)
            {
                return existing as RectTransform;
            }

            var maskGo = new GameObject(name, typeof(RectTransform), typeof(UiImage), typeof(Mask));
            maskGo.layer = uiLayer;
            var maskRt = maskGo.GetComponent<RectTransform>();
            maskRt.SetParent(parent, false);
            maskRt.anchorMin = Vector2.zero;
            maskRt.anchorMax = Vector2.one;
            // Inset inside Common_Bg_Raius5px_Shadow's outer drop shadow so pattern & sweep stay strictly on the card face.
            maskRt.offsetMin = new Vector2(4f, 11f);
            maskRt.offsetMax = new Vector2(-4f, -3f);
            maskRt.localScale = Vector3.one;

            var maskImg = maskGo.GetComponent<UiImage>();
            uiImages.Bind(maskImg, UiAsset.Common_Bg_Raius10px);
            maskImg.type = UiImage.Type.Sliced;
            maskImg.fillCenter = true;
            maskImg.color = Color.white;
            maskImg.raycastTarget = false;

            var mask = maskGo.GetComponent<Mask>();
            mask.showMaskGraphic = false;

            EnsureSkewComponent(maskGo, OfficialSkewDegrees);
            return maskRt;
        }

        private static void ApplyTopButtonFont(Text label, Font font)
        {
            if (font == RuntimeFontResolver.Default && RuntimeFontResolver.Rounded != null)
                TextArea.ApplyFont(label, RuntimeFontResolver.Rounded, FontStyle.Italic);
            else
                TextArea.ApplyFont(label, font, FontStyle.BoldAndItalic);
        }

        private Text EnsureTopBarButtonLabel(
            Transform parent,
            Text existingText,
            string labelContent,
            Color color,
            bool addOutline8)
        {
            Text txt = existingText;
            if (txt == null)
            {
                var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
                labelGo.layer = parent.gameObject.layer;
                var labelRt = labelGo.GetComponent<RectTransform>();
                labelRt.SetParent(parent, false);
                labelRt.localScale = Vector3.one;
                txt = labelGo.GetComponent<Text>();
            }

            var rt = txt.rectTransform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            // The bundled Latin glyphs sit lower and have smaller ink bounds than the
            // retail UILabel face. Calibrated on the fully visible 11010 [554] labels.
            var labelOffset = labelContent == "MENU" ? new Vector2(-3.1f, 12.5f) : new Vector2(0.7f, 11.3f);
            rt.offsetMin = rt.offsetMax = labelOffset;

            txt.text = labelContent;
            ApplyTopButtonFont(txt, currentFont != null ? currentFont : ResolveFallbackFont());
            txt.fontSize = 64;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = color;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;
            var outline = txt.GetComponent<Outline8Effect>() ?? txt.gameObject.AddComponent<Outline8Effect>();
            outline.effectColor = color;
            var stroke = addOutline8 ? 0.9f : 0.25f;
            outline.effectDistance = new Vector2(stroke, stroke);
            outline.useGraphicAlpha = true;

            if (!topButtonLabels.Contains(txt))
            {
                topButtonLabels.Add(txt);
            }

            return txt;
        }

        private void UpdateAutoButtonFx()
        {
            if (autoSelectGo == null) return;

            var isAutoActive = autoSelectGo.activeInHierarchy;
            if (!isAutoActive)
            {
                wasAutoSelectActive = false;
                return;
            }

            card.Retry();
            line.Retry();
            if (!wasAutoSelectActive)
            {
                wasAutoSelectActive = true;
                autoCardFlashElapsed = 0f;
                autoFlowScrollElapsed = 0f;
            }

            var dt = VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;

            // 1. fx_card: official 0.5s activation wipe. ColorOverLifetime #FFF68A -> black with
            //    _Main_Texture_No = 1, while UV.y rides the official offset curve.
            if (autoFlowCardGraphic != null)
            {
                if (autoCardFlashElapsed < AutoCardFlashDuration)
                {
                    autoCardFlashElapsed += dt;
                    var t = Mathf.Clamp01(autoCardFlashElapsed / AutoCardFlashDuration);
                    var fade = 1f - t;
                    autoFlowCardGraphic.color = new Color(
                        AutoCardFlashColor.r * 0.471698f * fade,
                        AutoCardFlashColor.g * 0.265540f * fade,
                        AutoCardFlashColor.b * 0.122375f * fade,
                        0f);
                    autoFlowCardGraphic.SetUvOffset(new Vector2(0f, ScenarioUiDataLibrary.AutoCardWipeCurve.Evaluate(t)));
                }
                else if (autoFlowCardGraphic.color.r > 0f)
                {
                    autoFlowCardGraphic.color = new Color(0f, 0f, 0f, 0f);
                    autoFlowCardGraphic.SetUvOffset(Vector2.zero);
                }
            }

            // 2. line: official UV.x scroll 0.0 -> 4.0 over 10.0s (Repeat wrap). FX_MESH_UI_Side_1's
            //    two halves both run UV.x 0 -> 1 around opposite sides, so the single scroll makes the
            //    two symmetric streaks chase each other around the whole border.
            if (autoFlowLineGraphic != null)
            {
                autoFlowScrollElapsed += dt;
                autoFlowLineGraphic.SetUvOffset(new Vector2(
                    Mathf.Repeat(autoFlowScrollElapsed * AutoFlowScrollCyclesPerSecond, 4f),
                    0f));
            }
        }

        private void ApplyMenuButtonOpenState(bool isOpen)
        {
            if (menuButtonImage != null)
            {
                uiImages.Bind(menuButtonImage, isOpen ? UiAsset.Common_Bg_Raius10px : UiAsset.Common_Bg_Raius5px_Shadow);
                menuButtonImage.type = UiImage.Type.Sliced;
                menuButtonImage.fillCenter = true;
                menuButtonImage.pixelsPerUnitMultiplier = 1f;
                menuButtonImage.color = isOpen ? MenuOpenBgColor : Color.white;
            }

            if (menuButton != null)
            {
                var cb = menuButton.colors;
                cb.normalColor = Color.white;
                cb.highlightedColor = isOpen
                    ? new Color(1.08f, 1.08f, 1.08f, 1f)
                    : new Color(0.95f, 0.97f, 1f, 1f);
                cb.pressedColor = new Color(0.88f, 0.88f, 0.88f, 1f);
                cb.selectedColor = Color.white;
                cb.fadeDuration = 0.06f;
                menuButton.colors = cb;
            }

            if (menuButtonLabel != null)
            {
                menuButtonLabel.color = isOpen ? Color.white : TopButtonInactiveTextColor;
                var outline = menuButtonLabel.GetComponent<Outline8Effect>();
                if (outline != null) outline.effectColor = menuButtonLabel.color;
            }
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
            var backdropGo = new GameObject("MenuPopupBackdrop", typeof(RectTransform), typeof(UiImage), typeof(Button));
            backdropGo.layer = uiLayer;
            var backdropRt = backdropGo.GetComponent<RectTransform>();
            backdropRt.SetParent(rootRt, false);
            backdropRt.anchorMin = Vector2.zero;
            backdropRt.anchorMax = Vector2.one;
            backdropRt.offsetMin = Vector2.zero;
            backdropRt.offsetMax = Vector2.zero;

            var backdropImg = backdropGo.GetComponent<UiImage>();
            backdropImg.color = new Color(0f, 0f, 0f, 0f);
            backdropImg.raycastTarget = true;

            var backdropBtn = backdropGo.GetComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            backdropBtn.onClick.AddListener(() =>
            {
                PlayUiClick();
                CloseMenuPopup();
            });

            // Official FrontUI/Top/MenuPopup horizontal 4-icon bar (722x198 NGUI, 2960x1440 Fit scaled).
            var panelGo = new GameObject("MenuPopup", typeof(RectTransform), typeof(UiImage));
            panelGo.layer = uiLayer;
            menuPopupPanelRect = panelGo.GetComponent<RectTransform>();
            menuPopupPanelRect.SetParent(rootRt, false);
            menuPopupPanelRect.anchorMin = new Vector2(1f, 1f);
            menuPopupPanelRect.anchorMax = new Vector2(1f, 1f);
            menuPopupPanelRect.pivot = new Vector2(1f, 1f);
            menuPopupPanelRect.sizeDelta = new Vector2(MenuPopupWidth, MenuPopupHeight);
            menuPopupPanelRect.localScale = Vector3.one;

            var panelImg = panelGo.GetComponent<UiImage>();
            uiImages.Bind(panelImg, UiAsset.Common_Bg_Raius20px);
            panelImg.type = UiImage.Type.Sliced;
            panelImg.fillCenter = true;
            panelImg.pixelsPerUnitMultiplier = 1f;
            panelImg.color = MenuPopupBgColor;
            panelImg.raycastTarget = true;

            EnsureSkewComponent(panelGo, OfficialSkewDegrees);

            var panelShadow = panelGo.AddComponent<Shadow>();
            panelShadow.effectColor = new Color(16f / 255f, 33f / 255f, 48f / 255f, 0.22f);
            panelShadow.effectDistance = new Vector2(0f, -5.33f);

            // Icon buttons use a short caption while the texture is unavailable.
            // Official 2960x1440 NGUI X offsets relative to Sprite center (145): -251, -84, +83, +253.
            CreateMenuIconButton(
                menuPopupPanelRect,
                "HideBtn",
                UiAsset.Common_UIHide_Icon, "隐藏",
                new Vector2(90f, 76f),
                new Vector2(-251f, 0f),
                OnClickHide);

            CreateMenuIconButton(
                menuPopupPanelRect,
                "SetBtn",
                UiAsset.Common_Top_Option_Btn, "设置",
                new Vector2(78f, 80f),
                new Vector2(-84f, 0f),
                OnClickSet);

            CreateMenuIconButton(
                menuPopupPanelRect,
                "LogBtn",
                UiAsset.Common_Log_Icon, "记录",
                new Vector2(86f, 62f),
                new Vector2(83f, 0f),
                OnClickLog);

            CreateMenuIconButton(
                menuPopupPanelRect,
                "SkipBtn",
                UiAsset.Common_Skip_Icon, "跳过",
                new Vector2(88f, 52f),
                new Vector2(253f, 0f),
                OnClickSkip);

            UpdateMenuPopupPosition(force: true);
            menuPopupRoot.SetActive(false);
        }

        private void CreateMenuIconButton(
            Transform parent,
            string objName,
            UiAsset iconAsset, string fallbackText,
            Vector2 iconSize,
            Vector2 anchoredPos,
            UnityEngine.Events.UnityAction onClick)
        {
            var uiLayer = parent.gameObject.layer;
            var btnGo = new GameObject(objName, typeof(RectTransform), typeof(UiImage), typeof(Button));
            btnGo.layer = uiLayer;
            var rt = btnGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(MenuIconBtnWidth, MenuIconBtnHeight);
            rt.localScale = Vector3.one;

            var img = btnGo.GetComponent<UiImage>();
            uiImages.Bind(img, UiAsset.Common_Btn_BG);
            img.type = UiImage.Type.Sliced;
            img.fillCenter = true;
            img.pixelsPerUnitMultiplier = 1f;
            img.color = Color.white;

            EnsureSkewComponent(btnGo, OfficialSkewDegrees);

            var btn = btnGo.GetComponent<Button>();
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            var cb = btn.colors;
            cb.normalColor = MenuItemNormalColor;
            cb.highlightedColor = MenuItemHoverColor;
            cb.pressedColor = MenuItemPressedColor;
            cb.selectedColor = MenuItemNormalColor;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            // Unskewed (0 deg) pure white official icon child.
            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(UiImage));
            iconGo.layer = uiLayer;
            var iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.SetParent(rt, false);
            iconRt.anchorMin = new Vector2(0.5f, 0.5f);
            iconRt.anchorMax = new Vector2(0.5f, 0.5f);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.anchoredPosition = new Vector2(0f, MenuIconOffsetY);
            iconRt.sizeDelta = iconSize;
            iconRt.localScale = Vector3.one;

            var iconImg = iconGo.GetComponent<UiImage>();
            iconImg.color = Color.white;
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;

            var captionGo = new GameObject("Fallback", typeof(RectTransform), typeof(Text));
            captionGo.layer = uiLayer;
            var caption = captionGo.GetComponent<Text>();
            caption.rectTransform.SetParent(rt, false);
            caption.rectTransform.anchorMin = Vector2.zero;
            caption.rectTransform.anchorMax = Vector2.one;
            caption.rectTransform.offsetMin = caption.rectTransform.offsetMax = Vector2.zero;
            TextArea.ApplyFont(caption, currentFont);
            caption.text = fallbackText;
            caption.fontSize = 43;
            caption.alignment = TextAnchor.MiddleCenter;
            caption.raycastTarget = false;
            managedTexts.Add(caption);
            uiImages.Bind(iconImg, iconAsset, caption);
        }

        private void BuildShowUiButton()
        {
            var uiLayer = frontSideRoot.gameObject.layer;

            showUiBtnRoot = new GameObject("ShowUIBtn", typeof(RectTransform), typeof(UiImage), typeof(Button));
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

            var img = showUiBtnRoot.GetComponent<UiImage>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;

            var btn = showUiBtnRoot.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            btn.onClick.AddListener(() => RestoreFrontUi(playSfx: true));

            showUiBtnRoot.SetActive(false);
        }

        private static void ClearNonInputSelection()
        {
            var es = EventSystem.current;
            if (es == null) return;
            var selected = es.currentSelectedGameObject;
            if (selected != null && selected.GetComponent<InputField>() == null)
            {
                es.SetSelectedGameObject(null);
            }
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
            var backdropGo = new GameObject("DimBackdrop", typeof(RectTransform), typeof(UiImage), typeof(Button));
            backdropGo.layer = uiLayer;
            var backdropRt = backdropGo.GetComponent<RectTransform>();
            backdropRt.SetParent(rootRt, false);
            backdropRt.anchorMin = Vector2.zero;
            backdropRt.anchorMax = Vector2.one;
            backdropRt.offsetMin = Vector2.zero;
            backdropRt.offsetMax = Vector2.zero;

            var backdropImg = backdropGo.GetComponent<UiImage>();
            backdropImg.color = ModalBackdropColor;
            backdropImg.raycastTarget = true;

            var backdropBtn = backdropGo.GetComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            backdropBtn.onClick.AddListener(() =>
            {
                PlayUiClick();
                CloseSkipPopup();
            });

            // Centered official modal card using Common_Popup_Bg (or Common_Bg_Raius20px fallback).
            var cardGo = new GameObject("ModalCard", typeof(RectTransform), typeof(UiImage));
            cardGo.layer = uiLayer;
            var cardRt = cardGo.GetComponent<RectTransform>();
            cardRt.SetParent(rootRt, false);
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.sizeDelta = new Vector2(1020f, 620f);
            cardRt.anchoredPosition = Vector2.zero;
            cardRt.localScale = Vector3.one;

            var cardImg = cardGo.GetComponent<UiImage>();
            uiImages.Bind(cardImg, UiAsset.Common_Popup_Bg);
            cardImg.type = UiImage.Type.Sliced;
            cardImg.fillCenter = true;
            cardImg.pixelsPerUnitMultiplier = SliceScale1440To1080;
            cardImg.color = Color.white;
            cardImg.raycastTarget = true;

            // Transparent header band aligned to Common_Popup_Bg's baked top strip (145 * 0.75 = 108.75px).
            var headerGo = new GameObject("Header", typeof(RectTransform));
            headerGo.layer = uiLayer;
            var headerRt = headerGo.GetComponent<RectTransform>();
            headerRt.SetParent(cardRt, false);
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.anchoredPosition = Vector2.zero;
            headerRt.sizeDelta = new Vector2(0f, 108f);

            // Title text.
            var titleGo = new GameObject("TitleText", typeof(RectTransform), typeof(Text));
            titleGo.layer = uiLayer;
            var titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.SetParent(headerRt, false);
            titleRt.anchorMin = new Vector2(0f, 0f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.offsetMin = new Vector2(88f, 14f);
            titleRt.offsetMax = new Vector2(-88f, -6f);

            skipPopupTitleText = titleGo.GetComponent<Text>();
            skipPopupTitleText.text = "跳过剧情";
            TextArea.ApplyFont(skipPopupTitleText, currentFont != null ? currentFont : ResolveFallbackFont(), FontStyle.Bold);
            skipPopupTitleText.fontSize = 40;
            skipPopupTitleText.alignment = TextAnchor.MiddleCenter;
            skipPopupTitleText.color = ModalTitleColor;
            skipPopupTitleText.resizeTextForBestFit = true;
            skipPopupTitleText.resizeTextMinSize = 26;
            skipPopupTitleText.resizeTextMaxSize = 40;
            skipPopupTitleText.raycastTarget = false;
            managedTexts.Add(skipPopupTitleText);

            // Yellow decorative accent bar beneath title.
            var accentGo = new GameObject("YellowAccentLine", typeof(RectTransform), typeof(UiImage));
            accentGo.layer = uiLayer;
            var accentRt = accentGo.GetComponent<RectTransform>();
            accentRt.SetParent(headerRt, false);
            accentRt.anchorMin = new Vector2(0.5f, 0f);
            accentRt.anchorMax = new Vector2(0.5f, 0f);
            accentRt.pivot = new Vector2(0.5f, 0f);
            accentRt.anchoredPosition = new Vector2(0f, 4f);
            accentRt.sizeDelta = new Vector2(160f, 6f);

            var accentImg = accentGo.GetComponent<UiImage>();
            accentImg.color = ModalYellowAccentColor;
            accentImg.raycastTarget = false;
            EnsureSkewComponent(accentGo, OfficialSkewDegrees);

            // Top-right borderless official close icon button (Common_Icon_Close).
            var closeBtnGo = new GameObject("CloseButton", typeof(RectTransform), typeof(UiImage), typeof(Button));
            closeBtnGo.layer = uiLayer;
            var closeBtnRt = closeBtnGo.GetComponent<RectTransform>();
            closeBtnRt.SetParent(headerRt, false);
            closeBtnRt.anchorMin = new Vector2(1f, 0.5f);
            closeBtnRt.anchorMax = new Vector2(1f, 0.5f);
            closeBtnRt.pivot = new Vector2(1f, 0.5f);
            closeBtnRt.anchoredPosition = new Vector2(-24f, 0f);
            closeBtnRt.sizeDelta = new Vector2(64f, 64f);

            var closeHitImg = closeBtnGo.GetComponent<UiImage>();
            closeHitImg.color = new Color(0f, 0f, 0f, 0f);
            closeHitImg.raycastTarget = true;

            var closeBtn = closeBtnGo.GetComponent<Button>();
            closeBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            closeBtn.onClick.AddListener(() =>
            {
                PlayUiClick();
                CloseSkipPopup();
            });

            var closeIconGo = new GameObject("Icon", typeof(RectTransform), typeof(UiImage));
            closeIconGo.layer = uiLayer;
            var closeIconRt = closeIconGo.GetComponent<RectTransform>();
            closeIconRt.SetParent(closeBtnRt, false);
            closeIconRt.anchorMin = new Vector2(0.5f, 0.5f);
            closeIconRt.anchorMax = new Vector2(0.5f, 0.5f);
            closeIconRt.pivot = new Vector2(0.5f, 0.5f);
            closeIconRt.anchoredPosition = Vector2.zero;
            closeIconRt.sizeDelta = new Vector2(44f, 44f);
            closeIconRt.localScale = Vector3.one;

            var closeIconImg = closeIconGo.GetComponent<UiImage>();
            uiImages.Bind(closeIconImg, UiAsset.Common_Icon_Close);
            closeIconImg.color = Color.white;
            closeIconImg.preserveAspect = true;
            closeIconImg.raycastTarget = false;

            closeBtn.targetGraphic = closeIconImg;
            closeBtn.transition = Selectable.Transition.ColorTint;
            var closeColors = closeBtn.colors;
            closeColors.normalColor = CloseIconNormalColor;
            closeColors.highlightedColor = CloseIconHoverColor;
            closeColors.pressedColor = CloseIconPressedColor;
            closeColors.selectedColor = CloseIconNormalColor;
            closeColors.fadeDuration = 0.06f;
            closeBtn.colors = closeColors;

            // Recessed scrollable summary container using Common_List_Inbox.
            var scrollGo = new GameObject("SummaryScrollView", typeof(RectTransform), typeof(UiImage), typeof(ScrollRect));
            scrollGo.layer = uiLayer;
            var scrollRt = scrollGo.GetComponent<RectTransform>();
            scrollRt.SetParent(cardRt, false);
            scrollRt.anchorMin = new Vector2(0f, 0f);
            scrollRt.anchorMax = new Vector2(1f, 1f);
            scrollRt.offsetMin = new Vector2(46f, 140f);
            scrollRt.offsetMax = new Vector2(-46f, -124f);

            var scrollBgImg = scrollGo.GetComponent<UiImage>();
            uiImages.Bind(scrollBgImg, UiAsset.Common_List_Inbox);
            scrollBgImg.type = UiImage.Type.Sliced;
            scrollBgImg.fillCenter = true;
            scrollBgImg.pixelsPerUnitMultiplier = SliceScale1440To1080;
            scrollBgImg.color = Color.white;
            scrollBgImg.raycastTarget = true;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(UiImage), typeof(RectMask2D));
            viewportGo.layer = uiLayer;
            var viewportRt = viewportGo.GetComponent<RectTransform>();
            viewportRt.SetParent(scrollRt, false);
            viewportRt.anchorMin = Vector2.zero;
            viewportRt.anchorMax = Vector2.one;
            viewportRt.offsetMin = new Vector2(12f, 10f);
            viewportRt.offsetMax = new Vector2(-12f, -10f);

            var viewportImg = viewportGo.GetComponent<UiImage>();
            viewportImg.color = new Color(0f, 0f, 0f, 0f);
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
            vlg.padding = new RectOffset(24, 24, 18, 18);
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
            TextArea.ApplyFont(skipPopupSummaryText, currentFont != null ? currentFont : ResolveFallbackFont());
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
                new Vector2(-180f, 46f),
                new Vector2(286f, 74f),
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
                new Vector2(180f, 46f),
                new Vector2(286f, 74f),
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
            var btnGo = new GameObject(objName, typeof(RectTransform), typeof(UiImage), typeof(Button));
            btnGo.layer = uiLayer;
            var rt = btnGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;

            var img = btnGo.GetComponent<UiImage>();
            uiImages.Bind(img, UiAsset.Common_Btn_BG);
            img.type = UiImage.Type.Sliced;
            img.fillCenter = true;
            img.pixelsPerUnitMultiplier = 1f;
            img.color = Color.white;

            EnsureSkewComponent(btnGo, OfficialSkewDegrees);

            var btn = btnGo.GetComponent<Button>();
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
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
            txtRt.offsetMin = new Vector2(0f, 4f);
            txtRt.offsetMax = Vector2.zero;

            var txt = txtGo.GetComponent<Text>();
            txt.text = label;
            TextArea.ApplyFont(txt, currentFont != null ? currentFont : ResolveFallbackFont(), FontStyle.Bold);
            txt.fontSize = 30;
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
            var canvasSize = ResolveCanvasSize();
            if (!force && sw == lastScreenWidth && sh == lastScreenHeight &&
                canvasSize == lastMenuPopupCanvasSize && safe == lastSafeArea)
            {
                return;
            }

            lastScreenWidth = sw;
            lastScreenHeight = sh;
            lastMenuPopupCanvasSize = canvasSize;
            lastSafeArea = safe;

            var canvasWidth = canvasSize.x;
            var canvasHeight = canvasSize.y;

            TextArea.GetHorizontalSafeAreaInsets(canvasWidth, out var safeLeftInset, out var safeRightInset);
            GetVerticalSafeAreaInsets(canvasHeight, out var safeTopInset, out var safeBottomInset);

            var fit = Mathf.Min((canvasWidth - safeLeftInset - safeRightInset) / 2960f,
                (canvasHeight - safeTopInset - safeBottomInset) / 1440f);
            if (fit <= 0f) fit = 1f;
            menuPopupPanelRect.localScale = new Vector3(fit, fit, 1f);

            var scaledWidth = MenuPopupWidth * fit;
            var scaledHeight = MenuPopupHeight * fit;
            var margin = MenuPopupScreenMargin * fit;
            var gap = MenuPopupGapFromButton * fit;

            // Skew horizontal overhang at top-right/bottom-left corners: halfHeight * tan(10 deg).
            var skewOverhang = scaledHeight * 0.5f * Mathf.Tan(OfficialSkewDegrees * Mathf.Deg2Rad);
            var targetX = -40f * fit - safeRightInset - skewOverhang;
            var targetY = -(162.4f * fit + gap) - safeTopInset;

            if (menuButtonRect != null && frontSideRoot is RectTransform frontRt)
            {
                var corners = new Vector3[4];
                menuButtonRect.GetWorldCorners(corners);
                var bottomRightLocal = frontRt.InverseTransformPoint(corners[3]);
                var frontRect = frontRt.rect;
                // Convert to top-right anchored coordinates (anchor = (1,1), pivot = (1,1)).
                targetX = (bottomRightLocal.x - frontRect.xMax) - skewOverhang;
                targetY = (bottomRightLocal.y - frontRect.yMax) - gap;
            }

            // Clamp within horizontal & top SafeArea bounds so the fitted 722x198 bar never clips off-screen.
            var maxX = -(margin + safeRightInset + skewOverhang);
            var minX = -(canvasWidth - safeLeftInset - scaledWidth - margin - skewOverhang);
            targetX = minX > maxX ? maxX : Mathf.Clamp(targetX, minX, maxX);

            var maxY = -(margin + safeTopInset);
            var minY = -(canvasHeight - scaledHeight - margin);
            targetY = minY > maxY ? maxY : Mathf.Clamp(targetY, minY, maxY);

            menuPopupPanelRect.anchoredPosition = new Vector2(targetX, targetY);
        }

        private Vector2 ResolveCanvasSize()
        {
            var canvas = frontSideRoot != null ? frontSideRoot.GetComponentInParent<Canvas>() : GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                var rt = canvas.GetComponent<RectTransform>();
                if (rt != null && rt.rect.width > 1f && rt.rect.height > 1f)
                {
                    return rt.rect.size;
                }
            }

            return new Vector2(1920f, 1080f);
        }

        private static void GetVerticalSafeAreaInsets(float canvasHeight, out float topInset, out float bottomInset)
        {
            topInset = 0f;
            bottomInset = 0f;
            var sh = Screen.height;
            if (sh <= 0 || canvasHeight <= 0f)
            {
                return;
            }

            var safe = Screen.safeArea;
            if (safe.height <= 0f || (safe.yMin <= 0.5f && safe.yMax >= sh - 0.5f))
            {
                return;
            }

            bottomInset = Mathf.Max(0f, (safe.yMin / sh) * canvasHeight);
            topInset = Mathf.Max(0f, ((sh - safe.yMax) / sh) * canvasHeight);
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
            // DialogueLog.Open() / Close() plays the UI click SFX once; avoid double click sound here.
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

        private static void EnsureSkewComponent(GameObject go, float degrees)
        {
            if (go == null) return;
            var skew = go.GetComponent<UiSkewEffect>() ?? go.AddComponent<UiSkewEffect>();
            skew.SkewDegrees = degrees;
        }

        private static void DisableChildIfPresent(Transform parent, string childName)
        {
            var child = parent != null ? parent.Find(childName) : null;
            if (child != null && child.gameObject.activeSelf)
            {
                child.gameObject.SetActive(false);
            }
        }

        private static Font ResolveFallbackFont()
        {
            var rounded = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            if (rounded != null) return rounded;
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
    }
}

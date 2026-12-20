using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ArisStudio
{
    public class OtherShortcut : MonoBehaviour
    {
        private const float PlayAdvanceCooldown = 0.15f;
        private const float CtrlFastForwardInterval = 0.06f;
        private const float LogOpenScrollCooldown = 0.2f;

        public GameObject settingArea, autoButtonDefault, autoButtonSelect;
        public DebugConsole debugConsole;
        public MainControl mainControl;

        private float scrollCooldownTimer;
        private float ctrlSkipTimer;
        private SelectButton cachedSelectButton;
        private ScreenSetting cachedScreenSetting;
        private SettingMenu cachedSettingMenu;
        private SoundFactory cachedSoundFactory;

        internal static int LastHotkeyConsumedFrame { get; private set; } = -1;

        private void Update()
        {
            if (VideoExportController.IsActive)
            {
                return;
            }

            if (scrollCooldownTimer > 0f)
            {
                scrollCooldownTimer -= Time.unscaledDeltaTime;
            }

            if (debugConsole.gameObject.activeSelf)
            {
                if (Input.GetKeyDown(KeyCode.Return))
                {
                    debugConsole.RunCommand();
                }

                if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.D))
                {
                    debugConsole.gameObject.SetActive(false);
                }

                return;
            }

            if (IsInputFieldFocused())
            {
                ctrlSkipTimer = 0f;
                return;
            }

            if (mainControl != null && mainControl.IsDialogueLogOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.L) || Input.GetMouseButtonDown(1))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    mainControl.CloseDialogueLog();
                }

                ctrlSkipTimer = 0f;
                return;
            }

            if (OfficialTopBarPopup.LastHotkeyConsumedFrame == Time.frameCount)
            {
                ctrlSkipTimer = 0f;
                return;
            }

            if (mainControl != null && mainControl.IsFrontUiHidden)
            {
                if (Input.GetKeyDown(KeyCode.H))
                {
                    LastHotkeyConsumedFrame = Time.frameCount;
                    mainControl.ToggleUiVisibility();
                }
                else if (Input.GetKeyDown(KeyCode.F))
                {
                    ToggleFullScreen();
                }

                ctrlSkipTimer = 0f;
                return;
            }

            if (Input.GetKeyDown(KeyCode.M))
            {
                var settingOpen = settingArea != null && settingArea.activeSelf;
                if (!settingOpen && mainControl != null &&
                    (mainControl.IsBannerActive || mainControl.IsEndingSequenceActive ||
                     (!mainControl.IsMenuAvailableForUser && !mainControl.IsEndingOverlayActive)))
                {
                    ctrlSkipTimer = 0f;
                    return;
                }

                if (cachedSettingMenu == null)
                {
                    cachedSettingMenu = FindObjectOfType<SettingMenu>(true);
                }

                if (cachedSettingMenu != null)
                {
                    cachedSettingMenu.ChangeMenuState();
                }
                else if (settingArea != null)
                {
                    settingArea.SetActive(!settingArea.activeSelf);
                }

                ctrlSkipTimer = 0f;
                return;
            }

            if (mainControl != null && mainControl.IsTopBarPopupOpen)
            {
                ctrlSkipTimer = 0f;
                return;
            }

            var isStoryPlaybackMode = settingArea == null || !settingArea.activeSelf;
            var isEndingSequence = mainControl != null && mainControl.IsEndingSequenceActive;
            var isEndingOverlay = mainControl != null && mainControl.IsEndingOverlayActive;
            var isBannerActive = mainControl != null && mainControl.IsBannerActive;
            if (isStoryPlaybackMode)
            {
                if (Input.GetKeyDown(KeyCode.D))
                {
                    debugConsole.gameObject.SetActive(true);
                }

                if (Input.GetKeyDown(KeyCode.A) && !isBannerActive && !isEndingSequence && !isEndingOverlay &&
                    (mainControl == null || mainControl.IsMenuAvailableForUser))
                {
                    if (autoButtonDefault != null && autoButtonDefault.activeInHierarchy)
                    {
                        if (mainControl != null) mainControl.SetAuto(true);
                        autoButtonDefault.SetActive(false);
                        if (autoButtonSelect != null) autoButtonSelect.SetActive(true);
                        PlayUiClickSfx();
                        return;
                    }

                    if (autoButtonSelect != null && autoButtonSelect.activeInHierarchy)
                    {
                        if (mainControl != null) mainControl.SetAuto(false);
                        if (autoButtonDefault != null) autoButtonDefault.SetActive(true);
                        autoButtonSelect.SetActive(false);
                        PlayUiClickSfx();
                        return;
                    }
                }

                if (Input.GetKeyDown(KeyCode.R))
                {
                    mainControl.LoadTextData();
                }

                if (Input.GetKeyDown(KeyCode.Space) && !isEndingSequence)
                {
                    mainControl.SetPlay();
                }

                if (Input.GetKeyDown(KeyCode.F))
                {
                    ToggleFullScreen();
                }

                if (Input.GetKeyDown(KeyCode.L) && mainControl != null && !isBannerActive && !isEndingSequence)
                {
                    mainControl.ToggleDialogueLog();
                    return;
                }

                if (Input.mouseScrollDelta.y > 0.05f && scrollCooldownTimer <= 0f && mainControl != null &&
                    !isBannerActive && !isEndingSequence)
                {
                    mainControl.OpenDialogueLog();
                    scrollCooldownTimer = LogOpenScrollCooldown;
                    return;
                }

                if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && !isEndingSequence)
                {
                    mainControl.SetPlay();
                }

                if (Input.mouseScrollDelta.y < -0.05f && scrollCooldownTimer <= 0f && !isEndingSequence)
                {
                    mainControl.SetPlay();
                    scrollCooldownTimer = PlayAdvanceCooldown;
                }

                var isCtrlHeld = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                if (isCtrlHeld && !Input.GetKey(KeyCode.D) && !IsSelectChoiceActive())
                {
                    ctrlSkipTimer += Time.unscaledDeltaTime;
                    if (ctrlSkipTimer >= CtrlFastForwardInterval)
                    {
                        ctrlSkipTimer = 0f;
                        if (mainControl != null) mainControl.FastForwardStep();
                    }
                }
                else
                {
                    ctrlSkipTimer = 0f;
                }
            }
            else
            {
                ctrlSkipTimer = 0f;
            }

            if (Input.GetKeyDown(KeyCode.H) && isStoryPlaybackMode && !isBannerActive && !isEndingSequence && !isEndingOverlay)
            {
                LastHotkeyConsumedFrame = Time.frameCount;
                mainControl.ToggleUiVisibility();
            }
        }

        private static bool IsInputFieldFocused()
        {
            return EventSystem.current != null &&
                   EventSystem.current.currentSelectedGameObject != null &&
                   EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null;
        }

        private void PlayUiClickSfx()
        {
            if (cachedSoundFactory == null)
            {
                cachedSoundFactory = FindObjectOfType<SoundFactory>(true);
            }

            cachedSoundFactory?.PlayUiClickSfx();
        }

        private bool IsSelectChoiceActive()
        {
            if (cachedSelectButton == null)
            {
                cachedSelectButton = mainControl != null && mainControl.selectButton != null
                    ? mainControl.selectButton
                    : FindObjectOfType<SelectButton>(true);
            }

            return cachedSelectButton != null && cachedSelectButton.IsSelecting;
        }

        private void ToggleFullScreen()
        {
            if (cachedScreenSetting == null)
            {
                cachedScreenSetting = FindObjectOfType<ScreenSetting>(true);
            }

            if (cachedScreenSetting != null)
            {
                cachedScreenSetting.ChangeFullScreen();
                return;
            }

            Screen.fullScreen = !Screen.fullScreen;
            PlayerPrefs.SetInt("ArisStudio.FullScreen", Screen.fullScreen ? 1 : 0);
            PlayerPrefs.Save();
        }
    }
}
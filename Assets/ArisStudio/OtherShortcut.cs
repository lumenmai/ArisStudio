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
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.L))
                {
                    mainControl.CloseDialogueLog();
                }

                ctrlSkipTimer = 0f;
                return;
            }

            if (Input.GetKeyDown(KeyCode.M))
            {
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

            if (Input.GetKeyDown(KeyCode.D))
            {
                debugConsole.gameObject.SetActive(true);
            }

            if (Input.GetKeyDown(KeyCode.A))
            {
                if (autoButtonDefault.activeSelf)
                {
                    mainControl.SetAuto(true);
                    autoButtonDefault.SetActive(false);
                    autoButtonSelect.SetActive(true);
                    return;
                }

                if (autoButtonSelect.activeSelf)
                {
                    mainControl.SetAuto(false);
                    autoButtonDefault.SetActive(true);
                    autoButtonSelect.SetActive(false);
                    return;
                }
            }

            if (Input.GetKeyDown(KeyCode.R))
            {
                mainControl.LoadTextData();
            }

            if (Input.GetKeyDown(KeyCode.Space))
            {
                mainControl.SetPlay();
            }

            if (Input.GetKeyDown(KeyCode.F))
            {
                ToggleFullScreen();
            }

            var isStoryPlaybackMode = settingArea == null || !settingArea.activeSelf;
            if (isStoryPlaybackMode)
            {
                if (Input.GetKeyDown(KeyCode.L) && mainControl != null)
                {
                    mainControl.ToggleDialogueLog();
                    return;
                }

                if (Input.mouseScrollDelta.y > 0.05f && scrollCooldownTimer <= 0f && mainControl != null)
                {
                    mainControl.OpenDialogueLog();
                    scrollCooldownTimer = LogOpenScrollCooldown;
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                {
                    mainControl.SetPlay();
                }

                if (Input.mouseScrollDelta.y < -0.05f && scrollCooldownTimer <= 0f)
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

            if (Input.GetKeyDown(KeyCode.H) && isStoryPlaybackMode)
            {
                mainControl.ToggleUiVisibility();
            }
        }

        private static bool IsInputFieldFocused()
        {
            return EventSystem.current != null &&
                   EventSystem.current.currentSelectedGameObject != null &&
                   EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null;
        }

        private bool IsSelectChoiceActive()
        {
            if (cachedSelectButton == null)
            {
                cachedSelectButton = mainControl != null && mainControl.selectButton != null
                    ? mainControl.selectButton
                    : FindObjectOfType<SelectButton>(true);
            }

            if (cachedSelectButton == null) return false;

            if ((cachedSelectButton.button1 != null && cachedSelectButton.button1.gameObject.activeInHierarchy) ||
                (cachedSelectButton.button21 != null && cachedSelectButton.button21.gameObject.activeInHierarchy) ||
                (cachedSelectButton.button31 != null && cachedSelectButton.button31.gameObject.activeInHierarchy))
            {
                return true;
            }

            var activeChildButtons = cachedSelectButton.GetComponentsInChildren<Button>(false);
            for (var i = 0; i < activeChildButtons.Length; i++)
            {
                if (activeChildButtons[i] != null && activeChildButtons[i].gameObject != cachedSelectButton.gameObject)
                {
                    return true;
                }
            }

            return false;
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
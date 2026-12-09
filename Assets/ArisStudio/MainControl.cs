using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace ArisStudio
{
    public partial class MainControl : MonoBehaviour
    {
        public DebugConsole debugConsole;

        [Header("InputField")] public InputField loadTxtInputField;
        public InputField setWebPathInputField;

        [Header("TextArea")] public TextArea textArea;

        [Header("SelectButton")] public SelectButton selectButton;

        [Header("Label")] public Label label;

        [Header("Banner")] public Banner banner;

        private SprFactory sprFactory;
        private ImageFactory imageFactory;
        private SoundFactory soundFactory;
        private ScreenEffectFactory screenEffectFactory;
        private BgSprFactory bgSprFactory;
        private CameraController cameraController;
        private ScreenFilterEffect screenFilterEffect;
        private VideoFactory videoFactory;
        private BgFxFactory bgFxFactory;
        private TransitionController transitionController;
        private End end;
        private GameObject menuGo;
        private DialogueLog dialogueLog;
        private SubtitleOverlay subtitleOverlay;
        private GameObject settingAreaGo;
        private OfficialSettingAreaSkin settingAreaSkin;
        private enum DialogueDisplayMode
        {
            Auto,
            Box,
            Frameless
        }

        private DialogueDisplayMode dialogueDisplayMode = DialogueDisplayMode.Auto;
        private string pendingSpeakerId = string.Empty;
        private bool voiceTriggeredInCurrentBeat;

        private bool isPlaying, isTyping, isSelecting, isBanner, isBannerClosing;

        private bool uiMenuHidden;
        private bool uiTextHidden;
        private bool uiHotkeyHidden;
        private bool uiTextWasActiveBeforeHide;
        private bool uiTextWasActiveBeforeHotkey;
        private bool uiLabelWasActiveBeforeHotkey;
        private bool l2dAutoHidUi;
        private const float UiFadeDuration = 0.5f;
        private CanvasGroup textAreaCanvasGroup;
        private Coroutine textAreaFadeCoroutine;
        private CanvasGroup menuCanvasGroup;
        private Coroutine menuFadeCoroutine;

        private bool isAuto;
        private float autoTimer;
        private float autoSeconds = 1.5f;
        private bool autoWaitVoice = true;
        private bool autoSelectEnabled;
        private bool optionShowScriptOnSelection;

        private const int MaxCommandsPerFrame = 64;
        private const string PlayerUserNamePrefKey = "ArisStudio.PlayerUserName";
        private const string PlayerCallNamePrefKey = "ArisStudio.PlayerCallName";
        public const string DefaultPlayerUserName = "Sensei";
        public const string DefaultPlayerCallName = "老师";
        private static bool playerNamesLoaded;
        private static string playerUserName = DefaultPlayerUserName;
        private static string playerCallName = DefaultPlayerCallName;

        private static void EnsurePlayerNamesLoaded()
        {
            if (playerNamesLoaded) return;
            playerNamesLoaded = true;
            if (PlayerPrefs.HasKey(PlayerUserNamePrefKey))
            {
                var saved = PlayerPrefs.GetString(PlayerUserNamePrefKey, DefaultPlayerUserName);
                playerUserName = string.IsNullOrWhiteSpace(saved) ? DefaultPlayerUserName : saved.Trim();
            }
            if (PlayerPrefs.HasKey(PlayerCallNamePrefKey))
            {
                var saved = PlayerPrefs.GetString(PlayerCallNamePrefKey, DefaultPlayerCallName);
                playerCallName = string.IsNullOrWhiteSpace(saved) ? DefaultPlayerCallName : saved.Trim();
            }
        }

        public static string PlayerUserName
        {
            get
            {
                EnsurePlayerNamesLoaded();
                return string.IsNullOrEmpty(playerUserName) ? DefaultPlayerUserName : playerUserName;
            }
            set
            {
                EnsurePlayerNamesLoaded();
                playerUserName = string.IsNullOrWhiteSpace(value) ? DefaultPlayerUserName : value.Trim();
                PlayerPrefs.SetString(PlayerUserNamePrefKey, playerUserName);
                PlayerPrefs.Save();
            }
        }

        public static string PlayerCallName
        {
            get
            {
                EnsurePlayerNamesLoaded();
                return string.IsNullOrEmpty(playerCallName) ? DefaultPlayerCallName : playerCallName;
            }
            set
            {
                EnsurePlayerNamesLoaded();
                playerCallName = string.IsNullOrWhiteSpace(value) ? DefaultPlayerCallName : value.Trim();
                PlayerPrefs.SetString(PlayerCallNamePrefKey, playerCallName);
                PlayerPrefs.Save();
            }
        }

        private bool isWaiting;
        private float waitTimer;
        private float waitSeconds;
        private bool isWaitingL2dTimeline;
        private bool isWaitingScenarioVideo;
        private const string LastScriptPrefKey = "ArisStudio.LastScript";

        private int scheduleSessionVersion;
        private bool cliAutoStartPending;
        private bool cliAutoEnablePending;
        private int cliStartLinePending;
        private string cliStartTargetPending;
        private Coroutine cliAutoStartCoroutine;
        private Coroutine hotPreviewCoroutine;
        private string lastCliScriptUri;
        private string lastCliScriptDisplayName;
        private string lastExternalScriptUri;
        private string lastExternalScriptPath;
        private ScriptPickerUI scriptPickerUI;
        private OfficialTopBarPopup topBarPopup;
        private string skipPopupTitle = string.Empty;
        private string skipPopupSummary = string.Empty;
        private volatile string currentScriptName = string.Empty;
        private volatile int currentSourceLineNumber;
        private int totalSourceLines;
        private bool hasReachedEndCommand;
        private bool videoExportLoadFailed;
        private readonly Dictionary<string, string> loadedAssetSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string CurrentScriptName => currentScriptName ?? string.Empty;
        public int CurrentSourceLineNumber => currentSourceLineNumber;
        public int TotalSourceLines => totalSourceLines;
        public int RunLineNumber => runLineNumber;
        public int TextsLength => textsLength;
        public bool IsPlaying => isPlaying;
        public bool IsTyping => isTyping || (subtitleOverlay != null && subtitleOverlay.IsTyping);
        public bool IsWaiting => isWaiting;
        public bool IsSelecting => isSelecting;
        public bool IsBanner => isBanner;
        public bool IsWaitingL2dTimeline => isWaitingL2dTimeline;
        public bool IsWaitingScenarioVideo => isWaitingScenarioVideo;
        public bool IsPreparingScenarioVideo => isWaitingScenarioVideo && videoFactory != null && videoFactory.IsPreparing;
        public bool HasReachedEndCommand => hasReachedEndCommand;
        public bool VideoExportLoadFailed => videoExportLoadFailed;
        public bool IsShowScriptOnSelection => optionShowScriptOnSelection;
        public bool IsUiMenuHiddenByScript => uiMenuHidden;
        public bool IsUiTextHiddenByScript => uiTextHidden;
        public bool IsTopBarPopupOpen => topBarPopup != null && topBarPopup.IsAnyModalOrMenuOpen;

        public void RegisterTopBarPopup(OfficialTopBarPopup popup)
        {
            topBarPopup = popup;
            if (topBarPopup != null && textArea != null && textArea.ActiveFont != null)
            {
                topBarPopup.SetFont(textArea.ActiveFont);
            }
        }

        private string localDataRootPath;
        private string textDataPath;
        private string[] textsData;
        private int[] expandedToSourceLine = Array.Empty<int>();
        private CompiledScript compiledScript;
        private int textsLength;
        private int runLineNumber;

        // List
        readonly Dictionary<string, int> targetList = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> bookmarkList = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private void Start()
        {
            sprFactory = GetComponent<SprFactory>();
            imageFactory = GetComponent<ImageFactory>();
            soundFactory = GetComponent<SoundFactory>();
            screenEffectFactory = GetComponent<ScreenEffectFactory>();

            bgSprFactory = GetComponent<BgSprFactory>() ?? gameObject.AddComponent<BgSprFactory>();
            bgSprFactory.Configure(debugConsole, sprFactory, soundFactory);
            bgSprFactory.SetUiHideCallback(SetL2dAutoHideUi);

            cameraController = GetComponent<CameraController>() ?? gameObject.AddComponent<CameraController>();
            cameraController.Configure(debugConsole, imageFactory);

            var mainCam = Camera.main;
            if (mainCam != null)
            {
                screenFilterEffect = mainCam.GetComponent<ScreenFilterEffect>() ?? mainCam.gameObject.AddComponent<ScreenFilterEffect>();
                screenFilterEffect.Configure(debugConsole, imageFactory);
            }

            videoFactory = GetComponent<VideoFactory>() ?? gameObject.AddComponent<VideoFactory>();
            videoFactory.Configure(debugConsole);

            bgFxFactory = GetComponent<BgFxFactory>() ?? gameObject.AddComponent<BgFxFactory>();
            bgFxFactory.Configure(debugConsole, screenFilterEffect, soundFactory);

            transitionController = GetComponent<TransitionController>() ?? gameObject.AddComponent<TransitionController>();
            transitionController.Configure(debugConsole);

            end = GetComponent<End>();
            end?.Configure(soundFactory);
            menuGo = GameObject.Find("FrontSide/Menu") ?? GameObject.Find("Menu");
            ApplyOfficialMenuLayout();

            InitializeV050Modules();

            SetLocalDataPath();
            var hasCliScript = ApplyCommandLineArguments();
            if (!hasCliScript)
            {
                RestoreLastScriptInput();
            }

            InitializeScriptPicker();

            // The script picker builds its browse button / popup after the initial skin pass,
            // so re-run the official styling once those controls exist.
            settingAreaSkin?.RefreshStyles();
        }

        private void ApplyOfficialMenuLayout()
        {
            if (menuGo == null) return;
            var rt = menuGo.GetComponent<RectTransform>();
            if (rt == null) return;

            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-27f, -15f);
        }

        private void InitializeScriptPicker()
        {
            scriptPickerUI = GetComponent<ScriptPickerUI>() ?? gameObject.AddComponent<ScriptPickerUI>();
            scriptPickerUI.Initialize(
                this,
                loadTxtInputField,
                settingAreaGo,
                () => textDataPath,
                () => soundFactory?.PlayUiClickSfx());
        }

        private void InitializeV050Modules()
        {
            var frontSideRoot = textArea != null && textArea.transform.parent != null
                ? textArea.transform.parent
                : GameObject.Find("FrontSide")?.transform;
            var initialFont = textArea != null ? textArea.ActiveFont : null;

            dialogueLog = GetComponent<DialogueLog>() ?? gameObject.AddComponent<DialogueLog>();
            dialogueLog.Initialize(
                frontSideRoot,
                initialFont,
                () =>
                {
                    SetAuto(false);
                    SyncAutoButtonUi(false);
                },
                () => localDataRootPath,
                id => sprFactory != null && sprFactory.TryGetCharacterAssetName(id, out var assetName) ? assetName : null,
                () => soundFactory?.PlayUiClickSfx());

            subtitleOverlay = GetComponent<SubtitleOverlay>() ?? gameObject.AddComponent<SubtitleOverlay>();
            subtitleOverlay.Initialize(
                frontSideRoot,
                initialFont,
                () => textArea != null ? textArea.TypingInterval : 0.04f);

            if (textArea != null)
            {
                textArea.OnFontChanged += f =>
                {
                    dialogueLog?.SetFont(f);
                    subtitleOverlay?.SetFont(f);
                    topBarPopup?.SetFont(f);
                    settingAreaSkin?.SetFont(f);
                };
                textArea.OnDialogueDisplayed += (n, g, c) => dialogueLog?.AddDialogue(pendingSpeakerId, n, g, c);
                textArea.OnAutoSecondsChanged += sec => autoSeconds = sec;
                autoSeconds = textArea.AutoSeconds;
            }

            if (selectButton != null)
            {
                selectButton.OnOptionSelected += choiceText => dialogueLog?.AddChoice(choiceText);
            }

            var shortcut = FindObjectOfType<OtherShortcut>(true);
            var settingMenu = FindObjectOfType<SettingMenu>(true);
            settingAreaGo = shortcut != null && shortcut.settingArea != null
                ? shortcut.settingArea
                : (settingMenu != null && settingMenu.settingArea != null
                    ? settingMenu.settingArea
                    : (frontSideRoot != null ? frontSideRoot.Find("SettingArea")?.gameObject : null));

            SetupLogSidebarButton(settingAreaGo);

            if (topBarPopup == null && settingMenu != null)
            {
                topBarPopup = settingMenu.GetComponent<OfficialTopBarPopup>() ?? settingMenu.gameObject.AddComponent<OfficialTopBarPopup>();
                topBarPopup.Initialize(settingMenu, settingAreaGo, this);
            }

            EnsureSettingAreaSkin(settingMenu);

            ScreenSetting.KeepCursorVisiblePredicate = () =>
                (settingAreaGo != null && settingAreaGo.activeSelf) ||
                (debugConsole != null && debugConsole.gameObject.activeSelf) ||
                isSelecting ||
                IsDialogueLogOpen ||
                IsTopBarPopupOpen;
        }

        private void EnsureSettingAreaSkin(SettingMenu settingMenu)
        {
            if (settingAreaGo == null)
            {
                return;
            }

            if (settingAreaSkin == null)
            {
                settingAreaSkin = settingAreaGo.GetComponent<OfficialSettingAreaSkin>()
                                  ?? settingAreaGo.AddComponent<OfficialSettingAreaSkin>();
            }

            settingAreaSkin.Initialize(this, settingMenu, textArea != null ? textArea.ActiveFont : null);
        }

        private void SetupLogSidebarButton(GameObject settingArea)
        {
            if (settingArea == null)
            {
                return;
            }

            var sidebar = settingArea.transform.Find("SettingSelectButton");
            if (sidebar == null || sidebar.Find("LogButton") != null)
            {
                return;
            }

            var template = sidebar.Find("SettingDataButton")
                           ?? sidebar.Find("SettingTextButton")
                           ?? sidebar.Find("SettingSoundButton")
                           ?? sidebar.Find("SettingRunButton");
            if (template == null)
            {
                return;
            }

            var logButtonGo = Instantiate(template.gameObject, sidebar);
            logButtonGo.name = "LogButton";

            var rt = logButtonGo.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.sizeDelta = new Vector2(200f, 80f);
                rt.anchoredPosition = new Vector2(10f, -370f);
                rt.localScale = Vector3.one;
            }

            var labelText = logButtonGo.GetComponentInChildren<Text>(true);
            if (labelText != null)
            {
                labelText.gameObject.name = "LogButtonText";
                labelText.text = "Log";
            }

            var button = logButtonGo.GetComponent<Button>();
            if (button != null)
            {
                // Replace persistent scene-serialized onClick calls cloned from SettingDataButton.
                button.onClick = new Button.ButtonClickedEvent();
                button.onClick.AddListener(() =>
                {
                    settingArea.SetActive(false);
                    OpenDialogueLog();
                });
            }
        }

        public bool IsDialogueLogOpen => dialogueLog != null && dialogueLog.IsOpen;
        private bool IsPendingStartupReplay => cliAutoStartPending || cliAutoStartCoroutine != null || hotPreviewCoroutine != null;
        public void OpenDialogueLog()
        {
            if (VideoExportController.IsActive) return;
            dialogueLog?.Open();
        }
        public void CloseDialogueLog() => dialogueLog?.Close();
        public void ToggleDialogueLog()
        {
            if (VideoExportController.IsActive) return;
            dialogueLog?.Toggle();
        }

        private void Update()
        {
            if (IsPendingStartupReplay)
            {
                autoTimer = 0f;
                isPlaying = false;
                return;
            }

            if (isWaitingScenarioVideo)
            {
                if (videoFactory != null && videoFactory.HasActiveTransition) return;
                isWaitingScenarioVideo = false;
                isPlaying = true;
            }

            if (isWaiting)
            {
                autoTimer = 0;
                isPlaying = false;

                waitTimer += Time.deltaTime;
                if (waitTimer < waitSeconds) return;

                isWaiting = false;
                waitTimer = 0;
                isPlaying = true;
                return;
            }

            if (isWaitingL2dTimeline)
            {
                autoTimer = 0;
                isPlaying = false;

                if (bgSprFactory == null || !bgSprFactory.IsAnyTimelinePlaying())
                {
                    isWaitingL2dTimeline = false;
                    isPlaying = true;
                }
                return;
            }

            if (isTyping || (subtitleOverlay != null && subtitleOverlay.IsTyping))
            {
                autoTimer = 0;
                return;
            }

            if (isSelecting)
            {
                autoTimer = 0;
                isPlaying = false;
                return;
            }

            if (isBanner)
            {
                autoTimer = 0f;
                if (isBannerClosing)
                {
                    if (banner == null || !banner.HasActiveTransition)
                    {
                        isBannerClosing = false;
                        isBanner = false;
                        isPlaying = true;
                        // Fall through so the first post-banner command executes immediately after the 0.5s fade-out.
                    }
                    else if (isPlaying)
                    {
                        // Second click during 0.5s fade-out snaps banner close cleanly without click penetration.
                        banner.CloseBannerImmediate();
                        isBannerClosing = false;
                        isBanner = false;
                        isPlaying = true;
                    }
                    else
                    {
                        return;
                    }
                }
                else
                {
                    if (isPlaying)
                    {
                        isPlaying = false;
                        if (banner != null)
                        {
                            banner.CloseBanner();
                            isBannerClosing = banner.HasActiveTransition;
                        }
                        if (!isBannerClosing)
                        {
                            isBanner = false;
                            isPlaying = true;
                        }
                        return;
                    }

                    if (isAuto && banner != null && banner.IsIntroFinished && !banner.IsAutoClosing)
                    {
                        banner.CloseBanner();
                        isBannerClosing = banner.HasActiveTransition;
                        if (!isBannerClosing)
                        {
                            isBanner = false;
                            isPlaying = true;
                        }
                        return;
                    }

                    return;
                }
            }

            if (isAuto)
            {
                var voiceBlocking = autoWaitVoice &&
                    ((soundFactory != null && soundFactory.IsVoiceBusy) ||
                     (bgSprFactory != null && bgSprFactory.IsAnyTalkVoicePending()));
                if (voiceBlocking)
                {
                    autoTimer = 0f;
                }
                else
                {
                    autoTimer += Time.deltaTime;
                    if (autoTimer > autoSeconds)
                    {
                        autoTimer = 0;
                        StopPreviousBeatVoice();
                        isPlaying = true;
                    }
                }
            }

            if (!isPlaying) return;

            var executed = 0;
            while (isPlaying &&
                   !isWaiting &&
                   !isWaitingL2dTimeline &&
                   !isWaitingScenarioVideo &&
                   !isTyping &&
                   (subtitleOverlay == null || !subtitleOverlay.IsTyping) &&
                   !isSelecting &&
                   !isBanner &&
                   !IsPendingStartupReplay &&
                   executed < MaxCommandsPerFrame &&
                   runLineNumber < textsLength)
            {
                RunText(textsData[runLineNumber].Trim());
                executed++;
            }
        }

        #region SetPath

        public void SetLocalDataPath()
        {
#if UNITY_ANDROID
            var rootPath = $"file:///{Application.persistentDataPath}";
#elif UNITY_STANDALONE_OSX
            var rootPath = $"file://{Directory.GetParent(Application.dataPath)}";
#else
             var rootPath = Directory.GetParent(Application.dataPath).ToString();
#endif
            var localDataPath = Path.Combine(rootPath, "Data");
            localDataRootPath = localDataPath;
            sprFactory.SetSprDataPath(localDataPath);
            imageFactory.SetImageDataPath(localDataPath);
            soundFactory.SetSoundDataPath(localDataPath);
            bgSprFactory?.SetDataPath(localDataPath);
            videoFactory?.SetVideoDataPath(localDataPath);
            bgFxFactory?.SetDataPath(localDataPath);
            textDataPath = Path.Combine(rootPath, "0Txt");

            if (textArea != null)
            {
                textArea.LoadDataFont(localDataPath);
            }

            debugConsole.PrintLog("Set Local Data Path");
        }

        public void SetWebPath()
        {
            var url = setWebPathInputField.text;
            localDataRootPath = url;
            sprFactory.SetSprDataPath(url);
            imageFactory.SetImageDataPath(url);
            soundFactory.SetSoundDataPath(url);
            bgSprFactory?.SetDataPath(url);
            videoFactory?.SetVideoDataPath(url);
            bgFxFactory?.SetDataPath(url);

            debugConsole.PrintLog($"Set Web Path: <color=lime>{url}</color>");
        }

        #endregion

        # region Set PlayState

        public void SetAuto(bool b)
        {
            isAuto = b;
            selectButton?.NotifyAutoStateChanged(isAuto, autoSelectEnabled && !VideoExportController.IsActive);
            debugConsole.PrintLog($"Auto {(isAuto ? "On" : "Off")}");
        }

        public void SetPlay()
        {
            if (IsDialogueLogOpen || IsPendingStartupReplay || IsTopBarPopupOpen)
            {
                return;
            }

            if (end != null && end.IsPlayingSequence)
            {
                // Official End sequence locks normal click advance; Ctrl FastForwardStep can still snap it.
                return;
            }

            if (isWaitingScenarioVideo)
            {
                videoFactory?.SnapActiveTransitionsToEnd();
                return;
            }

            if (isWaitingL2dTimeline)
            {
                bgSprFactory?.SkipActiveTimeline();
                isWaitingL2dTimeline = false;
                isPlaying = true;
                return;
            }

            if (isTyping)
            {
                textArea.PlayAllText();
                return;
            }

            if (subtitleOverlay != null && subtitleOverlay.IsTyping)
            {
                subtitleOverlay.CompleteTyping();
                return;
            }

            if (!isBanner)
            {
                FlushPendingDelayedCues();
                SnapActiveStageTransitions(includeEnding: false);
            }

            StopPreviousBeatVoice();
            isPlaying = true;
            // debugConsole.PrintLog("Play Once");
        }

        public void SnapActiveStageTransitions(bool includeEnding = false)
        {
            sprFactory?.SnapActiveTransitionsToEnd();
            imageFactory?.SnapActiveTransitionsToEnd();
            bgSprFactory?.SnapActiveTransitionsToEnd();
            cameraController?.SnapActiveTransitionsToEnd();
            screenFilterEffect?.SnapActiveTransitionsToEnd();
            transitionController?.SnapActiveTransitionsToEnd();
            if (screenEffectFactory != null && screenEffectFactory.curtain != null)
            {
                screenEffectFactory.curtain.SnapActiveTransitionsToEnd();
            }
            label?.SnapActiveTransitionsToEnd();
            videoFactory?.SnapActiveTransitionsToEnd();
            if (includeEnding)
            {
                end?.SnapActiveTransitionsToEnd();
            }
        }

        private void ClearSubtitleIfNotFadingOut()
        {
            if (subtitleOverlay != null && !subtitleOverlay.IsFadingOut)
            {
                subtitleOverlay.Clear();
            }
        }

        private void StopPreviousBeatVoice()
        {
            voiceTriggeredInCurrentBeat = false;
            soundFactory?.StopNonLoopingVoice();
            bgSprFactory?.StopActiveTalkVoice();
        }

        private void OnEnterNewDialogueBeat()
        {
            if (!voiceTriggeredInCurrentBeat)
            {
                StopPreviousBeatVoice();
            }
            voiceTriggeredInCurrentBeat = false;
            RestoreFrontUiForDialogueBeat();
        }

        private void RestoreFrontUiForDialogueBeat()
        {
            if (topBarPopup != null && topBarPopup.IsFrontUiHidden)
            {
                topBarPopup.RestoreFrontUi(playSfx: false);
            }

            if (uiHotkeyHidden)
            {
                uiHotkeyHidden = false;
                if (menuGo != null && !uiMenuHidden)
                {
                    SetMenuVisibleImmediate(true);
                }
            }
        }

        public void FastForwardStep()
        {
            if (IsDialogueLogOpen || isSelecting || IsPendingStartupReplay || IsTopBarPopupOpen)
            {
                return;
            }

            if (end != null && end.IsPlayingSequence)
            {
                end.SnapActiveTransitionsToEnd();
                return;
            }

            FlushPendingDelayedCues();
            SnapActiveStageTransitions(includeEnding: false);

            if (isBanner)
            {
                if (banner != null)
                {
                    banner.CloseBannerImmediate();
                }
                isBannerClosing = false;
                isBanner = false;
                isPlaying = true;
                return;
            }

            if (isWaitingL2dTimeline)
            {
                bgSprFactory?.SkipActiveTimeline();
                isWaitingL2dTimeline = false;
                isPlaying = true;
                return;
            }

            if (isWaiting)
            {
                isWaiting = false;
                waitTimer = 0f;
                isPlaying = true;
                return;
            }

            if (subtitleOverlay != null && subtitleOverlay.IsTyping)
            {
                subtitleOverlay.CompleteTyping();
                StopPreviousBeatVoice();
                isPlaying = true;
                return;
            }

            if (isTyping)
            {
                if (textArea != null)
                {
                    textArea.PlayAllText();
                }
                else
                {
                    isTyping = false;
                }
                StopPreviousBeatVoice();
                isPlaying = true;
                return;
            }

            SetPlay();
        }

        public void SetTyping(bool b)
        {
            isTyping = b;
        }

        private int GetSourceLineNumber(int expandedIndex)
        {
            if (expandedToSourceLine != null &&
                expandedIndex >= 0 &&
                expandedIndex < expandedToSourceLine.Length)
            {
                var src = expandedToSourceLine[expandedIndex];
                if (src > 0) return src;
            }

            return -1;
        }

        private string FormatSourceLinePrefix(int expandedIndex)
        {
            var src = GetSourceLineNumber(expandedIndex);
            return src > 0 ? $"[Script L{src}] " : string.Empty;
        }

        private string FormatCurrentSourceLinePrefix()
        {
            return FormatSourceLinePrefix(runLineNumber);
        }

        private void UpdateCurrentSourceLineNumber(int expandedIndex, int fallbackLine = 0)
        {
            var src = GetSourceLineNumber(expandedIndex);
            currentSourceLineNumber = src > 0 ? src : (fallbackLine > 0 ? fallbackLine : 0);
        }

        public void SetSelect(string tName)
        {
            if (string.IsNullOrEmpty(tName) || !targetList.TryGetValue(tName, out var targetLine))
            {
                var msg = $"{FormatCurrentSourceLinePrefix()}Target not found for selection: '{tName}'";
                Debug.LogWarning(msg);
                debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                isSelecting = false;
                isPlaying = true;
                return;
            }

            runLineNumber = targetLine;
            UpdateCurrentSourceLineNumber(targetLine, currentSourceLineNumber);
            StopPreviousBeatVoice();
            isSelecting = false;
            isPlaying = true;
            debugConsole?.PrintLog($"Select: <color=lime>{tName}</color>");
        }

        # endregion

        // ReSharper disable Unity.PerformanceAnalysis
        public void RunText(string text)
        {
            UpdateCurrentSourceLineNumber(runLineNumber, currentSourceLineNumber);
            try
            {
                ParseTextIntoCommand(text);
            }
            catch (Exception e)
            {
                var prefix = FormatCurrentSourceLinePrefix();
                debugConsole?.PrintLog($"{prefix}{e.Message}");
                if (!string.IsNullOrEmpty(prefix))
                {
                    Debug.LogError($"{prefix}Exception while running '{text}': {e}");
                }
                else
                {
                    Debug.LogException(e);
                }
            }
            finally
            {
                runLineNumber++;
            }
        }

        public void LoadTextData()
        {
            cliStartLinePending = 0;
            cliStartTargetPending = null;
            var rawInput = loadTxtInputField != null ? loadTxtInputField.text : string.Empty;
            var trimmed = (rawInput ?? string.Empty).Trim().Trim('"');

            if (!string.IsNullOrEmpty(lastCliScriptUri) &&
                string.Equals(trimmed, lastCliScriptDisplayName, StringComparison.Ordinal))
            {
                currentScriptName = lastCliScriptDisplayName ?? string.Empty;
                StartCoroutine(SetTextData(lastCliScriptUri));
                return;
            }

            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;

            if (string.IsNullOrEmpty(trimmed))
            {
                lastExternalScriptUri = null;
                lastExternalScriptPath = null;
                currentScriptName = string.Empty;
                StartCoroutine(SetTextData(Path.Combine(textDataPath ?? string.Empty, ".txt")));
                return;
            }

            if (!string.IsNullOrEmpty(lastExternalScriptUri) &&
                !string.IsNullOrEmpty(lastExternalScriptPath) &&
                string.Equals(trimmed, lastExternalScriptPath, StringComparison.OrdinalIgnoreCase))
            {
                currentScriptName = Path.GetFileNameWithoutExtension(lastExternalScriptPath) ?? string.Empty;
                StartCoroutine(SetTextData(lastExternalScriptUri, true, lastExternalScriptPath));
                return;
            }

            if (Path.IsPathRooted(trimmed))
            {
                if (File.Exists(trimmed))
                {
                    var fullPath = Path.GetFullPath(trimmed);
                    var uri = new Uri(fullPath).AbsoluteUri;
                    lastExternalScriptPath = fullPath;
                    lastExternalScriptUri = uri;
                    currentScriptName = Path.GetFileNameWithoutExtension(fullPath) ?? string.Empty;
                    StartCoroutine(SetTextData(uri, true, fullPath));
                }
                else
                {
                    lastExternalScriptUri = null;
                    lastExternalScriptPath = null;
                    currentScriptName = Path.GetFileNameWithoutExtension(trimmed) ?? string.Empty;
                    StartCoroutine(SetTextData(trimmed));
                }

                return;
            }

            var relativeName = NormalizeRelativeScriptName(trimmed);
            var relativeFsPath = relativeName.Replace('/', Path.DirectorySeparatorChar);
            var txtRootCandidate = !string.IsNullOrEmpty(textDataPath)
                ? Path.Combine(textDataPath, $"{relativeFsPath}.txt")
                : $"{relativeFsPath}.txt";

            if (!File.Exists(txtRootCandidate) && File.Exists(trimmed))
            {
                var fullPath = Path.GetFullPath(trimmed);
                var uri = new Uri(fullPath).AbsoluteUri;
                lastExternalScriptPath = fullPath;
                lastExternalScriptUri = uri;
                currentScriptName = Path.GetFileNameWithoutExtension(fullPath) ?? string.Empty;
                StartCoroutine(SetTextData(uri, true, fullPath));
                return;
            }

            lastExternalScriptUri = null;
            lastExternalScriptPath = null;
            currentScriptName = relativeName ?? string.Empty;
            StartCoroutine(SetTextData(txtRootCandidate, true, relativeName));
        }

        private void LoadTextData(string txtName)
        {
            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;
            lastExternalScriptUri = null;
            lastExternalScriptPath = null;
            var relativeName = NormalizeRelativeScriptName(txtName);
            if (string.IsNullOrEmpty(relativeName) ||
                string.IsNullOrEmpty(textDataPath) ||
                !SafePathResolver.TryResolveUnderRoot(textDataPath, $"{relativeName}.txt", out var resolvedScriptPath))
            {
                var errMsg = $"Rejected unsafe or invalid ChangeTxt script path: '{txtName}'";
                Debug.LogWarning(errMsg);
                debugConsole?.PrintLog($"<color=red>{errMsg}</color>");
                return;
            }

            currentScriptName = relativeName;
            StartCoroutine(SetTextData(resolvedScriptPath));
        }

        private void RestoreLastScriptInput()
        {
            if (loadTxtInputField == null || !PlayerPrefs.HasKey(LastScriptPrefKey))
            {
                return;
            }

            var savedScript = (PlayerPrefs.GetString(LastScriptPrefKey, string.Empty) ?? string.Empty).Trim().Trim('"');
            if (string.IsNullOrEmpty(savedScript))
            {
                return;
            }

            if (Path.IsPathRooted(savedScript))
            {
                if (!File.Exists(savedScript))
                {
                    return;
                }

                var fullPath = Path.GetFullPath(savedScript);
                lastExternalScriptPath = fullPath;
                lastExternalScriptUri = new Uri(fullPath).AbsoluteUri;
                loadTxtInputField.text = fullPath;
                return;
            }

            var relativeName = NormalizeRelativeScriptName(savedScript);
            if (string.IsNullOrEmpty(relativeName) || string.IsNullOrEmpty(textDataPath))
            {
                return;
            }

            var candidate = Path.Combine(textDataPath, $"{relativeName.Replace('/', Path.DirectorySeparatorChar)}.txt");
            if (File.Exists(candidate))
            {
                loadTxtInputField.text = relativeName;
            }
        }

        private static string NormalizeRelativeScriptName(string rawName)
        {
            var normalized = (rawName ?? string.Empty).Trim().Trim('"').Replace('\\', '/');
            if (normalized.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring(0, normalized.Length - 4);
            }

            return normalized;
        }

        private void SyncAutoButtonUi(bool enabled)
        {
            var shortcut = FindObjectOfType<OtherShortcut>();
            if (shortcut == null) return;
            if (shortcut.autoButtonDefault != null) shortcut.autoButtonDefault.SetActive(!enabled);
            if (shortcut.autoButtonSelect != null) shortcut.autoButtonSelect.SetActive(enabled);
        }

        private bool ApplyCommandLineArguments()
        {
            var args = Environment.GetCommandLineArgs();
            if (args == null || args.Length <= 1) return false;

            var enableAuto = false;
            string scriptArg = null;
            var lineArg = 0;
            string targetArg = null;
            var previewPort = 0;
            string exportConfigArg = null;

            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (arg.Equals("-auto", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--auto", StringComparison.OrdinalIgnoreCase))
                {
                    enableAuto = true;
                }
                else if ((arg.Equals("-script", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--script", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    scriptArg = args[++i];
                }
                else if (arg.StartsWith("-script=", StringComparison.OrdinalIgnoreCase))
                {
                    scriptArg = arg.Substring("-script=".Length);
                }
                else if (arg.StartsWith("--script=", StringComparison.OrdinalIgnoreCase))
                {
                    scriptArg = arg.Substring("--script=".Length);
                }
                else if ((arg.Equals("-line", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--line", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out lineArg);
                }
                else if (arg.StartsWith("-line=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("-line=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out lineArg);
                }
                else if (arg.StartsWith("--line=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("--line=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out lineArg);
                }
                else if ((arg.Equals("-target", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--target", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    targetArg = args[++i];
                }
                else if (arg.StartsWith("-target=", StringComparison.OrdinalIgnoreCase))
                {
                    targetArg = arg.Substring("-target=".Length);
                }
                else if (arg.StartsWith("--target=", StringComparison.OrdinalIgnoreCase))
                {
                    targetArg = arg.Substring("--target=".Length);
                }
                else if ((arg.Equals("-preview-port", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--preview-port", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out previewPort);
                }
                else if (arg.StartsWith("-preview-port=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("-preview-port=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out previewPort);
                }
                else if (arg.StartsWith("--preview-port=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("--preview-port=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out previewPort);
                }
                else if ((arg.Equals("-export-config", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--export-config", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length)
                {
                    exportConfigArg = args[++i];
                }
                else if (arg.StartsWith("-export-config=", StringComparison.OrdinalIgnoreCase))
                {
                    exportConfigArg = arg.Substring("-export-config=".Length);
                }
                else if (arg.StartsWith("--export-config=", StringComparison.OrdinalIgnoreCase))
                {
                    exportConfigArg = arg.Substring("--export-config=".Length);
                }
            }

            if (!string.IsNullOrWhiteSpace(exportConfigArg))
            {
                CloseTransientPanels();
                var cleanedConfig = exportConfigArg.Trim().Trim('"');
                var exporter = GetComponent<VideoExportController>() ?? gameObject.AddComponent<VideoExportController>();
                exporter.BeginExport(this, cleanedConfig);
                return true;
            }

            var hasManagedPreview = previewPort >= 1024 && previewPort <= 65535;
            if (hasManagedPreview)
            {
                CloseTransientPanels();
                var bridge = GetComponent<PreviewBridge>() ?? gameObject.AddComponent<PreviewBridge>();
                bridge.StartListening(this, previewPort);
            }

            if (enableAuto)
            {
                SetAuto(true);
                SyncAutoButtonUi(true);
                cliAutoEnablePending = true;
            }

            if (string.IsNullOrWhiteSpace(scriptArg))
            {
                cliAutoEnablePending = false;
                cliStartLinePending = 0;
                cliStartTargetPending = null;
                return hasManagedPreview;
            }

            var cleaned = scriptArg.Trim().Trim('"');
            if (string.IsNullOrEmpty(cleaned))
            {
                cliAutoEnablePending = false;
                cliStartLinePending = 0;
                cliStartTargetPending = null;
                return hasManagedPreview;
            }

            // Close the startup Run/Settings panel immediately on frame 0 when a script is explicitly provided.
            CloseTransientPanels();
            cliAutoStartPending = true;
            cliStartLinePending = lineArg > 0 ? lineArg : 0;
            cliStartTargetPending = !string.IsNullOrWhiteSpace(targetArg) ? targetArg.Trim().Trim('"') : null;

            var scriptName = cleaned.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                ? cleaned.Substring(0, cleaned.Length - 4)
                : cleaned;

            if (File.Exists(cleaned))
            {
                var fullPath = Path.GetFullPath(cleaned);
                var uri = new Uri(fullPath).AbsoluteUri;
                var displayName = Path.GetFileNameWithoutExtension(fullPath);
                lastCliScriptUri = uri;
                lastCliScriptDisplayName = displayName;
                currentScriptName = displayName ?? string.Empty;
                if (loadTxtInputField != null)
                {
                    loadTxtInputField.text = displayName;
                }
                StartCoroutine(SetTextData(uri));
                return true;
            }

            if (!Path.IsPathRooted(cleaned) && !string.IsNullOrEmpty(textDataPath))
            {
                var combinedPath = Path.Combine(textDataPath, cleaned);
                if (!File.Exists(combinedPath) && !cleaned.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    combinedPath = Path.Combine(textDataPath, cleaned + ".txt");
                }
                if (File.Exists(combinedPath))
                {
                    var fullPath = Path.GetFullPath(combinedPath);
                    var uri = new Uri(fullPath).AbsoluteUri;
                    lastCliScriptUri = uri;
                    lastCliScriptDisplayName = scriptName;
                    currentScriptName = scriptName ?? string.Empty;
                    if (loadTxtInputField != null)
                    {
                        loadTxtInputField.text = scriptName;
                    }
                    StartCoroutine(SetTextData(uri));
                    return true;
                }
            }

            if (loadTxtInputField != null)
            {
                loadTxtInputField.text = scriptName;
            }
            LoadTextData(scriptName);
            return true;
        }

        private IEnumerator SetTextData(string textPath, bool saveLastScript = false, string scriptMemoryValue = null)
        {
            if (cliAutoStartCoroutine != null)
            {
                StopCoroutine(cliAutoStartCoroutine);
                cliAutoStartCoroutine = null;
            }
            if (hotPreviewCoroutine != null)
            {
                StopCoroutine(hotPreviewCoroutine);
                hotPreviewCoroutine = null;
            }
            ClearPendingDelayedCues();

            var expectedSession = ++scheduleSessionVersion;
            var requestUri = textPath;
            if (!string.IsNullOrEmpty(requestUri) &&
                !requestUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !requestUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !requestUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(requestUri))
            {
                requestUri = new Uri(Path.GetFullPath(requestUri)).AbsoluteUri;
            }
            using (var www = UnityWebRequest.Get(requestUri))
            {
                yield return www.SendWebRequest();
                if (expectedSession != scheduleSessionVersion)
                {
                    yield break;
                }
                if (www.result != UnityWebRequest.Result.Success)
                {
                    videoExportLoadFailed = true;
                    cliAutoStartPending = false;
                    cliAutoEnablePending = false;
                    cliStartLinePending = 0;
                    cliStartTargetPending = null;
                    debugConsole?.PrintLog($"<color=red>Load Text Data Failed: {textPath} ({www.error})</color>");
                    yield break;
                }

                var rawLines = (www.downloadHandler.text ?? string.Empty).Split('\n');
                var processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
                textsData = processed.ExpandedLines;
                textsLength = textsData.Length;
                var sourceLineMap = processed.ExpandedToSourceLine ?? Array.Empty<int>();
                var maxSrcLine = 0;
                for (var idx = 0; idx < sourceLineMap.Length; idx++)
                {
                    if (sourceLineMap[idx] > maxSrcLine) maxSrcLine = sourceLineMap[idx];
                }
                totalSourceLines = maxSrcLine > 0 ? maxSrcLine : textsLength;
                hasReachedEndCommand = false;
                videoExportLoadFailed = false;
                PreLoad(textsData, processed.ImplicitPreloadCommands, sourceLineMap);

                if (saveLastScript && !string.IsNullOrEmpty(scriptMemoryValue))
                {
                    PlayerPrefs.SetString(LastScriptPrefKey, scriptMemoryValue);
                    PlayerPrefs.Save();
                }

                debugConsole.PrintLog($"Load Text Data: <color=lime>{textPath}</color>");

                if (processed.Diagnostics != null && processed.Diagnostics.Count > 0)
                {
                    foreach (var diagnostic in processed.Diagnostics)
                    {
                        if (string.IsNullOrEmpty(diagnostic)) continue;
                        Debug.LogWarning(diagnostic);
                        debugConsole?.PrintLog($"<color=yellow>{diagnostic}</color>");
                    }
                }

                var pendingCliTarget = cliStartTargetPending;
                var pendingCliLine = cliStartLinePending;
                cliStartTargetPending = null;
                cliStartLinePending = 0;
                var hasCliJumpTarget = false;

                if (!string.IsNullOrEmpty(pendingCliTarget))
                {
                    if (targetList.TryGetValue(pendingCliTarget, out var targetLineIndex))
                    {
                        runLineNumber = targetLineIndex;
                        hasCliJumpTarget = targetLineIndex > 0;
                        debugConsole?.PrintLog($"CLI Start Target: <color=lime>{pendingCliTarget}</color> (Line {targetLineIndex})");
                    }
                    else
                    {
                        var msg = $"[ArisStudio] CLI --target '{pendingCliTarget}' not found in script.";
                        Debug.LogWarning(msg);
                        debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                    }
                }
                else if (pendingCliLine > 1 && expandedToSourceLine != null)
                {
                    var foundIndex = -1;
                    for (var i = 0; i < expandedToSourceLine.Length; i++)
                    {
                        if (expandedToSourceLine[i] >= pendingCliLine)
                        {
                            foundIndex = i;
                            break;
                        }
                    }

                    if (foundIndex >= 0)
                    {
                        runLineNumber = foundIndex;
                        hasCliJumpTarget = foundIndex > 0;
                        debugConsole?.PrintLog($"CLI Start Line: <color=lime>L{pendingCliLine}</color> (Expanded {foundIndex})");
                    }
                    else
                    {
                        var msg = $"[ArisStudio] CLI --line {pendingCliLine} exceeds script length.";
                        Debug.LogWarning(msg);
                        debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                    }
                }

                if (cliAutoStartPending)
                {
                    var enableAuto = cliAutoEnablePending;
                    cliAutoStartPending = false;
                    cliAutoEnablePending = false;
                    UpdateCurrentSourceLineNumber(runLineNumber, pendingCliLine);
                    cliAutoStartCoroutine = StartCoroutine(
                        StartCliPlaybackRoutine(enableAuto, scheduleSessionVersion, runLineNumber, hasCliJumpTarget));
                }
                else
                {
                    UpdateCurrentSourceLineNumber(runLineNumber, pendingCliLine);
                }
            }
        }

        public void EnsureExportCleanOverlays()
        {
            if (IsDialogueLogOpen)
            {
                dialogueLog?.Close();
            }

            if (debugConsole != null && debugConsole.gameObject.activeSelf)
            {
                debugConsole.gameObject.SetActive(false);
            }

            if (settingAreaGo != null && settingAreaGo.activeSelf)
            {
                settingAreaGo.SetActive(false);
            }
        }

        private void CloseTransientPanels()
        {
            if (IsDialogueLogOpen)
            {
                dialogueLog?.Close();
            }

            if (debugConsole != null && debugConsole.gameObject.activeSelf)
            {
                debugConsole.gameObject.SetActive(false);
            }

            var shortcut = FindObjectOfType<OtherShortcut>();
            if (shortcut != null && shortcut.settingArea != null && shortcut.settingArea.activeSelf)
            {
                shortcut.settingArea.SetActive(false);
            }
            else
            {
                var settingMenu = FindObjectOfType<SettingMenu>();
                if (settingMenu != null && settingMenu.settingArea != null && settingMenu.settingArea.activeSelf)
                {
                    settingMenu.settingArea.SetActive(false);
                }
            }

            if (settingAreaGo != null && settingAreaGo.activeSelf)
            {
                settingAreaGo.SetActive(false);
            }
        }

        public void BeginVideoExportLoad(string scriptPath, float targetAutoSeconds, bool waitVoice, bool hideUiMenu)
        {
            CloseTransientPanels();
            if (hideUiMenu)
            {
                EnsureExportMenuHidden();
            }

            autoSeconds = Mathf.Clamp(targetAutoSeconds, 0.2f, 15f);
            SyncTextAreaAutoSecondsUi(autoSeconds);
            textArea?.SetTypingIntervalForExport(0.04f);
            autoWaitVoice = waitVoice;
            hasReachedEndCommand = false;
            videoExportLoadFailed = false;
            cliAutoStartPending = false;
            cliAutoEnablePending = false;
            cliStartLinePending = 0;
            cliStartTargetPending = null;

            var fullPath = Path.GetFullPath(scriptPath);
            var uri = new Uri(fullPath).AbsoluteUri;
            currentScriptName = Path.GetFileNameWithoutExtension(fullPath) ?? string.Empty;
            StartCoroutine(SetTextData(uri));
        }

        public void BeginVideoExportPlayback(int startLine, bool hideUiMenu)
        {
            CloseTransientPanels();
            if (hideUiMenu)
            {
                EnsureExportMenuHidden();
            }

            if (startLine > 1 && expandedToSourceLine != null)
            {
                var foundIndex = -1;
                for (var i = 0; i < expandedToSourceLine.Length; i++)
                {
                    if (expandedToSourceLine[i] >= startLine)
                    {
                        foundIndex = i;
                        break;
                    }
                }
                if (foundIndex > 0)
                {
                    runLineNumber = foundIndex;
                    ReplayStageStateBeforeLine(foundIndex);
                }
            }

            SetAuto(true);
            SyncAutoButtonUi(true);
            UpdateCurrentSourceLineNumber(runLineNumber, startLine);
            isPlaying = true;
        }

        public void EnsureExportMenuHidden()
        {
            StopMenuFade();
            if (menuGo != null && menuGo.activeSelf)
            {
                menuGo.SetActive(false);
            }
            if (debugConsole != null && debugConsole.gameObject.activeSelf)
            {
                debugConsole.gameObject.SetActive(false);
            }
            if (settingAreaGo != null && settingAreaGo.activeSelf)
            {
                settingAreaGo.SetActive(false);
            }
        }

        private IEnumerator StartCliPlaybackRoutine(
            bool enableAuto,
            int expectedSessionVersion,
            int expectedStartLine,
            bool replayPreTargetState = false)
        {
            // Close DebugConsole and Settings panel so CLI-launched stories start directly in player view.
            CloseTransientPanels();
            if (enableAuto)
            {
                SyncAutoButtonUi(true);
            }

            // Wait until all preloaded Spr/BG/Audio/L2D assets have actually finished loading
            // (not just a fixed short timer), preventing black-screen jumps on cold start.
            yield return WaitForPreloadedAssetsRoutine(expectedSessionVersion, 5.0f);
            cliAutoStartCoroutine = null;

            if (expectedSessionVersion != scheduleSessionVersion)
            {
                yield break;
            }

            if (enableAuto)
            {
                SetAuto(true);
                SyncAutoButtonUi(true);
            }

            if (runLineNumber == expectedStartLine &&
                !isPlaying &&
                !isBanner &&
                !isSelecting &&
                !isWaiting &&
                !isWaitingL2dTimeline &&
                !isTyping)
            {
                if (replayPreTargetState && expectedStartLine > 0)
                {
                    ReplayStageStateBeforeLine(expectedStartLine);
                }

                isPlaying = true;
            }
        }

        private void Initialize()
        {
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;
            SetTextAreaVisibleImmediate(false);
            dialogueLog?.Clear();
            subtitleOverlay?.Clear();
            sprFactory.Initialize();
            imageFactory.Initialize();
            soundFactory.Initialize();
            screenEffectFactory.Initialize();
            bgSprFactory?.Initialize();
            ApplyDialogueDisplayMode();
            cameraController?.Initialize();
            screenFilterEffect?.Initialize();
            videoFactory?.Initialize();
            bgFxFactory?.Initialize();
            transitionController?.Initialize();
            end.Clear();
            selectButton.Initialize();

            targetList.Clear();
            bookmarkList.Clear();
            skipPopupTitle = string.Empty;
            skipPopupSummary = string.Empty;
            loadedAssetSignatures.Clear();
            expandedToSourceLine = Array.Empty<int>();
            compiledScript = null;
            currentSourceLineNumber = 0;

            label.gameObject.SetActive(false);
            banner?.CloseBannerImmediate();
            ResetUiVisibility();
            ClearPendingDelayedCues();

            autoTimer = 0;
            autoWaitVoice = true;
            autoSelectEnabled = false;
            optionShowScriptOnSelection = false;
            runLineNumber = 0;
            isPlaying = false;
            isTyping = false;
            isSelecting = false;
            isBanner = false;
            isBannerClosing = false;
            isWaiting = false;
            waitTimer = 0f;
            isWaitingL2dTimeline = false;
            isWaitingScenarioVideo = false;
            if (cliAutoStartCoroutine != null)
            {
                StopCoroutine(cliAutoStartCoroutine);
                cliAutoStartCoroutine = null;
            }
            if (hotPreviewCoroutine != null)
            {
                StopCoroutine(hotPreviewCoroutine);
                hotPreviewCoroutine = null;
            }

            scheduleSessionVersion++;

            debugConsole.PrintLog("\n<color=orange>Initialize</color>");
        }

        private bool TrySplitDialogueTokens(string text, out string[] tokens)
        {
            tokens = (text ?? string.Empty).Split('`');
            if (tokens.Length >= 6)
            {
                return true;
            }

            var msg = $"{FormatCurrentSourceLinePrefix()}Malformed dialogue command (expected 3 backtick-quoted fields): {text}";
            Debug.LogWarning(msg);
            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
            return false;
        }

        private void ParseTextIntoCommand(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                return;
            }

            if (trimmed.StartsWith("=", StringComparison.Ordinal))
            {
                isPlaying = false;
                return;
            }

            var l = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length == 0)
            {
                return;
            }

            if (TryExtractZmcAnchor(l[0], out _))
            {
                HandleZmcCommand(trimmed, forceInstant: false);
                return;
            }

            string[] tt;
            switch (l[0].ToLowerInvariant())
            {
                    case "load":
                    case "char":
                    case "target":
                        break;

                    case "bookmark":
                        if (l.Length >= 2 && !string.IsNullOrWhiteSpace(l[1]))
                        {
                            bookmarkList[l[1]] = runLineNumber;
                        }
                        break;

                    case "loop":
                    {
                        if (l.Length < 2 || string.IsNullOrWhiteSpace(l[1]))
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Missing bookmark id in loop command: {trimmed}";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                            break;
                        }

                        var bookmarkId = l[1];
                        if (bookmarkList.TryGetValue(bookmarkId, out var bookmarkLine) ||
                            targetList.TryGetValue(bookmarkId, out bookmarkLine))
                        {
                            runLineNumber = bookmarkLine;
                            UpdateCurrentSourceLineNumber(bookmarkLine, currentSourceLineNumber);
                            debugConsole?.PrintLog($"Loop to Bookmark: <color=lime>{bookmarkId}</color>");
                        }
                        else
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Bookmark not found for loop: '{bookmarkId}'";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                        }
                        break;
                    }

                    case "user":
                        HandleUserCommand(trimmed);
                        break;

                    case "option":
                        HandleOptionCommand(l, logToConsole: true);
                        break;

                    case "skip":
                        HandleSkipMetadataCommand(trimmed, logToConsole: true);
                        break;

                    // End
                    case "end":
                        subtitleOverlay?.Clear();
                        if (l.Length >= 2 &&
                            (l[1].Equals("finish", StringComparison.OrdinalIgnoreCase) ||
                             l[1].Equals("continue", StringComparison.OrdinalIgnoreCase)))
                        {
                            StopPreviousBeatVoice();
                        }
                        end.EndCommand(trimmed);
                        if (l.Length >= 2)
                        {
                            if (l[1].Equals("finish", StringComparison.OrdinalIgnoreCase) ||
                                l[1].Equals("continue", StringComparison.OrdinalIgnoreCase))
                            {
                                hasReachedEndCommand = true;
                            }
                            else if (l[1].Equals("clear", StringComparison.OrdinalIgnoreCase))
                            {
                                hasReachedEndCommand = false;
                            }
                        }
                        isPlaying = false;
                        break;

                    case "changetxt":
                    {
                        if (l.Length < 2 || string.IsNullOrWhiteSpace(l[1]))
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Missing script name in ChangeTxt command: {trimmed}";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                            break;
                        }

                        isPlaying = false;
                        autoTimer = 0;
                        LoadTextData(l[1]);
                        break;
                    }

                    case "wait":
                    {
                        if (l.Length < 2 || !float.TryParse(l[1], NumberStyles.Float, CultureInfo.InvariantCulture, out waitSeconds))
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Malformed wait command: {trimmed}";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                            break;
                        }

                        waitTimer = 0f;
                        isWaiting = true;
                        isPlaying = false;
                        debugConsole.PrintLog($"Wait: <color=lime>{waitSeconds} s</color>");
                        break;
                    }

                    case "auto":
                    {
                        var autoTokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (autoTokens.Length >= 3 && autoTokens[1].Equals("waitvoice", StringComparison.OrdinalIgnoreCase))
                        {
                            var flag = autoTokens[2].ToLowerInvariant();
                            if (flag == "on" || flag == "true")
                            {
                                autoWaitVoice = true;
                                debugConsole?.PrintLog("Auto WaitVoice: <color=lime>ON</color>");
                            }
                            else if (flag == "off" || flag == "false")
                            {
                                autoWaitVoice = false;
                                debugConsole?.PrintLog("Auto WaitVoice: <color=lime>OFF</color>");
                            }
                        }
                        else if (autoTokens.Length >= 3 && autoTokens[1].Equals("select", StringComparison.OrdinalIgnoreCase))
                        {
                            var flag = autoTokens[2].ToLowerInvariant();
                            if (flag == "on" || flag == "true")
                            {
                                autoSelectEnabled = true;
                                selectButton?.NotifyAutoStateChanged(isAuto, autoSelectEnabled && !VideoExportController.IsActive);
                                debugConsole?.PrintLog("Auto Select: <color=lime>ON</color>");
                            }
                            else if (flag == "off" || flag == "false")
                            {
                                autoSelectEnabled = false;
                                selectButton?.NotifyAutoStateChanged(isAuto, false);
                                debugConsole?.PrintLog("Auto Select: <color=lime>OFF</color>");
                            }
                        }
                        else if (autoTokens.Length >= 2)
                        {
                            if (VideoExportController.IsActive)
                            {
                                debugConsole?.PrintLog($"Export pacing locked ({autoSeconds:F2}s); skipping script '{autoTokens[1]}'");
                                break;
                            }

                            var preset = autoTokens[1].ToLowerInvariant();
                            var updatedSeconds = false;
                            if (preset == "long")
                            {
                                autoSeconds = 3.0f;
                                updatedSeconds = true;
                                debugConsole?.PrintLog($"Auto Seconds (long): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "default")
                            {
                                autoSeconds = 1.5f;
                                updatedSeconds = true;
                                debugConsole?.PrintLog($"Auto Seconds (default): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "short")
                            {
                                autoSeconds = 0.75f;
                                updatedSeconds = true;
                                debugConsole?.PrintLog($"Auto Seconds (short): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "veryshort" || preset == "very_short" || preset == "very-short")
                            {
                                autoSeconds = 0.375f;
                                updatedSeconds = true;
                                debugConsole?.PrintLog($"Auto Seconds (veryshort): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (float.TryParse(autoTokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAuto))
                            {
                                autoSeconds = Mathf.Max(0.05f, parsedAuto);
                                updatedSeconds = true;
                                debugConsole?.PrintLog($"Auto Seconds: <color=lime>{autoSeconds} s</color>");
                            }

                            if (updatedSeconds)
                            {
                                SyncTextAreaAutoSecondsUi(autoSeconds);
                            }
                        }
                        break;
                    }

                    case "jump":
                    {
                        if (l.Length < 2 || string.IsNullOrWhiteSpace(l[1]))
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Missing target name in jump command: {trimmed}";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                            break;
                        }

                        var targetName = l[1];
                        if (targetList.TryGetValue(targetName, out var targetLine))
                        {
                            runLineNumber = targetLine;
                            UpdateCurrentSourceLineNumber(targetLine, currentSourceLineNumber);
                            debugConsole.PrintLog($"Jump: <color=lime>{targetName}</color>");
                        }
                        else
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Target not found for jump: '{targetName}'";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                        }
                        break;
                    }


                    // Text
                    case "txt":
                        ClearSubtitleIfNotFadingOut();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        sprFactory?.DimAllActiveCharacters();
                        isPlaying = false;
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "t":
                        ClearSubtitleIfNotFadingOut();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        sprFactory?.DimAllActiveCharacters();
                        isPlaying = false;
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "tc":
                        ClearSubtitleIfNotFadingOut();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        sprFactory?.DimAllActiveCharacters();
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "th":
                        ClearSubtitleIfNotFadingOut();
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        pendingSpeakerId = l.Length > 1 ? l[1] : string.Empty;
                        if (l.Length > 1)
                        {
                            sprFactory.TextWithHl(l[1]);
                        }
                        isPlaying = false;
                        try
                        {
                            RestoreTextAreaCanvasGroupForDialogue();
                            ApplyDialogueDisplayMode();
                            textArea.SetText(tt[1], tt[3], tt[5]);
                        }
                        finally
                        {
                            pendingSpeakerId = string.Empty;
                        }
                        break;

                    case "st":
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleLeft);
                        break;

                    case "stm":
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleCenter);
                        break;

                    case "str":
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleRight);
                        break;

                    case "text":
                    {
                        var textTokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (textTokens.Length >= 3 && textTokens[1].Equals("mode", StringComparison.OrdinalIgnoreCase))
                        {
                            switch (textTokens[2].ToLowerInvariant())
                            {
                                case "auto":
                                    dialogueDisplayMode = DialogueDisplayMode.Auto;
                                    break;
                                case "box":
                                    dialogueDisplayMode = DialogueDisplayMode.Box;
                                    break;
                                case "frameless":
                                    dialogueDisplayMode = DialogueDisplayMode.Frameless;
                                    break;
                                default:
                                    debugConsole?.PrintLog($"<color=yellow>Unknown text mode: {textTokens[2]}</color>");
                                    break;
                            }

                            if (textArea != null && textArea.gameObject.activeSelf)
                            {
                                ApplyDialogueDisplayMode();
                            }
                        }
                        else
                        {
                            textArea.TextCommand(trimmed);
                        }
                        break;
                    }

                    // Button
                    case "button":
                    {
                        OnEnterNewDialogueBeat();
                        ClearSubtitleIfNotFadingOut();
                        var useAutoSelect = autoSelectEnabled && isAuto && !VideoExportController.IsActive;
                        isSelecting = selectButton != null && (useAutoSelect
                            ? selectButton.SelectCommandWithSelect(1, trimmed)
                            : selectButton.SelectCommand(trimmed));
                        if (isSelecting)
                        {
                            selectButton?.NotifyAutoStateChanged(isAuto, autoSelectEnabled && !VideoExportController.IsActive);
                        }
                        if (isSelecting && textArea != null)
                        {
                            if (isTyping)
                            {
                                textArea.PlayAllText();
                            }
                            if (!optionShowScriptOnSelection && textArea.gameObject.activeSelf)
                            {
                                SetTextAreaVisibleImmediate(false);
                            }
                        }
                        isPlaying = !isSelecting;
                        break;
                    }
                    case "buttons":
                    {
                        OnEnterNewDialogueBeat();
                        ClearSubtitleIfNotFadingOut();
                        if (l.Length >= 2 && int.TryParse(l[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var autoSelectIdx))
                        {
                            isSelecting = selectButton != null && selectButton.SelectCommandWithSelect(autoSelectIdx, trimmed);
                        }
                        else
                        {
                            var msg = $"{FormatCurrentSourceLinePrefix()}Malformed buttonS command: {trimmed}";
                            Debug.LogWarning(msg);
                            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                            isSelecting = false;
                        }
                        if (isSelecting && textArea != null)
                        {
                            if (isTyping)
                            {
                                textArea.PlayAllText();
                            }
                            if (!optionShowScriptOnSelection && textArea.gameObject.activeSelf)
                            {
                                SetTextAreaVisibleImmediate(false);
                            }
                        }
                        isPlaying = !isSelecting;
                        break;
                    }

                    // Label
                    case "label":
                        label.SetLabelText(trimmed);
                        break;
                    // Banner
                    case "banner":
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        if (banner != null)
                        {
                            banner.SetBanner1Text(trimmed);
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoTimer = 0f;
                        }
                        break;
                    case "banner2":
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        if (banner != null)
                        {
                            banner.SetBanner2Text(trimmed);
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoTimer = 0f;
                        }
                        break;
                    case "nextepisode":
                    {
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        if (banner != null)
                        {
                            var bgId = ExtractNextEpisodeBgId(trimmed);
                            Texture2D previewTex = null;
                            if (!string.IsNullOrEmpty(bgId) && imageFactory != null)
                            {
                                imageFactory.TryGetBackgroundTexture(bgId, out previewTex);
                            }

                            var expectedSession = scheduleSessionVersion;
                            banner.SetNextEpisode(trimmed, previewTex, () => OnNextEpisodeCompleted(expectedSession));
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoTimer = 0f;
                        }
                        break;
                    }

                    // ScreenEffect
                    case "screen":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "curtain":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "speedline":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "smoke":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "dust":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "snow":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;
                    case "rain":
                        screenEffectFactory.ScreenEffectCommand(trimmed);
                        break;

                    // Spr
                    case "spr":
                        sprFactory.SprCommand(trimmed);
                        break;
                    case "s":
                        sprFactory.SprCommand(trimmed);
                        break;

                    // Image
                    case "bg":
                    {
                        var bgTokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (bgTokens.Length >= 2)
                        {
                            var bgAction = bgTokens[1];
                            if (bgAction.Equals("spine", StringComparison.OrdinalIgnoreCase))
                            {
                                bgSprFactory?.SpineBgCommand(trimmed);
                                break;
                            }

                            if (bgAction.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("change", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("crossfade", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("fade", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("showD", StringComparison.OrdinalIgnoreCase) ||
                                bgAction.Equals("hideD", StringComparison.OrdinalIgnoreCase))
                            {
                                bgSprFactory?.HideActiveAllL2d();
                                if (textArea != null && textArea.gameObject.activeSelf)
                                {
                                    ApplyDialogueDisplayMode();
                                }
                            }
                        }

                        imageFactory.ImageCommand(trimmed);
                        break;
                    }
                    case "spinebg":
                        bgSprFactory?.SpineBgCommand(trimmed);
                        break;
                    case "cover":
                        imageFactory.ImageCommand(trimmed);
                        break;

                    // Sound
                    case "bgm":
                        soundFactory.SoundCommand(trimmed);
                        break;
                    case "amb":
                    case "ambience":
                        soundFactory?.AmbienceCommand(trimmed);
                        break;
                    case "se":
                        soundFactory.SoundCommand(trimmed);
                        break;
                    case "voice":
                        if (l.Length >= 2)
                        {
                            var voiceAction = l[1].ToLowerInvariant();
                            if (voiceAction == "play" || voiceAction == "set")
                            {
                                voiceTriggeredInCurrentBeat = true;
                            }
                            else if (voiceAction == "stop")
                            {
                                voiceTriggeredInCurrentBeat = false;
                            }
                        }
                        soundFactory.SoundCommand(trimmed);
                        break;

                    // BgSpr / L2D
                    case "bgs":
                    case "l2d":
                    {
                        var l2dTokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (l2dTokens.Length >= 2 && l2dTokens[1].Equals("wait", StringComparison.OrdinalIgnoreCase))
                        {
                            isWaitingL2dTimeline = bgSprFactory != null && bgSprFactory.IsAnyTimelinePlaying();
                            if (isWaitingL2dTimeline)
                            {
                                isPlaying = false;
                            }
                            break;
                        }
                        var l2dVerb = l2dTokens.Length >= 2 ? l2dTokens[1] : string.Empty;
                        var isEntryVerb = l2dVerb.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                                          l2dVerb.Equals("start", StringComparison.OrdinalIgnoreCase);
                        if (l2dVerb.Equals("talk", StringComparison.OrdinalIgnoreCase) || isEntryVerb)
                        {
                            voiceTriggeredInCurrentBeat = true;
                        }
                        bgSprFactory.BgSprCommand(trimmed);
                        if (isEntryVerb && !HasL2dBgPresetToken(l2dTokens) && bgSprFactory != null && bgSprFactory.HasActiveL2d())
                        {
                            // Entering Memorial Lobby L2D clears standing sprites so they do not overlap the scene.
                            // L2D in background preset (`l2d show <id> bg`) preserves active standing sprites.
                            sprFactory?.SprCommand("s hideD all");
                        }
                        break;
                    }

                    // Non-blocking delayed cue
                    case "at":
                    case "delay":
                        HandleDelayedCommand(trimmed);
                        break;

                    // Camera
                    case "cam":
                    case "camera":
                        cameraController.CameraCommand(trimmed);
                        break;

                    // ScreenFilter
                    case "filter":
                        screenFilterEffect?.FilterCommand(trimmed);
                        break;

                    // BgFx
                    case "fx":
                    case "bgfx":
                        bgFxFactory?.FxCommand(trimmed);
                        break;

                    // Transition
                    case "transition":
                    case "trans":
                        transitionController?.TransitionCommand(trimmed);
                        break;

                    // Video
                    case "video":
                        if (l.Length >= 2 && l[1].Equals("play", StringComparison.OrdinalIgnoreCase))
                        {
                            soundFactory?.StopForScenarioVideo();
                            bgSprFactory?.StopActiveTalkVoice();
                            isWaitingScenarioVideo = videoFactory != null && videoFactory.VideoCommand(trimmed);
                            if (isWaitingScenarioVideo) isPlaying = false;
                        }
                        else
                        {
                            videoFactory?.VideoCommand(trimmed);
                        }
                        break;

                    // UI Visibility
                    case "ui":
                        UiCommand(trimmed);
                        break;

                    default:
                        sprFactory.SprCommand($"s {trimmed}");
                        break;
            }
        }

        private void OnNextEpisodeCompleted(int expectedSession)
        {
            if (expectedSession != scheduleSessionVersion) return;
            if (!isBanner) return;
            isBannerClosing = false;
            isBanner = false;
            isPlaying = true;
        }

        private static string ExtractNextEpisodeBgId(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;

            var outside = new StringBuilder(command.Length);
            var inBacktick = false;
            for (var i = 0; i < command.Length; i++)
            {
                var c = command[i];
                if (c == '`')
                {
                    inBacktick = !inBacktick;
                    outside.Append(' ');
                    continue;
                }

                if (!inBacktick)
                {
                    outside.Append(c);
                }
            }

            var tokens = outside.ToString().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 1; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Length > 3 && tok.StartsWith("bg=", StringComparison.OrdinalIgnoreCase))
                {
                    var val = tok.Substring(3).Trim().Trim('"', '`');
                    if (!string.IsNullOrEmpty(val))
                    {
                        return val;
                    }
                }
            }

            return null;
        }
    }
}

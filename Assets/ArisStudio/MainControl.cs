using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Aris.Compiler;
using System.Linq;
using System.Security.Cryptography;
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
        private double? autoAdvanceAt;
        private float autoSeconds = 1.5f;
        private bool autoSelectEnabled = true;
        private const bool DefaultShowScriptOnSelection = true;
        private bool optionShowScriptOnSelection = DefaultShowScriptOnSelection;

        private const int MaxCommandsPerFrame = 64;
        private const string PlayerUserNamePrefKey = "ArisStudio.PlayerUserName";
        private const string PlayerCallNamePrefKey = "ArisStudio.PlayerCallName";
        public const string DefaultPlayerUserName = "Sensei";
        public const string DefaultPlayerCallName = "老师";
        private static string savedUserName, savedCallName;
        private string cliUserName, cliCallName;
        private static string sessionUserName, sessionCallName;
        private static string scriptUserName, scriptCallName;

        private static string OptionalName(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        // Settings edit only the saved defaults, even while a preview or script overrides them.
        internal static string SavedPlayerUserName
        {
            get => savedUserName ??= OptionalName(PlayerPrefs.GetString(PlayerUserNamePrefKey)) ?? DefaultPlayerUserName;
            set
            {
                savedUserName = OptionalName(value) ?? DefaultPlayerUserName;
                PlayerPrefs.SetString(PlayerUserNamePrefKey, savedUserName);
                PlayerPrefs.Save();
            }
        }

        internal static string SavedPlayerCallName
        {
            get => savedCallName ??= OptionalName(PlayerPrefs.GetString(PlayerCallNamePrefKey)) ?? DefaultPlayerCallName;
            set
            {
                savedCallName = OptionalName(value) ?? DefaultPlayerCallName;
                PlayerPrefs.SetString(PlayerCallNamePrefKey, savedCallName);
                PlayerPrefs.Save();
            }
        }

        public static string PlayerUserName => scriptUserName ?? sessionUserName ?? SavedPlayerUserName;
        public static string PlayerCallName => scriptCallName ?? sessionCallName ?? SavedPlayerCallName;

        internal void SetSessionPlayerNames(string userName, string userCallName)
        {
            // Each request falls back to the launch arguments, never to the previous request.
            sessionUserName = OptionalName(userName) ?? cliUserName;
            sessionCallName = OptionalName(userCallName) ?? cliCallName;
            ResetScriptPlayerNames();
        }

        private static void ResetScriptPlayerNames()
        {
            scriptUserName = scriptCallName = null;
        }

        private bool isWaitingL2dTimeline;
        private bool isWaitingScenarioVideo;
        private const string LastScriptPrefKey = "ArisStudio.LastScript";

        private int scheduleSessionVersion;
        private Coroutine scenarioStartupCoroutine;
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
        private readonly Dictionary<string, string> loadedAssetSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> failedPreloadSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string CurrentScriptName => currentScriptName ?? string.Empty;
        public int CurrentSourceLineNumber => currentSourceLineNumber;
        public int TotalSourceLines => totalSourceLines;
        public int RunLineNumber => runLineNumber;
        public int TextsLength => textsLength;
        public bool IsPlaying => isPlaying;
        public bool IsTyping => isTyping || (subtitleOverlay != null && subtitleOverlay.IsTyping);
        public bool IsWaiting => activeScenarioLine?.Owner == ScenarioAdvanceOwner.Wait;
        public bool IsSelecting => isSelecting;
        public bool IsBanner => isBanner;
        public bool IsBannerActive => isBanner || isBannerClosing;
        public bool IsEndingSequenceActive => end != null && end.IsPlayingSequence;
        public bool IsVoiceBusy => soundFactory != null && soundFactory.IsVoiceBusy;
        public bool IsEndingOverlayActive => end != null && end.IsOverlayActive;
        internal Transform EndingOverlayContainer => end != null ? end.OverlayContainer : null;
        public bool IsMenuAvailableForUser => menuGo == null || menuGo.activeSelf;
        public bool IsDebugConsoleOpen => debugConsole != null && debugConsole.gameObject.activeSelf;
        public bool IsFrontUiHidden => uiHotkeyHidden || (topBarPopup != null && topBarPopup.IsFrontUiHidden);
        public bool IsWaitingL2dTimeline => isWaitingL2dTimeline;
        public bool IsWaitingScenarioVideo => isWaitingScenarioVideo;
        public bool IsPreparingScenarioVideo => isWaitingScenarioVideo && videoFactory != null && videoFactory.IsPreparing;
        internal bool IsWaitingExportVideoAudio => isWaitingScenarioVideo && videoFactory != null && videoFactory.IsWaitingExportVideoAudio;
        internal bool HasPendingExportAudioLoads => soundFactory != null && soundFactory.HasPendingExportAudioLoads;
        internal void SyncOfflineExportAudioVolumes() => soundFactory?.SyncOfflineExportVolumes();
        internal IEnumerator PreloadExportUiAudioRoutine() => soundFactory?.PreloadExportUiAudioRoutine();
        public bool HasReachedEndCommand => hasReachedEndCommand;
        internal int ScenarioEndingFrame { get; private set; }
        internal float ScenarioEndingDuration => end != null ? end.LastTriggeredTotalDurationSeconds : 0f;
        internal string VideoExportLoadError { get; private set; }
        public bool VideoExportLoadFailed => !string.IsNullOrEmpty(VideoExportLoadError);
        internal bool IsScenarioStartupPending =>
            scenarioLoadInProgress || scenarioStartupCoroutine != null || hotPreviewCoroutine != null;
        public bool IsShowScriptOnSelection => optionShowScriptOnSelection;
        public bool IsUiMenuHiddenByScript => uiMenuHidden;
        public bool IsUiTextHiddenByScript => uiTextHidden;
        public bool IsTopBarPopupOpen => topBarPopup != null && topBarPopup.IsAnyModalOrMenuOpen;
        public bool ShouldBlockChoiceHotkeys =>
            IsTopBarPopupOpen ||
            IsDialogueLogOpen ||
            (settingAreaGo != null && settingAreaGo.activeSelf) ||
            (debugConsole != null && debugConsole.gameObject.activeSelf) ||
            uiHotkeyHidden ||
            (topBarPopup != null && topBarPopup.IsFrontUiHidden);

        public void RegisterTopBarPopup(OfficialTopBarPopup popup)
        {
            topBarPopup = popup;
            if (topBarPopup != null && textArea != null && textArea.UiFont != null)
            {
                topBarPopup.SetFont(textArea.UiFont);
            }
        }

        private OfficialCursorController cursorController;
        private string localDataRootPath;
        internal string EffectDataRoot => localDataRootPath;
        internal readonly UiEffectImages UiImages = new UiEffectImages();

        private void SetEffectDataRoot(string root)
        {
            localDataRootPath = root;
            OfficialTableLoader.SetDataRoot(root);
            ScenarioUiDataLibrary.SetDataRoot(root);
            UiImages.SetDataPath(root);
            if (cursorController != null) cursorController.SetDataPath(root);
            if (textArea != null) textArea.SetGradientDataPath(root);
            if (transitionController != null) transitionController.SetDataPath(root);
            if (banner != null) banner.SetDataPath(root);
            if (end != null) end.SetDataPath(root);
            if (topBarPopup != null) topBarPopup.SetDataPath(root);
        }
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
#if UNITY_STANDALONE_WIN
            cursorController = gameObject.AddComponent<OfficialCursorController>();
            cursorController.SetDataPath(EffectDataRoot);
#endif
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
            bgFxFactory.BindScenarioFilterTargets(imageFactory, bgSprFactory, sprFactory);

            transitionController = GetComponent<TransitionController>() ?? gameObject.AddComponent<TransitionController>();
            transitionController.Configure(debugConsole);
            transitionController.SetDataPath(EffectDataRoot);

            end = GetComponent<End>();
            end?.Configure(soundFactory);
            menuGo = GameObject.Find("FrontSide/Menu") ?? GameObject.Find("Menu");
            ApplyOfficialMenuLayout();

            InitializeV050Modules();

            InitializeLocalDataPath();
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
                    subtitleOverlay?.SetFont(f, textArea.IsJapaneseReferenceFontActive, updateActiveSlots: !textArea.IsSettingScriptLanguage);
                };
                textArea.OnUiFontChanged += f =>
                {
                    dialogueLog?.SetUiFont(f);
                    topBarPopup?.SetFont(f);
                    settingAreaSkin?.SetFont(f);
                };
                textArea.OnDialogueDisplayed += (n, g, c) => dialogueLog?.AddDialogue(pendingSpeakerId, n, g, c);
                textArea.OnAutoSecondsChanged += sec => autoSeconds = sec;
                autoSeconds = textArea.AutoSeconds;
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
                topBarPopup = GetComponent<OfficialTopBarPopup>() ?? gameObject.AddComponent<OfficialTopBarPopup>();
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

            settingAreaSkin.Initialize(this, settingMenu, textArea != null ? textArea.UiFont : null);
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
            // The dialogue GameObject can be inactive between lines.
            textArea?.AdvanceBackgroundOpacity(VideoExportController.ScenarioScaledDelta);
            UiImages.Tick();
            if (IsScenarioStartupPending ||
                (VideoExportController.IsActive && (HasPendingExportAudioLoads || IsPreparingScenarioVideo)))
            {
                return;
            }

            var remaining = MaxCommandsPerFrame;
            if (activeScenarioLine?.Executing == true)
                remaining -= ExecuteScenarioLineCommands(remaining);
            CheckScenarioLineCompletion();
            if (HasActiveScenarioLine && !CommitScenarioLine()) return;

            while (isPlaying && runLineNumber < textsLength && remaining > 0)
            {
                BeginScenarioLine();
                remaining -= ExecuteScenarioLineCommands(remaining);
                if (!CommitScenarioLine()) break;
            }
        }

        #region SetPath

        public void SetLocalDataPath()
        {
            InitializeLocalDataPath();
            textArea?.ReloadFonts();
        }

        private void InitializeLocalDataPath()
        {
#if UNITY_ANDROID
            var rootPath = $"file:///{Application.persistentDataPath}";
#elif UNITY_STANDALONE_OSX
            var rootPath = $"file://{Directory.GetParent(Application.dataPath)}";
#else
             var rootPath = Directory.GetParent(Application.dataPath).ToString();
#endif
            var localDataPath = Path.Combine(rootPath, "Data");
            SetEffectDataRoot(localDataPath);
            sprFactory.SetSprDataPath(localDataPath);
            imageFactory.SetImageDataPath(localDataPath);
            soundFactory.SetSoundDataPath(localDataPath);
            bgSprFactory?.SetDataPath(localDataPath);
            videoFactory?.SetVideoDataPath(localDataPath);
            bgFxFactory?.SetDataPath(localDataPath);
            textDataPath = Path.Combine(rootPath, "0Txt");

            debugConsole.PrintLog("Set Local Data Path");
        }

        public void SetWebPath()
        {
            var url = setWebPathInputField.text;
            SetEffectDataRoot(url);
            sprFactory.SetSprDataPath(url);
            imageFactory.SetImageDataPath(url);
            soundFactory.SetSoundDataPath(url);
            bgSprFactory?.SetDataPath(url);
            videoFactory?.SetVideoDataPath(url);
            bgFxFactory?.SetDataPath(url);

            debugConsole.PrintLog("Set Web Path");
        }

        #endregion

        # region Set PlayState

        public void SetAuto(bool b)
        {
            if (VideoExportController.IsActive && !b) return;
            if (isAuto != b) autoAdvanceAt = null;
            isAuto = b;
            selectButton?.NotifyAutoStateChanged(isAuto, autoSelectEnabled && !VideoExportController.IsActive);
            if (isAuto) StartScenarioPlaybackIfIdle();
            debugConsole.PrintLog($"Auto {(isAuto ? "On" : "Off")}");
        }

        public void SetPlay()
        {
            if (VideoExportController.IsActive || IsDialogueLogOpen || IsScenarioStartupPending || IsTopBarPopupOpen || IsFrontUiHidden)
                return;
            HandleScenarioInput(false);
        }

        private void StartScenarioPlaybackIfIdle()
        {
            if (!IsScenarioStartupPending && !HasActiveScenarioLine &&
                !hasReachedEndCommand && runLineNumber < textsLength)
                isPlaying = true;
        }

        private void HandleScenarioInput(bool fastForward)
        {
            var line = activeScenarioLine;
            if (line == null)
            {
                StartScenarioPlaybackIfIdle();
                return;
            }
            if (line.PendingCause.HasValue || line.EnteredFrame == ScenarioFrame) return;
            if (line.Info.Transition.HasValue)
            {
                if (fastForward) line.SkipTransitionAnimation = true;
                return;
            }
            if (line.Executing) return;

            switch (line.Owner)
            {
                case ScenarioAdvanceOwner.Manual:
                case ScenarioAdvanceOwner.Text:
                    if (IsScenarioTextTyping)
                    {
                        if (isTyping) textArea?.PlayAllText();
                        if (subtitleOverlay != null && subtitleOverlay.IsBlocking) subtitleOverlay.CompleteTyping(blockingOnly: true);
                        if (!fastForward) return;
                    }
                    FlushPendingDelayedCues();
                    SnapActiveStageTransitions();
                    TryCompleteScenarioLine(line.Token, fastForward ? ScenarioAdvanceCause.FastForward : ScenarioAdvanceCause.Input);
                    break;
                case ScenarioAdvanceOwner.Title:
                    CloseScenarioTitle(line.Token, fastForward);
                    break;
                case ScenarioAdvanceOwner.Video:
                    videoFactory?.SnapActiveTransitionsToEnd();
                    break;
                case ScenarioAdvanceOwner.L2d:
                    bgSprFactory?.SkipActiveTimeline();
                    TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.L2dComplete);
                    break;
                case ScenarioAdvanceOwner.Transition when fastForward:
                    transitionController?.SnapActiveTransitionsToEnd();
                    break;
                case ScenarioAdvanceOwner.Wait when fastForward:
                    FlushPendingDelayedCues();
                    SnapActiveStageTransitions();
                    TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.FastForward);
                    break;
                case ScenarioAdvanceOwner.End when fastForward:
                    end?.SnapActiveTransitionsToEnd();
                    break;
            }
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

        private void StopAudioForScenarioVideo()
        {
            soundFactory?.StopForScenarioVideo();
            bgSprFactory?.StopActiveTalkVoice();
            voiceTriggeredInCurrentBeat = false;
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
            if (VideoExportController.IsActive || IsDialogueLogOpen || IsScenarioStartupPending || IsTopBarPopupOpen || IsFrontUiHidden)
                return;
            HandleScenarioInput(true);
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

        internal void SetSelect(ScenarioLineToken token, string targetName, string choiceText)
        {
            if (!TryGetActiveScenarioLine(token, out var line) || line.Owner != ScenarioAdvanceOwner.Selection)
                return;

            if (!string.IsNullOrEmpty(targetName) && targetList.TryGetValue(targetName, out var targetLine))
            {
                // A sensei reply expands to a button and an internal label. The whole row has
                // already executed by the time a reply is selected, including commands after it.
                if (targetName.StartsWith("__sensei_", StringComparison.OrdinalIgnoreCase) &&
                    targetLine > line.Info.Start && targetLine < line.Info.End)
                    targetLine = line.Info.End;

                if (TryCompleteScenarioLine(token, ScenarioAdvanceCause.Selection, targetLine))
                {
                    line.OnCommitted = () =>
                    {
                        if (!string.IsNullOrEmpty(choiceText)) dialogueLog?.AddChoice(choiceText);
                        debugConsole?.PrintLog($"Select: <color=lime>{targetName}</color>");
                    };
                }
                if (IsScenarioLineDestination(targetLine)) return;
            }

            var msg = $"[Script L{line.Info.SourceStart}] Target not found for selection: '{targetName}'";
            Debug.LogWarning(msg);
            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
            TryCompleteScenarioLine(token, ScenarioAdvanceCause.SelectionUnavailable);
        }

        # endregion

        public void RunText(string text)
        {
            // The debug console can run stage commands without moving the scenario cursor.
            if (!ScenarioAdvanceRules.IsForbiddenDelayedCommand(text.Trim())) ExecuteScenarioCommand(text, fromScript: false);
        }

        private void ExecuteScenarioCommand(string text, bool fromScript = true, SprFactory.PortraitEntry portrait = null)
        {
            UpdateCurrentSourceLineNumber(runLineNumber, currentSourceLineNumber);
            try
            {
                var fields = fromScript && localizedScriptFields != null && runLineNumber >= 0 && runLineNumber < localizedScriptFields.Length
                    ? localizedScriptFields[runLineNumber] : null;
                ParseTextIntoCommand(text, fromScript, portrait: portrait, fields: fields);
            }
            catch (Exception e)
            {
                var prefix = FormatCurrentSourceLinePrefix();
                debugConsole?.PrintLog($"{prefix}{e.Message}");
                Debug.LogError($"{prefix}Exception while running '{text}': {e}");
            }
        }

        public void LoadTextData()
        {
            var rawInput = loadTxtInputField != null ? loadTxtInputField.text : string.Empty;
            var trimmed = (rawInput ?? string.Empty).Trim().Trim('"');

            if (!string.IsNullOrEmpty(lastCliScriptUri) &&
                string.Equals(trimmed, lastCliScriptDisplayName, StringComparison.Ordinal))
            {
                StartCoroutine(SetTextData(lastCliScriptUri, scriptName: lastCliScriptDisplayName));
                return;
            }

            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;

            if (string.IsNullOrEmpty(trimmed))
            {
                lastExternalScriptUri = null;
                lastExternalScriptPath = null;
                StartCoroutine(SetTextData(Path.Combine(textDataPath ?? string.Empty, ".txt")));
                return;
            }

            if (!string.IsNullOrEmpty(lastExternalScriptUri) &&
                !string.IsNullOrEmpty(lastExternalScriptPath) &&
                string.Equals(trimmed, lastExternalScriptPath, StringComparison.OrdinalIgnoreCase))
            {
                StartCoroutine(SetTextData(lastExternalScriptUri, true, lastExternalScriptPath,
                    Path.GetFileNameWithoutExtension(lastExternalScriptPath)));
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
                    StartCoroutine(SetTextData(uri, true, fullPath, Path.GetFileNameWithoutExtension(fullPath)));
                }
                else
                {
                    lastExternalScriptUri = null;
                    lastExternalScriptPath = null;
                    StartCoroutine(SetTextData(trimmed, scriptName: Path.GetFileNameWithoutExtension(trimmed)));
                }

                return;
            }

            var relativeName = NormalizeRelativeScriptName(trimmed);
            var relativeFsPath = relativeName.Replace('/', Path.DirectorySeparatorChar);
            var txtRootCandidate = !string.IsNullOrEmpty(textDataPath)
                ? Path.Combine(textDataPath, ScriptFilename(relativeFsPath))
                : ScriptFilename(relativeFsPath);

            if (!File.Exists(txtRootCandidate) && File.Exists(trimmed))
            {
                var fullPath = Path.GetFullPath(trimmed);
                var uri = new Uri(fullPath).AbsoluteUri;
                lastExternalScriptPath = fullPath;
                lastExternalScriptUri = uri;
                StartCoroutine(SetTextData(uri, true, fullPath, Path.GetFileNameWithoutExtension(fullPath)));
                return;
            }

            lastExternalScriptUri = null;
            lastExternalScriptPath = null;
            StartCoroutine(SetTextData(txtRootCandidate, true, relativeName, relativeName));
        }

        private void LoadTextData(string txtName, ScenarioPlaybackIntent playback = ScenarioPlaybackIntent.WhenAuto,
            int startLine = 0, string startTarget = null, string changeSource = null, bool textOnly = false)
        {
            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;
            lastExternalScriptUri = null;
            lastExternalScriptPath = null;
            var relativeName = NormalizeRelativeScriptName(txtName);
            if (string.IsNullOrEmpty(relativeName) ||
                string.IsNullOrEmpty(textDataPath) ||
                !SafePathResolver.TryResolveUnderRoot(textDataPath, textOnly ? relativeName + ".txt" : ScriptFilename(relativeName), out var resolvedScriptPath))
            {
                ReportScenarioLoadError($"{changeSource}Rejected unsafe or invalid script path: '{txtName}'");
                return;
            }

            StartCoroutine(SetTextData(resolvedScriptPath, scriptName: relativeName, playback: playback,
                startLine: startLine, startTarget: startTarget, changeSource: changeSource));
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

            var candidate = Path.Combine(textDataPath, ScriptFilename(relativeName.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(candidate))
            {
                loadTxtInputField.text = relativeName;
            }
        }

        private static string ScriptFilename(string name) =>
            name.EndsWith(".asb", StringComparison.OrdinalIgnoreCase) ? name : name + ".txt";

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
                else if (arg.Equals("--user-name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    cliUserName = OptionalName(args[++i]);
                }
                else if (arg.Equals("--user-callname", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    cliCallName = OptionalName(args[++i]);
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

            SetSessionPlayerNames(null, null);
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
            }

            if (string.IsNullOrWhiteSpace(scriptArg))
            {
                return hasManagedPreview;
            }

            var cleaned = scriptArg.Trim().Trim('"');
            if (string.IsNullOrEmpty(cleaned))
            {
                return hasManagedPreview;
            }

            // Close the startup Run/Settings panel immediately on frame 0 when a script is explicitly provided.
            CloseTransientPanels();
            var startTarget = !string.IsNullOrWhiteSpace(targetArg) ? targetArg.Trim().Trim('"') : null;

            var scriptName = cleaned.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                ? cleaned.Substring(0, cleaned.Length - 4)
                : cleaned;

            if (Path.IsPathRooted(cleaned) && File.Exists(cleaned))
            {
                var fullPath = Path.GetFullPath(cleaned);
                var uri = new Uri(fullPath).AbsoluteUri;
                var displayName = Path.GetFileNameWithoutExtension(fullPath);
                lastCliScriptUri = uri;
                lastCliScriptDisplayName = displayName;
                if (loadTxtInputField != null)
                {
                    loadTxtInputField.text = displayName;
                }
                StartCoroutine(SetTextData(uri, scriptName: displayName, playback: ScenarioPlaybackIntent.Play,
                    startLine: lineArg, startTarget: startTarget));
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
                    if (loadTxtInputField != null)
                    {
                        loadTxtInputField.text = scriptName;
                    }
                    StartCoroutine(SetTextData(uri, scriptName: scriptName, playback: ScenarioPlaybackIntent.Play,
                        startLine: lineArg, startTarget: startTarget));
                    return true;
                }
            }

            if (!Path.IsPathRooted(cleaned) && File.Exists(cleaned))
            {
                var fullPath = Path.GetFullPath(cleaned);
                var uri = new Uri(fullPath).AbsoluteUri;
                var displayName = Path.GetFileNameWithoutExtension(fullPath);
                lastCliScriptUri = uri;
                lastCliScriptDisplayName = displayName;
                if (loadTxtInputField != null)
                {
                    loadTxtInputField.text = displayName;
                }
                StartCoroutine(SetTextData(uri, scriptName: displayName, playback: ScenarioPlaybackIntent.Play,
                    startLine: lineArg, startTarget: startTarget));
                return true;
            }

            if (loadTxtInputField != null)
            {
                loadTxtInputField.text = scriptName;
            }
            LoadTextData(scriptName, ScenarioPlaybackIntent.Play, lineArg, startTarget);
            return true;
        }

        private enum ScenarioPlaybackIntent
        {
            WhenAuto,
            Play,
            PrepareExport
        }

        private void ReportScenarioLoadError(string message)
        {
            VideoExportLoadError = message;
            Debug.LogWarning(message);
            debugConsole?.PrintLog($"<color=red>{message}</color>");
        }

        private void InvalidateScenarioStartup()
        {
            scheduleSessionVersion++;
            waitForSkippedScenarioBgm = false;
            scenarioLoadInProgress = false;
            if (scenarioStartupCoroutine != null)
            {
                StopCoroutine(scenarioStartupCoroutine);
                scenarioStartupCoroutine = null;
            }
            if (hotPreviewCoroutine != null)
            {
                StopCoroutine(hotPreviewCoroutine);
                hotPreviewCoroutine = null;
            }
        }

        private string[][] localizedScriptFields;

        private PreprocessedScript LoadAsb(byte[] bytes, string path, out string[][] fields, out string[] rawLines)
        {
            rawLines = null;
            var doc = AsbBinaryCodec.Read(bytes);
            AsbLocalization localization = null;
            if (path != null)
            {
                var source = Path.ChangeExtension(path, ".txt");
                if (File.Exists(source))
                {
                    using var stream = File.OpenRead(source);
                    using var sha = SHA256.Create();
                    if (!sha.ComputeHash(stream).SequenceEqual(doc.SourceSha256))
                        Debug.LogWarning($"ASB source is stale: {source} differs from the compiled SHA-256.");
                    else
                    {
                        stream.Position = 0;
                        using var reader = new StreamReader(stream, Encoding.UTF8);
                        rawLines = reader.ReadToEnd().Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    }
                }
                string language = Environment.GetEnvironmentVariable("ARISSTUDIO_LOCALE");
                var culture = CultureInfo.CurrentUICulture;
                if (!string.IsNullOrWhiteSpace(language))
                {
                    try { culture = CultureInfo.GetCultureInfo(language); }
                    catch (CultureNotFoundException) { Debug.LogWarning($"Unknown ASST locale '{language}', using {culture.Name}."); }
                }
                for (; culture.Name.Length > 0; culture = culture.Parent)
                {
                    var pack = Path.ChangeExtension(path, culture.Name + ".str");
                    if (!File.Exists(pack)) continue;
                    try
                    {
                        var table = AsstStringTableCodec.Read(File.ReadAllBytes(pack));
                        localization = AsstStringTableCodec.Apply(doc, table);
                        Debug.Log($"ASST {pack} locale={table.Locale} missing={localization.MissingIds.Count} stale={localization.StaleIds.Count}");
                        foreach (var entry in localization.MissingIds)
                            Debug.Log($"ASST missing {table.Locale} {entry.Id:X16} lines={string.Join(",", entry.SourceLines)} {entry.Text}");
                        foreach (var id in localization.StaleIds) Debug.Log($"ASST stale {table.Locale} {id:X16}");
                    }
                    catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException ||
                        ex is UnauthorizedAccessException)
                    { Debug.LogWarning($"ASST rejected {pack}: {ex.Message}"); }
                    break;
                }
            }
            fields = (localization ?? AsstStringTableCodec.Apply(doc)).Fields;
            var script = doc.Script;
            Debug.Log($"Loaded ASB {path} commands={script.ExpandedLines.Count} strings={doc.Strings.Count}");
            return new PreprocessedScript
            {
                ExpandedLines = script.ExpandedLines.ToArray(), ExpandedToSourceLine = script.ExpandedToSourceLine.ToArray(),
                ScenarioLines = script.ScenarioLines.ToArray(), ImplicitPreloadCommands = script.ImplicitPreloadCommands
            };
        }

        private IEnumerator SetTextData(string textPath, bool saveLastScript = false, string scriptMemoryValue = null,
            string scriptName = null, ScenarioPlaybackIntent playback = ScenarioPlaybackIntent.WhenAuto,
            int startLine = 0, string startTarget = null, string changeSource = null)
        {
            ClearPendingDelayedCues();
            CancelScenarioLine();
            InvalidateScenarioStartup();
            isPlaying = false;
            scenarioLoadInProgress = true;
            VideoExportLoadError = null;
            var expectedSession = scheduleSessionVersion;
            var requestUri = textPath;
            UnityWebRequest www;
            try
            {
                if (!string.IsNullOrEmpty(requestUri) &&
                    !requestUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !requestUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !requestUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                    Path.IsPathRooted(requestUri))
                {
                    requestUri = new Uri(Path.GetFullPath(requestUri)).AbsoluteUri;
                }
                www = UnityWebRequest.Get(requestUri);
            }
            catch (Exception ex)
            {
                scenarioLoadInProgress = false;
                ReportScenarioLoadError($"{changeSource}Load Text Data Failed: {scriptName ?? textPath} ({ex.Message})");
                yield break;
            }
            using (www)
            {
                www.timeout = 15;
                yield return www.SendWebRequest();
                if (expectedSession != scheduleSessionVersion)
                {
                    yield break;
                }
                scenarioLoadInProgress = false;
                if (www.result != UnityWebRequest.Result.Success)
                {
                    ReportScenarioLoadError($"{changeSource}Load Text Data Failed: {scriptName ?? textPath} ({www.error})");
                    yield break;
                }

                PreprocessedScript processed;
                string[] rawLines;
                string[][] fields = null;
                int sourceLineCount;
                if (Uri.TryCreate(www.url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".asb", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        processed = LoadAsb(www.downloadHandler.data, uri.IsFile ? uri.LocalPath : null, out fields, out rawLines);
                        sourceLineCount = processed.ScenarioLines.Select(row => row.SourceEnd).DefaultIfEmpty(0).Max();
                    }
                    catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                        ex is ArgumentException || ex is UnauthorizedAccessException)
                    {
                        ReportScenarioLoadError($"ASB load failed for {textPath}: {ex.Message}");
                        yield break;
                    }
                }
                else
                {
                    var rawText = www.downloadHandler.text ?? string.Empty;
                    if (rawText.Length > 0 && rawText[0] == '\uFEFF') rawText = rawText.Substring(1);
                    rawLines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
                    sourceLineCount = rawLines.Length;
                }
                localizedScriptFields = fields;
                textsData = processed.ExpandedLines;
                var trackMap = Aris.Compiler.ScriptPreprocessorCore.AnimationTrackMap(textsData);
                if (sprFactory != null) sprFactory.AnimationTracks = trackMap;
                if (bgSprFactory != null) bgSprFactory.AnimationTracks = trackMap;
                textsLength = textsData.Length;
                var sourceLineMap = processed.ExpandedToSourceLine ?? Array.Empty<int>();
                totalSourceLines = sourceLineCount;
                hasReachedEndCommand = false;
                currentScriptName = scriptName ?? string.Empty;
                PreLoad(textsData, processed.ImplicitPreloadCommands, sourceLineMap, rawLines);
                scenarioLines = processed.ScenarioLines;
                disabledSelections.Clear();
                ScenarioScriptVersion++;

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

                if (!string.IsNullOrEmpty(startTarget))
                {
                    if (targetList.TryGetValue(startTarget, out var targetLineIndex))
                    {
                        runLineNumber = targetLineIndex;
                        debugConsole?.PrintLog($"CLI Start Target: <color=lime>{startTarget}</color> (Line {targetLineIndex})");
                    }
                    else
                    {
                        var msg = $"[ArisStudio] CLI --target '{startTarget}' not found in script.";
                        Debug.LogWarning(msg);
                        debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                    }
                }
                else if (startLine > 1 && expandedToSourceLine != null)
                {
                    var foundIndex = ResolveScenarioSourceLine(startLine);

                    if (foundIndex >= 0)
                    {
                        runLineNumber = foundIndex;
                        debugConsole?.PrintLog($"CLI Start Line: <color=lime>L{startLine}</color> (Expanded {foundIndex})");
                    }
                    else
                    {
                        var msg = $"[ArisStudio] CLI --line {startLine} exceeds script length.";
                        Debug.LogWarning(msg);
                        debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
                    }
                }

                UpdateCurrentSourceLineNumber(runLineNumber, startLine);
                if (playback == ScenarioPlaybackIntent.Play ||
                    (playback == ScenarioPlaybackIntent.WhenAuto && isAuto))
                {
                    scenarioStartupCoroutine = StartCoroutine(
                        StartLoadedScenario(scheduleSessionVersion, runLineNumber, playback));
                }
                else
                {
                    // Without a stage replay, only the header before "load end" is skipped.
                    // Scanning the entire file would apply user commands from later scenes.
                    for (var i = 0; i < runLineNumber; i++)
                    {
                        var text = textsData[i].Trim();
                        if (text.StartsWith("user ", StringComparison.OrdinalIgnoreCase) ||
                            text.StartsWith("user\t", StringComparison.OrdinalIgnoreCase))
                            HandleUserCommand(text);
                    }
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

        public void BeginVideoExportLoad(string scriptPath, float targetAutoSeconds, bool hideUiMenu)
        {
            CloseTransientPanels();
            if (hideUiMenu)
            {
                EnsureExportMenuHidden();
            }

            autoSeconds = Mathf.Clamp(targetAutoSeconds, 0.2f, 15f);
            if (textArea != null)
            {
                textArea.SetAutoSecondsForExport(autoSeconds);
                textArea.SetTypingIntervalForExport(0.04f);
            }
            else
            {
                SyncTextAreaAutoSecondsUi(autoSeconds);
            }
            hasReachedEndCommand = false;
            VideoExportLoadError = null;

            var fullPath = Path.GetFullPath(scriptPath);
            var uri = new Uri(fullPath).AbsoluteUri;
            StartCoroutine(SetTextData(uri, scriptName: Path.GetFileNameWithoutExtension(fullPath),
                playback: ScenarioPlaybackIntent.PrepareExport));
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
                var foundIndex = ResolveScenarioSourceLine(startLine);
                if (foundIndex > 0)
                {
                    runLineNumber = foundIndex;
                    ReplayStageStateBeforeLine(foundIndex);
                }
                else
                {
                    Debug.LogWarning($"[VideoExport] Requested startLine={startLine} was not found in script '{currentScriptName}'; exporting from start.");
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

        private IEnumerator StartLoadedScenario(int expectedSessionVersion, int startIndex, ScenarioPlaybackIntent playback)
        {
            yield return WaitForPreloadedAssetsRoutine(expectedSessionVersion, VideoExportController.IsActive ? 15.0f : 5.0f);
            if (expectedSessionVersion != scheduleSessionVersion) yield break;

            if (VideoExportController.IsActive)
            {
                soundFactory?.SyncOfflineExportVolumes();
                var preloadUi = soundFactory?.PreloadExportUiAudioRoutine();
                if (preloadUi != null)
                {
                    yield return StartCoroutine(preloadUi);
                    if (expectedSessionVersion != scheduleSessionVersion) yield break;
                }
            }

            scenarioStartupCoroutine = null;
            if (playback == ScenarioPlaybackIntent.WhenAuto && !isAuto) yield break;

            CloseTransientPanels();
            if (startIndex > 0) ReplayStageStateBeforeLine(startIndex);
            StartScenarioPlaybackIfIdle();
        }

        private void Initialize()
        {
            CancelScenarioLine();
            scenarioLines = Array.Empty<ScenarioLineInfo>();
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;
            SetTextAreaVisibleImmediate(false);
            dialogueLog?.Clear();
            subtitleOverlay?.Clear();
            textArea?.ResetScriptLanguage();
            if (textArea != null)
            {
                textArea.ResetScriptTextOverrides(VideoExportController.IsActive);
                autoSeconds = textArea.AutoSeconds;
            }
            ResetScriptPlayerNames();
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

            disabledSelections.Clear();
            targetList.Clear();
            authorTargets.Clear();
            bookmarkList.Clear();
            skipPopupTitle = string.Empty;
            skipPopupSummary = string.Empty;
            loadedAssetSignatures.Clear();
            failedPreloadSignatures.Clear();
            currentScriptPreloadKeys.Clear();
            expandedToSourceLine = Array.Empty<int>();
            compiledScript = null;
            currentSourceLineNumber = 0;

            label.gameObject.SetActive(false);
            banner?.CloseBannerImmediate();
            ResetUiVisibility();
            ClearPendingDelayedCues();

            autoAdvanceAt = null;
            autoSelectEnabled = true;
            optionShowScriptOnSelection = DefaultShowScriptOnSelection;
            runLineNumber = 0;
            isPlaying = false;
            isTyping = false;
            isSelecting = false;
            isBanner = false;
            isBannerClosing = false;
            isWaitingL2dTimeline = false;
            isWaitingScenarioVideo = false;
            InvalidateScenarioStartup();

            debugConsole.PrintLog("\n<color=orange>Initialize</color>");
        }

        private bool TrySplitDialogueTokens(string text, string[] fields, out string[] tokens)
        {
            tokens = (text ?? string.Empty).Split('`');
            if (fields != null)
                for (int i = 0; i < fields.Length; i++) tokens[2*i+1] = fields[i];
            if (tokens.Length >= 6)
            {
                return true;
            }

            var msg = $"{FormatCurrentSourceLinePrefix()}Malformed dialogue command (expected 3 backtick-quoted fields): {text}";
            Debug.LogWarning(msg);
            debugConsole?.PrintLog($"<color=yellow>{msg}</color>");
            return false;
        }

        private void ParseTextIntoCommand(string text, bool fromScript = true, string delayedSourcePrefix = null, SprFactory.PortraitEntry portrait = null, string[] fields = null)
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

            if (trimmed.StartsWith("=", StringComparison.Ordinal)) return;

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
                    case "targets" when l.Length == 1:
                        ShowAuthorTargets();
                        break;
                    case "pic": imageFactory?.RunPicture(trimmed); break;
                    case "load":
                    case "char":
                    case "target":
                    case "next":
                    case "wait":
                        break;

                    case "bookmark":
                    {
                        var bookmarkId = l.Length >= 3 && l[1].Equals("set", StringComparison.OrdinalIgnoreCase)
                            ? l[2]
                            : (l.Length >= 2 ? l[1] : string.Empty);
                        if (!string.IsNullOrWhiteSpace(bookmarkId))
                        {
                            bookmarkList[bookmarkId] = runLineNumber;
                        }
                        break;
                    }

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
                            TryCompleteScenarioLine(CurrentScenarioLineToken, ScenarioAdvanceCause.Jump, bookmarkLine);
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
                                hasReachedEndCommand = compiledScript?.IsTerminalEnding(runLineNumber) ?? true;
                                if (hasReachedEndCommand) ScenarioEndingFrame = VideoExportController.FrameNumber;
                            }
                            else if (l[1].Equals("clear", StringComparison.OrdinalIgnoreCase))
                            {
                                hasReachedEndCommand = false;
                            }
                        }
                        isPlaying = false;
                        break;

                    case "script" when ScenarioAdvanceRules.IsScriptSwitch(trimmed):
                    case "changetxt":
                    {
                        bool standard = ScenarioAdvanceRules.IsScriptSwitch(trimmed);
                        string destination = l.Length > 1 ? l[1] : null;
                        if (standard && !ScenarioAdvanceRules.TrySwitchPath(trimmed, out destination))
                        {
                            ReportScenarioLoadError($"{FormatCurrentSourceLinePrefix()}{currentScriptName}: Invalid script switch path: {trimmed}");
                            break;
                        }
                        if (string.IsNullOrWhiteSpace(destination))
                        {
                            ReportScenarioLoadError($"{FormatCurrentSourceLinePrefix()}Missing script name in ChangeTxt command: {trimmed}");
                            break;
                        }

                        isPlaying = false;
                        autoAdvanceAt = null;
                        LoadTextData(destination, ScenarioPlaybackIntent.Play, changeSource: $"{FormatCurrentSourceLinePrefix()}{currentScriptName}: ", textOnly: standard);
                        break;
                    }

                    case "auto":
                    {
                        var autoTokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (autoTokens.Length >= 3 && autoTokens[1].Equals("waitvoice", StringComparison.OrdinalIgnoreCase))
                        {
                            // Old scripts can contain this directive. Scenario voice always gates Auto.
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
                            TryCompleteScenarioLine(CurrentScenarioLineToken, ScenarioAdvanceCause.Jump, targetLine);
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
                        if (!TrySplitDialogueTokens(trimmed, fields, out tt)) break;
                        OnEnterNewDialogueBeat();
                        isPlaying = false;
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "t":
                        ClearSubtitleIfNotFadingOut();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, fields, out tt)) break;
                        OnEnterNewDialogueBeat();
                        isPlaying = false;
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "tc":
                        ClearSubtitleIfNotFadingOut();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, fields, out tt)) break;
                        OnEnterNewDialogueBeat();
                        RestoreTextAreaCanvasGroupForDialogue();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "th":
                        ClearSubtitleIfNotFadingOut();
                        if (!TrySplitDialogueTokens(trimmed, fields, out tt)) break;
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
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleLeft, fields?.FirstOrDefault());
                        break;

                    case "stm":
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleCenter, fields?.FirstOrDefault());
                        break;

                    case "str":
                        HandleSubtitleCommand(trimmed, TextAnchor.MiddleRight, fields?.FirstOrDefault());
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
                            if (textTokens.Length >= 2 && textTokens[1].ToLowerInvariant() == "hide")
                                uiTextWasActiveBeforeHide = false;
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
                            ? selectButton.SelectCommandWithSelect(1, trimmed, fields)
                            : selectButton.SelectCommand(trimmed, fields));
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
                            if (!ScriptPreprocessorCore.SelectionShowsScript(trimmed, optionShowScriptOnSelection) && textArea.gameObject.activeSelf)
                            {
                                SetTextAreaVisibleImmediate(false);
                            }
                        }
                        if (isSelecting)
                            RegisterScenarioLineCleanup(CurrentScenarioLineToken, selectButton.Initialize);
                        else
                            TryCompleteScenarioLine(CurrentScenarioLineToken, ScenarioAdvanceCause.SelectionUnavailable);
                        break;
                    }
                    case "buttons":
                    {
                        OnEnterNewDialogueBeat();
                        ClearSubtitleIfNotFadingOut();
                        if (l.Length >= 2 && int.TryParse(l[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var autoSelectIdx))
                        {
                            isSelecting = selectButton != null && selectButton.SelectCommandWithSelect(autoSelectIdx, trimmed, fields);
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
                            if (!ScriptPreprocessorCore.SelectionShowsScript(trimmed, optionShowScriptOnSelection) && textArea.gameObject.activeSelf)
                            {
                                SetTextAreaVisibleImmediate(false);
                            }
                        }
                        if (isSelecting)
                            RegisterScenarioLineCleanup(CurrentScenarioLineToken, selectButton.Initialize);
                        else
                            TryCompleteScenarioLine(CurrentScenarioLineToken, ScenarioAdvanceCause.SelectionUnavailable);
                        break;
                    }

                    // Label
                    case "label":
                        label.SetLabelText(trimmed, fields?.FirstOrDefault());
                        break;
                    // Banner
                    case "banner":
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        if (banner != null)
                        {
                            banner.SetBanner1Text(trimmed, fields);
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoAdvanceAt = null;
                        }
                        break;
                    case "banner2":
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        if (banner != null)
                        {
                            banner.SetBanner2Text(trimmed, fields);
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoAdvanceAt = null;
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

                            var token = CurrentScenarioLineToken;
                            banner.SetNextEpisode(trimmed, previewTex,
                                () => TryCompleteScenarioLine(token, ScenarioAdvanceCause.TitleComplete), fields);
                            isPlaying = false;
                            isBanner = true;
                            isBannerClosing = false;
                            autoAdvanceAt = null;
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
                        sprFactory.SprCommand(trimmed, portrait);
                        break;
                    case "s":
                        sprFactory.SprCommand(trimmed, portrait);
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
                                bgAction.Equals("reveal", StringComparison.OrdinalIgnoreCase) ||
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
                        HandleDelayedCommand(trimmed, delayedSourcePrefix, portrait, fields);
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
                        RunScenarioTransition(trimmed);
                        break;

                    case "touch":
                        RestoreFrontUiForDialogueBeat();
                        ShowTouchZone(trimmed);
                        break;
                    case "question":
                        RestoreFrontUiForDialogueBeat();
                        ShowQuestion(trimmed, fields);
                        break;
                    case "timeline":
                    case "timelinens":
                        Debug.LogWarning($"{FormatCurrentSourceLinePrefix()}Unsupported scenario command: {l[0]}.");
                        TryCompleteScenarioLine(CurrentScenarioLineToken, ScenarioAdvanceCause.TimelineUnavailable);
                        break;

                    // Video
                    case "video":
                        if (l.Length >= 2 && l[1].Equals("play", StringComparison.OrdinalIgnoreCase))
                        {
                            StopAudioForScenarioVideo();
                            isWaitingScenarioVideo = videoFactory != null && videoFactory.VideoCommand(trimmed);
                            if (isWaitingScenarioVideo) isPlaying = false;
                        }
                        else
                        {
                            videoFactory?.VideoCommand(trimmed, fromScript && l.Length >= 2 &&
                                l[1].Equals("pause", StringComparison.OrdinalIgnoreCase)
                                ? () => CanPauseScenarioVideo(delayedSourcePrefix ?? FormatCurrentSourceLinePrefix())
                                : (Func<bool>)null);
                        }
                        break;

                    // UI Visibility
                    case "ui":
                        UiCommand(trimmed);
                        break;

                    default:
                        sprFactory.SprCommand($"s {trimmed}", portrait);
                        break;
            }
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

            var text = outside.ToString();
            var idx = 0;
            var tokenIndex = 0;
            while (idx < text.Length)
            {
                while (idx < text.Length && char.IsWhiteSpace(text[idx])) idx++;
                if (idx >= text.Length) break;

                var tokSb = new StringBuilder();
                while (idx < text.Length && !char.IsWhiteSpace(text[idx]))
                {
                    if (text[idx] == '"')
                    {
                        idx++;
                        while (idx < text.Length)
                        {
                            if (text[idx] == '\\' && idx + 1 < text.Length &&
                                (text[idx + 1] == '"' || text[idx + 1] == '\\'))
                            {
                                tokSb.Append(text[idx + 1]);
                                idx += 2;
                                continue;
                            }
                            if (text[idx] == '"')
                            {
                                idx++;
                                break;
                            }
                            tokSb.Append(text[idx++]);
                        }
                    }
                    else
                    {
                        tokSb.Append(text[idx++]);
                    }
                }

                var tok = tokSb.ToString();
                if (tokenIndex >= 1 && tok.Length > 3 && tok.StartsWith("bg=", StringComparison.OrdinalIgnoreCase))
                {
                    var val = tok.Substring(3).Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        return val;
                    }
                }
                tokenIndex++;
            }

            return null;
        }
    }
}

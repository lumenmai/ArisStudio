using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ArisStudio.Image;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace ArisStudio
{
    public class MainControl : MonoBehaviour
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
        private enum DialogueDisplayMode
        {
            Auto,
            Box,
            Frameless
        }

        private DialogueDisplayMode dialogueDisplayMode = DialogueDisplayMode.Auto;
        private string pendingSpeakerId = string.Empty;
        private bool voiceTriggeredInCurrentBeat;

        private bool isPlaying, isTyping, isSelecting, isBanner;

        private bool uiMenuHidden;
        private bool uiTextHidden;
        private bool uiHotkeyHidden;
        private bool uiTextWasActiveBeforeHide;
        private bool uiTextWasActiveBeforeHotkey;
        private bool uiLabelWasActiveBeforeHotkey;
        private bool l2dAutoHidUi;

        private bool isAuto;
        private float autoTimer;
        private float autoSeconds = 1.5f;
        private bool autoWaitVoice = true;

        private bool isWaiting;
        private float waitTimer;
        private float waitSeconds;
        private bool isWaitingL2dTimeline;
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
        public bool HasReachedEndCommand => hasReachedEndCommand;
        public bool VideoExportLoadFailed => videoExportLoadFailed;

        private string localDataRootPath;
        private string textDataPath;
        private string[] textsData;
        private int[] expandedToSourceLine = Array.Empty<int>();
        private int textsLength;
        private int runLineNumber;

        // List
        Dictionary<string, int> targetList = new Dictionary<string, int>();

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
            bgFxFactory.Configure(debugConsole, screenFilterEffect);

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

            ScreenSetting.KeepCursorVisiblePredicate = () =>
                (settingAreaGo != null && settingAreaGo.activeSelf) ||
                (debugConsole != null && debugConsole.gameObject.activeSelf) ||
                isSelecting ||
                IsDialogueLogOpen;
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
                if (isPlaying)
                {
                    banner?.CloseBanner();
                    isBanner = false;
                    return;
                }

                if (isAuto && banner != null && banner.IsIntroFinished && !banner.IsAutoClosing)
                {
                    banner.CloseBanner();
                    isBanner = false;
                    isPlaying = true;
                    return;
                }

                return;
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
                        isPlaying = true;
                    }
                }
            }

            if (!isPlaying) return;

            if (runLineNumber < textsLength)
            {
                RunText(textsData[runLineNumber].Trim());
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
            debugConsole.PrintLog($"Auto {(isAuto ? "On" : "Off")}");
        }

        public void SetPlay()
        {
            if (IsDialogueLogOpen || IsPendingStartupReplay)
            {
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

            StopPreviousBeatVoice();
            isPlaying = true;
            // debugConsole.PrintLog("Play Once");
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
        }

        public void FastForwardStep()
        {
            if (IsDialogueLogOpen || isSelecting || IsPendingStartupReplay)
            {
                return;
            }

            if (isBanner)
            {
                if (banner != null)
                {
                    banner.CloseBanner();
                }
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
            currentScriptName = relativeName ?? string.Empty;
            var relativeFsPath = relativeName.Replace('/', Path.DirectorySeparatorChar);
            StartCoroutine(SetTextData(Path.Combine(textDataPath, $"{relativeFsPath}.txt")));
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
            var expectedSession = scheduleSessionVersion;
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

        public void ApplyHotPreview(string scriptName, string rawContent, int targetLine)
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

            cliAutoStartPending = false;
            cliAutoEnablePending = false;
            cliStartLinePending = 0;
            cliStartTargetPending = null;
            scheduleSessionVersion++;

            isPlaying = false;
            isWaiting = false;
            waitTimer = 0f;
            waitSeconds = 0f;
            isWaitingL2dTimeline = false;
            isSelecting = false;
            isBanner = false;
            autoTimer = 0f;
            autoWaitVoice = true;
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;

            if (isAuto)
            {
                isAuto = false;
            }
            SyncAutoButtonUi(false);

            if (textArea != null)
            {
                if (isTyping)
                {
                    textArea.PlayAllText();
                }
                textArea.gameObject.SetActive(false);
            }
            isTyping = false;

            selectButton?.Initialize();
            if (label != null) label.gameObject.SetActive(false);
            if (banner != null)
            {
                banner.CloseBannerImmediate();
            }
            end?.Clear();
            subtitleOverlay?.Clear();
            dialogueLog?.Clear();
            if (IsDialogueLogOpen)
            {
                dialogueLog?.Close();
            }
            CloseTransientPanels();
            ResetUiVisibility();

            sprFactory?.SprCommand("s hideD all");
            sprFactory?.SprCommand("spr autolayout off");
            imageFactory?.ImageCommand("bg hideD");
            imageFactory?.ImageCommand("cover clear");
            bgSprFactory?.HideAllForHotPreview();
            screenEffectFactory?.Initialize();
            cameraController?.Initialize();
            screenFilterEffect?.Initialize();
            bgFxFactory?.Initialize();
            transitionController?.Initialize();
            videoFactory?.VideoCommand("video stop");
            soundFactory?.StopVoice();
            soundFactory?.SoundCommand("se stop");

            currentScriptName = scriptName ?? string.Empty;

            var normalizedContent = (rawContent ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var rawLines = normalizedContent.Split('\n');
            var processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
            textsData = processed.ExpandedLines ?? Array.Empty<string>();
            textsLength = textsData.Length;
            expandedToSourceLine = processed.ExpandedToSourceLine ?? Array.Empty<int>();

            if (processed.Diagnostics != null && processed.Diagnostics.Count > 0)
            {
                foreach (var diagnostic in processed.Diagnostics)
                {
                    if (string.IsNullOrEmpty(diagnostic)) continue;
                    Debug.LogWarning(diagnostic);
                }
            }

            var newLoadsStarted = PreLoadIncremental(textsData, processed.ImplicitPreloadCommands);

            if (textsLength == 0)
            {
                runLineNumber = 0;
                currentSourceLineNumber = targetLine > 0 ? targetLine : 0;
                return;
            }

            var clampedTargetLine = targetLine > 0 ? targetLine : 1;
            var jumpIdx = -1;
            for (var i = 0; i < textsLength; i++)
            {
                var srcLine = GetSourceLineNumber(i);
                if (srcLine >= clampedTargetLine)
                {
                    jumpIdx = i;
                    break;
                }
            }

            if (jumpIdx < 0)
            {
                jumpIdx = textsLength - 1;
            }

            jumpIdx = Mathf.Clamp(jumpIdx, 0, textsLength - 1);
            runLineNumber = jumpIdx;
            UpdateCurrentSourceLineNumber(jumpIdx, clampedTargetLine);

            hotPreviewCoroutine = StartCoroutine(
                ApplyHotPreviewCoroutine(scheduleSessionVersion, jumpIdx, clampedTargetLine, newLoadsStarted));
        }

        private IEnumerator ApplyHotPreviewCoroutine(
            int expectedSessionVersion,
            int jumpIdx,
            int fallbackLine,
            int newLoadsStarted)
        {
            if (newLoadsStarted > 0)
            {
                yield return WaitForPreloadedAssetsRoutine(expectedSessionVersion, 5.0f);
            }
            else
            {
                yield return null;
            }

            if (expectedSessionVersion != scheduleSessionVersion)
            {
                yield break;
            }

            hotPreviewCoroutine = null;

            if (textsData == null || textsLength == 0 || jumpIdx < 0 || jumpIdx >= textsLength)
            {
                yield break;
            }

            if (jumpIdx > 0)
            {
                ReplayStageStateBeforeLine(jumpIdx);
            }

            runLineNumber = jumpIdx;
            UpdateCurrentSourceLineNumber(jumpIdx, fallbackLine);
            ApplyDialogueDisplayMode();
            isPlaying = true;
            RunText(textsData[runLineNumber].Trim());
        }

        private void ReplayStageStateBeforeLine(int exclusiveEndIndex)
        {
            if (textsData == null || exclusiveEndIndex <= 0)
            {
                return;
            }

            // Persistent FX/filter commands are collected and replayed in source order after the main pass,
            // so `fx clear` / `filter clear` correctly cancel earlier `fx show` lines.
            var fxReplayCommands = new List<string>();
            string pendingL2dTalk = null;
            bgFxFactory?.Initialize();

            var limit = Math.Min(exclusiveEndIndex, textsData.Length);
            for (var i = 0; i < limit; i++)
            {
                var rawLine = textsData[i];
                if (string.IsNullOrWhiteSpace(rawLine))
                {
                    continue;
                }

                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (trimmed.StartsWith("=", StringComparison.Ordinal))
                {
                    pendingL2dTalk = null;
                    continue;
                }

                var tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                {
                    continue;
                }

                try
                {
                    var cmd = tokens[0].ToLowerInvariant();
                    switch (cmd)
                    {
                        case "bg":
                            ReplayBgCommand(trimmed, tokens);
                            break;

                        case "spinebg":
                            bgSprFactory?.SpineBgCommand(trimmed);
                            break;

                        case "cover":
                            ReplayCoverCommand(tokens);
                            break;

                        case "bgs":
                        case "l2d":
                        {
                            var l2dVerb = tokens.Length >= 2 ? tokens[1].ToLowerInvariant() : string.Empty;
                            if (l2dVerb == "talk")
                            {
                                pendingL2dTalk = trimmed;
                            }
                            else if (l2dVerb == "wait" || l2dVerb == "hide" || l2dVerb == "clear" ||
                                     l2dVerb == "idle" || l2dVerb == "show" || l2dVerb == "start" ||
                                     l2dVerb == "pat" || l2dVerb == "anim" || l2dVerb == "state" ||
                                     l2dVerb == "act")
                            {
                                pendingL2dTalk = null;
                            }
                            ReplayL2dCommand(trimmed, tokens);
                            break;
                        }

                        case "bgm":
                            ReplayBgmCommand(tokens);
                            break;

                        case "spr":
                            ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: true, isImplicitSCommand: false);
                            break;

                        case "s":
                            ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: false);
                            break;

                        case "text":
                            ReplayTextCommand(tokens);
                            break;

                        case "end":
                        case "changetxt":
                        case "wait":
                        case "jump":
                        case "txt":
                        case "t":
                        case "tc":
                        case "th":
                        case "st":
                        case "stm":
                        case "button":
                        case "buttons":
                        case "banner":
                        case "banner2":
                        case "nextepisode":
                            pendingL2dTalk = null;
                            break;

                        case "load":
                        case "char":
                        case "target":
                        case "auto":
                        case "label":
                        case "screen":
                        case "curtain":
                        case "speedline":
                        case "smoke":
                        case "dust":
                        case "snow":
                        case "rain":
                        case "se":
                        case "voice":
                        case "at":
                        case "delay":
                        case "cam":
                        case "camera":
                        case "transition":
                        case "trans":
                        case "video":
                        case "ui":
                            break;

                        case "fx":
                        case "bgfx":
                        case "filter":
                            // Collected in source order so `fx show wave` / `filter ...` and their
                            // later clears cancel each other exactly as they would during live playback.
                            fxReplayCommands.Add(trimmed);
                            break;

                        default:
                            if (tokens.Length >= 2)
                            {
                                ReplaySpriteCommand(trimmed, tokens, isOldSprSyntax: false, isImplicitSCommand: true);
                            }
                            break;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"{FormatSourceLinePrefix(i)}ReplayStageStateBeforeLine error for '{trimmed}': {e.Message}");
                }
            }

            ApplyDialogueDisplayMode();

            ReplayFxCommands(fxReplayCommands);

            if (!string.IsNullOrEmpty(pendingL2dTalk))
            {
                bgSprFactory?.BgSprCommand(pendingL2dTalk);
                voiceTriggeredInCurrentBeat = true;
            }
        }

        private void ReplayFxCommands(List<string> fxCommands)
        {
            if (fxCommands == null || fxCommands.Count == 0) return;

            // Any wave/tvnoise left over from an earlier live playback is cleared here; the replayed
            // fx show lines below re-assert exactly the state that was active before the target line.
            screenFilterEffect?.FilterCommand("filter clear 0");

            foreach (var raw in fxCommands)
            {
                var tokens = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 2) continue;

                var cmd = tokens[0].ToLowerInvariant();
                if (cmd == "filter")
                {
                    ReplayFilterCommand(tokens);
                    continue;
                }

                var action = tokens[1].ToLowerInvariant();
                if (action == "show" && tokens.Length >= 3)
                {
                    var key = tokens[2].Trim().ToLowerInvariant();
                    // One-shot presets are skipped on replay; only persistent FX state is rebuilt.
                    if (key == "waveshort" || key == "flash" || key == "flash_sound") continue;
                }

                bgFxFactory?.FxCommand(raw);

                if (action == "clear" || action == "reset" || (action == "hide" && tokens.Length < 3))
                {
                    // fx clear also drops the filter-bridged presets (wave/tvnoise); keep the filter in sync.
                    screenFilterEffect?.FilterCommand("filter clear 0");
                }
            }
        }

        private void ReplayBgCommand(string trimmed, string[] tokens)
        {
            if (tokens.Length < 2) return;
            var bgAction = tokens[1].ToLowerInvariant();
            if (bgAction == "spine")
            {
                bgSprFactory?.SpineBgCommand(trimmed);
                return;
            }

            if (bgAction == "set" || bgAction == "fade" || bgAction == "crossfade" || bgAction == "change")
            {
                if (tokens.Length >= 3)
                {
                    bgSprFactory?.HideActiveSpineBgs();
                    imageFactory?.ImageCommand($"bg change {tokens[2]}");
                    imageFactory?.ImageCommand("bg showD");
                }
            }
            else if (bgAction == "show" || bgAction == "showd")
            {
                bgSprFactory?.HideActiveSpineBgs();
                imageFactory?.ImageCommand("bg showD");
            }
            else if (bgAction == "hide" || bgAction == "hided")
            {
                bgSprFactory?.HideActiveSpineBgs();
                imageFactory?.ImageCommand("bg hideD");
            }
        }

        private void ReplayCoverCommand(string[] tokens)
        {
            if (tokens.Length < 2) return;
            var coverAction = tokens[1].ToLowerInvariant();
            switch (coverAction)
            {
                case "set":
                case "setd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand($"cover setD {tokens[2]}");
                    }
                    break;
                case "add":
                case "addd":
                case "show":
                case "showd":
                    if (tokens.Length >= 3)
                    {
                        imageFactory?.ImageCommand($"cover showD {string.Join(" ", tokens, 2, tokens.Length - 2)}");
                    }
                    else
                    {
                        imageFactory?.ImageCommand("cover showD");
                    }
                    break;
                case "hide":
                case "hided":
                    imageFactory?.ImageCommand(tokens.Length >= 3 ? $"cover hideD {tokens[2]}" : "cover hideD");
                    break;
                case "pos":
                case "move":
                    if (tokens.Length >= 4)
                    {
                        var args = tokens.Length >= 5 && !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                            ? $"{tokens[2]} {tokens[3]} {tokens[4]} 0"
                            : $"{tokens[2]} {tokens[3]} 0";
                        imageFactory?.ImageCommand($"cover pos {args}");
                    }
                    break;
                case "scale":
                    if (tokens.Length >= 3)
                    {
                        var args = tokens.Length >= 4 && !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                            ? $"{tokens[2]} {tokens[3]} 0"
                            : $"{tokens[2]} 0";
                        imageFactory?.ImageCommand($"cover scale {args}");
                    }
                    break;
                case "clear":
                    imageFactory?.ImageCommand("cover clear");
                    break;
            }
        }

        private void ReplayFilterCommand(string[] tokens)
        {
            if (tokens.Length < 2 || screenFilterEffect == null) return;
            var sub = tokens[1].ToLowerInvariant();
            if (sub == "flash" || sub == "waveshort") return;

            if (sub == "clear" || sub == "reset")
            {
                screenFilterEffect.FilterCommand("filter clear 0");
                return;
            }

            if (sub == "bg" || sub == "back")
            {
                if (tokens.Length < 3) return;
                var bgSub = tokens[2].ToLowerInvariant();
                if (bgSub == "clear" || bgSub == "reset")
                {
                    screenFilterEffect.FilterCommand("filter bg clear 0");
                    return;
                }
                if (bgSub == "tint")
                {
                    var colorTok = tokens.Length >= 4 ? tokens[3] : "red";
                    var intTok = tokens.Length >= 5 ? tokens[4] : "0.7";
                    screenFilterEffect.FilterCommand($"filter bg tint {colorTok} {intTok} 0");
                    return;
                }
                var bgVal = tokens.Length >= 4 ? tokens[3] : (bgSub == "red" ? "0.7" : "1");
                screenFilterEffect.FilterCommand($"filter bg {bgSub} {bgVal} 0");
                return;
            }

            if (sub == "tint")
            {
                var colorTok = tokens.Length >= 3 ? tokens[2] : "red";
                var intTok = tokens.Length >= 4 ? tokens[3] : "0.7";
                screenFilterEffect.FilterCommand($"filter tint {colorTok} {intTok} 0");
                return;
            }

            var val = tokens.Length >= 3 ? tokens[2] : (sub == "red" || sub == "wave" ? "0.7" : "1");
            screenFilterEffect.FilterCommand($"filter {sub} {val} 0");
        }

        private void ReplayL2dCommand(string trimmed, string[] tokens)
        {
            if (tokens.Length < 2) return;
            var l2dVerb = tokens[1].ToLowerInvariant();
            if (l2dVerb == "wait")
            {
                // Pre-target l2d wait implies the intro timeline already settled before the target line.
                bgSprFactory?.SkipActiveTimeline();
                return;
            }

            if (l2dVerb == "talk" || l2dVerb == "act")
            {
                return;
            }

            if (l2dVerb == "pat")
            {
                bgSprFactory?.BgSprCommand(trimmed);
                return;
            }

            if (l2dVerb == "show" || l2dVerb == "start")
            {
                bgSprFactory?.BgSprCommand(trimmed);
                if (bgSprFactory != null && bgSprFactory.HasActiveL2d())
                {
                    sprFactory?.SprCommand("s hideD all");
                }
                return;
            }

            if (l2dVerb == "hide" || l2dVerb == "clear" ||
                l2dVerb == "anim" || l2dVerb == "state" ||
                l2dVerb == "skin" || l2dVerb == "move" ||
                l2dVerb == "scale" || l2dVerb == "idle" ||
                l2dVerb == "bind" || l2dVerb == "unbind" ||
                l2dVerb == "autobgm")
            {
                bgSprFactory?.BgSprCommand(trimmed);
            }
        }

        private void ReplayBgmCommand(string[] tokens)
        {
            if (tokens.Length < 2 || soundFactory == null) return;
            var bgmAction = tokens[1].ToLowerInvariant();
            switch (bgmAction)
            {
                case "set":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand($"bgm set {tokens[2]}");
                        soundFactory.SoundCommand("bgm play");
                    }
                    break;

                case "play":
                    soundFactory.SoundCommand("bgm play");
                    break;

                case "stop":
                    soundFactory.SoundCommand("bgm stop");
                    break;

                case "loop":
                case "once":
                    soundFactory.SoundCommand(tokens.Length > 2
                        ? $"bgm {bgmAction} {string.Join(" ", tokens, 2, tokens.Length - 2)}"
                        : $"bgm {bgmAction}");
                    break;

                case "v":
                case "vol":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand($"bgm {bgmAction} {tokens[2]}");
                    }
                    break;

                case "fade":
                    if (tokens.Length >= 3)
                    {
                        soundFactory.SoundCommand($"bgm vol {tokens[2]}");
                    }
                    break;

                case "pause":
                    soundFactory.SoundCommand("bgm pause");
                    break;

                case "down":
                    soundFactory.SoundCommand("bgm vol 0");
                    break;

                default:
                    soundFactory.SoundCommand($"bgm set {tokens[1]}");
                    soundFactory.SoundCommand("bgm play");
                    break;
            }
        }

        private void ReplaySpriteCommand(string trimmed, string[] tokens, bool isOldSprSyntax, bool isImplicitSCommand)
        {
            if (sprFactory == null) return;

            if (isOldSprSyntax)
            {
                if (tokens.Length < 2) return;
                var v = tokens[1].ToLowerInvariant();
                if (v == "layout")
                {
                    sprFactory.SprCommand("spr layout 0");
                    return;
                }
                if (v == "autolayout")
                {
                    if (tokens.Length >= 3)
                    {
                        sprFactory.SprCommand(trimmed);
                    }
                    return;
                }
                if (tokens.Length < 3) return;
                ReplayNormalizedSpriteAction(tokens[2], v, tokens, 3);
                return;
            }

            if (!isImplicitSCommand)
            {
                if (tokens.Length < 2) return;
                var t1 = tokens[1].ToLowerInvariant();
                if (t1 == "layout")
                {
                    sprFactory.SprCommand("spr layout 0");
                    return;
                }
                if (t1 == "autolayout")
                {
                    if (tokens.Length >= 3)
                    {
                        sprFactory.SprCommand(trimmed);
                    }
                    return;
                }
                if ((t1 == "hide" || t1 == "hided") &&
                    tokens.Length >= 3 &&
                    tokens[2].Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    sprFactory.SprCommand("s hideD all");
                    return;
                }
                if (tokens.Length < 3) return;
                ReplayNormalizedSpriteAction(tokens[1], tokens[2].ToLowerInvariant(), tokens, 3);
                return;
            }

            if (tokens.Length < 2) return;
            ReplayNormalizedSpriteAction(tokens[0], tokens[1].ToLowerInvariant(), tokens, 2);
        }

        private void ReplayNormalizedSpriteAction(string id, string verb, string[] tokens, int argStart)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(verb)) return;

            switch (verb)
            {
                case "emo":
                case "emoinit":
                case "jump":
                case "hophop":
                case "greeting":
                case "stiff":
                case "shake":
                case "shakex":
                case "shakey":
                    break;

                case "show":
                case "showd":
                case "ar":
                case "al":
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"spr showD {id} {tokens[argStart]}"
                        : $"spr showD {id}");
                    break;

                case "hide":
                case "hided":
                case "dl":
                case "dr":
                case "falldownl":
                case "falldownr":
                    sprFactory.SprCommand($"spr hideD {id}");
                    break;

                case "move":
                case "movex":
                    if (tokens.Length > argStart)
                    {
                        sprFactory.SprCommand($"s {id} x {tokens[argStart]}");
                    }
                    break;

                case "movey":
                    if (tokens.Length > argStart)
                    {
                        sprFactory.SprCommand($"s {id} y {tokens[argStart]}");
                    }
                    break;

                case "close":
                case "closed":
                    // Jump replay: land instantly, never replay the 0.7s zoom animation.
                    sprFactory.SprCommand($"s {id} closeD");
                    break;

                case "back":
                case "backd":
                    sprFactory.SprCommand($"s {id} backD");
                    break;

                case "pos":
                case "slot":
                case "x":
                case "y":
                case "z":
                case "state":
                case "skin":
                case "hl":
                case "signal":
                case "comm":
                case "hologram":
                case "glitch":
                case "silhouette":
                case "black":
                case "whitesilhouette":
                case "white":
                    sprFactory.SprCommand(tokens.Length > argStart
                        ? $"s {id} {verb} {string.Join(" ", tokens, argStart, tokens.Length - argStart)}"
                        : $"s {id} {verb}");
                    break;
            }
        }

        private void ReplayTextCommand(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (tokens[1].Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                switch (tokens[2].ToLowerInvariant())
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
                }
            }
            else if (tokens[1].Equals("size", StringComparison.OrdinalIgnoreCase))
            {
                textArea?.TextCommand($"text size {tokens[2]}");
            }
        }

        private void ApplyDialogueDisplayMode()
        {
            var frameless = dialogueDisplayMode == DialogueDisplayMode.Frameless ||
                            (dialogueDisplayMode == DialogueDisplayMode.Auto &&
                             bgSprFactory != null &&
                             bgSprFactory.HasActiveL2d());
            textArea?.SetFramelessMode(frameless);
        }

        private void Initialize()
        {
            dialogueDisplayMode = DialogueDisplayMode.Auto;
            pendingSpeakerId = string.Empty;
            voiceTriggeredInCurrentBeat = false;
            textArea.gameObject.SetActive(false);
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
            loadedAssetSignatures.Clear();
            expandedToSourceLine = Array.Empty<int>();
            currentSourceLineNumber = 0;

            label.gameObject.SetActive(false);
            banner?.CloseBannerImmediate();
            ResetUiVisibility();

            autoTimer = 0;
            autoWaitVoice = true;
            runLineNumber = 0;
            isPlaying = false;
            isTyping = false;
            isSelecting = false;
            isBanner = false;
            isWaiting = false;
            waitTimer = 0f;
            isWaitingL2dTimeline = false;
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

        // ReSharper disable Unity.PerformanceAnalysis
        public void PreLoad(string text)
        {
            PreLoad(text, -1, false);
        }

        private static string BuildPreloadSignatureKey(string loadType, string assetId)
        {
            if (string.IsNullOrEmpty(loadType) || string.IsNullOrEmpty(assetId)) return null;
            switch (loadType)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    return $"spr:{assetId}";
                case "bg":
                    return $"bg:{assetId}";
                case "cover":
                    return $"cover:{assetId}";
                case "bgm":
                    return $"bgm:{assetId}";
                case "se":
                    return $"se:{assetId}";
                case "voice":
                    return $"voice:{assetId}";
                case "bgs":
                case "l2d":
                case "spinebg":
                    return $"bgspr:{assetId}";
                case "video":
                    return $"video:{assetId}";
                default:
                    return null;
            }
        }

        private IEnumerator WaitForPreloadedAssetsRoutine(int expectedSessionVersion, float maxWaitSec)
        {
            // Give newly spawned load coroutines at least 2 frames to start.
            yield return null;
            yield return null;

            var deadline = Time.realtimeSinceStartup + Mathf.Max(0.5f, maxWaitSec);
            while (Time.realtimeSinceStartup < deadline)
            {
                if (expectedSessionVersion != scheduleSessionVersion)
                {
                    yield break;
                }

                if (AreAllPreloadedAssetsReady())
                {
                    // One extra settle frame so instantiated Unity objects finish OnEnable/Start.
                    yield return null;
                    yield break;
                }

                yield return null;
            }
        }

        private bool AreAllPreloadedAssetsReady()
        {
            if (loadedAssetSignatures == null || loadedAssetSignatures.Count == 0)
            {
                return true;
            }

            foreach (var sigKey in loadedAssetSignatures.Keys)
            {
                if (string.IsNullOrEmpty(sigKey)) continue;
                var sep = sigKey.IndexOf(':');
                if (sep <= 0 || sep >= sigKey.Length - 1) continue;

                var typeKey = sigKey.Substring(0, sep);
                var assetId = sigKey.Substring(sep + 1);
                if (!IsPreloadAssetAlreadyLoaded(typeKey, assetId))
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsPreloadAssetAlreadyLoaded(string loadType, string assetId)
        {
            switch (loadType)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    return sprFactory != null && sprFactory.HasLoadedSpr(assetId);
                case "bg":
                    return imageFactory != null && imageFactory.HasLoadedBg(assetId);
                case "cover":
                    return imageFactory != null && imageFactory.HasLoadedCover(assetId);
                case "bgm":
                    return soundFactory != null && soundFactory.HasLoadedBgm(assetId);
                case "se":
                    return soundFactory != null && soundFactory.HasLoadedSe(assetId);
                case "voice":
                    return soundFactory != null && soundFactory.HasLoadedVoice(assetId);
                case "bgs":
                case "bgspr":
                case "l2d":
                case "spinebg":
                    return bgSprFactory != null && bgSprFactory.HasLoadedBgSpr(assetId);
                default:
                    return false;
            }
        }

        private bool PreLoad(string text, int expandedLineIndex, bool skipIfLoaded)
        {
            try
            {
                var textSplit = (text ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (textSplit.Length < 4) return false;

                var loadType = textSplit[1].ToLowerInvariant();
                var assetId = textSplit[2];
                var normalizedSignature = string.Join(" ", textSplit);
                var sigKey = BuildPreloadSignatureKey(loadType, assetId);

                if (skipIfLoaded &&
                    !string.IsNullOrEmpty(sigKey) &&
                    IsPreloadAssetAlreadyLoaded(loadType, assetId) &&
                    loadedAssetSignatures.TryGetValue(sigKey, out var existingSignature) &&
                    string.Equals(existingSignature, normalizedSignature, StringComparison.Ordinal))
                {
                    return false;
                }

                var startedAsyncLoad = false;
                switch (loadType)
                {
                    case "spr":
                    {
                        sprFactory.CreateSprGameObjectWithDef(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "sprc":
                    {
                        sprFactory.CreateSprGameObjectWithComm(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "custom":
                    {
                        var customImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCustomGameObjectWithDef(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], textSplit[5],
                            customImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "customc":
                    {
                        var customImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCustomGameObjectWithComm(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], textSplit[5],
                            customImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "char":
                    {
                        var charImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCharGameObjectWithDef(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], charImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "charc":
                    {
                        var charImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCharGameObjectWithComm(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], charImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bg":
                    {
                        imageFactory.LoadBackground(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "cover":
                    {
                        imageFactory.LoadCover(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bgm":
                    {
                        soundFactory.LoadBgm(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "se":
                    {
                        soundFactory.LoadSoundEffect(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "voice":
                    {
                        var voiceRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        soundFactory.LoadVoice(assetId, voiceRelPath);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bgs":
                    case "l2d":
                    {
                        var bgScale = 0f;
                        string bgAnim = null;
                        string boundBgm = null;
                        var positional = new List<string>(2);
                        for (var i = 4; i < textSplit.Length; i++)
                        {
                            var tok = textSplit[i];
                            if (tok.StartsWith("bgm=", StringComparison.OrdinalIgnoreCase))
                            {
                                boundBgm = tok.Substring(4);
                            }
                            else
                            {
                                positional.Add(tok);
                            }
                        }

                        if (positional.Count >= 1)
                        {
                            if (float.TryParse(positional[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale))
                            {
                                bgScale = parsedScale;
                                if (positional.Count >= 2)
                                {
                                    bgAnim = positional[1];
                                }
                            }
                            else
                            {
                                bgAnim = positional[0];
                            }
                        }

                        bgSprFactory.LoadBgSpr(assetId, textSplit[3], bgScale, bgAnim, boundBgm);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "spinebg":
                    {
                        var sbScale = 0f;
                        string sbAnim = null;
                        if (textSplit.Length >= 5)
                        {
                            if (float.TryParse(textSplit[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale))
                            {
                                sbScale = parsedScale;
                                if (textSplit.Length >= 6)
                                {
                                    sbAnim = textSplit[5];
                                }
                            }
                            else
                            {
                                sbAnim = textSplit[4];
                            }
                        }

                        bgSprFactory.LoadSpineBg(assetId, textSplit[3], sbScale, sbAnim);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "video":
                    {
                        var videoRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        videoFactory.LoadVideo(assetId, videoRelPath);
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(sigKey))
                {
                    loadedAssetSignatures[sigKey] = normalizedSignature;
                }

                return startedAsyncLoad;
            }
            catch (Exception e)
            {
                var prefix = FormatSourceLinePrefix(expandedLineIndex);
                debugConsole?.PrintLog($"{prefix}{e.Message}");
                if (!string.IsNullOrEmpty(prefix))
                {
                    Debug.LogError($"{prefix}PreLoad error for '{text}': {e}");
                }
                else
                {
                    Debug.LogException(e);
                }
                return false;
            }
        }

        private int PreLoadIncremental(string[] texts, List<string> implicitPreloadCommands)
        {
            targetList.Clear();
            return ScanTargetsAndPreload(texts, implicitPreloadCommands, skipIfLoaded: true, handleLoadEnd: false);
        }

        private void PreLoad(string[] texts, List<string> implicitPreloadCommands = null, int[] sourceLineMap = null)
        {
            Initialize();
            expandedToSourceLine = sourceLineMap ?? Array.Empty<int>();
            ScanTargetsAndPreload(texts, implicitPreloadCommands, skipIfLoaded: true, handleLoadEnd: true);
        }

        private int ScanTargetsAndPreload(
            string[] texts,
            List<string> implicitPreloadCommands,
            bool skipIfLoaded,
            bool handleLoadEnd)
        {
            var newLoadsStarted = 0;

            if (implicitPreloadCommands != null)
            {
                foreach (var cmd in implicitPreloadCommands)
                {
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        if (PreLoad(cmd.Trim(), -1, skipIfLoaded))
                        {
                            newLoadsStarted++;
                        }
                    }
                }
            }

            if (texts != null)
            {
                for (var lineIndex = 0; lineIndex < texts.Length; lineIndex++)
                {
                    var text = texts[lineIndex].Trim();
                    if (text.StartsWith("target ", StringComparison.OrdinalIgnoreCase) ||
                        text.StartsWith("target\t", StringComparison.OrdinalIgnoreCase))
                    {
                        var targetName = text.Substring(7).Trim();
                        if (string.IsNullOrEmpty(targetName))
                        {
                            var emptyMsg = $"{FormatSourceLinePrefix(lineIndex)}Empty target name.";
                            Debug.LogWarning(emptyMsg);
                            debugConsole?.PrintLog($"<color=yellow>{emptyMsg}</color>");
                        }
                        else
                        {
                            if (targetList.TryGetValue(targetName, out var existingLine))
                            {
                                var dupMsg = $"{FormatSourceLinePrefix(lineIndex)}Duplicate target '{targetName}' (overwriting line {existingLine} with {lineIndex}).";
                                Debug.LogWarning(dupMsg);
                                debugConsole?.PrintLog($"<color=yellow>{dupMsg}</color>");
                            }

                            targetList[targetName] = lineIndex;
                        }
                    }
                    else if (handleLoadEnd &&
                             (text.Equals("load end", StringComparison.OrdinalIgnoreCase) ||
                              text.StartsWith("load end ", StringComparison.OrdinalIgnoreCase) ||
                              text.StartsWith("load end\t", StringComparison.OrdinalIgnoreCase)))
                    {
                        runLineNumber = lineIndex;
                        isPlaying = false;
                        debugConsole.PrintLog($"PreLoad End at {runLineNumber}");
                    }
                    else if (text.StartsWith("load ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("load\t", StringComparison.OrdinalIgnoreCase))
                    {
                        if (PreLoad(text, lineIndex, skipIfLoaded))
                        {
                            newLoadsStarted++;
                        }
                    }
                }
            }

            foreach (var t in targetList)
            {
                debugConsole?.PrintLog($"Target: <color=lime>{t.Key}</color> Line: <color=lime>{t.Value}</color>");
            }

            return newLoadsStarted;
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

            string[] tt;
            switch (l[0].ToLowerInvariant())
            {
                    case "load":
                    case "char":
                    case "target":
                        break;

                    // End
                    case "end":
                        subtitleOverlay?.Clear();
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

                        isWaiting = true;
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
                                debugConsole.PrintLog("Auto WaitVoice: <color=lime>ON</color>");
                            }
                            else if (flag == "off" || flag == "false")
                            {
                                autoWaitVoice = false;
                                debugConsole.PrintLog("Auto WaitVoice: <color=lime>OFF</color>");
                            }
                        }
                        else if (autoTokens.Length >= 2)
                        {
                            var preset = autoTokens[1].ToLowerInvariant();
                            if (preset == "long")
                            {
                                autoSeconds = 3.0f;
                                debugConsole?.PrintLog($"Auto Seconds (long): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "default")
                            {
                                autoSeconds = 1.5f;
                                debugConsole?.PrintLog($"Auto Seconds (default): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "short")
                            {
                                autoSeconds = 0.75f;
                                debugConsole?.PrintLog($"Auto Seconds (short): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (preset == "veryshort" || preset == "very_short" || preset == "very-short")
                            {
                                autoSeconds = 0.375f;
                                debugConsole?.PrintLog($"Auto Seconds (veryshort): <color=lime>{autoSeconds} s</color>");
                            }
                            else if (float.TryParse(autoTokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAuto))
                            {
                                autoSeconds = parsedAuto;
                                debugConsole?.PrintLog($"Auto Seconds: <color=lime>{autoSeconds} s</color>");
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
                        subtitleOverlay?.Clear();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        isPlaying = false;
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "t":
                        subtitleOverlay?.Clear();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        isPlaying = false;
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "tc":
                        subtitleOverlay?.Clear();
                        pendingSpeakerId = string.Empty;
                        if (!TrySplitDialogueTokens(trimmed, out tt)) break;
                        OnEnterNewDialogueBeat();
                        ApplyDialogueDisplayMode();
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "th":
                        subtitleOverlay?.Clear();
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
                            ApplyDialogueDisplayMode();
                            textArea.SetText(tt[1], tt[3], tt[5]);
                        }
                        finally
                        {
                            pendingSpeakerId = string.Empty;
                        }
                        break;

                    case "st":
                        HandleSubtitleCommand(trimmed, centered: false);
                        break;

                    case "stm":
                        HandleSubtitleCommand(trimmed, centered: true);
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
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
                        isSelecting = selectButton != null && selectButton.SelectCommand(trimmed);
                        if (isSelecting && textArea != null)
                        {
                            if (isTyping)
                            {
                                textArea.PlayAllText();
                            }
                            if (textArea.gameObject.activeSelf)
                            {
                                textArea.gameObject.SetActive(false);
                            }
                        }
                        isPlaying = !isSelecting;
                        break;
                    case "buttons":
                    {
                        OnEnterNewDialogueBeat();
                        subtitleOverlay?.Clear();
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
                            if (textArea.gameObject.activeSelf)
                            {
                                textArea.gameObject.SetActive(false);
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
                                bgSprFactory?.HideActiveSpineBgs();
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
                        if (isEntryVerb && bgSprFactory != null && bgSprFactory.HasActiveL2d())
                        {
                            // Entering Memorial Lobby L2D clears standing sprites so they do not overlap the scene.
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
                        videoFactory.VideoCommand(trimmed);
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

        private void HandleDelayedCommand(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var trimmed = text.Trim();
            var i = 0;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var secStart = i;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            var secStr = trimmed.Substring(secStart, i - secStart);
            if (!float.TryParse(secStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var delaySeconds))
            {
                debugConsole?.PrintLog($"<color=yellow>Invalid delay seconds in command: {text}</color>");
                return;
            }

            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) return;

            var subCommand = trimmed.Substring(i).Trim();
            if (string.IsNullOrEmpty(subCommand)) return;

            if (delaySeconds <= 0f)
            {
                ParseTextIntoCommand(subCommand);
                return;
            }

            StartCoroutine(RunDelayedCommandCoroutine(delaySeconds, subCommand, scheduleSessionVersion, FormatCurrentSourceLinePrefix()));
        }

        private IEnumerator RunDelayedCommandCoroutine(float delaySeconds, string subCommand, int expectedSessionVersion, string sourceLinePrefix)
        {
            var elapsed = 0f;
            while (elapsed < delaySeconds)
            {
                if (expectedSessionVersion != scheduleSessionVersion) yield break;
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (expectedSessionVersion != scheduleSessionVersion) yield break;

            try
            {
                ParseTextIntoCommand(subCommand);
            }
            catch (Exception e)
            {
                debugConsole?.PrintLog($"{sourceLinePrefix}{e.Message}");
                if (!string.IsNullOrEmpty(sourceLinePrefix))
                {
                    Debug.LogError($"{sourceLinePrefix}Delayed command exception for '{subCommand}': {e}");
                }
                else
                {
                    Debug.LogException(e);
                }
            }
        }

        #region UI Visibility

        private void ResetUiVisibility()
        {
            uiMenuHidden = false;
            uiTextHidden = false;
            uiHotkeyHidden = false;
            uiTextWasActiveBeforeHide = false;
            uiTextWasActiveBeforeHotkey = false;
            uiLabelWasActiveBeforeHotkey = false;
            l2dAutoHidUi = false;

            if (menuGo != null)
            {
                menuGo.SetActive(true);
            }
        }

        public void UiCommand(string text)
        {
            var tokens = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var action = tokens[1].ToLowerInvariant();
            var scope = tokens.Length >= 3 ? tokens[2].ToLowerInvariant() : "all";

            switch (action)
            {
                case "hide":
                    l2dAutoHidUi = false;
                    ApplyUiHide(scope);
                    break;
                case "show":
                    l2dAutoHidUi = false;
                    ApplyUiShow(scope);
                    break;
                case "toggle":
                    ToggleUiVisibility();
                    break;
            }
        }

        public void SetL2dAutoHideUi(bool hide)
        {
            if (hide)
            {
                l2dAutoHidUi = true;
                ApplyUiHide("all");
            }
            else if (l2dAutoHidUi)
            {
                l2dAutoHidUi = false;
                uiTextWasActiveBeforeHide = false;
                ApplyUiShow("all");
            }
        }

        public void ToggleUiVisibility()
        {
            if (!uiHotkeyHidden)
            {
                uiHotkeyHidden = true;
                uiTextWasActiveBeforeHotkey = textArea != null && textArea.gameObject.activeSelf;
                uiLabelWasActiveBeforeHotkey = label != null && label.gameObject.activeSelf;

                if (menuGo != null) menuGo.SetActive(false);
                if (textArea != null) textArea.gameObject.SetActive(false);
                if (label != null) label.gameObject.SetActive(false);

                debugConsole?.PrintLog("UI Hidden (Press H to restore)");
            }
            else
            {
                uiHotkeyHidden = false;

                if (menuGo != null && !uiMenuHidden)
                {
                    menuGo.SetActive(true);
                }
                if (textArea != null && uiTextWasActiveBeforeHotkey && !uiTextHidden)
                {
                    textArea.gameObject.SetActive(true);
                }
                if (label != null && uiLabelWasActiveBeforeHotkey)
                {
                    label.gameObject.SetActive(true);
                }

                debugConsole?.PrintLog("UI Restored");
            }
        }

        private void ApplyUiHide(string scope)
        {
            if (scope == "all" || scope == "menu")
            {
                uiMenuHidden = true;
                if (menuGo != null) menuGo.SetActive(false);
            }

            if (scope == "all" || scope == "text")
            {
                if (textArea != null && textArea.gameObject.activeSelf)
                {
                    uiTextWasActiveBeforeHide = true;
                    textArea.gameObject.SetActive(false);
                }
                uiTextHidden = true;
            }

            if (scope == "all" && label != null)
            {
                label.gameObject.SetActive(false);
            }
        }

        private void ApplyUiShow(string scope)
        {
            if (scope == "all")
            {
                uiHotkeyHidden = false;
            }

            if (scope == "all" || scope == "menu")
            {
                uiMenuHidden = false;
                if (menuGo != null && !uiHotkeyHidden)
                {
                    menuGo.SetActive(true);
                }
            }

            if (scope == "all" || scope == "text")
            {
                uiTextHidden = false;
                if (textArea != null && uiTextWasActiveBeforeHide && !uiHotkeyHidden)
                {
                    textArea.gameObject.SetActive(true);
                    uiTextWasActiveBeforeHide = false;
                }
            }
        }

        #endregion

        private struct SubtitleNumericToken
        {
            public float FloatVal;
            public int IntVal;
            public bool IsInt;
            public bool HasSignOrDecimal;
            public bool AppearedAfterMode;
        }

        private void HandleSubtitleCommand(string text, bool centered)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var i = 0;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return;

            var remainder = text.Substring(i).Trim();
            if (remainder.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                subtitleOverlay?.Clear();
                return;
            }

            var remTokens = remainder.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (remTokens.Length >= 1 && remTokens[0].Equals("fadeout", StringComparison.OrdinalIgnoreCase))
            {
                var dur = 2.0f;
                if (remTokens.Length >= 2 &&
                    float.TryParse(remTokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDur))
                {
                    dur = parsedDur;
                }

                subtitleOverlay?.FadeOut(dur);
                return;
            }

            var backtickIdx = text.IndexOf('`', i);
            OnEnterNewDialogueBeat();
            var doubleQuoteIdx = text.IndexOf('"', i);
            var openIdx = -1;
            var quoteChar = '\0';

            if (backtickIdx >= 0 && (doubleQuoteIdx < 0 || backtickIdx < doubleQuoteIdx))
            {
                openIdx = backtickIdx;
                quoteChar = '`';
            }
            else if (doubleQuoteIdx >= 0)
            {
                openIdx = doubleQuoteIdx;
                quoteChar = '"';
            }

            if (openIdx < 0)
            {
                return;
            }

            string content;
            if (quoteChar == '`')
            {
                var closeIdx = text.IndexOf('`', openIdx + 1);
                content = closeIdx >= 0
                    ? text.Substring(openIdx + 1, closeIdx - openIdx - 1)
                    : text.Substring(openIdx + 1);
            }
            else
            {
                var sb = new StringBuilder();
                for (var p = openIdx + 1; p < text.Length; p++)
                {
                    if (text[p] == '\\' && p + 1 < text.Length && (text[p + 1] == '"' || text[p + 1] == '\\'))
                    {
                        sb.Append(text[++p]);
                        continue;
                    }
                    if (text[p] == '"') break;
                    sb.Append(text[p]);
                }
                content = sb.ToString();
            }

            var headerPart = text.Substring(i, openIdx - i).Trim();
            var headerTokens = string.IsNullOrEmpty(headerPart)
                ? Array.Empty<string>()
                : headerPart.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            var x = 0f;
            var y = 0f;
            var mode = "instant";
            var fontSize = 46;
            var hasExplicitX = false;
            var hasExplicitY = false;
            var hasExplicitSize = false;
            var sawMode = false;
            var numericTokens = new List<SubtitleNumericToken>();

            foreach (var rawTok in headerTokens)
            {
                var eqIdx = rawTok.IndexOf('=');
                if (eqIdx > 0 && eqIdx < rawTok.Length - 1)
                {
                    var key = rawTok.Substring(0, eqIdx).Trim().ToLowerInvariant();
                    var val = rawTok.Substring(eqIdx + 1).Trim();
                    if (!centered && key == "x" && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedX))
                    {
                        x = parsedX;
                        hasExplicitX = true;
                        continue;
                    }
                    if (key == "y" && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedY))
                    {
                        y = parsedY;
                        hasExplicitY = true;
                        continue;
                    }
                    if (key == "size" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize) && parsedSize > 0)
                    {
                        fontSize = parsedSize;
                        hasExplicitSize = true;
                        continue;
                    }
                    if (key == "mode")
                    {
                        var lowerMode = val.ToLowerInvariant();
                        if (lowerMode == "instant" || lowerMode == "serial" || lowerMode == "smooth")
                        {
                            mode = lowerMode;
                            sawMode = true;
                            continue;
                        }
                    }
                }

                var lowerTok = rawTok.ToLowerInvariant();
                if (lowerTok == "instant" || lowerTok == "serial" || lowerTok == "smooth")
                {
                    mode = lowerTok;
                    sawMode = true;
                    continue;
                }

                if (float.TryParse(rawTok, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatVal))
                {
                    var isInt = int.TryParse(rawTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal);
                    var hasSignOrDecimal = rawTok[0] == '+' || rawTok[0] == '-' || rawTok.IndexOf('.') >= 0;
                    numericTokens.Add(new SubtitleNumericToken
                    {
                        FloatVal = floatVal,
                        IntVal = intVal,
                        IsInt = isInt,
                        HasSignOrDecimal = hasSignOrDecimal,
                        AppearedAfterMode = sawMode
                    });
                }
            }

            if (!centered)
            {
                var numIdx = 0;
                if (!hasExplicitX && numIdx < numericTokens.Count)
                {
                    x = numericTokens[numIdx++].FloatVal;
                }
                if (!hasExplicitY && numIdx < numericTokens.Count)
                {
                    y = numericTokens[numIdx++].FloatVal;
                }
                if (!hasExplicitSize && numIdx < numericTokens.Count)
                {
                    var sizeTok = numericTokens[numIdx];
                    var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                    if (candidateSize > 0)
                    {
                        fontSize = candidateSize;
                    }
                }
            }
            else
            {
                x = 0f;
                if (!hasExplicitY && !hasExplicitSize)
                {
                    if (numericTokens.Count >= 2)
                    {
                        y = numericTokens[0].FloatVal;
                        var sizeTok = numericTokens[1];
                        var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                        if (candidateSize > 0)
                        {
                            fontSize = candidateSize;
                        }
                    }
                    else if (numericTokens.Count == 1)
                    {
                        var tok = numericTokens[0];
                        var isSizeToken = tok.AppearedAfterMode &&
                                          !tok.HasSignOrDecimal &&
                                          tok.IsInt &&
                                          tok.IntVal >= 12 &&
                                          tok.IntVal <= 120;
                        if (isSizeToken)
                        {
                            fontSize = tok.IntVal;
                        }
                        else
                        {
                            y = tok.FloatVal;
                        }
                    }
                }
                else if (!hasExplicitY && numericTokens.Count >= 1)
                {
                    y = numericTokens[0].FloatVal;
                }
                else if (!hasExplicitSize && numericTokens.Count >= 1)
                {
                    var sizeTok = numericTokens[0];
                    var candidateSize = sizeTok.IsInt ? sizeTok.IntVal : Mathf.RoundToInt(sizeTok.FloatVal);
                    if (candidateSize > 0)
                    {
                        fontSize = candidateSize;
                    }
                }
            }

            if (textArea != null)
            {
                if (isTyping)
                {
                    textArea.PlayAllText();
                }
                if (textArea.gameObject.activeSelf)
                {
                    textArea.gameObject.SetActive(false);
                }
            }

            subtitleOverlay?.ShowSubtitle(x, y, centered, mode, fontSize, content);
            dialogueLog?.AddDialogue(string.Empty, string.Empty, content);
            isPlaying = false;
        }
    }
}
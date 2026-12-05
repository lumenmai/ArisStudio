using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private float autoSeconds = 2.3f;
        private bool autoWaitVoice = true;

        private bool isWaiting;
        private float waitTimer;
        private float waitSeconds;
        private bool isWaitingL2dTimeline;
        private int scheduleSessionVersion;
        private bool cliAutoStartPending;
        private bool cliAutoEnablePending;
        private Coroutine cliAutoStartCoroutine;
        private string lastCliScriptUri;
        private string lastCliScriptDisplayName;

        private string localDataRootPath;
        private string textDataPath;
        private string[] textsData;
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
                screenFilterEffect.Configure(debugConsole);
            }

            videoFactory = GetComponent<VideoFactory>() ?? gameObject.AddComponent<VideoFactory>();
            videoFactory.Configure(debugConsole);

            bgFxFactory = GetComponent<BgFxFactory>() ?? gameObject.AddComponent<BgFxFactory>();
            bgFxFactory.Configure(debugConsole);

            transitionController = GetComponent<TransitionController>() ?? gameObject.AddComponent<TransitionController>();
            transitionController.Configure(debugConsole);

            end = GetComponent<End>();
            end?.Configure(soundFactory);
            menuGo = GameObject.Find("FrontSide/Menu") ?? GameObject.Find("Menu");

            SetLocalDataPath();
            ApplyCommandLineArguments();
        }

        private void Update()
        {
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

            if (isTyping)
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

            if (isBanner)
            {
                banner.CloseBanner();
                isBanner = false;
                return;
            }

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

            isPlaying = true;
            // debugConsole.PrintLog("Play Once");
        }

        public void SetTyping(bool b)
        {
            isTyping = b;
        }

        public void SetSelect(string tName)
        {
            runLineNumber = targetList[tName];
            isSelecting = false;
            isPlaying = true;
            debugConsole.PrintLog($"Select: <color=lime>{tName}</color>");
        }

        # endregion

        // ReSharper disable Unity.PerformanceAnalysis
        public void RunText(string text)
        {
            try
            {
                ParseTextIntoCommand(text);
            }
            catch (Exception e)
            {
                debugConsole.PrintLog(e.Message);
                Debug.LogException(e);
            }
            finally
            {
                runLineNumber++;
            }
        }

        public void LoadTextData()
        {
            var inputText = loadTxtInputField != null ? loadTxtInputField.text : string.Empty;
            if (!string.IsNullOrEmpty(lastCliScriptUri) &&
                string.Equals(inputText, lastCliScriptDisplayName, StringComparison.Ordinal))
            {
                StartCoroutine(SetTextData(lastCliScriptUri));
                return;
            }

            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;
            StartCoroutine(SetTextData(Path.Combine(textDataPath, $"{inputText}.txt")));
        }

        private void LoadTextData(string txtName)
        {
            lastCliScriptUri = null;
            lastCliScriptDisplayName = null;
            StartCoroutine(SetTextData(Path.Combine(textDataPath, $"{txtName}.txt")));
        }

        private void SyncAutoButtonUi(bool enabled)
        {
            var shortcut = FindObjectOfType<OtherShortcut>();
            if (shortcut == null) return;
            if (shortcut.autoButtonDefault != null) shortcut.autoButtonDefault.SetActive(!enabled);
            if (shortcut.autoButtonSelect != null) shortcut.autoButtonSelect.SetActive(enabled);
        }

        private void ApplyCommandLineArguments()
        {
            var args = Environment.GetCommandLineArgs();
            if (args == null || args.Length <= 1) return;

            var enableAuto = false;
            string scriptArg = null;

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
                return;
            }

            var cleaned = scriptArg.Trim().Trim('"');
            if (string.IsNullOrEmpty(cleaned))
            {
                cliAutoEnablePending = false;
                return;
            }

            cliAutoStartPending = true;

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
                if (loadTxtInputField != null)
                {
                    loadTxtInputField.text = displayName;
                }
                StartCoroutine(SetTextData(uri));
                return;
            }

            if (!Path.IsPathRooted(cleaned) && !string.IsNullOrEmpty(textDataPath))
            {
                var combinedPath = Path.Combine(textDataPath, cleaned);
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
                    StartCoroutine(SetTextData(uri));
                    return;
                }
            }

            if (loadTxtInputField != null)
            {
                loadTxtInputField.text = scriptName;
            }
            LoadTextData(scriptName);
        }

        private IEnumerator SetTextData(string textPath)
        {
            using (var www = UnityWebRequest.Get(textPath))
            {
                yield return www.SendWebRequest();
                if (www.result != UnityWebRequest.Result.Success)
                {
                    cliAutoStartPending = false;
                    cliAutoEnablePending = false;
                    debugConsole?.PrintLog($"<color=red>Load Text Data Failed: {textPath} ({www.error})</color>");
                    yield break;
                }

                var rawLines = (www.downloadHandler.text ?? string.Empty).Split('\n');
                var processed = ScriptPreprocessor.Process(rawLines, localDataRootPath);
                textsData = processed.ExpandedLines;
                textsLength = textsData.Length;
                PreLoad(textsData, processed.ImplicitPreloadCommands);

                debugConsole.PrintLog($"Load Text Data: <color=lime>{textPath}</color>");

                if (cliAutoStartPending)
                {
                    var enableAuto = cliAutoEnablePending;
                    cliAutoStartPending = false;
                    cliAutoEnablePending = false;
                    cliAutoStartCoroutine = StartCoroutine(
                        StartCliPlaybackRoutine(enableAuto, scheduleSessionVersion, runLineNumber));
                }
            }
        }

        private IEnumerator StartCliPlaybackRoutine(bool enableAuto, int expectedSessionVersion, int expectedStartLine)
        {
            // Close DebugConsole and Settings panel so CLI-launched stories start directly in player view.
            if (debugConsole != null && debugConsole.gameObject.activeSelf)
            {
                debugConsole.gameObject.SetActive(false);
            }

            var shortcut = FindObjectOfType<OtherShortcut>();
            if (shortcut != null)
            {
                if (shortcut.settingArea != null && shortcut.settingArea.activeSelf)
                {
                    shortcut.settingArea.SetActive(false);
                }

                if (enableAuto)
                {
                    if (shortcut.autoButtonDefault != null) shortcut.autoButtonDefault.SetActive(false);
                    if (shortcut.autoButtonSelect != null) shortcut.autoButtonSelect.SetActive(true);
                }
            }
            else
            {
                var settingMenu = FindObjectOfType<SettingMenu>();
                if (settingMenu != null && settingMenu.settingArea != null && settingMenu.settingArea.activeSelf)
                {
                    settingMenu.settingArea.SetActive(false);
                }
            }

            // Allow local async UnityWebRequest preloads (BG/Cover/BGM/SE/Voice) to settle before line 0 runs.
            yield return new WaitForSeconds(0.8f);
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
                isPlaying = true;
            }
        }

        private void Initialize()
        {
            textArea.gameObject.SetActive(false);
            sprFactory.Initialize();
            imageFactory.Initialize();
            soundFactory.Initialize();
            screenEffectFactory.Initialize();
            bgSprFactory?.Initialize();
            cameraController?.Initialize();
            screenFilterEffect?.Initialize();
            videoFactory?.Initialize();
            bgFxFactory?.Initialize();
            transitionController?.Initialize();
            end.Clear();
            selectButton.Initialize();

            targetList.Clear();

            label.gameObject.SetActive(false);
            banner.CloseBanner();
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

            scheduleSessionVersion++;

            debugConsole.PrintLog("\n<color=orange>Initialize</color>");
        }

        // ReSharper disable Unity.PerformanceAnalysis
        public void PreLoad(string text)
        {
            try
            {
                var textSplit = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (textSplit.Length < 4) return;
                switch (textSplit[1])
                {
                    case "spr":
                    {
                        sprFactory.CreateSprGameObjectWithDef(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "sprC":
                    {
                        sprFactory.CreateSprGameObjectWithComm(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "custom":
                    {
                        var customImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCustomGameObjectWithDef(textSplit[2], float.Parse(textSplit[3]), textSplit[4], textSplit[5],
                            customImgList);
                        break;
                    }
                    case "customC":
                    {
                        var customImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCustomGameObjectWithComm(textSplit[2], float.Parse(textSplit[3]), textSplit[4], textSplit[5],
                            customImgList);
                        break;
                    }
                    case "char":
                    {
                        var charImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCharGameObjectWithDef(textSplit[2], float.Parse(textSplit[3]), textSplit[4], charImgList);
                        break;
                    }
                    case "charC":
                    {
                        var charImgList = text.Split('[')[1].Split(']')[0].Split(',');
                        sprFactory.CreateCharGameObjectWithComm(textSplit[2], float.Parse(textSplit[3]), textSplit[4], charImgList);
                        break;
                    }
                    case "bg":
                    {
                        imageFactory.LoadBackground(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "cover":
                    {
                        imageFactory.LoadCover(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "bgm":
                    {
                        soundFactory.LoadBgm(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "se":
                    {
                        soundFactory.LoadSoundEffect(textSplit[2], textSplit[3]);
                        break;
                    }
                    case "voice":
                    {
                        var voiceRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        soundFactory.LoadVoice(textSplit[2], voiceRelPath);
                        break;
                    }
                    case "bgS":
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

                        bgSprFactory.LoadBgSpr(textSplit[2], textSplit[3], bgScale, bgAnim, boundBgm);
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

                        bgSprFactory.LoadSpineBg(textSplit[2], textSplit[3], sbScale, sbAnim);
                        break;
                    }
                    case "video":
                    {
                        var videoRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        videoFactory.LoadVideo(textSplit[2], videoRelPath);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                debugConsole.PrintLog(e.Message);
                Debug.LogException(e);
            }
        }

        private void PreLoad(string[] texts, List<string> implicitPreloadCommands = null)
        {
            Initialize();

            if (implicitPreloadCommands != null)
            {
                foreach (var cmd in implicitPreloadCommands)
                {
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        PreLoad(cmd.Trim());
                    }
                }
            }

            for (var lineIndex = 0; lineIndex < texts.Length; lineIndex++)
            {
                var text = texts[lineIndex].Trim();
                if (text.StartsWith("target"))
                {
                    targetList.Add(text.Replace("target ", ""), lineIndex);
                }
                else if (text.StartsWith("load end"))
                {
                    runLineNumber = lineIndex;
                    isPlaying = false;
                    debugConsole.PrintLog($"PreLoad End at {runLineNumber}");
                }
                else if (text.StartsWith("load"))
                {
                    PreLoad(text);
                }
            }

            foreach (var t in targetList)
            {
                debugConsole.PrintLog($"Target: <color=lime>{t.Key}</color> Line: <color=lime>{t.Value}</color>");
            }
        }

        private void ParseTextIntoCommand(string text)
        {
            if (text.StartsWith("="))
            {
                isPlaying = false;
            }
            else if (text != string.Empty || text.StartsWith("//"))
            {
                var l = text.Split(' ');
                string[] tt;
                switch (l[0])
                {
                    case "load":
                    case "char":
                        break;

                    // End
                    case "end":
                        end.EndCommand(text);
                        isPlaying = false;
                        break;

                    case "ChangeTxt":
                        isPlaying = false;
                        autoTimer = 0;
                        LoadTextData(l[1]);
                        break;

                    case "wait":
                        waitSeconds = float.Parse(l[1]);
                        isWaiting = true;
                        debugConsole.PrintLog($"Wait: <color=lime>{waitSeconds} s</color>");
                        break;

                    case "auto":
                    {
                        var autoTokens = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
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
                        else if (autoTokens.Length >= 2 &&
                            float.TryParse(autoTokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAuto))
                        {
                            autoSeconds = parsedAuto;
                            debugConsole.PrintLog($"Auto Seconds: <color=lime>{autoSeconds} s</color>");
                        }
                        break;
                    }

                    case "jump":
                        runLineNumber = targetList[l[1]];
                        debugConsole.PrintLog($"Jump: <color=lime>{l[1]}</color>");
                        break;


                    // Text
                    case "txt":
                        isPlaying = false;
                        tt = text.Split('`');
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "t":
                        isPlaying = false;
                        tt = text.Split('`');
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "tc":
                        tt = text.Split('`');
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "th":
                        sprFactory.TextWithHl(l[1]);
                        isPlaying = false;
                        tt = text.Split('`');
                        textArea.SetText(tt[1], tt[3], tt[5]);
                        break;

                    case "text":
                        textArea.TextCommand(text);
                        break;

                    // Button
                    case "button":
                        isPlaying = false;
                        isSelecting = true;
                        selectButton.SelectCommand(text);
                        break;
                    case "buttonS":
                        isPlaying = false;
                        isSelecting = true;
                        selectButton.SelectCommandWithSelect(int.Parse(l[1]), text);
                        break;

                    // Label
                    case "label":
                        label.SetLabelText(text);
                        break;
                    // Banner
                    case "banner":
                        banner.SetBanner1Text(text);
                        isPlaying = false;
                        isBanner = true;
                        break;
                    case "banner2":
                        banner.SetBanner2Text(text);
                        isPlaying = false;
                        isBanner = true;
                        break;

                    // ScreenEffect
                    case "screen":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "curtain":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "speedline":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "smoke":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "dust":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "snow":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;
                    case "rain":
                        screenEffectFactory.ScreenEffectCommand(text);
                        break;

                    // Spr
                    case "spr":
                        sprFactory.SprCommand(text);
                        break;
                    case "s":
                        sprFactory.SprCommand(text);
                        break;

                    // Image
                    case "bg":
                    {
                        var bgTokens = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (bgTokens.Length >= 2)
                        {
                            var bgAction = bgTokens[1];
                            if (bgAction.Equals("spine", StringComparison.OrdinalIgnoreCase))
                            {
                                bgSprFactory?.SpineBgCommand(text);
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

                        imageFactory.ImageCommand(text);
                        break;
                    }
                    case "spinebg":
                        bgSprFactory?.SpineBgCommand(text);
                        break;
                    case "cover":
                        imageFactory.ImageCommand(text);
                        break;

                    // Sound
                    case "bgm":
                        soundFactory.SoundCommand(text);
                        break;
                    case "se":
                        soundFactory.SoundCommand(text);
                        break;
                    case "voice":
                        soundFactory.SoundCommand(text);
                        break;

                    // BgSpr / L2D
                    case "bgS":
                    case "l2d":
                    {
                        var l2dTokens = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (l2dTokens.Length >= 2 && l2dTokens[1].Equals("wait", StringComparison.OrdinalIgnoreCase))
                        {
                            isWaitingL2dTimeline = bgSprFactory != null && bgSprFactory.IsAnyTimelinePlaying();
                            if (isWaitingL2dTimeline)
                            {
                                isPlaying = false;
                            }
                            break;
                        }
                        bgSprFactory.BgSprCommand(text);
                        break;
                    }

                    // Non-blocking delayed cue
                    case "at":
                    case "delay":
                        HandleDelayedCommand(text);
                        break;

                    // Camera
                    case "cam":
                    case "camera":
                        cameraController.CameraCommand(text);
                        break;

                    // ScreenFilter
                    case "filter":
                        screenFilterEffect?.FilterCommand(text);
                        break;

                    // BgFx
                    case "fx":
                    case "bgfx":
                        bgFxFactory?.FxCommand(text);
                        break;

                    // Transition
                    case "transition":
                    case "trans":
                        transitionController?.TransitionCommand(text);
                        break;

                    // Video
                    case "video":
                        videoFactory.VideoCommand(text);
                        break;

                    // UI Visibility
                    case "ui":
                        UiCommand(text);
                        break;

                    default:
                        sprFactory.SprCommand($"s {text}");
                        break;
                }
            }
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

            StartCoroutine(RunDelayedCommandCoroutine(delaySeconds, subCommand, scheduleSessionVersion));
        }

        private IEnumerator RunDelayedCommandCoroutine(float delaySeconds, string subCommand, int expectedSessionVersion)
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
                debugConsole?.PrintLog(e.Message);
                Debug.LogException(e);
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
                if (textArea != null && uiTextWasActiveBeforeHotkey)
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
    }
}
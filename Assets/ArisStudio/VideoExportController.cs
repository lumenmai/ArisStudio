using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace ArisStudio
{
    [Serializable]
    public class VideoExportConfig
    {
        public string scriptPath;
        public string outputPath;
        public string statusPath;
        public string ffmpegPath;
        public int width = 1920;
        public int height = 1080;
        public int fps = 60;
        public int crf = 18;
        public string preset = "medium";
        public string videoCodec = "h264";
        public int audioBitrateKbps = 192;
        public float autoSeconds = 1.5f;
        public float choiceDelaySeconds = 2.0f;
        public int[] choices;
        public int[] choiceLines;
        public int[] choiceOptions;
        public float tailSeconds = 4.3f;
        public int startLine;
        public bool hideUiMenu = false;
        public int maxDurationSeconds = 1800;
    }

    [Serializable]
    public class VideoExportStatus
    {
        public string phase;
        public int frame;
        public double virtualSeconds;
        public int currentLine;
        public int totalLines;
        public double progress;
        public double renderFps;
        public string message;
        public string outputPath;
        public string error;
    }

    /// <summary>
    /// Offscreen fixed-framerate MP4 exporter driven by --export-config <json>.
    /// Renders Main Camera (including BackSide & FrontSide ScreenSpaceCamera Canvases)
    /// into an offscreen RenderTexture at target resolution, streams RGBA frames to FFmpeg,
    /// mixes virtual-time audio via OfflineAudioMixer, and muxes the final MP4.
    /// </summary>
    public class VideoExportController : MonoBehaviour
    {
        private static VideoExportController frameClock;
        public static bool HasFrameClock => frameClock != null;
        public static int ExportFrameRate => frameClock == null ? 0 : frameClock.config.fps;
        public static int FrameNumber => frameClock == null ? 0 : frameClock.frameCount;
        public static double FrameTime => frameClock == null ? 0 : (double)frameClock.frameCount / frameClock.config.fps;
        public static float ScenarioRenderDelta => frameClock == null
            ? Time.unscaledDeltaTime
            : frameClock.mainControl != null && (frameClock.mainControl.IsPreparingScenarioVideo || frameClock.mainControl.IsScenarioStartupPending)
                ? 0f
                : 1f / frameClock.config.fps;

        public static bool IsActive { get; private set; }

        private const float MinPreloadSettleSeconds = 0.2f;
        private const float MaxPreloadWaitSeconds = 15f;
        private const float FallbackPreloadWaitSeconds = 1.5f;

        private static bool preloadProbeResolved;
        private static PropertyInfo preloadReadyProperty;
        private static MethodInfo preloadReadyMethod;

        private MainControl mainControl;
        private VideoExportConfig config;
        private RenderTexture captureRT;
        private RenderTexture resolveRT;
        private Texture2D readbackTex;
        private ImageFactory cachedImageFactory;
        private Canvas[] cachedExportCanvases;
        private CanvasScaler[] cachedExportScalers;

        private Process ffmpegVideoProc;
        private Stream ffmpegVideoStdin;
        private StringBuilder ffmpegVideoStderr;
        private BlockingCollection<byte[]> frameQueue;
        private ConcurrentBag<byte[]> bufferPool;
        private Thread writerThread;
        private volatile string writerError;

        private string tempDir;
        private string tempVideoPath;
        private string tempWavPath;

        private int frameCount;
        private int choiceEncounterIndex;
        private int rootScriptVersion;
        private MainControl.ScenarioLineToken timedChoice;
        private readonly Dictionary<int, int> choiceBySourceLine = new Dictionary<int, int>();
        private int choiceReadyFrame;
        private int tailStartFrame;
        private float effectiveTailSeconds;
        private bool enteringTail;
        private bool finished;
        private Stopwatch wallClock;
        private long lastStatusWriteMs;

        public void BeginExport(MainControl control, string configPath)
        {
            mainControl = control;
            IsActive = true;

            try
            {
                if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
                {
                    FailAndQuit($"导出配置文件不存在：{configPath}");
                    return;
                }

                var rawJson = File.ReadAllText(configPath, Encoding.UTF8);
                config = JsonUtility.FromJson<VideoExportConfig>(rawJson);
                if (config == null)
                {
                    FailAndQuit("无法解析导出配置 JSON。");
                    return;
                }

                config.width = Mathf.Clamp(config.width > 0 ? config.width : 1920, 640, 3840) & ~1;
                config.height = Mathf.Clamp(config.height > 0 ? config.height : 1080, 360, 2160) & ~1;
                config.fps = Mathf.Clamp(config.fps > 0 ? config.fps : 60, 15, 240);
                config.crf = Mathf.Clamp(config.crf > 0 ? config.crf : 18, 10, 35);
                config.preset = SafePathResolver.NormalizeFfmpegPreset(config.preset, "medium");
                var normalizedCodec = (config.videoCodec ?? string.Empty).Trim().ToLowerInvariant();
                config.videoCodec = (normalizedCodec == "h265" || normalizedCodec == "hevc" || normalizedCodec == "libx265")
                    ? "h265"
                    : "h264";
                config.audioBitrateKbps = Mathf.Clamp(config.audioBitrateKbps > 0 ? config.audioBitrateKbps : 192, 64, 320);
                config.autoSeconds = Mathf.Clamp(config.autoSeconds > 0f ? config.autoSeconds : 1.5f, 0.2f, 15f);
                config.choiceDelaySeconds = Mathf.Clamp(config.choiceDelaySeconds > 0f ? config.choiceDelaySeconds : 2.0f, 0.2f, 10f);
                config.tailSeconds = Mathf.Clamp(config.tailSeconds >= 0f ? config.tailSeconds : 4.3f, 0f, 15f);
                config.maxDurationSeconds = Mathf.Clamp(config.maxDurationSeconds > 0 ? config.maxDurationSeconds : 1800, 30, 7200);

                choiceBySourceLine.Clear();
                if (config.choiceLines != null && config.choiceOptions != null)
                {
                    var count = Math.Min(config.choiceLines.Length, config.choiceOptions.Length);
                    for (var i = 0; i < count; i++)
                    {
                        if (config.choiceLines[i] > 0 && config.choiceOptions[i] > 0)
                        {
                            choiceBySourceLine[config.choiceLines[i]] = config.choiceOptions[i];
                        }
                    }
                }

                Application.runInBackground = true;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                AudioListener.volume = 0f;
                Cursor.visible = false;

                WriteStatus("loading", 0.02, "正在加载剧本与本地素材...");
                StartCoroutine(ExportRoutine());
            }
            catch (Exception ex)
            {
                FailAndQuit($"初始化视频导出失败：{ex.Message}");
            }
        }

        private IEnumerator ExportRoutine()
        {
            if (mainControl == null)
            {
                FailAndQuit("MainControl 未就绪。");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(config.scriptPath) || !File.Exists(config.scriptPath))
            {
                FailAndQuit($"剧本文件不存在：{config.scriptPath}");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(config.ffmpegPath) || !File.Exists(config.ffmpegPath))
            {
                FailAndQuit($"FFmpeg 不存在：{config.ffmpegPath}");
                yield break;
            }

            mainControl.BeginVideoExportLoad(config.scriptPath, config.autoSeconds, config.hideUiMenu);

            // Wait for script text load (real-time, before locking captureFramerate).
            var loadWaitStart = Time.realtimeSinceStartup;
            while (mainControl.IsScenarioStartupPending && !mainControl.VideoExportLoadFailed)
            {
                if (Time.realtimeSinceStartup - loadWaitStart > 15f)
                {
                    FailAndQuit("加载剧本超时。");
                    yield break;
                }
                yield return null;
            }

            if (mainControl.VideoExportLoadFailed || mainControl.TextsLength <= 0)
            {
                FailAndQuit(mainControl.VideoExportLoadError ?? "加载剧本失败或剧本为空。");
                yield break;
            }

            // Allow async UnityWebRequest local asset preloads (BG / Spr / BGM / SE / Voice / L2D) to settle.
            WriteStatus("loading", 0.05, "正在等待立绘、背景与音频预加载完成...");
            // Wait at least 2 frames so PreLoad coroutines have started before checking readiness.
            yield return null;
            yield return null;

            var preloadWaitStart = Time.realtimeSinceStartup;
            var hasPreloadProbe = TryCheckPreloadedAssetsReady(mainControl, out var initialAllReady);
            if (hasPreloadProbe)
            {
                var allReady = initialAllReady;
                var preloadReadySettled = false;
                while (true)
                {
                    if (mainControl == null || mainControl.VideoExportLoadFailed)
                    {
                        FailAndQuit("预加载剧本资源失败。");
                        yield break;
                    }

                    var elapsed = Time.realtimeSinceStartup - preloadWaitStart;
                    if (elapsed >= MinPreloadSettleSeconds && allReady)
                    {
                        // One extra settle frame so newly instantiated objects finish OnEnable/Start.
                        yield return null;
                        preloadReadySettled = true;
                        break;
                    }

                    if (elapsed >= MaxPreloadWaitSeconds)
                    {
                        break;
                    }

                    yield return null;
                    TryCheckPreloadedAssetsReady(mainControl, out allReady);
                }

                if (!preloadReadySettled)
                {
                    Debug.LogWarning($"[VideoExportController] Preload readiness wait timed out after {MaxPreloadWaitSeconds:F1}s; continuing export.");
                }
            }
            else
            {
                var settleDeadline = preloadWaitStart + FallbackPreloadWaitSeconds;
                while (Time.realtimeSinceStartup < settleDeadline)
                {
                    if (mainControl == null || mainControl.VideoExportLoadFailed)
                    {
                        FailAndQuit("预加载剧本资源失败。");
                        yield break;
                    }

                    yield return null;
                }
            }

            if (mainControl == null || mainControl.VideoExportLoadFailed)
            {
                FailAndQuit("预加载剧本资源失败。");
                yield break;
            }

            var mainCam = Camera.main;
            if (mainCam == null)
            {
                FailAndQuit("未找到场景 Main Camera。");
                yield break;
            }

            if (!PrepareEncoderAndBuffers())
            {
                yield break;
            }

            // Lock deterministic virtual timestep and start virtual-time audio mixer.
            Time.captureFramerate = config.fps;
            if (!OfflineAudioMixer.Begin(tempWavPath, 48000, config.fps))
            {
                FailAndQuit("初始化离线音频混音器失败。");
                yield break;
            }

            wallClock = Stopwatch.StartNew();
            frameCount = 0;
            frameClock = this;
            rootScriptVersion = mainControl.ScenarioScriptVersion;
            choiceEncounterIndex = 0;
            timedChoice = default;
            tailStartFrame = 0;
            effectiveTailSeconds = config.tailSeconds;
            enteringTail = false;

            // Start playback cleanly from line 0 (or configured startLine).
            mainControl.BeginVideoExportPlayback(config.startLine, config.hideUiMenu);
            WriteStatus("rendering", 0.06, "开始离屏定帧渲染...");

            var endOfFrame = new WaitForEndOfFrame();
            var frameBytes = config.width * config.height * 4;
            var maxFrames = config.maxDurationSeconds * config.fps;

            while (!finished)
            {
                yield return endOfFrame;

                if (!string.IsNullOrEmpty(writerError))
                {
                    FailAndQuit($"FFmpeg 视频编码写入失败：{writerError}");
                    yield break;
                }

                if (mainControl.VideoExportLoadFailed)
                {
                    FailAndQuit(mainControl.VideoExportLoadError);
                    yield break;
                }

                // Text, asset and video preparation run in real time between captured frames.
                if (mainControl.IsScenarioStartupPending || mainControl.IsPreparingScenarioVideo) continue;

                // Re-enforce clean export frame (never allow Log / DebugConsole / Menu overlay to leak in).
                mainControl.EnsureExportCleanOverlays();
                if (config.hideUiMenu)
                {
                    mainControl.EnsureExportMenuHidden();
                }

                // Handle automatic choice selection in virtual time.
                HandleAutomaticBranchChoice();

                // Render MainCamera + ScreenSpaceCamera Canvases into offscreen RT.
                CaptureCurrentFrame(mainCam, frameBytes);

                // Mix exact audio slice for this rendered virtual frame.
                OfflineAudioMixer.MixFrame(frameCount);
                frameCount++;

                // Check end-of-story / tail hold.
                if (!enteringTail)
                {
                    var reachedEndCmd = mainControl.HasReachedEndCommand;
                    var exhaustedLines =
                        mainControl.RunLineNumber >= mainControl.TextsLength &&
                        !mainControl.HasActiveScenarioLine &&
                        !OfflineAudioMixer.IsVoicePlaying;

                    if (reachedEndCmd || exhaustedLines)
                    {
                        enteringTail = true;
                        tailStartFrame = reachedEndCmd ? mainControl.ScenarioEndingFrame : frameCount;
                        effectiveTailSeconds = config.tailSeconds;

                        var endingDuration = mainControl.ScenarioEndingDuration;
                        if (reachedEndCmd && endingDuration > 0f)
                        {
                            var isDefaultPreset = Mathf.Abs(config.tailSeconds - 4.3f) < 0.05f ||
                                                  Mathf.Abs(config.tailSeconds - 6.4f) < 0.05f;
                            effectiveTailSeconds = isDefaultPreset
                                ? endingDuration + 0.15f
                                : Mathf.Max(config.tailSeconds, endingDuration);
                        }
                    }
                }
                else
                {
                    var tailSeconds = (float)((double)(frameCount - tailStartFrame) / config.fps);
                    if (!mainControl.HasActiveScenarioLine && tailSeconds >= effectiveTailSeconds)
                    {
                        break;
                    }
                }

                if (frameCount >= maxFrames)
                {
                    var activeSource = mainControl.CurrentScenarioLineToken.SourceLine;
                    var source = activeSource > 0 ? activeSource : mainControl.CurrentSourceLineNumber;
                    FailAndQuit($"达到导出时长上限（{config.maxDurationSeconds}s），剧本尚未完成。当前源行 L{source}。");
                    yield break;
                }

                if (wallClock.ElapsedMilliseconds - lastStatusWriteMs >= 250)
                {
                    lastStatusWriteMs = wallClock.ElapsedMilliseconds;
                    var lineRatio = mainControl.TotalSourceLines > 0
                        ? Math.Min(1.0, (double)mainControl.CurrentSourceLineNumber / mainControl.TotalSourceLines)
                        : (mainControl.TextsLength > 0 ? Math.Min(1.0, (double)mainControl.RunLineNumber / mainControl.TextsLength) : 0.0);
                    var progress = 0.06 + lineRatio * 0.84;
                    var msg = enteringTail
                        ? "正在录制结尾收尾画面与淡出..."
                        : $"正在渲染第 {mainControl.CurrentSourceLineNumber} / {mainControl.TotalSourceLines} 行...";
                    WriteStatus("rendering", progress, msg);
                }
            }

            // Stop fixed timestep capture and finalize video + audio + mux.
            StopScenarioCapture();

            WriteStatus("mixing_audio", 0.92, "正在完成视频流编码与离线音频写入...");
            yield return null;

            var videoOk = FinishVideoPipe(out var videoErr);
            OfflineAudioMixer.Finish();

            if (!videoOk)
            {
                FailAndQuit($"FFmpeg 视频编码失败：{videoErr}");
                yield break;
            }

            WriteStatus("muxing", 0.96, "正在通过 FFmpeg 封装最终 MP4...");
            yield return null;

            var muxOk = RunMuxProcess(out var muxErr);
            if (!muxOk)
            {
                FailAndQuit($"FFmpeg 音画封装失败：{muxErr}");
                yield break;
            }

            CleanupTempMedia();
            finished = true;
            WriteStatus("done", 1.0, "视频导出完成");
            Debug.Log($"[VideoExportController] Export completed: {config.outputPath} ({frameCount} frames)");
            yield return null;

            IsActive = false;
            Application.Quit(0);
        }

        private void HandleAutomaticBranchChoice()
        {
            if (mainControl == null || !mainControl.TryGetReadyScenarioChoice(out var line) ||
                mainControl.selectButton == null || !mainControl.selectButton.IsSelecting)
            {
                return;
            }

            if (!timedChoice.Equals(line))
            {
                timedChoice = line;
                choiceReadyFrame = frameCount;
            }
            if ((float)(frameCount - choiceReadyFrame) / config.fps < config.choiceDelaySeconds)
            {
                return;
            }

            var optionCount = Math.Max(1, mainControl.selectButton.OptionCount);
            var desired = 1;
            if (optionCount > 1 && line.ScriptVersion == rootScriptVersion)
            {
                if (choiceBySourceLine.TryGetValue(line.SourceLine, out var mappedOption))
                {
                    desired = mappedOption;
                }
                else if (!mainControl.selectButton.IsSenseiReplyOnly)
                {
                    if (config.choices != null && choiceEncounterIndex < config.choices.Length)
                    {
                        desired = config.choices[choiceEncounterIndex];
                    }
                    choiceEncounterIndex++;
                }
            }
            desired = Mathf.Clamp(desired, 1, optionCount);
            Debug.Log($"[VideoExportController] Auto-selecting option {desired}/{optionCount} at L{line.SourceLine} " +
                      $"script={line.ScriptVersion} session={line.Session} entry={line.Sequence} frame={frameCount}");
            mainControl.selectButton.Select(desired);
        }

        private bool PrepareEncoderAndBuffers()
        {
            try
            {
                var statusDir = !string.IsNullOrEmpty(config.statusPath)
                    ? Path.GetDirectoryName(config.statusPath)
                    : Path.GetTempPath();
                tempDir = !string.IsNullOrEmpty(statusDir) ? statusDir : Path.GetTempPath();
                Directory.CreateDirectory(tempDir);

                tempVideoPath = Path.Combine(tempDir, "export_video_only.mp4");
                tempWavPath = Path.Combine(tempDir, "export_audio_48k.wav");

                var outDir = Path.GetDirectoryName(config.outputPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }

                var msaaSamples = Mathf.Min(4, SystemInfo.maxTextureSize > 0 ? 4 : 1);
                captureRT = new RenderTexture(config.width, config.height, 24, RenderTextureFormat.ARGB32)
                {
                    antiAliasing = msaaSamples,
                    filterMode = FilterMode.Bilinear
                };
                captureRT.Create();
                if (captureRT.antiAliasing > 1)
                {
                    resolveRT = new RenderTexture(config.width, config.height, 0, RenderTextureFormat.ARGB32)
                    {
                        antiAliasing = 1,
                        filterMode = FilterMode.Bilinear
                    };
                    resolveRT.Create();
                }
                readbackTex = new Texture2D(config.width, config.height, TextureFormat.RGBA32, false);

                frameQueue = new BlockingCollection<byte[]>(8);
                bufferPool = new ConcurrentBag<byte[]>();
                ffmpegVideoStderr = new StringBuilder();
                writerError = null;

                var safePreset = SafePathResolver.NormalizeFfmpegPreset(config.preset, "medium");
                var gopFrames = Mathf.Clamp(config.fps * 5, 60, 600);
                var codecArgs = config.videoCodec == "h265"
                    ? $"-c:v libx265 -preset {safePreset} -crf {config.crf} -tag:v hvc1 -x265-params log-level=warning:keyint={gopFrames}"
                    : $"-c:v libx264 -preset {safePreset} -tune animation -crf {config.crf} -g {gopFrames}";
                var args =
                    $"-y -loglevel warning -f rawvideo -pix_fmt rgba -s {config.width}x{config.height} -r {config.fps} -i pipe:0 " +
                    $"-vf vflip {codecArgs} -pix_fmt yuv420p -an {SafePathResolver.QuoteCommandArgument(tempVideoPath)}";

                var psi = new ProcessStartInfo
                {
                    FileName = config.ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false
                };

                ffmpegVideoProc = new Process { StartInfo = psi };
                ffmpegVideoProc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        lock (ffmpegVideoStderr)
                        {
                            if (ffmpegVideoStderr.Length < 4096)
                            {
                                ffmpegVideoStderr.AppendLine(e.Data);
                            }
                        }
                    }
                };

                if (!ffmpegVideoProc.Start())
                {
                    FailAndQuit("无法启动 FFmpeg 视频编码进程。");
                    return false;
                }

                ffmpegVideoProc.BeginErrorReadLine();
                ffmpegVideoStdin = ffmpegVideoProc.StandardInput.BaseStream;

                writerThread = new Thread(VideoWriterLoop)
                {
                    IsBackground = true,
                    Name = "ArisVideoExportWriter"
                };
                writerThread.Start();
                return true;
            }
            catch (Exception ex)
            {
                FailAndQuit($"准备编码器失败：{ex.Message}");
                return false;
            }
        }

        private void EnsureExportCanvasCache()
        {
            if (cachedImageFactory == null)
            {
                cachedImageFactory = mainControl != null
                    ? mainControl.GetComponent<ImageFactory>()
                    : FindObjectOfType<ImageFactory>(true);
            }

            if (cachedExportCanvases != null && cachedExportCanvases.Length > 0)
            {
                var allValid = true;
                for (var i = 0; i < cachedExportCanvases.Length; i++)
                {
                    if (cachedExportCanvases[i] == null)
                    {
                        allValid = false;
                        break;
                    }
                }
                if (allValid) return;
            }

            var allCanvases = FindObjectsOfType<Canvas>(true);
            var list = new List<Canvas>(allCanvases.Length);
            var scalers = new List<CanvasScaler>(allCanvases.Length);
            for (var i = 0; i < allCanvases.Length; i++)
            {
                var c = allCanvases[i];
                if (c == null || !c.isRootCanvas || c.renderMode != RenderMode.ScreenSpaceCamera) continue;
                list.Add(c);
                scalers.Add(c.GetComponent<CanvasScaler>());
            }

            cachedExportCanvases = list.ToArray();
            cachedExportScalers = scalers.ToArray();
        }

        private static float ComputeCanvasScaleFactor(CanvasScaler scaler, int targetWidth, int targetHeight)
        {
            if (scaler == null || scaler.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize)
            {
                return scaler != null ? scaler.scaleFactor : 1f;
            }

            var refRes = scaler.referenceResolution;
            var refW = Mathf.Max(1f, refRes.x);
            var refH = Mathf.Max(1f, refRes.y);

            switch (scaler.screenMatchMode)
            {
                case CanvasScaler.ScreenMatchMode.MatchWidthOrHeight:
                {
                    var logW = Mathf.Log(targetWidth / refW, 2f);
                    var logH = Mathf.Log(targetHeight / refH, 2f);
                    var logWeighted = Mathf.Lerp(logW, logH, scaler.matchWidthOrHeight);
                    return Mathf.Pow(2f, logWeighted);
                }
                case CanvasScaler.ScreenMatchMode.Expand:
                    return Mathf.Min(targetWidth / refW, targetHeight / refH);
                case CanvasScaler.ScreenMatchMode.Shrink:
                    return Mathf.Max(targetWidth / refW, targetHeight / refH);
                default:
                    return 1f;
            }
        }

        private void CaptureCurrentFrame(Camera mainCam, int expectedBytes)
        {
            UiCameraSeparation.EnsureInitialized();
            UiCameraSeparation.SyncOverlayCameras();
            EnsureExportCanvasCache();

            var uiCam = UiCameraSeparation.UiOverlayCamera;
            var aboveAllCam = UiCameraSeparation.AboveAllFxCamera;

            var prevTarget = mainCam.targetTexture;
            var prevUiTarget = uiCam != null ? uiCam.targetTexture : null;
            var prevAboveTarget = aboveAllCam != null ? aboveAllCam.targetTexture : null;
            var prevActive = RenderTexture.active;

            var prevMainOrtho = mainCam.orthographicSize;
            var prevUiOrtho = uiCam != null ? uiCam.orthographicSize : prevMainOrtho;
            var prevAboveOrtho = aboveAllCam != null ? aboveAllCam.orthographicSize : prevMainOrtho;

            var canvasCount = cachedExportCanvases != null ? cachedExportCanvases.Length : 0;
            var prevCanvasScales = canvasCount > 0 ? new float[canvasCount] : null;
            var prevScalerEnabled = canvasCount > 0 ? new bool[canvasCount] : null;

            try
            {
                mainCam.targetTexture = captureRT;
                if (uiCam != null) uiCam.targetTexture = captureRT;
                if (aboveAllCam != null) aboveAllCam.targetTexture = captureRT;

                // Keep official FitWidth/FitHeight camera framing consistent when export aspect differs from window aspect.
                var windowAspect = Screen.height > 0 ? (float)Screen.width / Screen.height : (16f / 9f);
                var exportAspect = config.height > 0 ? (float)config.width / config.height : (16f / 9f);
                var windowBaseOrtho = OfficialScenarioSpace.ComputeFitOrthoSize(windowAspect);
                var exportBaseOrtho = OfficialScenarioSpace.ComputeFitOrthoSize(exportAspect);
                if (windowBaseOrtho > 1e-4f && Mathf.Abs(exportBaseOrtho - windowBaseOrtho) > 1e-4f)
                {
                    mainCam.orthographicSize = prevMainOrtho * (exportBaseOrtho / windowBaseOrtho);
                    if (uiCam != null) uiCam.orthographicSize = exportBaseOrtho;
                    if (aboveAllCam != null) aboveAllCam.orthographicSize = exportBaseOrtho;
                }

                // Unity CanvasScaler reads Screen.width/height (small export window, e.g. 960x540) rather than
                // camera.targetTexture dimensions. Temporarily override root ScreenSpaceCamera Canvas scaleFactors
                // to the exact offscreen captureRT dimensions so BackSide backgrounds fill the frame and FrontSide UI
                // stays at true 1:1 scale for any export resolution (720p/1080p/2K/4K/ultrawide).
                for (var i = 0; i < canvasCount; i++)
                {
                    var canvas = cachedExportCanvases[i];
                    var scaler = cachedExportScalers[i];
                    if (canvas == null) continue;

                    prevCanvasScales[i] = canvas.scaleFactor;
                    if (scaler != null)
                    {
                        prevScalerEnabled[i] = scaler.enabled;
                        scaler.enabled = false;
                        canvas.scaleFactor = ComputeCanvasScaleFactor(scaler, config.width, config.height);
                    }
                }

                Canvas.ForceUpdateCanvases();
                if (cachedImageFactory != null)
                {
                    cachedImageFactory.RefreshBackSideLayout();
                    Canvas.ForceUpdateCanvases();
                }

                mainCam.Render();
                if (uiCam != null && uiCam.enabled)
                {
                    uiCam.Render();
                }
                if (aboveAllCam != null && aboveAllCam.enabled)
                {
                    aboveAllCam.Render();
                }

                var readbackSource = captureRT;
                if (captureRT.antiAliasing > 1 && resolveRT != null)
                {
                    Graphics.Blit(captureRT, resolveRT);
                    readbackSource = resolveRT;
                }

                RenderTexture.active = readbackSource;
                readbackTex.ReadPixels(new Rect(0, 0, config.width, config.height), 0, 0, false);

                var nativeData = readbackTex.GetRawTextureData<byte>();
                if (!bufferPool.TryTake(out var buf) || buf.Length != expectedBytes)
                {
                    buf = new byte[expectedBytes];
                }
                nativeData.CopyTo(buf);
                frameQueue.Add(buf);
            }
            finally
            {
                RenderTexture.active = prevActive;
                mainCam.targetTexture = prevTarget;
                if (uiCam != null) uiCam.targetTexture = prevUiTarget;
                if (aboveAllCam != null) aboveAllCam.targetTexture = prevAboveTarget;

                mainCam.orthographicSize = prevMainOrtho;
                if (uiCam != null) uiCam.orthographicSize = prevUiOrtho;
                if (aboveAllCam != null) aboveAllCam.orthographicSize = prevAboveOrtho;

                for (var i = 0; i < canvasCount; i++)
                {
                    var canvas = cachedExportCanvases[i];
                    var scaler = cachedExportScalers[i];
                    if (canvas != null)
                    {
                        canvas.scaleFactor = prevCanvasScales[i];
                    }
                    if (scaler != null)
                    {
                        scaler.enabled = prevScalerEnabled[i];
                    }
                }

                Canvas.ForceUpdateCanvases();
                cachedImageFactory?.RefreshBackSideLayout();
            }
        }

        private void VideoWriterLoop()
        {
            try
            {
                foreach (var frame in frameQueue.GetConsumingEnumerable())
                {
                    ffmpegVideoStdin.Write(frame, 0, frame.Length);
                    if (bufferPool.Count < 10)
                    {
                        bufferPool.Add(frame);
                    }
                }
                ffmpegVideoStdin.Flush();
                ffmpegVideoStdin.Close();
            }
            catch (Exception ex)
            {
                writerError = ex.Message;
            }
        }

        private bool FinishVideoPipe(out string error)
        {
            error = string.Empty;
            try
            {
                frameQueue?.CompleteAdding();
                if (writerThread != null && writerThread.IsAlive)
                {
                    writerThread.Join(30000);
                }
                if (ffmpegVideoProc != null)
                {
                    if (!ffmpegVideoProc.HasExited)
                    {
                        ffmpegVideoProc.WaitForExit(60000);
                    }
                    if (!ffmpegVideoProc.HasExited)
                    {
                        ffmpegVideoProc.Kill();
                        error = "FFmpeg 视频编码收尾超时。";
                        return false;
                    }
                    if (ffmpegVideoProc.ExitCode != 0)
                    {
                        lock (ffmpegVideoStderr)
                        {
                            error = $"exit code {ffmpegVideoProc.ExitCode}: {ffmpegVideoStderr}";
                        }
                        return false;
                    }
                }
                if (!string.IsNullOrEmpty(writerError))
                {
                    error = writerError;
                    return false;
                }
                return File.Exists(tempVideoPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                DisposeVideoEncoder();
            }
        }

        private bool RunMuxProcess(out string error)
        {
            error = string.Empty;
            try
            {
                var videoCopyTag = config.videoCodec == "h265" ? " -tag:v hvc1" : string.Empty;
                var args =
                    $"-y -loglevel warning -i {SafePathResolver.QuoteCommandArgument(tempVideoPath)} -i {SafePathResolver.QuoteCommandArgument(tempWavPath)} " +
                    $"-c:v copy{videoCopyTag} -c:a aac -b:a {config.audioBitrateKbps}k -movflags +faststart -shortest {SafePathResolver.QuoteCommandArgument(config.outputPath)}";

                var psi = new ProcessStartInfo
                {
                    FileName = config.ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "无法启动 FFmpeg 封装进程。";
                        return false;
                    }
                    var stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(120000);
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                        error = "FFmpeg 封装超时。";
                        return false;
                    }
                    if (proc.ExitCode != 0)
                    {
                        error = $"exit code {proc.ExitCode}: {stderr}";
                        return false;
                    }
                }

                return File.Exists(config.outputPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void WriteStatus(string phase, double progress, string message, string error = "")
        {
            if (config == null || string.IsNullOrWhiteSpace(config.statusPath)) return;
            try
            {
                var elapsedSec = wallClock != null ? wallClock.Elapsed.TotalSeconds : 0.0;
                var status = new VideoExportStatus
                {
                    phase = phase,
                    frame = frameCount,
                    virtualSeconds = config.fps > 0 ? (double)frameCount / config.fps : 0.0,
                    currentLine = mainControl != null ? mainControl.CurrentSourceLineNumber : 0,
                    totalLines = mainControl != null ? mainControl.TotalSourceLines : 0,
                    progress = Math.Max(0.0, Math.Min(1.0, progress)),
                    renderFps = elapsedSec > 0.1 ? frameCount / elapsedSec : 0.0,
                    message = message ?? string.Empty,
                    outputPath = config.outputPath ?? string.Empty,
                    error = error ?? string.Empty
                };

                var json = JsonUtility.ToJson(status);
                var tmpPath = config.statusPath + ".tmp";
                File.WriteAllText(tmpPath, json, Encoding.UTF8);
                if (File.Exists(config.statusPath))
                {
                    File.Delete(config.statusPath);
                }
                File.Move(tmpPath, config.statusPath);
            }
            catch
            {
                // Ignore transient file contention while KeiEditor polls status.
            }
        }

        private void StopScenarioCapture()
        {
            if (frameClock == this) frameClock = null;
            if (mainControl != null) mainControl.CancelVideoExportPlayback();
            Time.captureFramerate = 0;
        }

        private void FailAndQuit(string error)
        {
            Debug.LogError($"[VideoExportController] {error}");
            StopScenarioCapture();
            OfflineAudioMixer.Abort();
            DisposeVideoEncoder();
            CleanupTempMedia();
            WriteStatus("error", 0.0, "视频导出失败", error);
            IsActive = false;
            Application.Quit(1);
        }

        private void DisposeVideoEncoder()
        {
            try { frameQueue?.Dispose(); } catch { }
            frameQueue = null;

            try
            {
                if (ffmpegVideoProc != null && !ffmpegVideoProc.HasExited)
                {
                    ffmpegVideoProc.Kill();
                }
            }
            catch { }

            try { ffmpegVideoProc?.Dispose(); } catch { }
            ffmpegVideoProc = null;
            ffmpegVideoStdin = null;

            if (captureRT != null)
            {
                captureRT.Release();
                Destroy(captureRT);
                captureRT = null;
            }
            if (resolveRT != null)
            {
                resolveRT.Release();
                Destroy(resolveRT);
                resolveRT = null;
            }
            if (readbackTex != null)
            {
                Destroy(readbackTex);
                readbackTex = null;
            }
        }

        private void CleanupTempMedia()
        {
            try { if (!string.IsNullOrEmpty(tempVideoPath) && File.Exists(tempVideoPath)) File.Delete(tempVideoPath); } catch { }
            try { if (!string.IsNullOrEmpty(tempWavPath) && File.Exists(tempWavPath)) File.Delete(tempWavPath); } catch { }
        }

        private static bool TryCheckPreloadedAssetsReady(MainControl control, out bool isReady)
        {
            isReady = false;
            if (control == null)
            {
                return false;
            }

            if (!preloadProbeResolved)
            {
                preloadProbeResolved = true;
                var type = typeof(MainControl);
                const BindingFlags publicInstance = BindingFlags.Instance | BindingFlags.Public;
                const BindingFlags anyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                preloadReadyProperty =
                    type.GetProperty("AreAllPreloadedAssetsReady", publicInstance) ??
                    type.GetProperty("ArePreloadedAssetsReady", publicInstance);

                if (preloadReadyProperty != null && preloadReadyProperty.PropertyType != typeof(bool))
                {
                    preloadReadyProperty = null;
                }

                if (preloadReadyProperty == null)
                {
                    preloadReadyMethod =
                        type.GetMethod("AreAllPreloadedAssetsReady", anyInstance, null, Type.EmptyTypes, null) ??
                        type.GetMethod("ArePreloadedAssetsReady", anyInstance, null, Type.EmptyTypes, null);

                    if (preloadReadyMethod != null && preloadReadyMethod.ReturnType != typeof(bool))
                    {
                        preloadReadyMethod = null;
                    }
                }
            }

            try
            {
                if (preloadReadyProperty != null)
                {
                    isReady = (bool)preloadReadyProperty.GetValue(control);
                    return true;
                }

                if (preloadReadyMethod != null)
                {
                    isReady = (bool)preloadReadyMethod.Invoke(control, null);
                    return true;
                }
            }
            catch (Exception)
            {
                preloadReadyProperty = null;
                preloadReadyMethod = null;
            }

            return false;
        }

        private void OnDestroy()
        {
            IsActive = false;
            StopScenarioCapture();
            OfflineAudioMixer.Abort();
            DisposeVideoEncoder();
        }
    }
}

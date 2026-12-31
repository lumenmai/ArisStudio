using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.ScreenEffect;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace ArisStudio
{
    [Serializable]
    public class VideoExportConfig
    {
        public string scriptPath;
        public string userName;
        public string userCallName;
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
        public float choiceDelaySeconds; // Positive values override the per-option wait.
        public int[] choices;
        public int[] choiceLines;
        public int[] choiceOptions;
        public float tailSeconds = 4.3f;
        public int startLine;
        public bool hideUiMenu = false;
        public bool showChoiceCountdown = false;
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
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private const long ExportWaitWatchdogMs = 30_000;

        private static VideoExportController frameClock;
        public static bool HasFrameClock => frameClock != null;
        internal static string ActiveFfmpegPath => frameClock != null && frameClock.config != null ? frameClock.config.ffmpegPath : null;
        public static int ExportFrameRate => frameClock == null ? 0 : frameClock.config.fps;
        public static int FrameNumber => frameClock == null ? 0 : frameClock.frameCount;
        public static double FrameTime => frameClock == null ? 0 : (double)frameClock.frameCount / frameClock.config.fps;
        public static float ScenarioRenderDelta => frameClock == null
            ? Time.unscaledDeltaTime
            : frameClock.mainControl != null &&
              (frameClock.mainControl.IsPreparingScenarioVideo ||
               frameClock.mainControl.IsScenarioStartupPending ||
               frameClock.mainControl.HasPendingExportAudioLoads)
                ? 0f
                : 1f / frameClock.config.fps;
        public static float ScenarioScaledDelta => frameClock == null ? Time.deltaTime : ScenarioRenderDelta;

        public static bool IsActive { get; private set; }
        private static VideoExportConfig activeConfig;
        // The script is compiled before capture starts. Keep the render clock
        // inactive during loading while exposing the validated export rate.
        internal static int ScriptFrameRate => activeConfig?.fps ?? 0;
        public static bool ActiveHideUiMenu => activeConfig != null && activeConfig.hideUiMenu;

        private const float MinPreloadSettleSeconds = 0.2f;
        private const float MaxPreloadWaitSeconds = 15f;
        private const float FallbackPreloadWaitSeconds = 1.5f;

        private static bool preloadProbeResolved;
        private static PropertyInfo preloadReadyProperty;
        private static MethodInfo preloadReadyMethod;

        private MainControl mainControl;
        private VideoExportConfig config;
        private RenderTexture captureRT;
        private const int ReadbackCapacity = 3;
        private RenderTexture[] resolveTargets;
        private AsyncGPUReadbackRequest[] readbacks;
        private int pendingReadbacks;
        private int queuedFrames;
        private Texture2D readbackTex;

        private ImageFactory cachedImageFactory;
        private readonly List<(Camera camera, RenderTexture target, float ortho)> exportCameras =
            new List<(Camera, RenderTexture, float)>();
        private readonly List<(Canvas canvas, CanvasScaler scaler, float scale, bool enabled)> exportCanvases =
            new List<(Canvas, CanvasScaler, float, bool)>();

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
        private int resolvedTimedChoiceOption = 1;
        private int tailStartFrame;
        private float effectiveTailSeconds;
        private bool enteringTail;
        private bool finished;
        private Stopwatch wallClock;
        private long lastStatusWriteMs;
        private EventSystem disabledEventSystem;
        private bool restoredEventSystemState;

        private void LockUiEventSystemForExport()
        {
            var es = EventSystem.current;
            if (es != null && es.enabled)
            {
                disabledEventSystem = es;
                restoredEventSystemState = true;
                es.enabled = false;
            }
        }

        private void RestoreUiEventSystemAfterExport()
        {
            if (restoredEventSystemState && disabledEventSystem != null)
            {
                disabledEventSystem.enabled = true;
            }
            disabledEventSystem = null;
            restoredEventSystemState = false;
        }

        private static bool TryValidateOutputPath(string outputPath, out string normalizedPath, out string error)
        {
            normalizedPath = null;
            error = null;
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                error = "输出路径不能为空。";
                return false;
            }
            try
            {
                var full = Path.GetFullPath(outputPath.Trim());
                if (Directory.Exists(full))
                {
                    error = $"输出路径不能是已存在的目录：{outputPath}";
                    return false;
                }
                var fileName = Path.GetFileName(full);
                var ext = Path.GetExtension(fileName);
                var dir = Path.GetDirectoryName(full);
                if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(dir))
                {
                    error = $"输出路径无效：{outputPath}";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(ext) ||
                    !(ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                      ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                      ext.Equals(".mov", StringComparison.OrdinalIgnoreCase)))
                {
                    error = $"输出文件缺少有效的视频扩展名（仅支持 .mp4/.mkv/.mov）：{outputPath}";
                    return false;
                }
                normalizedPath = full;
                return true;
            }
            catch (Exception ex)
            {
                error = $"输出路径格式错误：{ex.Message}";
                return false;
            }
        }

        public void BeginExport(MainControl control, string configPath)
        {
            finished = false;
            enteringTail = false;
            frameCount = 0;
            lastStatusWriteMs = 0;
            activeConfig = config = null;
            mainControl = control;
            IsActive = true;
            LockUiEventSystemForExport();

            try
            {
                if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
                {
                    FailAndQuit($"导出配置文件不存在：{configPath}");
                    return;
                }

                var rawJson = File.ReadAllText(configPath, Encoding.UTF8);
                activeConfig = config = JsonUtility.FromJson<VideoExportConfig>(rawJson);
                if (config == null)
                {
                    FailAndQuit("无法解析导出配置 JSON。");
                    return;
                }

                // Ensure status directory exists before any early failure so export_status.json is always written.
                if (!string.IsNullOrWhiteSpace(config.statusPath))
                {
                    var statusDir = Path.GetDirectoryName(Path.GetFullPath(config.statusPath));
                    if (!string.IsNullOrEmpty(statusDir) && !Directory.Exists(statusDir))
                    {
                        Directory.CreateDirectory(statusDir);
                    }
                }

                if (!TryValidateOutputPath(config.outputPath, out var normalizedOutputPath, out var outputPathErr))
                {
                    FailAndQuit(outputPathErr);
                    return;
                }
                config.outputPath = normalizedOutputPath;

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
                config.choiceDelaySeconds = config.choiceDelaySeconds > 0f ? Mathf.Clamp(config.choiceDelaySeconds, 0.2f, 10f) : 0f;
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

            mainControl.SetSessionPlayerNames(config.userName, config.userCallName);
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

            // Synchronize user baseline/effective BGM, SE, and Voice volumes into OfflineAudioMixer
            // and pre-warm built-in UI SFX so fast offline rendering does not drift on async loads.
            mainControl.SyncOfflineExportAudioVolumes();
            var preloadUiAudio = mainControl.PreloadExportUiAudioRoutine();
            if (preloadUiAudio != null)
            {
                yield return StartCoroutine(preloadUiAudio);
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

            try
            {
                // Keep the stage and overlay cameras at export resolution for the whole playback.
                UiCameraSeparation.EnsureInitialized();
                BindExportCamera(mainCam);
                BindExportCamera(UiCameraSeparation.UiOverlayCamera);
                BindExportCamera(UiCameraSeparation.AboveAllFxCamera);
                UiCameraSeparation.SyncOverlayCameras();
                cachedImageFactory = mainControl.GetComponent<ImageFactory>();
                UpdateExportCanvases();
            }
            catch (Exception ex)
            {
                FailAndQuit($"初始化导出画面失败：{ex.Message}");
                yield break;
            }

            // Start playback cleanly from line 0 (or configured startLine).
            mainControl.BeginVideoExportPlayback(config.startLine, config.hideUiMenu);
            WriteStatus("rendering", 0.06, "开始离屏定帧渲染...");

            var endOfFrame = new WaitForEndOfFrame();
            var maxFrames = config.maxDurationSeconds * config.fps;
            long waitStartedMs = -1;

            while (!finished)
            {
                yield return endOfFrame;
                if (frameClock != this) yield break; // LateUpdate may have aborted this export.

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

                try
                {
                    // Completed requests are only valid for one player frame, even while playback waits.
                    DrainReadbacks();
                    var startupPending = mainControl.IsScenarioStartupPending;
                    var videoPending = mainControl.IsPreparingScenarioVideo;
                    var videoAudioPending = mainControl.IsWaitingExportVideoAudio;
                    var audioPending = mainControl.HasPendingExportAudioLoads;
                    if (startupPending || videoPending || audioPending)
                    {
                        Time.timeScale = (startupPending || audioPending || videoAudioPending) ? 0f : 1f;
                        var nowMs = wallClock.ElapsedMilliseconds;
                        if (waitStartedMs < 0)
                        {
                            waitStartedMs = nowMs;
                        }
                        else if (nowMs - waitStartedMs >= ExportWaitWatchdogMs)
                        {
                            FailAndQuit($"导出等待动态资源超时（>{ExportWaitWatchdogMs / 1000}s）：startup={startupPending}, video={videoPending}, videoAudio={videoAudioPending}, audio={audioPending}。");
                            yield break;
                        }
                        continue;
                    }
                    waitStartedMs = -1;
                    if (Time.timeScale != 1f) Time.timeScale = 1f;
                    CaptureCurrentFrame();
                }
                catch (Exception ex)
                {
                    FailAndQuit($"导出第 {frameCount} 帧失败：{ex.Message}");
                    yield break;
                }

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
                        !mainControl.IsVoiceBusy &&
                        !OfflineAudioMixer.IsNonLoopingVoicePlaying;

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
            activeConfig = null;
            Application.Quit(0);
        }

        private int ResolveAutomaticBranchChoiceOption(MainControl.ScenarioLineToken line)
        {
            var optionCount = Math.Max(1, mainControl.selectButton.OptionCount);
            var desired = 1;
            if (optionCount > 1 && line.ScriptVersion == rootScriptVersion)
            {
                if (choiceBySourceLine.TryGetValue(line.SourceLine, out var mappedOption))
                {
                    desired = mappedOption;
                }
                else if (mainControl.selectButton.ForcedAutoSelectOptionIndex > 0)
                {
                    desired = mainControl.selectButton.ForcedAutoSelectOptionIndex;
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
            else if (optionCount > 1 && mainControl.selectButton.ForcedAutoSelectOptionIndex > 0)
            {
                desired = mainControl.selectButton.ForcedAutoSelectOptionIndex;
            }
            return Mathf.Clamp(desired, 1, optionCount);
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
                resolvedTimedChoiceOption = ResolveAutomaticBranchChoiceOption(line);
            }

            var elapsedSeconds = (float)(frameCount - choiceReadyFrame) / config.fps;
            var optionCount = Math.Max(1, mainControl.selectButton.OptionCount);
            var delay = config.choiceDelaySeconds > 0f ? config.choiceDelaySeconds : optionCount * 2f;
            if (elapsedSeconds < delay)
            {
                if (config.showChoiceCountdown)
                {
                    var remainingRatio = Mathf.Clamp01(1f - elapsedSeconds / delay);
                    mainControl.selectButton.ShowExportAutoCountdown(resolvedTimedChoiceOption, remainingRatio, showAutoLabel: true);
                }
                return;
            }

            mainControl.selectButton.HideExportAutoCountdown();
            var desired = Mathf.Clamp(resolvedTimedChoiceOption, 1, optionCount);
            Debug.Log($"[VideoExportController] Auto-selecting option {desired}/{optionCount} at L{line.SourceLine} " +
                      $"script={line.ScriptVersion} session={line.Session} entry={line.Sequence} frame={frameCount}");
            mainControl.selectButton.SelectInternal(desired);
        }

        private static void PreflightOutputDestination(string outputPath, string outDir)
        {
            if (File.Exists(outputPath))
            {
                if ((File.GetAttributes(outputPath) & FileAttributes.ReadOnly) != 0)
                {
                    throw new IOException($"输出文件为只读状态，无法覆盖：{outputPath}");
                }
                using (new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
            }

            if (!string.IsNullOrEmpty(outDir))
            {
                var probePath = Path.Combine(outDir, $".__as_probe_{Guid.NewGuid():N}.tmp");
                try
                {
                    using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                    }
                }
                finally
                {
                    if (File.Exists(probePath))
                    {
                        try { File.Delete(probePath); } catch { }
                    }
                }
            }
        }

        private bool PrepareEncoderAndBuffers()
        {
            try
            {
                var statusDir = !string.IsNullOrWhiteSpace(config.statusPath)
                    ? Path.GetDirectoryName(Path.GetFullPath(config.statusPath))
                    : Path.GetTempPath();
                tempDir = !string.IsNullOrEmpty(statusDir) ? statusDir : Path.GetTempPath();
                Directory.CreateDirectory(tempDir);

                var runId = Guid.NewGuid().ToString("N").Substring(0, 12);
                tempVideoPath = Path.Combine(tempDir, $"export_video_{runId}.mp4");
                tempWavPath = Path.Combine(tempDir, $"export_audio_{runId}.wav");

                var outDir = Path.GetDirectoryName(config.outputPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }
                PreflightOutputDestination(config.outputPath, outDir);

                var msaaSamples = SystemInfo.maxTextureSize > 0 ? 4 : 1;
                captureRT = new RenderTexture(config.width, config.height, 24, RenderTextureFormat.ARGB32)
                {
                    antiAliasing = msaaSamples,
                    filterMode = FilterMode.Bilinear
                };
                if (!captureRT.Create())
                {
                    if (msaaSamples <= 1) throw new InvalidOperationException("无法创建导出纹理。");
                    Debug.LogWarning($"[VideoExportController] {msaaSamples}× MSAA 导出纹理创建失败，关闭抗锯齿后重试。");
                    captureRT.Release();
                    captureRT.antiAliasing = 1;
                    if (!captureRT.Create()) throw new InvalidOperationException("无法创建导出纹理。");
                }
                var useAsync = SystemInfo.supportsAsyncGPUReadback;
                resolveTargets = new RenderTexture[useAsync ? ReadbackCapacity : 1];
                for (var i = 0; i < resolveTargets.Length; i++)
                {
                    resolveTargets[i] = new RenderTexture(config.width, config.height, 0, RenderTextureFormat.ARGB32)
                    {
                        antiAliasing = 1,
                        filterMode = FilterMode.Bilinear
                    };
                    if (!resolveTargets[i].Create()) throw new InvalidOperationException("无法创建回读纹理。");
                }
                if (useAsync) readbacks = new AsyncGPUReadbackRequest[ReadbackCapacity];
                queuedFrames = pendingReadbacks = 0;
                Debug.Log($"[VideoExportController] asyncReadback={useAsync} slots={resolveTargets.Length} MSAA={captureRT.antiAliasing}");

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
                    $"{codecArgs} -pix_fmt yuv420p -an {SafePathResolver.QuoteCommandArgument(tempVideoPath)}";

                var psi = new ProcessStartInfo
                {
                    FileName = config.ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false,
                    StandardErrorEncoding = Encoding.UTF8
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

        private void BindExportCamera(Camera camera)
        {
            if (camera == null) return;
            exportCameras.Add((camera, camera.targetTexture, camera.orthographicSize));
            var previousFit = OfficialScenarioSpace.ComputeFitOrthoSize(camera.aspect);
            camera.targetTexture = captureRT;
            // Preserve the current zoom until CameraController takes over with the new aspect.
            camera.orthographicSize *= OfficialScenarioSpace.ComputeFitOrthoSize((float)config.width / config.height) / previousFit;
        }

        private void LateUpdate()
        {
            if (frameClock != this) return;
            try
            {
                // Apply UI changes before the cameras render, including the frame a choice is made.
                mainControl.EnsureExportCleanOverlays();
                if (config.hideUiMenu) mainControl.EnsureExportMenuHidden();
                if (!mainControl.IsScenarioStartupPending &&
                    !mainControl.IsPreparingScenarioVideo &&
                    !mainControl.HasPendingExportAudioLoads)
                    HandleAutomaticBranchChoice();
                UpdateExportCanvases();
            }
            catch (Exception ex)
            {
                FailAndQuit($"更新导出画面失败：{ex.Message}");
            }
        }

        private void UpdateExportCanvases()
        {
            var dirty = false;
            for (var i = exportCanvases.Count - 1; i >= 0; i--)
            {
                var state = exportCanvases[i];
                if (state.canvas != null && state.canvas.isRootCanvas &&
                    state.canvas.renderMode == RenderMode.ScreenSpaceCamera) continue;
                RestoreCanvas(i);
                dirty = true;
            }

            // Discover new root canvases even when another was destroyed in the same frame.
            // Dynamic children of existing roots use the normal UGUI layout pass.
            foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!canvas.isRootCanvas || canvas.renderMode != RenderMode.ScreenSpaceCamera) continue;
                canvas.TryGetComponent<CanvasScaler>(out var scaler);
                var index = 0;
                while (index < exportCanvases.Count && exportCanvases[index].canvas != canvas) index++;
                if (index == exportCanvases.Count || exportCanvases[index].scaler != scaler)
                {
                    if (index < exportCanvases.Count) RestoreCanvas(index);
                    exportCanvases.Add((canvas, scaler, canvas.scaleFactor, scaler != null && scaler.enabled));
                    dirty = true;
                }
                if (scaler == null) continue;
                var scale = ComputeCanvasScaleFactor(scaler, config.width, config.height);
                if (!scaler.enabled && Mathf.Approximately(canvas.scaleFactor, scale)) continue;
                scaler.enabled = false;
                canvas.scaleFactor = scale;
                dirty = true;
            }
            if (dirty) RefreshExportLayout();
        }

        private void RestoreCanvas(int index)
        {
            var state = exportCanvases[index];
            exportCanvases.RemoveAt(index);
            if (state.scaler != null) state.scaler.enabled = state.enabled;
            if (state.canvas != null) state.canvas.scaleFactor = state.scale;
        }

        private void RefreshExportLayout()
        {
            Canvas.ForceUpdateCanvases();
            if (cachedImageFactory != null) cachedImageFactory.RefreshBackSideLayout();
        }

        private void RestoreExportLayout()
        {
            if (exportCameras.Count == 0 && exportCanvases.Count == 0) return;
            foreach (var state in exportCameras)
            {
                if (state.camera == null) continue;
                state.camera.targetTexture = state.target;
                state.camera.orthographicSize = state.ortho;
            }
            exportCameras.Clear();
            while (exportCanvases.Count > 0) RestoreCanvas(exportCanvases.Count - 1);
            RefreshExportLayout();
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

        private void CaptureCurrentFrame()
        {
            var previous = RenderTexture.active;
            try
            {
                // Unity can skip automatic camera rendering when its window is hidden.
                foreach (var state in exportCameras)
                {
                    if (state.camera != null && state.camera.enabled) state.camera.Render();
                }
                var index = frameCount % resolveTargets.Length;
                var target = resolveTargets[index];
                // A camera rendering directly to a texture has Unity's bottom-up row order
                // even on D3D11. Flip once during the MSAA resolve for both readback paths.
                Graphics.Blit(captureRT, target, new Vector2(1f, -1f), new Vector2(0f, 1f));
                if (readbacks != null)
                {
                    readbacks[index] = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32);
                    pendingReadbacks++;
                }
                else
                {
                    QueueFrameSynchronously(target);
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private void QueueFrameSynchronously(RenderTexture target)
        {
            if (readbackTex == null)
                readbackTex = new Texture2D(config.width, config.height, TextureFormat.RGBA32, false);

            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                readbackTex.ReadPixels(new Rect(0, 0, config.width, config.height), 0, 0, false);
                QueueFrame(readbackTex.GetRawTextureData<byte>());
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private void DrainReadbacks(bool flush = false)
        {
            // queuedFrames is the oldest outstanding frame. Never reuse its slot before copying.
            while (pendingReadbacks > 0)
            {
                var request = readbacks[queuedFrames % readbacks.Length];
                if (!request.done && !request.hasError)
                {
                    if (!flush && pendingReadbacks < readbacks.Length) break;
                    request.WaitForCompletion();
                }
                if (request.hasError || !request.done)
                {
                    Debug.LogWarning($"[VideoExportController] 第 {queuedFrames} 帧异步回读失败，改用同步 ReadPixels 继续导出。");
                    // Each pending frame still owns its resolved target. Finish GPU access
                    // before reading those targets in FIFO order and reusing their slots.
                    AsyncGPUReadback.WaitAllRequests();
                    while (pendingReadbacks > 0)
                    {
                        QueueFrameSynchronously(resolveTargets[queuedFrames % resolveTargets.Length]);
                        pendingReadbacks--;
                    }
                    readbacks = null;
                    return;
                }
                QueueFrame(request.GetData<byte>());
                pendingReadbacks--;
            }
        }

        private void QueueFrame(Unity.Collections.NativeArray<byte> pixels)
        {
            if (pixels.Length != config.width * config.height * 4)
                throw new InvalidOperationException($"回读帧大小错误：{pixels.Length}");
            if (!bufferPool.TryTake(out var buffer)) buffer = new byte[pixels.Length];
            pixels.CopyTo(buffer);
            // A failed or stalled encoder no longer consumes the bounded queue.
            const long QueueStallTimeoutMs = 60_000;
            var stallWatch = Stopwatch.StartNew();
            while (!frameQueue.TryAdd(buffer, 100))
            {
                if (!string.IsNullOrEmpty(writerError)) throw new IOException(writerError);
                if (ffmpegVideoProc == null || ffmpegVideoProc.HasExited)
                    throw new IOException("FFmpeg 视频编码进程已意外退出。");
                if (stallWatch.ElapsedMilliseconds >= QueueStallTimeoutMs)
                    throw new IOException($"FFmpeg 视频编码队列阻塞超过 {QueueStallTimeoutMs / 1000} 秒，已中止导出。");
            }
            queuedFrames++;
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
                DrainReadbacks(flush: true);
                if (queuedFrames != frameCount)
                    throw new InvalidOperationException($"视频帧数 {queuedFrames} 与混音帧数 {frameCount} 不符。");
                frameQueue?.CompleteAdding();
                if (writerThread != null && writerThread.IsAlive && !writerThread.Join(30000))
                {
                    error = "等待 FFmpeg 写入剩余视频帧超时。";
                    return false;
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
                    // Flush async BeginErrorReadLine() callbacks before inspecting ffmpegVideoStderr.
                    ffmpegVideoProc.WaitForExit();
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
            string staged = null;
            try
            {
                var target = Path.GetFullPath(config.outputPath);
                var ext = Path.GetExtension(target);
                var isMp4OrMov = ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".mov", StringComparison.OrdinalIgnoreCase);
                var stageDir = !string.IsNullOrEmpty(tempDir) ? tempDir : Path.GetTempPath();
                Directory.CreateDirectory(stageDir);
                staged = Path.Combine(stageDir, $".__as_tmp_{Guid.NewGuid():N}{ext}");
                var videoCopyTag = (config.videoCodec == "h265" && isMp4OrMov) ? " -tag:v hvc1" : string.Empty;
                var faststartArg = isMp4OrMov ? " -movflags +faststart" : string.Empty;
                var args =
                    $"-y -loglevel warning -i {SafePathResolver.QuoteCommandArgument(tempVideoPath)} -i {SafePathResolver.QuoteCommandArgument(tempWavPath)} " +
                    $"-c:v copy{videoCopyTag} -c:a aac -b:a {config.audioBitrateKbps}k{faststartArg} -shortest {SafePathResolver.QuoteCommandArgument(staged)}";

                var psi = new ProcessStartInfo
                {
                    FileName = config.ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "无法启动 FFmpeg 封装进程。";
                        return false;
                    }
                    // Drain both pipes while waiting. A stalled encoder may never close either pipe.
                    var stderr = proc.StandardError.ReadToEndAsync();
                    var stdout = proc.StandardOutput.ReadToEndAsync();
                    if (!proc.WaitForExit(120_000))
                    {
                        try { proc.Kill(); }
                        catch (InvalidOperationException) when (proc.HasExited) { }
                        proc.WaitForExit(5_000);
                        error = "FFmpeg 封装超时。";
                        return false;
                    }
                    if (!Task.WaitAll(new Task[] { stderr, stdout }, 5_000))
                    {
                        error = "FFmpeg 封装进程已退出，但输出流未关闭。";
                        return false;
                    }
                    if (proc.ExitCode != 0)
                    {
                        error = $"exit code {proc.ExitCode}: {stderr.Result}";
                        return false;
                    }
                }

                if (!File.Exists(staged) || new FileInfo(staged).Length == 0)
                {
                    error = "FFmpeg 未生成有效的封装文件。";
                    return false;
                }
                CommitStagedOutputFile(staged, target);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (staged != null && File.Exists(staged)) DeleteMuxTemp(staged);
            }
        }

        private static void CommitStagedOutputFile(string staged, string target)
        {
            var sameVolume = string.Equals(
                Path.GetPathRoot(staged),
                Path.GetPathRoot(target),
                StringComparison.OrdinalIgnoreCase);

            if (sameVolume)
            {
                if (File.Exists(target))
                {
                    var backup = staged + ".bak";
                    try
                    {
                        File.Replace(staged, target, backup);
                    }
                    catch
                    {
                        if (!File.Exists(target) && File.Exists(backup)) File.Move(backup, target);
                        throw;
                    }
                    DeleteMuxTemp(backup);
                }
                else
                {
                    File.Move(staged, target);
                }
                return;
            }

            // Cross-volume fallback: stage near target only for the fast copy, then atomically replace.
            var targetDir = Path.GetDirectoryName(target);
            var localTmp = Path.Combine(targetDir, $".__as_copy_{Guid.NewGuid():N}{Path.GetExtension(target)}");
            try
            {
                File.Copy(staged, localTmp, overwrite: true);
                if (File.Exists(target))
                {
                    var backup = localTmp + ".bak";
                    try
                    {
                        File.Replace(localTmp, target, backup);
                    }
                    catch
                    {
                        if (!File.Exists(target) && File.Exists(backup)) File.Move(backup, target);
                        throw;
                    }
                    DeleteMuxTemp(backup);
                }
                else
                {
                    File.Move(localTmp, target);
                }
            }
            finally
            {
                if (File.Exists(localTmp)) DeleteMuxTemp(localTmp);
            }
        }

        private static void DeleteMuxTemp(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { Debug.LogWarning($"[VideoExportController] 临时文件清理失败：{ex.Message}"); }
        }

        private void WriteStatus(string phase, double progress, string message, string error = "")
        {
            if (config == null || string.IsNullOrWhiteSpace(config.statusPath)) return;
            var isTerminal = string.Equals(phase, "done", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(phase, "error", StringComparison.OrdinalIgnoreCase);
            var tmpPath = config.statusPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                var statusDir = Path.GetDirectoryName(Path.GetFullPath(config.statusPath));
                if (!string.IsNullOrEmpty(statusDir) && !Directory.Exists(statusDir))
                {
                    Directory.CreateDirectory(statusDir);
                }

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
                File.WriteAllText(tmpPath, json, Utf8NoBom);

                var maxAttempts = isTerminal ? 8 : 2;
                Exception lastEx = null;
                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    try
                    {
                        if (File.Exists(config.statusPath))
                        {
                            File.Replace(tmpPath, config.statusPath, null, true);
                        }
                        else
                        {
                            File.Move(tmpPath, config.statusPath);
                        }
                        lastEx = null;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        lastEx = ex;
                        if (attempt + 1 < maxAttempts)
                        {
                            Thread.Sleep(25 * (attempt + 1));
                        }
                    }
                }

                if (lastEx != null && isTerminal)
                {
                    Debug.LogWarning($"[VideoExportController] 写入终态 status 失败（{phase}）：{lastEx.Message}");
                }
            }
            catch (Exception ex)
            {
                if (isTerminal)
                {
                    Debug.LogWarning($"[VideoExportController] 写入终态 status 异常（{phase}）：{ex.Message}");
                }
            }
            finally
            {
                if (File.Exists(tmpPath))
                {
                    DeleteMuxTemp(tmpPath);
                }
            }
        }

        private void StopScenarioCapture()
        {
            if (frameClock == this) frameClock = null;
            Time.timeScale = 1f;
            RestoreUiEventSystemAfterExport();
            RestoreExportLayout();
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
            activeConfig = null;
            Application.Quit(1);
        }

        private void DisposeVideoEncoder()
        {
            if (pendingReadbacks > 0)
            {
                // Abort discards unfinished frames, but the GPU still owns their render targets.
                AsyncGPUReadback.WaitAllRequests();
                pendingReadbacks = 0;
            }
            readbacks = null;
            if (frameQueue != null && !frameQueue.IsAddingCompleted) frameQueue.CompleteAdding();

            try
            {
                if (ffmpegVideoProc != null && !ffmpegVideoProc.HasExited)
                {
                    ffmpegVideoProc.Kill();
                    ffmpegVideoProc.WaitForExit(3000);
                }
            }
            catch { }

            if (writerThread != null && writerThread.IsAlive) writerThread.Join(5000);
            writerThread = null;
            frameQueue?.Dispose();
            frameQueue = null;
            try { ffmpegVideoProc?.Dispose(); } catch { }
            ffmpegVideoProc = null;
            ffmpegVideoStdin = null;

            if (captureRT != null)
            {
                captureRT.Release();
                Destroy(captureRT);
                captureRT = null;
            }
            if (resolveTargets != null)
            {
                foreach (var target in resolveTargets)
                {
                    if (target == null) continue;
                    target.Release();
                    Destroy(target);
                }
                resolveTargets = null;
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
            activeConfig = null;
            StopScenarioCapture();
            OfflineAudioMixer.Abort();
            DisposeVideoEncoder();
            CleanupTempMedia();
        }
    }
}

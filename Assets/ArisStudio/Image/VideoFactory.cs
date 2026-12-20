using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArisStudio.Core;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;
using Debug = UnityEngine.Debug;

namespace ArisStudio.Image
{
    public class VideoFactory : MonoBehaviour, ISnappableStageModule
    {
        private const float FirstFrameRevealTimeoutSeconds = 0.5f;
        private const float PlaybackTimeoutSeconds = 15f;

        public DebugConsole debugConsole;

        private string videoDataPath;
        private readonly Dictionary<string, string> videoList = new Dictionary<string, string>();
        private readonly Dictionary<string, string> videoLocalPaths = new Dictionary<string, string>();

        private GameObject playerHost;
        private VideoPlayer videoPlayer;
        private AudioSource videoAudioSource;
        private float videoVolume = 1f;

        private const int MaxExportVideoAudioBytes = 128 * 1024 * 1024;
        private const int ExportVideoAudioExtractTimeoutMs = 15_000;
        private readonly object exportAudioLock = new object();
        private volatile bool isExtractingExportAudio;
        private CancellationTokenSource exportAudioCts;
        private float[] pendingExportVideoPcm;
        private bool pendingExportVideoAudioReady;
        private int exportAudioSession;

        private GameObject videoOverlay;
        private RawImage videoRawImage;
        private AspectRatioFitter aspectRatioFitter;
        private RenderTexture renderTexture;

        private Transform frontSideTransform;
        private Transform textAreaTransform;
        private Transform menuTransform;

        private bool isPlayPending;
        private bool pendingPlayAfterExportAudio;
        private bool waitingFirstFrame;
        private bool isPaused;
        private float firstFrameWaitDeadline;
        private float playbackDeadline;
        private long lastFrame;

        public bool HasActiveTransition => videoPlayer != null;
        public bool IsPreparing => isPlayPending || waitingFirstFrame || isExtractingExportAudio || pendingPlayAfterExportAudio;
        internal bool IsWaitingExportVideoAudio => isExtractingExportAudio || pendingPlayAfterExportAudio;

        public void SnapActiveTransitionsToEnd()
        {
            if (!HasActiveTransition)
            {
                return;
            }

            StopPlayback();
        }

        public void Configure(DebugConsole console)
        {
            debugConsole = console;
            EnsurePlayerAndOverlay();
        }

        private void Awake()
        {
            EnsurePlayerAndOverlay();
            SoundFactory.OnMasterAudioChanged += ApplyVideoAudioVolume;
            ApplyVideoAudioVolume();
        }

        private void Update()
        {
            if (videoPlayer == null) return;
            var now = Time.realtimeSinceStartup;

            if (pendingPlayAfterExportAudio)
            {
                if (isExtractingExportAudio)
                {
                    firstFrameWaitDeadline = now + FirstFrameRevealTimeoutSeconds;
                    playbackDeadline = now + PlaybackTimeoutSeconds;
                    return;
                }

                pendingPlayAfterExportAudio = false;
                FlushPendingExportVideoAudio();
                firstFrameWaitDeadline = now + FirstFrameRevealTimeoutSeconds;
                playbackDeadline = now + PlaybackTimeoutSeconds;
                if (!isPaused) videoPlayer.Play();
                return;
            }

            if (isExtractingExportAudio)
            {
                playbackDeadline = now + PlaybackTimeoutSeconds;
            }

            FlushPendingExportVideoAudio();
            if (waitingFirstFrame && !VideoExportController.IsActive && now >= firstFrameWaitDeadline)
            {
                waitingFirstFrame = false;
                if (videoOverlay != null && videoPlayer.isPlaying)
                    videoOverlay.SetActive(true);
            }

            if (isPaused) return;
            if (!isPlayPending && videoPlayer.frame > lastFrame)
            {
                lastFrame = videoPlayer.frame;
                playbackDeadline = now + PlaybackTimeoutSeconds;
            }

            if (now >= playbackDeadline)
            {
                debugConsole?.PrintLog("<color=red>Video playback timed out</color>");
                Debug.LogWarning("Scenario video playback timed out.");
                StopPlayback();
            }
        }

        private void OnDestroy()
        {
            SoundFactory.OnMasterAudioChanged -= ApplyVideoAudioVolume;
            StopPlayback();
            ReleaseRenderTexture();
        }

        private float ComputeEffectiveVideoVolume()
        {
            return SoundFactory.MasterMuted
                ? 0f
                : Mathf.Clamp01(videoVolume * SoundFactory.MasterVolume);
        }

        private void ApplyVideoAudioVolume()
        {
            var effective = ComputeEffectiveVideoVolume();
            if (videoAudioSource != null)
            {
                videoAudioSource.volume = effective;
            }
            if (OfflineAudioMixer.IsRecording)
            {
                OfflineAudioMixer.SetVideoAudioEffectiveGain(effective);
            }
        }

        private void CancelExportVideoAudioExtraction()
        {
            exportAudioSession++;
            isExtractingExportAudio = false;
            CancellationTokenSource cts;
            lock (exportAudioLock)
            {
                cts = exportAudioCts;
                exportAudioCts = null;
                pendingExportVideoPcm = null;
                pendingExportVideoAudioReady = false;
            }
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private void StartExportVideoAudioExtraction(string localPath)
        {
            CancelExportVideoAudioExtraction();
            var ffmpegPath = VideoExportController.ActiveFfmpegPath;
            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath) ||
                string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            {
                return;
            }

            var session = ++exportAudioSession;
            var cts = new CancellationTokenSource();
            var token = cts.Token;
            lock (exportAudioLock)
            {
                exportAudioCts = cts;
                pendingExportVideoPcm = null;
                pendingExportVideoAudioReady = false;
            }
            isExtractingExportAudio = true;

            Task.Run(() =>
            {
                float[] pcm = null;
                Process proc = null;
                try
                {
                    var args = $"-v error -i {SafePathResolver.QuoteCommandArgument(localPath)} -vn -ac 2 -ar 48000 -f f32le pipe:1";
                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    proc = Process.Start(psi);
                    if (proc != null)
                    {
                        var reachedCap = false;
                        var timedOut = false;
                        using var timeoutCts = new CancellationTokenSource(ExportVideoAudioExtractTimeoutMs);
                        using var reg = token.Register(() =>
                        {
                            try { if (!proc.HasExited) proc.Kill(); } catch { }
                        });
                        using var timeoutReg = timeoutCts.Token.Register(() =>
                        {
                            timedOut = true;
                            try { if (!proc.HasExited) proc.Kill(); } catch { }
                        });
                        var stderrTask = proc.StandardError.ReadToEndAsync();
                        using var ms = new MemoryStream();
                        var buf = new byte[32768];
                        var stdout = proc.StandardOutput.BaseStream;
                        int read;
                        while (!token.IsCancellationRequested &&
                               !timedOut &&
                               (read = stdout.Read(buf, 0, buf.Length)) > 0)
                        {
                            var allowed = Math.Min(read, MaxExportVideoAudioBytes - (int)ms.Length);
                            if (allowed > 0) ms.Write(buf, 0, allowed);
                            if (ms.Length >= MaxExportVideoAudioBytes)
                            {
                                reachedCap = true;
                                break;
                            }
                        }
                        if (reachedCap || timedOut)
                        {
                            try { if (!proc.HasExited) proc.Kill(); } catch { }
                        }
                        if (!proc.WaitForExit(3000))
                        {
                            try { proc.Kill(); proc.WaitForExit(1000); } catch { }
                        }
                        var stderrText = string.Empty;
                        try
                        {
                            if (stderrTask.Wait(1000)) stderrText = stderrTask.Result;
                        }
                        catch { }

                        if (!token.IsCancellationRequested)
                        {
                            if (reachedCap)
                            {
                                Debug.LogWarning($"[VideoFactory] Export audio extraction hit {MaxExportVideoAudioBytes / (1024 * 1024)} MiB cap for '{Path.GetFileName(localPath)}'; using truncated PCM.");
                            }
                            else if (timedOut)
                            {
                                Debug.LogWarning($"[VideoFactory] Export audio extraction timed out after {ExportVideoAudioExtractTimeoutMs}ms for '{Path.GetFileName(localPath)}'.");
                            }
                            else if (proc.ExitCode != 0 &&
                                     (string.IsNullOrEmpty(stderrText) ||
                                      stderrText.IndexOf("does not contain any stream", StringComparison.OrdinalIgnoreCase) < 0))
                            {
                                Debug.LogWarning($"[VideoFactory] Export audio extraction failed (exit={proc.ExitCode}) for '{Path.GetFileName(localPath)}': {stderrText?.Trim()}");
                            }

                            if ((proc.ExitCode == 0 || reachedCap) && !timedOut && ms.Length >= 8)
                            {
                                var raw = ms.ToArray();
                                var floatCount = (raw.Length / 8) * 2; // align to stereo f32 frames
                                if (floatCount > 0)
                                {
                                    pcm = new float[floatCount];
                                    Buffer.BlockCopy(raw, 0, pcm, 0, floatCount * 4);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        Debug.LogWarning($"[VideoFactory] Export audio extraction skipped: {ex.Message}");
                    }
                }
                finally
                {
                    try { proc?.Dispose(); } catch { }
                    lock (exportAudioLock)
                    {
                        if (ReferenceEquals(exportAudioCts, cts))
                        {
                            exportAudioCts = null;
                        }
                        if (session == exportAudioSession && !token.IsCancellationRequested)
                        {
                            pendingExportVideoPcm = pcm;
                            pendingExportVideoAudioReady = true;
                        }
                    }
                    try { cts.Dispose(); } catch { }
                    if (session == exportAudioSession)
                    {
                        isExtractingExportAudio = false;
                    }
                }
            });
        }

        private void FlushPendingExportVideoAudio()
        {
            if (!OfflineAudioMixer.IsRecording) return;
            float[] pcm = null;
            var ready = false;
            lock (exportAudioLock)
            {
                if (pendingExportVideoAudioReady)
                {
                    ready = true;
                    pcm = pendingExportVideoPcm;
                    pendingExportVideoPcm = null;
                    pendingExportVideoAudioReady = false;
                }
            }
            if (ready && pcm != null && pcm.Length > 0)
            {
                OfflineAudioMixer.SetVideoAudio(pcm, 2, 48000, ComputeEffectiveVideoVolume());
                if (isPaused) OfflineAudioMixer.PauseVideoAudio();
            }
        }

        public void SetVideoDataPath(string rootPath)
        {
            videoDataPath = BuildPath(rootPath, "Video");
        }

        public void Initialize()
        {
            StopPlayback();
            ReleaseRenderTexture();
            videoList.Clear();
            videoLocalPaths.Clear();
            videoVolume = 1f;
            ApplyVideoAudioVolume();
        }

        public void ResetForHotPreview()
        {
            StopPlayback();
            videoVolume = 1f;
            ApplyVideoAudioVolume();
        }

        public bool HasLoadedVideo(string id)
        {
            return !string.IsNullOrEmpty(id) && videoList.ContainsKey(id);
        }

        public void InvalidateLoadedVideo(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            videoList.Remove(id);
            videoLocalPaths.Remove(id);
        }

        public void LoadVideo(string id, string relPath)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(relPath)) return;

            if (!SafePathResolver.TryResolveMedia(videoDataPath, relPath, out var resolvedUri, out var localPath, out var err))
            {
                debugConsole?.PrintLog($"<color=red>Invalid video path '{relPath}': {err}</color>");
                return;
            }

            videoList[id] = resolvedUri;
            if (!string.IsNullOrEmpty(localPath)) videoLocalPaths[id] = localPath;
            else videoLocalPaths.Remove(id);
            debugConsole?.PrintLog($"Load Video: <color=lime>{relPath}</color>");
        }

        public bool VideoCommand(string commandText, Func<bool> allowPause = null)
        {
            if (string.IsNullOrEmpty(commandText)) return false;
            var tokens = commandText.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return false;

            EnsurePlayerAndOverlay();

            switch (tokens[1].ToLowerInvariant())
            {
                case "play":
                    return HandlePlay(tokens);

                case "pause":
                    if (videoPlayer != null && videoPlayer.isPlaying && (allowPause == null || allowPause()))
                    {
                        isPaused = true;
                        videoPlayer.Pause();
                        OfflineAudioMixer.PauseVideoAudio();
                    }
                    break;

                case "resume":
                    if (videoPlayer != null && videoPlayer.isPrepared)
                    {
                        isPaused = false;
                        playbackDeadline = Time.realtimeSinceStartup + PlaybackTimeoutSeconds;
                        if (!waitingFirstFrame && videoOverlay != null) videoOverlay.SetActive(true);
                        videoPlayer.Play();
                        OfflineAudioMixer.ResumeVideoAudio();
                    }
                    break;

                case "stop":
                case "hide":
                    StopPlayback();
                    break;

                case "v":
                case "vol":
                    if (tokens.Length >= 3 && float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
                    {
                        videoVolume = Mathf.Clamp01(vol);
                        ApplyVideoAudioVolume();
                    }
                    break;
            }
            return false;
        }

        private bool HandlePlay(string[] tokens)
        {
            StopPlayback();
            if (tokens.Length < 3) return false;
            var id = tokens[2];
            if (!videoList.TryGetValue(id, out var url) || string.IsNullOrEmpty(url))
            {
                debugConsole?.PrintLog($"<color=red>Video not loaded: {id}</color>");
                return false;
            }

            var full = false;
            for (var i = 3; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("full", StringComparison.OrdinalIgnoreCase)) full = true;
            }

            SetOverlayLayer(full);

            // Give each request its own callback source, including consecutive plays of the same URL.
            var sessionHost = new GameObject("ScenarioVideoPlayer");
            sessionHost.transform.SetParent(playerHost.transform, false);
            videoPlayer = sessionHost.AddComponent<VideoPlayer>();
            videoPlayer.playOnAwake = false;
            videoPlayer.source = VideoSource.Url;
            videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            if (VideoExportController.IsActive)
            {
                // GameTime is driven by captureFramerate during export. No live DSP clock is used.
                videoPlayer.timeUpdateMode = VideoTimeUpdateMode.GameTime;
                videoPlayer.audioOutputMode = VideoAudioOutputMode.None;
                if (videoLocalPaths.TryGetValue(id, out var localPath))
                {
                    StartExportVideoAudioExtraction(localPath);
                }
            }
            else
            {
                videoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
                videoPlayer.controlledAudioTrackCount = 1;
                videoPlayer.EnableAudioTrack(0, true);
                videoPlayer.SetTargetAudioSource(0, videoAudioSource);
                ApplyVideoAudioVolume();
            }
            videoPlayer.prepareCompleted += OnVideoPrepared;
            videoPlayer.loopPointReached += OnVideoLoopPointReached;
            videoPlayer.errorReceived += OnVideoError;
            videoPlayer.frameReady += OnVideoFrameReady;
            isPlayPending = true;
            lastFrame = -1;
            playbackDeadline = Time.realtimeSinceStartup + PlaybackTimeoutSeconds;
            videoPlayer.url = url;
            videoPlayer.Prepare();
            return videoPlayer != null;
        }

        private void StopPlayback()
        {
            CancelExportVideoAudioExtraction();
            OfflineAudioMixer.StopVideoAudio();
            var player = videoPlayer;
            videoPlayer = null;
            isPlayPending = false;
            pendingPlayAfterExportAudio = false;
            waitingFirstFrame = false;
            isPaused = false;

            if (player != null)
            {
                player.prepareCompleted -= OnVideoPrepared;
                player.loopPointReached -= OnVideoLoopPointReached;
                player.errorReceived -= OnVideoError;
                player.frameReady -= OnVideoFrameReady;
                player.Stop();
                player.targetTexture = null;
                Destroy(player.gameObject);
            }
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }
        }

        private void OnVideoPrepared(VideoPlayer source)
        {
            if (source == null || source != videoPlayer || !isPlayPending) return;

            isPlayPending = false;

            var w = source.width > 0 ? (int)source.width : 1280;
            var h = source.height > 0 ? (int)source.height : 720;

            if (renderTexture == null || renderTexture.width != w || renderTexture.height != h)
            {
                ReleaseRenderTexture();
                renderTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
                renderTexture.Create();
            }

            ClearRenderTexture(renderTexture);

            source.targetTexture = renderTexture;
            if (videoRawImage != null)
            {
                videoRawImage.texture = renderTexture;
            }
            if (aspectRatioFitter != null)
            {
                aspectRatioFitter.aspectRatio = (float)w / h;
            }

            source.sendFrameReadyEvents = true;
            waitingFirstFrame = true;
            firstFrameWaitDeadline = Time.realtimeSinceStartup + FirstFrameRevealTimeoutSeconds;
            playbackDeadline = Time.realtimeSinceStartup + PlaybackTimeoutSeconds;
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }

            if (VideoExportController.IsActive && isExtractingExportAudio)
            {
                pendingPlayAfterExportAudio = true;
                return;
            }

            source.Play();
        }

        private void OnVideoFrameReady(VideoPlayer source, long frameIdx)
        {
            if (!waitingFirstFrame || source == null || source != videoPlayer) return;

            waitingFirstFrame = false;
            source.sendFrameReadyEvents = false;
            FlushPendingExportVideoAudio();
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(true);
            }
        }

        private void OnVideoLoopPointReached(VideoPlayer source)
        {
            if (source == null || source != videoPlayer) return;
            StopPlayback();
        }

        private void OnVideoError(VideoPlayer source, string message)
        {
            if (source == null || source != videoPlayer) return;
            debugConsole?.PrintLog($"<color=red>Video error: {message}</color>");
            Debug.LogWarning($"Scenario video failed: {message}");
            StopPlayback();
        }

        private void EnsurePlayerAndOverlay()
        {
            if (playerHost == null)
            {
                var existingHost = transform.Find("VideoPlayerHost");
                playerHost = existingHost != null ? existingHost.gameObject : new GameObject("VideoPlayerHost");
                playerHost.transform.SetParent(transform, false);

                videoAudioSource = playerHost.GetComponent<AudioSource>() ?? playerHost.AddComponent<AudioSource>();
                videoAudioSource.playOnAwake = false;

            }

            if (videoOverlay == null)
            {
                var frontSideGo = GameObject.Find("FrontSide");
                if (frontSideGo == null) return;

                frontSideTransform = frontSideGo.transform;
                textAreaTransform = frontSideTransform.Find("TextArea");
                menuTransform = frontSideTransform.Find("Menu");

                var existingOverlay = frontSideTransform.Find("VideoOverlay");
                if (existingOverlay != null)
                {
                    videoOverlay = existingOverlay.gameObject;
                    videoRawImage = videoOverlay.GetComponentInChildren<RawImage>(true);
                    aspectRatioFitter = videoOverlay.GetComponentInChildren<AspectRatioFitter>(true);
                }
                else
                {
                    videoOverlay = new GameObject(
                        "VideoOverlay",
                        typeof(RectTransform),
                        typeof(CanvasRenderer),
                        typeof(UnityEngine.UI.Image));
                    videoOverlay.transform.SetParent(frontSideTransform, false);

                    var overlayRt = videoOverlay.GetComponent<RectTransform>();
                    overlayRt.anchorMin = Vector2.zero;
                    overlayRt.anchorMax = Vector2.one;
                    overlayRt.offsetMin = Vector2.zero;
                    overlayRt.offsetMax = Vector2.zero;

                    var backdrop = videoOverlay.GetComponent<UnityEngine.UI.Image>();
                    backdrop.color = Color.black;
                    backdrop.raycastTarget = false;

                    var screenGo = new GameObject(
                        "VideoScreen",
                        typeof(RectTransform),
                        typeof(CanvasRenderer),
                        typeof(RawImage),
                        typeof(AspectRatioFitter));
                    screenGo.transform.SetParent(videoOverlay.transform, false);

                    var screenRt = screenGo.GetComponent<RectTransform>();
                    screenRt.anchorMin = Vector2.zero;
                    screenRt.anchorMax = Vector2.one;
                    screenRt.offsetMin = Vector2.zero;
                    screenRt.offsetMax = Vector2.zero;

                    videoRawImage = screenGo.GetComponent<RawImage>();
                    videoRawImage.color = Color.white;
                    videoRawImage.raycastTarget = false;

                    aspectRatioFitter = screenGo.GetComponent<AspectRatioFitter>();
                    aspectRatioFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;

                    SetOverlayLayer(false);
                    videoOverlay.SetActive(false);
                }
            }
        }

        private void SetOverlayLayer(bool full)
        {
            if (videoOverlay == null || frontSideTransform == null) return;

            var anchor = full ? menuTransform : textAreaTransform;
            if (anchor == null) return;

            var targetIdx = videoOverlay.transform.GetSiblingIndex();
            var anchorIdx = anchor.GetSiblingIndex();
            videoOverlay.transform.SetSiblingIndex(targetIdx < anchorIdx ? anchorIdx - 1 : anchorIdx);
        }

        private static void ClearRenderTexture(RenderTexture rt)
        {
            if (rt == null)
            {
                return;
            }

            var prevActive = RenderTexture.active;
            try
            {
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.black);
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        private void ReleaseRenderTexture()
        {
            if (videoPlayer != null)
            {
                videoPlayer.targetTexture = null;
            }
            if (videoRawImage != null)
            {
                videoRawImage.texture = null;
            }
            if (renderTexture != null)
            {
                if (RenderTexture.active == renderTexture)
                {
                    RenderTexture.active = null;
                }
                renderTexture.Release();
                RuntimeAssetRegistry.DestroyUnityObject(renderTexture);
                renderTexture = null;
            }
        }

        private static string BuildPath(string basePath, string relPath)
        {
            if (string.IsNullOrEmpty(basePath)) return relPath;

            if (basePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var cleanBase = basePath.Replace('\\', '/').TrimEnd('/');
                var cleanRel = relPath.Replace('\\', '/').TrimStart('/');
                return $"{cleanBase}/{cleanRel}";
            }

            var normalizedRel = relPath.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            return Path.Combine(basePath, normalizedRel);
        }
    }
}

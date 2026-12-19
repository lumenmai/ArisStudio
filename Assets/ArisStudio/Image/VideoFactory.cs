using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ArisStudio.Core;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace ArisStudio.Image
{
    public class VideoFactory : MonoBehaviour, ISnappableStageModule
    {
        private const float FirstFrameRevealTimeoutSeconds = 0.5f;
        private const float PlaybackTimeoutSeconds = 15f;

        public DebugConsole debugConsole;

        private string videoDataPath;
        private readonly Dictionary<string, string> videoList = new Dictionary<string, string>();

        private GameObject playerHost;
        private VideoPlayer videoPlayer;
        private AudioSource videoAudioSource;
        private float videoVolume = 1f;

        private GameObject videoOverlay;
        private RawImage videoRawImage;
        private AspectRatioFitter aspectRatioFitter;
        private RenderTexture renderTexture;

        private Transform frontSideTransform;
        private Transform textAreaTransform;
        private Transform menuTransform;

        private bool isPlayPending;
        private bool waitingFirstFrame;
        private bool isPaused;
        private float firstFrameWaitDeadline;
        private float playbackDeadline;
        private long lastFrame;

        public bool HasActiveTransition => videoPlayer != null;
        public bool IsPreparing => isPlayPending || waitingFirstFrame;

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
            if (waitingFirstFrame && now >= firstFrameWaitDeadline)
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

        private void ApplyVideoAudioVolume()
        {
            if (videoAudioSource == null) return;
            videoAudioSource.volume = SoundFactory.MasterMuted
                ? 0f
                : Mathf.Clamp01(videoVolume * SoundFactory.MasterVolume);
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
            videoVolume = 1f;
            ApplyVideoAudioVolume();
        }

        public bool HasLoadedVideo(string id)
        {
            return !string.IsNullOrEmpty(id) && videoList.ContainsKey(id);
        }

        public void LoadVideo(string id, string relPath)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(relPath)) return;

            if (!SafePathResolver.TryResolveMedia(videoDataPath, relPath, out var resolvedUri, out _, out var err))
            {
                debugConsole?.PrintLog($"<color=red>Invalid video path '{relPath}': {err}</color>");
                return;
            }

            videoList[id] = resolvedUri;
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
                    }
                    break;

                case "resume":
                    if (videoPlayer != null && videoPlayer.isPrepared)
                    {
                        isPaused = false;
                        playbackDeadline = Time.realtimeSinceStartup + PlaybackTimeoutSeconds;
                        if (!waitingFirstFrame && videoOverlay != null) videoOverlay.SetActive(true);
                        videoPlayer.Play();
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
            var player = videoPlayer;
            videoPlayer = null;
            isPlayPending = false;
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

            source.Play();
        }

        private void OnVideoFrameReady(VideoPlayer source, long frameIdx)
        {
            if (!waitingFirstFrame || source == null || source != videoPlayer) return;

            waitingFirstFrame = false;
            source.sendFrameReadyEvents = false;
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

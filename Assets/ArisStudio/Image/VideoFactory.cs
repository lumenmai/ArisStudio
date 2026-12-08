using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ArisStudio.Core;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace ArisStudio.Image
{
    public class VideoFactory : MonoBehaviour, ISnappableStageModule
    {
        private const float FirstFrameRevealTimeoutSeconds = 0.5f;

        public DebugConsole debugConsole;

        private string videoDataPath;
        private readonly Dictionary<string, string> videoList = new Dictionary<string, string>();

        private GameObject playerHost;
        private VideoPlayer videoPlayer;
        private AudioSource videoAudioSource;

        private GameObject videoOverlay;
        private RawImage videoRawImage;
        private AspectRatioFitter aspectRatioFitter;
        private RenderTexture renderTexture;

        private Transform frontSideTransform;
        private Transform textAreaTransform;
        private Transform menuTransform;

        private int sessionVersion;
        private int pendingPlaySessionVersion;
        private string pendingVideoId;
        private string pendingVideoUrl;
        private bool isPlayPending;
        private bool waitingFirstFrame;
        private float firstFrameWaitDeadline;

        public bool HasActiveTransition
        {
            get
            {
                if (videoPlayer == null || videoPlayer.isLooping)
                {
                    return false;
                }

                return isPlayPending || waitingFirstFrame || videoPlayer.isPlaying;
            }
        }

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
        }

        private void Update()
        {
            if (!waitingFirstFrame)
            {
                return;
            }

            if (pendingPlaySessionVersion != sessionVersion || videoPlayer == null)
            {
                waitingFirstFrame = false;
                return;
            }

            if (Time.realtimeSinceStartup >= firstFrameWaitDeadline)
            {
                waitingFirstFrame = false;
                if (videoOverlay != null && videoPlayer.isPlaying)
                {
                    videoOverlay.SetActive(true);
                }
            }
        }

        private void OnDestroy()
        {
            BumpSessionVersion();
            isPlayPending = false;
            waitingFirstFrame = false;
            pendingVideoId = null;
            pendingVideoUrl = null;

            if (videoPlayer != null)
            {
                videoPlayer.prepareCompleted -= OnVideoPrepared;
                videoPlayer.loopPointReached -= OnVideoLoopPointReached;
                videoPlayer.errorReceived -= OnVideoError;
                videoPlayer.frameReady -= OnVideoFrameReady;
            }

            ReleaseRenderTexture();
        }

        public void SetVideoDataPath(string rootPath)
        {
            videoDataPath = BuildPath(rootPath, "Video");
        }

        public void Initialize()
        {
            BumpSessionVersion();
            isPlayPending = false;
            waitingFirstFrame = false;
            pendingVideoId = null;
            pendingVideoUrl = null;

            if (videoPlayer != null)
            {
                videoPlayer.Stop();
                videoPlayer.targetTexture = null;
            }

            if (videoRawImage != null)
            {
                videoRawImage.texture = null;
            }

            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }

            ReleaseRenderTexture();
            videoList.Clear();
        }

        public bool HasLoadedVideo(string id)
        {
            return !string.IsNullOrEmpty(id) && videoList.ContainsKey(id);
        }

        public void LoadVideo(string id, string relPath)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(relPath)) return;

            if (!SafePathResolver.TryResolveUnderRoot(videoDataPath, relPath, out var resolvedUri, out _, out var err))
            {
                debugConsole?.PrintLog($"<color=red>Invalid video path '{relPath}': {err}</color>");
                return;
            }

            videoList[id] = resolvedUri;
            debugConsole?.PrintLog($"Load Video: <color=lime>{relPath}</color>");
        }

        public void VideoCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            EnsurePlayerAndOverlay();

            switch (tokens[1])
            {
                case "play":
                    HandlePlay(tokens);
                    break;

                case "pause":
                    if (videoPlayer != null && videoPlayer.isPlaying)
                    {
                        videoPlayer.Pause();
                    }
                    break;

                case "resume":
                    if (videoPlayer != null && videoPlayer.isPrepared)
                    {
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
                        if (videoAudioSource != null)
                        {
                            videoAudioSource.volume = Mathf.Clamp01(vol);
                        }
                    }
                    break;
            }
        }

        private void HandlePlay(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var id = tokens[2];
            if (!videoList.TryGetValue(id, out var url) || string.IsNullOrEmpty(url))
            {
                debugConsole?.PrintLog($"<color=red>Video not loaded: {id}</color>");
                return;
            }

            var loop = false;
            var full = false;
            for (var i = 3; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("loop", StringComparison.OrdinalIgnoreCase)) loop = true;
                else if (tokens[i].Equals("full", StringComparison.OrdinalIgnoreCase)) full = true;
            }

            SetOverlayLayer(full);

            if (videoPlayer == null) return;

            var playSession = BumpSessionVersion();
            pendingPlaySessionVersion = playSession;
            pendingVideoId = id;
            pendingVideoUrl = url;
            isPlayPending = true;
            waitingFirstFrame = false;

            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }

            videoPlayer.Stop();
            videoPlayer.isLooping = loop;
            videoPlayer.sendFrameReadyEvents = true;
            videoPlayer.url = url;
            videoPlayer.Prepare();
        }

        private void StopPlayback()
        {
            BumpSessionVersion();
            isPlayPending = false;
            waitingFirstFrame = false;
            pendingVideoId = null;
            pendingVideoUrl = null;

            if (videoPlayer != null)
            {
                videoPlayer.Stop();
            }
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }
        }

        private void OnVideoPrepared(VideoPlayer source)
        {
            if (source == null || !isPlayPending) return;
            if (pendingPlaySessionVersion != sessionVersion) return;
            if (string.IsNullOrEmpty(pendingVideoId) ||
                !videoList.TryGetValue(pendingVideoId, out var registeredUrl) ||
                !string.Equals(registeredUrl, pendingVideoUrl, StringComparison.Ordinal) ||
                !string.Equals(source.url, pendingVideoUrl, StringComparison.Ordinal))
            {
                return;
            }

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
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(false);
            }

            source.Play();
        }

        private void OnVideoFrameReady(VideoPlayer source, long frameIdx)
        {
            if (!waitingFirstFrame || source == null) return;
            if (pendingPlaySessionVersion != sessionVersion) return;
            if (!string.IsNullOrEmpty(pendingVideoUrl) &&
                !string.Equals(source.url, pendingVideoUrl, StringComparison.Ordinal))
            {
                return;
            }

            waitingFirstFrame = false;
            if (videoOverlay != null)
            {
                videoOverlay.SetActive(true);
            }
        }

        private void OnVideoLoopPointReached(VideoPlayer source)
        {
            if (source == null || source.isLooping)
            {
                return;
            }

            if (!string.IsNullOrEmpty(pendingVideoUrl) &&
                !string.Equals(source.url, pendingVideoUrl, StringComparison.Ordinal))
            {
                return;
            }

            StopPlayback();
        }

        private void OnVideoError(VideoPlayer source, string message)
        {
            debugConsole?.PrintLog($"<color=red>Video error: {message}</color>");
            if (source != null &&
                !string.IsNullOrEmpty(pendingVideoUrl) &&
                !string.IsNullOrEmpty(source.url) &&
                !string.Equals(source.url, pendingVideoUrl, StringComparison.Ordinal))
            {
                return;
            }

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

                videoPlayer = playerHost.GetComponent<VideoPlayer>() ?? playerHost.AddComponent<VideoPlayer>();
                videoPlayer.playOnAwake = false;
                videoPlayer.renderMode = VideoRenderMode.RenderTexture;
                videoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
                videoPlayer.controlledAudioTrackCount = 1;
                videoPlayer.EnableAudioTrack(0, true);
                videoPlayer.SetTargetAudioSource(0, videoAudioSource);
                videoPlayer.sendFrameReadyEvents = true;

                videoPlayer.prepareCompleted -= OnVideoPrepared;
                videoPlayer.loopPointReached -= OnVideoLoopPointReached;
                videoPlayer.errorReceived -= OnVideoError;
                videoPlayer.frameReady -= OnVideoFrameReady;

                videoPlayer.prepareCompleted += OnVideoPrepared;
                videoPlayer.loopPointReached += OnVideoLoopPointReached;
                videoPlayer.errorReceived += OnVideoError;
                videoPlayer.frameReady += OnVideoFrameReady;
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

        private int BumpSessionVersion()
        {
            unchecked
            {
                sessionVersion++;
                if (sessionVersion <= 0)
                {
                    sessionVersion = 1;
                }
            }
            return sessionVersion;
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

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace ArisStudio.Image
{
    public class ImageFactory : MonoBehaviour, ISnappableStageModule
    {
        private const string BgAssetScope = "Image.Bg";
        private const string CoverAssetScope = "Image.Cover";

        public DebugConsole debugConsole;

        [Header("Background")] public RawImage backgroundImage;
        public ImageShake bgShake;

        [Header("Cover")] public RawImage coverImage;

        private string backgroundDataPath, coverDataPath;

        private float bgShowTimer;
        private const float BgChangeShowTime = 0.5f;
        private bool bgShowing, bgHiding, bgHidden;
        private float bgHideFrom;

        // Fades own visibility only. The two author channels survive hiding and
        // can be interrupted independently, including while a cover scales in.
        private sealed class ImageAppearance
        {
            internal float Alpha = 1, Light = 1, Visibility = 1;
            internal void Render(RawImage image) => image.color = new Color(Light, Light, Light, Alpha * Visibility);
        }

        private sealed class PropertyTween
        {
            internal RawImage Image;
            internal bool Light;
            internal float From, To, Elapsed, Seconds;
        }

        private readonly Dictionary<RawImage, ImageAppearance> appearances = new Dictionary<RawImage, ImageAppearance>();
        private readonly List<PropertyTween> properties = new List<PropertyTween>();
        internal bool HasOpacity => properties.Count != 0;

        private ImageAppearance Appearance(RawImage image)
        {
            if (!appearances.TryGetValue(image, out var state)) appearances[image] = state = new ImageAppearance();
            return state;
        }

        private void CancelProperties(RawImage image, bool? light = null)
        {
            for (int i = properties.Count - 1; i >= 0; --i)
                if (properties[i].Image == image && (!light.HasValue || properties[i].Light == light)) properties.RemoveAt(i);
        }

        // Hot preview reuses textures, but starts a new script with fresh author values.
        internal void ResetPreviewBackground()
        {
            ResetAppearance(backgroundImage);
            ImageCommand("bg hideD");
            ResetBgTransform(0f);
        }

        private void ResetAppearance(RawImage image)
        {
            CancelProperties(image);
            appearances.Remove(image);
        }

        private void SetVisibility(RawImage image, float value)
        {
            var state = Appearance(image);
            state.Visibility = value;
            state.Render(image);
        }

        private void ApplyProperty(RawImage image, bool light, float value)
        {
            var state = Appearance(image);
            if (light) state.Light = value;
            else state.Alpha = value;
            state.Render(image);
        }

        internal void AdvanceOpacity(float delta)
        {
            for (int i = properties.Count - 1; i >= 0; --i)
            {
                var tween = properties[i];
                tween.Elapsed += delta;
                if (tween.Image != null)
                    ApplyProperty(tween.Image, tween.Light, Mathf.Lerp(tween.From, tween.To, tween.Elapsed / tween.Seconds));
                if (tween.Image == null || tween.Elapsed >= tween.Seconds) properties.RemoveAt(i);
            }
        }

        internal void FinishOpacity() { AdvanceOpacity(float.MaxValue); AdvancePictures(float.MaxValue); }

        private void SetImageProperty(string[] args, bool bg)
        {
            int index = bg ? 2 : 3;
            float seconds = 0f;
            if (args.Length <= index || args.Length > index + 2 ||
                !TryParseFloat(args[index], out var value) || !(value >= 0f && value <= 1f) ||
                (args.Length > index + 1 && (!TryParseFloat(args[index + 1], out seconds) ||
                                             !(seconds >= 0f && seconds <= float.MaxValue)))) return;
            if (bg && bgCrossfadeCoroutine != null)
            {
                var texture = bgCrossfadeTargetTexture;
                StopBgCrossfade(true);
                if (texture != null)
                {
                    backgroundImage.texture = texture;
                    backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(texture.width, texture.height);
                    backgroundImage.color = Color.white;
                }
            }
            var target = bg ? backgroundImage : ResolveCoverTarget(args[2]);
            if (target == null || target.texture == null || !target.gameObject.activeSelf ||
                (bg && bgHidden) || (!bg && coverFadeTargets.TryGetValue(target, out var fade) && fade.hideOnEnd))
            {
                Debug.LogWarning(bg ? "bg alpha: no visible background" : "cover alpha: no visible cover " + args[2]);
                return;
            }
            bool light = args[1] == "hl";
            CancelProperties(target, light);
            var state = Appearance(target);
            if (seconds == 0f) ApplyProperty(target, light, value);
            else properties.Add(new PropertyTween { Image = target, Light = light,
                From = light ? state.Light : state.Alpha, To = value, Seconds = seconds });
        }

        private RawImage bgOverlayImage;
        private RawImage stagedOverlap;
        private Material stagedOverlapMaterial;
        private readonly Dictionary<string, object> backgroundLoads = new Dictionary<string, object>();
        private Texture2D bgCrossfadeTargetTexture;
        private Coroutine bgCrossfadeCoroutine;
        private Coroutine bgScaleCoroutine;
        private Coroutine bgScrollCoroutine;
        private Vector3 bgScaleTarget = Vector3.one;
        private Vector2 bgScrollTargetLogical = Vector2.zero;
        private Material bgFilterMaterial;

        private const float DefaultBgTransformDuration = 1.0f;
        private const float OfficialBgDesignWidth = 3162f;
        private const float OfficialBgDesignHeight = 2222f;
        private const float OfficialBgMaxExtenderRatio = 13f / 6f;
        private Vector3 defaultBgScale = Vector3.one;
        private Vector2 currentBgScrollLogical;
        private Vector2 currentBgScrollOffset;
        private Vector3 defaultBgShakeLocalPos;
        private bool bgShakeDefaultsCaptured;
        private bool wasBgShaking;
        private bool bgDefaultsCaptured;
        private RectTransform backSideCanvasRect;
        private Vector2 lastBackSideCanvasSize = Vector2.zero;
        private BgSprFactory bgSprFactoryCache;
        internal ScreenEffect.CameraController cameraController;

        private static readonly int BgGrayProp = Shader.PropertyToID("_Gray");
        private static readonly int BgSepiaProp = Shader.PropertyToID("_Sepia");
        private static readonly int BgBlurProp = Shader.PropertyToID("_Blur");
        private static readonly int BgTintColorProp = Shader.PropertyToID("_TintColor");

        private const float DefaultCoverFadeDuration = 0.22f;
        private const float OfficialViewportWidth = 2960f;
        private const float OfficialViewportHeight = 1440f;
        // FrontUI/ImagePopup/PopupImage: pos=(0,174,0); UITexture.MakePixelPerfect() resets prefab scale (1.13) to (1,1,1).
        private const float OfficialCoverCenterYNgui = 174f;
        private Vector2 defaultCoverAnchoredPos;
        private Vector3 defaultCoverScale = Vector3.one;
        private bool coverDefaultsCaptured;
        private RectTransform cachedCoverCanvasRect;
        private bool coverCanvasRectSearched;
        private float lastCoverFit = -1f;
        private string primaryCoverId;

        private struct CoverFadeTarget
        {
            public float toAlpha;
            public Vector3 toScale;
            public bool hideOnEnd;
            public bool scaleTakenOver;
        }

        Dictionary<string, Texture2D> backgroundList = new Dictionary<string, Texture2D>();
        Dictionary<string, Texture2D> coverList = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly InFlightAssetLoads coverLoadTokens = new InFlightAssetLoads();
        internal bool IsCoverLoading(string id) => coverLoadTokens.Contains(id);
        readonly Dictionary<string, RawImage> activeCovers = new Dictionary<string, RawImage>();
        readonly Dictionary<RawImage, Vector2> coverAuthorOffsets = new Dictionary<RawImage, Vector2>();
        readonly Dictionary<RawImage, Coroutine> coverFadeCoroutines = new Dictionary<RawImage, Coroutine>();
        readonly Dictionary<RawImage, Coroutine> coverMoveCoroutines = new Dictionary<RawImage, Coroutine>();
        readonly Dictionary<RawImage, Coroutine> coverScaleCoroutines = new Dictionary<RawImage, Coroutine>();
        readonly Dictionary<RawImage, CoverFadeTarget> coverFadeTargets = new Dictionary<RawImage, CoverFadeTarget>();
        readonly Dictionary<RawImage, Vector2> coverMoveTargets = new Dictionary<RawImage, Vector2>();
        readonly Dictionary<RawImage, Vector3> coverScaleTweenTargets = new Dictionary<RawImage, Vector3>();
        readonly Dictionary<RawImage, Vector3> coverTargetScales = new Dictionary<RawImage, Vector3>();

        public bool HasActiveTransition =>
            HasOpacity || PicturesMoving ||
            bgShowing ||
            bgHiding ||
            bgCrossfadeCoroutine != null ||
            bgScaleCoroutine != null ||
            bgScrollCoroutine != null ||
            (bgShake != null && bgShake.IsShaking) ||
            coverFadeCoroutines.Count > 0 ||
            coverMoveCoroutines.Count > 0 ||
            coverScaleCoroutines.Count > 0;

        public void SnapActiveTransitionsToEnd() => SnapActiveTransitionsToEnd(false);

        internal void SnapActiveTransitionsToEnd(bool keepBackgroundFade)
        {
            if (bgCrossfadeCoroutine != null)
            {
                StopCoroutine(bgCrossfadeCoroutine);
                bgCrossfadeCoroutine = null;
                if (backgroundImage != null && bgCrossfadeTargetTexture != null)
                {
                    backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgCrossfadeTargetTexture.width, bgCrossfadeTargetTexture.height);
                    backgroundImage.texture = bgCrossfadeTargetTexture;
                    backgroundImage.color = Color.white;
                }
                bgCrossfadeTargetTexture = null;
                if (bgOverlayImage != null)
                {
                    bgOverlayImage.gameObject.SetActive(false);
                    bgOverlayImage.texture = null;
                }
            }

            if (!keepBackgroundFade) { FinishBackgroundFade(); FinishOpacity(); }

            if (bgScaleCoroutine != null)
            {
                StopCoroutine(bgScaleCoroutine);
                bgScaleCoroutine = null;
                ApplyBgScale(bgScaleTarget);
            }

            if (bgScrollCoroutine != null)
            {
                StopCoroutine(bgScrollCoroutine);
                bgScrollCoroutine = null;
                ApplyBgScrollLogicalOffset(bgScrollTargetLogical);
            }

            if (bgShake != null && bgShake.IsShaking)
            {
                bgShake.StopShake();
                wasBgShaking = false;
                SyncBgTransformToBgSpr();
            }

            if (coverMoveCoroutines.Count > 0)
            {
                var moveKeys = new List<RawImage>(coverMoveCoroutines.Keys);
                for (var i = 0; i < moveKeys.Count; i++)
                {
                    var target = moveKeys[i];
                    if (coverMoveCoroutines.TryGetValue(target, out var routine) && routine != null)
                    {
                        StopCoroutine(routine);
                    }
                    if (target != null && coverMoveTargets.TryGetValue(target, out var dest))
                    {
                        target.rectTransform.anchoredPosition = dest;
                    }
                }
                coverMoveCoroutines.Clear();
                coverMoveTargets.Clear();
            }

            if (coverFadeCoroutines.Count > 0)
            {
                var fadeKeys = new List<RawImage>(coverFadeCoroutines.Keys);
                for (var i = 0; i < fadeKeys.Count; i++)
                {
                    var target = fadeKeys[i];
                    if (coverFadeCoroutines.TryGetValue(target, out var routine) && routine != null)
                    {
                        StopCoroutine(routine);
                    }
                    if (target != null && coverFadeTargets.TryGetValue(target, out var endState))
                    {
                        SetVisibility(target, endState.toAlpha);
                        if (!endState.scaleTakenOver) target.rectTransform.localScale = endState.toScale;
                        if (endState.hideOnEnd)
                        {
                            FinishCoverHide(target);
                            target.color = Color.white;
                        }
                    }
                }
                coverFadeCoroutines.Clear();
                coverFadeTargets.Clear();
            }

            if (coverScaleCoroutines.Count > 0)
            {
                var scaleKeys = new List<RawImage>(coverScaleCoroutines.Keys);
                for (var i = 0; i < scaleKeys.Count; i++)
                {
                    var target = scaleKeys[i];
                    if (coverScaleCoroutines.TryGetValue(target, out var routine) && routine != null)
                    {
                        StopCoroutine(routine);
                    }
                    if (target != null && coverScaleTweenTargets.TryGetValue(target, out var destScale))
                    {
                        target.rectTransform.localScale = destScale;
                    }
                }
                coverScaleCoroutines.Clear();
                coverScaleTweenTargets.Clear();
            }
        }

        private void Awake()
        {
            CaptureBgDefaults();
            CaptureCoverDefaults();
        }

        private void OnDestroy()
        {
            ClearPictures();
            ClearStagedOverlap();
            if (stagedOverlap != null) Destroy(stagedOverlap.gameObject);
            if (stagedOverlapMaterial != null) Destroy(stagedOverlapMaterial);
            StopAllCoroutines();
            bgCrossfadeCoroutine = null;
            bgScaleCoroutine = null;
            bgScrollCoroutine = null;
            bgCrossfadeTargetTexture = null;
            properties.Clear();
            appearances.Clear();
            bgHidden = true;
            coverFadeCoroutines.Clear();
            coverMoveCoroutines.Clear();
            coverScaleCoroutines.Clear();
            coverFadeTargets.Clear();
            coverMoveTargets.Clear();
            coverScaleTweenTargets.Clear();

            if (backgroundImage != null) backgroundImage.texture = null;
            if (bgOverlayImage != null) bgOverlayImage.texture = null;
            if (coverImage != null) coverImage.texture = null;
            foreach (var kv in activeCovers)
            {
                if (kv.Value != null) kv.Value.texture = null;
            }

            backgroundList.Clear();
            coverLoadTokens.Clear();
            coverList.Clear();
            RuntimeAssetRegistry.Shared.ClearScope(BgAssetScope);
            RuntimeAssetRegistry.Shared.ClearScope(CoverAssetScope);

            if (bgFilterMaterial != null)
            {
                Destroy(bgFilterMaterial);
                bgFilterMaterial = null;
            }
        }

        // ImageShake writes in Update. Sample its final transform before this frame renders.
        private void LateUpdate()
        {
            if (bgShake == null) return;
            var shaking = bgShake.IsShaking;
            if (shaking || wasBgShaking) SyncBgTransformToBgSpr();
            wasBgShaking = shaking;
        }

        private void Update()
        {
            CheckBackSideCanvasResize();
            CheckCoverCanvasResize();

            AdvancePictures(VideoExportController.ScenarioScaledDelta);
            if (HasOpacity) AdvanceOpacity(VideoExportController.ScenarioScaledDelta);
            if (bgShowing || bgHiding) AdvanceBackgroundFade(VideoExportController.ScenarioScaledDelta);
        }

        // A replay advances only explicit waits. ImageCommand("bg change ...") stops
        // the fade without altering its current color, exactly as during normal playback.
        internal bool HasBackgroundFade => bgShowing || bgHiding;

        internal void ReplayBackgroundWait(float seconds)
        {
            var delta = ScenarioAdvanceRules.ReplayWaitSeconds(seconds, VideoExportController.ExportFrameRate);
            if (HasBackgroundFade) AdvanceBackgroundFade(delta);
        }

        private void AdvanceBackgroundFade(float delta)
        {
            bgShowTimer += delta;
            if (bgShowTimer >= BgChangeShowTime)
            {
                FinishBackgroundFade();
                return;
            }
            var progress = Mathf.Clamp01(bgShowTimer / BgChangeShowTime);
            SetVisibility(backgroundImage, bgShowing ? progress : bgHideFrom * (1f - progress));
        }

        internal void FinishBackgroundFade()
        {
            if (!bgShowing && !bgHiding) return;
            bgHidden = bgHiding;
            if (backgroundImage != null)
                SetVisibility(backgroundImage, bgShowing ? 1f : 0f);
            FreezeBackgroundFade();
        }

        internal void FreezeBackgroundFade()
        {
            bgShowing = bgHiding = false;
            bgShowTimer = 0f;
        }

        public void SetImageDataPath(string rootPath)
        {
            var imageDataPath = Path.Combine(rootPath, "Image");
            backgroundDataPath = Path.Combine(imageDataPath, "Background");
            coverDataPath = Path.Combine(imageDataPath, "Cover");
        }

        public void Initialize()
        {
            ClearPictures();
            activePreloadCount = 0;
            backgroundLoads.Clear();
            ClearStagedOverlap();
            StopAllCoroutines();
            bgCrossfadeCoroutine = null;
            bgScaleCoroutine = null;
            bgScrollCoroutine = null;
            bgCrossfadeTargetTexture = null;
            properties.Clear();
            appearances.Clear();
            bgHidden = true;
            coverFadeCoroutines.Clear();
            coverMoveCoroutines.Clear();
            coverScaleCoroutines.Clear();
            coverFadeTargets.Clear();
            coverMoveTargets.Clear();
            coverScaleTweenTargets.Clear();

            CaptureBgDefaults();
            CaptureCoverDefaults();
            StopBgCrossfade(clearOverlay: true);
            ResetBgTransform(0f);
            ResetBgFilterState();
            bgShowing = false;
            bgHiding = false;
            bgShowTimer = 0f;

            if (backgroundImage != null)
            {
                backgroundImage.texture = null;
                backgroundImage.color = Color.black;
            }

            ClearAllCovers();
            if (coverImage != null)
            {
                coverImage.texture = null;
            }

            backgroundList.Clear();
            coverLoadTokens.Clear();
            coverList.Clear();
            RuntimeAssetRegistry.Shared.ClearScope(BgAssetScope);
            RuntimeAssetRegistry.Shared.ClearScope(CoverAssetScope);
        }

        public void SetBgFilterState(float gray, float sepia, float blur, Color tintColor)
        {
            var isInactive = gray <= 0.0001f &&
                             sepia <= 0.0001f &&
                             blur <= 0.0001f &&
                             tintColor.a <= 0.0001f;

            if (isInactive && bgFilterMaterial == null)
            {
                return;
            }

            EnsureBgFilterMaterial();
            if (bgFilterMaterial == null) return;

            bgFilterMaterial.SetFloat(BgGrayProp, Mathf.Clamp01(gray));
            bgFilterMaterial.SetFloat(BgSepiaProp, Mathf.Clamp01(sepia));
            bgFilterMaterial.SetFloat(BgBlurProp, Mathf.Max(0f, blur));
            bgFilterMaterial.SetColor(BgTintColorProp, tintColor);

            BindBgFilterMaterial();
        }

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            if (filter.HasValue) EnsureBgFilterMaterial();
            if (bgFilterMaterial == null) return;
            ScenarioColorFilter.Apply(bgFilterMaterial, filter);
            BindBgFilterMaterial();
        }

        private void BindBgFilterMaterial()
        {
            if (backgroundImage != null && backgroundImage.material != bgFilterMaterial)
            {
                backgroundImage.material = bgFilterMaterial;
            }
            if (bgOverlayImage != null && bgOverlayImage.material != bgFilterMaterial)
            {
                bgOverlayImage.material = bgFilterMaterial;
            }
            SyncStagedOverlapMaterial();
        }

        public void ResetBgFilterState()
        {
            if (bgFilterMaterial == null) return;
            bgFilterMaterial.SetFloat(BgGrayProp, 0f);
            bgFilterMaterial.SetFloat(BgSepiaProp, 0f);
            bgFilterMaterial.SetFloat(BgBlurProp, 0f);
            bgFilterMaterial.SetColor(BgTintColorProp, new Color(1f, 0f, 0f, 0f));
            SyncStagedOverlapMaterial();
        }

        private void EnsureBgFilterMaterial()
        {
            if (bgFilterMaterial != null) return;
            var shader = Resources.Load<Shader>("ArisStudioBgFilter") ?? Shader.Find("Hidden/ArisStudio/BgFilter");
            if (shader != null)
            {
                bgFilterMaterial = new Material(shader)
                {
                    name = "ArisStudioBgFilterMaterial",
                    hideFlags = HideFlags.HideAndDontSave
                };
                ResetBgFilterState();
            }
        }

        #region Load Image

        public bool HasLoadedBg(string id)
        {
            return !string.IsNullOrEmpty(id) && backgroundList.TryGetValue(id, out var tex) && tex != null;
        }

        public bool TryGetBackgroundTexture(string id, out Texture2D texture)
        {
            if (!string.IsNullOrEmpty(id))
            {
                if (backgroundList.TryGetValue(id, out texture) && texture != null)
                {
                    return true;
                }

                foreach (var kv in backgroundList)
                {
                    if (string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                    {
                        texture = kv.Value;
                        return true;
                    }
                }
            }

            texture = null;
            return false;
        }

        public bool HasLoadedCover(string id)
        {
            return !string.IsNullOrEmpty(id) && coverList.TryGetValue(id, out var tex) && tex != null;
        }

        public void InvalidateLoadedBg(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            backgroundLoads.Remove(id);
            if (backgroundList.TryGetValue(id, out var tex))
            {
                backgroundList.Remove(id);
                if (tex != null)
                {
                    if (backgroundImage != null && ReferenceEquals(backgroundImage.texture, tex))
                    {
                        backgroundImage.texture = null;
                    }
                    if (bgOverlayImage != null && ReferenceEquals(bgOverlayImage.texture, tex))
                    {
                        bgOverlayImage.texture = null;
                    }
                    if (ReferenceEquals(bgCrossfadeTargetTexture, tex))
                    {
                        bgCrossfadeTargetTexture = null;
                    }
                }
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(BgAssetScope, id);
        }

        public void InvalidateLoadedCover(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            coverLoadTokens.Invalidate(id);
            if (coverList.TryGetValue(id, out var tex))
            {
                coverList.Remove(id);
                if (tex != null)
                {
                    if (coverImage != null && ReferenceEquals(coverImage.texture, tex))
                    {
                        coverImage.texture = null;
                    }
                    foreach (var kv in activeCovers)
                    {
                        if (kv.Value != null && ReferenceEquals(kv.Value.texture, tex))
                        {
                            kv.Value.texture = null;
                        }
                    }
                }
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(CoverAssetScope, id);
        }

        private int activePreloadCount;
        public bool HasPendingPreloads => activePreloadCount > 0 || backgroundLoads.Count > 0;

        public void LoadBackground(string nameId, string bgName)
        {
            if (string.IsNullOrEmpty(nameId)) return;
            var request = new object();
            backgroundLoads[nameId] = request;
            StartCoroutine(LoadBackgroundRequest(nameId, bgName, request));
        }

        internal bool IsBackgroundLoading(string id) => id != null && backgroundLoads.ContainsKey(id);

        private IEnumerator LoadBackgroundRequest(string id, string name, object request)
        {
            activePreloadCount++;
            try
            {
                var routine = LoadImage(id, name, "Background", request);
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally
            {
                activePreloadCount = Math.Max(0, activePreloadCount - 1);
                if (backgroundLoads.TryGetValue(id, out var current) && current == request)
                    backgroundLoads.Remove(id);
            }
        }

        public void LoadCover(string nameId, string coverName)
        {
            if (string.IsNullOrEmpty(nameId)) return;
            var token = coverLoadTokens.Begin(nameId);
            StartCoroutine(LoadCoverRequest(nameId, coverName, token));
        }

        private IEnumerator LoadCoverRequest(string nameId, string coverName, long token)
        {
            activePreloadCount++;
            try
            {
                var routine = LoadImage(nameId, coverName, "Cover", coverToken: token);
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally
            {
                coverLoadTokens.Finish(nameId, token);
                activePreloadCount = Math.Max(0, activePreloadCount - 1);
            }
        }


        // Allocate siblings synchronously. Texture completion never changes draw order.
        private struct PictureTrack
        {
            internal float Current;
            private float from, target, duration, elapsed;
            internal float Target => target;
            internal bool Active => elapsed < duration;

            internal void Set(float value, float seconds = 0)
            {
                from = Current;
                target = value;
                duration = seconds;
                elapsed = 0;
                if (!Active) Current = value;
            }

            internal void Advance(float delta)
            {
                if (!Active) return;
                elapsed += delta;
                float remaining = 1 - Mathf.Clamp01(elapsed / duration);
                Current = Mathf.Lerp(from, target, 1 - remaining * remaining);
            }
        }

        private sealed class Picture
        {
            internal RawImage Image;
            internal PictureTrack X, Y, Scale, Alpha, Light, Visibility;
            internal float InitialZ, Z;
            internal int Declaration;
            internal StageShake Horizontal, Vertical, Random;
            internal bool Active => Horizontal.Active || Vertical.Active || Random.Active || X.Active || Y.Active || Scale.Active || Light.Active || Alpha.Active || Visibility.Active;
            internal void Render()
            {
                var texture = Image.texture;
                var rect = Image.rectTransform;
                var bounds = ((RectTransform)rect.parent).rect;
                var fit = Mathf.Min(bounds.width / 1920f, bounds.height / 1080f);
                var alpha = Alpha.Current * Visibility.Current;
                Image.enabled = texture != null && alpha > 0 && Scale.Current != 0;
                if (!Image.enabled) return;
                var offset = Random.Sample();
                rect.anchoredPosition = new Vector2(X.Current + Horizontal.Sample(1).x + offset.x,
                    Y.Current + Vertical.Sample(2).y + offset.y) * fit;
                rect.sizeDelta = new Vector2(texture.width, texture.height) * (fit * Mathf.Abs(Scale.Current));
                var sign = Mathf.Sign(Scale.Current);
                rect.localScale = new Vector3(sign, sign, 1f);
                Image.color = new Color(Light.Current, Light.Current, Light.Current, alpha);
            }
        }

        private readonly Dictionary<string, Picture> pictures = new Dictionary<string, Picture>(StringComparer.Ordinal);
        private bool PicturesMoving
        {
            get
            {
                foreach (var item in pictures.Values) if (item.Active) return true;
                return false;
            }
        }

        internal void CollectStageImages(List<StageLayer> layers)
        {
            foreach (var p in pictures.Values)
                if (p.Image != null && p.Image.isActiveAndEnabled && p.Image.texture != null)
                    layers.Add(StageLayer.Picture(p.Image, p.Z, p.InitialZ < 0, p.Declaration));
            void AddCover(RawImage image)
            {
                if (image != null && image.isActiveAndEnabled && image.texture != null && image.color.a > 0)
                    layers.Add(StageLayer.Cover(image));
            }
            AddCover(coverImage);
            foreach (var pair in activeCovers) AddCover(pair.Value);
        }

        internal void ClearPictures()
        {
            foreach (var item in pictures.Values)
            {
                if (item.Image == null) continue;
                item.Image.enabled = false;
                if (item.Image.texture != null) RuntimeAssetRegistry.DestroyUnityObject(item.Image.texture);
                Destroy(item.Image.gameObject);
            }
            pictures.Clear();
        }

        internal void LoadPicture(string id, string source, string file, float initialZ)
        {
            var image = new GameObject("pic " + id, typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
            image.enabled = image.raycastTarget = false;
            var anchor = coverImage.transform;
            image.transform.SetParent(initialZ < 0 ? ResolveBackSideCanvasRect() : anchor.parent, false);
            if (initialZ >= 0 && initialZ <= 15) image.transform.SetSiblingIndex(anchor.GetSiblingIndex());
            var item = new Picture { Image = image, InitialZ = initialZ, Z = initialZ, Declaration = pictures.Count };
            item.Scale.Set(1);
            item.Alpha.Set(1);
            item.Light.Set(1);
            pictures.Add(id, item);
            StartCoroutine(LoadPictureRequest(id, file, source == "bg" ? "Background" : "Cover", item));
        }

        private IEnumerator LoadPictureRequest(string id, string file, string folder, Picture item)
        {
            activePreloadCount++;
            try
            {
                var routine = LoadImage(id, file, folder, item);
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally { activePreloadCount = Math.Max(0, activePreloadCount - 1); }
        }

        internal void RunPicture(string line)
        {
            if (!Aris.Compiler.ScriptPreprocessorCore.TryPicture(line, out var cmd) ||
                !pictures.TryGetValue(cmd.Id, out var item)) return;
            if (cmd.Positioned || cmd.Action == "move" || cmd.Action == "offset")
            {
                var duration = cmd.Positioned ? 0 : cmd.Seconds;
                var x = cmd.Action == "offset" ? item.X.Current + cmd.X : cmd.X;
                var y = cmd.Action == "offset" ? item.Y.Current + cmd.Y : cmd.Y;
                item.X.Set(x, duration);
                item.Y.Set(y, duration);
            }
            switch (cmd.Action)
            {
                case "show": case "showd": item.Visibility.Set(1, cmd.Seconds); break;
                case "hide": case "hided":
                    item.Horizontal = item.Vertical = item.Random = default;
                    item.Visibility.Set(0, cmd.Seconds);
                    break;
                case "shakex": case "shakey": case "shakerandom":
                    if (item.Visibility.Target <= 0) break;
                    var shake = new StageShake(cmd.Id, cmd.Shake);
                    if (cmd.Action == "shakex") item.Horizontal = shake;
                    else if (cmd.Action == "shakey") item.Vertical = shake;
                    else item.Random = shake;
                    break;
                case "z": item.Z = cmd.ResetZ ? item.InitialZ : cmd.Value; break;
                case "scale": item.Scale.Set(cmd.Value, cmd.Seconds); break;
                case "hl": item.Light.Set(cmd.Value, cmd.Seconds); break;
                case "alpha": item.Alpha.Set(cmd.Value, cmd.Seconds); break;
            }
            item.Render();
        }

        internal void AdvancePictures(float delta)
        {
            foreach (var item in pictures.Values)
            {
                item.X.Advance(delta);
                item.Y.Advance(delta);
                item.Scale.Advance(delta);
                item.Alpha.Advance(delta);
                item.Light.Advance(delta);
                item.Visibility.Advance(delta);
                item.Horizontal.Advance(delta);
                item.Vertical.Advance(delta);
                item.Random.Advance(delta);
                item.Render();
            }
        }

        private IEnumerator LoadImage(string nameId, string imageName, string imageType, object request = null, long coverToken = 0)
        {
            if (string.IsNullOrWhiteSpace(nameId) || string.IsNullOrWhiteSpace(imageName))
            {
                yield break;
            }

            var isBackground = string.Equals(imageType, "Background", StringComparison.Ordinal);
            var isCover = !isBackground && string.Equals(imageType, "Cover", StringComparison.Ordinal);
            if (!isBackground && !isCover)
            {
                yield break;
            }

            var scope = isBackground ? BgAssetScope : CoverAssetScope;
            var baseDir = isBackground ? backgroundDataPath : coverDataPath;
            var capturedScopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(scope);

            if (!SafePathResolver.TryResolveMedia(baseDir, imageName, out var resolvedUri, out _, out var pathError))
            {
                Debug.LogWarning($"[ImageFactory] Rejected {imageType} path '{imageName}': {pathError}");
                debugConsole?.PrintLog($"<color=red>Rejected {imageType} path: {imageName} ({pathError})</color>");
                yield break;
            }

            byte[] imageData;
            using (var www = UnityWebRequest.Get(resolvedUri))
            {
                if (isBackground) www.timeout = 30;
                yield return www.SendWebRequest();
                if (!(request is Picture) && isBackground && (!backgroundLoads.TryGetValue(nameId, out var current) || current != request))
                    yield break;

                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(scope, capturedScopeVersion))
                {
                    yield break;
                }

                if (www.result != UnityWebRequest.Result.Success)
                {
                    debugConsole?.PrintLog($"<color=red>Failed to load {imageType}: {imageName} ({www.error})</color>");
                    yield break;
                }

                imageData = www.downloadHandler != null ? www.downloadHandler.data : null;
            }

            if (imageData == null || imageData.Length == 0)
            {
                debugConsole?.PrintLog($"<color=red>Failed to load {imageType}: {imageName} (empty image data)</color>");
                yield break;
            }

            var texture = isBackground
                ? new Texture2D(1, 1, TextureFormat.RGBA32, true)
                : new Texture2D(1, 1);

            if (isBackground)
            {
                texture.filterMode = FilterMode.Trilinear;
            }

            if (!texture.LoadImage(imageData))
            {
                RuntimeAssetRegistry.DestroyUnityObject(texture);
                debugConsole?.PrintLog($"<color=red>Failed to decode {imageType}: {imageName}</color>");
                yield break;
            }

            if (isBackground)
            {
                texture.Apply(true, false);
            }

            if (request is Picture item)
            {
                if (pictures.TryGetValue(nameId, out var owner) && owner == item &&
                    RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(scope, capturedScopeVersion))
                {
                    item.Image.texture = texture;
                    item.Render();
                }
                else RuntimeAssetRegistry.DestroyUnityObject(texture);
                yield break;
            }

            if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(scope, capturedScopeVersion) ||
                (isCover && !coverLoadTokens.IsCurrent(nameId, coverToken)))
            {
                RuntimeAssetRegistry.DestroyUnityObject(texture);
                yield break;
            }

            if (isBackground)
            {
                if (backgroundList.TryGetValue(nameId, out var oldBgTex) && oldBgTex != null && !ReferenceEquals(oldBgTex, texture))
                {
                    if (backgroundImage != null && ReferenceEquals(backgroundImage.texture, oldBgTex))
                    {
                        backgroundImage.texture = texture;
                    }
                    if (bgOverlayImage != null && ReferenceEquals(bgOverlayImage.texture, oldBgTex))
                    {
                        bgOverlayImage.texture = texture;
                    }
                    if (ReferenceEquals(bgCrossfadeTargetTexture, oldBgTex))
                    {
                        bgCrossfadeTargetTexture = texture;
                    }
                }

                RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(BgAssetScope, nameId, texture);
                backgroundList[nameId] = texture;
            }
            else
            {
                if (coverList.TryGetValue(nameId, out var oldCoverTex) && oldCoverTex != null && !ReferenceEquals(oldCoverTex, texture))
                {
                    if (coverImage != null && ReferenceEquals(coverImage.texture, oldCoverTex))
                    {
                        coverImage.texture = texture;
                    }
                    foreach (var kv in activeCovers)
                    {
                        if (kv.Value != null && ReferenceEquals(kv.Value.texture, oldCoverTex))
                        {
                            kv.Value.texture = texture;
                        }
                    }
                }

                RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(CoverAssetScope, nameId, texture);
                coverList[nameId] = texture;
            }

            debugConsole?.PrintLog($"Loaded {imageType}: <color=lime>{imageName}</color>");
        }

        #endregion

        public void ImageCommand(string imageCommand)
        {
            var l = CommandTokenizer.SplitValues(imageCommand);
            if (l.Length < 2) return;

            switch (l[0])
            {
                case "bg":
                    switch (l[1])
                    {
                        case "hl": case "alpha": SetImageProperty(l, true); break;
                        case "set":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;

                            if (l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var setDuration))
                            {
                                StartBgCrossfade(l[2], setDuration);
                                break;
                            }

                            if (!TryGetLoadedTexture(backgroundList, "Background", l[2], out var bgSetTmp)) break;
                            ResetAppearance(backgroundImage);
                            bgHidden = false;
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            bgShowTimer = 0f;
                            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgSetTmp.width, bgSetTmp.height);
                            backgroundImage.texture = bgSetTmp;
                            backgroundImage.color = Color.white;
                            break;

                        case "crossfade":
                        case "fade":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;
                            var fadeDuration = BgChangeShowTime;
                            if (l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDuration))
                            {
                                fadeDuration = parsedDuration;
                            }
                            StartBgCrossfade(l[2], fadeDuration);
                            break;

                        case "reveal":
                        case "change":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;
                            if (!TryGetLoadedTexture(backgroundList, "Background", l[2], out var bgChangeTmp)) break;
                            if (l[1] == "reveal") ResetAppearance(backgroundImage);
                            else
                            {
                                CancelProperties(backgroundImage);
                                // During a crossfade the renderer still shows the outgoing layer.
                                // change inherits the incoming layer's author values.
                                if (bgCrossfadeCoroutine != null) Appearance(backgroundImage).Render(backgroundImage);
                            }
                            StopBgCrossfade(clearOverlay: true);
                            FreezeBackgroundFade();
                            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgChangeTmp.width, bgChangeTmp.height);
                            backgroundImage.texture = bgChangeTmp;
                            if (l[1] == "reveal") goto case "show";
                            break;

                        case "show":
                            bgHidden = false;
                            StopBgCrossfade(clearOverlay: true);
                            SetVisibility(backgroundImage, 0);
                            bgShowTimer = 0f;
                            bgHiding = false;
                            bgShowing = true;
                            break;
                        case "hide":
                            bgHidden = false;
                            StopBgCrossfade(clearOverlay: true);
                            bgShowTimer = 0f;
                            bgShowing = false;
                            bgHideFrom = Appearance(backgroundImage).Visibility;
                            bgHiding = true;
                            break;

                        case "showD":
                            bgHidden = false;
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            SetVisibility(backgroundImage, 1);
                            break;
                        case "hideD":
                            bgHidden = true;
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            SetVisibility(backgroundImage, 0);
                            break;

                        case "shakeX":
                            if (!HasRequiredArg(l, 5, "shakeX parameters (a h t)", imageCommand)) break;
                            if (!TryParseFloat(l[2], out var xa) ||
                                !TryParseFloat(l[3], out var xh) ||
                                !TryParseFloat(l[4], out var xt))
                            {
                                break;
                            }
                            CaptureBgDefaults();
                            if (bgShake != null)
                            {
                                bgShake.ShakeX(xa, xh, xt);
                                SyncBgTransformToBgSpr();
                            }
                            break;
                        case "shakeY":
                            if (!HasRequiredArg(l, 5, "shakeY parameters (a h t)", imageCommand)) break;
                            if (!TryParseFloat(l[2], out var ya) ||
                                !TryParseFloat(l[3], out var yh) ||
                                !TryParseFloat(l[4], out var yt))
                            {
                                break;
                            }
                            CaptureBgDefaults();
                            if (bgShake != null)
                            {
                                bgShake.ShakeY(ya, yh, yt);
                                SyncBgTransformToBgSpr();
                            }
                            break;

                        case "scale":
                            HandleBgScale(l);
                            break;
                        case "scroll":
                            HandleBgScroll(l);
                            break;
                        case "offset":
                            HandleBgOffset(l);
                            break;
                        case "reset":
                            HandleBgReset(l);
                            break;
                    }

                    break;

                case "cover":
                    switch (l[1])
                    {
                        case "hl": case "alpha": SetImageProperty(l, false); break;
                        case "set":
                        case "setD":
                        case "show" when l.Length >= 3:
                        case "showD" when l.Length >= 3:
                        {
                            if (!HasRequiredArg(l, 3, "cover id", imageCommand)) break;
                            CaptureCoverDefaults();
                            if (!TryGetLoadedTexture(coverList, "Cover", l[2], out var coverTmp)) break;
                            if (primaryCoverId != l[2]) ResetAppearance(coverImage);
                            if (activeCovers.TryGetValue(l[2], out var extra))
                            {
                                activeCovers.Remove(l[2]);
                                if (extra != null)
                                {
                                    StopCoverCoroutines(extra);
                                    // Promotion changes the renderer, not the author's values or their clocks.
                                    if (appearances.TryGetValue(extra, out var promoted))
                                        appearances[coverImage] = promoted;
                                    foreach (var tween in properties)
                                        if (tween.Image == extra) tween.Image = coverImage;
                                    appearances.Remove(extra);
                                    coverTargetScales.Remove(extra);
                                    coverAuthorOffsets.Remove(extra);
                                    Destroy(extra.gameObject);
                                }
                            }
                            if (l.Length == 3 && primaryCoverId == l[2] && coverImage.texture == coverTmp &&
                                coverImage.gameObject.activeSelf &&
                                (!coverFadeTargets.TryGetValue(coverImage, out var fade) || !fade.hideOnEnd)) break;
                            var dur = 0f;
                            if (l[1] != "setD" && l[1] != "showD" && l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSetDur))
                            {
                                dur = Mathf.Max(0f, parsedSetDur);
                            }
                            StopCoverCoroutines(coverImage);
                            var fit = RefreshCoverFitState();
                            coverImage.rectTransform.sizeDelta = ComputeOfficialCoverSize(coverTmp, fit);
                            coverAuthorOffsets[coverImage] = Vector2.zero;
                            coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos;
                            coverTargetScales[coverImage] = Vector3.one;
                            coverImage.texture = coverTmp;
                            primaryCoverId = l[2];
                            FadeCoverIn(coverImage, Vector3.one, dur);
                            break;
                        }
                        case "add":
                        case "addD":
                            if (l.Length >= 3)
                            {
                                ShowAdditionalCover(l, immediate: l[1] == "addD");
                            }
                            break;
                        case "show":
                        case "showD":
                            if (coverImage != null && primaryCoverId != null &&
                                coverList.TryGetValue(primaryCoverId, out var previous) && previous != null)
                            {
                                var fit = RefreshCoverFitState();
                                coverImage.rectTransform.sizeDelta = ComputeOfficialCoverSize(previous, fit);
                                var savedOffset = coverAuthorOffsets.TryGetValue(coverImage, out var off) ? off : Vector2.zero;
                                coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos + savedOffset;
                                coverImage.texture = previous;
                                var targetScale = coverTargetScales.TryGetValue(coverImage, out var savedScale) ? savedScale : defaultCoverScale;
                                // A pending scale tween must not make a collapsed cover visible again.
                        if (targetScale.x == 0f)
                            StopCoverCoroutineSlot(coverScaleCoroutines, coverScaleTweenTargets, coverImage);
                        FadeCoverIn(coverImage, targetScale, 0f);
                            }
                            break;
                        case "hide":
                        case "hideD":
                        {
                            var dur = 0f;
                            if (l.Length == 3 && !coverList.ContainsKey(l[2]) &&
                                float.TryParse(l[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                            {
                                FadeCoverOut(coverImage, l[1] == "hideD" ? 0f : Mathf.Max(0f, seconds));
                                break;
                            }
                            if (l.Length >= 3)
                            {
                                if (l[1] != "hideD" && l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedHideDur))
                                {
                                    dur = Mathf.Max(0f, parsedHideDur);
                                }
                                HideCoverById(l[2], dur);
                            }
                            else if (coverImage != null)
                            {
                                FadeCoverOut(coverImage, dur);
                            }
                            break;
                        }
                        case "pos":
                        case "move":
                            HandleCoverMove(l, isInstantDefault: l[1] == "pos");
                            break;
                        case "offset":
                            HandleCoverMove(l, isInstantDefault: true, relative: true);
                            break;
                        case "scale":
                            HandleCoverScale(l);
                            break;
                        case "clear":
                            ClearAllCovers();
                            break;
                    }

                    break;
            }
        }

        internal void DrawStagedOverlap(Texture2D target, float alpha)
        {
            if (target == null || backgroundImage == null)
            {
                ClearStagedOverlap();
                return;
            }
            if (stagedOverlap == null)
            {
                var go = new GameObject("BG_ImageOverlap", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
                go.layer = backgroundImage.gameObject.layer;
                go.transform.SetParent(backgroundImage.rectTransform, false);
                stagedOverlap = go.GetComponent<RawImage>();
                stagedOverlap.raycastTarget = false;
                var rect = stagedOverlap.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = backgroundImage.rectTransform.pivot;
                rect.anchoredPosition = Vector2.zero;
            }
            if (stagedOverlap.texture != target)
            {
                stagedOverlap.texture = target;
                stagedOverlap.rectTransform.sizeDelta = ComputeBgAspectFillSize(target.width, target.height);
                stagedOverlap.uvRect = backgroundImage.uvRect;
                SyncStagedOverlapMaterial();
            }
            stagedOverlap.color = new Color(1f, 1f, 1f, alpha);
            stagedOverlap.gameObject.SetActive(true);
        }

        // Draw above a live Spine background (transparent queue), below the portrait slots.
        private void SyncStagedOverlapMaterial()
        {
            if (stagedOverlap == null || stagedOverlap.texture == null) return;
            var source = backgroundImage.material;
            if (stagedOverlapMaterial == null)
                stagedOverlapMaterial = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
            if (stagedOverlapMaterial.shader != source.shader) stagedOverlapMaterial.shader = source.shader;
            stagedOverlapMaterial.CopyPropertiesFromMaterial(source);
            stagedOverlapMaterial.renderQueue = 3080;
            stagedOverlap.material = stagedOverlapMaterial;
        }

        internal void ClearStagedOverlap()
        {
            if (stagedOverlap == null || !stagedOverlap.gameObject.activeSelf) return;
            stagedOverlap.color = Color.clear;
            stagedOverlap.texture = null;
            stagedOverlap.gameObject.SetActive(false);
        }

        private void EnsureBgOverlay()
        {
            if (bgOverlayImage != null || backgroundImage == null) return;

            var overlayGo = new GameObject("BackgroundOverlay", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            overlayGo.layer = backgroundImage.gameObject.layer;
            overlayGo.transform.SetParent(backgroundImage.transform.parent, false);
            overlayGo.transform.SetSiblingIndex(backgroundImage.transform.GetSiblingIndex() + 1);

            var srcRt = backgroundImage.rectTransform;
            var dstRt = overlayGo.GetComponent<RectTransform>();
            dstRt.anchorMin = srcRt.anchorMin;
            dstRt.anchorMax = srcRt.anchorMax;
            dstRt.pivot = srcRt.pivot;
            dstRt.anchoredPosition = srcRt.anchoredPosition;
            dstRt.sizeDelta = srcRt.sizeDelta;
            dstRt.localRotation = srcRt.localRotation;
            dstRt.localScale = srcRt.localScale;

            bgOverlayImage = overlayGo.GetComponent<RawImage>();
            bgOverlayImage.material = backgroundImage.material;
            bgOverlayImage.raycastTarget = backgroundImage.raycastTarget;
            bgOverlayImage.color = new Color(1, 1, 1, 0);
            overlayGo.SetActive(false);
        }

        private void StopBgCrossfade(bool clearOverlay)
        {
            if (bgCrossfadeCoroutine != null)
            {
                StopCoroutine(bgCrossfadeCoroutine);
                bgCrossfadeCoroutine = null;
            }
            bgCrossfadeTargetTexture = null;

            if (clearOverlay && bgOverlayImage != null)
            {
                bgOverlayImage.gameObject.SetActive(false);
                bgOverlayImage.texture = null;
            }
        }

        private bool HasRequiredArg(string[] tokens, int minLength, string missingLabel, string rawCommand)
        {
            if (tokens != null && tokens.Length >= minLength) return true;
            Debug.LogWarning($"[ImageFactory] Missing {missingLabel} in command: {rawCommand}");
            debugConsole?.PrintLog($"<color=yellow>Missing {missingLabel} in command: {rawCommand}</color>");
            return false;
        }

        private bool TryGetLoadedTexture(Dictionary<string, Texture2D> dict, string assetLabel, string id, out Texture2D texture)
        {
            if (!string.IsNullOrEmpty(id) && dict.TryGetValue(id, out texture) && texture != null)
            {
                return true;
            }

            texture = null;
            Debug.LogWarning($"[ImageFactory] {assetLabel} not loaded: {id}");
            debugConsole?.PrintLog($"<color=yellow>{assetLabel} not loaded: {id}</color>");
            return false;
        }

        private void StartBgCrossfade(string bgId, float duration)
        {
            if (!TryGetLoadedTexture(backgroundList, "Background", bgId, out var nextTex))
            {
                return;
            }

            EnsureBgOverlay();

            // Commit interrupted crossfade target if it was already mostly visible.
            if (bgCrossfadeCoroutine != null)
            {
                StopCoroutine(bgCrossfadeCoroutine);
                bgCrossfadeCoroutine = null;
                if (bgOverlayImage != null && bgOverlayImage.gameObject.activeSelf && bgOverlayImage.texture != null && bgOverlayImage.color.a > 0.5f)
                {
                    var prevTex = bgOverlayImage.texture;
                    backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(prevTex.width, prevTex.height);
                    backgroundImage.texture = prevTex;
                    backgroundImage.color = Color.white;
                }
            }

            bgShowing = false;
            bgHiding = false;
            bgShowTimer = 0f;

            ResetAppearance(backgroundImage);
            bgHidden = false;
            if (duration <= 0f)
            {
                backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
                backgroundImage.texture = nextTex;
                backgroundImage.color = Color.white;
                if (bgOverlayImage != null)
                {
                    bgOverlayImage.gameObject.SetActive(false);
                    bgOverlayImage.texture = null;
                }
                return;
            }

            bgCrossfadeTargetTexture = nextTex;
            bgCrossfadeCoroutine = StartCoroutine(CrossfadeBackgroundCoroutine(nextTex, duration));
        }

        private RectTransform ResolveBackSideCanvasRect()
        {
            if (backSideCanvasRect != null) return backSideCanvasRect;
            if (backgroundImage == null) return null;

            var canvas = backgroundImage.GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                backSideCanvasRect = canvas.rootCanvas.transform as RectTransform;
            }
            return backSideCanvasRect;
        }

        private void GetBackSideCanvasSize(out float refW, out float refH)
        {
            var rt = ResolveBackSideCanvasRect();
            if (rt != null && rt.rect.width > 1f && rt.rect.height > 1f)
            {
                refW = rt.rect.width;
                refH = rt.rect.height;
                return;
            }

            refW = 1920f;
            refH = 1080f;
        }

        public void RefreshBackSideLayout()
        {
            CheckBackSideCanvasResize();
            CheckCoverCanvasResize();
        }

        private void CheckBackSideCanvasResize()
        {
            GetBackSideCanvasSize(out var refW, out var refH);
            if (Mathf.Abs(refW - lastBackSideCanvasSize.x) <= 0.5f &&
                Mathf.Abs(refH - lastBackSideCanvasSize.y) <= 0.5f)
            {
                return;
            }

            lastBackSideCanvasSize = new Vector2(refW, refH);
            if (backgroundImage != null && backgroundImage.texture != null)
            {
                backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(backgroundImage.texture.width, backgroundImage.texture.height);
            }
            if (stagedOverlap != null && stagedOverlap.texture != null)
                stagedOverlap.rectTransform.sizeDelta = ComputeBgAspectFillSize(stagedOverlap.texture.width, stagedOverlap.texture.height);
            if (bgOverlayImage != null && bgOverlayImage.gameObject.activeSelf && bgOverlayImage.texture != null)
            {
                bgOverlayImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgOverlayImage.texture.width, bgOverlayImage.texture.height);
            }
            if (currentBgScrollLogical != Vector2.zero || currentBgScrollOffset != Vector2.zero)
            {
                ApplyBgScrollLogicalOffset(currentBgScrollLogical);
            }
        }

        private Vector2 ComputeBgAspectFillSize(float texWidth, float texHeight)
        {
            GetBackSideCanvasSize(out var refW, out var refH);
            // Official UIScenarioNew/Back/BG_Image (3162x2222) * UIBackgroundExtender on 2960x1440 Fit.
            var fit = Mathf.Min(refW / OfficialViewportWidth, refH / OfficialViewportHeight);
            var ratio = Mathf.Min(OfficialBgMaxExtenderRatio, refW / Mathf.Max(1f, refH));
            var extender = Mathf.Max(
                1f,
                ratio / (OfficialViewportWidth / OfficialViewportHeight),
                (4f / 3f) / Mathf.Max(0.01f, ratio));
            var boxW = Mathf.Max(refW, OfficialBgDesignWidth * fit * extender);
            if (texWidth <= 0f || texHeight <= 0f)
            {
                return new Vector2(boxW, Mathf.Max(refH, OfficialBgDesignHeight * fit * extender));
            }
            var scale = Mathf.Max(boxW / texWidth, refH / texHeight);
            return new Vector2(texWidth * scale, texHeight * scale);
        }

        private IEnumerator CrossfadeBackgroundCoroutine(Texture2D nextTex, float duration)
        {
            bgOverlayImage.rectTransform.anchoredPosition = backgroundImage.rectTransform.anchoredPosition;
            bgOverlayImage.rectTransform.localScale = backgroundImage.rectTransform.localScale;
            bgOverlayImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
            bgOverlayImage.texture = nextTex;
            bgOverlayImage.color = new Color(1, 1, 1, 0);
            bgOverlayImage.gameObject.SetActive(true);

            // The outgoing image keeps its sampled tint and opacity until covered.
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                bgOverlayImage.color = new Color(1f, 1f, 1f, t);
                yield return null;
            }

            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
            backgroundImage.texture = nextTex;
            backgroundImage.color = Color.white;

            bgOverlayImage.gameObject.SetActive(false);
            bgOverlayImage.texture = null;
            bgCrossfadeTargetTexture = null;
            bgCrossfadeCoroutine = null;
        }

        private void CaptureBgDefaults()
        {
            if (bgShake != null && !bgShakeDefaultsCaptured)
            {
                defaultBgShakeLocalPos = bgShake.transform.localPosition;
                bgShakeDefaultsCaptured = true;
            }
            if (bgDefaultsCaptured || backgroundImage == null) return;
            defaultBgScale = backgroundImage.rectTransform.localScale;
            currentBgScrollLogical = Vector2.zero;
            currentBgScrollOffset = Vector2.zero;
            bgDefaultsCaptured = true;
        }

        private BgSprFactory ResolveBgSprFactory()
        {
            if (bgSprFactoryCache == null)
            {
                bgSprFactoryCache = GetComponent<BgSprFactory>() ?? FindObjectOfType<BgSprFactory>();
            }
            return bgSprFactoryCache;
        }

        private Vector2 scenarioPosition;
        private float scenarioScale = 1f;

        internal void SetScenarioZoom(Vector2 position, float scale)
        {
            if (scenarioPosition == position && scenarioScale == scale) return;
            scenarioPosition = position;
            scenarioScale = scale;
            SyncBgTransformToBgSpr();
        }

        private void SyncBgTransformToBgSpr()
        {
            var bgSpr = ResolveBgSprFactory();
            if (bgSpr == null || backgroundImage == null) return;

            var shakeDelta = bgShake != null && bgShakeDefaultsCaptured
                ? (Vector2)(bgShake.transform.localPosition - defaultBgShakeLocalPos)
                : Vector2.zero;
            var totalCanvasOffset = currentBgScrollOffset * scenarioScale + shakeDelta;

            GetBackSideCanvasSize(out _, out var canvasH);
            var cam = Camera.main;
            var aspect = cam != null && cam.aspect > 0.001f
                ? cam.aspect
                : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);
            var baseOrtho = OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            var worldPerCanvasPx = canvasH > 1f ? (2f * baseOrtho) / canvasH : (2f * baseOrtho) / 1080f;

            var worldOffset = totalCanvasOffset * worldPerCanvasPx;
            var scaleMul = Mathf.Abs(defaultBgScale.x) > 1e-4f
                ? backgroundImage.rectTransform.localScale.x / defaultBgScale.x
                : 1f;

            bgSpr.SetBgTransformOffset(scenarioPosition + worldOffset, scaleMul * scenarioScale);
        }

        // Explicit zero collapses the image. Keep the historical floor for every nonzero value.
        private static float ImageScale(float value) => value == 0f ? 0f : Mathf.Sign(value) * Mathf.Max(0.01f, Mathf.Abs(value));

        private void HandleBgScale(string[] tokens)
        {
            CaptureBgDefaults();
            if (backgroundImage == null || tokens.Length < 3) return;
            if (!float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)) return;

            var dur = DefaultBgTransformDuration;
            if (tokens.Length >= 4 && float.TryParse(tokens[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDur))
            {
                dur = Mathf.Max(0f, parsedDur);
            }

            var targetScale = ScaleXY(defaultBgScale, scale);
            StartBgScaleTween(targetScale, dur);
        }

        private ScreenEffect.CameraController ResolveCameraController()
        {
            if (cameraController == null)
            {
                cameraController = GetComponent<ScreenEffect.CameraController>() ?? FindObjectOfType<ScreenEffect.CameraController>();
            }
            return cameraController;
        }

        private Vector2 CompensateBgScrollForCanvas(Vector2 logicalOffset)
        {
            GetBackSideCanvasSize(out var refW, out var refH);
            var scaleX = refW > 1f ? refW / 1920f : 1f;
            var scaleY = refH > 1f ? refH / 1080f : 1f;
            return logicalOffset * Mathf.Min(scaleX, scaleY);
        }

        private void HandleBgScroll(string[] tokens)
        {
            CaptureBgDefaults();
            if (backgroundImage == null || tokens.Length < 4) return;

            // 支持两种语法：
            // 1) bg scroll <fromX> <fromY> <toX> <toY> [dur] （对齐官方 ScenarioBGEffectExcel 的 ScrollFrom -> ScrollTo）
            // 2) bg scroll <x> <y> [dur] （完全向后兼容）
            if (tokens.Length >= 6 &&
                TryParseFloat(tokens[2], out var fromX) &&
                TryParseFloat(tokens[3], out var fromY) &&
                TryParseFloat(tokens[4], out var toX) &&
                TryParseFloat(tokens[5], out var toY))
            {
                var dur = DefaultBgTransformDuration;
                if (tokens.Length >= 7 && TryParseFloat(tokens[6], out var parsedRangeDur))
                {
                    dur = Mathf.Max(0f, parsedRangeDur);
                }

                if (bgScrollCoroutine != null)
                {
                    StopCoroutine(bgScrollCoroutine);
                    bgScrollCoroutine = null;
                }
                ApplyBgScrollLogicalOffset(new Vector2(fromX, fromY));
                StartBgScrollTween(new Vector2(toX, toY), dur);
                return;
            }

            if (!TryParseFloat(tokens[2], out var x) ||
                !TryParseFloat(tokens[3], out var y))
            {
                return;
            }

            var singleDur = DefaultBgTransformDuration;
            if (tokens.Length >= 5 && TryParseFloat(tokens[4], out var parsedDur))
            {
                singleDur = Mathf.Max(0f, parsedDur);
            }

            StartBgScrollTween(new Vector2(x, y), singleDur);
        }

        private void HandleBgOffset(string[] tokens)
        {
            if (!Aris.Compiler.ScriptPreprocessorCore.TryReadOffset(tokens, 2, out var dx, out var dy, out var duration)) return;
            CaptureBgDefaults();
            StartBgScrollTween(currentBgScrollLogical + new Vector2(dx, dy), duration);
        }

        private static Vector3 ScaleXY(Vector3 basis, float value)
        {
            var factor = ImageScale(value);
            return new Vector3(basis.x * factor, basis.y * factor, basis.z);
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private void HandleBgReset(string[] tokens)
        {
            CaptureBgDefaults();
            var dur = DefaultBgTransformDuration;
            if (tokens.Length >= 3 && float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDur))
            {
                dur = Mathf.Max(0f, parsedDur);
            }

            ResetBgTransform(dur);
            ResolveCameraController()?.ResetScenarioZoom(dur);
        }

        public void ResetBgTransform(float duration = DefaultBgTransformDuration)
        {
            CaptureBgDefaults();
            if (backgroundImage == null) return;
            if (duration <= 0f && bgShake != null)
            {
                bgShake.StopShake();
                wasBgShaking = false;
            }
            StartBgScaleTween(defaultBgScale, duration);
            StartBgScrollTween(Vector2.zero, duration);
            if (duration <= 0f)
            {
                SyncBgTransformToBgSpr();
            }
        }

        // During line reconstruction Unity has not advanced a frame. Step the same
        // interpolators with script waits, then let Unity resume them at that point.
        private readonly Dictionary<Coroutine, IEnumerator> replayTransforms = new Dictionary<Coroutine, IEnumerator>();
        private bool replayingTransforms;
        private float replayDelta;
        private float TransformDelta => replayingTransforms ? replayDelta : VideoExportController.ScenarioScaledDelta;

        internal void BeginTransformReplay() { replayingTransforms = true; replayDelta = 0; }
        internal void EndTransformReplay() { replayingTransforms = false; replayTransforms.Clear(); }

        private Coroutine StartTransform(IEnumerator tween)
        {
            var handle = StartCoroutine(tween);
            if (replayingTransforms && handle != null) replayTransforms[handle] = tween;
            return handle;
        }

        internal void AdvanceTransforms(float seconds)
        {
            if (seconds <= 0 || replayTransforms.Count == 0) return;
            replayDelta = seconds;
            foreach (var pair in replayTransforms)
            {
                // Ignore superseded or cancelled tweens, including hidden covers.
                if (pair.Key == bgScaleCoroutine || pair.Key == bgScrollCoroutine ||
                    coverMoveCoroutines.ContainsValue(pair.Key) || coverScaleCoroutines.ContainsValue(pair.Key))
                    pair.Value.MoveNext();
            }
            replayDelta = 0;
        }

        private void StartBgScaleTween(Vector3 targetScale, float duration)
        {
            if (bgScaleCoroutine != null)
            {
                StopCoroutine(bgScaleCoroutine);
                bgScaleCoroutine = null;
            }

            bgScaleTarget = targetScale;

            if (duration <= 0f || !gameObject.activeInHierarchy)
            {
                ApplyBgScale(targetScale);
                return;
            }

            bgScaleCoroutine = StartTransform(TweenBgScaleLinearCoroutine(targetScale, duration));
        }

        private void StartBgScrollTween(Vector2 targetLogicalOffset, float duration)
        {
            if (bgScrollCoroutine != null)
            {
                StopCoroutine(bgScrollCoroutine);
                bgScrollCoroutine = null;
            }

            bgScrollTargetLogical = targetLogicalOffset;

            if (duration <= 0f || !gameObject.activeInHierarchy)
            {
                ApplyBgScrollLogicalOffset(targetLogicalOffset);
                return;
            }

            bgScrollCoroutine = StartTransform(TweenBgScrollLinearCoroutine(targetLogicalOffset, duration));
        }

        private IEnumerator TweenBgScaleLinearCoroutine(Vector3 targetScale, float duration)
        {
            var startScale = backgroundImage.rectTransform.localScale;
            var elapsed = 0f;
            while (elapsed < duration && backgroundImage != null)
            {
                elapsed += TransformDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                ApplyBgScale(Vector3.LerpUnclamped(startScale, targetScale, t));
                yield return null;
            }

            if (backgroundImage != null)
            {
                ApplyBgScale(targetScale);
            }
            bgScaleCoroutine = null;
        }

        private IEnumerator TweenBgScrollLinearCoroutine(Vector2 targetLogicalOffset, float duration)
        {
            var startLogical = currentBgScrollLogical;
            var elapsed = 0f;
            while (elapsed < duration && backgroundImage != null)
            {
                elapsed += TransformDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                ApplyBgScrollLogicalOffset(Vector2.LerpUnclamped(startLogical, targetLogicalOffset, t));
                yield return null;
            }

            if (backgroundImage != null)
            {
                ApplyBgScrollLogicalOffset(targetLogicalOffset);
            }
            bgScrollCoroutine = null;
        }

        private void ApplyBgScale(Vector3 scale)
        {
            if (backgroundImage == null) return;
            backgroundImage.rectTransform.localScale = scale;
            if (bgOverlayImage != null)
            {
                bgOverlayImage.rectTransform.localScale = scale;
            }
            SyncBgTransformToBgSpr();
        }

        private void ApplyBgScrollLogicalOffset(Vector2 logicalOffset)
        {
            currentBgScrollLogical = logicalOffset;
            ApplyBgScrollOffset(CompensateBgScrollForCanvas(logicalOffset));
        }

        private void ApplyBgScrollOffset(Vector2 nextOffset)
        {
            if (backgroundImage == null) return;
            var delta = nextOffset - currentBgScrollOffset;
            if (delta != Vector2.zero)
            {
                backgroundImage.rectTransform.anchoredPosition += delta;
                if (bgOverlayImage != null)
                {
                    bgOverlayImage.rectTransform.anchoredPosition += delta;
                }
                currentBgScrollOffset = nextOffset;
                SyncBgTransformToBgSpr();
            }
        }

        private static int RoundUpToEven(int value)
        {
            return value + (value & 1);
        }

        private float GetCoverFit()
        {
            if (cachedCoverCanvasRect == null && !coverCanvasRectSearched && coverImage != null)
            {
                coverCanvasRectSearched = true;
                var canvas = coverImage.GetComponentInParent<Canvas>();
                if (canvas != null)
                {
                    cachedCoverCanvasRect = canvas.GetComponent<RectTransform>();
                }
            }

            var width = 1920f;
            var height = 1080f;
            if (cachedCoverCanvasRect != null &&
                cachedCoverCanvasRect.rect.width > 1f &&
                cachedCoverCanvasRect.rect.height > 1f)
            {
                width = cachedCoverCanvasRect.rect.width;
                height = cachedCoverCanvasRect.rect.height;
            }

            return Mathf.Min(width / OfficialViewportWidth, height / OfficialViewportHeight);
        }

        private static Vector2 ComputeOfficialCoverSize(Texture texture, float fit)
        {
            return new Vector2(RoundUpToEven(texture.width), RoundUpToEven(texture.height)) * fit;
        }

        private float RefreshCoverFitState()
        {
            var fit = GetCoverFit();
            if (!Mathf.Approximately(fit, lastCoverFit))
            {
                lastCoverFit = fit;
                defaultCoverAnchoredPos = new Vector2(0f, OfficialCoverCenterYNgui * fit);
                if (coverImage != null)
                {
                    ApplyCoverFitToInstance(coverImage, fit);
                    foreach (var kv in activeCovers)
                    {
                        ApplyCoverFitToInstance(kv.Value, fit);
                    }
                }
            }
            return fit;
        }

        private void CheckCoverCanvasResize()
        {
            if (coverImage == null) return;
            RefreshCoverFitState();
        }

        private void ApplyCoverFitToInstance(RawImage target, float fit)
        {
            if (target == null || !target.gameObject.activeSelf || target.texture == null) return;
            target.rectTransform.sizeDelta = ComputeOfficialCoverSize(target.texture, fit);
            var offset = coverAuthorOffsets.TryGetValue(target, out var savedOffset) ? savedOffset : Vector2.zero;
            var dest = defaultCoverAnchoredPos + offset;
            if (coverMoveTargets.ContainsKey(target))
            {
                coverMoveTargets[target] = dest;
            }
            else
            {
                target.rectTransform.anchoredPosition = dest;
            }
        }

        private void CaptureCoverDefaults()
        {
            if (coverImage == null) return;
            RefreshCoverFitState();
            if (coverDefaultsCaptured) return;
            defaultCoverScale = coverImage.rectTransform.localScale;
            coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos;
            coverDefaultsCaptured = true;
        }

        private void ShowAdditionalCover(string[] tokens, bool immediate = false)
        {
            CaptureCoverDefaults();
            if (!HasRequiredArg(tokens, 3, "cover id", string.Empty))
            {
                return;
            }
            var coverId = tokens[2];
            if (!TryGetLoadedTexture(coverList, "Cover", coverId, out var coverTex))
            {
                return;
            }

            var x = tokens.Length >= 4 && float.TryParse(tokens[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0f;
            var y = tokens.Length >= 5 && float.TryParse(tokens[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) ? py : 0f;
            var scale = tokens.Length >= 6 && float.TryParse(tokens[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var ps) ? ps : 1f;
            var dur = immediate ? 0f : DefaultCoverFadeDuration;
            if (!immediate && tokens.Length >= 7 && float.TryParse(tokens[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var pd))
            {
                dur = Mathf.Max(0f, pd);
            }

            var targetCover = ResolveCoverTarget(coverId);
            if (targetCover == null)
            {
                var cloneGo = Instantiate(coverImage.gameObject, coverImage.transform.parent);
                cloneGo.name = $"CoverImage_{coverId}";
                cloneGo.transform.SetSiblingIndex(coverImage.transform.GetSiblingIndex() + 1 + activeCovers.Count);
                targetCover = cloneGo.GetComponent<RawImage>();
                activeCovers[coverId] = targetCover;
            }

            StopCoverCoroutines(targetCover);
            var fit = RefreshCoverFitState();
            var targetScaleVec = defaultCoverScale * scale;
            coverTargetScales[targetCover] = targetScaleVec;
            var offset = new Vector2(x, y);
            coverAuthorOffsets[targetCover] = offset;
            targetCover.rectTransform.sizeDelta = ComputeOfficialCoverSize(coverTex, fit);
            targetCover.rectTransform.anchoredPosition = defaultCoverAnchoredPos + offset;
            targetCover.texture = coverTex;
            FadeCoverIn(targetCover, targetScaleVec, dur);
        }

        private void HideCoverById(string coverId, float duration = DefaultCoverFadeDuration)
        {
            var target = ResolveCoverTarget(coverId);
            if (target != null) FadeCoverOut(target, duration);
        }

        private RawImage ResolveCoverTarget(string coverId)
        {
            if (primaryCoverId == coverId) return coverImage;
            return activeCovers.TryGetValue(coverId, out var extra) ? extra : null;
        }

        private void HandleCoverMove(string[] tokens, bool isInstantDefault, bool relative = false)
        {
            CaptureCoverDefaults();
            if (tokens.Length < 4) return;

            RawImage target;
            int coordIdx;
            if (float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                target = coverImage;
                coordIdx = 2;
            }
            else
            {
                target = ResolveCoverTarget(tokens[2]);
                coordIdx = 3;
            }

            if (target == null || tokens.Length < coordIdx + 2) return;
            if (!float.TryParse(tokens[coordIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(tokens[coordIdx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                return;
            }

            var dur = isInstantDefault ? 0f : 0.35f;
            if (tokens.Length >= coordIdx + 3 && float.TryParse(tokens[coordIdx + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out var pd))
            {
                dur = Mathf.Max(0f, pd);
            }

            var offset = new Vector2(x, y);
            if (relative)
            {
                if (!Aris.Compiler.ScriptPreprocessorCore.TryReadOffset(tokens, coordIdx, out _, out _, out dur)) return;
                offset += target.rectTransform.anchoredPosition - defaultCoverAnchoredPos;
            }
            coverAuthorOffsets[target] = offset;
            var dest = defaultCoverAnchoredPos + offset;
            StopCoverCoroutineSlot(coverMoveCoroutines, coverMoveTargets, target);
            if (dur <= 0f || !target.gameObject.activeInHierarchy)
            {
                target.rectTransform.anchoredPosition = dest;
                return;
            }
            coverMoveTargets[target] = dest;
            coverMoveCoroutines[target] = StartTransform(TweenCoverPositionCoroutine(target, offset, dur));
        }

        private void HandleCoverScale(string[] tokens)
        {
            CaptureCoverDefaults();
            if (tokens.Length < 3) return;

            RawImage target;
            int valIdx;
            if (float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                target = coverImage;
                valIdx = 2;
            }
            else
            {
                target = ResolveCoverTarget(tokens[2]);
                valIdx = 3;
            }

            if (target == null || tokens.Length < valIdx + 1) return;
            if (!float.TryParse(tokens[valIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) return;

            var dur = 0.25f;
            if (tokens.Length >= valIdx + 2 && float.TryParse(tokens[valIdx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pd))
            {
                dur = Mathf.Max(0f, pd);
            }

            var destScale = ScaleXY(defaultCoverScale, s);
            // A fade also animates scale. When collapsing, flipping or restoring a cover,
            // keep the fade's alpha and lifetime but let the scale command own its transform.
            if (coverFadeTargets.TryGetValue(target, out var fade) &&
                (s <= 0f || fade.toScale.x <= 0f || target.rectTransform.localScale.x <= 0f))
            {
                fade.scaleTakenOver = true;
                coverFadeTargets[target] = fade;
            }
            coverTargetScales[target] = destScale;
            StopCoverCoroutineSlot(coverScaleCoroutines, coverScaleTweenTargets, target);
            if (dur <= 0f || !target.gameObject.activeInHierarchy)
            {
                target.rectTransform.localScale = destScale;
                return;
            }
            coverScaleTweenTargets[target] = destScale;
            coverScaleCoroutines[target] = StartTransform(TweenCoverScaleCoroutine(target, destScale, dur));
        }

        private void FadeCoverIn(RawImage target, Vector3 targetScale, float duration)
        {
            if (target == null) return;
            StopCoverCoroutineSlot(coverFadeCoroutines, coverFadeTargets, target);
            target.gameObject.SetActive(true);

            if (duration <= 0f || !gameObject.activeInHierarchy)
            {
                target.rectTransform.localScale = targetScale;
                SetVisibility(target, 1f);
                return;
            }

            SetVisibility(target, 0f);
            target.rectTransform.localScale = targetScale * 0.94f;
            coverFadeTargets[target] = new CoverFadeTarget
            {
                toAlpha = 1f,
                toScale = targetScale,
                hideOnEnd = false
            };
            coverFadeCoroutines[target] = StartCoroutine(CoverFadeCoroutine(target, 0f, 1f, targetScale * 0.94f, targetScale, duration, hideOnEnd: false));
        }

        private static void FinishCoverHide(RawImage target)
        {
            target.texture = null;
            target.gameObject.SetActive(false);
        }

        private void FadeCoverOut(RawImage target, float duration)
        {
            if (target == null) return;
            StopCoverCoroutineSlot(coverFadeCoroutines, coverFadeTargets, target);

            if (duration <= 0f || !target.gameObject.activeInHierarchy || !gameObject.activeInHierarchy)
            {
                target.color = Color.white;
                FinishCoverHide(target);
                return;
            }

            var startAlpha = Appearance(target).Visibility;
            var curScale = target.rectTransform.localScale;
            var endScale = curScale * 0.97f;
            coverFadeTargets[target] = new CoverFadeTarget
            {
                toAlpha = 0f,
                toScale = endScale,
                hideOnEnd = true
            };
            coverFadeCoroutines[target] = StartCoroutine(CoverFadeCoroutine(target, startAlpha, 0f, curScale, endScale, duration, hideOnEnd: true));
        }

        private IEnumerator CoverFadeCoroutine(RawImage target, float fromAlpha, float toAlpha, Vector3 fromScale, Vector3 toScale, float duration, bool hideOnEnd)
        {
            var elapsed = 0f;
            while (elapsed < duration && target != null)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                if (coverFadeTargets.TryGetValue(target, out var state))
                    SetVisibility(target, Mathf.Lerp(fromAlpha, toAlpha, t));
                if (!state.scaleTakenOver) target.rectTransform.localScale = Vector3.LerpUnclamped(fromScale, toScale, t);
                yield return null;
            }

            if (target != null)
            {
                if (coverFadeTargets.TryGetValue(target, out var state))
                    SetVisibility(target, toAlpha);
                if (!state.scaleTakenOver) target.rectTransform.localScale = toScale;
                if (hideOnEnd)
                {
                    FinishCoverHide(target);
                    target.color = Color.white;
                }
                coverFadeCoroutines.Remove(target);
                coverFadeTargets.Remove(target);
            }
        }

        private IEnumerator TweenCoverPositionCoroutine(RawImage target, Vector2 targetOffset, float duration)
        {
            var start = target.rectTransform.anchoredPosition;
            var elapsed = 0f;
            while (elapsed < duration && target != null)
            {
                elapsed += TransformDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                var dest = defaultCoverAnchoredPos + targetOffset;
                coverMoveTargets[target] = dest;
                target.rectTransform.anchoredPosition = Vector2.LerpUnclamped(start, dest, t);
                yield return null;
            }
            if (target != null)
            {
                target.rectTransform.anchoredPosition = defaultCoverAnchoredPos + targetOffset;
                coverMoveCoroutines.Remove(target);
                coverMoveTargets.Remove(target);
            }
        }

        private IEnumerator TweenCoverScaleCoroutine(RawImage target, Vector3 dest, float duration)
        {
            var start = target.rectTransform.localScale;
            var elapsed = 0f;
            while (elapsed < duration && target != null)
            {
                elapsed += TransformDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                target.rectTransform.localScale = Vector3.LerpUnclamped(start, dest, t);
                yield return null;
            }
            if (target != null)
            {
                target.rectTransform.localScale = dest;
                coverScaleCoroutines.Remove(target);
                coverScaleTweenTargets.Remove(target);
            }
        }

        private void StopCoverCoroutineSlot<TTarget>(Dictionary<RawImage, Coroutine> dict, Dictionary<RawImage, TTarget> targets, RawImage target)
        {
            if (target == null) return;
            if (dict.TryGetValue(target, out var routine))
            {
                if (routine != null) StopCoroutine(routine);
                dict.Remove(target);
            }
            targets.Remove(target);
        }

        private void StopCoverCoroutines(RawImage target)
        {
            StopCoverCoroutineSlot(coverFadeCoroutines, coverFadeTargets, target);
            StopCoverCoroutineSlot(coverMoveCoroutines, coverMoveTargets, target);
            StopCoverCoroutineSlot(coverScaleCoroutines, coverScaleTweenTargets, target);
        }

        private void ClearAllCovers()
        {
            if (coverImage != null)
            {
                StopCoverCoroutines(coverImage);
                ResetAppearance(coverImage);
                coverImage.color = Color.white;
                FinishCoverHide(coverImage);
                if (coverDefaultsCaptured)
                {
                    coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos;
                    coverImage.rectTransform.localScale = defaultCoverScale;
                }
            }
            primaryCoverId = null;

            foreach (var kv in activeCovers)
            {
                if (kv.Value != null)
                {
                    StopCoverCoroutines(kv.Value);
                    ResetAppearance(kv.Value);
                    Destroy(kv.Value.gameObject);
                }
            }
            activeCovers.Clear();
            coverAuthorOffsets.Clear();
            coverFadeCoroutines.Clear();
            coverMoveCoroutines.Clear();
            coverScaleCoroutines.Clear();
            coverFadeTargets.Clear();
            coverMoveTargets.Clear();
            coverScaleTweenTargets.Clear();
            coverTargetScales.Clear();
        }
    }
}

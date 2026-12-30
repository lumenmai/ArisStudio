using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    // Z is the primary key only. A portrait's existing queue, entrance and
    // material ordering are never derived from a floating point layer value.
    internal readonly struct StageLayer
    {
        internal readonly UnityEngine.UI.RawImage Image;
        internal readonly Renderer Actor;
        internal readonly bool Filtered;
        internal readonly int OriginalLayer;
        private readonly float z;
        private readonly int kind, queue, order, plane, sibling;

        private StageLayer(float z, int kind, int queue, int order, bool filtered,
            UnityEngine.UI.RawImage image, Renderer actor)
        {
            this.z = z;
            this.kind = kind;
            this.queue = queue;
            this.order = order;
            Filtered = filtered;
            Image = image;
            Actor = actor;
            OriginalLayer = actor != null ? actor.gameObject.layer : 0;
            plane = actor != null ? 1 : filtered ? 0 : 2;
            sibling = image != null ? image.transform.GetSiblingIndex() : 0;
        }

        internal static StageLayer Picture(UnityEngine.UI.RawImage image, float z, bool filtered, int declaration)
            => new StageLayer(z, 1, 0, declaration, filtered, image, null);
        internal static StageLayer Cover(UnityEngine.UI.RawImage image)
            => new StageLayer(15, 2, 0, image.transform.GetSiblingIndex(), false, image, null);
        internal static StageLayer Portrait(Renderer actor, float z, int queue, int first)
            => new StageLayer(z, 0, queue, first, true, null, actor);

        internal static StageLayer Overlay(Renderer renderer)
            => new StageLayer(0, 3, 0, 0, true, null, renderer);

        internal static int Compare(StageLayer a, StageLayer b)
        {
            int result = a.z.CompareTo(b.z);
            if (result == 0) result = a.kind.CompareTo(b.kind);
            if (result == 0) result = a.queue.CompareTo(b.queue);
            return result != 0 ? result : a.order.CompareTo(b.order);
        }

        internal bool AlreadyBehind(StageLayer other) =>
            plane < other.plane || plane == other.plane && sibling <= other.sibling;
    }

    public class ScreenFilterEffect : MonoBehaviour, ISnappableStageModule
    {
        public DebugConsole debugConsole;
        public ImageFactory imageFactory;
        public BgFxFactory bgFxFactory;

        private Material filterMaterial;

        private float gray;
        private float sepia;
        private float blur;
        private float vignette;
        private float invert;
        private Color flashColor = new Color(1f, 1f, 1f, 0f);
        private Color tintColor = new Color(1f, 0f, 0f, 0f);
        private float wave;
        private float tvNoise;

        // Tracks official bundle FX delegated from `filter wave / waveshort / tvnoise`.
        private bool delegatedWaveFx;
        private bool delegatedWaveShortFx;
        private bool delegatedTvNoiseFx;
        private bool isDelegatingToFx;

        // Background-only layered filter state (applied via ImageFactory ArisStudioBgFilter shader).
        private float bgGray;
        private float bgSepia;
        private float bgBlur;
        private Color bgTintColor = new Color(1f, 0f, 0f, 0f);

        private Coroutine grayCoroutine;
        private Coroutine sepiaCoroutine;
        private Coroutine blurCoroutine;
        private Coroutine vignetteCoroutine;
        private Coroutine invertCoroutine;
        private Coroutine flashCoroutine;
        private Coroutine tintCoroutine;
        private Coroutine waveCoroutine;
        private Coroutine tvNoiseCoroutine;

        private Coroutine bgGrayCoroutine;
        private Coroutine bgSepiaCoroutine;
        private Coroutine bgBlurCoroutine;
        private Coroutine bgTintCoroutine;

        private float targetGray;
        private float targetSepia;
        private float targetBlur;
        private float targetVignette;
        private float targetInvert;
        private float targetFlashAlpha;
        private float targetTintAlpha;
        private float targetWave;
        private float targetTvNoise;
        private float targetBgGray;
        private float targetBgSepia;
        private float targetBgBlur;
        private float targetBgTintAlpha;

        private const float DefaultFilterDuration = 0f;
        private const float MaxBgBlurIntensity = 3f;
        private const float DefaultFlashDuration = 0.4f;
        private const float DefaultWaveShortDuration = 0.85f;
        private const float DefaultGrayFilterIntensity = 0.9f;
        private const float DefaultRedFilterIntensity = 226f / 255f;
        private static readonly Color DefaultRedFilterColor = Color.red;

        private static readonly int GrayProp = Shader.PropertyToID("_Gray");
        private static readonly int SepiaProp = Shader.PropertyToID("_Sepia");
        private static readonly int BlurProp = Shader.PropertyToID("_Blur");
        private static readonly int VignetteProp = Shader.PropertyToID("_Vignette");
        private static readonly int InvertProp = Shader.PropertyToID("_Invert");
        private static readonly int FlashColorProp = Shader.PropertyToID("_FlashColor");
        private static readonly int TintColorProp = Shader.PropertyToID("_TintColor");
        private static readonly int WaveProp = Shader.PropertyToID("_Wave");
        private static readonly int TvNoiseProp = Shader.PropertyToID("_TvNoise");
        private static readonly int BlurOffsetProp = Shader.PropertyToID("_BlurOffset");
        private static readonly int BlurTexProp = Shader.PropertyToID("_BlurTex");
        private static readonly int BlurMixProp = Shader.PropertyToID("_BlurMix");

        // ArisStudioScreenFilter.shader pass indices.
        private const int CompositePass = 0;
        private const int DownSamplePass = 1;
        private const int UpSamplePass = 2;
        private const int MaxBlurIterations = 4;
        private readonly RenderTexture[] kawasePyramid = new RenderTexture[MaxBlurIterations];

        public void Configure(DebugConsole console, ImageFactory imgFactory = null)
        {
            debugConsole = console;
            if (imgFactory != null)
            {
                imageFactory = imgFactory;
            }
            EnsureMaterial();
            UiCameraSeparation.EnsureInitialized();
        }

        private void Awake()
        {
            EnsureMaterial();
            UiCameraSeparation.EnsureInitialized();
        }

        private void OnDestroy()
        {
            RestoreLayers();
            if (layerCamera != null) Destroy(layerCamera.gameObject);
            SetTitleBlur(false);
            StopAllFilterCoroutines();
            if (filterMaterial != null)
            {
                Destroy(filterMaterial);
                filterMaterial = null;
            }
        }

        public bool HasActiveTransition =>
            grayCoroutine != null ||
            sepiaCoroutine != null ||
            blurCoroutine != null ||
            vignetteCoroutine != null ||
            invertCoroutine != null ||
            flashCoroutine != null ||
            tintCoroutine != null ||
            waveCoroutine != null ||
            tvNoiseCoroutine != null ||
            bgGrayCoroutine != null ||
            bgSepiaCoroutine != null ||
            bgBlurCoroutine != null ||
            bgTintCoroutine != null;

        public void SnapActiveTransitionsToEnd()
        {
            if (!HasActiveTransition) return;

            var hadGray = grayCoroutine != null;
            var hadSepia = sepiaCoroutine != null;
            var hadBlur = blurCoroutine != null;
            var hadVignette = vignetteCoroutine != null;
            var hadInvert = invertCoroutine != null;
            var hadFlash = flashCoroutine != null;
            var hadTint = tintCoroutine != null;
            var hadWave = waveCoroutine != null;
            var hadTvNoise = tvNoiseCoroutine != null;
            var hadBgGray = bgGrayCoroutine != null;
            var hadBgSepia = bgSepiaCoroutine != null;
            var hadBgBlur = bgBlurCoroutine != null;
            var hadBgTint = bgTintCoroutine != null;

            StopAllFilterCoroutines();

            if (hadGray) gray = targetGray;
            if (hadSepia) sepia = targetSepia;
            if (hadBlur) blur = targetBlur;
            if (hadVignette) vignette = targetVignette;
            if (hadInvert) invert = targetInvert;
            if (hadFlash) flashColor = new Color(flashColor.r, flashColor.g, flashColor.b, targetFlashAlpha);
            if (hadTint) tintColor = new Color(tintColor.r, tintColor.g, tintColor.b, targetTintAlpha);
            if (hadWave) wave = targetWave;
            if (hadTvNoise) tvNoise = targetTvNoise;

            if (hadBgGray || hadBgSepia || hadBgBlur || hadBgTint)
            {
                if (hadBgGray) bgGray = targetBgGray;
                if (hadBgSepia) bgSepia = targetBgSepia;
                if (hadBgBlur) bgBlur = targetBgBlur;
                if (hadBgTint) bgTintColor = new Color(bgTintColor.r, bgTintColor.g, bgTintColor.b, targetBgTintAlpha);
                SyncBgFilter();
            }
        }

        public void Initialize()
        {
            StopAllFilterCoroutines();
            ClearDelegatedFx();
            gray = 0f;
            sepia = 0f;
            blur = 0f;
            vignette = 0f;
            invert = 0f;
            flashColor = new Color(1f, 1f, 1f, 0f);
            tintColor = new Color(DefaultRedFilterColor.r, DefaultRedFilterColor.g, DefaultRedFilterColor.b, 0f);
            wave = 0f;
            tvNoise = 0f;

            bgGray = 0f;
            bgSepia = 0f;
            bgBlur = 0f;
            bgTintColor = new Color(DefaultRedFilterColor.r, DefaultRedFilterColor.g, DefaultRedFilterColor.b, 0f);

            targetGray = 0f;
            targetSepia = 0f;
            targetBlur = 0f;
            targetVignette = 0f;
            targetInvert = 0f;
            targetFlashAlpha = 0f;
            targetTintAlpha = 0f;
            targetWave = 0f;
            targetTvNoise = 0f;
            targetBgGray = 0f;
            targetBgSepia = 0f;
            targetBgBlur = 0f;
            targetBgTintAlpha = 0f;
            SyncBgFilter();
        }

        // UIScenarioNew/Title/Blur: capture Back once per activation. This is
        // independent of the author's animated filter blur and its lifetime.
        private bool titleBlur;
        private RenderTexture titleCapture;
        private Vector2Int captureSize;
        private const int TitleDecodePass = 3, TitleReducePass = 4, TitleDisplayPass = 5;

        internal void SetTitleBlur(bool active)
        {
            titleBlur = active;
            if (titleCapture == null) return;
            Destroy(titleCapture);
            titleCapture = null;
        }

        private readonly List<StageLayer> stageLayers = new List<StageLayer>();
        private readonly List<StageLayer> overlays = new List<StageLayer>();
        private readonly Vector3[] corners = new Vector3[4];
        private Camera layerCamera;
        private SprFactory portraits;

        private void RestoreLayers()
        {
            foreach (var layer in stageLayers)
            {
                if (layer.Actor != null) layer.Actor.forceRenderingOff = false;
                if (layer.Image != null) layer.Image.canvasRenderer.SetAlpha(1);
            }
            stageLayers.Clear();
        }

        private void OnDisable() => RestoreLayers();

        private void OnPreCull()
        {
            RestoreLayers();
            if (imageFactory == null || filterMaterial == null) return;
            imageFactory.CollectStageImages(stageLayers);
            if (stageLayers.Count == 0) return;
            if (portraits == null) portraits = imageFactory.GetComponent<SprFactory>();
            if (portraits != null) portraits.CollectStagePortraits(stageLayers);
            stageLayers.Sort(StageLayer.Compare);
            // Keep the original camera path when BackSide, portraits and
            // FrontSide already paint in exactly this order.
            for (var i = 1; i < stageLayers.Count; ++i)
            {
                if (stageLayers[i - 1].AlreadyBehind(stageLayers[i])) continue;
                int front = stageLayers.FindLastIndex(l => l.Actor != null);
                if (front >= 0)
                {
                    ResolveBgFxFactory()?.CollectFrontRenderers(overlays);
                    portraits?.CollectEmotions(overlays);
                    stageLayers.InsertRange(front + 1, overlays);
                    overlays.Clear();
                }
                foreach (var layer in stageLayers)
                {
                    if (layer.Actor != null) layer.Actor.forceRenderingOff = true;
                    else layer.Image.canvasRenderer.SetAlpha(0);
                }
                return;
            }
            stageLayers.Clear();
        }

        private void DrawImage(UnityEngine.UI.RawImage image, RenderTexture output)
        {
            // Project the existing RectTransform; preserve cover fit, anchor,
            // mirroring, per-image shake and the UI camera's fixed framing.
            image.rectTransform.GetWorldCorners(corners);
            var camera = image.canvas.worldCamera;
            var p = camera.WorldToViewportPoint(corners[0]);
            var size = camera.WorldToViewportPoint(corners[2]) - p;
            if (size.x == 0 || size.y == 0) return;
            var uv = image.uvRect;
            filterMaterial.SetVector("_LayerRect", new Vector4(p.x, p.y, size.x, size.y));
            filterMaterial.SetVector("_LayerUV", new Vector4(uv.x, uv.y, uv.width, uv.height));
            filterMaterial.SetVector("_LayerColor", image.color);
            Graphics.Blit(image.texture, output, filterMaterial, 6);
        }

        // The auxiliary camera is never scheduled by Unity. The same synchronous
        // render runs for live playback and the exporter's manual Camera.Render.
        private void DrawPortraits(int begin, int end, RenderTexture target)
        {
            if (layerCamera == null)
            {
                var go = new GameObject("Stage portrait slice") { hideFlags = HideFlags.HideAndDontSave };
                layerCamera = go.AddComponent<Camera>();
            }
            var source = GetComponent<Camera>();
            layerCamera.CopyFrom(source);
            layerCamera.enabled = false;
            layerCamera.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            layerCamera.cullingMask = 1 << 29;
            layerCamera.clearFlags = CameraClearFlags.SolidColor;
            layerCamera.backgroundColor = Color.clear;
            layerCamera.targetTexture = target;
            layerCamera.projectionMatrix = source.projectionMatrix;
            try
            {
                for (var i = begin; i < end; ++i)
                {
                    var actor = stageLayers[i].Actor;
                    actor.gameObject.layer = 29;
                    actor.forceRenderingOff = false;
                }
                layerCamera.Render();
            }
            finally
            {
                layerCamera.targetTexture = null;
                for (var i = begin; i < end; ++i)
                {
                    var layer = stageLayers[i];
                    layer.Actor.gameObject.layer = layer.OriginalLayer;
                    layer.Actor.forceRenderingOff = false;
                }
            }
        }

        private void RenderOrderedStage(RenderTexture src, RenderTexture dest)
        {
            if (stageLayers.Count == 0)
            {
                RenderScene(src, dest);
                return;
            }

            // Group consecutive filtered elements. A translucent image with a
            // non-negative initial Z must never be graded with the scene behind it.
            var active = RenderTexture.active;
            var composite = RenderTexture.GetTemporary(src.width, src.height, 0, src.format);
            var part = RenderTexture.GetTemporary(src.width, src.height, 24, RenderTextureFormat.ARGB32);
            var graded = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32);
            var actors = RenderTexture.GetTemporary(src.width, src.height, 24, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(src, composite);
                bool baseScene = true;
                for (int i = 0; i < stageLayers.Count;)
                {
                    var layer = stageLayers[i];
                    if (!layer.Filtered)
                    {
                        if (baseScene)
                        {
                            RenderScene(composite, part);
                            Graphics.Blit(part, composite);
                            baseScene = false;
                        }
                        DrawImage(layer.Image, composite);
                        ++i;
                        continue;
                    }
                    if (!baseScene)
                    {
                        RenderTexture.active = part;
                        GL.Clear(true, true, Color.clear);
                    }
                    var output = baseScene ? composite : part;
                    while (i < stageLayers.Count && stageLayers[i].Filtered)
                    {
                        int first = i;
                        if (stageLayers[i].Actor == null)
                        {
                            DrawImage(stageLayers[i++].Image, output);
                            continue;
                        }
                        while (i < stageLayers.Count && stageLayers[i].Actor != null) ++i;
                        DrawPortraits(first, i, actors);
                        Graphics.Blit(actors, output, filterMaterial, 7);
                    }
                    if (!baseScene)
                    {
                        filterMaterial.SetFloat("_LayerPass", 1);
                        RenderScene(part, graded);
                        filterMaterial.SetFloat("_LayerPass", 0);
                        Graphics.Blit(graded, composite, filterMaterial, 7);
                    }
                }
                if (baseScene) RenderScene(composite, dest);
                else Graphics.Blit(composite, dest);
            }
            finally
            {
                filterMaterial.SetFloat("_LayerPass", 0);
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(actors);
                RenderTexture.ReleaseTemporary(graded);
                RenderTexture.ReleaseTemporary(part);
                RenderTexture.ReleaseTemporary(composite);
            }
        }

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            EnsureMaterial();
            if (!titleBlur || filterMaterial == null)
            {
                RenderOrderedStage(src, dest);
                return;
            }

            var size = new Vector2Int(src.width, src.height);
            if (titleCapture == null || !titleCapture.IsCreated() || size != captureSize)
            {
                SetTitleBlur(true);
                captureSize = size;
                var scene = RenderTexture.GetTemporary(src.width, src.height, 0, src.format);
                RenderOrderedStage(src, scene);
                CaptureTitle(scene);
                RenderTexture.ReleaseTemporary(scene);
            }
            Graphics.Blit(titleCapture, dest, filterMaterial, TitleDisplayPass);
        }

        private void CaptureTitle(RenderTexture scene)
        {
            RenderTexture Temp(int w, int h)
            {
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                rt.wrapMode = TextureWrapMode.Clamp;
                rt.filterMode = FilterMode.Bilinear;
                return rt;
            }

            var input = Temp(scene.width, scene.height);
            Graphics.Blit(scene, input, filterMaterial, TitleDecodePass);
            // ComputeBlur.InitTextureBuffer halves each axis and rounds up to
            // even. BlurCS reads a 2w x 2h grid for all subsequent reductions.
            for (int level = 0; level < 4; level++)
            {
                int w = (input.width + 3) / 4 * 2, h = (input.height + 3) / 4 * 2;
                if (level > 0 && (input.width != 2 * w || input.height != 2 * h))
                {
                    var grid = Temp(2 * w, 2 * h);
                    Graphics.Blit(input, grid);
                    RenderTexture.ReleaseTemporary(input);
                    input = grid;
                }
                var row = Temp(w, input.height);
                filterMaterial.SetVector("_TitleAxis", new Vector4(1, 0, 2f * w / input.width, 1));
                Graphics.Blit(input, row, filterMaterial, TitleReducePass);
                RenderTexture.ReleaseTemporary(input);
                var output = level == 3 ? new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear } : Temp(w, h);
                filterMaterial.SetVector("_TitleAxis", new Vector4(0, 1, 1, 2f * h / row.height));
                Graphics.Blit(row, output, filterMaterial, TitleReducePass);
                RenderTexture.ReleaseTemporary(row);
                input = output;
            }
            titleCapture = input;
        }

        private void RenderScene(RenderTexture src, RenderTexture dest)
        {

            var isInactive = gray <= 0.0001f &&
                             sepia <= 0.0001f &&
                             blur <= 0.0001f &&
                             vignette <= 0.0001f &&
                             invert <= 0.0001f &&
                             flashColor.a <= 0.0001f &&
                             tintColor.a <= 0.0001f &&
                             wave <= 0.0001f &&
                             tvNoise <= 0.0001f;

            if (isInactive || filterMaterial == null)
            {
                Graphics.Blit(src, dest);
                return;
            }

            // Full-screen blur: official "Hidden/MX UITexture Blur" Dual Kawase (DownSample / UpSample passes).
            RenderTexture blurred = null;
            var blurMix = 0f;
            if (blur > 0.0001f)
            {
                blurred = RenderDualKawase(src, blur, out blurMix);
            }

            filterMaterial.SetTexture(BlurTexProp, blurred);
            filterMaterial.SetFloat(BlurMixProp, blurred != null ? blurMix : 0f);
            filterMaterial.SetFloat(GrayProp, gray);
            filterMaterial.SetFloat(SepiaProp, sepia);
            filterMaterial.SetFloat(BlurProp, blur);
            filterMaterial.SetFloat(VignetteProp, vignette);
            filterMaterial.SetFloat(InvertProp, invert);
            filterMaterial.SetColor(FlashColorProp, flashColor);
            filterMaterial.SetColor(TintColorProp, tintColor);
            filterMaterial.SetFloat(WaveProp, wave);
            filterMaterial.SetFloat(TvNoiseProp, tvNoise);

            // Explicit pass index: pass -1 would run DownSample/UpSample too.
            Graphics.Blit(src, dest, filterMaterial, CompositePass);

            if (blurred != null)
            {
                filterMaterial.SetTexture(BlurTexProp, null);
                RenderTexture.ReleaseTemporary(blurred);
            }
        }

        /// <summary>
        /// Dual Kawase blur (official MX UITexture Blur, ComputeBlur.iteration = 4). <paramref name="amount"/> 0..1 is mapped
        /// continuously onto (iterations, _BlurOffset): t = amount * (MaxBlurIterations + 1); t &lt; 1 cross-fades the
        /// 1-iteration result in, then t in [1, 5] uses iterations = min(floor(t), 4) with _BlurOffset = t - iterations.
        /// Because (N iterations, offset 1) ~ (N + 1 iterations, offset 0), the radius grows without visible pops.
        /// Returns a full-resolution temporary RT that the caller must release.
        /// </summary>
        private RenderTexture RenderDualKawase(RenderTexture src, float amount, out float mix)
        {
            var t = Mathf.Clamp01(amount) * (MaxBlurIterations + 1);
            int iterations;
            float offset;
            if (t < 1f)
            {
                iterations = 1;
                offset = 0f;
                mix = t;
            }
            else
            {
                iterations = Mathf.Min((int)t, MaxBlurIterations);
                offset = Mathf.Clamp01(t - iterations);
                mix = 1f;
            }

            filterMaterial.SetFloat(BlurOffsetProp, offset);

            var format = src.format;
            var width = src.width;
            var height = src.height;
            var current = src;

            for (var i = 0; i < iterations; i++)
            {
                width = Mathf.Max(1, width / 2);
                height = Mathf.Max(1, height / 2);
                var rt = RenderTexture.GetTemporary(width, height, 0, format);
                rt.filterMode = FilterMode.Bilinear;
                rt.wrapMode = TextureWrapMode.Clamp;
                Graphics.Blit(current, rt, filterMaterial, DownSamplePass);
                kawasePyramid[i] = rt;
                current = rt;
            }

            // Up-sample back through the pyramid (each level is overwritten only after it is no longer a source).
            for (var i = iterations - 2; i >= 0; i--)
            {
                Graphics.Blit(current, kawasePyramid[i], filterMaterial, UpSamplePass);
                current = kawasePyramid[i];
            }

            var result = RenderTexture.GetTemporary(src.width, src.height, 0, format);
            result.filterMode = FilterMode.Bilinear;
            result.wrapMode = TextureWrapMode.Clamp;
            Graphics.Blit(current, result, filterMaterial, UpSamplePass);

            for (var i = 0; i < iterations; i++)
            {
                RenderTexture.ReleaseTemporary(kawasePyramid[i]);
                kawasePyramid[i] = null;
            }

            return result;
        }

        public void FilterCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var sub = tokens[1].ToLowerInvariant();
            if (sub == "bg" || sub == "back")
            {
                HandleBgFilterCommand(tokens);
                return;
            }

            switch (sub)
            {
                case "gray":
                    ParseIntensityAndDuration(tokens, 2, out var grayVal, out var grayDur, defaultIntensity: DefaultGrayFilterIntensity);
                    TweenScalar(ref grayCoroutine, ref targetGray, () => gray, v => gray = v, () => grayCoroutine = null, grayVal, grayDur);
                    break;

                case "sepia":
                    ParseIntensityAndDuration(tokens, 2, out var sepiaVal, out var sepiaDur);
                    TweenScalar(ref sepiaCoroutine, ref targetSepia, () => sepia, v => sepia = v, () => sepiaCoroutine = null, sepiaVal, sepiaDur);
                    break;

                case "blur":
                    ParseIntensityAndDuration(tokens, 2, out var blurVal, out var blurDur);
                    TweenScalar(ref blurCoroutine, ref targetBlur, () => blur, v => blur = v, () => blurCoroutine = null, blurVal, blurDur);
                    break;

                case "vignette":
                    ParseIntensityAndDuration(tokens, 2, out var vigVal, out var vigDur);
                    TweenScalar(ref vignetteCoroutine, ref targetVignette, () => vignette, v => vignette = v, () => vignetteCoroutine = null, vigVal, vigDur);
                    break;

                case "invert":
                    ParseIntensityAndDuration(tokens, 2, out var invVal, out var invDur);
                    TweenScalar(ref invertCoroutine, ref targetInvert, () => invert, v => invert = v, () => invertCoroutine = null, invVal, invDur);
                    break;

                case "red":
                    ParseIntensityAndDuration(tokens, 2, out var redVal, out var redDur, defaultIntensity: DefaultRedFilterIntensity);
                    SetTint(DefaultRedFilterColor, redVal, redDur);
                    break;

                case "tint":
                    HandleTint(tokens, 2, isBg: false);
                    break;

                case "wave":
                    if (TryDelegateToOfficialFx(tokens, 2, "UI_FX_BG_Wave_F", ref delegatedWaveFx, () =>
                    {
                        StopCoroutineSafe(ref waveCoroutine);
                        wave = 0f;
                    }))
                    {
                        break;
                    }
                    ParseIntensityAndDuration(tokens, 2, out var waveVal, out var waveDur, defaultIntensity: 0.7f);
                    SetWave(waveVal, waveDur);
                    break;

                case "waveshort":
                    if (TryDelegateToOfficialFx(tokens, 2, "UI_FX_BG_WaveShort_F", ref delegatedWaveShortFx, () =>
                    {
                        StopCoroutineSafe(ref waveCoroutine);
                        wave = 0f;
                    }))
                    {
                        break;
                    }
                    ParseIntensityAndDuration(tokens, 2, out var wsVal, out var wsDur, defaultIntensity: 0.85f, defaultDuration: DefaultWaveShortDuration);
                    PlayWaveShort(wsVal, wsDur);
                    break;

                case "tvnoise":
                case "tv":
                    if (TryDelegateToOfficialFx(tokens, 2, "UI_FX_BG_TvNoise", ref delegatedTvNoiseFx, () =>
                    {
                        StopCoroutineSafe(ref tvNoiseCoroutine);
                        tvNoise = 0f;
                    }))
                    {
                        break;
                    }
                    ParseIntensityAndDuration(tokens, 2, out var tvVal, out var tvDur, defaultIntensity: 0.75f);
                    SetTvNoise(tvVal, tvDur);
                    break;

                case "flash":
                    HandleFlash(tokens);
                    break;

                case "clear":
                case "reset":
                    var clearDur = tokens.Length >= 3 && TryParseFloat(tokens[2], out var cd) ? cd : DefaultFilterDuration;
                    ClearFilters(clearDur);
                    break;
            }
        }

        private void HandleBgFilterCommand(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var sub = tokens[2].ToLowerInvariant();
            switch (sub)
            {
                case "gray":
                    ParseIntensityAndDuration(tokens, 3, out var grayVal, out var grayDur, defaultIntensity: DefaultGrayFilterIntensity);
                    SetBgGray(grayVal, grayDur);
                    break;

                case "sepia":
                    ParseIntensityAndDuration(tokens, 3, out var sepiaVal, out var sepiaDur);
                    SetBgSepia(sepiaVal, sepiaDur);
                    break;

                case "blur":
                    ParseIntensityAndDuration(tokens, 3, out var blurVal, out var blurDur, maxIntensity: MaxBgBlurIntensity);
                    SetBgBlur(blurVal, blurDur);
                    break;

                case "red":
                    ParseIntensityAndDuration(tokens, 3, out var redVal, out var redDur, defaultIntensity: DefaultRedFilterIntensity);
                    SetBgTint(DefaultRedFilterColor, redVal, redDur);
                    break;

                case "tint":
                    HandleTint(tokens, 3, isBg: true);
                    break;

                case "clear":
                case "reset":
                    var clearDur = tokens.Length >= 4 && TryParseFloat(tokens[3], out var cd) ? cd : DefaultFilterDuration;
                    ClearBgFilters(clearDur);
                    break;
            }
        }

        private void HandleTint(string[] tokens, int startIndex, bool isBg)
        {
            var color = DefaultRedFilterColor;
            var intensity = 0.7f;
            var dur = DefaultFilterDuration;

            if (tokens.Length > startIndex)
            {
                if (TryParseColor(tokens[startIndex], out var parsedColor))
                {
                    color = parsedColor;
                    if (tokens.Length > startIndex + 1 && TryParseFloat(tokens[startIndex + 1], out var pi))
                    {
                        intensity = Mathf.Clamp01(pi);
                    }
                    if (tokens.Length > startIndex + 2 && TryParseFloat(tokens[startIndex + 2], out var pd))
                    {
                        dur = pd;
                    }
                }
                else if (TryParseFloat(tokens[startIndex], out var piOnly))
                {
                    intensity = Mathf.Clamp01(piOnly);
                    if (tokens.Length > startIndex + 1 && TryParseFloat(tokens[startIndex + 1], out var pd))
                    {
                        dur = pd;
                    }
                }
            }

            if (isBg) SetBgTint(color, intensity, dur);
            else SetTint(color, intensity, dur);
        }

        public void SetTint(Color color, float intensity, float duration = DefaultFilterDuration)
        {
            tintColor = new Color(color.r, color.g, color.b, tintColor.a);
            TweenScalar(ref tintCoroutine, ref targetTintAlpha, () => tintColor.a, v => tintColor = new Color(tintColor.r, tintColor.g, tintColor.b, v), () => tintCoroutine = null, intensity, duration);
        }

        public void SetWave(float intensity, float duration = DefaultFilterDuration)
        {
            TweenScalar(ref waveCoroutine, ref targetWave, () => wave, v => wave = v, () => waveCoroutine = null, intensity, duration);
        }

        public void PlayWaveShort(float intensity = 0.85f, float duration = DefaultWaveShortDuration)
        {
            StopCoroutineSafe(ref waveCoroutine);
            targetWave = 0f;
            intensity = Mathf.Clamp01(intensity);
            if (duration <= 0f || intensity <= 0f)
            {
                wave = 0f;
                return;
            }

            waveCoroutine = StartCoroutine(WaveShortCoroutine(intensity, duration));
        }

        public void SetTvNoise(float intensity, float duration = DefaultFilterDuration)
        {
            TweenScalar(ref tvNoiseCoroutine, ref targetTvNoise, () => tvNoise, v => tvNoise = v, () => tvNoiseCoroutine = null, intensity, duration);
        }

        public void SetBgGray(float intensity, float duration = DefaultFilterDuration)
        {
            TweenScalar(ref bgGrayCoroutine, ref targetBgGray, () => bgGray, v => { bgGray = v; SyncBgFilter(); }, () => bgGrayCoroutine = null, intensity, duration);
        }

        public void SetBgSepia(float intensity, float duration = DefaultFilterDuration)
        {
            TweenScalar(ref bgSepiaCoroutine, ref targetBgSepia, () => bgSepia, v => { bgSepia = v; SyncBgFilter(); }, () => bgSepiaCoroutine = null, intensity, duration);
        }

        public void SetBgBlur(float intensity, float duration = DefaultFilterDuration)
        {
            var scaled = Mathf.Clamp(intensity, 0f, MaxBgBlurIntensity);
            TweenScalar(ref bgBlurCoroutine, ref targetBgBlur, () => bgBlur, v => { bgBlur = v; SyncBgFilter(); }, () => bgBlurCoroutine = null, scaled, duration, clamp01: false);
        }

        public void SetBgTint(Color color, float intensity, float duration = DefaultFilterDuration)
        {
            bgTintColor = new Color(color.r, color.g, color.b, bgTintColor.a);
            TweenScalar(ref bgTintCoroutine, ref targetBgTintAlpha, () => bgTintColor.a, v => { bgTintColor = new Color(bgTintColor.r, bgTintColor.g, bgTintColor.b, v); SyncBgFilter(); }, () => bgTintCoroutine = null, intensity, duration);
        }

        private void SyncBgFilter()
        {
            imageFactory?.SetBgFilterState(bgGray, bgSepia, bgBlur, bgTintColor);
        }

        private BgFxFactory ResolveBgFxFactory()
        {
            if (bgFxFactory == null)
            {
                bgFxFactory = FindObjectOfType<BgFxFactory>();
            }
            return bgFxFactory;
        }

        private bool TryDelegateToOfficialFx(
            string[] tokens,
            int valueIndex,
            string officialFxName,
            ref bool delegatedFlag,
            Action resetShaderChannel)
        {
            if (isDelegatingToFx) return false;
            var fx = ResolveBgFxFactory();
            if (fx == null || !fx.HasOfficialBundles) return false;

            var value = 1f;
            if (tokens.Length > valueIndex)
            {
                var arg = tokens[valueIndex];
                if (arg.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    value = 0f;
                }
                else if (TryParseFloat(arg, out var parsed))
                {
                    value = Mathf.Max(0f, parsed);
                }
            }

            resetShaderChannel?.Invoke();
            isDelegatingToFx = true;
            try
            {
                if (value <= 0f)
                {
                    fx.FxCommand($"fx hide {officialFxName}");
                    delegatedFlag = false;
                }
                else
                {
                    fx.FxCommand($"fx show {officialFxName} {value.ToString("0.####", CultureInfo.InvariantCulture)}");
                    delegatedFlag = true;
                }
            }
            finally
            {
                isDelegatingToFx = false;
            }

            return true;
        }

        private void ClearDelegatedFx()
        {
            if (!delegatedWaveFx && !delegatedWaveShortFx && !delegatedTvNoiseFx) return;

            var fx = ResolveBgFxFactory();
            if (fx != null)
            {
                isDelegatingToFx = true;
                try
                {
                    if (delegatedWaveFx) fx.FxCommand("fx hide UI_FX_BG_Wave_F");
                    if (delegatedWaveShortFx) fx.FxCommand("fx hide UI_FX_BG_WaveShort_F");
                    if (delegatedTvNoiseFx) fx.FxCommand("fx hide UI_FX_BG_TvNoise");
                }
                finally
                {
                    isDelegatingToFx = false;
                }
            }

            delegatedWaveFx = false;
            delegatedWaveShortFx = false;
            delegatedTvNoiseFx = false;
        }

        private void HandleFlash(string[] tokens)
        {
            var color = Color.white;
            var dur = DefaultFlashDuration;

            if (tokens.Length >= 3)
            {
                if (TryParseColor(tokens[2], out var parsedColor))
                {
                    color = parsedColor;
                    if (tokens.Length >= 4 && TryParseFloat(tokens[3], out var pd))
                    {
                        dur = pd;
                    }
                }
                else if (TryParseFloat(tokens[2], out var pdOnly))
                {
                    dur = pdOnly;
                }
            }

            StopCoroutineSafe(ref flashCoroutine);
            targetFlashAlpha = 0f;

            if (dur <= 0f)
            {
                flashColor = new Color(color.r, color.g, color.b, 0f);
                return;
            }

            flashCoroutine = StartCoroutine(FlashCoroutine(color, dur));
        }

        private void ClearFilters(float duration)
        {
            ClearDelegatedFx();

            if (duration <= 0f)
            {
                StopAllFilterCoroutines();
                gray = 0f;
                sepia = 0f;
                blur = 0f;
                vignette = 0f;
                invert = 0f;
                flashColor.a = 0f;
                tintColor.a = 0f;
                wave = 0f;
                tvNoise = 0f;
                bgGray = 0f;
                bgSepia = 0f;
                bgBlur = 0f;
                bgTintColor.a = 0f;
                targetGray = 0f;
                targetSepia = 0f;
                targetBlur = 0f;
                targetVignette = 0f;
                targetInvert = 0f;
                targetFlashAlpha = 0f;
                targetTintAlpha = 0f;
                targetWave = 0f;
                targetTvNoise = 0f;
                targetBgGray = 0f;
                targetBgSepia = 0f;
                targetBgBlur = 0f;
                targetBgTintAlpha = 0f;
                SyncBgFilter();
                return;
            }

            // Tween each channel independently so subsequent commands (e.g. `filter clear 0.1`
            // followed immediately by `filter gray 1.0 0.2` or `filter flash`) only override
            // their own channel without cancelling the fade-out of other channels.
            TweenScalar(ref grayCoroutine, ref targetGray, () => gray, v => gray = v, () => grayCoroutine = null, 0f, duration);
            TweenScalar(ref sepiaCoroutine, ref targetSepia, () => sepia, v => sepia = v, () => sepiaCoroutine = null, 0f, duration);
            TweenScalar(ref blurCoroutine, ref targetBlur, () => blur, v => blur = v, () => blurCoroutine = null, 0f, duration);
            TweenScalar(ref vignetteCoroutine, ref targetVignette, () => vignette, v => vignette = v, () => vignetteCoroutine = null, 0f, duration);
            TweenScalar(ref invertCoroutine, ref targetInvert, () => invert, v => invert = v, () => invertCoroutine = null, 0f, duration);
            TweenScalar(ref flashCoroutine, ref targetFlashAlpha, () => flashColor.a, v => flashColor.a = v, () => flashCoroutine = null, 0f, duration);
            TweenScalar(ref tintCoroutine, ref targetTintAlpha, () => tintColor.a, v => tintColor.a = v, () => tintCoroutine = null, 0f, duration);
            TweenScalar(ref waveCoroutine, ref targetWave, () => wave, v => wave = v, () => waveCoroutine = null, 0f, duration);
            TweenScalar(ref tvNoiseCoroutine, ref targetTvNoise, () => tvNoise, v => tvNoise = v, () => tvNoiseCoroutine = null, 0f, duration);
            ClearBgFilters(duration);
        }

        private void ClearBgFilters(float duration)
        {
            if (duration <= 0f)
            {
                StopCoroutineSafe(ref bgGrayCoroutine);
                StopCoroutineSafe(ref bgSepiaCoroutine);
                StopCoroutineSafe(ref bgBlurCoroutine);
                StopCoroutineSafe(ref bgTintCoroutine);
                bgGray = 0f;
                bgSepia = 0f;
                bgBlur = 0f;
                bgTintColor.a = 0f;
                targetBgGray = 0f;
                targetBgSepia = 0f;
                targetBgBlur = 0f;
                targetBgTintAlpha = 0f;
                SyncBgFilter();
                return;
            }

            TweenScalar(ref bgGrayCoroutine, ref targetBgGray, () => bgGray, v => { bgGray = v; SyncBgFilter(); }, () => bgGrayCoroutine = null, 0f, duration);
            TweenScalar(ref bgSepiaCoroutine, ref targetBgSepia, () => bgSepia, v => { bgSepia = v; SyncBgFilter(); }, () => bgSepiaCoroutine = null, 0f, duration);
            TweenScalar(ref bgBlurCoroutine, ref targetBgBlur, () => bgBlur, v => { bgBlur = v; SyncBgFilter(); }, () => bgBlurCoroutine = null, 0f, duration, clamp01: false);
            TweenScalar(ref bgTintCoroutine, ref targetBgTintAlpha, () => bgTintColor.a, v => { bgTintColor.a = v; SyncBgFilter(); }, () => bgTintCoroutine = null, 0f, duration);
        }

        private IEnumerator WaveShortCoroutine(float peakIntensity, float duration)
        {
            var rampTime = duration * 0.2f;
            var fadeTime = duration * 0.8f;
            var startVal = wave;
            var elapsed = 0f;

            while (elapsed < rampTime)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = rampTime > 0f ? Mathf.Clamp01(elapsed / rampTime) : 1f;
                wave = Mathf.Lerp(startVal, peakIntensity, t);
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < fadeTime)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = fadeTime > 0f ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / fadeTime)) : 1f;
                wave = Mathf.Lerp(peakIntensity, 0f, t);
                yield return null;
            }

            wave = 0f;
            waveCoroutine = null;
        }

        private void TweenScalar(
            ref Coroutine slot,
            ref float targetField,
            Func<float> getter,
            Action<float> setter,
            Action clearSlot,
            float target,
            float duration,
            bool clamp01 = true)
        {
            StopCoroutineSafe(ref slot);

            target = clamp01 ? Mathf.Clamp01(target) : target;
            targetField = target;
            if (duration <= 0f)
            {
                setter(target);
                return;
            }

            slot = StartCoroutine(TweenScalarCoroutine(getter, setter, clearSlot, target, duration));
        }

        private IEnumerator TweenScalarCoroutine(
            Func<float> getter,
            Action<float> setter,
            Action clearSlot,
            float target,
            float duration)
        {
            var start = getter();
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                setter(Mathf.LerpUnclamped(start, target, t));
                yield return null;
            }

            setter(target);
            clearSlot?.Invoke();
        }

        private IEnumerator FlashCoroutine(Color color, float duration)
        {
            var rampTime = duration * 0.15f;
            var fadeTime = duration * 0.85f;
            var startAlpha = flashColor.a;
            var elapsed = 0f;

            while (elapsed < rampTime)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = rampTime > 0f ? Mathf.Clamp01(elapsed / rampTime) : 1f;
                flashColor = new Color(color.r, color.g, color.b, Mathf.Lerp(startAlpha, 1f, t));
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < fadeTime)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = fadeTime > 0f ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / fadeTime)) : 1f;
                flashColor = new Color(color.r, color.g, color.b, Mathf.Lerp(1f, 0f, t));
                yield return null;
            }

            flashColor = new Color(color.r, color.g, color.b, 0f);
            flashCoroutine = null;
        }

        private void EnsureMaterial()
        {
            if (filterMaterial != null) return;
            var shader = Resources.Load<Shader>("ArisStudioScreenFilter") ?? Shader.Find("Hidden/ArisStudio/ScreenFilter");
            if (shader != null)
            {
                filterMaterial = new Material(shader)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
        }

        private void StopAllFilterCoroutines()
        {
            StopCoroutineSafe(ref grayCoroutine);
            StopCoroutineSafe(ref sepiaCoroutine);
            StopCoroutineSafe(ref blurCoroutine);
            StopCoroutineSafe(ref vignetteCoroutine);
            StopCoroutineSafe(ref invertCoroutine);
            StopCoroutineSafe(ref flashCoroutine);
            StopCoroutineSafe(ref tintCoroutine);
            StopCoroutineSafe(ref waveCoroutine);
            StopCoroutineSafe(ref tvNoiseCoroutine);
            StopCoroutineSafe(ref bgGrayCoroutine);
            StopCoroutineSafe(ref bgSepiaCoroutine);
            StopCoroutineSafe(ref bgBlurCoroutine);
            StopCoroutineSafe(ref bgTintCoroutine);
        }

        private void StopCoroutineSafe(ref Coroutine routine)
        {
            if (routine != null)
            {
                StopCoroutine(routine);
                routine = null;
            }
        }

        private static void ParseIntensityAndDuration(
            string[] tokens,
            int startIndex,
            out float intensity,
            out float dur,
            float defaultIntensity = 1f,
            float defaultDuration = DefaultFilterDuration,
            float maxIntensity = 1f)
        {
            intensity = tokens.Length > startIndex && TryParseFloat(tokens[startIndex], out var pi)
                ? Mathf.Clamp(pi, 0f, maxIntensity)
                : defaultIntensity;
            dur = tokens.Length > startIndex + 1 && TryParseFloat(tokens[startIndex + 1], out var pd)
                ? pd
                : defaultDuration;
        }

        private static bool TryParseColor(string token, out Color color)
        {
            if (string.IsNullOrEmpty(token))
            {
                color = Color.white;
                return false;
            }

            switch (token.ToLowerInvariant())
            {
                case "white":
                    color = Color.white;
                    return true;
                case "black":
                    color = Color.black;
                    return true;
                case "red":
                    color = Color.red;
                    return true;
                case "blue":
                    color = Color.blue;
                    return true;
                case "green":
                    color = Color.green;
                    return true;
                case "yellow":
                    color = Color.yellow;
                    return true;
                default:
                    return ColorUtility.TryParseHtmlString(token, out color);
            }
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }

    /// <summary>
    /// 运行时多相机分层隔离（零 .unity 修改）：
    /// - Main Camera (Layer 0 Default 等)：渲染 BackSide 背景、L2D/SpineBG、AboveBg/AboveChar 特效、角色立绘，并挂载 ScreenFilterEffect / SpeedLine 后处理；
    /// - UiOverlayCamera (Layer 5 UI, depth = main + 1, clearFlags = Depth)：独立渲染 FrontSide Canvas UI（对话框、选项、菜单、Banner、Label、Log 等），彻底隔绝全屏后处理污染；
    /// - AboveAllFxCamera (Layer 30, depth = main + 2, clearFlags = Depth)：渲染官方第 3 层 AboveAll 特效（位于对话框之上）。
    /// </summary>
    public static class UiCameraSeparation
    {
        public const int BackLayer = 0;
        public const int UiLayer = 5;
        public const int AboveAllFxLayer = 30;

        private static readonly Vector3 StageBaselinePosition =
            new Vector3(0f, OfficialScenarioSpace.SlotPivotWorldY, -10f);

        private static Camera mainCam;
        private static Camera uiOverlayCamera;
        private static Camera aboveAllFxCamera;
        private static Canvas backSideCanvas;
        private static Canvas frontSideCanvas;
        private static int backSideLayerFingerprint;
        private static int frontSideLayerFingerprint;
        private static bool layerSyncRequested = true;
        private static UiCameraSeparationDriver driver;

        public static Camera UiOverlayCamera => uiOverlayCamera;
        public static Camera AboveAllFxCamera => aboveAllFxCamera;
        public static bool IsInitialized => uiOverlayCamera != null && aboveAllFxCamera != null;

        public static void RequestLayerSync()
        {
            layerSyncRequested = true;
        }

        private static float ComputeStageBaselineOrthoSize(Camera cam)
        {
            var aspect = cam != null && cam.aspect > 0.001f
                ? cam.aspect
                : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);
            return OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
        }

        public static void EnsureInitialized()
        {
            if (!Application.isPlaying) return;

            if (mainCam == null)
            {
                mainCam = Camera.main;
            }
            if (mainCam == null) return;

            var stageOrtho = ComputeStageBaselineOrthoSize(mainCam);

            if (uiOverlayCamera == null)
            {
                var existing = GameObject.Find("UiOverlayCamera");
                if (existing != null)
                {
                    uiOverlayCamera = existing.GetComponent<Camera>() ?? existing.AddComponent<Camera>();
                }
                else
                {
                    var go = new GameObject("UiOverlayCamera");
                    uiOverlayCamera = go.AddComponent<Camera>();
                }

                uiOverlayCamera.clearFlags = CameraClearFlags.Depth;
                uiOverlayCamera.cullingMask = 1 << UiLayer;
                uiOverlayCamera.orthographic = true;
                uiOverlayCamera.orthographicSize = stageOrtho;
                uiOverlayCamera.transform.position = StageBaselinePosition;
                uiOverlayCamera.transform.rotation = Quaternion.identity;
                uiOverlayCamera.useOcclusionCulling = false;
            }

            if (aboveAllFxCamera == null)
            {
                var existing = GameObject.Find("AboveAllFxCamera");
                if (existing != null)
                {
                    aboveAllFxCamera = existing.GetComponent<Camera>() ?? existing.AddComponent<Camera>();
                }
                else
                {
                    var go = new GameObject("AboveAllFxCamera");
                    aboveAllFxCamera = go.AddComponent<Camera>();
                }

                aboveAllFxCamera.clearFlags = CameraClearFlags.Depth;
                aboveAllFxCamera.cullingMask = 1 << AboveAllFxLayer;
                aboveAllFxCamera.orthographic = true;
                aboveAllFxCamera.orthographicSize = stageOrtho;
                aboveAllFxCamera.transform.position = StageBaselinePosition;
                aboveAllFxCamera.transform.rotation = Quaternion.identity;
                aboveAllFxCamera.useOcclusionCulling = false;
            }

            if (driver == null && uiOverlayCamera != null)
            {
                driver = uiOverlayCamera.GetComponent<UiCameraSeparationDriver>()
                         ?? uiOverlayCamera.gameObject.AddComponent<UiCameraSeparationDriver>();
            }

            layerSyncRequested = true;
            SyncOverlayCameras();
        }

        public static void SyncOverlayCameras()
        {
            if (!Application.isPlaying) return;

            if (mainCam == null)
            {
                mainCam = Camera.main;
            }
            if (mainCam == null) return;

            ResolveCanvases();

            var forceLayerSync = layerSyncRequested;
            layerSyncRequested = false;

            if (backSideCanvas != null)
            {
                if (backSideCanvas.worldCamera != mainCam)
                {
                    backSideCanvas.worldCamera = mainCam;
                    forceLayerSync = true;
                }
                SyncCanvasLayerIfChanged(backSideCanvas.transform, BackLayer, ref backSideLayerFingerprint, forceLayerSync);
            }

            if (frontSideCanvas != null && uiOverlayCamera != null)
            {
                if (frontSideCanvas.worldCamera != uiOverlayCamera)
                {
                    frontSideCanvas.worldCamera = uiOverlayCamera;
                    forceLayerSync = true;
                }
                SyncCanvasLayerIfChanged(frontSideCanvas.transform, UiLayer, ref frontSideLayerFingerprint, forceLayerSync);
                mainCam.cullingMask &= ~(1 << UiLayer);
            }

            mainCam.cullingMask &= ~(1 << AboveAllFxLayer);

            var stageOrtho = ComputeStageBaselineOrthoSize(mainCam);

            if (uiOverlayCamera != null)
            {
                uiOverlayCamera.clearFlags = CameraClearFlags.Depth;
                uiOverlayCamera.cullingMask = 1 << UiLayer;
                uiOverlayCamera.depth = mainCam.depth + 1f;
                uiOverlayCamera.nearClipPlane = mainCam.nearClipPlane;
                uiOverlayCamera.farClipPlane = mainCam.farClipPlane;
                uiOverlayCamera.allowHDR = mainCam.allowHDR;
                uiOverlayCamera.allowMSAA = mainCam.allowMSAA;
                uiOverlayCamera.renderingPath = mainCam.renderingPath;
                uiOverlayCamera.targetDisplay = mainCam.targetDisplay;
                uiOverlayCamera.rect = mainCam.rect;
                uiOverlayCamera.orthographic = true;
                uiOverlayCamera.orthographicSize = stageOrtho;
                uiOverlayCamera.transform.position = StageBaselinePosition;
                uiOverlayCamera.transform.rotation = Quaternion.identity;
            }

            if (aboveAllFxCamera != null)
            {
                aboveAllFxCamera.clearFlags = CameraClearFlags.Depth;
                aboveAllFxCamera.cullingMask = 1 << AboveAllFxLayer;
                aboveAllFxCamera.depth = mainCam.depth + 2f;
                aboveAllFxCamera.nearClipPlane = mainCam.nearClipPlane;
                aboveAllFxCamera.farClipPlane = mainCam.farClipPlane;
                aboveAllFxCamera.allowHDR = mainCam.allowHDR;
                aboveAllFxCamera.allowMSAA = mainCam.allowMSAA;
                aboveAllFxCamera.renderingPath = mainCam.renderingPath;
                aboveAllFxCamera.targetDisplay = mainCam.targetDisplay;
                aboveAllFxCamera.rect = mainCam.rect;
                aboveAllFxCamera.orthographic = true;
                aboveAllFxCamera.orthographicSize = stageOrtho;
                aboveAllFxCamera.transform.position = StageBaselinePosition;
                aboveAllFxCamera.transform.rotation = Quaternion.identity;
            }
        }

        private static void SyncCanvasLayerIfChanged(Transform root, int targetLayer, ref int cachedFingerprint, bool force)
        {
            if (root == null) return;
            var fingerprint = ComputeHierarchyFingerprint(root, targetLayer);
            if (!force && fingerprint == cachedFingerprint) return;

            SetLayerRecursively(root, targetLayer);
            cachedFingerprint = ComputeHierarchyFingerprint(root, targetLayer);
        }

        private static int ComputeHierarchyFingerprint(Transform root, int expectedLayer)
        {
            unchecked
            {
                var hash = 17;
                hash = hash * 31 + root.GetInstanceID();
                hash = hash * 31 + root.hierarchyCount;
                hash = hash * 31 + (root.gameObject.layer == expectedLayer ? 1 : 0);
                var directCount = root.childCount;
                hash = hash * 31 + directCount;
                for (var i = 0; i < directCount; i++)
                {
                    var child = root.GetChild(i);
                    hash = hash * 31 + child.GetInstanceID();
                    hash = hash * 31 + child.childCount;
                    hash = hash * 31 + (child.gameObject.layer == expectedLayer ? 1 : 0);
                }
                return hash;
            }
        }

        public static void SetLayerRecursively(Transform root, int targetLayer)
        {
            if (root == null) return;
            if (root.gameObject.layer != targetLayer)
            {
                root.gameObject.layer = targetLayer;
            }

            var count = root.childCount;
            for (var i = 0; i < count; i++)
            {
                SetLayerRecursively(root.GetChild(i), targetLayer);
            }
        }

        private static void ResolveCanvases()
        {
            if (backSideCanvas == null)
            {
                var backGo = GameObject.Find("BackSide");
                if (backGo != null)
                {
                    backSideCanvas = backGo.GetComponent<Canvas>();
                }
            }

            if (frontSideCanvas == null)
            {
                var frontGo = GameObject.Find("FrontSide");
                if (frontGo != null)
                {
                    frontSideCanvas = frontGo.GetComponent<Canvas>();
                }
            }
        }

        [DefaultExecutionOrder(500)]
        private sealed class UiCameraSeparationDriver : MonoBehaviour
        {
            private void LateUpdate()
            {
                SyncOverlayCameras();
            }

            private void OnDestroy()
            {
                if (driver == this)
                {
                    driver = null;
                    uiOverlayCamera = null;
                    aboveAllFxCamera = null;
                    backSideCanvas = null;
                    frontSideCanvas = null;
                    mainCam = null;
                    backSideLayerFingerprint = 0;
                    frontSideLayerFingerprint = 0;
                    layerSyncRequested = true;
                }
            }
        }
    }
}

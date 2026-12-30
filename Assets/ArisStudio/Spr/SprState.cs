using System;
using System.Collections.Generic;
using System.Linq;
using ArisStudio.ScreenEffect;
using Spine;
using Spine.Unity;
using UnityEngine;

namespace ArisStudio.Spr
{
    internal struct PortraitFade
    {
        internal const float Duration = 0.7f;
        private static readonly Color DisappearColor = new Color(0.004f, 0.004f, 0.004f, 1f);
        private Color start;
        private float elapsed;

        public bool IsActive { get; private set; }
        public bool IsShowing { get; private set; }

        public void Begin(bool show, Color current, bool visible)
        {
            start = show ? Color.black : current;
            elapsed = 0f;
            IsShowing = show;
            IsActive = visible || show;
        }

        public bool Advance()
        {
            elapsed += VideoExportController.ScenarioRenderDelta;
            return elapsed >= Duration;
        }

        public Color Evaluate(Color visibleColor)
        {
            if (!IsActive) return visibleColor;

            var t = Mathf.Clamp01(elapsed / Duration);
            return Color.LerpUnclamped(start, IsShowing ? visibleColor : DisappearColor, t * t * (3f - 2f * t));
        }

        public void Snap() => elapsed = Duration;
        public void Stop() => IsActive = false;
    }

    public class SprState : MonoBehaviour
    {
        private SkeletonAnimation sa;
        private MaterialPropertyBlock mpb;
        private MeshRenderer md;

        private CharState cs;
        private Material defaultTemplateMaterial;
        private Material commTemplateMaterial;
        private Material[] initialAtlasMaterials;
        private Material[] defaultSlotMaterials;
        private Material[] commSlotMaterials;
        private Material[] glitchSlotMaterials;
        private readonly List<Material> ownedRuntimeMaterials = new List<Material>();
        private bool isSilhouette;
        private bool isWhiteSilhouette;
        private bool isGlitch;
        private bool initialIsComm;
        private string initialSkinName;
        private float currentHighlight = 1f;
        private int colorFilterMode;
        private float colorFilterAmount;

        public bool IsAnySilhouette => isSilhouette || isWhiteSilhouette;
        public bool HasActiveTransition => isSpr ? portraitFade.IsActive : (cs != null && cs.HasActiveTransition);

        //EyeClose
        private bool isEyeClose;
        private float closeTimer;
        private float nextBlinkInterval;
        private string eyeCloseName;
        private const float MinBlinkInterval = 3.5f;
        private const float MaxBlinkInterval = 4.5f;
        private const float DoubleBlinkChance = 0.35f;
        private const float DoubleBlinkGap = 0.05f;
        private Spine.Animation baseIdle, baseExpression;
        private readonly HashSet<int> customTracks = new HashSet<int>();
        private const int EyeBlinkTrackIndex = 2;

        //Show, Hide
        private PortraitFade portraitFade;
        internal float AuthorOpacity { get; private set; } = 1f;

        internal void SetAuthorOpacity(float value)
        {
            AuthorOpacity = Mathf.Clamp01(value);
            if (!isSpr && cs != null) cs.SetAuthorOpacity(AuthorOpacity);
            else ApplyCurrentVisualState();
        }
        private ScenarioColorFilter? scenarioColorFilter;
        private Color displayColor = Color.white;

        private bool isSpr;

        public bool IsComm { get; set; }

        private static readonly int FillPhase = Shader.PropertyToID("_FillPhase");
        private static readonly int Color1 = Shader.PropertyToID("_Color");
        private static readonly int FillColorId = Shader.PropertyToID("_FillColor");

        private static readonly int BlackPointId = Shader.PropertyToID("_Black");
        private static readonly int GlitchIntensityId = Shader.PropertyToID("_GlitchIntensity");
        private static readonly int ColorFilterModeId = Shader.PropertyToID("_ColorFilterMode");
        private static readonly int ColorFilterAmountId = Shader.PropertyToID("_ColorFilterAmount");
        private static readonly int StraightAlphaInputId = Shader.PropertyToID("_StraightAlphaInput");
        private const string StraightAlphaKeyword = "_STRAIGHT_ALPHA_INPUT";

        public static void ConfigureStraightAlphaMode(Material mat, bool straightAlpha)
        {
            if (mat == null || !mat.HasProperty(StraightAlphaInputId)) return;
            if (straightAlpha)
            {
                mat.SetFloat(StraightAlphaInputId, 1f);
                mat.EnableKeyword(StraightAlphaKeyword);
            }
            else
            {
                mat.SetFloat(StraightAlphaInputId, 0f);
                mat.DisableKeyword(StraightAlphaKeyword);
            }
        }

        private static bool ResolveSourceStraightAlpha(Material sourceMat)
        {
            if (sourceMat != null && sourceMat.HasProperty(StraightAlphaInputId))
            {
                return sourceMat.IsKeywordEnabled(StraightAlphaKeyword) ||
                       sourceMat.GetFloat(StraightAlphaInputId) >= 0.5f;
            }
            return true;
        }

        // Official BA "Unlit/RGB Glitch" shader for ScenarioCharacterShapes.Glitch.
        private const string RgbGlitchShaderResource = "ArisStudioRgbGlitch";
        private const string RgbGlitchShaderName = "Hidden/ArisStudio/RgbGlitch";
        private static Shader rgbGlitchShader;
        private static bool rgbGlitchShaderLoadAttempted;

        public static Shader GetRgbGlitchShader()
        {
            if (rgbGlitchShader == null && !rgbGlitchShaderLoadAttempted)
            {
                rgbGlitchShaderLoadAttempted = true;
                rgbGlitchShader = Resources.Load<Shader>(RgbGlitchShaderResource)
                                  ?? Shader.Find(RgbGlitchShaderName);
                if (rgbGlitchShader == null)
                {
                    Debug.LogWarning($"[ArisStudio] Resources/{RgbGlitchShaderResource} shader not found.");
                }
            }

            return rgbGlitchShader;
        }

        // Official BA scan line texture for "Spine/Skeleton MX Portrait Noise" (Comm.shader), loaded once.
        private const string CommScanLinesResource = "tex_spine_scan_lines";
        private static readonly int PortraitNoiseTex = Shader.PropertyToID("_PortraitNoiseTex");
        private static readonly int PortraitNoiseTexOn = Shader.PropertyToID("_PortraitNoiseTexOn");
        private static Texture2D commScanLinesTexture;
        private static bool commScanLinesLoadAttempted;

        private static Texture2D GetCommScanLinesTexture()
        {
            if (commScanLinesTexture == null && !commScanLinesLoadAttempted)
            {
                commScanLinesLoadAttempted = true;
                commScanLinesTexture = Resources.Load<Texture2D>(CommScanLinesResource);
                if (commScanLinesTexture != null)
                {
                    commScanLinesTexture.wrapMode = TextureWrapMode.Repeat;
                }
                else
                {
                    Debug.LogWarning($"[ArisStudio] Resources/{CommScanLinesResource} not found, Comm shader uses analytic scan lines.");
                }
            }

            return commScanLinesTexture;
        }

        /// <summary>
        /// Binds the official scan line texture to a Comm (Portrait Noise) material. No-op for non-Comm materials.
        /// </summary>
        public static void BindCommNoiseTexture(Material mat)
        {
            if (mat == null || !mat.HasProperty(PortraitNoiseTex)) return;
            var tex = GetCommScanLinesTexture();
            if (tex == null) return;
            mat.SetTexture(PortraitNoiseTex, tex);
            if (mat.HasProperty(PortraitNoiseTexOn))
            {
                mat.SetFloat(PortraitNoiseTexOn, 1f);
            }
        }

        private static void BindCommNoiseTexture(IEnumerable<Material> mats)
        {
            if (mats == null) return;
            foreach (var mat in mats)
            {
                BindCommNoiseTexture(mat);
            }
        }

        /// <summary>
        /// 为 Comm (Portrait Noise) 材质写入形态参数：WhiteSilhouette 把黑点 _Black 提到纯白，
        /// 关闭时回到模板材质 (Signal) 的原始值。27_comm_signal 原始撕裂参数保持不动。
        /// </summary>
        public static void ApplyCommShapeParams(Material mat, bool whiteSilhouette, Material template)
        {
            if (mat == null) return;
            var source = template != null && template != mat ? template : null;

            if (mat.HasProperty(BlackPointId))
            {
                mat.SetColor(BlackPointId, whiteSilhouette
                    ? Color.white
                    : (source != null && source.HasProperty(BlackPointId) ? source.GetColor(BlackPointId) : new Color(0f, 0f, 0f, 0f)));
            }
        }

        /// <summary>SFill 默认填充色 (SFill.mat 为纯黑)。</summary>
        public static Color GetDefaultFillColor(Material template)
        {
            return template != null && template.HasProperty(FillColorId) ? template.GetColor(FillColorId) : Color.black;
        }

        /// <summary>解析单角色滤镜模式：0=None, 1=Gray, 2=Sepia。</summary>
        public static bool TryParseColorFilterMode(string mode, out int filterMode)
        {
            filterMode = 0;
            if (string.IsNullOrWhiteSpace(mode))
            {
                return true;
            }

            switch (mode.Trim().ToLowerInvariant())
            {
                case "none":
                case "off":
                case "clear":
                case "reset":
                case "normal":
                case "0":
                    filterMode = 0;
                    return true;
                case "gray":
                case "grey":
                case "grayscale":
                case "1":
                    filterMode = 1;
                    return true;
                case "sepia":
                case "nostalgia":
                case "2":
                    filterMode = 2;
                    return true;
                default:
                    return false;
            }
        }

        // Update is called once per frame
        private void Update()
        {
            if (isEyeClose && !customTracks.Contains(1) && !customTracks.Contains(EyeBlinkTrackIndex) && sa != null && sa.AnimationState != null && !string.IsNullOrEmpty(eyeCloseName))
            {
                closeTimer += Time.deltaTime;
                if (closeTimer >= nextBlinkInterval)
                {
                    var firstBlink = sa.AnimationState.SetAnimation(EyeBlinkTrackIndex, eyeCloseName, false);
                    if (UnityEngine.Random.value < DoubleBlinkChance)
                    {
                        float secondDelay = firstBlink?.Animation != null
                            ? firstBlink.Animation.Duration + DoubleBlinkGap
                            : DoubleBlinkGap;
                        sa.AnimationState.AddAnimation(EyeBlinkTrackIndex, eyeCloseName, false, secondDelay);
                    }
                    sa.AnimationState.AddEmptyAnimation(EyeBlinkTrackIndex, 0f, 0f);

                    ResetBlinkTimer();
                }
            }

            if (!portraitFade.IsActive) return;

            var finished = portraitFade.Advance();
            ApplyCurrentVisualState();
            if (finished) FinishFade();
        }

        private void FinishFade()
        {
            portraitFade.Stop();
            if (portraitFade.IsShowing) ApplyCurrentVisualState();
            else (sa != null ? sa.gameObject : gameObject).SetActive(false);
        }

        private void ResetBlinkTimer()
        {
            closeTimer = 0f;
            nextBlinkInterval = UnityEngine.Random.Range(MinBlinkInterval, MaxBlinkInterval);
        }

        private void OnDestroy()
        {
            for (var i = 0; i < ownedRuntimeMaterials.Count; i++)
            {
                if (ownedRuntimeMaterials[i] != null)
                {
                    Destroy(ownedRuntimeMaterials[i]);
                }
            }
            ownedRuntimeMaterials.Clear();
        }

        public void SprInit(Material defMat, Material commMat, Material[] instanceAtlasPages)
        {
            sa = GetComponent<SkeletonAnimation>();
            baseIdle = sa?.AnimationState?.GetCurrent(0)?.Animation;
            md = GetComponent<MeshRenderer>();
            defaultTemplateMaterial = defMat;
            commTemplateMaterial = commMat;
            var firstPage = instanceAtlasPages.Length > 0 ? instanceAtlasPages[0] : null;
            IsComm = firstPage != null && (firstPage.name.StartsWith("Comm", StringComparison.OrdinalIgnoreCase) ||
                     (firstPage.shader != null && firstPage.shader.name == "Comm"));
            initialIsComm = IsComm;
            initialSkinName = sa != null && sa.Skeleton != null && sa.Skeleton.Skin != null
                ? sa.Skeleton.Skin.Name
                : null;
            isSpr = true;
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            portraitFade.Stop();
            displayColor = Color.white;
            initialAtlasMaterials = null;
            defaultSlotMaterials = null;
            commSlotMaterials = null;
            glitchSlotMaterials = null;
            if (md != null) BindCommNoiseTexture(md.sharedMaterials);
            if (sa != null && sa.skeletonDataAsset != null && sa.skeletonDataAsset.atlasAssets != null)
            {
                foreach (var atlasAsset in sa.skeletonDataAsset.atlasAssets)
                {
                    if (atlasAsset != null) BindCommNoiseTexture(atlasAsset.Materials);
                }
            }
            // SprFactory creates fresh atlas page materials per loaded instance; store every
            // page, including pages that do not contribute a submesh in the initial pose.
            initialAtlasMaterials = instanceAtlasPages;
            if (IsComm) commSlotMaterials = instanceAtlasPages;
            else defaultSlotMaterials = instanceAtlasPages;
            InitializeDefaultBlink();
        }

        /// <summary>
        /// 角色创建并初始化待机动画后立即检测默认眨眼轨道（自动尝试绑定 "01" 或对应 Eye_Close_01），
        /// 使角色仅 show 而未显式调用 state 时也能按 3.5..4.5s 自然随机眨眼。
        /// </summary>
        public void InitializeDefaultBlink()
        {
            isEyeClose = false;
            eyeCloseName = null;
            ResetBlinkTimer();

            if (!isSpr || sa == null || sa.Skeleton == null || sa.Skeleton.Data == null)
            {
                return;
            }

            var resolvedBlink = ResolveEyeCloseAnimation("01");
            if (!string.IsNullOrEmpty(resolvedBlink))
            {
                eyeCloseName = resolvedBlink;
                isEyeClose = true;
            }
        }

        public void CharInit(Dictionary<string, Sprite> charSpriteList, Material defMat = null, Material commMat = null)
        {
            defaultTemplateMaterial = defMat;
            commTemplateMaterial = commMat;
            cs = GetComponent<CharState>();
            cs.Init(charSpriteList, defMat, commMat);
            isSpr = false;
            initialIsComm = IsComm;
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            portraitFade.Stop();
            displayColor = Color.white;
        }

        private void TrackOwnedMaterial(Material mat)
        {
            if (mat != null && !ownedRuntimeMaterials.Contains(mat))
            {
                ownedRuntimeMaterials.Add(mat);
                if (portraitQueue.HasValue) mat.renderQueue = portraitQueue.Value;
            }
        }

        private Material[] EnsureSlotMaterials(bool wantComm)
        {
            if (wantComm && commSlotMaterials != null) return commSlotMaterials;
            if (!wantComm && defaultSlotMaterials != null) return defaultSlotMaterials;

            var source = initialAtlasMaterials ?? (wantComm ? defaultSlotMaterials : commSlotMaterials);
            if (source == null && md != null)
            {
                source = md.sharedMaterials;
            }
            var template = wantComm ? commTemplateMaterial : defaultTemplateMaterial;
            if (source == null || source.Length == 0 || template == null) return null;

            var built = new Material[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                var mat = new Material(template)
                {
                    name = wantComm ? "Comm (Instance)" : "SFill (Instance)",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (source[i] != null)
                {
                    mat.mainTexture = source[i].mainTexture;
                }
                if (wantComm)
                {
                    BindCommNoiseTexture(mat);
                }
                else
                {
                    ConfigureStraightAlphaMode(mat, ResolveSourceStraightAlpha(source[i]));
                }
                if (scenarioColorFilter.HasValue) ScenarioColorFilter.Apply(mat, scenarioColorFilter);
                built[i] = mat;
                TrackOwnedMaterial(mat);
            }

            if (wantComm) commSlotMaterials = built;
            else defaultSlotMaterials = built;
            return built;
        }

        private Material[] EnsureGlitchSlotMaterials()
        {
            if (glitchSlotMaterials != null) return glitchSlotMaterials;

            var glitchShader = GetRgbGlitchShader();
            if (glitchShader == null) return null;

            var source = initialAtlasMaterials ?? defaultSlotMaterials ?? commSlotMaterials;
            if (source == null && md != null)
            {
                source = md.sharedMaterials;
            }
            if (source == null || source.Length == 0) return null;

            var built = new Material[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                var mat = new Material(glitchShader)
                {
                    name = "RgbGlitch (Instance)",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (source[i] != null)
                {
                    mat.mainTexture = source[i].mainTexture;
                }
                ConfigureStraightAlphaMode(mat, ResolveSourceStraightAlpha(source[i]));
                mat.SetFloat(GlitchIntensityId, 1.0f);
                mat.SetColor(Color1, Color.white);
                mat.SetColor(BlackPointId, new Color(0f, 0f, 0f, 0f));
                if (scenarioColorFilter.HasValue) ScenarioColorFilter.Apply(mat, scenarioColorFilter);
                built[i] = mat;
                TrackOwnedMaterial(mat);
            }

            glitchSlotMaterials = built;
            return built;
        }

        private bool ApplyActiveSlotMaterials()
        {
            var targetMaterials = isGlitch
                ? EnsureGlitchSlotMaterials()
                : EnsureSlotMaterials(IsComm);
            if (targetMaterials == null) return false;

            if (sa != null)
            {
                sa.CustomMaterialOverride.Clear();
                if (initialAtlasMaterials != null && targetMaterials != initialAtlasMaterials)
                {
                    var count = Math.Min(initialAtlasMaterials.Length, targetMaterials.Length);
                    for (var i = 0; i < count; i++)
                    {
                        if (initialAtlasMaterials[i] != null &&
                            targetMaterials[i] != null &&
                            initialAtlasMaterials[i] != targetMaterials[i])
                        {
                            sa.CustomMaterialOverride[initialAtlasMaterials[i]] = targetMaterials[i];
                        }
                    }
                }
            }

            if (md != null)
            {
                md.sharedMaterials = targetMaterials;
            }

            return true;
        }

        private Material[] GetCommMaterials()
        {
            if (md == null) return null;
            if (commSlotMaterials != null) return commSlotMaterials;

            var ensured = EnsureSlotMaterials(true);
            if (ensured != null) return ensured;

            var cloned = md.materials;
            if (cloned != null)
            {
                for (var i = 0; i < cloned.Length; i++)
                {
                    if (scenarioColorFilter.HasValue) ScenarioColorFilter.Apply(cloned[i], scenarioColorFilter);
                    TrackOwnedMaterial(cloned[i]);
                }
                commSlotMaterials = cloned;
            }

            return commSlotMaterials;
        }

        private void SetCommMaterialsColor(Color color)
        {
            var mats = GetCommMaterials();
            if (mats == null) return;
            for (var i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null)
                {
                    mats[i].SetColor(Color1, color);
                }
            }
        }

        private void ApplyCommShapeParamsToSlots()
        {
            var mats = GetCommMaterials();
            if (mats == null) return;
            for (var i = 0; i < mats.Length; i++)
            {
                ApplyCommShapeParams(mats[i], isWhiteSilhouette, commTemplateMaterial);
            }
        }

        private void ApplyGlitchMaterialsVisual(Color color)
        {
            if (glitchSlotMaterials == null) return;
            var black = isWhiteSilhouette ? Color.white : new Color(0f, 0f, 0f, 0f);
            for (var i = 0; i < glitchSlotMaterials.Length; i++)
            {
                var mat = glitchSlotMaterials[i];
                if (mat == null) continue;
                mat.SetColor(Color1, color);
                mat.SetColor(BlackPointId, black);
                mat.SetFloat(GlitchIntensityId, 1.0f);
            }
            ApplyColorFilterToMaterials(glitchSlotMaterials);
        }

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            scenarioColorFilter = filter;
            if (!isSpr)
            {
                cs?.SetScenarioColorFilter(filter);
                return;
            }

            // Runtime atlas materials are created per portrait. Include pages outside the current pose.
            var atlases = sa != null ? sa.skeletonDataAsset?.atlasAssets : null;
            if (atlases != null)
            {
                foreach (var atlas in atlases)
                {
                    if (atlas != null) ApplyScenarioColorFilter(atlas.Materials);
                }
            }
            ApplyScenarioColorFilter(defaultSlotMaterials);
            ApplyScenarioColorFilter(commSlotMaterials);
            ApplyScenarioColorFilter(glitchSlotMaterials);
        }

        private void ApplyScenarioColorFilter(IEnumerable<Material> materials)
        {
            if (materials == null) return;
            foreach (var material in materials) ScenarioColorFilter.Apply(material, scenarioColorFilter);
        }

        private void ApplyColorFilterToMaterials(Material[] mats)
        {
            if (mats == null) return;
            for (var i = 0; i < mats.Length; i++)
            {
                var mat = mats[i];
                if (mat == null) continue;
                if (mat.HasProperty(ColorFilterModeId))
                {
                    mat.SetFloat(ColorFilterModeId, colorFilterMode);
                }
                if (mat.HasProperty(ColorFilterAmountId))
                {
                    mat.SetFloat(ColorFilterAmountId, colorFilterAmount);
                }
            }
        }

        private Color VisibleColor => isSilhouette ? Color.black :
            new Color(currentHighlight, currentHighlight, currentHighlight, 1f);

        private void ApplyCurrentVisualState()
        {
            displayColor = portraitFade.Evaluate(VisibleColor);
            displayColor.a *= AuthorOpacity;
            if (md == null) return;
            if (isGlitch)
            {
                ApplyGlitchMaterialsVisual(displayColor);
                md.SetPropertyBlock(null);
            }
            else if (IsComm)
            {
                SetCommMaterialsColor(displayColor);
                ApplyCommShapeParamsToSlots();
                ApplyColorFilterToMaterials(GetCommMaterials());
                md.SetPropertyBlock(null);
            }
            else
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                mpb.Clear();
                mpb.SetColor(Color1, displayColor);
                mpb.SetFloat(ColorFilterModeId, colorFilterMode);
                mpb.SetFloat(ColorFilterAmountId, colorFilterAmount);
                if (isWhiteSilhouette)
                {
                    mpb.SetColor(FillColorId, Color.white);
                    mpb.SetFloat(FillPhase, 1f);
                }
                else
                {
                    mpb.SetColor(FillColorId, GetDefaultFillColor(defaultTemplateMaterial));
                    mpb.SetFloat(FillPhase, 0f);
                }
                md.SetPropertyBlock(mpb);
            }
        }

        /// <summary>单角色独立滤镜：mode 支持 none|gray|sepia，amount 为 0..1 强度。</summary>
        public void SetColorFilter(string mode, float amount = 1f)
        {
            if (!TryParseColorFilterMode(mode, out var parsedMode))
            {
                Debug.LogWarning($"[ArisStudio] Unknown character color filter mode: {mode}");
                return;
            }

            var clampedAmount = parsedMode == 0 ? 0f : Mathf.Clamp01(amount);
            if (clampedAmount <= 0f)
            {
                parsedMode = 0;
            }

            colorFilterMode = parsedMode;
            colorFilterAmount = clampedAmount;

            if (isSpr)
            {
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.SetColorFilter(mode, amount);
            }
        }

        private int? portraitQueue;

        internal void SetPortraitQueue(int queue)
        {
            if (portraitQueue == queue) return;
            portraitQueue = queue;
            if (!isSpr)
            {
                cs.SetPortraitQueue(queue);
                return;
            }

            // A common sortingOrder keeps all portraits above AS background FX (0) and
            // below front FX (1050). Between portraits Unity compares the material queues.
            md.sortingOrder = 1;
            foreach (var page in initialAtlasMaterials)
                if (page != null) page.renderQueue = queue;
            foreach (var material in ownedRuntimeMaterials)
                if (material != null) material.renderQueue = queue;
        }

        public int GetSortingOrder()
        {
            if (isSpr)
            {
                if (md == null) md = GetComponent<MeshRenderer>();
                return md != null ? md.sortingOrder : 0;
            }

            return cs != null ? cs.GetSortingOrder() : 0;
        }

        public void SetSignal(bool enabled)
        {
            if (isSpr)
            {
                if (IsComm == enabled)
                {
                    if (!isGlitch && IsComm) ApplyCommShapeParamsToSlots();
                    return;
                }
                if (EnsureSlotMaterials(enabled) == null) return;

                IsComm = enabled;
                if (!isGlitch)
                {
                    ApplyActiveSlotMaterials();
                    ApplyCurrentVisualState();
                }
            }
            else if (cs != null)
            {
                cs.SetSignal(enabled);
            }
        }

        // Black controls _Color independently of White's fill.
        public void SetSilhouette(bool enabled)
        {
            isSilhouette = enabled;
            if (isSpr)
            {
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.SetSilhouette(enabled);
            }
        }

        // White controls the black point (_Black) or SFill coverage.
        public void SetWhiteSilhouette(bool enabled)
        {
            isWhiteSilhouette = enabled;
            if (isSpr)
            {
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.SetWhiteSilhouette(enabled);
            }
        }

        /// <summary>
        /// 官方 ScenarioCharacterShapes.Glitch：切换至官方 Unlit/RGB Glitch (Hidden/ArisStudio/RgbGlitch)
        /// 20-tap RGB 色差撕裂着色器；关闭时恢复 Comm (若开启了 Signal) 或默认 SFill 材质。
        /// </summary>
        public void SetGlitch(bool enabled)
        {
            if (!isSpr)
            {
                if (cs != null)
                {
                    cs.SetGlitch(enabled);
                }
                return;
            }

            if (enabled)
            {
                if (EnsureGlitchSlotMaterials() == null) return;
                isGlitch = true;
                ApplyActiveSlotMaterials();
                ApplyCurrentVisualState();
            }
            else
            {
                if (!isGlitch) return;
                isGlitch = false;
                ApplyActiveSlotMaterials();
                ApplyCurrentVisualState();
            }
        }

        public void Show()
        {
            if (isSpr)
            {
                var target = sa != null ? sa.gameObject : gameObject;
                portraitFade.Begin(true, displayColor, target.activeSelf);
                ApplyCurrentVisualState();
                target.SetActive(true);
            }
            else if (cs != null)
            {
                cs.Show();
            }
        }

        public void Hide()
        {
            GetComponent<SprMove>()?.StopShakes();
            if (isSpr)
            {
                var target = sa != null ? sa.gameObject : gameObject;
                portraitFade.Begin(false, new Color(displayColor.r, displayColor.g, displayColor.b, 1f), target.activeSelf);
            }
            else if (cs != null)
            {
                cs.Hide();
            }
        }

        public void CancelTransitionState(bool setVisible)
        {
            if (!setVisible) GetComponent<SprMove>()?.StopShakes();
            if (isSpr)
            {
                portraitFade.Stop();
                if (setVisible) ApplyCurrentVisualState();
                (sa != null ? sa.gameObject : gameObject).SetActive(setVisible);
            }
            else if (cs != null)
            {
                cs.CancelTransitionState(setVisible);
            }
            else
            {
                gameObject.SetActive(setVisible);
            }
        }

        public void SnapTransitionToEnd()
        {
            if (isSpr)
            {
                if (!portraitFade.IsActive) return;
                portraitFade.Snap();
                ApplyCurrentVisualState();
                FinishFade();
            }
            else if (cs != null)
            {
                cs.SnapTransitionToEnd();
            }
        }

        public void ResetPreviewVisualState()
        {
            portraitFade.Stop();
            AuthorOpacity = 1f;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            IsComm = initialIsComm;
            if (isSpr)
            {
                if (sa != null)
                {
                    baseExpression = null;
                    RestoreAnimationTracks();
                    sa.AnimationState?.ClearTrack(1);
                    sa.AnimationState?.ClearTrack(EyeBlinkTrackIndex);
                    if (sa.Skeleton != null)
                    {
                        if (!string.IsNullOrEmpty(initialSkinName) &&
                            sa.Skeleton.Data != null &&
                            sa.Skeleton.Data.FindSkin(initialSkinName) != null)
                        {
                            sa.Skeleton.SetSkin(initialSkinName);
                        }
                        else if (sa.Skeleton.Data != null && sa.Skeleton.Data.DefaultSkin != null)
                        {
                            sa.Skeleton.SetSkin(sa.Skeleton.Data.DefaultSkin);
                        }
                        sa.Skeleton.SetSlotsToSetupPose();
                    }
                }
                InitializeDefaultBlink();
                ApplyActiveSlotMaterials();
                ApplyColorFilterToMaterials(defaultSlotMaterials);
                ApplyColorFilterToMaterials(commSlotMaterials);
                ApplyColorFilterToMaterials(glitchSlotMaterials);
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.SetColorFilter("none", 0f);
                cs.ResetInitialSprite();
                cs.SetGlitch(false);
                cs.SetSilhouette(false);
                cs.SetWhiteSilhouette(false);
                cs.SetSignal(initialIsComm);
                cs.SetAuthorOpacity(1f);
                cs.HighLight(1f);
            }
        }

        internal float HighlightValue => currentHighlight;

        public void HighLight(float f)
        {
            currentHighlight = Mathf.Clamp01(f);
            if (isSpr)
            {
                if (isSilhouette) return;
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.HighLight(f);
            }
        }

        public void SetSkin(string skinName)
        {
            if (!isSpr || sa == null || sa.Skeleton == null || sa.Skeleton.Data == null || string.IsNullOrEmpty(skinName))
            {
                return;
            }

            if (sa.Skeleton.Data.FindSkin(skinName) == null)
            {
                Debug.LogWarning($"[ArisStudio] Spine skin not found: {skinName}");
                return;
            }

            sa.Skeleton.SetSkin(skinName);
            sa.Skeleton.SetSlotsToSetupPose();
        }

        internal void PlayAnimationTrack(string name, int slot, bool loop)
        {
            if (!isSpr || slot < 0 || sa?.AnimationState == null) return;
            var clip = sa.Skeleton.Data.FindAnimation(name);
            if (clip == null)
            {
                Debug.LogWarning($"[ArisStudio] Spine animation not found: {name}");
                return;
            }
            var state = sa.AnimationState;
            if (slot == 1 && !customTracks.Contains(EyeBlinkTrackIndex))
                state.ClearTrack(EyeBlinkTrackIndex);
            customTracks.Add(slot);
            state.ClearTrack(slot);
            state.SetAnimation(slot, clip, loop);
            // ClearTrack leaves unkeyed attachments and bones in their last pose.
            sa.Skeleton.SetToSetupPose();
            state.Apply(sa.Skeleton);
        }

        // Only base entries actually restarted on the known replay path
        // participate. Untouched idle and random blinking keep their clocks.
        private bool replayIdle, replayExpression;
        internal void EndBaseReplay() => replayIdle = replayExpression = false;

        internal void RestoreAnimationTracks(int? slot = null, bool replay = false)
        {
            if (customTracks.Count == 0 || sa?.AnimationState == null ||
                (slot.HasValue && !customTracks.Contains(slot.Value))) return;
            var state = sa.AnimationState;
            foreach (int index in customTracks)
            {
                if (slot.HasValue && index != slot.Value) continue;
                state.ClearTrack(index);
                var original = index == 0 ? baseIdle : index == 1 ? baseExpression : null;
                if (original == null) continue;
                state.SetAnimation(index, original, true);
                if (index == 0) replayIdle = replay;
                else replayExpression = replay;
            }
            if (slot.HasValue) customTracks.Remove(slot.Value);
            else customTracks.Clear();
            if (!slot.HasValue || slot.Value <= 2) ResetBlinkTimer();
            sa.Skeleton.SetToSetupPose();
            state.Apply(sa.Skeleton);
        }

        internal void CompensateActivationTick(float seconds)
        {
            if (sa?.AnimationState == null) return;
            void Rewind(int slot)
            {
                var clip = sa.AnimationState.GetCurrent(slot);
                if (clip != null) clip.TrackTime = Mathf.Max(0, clip.TrackTime - seconds);
            }
            foreach (var slot in customTracks) Rewind(slot);
            if (replayIdle && !customTracks.Contains(0)) Rewind(0);
            if (replayExpression && !customTracks.Contains(1)) Rewind(1);
        }

        internal void ReplayAnimationWait(float seconds)
        {
            if (sa?.AnimationState == null) return;
            if (customTracks.Count != 0)
            {
                sa.Update(seconds);
                return;
            }
            if (replayIdle && sa.AnimationState.GetCurrent(0) is Spine.TrackEntry idle)
                idle.TrackTime += seconds;
            if (replayExpression && sa.AnimationState.GetCurrent(1) is Spine.TrackEntry expression)
                expression.TrackTime += seconds;
        }

        public void SetState(string stateName) => SetState(stateName, false);

        internal void SetState(string stateName, bool replay)
        {
            if (isSpr)
            {
                if (sa == null || sa.Skeleton == null || sa.Skeleton.Data == null || sa.AnimationState == null) return;
                if (string.IsNullOrWhiteSpace(stateName)) return;

                var targetAnim = sa.Skeleton.Data.FindAnimation(stateName);
                if (targetAnim == null)
                {
                    Debug.LogWarning($"[ArisStudio] Spine state animation not found: {stateName}");
                    return;
                }

                baseExpression = targetAnim;
                RestoreAnimationTracks(null, replay);
                replayExpression = replay;
                isEyeClose = false;
                eyeCloseName = null;
                ResetBlinkTimer();
                sa.AnimationState.ClearTrack(EyeBlinkTrackIndex);

                var resolvedBlink = ResolveEyeCloseAnimation(stateName);
                if (!string.IsNullOrEmpty(resolvedBlink))
                {
                    eyeCloseName = resolvedBlink;
                    isEyeClose = true;
                }

                sa.Skeleton.SetSlotsToSetupPose();
                sa.AnimationState.SetAnimation(1, targetAnim, true);
            }
            else if (cs != null)
            {
                cs.SetState(stateName);
            }
        }

        private string ResolveEyeCloseAnimation(string stateName)
        {
            if (string.IsNullOrWhiteSpace(stateName) || sa == null || sa.skeleton == null || sa.skeleton.Data == null)
            {
                return null;
            }

            if (IsClosedEyeStateName(stateName))
            {
                return null;
            }

            var data = sa.skeleton.Data;
            var animations = data.Animations;
            if (animations == null || animations.Count == 0)
            {
                return null;
            }

            var trimmedState = stateName.Trim();

            // 严格匹配与当前表情对应的 Eye_Close_<stateName>（如 01 -> Eye_Close_01、S2_01 -> Eye_Close_S2_01），
            // 不再向其他无专属眨眼动画的情绪差分强行回退 Eye_Close_01，避免切到笑眼/惊慌/哭泣等表情时被迫眨眼穿帮。
            for (var i = 0; i < animations.Count; i++)
            {
                var anim = animations.Items[i];
                if (anim == null || string.IsNullOrEmpty(anim.Name)) continue;
                var name = anim.Name;
                var isEyeCloseAnim = name.IndexOf("eye_close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     name.IndexOf("eyeclose", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isEyeCloseAnim || name.Equals(trimmedState, StringComparison.OrdinalIgnoreCase)) continue;

                if (name.Equals("Eye_Close_" + trimmedState, StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("EyeClose_" + trimmedState, StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith("lose_" + trimmedState, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }

            return null;
        }

        private static bool IsClosedEyeStateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            return name.IndexOf("eye_close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("eyeclose", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("close_eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("closeeye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("wink", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("sleep", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}

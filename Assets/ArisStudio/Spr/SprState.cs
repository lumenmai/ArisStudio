using System;
using System.Collections.Generic;
using System.Linq;
using Spine;
using Spine.Unity;
using UnityEngine;

namespace ArisStudio.Spr
{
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
        private float currentHighlight = 1f;
        private int colorFilterMode;
        private float colorFilterAmount;

        public bool IsAnySilhouette => isSilhouette || isWhiteSilhouette;
        public bool HasActiveTransition => isSpr ? (showing || hiding) : (cs != null && cs.HasActiveTransition);

        //EyeClose
        private bool isEyeClose;
        private float closeTimer;
        private float nextBlinkInterval;
        private string eyeCloseName;
        private const float MinBlinkInterval = 3.5f;
        private const float MaxBlinkInterval = 4.5f;
        private const float DoubleBlinkChance = 0.35f;
        private const float DoubleBlinkGap = 0.05f;
        private const int EyeBlinkTrackIndex = 2;

        //Show, Hide
        private float showTimer, hideTimer;
        private const float ChangeShowTime = 0.35f;
        private const float ChangeHideTime = 0.35f;

        private bool showing, hiding;
        private float currentFadeAlpha = 1f;
        private float fadeStartAlpha = 1f;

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
            if (isEyeClose && sa != null && sa.AnimationState != null && !string.IsNullOrEmpty(eyeCloseName))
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

            if (showing)
            {
                showTimer += Time.deltaTime;
                if (showTimer >= ChangeShowTime)
                {
                    showTimer = 0f;
                    showing = false;
                    currentFadeAlpha = 1f;
                    ApplyVisualWithAlpha(1f);
                }
                else
                {
                    var progress = Mathf.Clamp01(showTimer / ChangeShowTime);
                    currentFadeAlpha = Mathf.Lerp(fadeStartAlpha, 1f, progress);
                    ApplyVisualWithAlpha(currentFadeAlpha);
                }
            }
            else if (hiding)
            {
                hideTimer += Time.deltaTime;
                if (hideTimer >= ChangeHideTime)
                {
                    hideTimer = 0f;
                    hiding = false;
                    currentFadeAlpha = 0f;
                    ApplyVisualWithAlpha(0f);
                    (sa != null ? sa.gameObject : gameObject).SetActive(false);
                }
                else
                {
                    var progress = Mathf.Clamp01(hideTimer / ChangeHideTime);
                    currentFadeAlpha = Mathf.Lerp(fadeStartAlpha, 0f, progress);
                    ApplyVisualWithAlpha(currentFadeAlpha);
                }
            }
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

        public void SprInit(Material defMat = null, Material commMat = null)
        {
            sa = GetComponent<SkeletonAnimation>();
            md = GetComponent<MeshRenderer>();
            defaultTemplateMaterial = defMat;
            commTemplateMaterial = commMat;
            IsComm = md != null && md.sharedMaterial != null &&
                     (md.sharedMaterial.name.StartsWith("Comm", StringComparison.OrdinalIgnoreCase) ||
                      (md.sharedMaterial.shader != null && md.sharedMaterial.shader.name == "Comm"));
            isSpr = true;
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            currentFadeAlpha = 1f;
            fadeStartAlpha = 1f;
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
            CaptureInitialSlotMaterials();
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
            if (string.IsNullOrEmpty(resolvedBlink))
            {
                var data = sa.Skeleton.Data;
                var eyeClose01 = data.FindAnimation("Eye_Close_01");
                if (eyeClose01 != null)
                {
                    resolvedBlink = eyeClose01.Name;
                }
                else if (data.Animations != null)
                {
                    for (var i = 0; i < data.Animations.Count; i++)
                    {
                        var anim = data.Animations.Items[i];
                        if (anim == null || string.IsNullOrEmpty(anim.Name)) continue;
                        if (anim.Name.IndexOf("eye_close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            anim.Name.IndexOf("eyeclose", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            resolvedBlink = anim.Name;
                            break;
                        }
                    }
                }
            }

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
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            currentFadeAlpha = 1f;
            fadeStartAlpha = 1f;
        }

        private void CaptureInitialSlotMaterials()
        {
            if (md == null) return;
            var shared = md.sharedMaterials;
            if (shared == null || shared.Length == 0) return;

            var copy = new Material[shared.Length];
            Array.Copy(shared, copy, shared.Length);
            initialAtlasMaterials = copy;
            if (IsComm)
            {
                commSlotMaterials = copy;
            }
            else
            {
                defaultSlotMaterials = copy;
            }
        }

        private void TrackOwnedMaterial(Material mat)
        {
            if (mat != null && !ownedRuntimeMaterials.Contains(mat))
            {
                ownedRuntimeMaterials.Add(mat);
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

        private void ApplyGlitchMaterialsVisual(float alpha)
        {
            if (glitchSlotMaterials == null) return;
            var rgb = isWhiteSilhouette ? 1f : (isSilhouette ? 0f : currentHighlight);
            var color = new Color(rgb, rgb, rgb, alpha);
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

        private void ApplyCurrentVisualState()
        {
            ApplyVisualWithAlpha(currentFadeAlpha);
        }

        private void ApplyVisualWithAlpha(float fadeAlpha)
        {
            if (md == null) return;
            var alpha = Mathf.Clamp01(fadeAlpha);
            if (isGlitch)
            {
                ApplyGlitchMaterialsVisual(alpha);
                md.SetPropertyBlock(null);
            }
            else if (IsComm)
            {
                var rgb = isSilhouette ? 0f : 1f;
                // 全息 (signal/Comm) 形态免疫变暗，保持亮度与完整不透明度，仅受淡入淡出 alpha 控制
                SetCommMaterialsColor(new Color(rgb, rgb, rgb, alpha));
                ApplyCommShapeParamsToSlots();
                ApplyColorFilterToMaterials(GetCommMaterials());
                md.SetPropertyBlock(null);
            }
            else
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                mpb.Clear();
                mpb.SetColor(Color1, new Color(1f, 1f, 1f, alpha));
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
                    var fillPhase = isSilhouette ? 1f : Mathf.Clamp01(1f - currentHighlight);
                    mpb.SetFloat(FillPhase, fillPhase);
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

        public void SetSortingOrder(int order)
        {
            if (isSpr)
            {
                if (md == null) md = GetComponent<MeshRenderer>();
                if (md != null)
                {
                    md.sortingOrder = order;
                }
            }
            else if (cs != null)
            {
                cs.SetSortingOrder(order);
            }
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

        /// <summary>官方 ScenarioCharacterShapes.BlackSilhouette：纯黑剪影 (与 WhiteSilhouette 互斥，不被 HighLight 冲掉)。</summary>
        public void SetSilhouette(bool enabled)
        {
            isSilhouette = enabled;
            if (enabled) isWhiteSilhouette = false;
            if (isSpr)
            {
                ApplyCurrentVisualState();
            }
            else if (cs != null)
            {
                cs.SetSilhouette(enabled);
            }
        }

        /// <summary>
        /// 官方 ScenarioCharacterShapes.WhiteSilhouette：纯白剪影 (SFill: _FillColor = white, _FillPhase = 1；
        /// Comm: 黑点 _Black = white)。与黑色剪影互斥，同样不被 HighLight 冲掉。
        /// </summary>
        public void SetWhiteSilhouette(bool enabled)
        {
            isWhiteSilhouette = enabled;
            if (enabled) isSilhouette = false;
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
                if (mpb == null) mpb = new MaterialPropertyBlock();
                var targetGo = sa != null ? sa.gameObject : gameObject;
                var startAlpha = targetGo.activeSelf && hiding ? currentFadeAlpha : 0f;
                hiding = false;
                hideTimer = 0f;
                showTimer = 0f;
                fadeStartAlpha = startAlpha;
                currentFadeAlpha = startAlpha;
                showing = true;
                ApplyVisualWithAlpha(currentFadeAlpha);
                targetGo.SetActive(true);
            }
            else if (cs != null)
            {
                cs.Show();
            }
        }

        public void Hide()
        {
            if (isSpr)
            {
                var targetGo = sa != null ? sa.gameObject : gameObject;
                if (!targetGo.activeSelf)
                {
                    showing = false;
                    hiding = false;
                    currentFadeAlpha = 0f;
                    return;
                }

                if (mpb == null) mpb = new MaterialPropertyBlock();
                var startAlpha = showing ? currentFadeAlpha : 1f;
                showing = false;
                showTimer = 0f;
                hideTimer = 0f;
                fadeStartAlpha = startAlpha;
                currentFadeAlpha = startAlpha;
                hiding = true;
            }
            else if (cs != null)
            {
                cs.Hide();
            }
        }

        public void CancelTransitionState(bool setVisible)
        {
            if (isSpr)
            {
                showing = false;
                hiding = false;
                showTimer = 0f;
                hideTimer = 0f;
                currentFadeAlpha = setVisible ? 1f : 0f;
                fadeStartAlpha = currentFadeAlpha;

                if (setVisible && md != null)
                {
                    ApplyCurrentVisualState();
                }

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
                if (showing)
                {
                    showTimer = 0f;
                    showing = false;
                    currentFadeAlpha = 1f;
                    fadeStartAlpha = 1f;
                    ApplyVisualWithAlpha(1f);
                }
                else if (hiding)
                {
                    hideTimer = 0f;
                    hiding = false;
                    currentFadeAlpha = 0f;
                    fadeStartAlpha = 0f;
                    ApplyVisualWithAlpha(0f);
                    (sa != null ? sa.gameObject : gameObject).SetActive(false);
                }
            }
            else if (cs != null)
            {
                cs.SnapTransitionToEnd();
            }
        }

        public void HighLight(float f)
        {
            currentHighlight = Mathf.Clamp01(f);
            if (isSpr)
            {
                if (IsAnySilhouette || IsComm) return;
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

        public void SetState(string stateName)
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

            var eyeCloseCandidates = new List<Spine.Animation>();
            Spine.Animation exactMatch = null;
            Spine.Animation default01Match = null;

            for (var i = 0; i < animations.Count; i++)
            {
                var anim = animations.Items[i];
                if (anim == null || string.IsNullOrEmpty(anim.Name)) continue;
                var name = anim.Name;
                var isEyeCloseAnim = name.IndexOf("eye_close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     name.IndexOf("eyeclose", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isEyeCloseAnim) continue;

                eyeCloseCandidates.Add(anim);

                if (name.Equals("Eye_Close_" + stateName, StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith("lose_" + stateName, StringComparison.OrdinalIgnoreCase))
                {
                    exactMatch = anim;
                }

                if (name.Equals("Eye_Close_01", StringComparison.OrdinalIgnoreCase))
                {
                    default01Match = anim;
                }
            }

            if (exactMatch != null && !exactMatch.Name.Equals(stateName, StringComparison.OrdinalIgnoreCase))
            {
                return exactMatch.Name;
            }

            Spine.Animation fallback = default01Match;
            if (fallback == null && eyeCloseCandidates.Count == 1)
            {
                fallback = eyeCloseCandidates[0];
            }

            if (fallback == null || fallback.Name.Equals(stateName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var stateAnim = data.FindAnimation(stateName);
            if (IsClosedEyeExpressionAnimation(data, stateAnim, fallback))
            {
                return null;
            }

            return fallback.Name;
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

        /// <summary>
        /// 检测表情动画本身是否已将眼部切换为闭眼/隐藏睁眼图层，避免在闭眼类表情上错误叠加 Eye_Close 眨眼。
        /// </summary>
        private static bool IsClosedEyeExpressionAnimation(
            SkeletonData data,
            Spine.Animation stateAnim,
            Spine.Animation eyeCloseAnim)
        {
            if (data == null || stateAnim == null || stateAnim.Timelines == null)
            {
                return false;
            }

            HashSet<int> blinkSlotIndices = null;
            if (eyeCloseAnim != null && eyeCloseAnim.Timelines != null)
            {
                for (var i = 0; i < eyeCloseAnim.Timelines.Count; i++)
                {
                    if (eyeCloseAnim.Timelines.Items[i] is AttachmentTimeline blinkTl)
                    {
                        if (blinkSlotIndices == null) blinkSlotIndices = new HashSet<int>();
                        blinkSlotIndices.Add(blinkTl.SlotIndex);
                    }
                }
            }

            var slots = data.Slots;
            var timelines = stateAnim.Timelines;
            for (var i = 0; i < timelines.Count; i++)
            {
                if (!(timelines.Items[i] is AttachmentTimeline attTl)) continue;

                var slotIdx = attTl.SlotIndex;
                var slotName = slots != null && slotIdx >= 0 && slotIdx < slots.Count && slots.Items[slotIdx] != null
                    ? slots.Items[slotIdx].Name ?? string.Empty
                    : string.Empty;
                var isBlinkSlot = blinkSlotIndices != null && blinkSlotIndices.Contains(slotIdx);
                var isEyeSlot = isBlinkSlot || slotName.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0;

                var attNames = attTl.AttachmentNames;
                if (attNames == null) continue;
                for (var j = 0; j < attNames.Length; j++)
                {
                    var attName = attNames[j];
                    if (string.IsNullOrEmpty(attName))
                    {
                        // 表情隐藏了眨眼目标眼部槽位（常见于切换到独立闭眼图层），视为闭眼类表情
                        if (isBlinkSlot)
                        {
                            return true;
                        }
                        continue;
                    }

                    if (attName.IndexOf("eye_close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        attName.IndexOf("eyeclose", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        attName.IndexOf("close_eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        attName.IndexOf("wink", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        attName.IndexOf("sleep", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }

                    if (isEyeSlot &&
                        (attName.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         attName.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
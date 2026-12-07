using System;
using System.Collections.Generic;
using System.Linq;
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

        private bool IsAnySilhouette => isSilhouette || isWhiteSilhouette;

        //EyeClose
        private bool isEyeClose;
        private float closeTimer;
        private float nextBlinkInterval;
        private string eyeCloseName;
        private const float MinBlinkInterval = 3.5f;
        private const float MaxBlinkInterval = 4.5f;
        private const float DoubleBlinkChance = 0.35f;
        private const float DoubleBlinkGap = 0.05f;

        //Show, Hide
        private float showTimer, hideTimer;
        private const float ChangeShowTime = 1.0f;
        private const float ChangeHideTime = 0.6f;

        private bool showing, hiding;

        private bool isSpr;

        public bool IsComm { get; set; }

        private static readonly int FillPhase = Shader.PropertyToID("_FillPhase");
        private static readonly int Color1 = Shader.PropertyToID("_Color");
        private static readonly int FillColorId = Shader.PropertyToID("_FillColor");

        private static readonly int BlackPointId = Shader.PropertyToID("_Black");
        private static readonly int GlitchIntensityId = Shader.PropertyToID("_GlitchIntensity");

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

        // Update is called once per frame
        private void Update()
        {
            if (isEyeClose)
            {
                closeTimer += Time.deltaTime;
                if (closeTimer >= nextBlinkInterval)
                {
                    var firstBlink = sa.AnimationState.AddAnimation(1, eyeCloseName, false, 0);
                    if (UnityEngine.Random.value < DoubleBlinkChance)
                    {
                        float secondDelay = firstBlink?.Animation != null
                            ? firstBlink.Animation.Duration + DoubleBlinkGap
                            : DoubleBlinkGap;
                        sa.AnimationState.AddAnimation(1, eyeCloseName, false, secondDelay);
                    }

                    ResetBlinkTimer();
                }
            }

            if (showing)
            {
                showTimer += Time.deltaTime;
                if (showTimer >= ChangeShowTime)
                {
                    showTimer = 0;
                    showing = false;
                    ApplyCurrentVisualState();
                }
                else
                {
                    var progress = Mathf.Clamp01(showTimer / ChangeShowTime);
                    if (isGlitch)
                    {
                        ApplyGlitchMaterialsVisual(progress);
                    }
                    else if (IsComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        SetCommMaterialsColor(new Color(rgb, rgb, rgb, progress));
                    }
                    else if (isWhiteSilhouette)
                    {
                        // 纯白剪影入场：保持全填充，填充色由默认黑渐变到白
                        mpb.SetFloat(FillPhase, 1f);
                        mpb.SetColor(FillColorId, Color.Lerp(GetDefaultFillColor(defaultTemplateMaterial), Color.white, progress));
                        md.SetPropertyBlock(mpb);
                    }
                    else
                    {
                        var targetFill = isSilhouette ? 1f : (1f - currentHighlight);
                        mpb.SetFloat(FillPhase, Mathf.Lerp(1f, targetFill, progress));
                        md.SetPropertyBlock(mpb);
                    }
                }
            }

            else if (hiding)
            {
                hideTimer += Time.deltaTime;
                if (hideTimer >= ChangeHideTime)
                {
                    hideTimer = 0;
                    if (isGlitch)
                    {
                        ApplyGlitchMaterialsVisual(0f);
                    }
                    else if (IsComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        SetCommMaterialsColor(new Color(rgb, rgb, rgb, 0f));
                    }
                    else
                    {
                        mpb.Clear();
                        mpb.SetFloat(FillPhase, 1f);
                        md.SetPropertyBlock(mpb);
                    }

                    hiding = false;
                    sa.gameObject.SetActive(false);
                }
                else
                {
                    var progress = Mathf.Clamp01(hideTimer / ChangeHideTime);
                    if (isGlitch)
                    {
                        ApplyGlitchMaterialsVisual(1f - progress);
                    }
                    else if (IsComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        SetCommMaterialsColor(new Color(rgb, rgb, rgb, 1f - progress));
                    }
                    else if (isWhiteSilhouette)
                    {
                        mpb.SetFloat(FillPhase, 1f);
                        mpb.SetColor(FillColorId, Color.Lerp(Color.white, GetDefaultFillColor(defaultTemplateMaterial), progress));
                        md.SetPropertyBlock(mpb);
                    }
                    else
                    {
                        var startFill = isSilhouette ? 1f : (1f - currentHighlight);
                        mpb.SetFloat(FillPhase, Mathf.Lerp(startFill, 1f, progress));
                        md.SetPropertyBlock(mpb);
                    }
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
            ResetBlinkTimer();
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
                if (wantComm) BindCommNoiseTexture(mat);
                built[i] = mat;
                ownedRuntimeMaterials.Add(mat);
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
                mat.SetFloat(GlitchIntensityId, 1.0f);
                mat.SetColor(Color1, Color.white);
                mat.SetColor(BlackPointId, new Color(0f, 0f, 0f, 0f));
                built[i] = mat;
                ownedRuntimeMaterials.Add(mat);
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
            return commSlotMaterials ?? md.materials;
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
        }

        private void ApplyCurrentVisualState()
        {
            if (md == null) return;
            if (isGlitch)
            {
                ApplyGlitchMaterialsVisual(1f);
                md.SetPropertyBlock(null);
            }
            else if (IsComm)
            {
                var rgb = isSilhouette ? 0f : 1f;
                var alpha = IsAnySilhouette ? 1f : currentHighlight;
                SetCommMaterialsColor(new Color(rgb, rgb, rgb, alpha));
                ApplyCommShapeParamsToSlots();
                md.SetPropertyBlock(null);
            }
            else
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                mpb.Clear();
                if (isWhiteSilhouette)
                {
                    mpb.SetColor(FillColorId, Color.white);
                    mpb.SetFloat(FillPhase, 1f);
                }
                else
                {
                    var fillPhase = isSilhouette ? 1f : Mathf.Clamp01(1f - currentHighlight);
                    mpb.SetFloat(FillPhase, fillPhase);
                }
                md.SetPropertyBlock(mpb);
            }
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
                hiding = false;
                hideTimer = 0f;
                showTimer = 0f;
                showing = true;
                if (isGlitch)
                {
                    ApplyGlitchMaterialsVisual(0f);
                    if (md != null) md.SetPropertyBlock(null);
                }
                else if (IsComm)
                {
                    var rgb = isSilhouette ? 0f : 1f;
                    SetCommMaterialsColor(new Color(rgb, rgb, rgb, 0f));
                    ApplyCommShapeParamsToSlots();
                }
                else if (md != null)
                {
                    mpb.Clear();
                    mpb.SetFloat(FillPhase, 1f);
                    md.SetPropertyBlock(mpb);
                }

                (sa != null ? sa.gameObject : gameObject).SetActive(true);
            }
            else
            {
                cs.Show();
            }
        }

        public void Hide()
        {
            if (isSpr)
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                showing = false;
                showTimer = 0f;
                hideTimer = 0f;
                hiding = true;
            }
            else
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

        public void HighLight(float f)
        {
            currentHighlight = Mathf.Clamp01(f);
            if (isSpr)
            {
                if (IsAnySilhouette) return;
                ApplyCurrentVisualState();
            }
            else
            {
                cs.HighLight(f);
            }
        }

        public void SetSkin(string skinName)
        {
            if (!isSpr) return;
            sa.skeleton.SetSkin(skinName);
            sa.skeleton.SetSlotsToSetupPose();
        }

        public void SetState(string stateName)
        {
            if (isSpr)
            {
                if (stateName.EndsWith("01"))
                {
                    isEyeClose = false;
                    ResetBlinkTimer();
                    foreach (var a in sa.skeleton.Data.Animations.Where(a => a.Name.EndsWith("lose_" + stateName)))
                    {
                        eyeCloseName = a.Name;
                        isEyeClose = true;
                    }
                }
                else
                {
                    isEyeClose = false;
                    ResetBlinkTimer();
                }

                sa.AnimationState.SetAnimation(1, stateName, true);
            }
            else
            {
                cs.SetState(stateName);
            }
        }
    }
}
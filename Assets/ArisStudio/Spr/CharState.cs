using System.Collections.Generic;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class CharState : MonoBehaviour
    {
        private SpriteRenderer sd;
        private SprState sprState;

        private Dictionary<string, Sprite> charState;

        //Show, Hide
        private float showTimer, hideTimer;
        private const float ChangeShowTime = 0.4f;
        private const float ChangeHideTime = 0.4f;

        private bool showing, hiding;

        private bool isComm;
        private bool isSilhouette;
        private bool isWhiteSilhouette;
        private bool isGlitch;
        private float currentHighlight = 1f;
        private Material defTemplateMaterial;
        private Material commTemplateMaterial;
        private Material defaultMaterialInstance;
        private Material commMaterialInstance;
        private Material glitchMaterialInstance;
        private readonly List<Material> ownedRuntimeMaterials = new List<Material>();

        private static readonly int FillPhase = Shader.PropertyToID("_FillPhase");
        private static readonly int Color1 = Shader.PropertyToID("_Color");
        private static readonly int FillColorId = Shader.PropertyToID("_FillColor");
        private static readonly int BlackPointId = Shader.PropertyToID("_Black");
        private static readonly int GlitchIntensityId = Shader.PropertyToID("_GlitchIntensity");

        private bool IsAnySilhouette => isSilhouette || isWhiteSilhouette;

        // Update is called once per frame
        private void Update()
        {
            if (showing)
            {
                showTimer += Time.deltaTime;
                if (showTimer >= ChangeShowTime || showTimer / ChangeShowTime >= 0.95f)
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
                        ApplyGlitchVisual(progress);
                    }
                    else if (isComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetColor(Color1, new Color(rgb, rgb, rgb, progress));
                    }
                    else if (isWhiteSilhouette)
                    {
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetFloat(FillPhase, 1f);
                        SetFillColor(Color.Lerp(SprState.GetDefaultFillColor(defTemplateMaterial), Color.white, progress));
                    }
                    else
                    {
                        var targetFill = isSilhouette ? 1f : (1f - currentHighlight);
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetFloat(FillPhase, Mathf.Lerp(1f, targetFill, progress));
                    }
                }
            }

            else if (hiding)
            {
                hideTimer += Time.deltaTime;
                if (hideTimer >= ChangeHideTime || hideTimer / ChangeHideTime >= 0.95f)
                {
                    hideTimer = 0;
                    if (isGlitch)
                    {
                        ApplyGlitchVisual(0f);
                    }
                    else if (isComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetColor(Color1, new Color(rgb, rgb, rgb, 0f));
                    }
                    else
                    {
                        SetFillColor(SprState.GetDefaultFillColor(defTemplateMaterial));
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetFloat(FillPhase, 1f);
                    }

                    hiding = false;
                    gameObject.SetActive(false);
                }
                else
                {
                    var progress = Mathf.Clamp01(hideTimer / ChangeHideTime);
                    if (isGlitch)
                    {
                        ApplyGlitchVisual(1f - progress);
                    }
                    else if (isComm)
                    {
                        var rgb = isSilhouette ? 0f : 1f;
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetColor(Color1, new Color(rgb, rgb, rgb, 1f - progress));
                    }
                    else if (isWhiteSilhouette)
                    {
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetFloat(FillPhase, 1f);
                        SetFillColor(Color.Lerp(Color.white, SprState.GetDefaultFillColor(defTemplateMaterial), progress));
                    }
                    else
                    {
                        var startFill = isSilhouette ? 1f : (1f - currentHighlight);
                        var mat = sd.sharedMaterial;
                        if (mat != null) mat.SetFloat(FillPhase, Mathf.Lerp(startFill, 1f, progress));
                    }
                }
            }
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

        public void Init(Dictionary<string, Sprite> charSpriteList, Material defMat = null, Material commMat = null)
        {
            sprState = GetComponent<SprState>();
            charState = charSpriteList;
            sd = GetComponent<SpriteRenderer>();
            defTemplateMaterial = defMat;
            commTemplateMaterial = commMat;
            defaultMaterialInstance = null;
            commMaterialInstance = null;
            glitchMaterialInstance = null;
            isComm = sd.material.name.StartsWith("Comm", System.StringComparison.OrdinalIgnoreCase);
            if (isComm)
            {
                commMaterialInstance = sd.material;
                SprState.BindCommNoiseTexture(commMaterialInstance);
            }
            else
            {
                defaultMaterialInstance = sd.material;
            }
            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            sprState.IsComm = isComm;
        }

        private Material EnsureMaterialForMode(bool wantComm)
        {
            if (wantComm)
            {
                if (commMaterialInstance != null) return commMaterialInstance;
                if (commTemplateMaterial == null) return null;
                commMaterialInstance = new Material(commTemplateMaterial)
                {
                    name = "Comm (Instance)",
                    hideFlags = HideFlags.HideAndDontSave
                };
                SprState.BindCommNoiseTexture(commMaterialInstance);
                ownedRuntimeMaterials.Add(commMaterialInstance);
                return commMaterialInstance;
            }

            if (defaultMaterialInstance != null) return defaultMaterialInstance;
            if (defTemplateMaterial == null) return null;
            defaultMaterialInstance = new Material(defTemplateMaterial)
            {
                name = "SFill (Instance)",
                hideFlags = HideFlags.HideAndDontSave
            };
            ownedRuntimeMaterials.Add(defaultMaterialInstance);
            return defaultMaterialInstance;
        }

        private Material EnsureGlitchMaterial()
        {
            if (glitchMaterialInstance != null) return glitchMaterialInstance;
            var shader = SprState.GetRgbGlitchShader();
            if (shader == null) return null;

            glitchMaterialInstance = new Material(shader)
            {
                name = "RgbGlitch (Instance)",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (sd != null && sd.sharedMaterial != null && sd.sharedMaterial.mainTexture != null)
            {
                glitchMaterialInstance.mainTexture = sd.sharedMaterial.mainTexture;
            }
            glitchMaterialInstance.SetFloat(GlitchIntensityId, 1.0f);
            glitchMaterialInstance.SetColor(Color1, Color.white);
            glitchMaterialInstance.SetColor(BlackPointId, new Color(0f, 0f, 0f, 0f));
            ownedRuntimeMaterials.Add(glitchMaterialInstance);
            return glitchMaterialInstance;
        }

        private void ApplyActiveMaterial()
        {
            if (sd == null) return;
            var target = isGlitch ? EnsureGlitchMaterial() : EnsureMaterialForMode(isComm);
            if (target != null)
            {
                sd.sharedMaterial = target;
            }
        }

        private void ApplyGlitchVisual(float alpha)
        {
            if (glitchMaterialInstance == null) return;
            var rgb = isWhiteSilhouette ? 1f : (isSilhouette ? 0f : currentHighlight);
            glitchMaterialInstance.SetColor(Color1, new Color(rgb, rgb, rgb, alpha));
            glitchMaterialInstance.SetColor(BlackPointId, isWhiteSilhouette ? Color.white : new Color(0f, 0f, 0f, 0f));
            glitchMaterialInstance.SetFloat(GlitchIntensityId, 1.0f);
        }

        private void ApplyCurrentVisualState()
        {
            if (sd == null) return;
            var mat = sd.sharedMaterial;
            if (isGlitch)
            {
                ApplyGlitchVisual(1f);
            }
            else if (isComm)
            {
                var rgb = isSilhouette ? 0f : 1f;
                var alpha = IsAnySilhouette ? 1f : currentHighlight;
                if (mat != null)
                {
                    mat.SetColor(Color1, new Color(rgb, rgb, rgb, alpha));
                    SprState.ApplyCommShapeParams(mat, isWhiteSilhouette, commTemplateMaterial);
                }
            }
            else if (isWhiteSilhouette)
            {
                SetFillColor(Color.white);
                if (mat != null) mat.SetFloat(FillPhase, 1f);
            }
            else
            {
                SetFillColor(SprState.GetDefaultFillColor(defTemplateMaterial));
                if (mat != null) mat.SetFloat(FillPhase, isSilhouette ? 1f : Mathf.Clamp01(1f - currentHighlight));
            }
        }

        private void SetFillColor(Color color)
        {
            var mat = sd != null ? sd.sharedMaterial : null;
            if (mat != null && mat.HasProperty(FillColorId)) mat.SetColor(FillColorId, color);
        }

        public void SetSignal(bool enabled)
        {
            if (sd == null || isComm == enabled)
            {
                if (sprState != null) sprState.IsComm = isComm;
                if (!isGlitch && isComm && sd != null)
                {
                    SprState.ApplyCommShapeParams(sd.sharedMaterial, isWhiteSilhouette, commTemplateMaterial);
                }
                return;
            }
            if (EnsureMaterialForMode(enabled) == null) return;
            isComm = enabled;
            if (sprState != null) sprState.IsComm = enabled;
            if (!isGlitch)
            {
                ApplyActiveMaterial();
                ApplyCurrentVisualState();
            }
        }

        public void SetSilhouette(bool enabled)
        {
            isSilhouette = enabled;
            if (enabled) isWhiteSilhouette = false;
            ApplyCurrentVisualState();
        }

        /// <summary>官方 WhiteSilhouette：纯白剪影，与黑色剪影互斥。</summary>
        public void SetWhiteSilhouette(bool enabled)
        {
            isWhiteSilhouette = enabled;
            if (enabled) isSilhouette = false;
            ApplyCurrentVisualState();
        }

        /// <summary>官方 Glitch：切换至官方 Unlit/RGB Glitch 着色器，关闭时恢复 Signal (Comm) 或默认 SFill 材质。</summary>
        public void SetGlitch(bool enabled)
        {
            if (sd == null) return;
            if (enabled)
            {
                if (EnsureGlitchMaterial() == null) return;
                isGlitch = true;
                ApplyActiveMaterial();
                ApplyCurrentVisualState();
            }
            else
            {
                if (!isGlitch) return;
                isGlitch = false;
                ApplyActiveMaterial();
                ApplyCurrentVisualState();
            }
        }

        public void Show()
        {
            hiding = false;
            hideTimer = 0f;
            showTimer = 0f;
            showing = true;
            if (isGlitch)
            {
                ApplyGlitchVisual(0f);
            }
            gameObject.SetActive(true);
        }

        public void Hide()
        {
            showing = false;
            showTimer = 0f;
            hideTimer = 0f;
            hiding = true;
        }

        public void CancelTransitionState(bool setVisible)
        {
            showing = false;
            hiding = false;
            showTimer = 0f;
            hideTimer = 0f;

            if (setVisible && sd != null)
            {
                ApplyCurrentVisualState();
            }

            gameObject.SetActive(setVisible);
        }

        public void HighLight(float f)
        {
            currentHighlight = Mathf.Clamp01(f);
            if (IsAnySilhouette) return;
            ApplyCurrentVisualState();
        }

        public void SetState(string stateName)
        {
            sd.sprite = charState[stateName];
        }
    }
}
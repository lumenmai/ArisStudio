using System.Collections.Generic;
using ArisStudio.ScreenEffect;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class CharState : MonoBehaviour
    {
        private SpriteRenderer sd;
        private SprState sprState;

        private Dictionary<string, Sprite> charState;

        private PortraitFade portraitFade;
        private ScenarioColorFilter? scenarioColorFilter;
        private Color displayColor = Color.white;
        private bool isComm;
        private bool isSilhouette;
        private bool isWhiteSilhouette;
        private bool isGlitch;
        private float currentHighlight = 1f;
        private int colorFilterMode;
        private float colorFilterAmount;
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
        private static readonly int ColorFilterModeId = Shader.PropertyToID("_ColorFilterMode");
        private static readonly int ColorFilterAmountId = Shader.PropertyToID("_ColorFilterAmount");

        private bool IsAnySilhouette => isSilhouette || isWhiteSilhouette;
        public bool HasActiveTransition => portraitFade.IsActive;

        private void Update()
        {
            if (!portraitFade.IsActive) return;

            var finished = portraitFade.Advance();
            ApplyCurrentVisualState();
            if (finished) FinishFade();
        }

        private void FinishFade()
        {
            portraitFade.Stop();
            if (!portraitFade.IsShowing) gameObject.SetActive(false);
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

        private void TrackOwnedMaterial(Material mat)
        {
            if (mat != null && !ownedRuntimeMaterials.Contains(mat))
            {
                ownedRuntimeMaterials.Add(mat);
                if (portraitQueue.HasValue) mat.renderQueue = portraitQueue.Value;
            }
        }

        private Sprite initialSprite;

        public void Init(Dictionary<string, Sprite> charSpriteList, Material defMat = null, Material commMat = null)
        {
            sprState = GetComponent<SprState>();
            charState = charSpriteList;
            sd = GetComponent<SpriteRenderer>();
            initialSprite = sd != null ? sd.sprite : null;
            defTemplateMaterial = defMat;
            commTemplateMaterial = commMat;
            defaultMaterialInstance = null;
            commMaterialInstance = null;
            glitchMaterialInstance = null;

            var sharedMat = sd != null ? sd.sharedMaterial : null;
            isComm = sharedMat != null &&
                     (sharedMat.name.StartsWith("Comm", System.StringComparison.OrdinalIgnoreCase) ||
                      (sharedMat.shader != null && sharedMat.shader.name == "Comm"));

            if (sharedMat != null && sharedMat != defMat && sharedMat != commMat)
            {
                if (isComm)
                {
                    commMaterialInstance = sharedMat;
                    SprState.BindCommNoiseTexture(commMaterialInstance);
                }
                else
                {
                    defaultMaterialInstance = sharedMat;
                    SprState.ConfigureStraightAlphaMode(defaultMaterialInstance, true);
                }
                TrackOwnedMaterial(sharedMat);
            }
            else if (sd != null)
            {
                var instance = EnsureMaterialForMode(isComm);
                if (instance != null)
                {
                    sd.sharedMaterial = instance;
                }
                else if (sharedMat != null)
                {
                    var cloned = new Material(sharedMat)
                    {
                        name = sharedMat.name + " (Instance)",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    if (isComm)
                    {
                        commMaterialInstance = cloned;
                        SprState.BindCommNoiseTexture(commMaterialInstance);
                    }
                    else
                    {
                        defaultMaterialInstance = cloned;
                        SprState.ConfigureStraightAlphaMode(defaultMaterialInstance, true);
                    }
                    TrackOwnedMaterial(cloned);
                    sd.sharedMaterial = cloned;
                }
            }

            isSilhouette = false;
            isWhiteSilhouette = false;
            isGlitch = false;
            currentHighlight = 1f;
            colorFilterMode = 0;
            colorFilterAmount = 0f;
            portraitFade.Stop();
            displayColor = Color.white;
            if (sprState != null) sprState.IsComm = isComm;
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
                TrackOwnedMaterial(commMaterialInstance);
                return commMaterialInstance;
            }

            if (defaultMaterialInstance != null) return defaultMaterialInstance;
            if (defTemplateMaterial == null) return null;
            defaultMaterialInstance = new Material(defTemplateMaterial)
            {
                name = "SFill (Instance)",
                hideFlags = HideFlags.HideAndDontSave
            };
            SprState.ConfigureStraightAlphaMode(defaultMaterialInstance, true);
            TrackOwnedMaterial(defaultMaterialInstance);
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
            SprState.ConfigureStraightAlphaMode(glitchMaterialInstance, true);
            glitchMaterialInstance.SetFloat(GlitchIntensityId, 1.0f);
            glitchMaterialInstance.SetColor(Color1, Color.white);
            glitchMaterialInstance.SetColor(BlackPointId, new Color(0f, 0f, 0f, 0f));
            TrackOwnedMaterial(glitchMaterialInstance);
            return glitchMaterialInstance;
        }

        private void ApplyActiveMaterial()
        {
            if (sd == null) return;
            var target = isGlitch ? EnsureGlitchMaterial() : EnsureMaterialForMode(isComm);
            if (target != null)
            {
                sd.sharedMaterial = target;
                if (scenarioColorFilter.HasValue) ScenarioColorFilter.Apply(target, scenarioColorFilter);
            }
        }

        private void ApplyGlitchVisual()
        {
            if (glitchMaterialInstance == null) return;
            glitchMaterialInstance.SetColor(Color1, displayColor);
            glitchMaterialInstance.SetColor(BlackPointId, isWhiteSilhouette ? Color.white : new Color(0f, 0f, 0f, 0f));
            glitchMaterialInstance.SetFloat(GlitchIntensityId, 1.0f);
            ApplyColorFilterToMaterial(glitchMaterialInstance);
        }

        private void ApplyCurrentVisualState()
        {
            var brightness = isGlitch ? (isWhiteSilhouette ? 1f : isSilhouette ? 0f : currentHighlight)
                : isComm && isSilhouette ? 0f : 1f;
            displayColor = portraitFade.Evaluate(new Color(brightness, brightness, brightness, 1f));
            if (sd == null) return;
            var mat = sd.sharedMaterial;
            if (isGlitch)
            {
                ApplyGlitchVisual();
            }
            else if (isComm)
            {
                if (mat != null)
                {
                    mat.SetColor(Color1, displayColor);
                    SprState.ApplyCommShapeParams(mat, isWhiteSilhouette, commTemplateMaterial);
                    ApplyColorFilterToMaterial(mat);
                }
            }
            else
            {
                if (mat != null)
                {
                    if (mat.HasProperty(Color1))
                    {
                        mat.SetColor(Color1, displayColor);
                    }

                    if (isWhiteSilhouette)
                    {
                        SetFillColor(Color.white);
                        mat.SetFloat(FillPhase, 1f);
                    }
                    else
                    {
                        SetFillColor(SprState.GetDefaultFillColor(defTemplateMaterial));
                        mat.SetFloat(FillPhase, isSilhouette ? 1f : Mathf.Clamp01(1f - currentHighlight));
                    }

                    ApplyColorFilterToMaterial(mat);
                }
            }
        }

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            scenarioColorFilter = filter;
            ScenarioColorFilter.Apply(defaultMaterialInstance, filter);
            ScenarioColorFilter.Apply(commMaterialInstance, filter);
            ScenarioColorFilter.Apply(glitchMaterialInstance, filter);
        }

        private void ApplyColorFilterToMaterial(Material mat)
        {
            if (mat == null) return;
            if (mat.HasProperty(ColorFilterModeId))
            {
                mat.SetFloat(ColorFilterModeId, colorFilterMode);
            }
            if (mat.HasProperty(ColorFilterAmountId))
            {
                mat.SetFloat(ColorFilterAmountId, colorFilterAmount);
            }
        }

        public void SetColorFilter(string mode, float amount = 1f)
        {
            if (!SprState.TryParseColorFilterMode(mode, out var parsedMode))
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
            ApplyCurrentVisualState();
        }

        private int? portraitQueue;

        internal void SetPortraitQueue(int queue)
        {
            if (sd == null) sd = GetComponent<SpriteRenderer>();
            if (sd != null)
            {
                sd.sortingOrder = 1;
                portraitQueue = queue;
                foreach (var material in ownedRuntimeMaterials)
                    if (material != null) material.renderQueue = queue;
            }
        }

        public int GetSortingOrder()
        {
            if (sd == null) sd = GetComponent<SpriteRenderer>();
            return sd != null ? sd.sortingOrder : 0;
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
            portraitFade.Begin(true, displayColor, gameObject.activeSelf);
            ApplyCurrentVisualState();
            gameObject.SetActive(true);
        }

        public void Hide()
        {
            portraitFade.Begin(false, displayColor, gameObject.activeSelf);
        }

        public void CancelTransitionState(bool setVisible)
        {
            portraitFade.Stop();
            if (setVisible) ApplyCurrentVisualState();
            gameObject.SetActive(setVisible);
        }

        public void SnapTransitionToEnd()
        {
            if (!portraitFade.IsActive) return;
            portraitFade.Snap();
            ApplyCurrentVisualState();
            FinishFade();
        }

        public void HighLight(float f)
        {
            currentHighlight = Mathf.Clamp01(f);
            if (IsAnySilhouette || isComm) return;
            ApplyCurrentVisualState();
        }

        public void ResetInitialSprite()
        {
            if (sd != null && initialSprite != null)
            {
                sd.sprite = initialSprite;
            }
        }

        public void SetState(string stateName)
        {
            if (sd == null || charState == null || string.IsNullOrEmpty(stateName)) return;
            if (charState.TryGetValue(stateName, out var sprite))
            {
                sd.sprite = sprite;
            }
            else
            {
                Debug.LogWarning($"[ArisStudio] Character state sprite not found: {stateName}");
            }
        }
    }
}
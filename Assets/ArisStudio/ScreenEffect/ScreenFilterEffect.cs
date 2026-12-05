using System;
using System.Collections;
using System.Globalization;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class ScreenFilterEffect : MonoBehaviour
    {
        public DebugConsole debugConsole;

        private Material filterMaterial;

        private float gray;
        private float sepia;
        private float blur;
        private float vignette;
        private float invert;
        private Color flashColor = new Color(1f, 1f, 1f, 0f);

        private Coroutine grayCoroutine;
        private Coroutine sepiaCoroutine;
        private Coroutine blurCoroutine;
        private Coroutine vignetteCoroutine;
        private Coroutine invertCoroutine;
        private Coroutine flashCoroutine;

        private const float DefaultFilterDuration = 0.3f;
        private const float DefaultFlashDuration = 0.4f;

        private static readonly int GrayProp = Shader.PropertyToID("_Gray");
        private static readonly int SepiaProp = Shader.PropertyToID("_Sepia");
        private static readonly int BlurProp = Shader.PropertyToID("_Blur");
        private static readonly int VignetteProp = Shader.PropertyToID("_Vignette");
        private static readonly int InvertProp = Shader.PropertyToID("_Invert");
        private static readonly int FlashColorProp = Shader.PropertyToID("_FlashColor");

        public void Configure(DebugConsole console)
        {
            debugConsole = console;
            EnsureMaterial();
        }

        private void Awake()
        {
            EnsureMaterial();
        }

        private void OnDestroy()
        {
            if (filterMaterial != null)
            {
                Destroy(filterMaterial);
                filterMaterial = null;
            }
        }

        public void Initialize()
        {
            StopAllFilterCoroutines();
            gray = 0f;
            sepia = 0f;
            blur = 0f;
            vignette = 0f;
            invert = 0f;
            flashColor = new Color(1f, 1f, 1f, 0f);
        }

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            EnsureMaterial();

            var isInactive = gray <= 0.0001f &&
                             sepia <= 0.0001f &&
                             blur <= 0.0001f &&
                             vignette <= 0.0001f &&
                             invert <= 0.0001f &&
                             flashColor.a <= 0.0001f;

            if (isInactive || filterMaterial == null)
            {
                Graphics.Blit(src, dest);
                return;
            }

            filterMaterial.SetFloat(GrayProp, gray);
            filterMaterial.SetFloat(SepiaProp, sepia);
            filterMaterial.SetFloat(BlurProp, blur);
            filterMaterial.SetFloat(VignetteProp, vignette);
            filterMaterial.SetFloat(InvertProp, invert);
            filterMaterial.SetColor(FlashColorProp, flashColor);

            Graphics.Blit(src, dest, filterMaterial);
        }

        public void FilterCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            switch (tokens[1])
            {
                case "gray":
                    ParseIntensityAndDuration(tokens, out var grayVal, out var grayDur);
                    TweenScalar(ref grayCoroutine, () => gray, v => gray = v, grayVal, grayDur);
                    break;

                case "sepia":
                    ParseIntensityAndDuration(tokens, out var sepiaVal, out var sepiaDur);
                    TweenScalar(ref sepiaCoroutine, () => sepia, v => sepia = v, sepiaVal, sepiaDur);
                    break;

                case "blur":
                    ParseIntensityAndDuration(tokens, out var blurVal, out var blurDur);
                    TweenScalar(ref blurCoroutine, () => blur, v => blur = v, blurVal, blurDur);
                    break;

                case "vignette":
                    ParseIntensityAndDuration(tokens, out var vigVal, out var vigDur);
                    TweenScalar(ref vignetteCoroutine, () => vignette, v => vignette = v, vigVal, vigDur);
                    break;

                case "invert":
                    ParseIntensityAndDuration(tokens, out var invVal, out var invDur);
                    TweenScalar(ref invertCoroutine, () => invert, v => invert = v, invVal, invDur);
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

            if (dur <= 0f)
            {
                flashColor = new Color(color.r, color.g, color.b, 0f);
                return;
            }

            flashCoroutine = StartCoroutine(FlashCoroutine(color, dur));
        }

        private void ClearFilters(float duration)
        {
            if (duration <= 0f)
            {
                StopAllFilterCoroutines();
                gray = 0f;
                sepia = 0f;
                blur = 0f;
                vignette = 0f;
                invert = 0f;
                flashColor.a = 0f;
                return;
            }

            // Tween each channel independently so subsequent commands (e.g. `filter clear 0.1`
            // followed immediately by `filter gray 1.0 0.2` or `filter flash`) only override
            // their own channel without cancelling the fade-out of other channels.
            TweenScalar(ref grayCoroutine, () => gray, v => gray = v, 0f, duration);
            TweenScalar(ref sepiaCoroutine, () => sepia, v => sepia = v, 0f, duration);
            TweenScalar(ref blurCoroutine, () => blur, v => blur = v, 0f, duration);
            TweenScalar(ref vignetteCoroutine, () => vignette, v => vignette = v, 0f, duration);
            TweenScalar(ref invertCoroutine, () => invert, v => invert = v, 0f, duration);
            TweenScalar(ref flashCoroutine, () => flashColor.a, v => flashColor.a = v, 0f, duration);
        }

        private void TweenScalar(ref Coroutine slot, Func<float> getter, Action<float> setter, float target, float duration)
        {
            StopCoroutineSafe(ref slot);

            target = Mathf.Clamp01(target);
            if (duration <= 0f)
            {
                setter(target);
                return;
            }

            slot = StartCoroutine(TweenScalarCoroutine(getter, setter, target, duration));
        }

        private IEnumerator TweenScalarCoroutine(Func<float> getter, Action<float> setter, float target, float duration)
        {
            var start = getter();
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                setter(Mathf.LerpUnclamped(start, target, t));
                yield return null;
            }

            setter(target);
        }

        private IEnumerator FlashCoroutine(Color color, float duration)
        {
            var rampTime = duration * 0.15f;
            var fadeTime = duration * 0.85f;
            var startAlpha = flashColor.a;
            var elapsed = 0f;

            while (elapsed < rampTime)
            {
                elapsed += Time.deltaTime;
                var t = rampTime > 0f ? Mathf.Clamp01(elapsed / rampTime) : 1f;
                flashColor = new Color(color.r, color.g, color.b, Mathf.Lerp(startAlpha, 1f, t));
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < fadeTime)
            {
                elapsed += Time.deltaTime;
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
        }

        private void StopCoroutineSafe(ref Coroutine routine)
        {
            if (routine != null)
            {
                StopCoroutine(routine);
                routine = null;
            }
        }

        private static void ParseIntensityAndDuration(string[] tokens, out float intensity, out float dur)
        {
            intensity = tokens.Length >= 3 && TryParseFloat(tokens[2], out var pi) ? Mathf.Clamp01(pi) : 1f;
            dur = tokens.Length >= 4 && TryParseFloat(tokens[3], out var pd) ? pd : DefaultFilterDuration;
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
}

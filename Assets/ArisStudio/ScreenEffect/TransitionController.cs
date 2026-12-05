using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.ScreenEffect
{
    public class TransitionController : MonoBehaviour
    {
        public DebugConsole debugConsole;

        private const float DefaultInOutDuration = 0.6f;
        private const float DefaultFullDuration = 0.8f;
        private const float FullTransitionHoldSeconds = 0.08f;
        private const float DefaultSoftness = 0.03f;

        private static readonly int ColorProp = Shader.PropertyToID("_Color");
        private static readonly int ProgressProp = Shader.PropertyToID("_Progress");
        private static readonly int ModeProp = Shader.PropertyToID("_Mode");
        private static readonly int SoftnessProp = Shader.PropertyToID("_Softness");
        private static readonly int AspectProp = Shader.PropertyToID("_Aspect");

        private GameObject transitionOverlay;
        private RawImage overlayRawImage;
        private Material transitionMaterial;
        private Coroutine activeCoroutine;

        private Transform frontSideTransform;
        private Transform menuTransform;

        public void Configure(DebugConsole console)
        {
            debugConsole = console;
            EnsureOverlayAndMaterial();
        }

        private void Awake()
        {
            EnsureOverlayAndMaterial();
        }

        private void OnDestroy()
        {
            StopActiveTransition();
            if (transitionMaterial != null)
            {
                Destroy(transitionMaterial);
                transitionMaterial = null;
            }
        }

        public void Initialize()
        {
            StopActiveTransition();
            if (transitionMaterial != null)
            {
                transitionMaterial.SetFloat(ProgressProp, 0f);
            }
            if (transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
        }

        public void TransitionCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var first = tokens[1].ToLowerInvariant();
            if (first == "clear" || first == "reset")
            {
                Initialize();
                return;
            }

            if (!TryParseMode(first, out var mode))
            {
                debugConsole?.PrintLog($"<color=yellow>Unknown transition type: {tokens[1]}</color>");
                return;
            }

            EnsureOverlayAndMaterial();
            if (transitionOverlay == null || transitionMaterial == null) return;

            var direction = "full";
            var argIndex = 2;
            if (tokens.Length >= 3)
            {
                var dirCandidate = tokens[2].ToLowerInvariant();
                if (dirCandidate == "in" || dirCandidate == "out")
                {
                    direction = dirCandidate;
                    argIndex = 3;
                }
            }

            var duration = direction == "full" ? DefaultFullDuration : DefaultInOutDuration;
            var color = Color.black;

            for (var i = argIndex; i < tokens.Length; i++)
            {
                var arg = tokens[i];
                if (TryParseFloat(arg, out var parsedDur))
                {
                    duration = Mathf.Max(0f, parsedDur);
                }
                else if (TryParseColor(arg, out var parsedColor))
                {
                    color = parsedColor;
                }
            }

            StopActiveTransition();
            PositionBeforeMenu();

            transitionMaterial.SetFloat(ModeProp, mode);
            transitionMaterial.SetColor(ColorProp, color);
            transitionMaterial.SetFloat(SoftnessProp, DefaultSoftness);
            UpdateAspect();

            if (direction == "in")
            {
                if (duration <= 0f)
                {
                    transitionMaterial.SetFloat(ProgressProp, 1f);
                    transitionOverlay.SetActive(true);
                    return;
                }

                transitionMaterial.SetFloat(ProgressProp, 0f);
                transitionOverlay.SetActive(true);
                activeCoroutine = StartCoroutine(RunInOutCoroutine(0f, 1f, duration, hideOnEnd: false));
            }
            else if (direction == "out")
            {
                if (duration <= 0f)
                {
                    transitionMaterial.SetFloat(ProgressProp, 0f);
                    transitionOverlay.SetActive(false);
                    return;
                }

                transitionMaterial.SetFloat(ProgressProp, 1f);
                transitionOverlay.SetActive(true);
                activeCoroutine = StartCoroutine(RunInOutCoroutine(1f, 0f, duration, hideOnEnd: true));
            }
            else
            {
                if (duration <= 0f)
                {
                    transitionMaterial.SetFloat(ProgressProp, 0f);
                    transitionOverlay.SetActive(false);
                    return;
                }

                transitionMaterial.SetFloat(ProgressProp, 0f);
                transitionOverlay.SetActive(true);
                activeCoroutine = StartCoroutine(RunFullCoroutine(duration));
            }
        }

        private IEnumerator RunInOutCoroutine(float from, float to, float duration, bool hideOnEnd)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                UpdateAspect();
                transitionMaterial.SetFloat(ProgressProp, Mathf.Lerp(from, to, t));
                yield return null;
            }

            transitionMaterial.SetFloat(ProgressProp, to);
            if (hideOnEnd && transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
            activeCoroutine = null;
        }

        private IEnumerator RunFullCoroutine(float totalDuration)
        {
            var half = totalDuration * 0.5f;

            var elapsed = 0f;
            while (elapsed < half)
            {
                elapsed += Time.deltaTime;
                var t = half > 0f ? Mathf.Clamp01(elapsed / half) : 1f;
                UpdateAspect();
                transitionMaterial.SetFloat(ProgressProp, t);
                yield return null;
            }

            transitionMaterial.SetFloat(ProgressProp, 1f);
            yield return new WaitForSeconds(FullTransitionHoldSeconds);

            elapsed = 0f;
            while (elapsed < half)
            {
                elapsed += Time.deltaTime;
                var t = half > 0f ? Mathf.Clamp01(elapsed / half) : 1f;
                UpdateAspect();
                transitionMaterial.SetFloat(ProgressProp, 1f - t);
                yield return null;
            }

            transitionMaterial.SetFloat(ProgressProp, 0f);
            if (transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
            activeCoroutine = null;
        }

        private void EnsureOverlayAndMaterial()
        {
            if (transitionMaterial == null)
            {
                var shader = Resources.Load<Shader>("ArisStudioTransition")
                    ?? Shader.Find("Hidden/ArisStudio/Transition");
                if (shader != null)
                {
                    transitionMaterial = new Material(shader)
                    {
                        name = "ArisStudioTransitionMaterial",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    transitionMaterial.SetFloat(ProgressProp, 0f);
                    transitionMaterial.SetColor(ColorProp, Color.black);
                    transitionMaterial.SetFloat(SoftnessProp, DefaultSoftness);
                    UpdateAspect();
                }
            }

            if (transitionOverlay == null)
            {
                var frontSideGo = GameObject.Find("FrontSide");
                if (frontSideGo == null) return;

                frontSideTransform = frontSideGo.transform;
                menuTransform = frontSideTransform.Find("Menu");

                var existing = frontSideTransform.Find("TransitionOverlay");
                if (existing != null)
                {
                    transitionOverlay = existing.gameObject;
                    overlayRawImage = transitionOverlay.GetComponent<RawImage>() ?? transitionOverlay.AddComponent<RawImage>();
                }
                else
                {
                    transitionOverlay = new GameObject(
                        "TransitionOverlay",
                        typeof(RectTransform),
                        typeof(CanvasRenderer),
                        typeof(RawImage));
                    transitionOverlay.transform.SetParent(frontSideTransform, false);

                    var rt = transitionOverlay.GetComponent<RectTransform>();
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = Vector2.zero;
                    rt.offsetMax = Vector2.zero;

                    overlayRawImage = transitionOverlay.GetComponent<RawImage>();
                }

                overlayRawImage.color = Color.white;
                overlayRawImage.raycastTarget = false;
                overlayRawImage.uvRect = new Rect(0f, 0f, 1f, 1f);
                if (transitionMaterial != null)
                {
                    overlayRawImage.material = transitionMaterial;
                }

                PositionBeforeMenu();
                transitionOverlay.SetActive(false);
            }
            else if (overlayRawImage != null && transitionMaterial != null && overlayRawImage.material != transitionMaterial)
            {
                overlayRawImage.material = transitionMaterial;
            }
        }

        private void PositionBeforeMenu()
        {
            if (transitionOverlay == null || frontSideTransform == null) return;
            if (menuTransform == null)
            {
                menuTransform = frontSideTransform.Find("Menu");
            }
            if (menuTransform == null) return;

            var targetIdx = transitionOverlay.transform.GetSiblingIndex();
            var menuIdx = menuTransform.GetSiblingIndex();
            transitionOverlay.transform.SetSiblingIndex(targetIdx < menuIdx ? menuIdx - 1 : menuIdx);
        }

        private void UpdateAspect()
        {
            if (transitionMaterial == null) return;
            var aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
            transitionMaterial.SetFloat(AspectProp, aspect);
        }

        private void StopActiveTransition()
        {
            if (activeCoroutine != null)
            {
                StopCoroutine(activeCoroutine);
                activeCoroutine = null;
            }
        }

        private static bool TryParseMode(string token, out float mode)
        {
            switch (token)
            {
                case "circle":
                    mode = 0f;
                    return true;
                case "swipel":
                case "horl":
                    mode = 1f;
                    return true;
                case "swiper":
                case "horr":
                    mode = 2f;
                    return true;
                case "swipet":
                case "vert":
                    mode = 3f;
                    return true;
                case "swipeb":
                case "verb":
                    mode = 4f;
                    return true;
                case "noise":
                    mode = 5f;
                    return true;
                default:
                    mode = 0f;
                    return false;
            }
        }

        private static bool TryParseColor(string token, out Color color)
        {
            if (string.IsNullOrEmpty(token))
            {
                color = Color.black;
                return false;
            }

            switch (token.ToLowerInvariant())
            {
                case "black":
                    color = Color.black;
                    return true;
                case "white":
                    color = Color.white;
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

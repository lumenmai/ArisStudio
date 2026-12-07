using System;
using System.Collections;
using System.Globalization;
using ArisStudio.Image;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class CameraController : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public ImageFactory imageFactory;

        private Camera mainCam;
        private Vector3 baseCamPos;
        private float baseOrthoSize = 10f;
        private bool cameraCaptured;

        private RectTransform bgPivot;
        private RectTransform backSideRect;

        private float currentZoom = 1f;
        private Vector2 currentOffset = Vector2.zero;
        private Vector2 shakeOffset = Vector2.zero;
        private bool needsIdentitySync;

        private Coroutine zoomCoroutine;
        private Coroutine moveCoroutine;
        private Coroutine shakeCoroutine;
        private Coroutine resetCoroutine;

        private const float MinZoom = 0.25f;
        private const float MaxZoom = 5f;
        private const float DefaultDuration = 1.0f;

        public void Configure(DebugConsole console, ImageFactory imgFactory)
        {
            debugConsole = console;
            imageFactory = imgFactory;
            EnsureCameraAndStage();
        }

        private void Awake()
        {
            EnsureCameraAndStage();
        }

        public void Initialize()
        {
            StopAllCameraCoroutines();
            currentZoom = 1f;
            currentOffset = Vector2.zero;
            shakeOffset = Vector2.zero;
            needsIdentitySync = true;
            ApplyLockstepTransform();
        }

        private void LateUpdate()
        {
            var isAtIdentity = Mathf.Approximately(currentZoom, 1f) &&
                               currentOffset == Vector2.zero &&
                               shakeOffset == Vector2.zero;

            if (isAtIdentity && !needsIdentitySync) return;

            ApplyLockstepTransform();

            if (isAtIdentity)
            {
                needsIdentitySync = false;
            }
        }

        public void CameraCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            EnsureCameraAndStage();

            switch (tokens[1])
            {
                case "zoom":
                    if (tokens.Length < 3 || !TryParseFloat(tokens[2], out var targetZoom)) return;
                    ParseDurationAndEasing(tokens, 3, out var zoomDur, out var zoomSmooth);
                    ZoomTo(Mathf.Clamp(targetZoom, MinZoom, MaxZoom), zoomDur, zoomSmooth);
                    break;

                case "move":
                    if (tokens.Length < 4 || !TryParseFloat(tokens[2], out var x) || !TryParseFloat(tokens[3], out var y)) return;
                    ParseDurationAndEasing(tokens, 4, out var moveDur, out var moveSmooth);
                    MoveTo(new Vector2(x, y), moveDur, moveSmooth);
                    break;

                case "shake":
                    if (tokens.Length < 3 || !TryParseFloat(tokens[2], out var intensity)) return;
                    var shakeDur = tokens.Length >= 4 && TryParseFloat(tokens[3], out var sd) ? sd : DefaultDuration;
                    StartShake(intensity, shakeDur);
                    break;

                case "reset":
                    ParseDurationAndEasing(tokens, 2, out var resetDur, out var resetSmooth);
                    ResetCamera(resetDur, resetSmooth);
                    break;
            }
        }

        private static void ParseDurationAndEasing(string[] tokens, int startIndex, out float duration, out bool smooth)
        {
            duration = DefaultDuration;
            smooth = false;
            for (var i = startIndex; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("smooth", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("smoothstep", StringComparison.OrdinalIgnoreCase))
                {
                    smooth = true;
                }
                else if (tok.Equals("linear", StringComparison.OrdinalIgnoreCase))
                {
                    smooth = false;
                }
                else if (TryParseFloat(tok, out var parsedDur))
                {
                    duration = parsedDur;
                }
            }
        }

        private static float EvaluateEase(float progress, bool smooth)
        {
            var clamped = Mathf.Clamp01(progress);
            return smooth ? Mathf.SmoothStep(0f, 1f, clamped) : clamped;
        }

        private void ZoomTo(float targetZoom, float duration, bool smooth = false)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref zoomCoroutine);
            needsIdentitySync = true;

            if (duration <= 0f)
            {
                currentZoom = targetZoom;
                ApplyLockstepTransform();
                return;
            }

            zoomCoroutine = StartCoroutine(ZoomCoroutine(targetZoom, duration, smooth));
        }

        private void MoveTo(Vector2 targetOffset, float duration, bool smooth = false)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref moveCoroutine);
            needsIdentitySync = true;

            if (duration <= 0f)
            {
                currentOffset = targetOffset;
                ApplyLockstepTransform();
                return;
            }

            moveCoroutine = StartCoroutine(MoveCoroutine(targetOffset, duration, smooth));
        }

        private void StartShake(float intensity, float duration)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref shakeCoroutine);
            needsIdentitySync = true;

            if (intensity <= 0f || duration <= 0f)
            {
                shakeOffset = Vector2.zero;
                ApplyLockstepTransform();
                return;
            }

            shakeCoroutine = StartCoroutine(ShakeCoroutine(intensity, duration));
        }

        private void ResetCamera(float duration, bool smooth = false)
        {
            StopAllCameraCoroutines();
            shakeOffset = Vector2.zero;
            needsIdentitySync = true;

            if (duration <= 0f)
            {
                currentZoom = 1f;
                currentOffset = Vector2.zero;
                ApplyLockstepTransform();
                return;
            }

            resetCoroutine = StartCoroutine(ResetCoroutine(duration, smooth));
        }

        private IEnumerator ZoomCoroutine(float targetZoom, float duration, bool smooth)
        {
            var startZoom = currentZoom;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = EvaluateEase(elapsed / duration, smooth);
                currentZoom = Mathf.LerpUnclamped(startZoom, targetZoom, t);
                needsIdentitySync = true;
                yield return null;
            }

            currentZoom = targetZoom;
            needsIdentitySync = true;
            zoomCoroutine = null;
        }

        private IEnumerator MoveCoroutine(Vector2 targetOffset, float duration, bool smooth)
        {
            var startOffset = currentOffset;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = EvaluateEase(elapsed / duration, smooth);
                currentOffset = Vector2.LerpUnclamped(startOffset, targetOffset, t);
                needsIdentitySync = true;
                yield return null;
            }

            currentOffset = targetOffset;
            needsIdentitySync = true;
            moveCoroutine = null;
        }

        private IEnumerator ShakeCoroutine(float intensity, float duration)
        {
            var elapsed = 0f;
            var seedX = UnityEngine.Random.Range(0f, 100f);
            var seedY = UnityEngine.Random.Range(100f, 200f);
            const float frequency = 25f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var progress = Mathf.Clamp01(elapsed / duration);
                var damping = 1f - progress;
                var nx = Mathf.PerlinNoise(seedX + elapsed * frequency, 0.5f) * 2f - 1f;
                var ny = Mathf.PerlinNoise(0.5f, seedY + elapsed * frequency) * 2f - 1f;
                shakeOffset = new Vector2(nx, ny) * (intensity * damping);
                needsIdentitySync = true;
                yield return null;
            }

            shakeOffset = Vector2.zero;
            needsIdentitySync = true;
            shakeCoroutine = null;
        }

        private IEnumerator ResetCoroutine(float duration, bool smooth)
        {
            var startZoom = currentZoom;
            var startOffset = currentOffset;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = EvaluateEase(elapsed / duration, smooth);
                currentZoom = Mathf.LerpUnclamped(startZoom, 1f, t);
                currentOffset = Vector2.LerpUnclamped(startOffset, Vector2.zero, t);
                needsIdentitySync = true;
                yield return null;
            }

            currentZoom = 1f;
            currentOffset = Vector2.zero;
            shakeOffset = Vector2.zero;
            needsIdentitySync = true;
            resetCoroutine = null;
        }

        private void ApplyLockstepTransform()
        {
            EnsureCameraAndStage();
            if (mainCam == null) return;

            var safeZoom = Mathf.Max(0.01f, currentZoom);
            mainCam.orthographicSize = baseOrthoSize / safeZoom;

            var totalOffset = currentOffset + shakeOffset;
            mainCam.transform.position = baseCamPos + new Vector3(totalOffset.x, totalOffset.y, 0f);

            if (bgPivot != null && backSideRect != null)
            {
                bgPivot.localScale = Vector3.one * safeZoom;
                var ppu = backSideRect.rect.height / (2f * baseOrthoSize);
                bgPivot.anchoredPosition = new Vector2(-totalOffset.x * ppu * safeZoom, -totalOffset.y * ppu * safeZoom);
            }
        }

        private void EnsureCameraAndStage()
        {
            if (mainCam == null)
            {
                mainCam = Camera.main;
            }

            if (mainCam != null && !cameraCaptured)
            {
                baseCamPos = mainCam.transform.position;
                baseOrthoSize = mainCam.orthographicSize;
                cameraCaptured = true;
            }

            if (bgPivot == null && imageFactory != null && imageFactory.backgroundImage != null)
            {
                var bgTransform = imageFactory.backgroundImage.transform.parent;
                if (bgTransform == null) return;

                if (bgTransform.parent != null && bgTransform.parent.name == "CamStageBgPivot")
                {
                    bgPivot = bgTransform.parent.GetComponent<RectTransform>();
                    if (bgPivot != null && bgPivot.parent != null)
                    {
                        backSideRect = bgPivot.parent.GetComponent<RectTransform>();
                    }
                    return;
                }

                var backSide = bgTransform.parent;
                if (backSide == null) return;

                backSideRect = backSide.GetComponent<RectTransform>();
                var siblingIndex = bgTransform.GetSiblingIndex();

                var pivotGo = new GameObject("CamStageBgPivot", typeof(RectTransform));
                bgPivot = pivotGo.GetComponent<RectTransform>();
                bgPivot.SetParent(backSide, false);
                bgPivot.SetSiblingIndex(siblingIndex);
                bgPivot.anchorMin = Vector2.zero;
                bgPivot.anchorMax = Vector2.one;
                bgPivot.offsetMin = Vector2.zero;
                bgPivot.offsetMax = Vector2.zero;
                bgPivot.pivot = new Vector2(0.5f, 0.5f);
                bgPivot.localScale = Vector3.one;
                bgPivot.localRotation = Quaternion.identity;

                bgTransform.SetParent(bgPivot, false);
            }
        }

        private void StopAllCameraCoroutines()
        {
            StopCoroutineSafe(ref zoomCoroutine);
            StopCoroutineSafe(ref moveCoroutine);
            StopCoroutineSafe(ref shakeCoroutine);
            StopCoroutineSafe(ref resetCoroutine);
        }

        private void StopCoroutineSafe(ref Coroutine routine)
        {
            if (routine != null)
            {
                StopCoroutine(routine);
                routine = null;
            }
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}

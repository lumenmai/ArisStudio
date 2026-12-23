using System;
using System.Collections;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class CameraController : MonoBehaviour, ISnappableStageModule
    {
        public DebugConsole debugConsole;
        public ImageFactory imageFactory;

        private Camera mainCam;
        private Vector3 baseCamPos;
        private float baseOrthoSize = OfficialScenarioSpace.ReferenceOrthographicSize;
        private float lastAspect = -1f;
        private bool cameraCaptured;

        private RectTransform bgPivot;
        private RectTransform bgScale;
        internal const float ZoomDesignWidth = 3160f;
        private const float ZoomDesignHeight = 2220f;
        private RectTransform backSideRect;

        // Scenario zoom belongs to the background control, independent of author cam.
        private float backgroundZoom = 1f, targetBackgroundZoom = 1f;
        private Vector2 backgroundPosition, targetBackgroundPosition;
        private Coroutine backgroundTween;
        private float currentZoom = 1f;
        private Vector2 currentOffset = Vector2.zero;
        private Vector2 shakeOffset = Vector2.zero;
        private float pendingTargetZoom = 1f;
        private Vector2 pendingTargetOffset = Vector2.zero;
        private bool needsIdentitySync;

        private Coroutine zoomCoroutine;
        private Coroutine moveCoroutine;
        private Coroutine shakeCoroutine;
        private Coroutine resetCoroutine;

        private const float MinZoom = 0.25f;
        private const float MaxZoom = 5f;
        private const float DefaultDuration = 1.0f;
        private const float OfficialShakeWorldAmplitude =
            ImageShake.OfficialAmplitudePx * OfficialScenarioSpace.WorldUnitsPerPixel;

        private enum EaseMode
        {
            Linear,
            SmoothStep,
            EaseOutQuad
        }

        public void Configure(DebugConsole console, ImageFactory imgFactory)
        {
            debugConsole = console;
            imageFactory = imgFactory;
            if (imageFactory != null) imageFactory.cameraController = this;
            EnsureCameraAndStage();
        }

        private void Awake()
        {
            EnsureCameraAndStage();
        }

        public void Initialize()
        {
            StopAllCameraCoroutines();
            StopCoroutineSafe(ref backgroundTween);
            backgroundZoom = targetBackgroundZoom = 1f;
            backgroundPosition = targetBackgroundPosition = Vector2.zero;
            currentZoom = 1f;
            currentOffset = Vector2.zero;
            shakeOffset = Vector2.zero;
            pendingTargetZoom = 1f;
            pendingTargetOffset = Vector2.zero;
            needsIdentitySync = true;
            ApplyLockstepTransform();
        }

        public bool HasActiveTransition =>
            backgroundTween != null ||
            zoomCoroutine != null ||
            moveCoroutine != null ||
            shakeCoroutine != null ||
            resetCoroutine != null;

        public void SnapActiveTransitionsToEnd()
        {
            if (!HasActiveTransition) return;

            if (backgroundTween != null)
            {
                StopCoroutineSafe(ref backgroundTween);
                backgroundZoom = targetBackgroundZoom;
                backgroundPosition = targetBackgroundPosition;
            }
            var hadReset = resetCoroutine != null;
            var hadZoom = zoomCoroutine != null;
            var hadMove = moveCoroutine != null;
            var hadShake = shakeCoroutine != null;

            StopAllCameraCoroutines();

            if (hadReset)
            {
                currentZoom = 1f;
                currentOffset = Vector2.zero;
                shakeOffset = Vector2.zero;
                pendingTargetZoom = 1f;
                pendingTargetOffset = Vector2.zero;
            }
            else
            {
                if (hadZoom) currentZoom = pendingTargetZoom;
                if (hadMove) currentOffset = pendingTargetOffset;
                if (hadShake) shakeOffset = Vector2.zero;
            }

            needsIdentitySync = true;
            ApplyLockstepTransform();
        }

        private void LateUpdate()
        {
            EnsureCameraAndStage();
            var aspectChanged = SyncAspectOrthoSize();

            var isAtIdentity = Mathf.Approximately(currentZoom, 1f) &&
                               currentOffset == Vector2.zero &&
                               shakeOffset == Vector2.zero;

            if (isAtIdentity && !needsIdentitySync && !aspectChanged) return;

            ApplyLockstepTransform();

            if (isAtIdentity)
            {
                needsIdentitySync = false;
            }
        }

        internal void ResetScenarioZoom(float duration = 0f)
        {
            ResetScenarioZoom(duration, EaseMode.Linear);
        }

        private void ResetScenarioZoom(float duration, EaseMode easeMode)
        {
            StopCoroutineSafe(ref backgroundTween);
            targetBackgroundZoom = 1f;
            targetBackgroundPosition = Vector2.zero;
            if (Mathf.Approximately(backgroundZoom, 1f) && backgroundPosition == Vector2.zero)
            {
                backgroundZoom = 1f;
                backgroundPosition = Vector2.zero;
                ApplyLockstepTransform();
                return;
            }
            if (duration > 0f && gameObject.activeInHierarchy)
            {
                ApplyLockstepTransform();
                backgroundTween = StartCoroutine(TweenBackground(duration, easeMode));
            }
            else
            {
                backgroundZoom = 1f;
                backgroundPosition = Vector2.zero;
                ApplyLockstepTransform();
            }
        }

        /// <summary>
        /// 官方 5 锚点 ZMC (Zoom/Move Camera)：
        /// anchor 支持 Center (zmc/#zmc) / LeftTop (zmlt/#zmlt) / LeftBottom (zmlb/#zmlb) /
        /// RightTop (zmrt/#zmrt) / RightBottom (zmrb/#zmrb)；
        /// 背景按 ScenarioBgZoomInfo 的 3160 × 2220 计算，作者 cam 保留舞台坐标；
        /// posX1440 / posY1440 以官方 1440p 像素为单位换算为世界坐标偏移；
        /// slide 默认使用官方 UIScenarioBgControl 的 Linear 缓动，smooth=true 时使用 EaseOutQuad。
        /// </summary>
        public void ApplyZmc(
            string anchor,
            bool instant,
            float duration,
            float posX1440,
            float posY1440,
            float sizeX1440 = ZoomDesignWidth,
            bool smooth = false, bool wholeStage = false)
        {
            EnsureCameraAndStage();
            SyncAspectOrthoSize();

            // ScenarioBgZoomInfo.Destination is local to BGScale. Apply its scale once,
            // after interpolating local position independently of the scale tween.
            var width = sizeX1440 > 0f ? sizeX1440 : ZoomDesignWidth;
            var targetZoom = ZoomDesignWidth / width;
            var halfW = width * 0.5f;
            var halfH = width * ZoomDesignHeight / ZoomDesignWidth * 0.5f;
            if (wholeStage)
            {
                targetZoom = sizeX1440 > 0.001f
                    ? Mathf.Clamp(OfficialScenarioSpace.ReferenceDesignWidth / sizeX1440, MinZoom, MaxZoom)
                    : 1f;
                halfH = baseOrthoSize * (1f - 1f / targetZoom);
                halfW = halfH * ResolveCurrentAspect();
            }

            var anchorOffsetX = 0f;
            var anchorOffsetY = 0f;
            if (!string.IsNullOrEmpty(anchor))
            {
                var normalized = anchor.Trim().ToLowerInvariant();
                switch (normalized)
                {
                    case "zmlt":
                    case "#zmlt":
                    case "lefttop":
                    case "topleft":
                    case "lt":
                        anchorOffsetX = -halfW;
                        anchorOffsetY = halfH;
                        break;
                    case "zmlb":
                    case "#zmlb":
                    case "leftbottom":
                    case "bottomleft":
                    case "lb":
                        anchorOffsetX = -halfW;
                        anchorOffsetY = -halfH;
                        break;
                    case "zmrt":
                    case "#zmrt":
                    case "righttop":
                    case "topright":
                    case "rt":
                        anchorOffsetX = halfW;
                        anchorOffsetY = halfH;
                        break;
                    case "zmrb":
                    case "#zmrb":
                    case "rightbottom":
                    case "bottomright":
                    case "rb":
                        anchorOffsetX = halfW;
                        anchorOffsetY = -halfH;
                        break;
                    case "zmc":
                    case "#zmc":
                    case "center":
                    case "c":
                        break;
                }
            }

            var point = new Vector2(posX1440, posY1440);
            var anchorOffset = new Vector2(anchorOffsetX, anchorOffsetY);
            var effectiveDuration = instant ? 0f : Mathf.Max(0f, duration);
            var easeMode = smooth ? EaseMode.EaseOutQuad : EaseMode.Linear;
            if (wholeStage)
            {
                ZoomTo(targetZoom, effectiveDuration, easeMode);
                MoveTo(anchorOffset + point * OfficialScenarioSpace.WorldUnitsPerPixel, effectiveDuration, easeMode);
                return;
            }

            StopCoroutineSafe(ref backgroundTween);
            backgroundPosition = targetBackgroundPosition;
            targetBackgroundZoom = targetZoom;
            targetBackgroundPosition = anchorOffset - point;
            if (effectiveDuration > 0f)
            {
                ApplyLockstepTransform();
                backgroundTween = StartCoroutine(TweenBackground(effectiveDuration, easeMode));
            }
            else
            {
                backgroundZoom = targetZoom;
                backgroundPosition = targetBackgroundPosition;
                ApplyLockstepTransform();
            }
        }

        private IEnumerator TweenBackground(float duration, EaseMode ease)
        {
            var scale = backgroundZoom;
            var position = backgroundPosition;
            var elapsed = 0f;
            while (elapsed < duration)
            {
                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
                var t = EvaluateEase(Mathf.Clamp01(elapsed / duration), ease);
                backgroundZoom = Mathf.LerpUnclamped(scale, targetBackgroundZoom, t);
                backgroundPosition = Vector2.LerpUnclamped(position, targetBackgroundPosition, t);
                needsIdentitySync = true;
            }
            backgroundZoom = targetBackgroundZoom;
            backgroundPosition = targetBackgroundPosition;
            needsIdentitySync = true;
            backgroundTween = null;
        }

        public void ShakeOfficial(float intensity = 1f, float duration = ImageShake.OfficialDuration)
        {
            EnsureCameraAndStage();
            var dur = duration > 0f ? duration : ImageShake.OfficialDuration;
            StartOfficialShake(intensity * OfficialShakeWorldAmplitude, dur);
        }

        public void CameraCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            EnsureCameraAndStage();

            switch (tokens[1].ToLowerInvariant())
            {
                case "zoom":
                    if (tokens.Length < 3 || !TryParseFloat(tokens[2], out var targetZoom)) return;
                    ParseDurationAndEasing(tokens, 3, out var zoomDur, out var zoomEase);
                    ZoomTo(Mathf.Clamp(targetZoom, MinZoom, MaxZoom), zoomDur, zoomEase);
                    break;

                case "move":
                    if (tokens.Length < 4 || !TryParseFloat(tokens[2], out var x) || !TryParseFloat(tokens[3], out var y)) return;
                    ParseDurationAndEasing(tokens, 4, out var moveDur, out var moveEase);
                    MoveTo(new Vector2(x, y), moveDur, moveEase);
                    break;

                case "shake":
                    if (tokens.Length < 3) return;
                    if (tokens[2].Equals("official", StringComparison.OrdinalIgnoreCase))
                    {
                        var strength = tokens.Length >= 4 && TryParseFloat(tokens[3], out var parsedStrength) ? parsedStrength : 1f;
                        var officialDur = tokens.Length >= 5 && TryParseFloat(tokens[4], out var parsedOfficialDur) && parsedOfficialDur > 0f
                            ? parsedOfficialDur
                            : ImageShake.OfficialDuration;
                        StartOfficialShake(strength * OfficialShakeWorldAmplitude, officialDur);
                        break;
                    }

                    if (!TryParseFloat(tokens[2], out var intensity)) return;
                    if (tokens.Length >= 4 && TryParseFloat(tokens[3], out var sd))
                    {
                        if (sd <= 0f)
                        {
                            StartOfficialShake(intensity, ImageShake.OfficialDuration);
                        }
                        else
                        {
                            StartShake(intensity, sd);
                        }
                    }
                    else
                    {
                        StartShake(intensity, DefaultDuration);
                    }
                    break;

                case "zmc":
                    if (tokens.Length >= 7 &&
                        TryParseFloat(tokens[4], out var zmcDur) &&
                        TryParseFloat(tokens[5], out var zmcX) &&
                        TryParseFloat(tokens[6], out var zmcY))
                    {
                        var zmcAnchor = tokens[2];
                        var zmcInstant = tokens[3].Equals("instant", StringComparison.OrdinalIgnoreCase) ||
                                         tokens[3].Equals("true", StringComparison.OrdinalIgnoreCase);
                        var zmcSizeX = OfficialScenarioSpace.ReferenceDesignWidth;
                        var zmcSmooth = false;
                        for (var i = 7; i < tokens.Length; i++)
                        {
                            var tok = tokens[i];
                            if (tok.Equals("smooth", StringComparison.OrdinalIgnoreCase) ||
                                tok.Equals("smoothstep", StringComparison.OrdinalIgnoreCase) ||
                                tok.Equals("easeout", StringComparison.OrdinalIgnoreCase) ||
                                tok.Equals("easeoutquad", StringComparison.OrdinalIgnoreCase))
                            {
                                zmcSmooth = true;
                            }
                            else if (i == 7 && TryParseFloat(tok, out var parsedSizeX))
                            {
                                zmcSizeX = parsedSizeX;
                            }
                        }
                        ApplyZmc(zmcAnchor, zmcInstant, zmcDur, zmcX, zmcY, zmcSizeX, zmcSmooth, wholeStage: true);
                    }
                    break;

                case "reset":
                    ParseDurationAndEasing(tokens, 2, out var resetDur, out var resetEase);
                    ResetCamera(resetDur, resetEase);
                    break;
            }
        }

        private static void ParseDurationAndEasing(string[] tokens, int startIndex, out float duration, out EaseMode easeMode)
        {
            duration = DefaultDuration;
            easeMode = EaseMode.Linear;
            for (var i = startIndex; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("smooth", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("smoothstep", StringComparison.OrdinalIgnoreCase))
                {
                    easeMode = EaseMode.SmoothStep;
                }
                else if (tok.Equals("easeout", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("easeoutquad", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("official", StringComparison.OrdinalIgnoreCase))
                {
                    easeMode = EaseMode.EaseOutQuad;
                }
                else if (tok.Equals("linear", StringComparison.OrdinalIgnoreCase))
                {
                    easeMode = EaseMode.Linear;
                }
                else if (TryParseFloat(tok, out var parsedDur))
                {
                    duration = parsedDur;
                }
            }
        }

        private static float EvaluateEase(float progress, EaseMode easeMode)
        {
            var clamped = Mathf.Clamp01(progress);
            switch (easeMode)
            {
                case EaseMode.SmoothStep:
                    return Mathf.SmoothStep(0f, 1f, clamped);
                case EaseMode.EaseOutQuad:
                    return OfficialScenarioSpace.EaseOutQuad(clamped);
                default:
                    return clamped;
            }
        }

        private void ZoomTo(float targetZoom, float duration, EaseMode easeMode = EaseMode.Linear)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref zoomCoroutine);
            pendingTargetZoom = targetZoom;
            needsIdentitySync = true;

            if (duration <= 0f)
            {
                currentZoom = targetZoom;
                ApplyLockstepTransform();
                return;
            }

            zoomCoroutine = StartCoroutine(ZoomCoroutine(targetZoom, duration, easeMode));
        }

        private void MoveTo(Vector2 targetOffset, float duration, EaseMode easeMode = EaseMode.Linear)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref moveCoroutine);
            pendingTargetOffset = targetOffset;
            needsIdentitySync = true;

            if (duration <= 0f)
            {
                currentOffset = targetOffset;
                ApplyLockstepTransform();
                return;
            }

            moveCoroutine = StartCoroutine(MoveCoroutine(targetOffset, duration, easeMode));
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

        private void StartOfficialShake(float worldAmplitude, float duration)
        {
            StopCoroutineSafe(ref resetCoroutine);
            StopCoroutineSafe(ref shakeCoroutine);
            needsIdentitySync = true;

            if (worldAmplitude <= 0f || duration <= 0f)
            {
                shakeOffset = Vector2.zero;
                ApplyLockstepTransform();
                return;
            }

            shakeCoroutine = StartCoroutine(OfficialShakeCoroutine(worldAmplitude, duration));
        }

        private void ResetCamera(float duration, EaseMode easeMode = EaseMode.Linear)
        {
            StopAllCameraCoroutines();
            shakeOffset = Vector2.zero;
            pendingTargetZoom = 1f;
            pendingTargetOffset = Vector2.zero;
            needsIdentitySync = true;
            imageFactory?.ResetBgTransform(duration);
            ResetScenarioZoom(duration, easeMode);

            if (duration <= 0f)
            {
                currentZoom = 1f;
                currentOffset = Vector2.zero;
                ApplyLockstepTransform();
                return;
            }

            resetCoroutine = StartCoroutine(ResetCoroutine(duration, easeMode));
        }

        private IEnumerator ZoomCoroutine(float targetZoom, float duration, EaseMode easeMode)
        {
            var startZoom = currentZoom;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = EvaluateEase(elapsed / duration, easeMode);
                currentZoom = Mathf.LerpUnclamped(startZoom, targetZoom, t);
                needsIdentitySync = true;
                yield return null;
            }

            currentZoom = targetZoom;
            needsIdentitySync = true;
            zoomCoroutine = null;
        }

        private IEnumerator MoveCoroutine(Vector2 targetOffset, float duration, EaseMode easeMode)
        {
            var startOffset = currentOffset;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = EvaluateEase(elapsed / duration, easeMode);
                currentOffset = Vector2.LerpUnclamped(startOffset, targetOffset, t);
                needsIdentitySync = true;
                yield return null;
            }

            currentOffset = targetOffset;
            needsIdentitySync = true;
            moveCoroutine = null;
        }

        private IEnumerator OfficialShakeCoroutine(float worldAmplitude, float duration)
        {
            var elapsed = 0f;
            var curve = ImageShake.OfficialCurve;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var progress = Mathf.Clamp01(elapsed / duration);
                var offsetX = worldAmplitude * curve.Evaluate(progress);
                shakeOffset = new Vector2(offsetX, 0f);
                needsIdentitySync = true;
                yield return null;
            }

            shakeOffset = Vector2.zero;
            needsIdentitySync = true;
            shakeCoroutine = null;
        }

        private IEnumerator ShakeCoroutine(float intensity, float duration)
        {
            var elapsed = 0f;
            var seedX = UnityEngine.Random.Range(0f, 100f);
            var seedY = UnityEngine.Random.Range(100f, 200f);
            const float frequency = 25f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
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

        private IEnumerator ResetCoroutine(float duration, EaseMode easeMode)
        {
            var startZoom = currentZoom;
            var startOffset = currentOffset;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = EvaluateEase(elapsed / duration, easeMode);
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

        private float ResolveCurrentAspect()
        {
            if (mainCam != null && mainCam.aspect > 0.001f)
            {
                return mainCam.aspect;
            }

            return Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
        }

        private bool SyncAspectOrthoSize(bool force = false)
        {
            if (mainCam == null) return false;
            var aspect = ResolveCurrentAspect();
            if (!force && lastAspect > 0f && Mathf.Abs(aspect - lastAspect) <= 0.0001f)
            {
                return false;
            }

            lastAspect = aspect;
            baseOrthoSize = OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            needsIdentitySync = true;
            return true;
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
                var ppu = backSideRect.rect.height / (2f * baseOrthoSize);
                bgPivot.localScale = Vector3.one * safeZoom;
                bgPivot.anchoredPosition = -totalOffset * (ppu * safeZoom);
                var offset = backgroundPosition * (OfficialScenarioSpace.WorldUnitsPerPixel * backgroundZoom);
                bgScale.localScale = new Vector3(backgroundZoom, backgroundZoom, 1f);
                bgScale.anchoredPosition = offset * ppu;
                imageFactory.SetScenarioZoom(offset, backgroundZoom);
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
                cameraCaptured = true;
                SyncAspectOrthoSize(force: true);
                mainCam.orthographicSize = baseOrthoSize / Mathf.Max(0.01f, currentZoom);
            }

            if (bgPivot == null && imageFactory != null && imageFactory.backgroundImage != null)
            {
                var image = imageFactory.backgroundImage.transform;
                var bgTransform = imageFactory.bgShake != null ? imageFactory.bgShake.transform : image.parent;
                if (bgTransform == null) return;

                // BackSide -> author camera -> BgShake -> BGScale -> scrolling images.
                bgScale = bgTransform.Find("BGScale") as RectTransform;
                if (bgScale == null)
                {
                    var scaleGo = new GameObject("BGScale", typeof(RectTransform));
                    scaleGo.layer = image.gameObject.layer;
                    bgScale = scaleGo.GetComponent<RectTransform>();
                    bgScale.SetParent(bgTransform, false);
                    image.SetParent(bgScale, false);
                }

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
                pivotGo.layer = backSide.gameObject.layer;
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

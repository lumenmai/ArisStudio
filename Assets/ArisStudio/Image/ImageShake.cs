using ArisStudio.Core;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio.Image
{
    /// <summary>
    /// 背景震动。曲线 1:1 取自官方 UIScenarioNew/Back/BgShake 的 TweenPosition：
    /// duration = 0.6s，from (0,0,0) → to (100,0,0) (官方 2960x1440 Constraint.Fit -> 16:9 逻辑高度 1665px)，8 关键帧 Hermite 衰减曲线。
    /// 位移 = 幅度 * curve(t / duration)。
    /// </summary>
    public class ImageShake : MonoBehaviour
    {
        public const float OfficialDuration = 0.6f;
        public const float OfficialAmplitudePx = 100f;
        public const float OfficialReferenceHeightPx = OfficialScenarioSpace.Reference16x9LogicalHeight;
        private const float FallbackCanvasHeight = 1080f; // BackSide CanvasScaler 参考分辨率 1920x1080

        private bool xShaking, yShaking;
        private float shakeTimeX, shakeTimeY;
        private float shakeDurationX, shakeDurationY;
        private float shakeAmplitudeX, shakeAmplitudeY;
        private float appliedOffsetX, appliedOffsetY;

        /// <summary>官方 BgShake 归一化曲线 (UnityEngine.AnimationCurve Hermite 求值，与 NGUI UITweener 一致)。</summary>
        public static AnimationCurve OfficialCurve => ScenarioUiDataLibrary.BgShakeCurve;

        public bool IsShaking => xShaking || yShaking;

        private void OnDisable()
        {
            StopShake();
        }

        private void Update()
        {
            if (!xShaking && !yShaking) return;

            var nextOffsetX = appliedOffsetX;
            var nextOffsetY = appliedOffsetY;

            if (xShaking)
            {
                shakeTimeX += Time.deltaTime;
                if (shakeTimeX >= shakeDurationX)
                {
                    nextOffsetX = 0f;
                    shakeTimeX = 0f;
                    xShaking = false;
                }
                else
                {
                    nextOffsetX = shakeAmplitudeX * OfficialCurve.Evaluate(shakeTimeX / shakeDurationX);
                }
            }

            if (yShaking)
            {
                shakeTimeY += Time.deltaTime;
                if (shakeTimeY >= shakeDurationY)
                {
                    nextOffsetY = 0f;
                    shakeTimeY = 0f;
                    yShaking = false;
                }
                else
                {
                    nextOffsetY = shakeAmplitudeY * OfficialCurve.Evaluate(shakeTimeY / shakeDurationY);
                }
            }

            ApplyOffset(nextOffsetX, nextOffsetY);
        }

        /// <summary>
        /// 兼容旧接口 (bg shakeX a h t)：时长 = t / a 秒，幅度 = h (Canvas 单位)，波形统一为官方 BgShake 衰减曲线。
        /// a/t &lt;= 0 时回退官方 0.6s；h &lt;= 0 时回退官方 100px (按官方 Constraint.Fit 与 CameraController 统一换算)。
        /// </summary>
        public void ShakeX(float xa, float xh, float xt)
        {
            shakeDurationX = ResolveDuration(xa, xt);
            shakeAmplitudeX = xh > 0f ? xh : GetOfficialAmplitude();
            shakeTimeX = 0f;
            xShaking = true;
        }

        /// <summary>同 <see cref="ShakeX"/>，作用于垂直方向。</summary>
        public void ShakeY(float ya, float yh, float yt)
        {
            shakeDurationY = ResolveDuration(ya, yt);
            shakeAmplitudeY = yh > 0f ? yh : GetOfficialAmplitude();
            shakeTimeY = 0f;
            yShaking = true;
        }

        /// <summary>
        /// 官方基准震动：0.6s * durationScale，100px * strength (与 CameraController 统一按 100 / 1665 换算到当前 Canvas 单位)，默认水平方向。
        /// </summary>
        public void ShakeOfficial(float strength = 1f, float durationScale = 1f, bool vertical = false)
        {
            var amplitude = GetOfficialAmplitude() * strength;
            var duration = OfficialDuration * (durationScale > 0f ? durationScale : 1f);
            if (vertical)
            {
                shakeAmplitudeY = amplitude;
                shakeDurationY = duration;
                shakeTimeY = 0f;
                yShaking = true;
            }
            else
            {
                shakeAmplitudeX = amplitude;
                shakeDurationX = duration;
                shakeTimeX = 0f;
                xShaking = true;
            }
        }

        public void StopShake()
        {
            xShaking = false;
            yShaking = false;
            shakeTimeX = 0f;
            shakeTimeY = 0f;
            ApplyOffset(0f, 0f);
        }

        /// <summary>
        /// 官方 100px 在当前 BackSide Canvas 下的单位数，与 CameraController (WorldUnitsPerPixel * ppu) 完全对齐：
        /// 16:9 下为 100 * canvasHeight / 1665 (约 64.865)，4:3 / 21:9 下自动补偿 MatchWidth 导致的 canvasHeight 伸缩。
        /// </summary>
        public float GetOfficialAmplitude()
        {
            return OfficialAmplitudePx * GetCanvasUnitsPerOfficialPixel();
        }

        private float GetCanvasUnitsPerOfficialPixel()
        {
            var canvasHeight = FallbackCanvasHeight;
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                var rootRect = canvas.rootCanvas.transform as RectTransform;
                if (rootRect != null && rootRect.rect.height > 1f)
                {
                    canvasHeight = rootRect.rect.height;
                }
            }

            var cam = Camera.main;
            var aspect = cam != null && cam.aspect > 0.001f
                ? cam.aspect
                : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);
            var baseOrtho = OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            if (baseOrtho <= 0.001f)
            {
                return canvasHeight / OfficialScenarioSpace.Reference16x9LogicalHeight;
            }

            // WorldUnitsPerPixel = 2 * ReferenceOrthographicSize / Reference16x9LogicalHeight (20 / 1665);
            // ppu = canvasHeight / (2 * baseOrtho)，与 CameraController.ApplyLockstepTransform 保持同一换算基准。
            var ppu = canvasHeight / (2f * baseOrtho);
            return OfficialScenarioSpace.WorldUnitsPerPixel * ppu;
        }

        private static float ResolveDuration(float frequency, float halfCycles)
        {
            if (frequency > 0f && halfCycles > 0f)
            {
                return halfCycles / frequency;
            }

            return OfficialDuration;
        }

        private void ApplyOffset(float offsetX, float offsetY)
        {
            if (offsetX == appliedOffsetX && offsetY == appliedOffsetY) return;

            var pos = transform.localPosition;
            transform.localPosition = new Vector3(
                pos.x + (offsetX - appliedOffsetX),
                pos.y + (offsetY - appliedOffsetY),
                pos.z);
            appliedOffsetX = offsetX;
            appliedOffsetY = offsetY;
        }
    }
}

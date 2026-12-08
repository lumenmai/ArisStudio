using System;
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprMove : MonoBehaviour
    {
        public GameObject sprBase;

        //Move
        private bool baseStateInitialized;
        private float logicalBaseX, logicalBaseY, logicalBaseZ;
        private float moveX, moveY;
        private float moveXStart, moveXDuration, moveXElapsed;
        private float moveYSpeed;
        private bool xMoving, yMoving;

        //Shake
        private float shakeOffsetX, shakeOffsetY;
        private float shakeTimeX;
        private float shakeTimeY;
        private float shakeXa, shakeYa;
        private float shakeXh, shakeYh;
        private float shakeXt, shakeYt;
        private bool xShaking, yShaking;

        //CloseUp (官方 Slot/TweenController TweenScale：0.7s，1.0 -> 1.2，二次 Ease-Out，枢轴 = 槽位原点/屏幕中心)
        public const float OfficialCloseUpScale = 1.2f;
        public const float OfficialCloseUpDuration = 0.7f;
        private bool isCloseUp;
        private float closeScale = 1f;
        private float closeTargetScale = 1f;
        private Coroutine closeCoroutine;

        //Slot transform (前排 F1..F5: offsetY=0, scale=1; 后排 B1..B3: offsetY=+185*wuPerPx, scale=0.8)
        private float slotOffsetY;
        private float slotScale = 1f;

        //SprAnimation 瞬时动作偏移（与 logicalBase / slotAndCloseDelta 解耦合成，彻底杜绝并发漂移）
        private float animOffsetX;
        private float animOffsetY;
        private float animScaleYFactor = 1f;

        //Slide (官方 Slot TweenPosition：0.6s 定长二次 Ease-Out，全部 8 槽位起终点像素值来自 UIScenarioNew.prefab)
        public const float OfficialSlideDuration = 0.6f;
        private const float DefaultSlideEndpointPx = 3000f;
        private const float SlotMatchToleranceWorld = 0.5f;

        private readonly struct OfficialSlotSlideSpec
        {
            public readonly float SlotPx;
            public readonly float AppearFromRightPx; // al
            public readonly float AppearFromLeftPx;  // ar
            public readonly float DisappearLeftPx;   // dl
            public readonly float DisappearRightPx;  // dr

            public OfficialSlotSlideSpec(float slotPx, float alPx, float arPx, float dlPx, float drPx)
            {
                SlotPx = slotPx;
                AppearFromRightPx = alPx;
                AppearFromLeftPx = arPx;
                DisappearLeftPx = dlPx;
                DisappearRightPx = drPx;
            }
        }

        private static readonly OfficialSlotSlideSpec[] FrontSlotSlideSpecs =
        {
            new OfficialSlotSlideSpec(-925f, 3500f, -2500f, -3000f, 3500f), // F1
            new OfficialSlotSlideSpec(-435f, 3200f, -2333f, -3000f, 3200f), // F2
            new OfficialSlotSlideSpec(   0f, 2331f, -3000f, -3000f, 3000f), // F3
            new OfficialSlotSlideSpec( 435f, 3000f, -3000f, -3000f, 3200f), // F4
            new OfficialSlotSlideSpec( 925f, 3000f, -3000f, -3000f, 3200f), // F5
        };

        private static readonly OfficialSlotSlideSpec[] BackSlotSlideSpecs =
        {
            new OfficialSlotSlideSpec(-535f, 3200f, -2333f, -3000f, 3200f), // B1
            new OfficialSlotSlideSpec(   0f, 3000f, -3000f, -3000f, 3000f), // B2
            new OfficialSlotSlideSpec( 535f, 3000f, -3000f, -3000f, 3000f), // B3
        };

        private Coroutine slideCoroutine;
        private float slideTargetX;
        private Action pendingSlideOnComplete;

        public bool IsCloseUp => isCloseUp;
        public float SlotOffsetY => slotOffsetY;
        public float SlotScale => slotScale;
        public bool IsBackRow => slotScale < 0.999f || Mathf.Abs(slotOffsetY) > 1e-4f;
        public bool HasActiveTransition =>
            xMoving || yMoving || xShaking || yShaking || slideCoroutine != null || closeCoroutine != null;

        private void Awake()
        {
            EnsureBaseStateInitialized();
        }

        private void EnsureBaseStateInitialized()
        {
            if (baseStateInitialized) return;
            var tf = GetTargetTransform();
            if (tf == null) return;
            var lp = tf.localPosition;
            logicalBaseX = lp.x;
            logicalBaseY = lp.y;
            logicalBaseZ = lp.z;
            baseStateInitialized = true;
        }

        private void OnDisable()
        {
            // 失活时把未完成的侧滑/特写/移动直接落到终点，防止下次 show 时残留中间态。
            var dirty = false;
            if (slideCoroutine != null)
            {
                StopSlideCoroutine();
                logicalBaseX = slideTargetX;
                dirty = true;
            }

            if (xMoving)
            {
                logicalBaseX = moveX;
                xMoving = false;
                dirty = true;
            }

            if (yMoving)
            {
                logicalBaseY = moveY;
                yMoving = false;
                dirty = true;
            }

            if (xShaking)
            {
                shakeOffsetX = 0f;
                shakeXa = 0f;
                shakeXh = 0f;
                shakeTimeX = 0f;
                xShaking = false;
                dirty = true;
            }

            if (yShaking)
            {
                shakeOffsetY = 0f;
                shakeYa = 0f;
                shakeYh = 0f;
                shakeTimeY = 0f;
                yShaking = false;
                dirty = true;
            }

            CompleteCloseUpTween();
            if (dirty)
            {
                ApplySynthesizedTransform();
            }
        }

        public void SnapTransitionsToEnd()
        {
            EnsureBaseStateInitialized();
            Action slideCallback = null;
            var dirty = false;

            if (slideCoroutine != null)
            {
                StopCoroutine(slideCoroutine);
                slideCoroutine = null;
                slideCallback = pendingSlideOnComplete;
                pendingSlideOnComplete = null;
                logicalBaseX = slideTargetX;
                dirty = true;
            }

            if (xMoving)
            {
                logicalBaseX = moveX;
                xMoving = false;
                dirty = true;
            }

            if (yMoving)
            {
                logicalBaseY = moveY;
                yMoving = false;
                dirty = true;
            }

            if (xShaking)
            {
                shakeOffsetX = 0f;
                shakeXa = 0f;
                shakeXh = 0f;
                shakeTimeX = 0f;
                xShaking = false;
                dirty = true;
            }

            if (yShaking)
            {
                shakeOffsetY = 0f;
                shakeYa = 0f;
                shakeYh = 0f;
                shakeTimeY = 0f;
                yShaking = false;
                dirty = true;
            }

            if (closeCoroutine != null || !Mathf.Approximately(closeScale, closeTargetScale))
            {
                CompleteCloseUpTween();
                dirty = false; // CompleteCloseUpTween already calls ApplySynthesizedTransform when needed
            }

            if (dirty)
            {
                ApplySynthesizedTransform();
            }

            slideCallback?.Invoke();
        }

        private Transform GetTargetTransform()
        {
            return sprBase != null ? sprBase.transform : transform;
        }

        private void StopSlideCoroutine()
        {
            if (slideCoroutine != null)
            {
                StopCoroutine(slideCoroutine);
                slideCoroutine = null;
            }
            pendingSlideOnComplete = null;
        }

        private void Update()
        {
            var dirty = false;

            if (xMoving)
            {
                EnsureBaseStateInitialized();
                moveXElapsed += Time.deltaTime;
                if (moveXDuration <= 0f || moveXElapsed >= moveXDuration)
                {
                    logicalBaseX = moveX;
                    xMoving = false;
                }
                else
                {
                    var eased = OfficialScenarioSpace.EaseOutQuad(moveXElapsed / moveXDuration);
                    logicalBaseX = Mathf.LerpUnclamped(moveXStart, moveX, eased);
                }
                dirty = true;
            }

            if (yMoving)
            {
                EnsureBaseStateInitialized();
                if (moveYSpeed <= 0f || Mathf.Abs(moveY - logicalBaseY) <= 1e-4f)
                {
                    logicalBaseY = moveY;
                    yMoving = false;
                }
                else
                {
                    logicalBaseY = Mathf.MoveTowards(logicalBaseY, moveY, moveYSpeed * Time.deltaTime);
                    if (Mathf.Abs(moveY - logicalBaseY) <= 1e-4f)
                    {
                        logicalBaseY = moveY;
                        yMoving = false;
                    }
                }
                dirty = true;
            }

            if (xShaking)
            {
                shakeTimeX += Time.deltaTime;
                if (shakeTimeX * shakeXa > shakeXt)
                {
                    shakeOffsetX = 0f;
                    shakeXa = 0f;
                    shakeXh = 0f;
                    shakeTimeX = 0f;
                    xShaking = false;
                }
                else
                {
                    shakeOffsetX = Mathf.Sin(shakeTimeX * Mathf.PI * shakeXa) * shakeXh;
                }
                dirty = true;
            }

            if (yShaking)
            {
                shakeTimeY += Time.deltaTime;
                if (shakeTimeY * shakeYa > shakeYt)
                {
                    shakeOffsetY = 0f;
                    shakeYa = 0f;
                    shakeYh = 0f;
                    shakeTimeY = 0f;
                    yShaking = false;
                }
                else
                {
                    shakeOffsetY = Mathf.Sin(shakeTimeY * Mathf.PI * shakeYa) * shakeYh;
                }
                dirty = true;
            }

            if (dirty)
            {
                ApplySynthesizedTransform();
            }
        }

        public float GetX()
        {
            EnsureBaseStateInitialized();
            return logicalBaseX;
        }

        /// <summary>
        /// 排位用的有效 X：滑动/移动中返回目标点，否则返回逻辑基准 X（自动隔离抖动与动作偏移）。
        /// </summary>
        public float GetEffectiveX()
        {
            if (slideCoroutine != null) return slideTargetX;
            if (xMoving) return moveX;
            return GetX();
        }

        /// <summary>返回不含动作与抖动瞬时偏移的静态 Y（logicalBaseY + slotAndCloseDeltaY），供 SprAnimation 计算枢轴。</summary>
        public float GetRestLocalY()
        {
            EnsureBaseStateInitialized();
            return logicalBaseY + ComputeSlotAndCloseDeltaY();
        }

        /// <summary>由 SprAnimation 写入当前动作帧的瞬时位移与 Y 缩放，与基础坐标/槽位/特写解耦合成。</summary>
        public void SetAnimationOffset(float offsetX, float offsetY, float scaleYFactor = 1f)
        {
            animOffsetX = offsetX;
            animOffsetY = offsetY;
            animScaleYFactor = Mathf.Abs(scaleYFactor) > 1e-5f ? scaleYFactor : 1f;
            ApplySynthesizedTransform();
        }

        /// <summary>清除 SprAnimation 的瞬时动作偏移并重新合成 Transform。</summary>
        public void ClearAnimationOffset()
        {
            animOffsetX = 0f;
            animOffsetY = 0f;
            animScaleYFactor = 1f;
            ApplySynthesizedTransform();
        }

        public void SetX(float x)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            xMoving = false;
            logicalBaseX = x;
            ApplySynthesizedTransform();
        }

        public void SetY(float y)
        {
            EnsureBaseStateInitialized();
            yMoving = false;
            logicalBaseY = y;
            ApplySynthesizedTransform();
        }

        public void SetZ(float z)
        {
            EnsureBaseStateInitialized();
            logicalBaseZ = -z;
            ApplySynthesizedTransform();
        }

        /// <summary>
        /// 槽位间水平移动：默认走官方 0.6s 帧率无关二次 Ease-Out；若指定正数 speed 则按 distance/speed 计算时长同样走 Ease-Out。
        /// </summary>
        public void Move2X(float x, float speed = 0f)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            var startX = logicalBaseX;
            var dist = Mathf.Abs(x - startX);
            moveX = x;

            if (dist <= 1e-4f || !gameObject.activeInHierarchy)
            {
                logicalBaseX = x;
                xMoving = false;
                ApplySynthesizedTransform();
                return;
            }

            moveXStart = startX;
            moveXElapsed = 0f;
            moveXDuration = speed > 0f
                ? Mathf.Max(0.05f, dist / speed)
                : OfficialSlideDuration;
            xMoving = true;
        }

        private float ResolveSlideEndpointX(bool isSlideIn, bool isRightDirection, float referenceX)
        {
            var wuPerPx = OfficialScenarioSpace.WorldUnitsPerPixel;
            var specs = IsBackRow ? BackSlotSlideSpecs : FrontSlotSlideSpecs;
            var bestIndex = -1;
            var bestDist = float.MaxValue;
            for (var i = 0; i < specs.Length; i++)
            {
                var dist = Mathf.Abs(referenceX - specs[i].SlotPx * wuPerPx);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIndex = i;
                }
            }

            float endpointPx;
            if (bestIndex >= 0 && bestDist <= SlotMatchToleranceWorld)
            {
                var spec = specs[bestIndex];
                if (isSlideIn)
                {
                    endpointPx = isRightDirection ? spec.AppearFromRightPx : spec.AppearFromLeftPx;
                }
                else
                {
                    endpointPx = isRightDirection ? spec.DisappearRightPx : spec.DisappearLeftPx;
                }
            }
            else
            {
                endpointPx = isRightDirection ? DefaultSlideEndpointPx : -DefaultSlideEndpointPx;
            }

            return endpointPx * wuPerPx;
        }

        /// <summary>
        /// 侧滑入场 (ar/al)：官方 0.6s 定长二次 Ease-Out，起点按官方 UIScenarioNew 8 槽位像素值换算。
        /// speed 仅保留兼容：speed &lt;= 0 时瞬间落位。
        /// </summary>
        public void SlideInFromSide(bool fromRight, float targetX, float speed = 35f)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            xMoving = false;

            var startX = ResolveSlideEndpointX(true, fromRight, targetX);
            logicalBaseX = startX;
            ApplySynthesizedTransform();

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                logicalBaseX = targetX;
                ApplySynthesizedTransform();
                return;
            }

            slideTargetX = targetX;
            pendingSlideOnComplete = null;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(startX, targetX, OfficialSlideDuration, null));
        }

        /// <summary>
        /// 侧滑退场 (dl/dr)：官方 0.6s 定长二次 Ease-Out，终点按官方 UIScenarioNew 8 槽位像素值换算。
        /// speed 仅保留兼容：speed &lt;= 0 时瞬间落位。
        /// </summary>
        public void SlideOutToSide(bool toRight, Action onComplete = null, float speed = 35f)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            xMoving = false;

            var currentX = logicalBaseX;
            var endX = ResolveSlideEndpointX(false, toRight, currentX);

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                logicalBaseX = endX;
                ApplySynthesizedTransform();
                onComplete?.Invoke();
                return;
            }

            slideTargetX = endX;
            pendingSlideOnComplete = onComplete;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(currentX, endX, OfficialSlideDuration, onComplete));
        }

        private IEnumerator SlideHorizontalCoroutine(float startX, float targetX, float duration, Action onComplete)
        {
            var elapsed = 0f;
            do
            {
                yield return null;
                elapsed += Time.deltaTime;
                var eased = OfficialScenarioSpace.EaseOutQuad(duration > 0f ? elapsed / duration : 1f);
                logicalBaseX = Mathf.LerpUnclamped(startX, targetX, eased);
                ApplySynthesizedTransform();
            } while (elapsed < duration);

            logicalBaseX = targetX;
            ApplySynthesizedTransform();
            slideCoroutine = null;
            pendingSlideOnComplete = null;
            onComplete?.Invoke();
        }

        public void Move2Y(float y, float speed)
        {
            EnsureBaseStateInitialized();
            moveY = y;
            moveYSpeed = speed;
            if (speed <= 0f || !gameObject.activeInHierarchy)
            {
                logicalBaseY = y;
                yMoving = false;
                ApplySynthesizedTransform();
                return;
            }
            yMoving = true;
        }

        /// <summary>
        /// 应用官方槽位垂直偏移与缩放（前排 F1..F5 为 (0, 1)，后排 B1..B3 为 (+185/72, 0.8)）。
        /// 与 CloseUp 特写缩放及 Greeting 动作缩放绕官方枢轴 (SlotPivotWorldY) 乘法叠加，互不破坏。
        /// </summary>
        public void ApplySlotTransform(float yOffset, float scale)
        {
            EnsureBaseStateInitialized();
            slotOffsetY = yOffset;
            slotScale = scale > 1e-4f ? scale : 1f;
            ApplySynthesizedTransform();
        }

        /// <summary>Closeup 特写：官方 0.7s 二次 Ease-Out，scale 1.0 -> 1.2，绕屏幕中心 (官方槽位原点) 缩放。</summary>
        public void Close()
        {
            Close(false);
        }

        public void Close(bool immediate)
        {
            if (sprBase == null) return;
            isCloseUp = true;
            StartCloseTween(OfficialCloseUpScale, immediate);
        }

        /// <summary>退出特写：官方 0.7s 二次 Ease-Out，scale 回到 1.0 并撤销垂直锚点补偿。</summary>
        public void Back()
        {
            Back(false);
        }

        public void Back(bool immediate)
        {
            if (sprBase == null) return;
            isCloseUp = false;
            StartCloseTween(1f, immediate);
        }

        /// <summary>立即把进行中的 Close/Back 补间落到终点 (跳转回放/失活时使用)。</summary>
        public void CompleteCloseUpTween()
        {
            if (closeCoroutine != null)
            {
                StopCoroutine(closeCoroutine);
                closeCoroutine = null;
            }

            if (sprBase != null && !Mathf.Approximately(closeScale, closeTargetScale))
            {
                ApplyCloseScale(closeTargetScale);
            }
        }

        private void StartCloseTween(float targetScale, bool immediate)
        {
            EnsureBaseStateInitialized();
            if (closeCoroutine != null)
            {
                StopCoroutine(closeCoroutine);
                closeCoroutine = null;
            }

            closeTargetScale = targetScale;

            if (immediate || !gameObject.activeInHierarchy || Mathf.Approximately(closeScale, targetScale))
            {
                ApplyCloseScale(targetScale);
                return;
            }

            closeCoroutine = StartCoroutine(CloseTweenCoroutine(closeScale, targetScale));
        }

        private IEnumerator CloseTweenCoroutine(float fromScale, float toScale)
        {
            var elapsed = 0f;
            while (elapsed < OfficialCloseUpDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;
                var eased = OfficialScenarioSpace.EaseOutQuad(elapsed / OfficialCloseUpDuration);
                ApplyCloseScale(Mathf.LerpUnclamped(fromScale, toScale, eased));
            }

            ApplyCloseScale(toScale);
            closeCoroutine = null;
        }

        private void ApplyCloseScale(float scale)
        {
            closeScale = scale;
            ApplySynthesizedTransform();
        }

        private float ComputeSlotAndCloseDeltaY()
        {
            var compositeScale = slotScale * closeScale;
            var pivotDistanceY = logicalBaseY - OfficialScenarioSpace.SlotPivotWorldY;
            return (Mathf.Approximately(compositeScale, 1f)
                ? 0f
                : (compositeScale - 1f) * pivotDistanceY) + slotOffsetY;
        }

        private void ApplySynthesizedTransform()
        {
            var tf = GetTargetTransform();
            if (tf == null) return;
            EnsureBaseStateInitialized();

            var compositeScale = slotScale * closeScale;
            var slotAndCloseDeltaY = ComputeSlotAndCloseDeltaY();

            tf.localPosition = new Vector3(
                logicalBaseX + shakeOffsetX + animOffsetX,
                logicalBaseY + slotAndCloseDeltaY + shakeOffsetY + animOffsetY,
                logicalBaseZ);

            var ls = tf.localScale;
            tf.localScale = new Vector3(
                compositeScale,
                compositeScale * animScaleYFactor,
                ls.z);
        }

        public void ShakeX(float xa, float xh, float xt)
        {
            EnsureBaseStateInitialized();
            shakeXa = xa;
            shakeXh = xh * 0.2f;
            shakeXt = xt;
            shakeTimeX = 0f;
            shakeOffsetX = 0f;
            xShaking = true;
        }

        public void ShakeY(float ya, float yh, float yt)
        {
            EnsureBaseStateInitialized();
            shakeYa = ya;
            shakeYh = yh * 0.4f;
            shakeYt = yt;
            shakeTimeY = 0f;
            shakeOffsetY = 0f;
            yShaking = true;
        }
    }
}
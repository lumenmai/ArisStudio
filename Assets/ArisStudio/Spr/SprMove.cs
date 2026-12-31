using System;
using System.Collections;
using ArisStudio.Core;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprMove : MonoBehaviour
    {
        public GameObject sprBase;

        //Move
        private bool baseStateInitialized;
        private float logicalBaseX, logicalBaseY;
        private float initialLocalBaseX, initialLocalBaseY, initialLocalBaseZ;
        // A new command can replace only one component of an XY tween.
        private struct BaseAxis
        {
            public bool Active;
            public float Target;
            private float start, duration, elapsed;

            public void Begin(ref float value, float target, float seconds)
            {
                start = value;
                Target = target;
                elapsed = 0f;
                duration = seconds;
                Active = seconds > 0f && value != target;
                if (!Active) value = target;
            }

            public bool Finish(ref float value)
            {
                if (!Active) return false;
                value = Target;
                Active = false;
                return true;
            }

            public bool Advance(ref float value, float delta)
            {
                if (!Active) return false;
                elapsed += delta;
                if (elapsed >= duration) return Finish(ref value);
                value = Mathf.LerpUnclamped(start, Target, OfficialScenarioSpace.EaseOutQuad(elapsed / duration));
                return true;
            }
        }

        private BaseAxis horizontal, baseHeight, baseScale;
        private bool MovingBase => horizontal.Active || baseHeight.Active || baseScale.Active;
        private float moveY;
        private float? moveYSpeed;
        private float moveYStart, moveYElapsed, moveYDuration;
        private bool yMoving;
        private int lastMovementFrame;

        //Shake
        private float shakeOffsetX, shakeOffsetY;
        private StageShake randomShake;

        internal void StopShakes()
        {
            if (!randomShake.Active && !xShaking && !yShaking) return;
            randomShake = default;
            xShaking = yShaking = false;
            shakeOffsetX = shakeOffsetY = 0;
            ApplySynthesizedTransform();
        }

        internal void SetRandomShake(StageShake shake)
        {
            if (!randomShake.Active && !shake.Active) return;
            randomShake = shake;
            ApplySynthesizedTransform();
        }

        internal void AdvanceRandomShake(float delta)
        {
            if (!randomShake.Active) return;
            randomShake.Advance(delta);
            ApplySynthesizedTransform();
        }

        private float shakeTimeX;
        private float shakeTimeY;
        private float shakeXa, shakeYa;
        private float shakeXh, shakeYh;
        private float shakeXt, shakeYt;
        private bool xShaking, yShaking;

        public const float OfficialCloseUpScale = 1.4f;
        private const float OfficialCloseUpOffsetY = -195f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private bool isCloseUp;
        private float customScale = 1f;
        internal float CustomScale => customScale;

        internal void SetCustomScale(float value)
        {
            customScale = value;
            ApplySynthesizedTransform();
        }

        // Placement, reset and motion share one back-row baseline.
        internal const float BackSlotY = ScenarioVocabulary.SlotBackYOffsetPx * OfficialScenarioSpace.WorldUnitsPerPixel;
        private float slotOffsetY;
        private float slotScale = 1f;

        //SprAnimation 瞬时动作偏移（与 logicalBase / slotAndCloseDelta 解耦合成，彻底杜绝并发漂移）
        private float animOffsetX;
        private float animOffsetY;
        private float animScaleYFactor = 1f;

        //Slide (官方 Slot TweenPosition：0.6s 定长二次 Ease-Out，全部 8 槽位起终点像素值来自 UIScenarioNew.prefab)
        public const float OfficialSlideDuration = 0.6f;
        private const float DefaultSlideEndpointPx = 3000f;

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
        private bool isSlideOutActive;
        private float slideOutRestX, slideOutRestY;
        private Action pendingSlideOnComplete;

        public bool IsCloseUp => isCloseUp;
        public float SlotOffsetY => slotOffsetY;
        public float SlotScale => slotScale;
        public bool IsBackRow => slotScale < 0.999f;
        public bool HasActiveTransition =>
            MovingBase || yMoving || xShaking || yShaking || randomShake.Active || slideCoroutine != null;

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
            initialLocalBaseX = lp.x;
            initialLocalBaseY = lp.y;
            initialLocalBaseZ = lp.z;
            baseStateInitialized = true;
        }

        public void ResetPreviewTransform()
        {
            EnsureBaseStateInitialized();
            randomShake = default;
            StopSlideCoroutine();
            horizontal.Active = baseHeight.Active = baseScale.Active = false;
            yMoving = false;
            xShaking = false;
            yShaking = false;
            shakeOffsetX = 0f;
            shakeOffsetY = 0f;
            animOffsetX = 0f;
            animOffsetY = 0f;
            animScaleYFactor = 1f;
            isCloseUp = false;
            customScale = 1f;
            slotOffsetY = 0f;
            slotScale = 1f;
            logicalBaseX = initialLocalBaseX;
            logicalBaseY = initialLocalBaseY;
            ApplySynthesizedTransform();
        }

        private void OnDisable()
        {
            // 失活时把未完成的侧滑/特写/移动直接落到终点，防止下次 show 时残留中间态。
            var dirty = false;
            if (slideCoroutine != null)
            {
                if (isSlideOutActive) slotOffsetY = slideOutRestY;
                var settledX = isSlideOutActive ? slideOutRestX : slideTargetX;
                StopSlideCoroutine();
                logicalBaseX = settledX;
                dirty = true;
            }

            dirty |= horizontal.Finish(ref logicalBaseX);
            dirty |= baseHeight.Finish(ref slotOffsetY);
            dirty |= baseScale.Finish(ref slotScale);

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

            if (dirty)
            {
                ApplySynthesizedTransform();
            }
        }

        public void SnapTransitionsToEnd()
        {
            StopShakes();
            EnsureBaseStateInitialized();
            Action slideCallback = null;
            var dirty = false;

            if (slideCoroutine != null)
            {
                if (isSlideOutActive) slotOffsetY = slideOutRestY;
                var settledX = isSlideOutActive ? slideOutRestX : slideTargetX;
                StopCoroutine(slideCoroutine);
                slideCoroutine = null;
                isSlideOutActive = false;
                slideCallback = pendingSlideOnComplete;
                pendingSlideOnComplete = null;
                logicalBaseX = settledX;
                dirty = true;
            }

            dirty |= horizontal.Finish(ref logicalBaseX);
            dirty |= baseHeight.Finish(ref slotOffsetY);
            dirty |= baseScale.Finish(ref slotScale);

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
            isSlideOutActive = false;
            pendingSlideOnComplete = null;
        }

        internal void AdvanceMovement(float delta)
        {
            lastMovementFrame = VideoExportController.FrameNumber;
            var dirty = false;

            dirty |= horizontal.Advance(ref logicalBaseX, delta);
            dirty |= baseHeight.Advance(ref slotOffsetY, delta);
            dirty |= baseScale.Advance(ref slotScale, delta);

            if (yMoving)
            {
                EnsureBaseStateInitialized();
                if (!moveYSpeed.HasValue)
                {
                    moveYElapsed += delta;
                    yMoving = moveYElapsed < moveYDuration;
                    logicalBaseY = yMoving
                        ? Mathf.LerpUnclamped(moveYStart, moveY, OfficialScenarioSpace.EaseOutQuad(moveYElapsed / moveYDuration))
                        : moveY;
                }
                else
                {
                    logicalBaseY = Mathf.MoveTowards(logicalBaseY, moveY, moveYSpeed.Value * delta);
                    if (Mathf.Abs(moveY - logicalBaseY) <= 1e-4f)
                    {
                        logicalBaseY = moveY;
                        yMoving = false;
                    }
                }
                dirty = true;
            }

            if (dirty) ApplySynthesizedTransform();
        }

        private void Update()
        {
            AdvanceMovement(VideoExportController.ScenarioRenderDelta);
            AdvanceRandomShake(VideoExportController.ScenarioScaledDelta);
            AdvanceAxes(VideoExportController.ScenarioRenderDelta);
        }

        internal void AdvanceAxes(float delta)
        {
            var dirty = false;
            if (xShaking)
            {
                shakeTimeX += delta;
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
                shakeTimeY += delta;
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
            return isSlideOutActive ? slideOutRestX : logicalBaseX;
        }

        /// <summary>
        /// 排位用的有效 X：滑动/移动中返回目标点，否则返回逻辑基准 X（自动隔离抖动与动作偏移）。
        /// </summary>
        public float GetEffectiveX()
        {
            if (slideCoroutine != null) return isSlideOutActive ? slideOutRestX : slideTargetX;
            if (horizontal.Active) return horizontal.Target;
            return GetX();
        }

        /// <summary>返回不含动作与抖动瞬时偏移的静态 Y（logicalBaseY + slotAndCloseDeltaY），供 SprAnimation 计算枢轴。</summary>
        public float GetRestLocalY()
        {
            EnsureBaseStateInitialized();
            return logicalBaseY + ComputeSlotAndCloseDeltaY();
        }

        // Relative movement starts at the sampled base, excluding slot, shake and close-up offsets.
        public void Offset(float dx, float dy, float seconds)
        {
            EnsureBaseStateInitialized();
            if (dx == 0f && dy == 0f) return;
            // An interrupted exit must not run its pending hide callback.
            if (dx != 0f || isSlideOutActive) StopSlideCoroutine();
            if (!gameObject.activeInHierarchy) seconds = 0f;
            lastMovementFrame = VideoExportController.FrameNumber;
            if (dx != 0f) horizontal.Begin(ref logicalBaseX, logicalBaseX + dx, seconds);
            if (dy != 0f)
            {
                baseScale.Active = false;
                baseHeight.Begin(ref slotOffsetY, slotOffsetY + dy, seconds);
            }
            ApplySynthesizedTransform();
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

        internal float EffectiveBaseY => baseHeight.Active ? baseHeight.Target : slotOffsetY;

        public void SetX(float x)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            horizontal.Active = baseHeight.Active = baseScale.Active = false;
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

        public void Move2X(float x, float speed = 0f, float? targetSlotY = null, float? duration = null,
            bool namedSlot = false, float? targetScale = null)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            // Official MoveToTarget restarts at the previous endpoint. Numeric
            // coordinates and legacy positive speed instead use the sampled pose.
            if (namedSlot && speed <= 0f && duration != 0f)
            {
                horizontal.Finish(ref logicalBaseX);
                baseHeight.Finish(ref slotOffsetY);
                baseScale.Finish(ref slotScale);
            }
            float dy = targetSlotY.HasValue ? targetSlotY.Value - slotOffsetY : 0f;
            float distance = new Vector2(x - logicalBaseX, dy).magnitude;
            float seconds = duration ?? (speed > 0f ? Mathf.Max(0.05f, distance / speed) : OfficialSlideDuration);
            // A previous keep can leave the actor at the right XY with a different base scale.
            bool resizing = targetScale.HasValue && targetScale.Value != slotScale;
            if (!gameObject.activeInHierarchy || (distance <= 1e-4f && !resizing)) seconds = 0f;
            lastMovementFrame = VideoExportController.FrameNumber;
            horizontal.Begin(ref logicalBaseX, x, seconds);
            if (targetSlotY.HasValue)
            {
                baseHeight.Begin(ref slotOffsetY, targetSlotY.Value, seconds);
                baseScale.Begin(ref slotScale, targetScale ?? slotScale, seconds);
            }
            ApplySynthesizedTransform();
        }

        private static bool SourceSlot(int mask, out OfficialSlotSlideSpec spec)
        {
            var slots = mask >= 32 ? BackSlotSlideSpecs : FrontSlotSlideSpecs;
            int bit = mask >= 32 ? 32 : 1;
            for (int i = 0; i < slots.Length; i++, bit <<= 1)
            {
                if (mask != bit) continue;
                spec = slots[i];
                return true;
            }
            spec = default;
            return false;
        }

        // A named pos/x changes the displayed row, not the controller's source.
        // Only restore its scale at a source reset, never during a visible exit.
        private static float SourceScale(int source) =>
            source >= 32 ? ScenarioVocabulary.SlotBackScale : ScenarioVocabulary.SlotFrontScale;

        internal void RestoreSlideOutPosition()
        {
            if (!isSlideOutActive) return;
            slotOffsetY = slideOutRestY;
            SetX(slideOutRestX);
        }

        // MainControl can dispatch an exit before this frame's Update. Sample
        // that tick once, just as a replay of the elapsed wait would do.
        private void SampleDeparture()
        {
            if ((MovingBase || yMoving) && VideoExportController.HasFrameClock &&
                lastMovementFrame < VideoExportController.FrameNumber)
                AdvanceMovement(VideoExportController.ScenarioRenderDelta);
        }

        internal void HoldDeparturePosition()
        {
            EnsureBaseStateInitialized();
            SampleDeparture();
            StopSlideCoroutine();
            horizontal.Active = baseHeight.Active = baseScale.Active = yMoving = false;
        }

        private float SlideEndpoint(int source, bool entering, bool right, ref float restX)
        {
            const float unit = OfficialScenarioSpace.WorldUnitsPerPixel;
            if (!SourceSlot(source, out var slot))
                return (right ? DefaultSlideEndpointPx : -DefaultSlideEndpointPx) * unit;
            if (entering)
            {
                restX = slot.SlotPx * unit;
                yMoving = false;
                logicalBaseY = initialLocalBaseY;
                slotOffsetY = source >= 32 ? BackSlotY : 0f;
            }
            float endpoint = entering
                ? (right ? slot.AppearFromRightPx : slot.AppearFromLeftPx)
                : (right ? slot.DisappearRightPx : slot.DisappearLeftPx);
            return endpoint * unit;
        }

        /// <summary>
        /// 侧滑入场 (ar/al)：官方 0.6s 定长二次 Ease-Out，起点按官方 UIScenarioNew 8 槽位像素值换算。
        /// speed 仅保留兼容：speed &lt;= 0 时瞬间落位。
        /// </summary>
        public void SlideInFromSide(bool fromRight, float targetX, float speed = 35f, int source = 0, bool restoreSourceScale = false)
        {
            EnsureBaseStateInitialized();
            StopSlideCoroutine();
            horizontal.Active = baseHeight.Active = baseScale.Active = false;

            var startX = SlideEndpoint(source, true, fromRight, ref targetX);
            if (restoreSourceScale && SourceSlot(source, out _))
                slotScale = SourceScale(source);
            logicalBaseX = startX;
            ApplySynthesizedTransform();

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                logicalBaseX = targetX;
                ApplySynthesizedTransform();
                return;
            }

            slideTargetX = targetX;
            isSlideOutActive = false;
            pendingSlideOnComplete = null;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(startX, targetX, slotOffsetY, OfficialSlideDuration, null, restoreToRestX: false, restX: targetX));
        }

        /// <summary>
        /// 侧滑退场 (dl/dr)：官方 0.6s 定长二次 Ease-Out，终点按官方 UIScenarioNew 8 槽位像素值换算。
        /// 退场隐藏后将 logicalBaseX 恢复为退场前槽位 restX，避免后续无显式槽位重入停留在画外。
        /// speed 仅保留兼容：speed &lt;= 0 时瞬间落位。
        /// </summary>
        public void SlideOutToSide(bool toRight, Action onComplete = null, float speed = 35f, int source = 0)
        {
            EnsureBaseStateInitialized();
            // dl/dr sample the active tween. The source slot only determines the
            // outgoing endpoint. Restore the sampled pose only after hiding.
            SampleDeparture();
            var currentX = logicalBaseX;
            var restX = isSlideOutActive ? slideOutRestX : currentX;
            if (!isSlideOutActive) slideOutRestY = slotOffsetY;
            HoldDeparturePosition();

            var endX = SlideEndpoint(source, false, toRight, ref restX);
            var endY = source == 0 ? slotOffsetY : (source >= 32 ? BackSlotY : 0f);

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                onComplete?.Invoke();
                logicalBaseX = restX;
                slotOffsetY = slideOutRestY;
                ApplySynthesizedTransform();
                return;
            }

            isSlideOutActive = true;
            slideOutRestX = restX;
            slideTargetX = endX;
            pendingSlideOnComplete = onComplete;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(currentX, endX, endY, OfficialSlideDuration, onComplete, restoreToRestX: true, restX: restX));
        }

        private IEnumerator SlideHorizontalCoroutine(float startX, float targetX, float targetY, float duration, Action onComplete, bool restoreToRestX, float restX)
        {
            var elapsed = 0f;
            var startY = slotOffsetY;
            do
            {
                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
                var eased = OfficialScenarioSpace.EaseOutQuad(duration > 0f ? elapsed / duration : 1f);
                logicalBaseX = Mathf.LerpUnclamped(startX, targetX, eased);
                if (startY != targetY) slotOffsetY = Mathf.LerpUnclamped(startY, targetY, eased);
                ApplySynthesizedTransform();
            } while (elapsed < duration);

            logicalBaseX = targetX;
            ApplySynthesizedTransform();
            slideCoroutine = null;
            isSlideOutActive = false;
            pendingSlideOnComplete = null;
            onComplete?.Invoke();
            if (restoreToRestX)
            {
                logicalBaseX = restX;
                slotOffsetY = slideOutRestY;
                ApplySynthesizedTransform();
            }
        }

        public void Move2Y(float y, float? speed, float? duration)
        {
            EnsureBaseStateInitialized();
            moveY = y;
            moveYSpeed = speed;
            moveYDuration = duration ?? OfficialSlideDuration;
            if (moveYDuration == 0f || speed <= 0f || !gameObject.activeInHierarchy || Mathf.Abs(y - logicalBaseY) <= 1e-4f)
            {
                logicalBaseY = y;
                yMoving = false;
                ApplySynthesizedTransform();
                return;
            }
            moveYStart = logicalBaseY;
            moveYElapsed = 0f;
            lastMovementFrame = VideoExportController.FrameNumber;
            yMoving = true;
        }

        /// <summary>
        /// 应用槽位垂直偏移与缩放，后排定位和移动使用同一高度。
        /// 与 CloseUp 特写缩放及 Greeting 动作缩放绕官方枢轴 (SlotPivotWorldY) 乘法叠加，互不破坏。
        /// </summary>
        public void ApplySlotTransform(float yOffset, float scale)
        {
            EnsureBaseStateInitialized();
            baseHeight.Active = baseScale.Active = false;
            slotOffsetY = yOffset;
            slotScale = scale > 1e-4f ? scale : 1f;
            ApplySynthesizedTransform();
        }

        public void Close()
        {
            SetCloseUp(true);
        }

        public void Back()
        {
            SetCloseUp(false);
        }

        private void SetCloseUp(bool active)
        {
            if (sprBase == null) return;
            isCloseUp = active;
            ApplySynthesizedTransform();
        }

        private float ComputeSlotAndCloseDeltaY()
        {
            var pivotDistanceY = logicalBaseY - OfficialScenarioSpace.SlotPivotWorldY;
            var compositeScale = slotScale * customScale * (isCloseUp ? OfficialCloseUpScale : 1f);
            return (compositeScale - 1f) * pivotDistanceY + slotOffsetY
                + (isCloseUp ? OfficialCloseUpOffsetY : 0f);
        }

        private void ApplySynthesizedTransform()
        {
            var tf = GetTargetTransform();
            if (tf == null) return;
            EnsureBaseStateInitialized();

            var compositeScale = slotScale * customScale * (isCloseUp ? OfficialCloseUpScale : 1f);
            var slotAndCloseDeltaY = ComputeSlotAndCloseDeltaY();

            var shake = randomShake.Sample();
            const float units = 20f / 1080f;
            tf.localPosition = new Vector3(
                logicalBaseX + shakeOffsetX + animOffsetX + shake.x * units,
                logicalBaseY + slotAndCloseDeltaY + shakeOffsetY + animOffsetY + shake.y * units,
                initialLocalBaseZ);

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
            ApplySynthesizedTransform();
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
            ApplySynthesizedTransform();
        }
    }
}

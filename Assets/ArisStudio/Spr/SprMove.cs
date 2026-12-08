using System;
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprMove : MonoBehaviour
    {
        public GameObject sprBase;

        //Move
        private float moveX, moveY;
        private float moveXStart, moveXDuration, moveXElapsed;
        private float moveYSpeed;
        private bool xMoving, yMoving;

        //Shake
        private float oXPosition, oYPosition;
        private float shakeTimeX;
        private float shakeTimeY;
        private float shakeXa, shakeYa;
        private float shakeXh, shakeYh;
        private float shakeXt, shakeYt;
        private bool xShaking, yShaking;

        //CloseUp (官方 Slot/TweenController TweenScale：0.7s，1.0 -> 1.2，二次 Ease-Out，枢轴 = 槽位原点/屏幕中心)
        public const float OfficialCloseUpScale = 1.2f;
        public const float OfficialCloseUpDuration = 0.7f;
        private float characterWorldHeight = 30.12f;
        private bool isCloseUp;
        private float closeScale = 1f;
        private float closeTargetScale = 1f;
        private Coroutine closeCoroutine;

        //Slot transform (前排 F1..F5: offsetY=0, scale=1; 后排 B1..B3: offsetY=+185*wuPerPx, scale=0.8)
        private float slotOffsetY;
        private float slotScale = 1f;
        private float appliedCompositeScale = 1f;
        private float appliedCompositeDeltaY;
        private float compositePivotDistanceY = -OfficialScenarioSpace.SlotPivotWorldY;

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
            new OfficialSlotSlideSpec( 535f, 3000f, -3000f, -3000f, 3200f), // B3
        };

        private Coroutine slideCoroutine;
        private float slideTargetX;

        public bool IsCloseUp => isCloseUp;
        public float CharacterWorldHeight => characterWorldHeight;
        public float SlotOffsetY => slotOffsetY;
        public float SlotScale => slotScale;
        public bool IsBackRow => slotScale < 0.999f || Mathf.Abs(slotOffsetY) > 1e-4f;

        private void OnDisable()
        {
            // 失活时把未完成的侧滑/特写直接落到终点，防止下次 show 时残留中间态。
            if (slideCoroutine != null)
            {
                StopSlideCoroutine();
                var tf = GetTargetTransform();
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(slideTargetX, pos.y, pos.z);
            }

            CompleteCloseUpTween();
            if (xMoving)
            {
                var tf = GetTargetTransform();
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(moveX, pos.y, pos.z);
                xMoving = false;
            }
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
        }

        private void Update()
        {
            if (xMoving)
            {
                var tf = GetTargetTransform();
                moveXElapsed += Time.deltaTime;
                if (moveXDuration <= 0f || moveXElapsed >= moveXDuration)
                {
                    var sbLp = tf.localPosition;
                    tf.localPosition = new Vector3(moveX, sbLp.y, sbLp.z);
                    xMoving = false;
                }
                else
                {
                    var eased = OfficialScenarioSpace.EaseOutQuad(moveXElapsed / moveXDuration);
                    var sbLp = tf.localPosition;
                    tf.localPosition = new Vector3(Mathf.LerpUnclamped(moveXStart, moveX, eased), sbLp.y, sbLp.z);
                }
            }

            if (yMoving)
            {
                if (Mathf.Abs(moveY - sprBase.transform.localPosition.y) <= 0.1f)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, moveY, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    yMoving = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = Vector3.MoveTowards(sbLp, new Vector3(sbLp.x, moveY, sbLp.z), moveYSpeed * Time.deltaTime);
                    sprBase.transform.localPosition = sbLp;
                }
            }

            if (xShaking)
            {
                shakeTimeX += Time.deltaTime;
                if (shakeTimeX * shakeXa > shakeXt)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(oXPosition, sbLp.y, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    shakeXa = 0;
                    shakeXh = 0;
                    shakeTimeX = 0;
                    xShaking = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(Mathf.Sin(shakeTimeX * Mathf.PI * shakeXa) * shakeXh + oXPosition, sbLp.y, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                }
            }

            if (yShaking)
            {
                shakeTimeY += Time.deltaTime;
                if (shakeTimeY * shakeYa > shakeYt)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, oYPosition, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    shakeYa = 0;
                    shakeYh = 0;
                    shakeTimeY = 0;
                    yShaking = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, Mathf.Sin(shakeTimeY * Mathf.PI * shakeYa) * shakeYh + oYPosition, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                }
            }
        }

        public float GetX()
        {
            return GetTargetTransform().localPosition.x;
        }

        /// <summary>
        /// 排位用的有效 X：滑动/移动中返回目标点，抖动中返回抖动原点，否则返回当前 X。
        /// </summary>
        public float GetEffectiveX()
        {
            if (slideCoroutine != null) return slideTargetX;
            if (xMoving) return moveX;
            if (xShaking) return oXPosition;
            return GetX();
        }

        public void SetX(float x)
        {
            StopSlideCoroutine();
            xMoving = false;
            var tf = GetTargetTransform();
            var sbLp = tf.localPosition;
            sbLp = new Vector3(x, sbLp.y, sbLp.z);
            tf.localPosition = sbLp;
        }

        public void SetY(float y)
        {
            var sbLp = sprBase.transform.localPosition;
            sbLp = new Vector3(sbLp.x, y, sbLp.z);
            sprBase.transform.localPosition = sbLp;
        }

        public void SetZ(float z)
        {
            var sbLp = sprBase.transform.localPosition;
            sbLp = new Vector3(sbLp.x, sbLp.y, -z);
            sprBase.transform.localPosition = sbLp;
        }

        /// <summary>
        /// 槽位间水平移动：默认走官方 0.6s 帧率无关二次 Ease-Out；若指定正数 speed 则按 distance/speed 计算时长同样走 Ease-Out。
        /// </summary>
        public void Move2X(float x, float speed = 0f)
        {
            StopSlideCoroutine();
            var tf = GetTargetTransform();
            var startX = tf.localPosition.x;
            var dist = Mathf.Abs(x - startX);
            moveX = x;

            if (dist <= 1e-4f || !gameObject.activeInHierarchy)
            {
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(x, pos.y, pos.z);
                xMoving = false;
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
            StopSlideCoroutine();
            xMoving = false;

            var startX = ResolveSlideEndpointX(true, fromRight, targetX);
            var tf = GetTargetTransform();
            var pos = tf.localPosition;
            tf.localPosition = new Vector3(startX, pos.y, pos.z);

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                tf.localPosition = new Vector3(targetX, pos.y, pos.z);
                return;
            }

            slideTargetX = targetX;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(startX, targetX, OfficialSlideDuration, null));
        }

        /// <summary>
        /// 侧滑退场 (dl/dr)：官方 0.6s 定长二次 Ease-Out，终点按官方 UIScenarioNew 8 槽位像素值换算。
        /// speed 仅保留兼容：speed &lt;= 0 时瞬间落位。
        /// </summary>
        public void SlideOutToSide(bool toRight, Action onComplete = null, float speed = 35f)
        {
            StopSlideCoroutine();
            xMoving = false;

            var tf = GetTargetTransform();
            var currentX = tf.localPosition.x;
            var endX = ResolveSlideEndpointX(false, toRight, currentX);

            if (!gameObject.activeInHierarchy || speed <= 0f)
            {
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(endX, pos.y, pos.z);
                onComplete?.Invoke();
                return;
            }

            slideTargetX = endX;
            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(currentX, endX, OfficialSlideDuration, onComplete));
        }

        private IEnumerator SlideHorizontalCoroutine(float startX, float targetX, float duration, Action onComplete)
        {
            var tf = GetTargetTransform();
            var elapsed = 0f;
            do
            {
                yield return null;
                elapsed += Time.deltaTime;
                var eased = OfficialScenarioSpace.EaseOutQuad(duration > 0f ? elapsed / duration : 1f);
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(Mathf.LerpUnclamped(startX, targetX, eased), pos.y, pos.z);
            } while (elapsed < duration);

            var finalPos = tf.localPosition;
            tf.localPosition = new Vector3(targetX, finalPos.y, finalPos.z);
            slideCoroutine = null;
            onComplete?.Invoke();
        }

        public void Move2Y(float y, float speed)
        {
            moveY = y;
            moveYSpeed = speed;
            yMoving = true;
        }

        public void SetCharacterWorldHeight(float heightWorld)
        {
            if (heightWorld > 1f)
            {
                characterWorldHeight = heightWorld;
            }
        }

        /// <summary>
        /// 应用官方槽位垂直偏移与缩放（前排 F1..F5 为 (0, 1)，后排 B1..B3 为 (+185/72, 0.8)）。
        /// 与 CloseUp 特写缩放及 Greeting 动作缩放绕官方枢轴 (SlotPivotWorldY) 乘法叠加，互不破坏。
        /// </summary>
        public void ApplySlotTransform(float yOffset, float scale)
        {
            var safeScale = scale > 1e-4f ? scale : 1f;
            if (sprBase == null)
            {
                slotOffsetY = yOffset;
                slotScale = safeScale;
                return;
            }

            var baseY = sprBase.transform.localPosition.y - appliedCompositeDeltaY;
            compositePivotDistanceY = baseY - OfficialScenarioSpace.SlotPivotWorldY;

            slotOffsetY = yOffset;
            slotScale = safeScale;
            ApplyCompositeTransform();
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
            if (closeCoroutine != null)
            {
                StopCoroutine(closeCoroutine);
                closeCoroutine = null;
            }

            closeTargetScale = targetScale;

            // 去除当前已叠加的槽位/特写位移后，计算基准 Y 相对官方枢轴 (屏幕中心) 的距离
            var baseY = sprBase.transform.localPosition.y - appliedCompositeDeltaY;
            compositePivotDistanceY = baseY - OfficialScenarioSpace.SlotPivotWorldY;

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
            ApplyCompositeTransform();
        }

        private void ApplyCompositeTransform()
        {
            if (sprBase == null) return;
            var tf = sprBase.transform;

            // 乘法叠加 (slotScale * closeScale)，兼容 SprAnimation (Greeting) 同时驱动的 scale.y
            var nextCompositeScale = slotScale * closeScale;
            var prevScale = Mathf.Abs(appliedCompositeScale) > 1e-5f ? appliedCompositeScale : 1f;
            var ls = tf.localScale;
            var nextScaleX = ls.x / prevScale * nextCompositeScale;
            var nextScaleY = ls.y / prevScale * nextCompositeScale;
            if (Mathf.Abs(nextScaleX - nextCompositeScale) < 1e-4f) nextScaleX = nextCompositeScale;
            if (Mathf.Abs(nextScaleY - nextCompositeScale) < 1e-4f) nextScaleY = nextCompositeScale;
            tf.localScale = new Vector3(nextScaleX, nextScaleY, ls.z);

            var nextDeltaY = (Mathf.Approximately(nextCompositeScale, 1f)
                ? 0f
                : (nextCompositeScale - 1f) * compositePivotDistanceY) + slotOffsetY;
            var pos = tf.localPosition;
            tf.localPosition = new Vector3(pos.x, pos.y + (nextDeltaY - appliedCompositeDeltaY), pos.z);

            appliedCompositeScale = nextCompositeScale;
            appliedCompositeDeltaY = nextDeltaY;
        }

        public void ShakeX(float xa, float xh, float xt)
        {
            shakeXa = xa;
            shakeXh = xh * 0.2f;
            shakeXt = xt;
            oXPosition = sprBase.transform.localPosition.x;
            xShaking = true;
        }

        public void ShakeY(float ya, float yh, float yt)
        {
            shakeYa = ya;
            shakeYh = yh * 0.4f;
            shakeYt = yt;
            oYPosition = sprBase.transform.localPosition.y;
            yShaking = true;
        }
    }
}
using System;
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    /// <summary>
    /// 官方 UIScenarioNew 坐标系 (2960 × 1440 Constraint.Fit -> 16:9 等效 2960 × 1665) 与 ArisStudio 世界坐标之间的换算基准。
    /// </summary>
    public static class OfficialScenarioSpace
    {
        /// <summary>官方 NGUI UIRoot 设计参考宽度 (px)。</summary>
        public const float ReferenceDesignWidth = 2960f;

        /// <summary>官方 NGUI UIRoot 设计参考高度 (px)。</summary>
        public const float ReferenceDesignHeight = 1440f;

        /// <summary>16:9 画面在 Constraint.Fit (FitWidth) 下的逻辑高度 = 2960 * 9 / 16 = 1665 px。</summary>
        public const float Reference16x9LogicalHeight = 1665f;

        /// <summary>向后兼容别名：官方 NGUI 设计参考高度 (1440 px)。</summary>
        public const float ReferenceHeightPx = ReferenceDesignHeight;

        /// <summary>ArisStudio 场景主相机的基准正交尺寸 (ArisStudio.unity: Main Camera orthographic size = 10)。</summary>
        public const float ReferenceOrthographicSize = 10f;

        /// <summary>
        /// 1 官方像素对应的世界单位 = 2 * 10 / 1665 = 20 / 1665 ≈ 0.012012012 wu/px。
        /// 刻意使用基准正交尺寸而非实时 Camera.main.orthographicSize：
        /// CameraController 的 cam zoom 会改写 orthographicSize，若实时换算会把镜头缩放二次叠加到角色动作幅度上。
        /// </summary>
        public const float WorldUnitsPerPixel = ReferenceOrthographicSize * 2f / Reference16x9LogicalHeight;

        /// <summary>
        /// 官方 Slot_Fx/TweenController 的原点 (= 屏幕中心高度) 在 ArisStudio 世界坐标下的 Y
        /// (ArisStudio.unity: Main Camera y = 10.8, ortho 10 → 可视范围 0.8..20.8)。
        /// 官方 Animator 旋转/缩放与 Closeup TweenScale 均以该点为枢轴。
        /// </summary>
        public const float SlotPivotWorldY = 10.8f;

        /// <summary>
        /// 计算官方 Constraint.Fit 规则下任意画幅宽高比对应的相机正交尺寸：
        /// - aspect &lt;= 2960/1440 (含 16:9 与 4:3)：按 FitWidth 保持 2960px 水平视野完整可见（16:9 精确 = 10.0，4:3 = 13.333333）；
        /// - aspect &gt; 2960/1440 (如 21:9)：按 FitHeight 保持 1440px 垂直视野（= 8.648649）。
        /// </summary>
        public static float ComputeFitOrthoSize(float aspect)
        {
            if (aspect <= 0f)
            {
                return ReferenceOrthographicSize;
            }

            const float designAspect = ReferenceDesignWidth / ReferenceDesignHeight;
            if (aspect <= designAspect)
            {
                return (ReferenceDesignWidth * WorldUnitsPerPixel) / (2f * aspect);
            }

            return (ReferenceDesignHeight * WorldUnitsPerPixel) * 0.5f;
        }

        /// <summary>
        /// 官方 TweenPosition/TweenScale 曲线 (t=0,v=0,out=2) → (t=1,v=1,in=0) 的 Hermite 精确解：1 - (1 - u)^2。
        /// </summary>
        public static float EaseOutQuad(float u)
        {
            u = Mathf.Clamp01(u);
            var inv = 1f - u;
            return 1f - inv * inv;
        }
    }

    public class SprAnimation : MonoBehaviour
    {
        private Animator sprAnimator;
        private float appliedAnimOffsetX;
        private float appliedAnimOffsetY;
        private float appliedScaleYFactor = 1f;
        private bool hasSavedBaseRotation;
        private Quaternion savedBaseLocalRotation;
        private Coroutine activeAnimCoroutine;
        private ActionClip activeClip;
        private float clipElapsed;
        private bool isFall;
        private Action activeOnComplete;
        private object actionRecord;

        internal void BeginEntrance(object record)
        {
            // A delayed or repeated entrance can follow a new action in this same record.
            if (record == null || !ReferenceEquals(record, actionRecord)) ResetProceduralPose();
        }
        private bool activeRestoreBaselineOnComplete = true;
        private Vector2 activePivotToBase;
        private float activeSlotScale = 1f;

        public bool HasActiveTransition => activeAnimCoroutine != null;

        private void Start()
        {
            sprAnimator = GetComponent<Animator>();
        }

        private void OnDisable()
        {
            ResetProceduralPose();
        }

        public void Empty()
        {
            ResetProceduralPose();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("Empty");
        }

        public void Jump(object record = null) => PlayClip("Jump", record: record);
        public void HopHop(object record = null) => PlayClip("Hophop", record: record);
        public void Greeting(object record = null) => PlayClip("Greeting", record: record);
        public void Stiff(object record = null) => PlayClip("Stiff", record: record);
        public void Shake(object record = null) => PlayClip("Shake", record: record);

        // A held fall keeps its final pose until the next explicit pose reset.
        public void FallDown(bool toRight, Action onHidden = null, bool restoreBaselineOnComplete = true, object record = null)
        {
            PlayClip(toRight ? "FalldownRight" : "FalldownLeft", onHidden, restoreBaselineOnComplete, record);
        }

        private void EnsureAnimator()
        {
            if (sprAnimator == null)
            {
                sprAnimator = GetComponent<Animator>();
            }
        }

        private Transform GetBaseTransform()
        {
            var sprMove = GetComponent<SprMove>();
            if (sprMove != null && sprMove.sprBase != null)
            {
                return sprMove.sprBase.transform;
            }

            return transform.parent != null ? transform.parent : transform;
        }

        internal void InterruptReplayFall()
        {
            if (isFall) ResetProceduralPose();
        }

        internal void ReleaseHeldPose()
        {
            if (activeAnimCoroutine == null && hasSavedBaseRotation) RestoreProceduralBaseline();
        }

        public void ResetProceduralPose()
        {
            if (activeAnimCoroutine != null)
            {
                StopCoroutine(activeAnimCoroutine);
                activeAnimCoroutine = null;
            }

            actionRecord = null;
            isFall = false;
            activeClip = null;
            activeOnComplete = null;
            activeRestoreBaselineOnComplete = true;

            RestoreProceduralBaseline();
        }

        // Auto only: a departure can start a layout partway through a wait.
        // Count from the clip's current float, including a deferred final tick.
        internal float TimeToReplayDeparture(int fps)
        {
            if (!isFall || activeClip == null || activeOnComplete == null || activeAnimCoroutine == null)
                return float.PositiveInfinity;
            var end = activeClip.Duration - .25f;
            if (fps <= 0) return Mathf.Max(0, end - clipElapsed);
            int frames = 0;
            for (var t = clipElapsed; t < end; t += 1f / fps) ++frames;
            return (float)frames / fps;
        }

        // Advance the very same coroutine and completion callback that live
        // playback owns. ResetProceduralPose still cancels an interrupted Auto.
        internal void AdvanceReplayFall(float seconds, int fps, bool beforeUpdate)
        {
            if (!isFall || activeAnimCoroutine == null || activeClip == null) return;
            var exitTime = activeClip.Duration - (activeOnComplete == null ? 0f : .25f);
            if (fps <= 0 || float.IsInfinity(seconds)) clipElapsed += seconds;
            else
            {
                var frames = Math.Round((double)seconds * fps);
                while (frames > 0 && clipElapsed < exitTime)
                {
                    frames--;
                    clipElapsed += 1f / fps;
                    // Direct commands run in Update before this last coroutine
                    // tick. A reset here can still cancel the pending Auto.
                    if (beforeUpdate && frames == 0 && clipElapsed >= exitTime) return;
                }
            }
            if (clipElapsed >= exitTime)
            {
                SnapAnimationToEnd();
                return;
            }
            if (seconds <= 0) return;
            ApplyFrame(activeClip, clipElapsed, GetBaseTransform(), GetComponent<SprMove>(),
                activePivotToBase, activeSlotScale);
        }

        public void SnapAnimationToEnd()
        {
            if (activeAnimCoroutine == null) return;

            StopCoroutine(activeAnimCoroutine);
            activeAnimCoroutine = null;

            var clip = activeClip;
            var onComplete = activeOnComplete;
            var restoreBaseline = activeRestoreBaselineOnComplete;
            var pivotToBase = activePivotToBase;
            var slotScale = activeSlotScale;

            activeClip = null;
            activeOnComplete = null;
            activeRestoreBaselineOnComplete = true;

            if (restoreBaseline)
            {
                RestoreProceduralBaseline();
            }
            else if (clip != null)
            {
                var baseTf = GetBaseTransform();
                var sprMove = GetComponent<SprMove>();
                if (baseTf != null)
                {
                    ApplyFrame(clip, clip.Duration, baseTf, sprMove, pivotToBase, slotScale);
                }
            }

            onComplete?.Invoke();
        }

        private void RestoreProceduralBaseline()
        {
            var baseTf = GetBaseTransform();
            var sprMove = GetComponent<SprMove>();

            if (sprMove != null)
            {
                sprMove.ClearAnimationOffset();
            }
            else if (baseTf != null)
            {
                if (appliedAnimOffsetX != 0f || appliedAnimOffsetY != 0f)
                {
                    var pos = baseTf.localPosition;
                    baseTf.localPosition = new Vector3(
                        pos.x - appliedAnimOffsetX,
                        pos.y - appliedAnimOffsetY,
                        pos.z);
                }

                if (!Mathf.Approximately(appliedScaleYFactor, 1f) && Mathf.Abs(appliedScaleYFactor) > 1e-5f)
                {
                    var scale = baseTf.localScale;
                    baseTf.localScale = new Vector3(scale.x, scale.y / appliedScaleYFactor, scale.z);
                }
            }

            if (baseTf != null && hasSavedBaseRotation)
            {
                baseTf.localRotation = savedBaseLocalRotation;
            }

            appliedAnimOffsetX = 0f;
            appliedAnimOffsetY = 0f;
            appliedScaleYFactor = 1f;
            hasSavedBaseRotation = false;
        }

        private void PlayClip(string name, Action onComplete = null, bool restoreBaselineOnComplete = true, object record = null)
        {
            ResetProceduralPose();
            if (!gameObject.activeInHierarchy)
            {
                onComplete?.Invoke();
                return;
            }

            var clip = new ActionClip(name, ScenarioAnimationLibrary.GetAction(name));
            actionRecord = record;
            isFall = name == "FalldownLeft" || name == "FalldownRight";
            activeClip = clip;
            activeOnComplete = onComplete;
            activeRestoreBaselineOnComplete = restoreBaselineOnComplete;
            activeAnimCoroutine = StartCoroutine(PlayClipCoroutine(clip, onComplete, restoreBaselineOnComplete));
        }

        private IEnumerator PlayClipCoroutine(ActionClip clip, Action onComplete, bool restoreBaselineOnComplete)
        {
            var baseTf = GetBaseTransform();
            var sprMove = GetComponent<SprMove>();
            var slotScale = sprMove != null && sprMove.SlotScale > 1e-4f ? sprMove.SlotScale : 1f;
            var slotOffsetY = sprMove != null ? sprMove.SlotOffsetY : 0f;

            if (clip.HasRotation)
            {
                savedBaseLocalRotation = baseTf.localRotation;
                hasSavedBaseRotation = true;
            }

            // 官方 Animator 驱动 Slot_*/TweenController（枢轴 = 槽位原点 = SlotPivotWorldY + slotOffsetY），
            // 后排 B1..B3 的位移需乘 slotScale，旋转和缩放绕后排枢轴。
            var pivotWorldY = OfficialScenarioSpace.SlotPivotWorldY + slotOffsetY;
            var restBaseY = sprMove != null ? sprMove.GetRestLocalY() : baseTf.localPosition.y;
            var pivotToBase = new Vector2(0f, restBaseY - pivotWorldY);
            activePivotToBase = pivotToBase;
            activeSlotScale = slotScale;

            clipElapsed = 0f;
            ApplyFrame(clip, 0f, baseTf, sprMove, pivotToBase, slotScale);
            // Falldown AutoHide observes the Animator exit transition (92/107 frames).
            var exitTime = onComplete == null ? clip.Duration : clip.Duration - 0.25f;
            while (clipElapsed < exitTime)
            {
                yield return null;
                clipElapsed += VideoExportController.ScenarioRenderDelta;
                ApplyFrame(clip, Mathf.Min(clipElapsed, clip.Duration), baseTf, sprMove, pivotToBase, slotScale);
            }

            activeAnimCoroutine = null;
            activeClip = null;
            activeOnComplete = null;
            activeRestoreBaselineOnComplete = true;
            if (restoreBaselineOnComplete)
            {
                RestoreProceduralBaseline();
            }
            onComplete?.Invoke();
        }

        private void ApplyFrame(
            ActionClip clip,
            float time,
            Transform baseTf,
            SprMove sprMove,
            Vector2 pivotToBase,
            float slotScale)
        {
            clip.Sample(time, out var curveX, out var curveY, out var scaleY, out var rotation);

            // 绕官方枢轴的 R * S 变换带来的 sprBase 原点位移
            var transformed = rotation * new Vector3(pivotToBase.x, pivotToBase.y * scaleY, 0f);
            var pivotOffsetX = transformed.x - pivotToBase.x;
            var pivotOffsetY = transformed.y - pivotToBase.y;

            var motionUnit = OfficialScenarioSpace.WorldUnitsPerPixel * slotScale;
            var nextOffsetX = curveX * motionUnit + pivotOffsetX;
            var nextOffsetY = curveY * motionUnit + pivotOffsetY;

            if (sprMove != null)
            {
                sprMove.SetAnimationOffset(nextOffsetX, nextOffsetY, scaleY);
                appliedAnimOffsetX = nextOffsetX;
                appliedAnimOffsetY = nextOffsetY;
                appliedScaleYFactor = scaleY;
            }
            else
            {
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(
                    pos.x + (nextOffsetX - appliedAnimOffsetX),
                    pos.y + (nextOffsetY - appliedAnimOffsetY),
                    pos.z);
                appliedAnimOffsetX = nextOffsetX;
                appliedAnimOffsetY = nextOffsetY;

                if (clip.HasScale && Mathf.Abs(appliedScaleYFactor) > 1e-5f)
                {
                    var scale = baseTf.localScale;
                    baseTf.localScale = new Vector3(scale.x, scale.y / appliedScaleYFactor * scaleY, scale.z);
                    appliedScaleYFactor = scaleY;
                }
            }

            if (hasSavedBaseRotation)
            {
                baseTf.localRotation = savedBaseLocalRotation * rotation;
            }
        }

        /// <summary>
        /// Unity Streamed AnimationClip 的分段三次多项式：每个 key 存储 (t, c0=v, c1, c2, c3)，
        /// 区间 [t_i, t_i+1) 内 value = c0 + c1*dt + c2*dt^2 + c3*dt^3，最后一个 key 之后保持常量。
        /// </summary>
        private static float Evaluate(float[] keys, float time)
        {
            const int Stride = 5;
            var count = keys.Length / Stride;
            if (count == 0) return 0f;
            if (time <= keys[0]) return keys[1];

            var index = count - 1;
            for (var i = 1; i < count; i++)
            {
                if (time < keys[i * Stride])
                {
                    index = i - 1;
                    break;
                }
            }

            var o = index * Stride;
            if (index == count - 1) return keys[o + 1];

            var dt = time - keys[o];
            return keys[o + 1] + dt * (keys[o + 2] + dt * (keys[o + 3] + dt * keys[o + 4]));
        }

        // Resolve once at playback start so a retry or root change cannot alter an in-flight action.
        private sealed class ActionClip
        {
            public readonly float Duration;
            private readonly string proceduralName;
            private readonly float[] posX, posY, scaleY, rotZ, rotW;

            public ActionClip(string name, ScenarioAnimationLibrary.CharacterAction data)
            {
                if (data == null)
                {
                    proceduralName = name;
                    Duration = ProceduralScenarioAnimation.Duration(name);
                    return;
                }

                Duration = data.duration;
                foreach (var track in data.tracks)
                {
                    switch (track.prop)
                    {
                        case "PosX": posX = track.keys; break;
                        case "PosY": posY = track.keys; break;
                        case "ScaleY": scaleY = track.keys; break;
                        case "RotZ": rotZ = track.keys; break;
                        case "RotW": rotW = track.keys; break;
                    }
                }
            }

            public bool HasRotation => rotZ != null || proceduralName is "FalldownLeft" or "FalldownRight";
            public bool HasScale => scaleY != null || proceduralName == "Greeting";

            public void Sample(float time, out float x, out float y, out float scale, out Quaternion rotation)
            {
                if (proceduralName != null)
                {
                    ProceduralScenarioAnimation.SampleAction(proceduralName, time / Duration, out x, out y,
                        out scale, out rotation);
                    return;
                }

                x = posX != null ? Evaluate(posX, time) : 0f;
                y = posY != null ? Evaluate(posY, time) : 0f;
                scale = scaleY != null ? Evaluate(scaleY, time) : 1f;
                rotation = Quaternion.identity;
                if (!HasRotation) return;

                var z = Evaluate(rotZ, time);
                var w = Evaluate(rotW, time);
                var magnitude = Mathf.Sqrt(z * z + w * w);
                if (magnitude > 1e-6f)
                    rotation = new Quaternion(0f, 0f, z / magnitude, w / magnitude);
            }
        }
    }
}

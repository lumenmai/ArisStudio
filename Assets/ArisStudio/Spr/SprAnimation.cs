using System;
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprAnimation : MonoBehaviour
    {
        private Animator sprAnimator;
        private float characterWorldHeight = 30.12f;
        private float appliedAnimOffsetX;
        private float appliedAnimOffsetY;
        private bool hasSavedBaseRotation;
        private Quaternion savedBaseLocalRotation;
        private Coroutine activeAnimCoroutine;

        private void Start()
        {
            sprAnimator = GetComponent<Animator>();
        }

        private void OnDisable()
        {
            ResetProceduralPose();
        }

        public void SetCharacterWorldHeight(float heightWorld)
        {
            if (heightWorld > 1f)
            {
                characterWorldHeight = heightWorld;
            }
        }

        public void Empty()
        {
            ResetProceduralPose();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("Empty");
        }

        public void Down()
        {
            ResetProceduralPose();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("SprDown");
        }

        public void Up()
        {
            ResetProceduralPose();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("SprUp");
        }

        public void Jump()
        {
            StartProceduralVerticalWave(1, 0.25f, 0.03f * characterWorldHeight);
        }

        public void HopHop()
        {
            StartProceduralVerticalWave(2, 0.25f, 0.05f * characterWorldHeight);
        }

        public void Greeting()
        {
            StartProceduralVerticalWave(1, 0.40f, -0.04f * characterWorldHeight);
        }

        public void Stiff()
        {
            ResetProceduralPose();
            if (!gameObject.activeInHierarchy) return;
            activeAnimCoroutine = StartCoroutine(PlayStiffCoroutine());
        }

        public void FallDown(bool toRight, Action onHidden = null)
        {
            ResetProceduralPose();
            if (!gameObject.activeInHierarchy)
            {
                onHidden?.Invoke();
                return;
            }

            activeAnimCoroutine = StartCoroutine(PlayFallDownCoroutine(toRight, onHidden));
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

        public void ResetProceduralPose()
        {
            if (activeAnimCoroutine != null)
            {
                StopCoroutine(activeAnimCoroutine);
                activeAnimCoroutine = null;
            }

            RestoreProceduralBaseline();
        }

        private void RestoreProceduralBaseline()
        {
            var baseTf = GetBaseTransform();
            if (baseTf != null)
            {
                if (appliedAnimOffsetX != 0f || appliedAnimOffsetY != 0f)
                {
                    var pos = baseTf.localPosition;
                    baseTf.localPosition = new Vector3(
                        pos.x - appliedAnimOffsetX,
                        pos.y - appliedAnimOffsetY,
                        pos.z);
                }

                if (hasSavedBaseRotation)
                {
                    baseTf.localRotation = savedBaseLocalRotation;
                }
            }

            appliedAnimOffsetX = 0f;
            appliedAnimOffsetY = 0f;
            hasSavedBaseRotation = false;
        }

        private void StartProceduralVerticalWave(int hops, float hopDuration, float peakOffset)
        {
            ResetProceduralPose();
            if (!gameObject.activeInHierarchy) return;
            activeAnimCoroutine = StartCoroutine(PlayVerticalWaveCoroutine(hops, hopDuration, peakOffset));
        }

        private IEnumerator PlayStiffCoroutine()
        {
            const int cycles = 4;
            const float halfCycleDuration = 0.06f;
            const float amplitude = 0.25f;
            const float cycleDuration = halfCycleDuration * 2f;
            const float totalDuration = cycles * cycleDuration;

            var baseTf = GetBaseTransform();
            var elapsed = 0f;

            while (elapsed < totalDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;

                var clampedElapsed = Mathf.Min(elapsed, totalDuration);
                var nextOffsetX = 0f;
                if (clampedElapsed < totalDuration)
                {
                    nextOffsetX = amplitude * Mathf.Sin(2f * Mathf.PI * clampedElapsed / cycleDuration);
                }

                var deltaX = nextOffsetX - appliedAnimOffsetX;
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(pos.x + deltaX, pos.y, pos.z);
                appliedAnimOffsetX = nextOffsetX;
            }

            RestoreProceduralBaseline();
            activeAnimCoroutine = null;
        }

        private IEnumerator PlayFallDownCoroutine(bool toRight, Action onHidden)
        {
            const float leanDuration = 0.25f;
            const float dropDuration = 0.45f;

            var baseTf = GetBaseTransform();
            savedBaseLocalRotation = baseTf.localRotation;
            hasSavedBaseRotation = true;

            var leanAngle = toRight ? -10f : 10f;
            var recoilAngle = toRight ? 3f : -3f;
            var dropY = -Mathf.Clamp(characterWorldHeight * 0.55f, 12f, 18f);
            var driftX = toRight ? 3.5f : -3.5f;

            var elapsed = 0f;
            while (elapsed < leanDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / leanDuration);
                var angle = Mathf.Lerp(0f, leanAngle, t);
                baseTf.localRotation = savedBaseLocalRotation * Quaternion.Euler(0f, 0f, angle);
            }

            baseTf.localRotation = savedBaseLocalRotation * Quaternion.Euler(0f, 0f, leanAngle);

            elapsed = 0f;
            while (elapsed < dropDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / dropDuration);
                var yEase = t * t;

                var nextOffsetX = Mathf.Lerp(0f, driftX, t);
                var nextOffsetY = Mathf.Lerp(0f, dropY, yEase);
                var nextAngle = Mathf.Lerp(leanAngle, recoilAngle, t);

                var deltaX = nextOffsetX - appliedAnimOffsetX;
                var deltaY = nextOffsetY - appliedAnimOffsetY;
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(pos.x + deltaX, pos.y + deltaY, pos.z);
                appliedAnimOffsetX = nextOffsetX;
                appliedAnimOffsetY = nextOffsetY;

                baseTf.localRotation = savedBaseLocalRotation * Quaternion.Euler(0f, 0f, nextAngle);
            }

            var finalDeltaX = driftX - appliedAnimOffsetX;
            var finalDeltaY = dropY - appliedAnimOffsetY;
            if (finalDeltaX != 0f || finalDeltaY != 0f)
            {
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(pos.x + finalDeltaX, pos.y + finalDeltaY, pos.z);
                appliedAnimOffsetX = driftX;
                appliedAnimOffsetY = dropY;
            }
            baseTf.localRotation = savedBaseLocalRotation * Quaternion.Euler(0f, 0f, recoilAngle);

            activeAnimCoroutine = null;
            onHidden?.Invoke();
            RestoreProceduralBaseline();
        }

        private IEnumerator PlayVerticalWaveCoroutine(int hops, float hopDuration, float peakOffset)
        {
            var baseTf = GetBaseTransform();
            var totalDuration = hops * hopDuration;
            var elapsed = 0f;

            while (elapsed < totalDuration)
            {
                yield return null;
                elapsed += Time.deltaTime;

                var clampedElapsed = Mathf.Min(elapsed, totalDuration);
                var nextOffset = 0f;
                if (clampedElapsed < totalDuration)
                {
                    var hopProgress = (clampedElapsed % hopDuration) / hopDuration;
                    nextOffset = peakOffset * Mathf.Sin(Mathf.PI * hopProgress);
                }

                var delta = nextOffset - appliedAnimOffsetY;
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(pos.x, pos.y + delta, pos.z);
                appliedAnimOffsetY = nextOffset;
            }

            if (appliedAnimOffsetY != 0f)
            {
                var pos = baseTf.localPosition;
                baseTf.localPosition = new Vector3(pos.x, pos.y - appliedAnimOffsetY, pos.z);
                appliedAnimOffsetY = 0f;
            }

            activeAnimCoroutine = null;
        }
    }
}
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprAnimation : MonoBehaviour
    {
        private Animator sprAnimator;
        private float characterWorldHeight = 30.12f;
        private float appliedAnimOffsetY;
        private Coroutine activeAnimCoroutine;

        private void Start()
        {
            sprAnimator = GetComponent<Animator>();
        }

        private void OnDisable()
        {
            CancelProceduralAnimation();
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
            CancelProceduralAnimation();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("Empty");
        }

        public void Down()
        {
            CancelProceduralAnimation();
            EnsureAnimator();
            if (sprAnimator != null) sprAnimator.Play("SprDown");
        }

        public void Up()
        {
            CancelProceduralAnimation();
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

        private void CancelProceduralAnimation()
        {
            if (activeAnimCoroutine != null)
            {
                StopCoroutine(activeAnimCoroutine);
                activeAnimCoroutine = null;
            }

            if (appliedAnimOffsetY != 0f)
            {
                var baseTf = GetBaseTransform();
                if (baseTf != null)
                {
                    var pos = baseTf.localPosition;
                    baseTf.localPosition = new Vector3(pos.x, pos.y - appliedAnimOffsetY, pos.z);
                }

                appliedAnimOffsetY = 0f;
            }
        }

        private void StartProceduralVerticalWave(int hops, float hopDuration, float peakOffset)
        {
            CancelProceduralAnimation();
            if (!gameObject.activeInHierarchy) return;
            activeAnimCoroutine = StartCoroutine(PlayVerticalWaveCoroutine(hops, hopDuration, peakOffset));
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
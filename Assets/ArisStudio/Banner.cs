using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class Banner : MonoBehaviour
    {
        private const float FadeOutDuration = 0.35f;

        public GameObject blur, menu, textArea;

        [Header("Banner1")] public GameObject b1;
        public Text t1;

        [Header("Banner2")] public GameObject b2;
        public Text t21, t22;

        private CanvasGroup canvasGroup;
        private Coroutine fadeOutCoroutine;

        private void Awake()
        {
            EnsureCanvasGroup();
        }

        private void OnDisable()
        {
            if (fadeOutCoroutine != null)
            {
                StopCoroutine(fadeOutCoroutine);
                fadeOutCoroutine = null;
            }

            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
            }
        }

        public void SetBanner1Text(string text)
        {
            CancelFadeOut();
            if (textArea != null) textArea.SetActive(false);
            if (menu != null) menu.SetActive(false);
            if (b2 != null) b2.SetActive(false);
            if (blur != null) blur.SetActive(true);

            if (t1 != null)
            {
                var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
                t1.text = tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
            }

            if (b1 != null) b1.SetActive(true);
        }

        public void SetBanner2Text(string text)
        {
            CancelFadeOut();
            if (textArea != null) textArea.SetActive(false);
            if (menu != null) menu.SetActive(false);
            if (b1 != null) b1.SetActive(false);

            var tt = string.IsNullOrEmpty(text) ? null : text.Split('`');
            if (blur != null) blur.SetActive(true);
            if (t21 != null) t21.text = tt != null && tt.Length >= 2 ? tt[1] : (text ?? string.Empty);
            if (t22 != null) t22.text = tt != null && tt.Length >= 4 ? tt[3] : string.Empty;
            if (b2 != null) b2.SetActive(true);
        }

        public void CloseBanner()
        {
            if (IsBannerActive() && gameObject.activeInHierarchy)
            {
                if (fadeOutCoroutine == null)
                {
                    fadeOutCoroutine = StartCoroutine(FadeOutRoutine());
                }

                return;
            }

            CancelFadeOut();
            CloseBannerImmediate();
        }

        private IEnumerator FadeOutRoutine()
        {
            var cg = EnsureCanvasGroup();
            cg.alpha = 1f;

            var elapsed = 0f;
            while (elapsed < FadeOutDuration)
            {
                elapsed += Time.deltaTime;
                cg.alpha = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(elapsed / FadeOutDuration));
                yield return null;
            }

            cg.alpha = 0f;
            CloseBannerImmediate();
            fadeOutCoroutine = null;
        }

        private void CancelFadeOut()
        {
            if (fadeOutCoroutine != null)
            {
                StopCoroutine(fadeOutCoroutine);
                fadeOutCoroutine = null;
            }

            EnsureCanvasGroup().alpha = 1f;
        }

        private void CloseBannerImmediate()
        {
            if (blur != null) blur.SetActive(false);
            if (b1 != null) b1.SetActive(false);
            if (b2 != null) b2.SetActive(false);
            if (menu != null) menu.SetActive(true);
            EnsureCanvasGroup().alpha = 1f;
        }

        private bool IsBannerActive()
        {
            return (blur != null && blur.activeSelf) ||
                   (b1 != null && b1.activeSelf) ||
                   (b2 != null && b2.activeSelf);
        }

        private CanvasGroup EnsureCanvasGroup()
        {
            if (canvasGroup != null) return canvasGroup;

            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
            {
                canvasGroup = gameObject.AddComponent<CanvasGroup>();
            }

            return canvasGroup;
        }
    }
}
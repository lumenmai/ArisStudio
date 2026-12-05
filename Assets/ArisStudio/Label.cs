using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class Label : MonoBehaviour
    {
        private const float FadeInDuration = 0.6f;
        private const float HoldDuration = 1.8f;
        private const float FadeOutDuration = 0.6f;
        private const float TotalDuration = FadeInDuration + HoldDuration + FadeOutDuration;

        private static readonly Color BaBgColor = new Color(44f / 255f, 65f / 255f, 92f / 255f, 0.78f);
        private static readonly Color BaLineColor = new Color(1f, 1f, 1f, 0.35f);

        public Text labelText;

        private CanvasGroup canvasGroup;
        private bool styleApplied;
        private bool showing;
        private float t;

        private void Awake()
        {
            EnsureCanvasGroup();
            ApplyStyle();
        }

        private void OnDisable()
        {
            showing = false;
            t = 0f;
        }

        private void Update()
        {
            if (!showing) return;

            EnsureCanvasGroup();
            t += Time.deltaTime;

            if (t < FadeInDuration)
            {
                canvasGroup.alpha = Mathf.SmoothStep(0f, 1f, t / FadeInDuration);
                return;
            }

            if (t < FadeInDuration + HoldDuration)
            {
                canvasGroup.alpha = 1f;
                return;
            }

            if (t < TotalDuration)
            {
                var fadeOutElapsed = t - (FadeInDuration + HoldDuration);
                canvasGroup.alpha = Mathf.SmoothStep(1f, 0f, fadeOutElapsed / FadeOutDuration);
                return;
            }

            canvasGroup.alpha = 0f;
            t = 0f;
            showing = false;
            gameObject.SetActive(false);
        }

        public void SetLabelText(string text)
        {
            EnsureCanvasGroup();
            ApplyStyle();

            if (labelText != null)
            {
                labelText.text = ExtractLabelText(text);
            }

            t = 0f;
            canvasGroup.alpha = 0f;
            showing = true;
            gameObject.SetActive(true);
        }

        private void EnsureCanvasGroup()
        {
            if (canvasGroup != null) return;

            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
            {
                canvasGroup = gameObject.AddComponent<CanvasGroup>();
            }
        }

        private void ApplyStyle()
        {
            if (styleApplied) return;

            var rootImage = GetComponent<UnityEngine.UI.Image>();
            if (rootImage != null)
            {
                rootImage.color = BaBgColor;
            }

            var edgeImage = FindChildImage("Edge");
            if (edgeImage != null)
            {
                edgeImage.color = BaBgColor;
            }

            var lineImage = FindChildImage("Line");
            if (lineImage != null)
            {
                lineImage.color = BaLineColor;
            }

            styleApplied = true;
        }

        private UnityEngine.UI.Image FindChildImage(string childName)
        {
            var directChild = transform.Find(childName);
            if (directChild != null)
            {
                var directImage = directChild.GetComponent<UnityEngine.UI.Image>();
                if (directImage != null) return directImage;
            }

            var childImages = GetComponentsInChildren<UnityEngine.UI.Image>(true);
            for (var i = 0; i < childImages.Length; i++)
            {
                var img = childImages[i];
                if (img.transform != transform && img.gameObject.name == childName)
                {
                    return img;
                }
            }

            return null;
        }

        private static string ExtractLabelText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var parts = text.Split('`');
            return parts.Length >= 2 ? parts[1] : text;
        }
    }
}
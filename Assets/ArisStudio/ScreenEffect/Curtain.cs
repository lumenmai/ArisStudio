using System;
using ArisStudio.Core;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class Curtain : MonoBehaviour, ISnappableStageModule
    {
        private UnityEngine.UI.Image curtain;

        private const float ChangeShowTime = 1.0f;
        private const float ChangeHideTime = 1.0f;

        private float showTime;
        private float activeShowDuration = ChangeShowTime;
        private bool showing;

        private float hideTime;
        private float activeHideDuration = ChangeHideTime;
        private bool hiding;

        private float startAlpha;
        private float targetAlpha;

        private static float DeltaTime => VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;

        public bool HasActiveTransition => showing || hiding;

        private void Awake()
        {
            EnsureCurtain();
        }

        private void Start()
        {
            EnsureCurtain();
        }

        private void EnsureCurtain()
        {
            if (curtain == null)
            {
                curtain = GetComponent<UnityEngine.UI.Image>();
            }
        }

        private void SetAlpha(float alpha)
        {
            if (curtain == null) return;
            var c = curtain.color;
            curtain.color = new Color(c.r, c.g, c.b, Mathf.Clamp01(alpha));
        }

        private void ApplyColorRgb(Color targetRgb)
        {
            EnsureCurtain();
            if (curtain == null) return;
            var currentAlpha = curtain.color.a;
            var preserveAlpha = showing || hiding || (currentAlpha > 0.0001f && currentAlpha < 0.9999f);
            curtain.color = new Color(targetRgb.r, targetRgb.g, targetRgb.b, preserveAlpha ? currentAlpha : 1f);
        }

        public void SnapActiveTransitionsToEnd()
        {
            if (!showing && !hiding) return;

            EnsureCurtain();
            var wasHiding = hiding;
            showing = false;
            hiding = false;
            showTime = 0f;
            hideTime = 0f;

            if (curtain != null)
            {
                SetAlpha(targetAlpha);
            }

            gameObject.SetActive(!wasHiding);
        }

        private void Update()
        {
            if (!showing && !hiding) return;

            EnsureCurtain();
            if (curtain == null)
            {
                showing = false;
                hiding = false;
                return;
            }

            if (showing)
            {
                showTime += DeltaTime;
                if (showTime >= activeShowDuration)
                {
                    showTime = 0f;
                    SetAlpha(targetAlpha);
                    showing = false;
                }
                else
                {
                    var t = Mathf.Clamp01(showTime / activeShowDuration);
                    SetAlpha(Mathf.Lerp(startAlpha, targetAlpha, t));
                }
            }
            else if (hiding)
            {
                hideTime += DeltaTime;
                if (hideTime >= activeHideDuration)
                {
                    hideTime = 0f;
                    SetAlpha(targetAlpha);
                    hiding = false;
                    gameObject.SetActive(false);
                }
                else
                {
                    var t = Mathf.Clamp01(hideTime / activeHideDuration);
                    SetAlpha(Mathf.Lerp(startAlpha, targetAlpha, t));
                }
            }
        }

        public void Show(float duration = -1f)
        {
            EnsureCurtain();
            if (curtain == null) return;

            hiding = false;
            hideTime = 0f;
            showTime = 0f;
            activeShowDuration = duration < 0f ? ChangeShowTime : duration;
            targetAlpha = 1f;

            if (activeShowDuration <= 0f)
            {
                SetAlpha(1f);
                showing = false;
                gameObject.SetActive(true);
                return;
            }

            if (!gameObject.activeInHierarchy)
            {
                startAlpha = 0f;
                SetAlpha(0f);
            }
            else
            {
                startAlpha = curtain.color.a;
            }

            showing = true;
            gameObject.SetActive(true);
        }

        public void ShowD()
        {
            EnsureCurtain();
            showing = false;
            hiding = false;
            showTime = 0f;
            hideTime = 0f;
            if (curtain != null && curtain.color.a <= 0.001f)
            {
                SetAlpha(1f);
            }
            gameObject.SetActive(true);
        }

        public void Alpha(float alpha)
        {
            EnsureCurtain();
            if (curtain == null) return;
            SetAlpha(alpha);
        }

        public void Hide(float duration = -1f)
        {
            EnsureCurtain();
            showing = false;
            showTime = 0f;
            hideTime = 0f;
            activeHideDuration = duration < 0f ? ChangeHideTime : duration;
            targetAlpha = 0f;

            if (curtain == null)
            {
                hiding = false;
                gameObject.SetActive(false);
                return;
            }

            if (activeHideDuration <= 0f || !gameObject.activeInHierarchy)
            {
                SetAlpha(0f);
                hiding = false;
                gameObject.SetActive(false);
                return;
            }

            startAlpha = curtain.color.a;
            hiding = true;
        }

        public void HideD()
        {
            showing = false;
            hiding = false;
            showTime = 0f;
            hideTime = 0f;
            gameObject.SetActive(false);
        }

        public void ResetState()
        {
            EnsureCurtain();
            showing = false;
            hiding = false;
            showTime = 0f;
            hideTime = 0f;
            ApplyColorRgb(Color.black);
            SetAlpha(1f);
            gameObject.SetActive(false);
        }

        public void Black()
        {
            ApplyColorRgb(Color.black);
        }

        public void White()
        {
            ApplyColorRgb(Color.white);
        }

        public void Red()
        {
            ApplyColorRgb(Color.red);
        }

        public void SetColor(string color)
        {
            EnsureCurtain();
            if (curtain == null || string.IsNullOrWhiteSpace(color)) return;

            var trimmed = color.Trim();
            if (!ColorUtility.TryParseHtmlString(trimmed, out var parsed)) return;

            var hasExplicitAlpha = trimmed.StartsWith("#", StringComparison.Ordinal) &&
                                   (trimmed.Length == 5 || trimmed.Length == 9);
            if (hasExplicitAlpha)
            {
                curtain.color = parsed;
            }
            else
            {
                ApplyColorRgb(parsed);
            }
        }
    }
}
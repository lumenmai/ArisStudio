using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class Curtain : MonoBehaviour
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

        private void Update()
        {
            if (showing)
            {
                showTime += Time.deltaTime;
                if (showTime >= activeShowDuration)
                {
                    showTime = 0f;
                    curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 1f);
                    showing = false;
                }
                else
                {
                    curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, showTime / activeShowDuration);
                }
            }
            else if (hiding)
            {
                hideTime += Time.deltaTime;
                if (hideTime >= activeHideDuration)
                {
                    hideTime = 0f;
                    curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 0f);
                    hiding = false;
                    gameObject.SetActive(false);
                }
                else
                {
                    curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 1f - (hideTime / activeHideDuration));
                }
            }
        }

        public void Show(float duration = -1f)
        {
            EnsureCurtain();
            hiding = false;
            hideTime = 0f;
            showTime = 0f;
            activeShowDuration = duration < 0f ? ChangeShowTime : duration;

            if (activeShowDuration <= 0f)
            {
                curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 1f);
                showing = false;
                gameObject.SetActive(true);
                return;
            }

            curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 0f);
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
            gameObject.SetActive(true);
        }

        public void Alpha(float alpha)
        {
            EnsureCurtain();
            curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, alpha);
        }

        public void Hide(float duration = -1f)
        {
            EnsureCurtain();
            showing = false;
            showTime = 0f;
            hideTime = 0f;
            activeHideDuration = duration < 0f ? ChangeHideTime : duration;

            if (activeHideDuration <= 0f || !gameObject.activeInHierarchy)
            {
                curtain.color = new Color(curtain.color.r, curtain.color.g, curtain.color.b, 0f);
                hiding = false;
                gameObject.SetActive(false);
                return;
            }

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

        public void Black()
        {
            EnsureCurtain();
            curtain.color = Color.black;
        }

        public void White()
        {
            EnsureCurtain();
            curtain.color = Color.white;
        }

        public void Red()
        {
            EnsureCurtain();
            curtain.color = Color.red;
        }

        public void SetColor(string color)
        {
            EnsureCurtain();
            curtain.color = ColorUtility.TryParseHtmlString(color, out var c) ? c : curtain.color;
        }
    }
}
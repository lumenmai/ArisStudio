using System;
using System.Globalization;
using UnityEngine;

namespace ArisStudio.ScreenEffect
{
    public class ScreenEffectFactory : MonoBehaviour
    {
        public GameObject shot;
        [Header("Curtain")] public Curtain curtain;
        [Header("SpeedLine")] public SpeedLine speedLine;

        [Header("Smoke")] public GameObject smokeFront;
        public GameObject smokeBack;

        [Header("Dust")] public GameObject dust;
        [Header("Snow")] public GameObject snow;
        [Header("rain")] public GameObject rain;


        private bool sl;
        private float slTimer;
        private float slSeconds;

        private void Update()
        {
            if (!sl) return;
            slTimer += Time.deltaTime;

            if (slTimer < slSeconds) return;

            slTimer = 0f;
            if (speedLine != null) speedLine.enabled = false;
            sl = false;
        }

        public void Initialize()
        {
            sl = false;
            slTimer = 0f;
            if (curtain != null) curtain.ResetState();
            if (speedLine != null) speedLine.enabled = false;
            SetWeather("smoke", "hide");
            SetWeather("dust", "hide");
            SetWeather("snow", "hide");
            SetWeather("rain", "hide");
            if (shot != null) shot.SetActive(false);
        }

        private void Awake()
        {
            DisableSceneAudio(smokeFront);
            DisableSceneAudio(smokeBack);
            DisableSceneAudio(dust);
            DisableSceneAudio(snow);
            DisableSceneAudio(rain);
        }

        private static void DisableSceneAudio(GameObject root)
        {
            if (root == null) return;
            foreach (var source in root.GetComponentsInChildren<AudioSource>(true))
            {
                source.playOnAwake = false;
                source.Stop();
                source.clip = null;
                source.enabled = false;
            }
        }

        internal void ResumeVisibleWeather()
        {
            if (smokeFront != null && smokeFront.activeSelf || smokeBack != null && smokeBack.activeSelf)
                SetWeather("smoke", "show");
            if (dust != null && dust.activeSelf) SetWeather("dust", "show");
            if (snow != null && snow.activeSelf) SetWeather("snow", "show");
            if (rain != null && rain.activeSelf) SetWeather("rain", "show");
        }

        private void SetWeather(string effect, string action)
        {
            if (action != "show" && action != "hide") return;
            var show = action == "show";
            GameObject target;
            string clip;
            switch (effect)
            {
                case "smoke":
                    if (smokeBack != null) smokeBack.SetActive(show);
                    target = smokeFront != null ? smokeFront : smokeBack;
                    clip = "UI_FX_BG_SandStorm_L";
                    break;
                case "dust": target = dust; clip = "UI_FX_BG_Dust_L"; break;
                case "snow": target = snow; clip = "UI_FX_BG_Snow_L"; break;
                case "rain": target = rain; clip = "UI_FX_BG_Rain_L"; break;
                default: return;
            }
            if (target != null) target.SetActive(show);
            var sound = GetComponent<Sound.SoundFactory>();
            if (sound == null) return;
            var key = Sound.SoundFactory.WeatherKeyPrefix + effect;
            if (show && target != null) sound.PlayFxAudio(key, clip, true, 1f);
            else sound.StopFxAudio(key);
        }

        public void ScreenEffectCommand(string sec)
        {
            if (string.IsNullOrWhiteSpace(sec)) return;
            var l = sec.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            switch (l[0])
            {
                #region Old ScreenEffect Command

                case "smoke":
                case "dust":
                case "snow":
                case "rain":
                    SetWeather(l[0], l[1]);
                    break;

                case "speedline":
                    if (speedLine == null) break;
                    switch (l[1])
                    {
                        case "show":
                            sl = false;
                            slTimer = 0f;
                            speedLine.enabled = true;
                            break;
                        case "hide":
                            speedLine.enabled = false;
                            sl = false;
                            slTimer = 0f;
                            break;
                        case "s":
                            if (l.Length >= 3 && TryParseFloat(l[2], out var parsedSlSec))
                            {
                                slTimer = 0f;
                                slSeconds = parsedSlSec;
                                speedLine.enabled = true;
                                sl = true;
                            }
                            break;
                    }

                    break;

                #endregion

                case "curtain":
                    if (curtain == null) break;
                    switch (l[1])
                    {
                        case "show":
                            if (l.Length >= 3 && TryParseFloat(l[2], out var showSec))
                            {
                                curtain.Show(showSec);
                            }
                            else
                            {
                                curtain.Show();
                            }
                            break;
                        case "hide":
                            if (l.Length >= 3 && TryParseFloat(l[2], out var hideSec))
                            {
                                curtain.Hide(hideSec);
                            }
                            else
                            {
                                curtain.Hide();
                            }
                            break;
                        case "showD":
                            curtain.ShowD();
                            break;
                        case "hideD":
                            curtain.HideD();
                            break;
                        case "a":
                            if (l.Length >= 3 && TryParseFloat(l[2], out var alpha))
                            {
                                curtain.Alpha(alpha);
                            }
                            break;
                        case "black":
                            curtain.Black();
                            break;
                        case "white":
                            curtain.White();
                            break;
                        case "red":
                            curtain.Red();
                            break;
                        case "color":
                            if (l.Length >= 3)
                            {
                                curtain.SetColor(l[2]);
                            }
                            break;
                    }

                    break;

                case "screen":
                    switch (l[1])
                    {
                        case "shot":
                            if (shot != null)
                            {
                                shot.SetActive(false);
                                shot.SetActive(true);
                            }
                            break;

                        case "smoke":
                        case "dust":
                        case "snow":
                        case "rain":
                            if (l.Length >= 3) SetWeather(l[1], l[2]);
                            break;

                        case "speedline":
                            if (l.Length < 3 || speedLine == null) break;
                            switch (l[2])
                            {
                                case "show":
                                    sl = false;
                                    slTimer = 0f;
                                    speedLine.enabled = true;
                                    break;
                                case "hide":
                                    speedLine.enabled = false;
                                    sl = false;
                                    slTimer = 0f;
                                    break;
                                case "s":
                                    if (l.Length >= 4 && TryParseFloat(l[3], out var screenSlSec))
                                    {
                                        slTimer = 0f;
                                        slSeconds = screenSlSec;
                                        speedLine.enabled = true;
                                        sl = true;
                                    }
                                    break;
                            }

                            break;
                    }

                    break;
            }
        }

        private static bool TryParseFloat(string token, out float value)
        {
            return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}

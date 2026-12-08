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
            if (curtain != null) curtain.HideD();
            if (speedLine != null) speedLine.enabled = false;
            if (smokeFront != null) smokeFront.SetActive(false);
            if (smokeBack != null) smokeBack.SetActive(false);
            if (dust != null) dust.SetActive(false);
            if (snow != null) snow.SetActive(false);
            if (rain != null) rain.SetActive(false);
            if (shot != null) shot.SetActive(false);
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
                    switch (l[1])
                    {
                        case "show":
                            if (smokeBack != null) smokeBack.SetActive(true);
                            if (smokeFront != null) smokeFront.SetActive(true);
                            break;
                        case "hide":
                            if (smokeBack != null) smokeBack.SetActive(false);
                            if (smokeFront != null) smokeFront.SetActive(false);
                            break;
                    }

                    break;

                case "dust":
                    switch (l[1])
                    {
                        case "show":
                            if (dust != null) dust.SetActive(true);
                            break;
                        case "hide":
                            if (dust != null) dust.SetActive(false);
                            break;
                    }

                    break;

                case "snow":
                    switch (l[1])
                    {
                        case "show":
                            if (snow != null) snow.SetActive(true);
                            break;
                        case "hide":
                            if (snow != null) snow.SetActive(false);
                            break;
                    }

                    break;

                case "rain":
                    switch (l[1])
                    {
                        case "show":
                            if (rain != null) rain.SetActive(true);
                            break;
                        case "hide":
                            if (rain != null) rain.SetActive(false);
                            break;
                    }

                    break;

                case "speedline":
                    if (speedLine == null) break;
                    switch (l[1])
                    {
                        case "show":
                            speedLine.enabled = true;
                            break;
                        case "hide":
                            speedLine.enabled = false;
                            sl = false;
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
                            if (l.Length < 3) break;
                            switch (l[2])
                            {
                                case "show":
                                    if (smokeBack != null) smokeBack.SetActive(true);
                                    if (smokeFront != null) smokeFront.SetActive(true);
                                    break;
                                case "hide":
                                    if (smokeBack != null) smokeBack.SetActive(false);
                                    if (smokeFront != null) smokeFront.SetActive(false);
                                    break;
                            }

                            break;

                        case "dust":
                            if (l.Length < 3) break;
                            switch (l[2])
                            {
                                case "show":
                                    if (dust != null) dust.SetActive(true);
                                    break;
                                case "hide":
                                    if (dust != null) dust.SetActive(false);
                                    break;
                            }

                            break;

                        case "snow":
                            if (l.Length < 3) break;
                            switch (l[2])
                            {
                                case "show":
                                    if (snow != null) snow.SetActive(true);
                                    break;
                                case "hide":
                                    if (snow != null) snow.SetActive(false);
                                    break;
                            }

                            break;

                        case "rain":
                            if (l.Length < 3) break;
                            switch (l[2])
                            {
                                case "show":
                                    if (rain != null) rain.SetActive(true);
                                    break;
                                case "hide":
                                    if (rain != null) rain.SetActive(false);
                                    break;
                            }

                            break;

                        case "speedline":
                            if (l.Length < 3 || speedLine == null) break;
                            switch (l[2])
                            {
                                case "show":
                                    speedLine.enabled = true;
                                    break;
                                case "hide":
                                    speedLine.enabled = false;
                                    sl = false;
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
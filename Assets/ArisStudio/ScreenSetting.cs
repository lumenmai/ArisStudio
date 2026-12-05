using System;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class ScreenSetting : MonoBehaviour
    {
        private const string ResolutionIndexPrefKey = "ArisStudio.ResolutionIndex";
        private const string FpsIndexPrefKey = "ArisStudio.FpsIndex";
        private const string FullScreenPrefKey = "ArisStudio.FullScreen";
        private const string VSyncPrefKey = "ArisStudio.VSync";

        public DebugConsole debugConsole;

        public Dropdown resolutionDropdown, fpsDropdown;

        private bool isRestoring;

        private void Start()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(FullScreenPrefKey))
                {
                    Screen.fullScreen = PlayerPrefs.GetInt(FullScreenPrefKey) != 0;
                }

                if (PlayerPrefs.HasKey(ResolutionIndexPrefKey) && resolutionDropdown != null)
                {
                    var resolutionIndex = PlayerPrefs.GetInt(ResolutionIndexPrefKey);
                    if (resolutionIndex >= 0 && resolutionIndex < resolutionDropdown.options.Count)
                    {
                        resolutionDropdown.SetValueWithoutNotify(resolutionIndex);
                        ApplyResolution(resolutionIndex);
                    }
                }

                if (PlayerPrefs.HasKey(FpsIndexPrefKey) && fpsDropdown != null)
                {
                    var fpsIndex = PlayerPrefs.GetInt(FpsIndexPrefKey);
                    if (fpsIndex >= 0 && fpsIndex < fpsDropdown.options.Count)
                    {
                        fpsDropdown.SetValueWithoutNotify(fpsIndex);
                        ApplyFPS(fpsIndex);
                    }
                }

                if (PlayerPrefs.HasKey(VSyncPrefKey))
                {
                    QualitySettings.vSyncCount = PlayerPrefs.GetInt(VSyncPrefKey) != 0 ? 1 : 0;
                }
            }
            finally
            {
                isRestoring = false;
            }
        }

        public void ChangeFullScreen()
        {
            Screen.fullScreen = !Screen.fullScreen;
            if (!isRestoring)
            {
                PlayerPrefs.SetInt(FullScreenPrefKey, Screen.fullScreen ? 1 : 0);
                PlayerPrefs.Save();
            }

            if (debugConsole != null)
            {
                debugConsole.PrintLog($"FullScreen = {Screen.fullScreen}");
            }
        }

        public void ChangeResolution()
        {
            if (resolutionDropdown == null) return;

            var index = resolutionDropdown.value;
            if (index < 0 || index >= resolutionDropdown.options.Count) return;

            ApplyResolution(index);
            if (!isRestoring)
            {
                PlayerPrefs.SetInt(ResolutionIndexPrefKey, index);
                PlayerPrefs.Save();
            }
        }

        public void ChangeFPS()
        {
            if (fpsDropdown == null) return;

            var index = fpsDropdown.value;
            if (index < 0 || index >= fpsDropdown.options.Count) return;

            ApplyFPS(index);
            if (!isRestoring)
            {
                PlayerPrefs.SetInt(FpsIndexPrefKey, index);
                PlayerPrefs.Save();
            }
        }

        public void ChangeVSync()
        {
            QualitySettings.vSyncCount = QualitySettings.vSyncCount == 0 ? 1 : 0;
            if (!isRestoring)
            {
                PlayerPrefs.SetInt(VSyncPrefKey, QualitySettings.vSyncCount != 0 ? 1 : 0);
                PlayerPrefs.Save();
            }

            if (debugConsole != null)
            {
                debugConsole.PrintLog($"VSync = {QualitySettings.vSyncCount != 0}");
            }
        }

        private void ApplyResolution(int index)
        {
            var resolution = resolutionDropdown.options[index].text.Trim();
            var r = resolution.Split('x');
            if (r.Length < 2 || !int.TryParse(r[0], out var width) || !int.TryParse(r[1], out var height))
            {
                return;
            }

            Screen.SetResolution(width, height, Screen.fullScreen);
            if (!isRestoring && debugConsole != null)
            {
                debugConsole.PrintLog($"Resolution = {resolution}");
            }
        }

        private void ApplyFPS(int index)
        {
            var fps = fpsDropdown.options[index].text.Trim();
            if (fps == "Unlimited")
            {
                Application.targetFrameRate = -1;
            }
            else if (int.TryParse(fps, out var targetFps))
            {
                Application.targetFrameRate = targetFps;
            }
            else
            {
                return;
            }

            if (!isRestoring && debugConsole != null)
            {
                debugConsole.PrintLog($"FPS = {fps}");
            }
        }
    }
}
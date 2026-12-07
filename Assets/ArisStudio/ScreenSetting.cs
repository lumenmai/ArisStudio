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
        private const float CursorHideDelaySeconds = 3.0f;
        private const float MouseMoveSqrThreshold = 4f;
        private const float ScrollThreshold = 0.01f;

        public static Func<bool> KeepCursorVisiblePredicate;

        public DebugConsole debugConsole;

        public Dropdown resolutionDropdown, fpsDropdown;

        private bool isRestoring;
        private CursorAutoHideDriver cursorDriver;

        private void Awake()
        {
            EnsureCursorDriver();
        }

        private void Start()
        {
            isRestoring = true;
            try
            {
                var cliFullscreen = HasCommandLineArg("-screen-fullscreen");
                var cliResolution = HasCommandLineArg("-screen-width") || HasCommandLineArg("-screen-height");

                var targetFullscreen = Screen.fullScreen;
                var shouldApplyNativeFullscreen = false;

                if (!cliFullscreen && PlayerPrefs.HasKey(FullScreenPrefKey))
                {
                    targetFullscreen = PlayerPrefs.GetInt(FullScreenPrefKey) != 0;
                    if (targetFullscreen)
                    {
                        shouldApplyNativeFullscreen = true;
                    }
                    else
                    {
                        Screen.fullScreen = false;
                    }
                }
                else if (cliFullscreen && !cliResolution &&
                         TryGetCommandLineArgValue("-screen-fullscreen", out var cliFsValue) &&
                         (cliFsValue == "1" || cliFsValue.Equals("true", StringComparison.OrdinalIgnoreCase)))
                {
                    targetFullscreen = true;
                    shouldApplyNativeFullscreen = true;
                }

                if (!cliResolution && PlayerPrefs.HasKey(ResolutionIndexPrefKey) && resolutionDropdown != null)
                {
                    var resolutionIndex = PlayerPrefs.GetInt(ResolutionIndexPrefKey);
                    if (resolutionIndex >= 0 && resolutionIndex < resolutionDropdown.options.Count)
                    {
                        resolutionDropdown.SetValueWithoutNotify(resolutionIndex);
                        if (!targetFullscreen)
                        {
                            ApplyResolution(resolutionIndex);
                        }
                    }
                }

                if (shouldApplyNativeFullscreen)
                {
                    ApplyNativeBorderlessFullscreen();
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

        private void OnDisable()
        {
            if (cursorDriver != null)
            {
                cursorDriver.ResetIdle();
            }

            Cursor.visible = true;
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                if (cursorDriver != null)
                {
                    cursorDriver.ResetIdle();
                }

                Cursor.visible = true;
            }
        }

        private void OnDestroy()
        {
            Cursor.visible = true;
            if (cursorDriver != null)
            {
                Destroy(cursorDriver.gameObject);
                cursorDriver = null;
            }
        }

        private void EnsureCursorDriver()
        {
            if (cursorDriver != null) return;

            // Keep cursor auto-hide running even while SettingArea/SettingRun is closed during gameplay.
            var driverGo = new GameObject("CursorAutoHideDriver");
            cursorDriver = driverGo.AddComponent<CursorAutoHideDriver>();
            cursorDriver.Bind(this);
        }

        private static bool HasCommandLineArg(string flag)
        {
            if (string.IsNullOrEmpty(flag)) return false;
            var args = Environment.GetCommandLineArgs();
            if (args == null) return false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetCommandLineArgValue(string flag, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(flag)) return false;
            var args = Environment.GetCommandLineArgs();
            if (args == null) return false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        value = args[i + 1];
                        return true;
                    }

                    return false;
                }

                if (arg.StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
                {
                    value = arg.Substring(flag.Length + 1);
                    return true;
                }
            }

            return false;
        }

        private static void ApplyNativeBorderlessFullscreen()
        {
            var width = Display.main.systemWidth > 0 ? Display.main.systemWidth : Screen.currentResolution.width;
            var height = Display.main.systemHeight > 0 ? Display.main.systemHeight : Screen.currentResolution.height;
            if (width <= 0 || height <= 0)
            {
                Screen.fullScreenMode = FullScreenMode.FullScreenWindow;
                Screen.fullScreen = true;
                return;
            }

            Screen.SetResolution(width, height, FullScreenMode.FullScreenWindow);
        }

        public void ChangeFullScreen()
        {
            var nextFullScreen = !Screen.fullScreen;
            if (nextFullScreen)
            {
                ApplyNativeBorderlessFullscreen();
            }
            else
            {
                if (!TryGetSelectedResolution(out var width, out var height))
                {
                    width = 1280;
                    height = 720;
                }

                Screen.SetResolution(width, height, FullScreenMode.Windowed);
            }

            if (!isRestoring)
            {
                PlayerPrefs.SetInt(FullScreenPrefKey, nextFullScreen ? 1 : 0);
                PlayerPrefs.Save();
            }

            if (debugConsole != null)
            {
                debugConsole.PrintLog($"FullScreen = {nextFullScreen}");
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

        private bool TryGetResolutionOption(int index, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (resolutionDropdown == null || index < 0 || index >= resolutionDropdown.options.Count)
            {
                return false;
            }

            var resolution = resolutionDropdown.options[index].text.Trim();
            var r = resolution.Split('x');
            return r.Length >= 2 && int.TryParse(r[0], out width) && int.TryParse(r[1], out height);
        }

        private bool TryGetSelectedResolution(out int width, out int height)
        {
            if (resolutionDropdown == null)
            {
                width = 0;
                height = 0;
                return false;
            }

            return TryGetResolutionOption(resolutionDropdown.value, out width, out height);
        }

        private void ApplyResolution(int index)
        {
            if (!TryGetResolutionOption(index, out var width, out var height))
            {
                return;
            }

            if (Screen.fullScreen)
            {
                ApplyNativeBorderlessFullscreen();
            }
            else
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
            }

            if (!isRestoring && debugConsole != null)
            {
                debugConsole.PrintLog($"Resolution = {width}x{height}");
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

        private sealed class CursorAutoHideDriver : MonoBehaviour
        {
            private ScreenSetting owner;
            private Vector3 lastMousePos;
            private float idleTimer;

            public void Bind(ScreenSetting screenSetting)
            {
                owner = screenSetting;
                lastMousePos = Input.mousePosition;
                idleTimer = 0f;
            }

            public void ResetIdle()
            {
                idleTimer = 0f;
                lastMousePos = Input.mousePosition;
                if (!Cursor.visible)
                {
                    Cursor.visible = true;
                }
            }

            private void Update()
            {
                if (owner == null)
                {
                    Destroy(gameObject);
                    return;
                }

                var keepVisible = !Screen.fullScreen ||
                                  owner.isActiveAndEnabled ||
                                  (KeepCursorVisiblePredicate != null && KeepCursorVisiblePredicate());
                if (VideoExportController.IsActive)
                {
                    if (Cursor.visible) Cursor.visible = false;
                    return;
                }
                if (keepVisible)
                {
                    ResetIdle();
                    return;
                }

                var currentMousePos = Input.mousePosition;
                var hasPointerActivity = (currentMousePos - lastMousePos).sqrMagnitude > MouseMoveSqrThreshold ||
                                         Input.GetMouseButtonDown(0) ||
                                         Input.GetMouseButtonDown(1) ||
                                         Mathf.Abs(Input.mouseScrollDelta.y) > ScrollThreshold;
                if (hasPointerActivity)
                {
                    lastMousePos = currentMousePos;
                    idleTimer = 0f;
                    if (!Cursor.visible)
                    {
                        Cursor.visible = true;
                    }
                    return;
                }

                idleTimer += Time.unscaledDeltaTime;
                if (idleTimer >= CursorHideDelaySeconds && Cursor.visible)
                {
                    Cursor.visible = false;
                }
            }

            private void OnDisable()
            {
                idleTimer = 0f;
                Cursor.visible = true;
            }

            private void OnApplicationFocus(bool hasFocus)
            {
                if (!hasFocus)
                {
                    idleTimer = 0f;
                    Cursor.visible = true;
                }
                else
                {
                    lastMousePos = Input.mousePosition;
                }
            }
        }
    }
}
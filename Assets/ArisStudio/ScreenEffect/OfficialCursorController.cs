using System;
using System.IO;
using ArisStudio.Core;
using UnityEngine;

namespace ArisStudio
{
    // ScreenSetting owns visibility. This component only changes the native cursor shape.
    internal sealed class OfficialCursorController : MonoBehaviour
    {
        private const float ControllerClickScale = 0.8f;
        private static readonly byte[] PngHeader = { 137, 80, 78, 71, 13, 10, 26, 10 };
        private static readonly byte[] PngEnd = { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 };
        private string root;
        private Texture2D mouse;
        private Texture2D controller;
        private Texture2D controllerDown;
        private bool usingController;
        private bool receivedMouseMovement;
        private Texture2D applied;

        internal void SetDataPath(string dataRoot)
        {
            if (root == dataRoot) return;
            root = dataRoot;
            if (!isActiveAndEnabled) return;

            ReleaseCursors();
            mouse = LoadCursor("PCIcon_MousePoint");
            Apply(CurrentCursor());
        }

        private void OnEnable()
        {
            mouse = LoadCursor("PCIcon_MousePoint");
            usingController = false;
            receivedMouseMovement = false;
            Apply(mouse);
        }

        private void Update()
        {
            if (VideoExportController.IsActive || !Application.isFocused) return;

            // The player uses Unity's legacy input manager. Submit is joystick button 0.
            bool controllerButtonDown = false;
            if (Input.anyKeyDown)
            {
                for (var button = KeyCode.JoystickButton0; button <= KeyCode.JoystickButton19; button++)
                {
                    if (!Input.GetKeyDown(button)) continue;
                    controllerButtonDown = true;
                    break;
                }
            }

            if (controllerButtonDown)
            {
                if (!usingController && string.IsNullOrEmpty(Input.inputString))
                    usingController = true;
            }
            else if (usingController && (!string.IsNullOrEmpty(Input.inputString) || MouseMoved()))
                usingController = false;

            var next = CurrentCursor();
            if (next != applied) Apply(next);
        }

        private Texture2D CurrentCursor()
        {
            var next = mouse;
            if (usingController)
            {
                if (controller == null) controller = LoadCursor("PCIcon_ControllerPoint");
                next = controller;
                if (controller != null && (Input.GetKey(KeyCode.JoystickButton0) || Input.GetMouseButton(0)))
                {
                    if (controllerDown == null) controllerDown = CreateScaledTexture(controller, ControllerClickScale);
                    next = controllerDown;
                }
            }
            return next;
        }

        private bool MouseMoved()
        {
            if (Mathf.Abs(Input.GetAxis("Mouse X")) <= 0.01f && Mathf.Abs(Input.GetAxis("Mouse Y")) <= 0.01f)
                return false;
            // InputWrapper.IsMovedKeyboardMouse discards the first nonzero motion sample.
            if (receivedMouseMovement) return true;
            receivedMouseMovement = true;
            return false;
        }

        private void Apply(Texture2D texture)
        {
            bool centered = usingController && texture != null;
            var hotspot = centered ? new Vector2(texture.width * 0.5f, texture.height * 0.5f) : Vector2.zero;
            Cursor.SetCursor(texture, hotspot, centered ? CursorMode.ForceSoftware : CursorMode.Auto);
            applied = texture;
        }

        private Texture2D LoadCursor(string name)
        {
            // Only local Extra/Effect and Data/Effect override the bundled cursors.
            var localRoot = SafePathResolver.StripFileUriPrefix(root);
            if (!SafePathResolver.IsHttpRoot(root) && Path.IsPathRooted(localRoot))
            {
                var effectDir = Path.Combine(localRoot, "Effect");
                foreach (var location in SafePathResolver.MediaLocations(name + ".png", effectDir))
                {
                    if (!SafePathResolver.TryResolveUnderRoot(location.root, location.name, out var path) ||
                        !File.Exists(path)) continue;
                    try
                    {
                        var cursor = DecodeCursor(name, File.ReadAllBytes(path));
                        if (cursor == null) continue;
                        var source = location.root == effectDir ? "Data" : "Extra";
                        Debug.Log($"[Cursor] Loaded {source}/Effect/{location.name}");
                        return cursor;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // An unreadable override should not prevent the next fallback.
                    }
                }
            }

            var png = Resources.Load<TextAsset>(name);
            return png != null ? DecodeCursor(name, png.bytes) : null;
        }

        private static Texture2D DecodeCursor(string name, byte[] bytes)
        {
            if (bytes.Length < 45 || !bytes.AsSpan().StartsWith(PngHeader) ||
                !bytes.AsSpan().EndsWith(PngEnd)) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (texture.LoadImage(bytes))
                {
                    texture.name = name;
                    texture.wrapMode = TextureWrapMode.Clamp;
                    return texture;
                }
            }
            catch (UnityException) { /* Invalid override, try the next source. */ }
            Destroy(texture);
            return null;
        }

        private static Texture2D CreateScaledTexture(Texture2D source, float scale)
        {
            int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
            var result = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            for (int y = 0; y < height; y++)
            {
                int sy = Mathf.Min(source.height - 1, Mathf.FloorToInt(y / scale));
                for (int x = 0; x < width; x++)
                {
                    int sx = Mathf.Min(source.width - 1, Mathf.FloorToInt(x / scale));
                    result.SetPixel(x, y, source.GetPixel(sx, sy));
                }
            }
            result.Apply(false, false);
            return result;
        }

        private void OnDisable()
        {
            ReleaseCursors();
        }

        private void ReleaseCursors()
        {
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            applied = null;
            Destroy(controllerDown);
            Destroy(controller);
            Destroy(mouse);
            controllerDown = controller = mouse = null;
        }
    }
}

using UnityEngine;

namespace ArisStudio
{
    // ScreenSetting owns visibility. This component only changes the native cursor shape.
    internal sealed class OfficialCursorController : MonoBehaviour
    {
        private const float ControllerClickScale = 0.8f;
        private Texture2D mouse;
        private Texture2D controller;
        private Texture2D controllerDown;
        private bool usingController;
        private bool receivedMouseMovement;
        private Texture2D applied;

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
            if (next != applied) Apply(next);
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

        private static Texture2D LoadCursor(string name)
        {
            var png = Resources.Load<TextAsset>(name);
            if (png == null) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!texture.LoadImage(png.bytes))
            {
                Destroy(texture);
                return null;
            }
            texture.name = name;
            texture.wrapMode = TextureWrapMode.Clamp;
            return texture;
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
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            applied = null;
            Destroy(controllerDown);
            Destroy(controller);
            Destroy(mouse);
            controllerDown = controller = mouse = null;
        }
    }
}

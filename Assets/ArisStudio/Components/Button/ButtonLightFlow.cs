using UnityEngine;

namespace ArisStudio.Components.Button
{
    public class ButtonLightFlow : MonoBehaviour
    {
        private static readonly int StartAnglePropertyId = Shader.PropertyToID("_StartAngle");

        private UnityEngine.UI.Image image;
        private Material sourceMaterial;
        private Material runtimeMaterial;
        private bool hasStartAngleProperty;
        public float angle;

        private void Awake()
        {
            EnsureRuntimeMaterial();
        }

        private void OnEnable()
        {
            EnsureRuntimeMaterial();
        }

        private void Update()
        {
            if (image == null)
            {
                return;
            }

            if (runtimeMaterial == null)
            {
                EnsureRuntimeMaterial();
                if (runtimeMaterial == null)
                {
                    return;
                }
            }

            if (!hasStartAngleProperty)
            {
                return;
            }

            var dt = VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;
            angle += dt * 100f;
            if (angle >= 360f)
            {
                angle %= 360f;
            }

            runtimeMaterial.SetFloat(StartAnglePropertyId, angle);
        }

        private void OnDestroy()
        {
            if (runtimeMaterial != null)
            {
                if (image != null && image.material == runtimeMaterial)
                {
                    image.material = sourceMaterial;
                }

                if (Application.isPlaying)
                {
                    Destroy(runtimeMaterial);
                }
                else
                {
                    DestroyImmediate(runtimeMaterial);
                }

                runtimeMaterial = null;
            }

            sourceMaterial = null;
            hasStartAngleProperty = false;
        }

        private void EnsureRuntimeMaterial()
        {
            if (image == null)
            {
                image = GetComponent<UnityEngine.UI.Image>();
            }

            if (image == null)
            {
                return;
            }

            if (runtimeMaterial != null)
            {
                if (image.material != runtimeMaterial)
                {
                    image.material = runtimeMaterial;
                }
                return;
            }

            var sharedMat = image.material;
            if (sharedMat == null || sharedMat == image.defaultMaterial)
            {
                return;
            }

            sourceMaterial = sharedMat;
            runtimeMaterial = new Material(sharedMat)
            {
                name = $"{sharedMat.name} (Runtime)",
                hideFlags = HideFlags.HideAndDontSave
            };
            hasStartAngleProperty = runtimeMaterial.HasProperty(StartAnglePropertyId);
            image.material = runtimeMaterial;
        }
    }
}

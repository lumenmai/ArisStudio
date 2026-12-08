using UnityEngine;


namespace ArisStudio.ScreenEffect
{
    [ExecuteAlways]
    public class SpeedLine : MonoBehaviour
    {
        public Material material;

        private void OnEnable()
        {
            if (Application.isPlaying)
            {
                UiCameraSeparation.EnsureInitialized();
            }
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (material == null)
            {
                Graphics.Blit(source, destination);
                return;
            }
            Graphics.Blit(source, destination, material);
        }
    }
}
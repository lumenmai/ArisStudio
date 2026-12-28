using ArisStudio.Core;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    // Render just the button in linear HDR. Scene colours, other overlays and export
    // timing must not depend on a screen-wide post effect or a second camera.
    [RequireComponent(typeof(CanvasRenderer))]
    public class AutoButtonFlowGraphic : RawImage
    {
        internal const float MeshHalfWidth = 0.93461f;
        internal const float MeshHalfHeight = 0.381543f;
        private const float ParticleSize = 140f;
        private const float Stretch = 1.11f;
        private const float Extent = 480f;
        private const int MaxLevels = 8;
        private readonly RenderTexture[] levels = new RenderTexture[MaxLevels];
        private Material fx, face, glow;
        private RawImage halo;
        private UnityEngine.UI.Image decoration;
        private RenderTexture emission, bloom;
        private Texture ribbon, card;

        internal void Initialize(Text label, UnityEngine.UI.Image pattern)
        {
            raycastTarget = false;
            decoration = pattern;
            var composite = Resources.Load<Shader>("ArisStudioAutoFlow");
            var filter = Resources.Load<Shader>("AutoButtonBloom");
            if (!composite || !filter || !composite.isSupported || !filter.isSupported)
            {
                Debug.LogWarning("AUTO effects unavailable, keeping the active button.");
                enabled = false;
                return;
            }
            fx = new Material(filter) { hideFlags = HideFlags.DontSave };
            face = new Material(composite) { hideFlags = HideFlags.DontSave };
            glow = new Material(composite) { hideFlags = HideFlags.DontSave };
            material = face;
            // Keep the actual font above the bright card. Only scattered light crosses the letters.
            label.transform.SetAsLastSibling();
            var child = new GameObject("AutoBloom", typeof(RectTransform), typeof(RawImage));
            child.layer = gameObject.layer;
            halo = child.GetComponent<RawImage>();
            halo.rectTransform.SetParent(transform.parent, false);
            halo.rectTransform.anchoredPosition = rectTransform.anchoredPosition;
            halo.raycastTarget = false;
            glow.SetFloat("_Halo", 1f);
            glow.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcColor);
            halo.material = glow;
            ReleaseTargets();
        }

        internal void SetTextures(Texture line, Texture wipe)
        {
            ribbon = line;
            card = wipe;
            if (ribbon) ribbon.wrapMode = TextureWrapMode.Repeat;
            if (card) card.wrapMode = TextureWrapMode.Clamp;
        }

        private static RenderTexture Target(int w, int h, int samples = 1)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear, samples);
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        private void ReleaseTargets()
        {
            texture = Texture2D.blackTexture;
            if (halo) halo.texture = Texture2D.blackTexture;
            if (emission) RenderTexture.ReleaseTemporary(emission);
            if (bloom) RenderTexture.ReleaseTemporary(bloom);
            emission = bloom = null;
        }

        private void Resize()
        {
            // Padding for the outer bloom. Align the local render target to whole pixels.
            float fit = Mathf.Min(Screen.width / 2960f, Screen.height / 1440f);
            int width = Mathf.Clamp(Mathf.RoundToInt(Extent * fit / 8f) * 8, 160, 768);
            if (emission && emission.width == width && emission.IsCreated() && bloom.IsCreated()) return;
            ReleaseTargets();
            rectTransform.sizeDelta = halo.rectTransform.sizeDelta = new Vector2(Extent, Extent * .5f);
            texture = emission = Target(width, width / 2, 4);
            halo.texture = bloom = Target(width / 2, width / 4);
        }

        private void Draw(ScenarioUiDataLibrary.MeshData mesh, Texture source, int pass)
        {
            fx.mainTexture = source;
            if (!fx.SetPass(pass)) return;
            GL.Begin(GL.TRIANGLES);
            foreach (int i in mesh.tris)
            {
                GL.TexCoord2(mesh.uvX[i], mesh.uvY[i]);
                // Both particle transforms rotate 180 degrees around Y.
                GL.Vertex3(.5f - mesh.posX[i] * ParticleSize * Stretch / Extent,
                    .5f + mesh.posY[i] * ParticleSize * 2 / Extent, 0f);
            }
            GL.End();
        }

        internal void Render(float elapsed)
        {
            if (!isActiveAndEnabled || !fx || !card || !ribbon || !halo) return;
            ScenarioUiDataLibrary.RetryIfNeeded();
            Resize();
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = emission;
                GL.Clear(false, true, Color.clear);
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    fx.SetFloat("_Scroll", Mathf.Repeat(elapsed * .4f, 1f));
                    Draw(ScenarioUiDataLibrary.BorderMesh, ribbon, 0);
                    if (elapsed < .5f)
                    {
                        float t = elapsed / .5f;
                        fx.SetFloat("_Fade", 1f - t);
                        fx.SetFloat("_Wipe", ScenarioUiDataLibrary.AutoCardWipeCurve.Evaluate(t));
                        fx.SetTexture("_Pattern", decoration && decoration.sprite ? decoration.sprite.texture : Texture2D.blackTexture);
                        fx.SetFloat("_HasPattern", decoration && decoration.sprite ? 1f : 0f);
                        Draw(ScenarioUiDataLibrary.CardMesh, card, 1);
                    }
                }
                finally { GL.PopMatrix(); }
                Scatter();
            }
            finally { RenderTexture.active = previous; }
        }

        private void Scatter()
        {
            // MXFinalBloom: threshold 1, soft knee 0, diffusion 7, intensity 1.7.
            float n = Mathf.Log(emission.width * (2960f / Extent) * .5f, 2f) + 7f - 10f;
            int count = Mathf.Clamp(Mathf.FloorToInt(n), 2, MaxLevels);
            float radius = (.5f + Mathf.Repeat(n, 1f)) * .5f;
            fx.SetFloat("_Radius", radius);
            glow.SetFloat("_Radius", radius);
            RenderTexture low = null;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    levels[i] = Target(emission.width >> (i + 1), Mathf.Max(1, emission.height >> (i + 1)));
                    Graphics.Blit(i == 0 ? emission : levels[i - 1], levels[i], fx, i == 0 ? 2 : 3);
                }
                low = levels[count - 1];
                levels[count - 1] = null;
                for (int i = count - 2; i >= 0; i--)
                {
                    fx.SetTexture("_High", levels[i]);
                    var next = i == 0 ? bloom : Target(levels[i].width, levels[i].height);
                    try { Graphics.Blit(low, next, fx, 4); }
                    catch
                    {
                        if (next != bloom) RenderTexture.ReleaseTemporary(next);
                        throw;
                    }
                    RenderTexture.ReleaseTemporary(low);
                    low = next;
                }
            }
            finally
            {
                if (low && low != bloom) RenderTexture.ReleaseTemporary(low);
                for (int i = 0; i < count; i++)
                {
                    if (levels[i]) RenderTexture.ReleaseTemporary(levels[i]);
                    levels[i] = null;
                }
            }
        }

        protected override void OnDisable()
        {
            ReleaseTargets();
            base.OnDisable();
        }

        protected override void OnDestroy()
        {
            if (fx) Destroy(fx);
            if (face) Destroy(face);
            if (glow) Destroy(glow);
            if (halo) Destroy(halo.gameObject);
            base.OnDestroy();
        }
    }
}

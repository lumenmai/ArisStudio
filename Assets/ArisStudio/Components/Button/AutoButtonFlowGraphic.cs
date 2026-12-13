using ArisStudio.Core;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    /// <summary>Renders the AUTO card and border using the active scenario UI meshes.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    [AddComponentMenu("ArisStudio/Auto Button Flow Graphic")]
    public class AutoButtonFlowGraphic : MaskableGraphic
    {
        public const string ShaderResourceName = "ArisStudioAutoFlow";
        public const string ShaderName = "ArisStudio/UI/AutoFlow";

        public enum FlowMesh
        {
            CardFace = 0,
            BorderRibbon = 1
        }

        // Exact AABB of both official meshes (x -0.9346..0.9346, y -0.38154..0.38154).
        internal const float MeshHalfWidth = 0.93461f;
        internal const float MeshHalfHeight = 0.381543f;

        [SerializeField] private FlowMesh flowMesh = FlowMesh.BorderRibbon;
        [SerializeField] private Texture flowTexture;
        [SerializeField] private float hdrScale = 1f;
        [SerializeField] private bool useAlphaChannelAsMask;
        [SerializeField] private bool forceWhiteRgb;
        [SerializeField] private bool flipVerticalUv;
        [SerializeField] private Vector2 uvTiling = Vector2.one;

        private Material flowMaterial;

        public override Texture mainTexture => flowTexture != null ? flowTexture : s_WhiteTexture;

        public FlowMesh MeshKind
        {
            get => flowMesh;
            set
            {
                if (flowMesh == value) return;
                flowMesh = value;
                SetVerticesDirty();
            }
        }

        /// <summary>
        /// Applies the official material parameters. The retail client renders into an HDR/bloom
        /// buffer (official _Color.rgb = 11.98431 for "line", 5.99 for "fx_card"); _Multiply stays at
        /// the official 1.0 so the blend alpha stays equal to the texture mask, and
        /// <paramref name="hdrScaleValue"/> is the LDR-calibrated equivalent of that HDR gain, so the
        /// golden core plus warm halo stays crisp and luminous without blowing out to flat white.
        /// </summary>
        public void Configure(
            FlowMesh mesh,
            Texture texture,
            Color tint,
            float hdrScaleValue,
            bool useAlphaAsMask,
            bool forceWhite,
            bool flipV,
            bool repeatTexture)
        {
            flowMesh = mesh;
            flowTexture = PrepareTexture(texture, repeatTexture);
            hdrScale = Mathf.Max(0f, hdrScaleValue);
            useAlphaChannelAsMask = useAlphaAsMask;
            forceWhiteRgb = forceWhite;
            flipVerticalUv = flipV;
            color = tint;
            raycastTarget = false;

            PushMaterialProperties();
            SetMaterialDirty();
            SetVerticesDirty();
        }

        public void SetUvOffset(Vector2 offset)
        {
            if (flowMaterial == null)
            {
                PushMaterialProperties();
            }

            if (flowMaterial != null)
            {
                flowMaterial.SetVector("_UvOffset", new Vector4(offset.x, offset.y, 0f, 0f));
            }
        }

        // Imported effect textures are not readable, so they cannot be Instantiate()d (that raises
        // "No texture data available. Please mark the texture readable or don't instantiate it.").
        // Each official effect texture is only ever sampled with one wrap mode, so setting it on the
        // shared runtime texture is both correct and allocation-free.
        private static Texture PrepareTexture(Texture source, bool repeat)
        {
            if (source == null) return null;

            var wanted = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            if (source.wrapMode != wanted)
            {
                source.wrapMode = wanted;
            }

            return source;
        }

        private void PushMaterialProperties()
        {
            if (flowMaterial == null)
            {
                var shader = Resources.Load<Shader>(ShaderResourceName) ?? Shader.Find(ShaderName);
                if (shader == null)
                {
                    Debug.LogWarning($"[AutoButtonFlowGraphic] Shader '{ShaderName}' not found.");
                    return;
                }

                flowMaterial = new Material(shader)
                {
                    name = "AutoButtonFlowGraphic",
                    hideFlags = HideFlags.DontSave
                };
                flowMaterial.SetVector("_UvOffset", Vector4.zero);
                material = flowMaterial;
            }

            flowMaterial.SetColor("_Color", new Color(hdrScale, hdrScale, hdrScale, 1f));
            // Official _Multiply stays 1.0: it scales rgb and alpha together, so raising it in LDR
            // would saturate alpha and carve a dark hole where the streak is only half bright.
            flowMaterial.SetFloat("_Multiply", 1f);
            flowMaterial.SetFloat("_RGBRGBA", useAlphaChannelAsMask ? 1f : 0f);
            flowMaterial.SetFloat("_Main_Texture_No", forceWhiteRgb ? 1f : 0f);
            flowMaterial.SetFloat("_BorderRibbon", flowMesh == FlowMesh.BorderRibbon ? 1f : 0f);
            flowMaterial.SetTexture("_MainTex", mainTexture);
            flowMaterial.SetTextureScale("_MainTex", Vector2.one);
            flowMaterial.SetTextureOffset("_MainTex", Vector2.zero);
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            ScenarioUiDataLibrary.OnReloaded += SetVerticesDirty;
        }

        protected override void OnDisable()
        {
            ScenarioUiDataLibrary.OnReloaded -= SetVerticesDirty;
            base.OnDisable();
        }

        // A stationary ribbon may never rebuild on its own after a late asset install.
        private void Update() => ScenarioUiDataLibrary.RetryIfNeeded();

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();

            var mesh = flowMesh == FlowMesh.CardFace
                ? ScenarioUiDataLibrary.CardMesh
                : ScenarioUiDataLibrary.BorderMesh;
            var posX = mesh.posX;
            var posY = mesh.posY;
            var uvX = mesh.uvX;
            var uvY = mesh.uvY;
            var tris = mesh.tris;

            var rect = GetPixelAdjustedRect();
            var vertexColor = color;

            for (var i = 0; i < tris.Length; i++)
            {
                var v = tris[i];

                // The official nodes carry localEulerAngles = (0, 180, 0), which mirrors the
                // mesh on X so the -10 deg ribbon slant lines up with the button's +10 deg skew.
                var normalizedX = (-posX[v] + MeshHalfWidth) / (MeshHalfWidth * 2f);
                var normalizedY = (posY[v] + MeshHalfHeight) / (MeshHalfHeight * 2f);

                var position = new Vector3(rect.xMin + rect.width * normalizedX,
                    rect.yMin + rect.height * normalizedY, 0f);

                // Official fx_card material uses scale (1, -1), offset (0, 1).
                var resolvedUvY = flipVerticalUv ? 1f - uvY[v] : uvY[v];
                var uv = new Vector2(uvX[v] * uvTiling.x, resolvedUvY * uvTiling.y);
                if (flowMesh == FlowMesh.BorderRibbon)
                {
                    // Each consecutive pair spans the original ribbon. Extend along its
                    // cross-section so the same moving highlight can bloom off the edge.
                    var other = v ^ 1;
                    // The inner arc's radius is smaller than the outer halo width.
                    // Extending it as far as the outer arc inverts its corner triangles.
                    float extraHalfWidths = uvY[v] < 0.5f ? 3.5f : 0.3f;
                    position.x += (posX[other] - posX[v]) * rect.width / (2f * MeshHalfWidth) * extraHalfWidths;
                    position.y += (posY[v] - posY[other]) * rect.height / (2f * MeshHalfHeight) * extraHalfWidths;
                    uv.y += (uvY[v] - uvY[other]) * extraHalfWidths;
                }

                vh.AddVert(position, vertexColor, uv);
            }

            for (var i = 0; i + 2 < tris.Length; i += 3)
            {
                vh.AddTriangle(i, i + 1, i + 2);
            }
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            uvTiling = new Vector2(Mathf.Max(0.001f, uvTiling.x), Mathf.Max(0.001f, uvTiling.y));
            PushMaterialProperties();
        }
#endif

        protected override void OnDestroy()
        {
            base.OnDestroy();

            if (flowMaterial != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(flowMaterial);
                }
                else
                {
                    DestroyImmediate(flowMaterial);
                }

                flowMaterial = null;
            }
        }
    }
}

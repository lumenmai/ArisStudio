using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    [DisallowMultipleComponent]
    public sealed class TextTrackingEffect : BaseMeshEffect, ILayoutElement
    {
        private float spacing;
        internal bool ExcludeLineBreakQuads { get; set; }
        private Text Text => (Text)graphic;

        public static void Apply(Text text, float spacing)
        {
            var effect = text.GetComponent<TextTrackingEffect>() ?? text.gameObject.AddComponent<TextTrackingEffect>();
            effect.spacing = spacing;
            text.SetAllDirty();
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || mesh.currentVertCount == 0) return;

            var lines = Text.cachedTextGenerator.lines;
            var glyphCount = mesh.currentVertCount / 4;
            var alignment = ((int)Text.alignment % 3) * 0.5f;
            var vertex = default(UIVertex);
            for (var line = 0; line < lines.Count; line++)
            {
                // Place overflows horizontally: each line break takes a character
                // index in TextGenerator, but no quad in Legacy Text's mesh.
                var omitted = ExcludeLineBreakQuads ? line : 0;
                var start = lines[line].startCharIdx - omitted;
                var end = line + 1 < lines.Count
                    ? Mathf.Min(glyphCount, lines[line + 1].startCharIdx - omitted - (ExcludeLineBreakQuads ? 1 : 0))
                    : glyphCount;
                var anchor = alignment * Mathf.Max(0, end - start - 1);
                for (var glyph = start; glyph < end; glyph++)
                {
                    var offset = (glyph - start - anchor) * spacing;
                    for (var i = glyph * 4; i < glyph * 4 + 4; i++)
                    {
                        mesh.PopulateUIVertex(ref vertex, i);
                        vertex.position.x += offset;
                        mesh.SetUIVertex(vertex, i);
                    }
                }
            }
        }

        public float preferredWidth { get; private set; } = -1f;
        public float minWidth => -1f;
        public float flexibleWidth => -1f;
        public float minHeight => -1f;
        public float preferredHeight => -1f;
        public float flexibleHeight => -1f;
        public int layoutPriority => 1;
        public void CalculateLayoutInputVertical() { }

        public void CalculateLayoutInputHorizontal()
        {
            var text = Text;
            var generator = text.cachedTextGeneratorForLayout;
            var settings = text.GetGenerationSettings(Vector2.zero);
            var width = generator.GetPreferredWidth(text.text, settings) / text.pixelsPerUnit;
            if (generator.lineCount <= 1)
            {
                preferredWidth = Mathf.Max(0f, width + Mathf.Max(0, generator.characterCountVisible - 1) * spacing);
                return;
            }

            preferredWidth = 0f;
            var chars = generator.characters;
            for (var line = 0; line < generator.lineCount; line++)
            {
                var start = generator.lines[line].startCharIdx;
                var end = line + 1 < generator.lineCount ? generator.lines[line + 1].startCharIdx : generator.characterCountVisible;
                end = Mathf.Min(end, chars.Count);
                if (end <= start) continue;

                var last = chars[end - 1];
                var lineWidth = (last.cursorPos.x + last.charWidth - chars[start].cursorPos.x) / text.pixelsPerUnit;
                preferredWidth = Mathf.Max(preferredWidth, lineWidth + Mathf.Max(0, end - start - 1) * spacing);
            }
        }
    }

    /// <summary>
    /// Applies a horizontal parallelogram shear around the Graphic's RectTransform center.
    /// Default 10 degrees matches official Blue Archive slanted UI elements.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("UI/Effects/ArisStudio UI Skew Effect")]
    public class UiSkewEffect : BaseMeshEffect
    {
        [SerializeField] private float skewDegrees = 10f;

        public float SkewDegrees
        {
            get => skewDegrees;
            set
            {
                if (!Mathf.Approximately(skewDegrees, value))
                {
                    skewDegrees = value;
                    if (graphic != null)
                    {
                        graphic.SetVerticesDirty();
                    }
                }
            }
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || vh == null || vh.currentVertCount == 0)
            {
                return;
            }

            if (Mathf.Approximately(skewDegrees, 0f))
            {
                return;
            }

            var centerY = graphic != null && graphic.rectTransform != null
                ? graphic.rectTransform.rect.center.y
                : 0f;
            var tan = Mathf.Tan(skewDegrees * Mathf.Deg2Rad);
            var vertCount = vh.currentVertCount;
            UIVertex vertex = default;

            for (var i = 0; i < vertCount; i++)
            {
                vh.PopulateUIVertex(ref vertex, i);
                vertex.position.x += (vertex.position.y - centerY) * tan;
                vh.SetUIVertex(vertex, i);
            }
        }
    }

    /// <summary>
    /// Replicates NGUI's 8-direction Outline8 effect (4 cardinal + 4 diagonal offsets)
    /// for rounded, gap-free strokes on UGUI Text / Graphic elements.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("UI/Effects/ArisStudio Outline8 Effect")]
    public class Outline8Effect : BaseMeshEffect
    {
        private const int MaxMeshVertices = 64998;

        [SerializeField] private Color m_EffectColor = new Color(41f / 255f, 65f / 255f, 90f / 255f, 1f);
        [SerializeField] private Vector2 m_EffectDistance = new Vector2(2f, 2f);
        [SerializeField] private bool m_UseGraphicAlpha = true;

        private readonly List<UIVertex> sourceVerts = new List<UIVertex>();
        private readonly List<UIVertex> outputVerts = new List<UIVertex>();

        public Color effectColor
        {
            get => m_EffectColor;
            set
            {
                if (m_EffectColor != value)
                {
                    m_EffectColor = value;
                    if (graphic != null)
                    {
                        graphic.SetVerticesDirty();
                    }
                }
            }
        }

        public Vector2 effectDistance
        {
            get => m_EffectDistance;
            set
            {
                var clamped = new Vector2(Mathf.Clamp(value.x, -600f, 600f), Mathf.Clamp(value.y, -600f, 600f));
                if (m_EffectDistance != clamped)
                {
                    m_EffectDistance = clamped;
                    if (graphic != null)
                    {
                        graphic.SetVerticesDirty();
                    }
                }
            }
        }

        // Place uses a separate linear-light material for the original glyphs.
        internal bool OutlineOnly { get; set; }

        public bool useGraphicAlpha
        {
            get => m_UseGraphicAlpha;
            set
            {
                if (m_UseGraphicAlpha != value)
                {
                    m_UseGraphicAlpha = value;
                    if (graphic != null)
                    {
                        graphic.SetVerticesDirty();
                    }
                }
            }
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || vh == null || vh.currentVertCount == 0)
            {
                return;
            }

            sourceVerts.Clear();
            vh.GetUIVertexStream(sourceVerts);

            var baseCount = sourceVerts.Count;
            if (baseCount == 0)
            {
                return;
            }

            var dx = Mathf.Abs(m_EffectDistance.x);
            var dy = Mathf.Abs(m_EffectDistance.y);
            if (dx <= 0.0001f && dy <= 0.0001f)
            {
                return;
            }

            // Guard against Unity's 16-bit UI mesh vertex limit (65k verts).
            var useFourDirFallback = baseCount * 9 > MaxMeshVertices;
            if (useFourDirFallback && baseCount * 5 > MaxMeshVertices)
            {
                return;
            }

            var copies = useFourDirFallback ? 5 : 9;
            outputVerts.Clear();
            if (outputVerts.Capacity < baseCount * copies)
            {
                outputVerts.Capacity = baseCount * copies;
            }

            Color32 outlineColor = m_EffectColor;

            if (useFourDirFallback)
            {
                AppendOffsetCopy(sourceVerts, outputVerts, -dx, dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, dx, dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, -dx, -dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, dx, -dy, outlineColor, m_UseGraphicAlpha);
            }
            else
            {
                // 4 diagonal directions
                AppendOffsetCopy(sourceVerts, outputVerts, -dx, dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, dx, dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, -dx, -dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, dx, -dy, outlineColor, m_UseGraphicAlpha);
                // 4 cardinal directions
                AppendOffsetCopy(sourceVerts, outputVerts, -dx, 0f, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, dx, 0f, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, 0f, dy, outlineColor, m_UseGraphicAlpha);
                AppendOffsetCopy(sourceVerts, outputVerts, 0f, -dy, outlineColor, m_UseGraphicAlpha);
            }

            // Original foreground vertices rendered on top.
            if (!OutlineOnly) outputVerts.AddRange(sourceVerts);

            vh.Clear();
            vh.AddUIVertexTriangleStream(outputVerts);

            sourceVerts.Clear();
            outputVerts.Clear();
        }

        private static void AppendOffsetCopy(
            List<UIVertex> source,
            List<UIVertex> dest,
            float offsetX,
            float offsetY,
            Color32 outlineColor,
            bool useAlpha)
        {
            var count = source.Count;
            for (var i = 0; i < count; i++)
            {
                var v = source[i];
                var pos = v.position;
                pos.x += offsetX;
                pos.y += offsetY;
                v.position = pos;

                var c = outlineColor;
                if (useAlpha)
                {
                    c.a = (byte)((c.a * v.color.a) / 255);
                }

                v.color = c;
                dest.Add(v);
            }
        }
    }
}

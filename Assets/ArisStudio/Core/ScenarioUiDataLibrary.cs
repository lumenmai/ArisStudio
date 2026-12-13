using System;
using System.IO;
using UnityEngine;

namespace ArisStudio.Core
{
    // Main-thread cache. Publish meshes and curves together so a bad file cannot mix versions.
    internal static class ScenarioUiDataLibrary
    {
        private const string FileName = "ScenarioUI.json";
        private const double RetrySeconds = 3;

        [Serializable]
        internal sealed class MeshData
        {
            public float[] posX, posY, uvX, uvY;
            public int[] tris;

            internal static MeshData Allocate(int vertices, int indices) => new MeshData
            {
                posX = new float[vertices], posY = new float[vertices],
                uvX = new float[vertices], uvY = new float[vertices],
                tris = new int[indices]
            };

            internal bool IsValid(int vertices, int indices)
            {
                if (!Finite(posX, vertices) || !Finite(posY, vertices) ||
                    !Finite(uvX, vertices) || !Finite(uvY, vertices) || tris?.Length != indices)
                    return false;
                foreach (var index in tris)
                    if (index < 0 || index >= vertices) return false;
                for (int i = 0; i < indices; i += 3)
                {
                    int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                    float area = (posX[b] - posX[a]) * (posY[c] - posY[a]) -
                                 (posY[b] - posY[a]) * (posX[c] - posX[a]);
                    if (area == 0 || float.IsInfinity(area) || float.IsNaN(area)) return false;
                }
                return true;
            }
        }

        [Serializable]
        private sealed class CurveData
        {
            public float[] bgShake, placeAlpha, autoCardWipe, selectBlink;
        }

        [Serializable]
        private sealed class Document
        {
            public int version;
            public MeshData borderMesh, cardMesh;
            public CurveData curves;
        }

        private sealed class Data
        {
            internal MeshData Border, Card;
            internal AnimationCurve Shake, Place, Wipe, Blink;
        }

        private static string dataRoot;
        private static Data loaded;
        private static Data fallback;
        private static double nextRetry;
        internal static event Action OnReloaded;

        // Never dispatch SetVerticesDirty from inside a Canvas rebuild.
        private static Data Current => loaded ?? (fallback ??= CreateFallback());
        internal static MeshData BorderMesh => Current.Border;
        internal static MeshData CardMesh => Current.Card;

        private static Data Curves
        {
            get
            {
                RetryIfNeeded();
                return Current;
            }
        }

        internal static AnimationCurve BgShakeCurve => Curves.Shake;
        internal static AnimationCurve PlaceAlphaCurve => Curves.Place;
        internal static AnimationCurve AutoCardWipeCurve => Curves.Wipe;
        internal static AnimationCurve SelectBlinkCurve => Curves.Blink;

        internal static void SetDataRoot(string root)
        {
            dataRoot = string.IsNullOrWhiteSpace(root) || SafePathResolver.IsHttpRoot(root) ? null : root;
            loaded = dataRoot == null ? null : Load();
            // Invalidate the previous mesh even if the new root has no usable file.
            OnReloaded?.Invoke();
        }

        internal static void RetryIfNeeded()
        {
            if (loaded != null || dataRoot == null || Time.realtimeSinceStartupAsDouble < nextRetry) return;
            loaded = Load();
            if (loaded != null) OnReloaded?.Invoke();
        }

        private static Data Load()
        {
            nextRetry = Time.realtimeSinceStartupAsDouble + RetrySeconds;
            try
            {
                var directory = Path.Combine(dataRoot, "Effect");
                if (!SafePathResolver.TryResolveMedia(directory, FileName, out _, out var path, out _))
                    return null;
                var data = Read(path);
                // An invalid Extra override must not hide a valid Data file.
                if (data == null &&
                    SafePathResolver.TryResolveUnderRoot(directory, FileName, out _, out var standard, out _) &&
                    !string.Equals(path, standard, StringComparison.Ordinal))
                    return Read(standard);
                return data;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                      e is ArgumentException || e is NotSupportedException)
            {
                return null;
            }
        }

        private static Data Read(string path)
        {
            if (!File.Exists(path)) return null;
            Document json;
            try
            {
                json = JsonUtility.FromJson<Document>(File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return null;
            }

            var curves = json?.curves;
            if (json?.version != 1 || json.borderMesh?.IsValid(44, 120) != true ||
                json.cardMesh?.IsValid(27, 96) != true || curves == null ||
                !ValidKeys(curves.bgShake, 8) || !ValidKeys(curves.placeAlpha, 4) ||
                !ValidKeys(curves.autoCardWipe, 3) || !ValidKeys(curves.selectBlink, 7))
                return null;

            return new Data
            {
                Border = json.borderMesh,
                Card = json.cardMesh,
                Shake = ClampShake(ToCurve(curves.bgShake)),
                Place = ToCurve(curves.placeAlpha),
                Wipe = ToCurve(curves.autoCardWipe),
                Blink = ToCurve(curves.selectBlink)
            };
        }

        private static bool Finite(float[] values, int count)
        {
            if (values?.Length != count) return false;
            foreach (var value in values)
                if (float.IsNaN(value) || float.IsInfinity(value)) return false;
            return true;
        }

        private static bool ValidKeys(float[] values, int count)
        {
            if (!Finite(values, count * 4)) return false;
            for (int i = 4; i < values.Length; i += 4)
                if (values[i] <= values[i - 4]) return false;
            return true;
        }

        private static AnimationCurve ToCurve(float[] values)
        {
            var keys = new Keyframe[values.Length / 4];
            for (int i = 0; i < values.Length; i += 4)
                keys[i / 4] = new Keyframe(values[i], values[i + 1], values[i + 2], values[i + 3]);
            return new AnimationCurve(keys);
        }

        private static AnimationCurve ClampShake(AnimationCurve curve)
        {
            curve.preWrapMode = curve.postWrapMode = WrapMode.ClampForever;
            return curve;
        }

        // All four callers own the durations and evaluate in normalized time.
        private static Data CreateFallback()
        {
            var data = new Data();
            BuildRoundedMeshes(out data.Border, out data.Card);

            const int steps = 36;
            var keys = new Keyframe[steps + 1];
            const float frequency = 6f * Mathf.PI;
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                float envelope = Mathf.Exp(-4f * t);
                float value = i == steps ? 0f : envelope * Mathf.Sin(frequency * t);
                float slope = envelope * frequency * Mathf.Cos(frequency * t) - 4f * value;
                keys[i] = new Keyframe(t, value, slope, slope);
            }
            data.Shake = ClampShake(new AnimationCurve(keys));
            data.Place = new AnimationCurve(new Keyframe(0, 0), new Keyframe(.14f, 1),
                new Keyframe(.8f, 1), new Keyframe(1, 0));
            data.Wipe = AnimationCurve.EaseInOut(0, -1, 1, .15f);
            data.Blink = new AnimationCurve(new Keyframe(0, 0), new Keyframe(.5f, 0),
                new Keyframe(.64f, 1), new Keyframe(.81f, .25f), new Keyframe(1, 1));
            return data;
        }

        private static void BuildRoundedMeshes(out MeshData border, out MeshData card)
        {
            const int segments = 8;
            const int count = 4 * (segments + 1);
            const float height = AutoButtonFlowGraphic.MeshHalfHeight;
            const float radius = .065f;
            const float thickness = .035f;
            float skew = Mathf.Tan(10 * Mathf.Deg2Rad);
            float width = AutoButtonFlowGraphic.MeshHalfWidth - skew * (height - radius);
            border = MeshData.Allocate((count + 1) * 2, count * 6);
            card = MeshData.Allocate(count + 1, count * 3);
            card.uvX[count] = card.uvY[count] = .5f; // centre of the triangle fan

            float distance = 0;
            for (int i = 0; i <= count; i++)
            {
                // Close the ribbon with a duplicate pair so its scrolling U remains continuous.
                int point = i % count;
                int corner = point / (segments + 1);
                float angle = (1 - corner - (point % (segments + 1)) / (float)segments) * Mathf.PI * .5f;
                float dx = Mathf.Cos(angle), dy = Mathf.Sin(angle);
                float cx = (corner < 2 ? 1 : -1) * (width - radius);
                float cy = (corner == 0 || corner == 3 ? 1 : -1) * (height - radius);
                int v = 2 * i;
                for (int side = 0; side < 2; side++)
                {
                    float r = radius - side * thickness;
                    float y = cy + r * dy;
                    border.posX[v + side] = cx + r * dx - skew * y;
                    border.posY[v + side] = y;
                    border.uvY[v + side] = side;
                }

                if (i > 0)
                    distance += new Vector2(border.posX[v] - border.posX[v - 2],
                        border.posY[v] - border.posY[v - 2]).magnitude;
                border.uvX[v] = border.uvX[v + 1] = distance;
                if (i == count) break;

                card.posX[i] = border.posX[v];
                card.posY[i] = border.posY[v];
                card.uvX[i] = .5f - card.posY[i] / (2 * height);
                card.uvY[i] = .5f - (cx + radius * dx) / (2 * width);
                int k = i * 3;
                card.tris[k] = count;
                card.tris[k + 1] = (i + 1) % count;
                card.tris[k + 2] = i;
                int j = i * 6;
                border.tris[j] = v;
                border.tris[j + 1] = v + 1;
                border.tris[j + 2] = v + 3;
                border.tris[j + 3] = v;
                border.tris[j + 4] = v + 3;
                border.tris[j + 5] = v + 2;
            }
            for (int i = 0; i < border.uvX.Length; i++)
                border.uvX[i] *= 2f / distance;
        }
    }
}

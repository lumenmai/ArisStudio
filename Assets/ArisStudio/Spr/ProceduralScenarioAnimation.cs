using System.Collections.Generic;
using UnityEngine;
using static ArisStudio.Spr.ScenarioAnimationLibrary;

namespace ArisStudio.Spr
{
    // Analytic motion in local pixels. No frame samples or prefab geometry are required.
    internal static class ProceduralScenarioAnimation
    {
        private static readonly Dictionary<string, EmoClip> Clips = new Dictionary<string, EmoClip>();

        internal static EmoClip Emoticon(string key)
        {
            if (Clips.TryGetValue(key, out var clip)) return clip;

            // Use each PNG's natural size and a centre pivot. Icons inside a bubble inherit its pop.
            var nodes = new List<EmoNode>();
            void Add(string stem, float x = 0f, float y = 0f, float size = 1f, float angle = 0f, int parent = -1)
            {
                nodes.Add(new EmoNode
                {
                    spriteName = "Emoji_" + stem, initX = x, initY = y, initRotZ = angle,
                    initScaleX = size, initScaleY = size, parentIndex = parent
                });
            }

            var duration = 1.35f;
            switch (key)
            {
                case "RuntimeDot":
                    duration = 1.8f;
                    Add("Balloon_N", -68f, -18f);
                    for (var i = -1; i <= 1; i++) Add("Idea", i * 56f, 8f, 0.9f, parent: 0);
                    break;
                case "RuntimeThink":
                    Add("Balloon_T", -68f, -18f);
                    Add("Ice_M", 0f, 10f, 0.88f, parent: 0);
                    break;
                case "Heart":
                case "Shy":
                case "Anxiety":
                    Add("Balloon_N", -68f, -18f);
                    Add(key, 0f, 8f, key == "Shy" ? 0.8f : 0.95f, parent: 0);
                    break;
                case "Bulb":
                    Add("Balloon_N", -68f, -18f);
                    Add("Bulb_1", parent: 0);
                    Add("Bulb_2", 0f, 24f, parent: 0);
                    break;
                case "RuntimeZzz":
                    duration = 2.4f;
                    for (var i = 0; i < 3; i++) Add("Zzz", 35f - i * 66f, i * 26f, 0.55f + i * 0.2f);
                    break;
                case "E": Add("ExclamationMark"); break;
                case "Q": Add("QuestionMark", angle: -9f); break;
                case "EQ":
                    Add("Exclamation", -55f, angle: 8f);
                    Add("Question", 42f, angle: -7f);
                    break;
                case "Sweat":
                case "Tear":
                    Add(key + "_1", -32f, 48f);
                    Add(key + "_2", 38f, 74f);
                    break;
                case "Aggro":
                    for (var i = 0; i < 3; i++)
                    {
                        var a = i * 120f;
                        Add(key, 38f * Mathf.Sin(a * Mathf.Deg2Rad), -38f * Mathf.Cos(a * Mathf.Deg2Rad), 0.9f, a);
                    }
                    break;
                case "Action":
                    for (var i = -1; i <= 1; i++) Add(key, -12f, i * 54f, i == 0 ? 1f : 0.74f, -i * 24f);
                    break;
                case "Sad":
                    for (var i = -1; i <= 1; i++) Add(key, i * 36f, -i * 12f);
                    break;
                case "Twinkle":
                    duration = 1.9f;
                    Add(key, -44f, 12f);
                    Add(key, 48f, 65f, 0.52f);
                    Add(key, 39f, -52f, 0.42f);
                    break;
                case "Note":
                case "Chat":
                case "Steam":
                case "Sigh":
                    Add(key);
                    break;
                default: return null;
            }
            clip = new EmoClip { key = key, duration = duration, nodes = nodes.ToArray(), procedural = true };
            Clips.Add(key, clip);
            return clip;
        }

        internal static void SampleEmoticon(EmoClip clip, int index, float time,
            out float x, out float y, out float sx, out float sy, out float angle, out float alpha)
        {
            var node = clip.nodes[index];
            x = node.initX;
            y = node.initY;
            angle = node.initRotZ;
            var delay = clip.key switch
            {
                "RuntimeDot" when index > 0 => 0.15f + (index - 1) * 0.38f,
                "RuntimeZzz" => index * 0.45f,
                "Bulb" when index == 2 => 0.32f,
                "Twinkle" or "Sweat" or "Tear" => index * 0.16f,
                _ => index * 0.045f
            };
            var t = Mathf.Max(0f, time - delay);
            var u = Mathf.Clamp01(t / (clip.duration - delay));
            var scale = 1f - Mathf.Exp(-12f * t) * Mathf.Cos(19f * t);
            alpha = Mathf.SmoothStep(0f, 1f, t / 0.09f);
            if (node.parentIndex < 0) alpha *= Mathf.SmoothStep(0f, 1f, (clip.duration - time) / 0.24f);

            switch (clip.key)
            {
                case "RuntimeZzz":
                    y += 104f * u;
                    x += 12f * Mathf.Sin(5f * t);
                    angle += 14f * Mathf.Sin(3f * t);
                    break;
                case "Sweat":
                case "Tear":
                    y -= 180f * u * u;
                    break;
                case "Note":
                case "Chat":
                    angle += 11f * Mathf.Sin(10f * t);
                    y += 10f * Mathf.Sin(5f * t);
                    break;
                case "Heart" when index > 0:
                case "Aggro":
                    scale *= 1f + 0.12f * Mathf.Sin(14f * t);
                    break;
                case "Anxiety" when index > 0:
                case "Shy" when index > 0:
                    x += 5f * Mathf.Sin(26f * t);
                    break;
                case "Sad": y -= 65f * u; break;
                case "Steam": y += 78f * u; break;
                case "Sigh": x -= 75f * u; y -= 50f * u; break;
                case "Twinkle":
                    scale *= 0.78f + 0.22f * Mathf.Cos(12f * t);
                    angle += 36f * u;
                    break;
            }
            sx = node.initScaleX * scale;
            sy = node.initScaleY * scale;
        }

        // Keep command completion times independent of whether the optional curves are installed.
        internal static float Duration(string name) => name switch
        {
            "Jump" => 0.333333f,
            "Hophop" => 0.65f,
            "Greeting" => 0.716667f,
            "Stiff" => 0.783333f,
            "Shake" => 0.483333f,
            "FalldownLeft" or "FalldownRight" => 1.783333f,
            _ => throw new System.ArgumentOutOfRangeException(nameof(name))
        };

        internal static void SampleAction(string name, float progress, out float x, out float y,
            out float scaleY, out Quaternion rotation)
        {
            var u = Mathf.Clamp01(progress);
            x = y = 0f;
            scaleY = 1f;
            rotation = Quaternion.identity;
            switch (name)
            {
                case "Jump": y = 62f * Mathf.Sin(Mathf.PI * u); break;
                case "Hophop": y = 58f * Mathf.Abs(Mathf.Sin(2f * Mathf.PI * u)); break;
                case "Greeting":
                    var bow = Mathf.Sin(Mathf.PI * u);
                    y = -86f * bow * bow;
                    scaleY -= 0.025f * bow * bow;
                    break;
                case "Stiff":
                    x = 9f * Mathf.Sin(20f * Mathf.PI * u) * Mathf.Exp(-1.5f * u);
                    break;
                case "Shake":
                    x = -48f * Mathf.Sin(8f * Mathf.PI * u) * Mathf.Exp(-3f * u);
                    break;
                case "FalldownLeft":
                case "FalldownRight":
                    var side = name == "FalldownRight" ? 1f : -1f;
                    var tilt = Mathf.SmoothStep(0f, 1f, u);
                    x = side * 340f * tilt;
                    y = -2400f * u * u;
                    rotation = Quaternion.Euler(0f, 0f, -side * 56f * tilt);
                    break;
            }
        }
    }
}

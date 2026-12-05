using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.ScreenEffect
{
    public class BgFxFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;

        private const float FrontLayerZ = -2.0f;
        private const float BackLayerZ = 2.5f;
        private static readonly Vector3 BgFxBasePosition = new Vector3(0f, 10.8f, 0f);

        private string effectDataPath;
        private GameObject bgFxBase;

        private Shader particleAlphaShader;
        private Shader particleAddShader;
        private Texture2D fallbackTexture;

        private sealed class ActiveFxEntry
        {
            public string preset;
            public GameObject root;
            public Coroutine coroutine;
            public readonly List<Material> materials = new List<Material>();
        }

        private readonly Dictionary<string, ActiveFxEntry> activeEntries = new Dictionary<string, ActiveFxEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> textureCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Material>> pendingTextureMaterials = new Dictionary<string, List<Material>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> loadingWebTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Coroutine> webLoadCoroutines = new List<Coroutine>();
        private int pathVersion;

        public void Configure(DebugConsole console)
        {
            debugConsole = console;
            EnsureBgFxBase();
            EnsureShaders();
        }

        private void Awake()
        {
            EnsureBgFxBase();
            EnsureShaders();
        }

        public void SetDataPath(string rootPath)
        {
            var newPath = BuildPath(rootPath, "Effect");
            if (string.Equals(effectDataPath, newPath, StringComparison.Ordinal)) return;

            effectDataPath = newPath;
            pathVersion++;
            StopWebLoadCoroutines();
            pendingTextureMaterials.Clear();
            loadingWebTextures.Clear();
            ClearTextureCache();
        }

        public void Initialize()
        {
            var keys = new List<string>(activeEntries.Keys);
            foreach (var key in keys)
            {
                DestroyEntry(key);
            }
            activeEntries.Clear();
        }

        private void OnDestroy()
        {
            Initialize();
            StopWebLoadCoroutines();
            pendingTextureMaterials.Clear();
            loadingWebTextures.Clear();
            ClearTextureCache();

            if (fallbackTexture != null)
            {
                Destroy(fallbackTexture);
                fallbackTexture = null;
            }
        }

        public void FxCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            EnsureBgFxBase();
            EnsureShaders();

            var action = tokens[1].ToLowerInvariant();
            switch (action)
            {
                case "show":
                    HandleShow(tokens);
                    break;

                case "hide":
                    if (tokens.Length >= 3)
                    {
                        var target = NormalizePreset(tokens[2]);
                        if (!string.IsNullOrEmpty(target))
                        {
                            DestroyEntry(target);
                        }
                    }
                    else
                    {
                        Initialize();
                    }
                    break;

                case "clear":
                case "reset":
                    Initialize();
                    break;
            }
        }

        private void HandleShow(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var preset = NormalizePreset(tokens[2]);
            if (string.IsNullOrEmpty(preset))
            {
                debugConsole?.PrintLog($"<color=yellow>Unknown FX preset: {tokens[2]}</color>");
                return;
            }

            var intensity = 1f;
            var isBgLayer = false;

            for (var i = 3; i < tokens.Length; i++)
            {
                var arg = tokens[i];
                if (arg.Equals("bg", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("back", StringComparison.OrdinalIgnoreCase))
                {
                    isBgLayer = true;
                }
                else if (arg.Equals("front", StringComparison.OrdinalIgnoreCase))
                {
                    isBgLayer = false;
                }
                else if (TryParseFloat(arg, out var parsedIntensity))
                {
                    intensity = Mathf.Clamp(parsedIntensity, 0.05f, 5f);
                }
            }

            DestroyEntry(preset);

            var root = new GameObject($"FX_{preset}");
            root.transform.SetParent(bgFxBase.transform, false);
            root.transform.localPosition = new Vector3(0f, 0f, isBgLayer ? BackLayerZ : FrontLayerZ);
            root.transform.localScale = Vector3.one;

            var entry = new ActiveFxEntry
            {
                preset = preset,
                root = root
            };

            if (!BuildPreset(entry, preset, intensity))
            {
                Destroy(root);
                debugConsole?.PrintLog($"<color=yellow>Unsupported FX preset: {preset}</color>");
                return;
            }

            activeEntries[preset] = entry;
            debugConsole?.PrintLog($"FX Show: <color=lime>{preset}</color> (x{intensity.ToString("0.##", CultureInfo.InvariantCulture)}, {(isBgLayer ? "bg" : "front")})");
        }

        private bool BuildPreset(ActiveFxEntry entry, string preset, float intensity)
        {
            switch (preset)
            {
                case "cherry":
                    BuildCherry(entry, intensity);
                    return true;
                case "ash":
                    BuildAsh(entry, intensity);
                    return true;
                case "ashred":
                    BuildAshRed(entry, intensity);
                    return true;
                case "fire":
                    BuildFire(entry, intensity);
                    return true;
                case "fireworks":
                    BuildFireworks(entry, intensity);
                    return true;
                case "love":
                    BuildLove(entry, intensity);
                    return true;
                case "shining":
                    BuildShining(entry, intensity);
                    return true;
                case "bubble":
                    BuildBubble(entry, intensity);
                    return true;
                case "mist":
                    BuildMist(entry, intensity);
                    return true;
                case "sandstorm":
                    BuildSandstorm(entry, intensity);
                    return true;
                default:
                    return false;
            }
        }

        private void BuildCherry(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Petals", "FX_TEX_Leaf_04.png", additive: false);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 9f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(7.5f, 10.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = Color.white;
            main.maxParticles = 600;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(18f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(6f, 11.2f, 0f);
            shape.scale = new Vector3(44f, 3.2f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-5.5f, -3.0f);
            vel.y = new ParticleSystem.MinMaxCurve(-3.6f, -2.0f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-1.8f, 1.8f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.8f;
            noise.frequency = 0.45f;
            noise.scrollSpeed = 0.35f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            var tsa = ps.textureSheetAnimation;
            tsa.enabled = true;
            tsa.mode = ParticleSystemAnimationMode.Grid;
            tsa.numTilesX = 6;
            tsa.numTilesY = 5;
            tsa.animation = ParticleSystemAnimationType.WholeSheet;
            tsa.cycleCount = 1;
            tsa.timeMode = ParticleSystemAnimationTimeMode.Lifetime;

            ApplyFadeColorOverLifetime(ps, 0.06f, 0.85f);
            ps.Play();
        }

        private void BuildAsh(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Ash", "FX_TEX_Ashes_01.png", additive: false);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 7f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(5.0f, 8.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.85f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.165f, 0.165f, 0.165f, 0.85f),
                new Color(0.322f, 0.322f, 0.322f, 0.85f));
            main.maxParticles = 600;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(28f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = Vector3.zero;
            shape.scale = new Vector3(36f, 22f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
            vel.y = new ParticleSystem.MinMaxCurve(-1.6f, -0.6f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-1.0f, 1.0f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.7f;
            noise.frequency = 0.5f;
            noise.scrollSpeed = 0.4f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(ps, 0.15f, 0.80f);
            ps.Play();
        }

        private void BuildAshRed(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Embers", "FX_TEX_Ashes_01.png", additive: true);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 6f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(4.5f, 7.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.9f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.271f, 0.0f, 0.95f),
                new Color(1.0f, 0.722f, 0.188f, 0.95f));
            main.maxParticles = 600;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(32f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(0f, -10.5f, 0f);
            shape.scale = new Vector3(36f, 1.5f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
            vel.y = new ParticleSystem.MinMaxCurve(2.0f, 4.5f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 1.2f;
            noise.frequency = 0.55f;
            noise.scrollSpeed = 0.65f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(ps, 0.10f, 0.75f);
            ps.Play();
        }

        private void BuildFire(ActiveFxEntry entry, float intensity)
        {
            var flames = CreateParticleSystem(entry, "Flames", "FX_TEX_Spark_01.png", additive: false);
            flames.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var fMain = flames.main;
            fMain.duration = 2.5f;
            fMain.loop = true;
            fMain.prewarm = true;
            fMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            fMain.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.8f);
            fMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            fMain.startSize = new ParticleSystem.MinMaxCurve(2.8f, 5.0f);
            fMain.startRotation = new ParticleSystem.MinMaxCurve(-0.25f, 0.25f);
            fMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.42f, 0.10f, 0.90f),
                new Color(1.0f, 0.82f, 0.30f, 0.90f));
            fMain.maxParticles = 300;

            var fEmission = flames.emission;
            fEmission.enabled = true;
            fEmission.rateOverTime = new ParticleSystem.MinMaxCurve(14f * intensity);

            var fShape = flames.shape;
            fShape.enabled = true;
            fShape.shapeType = ParticleSystemShapeType.Box;
            fShape.position = new Vector3(0f, -10.2f, 0f);
            fShape.scale = new Vector3(36f, 1.5f, 0.1f);

            var fVel = flames.velocityOverLifetime;
            fVel.enabled = true;
            fVel.space = ParticleSystemSimulationSpace.Local;
            fVel.x = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);
            fVel.y = new ParticleSystem.MinMaxCurve(2.5f, 5.0f);
            fVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var fNoise = flames.noise;
            fNoise.enabled = true;
            fNoise.strength = 0.6f;
            fNoise.frequency = 0.7f;
            fNoise.scrollSpeed = 0.9f;
            fNoise.quality = ParticleSystemNoiseQuality.Medium;

            var fTsa = flames.textureSheetAnimation;
            fTsa.enabled = true;
            fTsa.mode = ParticleSystemAnimationMode.Grid;
            fTsa.numTilesX = 4;
            fTsa.numTilesY = 4;
            fTsa.animation = ParticleSystemAnimationType.WholeSheet;
            fTsa.cycleCount = 1;
            fTsa.timeMode = ParticleSystemAnimationTimeMode.Lifetime;

            ApplyFadeColorOverLifetime(flames, 0.12f, 0.75f);
            flames.Play();

            var embers = CreateParticleSystem(entry, "FireEmbers", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            embers.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var eMain = embers.main;
            eMain.duration = 3.2f;
            eMain.loop = true;
            eMain.prewarm = true;
            eMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            eMain.startLifetime = new ParticleSystem.MinMaxCurve(2.0f, 3.6f);
            eMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            eMain.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.65f);
            eMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.478f, 0.102f, 1.0f),
                new Color(1.0f, 0.816f, 0.376f, 1.0f));
            eMain.maxParticles = 400;

            var eEmission = embers.emission;
            eEmission.enabled = true;
            eEmission.rateOverTime = new ParticleSystem.MinMaxCurve(26f * intensity);

            var eShape = embers.shape;
            eShape.enabled = true;
            eShape.shapeType = ParticleSystemShapeType.Box;
            eShape.position = new Vector3(0f, -5.5f, 0f);
            eShape.scale = new Vector3(36f, 10f, 0.1f);

            var eVel = embers.velocityOverLifetime;
            eVel.enabled = true;
            eVel.space = ParticleSystemSimulationSpace.Local;
            eVel.x = new ParticleSystem.MinMaxCurve(-1.1f, 1.1f);
            eVel.y = new ParticleSystem.MinMaxCurve(2.5f, 5.5f);
            eVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var eNoise = embers.noise;
            eNoise.enabled = true;
            eNoise.strength = 1.1f;
            eNoise.frequency = 0.65f;
            eNoise.scrollSpeed = 0.8f;
            eNoise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(embers, 0.10f, 0.72f);
            embers.Play();
        }

        private void BuildFireworks(ActiveFxEntry entry, float intensity)
        {
            var burstPs = CreateParticleSystem(entry, "Bursts", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            burstPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var bMain = burstPs.main;
            bMain.duration = 2f;
            bMain.loop = false;
            bMain.playOnAwake = false;
            bMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
            bMain.customSimulationSpace = entry.root.transform;
            bMain.startLifetime = new ParticleSystem.MinMaxCurve(1.1f, 1.6f);
            bMain.startSpeed = new ParticleSystem.MinMaxCurve(4.0f, 8.0f);
            bMain.startSize = new ParticleSystem.MinMaxCurve(0.45f, 0.95f);
            bMain.gravityModifier = new ParticleSystem.MinMaxCurve(0.28f);
            bMain.maxParticles = 800;

            var bEmission = burstPs.emission;
            bEmission.enabled = false;

            var bShape = burstPs.shape;
            bShape.enabled = true;
            bShape.shapeType = ParticleSystemShapeType.Circle;
            bShape.radius = 0.2f;

            var bSize = burstPs.sizeOverLifetime;
            bSize.enabled = true;
            bSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 1f),
                new Keyframe(0.65f, 0.65f),
                new Keyframe(1f, 0f)));

            ApplyFadeColorOverLifetime(burstPs, 0.02f, 0.65f);

            var flashPs = CreateParticleSystem(entry, "Flash", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            flashPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var flMain = flashPs.main;
            flMain.duration = 0.5f;
            flMain.loop = false;
            flMain.playOnAwake = false;
            flMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
            flMain.customSimulationSpace = entry.root.transform;
            flMain.startLifetime = new ParticleSystem.MinMaxCurve(0.28f);
            flMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            flMain.startSize = new ParticleSystem.MinMaxCurve(3.5f, 4.5f);
            flMain.maxParticles = 32;

            var flEmission = flashPs.emission;
            flEmission.enabled = false;

            var flShape = flashPs.shape;
            flShape.enabled = false;

            var flSize = flashPs.sizeOverLifetime;
            flSize.enabled = true;
            flSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.7f),
                new Keyframe(0.2f, 1f),
                new Keyframe(1f, 0f)));

            ApplyFadeColorOverLifetime(flashPs, 0.05f, 0.35f);

            entry.coroutine = StartCoroutine(FireworksCoroutine(entry, burstPs, flashPs, intensity));
        }

        private IEnumerator FireworksCoroutine(ActiveFxEntry entry, ParticleSystem burstPs, ParticleSystem flashPs, float intensity)
        {
            var palette = new[]
            {
                new Color(1.00f, 0.84f, 0.25f, 1f), // gold
                new Color(1.00f, 0.35f, 0.58f, 1f), // rose
                new Color(0.25f, 0.90f, 1.00f, 1f), // cyan
                new Color(0.75f, 0.42f, 1.00f, 1f), // violet
                new Color(0.55f, 1.00f, 0.38f, 1f), // lime
            };

            var interval = 0.85f / Mathf.Max(0.3f, intensity);

            while (entry.root != null && burstPs != null && flashPs != null)
            {
                var pos = new Vector3(UnityEngine.Random.Range(-13f, 13f), UnityEngine.Random.Range(0f, 7f), 0f);
                burstPs.transform.localPosition = pos;
                flashPs.transform.localPosition = pos;

                var primary = palette[UnityEngine.Random.Range(0, palette.Length)];
                var secondary = Color.Lerp(primary, Color.white, 0.45f);

                var bMain = burstPs.main;
                bMain.startColor = new ParticleSystem.MinMaxGradient(primary, secondary);

                var flMain = flashPs.main;
                flMain.startColor = Color.Lerp(primary, Color.white, 0.7f);

                var count = UnityEngine.Random.Range(36, 49);
                burstPs.Emit(count);
                flashPs.Emit(1);

                yield return new WaitForSeconds(interval);
            }
        }

        private void BuildLove(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Hearts", "FX_TEX_Img_Heart_01.png", additive: false);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 4.5f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.2f, 5.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.7f, 1.4f);
            main.startRotation = new ParticleSystem.MinMaxCurve(-0.18f, 0.18f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.435f, 0.647f, 0.90f),
                new Color(1.0f, 0.722f, 0.839f, 0.90f));
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(14f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(0f, -2f, 0f);
            shape.scale = new Vector3(34f, 16f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);
            vel.y = new ParticleSystem.MinMaxCurve(1.4f, 2.8f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.35f;
            noise.frequency = 0.35f;
            noise.scrollSpeed = 0.25f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(ps, 0.18f, 0.72f);
            ps.Play();
        }

        private void BuildShining(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Stars", "FX_TEX_Flare_02_B.png", additive: true);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 2.8f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.8f, 3.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.1f, 0.4f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.8f, 1.8f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 0.5f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.965f, 0.82f, 1.0f),
                Color.white);
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(16f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = Vector3.zero;
            shape.scale = new Vector3(34f, 18f, 0.1f);

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0f),
                new Keyframe(0.5f, 1f),
                new Keyframe(1f, 0f)));

            ApplyFadeColorOverLifetime(ps, 0.15f, 0.85f);
            ps.Play();
        }

        private void BuildBubble(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Bubbles", "FX_TEX_Img_Bubble_01.png", additive: false);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 8.5f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(6.5f, 9.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.5f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.82f, 0.95f, 1.0f, 0.55f),
                new Color(1.0f, 1.0f, 1.0f, 0.55f));
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(14f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(0f, -10.5f, 0f);
            shape.scale = new Vector3(34f, 1.5f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f);
            vel.y = new ParticleSystem.MinMaxCurve(1.8f, 3.4f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.65f;
            noise.frequency = 0.4f;
            noise.scrollSpeed = 0.35f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(ps, 0.08f, 0.85f);
            ps.Play();
        }

        private void BuildMist(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Mist", "FX_TEX_Circle_Glow_01_A.png", additive: false);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 9f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(7.0f, 11.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(10f, 18f);
            main.startColor = new Color(0.86f, 0.92f, 0.98f, 0.20f);
            main.maxParticles = 150;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(5f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(-4f, -3.5f, 0f);
            shape.scale = new Vector3(40f, 12f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(0.8f, 1.8f);
            vel.y = new ParticleSystem.MinMaxCurve(-0.15f, 0.15f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(ps, 0.25f, 0.70f);
            ps.Play();
        }

        private void BuildSandstorm(ActiveFxEntry entry, float intensity)
        {
            var clouds = CreateParticleSystem(entry, "SandClouds", "FX_TEX_Circle_Glow_01_A.png", additive: false);
            clouds.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var cMain = clouds.main;
            cMain.duration = 2.2f;
            cMain.loop = true;
            cMain.prewarm = true;
            cMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            cMain.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.4f);
            cMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            cMain.startSize = new ParticleSystem.MinMaxCurve(6f, 12f);
            cMain.startColor = new Color(0.82f, 0.64f, 0.40f, 0.24f);
            cMain.maxParticles = 250;

            var cEmission = clouds.emission;
            cEmission.enabled = true;
            cEmission.rateOverTime = new ParticleSystem.MinMaxCurve(16f * intensity);

            var cShape = clouds.shape;
            cShape.enabled = true;
            cShape.shapeType = ParticleSystemShapeType.Box;
            cShape.position = new Vector3(-16f, 0f, 0f);
            cShape.scale = new Vector3(16f, 22f, 0.1f);

            var cVel = clouds.velocityOverLifetime;
            cVel.enabled = true;
            cVel.space = ParticleSystemSimulationSpace.Local;
            cVel.x = new ParticleSystem.MinMaxCurve(18f, 28f);
            cVel.y = new ParticleSystem.MinMaxCurve(-2f, 1f);
            cVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(clouds, 0.18f, 0.78f);
            clouds.Play();

            var grains = CreateParticleSystem(entry, "SandGrains", "FX_TEX_Ashes_01.png", additive: false);
            grains.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var gMain = grains.main;
            gMain.duration = 1.8f;
            gMain.loop = true;
            gMain.prewarm = true;
            gMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            gMain.startLifetime = new ParticleSystem.MinMaxCurve(1.3f, 2.0f);
            gMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            gMain.startSize = new ParticleSystem.MinMaxCurve(0.22f, 0.55f);
            gMain.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            gMain.startColor = new Color(0.88f, 0.72f, 0.46f, 0.70f);
            gMain.maxParticles = 400;

            var gEmission = grains.emission;
            gEmission.enabled = true;
            gEmission.rateOverTime = new ParticleSystem.MinMaxCurve(32f * intensity);

            var gShape = grains.shape;
            gShape.enabled = true;
            gShape.shapeType = ParticleSystemShapeType.Box;
            gShape.position = new Vector3(-16f, 0f, 0f);
            gShape.scale = new Vector3(16f, 22f, 0.1f);

            var gVel = grains.velocityOverLifetime;
            gVel.enabled = true;
            gVel.space = ParticleSystemSimulationSpace.Local;
            gVel.x = new ParticleSystem.MinMaxCurve(22f, 32f);
            gVel.y = new ParticleSystem.MinMaxCurve(-2.5f, 1f);
            gVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(grains, 0.10f, 0.85f);
            grains.Play();
        }

        private ParticleSystem CreateParticleSystem(ActiveFxEntry entry, string childName, string textureFileName, bool additive)
        {
            var go = new GameObject(childName);
            go.transform.SetParent(entry.root.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;

            var ps = go.AddComponent<ParticleSystem>();
            var psRenderer = go.GetComponent<ParticleSystemRenderer>();
            if (psRenderer != null)
            {
                psRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                psRenderer.sortingOrder = 0;

                var shader = additive ? particleAddShader : particleAlphaShader;
                if (shader != null)
                {
                    var mat = new Material(shader)
                    {
                        name = $"BgFx_{entry.preset}_{childName}",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    mat.mainTexture = GetOrLoadTexture(textureFileName, mat);
                    psRenderer.material = mat;
                    entry.materials.Add(mat);
                }
            }

            return ps;
        }

        private static void ApplyFadeColorOverLifetime(ParticleSystem ps, float fadeInEnd, float fadeOutStart)
        {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(Color.white, 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, Mathf.Clamp01(fadeInEnd)),
                    new GradientAlphaKey(1f, Mathf.Clamp01(fadeOutStart)),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = new ParticleSystem.MinMaxGradient(grad);
        }

        private Texture2D GetOrLoadTexture(string fileName, Material targetMaterial)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return GetFallbackTexture();
            }

            if (textureCache.TryGetValue(fileName, out var cached) && cached != null)
            {
                return cached;
            }

            if (!string.IsNullOrEmpty(effectDataPath))
            {
                if (IsHttpUrl(effectDataPath))
                {
                    if (targetMaterial != null)
                    {
                        if (!pendingTextureMaterials.TryGetValue(fileName, out var list))
                        {
                            list = new List<Material>();
                            pendingTextureMaterials[fileName] = list;
                        }
                        list.Add(targetMaterial);
                    }

                    if (!loadingWebTextures.Contains(fileName))
                    {
                        loadingWebTextures.Add(fileName);
                        var routine = StartCoroutine(LoadWebTextureCoroutine(fileName, pathVersion));
                        webLoadCoroutines.Add(routine);
                    }

                    return GetFallbackTexture();
                }

                var localFile = ToLocalFilePath(BuildPath(effectDataPath, fileName));
                if (File.Exists(localFile))
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(localFile);
                        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                        {
                            name = Path.GetFileNameWithoutExtension(fileName),
                            wrapMode = TextureWrapMode.Clamp,
                            filterMode = FilterMode.Bilinear,
                            hideFlags = HideFlags.HideAndDontSave
                        };
                        if (tex.LoadImage(bytes))
                        {
                            textureCache[fileName] = tex;
                            return tex;
                        }
                        Destroy(tex);
                    }
                    catch (Exception e)
                    {
                        debugConsole?.PrintLog($"<color=yellow>FX texture load failed ({fileName}): {e.Message}</color>");
                    }
                }
            }

            return GetFallbackTexture();
        }

        private IEnumerator LoadWebTextureCoroutine(string fileName, int expectedPathVersion)
        {
            var url = BuildPath(effectDataPath, fileName);
            using (var req = UnityWebRequestTexture.GetTexture(url))
            {
                yield return req.SendWebRequest();

                loadingWebTextures.Remove(fileName);

                if (expectedPathVersion != pathVersion)
                {
                    yield break;
                }

                if (req.result == UnityWebRequest.Result.Success)
                {
                    var tex = DownloadHandlerTexture.GetContent(req);
                    if (tex != null)
                    {
                        tex.name = Path.GetFileNameWithoutExtension(fileName);
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.filterMode = FilterMode.Bilinear;
                        tex.hideFlags = HideFlags.HideAndDontSave;
                        textureCache[fileName] = tex;

                        if (pendingTextureMaterials.TryGetValue(fileName, out var mats))
                        {
                            foreach (var mat in mats)
                            {
                                if (mat != null)
                                {
                                    mat.mainTexture = tex;
                                }
                            }
                            pendingTextureMaterials.Remove(fileName);
                        }
                        yield break;
                    }
                }

                pendingTextureMaterials.Remove(fileName);
            }
        }

        private Texture2D GetFallbackTexture()
        {
            if (fallbackTexture != null) return fallbackTexture;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "BgFxFallbackGlow",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color[size * size];
            var center = (size - 1) * 0.5f;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = (x - center) / center;
                    var dy = (y - center) / center;
                    var dist = Mathf.Sqrt(dx * dx + dy * dy);
                    var t = Mathf.Clamp01(1f - dist);
                    var alpha = t * t;
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);
            fallbackTexture = tex;
            return fallbackTexture;
        }

        private void DestroyEntry(string preset)
        {
            if (!activeEntries.TryGetValue(preset, out var entry) || entry == null) return;

            if (entry.coroutine != null)
            {
                StopCoroutine(entry.coroutine);
                entry.coroutine = null;
            }

            foreach (var mat in entry.materials)
            {
                if (mat != null)
                {
                    Destroy(mat);
                }
            }
            entry.materials.Clear();

            if (entry.root != null)
            {
                Destroy(entry.root);
                entry.root = null;
            }

            activeEntries.Remove(preset);
        }

        private void ClearTextureCache()
        {
            foreach (var kv in textureCache)
            {
                if (kv.Value != null)
                {
                    Destroy(kv.Value);
                }
            }
            textureCache.Clear();
        }

        private void StopWebLoadCoroutines()
        {
            foreach (var routine in webLoadCoroutines)
            {
                if (routine != null)
                {
                    StopCoroutine(routine);
                }
            }
            webLoadCoroutines.Clear();
        }

        private void EnsureBgFxBase()
        {
            if (bgFxBase == null)
            {
                bgFxBase = GameObject.Find("BgFxBase") ?? new GameObject("BgFxBase");
            }

            bgFxBase.transform.position = BgFxBasePosition;
            bgFxBase.transform.localScale = Vector3.one;
        }

        private void EnsureShaders()
        {
            if (particleAlphaShader == null)
            {
                particleAlphaShader = Resources.Load<Shader>("ArisStudioParticleAlpha")
                    ?? Shader.Find("Hidden/ArisStudio/ParticleAlpha");
            }
            if (particleAddShader == null)
            {
                particleAddShader = Resources.Load<Shader>("ArisStudioParticleAdd")
                    ?? Shader.Find("Hidden/ArisStudio/ParticleAdd");
            }
        }

        private static string NormalizePreset(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "cherry":
                case "sakura":
                    return "cherry";
                case "ash":
                case "ashblack":
                    return "ash";
                case "ashred":
                case "embers":
                    return "ashred";
                case "fire":
                    return "fire";
                case "fireworks":
                    return "fireworks";
                case "love":
                case "heart":
                    return "love";
                case "shining":
                case "star":
                    return "shining";
                case "bubble":
                    return "bubble";
                case "mist":
                    return "mist";
                case "sandstorm":
                    return "sandstorm";
                default:
                    return null;
            }
        }

        private static bool IsHttpUrl(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }

        private static string ToLocalFilePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.LocalPath : path.Substring(7);
            }
            return path;
        }

        private static string BuildPath(string basePath, string relPath)
        {
            if (string.IsNullOrEmpty(basePath)) return relPath;

            if (basePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var cleanBase = basePath.Replace('\\', '/').TrimEnd('/');
                var cleanRel = relPath.Replace('\\', '/').TrimStart('/');
                return $"{cleanBase}/{cleanRel}";
            }

            var normalizedRel = relPath.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            return Path.Combine(basePath, normalizedRel);
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}

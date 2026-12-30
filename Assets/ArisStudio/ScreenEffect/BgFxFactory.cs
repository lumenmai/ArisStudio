using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ArisStudio.Core;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.ScreenEffect
{
    internal readonly struct ScenarioColorFilter
    {
        private const string Keyword = "_COLOR_FILTER_MODE";
        private static readonly int RedId = Shader.PropertyToID("_ColorFilterR");
        private static readonly int GreenId = Shader.PropertyToID("_ColorFilterG");
        private static readonly int BlueId = Shader.PropertyToID("_ColorFilterB");
        private static readonly int IntensityId = Shader.PropertyToID("_ColorIntensity");
        private static readonly int ThresholdId = Shader.PropertyToID("_ThresholdParams");

        private static readonly Vector4 Gray = new Vector4(0.30f, 0.59f, 0.11f, 0f);
        private static readonly Dictionary<string, ScenarioColorFilter> Presets =
            new Dictionary<string, ScenarioColorFilter>(StringComparer.OrdinalIgnoreCase)
            {
                { "gray", new ScenarioColorFilter(Gray, Gray, Gray, 0.85f) },
                { "sepia", new ScenarioColorFilter(
                    new Vector4(0.393f, 0.796f, 0.189f, 0f),
                    new Vector4(0.349f, 0.686f, 0.168f, 0f),
                    new Vector4(0.272f, 0.534f, 0.131f, 0f), 1f) },
                { "sepia_brown", new ScenarioColorFilter(
                    new Vector4(0.358f, 0.704f, 0.136f, 0f),
                    new Vector4(0.299f, 0.587f, 0.114f, 0f),
                    new Vector4(0.239f, 0.469f, 0.091f, 0f), 0.80f) },
                { "night_vision", new ScenarioColorFilter(
                    new Vector4(0.20f, 0.20f, 0.20f, 0f),
                    new Vector4(0.75f, 0.75f, 0.75f, 0f),
                    new Vector4(0.20f, 0.20f, 0.20f, 0f), 0.70f) }
            };

        private readonly Vector4 red;
        private readonly Vector4 green;
        private readonly Vector4 blue;
        private readonly float intensity;

        private ScenarioColorFilter(Vector4 red, Vector4 green, Vector4 blue, float intensity)
        {
            this.red = red;
            this.green = green;
            this.blue = blue;
            this.intensity = intensity;
        }

        public static bool IsCommandName(string name) => name.StartsWith("Shader_", StringComparison.OrdinalIgnoreCase);

        public static bool TryGet(string commandName, out ScenarioColorFilter filter, out bool backgroundOnly)
        {
            var key = commandName.Substring("Shader_".Length);
            backgroundOnly = key.EndsWith("_bg", StringComparison.OrdinalIgnoreCase);
            if (backgroundOnly) key = key.Substring(0, key.Length - "_bg".Length);
            return Presets.TryGetValue(key, out filter);
        }

        public static void Apply(Material material, ScenarioColorFilter? filter)
        {
            if (material == null || !material.HasProperty(IntensityId)) return;

            material.SetVector(RedId, filter?.red ?? new Vector4(1f, 0f, 0f, 0f));
            material.SetVector(GreenId, filter?.green ?? new Vector4(0f, 1f, 0f, 0f));
            material.SetVector(BlueId, filter?.blue ?? new Vector4(0f, 0f, 1f, 0f));
            material.SetFloat(IntensityId, filter?.intensity ?? 0f);
            material.SetVector(ThresholdId, Vector4.zero);
            if (filter.HasValue) material.EnableKeyword(Keyword);
            else material.DisableKeyword(Keyword);
        }
    }

    public class BgFxFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public ScreenFilterEffect screenFilterEffect;
        public SoundFactory soundFactory;

        // Band centres. Read from ArisStudio.unity: the main camera is orthographic at z=-10,
        // BackSide's canvas plane sits at z=10 (planeDistance 20) and FrontSide's at z=-5
        // (planeDistance 5). Both canvases are on sortingLayer 0 / sortingOrder 0, and so is the
        // character (SprBase at z=0), so transparent renderers sort purely by camera distance:
        //   BackSide 10  >  Back band 2.5  >  character 0  >  Front band -2.0  >  FrontSide -5
        // Anything in the back band therefore draws over the background and behind the character,
        // and anything in the front band draws over the character and behind the dialogue UI.
        // No sortingOrder trickery is involved, so a prefab cannot escape its band.
        internal const float FrontLayerZ = -2.0f;
        internal const float BackLayerZ = 2.5f;

        /// <summary>Half-height of the ordering window inside a band, in world units.</summary>
        internal const float EffectZSlop = 0.5f;
        private const string TextureRegistryScope = "BgFx.Tex";
        private static readonly Vector3 BgFxBasePosition = new Vector3(0f, 10.8f, 0f);

        private string effectDataPath;
        private GameObject bgFxBase;

        private Shader particleAlphaShader;
        private Shader particleAddShader;
        private Texture2D fallbackTexture;

        /// <summary>Runtime preprocessing applied to textures that ship without a usable alpha channel.</summary>
        [Flags]
        private enum TexturePrep
        {
            None = 0,
            /// <summary>Derive alpha from luminance when the source alpha is fully opaque (RGB-only sheets).</summary>
            LuminanceAlpha = 1 << 0,
            /// <summary>Radial mask that feathers the square texture-quad boundary away.</summary>
            RadialSoftEdge = 1 << 1,
            /// <summary>Fade the left/right texture edges so streaks do not end on a hard vertical cut.</summary>
            HorizontalFade = 1 << 2,
            /// <summary>Fade the top/bottom texture edges (vertical scroll streaks).</summary>
            VerticalFade = 1 << 3,
            /// <summary>Fade only the left texture edge (streaks travelling right).</summary>
            HorizontalFadeLeft = 1 << 4,
            /// <summary>Fade only the right texture edge (streaks travelling left).</summary>
            HorizontalFadeRight = 1 << 5,
            /// <summary>Fade only the bottom texture edge (streaks travelling up).</summary>
            VerticalFadeBottom = 1 << 6,
            /// <summary>Fade only the top texture edge (streaks travelling down).</summary>
            VerticalFadeTop = 1 << 7
        }

        [Flags]
        private enum FilterChannels
        {
            None = 0,
            Gray = 1 << 0,
            Sepia = 1 << 1,
            Vignette = 1 << 2,
            Tint = 1 << 3,
            Wave = 1 << 4,
            TvNoise = 1 << 5,
            BgGray = 1 << 6,
            BgSepia = 1 << 7,
            BgTint = 1 << 8
        }

        private sealed class ActiveFxEntry
        {
            public string preset;
            public GameObject root;
            public Coroutine coroutine;
            public Action onDestroyCleanup;
            public bool official;
            public float transitionMode = -1f;
            public string fxAudioKey;
            public FilterChannels filterChannels;
            public string filterBridgeVerb;
            public float filterBridgeAmount;
            public float filterBridgeVignette;
            public Color filterBridgeColor = Color.white;
            public readonly List<Material> materials = new List<Material>();
        }

        // Legacy exports used the prefab name for these clips, except Fire's extra "_L".
        private static readonly HashSet<string> LegacyFxAudioNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "UI_FX_BG_BigDust_L", "UI_FX_BG_Cherryblossom_Fly_Sound", "UI_FX_BG_Fire",
            "UI_FX_BG_SnowStorm2_Sound", "UI_FX_BG_SnowStorm_Sound", "UI_FX_BG_Sweetrain_L_Sound",
            "UI_FX_BG_TvNoise_Sound", "UI_FX_BG_TvTurnOff_Sound", "UI_FX_BG_UnderFire_R"
        };

        private string soundEffectDataPath;
        private bool fxAudioEnabled = true;

        private readonly OfficialFxBundleLoader bundleLoader = new OfficialFxBundleLoader();
        private TransitionController transitionControllerCache;
        private string configuredBundleDataPath;

        private OfficialFxBundleLoader BundleLoader => bundleLoader;

        public bool HasOfficialBundles
        {
            get
            {
                EnsureBundleRootSynced();
                return bundleLoader.IsAvailable;
            }
        }

        private void EnsureBundleRootSynced()
        {
            if (string.IsNullOrEmpty(effectDataPath)) return;
            if (string.Equals(configuredBundleDataPath, effectDataPath, StringComparison.Ordinal)) return;

            configuredBundleDataPath = effectDataPath;
            bundleLoader.SetDataRoot(effectDataPath);
        }

        // The UI camera owns AboveAll renderers. The front band remains in
        // front of the last portrait even when pictures split the scene.
        private readonly List<Renderer> stageFx = new List<Renderer>();

        internal void CollectFrontRenderers(List<StageLayer> layers)
        {
            foreach (var entry in activeEntries.Values)
            {
                if (entry.root == null) continue;
                entry.root.GetComponentsInChildren(false, stageFx);
                foreach (var renderer in stageFx)
                {
                    if (!renderer.enabled || renderer.forceRenderingOff ||
                        renderer.gameObject.layer == UiCameraSeparation.AboveAllFxLayer) continue;
                    bool front = entry.official
                        ? renderer.sortingOrder == OfficialFxBundleLoader.FrontFxSortingOrder
                        : entry.root.transform.localPosition.z == FrontLayerZ;
                    if (front) layers.Add(StageLayer.Overlay(renderer));
                }
            }
            stageFx.Clear();
        }

        private readonly Dictionary<string, ActiveFxEntry> activeEntries = new Dictionary<string, ActiveFxEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> textureCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Material>> pendingTextureMaterials = new Dictionary<string, List<Material>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TexturePrep> pendingTexturePrep = new Dictionary<string, TexturePrep>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> loadingWebTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Coroutine> webLoadCoroutines = new List<Coroutine>();
        private int pathVersion;

        private Image.ImageFactory imageFactory;
        private Image.BgSprFactory bgSprFactory;
        private Spr.SprFactory sprFactory;
        private string activeShaderPreset;

        internal void BindScenarioFilterTargets(Image.ImageFactory images, Image.BgSprFactory backgrounds, Spr.SprFactory characters)
        {
            imageFactory = images;
            bgSprFactory = backgrounds;
            sprFactory = characters;
        }

        private void ApplyScenarioFilter(string commandName, ScenarioColorFilter? filter, bool backgroundOnly = false)
        {
            activeShaderPreset = commandName;
            if (imageFactory != null) imageFactory.SetScenarioColorFilter(filter);
            if (bgSprFactory != null) bgSprFactory.SetScenarioColorFilter(filter);
            if (sprFactory != null) sprFactory.SetScenarioColorFilter(backgroundOnly ? null : filter);
        }

        public void Configure(DebugConsole console, ScreenFilterEffect filterEffect = null, SoundFactory soundFactory = null)
        {
            debugConsole = console;
            if (filterEffect != null)
            {
                screenFilterEffect = filterEffect;
            }
            if (soundFactory != null)
            {
                this.soundFactory = soundFactory;
            }
            EnsureBgFxBase();
            EnsureShaders();
            UiCameraSeparation.EnsureInitialized();
        }

        private void Awake()
        {
            EnsureBgFxBase();
            EnsureShaders();
            UiCameraSeparation.EnsureInitialized();
        }

        public void SetDataPath(string rootPath)
        {
            var newPath = BuildPath(rootPath, "Effect");
            if (string.Equals(effectDataPath, newPath, StringComparison.Ordinal)) return;

            effectDataPath = newPath;
            soundEffectDataPath = BuildPath(rootPath, "SoundEffect");
            Initialize();
            pathVersion++;
            StopWebLoadCoroutines();
            pendingTextureMaterials.Clear();
            pendingTexturePrep.Clear();
            loadingWebTextures.Clear();
            ClearTextureCache();

            // The official bundles live next to the effect data, in <data>/EffectBundles.
            // The loader re-resolves manifest.json for the new root and drops bundles that
            // belonged to the old one; instanced prefabs keep their own bundle references
            // alive until they are destroyed, so a root change is safe mid-show as well.
            configuredBundleDataPath = newPath;
            bundleLoader.Configure(debugConsole, newPath);
        }

        public void Initialize()
        {
            ClearEffects();
            fxAudioEnabled = true;
        }

        // Clearing effects within a script must preserve its fx audio setting.
        private void ClearEffects()
        {
            if (activeShaderPreset != null) ApplyScenarioFilter(null, null);
            var keys = new List<string>(activeEntries.Keys);
            foreach (var key in keys)
            {
                DestroyEntry(key);
            }
            activeEntries.Clear();
            ResolveSoundFactory()?.StopBgFxAudio();
        }

        private void OnDestroy()
        {
            Initialize();
            StopWebLoadCoroutines();
            pendingTextureMaterials.Clear();
            pendingTexturePrep.Clear();
            loadingWebTextures.Clear();
            ClearTextureCache();

            // Every official instance is gone by now (Initialize destroyed them), so the cached
            // bundles can be released without leaving a live renderer pointing at unloaded assets.
            bundleLoader.UnloadAll();
            configuredBundleDataPath = null;

            if (fallbackTexture != null)
            {
                RuntimeAssetRegistry.DestroyUnityObject(fallbackTexture);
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
                        if (ScenarioColorFilter.IsCommandName(tokens[2]))
                        {
                            if (string.Equals(tokens[2], activeShaderPreset, StringComparison.OrdinalIgnoreCase))
                            {
                                ApplyScenarioFilter(null, null);
                            }
                            break;
                        }
                        if (OfficialFxCatalog.TryGet(tokens[2], out var hideOfficial) && hideOfficial != null)
                        {
                            DestroyEntry(KeyFor(hideOfficial.officialName));
                        }
                        var target = NormalizePreset(tokens[2]);
                        if (!string.IsNullOrEmpty(target))
                        {
                            DestroyEntry(target);
                        }
                        DestroyEntry(KeyFor(tokens[2].Trim()));
                    }
                    else
                    {
                        ClearEffects();
                    }
                    break;

                case "audio":
                    HandleAudioCommand(tokens);
                    break;

                case "clear":
                case "reset":
                    ClearEffects();
                    break;
            }
        }

        private void HandleShow(string[] tokens)
        {
            if (tokens.Length < 3) return;

            var requested = tokens[2];
            if (ScenarioColorFilter.IsCommandName(requested))
            {
                if (ScenarioColorFilter.TryGet(requested, out var filter, out var backgroundOnly))
                {
                    ApplyScenarioFilter(requested, filter, backgroundOnly);
                }
                else
                {
                    debugConsole?.PrintLog($"<color=yellow>Unknown Shader_ preset: {requested}</color>");
                }
                return;
            }

            var preset = NormalizePreset(requested, out var impliedIntensity);

            var intensity = impliedIntensity > 0f ? impliedIntensity : 1f;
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

            // Official first: every one of the 95 shipped effects has a route in the catalogue.
            if (TryShowOfficial(requested, intensity, isBgLayer)) return;

            if (string.IsNullOrEmpty(preset))
            {
                debugConsole?.PrintLog($"<color=yellow>Unknown FX preset: {tokens[2]}</color>");
                return;
            }

            // Fallback: the hand-authored procedural generators, used when the official
            // EffectBundles folder (or the specific bundle) is not available.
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
            if (OfficialFxCatalog.TryGet(requested, out var fallbackOfficial) && fallbackOfficial != null)
            {
                StartCompanionAudio(entry, fallbackOfficial.officialName, preset);
            }
            debugConsole?.PrintLog($"FX Show: <color=lime>{preset}</color> (x{intensity.ToString("0.##", CultureInfo.InvariantCulture)}, {(isBgLayer ? "bg" : "front")})");
        }

        /// <summary>
        /// Resolves a name through <see cref="OfficialFxCatalog"/> and serves it by its route.
        /// Returns false when the catalogue does not know the name, or when the bundle the
        /// effect needs is not on disk, so the caller can fall back to the procedural builders.
        /// </summary>
        private bool TryShowOfficial(string requested, float intensity, bool isBgLayer)
        {
            if (!OfficialFxCatalog.TryGet(requested, out var official) || official == null)
            {
                return false;
            }

            switch (official.route)
            {
                case OfficialFxCatalog.Route.Transition:
                    return ShowTransitionBridge(official, requested);

                case OfficialFxCatalog.Route.Filter:
                    return ShowFilterBridge(official, intensity, isBgLayer);

                case OfficialFxCatalog.Route.Bundle:
                default:
                    if (ShowBundle(official, intensity, isBgLayer)) return true;
                    // Official prefab unavailable (no EffectBundles folder / bundle missing):
                    // entries that carry a ScreenFilterEffect verb (Wave_F, TvNoise, Filter_Red,
                    // Filter_Flashback ...) keep working through the filter bridge.
                    return !string.IsNullOrEmpty(official.filterVerb) &&
                           ShowFilterBridge(official, intensity, isBgLayer);
            }
        }

        private bool ShowBundle(OfficialFxCatalog.Entry official, float intensity, bool isBgLayer)
        {
            EnsureBundleRootSynced();
            if (!BundleLoader.IsAvailable) return false;

            var layer = isBgLayer
                ? OfficialFxBundleLoader.OfficialFxLayer.Background
                : official.layer;

            var key = KeyFor(official.officialName);
            DestroyEntry(key);

            // The holder stays at z=0: OfficialFxBundleLoader positions the instantiated root
            // inside the band itself, and stacking a band offset on the holder as well would
            // double it (2.5 + 2.5 = 5.0 lands in front of the character).
            var holder = new GameObject($"FX_{key}");
            holder.transform.SetParent(bgFxBase.transform, false);
            holder.transform.localPosition = new Vector3(0f, 0f, 0f);
            holder.transform.localScale = Vector3.one;

            // An explicit bg keeps the entire instance behind the character.
            var instance = BundleLoader.Instantiate(
                official.officialName, holder.transform, Vector3.zero,
                intensity, layer, out var ownedMaterials, out var layers, applyOfficialDepthSplit: !isBgLayer);

            if (instance == null)
            {
                if (ownedMaterials != null)
                {
                    foreach (var mat in ownedMaterials) DestroyOwnedMaterial(mat);
                }
                Destroy(holder);
                return false;
            }

            if (!isBgLayer && (layers.WholeAboveAll || layers.HasAboveAllNodes))
            {
                UiCameraSeparation.EnsureInitialized();
                if (layers.WholeAboveAll)
                    UiCameraSeparation.SetLayerRecursively(instance.transform, UiCameraSeparation.AboveAllFxLayer);
                else
                    ApplyAboveAllNodes(instance.transform, layers.Nodes, false);
            }

            var entry = new ActiveFxEntry
            {
                preset = key,
                root = holder,
                official = true
            };
            entry.materials.AddRange(ownedMaterials);

            if (!string.IsNullOrEmpty(official.companionFilterVerb))
            {
                ApplyCompanionFilter(entry, official.companionFilterVerb, official.companionFilterIntensity, intensity, isBgLayer);
            }

            // One-shots (EyeClose, TvTurnOff, Binocular, Teleport) are left alive holding their
            // final frame - BA's scripts keep the black eyelid or the scope up until the next
            // `fx hide` / `fx clear` explicitly removes it. Removing them on a timer would cut
            // a `tvturnoff` black screen away mid-scene.
            activeEntries[key] = entry;
            StartCompanionAudio(entry, official.officialName, key);
            debugConsole?.PrintLog(
                $"FX Show: <color=lime>{official.officialName}</color> (official bundle, " +
                $"x{intensity.ToString("0.##", CultureInfo.InvariantCulture)}, " +
                $"{(layer == OfficialFxBundleLoader.OfficialFxLayer.Background ? "bg" : "front")})");
            return true;
        }

        private static void ApplyAboveAllNodes(Transform node,
            IReadOnlyDictionary<Transform, OfficialFxBundleLoader.VisualBand> nodes, bool aboveAll)
        {
            // Inherit the parent band unless this node has a more specific override.
            if (nodes.TryGetValue(node, out var band))
                aboveAll = band == OfficialFxBundleLoader.VisualBand.AboveAll;

            if (aboveAll) node.gameObject.layer = UiCameraSeparation.AboveAllFxLayer;
            for (var i = 0; i < node.childCount; i++)
                ApplyAboveAllNodes(node.GetChild(i), nodes, aboveAll);
        }

        private void ApplyCompanionFilter(ActiveFxEntry entry, string companionVerb, float baseIntensity, float fxIntensity, bool isBgLayer)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return;

            var amount = Mathf.Clamp01(baseIntensity * fxIntensity);
            var amountStr = amount.ToString("0.####", CultureInfo.InvariantCulture);

            var verb = companionVerb;
            if (isBgLayer && verb == "gray") verb = "bg gray";
            else if (isBgLayer && verb == "sepia") verb = "bg sepia";

            entry.filterBridgeVerb = verb;
            entry.filterBridgeAmount = amount;

            switch (verb)
            {
                case "gray":
                    entry.filterChannels |= FilterChannels.Gray;
                    filter.FilterCommand($"filter gray {amountStr} 0");
                    break;
                case "bg gray":
                    entry.filterChannels |= FilterChannels.BgGray;
                    filter.FilterCommand($"filter bg gray {amountStr} 0");
                    break;
                case "sepia":
                    entry.filterChannels |= FilterChannels.Sepia;
                    filter.FilterCommand($"filter sepia {amountStr} 0");
                    break;
                case "bg sepia":
                    entry.filterChannels |= FilterChannels.BgSepia;
                    filter.FilterCommand($"filter bg sepia {amountStr} 0");
                    break;
            }
        }

        private bool ShowFilterBridge(OfficialFxCatalog.Entry official, float intensity, bool isBgLayer)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return false;

            var verb = official.filterVerb ?? "tint";
            var key = KeyFor(official.officialName);
            DestroyEntry(key);

            if (isBgLayer && !official.filterOnBackground && (verb == "tint" || verb == "gray" || verb == "red"))
            {
                verb = "bg tint";
            }

            var entry = new ActiveFxEntry
            {
                preset = key,
                root = null,
                official = true,
                filterBridgeVerb = verb
            };

            switch (verb)
            {
                case "gray":
                    var grayAmount = Mathf.Clamp01(official.companionFilterIntensity * intensity);
                    entry.filterChannels = FilterChannels.Gray;
                    entry.filterBridgeAmount = grayAmount;
                    filter.FilterCommand(
                        $"filter gray {grayAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    break;
                case "red":
                    var redAmount = Mathf.Clamp01(intensity);
                    entry.filterChannels = FilterChannels.Tint;
                    entry.filterBridgeAmount = redAmount;
                    entry.filterBridgeColor = Color.red;
                    filter.FilterCommand(
                        $"filter red {redAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    break;
                case "bg red":
                    var bgRedAmount = Mathf.Clamp01(intensity);
                    entry.filterChannels = FilterChannels.BgTint;
                    entry.filterBridgeAmount = bgRedAmount;
                    entry.filterBridgeColor = Color.red;
                    filter.FilterCommand(
                        $"filter bg red {bgRedAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    break;
                case "wave":
                    entry.filterChannels = FilterChannels.Wave;
                    entry.filterBridgeAmount = intensity;
                    filter.SetWave(intensity);
                    break;
                case "waveshort":
                    filter.PlayWaveShort(intensity);
                    break;
                case "tvnoise":
                    entry.filterChannels = FilterChannels.TvNoise;
                    entry.filterBridgeAmount = intensity;
                    filter.SetTvNoise(intensity);
                    break;
                case "sepia":
                    // Approximate the missing bundle with sepia and a soft vignette.
                    var sepiaAmount = Mathf.Clamp01(intensity);
                    var vigAmount = 0.35f * Mathf.Clamp(intensity, 0.05f, 5f);
                    entry.filterChannels = FilterChannels.Sepia | FilterChannels.Vignette;
                    entry.filterBridgeAmount = sepiaAmount;
                    entry.filterBridgeVignette = vigAmount;
                    filter.FilterCommand(
                        $"filter sepia {sepiaAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    filter.FilterCommand(
                        $"filter vignette {vigAmount.ToString("0.##", CultureInfo.InvariantCulture)} 0");
                    break;
                case "bg sepia":
                    entry.filterChannels = FilterChannels.BgSepia;
                    entry.filterBridgeAmount = intensity;
                    filter.SetBgSepia(intensity);
                    break;
                case "bg tint":
                    var bgTintColor = ParseFilterColor(official.filterColor);
                    entry.filterChannels = FilterChannels.BgTint;
                    entry.filterBridgeAmount = intensity;
                    entry.filterBridgeColor = bgTintColor;
                    filter.SetBgTint(bgTintColor, intensity);
                    break;
                case "flash":
                    // "filter flash" is the effect's own one-shot white-out; it already clamps
                    // its own intensity and restores the previous filter state afterwards.
                    filter.FilterCommand(
                        $"filter flash {Mathf.Clamp(intensity, 0.05f, 5f).ToString("0.##", CultureInfo.InvariantCulture)}");
                    break;
                default:
                    var tintColor = ParseFilterColor(official.filterColor);
                    entry.filterChannels = FilterChannels.Tint;
                    entry.filterBridgeAmount = intensity;
                    entry.filterBridgeColor = tintColor;
                    filter.SetTint(tintColor, intensity);
                    break;
            }

            // Filters own no GameObject; a marker entry keeps `fx hide <name>` symmetric.
            activeEntries[key] = entry;
            StartCompanionAudio(entry, official.officialName, key);

            debugConsole?.PrintLog(
                $"FX Show: <color=lime>{official.officialName}</color> (filter bridge: {verb})");
            return true;
        }

        private static Color ParseFilterColor(string hex)
        {
            if (!string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var color))
            {
                return color;
            }
            return Color.white;
        }

        private bool ShowTransitionBridge(OfficialFxCatalog.Entry official, string requested)
        {
            var controller = ResolveTransitionController();
            if (controller == null) return false;

            // The official prefab decides the half: *_In covers, *_Out reveals, and the plain
            // prefabs (UI_FX_CircleTransition, UI_FX_HorSwipe_LtoR, UI_FX_NoiseTransition, ...)
            // are the full 2.0 s in + out timeline.
            var direction = "full";
            if (official.officialName.EndsWith("_In", StringComparison.OrdinalIgnoreCase))
            {
                direction = "in";
            }
            else if (official.officialName.EndsWith("_Out", StringComparison.OrdinalIgnoreCase) ||
                     requested.EndsWith("_out", StringComparison.OrdinalIgnoreCase))
            {
                direction = "out";
            }

            var key = KeyFor(official.officialName);

            // Tear the previous bridge down first: DestroyEntry calls ClearBridge on it, which
            // would otherwise reset the overlay we are about to populate.
            DestroyEntry(key);

            // BgFxFactory owns no shader material for transitions; the controller applies the
            // mode to its own overlay, and the marker entry lets `fx hide` clean it up.
            controller.ApplyMode(official.transitionMode, direction);

            activeEntries[key] = new ActiveFxEntry
            {
                preset = key,
                root = null,
                official = true,
                transitionMode = official.transitionMode
            };

            debugConsole?.PrintLog(
                $"FX Show: <color=lime>{official.officialName}</color> (transition bridge: mode " +
                $"{official.transitionMode.ToString("0", CultureInfo.InvariantCulture)} {direction})");
            return true;
        }

        private static string KeyFor(string officialName)
        {
            if (officialName.StartsWith("UI_FX_BG_", StringComparison.OrdinalIgnoreCase))
            {
                return officialName.Substring("UI_FX_BG_".Length).ToLowerInvariant();
            }
            if (officialName.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
            {
                return officialName.Substring("UI_FX_".Length).ToLowerInvariant();
            }
            return officialName.ToLowerInvariant();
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
                case "snowstorm":
                    BuildSnowstorm(entry, intensity);
                    return true;
                case "underfire":
                    BuildUnderFire(entry, intensity, leftToRight: false);
                    return true;
                case "underfire_r":
                    BuildUnderFire(entry, intensity, leftToRight: true);
                    return true;
                case "scrolll":
                    BuildScrollLines(entry, intensity, Vector2.left);
                    return true;
                case "scrollr":
                    BuildScrollLines(entry, intensity, Vector2.right);
                    return true;
                case "scrollt":
                    BuildScrollLines(entry, intensity, Vector2.up);
                    return true;
                case "scrollb":
                    BuildScrollLines(entry, intensity, Vector2.down);
                    return true;
                case "wave":
                    return BuildFilterBridgeWave(entry, intensity, isShort: false);
                case "waveshort":
                    return BuildFilterBridgeWave(entry, intensity, isShort: true);
                case "tvnoise":
                    return BuildFilterBridgeTvNoise(entry, intensity);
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
            main.duration = 3.0f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(2.2f, 3.6f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.85f, 1.55f);
            main.startRotation = new ParticleSystem.MinMaxCurve(-0.20f, 0.20f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.316f, 0.316f, 0.90f),
                new Color(1.0f, 0.75f, 0.75f, 0.90f));
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(14f * intensity);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.position = new Vector3(0f, -2.5f, 0f);
            shape.scale = new Vector3(34f, 16f, 0.1f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);
            vel.y = new ParticleSystem.MinMaxCurve(1.6f, 3.0f);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.35f;
            noise.frequency = 0.35f;
            noise.scrollSpeed = 0.25f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            ApplyFadeColorOverLifetime(ps, 0.18f, 0.72f);
            ps.Play();

            // Expanding soft pink bokeh rings.
            var rings = CreateParticleSystem(entry, "LoveRings", "FX_TEX_SCN_Ring_02.png", additive: true);
            rings.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var rMain = rings.main;
            rMain.duration = 2.0f;
            rMain.loop = true;
            rMain.prewarm = true;
            rMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            rMain.startLifetime = new ParticleSystem.MinMaxCurve(2.0f, 4.0f);
            rMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            rMain.startSize = new ParticleSystem.MinMaxCurve(3.6f, 6.2f);
            rMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.56f, 0.74f, 0.26f),
                new Color(1.0f, 0.80f, 0.88f, 0.22f));
            rMain.maxParticles = 60;

            var rEmission = rings.emission;
            rEmission.enabled = true;
            rEmission.rateOverTime = new ParticleSystem.MinMaxCurve(3.5f * intensity);

            var rShape = rings.shape;
            rShape.enabled = true;
            rShape.shapeType = ParticleSystemShapeType.Box;
            rShape.position = new Vector3(0f, 1.5f, 0.1f);
            rShape.scale = new Vector3(32f, 16f, 0.1f);

            var rSize = rings.sizeOverLifetime;
            rSize.enabled = true;
            rSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.55f),
                new Keyframe(0.5f, 1.0f),
                new Keyframe(1f, 1.25f)));

            ApplyFadeColorOverLifetime(rings, 0.22f, 0.72f);
            rings.Play();
        }

        private void BuildShining(ActiveFxEntry entry, float intensity)
        {
            var ps = CreateParticleSystem(entry, "Stars", "FX_TEX_Flare_02_B.png", additive: true);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 2.0f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.1f, 0.35f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.85f, 1.9f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 0.5f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.906f, 0.70f, 1.0f),
                new Color(0.710f, 0.60f, 1.0f, 1.0f));
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(18f * intensity);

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

            // Side bokeh rings.
            var rings = CreateParticleSystem(entry, "ShineRings", "FX_TEX_SCN_Ring_02.png", additive: true);
            rings.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var rMain = rings.main;
            rMain.duration = 2.5f;
            rMain.loop = true;
            rMain.prewarm = true;
            rMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            rMain.startLifetime = new ParticleSystem.MinMaxCurve(2.0f, 3.0f);
            rMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            rMain.startSize = new ParticleSystem.MinMaxCurve(2.8f, 5.5f);
            rMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.95f, 0.80f, 0.25f),
                new Color(0.80f, 0.85f, 1.0f, 0.22f));
            rMain.maxParticles = 50;

            var rEmission = rings.emission;
            rEmission.enabled = true;
            rEmission.rateOverTime = new ParticleSystem.MinMaxCurve(3.5f * intensity);

            var rShape = rings.shape;
            rShape.enabled = true;
            rShape.shapeType = ParticleSystemShapeType.Box;
            rShape.position = new Vector3(0f, 0f, 0.1f);
            rShape.scale = new Vector3(34f, 18f, 0.1f);

            var rSize = rings.sizeOverLifetime;
            rSize.enabled = true;
            rSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.5f),
                new Keyframe(0.5f, 1.0f),
                new Keyframe(1f, 1.2f)));

            ApplyFadeColorOverLifetime(rings, 0.20f, 0.75f);
            rings.Play();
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

        private void BuildSnowstorm(ActiveFxEntry entry, float intensity)
        {
            // Derive alpha from luminance and soften the edges before stretching the snow texture.
            const TexturePrep snowPrep = TexturePrep.LuminanceAlpha | TexturePrep.RadialSoftEdge;

            var snowBack = CreateParticleSystem(entry, "SnowBack", "FX_TEX_Snow_06.png", additive: false, prep: snowPrep);
            snowBack.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var sbRenderer = snowBack.GetComponent<ParticleSystemRenderer>();
            if (sbRenderer != null)
            {
                sbRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                sbRenderer.lengthScale = 2.2f;
                sbRenderer.velocityScale = 0.03f;
                sbRenderer.sortingOrder = -2;
            }

            var sbMain = snowBack.main;
            sbMain.duration = 1.0f;
            sbMain.loop = true;
            sbMain.prewarm = true;
            sbMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            sbMain.startLifetime = new ParticleSystem.MinMaxCurve(0.85f, 1.20f);
            sbMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            sbMain.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.22f);
            sbMain.startColor = new Color(0.80f, 0.88f, 0.96f, 0.22f);
            sbMain.maxParticles = 900;

            var sbEmission = snowBack.emission;
            sbEmission.enabled = true;
            sbEmission.rateOverTime = new ParticleSystem.MinMaxCurve(70f * intensity);

            var sbShape = snowBack.shape;
            sbShape.enabled = true;
            sbShape.shapeType = ParticleSystemShapeType.Box;
            sbShape.position = new Vector3(20f, 12f, 0f);
            sbShape.scale = new Vector3(46f, 26f, 0.1f);

            var sbVel = snowBack.velocityOverLifetime;
            sbVel.enabled = true;
            sbVel.space = ParticleSystemSimulationSpace.Local;
            sbVel.x = new ParticleSystem.MinMaxCurve(-30f, -21f);
            sbVel.y = new ParticleSystem.MinMaxCurve(-13f, -8f);
            sbVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(snowBack, 0.12f, 0.82f);
            snowBack.Play();

            var snowFront = CreateParticleSystem(entry, "SnowFront", "FX_TEX_Snow_06.png", additive: false, prep: snowPrep);
            snowFront.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var sfRenderer = snowFront.GetComponent<ParticleSystemRenderer>();
            if (sfRenderer != null)
            {
                sfRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                sfRenderer.lengthScale = 2.8f;
                sfRenderer.velocityScale = 0.04f;
                sfRenderer.sortingOrder = 2;
            }

            var sfMain = snowFront.main;
            sfMain.duration = 1.0f;
            sfMain.loop = true;
            sfMain.prewarm = true;
            sfMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            sfMain.startLifetime = new ParticleSystem.MinMaxCurve(0.62f, 0.92f);
            sfMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            sfMain.startSize = new ParticleSystem.MinMaxCurve(0.20f, 0.40f);
            sfMain.startColor = new Color(0.92f, 0.96f, 1.0f, 0.30f);
            sfMain.maxParticles = 500;

            var sfEmission = snowFront.emission;
            sfEmission.enabled = true;
            sfEmission.rateOverTime = new ParticleSystem.MinMaxCurve(34f * intensity);

            var sfShape = snowFront.shape;
            sfShape.enabled = true;
            sfShape.shapeType = ParticleSystemShapeType.Box;
            sfShape.position = new Vector3(22f, 13f, -0.1f);
            sfShape.scale = new Vector3(42f, 24f, 0.1f);

            var sfVel = snowFront.velocityOverLifetime;
            sfVel.enabled = true;
            sfVel.space = ParticleSystemSimulationSpace.Local;
            sfVel.x = new ParticleSystem.MinMaxCurve(-44f, -33f);
            sfVel.y = new ParticleSystem.MinMaxCurve(-19f, -12f);
            sfVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(snowFront, 0.08f, 0.85f);
            snowFront.Play();

            // Soft round flakes on top of the stretched silk so the storm keeps real snowflake sparkle.
            var flakes = CreateParticleSystem(entry, "SnowFlakes", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            flakes.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var flRenderer = flakes.GetComponent<ParticleSystemRenderer>();
            if (flRenderer != null)
            {
                flRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                flRenderer.sortingOrder = 3;
            }

            var fMain = flakes.main;
            fMain.duration = 1.6f;
            fMain.loop = true;
            fMain.prewarm = true;
            fMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            fMain.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 1.9f);
            fMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            fMain.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
            fMain.startColor = new Color(0.96f, 0.99f, 1.0f, 0.75f);
            fMain.maxParticles = 400;

            var fEmission = flakes.emission;
            fEmission.enabled = true;
            fEmission.rateOverTime = new ParticleSystem.MinMaxCurve(26f * intensity);

            var fShape = flakes.shape;
            fShape.enabled = true;
            fShape.shapeType = ParticleSystemShapeType.Box;
            fShape.position = new Vector3(20f, 12f, -0.2f);
            fShape.scale = new Vector3(44f, 26f, 0.1f);

            var fVel = flakes.velocityOverLifetime;
            fVel.enabled = true;
            fVel.space = ParticleSystemSimulationSpace.Local;
            fVel.x = new ParticleSystem.MinMaxCurve(-26f, -18f);
            fVel.y = new ParticleSystem.MinMaxCurve(-11f, -7f);
            fVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(flakes, 0.10f, 0.80f);
            flakes.Play();

            // Soften the opaque sheet to hide the rectangle around the haze.
            var wind = CreateParticleSystem(entry, "WindHaze", "FX_TEX_SCN_Mist_01.png", additive: true,
                prep: TexturePrep.LuminanceAlpha | TexturePrep.RadialSoftEdge);
            wind.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var wRenderer = wind.GetComponent<ParticleSystemRenderer>();
            if (wRenderer != null)
            {
                wRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                wRenderer.sortingOrder = -3;
            }

            var wMain = wind.main;
            wMain.duration = 2.5f;
            wMain.loop = true;
            wMain.prewarm = true;
            wMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            wMain.startLifetime = new ParticleSystem.MinMaxCurve(2.2f, 3.4f);
            wMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            wMain.startSize = new ParticleSystem.MinMaxCurve(9f, 15f);
            wMain.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            wMain.startColor = new Color(0.72f, 0.80f, 0.90f, 0.10f);
            wMain.maxParticles = 90;

            var wEmission = wind.emission;
            wEmission.enabled = true;
            wEmission.rateOverTime = new ParticleSystem.MinMaxCurve(5f * intensity);

            var wShape = wind.shape;
            wShape.enabled = true;
            wShape.shapeType = ParticleSystemShapeType.Box;
            wShape.position = new Vector3(22f, 4f, 0.1f);
            wShape.scale = new Vector3(16f, 22f, 0.1f);

            var wVel = wind.velocityOverLifetime;
            wVel.enabled = true;
            wVel.space = ParticleSystemSimulationSpace.Local;
            wVel.x = new ParticleSystem.MinMaxCurve(-24f, -16f);
            wVel.y = new ParticleSystem.MinMaxCurve(-5f, -2f);
            wVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(wind, 0.30f, 0.70f);
            wind.Play();
        }

        private void BuildUnderFire(ActiveFxEntry entry, float intensity, bool leftToRight)
        {
            // Camera is orthographic size 10 at y = 10.8, so local Y 0 is screen centre and the dialogue
            // box covers roughly local -10 .. -3.9. The glow band therefore sits at local -4.2 (just above
            // the box) and the smoke/sparks rise from there, otherwise the effect hides behind the textbox.
            const float glowLocalY = -4.2f;

            var isRed = leftToRight; // UnderFire_R retains its red palette.
            var glowColor = isRed ? new Color(1.0f, 0.16f, 0.10f, 1f) : new Color(1.0f, 0.60f, 0.20f, 1f);
            var glowCore = isRed ? new Color(1.0f, 0.42f, 0.30f, 1f) : new Color(1.0f, 0.85f, 0.55f, 1f);
            var smokeColor = isRed ? new Color(0.36f, 0.07f, 0.05f, 1f) : new Color(0.55f, 0.40f, 0.24f, 1f);
            var sparkHot = isRed ? new Color(1.0f, 0.35f, 0.22f, 1f) : new Color(1.0f, 0.72f, 0.28f, 1f);
            var sparkCool = isRed ? new Color(0.85f, 0.10f, 0.06f, 1f) : new Color(1.0f, 0.94f, 0.68f, 1f);

            // --- Layer 1: breathing under-lighting band (always on, pulses). ---
            var glowWide = CreateParticleSystem(entry, "UnderGlowWide", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            glowWide.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var gwRenderer = glowWide.GetComponent<ParticleSystemRenderer>();
            if (gwRenderer != null)
            {
                gwRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                gwRenderer.sortingOrder = -1;
            }
            ConfigurePersistentGlow(glowWide, glowLocalY, glowColor, 0.42f, new Vector2(9f, 1.9f));

            var glowCorePs = CreateParticleSystem(entry, "UnderGlowCore", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            glowCorePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var gcRenderer = glowCorePs.GetComponent<ParticleSystemRenderer>();
            if (gcRenderer != null)
            {
                gcRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                gcRenderer.sortingOrder = 0;
            }
            ConfigurePersistentGlow(glowCorePs, glowLocalY + 0.35f, glowCore, 0.30f, new Vector2(3.4f, 0.8f));

            // --- Layer 2: rolling smoke bank, tinted warm (orange) or blood-red (red alert). ---
            var smokeBank = CreateParticleSystem(entry, "UnderSmoke", "FX_TEX_Smoke_01.png", additive: false);
            smokeBank.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var sbkRenderer = smokeBank.GetComponent<ParticleSystemRenderer>();
            if (sbkRenderer != null)
            {
                sbkRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                sbkRenderer.sortingOrder = 1;
            }

            var sbMain = smokeBank.main;
            sbMain.duration = 3.2f;
            sbMain.loop = true;
            sbMain.prewarm = true;
            sbMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            sbMain.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.6f);
            sbMain.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 0.9f);
            sbMain.startSize = new ParticleSystem.MinMaxCurve(3.0f, 5.2f);
            sbMain.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            sbMain.startColor = new Color(smokeColor.r, smokeColor.g, smokeColor.b, 0.55f);
            sbMain.gravityModifier = new ParticleSystem.MinMaxCurve(-0.05f);
            sbMain.maxParticles = 140;

            var sbkEmission = smokeBank.emission;
            sbkEmission.enabled = true;
            sbkEmission.rateOverTime = new ParticleSystem.MinMaxCurve(13f * intensity);

            var sbkShape = smokeBank.shape;
            sbkShape.enabled = true;
            sbkShape.shapeType = ParticleSystemShapeType.Box;
            sbkShape.position = new Vector3(0f, glowLocalY + 0.6f, 0f);
            sbkShape.scale = new Vector3(30f, 1.6f, 0.1f);

            var sbkVel = smokeBank.velocityOverLifetime;
            sbkVel.enabled = true;
            sbkVel.space = ParticleSystemSimulationSpace.Local;
            sbkVel.x = new ParticleSystem.MinMaxCurve(-1.6f, 1.6f);
            sbkVel.y = new ParticleSystem.MinMaxCurve(0.6f, 1.8f);
            sbkVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(smokeBank, 0.20f, 0.65f);
            smokeBank.Play();

            // --- Layer 3: continuous ember drift ---
            var embers = CreateParticleSystem(entry, "UnderEmbers", "FX_TEX_Spark_01.png", additive: true);
            embers.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var emRenderer = embers.GetComponent<ParticleSystemRenderer>();
            if (emRenderer != null)
            {
                emRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                emRenderer.lengthScale = 1.4f;
                emRenderer.velocityScale = 0.06f;
                emRenderer.sortingOrder = 2;
            }

            var emMain = embers.main;
            emMain.duration = 2.0f;
            emMain.loop = true;
            emMain.prewarm = true;
            emMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            emMain.startLifetime = new ParticleSystem.MinMaxCurve(0.9f, 1.8f);
            emMain.startSpeed = new ParticleSystem.MinMaxCurve(2.2f, 4.6f);
            emMain.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
            emMain.startColor = new ParticleSystem.MinMaxGradient(sparkHot, sparkCool);
            emMain.gravityModifier = new ParticleSystem.MinMaxCurve(-0.10f);
            emMain.maxParticles = 260;

            var emEmission = embers.emission;
            emEmission.enabled = true;
            emEmission.rateOverTime = new ParticleSystem.MinMaxCurve(24f * intensity);

            var emShape = embers.shape;
            emShape.enabled = true;
            emShape.shapeType = ParticleSystemShapeType.Box;
            emShape.position = new Vector3(0f, glowLocalY + 0.4f, 0f);
            emShape.scale = new Vector3(26f, 1.0f, 0.1f);

            var emVel = embers.velocityOverLifetime;
            emVel.enabled = true;
            emVel.space = ParticleSystemSimulationSpace.Local;
            emVel.x = new ParticleSystem.MinMaxCurve(-1.2f, 1.2f);
            emVel.y = new ParticleSystem.MinMaxCurve(0.4f, 1.6f);
            emVel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(embers, 0.08f, 0.55f);
            embers.Play();

            // --- Layer 4: sweeping impact volleys ---
            var smokePs = CreateParticleSystem(entry, "ImpactSmoke", "FX_TEX_Smoke_01.png", additive: false);
            smokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var smRenderer = smokePs.GetComponent<ParticleSystemRenderer>();
            if (smRenderer != null)
            {
                smRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                smRenderer.sortingOrder = 1;
            }

            var smMain = smokePs.main;
            smMain.duration = 1.0f;
            smMain.loop = false;
            smMain.playOnAwake = false;
            smMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
            smMain.customSimulationSpace = entry.root.transform;
            smMain.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 0.8f);
            smMain.startSpeed = new ParticleSystem.MinMaxCurve(1.6f, 3.6f);
            smMain.startSize = new ParticleSystem.MinMaxCurve(3.0f, 5.0f);
            smMain.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            smMain.startColor = new Color(smokeColor.r, smokeColor.g, smokeColor.b, 0.80f);
            smMain.gravityModifier = new ParticleSystem.MinMaxCurve(-0.14f);
            smMain.maxParticles = 260;

            var smEmission = smokePs.emission;
            smEmission.enabled = false;
            var smShape = smokePs.shape;
            smShape.enabled = true;
            smShape.shapeType = ParticleSystemShapeType.Cone;
            smShape.angle = 35f;
            smShape.radius = 0.45f;
            smShape.rotation = new Vector3(-90f, 0f, 0f);

            var smSize = smokePs.sizeOverLifetime;
            smSize.enabled = true;
            smSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.45f),
                new Keyframe(0.4f, 1.0f),
                new Keyframe(1f, 1.35f)));
            ApplyFadeColorOverLifetime(smokePs, 0.08f, 0.60f);

            var sparkPs = CreateParticleSystem(entry, "ImpactSparks", "FX_TEX_Spark_01.png", additive: true);
            sparkPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var spRenderer = sparkPs.GetComponent<ParticleSystemRenderer>();
            if (spRenderer != null)
            {
                spRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                spRenderer.lengthScale = 2.2f;
                spRenderer.velocityScale = 0.12f;
                spRenderer.sortingOrder = 2;
            }

            var spMain = sparkPs.main;
            spMain.duration = 1.0f;
            spMain.loop = false;
            spMain.playOnAwake = false;
            spMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
            spMain.customSimulationSpace = entry.root.transform;
            spMain.startLifetime = new ParticleSystem.MinMaxCurve(0.28f, 0.55f);
            spMain.startSpeed = new ParticleSystem.MinMaxCurve(10f, 22f);
            spMain.startSize = new ParticleSystem.MinMaxCurve(0.30f, 0.62f);
            spMain.startColor = new ParticleSystem.MinMaxGradient(sparkHot, sparkCool);
            spMain.gravityModifier = new ParticleSystem.MinMaxCurve(1.5f);
            spMain.maxParticles = 400;

            var spEmission = sparkPs.emission;
            spEmission.enabled = false;
            var spShape = sparkPs.shape;
            spShape.enabled = true;
            spShape.shapeType = ParticleSystemShapeType.Cone;
            spShape.angle = 42f;
            spShape.radius = 0.25f;
            spShape.rotation = new Vector3(-90f, 0f, 0f);
            ApplyFadeColorOverLifetime(sparkPs, 0.05f, 0.70f);

            var flashPs = CreateParticleSystem(entry, "ImpactFlash", "FX_TEX_Circle_Glow_01_A.png", additive: true);
            flashPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var flRenderer = flashPs.GetComponent<ParticleSystemRenderer>();
            if (flRenderer != null)
            {
                flRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                flRenderer.sortingOrder = 3;
            }

            var flMain = flashPs.main;
            flMain.duration = 0.5f;
            flMain.loop = false;
            flMain.playOnAwake = false;
            flMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
            flMain.customSimulationSpace = entry.root.transform;
            flMain.startLifetime = new ParticleSystem.MinMaxCurve(0.14f, 0.22f);
            flMain.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            flMain.startSize = new ParticleSystem.MinMaxCurve(3.2f, 5.0f);
            flMain.startColor = new Color(glowCore.r, glowCore.g, glowCore.b, 0.85f);
            flMain.maxParticles = 96;

            var flEmission = flashPs.emission;
            flEmission.enabled = false;
            var flShape = flashPs.shape;
            flShape.enabled = false;
            ApplyFadeColorOverLifetime(flashPs, 0.05f, 0.45f);

            entry.coroutine = StartCoroutine(UnderFireSweepCoroutine(entry, smokePs, sparkPs, flashPs, glowWide, glowCorePs, glowLocalY, intensity, leftToRight));
        }

        /// <summary>Always-on under-lighting glow: one persistent particle that breathes via size/colour.</summary>
        /// <summary>
        /// Builds one long-lived elliptical glow particle (a wide ground band). The caller drives the
        /// breathing pulse by scaling the returned transform in the sweep coroutine.
        /// </summary>
        private IEnumerator UnderFireSweepCoroutine(
            ActiveFxEntry entry,
            ParticleSystem smokePs,
            ParticleSystem sparkPs,
            ParticleSystem flashPs,
            ParticleSystem glowWide,
            ParticleSystem glowCore,
            float glowLocalY,
            float intensity,
            bool leftToRight)
        {
            const float sweepDuration = 1.05f;
            const float pauseBetweenVolleys = 0.45f;
            var hitInterval = Mathf.Clamp(0.085f / Mathf.Max(0.4f, intensity), 0.04f, 0.16f);
            var sweepWidth = 30f;

            // Breathing under-lighting: additive glow area drives the perceived brightness pulse.
            var glowPhase = 0f;
            var baseWide = new Vector3(9f, 1.9f, 1f);
            var baseCore = new Vector3(3.4f, 0.8f, 1f);

            while (entry.root != null && smokePs != null && sparkPs != null && flashPs != null)
            {
                var startX = leftToRight ? -sweepWidth * 0.5f : sweepWidth * 0.5f;
                var endX = -startX;
                var elapsed = 0f;
                var nextHit = 0f;

                while (elapsed < sweepDuration && entry.root != null)
                {
                    if (glowWide != null)
                    {
                        glowPhase += Time.deltaTime * 2.1f;
                        var breath = 0.5f + 0.5f * Mathf.Sin(glowPhase);
                        var wideScale = 0.92f + 0.16f * breath;
                        var coreScale = 0.88f + 0.26f * breath;
                        glowWide.transform.localScale = baseWide * wideScale;
                        if (glowCore != null)
                        {
                            glowCore.transform.localScale = baseCore * coreScale;
                        }
                    }

                    if (elapsed >= nextHit)
                    {
                        var t = Mathf.Clamp01(elapsed / sweepDuration);
                        var x = Mathf.Lerp(startX, endX, t) + UnityEngine.Random.Range(-0.8f, 0.8f);
                        var y = glowLocalY + UnityEngine.Random.Range(0.0f, 0.9f);
                        var pos = new Vector3(x, y, 0f);

                        smokePs.transform.localPosition = pos;
                        sparkPs.transform.localPosition = pos;
                        flashPs.transform.localPosition = pos;

                        smokePs.Emit(UnityEngine.Random.Range(2, 4));
                        sparkPs.Emit(UnityEngine.Random.Range(9, 16));
                        flashPs.Emit(1);

                        nextHit += hitInterval;
                    }

                    elapsed += Time.deltaTime;
                    yield return null;
                }

                yield return new WaitForSeconds(pauseBetweenVolleys);
            }
        }

        private static ParticleSystem ConfigurePersistentGlow(ParticleSystem ps, float localY, Color color, float intensity, Vector2 size)
        {
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 600f;
            main.loop = false;
            main.prewarm = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(600f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize3D = true;
            main.startSizeX = new ParticleSystem.MinMaxCurve(size.x);
            main.startSizeY = new ParticleSystem.MinMaxCurve(size.y);
            main.startSizeZ = new ParticleSystem.MinMaxCurve(0.001f);
            main.startColor = new Color(color.r, color.g, color.b, intensity);
            main.maxParticles = 4;

            var emission = ps.emission;
            emission.enabled = false;

            var shape = ps.shape;
            shape.enabled = false;

            ps.transform.localPosition = new Vector3(0f, localY, 0f);

            ps.Emit(new ParticleSystem.EmitParams
            {
                position = Vector3.zero,
                startColor = new Color(color.r, color.g, color.b, intensity),
                startLifetime = 600f
            }, 1);

            var vel = ps.velocityOverLifetime;
            vel.enabled = false;
            var sizeOver = ps.sizeOverLifetime;
            sizeOver.enabled = false;
            var rot = ps.rotationOverLifetime;
            rot.enabled = false;
            var noise = ps.noise;
            noise.enabled = false;

            // Play() without an emitter only advances the single long-lived particle; without it the
            // emitted particle would be simulated but never rendered.
            ps.Play();
            return ps;
        }

        private void BuildScrollLines(ActiveFxEntry entry, float intensity, Vector2 direction)
        {
            // High-speed directional streaks along the borders.
            // The sheet is opaque RGB stripes, and the stripe bands run right up to the texture border, so
            // luminance alpha alone would leave a blunt vertical cut; the trailing edge gets a fade as well.
            var speedMult = Mathf.Clamp(intensity, 0.35f, 3.0f);
            var isHorizontal = Mathf.Abs(direction.x) >= Mathf.Abs(direction.y);
            var sign = isHorizontal ? Mathf.Sign(direction.x) : Mathf.Sign(direction.y);

            var streakPrep = TexturePrep.LuminanceAlpha;
            if (isHorizontal)
            {
                // Streaks travel along X, so their tail is the edge they are leaving behind.
                streakPrep |= sign > 0f ? TexturePrep.HorizontalFadeLeft : TexturePrep.HorizontalFadeRight;
            }
            else
            {
                streakPrep |= sign > 0f ? TexturePrep.VerticalFadeBottom : TexturePrep.VerticalFadeTop;
            }

            var ps = CreateParticleSystem(entry, "ScrollStreaks", "FX_TEX_Speed_line_13a.png", additive: true, prep: streakPrep);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var psRenderer = ps.GetComponent<ParticleSystemRenderer>();
            if (psRenderer != null)
            {
                psRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                psRenderer.lengthScale = 5.5f;
                psRenderer.velocityScale = 0.08f;
            }

            var main = ps.main;
            main.duration = 1.0f;
            main.loop = true;
            main.prewarm = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.42f / speedMult, 0.72f / speedMult);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.32f, 0.82f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.934f, 0.934f, 0.934f, 0.55f),
                new Color(1.0f, 1.0f, 1.0f, 0.85f));
            main.maxParticles = 400;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(48f * speedMult);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            if (isHorizontal)
            {
                shape.position = new Vector3(-sign * 19f, 0f, 0f);
                shape.scale = new Vector3(4f, 22f, 0.1f);
            }
            else
            {
                shape.position = new Vector3(0f, -sign * 12f, 0f);
                shape.scale = new Vector3(38f, 4f, 0.1f);
            }

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            var baseSpeed = 48f * speedMult;
            if (isHorizontal)
            {
                vel.x = new ParticleSystem.MinMaxCurve(sign * baseSpeed * 0.85f, sign * baseSpeed * 1.35f);
                vel.y = new ParticleSystem.MinMaxCurve(0f, 0f);
            }
            else
            {
                vel.x = new ParticleSystem.MinMaxCurve(0f, 0f);
                vel.y = new ParticleSystem.MinMaxCurve(sign * baseSpeed * 0.75f, sign * baseSpeed * 1.25f);
            }
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            ApplyFadeColorOverLifetime(ps, 0.12f, 0.82f);
            ps.Play();
        }

        private bool BuildFilterBridgeWave(ActiveFxEntry entry, float intensity, bool isShort)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return false;

            var clamped = Mathf.Clamp01(intensity * 0.75f);
            if (isShort)
            {
                filter.PlayWaveShort(Mathf.Clamp01(intensity * 0.85f));
            }
            else
            {
                filter.SetWave(clamped, 0.25f);
                entry.onDestroyCleanup = () =>
                {
                    if (screenFilterEffect != null) screenFilterEffect.SetWave(0f, 0.25f);
                };
            }

            return true;
        }

        private bool BuildFilterBridgeTvNoise(ActiveFxEntry entry, float intensity)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return false;

            filter.SetTvNoise(Mathf.Clamp01(intensity * 0.75f), 0.15f);
            entry.onDestroyCleanup = () =>
            {
                if (screenFilterEffect != null) screenFilterEffect.SetTvNoise(0f, 0.15f);
            };
            return true;
        }

        private ScreenFilterEffect ResolveScreenFilterEffect()
        {
            if (screenFilterEffect == null)
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    screenFilterEffect = cam.GetComponent<ScreenFilterEffect>();
                }
            }
            return screenFilterEffect;
        }

        private ParticleSystem CreateParticleSystem(ActiveFxEntry entry, string childName, string textureFileName, bool additive)
        {
            return CreateParticleSystem(entry, childName, textureFileName, additive, TexturePrep.None);
        }

        private ParticleSystem CreateParticleSystem(ActiveFxEntry entry, string childName, string textureFileName, bool additive, TexturePrep prep)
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
                    mat.mainTexture = GetOrLoadTexture(textureFileName, mat, prep);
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
            return GetOrLoadTexture(fileName, targetMaterial, TexturePrep.None);
        }

        private Texture2D GetOrLoadTexture(string fileName, Material targetMaterial, TexturePrep prep)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return GetFallbackTexture();
            }

            var cacheKey = prep == TexturePrep.None ? fileName : fileName + "#" + prep;
            if (textureCache.TryGetValue(cacheKey, out var cached) && cached != null)
            {
                return cached;
            }

            if (!string.IsNullOrEmpty(effectDataPath))
            {
                if (!SafePathResolver.TryResolveMedia(effectDataPath, fileName, out var requestUri, out var localFile, out var pathError))
                {
                    debugConsole?.PrintLog($"<color=yellow>FX texture path rejected ({fileName}): {pathError}</color>");
                    return GetFallbackTexture();
                }

                if (SafePathResolver.IsHttpRoot(effectDataPath) || string.IsNullOrEmpty(localFile))
                {
                    if (targetMaterial != null)
                    {
                        if (!pendingTextureMaterials.TryGetValue(cacheKey, out var list))
                        {
                            list = new List<Material>();
                            pendingTextureMaterials[cacheKey] = list;
                        }
                        list.Add(targetMaterial);
                    }

                    if (prep != TexturePrep.None)
                    {
                        pendingTexturePrep[cacheKey] = prep;
                    }

                    if (!loadingWebTextures.Contains(cacheKey))
                    {
                        loadingWebTextures.Add(cacheKey);
                        var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(TextureRegistryScope);
                        var routine = StartCoroutine(LoadWebTextureCoroutine(fileName, cacheKey, requestUri, pathVersion, scopeVersion));
                        webLoadCoroutines.Add(routine);
                    }

                    return GetFallbackTexture();
                }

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
                            ApplyTexturePrep(tex, prep);
                            textureCache[cacheKey] = tex;
                            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(TextureRegistryScope, cacheKey, tex);
                            return tex;
                        }
                        RuntimeAssetRegistry.DestroyUnityObject(tex);
                    }
                    catch (Exception e)
                    {
                        debugConsole?.PrintLog($"<color=yellow>FX texture load failed ({fileName}): {e.Message}</color>");
                    }
                }
            }

            return GetFallbackTexture();
        }

        /// <summary>
        /// Official BA FX sheets routinely ship as opaque RGB (alpha = 255 everywhere) or RGB-only,
        /// relying on the material's blend mode instead of the alpha channel. Loaded as plain RGBA
        /// particles those become solid white blocks, so alpha is derived from luminance here and an
        /// optional edge falloff removes the visible texture-quad boundaries.
        /// </summary>
        private static void ApplyTexturePrep(Texture2D tex, TexturePrep prep)
        {
            if (tex == null || prep == TexturePrep.None) return;

            Color32[] pixels;
            try
            {
                pixels = tex.GetPixels32();
            }
            catch (Exception)
            {
                return;
            }

            if (pixels == null || pixels.Length == 0) return;

            var deriveAlpha = false;
            if ((prep & TexturePrep.LuminanceAlpha) != 0)
            {
                var opaque = true;
                for (var i = 0; i < pixels.Length; i++)
                {
                    if (pixels[i].a < 245)
                    {
                        opaque = false;
                        break;
                    }
                }
                deriveAlpha = opaque;
            }

            var width = tex.width;
            var height = tex.height;

            for (var y = 0; y < height; y++)
            {
                var v = (y + 0.5f) / height;
                for (var x = 0; x < width; x++)
                {
                    var idx = y * width + x;
                    var c = pixels[idx];

                    if (deriveAlpha)
                    {
                        // Perceptual luminance drives the mask; the black/empty regions become transparent.
                        var luma = (0.299f * c.r + 0.587f * c.g + 0.114f * c.b) / 255f;
                        var a = Mathf.Clamp01((luma - 0.04f) / 0.96f);
                        c.a = (byte)Mathf.RoundToInt(Mathf.Clamp01(a * (c.a / 255f)) * 255f);
                    }

                    var u = (x + 0.5f) / width;

                    if ((prep & TexturePrep.RadialSoftEdge) != 0)
                    {
                        var dx = (u - 0.5f) / 0.5f;
                        var dy = (v - 0.5f) / 0.5f;
                        var dist = Mathf.Sqrt(dx * dx + dy * dy);
                        var falloff = Mathf.Clamp01(Mathf.Pow(Mathf.Clamp01(1f - dist), 1.6f));
                        c.a = (byte)Mathf.RoundToInt(c.a * falloff);
                    }

                    if ((prep & TexturePrep.HorizontalFade) != 0)
                    {
                        var fade = Mathf.Clamp01(Mathf.Min(u / 0.22f, (1f - u) / 0.22f));
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, fade));
                    }

                    if ((prep & TexturePrep.VerticalFade) != 0)
                    {
                        var fade = Mathf.Clamp01(Mathf.Min(v / 0.22f, (1f - v) / 0.22f));
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, fade));
                    }

                    if ((prep & TexturePrep.HorizontalFadeLeft) != 0)
                    {
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u / 0.30f)));
                    }

                    if ((prep & TexturePrep.HorizontalFadeRight) != 0)
                    {
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((1f - u) / 0.30f)));
                    }

                    if ((prep & TexturePrep.VerticalFadeBottom) != 0)
                    {
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(v / 0.30f)));
                    }

                    if ((prep & TexturePrep.VerticalFadeTop) != 0)
                    {
                        c.a = (byte)Mathf.RoundToInt(c.a * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((1f - v) / 0.30f)));
                    }

                    pixels[idx] = c;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
        }

        private IEnumerator LoadWebTextureCoroutine(
            string fileName,
            string cacheKey,
            string requestUri,
            int expectedPathVersion,
            int expectedScopeVersion)
        {
            using (var req = UnityWebRequestTexture.GetTexture(requestUri))
            {
                yield return req.SendWebRequest();

                loadingWebTextures.Remove(cacheKey);

                if (expectedPathVersion != pathVersion ||
                    !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(TextureRegistryScope, expectedScopeVersion))
                {
                    pendingTextureMaterials.Remove(cacheKey);
                    pendingTexturePrep.Remove(cacheKey);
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
                        if (pendingTexturePrep.TryGetValue(cacheKey, out var webPrep))
                        {
                            ApplyTexturePrep(tex, webPrep);
                            pendingTexturePrep.Remove(cacheKey);
                        }
                        textureCache[cacheKey] = tex;
                        RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(TextureRegistryScope, cacheKey, tex);

                        if (pendingTextureMaterials.TryGetValue(cacheKey, out var mats))
                        {
                            foreach (var mat in mats)
                            {
                                if (mat != null)
                                {
                                    mat.mainTexture = tex;
                                }
                            }
                            pendingTextureMaterials.Remove(cacheKey);
                        }
                        yield break;
                    }
                }

                pendingTextureMaterials.Remove(cacheKey);
                pendingTexturePrep.Remove(cacheKey);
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
            activeEntries.Remove(preset);

            if (entry.coroutine != null)
            {
                StopCoroutine(entry.coroutine);
                entry.coroutine = null;
            }

            entry.onDestroyCleanup?.Invoke();
            entry.onDestroyCleanup = null;

            if (!string.IsNullOrEmpty(entry.fxAudioKey))
            {
                ResolveSoundFactory()?.StopFxAudio(entry.fxAudioKey);
                entry.fxAudioKey = null;
            }

            // Official bundle instances: the renderer still points at the cloned materials, so
            // the root has to go first - destroying the material while a live renderer holds it
            // leaves the renderer reading a freed object for one frame.
            if (entry.root != null)
            {
                Destroy(entry.root);
                entry.root = null;
            }

            foreach (var mat in entry.materials)
            {
                if (mat != null)
                {
                    Destroy(mat);
                }
            }
            entry.materials.Clear();

            // Transition-bridge entries own no GameObject; hand the overlay back to the controller
            // only if no other active transition-bridge FX remains.
            if (entry.transitionMode >= 0f)
            {
                var hasOtherTransition = false;
                foreach (var remaining in activeEntries.Values)
                {
                    if (remaining != null && remaining.transitionMode >= 0f)
                    {
                        hasOtherTransition = true;
                        break;
                    }
                }
                if (!hasOtherTransition)
                {
                    ResolveTransitionController()?.ClearBridge();
                }
            }

            if (entry.filterChannels != FilterChannels.None)
            {
                ReconcileFilterChannels(entry.filterChannels);
            }
        }

        private void ReconcileFilterChannels(FilterChannels releasedChannels)
        {
            var filter = ResolveScreenFilterEffect();
            if (filter == null) return;

            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.Gray);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.Sepia);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.Vignette);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.Tint);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.Wave);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.TvNoise);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.BgGray);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.BgSepia);
            ReconcileSingleFilterChannel(filter, releasedChannels, FilterChannels.BgTint);
        }

        private void ReconcileSingleFilterChannel(ScreenFilterEffect filter, FilterChannels releasedChannels, FilterChannels channel)
        {
            if ((releasedChannels & channel) == 0) return;

            ActiveFxEntry remainingOwner = null;
            foreach (var candidate in activeEntries.Values)
            {
                if (candidate != null && (candidate.filterChannels & channel) != 0)
                {
                    remainingOwner = candidate;
                }
            }

            if (remainingOwner != null)
            {
                ApplyFilterChannelFromEntry(filter, channel, remainingOwner);
            }
            else
            {
                ResetFilterChannel(filter, channel);
            }
        }

        private static void ApplyFilterChannelFromEntry(ScreenFilterEffect filter, FilterChannels channel, ActiveFxEntry owner)
        {
            switch (channel)
            {
                case FilterChannels.Gray:
                    filter.FilterCommand($"filter gray {owner.filterBridgeAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    break;
                case FilterChannels.Sepia:
                    filter.FilterCommand($"filter sepia {owner.filterBridgeAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    break;
                case FilterChannels.Vignette:
                    filter.FilterCommand($"filter vignette {owner.filterBridgeVignette.ToString("0.##", CultureInfo.InvariantCulture)} 0");
                    break;
                case FilterChannels.Tint:
                    if (string.Equals(owner.filterBridgeVerb, "red", StringComparison.OrdinalIgnoreCase))
                    {
                        filter.FilterCommand($"filter red {owner.filterBridgeAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    }
                    else
                    {
                        filter.SetTint(owner.filterBridgeColor, owner.filterBridgeAmount, 0f);
                    }
                    break;
                case FilterChannels.Wave:
                    filter.SetWave(owner.filterBridgeAmount, 0f);
                    break;
                case FilterChannels.TvNoise:
                    filter.SetTvNoise(owner.filterBridgeAmount, 0f);
                    break;
                case FilterChannels.BgGray:
                    filter.SetBgGray(owner.filterBridgeAmount, 0f);
                    break;
                case FilterChannels.BgSepia:
                    filter.SetBgSepia(owner.filterBridgeAmount, 0f);
                    break;
                case FilterChannels.BgTint:
                    if (string.Equals(owner.filterBridgeVerb, "bg red", StringComparison.OrdinalIgnoreCase))
                    {
                        filter.FilterCommand($"filter bg red {owner.filterBridgeAmount.ToString("0.####", CultureInfo.InvariantCulture)} 0");
                    }
                    else
                    {
                        filter.SetBgTint(owner.filterBridgeColor, owner.filterBridgeAmount, 0f);
                    }
                    break;
            }
        }

        private static void ResetFilterChannel(ScreenFilterEffect filter, FilterChannels channel)
        {
            switch (channel)
            {
                case FilterChannels.Gray:
                    filter.FilterCommand("filter gray 0 0");
                    break;
                case FilterChannels.Sepia:
                    filter.FilterCommand("filter sepia 0 0");
                    break;
                case FilterChannels.Vignette:
                    filter.FilterCommand("filter vignette 0 0");
                    break;
                case FilterChannels.Tint:
                    filter.SetTint(Color.red, 0f, 0f);
                    break;
                case FilterChannels.Wave:
                    filter.SetWave(0f, 0f);
                    break;
                case FilterChannels.TvNoise:
                    filter.SetTvNoise(0f, 0f);
                    break;
                case FilterChannels.BgGray:
                    filter.SetBgGray(0f, 0f);
                    break;
                case FilterChannels.BgSepia:
                    filter.SetBgSepia(0f, 0f);
                    break;
                case FilterChannels.BgTint:
                    filter.SetBgTint(Color.red, 0f, 0f);
                    break;
            }
        }

        private static void DestroyOwnedMaterial(Material mat)
        {
            if (mat != null)
            {
                UnityEngine.Object.Destroy(mat);
            }
        }

        private ActiveFxEntry GetEntry(string preset)
        {
            if (preset == null) return null;
            return activeEntries.TryGetValue(preset, out var entry) ? entry : null;
        }

        private TransitionController ResolveTransitionController()
        {
            if (transitionControllerCache != null) return transitionControllerCache;
            transitionControllerCache = GetComponent<TransitionController>() ??
                                       GetComponentInParent<TransitionController>();
            return transitionControllerCache;
        }

        private SoundFactory ResolveSoundFactory()
        {
            if (soundFactory == null)
            {
                soundFactory = FindObjectOfType<SoundFactory>(true);
            }
            return soundFactory;
        }

        private void HandleAudioCommand(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var mode = tokens[2].Trim().ToLowerInvariant();
            if (mode == "off" || mode == "false" || mode == "0" || mode == "mute")
            {
                fxAudioEnabled = false;
                ResolveSoundFactory()?.StopBgFxAudio();
                debugConsole?.PrintLog("FX Audio: <color=yellow>off</color>");
            }
            else if (mode == "on" || mode == "true" || mode == "1" || mode == "unmute")
            {
                fxAudioEnabled = true;
                debugConsole?.PrintLog("FX Audio: <color=lime>on</color>");
            }
        }

        private void StartCompanionAudio(ActiveFxEntry entry, string officialName, string audioKey)
        {
            if (!fxAudioEnabled || entry == null || string.IsNullOrEmpty(officialName)) return;
            if (!BundleLoader.TryGetFxAudio(officialName, out var clipName, out var loop, out var volume)) return;

            var sound = ResolveSoundFactory();
            if (sound == null) return;

            var key = string.IsNullOrEmpty(audioKey) ? KeyFor(officialName) : audioKey;
            entry.fxAudioKey = key;
            // Resolve before PlayFxAudio so a cached legacy clip cannot mask a primary on disk.
            if (LegacyFxAudioNames.Contains(officialName) && IsMissingFxClip(clipName))
                clipName = officialName.Equals("UI_FX_BG_Fire", StringComparison.OrdinalIgnoreCase)
                    ? officialName + "_L" : officialName;
            sound.PlayFxAudio(key, clipName, loop, volume);
        }

        private bool IsMissingFxClip(string clipName)
        {
            if (string.IsNullOrEmpty(soundEffectDataPath) || SafePathResolver.IsHttpRoot(soundEffectDataPath))
                return false;

            // Match SoundFactory's local SoundEffect candidates across Extra and Data.
            foreach (var extension in new[] { "", ".wav", ".ogg", ".mp3" })
            {
                if (!SafePathResolver.TryResolveMedia(soundEffectDataPath, clipName + extension,
                        out _, out var path, out _) || File.Exists(path)) return false;
            }
            return true;
        }

        private void ClearTextureCache()
        {
            RuntimeAssetRegistry.Shared.ClearScope(TextureRegistryScope);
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
            return NormalizePreset(raw, out _);
        }

        private static string NormalizePreset(string raw, out float impliedIntensity)
        {
            impliedIntensity = 0f;
            if (string.IsNullOrEmpty(raw)) return null;
            var key = raw.Trim().ToLowerInvariant();
            if (key.StartsWith("ui_fx_", StringComparison.Ordinal))
            {
                key = key.Substring(6);
            }
            if (key.StartsWith("bg_", StringComparison.Ordinal))
            {
                key = key.Substring(3);
            }

            // Support official BA speed-suffixed scroll names like BG_ScrollL_0.5 / BG_ScrollR_1.5
            if (key.StartsWith("scrolll_", StringComparison.Ordinal) ||
                key.StartsWith("scrollr_", StringComparison.Ordinal) ||
                key.StartsWith("scrollt_", StringComparison.Ordinal) ||
                key.StartsWith("scrollb_", StringComparison.Ordinal))
            {
                var sep = key.IndexOf('_');
                if (sep > 0 && TryParseFloat(key.Substring(sep + 1), out var parsedSpeed))
                {
                    impliedIntensity = parsedSpeed;
                }
                return key.Substring(0, sep);
            }

            switch (key)
            {
                case "cherry":
                case "sakura":
                case "cherryblossom":
                case "cherryblossom_fly":
                case "cherryblossom_fly_sound":
                    return "cherry";
                case "ash":
                case "ashblack":
                case "ash_black":
                    return "ash";
                case "ashred":
                case "ash_red":
                case "embers":
                    return "ashred";
                case "fire":
                    return "fire";
                case "fireworks":
                case "fireworks_l_bgoff_01":
                case "fireworks_l_bgoff_02":
                    return "fireworks";
                case "love":
                case "love_l":
                case "love_l_bgoff":
                case "heart":
                    return "love";
                case "shining":
                case "shining_l":
                case "shining_l_bgoff":
                case "star":
                    return "shining";
                case "bubble":
                    return "bubble";
                case "mist":
                case "mist_l":
                    return "mist";
                case "sandstorm":
                case "sandstorm_l":
                    return "sandstorm";
                case "snowstorm":
                case "snowstorm_sound":
                case "snowstorm2_sound":
                    return "snowstorm";
                case "underfire":
                    return "underfire";
                case "underfire_r":
                    return "underfire_r";
                case "scrolll":
                case "scroll_l":
                    return "scrolll";
                case "scrollr":
                case "scroll_r":
                    return "scrollr";
                case "scrollt":
                case "scroll_t":
                    return "scrollt";
                case "scrollb":
                case "scroll_b":
                    return "scrollb";
                case "wave":
                case "wave_f":
                    return "wave";
                case "waveshort":
                case "waveshort_f":
                    return "waveshort";
                case "tvnoise":
                case "tvnoise_sound":
                    return "tvnoise";
                default:
                    return null;
            }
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

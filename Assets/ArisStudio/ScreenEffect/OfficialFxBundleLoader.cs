using System;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ArisStudio.ScreenEffect
{
    /// <summary>
    /// Loads the original (official) UI_FX_* effect prefabs straight out of the shipped
    /// AssetBundles, then rewrites every material onto the six Built-in DSFX shaders.
    ///
    /// Two jobs, both measured from the shipped data rather than guessed:
    ///  - Bundle bookkeeping: manifest.json -> prefab entry -> dependency bundles -> AssetBundle.
    ///  - Translation: BA's world-space particle prefabs are authored on a 1600-unit-tall
    ///    reference screen. ArisStudio's orthographic camera has size 10, i.e. a 20-unit
    ///    tall viewport, so a root scale of 20 / 1600 = 0.0125 lands them 1:1.
    /// </summary>
    public class OfficialFxBundleLoader
    {
        /// <summary>Height in BA world units of the reference screen the prefabs were built against.</summary>
        public const float ReferenceViewportHeight = 1600f;


        // ---------------------------------------------------------------- manifest model
        // JsonUtility needs concrete [Serializable] types; the manifest is a plain object.
        [Serializable]
        public sealed class Manifest
        {
            public string version;
            public string[] sharedDependencyBundles = Array.Empty<string>();
            public PrefabEntry[] prefabs = Array.Empty<PrefabEntry>();
        }

        [Serializable]
        public sealed class PrefabEntry
        {
            public string name;
            public string bundle;
            public string assetPath;
            public string[] dependencies = Array.Empty<string>();
        }

        [Serializable]
        private sealed class FxMetadata
        {
            public int version;
            public PrefabMetadata[] prefabs;
        }

        [Serializable]
        private sealed class PrefabMetadata
        {
            public string name;
            public string bundle;
            public bool wholeAboveAll;
            public NodeMetadata[] nodes;
            public bool audioResolved;
            public AudioMetadata audio;
        }

        [Serializable]
        private sealed class AudioMetadata
        {
            public string clipName;
            public bool loop;
            public float volume;
            public float pitch; // Retained for metadata fidelity. FX playback stays at pitch 1.
        }

        [Serializable]
        private sealed class NodeMetadata
        {
            public int[] indices;
            public string band;
        }
        private sealed class LoadedPrefab
        {
            public string name;
            public string bundleFile;
            public string assetPath;
            public string[] dependencies = Array.Empty<string>();
            public bool bundleResolved;   // false when the .bundle file was not on disk
        }

        // ---------------------------------------------------------------- state
        private readonly Dictionary<string, AssetBundle> bundleCache =
            new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LoadedPrefab> prefabLookup =
            new Dictionary<string, LoadedPrefab>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> aliasLookup =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> reportedMissingBundles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> reportedUnknownShaders =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, Mesh> vertexColorMeshCache =
            new Dictionary<int, Mesh>();

        private readonly object metadataLock = new object();
        private readonly Dictionary<string, PrefabMetadata> prefabMetadata =
            new Dictionary<string, PrefabMetadata>(StringComparer.OrdinalIgnoreCase);
        private string metadataRoot;
        private string metadataPath;
        private DateTime metadataWriteTime;
        private long nextMetadataCheck;
        private string bundleRoot;
        private bool manifestLoaded;
        private bool manifestAvailable;

        private DebugConsole debugConsole;

        // ---------------------------------------------------------------- shader table
        // Resolved lazily from Resources; all six live in ScreenEffect/Resources/DSFX.
        private Shader shaderBasic;
        private Shader shaderMask;
        private Shader shaderDistort;
        private Shader shaderStep;
        private Shader shaderExplosionSmoke;
        private Shader shaderWaterDistortion;

        /// <summary>Static PropertyToID mirrors of the redirector controls the DSFX shaders expose.</summary>
        private static class Id
        {
            public static readonly int SrcBlend = Shader.PropertyToID("_SrcBlend");
            public static readonly int DstBlend = Shader.PropertyToID("_DstBlend");
            public static readonly int SrcBlendAlpha = Shader.PropertyToID("_SrcBlendAlpha");
            public static readonly int DstBlendAlpha = Shader.PropertyToID("_DstBlendAlpha");
            public static readonly int CullMode = Shader.PropertyToID("_Cull_Mode");
            public static readonly int ZTestMode = Shader.PropertyToID("_ZTest_Mode");
            public static readonly int ZWriteMode = Shader.PropertyToID("_ZWrite_Mode");
            public static readonly int ZOffsetFactor = Shader.PropertyToID("_ZOffsetFactor");
            public static readonly int ZOffsetUnits = Shader.PropertyToID("_ZOffsetUnits");
            public static readonly int TexSlotMode = Shader.PropertyToID("_TexSlotMode");
            public static readonly int UseColor0 = Shader.PropertyToID("_UseColor0");
            public static readonly int Color = Shader.PropertyToID("_Color");
            public static readonly int RgbRgba = Shader.PropertyToID("_RGBRGBA");
            public static readonly int Multiply = Shader.PropertyToID("_Multiply");
            public static readonly int BasicMode = Shader.PropertyToID("_BasicMode");
            public static readonly int DistortMode = Shader.PropertyToID("_DistortMode");
            public static readonly int StepDistortMode = Shader.PropertyToID("_StepDistortMode");
            public static readonly int SmokeMode = Shader.PropertyToID("_SmokeMode");
            public static readonly int WaterMode = Shader.PropertyToID("_WaterMode");
            public static readonly int FxZOrigin = Shader.PropertyToID("_FXZOrigin");
            public static readonly int FxZScale = Shader.PropertyToID("_FXZScale");
            public static readonly int FxPerspD = Shader.PropertyToID("_FXZPerspD");
            public static readonly int AlphaPremultiplyOn = Shader.PropertyToID("_AlphaPremultiplyOn");
            public static readonly int CullLegacy = Shader.PropertyToID("_Cull");
            public static readonly int ZTestLegacy = Shader.PropertyToID("_ZTest");
            public static readonly int ZWriteLegacy = Shader.PropertyToID("_ZWrite");
        }

        private static class BlendId
        {
            public const int Zero = 0;
            public const int One = 1;
            public const int DstColor = 2;
            public const int SrcAlpha = 5;
            public const int OneMinusSrcAlpha = 10;
        }

        /// <summary>
        /// Supplies render state and property defaults omitted by the source material.
        /// </summary>
        private struct ShaderRecipe
        {
            public Shader shader;

            public int srcBlend;
            public int dstBlend;
            public int srcBlendAlpha;
            public int dstBlendAlpha;

            /// <summary>true for the three _1a shaders whose blend really is material-driven.</summary>
            public bool blendFromMaterial;

            public int cullMode;
            public int zTest;
            public int zWrite;
            public int texSlotMode;
            public int useColor0;

            // per-shader branch selectors
            public int basicMode;        // 1 Add, 2 AlphaBlend, 3 Multiplicative, 4 Additive, 5 AlwaysView, 6 Roz
            public int distortMode;      // 0 Distort_0, 1 Distort_1a, 2 Double_Distort_1a
            public int stepDistortMode;  // 0 Step_0, 1 Step_Distort_0
            public int smokeMode;        // 0 Explosion_Smoke_0, 1 Explosion_Smoke_Blur_1a
            public int waterMode;        // 0 Water_Distortion_0, 1 Water_Distortion_Blur_0

            /// <summary>_RGBRGBA default declared by the official shader (-1 = property absent).</summary>
            public float rgbRgba;
            public bool hasMultiply;
            public float multiply;
        }

        // ---------------------------------------------------------------- lifecycle

        public void Configure(DebugConsole console, string dataRootPath)
        {
            debugConsole = console;
            SetDataRoot(dataRootPath);
        }

        /// <summary>
        /// Points the loader at a data root (the folder that contains EffectBundles/) and drops
        /// every cached bundle, since they belong to the old root.
        /// </summary>
        public void SetDataRoot(string dataRootPath)
        {
            // Bind metadata to the configured root even if only Extra exists or bundles
            // are still being installed. The manifest may use an application fallback.
            var root = SafePathResolver.StripFileUriPrefix(dataRootPath).Replace('\\', '/').TrimEnd('/');
            if (root.EndsWith("/Effect", StringComparison.OrdinalIgnoreCase))
                root = root.Substring(0, root.Length - "/Effect".Length);
            if (string.IsNullOrEmpty(root) || SafePathResolver.IsHttpRoot(root)) root = null;
            else if (!root.EndsWith("/EffectBundles", StringComparison.OrdinalIgnoreCase))
                root = Combine(root, "EffectBundles");

            lock (metadataLock)
            {
                if (!string.Equals(metadataRoot, root, StringComparison.Ordinal))
                {
                    metadataRoot = root;
                    prefabMetadata.Clear();
                    metadataPath = null;
                    nextMetadataCheck = 0;
                }
            }

            var resolved = ResolveBundleRoot(dataRootPath);
            if (string.Equals(resolved, bundleRoot, StringComparison.OrdinalIgnoreCase) && manifestLoaded)
            {
                return;
            }

            UnloadAll();
            bundleRoot = resolved;
            manifestLoaded = false;
            manifestAvailable = false;
            prefabLookup.Clear();
            aliasLookup.Clear();
            reportedMissingBundles.Clear();
            reportedUnknownShaders.Clear();

            LoadManifest();
        }

        /// <summary>True when manifest.json was read and at least one bundle file exists on disk.</summary>
        public bool IsAvailable
        {
            get
            {
                if (!manifestLoaded) LoadManifest();
                return manifestAvailable;
            }
        }

        public bool HasPrefab(string officialName)
        {
            if (string.IsNullOrEmpty(officialName)) return false;
            if (!manifestLoaded) LoadManifest();
            return prefabLookup.ContainsKey(officialName);
        }

        /// <summary>Unloads every cached bundle and destroys cached vertex-color meshes. Only call this when no instanced prefab is alive.</summary>
        public void UnloadAll()
        {
            foreach (var kv in vertexColorMeshCache)
            {
                RuntimeAssetRegistry.DestroyUnityObject(kv.Value);
            }
            vertexColorMeshCache.Clear();

            foreach (var kv in bundleCache)
            {
                if (kv.Value != null)
                {
                    kv.Value.Unload(false);
                }
            }
            bundleCache.Clear();
        }

        // ---------------------------------------------------------------- manifest

        private static string ResolveBundleRoot(string dataRootPath)
        {
            if (string.IsNullOrEmpty(dataRootPath)) return null;

            var candidates = new List<string>();

            // Explicit "<data>/EffectBundles" first.
            candidates.Add(Combine(dataRootPath, "EffectBundles"));

            // A data root that already ends in EffectBundles.
            if (dataRootPath.Replace('\\', '/').TrimEnd('/')
                    .EndsWith("/EffectBundles", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Insert(0, dataRootPath);
            }

            // The legacy <data>/Effect folder is what BgFxFactory receives; step up one level.
            var normalised = dataRootPath.Replace('\\', '/').TrimEnd('/');
            var effectIdx = normalised.LastIndexOf("/Effect", StringComparison.OrdinalIgnoreCase);
            if (effectIdx > 0)
            {
                candidates.Add(Combine(normalised.Substring(0, effectIdx), "EffectBundles"));
            }

            // Application.dataPath/<..>/Data/EffectBundles fallback.
            try
            {
                candidates.Add(Path.GetFullPath(
                    Path.Combine(Application.dataPath, "..", "Data", "EffectBundles")));
            }
            catch
            {
                // dataPath is not always a real folder (some builds); ignore.
            }

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrEmpty(candidate)) continue;
                if (Directory.Exists(candidate)) return candidate;
            }

            // Nothing exists yet; return the primary guess so a later SetDataRoot can retry.
            return candidates.Count > 0 ? candidates[0] : null;
        }

        private static string Combine(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            return Path.Combine(a, b);
        }

        private void LoadManifest()
        {
            manifestLoaded = true;
            manifestAvailable = false;
            prefabLookup.Clear();
            aliasLookup.Clear();

            if (string.IsNullOrEmpty(bundleRoot)) return;

            var manifestPath = Path.Combine(bundleRoot, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                debugConsole?.PrintLog(
                    "<color=yellow>Official FX: EffectBundles/manifest.json not found; " +
                    "falling back to procedural presets.</color>");
                return;
            }

            Manifest manifest = null;
            try
            {
                var json = File.ReadAllText(manifestPath);
                manifest = JsonUtility.FromJson<Manifest>(json);
            }
            catch (Exception e)
            {
                debugConsole?.PrintLog($"<color=yellow>Official FX: manifest read failed ({e.GetType().Name}).</color>");
                return;
            }

            if (manifest == null || manifest.prefabs == null || manifest.prefabs.Length == 0) return;

            foreach (var entry in manifest.prefabs)
            {
                if (entry == null || string.IsNullOrEmpty(entry.name)) continue;

                var loaded = new LoadedPrefab
                {
                    name = entry.name,
                    bundleFile = entry.bundle,
                    assetPath = entry.assetPath,
                    dependencies = entry.dependencies ?? Array.Empty<string>()
                };

                var bundlePath = string.IsNullOrEmpty(loaded.bundleFile)
                    ? null
                    : Path.Combine(bundleRoot, loaded.bundleFile);
                loaded.bundleResolved = bundlePath != null && File.Exists(bundlePath);

                prefabLookup[entry.name] = loaded;

                RegisterAlias(entry.name, entry.name);
                if (entry.name.StartsWith("UI_FX_BG_", StringComparison.OrdinalIgnoreCase))
                {
                    RegisterAlias("BG_" + entry.name.Substring("UI_FX_BG_".Length), entry.name);
                    RegisterAlias(entry.name.Substring("UI_FX_BG_".Length), entry.name);
                }
                else if (entry.name.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
                {
                    RegisterAlias(entry.name.Substring("UI_FX_".Length), entry.name);
                }
            }

            manifestAvailable = true;
        }

        private void RegisterAlias(string alias, string officialName)
        {
            if (string.IsNullOrEmpty(alias)) return;
            var key = alias.Trim();
            if (key.Length == 0) return;
            if (!aliasLookup.ContainsKey(key))
            {
                aliasLookup[key] = officialName;
            }
        }

        /// <summary>
        /// Resolves a user-facing fx name ("UI_FX_BG_UnderFire", "BG_UnderFire", "underfire",
        /// "underFireR", "snowstorm2"...) to the exact manifest prefab name, or null.
        /// </summary>
        public string ResolveOfficialName(string requested)
        {
            if (string.IsNullOrEmpty(requested)) return null;
            if (!manifestLoaded) LoadManifest();
            if (!manifestAvailable) return null;

            var raw = requested.Trim();
            if (prefabLookup.ContainsKey(raw)) return raw;

            var key = raw;
            if (key.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(6);
            if (key.StartsWith("BG_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(3);

            if (aliasLookup.TryGetValue(key, out var byAlias)) return byAlias;
            if (aliasLookup.TryGetValue("BG_" + key, out byAlias)) return byAlias;
            if (aliasLookup.TryGetValue("UI_FX_BG_" + key, out byAlias)) return byAlias;
            if (aliasLookup.TryGetValue("UI_FX_" + key, out byAlias)) return byAlias;

            // Last resort: normalised (letters+digits only) comparison handles
            // "TelescopicSightNightVision" vs "UI_FX_BG_Telescopic_Sight_Night_Vision".
            var wanted = NormalizeKey(key);
            foreach (var kv in aliasLookup)
            {
                if (NormalizeKey(kv.Key) == wanted) return kv.Value;
            }
            return null;
        }

        private static string NormalizeKey(string value)
        {
            var chars = new char[value.Length];
            var n = 0;
            foreach (var c in value)
            {
                if (char.IsLetterOrDigit(c))
                {
                    chars[n++] = char.ToLowerInvariant(c);
                }
            }
            return new string(chars, 0, n);
        }

        // ---------------------------------------------------------------- bundles

        private AssetBundle GetBundle(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(bundleRoot)) return null;
            if (bundleCache.TryGetValue(fileName, out var cached)) return cached;

            var path = Path.Combine(bundleRoot, fileName);
            if (!File.Exists(path))
            {
                if (reportedMissingBundles.Add(fileName))
                {
                    debugConsole?.PrintLog(
                        $"<color=yellow>Official FX: bundle missing on disk: {fileName}</color>");
                }
                return null;
            }

            AssetBundle bundle = null;
            try
            {
                bundle = AssetBundle.LoadFromFile(path);
            }
            catch (Exception e)
            {
                debugConsole?.PrintLog($"<color=yellow>Official FX: bundle load failed ({fileName}): {e.Message}</color>");
            }

            if (bundle != null)
            {
                bundleCache[fileName] = bundle;
            }
            return bundle;
        }

        private static GameObject LoadAssetFromBundle(AssetBundle bundle, string assetPath, string prefabName)
        {
            if (bundle == null || string.IsNullOrEmpty(prefabName)) return null;

            var publicName = prefabName + ".prefab";
            if (!string.IsNullOrWhiteSpace(assetPath))
            {
                var asset = bundle.LoadAsset<GameObject>(assetPath);
                if (asset != null) return asset;

                var fileName = Path.GetFileName(assetPath);
                if (!string.IsNullOrEmpty(fileName) &&
                    !string.Equals(fileName, publicName, StringComparison.OrdinalIgnoreCase))
                {
                    asset = bundle.LoadAsset<GameObject>(fileName);
                    if (asset != null) return asset;
                }
            }

            var prefab = bundle.LoadAsset<GameObject>(publicName);
            if (prefab != null) return prefab;

            // Bundles can disable short-name lookup. Match only the prefab file in that case.
            try
            {
                foreach (var candidate in bundle.GetAllAssetNames())
                {
                    if (!string.Equals(Path.GetFileName(candidate), publicName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    prefab = bundle.LoadAsset<GameObject>(candidate);
                    if (prefab != null) return prefab;
                }
            }
            catch (Exception)
            {
                // An unreadable asset directory is a bundle miss.
            }

            return null;
        }

        // ---------------------------------------------------------------- shaders

        private void EnsureShaders()
        {
            if (shaderBasic == null)
            {
                shaderBasic = FindShader("Hidden/ArisStudio/DSFX/Basic");
            }
            if (shaderMask == null)
            {
                shaderMask = FindShader("Hidden/ArisStudio/DSFX/Mask");
            }
            if (shaderDistort == null)
            {
                shaderDistort = FindShader("Hidden/ArisStudio/DSFX/Distort");
            }
            if (shaderStep == null)
            {
                shaderStep = FindShader("Hidden/ArisStudio/DSFX/Step");
            }
            if (shaderExplosionSmoke == null)
            {
                shaderExplosionSmoke = FindShader("Hidden/ArisStudio/DSFX/ExplosionSmoke");
            }
            if (shaderWaterDistortion == null)
            {
                shaderWaterDistortion = FindShader("Hidden/ArisStudio/DSFX/WaterDistortion");
            }
        }

        private static Shader FindShader(string name)
        {
            var found = Shader.Find(name);
            if (found != null) return found;

            // Shader.Find misses shaders that were never referenced by a material in a build;
            // the DSFX folder is under Resources so they can be loaded by name as well.
            var shortName = name.Substring(name.LastIndexOf('/') + 1);
            return Resources.Load<Shader>("DSFX/DSFX_" + shortName) ??
                   Resources.Load<Shader>("ArisStudio/ScreenEffect/Resources/DSFX/DSFX_" + shortName);
        }

        // Render state and material defaults for each shader family.

        private const int ZTestAlways = 8;
        private const int ZTestLEqual = 4;

        /// <summary>Use the explicit adapter when available, otherwise infer blending from the name.</summary>
        private ShaderRecipe RecipeFor(string shaderName)
        {
            EnsureShaders();

            var name = shaderName ?? string.Empty;
            var shortName = name.StartsWith("DSFX/", StringComparison.OrdinalIgnoreCase)
                ? name.Substring(5)
                : name;

            switch (shortName)
            {
                // ---------------- AlphaBlend_Add ----------------------------------
                case "FX_SHADER_AlphaBlend_Add":
                    return BasicRecipe(1, BlendId.One, BlendId.OneMinusSrcAlpha, rgbRgba: 0f, multiply: 1f);

                // ---------------- AlphaBlend_0 ------------------------------------
                case "FX_SHADER_AlphaBlend_0":
                case "FX_SHADER_AlphaBlend_1":
                    return BasicRecipe(2, BlendId.SrcAlpha, BlendId.OneMinusSrcAlpha, rgbRgba: 1f, multiply: 1f);

                // ---------------- AlphaBlend_Add_Mask_0 ----------------------------
                case "FX_SHADER_AlphaBlend_Add_Mask_0":
                case "FX_SHADER_AlphaBlend_Add_Mask_1":
                    return MaskRecipe();

                // ---------------- AlphaBlend_Add_Distort_0 / _1a / Double ----------
                case "FX_SHADER_AlphaBlend_Add_Distort_0":
                case "FX_SHADER_AlphaBlend_Add_Double_Distort_0":
                    return DistortRecipe(0, rgbRgba: 0f);

                case "FX_SHADER_AlphaBlend_Add_Distort_1a":
                    return DistortRecipe(1, rgbRgba: 0f);

                case "FX_SHADER_AlphaBlend_Add_Double_Distort_1a":
                    return DistortRecipe(2, rgbRgba: 0f);

                // ---------------- Explosion_Smoke_0 --------------------------------
                case "FX_SHADER_Explosion_Smoke_0":
                case "FX_SHADER_Explosion_Smoke_Distortion_0":
                case "FX_SHADER_Explosion_Smoke_Flowmap_0":
                case "FX_SHADER_Explosion_Smoke_Mask_0":
                    return SmokeRecipe(0);

                case "FX_SHADER_Explosion_Smoke_Blur_0":
                case "FX_SHADER_Explosion_Smoke_Blur_1a":
                    return SmokeRecipe(1);

                // ---------------- Step_0 / Step_Distort_0 --------------------------
                case "FX_SHADER_Step_0":
                case "FX_SHADER_Step_2side_0":
                case "FX_SHADER_Step_Shadow_0":
                case "FX_SHADER_Step_VertexNormal_0":
                    return StepRecipe(0);

                case "FX_SHADER_Step_Distort_0":
                case "FX_SHADER_Step_2side_Distort_0":
                case "FX_SHADER_Step_Shadow_Distortion_0":
                case "FX_SHADER_Two_Step_Distort_0":
                case "FX_SHADER_Fire_Step_Distort_View_0":
                    return StepRecipe(1);

                // ---------------- Multiplicative_0 ---------------------------------
                case "FX_SHADER_Multiplicative_0":
                case "FX_SHADER_Multiplicative_Distort_0":
                    return BasicRecipe(3, BlendId.DstColor, BlendId.Zero, rgbRgba: 1f, multiply: 1f,
                        texSlot: 1);

                // ---------------- Additive_0 ---------------------------------------
                case "FX_SHADER_Additive_0":
                    return BasicRecipe(4, BlendId.One, BlendId.One, rgbRgba: -1f, multiply: 1f);

                // ---------------- AlwaysView_Add -----------------------------------
                // Hard-wired SrcAlpha/One, ZTest Always, Cull Back in the asset.
                case "FX_SHADER_AlwaysView_Add":
                    return BasicRecipe(5, BlendId.SrcAlpha, BlendId.One, rgbRgba: -1f, multiply: 1f,
                        texSlot: 2, cull: 2, zTest: ZTestAlways);

                case "FX_SHADER_AlwaysView_AlphaBlend_0":
                    return BasicRecipe(2, BlendId.SrcAlpha, BlendId.OneMinusSrcAlpha, rgbRgba: 1f,
                        multiply: 1f, texSlot: 2, cull: 2, zTest: ZTestAlways);

                // ---------------- AlphaBlend_2_Roz ---------------------------------
                case "FX_SHADER_AlphaBlend_2_Roz":
                    return BasicRecipe(6, BlendId.SrcAlpha, BlendId.OneMinusSrcAlpha, rgbRgba: -1f,
                        multiply: 1f, useColor0: 1, cull: 0, zTest: ZTestLEqual);

                // ---------------- Water_Distortion_* -------------------------------
                case "FX_SHADER_Water_Distortion_0":
                    return WaterRecipe(0, ZTestLEqual);

                case "FX_SHADER_Water_Distortion_Blur_0":
                    return WaterRecipe(1, ZTestLEqual);

                default:
                    return BlendFromShaderName(shortName);
            }
        }

        private static ShaderRecipe BasicRecipe(int basicMode, int src, int dst, float rgbRgba, float multiply,
            int texSlot = 0, int useColor0 = 0, int cull = 2, int zTest = ZTestLEqual, int zWrite = 0)
        {
            return new ShaderRecipe
            {
                shader = null,                       // filled by the caller via EnsureShaders()
                srcBlend = src,
                dstBlend = dst,
                srcBlendAlpha = src,
                dstBlendAlpha = dst,
                cullMode = cull,
                zTest = zTest,
                zWrite = zWrite,
                texSlotMode = texSlot,
                useColor0 = useColor0,
                basicMode = basicMode,
                rgbRgba = rgbRgba,
                hasMultiply = true,
                multiply = multiply
            };
        }

        /// <summary>FX_SHADER_AlphaBlend_Add_Mask_0</summary>
        private ShaderRecipe MaskRecipe()
        {
            return new ShaderRecipe
            {
                shader = shaderMask,
                srcBlend = BlendId.One,
                dstBlend = BlendId.OneMinusSrcAlpha,
                srcBlendAlpha = BlendId.One,
                dstBlendAlpha = BlendId.OneMinusSrcAlpha,
                cullMode = 2,
                zTest = ZTestLEqual,
                zWrite = 0,
                texSlotMode = 1,
                rgbRgba = 0f,
                hasMultiply = true,
                multiply = 1f
            };
        }

        /// <summary>FX_SHADER_AlphaBlend_Add_Distort_*, _1a and Double_Distort_1a</summary>
        private ShaderRecipe DistortRecipe(int mode, float rgbRgba)
        {
            var is1a = mode != 0;
            return new ShaderRecipe
            {
                shader = shaderDistort,
                srcBlend = is1a ? BlendId.SrcAlpha : BlendId.One,
                dstBlend = BlendId.OneMinusSrcAlpha,
                srcBlendAlpha = BlendId.One,
                dstBlendAlpha = BlendId.OneMinusSrcAlpha,
                // the _1a variants read SrcBlend/DstBlend/SrcBlendAlpha/DstBlendAlpha
                // from the material (default 5/10, 1/10 in m_PropInfo)
                blendFromMaterial = is1a,
                cullMode = 2,
                zTest = ZTestLEqual,
                zWrite = 0,
                texSlotMode = 1,
                distortMode = mode,
                rgbRgba = rgbRgba,
                hasMultiply = true,
                multiply = 1f
            };
        }

        private ShaderRecipe StepRecipe(int mode)
        {
            return new ShaderRecipe
            {
                shader = shaderStep,
                srcBlend = BlendId.One,
                dstBlend = BlendId.OneMinusSrcAlpha,
                srcBlendAlpha = BlendId.One,
                dstBlendAlpha = BlendId.OneMinusSrcAlpha,
                cullMode = 2,
                zTest = ZTestLEqual,
                zWrite = 0,
                texSlotMode = 1,
                stepDistortMode = mode,
                rgbRgba = 0f,
                hasMultiply = true,
                multiply = 1f
            };
        }

        private ShaderRecipe SmokeRecipe(int mode)
        {
            return new ShaderRecipe
            {
                shader = shaderExplosionSmoke,
                srcBlend = BlendId.SrcAlpha,
                dstBlend = BlendId.OneMinusSrcAlpha,
                srcBlendAlpha = mode != 0 ? BlendId.One : BlendId.SrcAlpha,
                dstBlendAlpha = BlendId.OneMinusSrcAlpha,
                blendFromMaterial = mode != 0,
                cullMode = 2,
                zTest = ZTestLEqual,
                zWrite = 0,
                texSlotMode = 1,
                smokeMode = mode,
                rgbRgba = -1f,
                hasMultiply = true,
                multiply = 1f
            };
        }

        private ShaderRecipe WaterRecipe(int mode, int zTest)
        {
            return new ShaderRecipe
            {
                shader = shaderWaterDistortion,
                srcBlend = BlendId.SrcAlpha,
                dstBlend = BlendId.OneMinusSrcAlpha,
                srcBlendAlpha = BlendId.SrcAlpha,
                dstBlendAlpha = BlendId.OneMinusSrcAlpha,
                cullMode = 2,
                zTest = zTest,
                zWrite = 0,
                texSlotMode = 3,
                waterMode = mode,
                rgbRgba = -1f,
                hasMultiply = false,
                multiply = 1f
            };
        }

        /// <summary>
        /// Infer the blend mode from the name when there is no explicit mapping.
        /// These keep the serialized blend when the material has one.
        /// </summary>
        private ShaderRecipe BlendFromShaderName(string shortName)
        {
            var lower = shortName.ToLowerInvariant();

            if (lower.Contains("multiplicative") || lower.Contains("multiply"))
            {
                var r = BasicRecipe(3, BlendId.DstColor, BlendId.Zero, 1f, 1f, 1);
                return Finish(r);
            }
            if (lower.Contains("water") && lower.Contains("distort"))
            {
                var r = WaterRecipe(0, ZTestLEqual);
                r.blendFromMaterial = true;
                return r;
            }
            if (lower.Contains("explosion") || lower.Contains("smoke"))
            {
                var r = SmokeRecipe(0);
                r.blendFromMaterial = true;
                return r;
            }
            if (lower.Contains("step"))
            {
                var r = StepRecipe(0);
                r.blendFromMaterial = true;
                return r;
            }
            if (lower.Contains("distort"))
            {
                var r = DistortRecipe(0, 0f);
                r.blendFromMaterial = true;
                return r;
            }
            if (lower.Contains("mask"))
            {
                var r = MaskRecipe();
                r.blendFromMaterial = true;
                return r;
            }
            if (lower.Contains("add"))
            {
                var r = BasicRecipe(1, BlendId.One, BlendId.OneMinusSrcAlpha, 0f, 1f);
                r.blendFromMaterial = true;
                return Finish(r);
            }
            if (lower.Contains("alpha") || lower.Contains("blend"))
            {
                var r = BasicRecipe(2, BlendId.SrcAlpha, BlendId.OneMinusSrcAlpha, 1f, 1f);
                r.blendFromMaterial = true;
                return Finish(r);
            }

            var fallback = BasicRecipe(2, BlendId.SrcAlpha, BlendId.OneMinusSrcAlpha, 1f, 1f);
            fallback.blendFromMaterial = true;
            return Finish(fallback);
        }

        /// <summary>Resolves the shader field that BasicRecipe leaves null.</summary>
        private ShaderRecipe Finish(ShaderRecipe recipe)
        {
            recipe.shader = shaderBasic;
            return recipe;
        }

        // ---------------------------------------------------------------- public instantiate

        /// <summary>
        /// Instantiates a prefab from the manifest by its exact or alias name.
        /// The returned root is already scaled, layered and shader-redirected.
        /// </summary>
        public GameObject Instantiate(string requestedName, Transform parent, Vector3 localPosition,
            float intensity, OfficialFxLayer layer, out List<Material> ownedMaterials,
            bool applyOfficialDepthSplit = true)
        {
            return Instantiate(requestedName, parent, localPosition, intensity, layer,
                out ownedMaterials, out _, applyOfficialDepthSplit);
        }

        internal GameObject Instantiate(string requestedName, Transform parent, Vector3 localPosition,
            float intensity, OfficialFxLayer layer, out List<Material> ownedMaterials,
            out VisualLayers layers, bool applyOfficialDepthSplit)
        {
            layers = default;
            ownedMaterials = new List<Material>();

            var officialName = ResolveOfficialName(requestedName);
            if (officialName == null)
            {
                debugConsole?.PrintLog(
                    $"<color=yellow>Official FX: '{requestedName}' is not in manifest.json</color>");
                return null;
            }

            if (!prefabLookup.TryGetValue(officialName, out var entry) || !entry.bundleResolved)
            {
                return null;
            }

            // Dependencies first: textures/materials/meshes/shaders live in their own bundles.
            foreach (var dep in entry.dependencies)
            {
                GetBundle(dep);
            }

            var bundle = GetBundle(entry.bundleFile);
            if (bundle == null) return null;

            var source = LoadAssetFromBundle(bundle, entry.assetPath, entry.name);
            if (source == null)
            {
                debugConsole?.PrintLog(
                    $"<color=yellow>Official FX: prefab asset not found in bundle for '{officialName}'</color>");
                return null;
            }

            var instance = UnityEngine.Object.Instantiate(source);
            instance.name = officialName;

            if (parent != null)
            {
                instance.transform.SetParent(parent, false);
            }
            instance.transform.localPosition = localPosition;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            // Start on the main camera. The factory promotes overlay nodes after depth sorting.
            if (applyOfficialDepthSplit)
            {
                layers = ResolveVisualLayers(instance.transform, entry.name);
                if (layers.WholeAboveAll) layer = OfficialFxLayer.Front;
            }
            UiCameraSeparation.SetLayerRecursively(instance.transform, UiCameraSeparation.BackLayer);

            ApplyPose(instance, layer);
            EnsureMeshVertexColors(instance);
            var reoriented = FixupParticleSystems(instance);
            RedirectMaterials(instance, ownedMaterials, requestedName);
            DisableCull(reoriented);
            // After the redirect: the ranker reads the BA render queue the clones still
            // carry, then normalises them to Transparent.
            ApplyDepthControl(instance, layer, layers.Nodes);
            ApplyIntensity(instance, intensity);
            ApplyPlayback(instance);

            // The prefabs ship with their own AudioPlayer/AudioSource; keep the visuals silent
            // here so a replayed `fx show` does not stack sound on top of the audio system.
            DisableAudio(instance);

            return instance;
        }

        // ---------------------------------------------------------------- pose / scale

        /// <summary>Which side of the character a prefab's content belongs on.</summary>
        public enum OfficialFxLayer
        {
            /// <summary>Behind the character, in front of BackSide. The default.</summary>
            Background,
            /// <summary>In front of the character, behind the FrontSide dialogue canvas.</summary>
            Front
        }

        /// <summary>
        /// Compress particle travel in Z to keep it inside the camera's sorting band.
        /// Billboard size still follows the viewport scale in X and Y.
        /// </summary>
        private const float DepthSquash = 0.002f;

        /// <summary>Widest world-z spread the depth ranker may use inside one band.</summary>
        private const float BandHalfWidth = 0.05f;

        // Sorting order bands on MainCamera (Layer 0):
        //   BackSide (0, z=10) < AboveBg FX (0, z=2.5) < Back chars (1..99) < Front chars (100..999)
        //   < AboveChar FX (1050, z=-2.0) < Emoticons (1200+) < FrontSide UI (Layer 5, order>=2000).
        private const int BackgroundFxSortingOrder = 0;
        internal const int FrontFxSortingOrder = 1050;

        /// <summary>
        /// Converts the prefab's 1600-unit authoring space into the live viewport and parks it
        /// inside its z-band.
        /// </summary>
        private void ApplyPose(GameObject instance, OfficialFxLayer layer)
        {
            var scale = CurrentViewportScale();
            instance.transform.localScale = new Vector3(scale, scale, scale);

            var root = instance.transform;
            var local = root.localPosition;
            local.z = layer == OfficialFxLayer.Front ? BgFxFactory.FrontLayerZ : BgFxFactory.BackLayerZ;
            root.localPosition = local;

            // Clamp degenerate zero-axis scales on renderer children.
            var renderers = instance.GetComponentsInChildren<Renderer>(true);
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var ls = r.transform.localScale;
                var sx = Mathf.Abs(ls.x) < 1e-4f ? 1f : ls.x;
                var sy = Mathf.Abs(ls.y) < 1e-4f ? 1f : ls.y;
                var sz = Mathf.Abs(ls.z) < 1e-4f ? 1f : ls.z;
                if (sx != ls.x || sy != ls.y || sz != ls.z)
                {
                    r.transform.localScale = new Vector3(sx, sy, sz);
                }
            }
        }

        /// <summary>20 units of viewport height / 1600 authoring units = 0.0125 at ortho size 10.</summary>
        public static float CurrentViewportScale()
        {
            var cam = Camera.main;
            var aspect = cam != null && cam.aspect > 0.001f ? cam.aspect : (16f / 9f);
            var orthoSize = ArisStudio.Spr.OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            return (orthoSize * 2f) / ReferenceViewportHeight;
        }

        /// <summary>
        /// Rank transparent renderers by sorting order, queue, distance and sorting fudge.
        /// Assign each renderer a distinct depth within its band before normalizing the queues.
        /// </summary>
        private void ApplyDepthControl(GameObject instance, OfficialFxLayer layer,
            IReadOnlyDictionary<Transform, VisualBand> nodeLayers)
        {
            var renderers = instance.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return;

            var root = instance.transform;
            var worldPerBaUnit = Mathf.Abs(root.lossyScale.x) > 1e-8f ? Mathf.Abs(root.lossyScale.x) : 1f;

            var target = new Dictionary<Renderer, float>(renderers.Length);
            RankIntoBand(renderers, root, worldPerBaUnit, BandWorldZ(root, layer), target,
                nodeLayers == null ? (Func<Renderer, bool>)null : r => LayerOf(r, root, nodeLayers, layer) == layer);
            if (nodeLayers != null)
            {
                var other = layer == OfficialFxLayer.Front ? OfficialFxLayer.Background : OfficialFxLayer.Front;
                RankIntoBand(renderers, root, worldPerBaUnit, BandWorldZ(root, other), target,
                    r => LayerOf(r, root, nodeLayers, layer) == other);
            }

            var placed = new HashSet<Transform>();
            List<FxSortZPin.Entry> zPinEntries = null;
            foreach (var r in renderers)
            {
                if (r == null || !target.TryGetValue(r, out var z)) continue;

                // Several renderers can share one transform; the first (pre-order) wins and the
                // others inherit it - they were authored at the same distance anyway.
                if (placed.Add(r.transform))
                {
                    var pos = r.transform.position;
                    r.transform.position = new Vector3(pos.x, pos.y, z);
                }

                var rendererLayer = nodeLayers == null ? layer : LayerOf(r, root, nodeLayers, layer);
                r.sortingLayerID = 0;
                r.sortingOrder = rendererLayer == OfficialFxLayer.Front
                    ? FrontFxSortingOrder
                    : BackgroundFxSortingOrder;

                if (r is ParticleSystemRenderer psr)
                {
                    // the band z + band sortingOrder now carry BA's order; nothing may override it
                    psr.sortingFudge = 0f;
                    if (zPinEntries == null) zPinEntries = new List<FxSortZPin.Entry>();
                    zPinEntries.Add(new FxSortZPin.Entry { renderer = psr, targetZ = z });
                }

                var mats = r.sharedMaterials;
                if (mats == null) continue;
                foreach (var m in mats)
                {
                    if (m == null) continue;
                    m.renderQueue = (int)RenderQueue.Transparent;
                    if (m.HasProperty(Id.FxZOrigin)) m.SetFloat(Id.FxZOrigin, z);
                    if (m.HasProperty(Id.FxZScale))  m.SetFloat(Id.FxZScale, DepthSquash);
                }
                if (r is ParticleSystemRenderer trailOwner && trailOwner.trailMaterial != null)
                {
                    var tm = trailOwner.trailMaterial;
                    tm.renderQueue = (int)RenderQueue.Transparent;
                    if (tm.HasProperty(Id.FxZOrigin)) tm.SetFloat(Id.FxZOrigin, z);
                    if (tm.HasProperty(Id.FxZScale))  tm.SetFloat(Id.FxZScale, DepthSquash);
                }
            }

            if (zPinEntries != null && zPinEntries.Count > 0)
            {
                var pin = instance.GetComponent<FxSortZPin>() ?? instance.AddComponent<FxSortZPin>();
                pin.SetEntries(zPinEntries);
            }
        }

        /// <summary>
        /// Pins each ParticleSystemRenderer's transparent sort distance to its assigned band Z.
        /// DSFXProject squashes vertex Z on the GPU, but Unity Built-in sorts transparent renderers
        /// by CPU Renderer.bounds.center.z, so tilted emitters need sortingFudge compensation.
        /// </summary>
        private sealed class FxSortZPin : MonoBehaviour
        {
            public struct Entry
            {
                public ParticleSystemRenderer renderer;
                public float targetZ;
            }

            private List<Entry> entries;

            public void SetEntries(List<Entry> list)
            {
                entries = list;
                Apply();
            }

            private void LateUpdate()
            {
                Apply();
            }

            private void Apply()
            {
                if (entries == null) return;
                for (var i = 0; i < entries.Count; i++)
                {
                    var psr = entries[i].renderer;
                    if (psr == null || !psr.enabled) continue;
                    psr.sortingFudge = entries[i].targetZ - psr.bounds.center.z;
                }
            }
        }

        /// <summary>World z of a band's centre for this instance (the holder sits at z = 0).</summary>
        private static float BandWorldZ(Transform root, OfficialFxLayer layer)
        {
            var localZ = layer == OfficialFxLayer.Front ? BgFxFactory.FrontLayerZ : BgFxFactory.BackLayerZ;
            var parent = root.parent;
            return parent != null ? parent.TransformPoint(new Vector3(0f, 0f, localZ)).z : localZ;
        }

        /// <summary>
        /// Ranks the renderers accepted by <paramref name="filter"/> (all when null) with BA's
        /// transparent sort key and spreads them over +/- BandHalfWidth around baseZ.
        /// </summary>
        private static void RankIntoBand(Renderer[] renderers, Transform root, float worldPerBaUnit, float baseZ,
            Dictionary<Renderer, float> target, Func<Renderer, bool> filter)
        {
            var entries = new List<DepthEntry>(renderers.Length);
            for (var i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                if (filter != null && !filter(r)) continue;

                // authored camera distance in BA world units (BA root scale == ours)
                var authoredZ = root.InverseTransformPoint(r.transform.position).z * worldPerBaUnit;
                var fudge = r is ParticleSystemRenderer p ? p.sortingFudge : 0f;

                entries.Add(new DepthEntry
                {
                    renderer = r,
                    order = r is ParticleSystemRenderer po ? po.sortingOrder : 0,
                    queue = QueueOf(r),
                    key = authoredZ + fudge,
                    hierarchyIndex = i
                });
            }

            // ascending = drawn first = farthest
            entries.Sort((a, b) =>
            {
                if (a.order != b.order) return a.order.CompareTo(b.order);
                if (a.queue != b.queue) return a.queue.CompareTo(b.queue);
                if (Mathf.Abs(a.key - b.key) > 1e-5f) return b.key.CompareTo(a.key);
                return a.hierarchyIndex.CompareTo(b.hierarchyIndex);
            });

            // Parents are visited before children (GetComponentsInChildren is pre-order), so
            // the caller collects every target z first and writes them in hierarchy order: a
            // child placed after its parent moved still lands on its own target.
            var count = entries.Count;
            for (var i = 0; i < count; i++)
            {
                var t = count > 1 ? (float)i / (count - 1) : 0.5f;
                target[entries[i].renderer] = baseZ + Mathf.Lerp(BandHalfWidth, -BandHalfWidth, t);
            }
        }

        // ---------------------------------------------------------------- prefab metadata

        public bool TryGetFxAudio(string prefabName, out string clipName, out bool loop, out float volume)
        {
            var prefab = GetPrefabMetadata(prefabName);
            // JsonUtility can deserialize an explicit null as an empty inline object.
            if (prefab != null && prefab.audioResolved && prefab.audio != null &&
                !string.IsNullOrEmpty(prefab.audio.clipName))
            {
                clipName = prefab.audio.clipName;
                loop = prefab.audio.loop;
                volume = prefab.audio.volume;
                return true;
            }

            clipName = null;
            loop = false;
            volume = 0f;
            return false;
        }

        private PrefabMetadata GetPrefabMetadata(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            lock (metadataLock)
            {
                if (metadataRoot == null) return null;
                // Audio queries may run off the Unity thread. Use a monotonic managed clock.
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now >= nextMetadataCheck)
                {
                    nextMetadataCheck = now + 3 * System.Diagnostics.Stopwatch.Frequency;
                    RefreshMetadata();
                }
                prefabMetadata.TryGetValue(name, out var prefab);
                return prefab;
            }
        }

        private void RefreshMetadata()
        {
            try
            {
                foreach (var location in SafePathResolver.MediaLocations("fx_metadata.json", metadataRoot))
                {
                    if (SafePathResolver.TryResolveUnderRoot(location.root, location.name, out var path) &&
                        TryLoadMetadata(path)) return;
                }
            }
            catch (Exception)
            {
                // An unavailable media root must not prevent playback.
            }
            metadataPath = null;
            prefabMetadata.Clear();
        }

        private bool TryLoadMetadata(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                var writeTime = File.GetLastWriteTimeUtc(path);
                if (path == metadataPath && writeTime == metadataWriteTime) return true;

                var data = JsonUtility.FromJson<FxMetadata>(File.ReadAllText(path));
                if (data == null || data.version != 1 || data.prefabs == null) return false;

                prefabMetadata.Clear();
                foreach (var prefab in data.prefabs)
                {
                    if (prefab == null || string.IsNullOrWhiteSpace(prefab.name)) continue;
                    prefabMetadata[prefab.name] = prefab;
                }
                metadataPath = path;
                metadataWriteTime = writeTime;
                Debug.Log($"[ArisStudio] Loaded fx_metadata.json ({prefabMetadata.Count} prefabs)");
                return true;
            }
            catch (Exception)
            {
                // A malformed or partially written Extra file can still fall back to Data.
                return false;
            }
        }

        internal enum VisualBand { Background, Front, AboveAll }

        // Only the resolved instance is shared with the factory. The cache holds no scene objects.
        internal readonly struct VisualLayers
        {
            public readonly bool WholeAboveAll;
            public readonly bool HasAboveAllNodes;
            public readonly IReadOnlyDictionary<Transform, VisualBand> Nodes;

            public VisualLayers(bool wholeAboveAll, bool hasAboveAllNodes,
                IReadOnlyDictionary<Transform, VisualBand> nodes)
            {
                WholeAboveAll = wholeAboveAll;
                HasAboveAllNodes = hasAboveAllNodes;
                Nodes = nodes;
            }
        }

        private VisualLayers ResolveVisualLayers(Transform root, string officialName)
        {
            var prefab = GetPrefabMetadata(officialName);
            if (prefab == null) return default;
            if (prefab.wholeAboveAll) return new VisualLayers(true, false, null);
            if (prefab.nodes == null || prefab.nodes.Length == 0) return default;

            var nodes = new Dictionary<Transform, VisualBand>();
            var hasAboveAll = false;
            foreach (var node in prefab.nodes)
            {
                if (node == null || node.indices == null) continue;
                var target = ResolveNode(root, node.indices);
                if (target == null) continue;

                switch (node.band)
                {
                    case "background": nodes[target] = VisualBand.Background; break;
                    case "front": nodes[target] = VisualBand.Front; break;
                    case "aboveAll":
                        nodes[target] = VisualBand.AboveAll;
                        hasAboveAll = true;
                        break;
                }
            }
            return nodes.Count == 0 ? default : new VisualLayers(false, hasAboveAll, nodes);
        }

        private static Transform ResolveNode(Transform root, int[] indices)
        {
            var node = root;
            foreach (var index in indices)
            {
                if (index < 0 || index >= node.childCount) return null;
                node = node.GetChild(index);
            }
            return node;
        }

        /// <summary>Use the nearest override. Overlay nodes share the front depth band.</summary>
        private static OfficialFxLayer LayerOf(Renderer r, Transform root,
            IReadOnlyDictionary<Transform, VisualBand> nodeLayers, OfficialFxLayer fallback)
        {
            for (var t = r.transform; t != null; t = t.parent)
            {
                if (nodeLayers.TryGetValue(t, out var band))
                    return band == VisualBand.Background ? OfficialFxLayer.Background : OfficialFxLayer.Front;
                if (t == root) break;
            }
            return fallback;
        }

        private struct DepthEntry
        {
            public Renderer renderer;
            public int order;
            public int queue;
            public float key;
            public int hierarchyIndex;
        }

        private static int QueueOf(Renderer r)
        {
            if (r == null) return (int)RenderQueue.Transparent;
            var mats = r.sharedMaterials;
            if (mats != null)
            {
                foreach (var m in mats)
                {
                    if (m != null) return m.renderQueue;
                }
            }
            return (int)RenderQueue.Transparent;
        }

        // ---------------------------------------------------------------- material redirect

        private void RedirectMaterials(GameObject instance, List<Material> ownedMaterials, string debugName)
        {
            EnsureShaders();
            if (shaderBasic == null)
            {
                debugConsole?.PrintLog("<color=red>Official FX: DSFX shaders not found; effect stays on BA shaders.</color>");
                return;
            }

            var renderers = instance.GetComponentsInChildren<Renderer>(true);
            foreach (var renderer in renderers)
            {
                if (renderer == null) continue;

                var materials = renderer.sharedMaterials;
                if (materials == null || materials.Length == 0) continue;

                var replaced = new Material[materials.Length];
                var anyChange = false;

                for (var i = 0; i < materials.Length; i++)
                {
                    var source = materials[i];
                    if (source == null)
                    {
                        replaced[i] = null;
                        continue;
                    }

                    var clone = CreateRedirectedMaterial(source, debugName, source.name + " (ArisStudio DSFX)");
                    ownedMaterials.Add(clone);
                    replaced[i] = clone;
                    anyChange = true;
                }

                if (!anyChange)
                {
                    // Guard against empty container ParticleSystems whose author left
                    // Renderer.enabled = true with a null primary material (renders magenta in Built-in).
                    if (renderer is ParticleSystemRenderer nullPsr &&
                        nullPsr.renderMode != ParticleSystemRenderMode.None &&
                        nullPsr.trailMaterial == null &&
                        (materials[0] == null))
                    {
                        nullPsr.enabled = false;
                    }
                    continue;
                }

                // Trail materials are separate renderers in Unity; mirror the swap so trails do
                // not keep a BA shader (and show up pink when the BA shader bundle is absent).
                Material trailClone = null;
                if (renderer is ParticleSystemRenderer psr && psr.trailMaterial != null)
                {
                    var trail = psr.trailMaterial;
                    if (!HasSameName(replaced, trail))
                    {
                        trailClone = CreateRedirectedMaterial(trail, debugName, trail.name + " (ArisStudio DSFX trail)");
                        ownedMaterials.Add(trailClone);
                    }
                }

                renderer.sharedMaterials = replaced;
                if (trailClone != null && renderer is ParticleSystemRenderer psrTrail)
                {
                    psrTrail.trailMaterial = trailClone;
                }

                if (renderer is MeshRenderer || renderer is SkinnedMeshRenderer)
                {
                    // Nothing else to do; sharedMaterials already carries the clones.
                }
                else
                {
                    // ParticleSystemRenderer sorts by sortingFudge; flatten it so the effect cannot
                    // escape its z-band and paint over the dialogue canvas.
                    if (renderer is ParticleSystemRenderer particleRenderer)
                    {
                        particleRenderer.sortingLayerID = 0;
                        particleRenderer.sortingOrder = Mathf.Max(0, particleRenderer.sortingOrder);
                    }
                }
            }
        }

        /// <summary>
        /// Render both faces of flat meshes that were reoriented towards the camera.
        /// </summary>
        private static void DisableCull(List<Renderer> renderers)
        {
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null) continue;
                foreach (var m in mats)
                {
                    if (m == null) continue;
                    if (m.HasProperty(Id.CullMode))   m.SetFloat(Id.CullMode, 0f);
                    if (m.HasProperty(Id.CullLegacy)) m.SetFloat(Id.CullLegacy, 0f);
                }
            }
        }

        private static bool HasSameName(Material[] materials, Material candidate)
        {
            foreach (var m in materials)
            {
                if (ReferenceEquals(m, candidate)) return true;
                if (m != null && candidate != null && m.name == candidate.name) return true;
            }
            return false;
        }

        /// <summary>
        /// Builds a clean Built-in RP Material for <paramref name="source"/>'s target DSFX shader
        /// and copies only shader properties via CopyPropertiesFromMaterial. Cloning directly via
        /// `new Material(source)` inherits Unity 6 URP serialized tags/disabled-pass metadata that
        /// can suppress rendering in the Built-in pipeline.
        /// </summary>
        private Material CreateRedirectedMaterial(Material source, string debugName, string cloneName)
        {
            var originalShader = source.shader;
            var origShaderName = originalShader != null ? originalShader.name : string.Empty;

            var recipe = RecipeFor(origShaderName);
            if (recipe.shader == null) recipe = Finish(recipe);

            if (recipe.shader == null)
            {
                return new Material(source) { name = cloneName };
            }

            if (string.IsNullOrEmpty(origShaderName) ||
                origShaderName.IndexOf("InternalError", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (reportedUnknownShaders.Add(debugName + "|" + origShaderName))
                {
                    debugConsole?.PrintLog(
                        $"<color=yellow>Official FX: '{debugName}' has an unresolved shader " +
                        $"('{origShaderName}'); falling back to DSFX/Basic (AlphaBlend).</color>");
                }
            }
            else if (origShaderName.StartsWith("DSFX/", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsKnownDsfxShader(origShaderName) && reportedUnknownShaders.Add(debugName + "|" + origShaderName))
                {
                    debugConsole?.PrintLog(
                        $"<color=yellow>Official FX: DSFX shader '{origShaderName}' has no direct mapping; " +
                        "inferred from its name.</color>");
                }
            }
            else if (!origShaderName.StartsWith("Hidden/ArisStudio/", StringComparison.OrdinalIgnoreCase))
            {
                if (reportedUnknownShaders.Add(debugName + "|" + origShaderName))
                {
                    debugConsole?.PrintLog(
                        $"<color=gray>Official FX: '{debugName}' shader '{origShaderName}' " +
                        "mapped to DSFX/Basic.</color>");
                }
            }

            var clone = new Material(recipe.shader) { name = cloneName };
            CopyDeclaredProperties(clone, source);
            ApplyRecipeState(clone, source, recipe);
            return clone;
        }

        /// <summary>
        /// Copies only properties declared on <paramref name="dst"/>'s Built-in DSFX shader
        /// that also exist on <paramref name="src"/>. Avoids `new Material(src)` and
        /// `CopyPropertiesFromMaterial(src)` which carry over Unity 6 URP disabled-pass /
        /// tag / saved-property metadata that silently suppresses rendering in Built-in RP.
        /// </summary>
        private static void CopyDeclaredProperties(Material dst, Material src)
        {
            var sh = dst.shader;
            if (sh == null || src == null) return;
            var count = sh.GetPropertyCount();
            for (var i = 0; i < count; i++)
            {
                var id = sh.GetPropertyNameId(i);
                if (!src.HasProperty(id)) continue;
                switch (sh.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color:
                        dst.SetColor(id, src.GetColor(id));
                        break;
                    case ShaderPropertyType.Vector:
                        dst.SetVector(id, src.GetVector(id));
                        break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        dst.SetFloat(id, src.GetFloat(id));
                        break;
                    case ShaderPropertyType.Int:
                        dst.SetInt(id, src.GetInt(id));
                        break;
                    case ShaderPropertyType.Texture:
                        dst.SetTexture(id, src.GetTexture(id));
                        dst.SetTextureScale(id, src.GetTextureScale(id));
                        dst.SetTextureOffset(id, src.GetTextureOffset(id));
                        break;
                }
            }
        }

        private void ApplyRecipeState(Material clone, Material source, ShaderRecipe recipe)
        {

            // ---- branch selectors ------------------------------------------------
            if (clone.HasProperty(Id.BasicMode))         clone.SetInt(Id.BasicMode, recipe.basicMode);
            if (clone.HasProperty(Id.DistortMode))       clone.SetInt(Id.DistortMode, recipe.distortMode);
            if (clone.HasProperty(Id.StepDistortMode))   clone.SetInt(Id.StepDistortMode, recipe.stepDistortMode);
            if (clone.HasProperty(Id.SmokeMode))         clone.SetInt(Id.SmokeMode, recipe.smokeMode);
            if (clone.HasProperty(Id.WaterMode))         clone.SetInt(Id.WaterMode, recipe.waterMode);
            if (clone.HasProperty(Id.UseColor0))         clone.SetInt(Id.UseColor0, recipe.useColor0);

            // ---- blend -----------------------------------------------------------
            var src = recipe.srcBlend;
            var dst = recipe.dstBlend;
            var srcA = recipe.srcBlendAlpha;
            var dstA = recipe.dstBlendAlpha;

            if (recipe.blendFromMaterial)
            {
                // Only the _1a family really reads these on the official asset; honour what
                // the material serialised, otherwise keep the official default pair.
                var s1 = ReadFloat(source, Id.SrcBlend, Id.SrcBlend, -1f);
                var d1 = ReadFloat(source, Id.DstBlend, Id.DstBlend, -1f);
                var s2 = ReadFloat(source, Id.SrcBlendAlpha, Id.SrcBlendAlpha, -1f);
                var d2 = ReadFloat(source, Id.DstBlendAlpha, Id.DstBlendAlpha, -1f);
                if (s1 >= 0f && d1 >= 0f)
                {
                    src = Mathf.RoundToInt(s1);
                    dst = Mathf.RoundToInt(d1);
                }
                if (s2 >= 0f) srcA = Mathf.RoundToInt(s2);
                if (d2 >= 0f) dstA = Mathf.RoundToInt(d2);
            }

            clone.SetInt(Id.SrcBlend, src);
            clone.SetInt(Id.DstBlend, dst);
            clone.SetInt(Id.SrcBlendAlpha, srcA);
            clone.SetInt(Id.DstBlendAlpha, dstA);

            // ---- depth / cull ----------------------------------------------------
            // Official behaviour: _0 shaders bind _Cull_Mode/_ZTest_Mode/_ZWrite_Mode,
            // while _1a shaders bind _Cull/_ZTest/_ZWrite. Read with fallback and write
            // both sets so every material keeps its authored depth/cull state.
            var cullAuthored = ReadFloat(source, Id.CullMode, Id.CullLegacy, -1f);
            var cull = Mathf.RoundToInt(cullAuthored >= 0f ? cullAuthored : recipe.cullMode);
            var zTestAuthored = ReadFloat(source, Id.ZTestMode, Id.ZTestLegacy, -1f);
            var zTest = Mathf.RoundToInt(zTestAuthored >= 0f ? zTestAuthored : recipe.zTest);
            if (zTest <= 0) zTest = ZTestLEqual;
            var zWriteAuthored = ReadFloat(source, Id.ZWriteMode, Id.ZWriteLegacy, -1f);
            var zWrite = Mathf.RoundToInt(zWriteAuthored >= 0f ? zWriteAuthored : recipe.zWrite);

            clone.SetInt(Id.CullMode, cull);
            clone.SetInt(Id.ZTestMode, zTest);
            clone.SetInt(Id.ZWriteMode, zWrite);

            if (clone.HasProperty(Id.CullLegacy))   clone.SetFloat(Id.CullLegacy, cull);
            if (clone.HasProperty(Id.ZTestLegacy))  clone.SetFloat(Id.ZTestLegacy, zTest);
            if (clone.HasProperty(Id.ZWriteLegacy)) clone.SetFloat(Id.ZWriteLegacy, zWrite);

            clone.SetFloat(Id.ZOffsetFactor, ReadFloat(source, Id.ZOffsetFactor, Id.ZOffsetFactor, 0f));
            clone.SetFloat(Id.ZOffsetUnits, ReadFloat(source, Id.ZOffsetUnits, Id.ZOffsetUnits, 0f));

            // ---- _RGBRGBA / _Multiply defaults -----------------------------------
            // _RGBRGBA is a channel SELECTOR in the official shader:
            //   0 -> alpha := tex.r    (textures whose coverage lives in the red channel)
            //   1 -> alpha := tex.a
            // Nothing else. When a material never authored it, the shader's own default
            // applies - that is what the recipe stores.
            if (recipe.rgbRgba >= 0f && clone.HasProperty(Id.RgbRgba) &&
                ReadFloat(source, Id.RgbRgba, Id.RgbRgba, -1f) < 0f)
            {
                clone.SetFloat(Id.RgbRgba, recipe.rgbRgba);
            }
            if (recipe.hasMultiply && clone.HasProperty(Id.Multiply) &&
                ReadFloat(source, Id.Multiply, Id.Multiply, -1f) < 0f)
            {
                clone.SetFloat(Id.Multiply, recipe.multiply);
            }

            // ---- texture slot ----------------------------------------------------
            // BA keeps the main texture under different property names per shader; pick the
            // slot whose texture the material actually holds.
            if (clone.HasProperty(Id.TexSlotMode))
            {
                int autoTexSlot = recipe.texSlotMode;
                bool slot0 = HasTexture(clone, "_Texture");
                bool slot1 = HasTexture(clone, "_Tex_Main");
                bool slot2 = HasTexture(clone, "_FX_TEX_FocusLine");
                bool slot3 = HasTexture(clone, "_Main_TexRGBA");
                bool filled = (autoTexSlot == 0 && slot0) || (autoTexSlot == 1 && slot1)
                           || (autoTexSlot == 2 && slot2) || (autoTexSlot == 3 && slot3);
                if (!filled)
                {
                    if      (slot0) autoTexSlot = 0;
                    else if (slot1) autoTexSlot = 1;
                    else if (slot2) autoTexSlot = 2;
                    else if (slot3) autoTexSlot = 3;
                }
                clone.SetInt(Id.TexSlotMode, autoTexSlot);
            }

            // Preserve HDR emission in _Color.rgb.
            // Keep the queue the BA material asked for (3016 / 3049 / 4000 ...): the
            // transparent sort inside the band depends on it, and those are all
            // transparent-range values that stay behind the dialogue canvas.
            var queue = source.renderQueue;
            clone.renderQueue = queue >= 2000 && queue < 5000 ? queue : (int)RenderQueue.Transparent;
        }

        private static bool HasTexture(Material material, string name)
        {
            return material.HasProperty(name) && material.GetTexture(name) != null;
        }

        /// <summary>
        /// Reads a float property that BA stores under either of two names, without touching
        /// the material when neither exists.
        /// </summary>
        private static float ReadFloat(Material source, int primary, int fallback, float whenMissing)
        {
            if (source.HasProperty(primary)) return source.GetFloat(primary);
            if (fallback != primary && source.HasProperty(fallback)) return source.GetFloat(fallback);
            return whenMissing;
        }

        private static bool IsKnownDsfxShader(string shaderName)
        {
            var shortName = shaderName.StartsWith("DSFX/", StringComparison.OrdinalIgnoreCase)
                ? shaderName.Substring(5)
                : shaderName;
            switch (shortName)
            {
                case "FX_SHADER_AlphaBlend_0":
                case "FX_SHADER_AlphaBlend_1":
                case "FX_SHADER_AlphaBlend_2_Roz":
                case "FX_SHADER_Additive_0":
                case "FX_SHADER_AlphaBlend_Add":
                case "FX_SHADER_AlphaBlend_Add_Mask_0":
                case "FX_SHADER_AlphaBlend_Add_Mask_1":
                case "FX_SHADER_AlphaBlend_Add_Distort_0":
                case "FX_SHADER_AlphaBlend_Add_Distort_1a":
                case "FX_SHADER_AlphaBlend_Add_Double_Distort_0":
                case "FX_SHADER_AlphaBlend_Add_Double_Distort_1a":
                case "FX_SHADER_Multiplicative_0":
                case "FX_SHADER_Multiplicative_Distort_0":
                case "FX_SHADER_AlwaysView_Add":
                case "FX_SHADER_AlwaysView_AlphaBlend_0":
                case "FX_SHADER_Step_0":
                case "FX_SHADER_Step_2side_0":
                case "FX_SHADER_Step_Shadow_0":
                case "FX_SHADER_Step_VertexNormal_0":
                case "FX_SHADER_Step_Distort_0":
                case "FX_SHADER_Step_2side_Distort_0":
                case "FX_SHADER_Step_Shadow_Distortion_0":
                case "FX_SHADER_Two_Step_Distort_0":
                case "FX_SHADER_Fire_Step_Distort_View_0":
                case "FX_SHADER_Explosion_Smoke_0":
                case "FX_SHADER_Explosion_Smoke_Distortion_0":
                case "FX_SHADER_Explosion_Smoke_Flowmap_0":
                case "FX_SHADER_Explosion_Smoke_Mask_0":
                case "FX_SHADER_Explosion_Smoke_Blur_0":
                case "FX_SHADER_Explosion_Smoke_Blur_1a":
                case "FX_SHADER_Water_Distortion_0":
                case "FX_SHADER_Water_Distortion_Blur_0":
                    return true;
                default:
                    return false;
            }
        }

        // ---------------------------------------------------------------- playback

        /// <summary>
        /// Applies the user's intensity multiplier to every particle system's start size and
        /// colour. Non-1 values are applied multiplicatively on top of the prefab's own values.
        /// </summary>
        private static void ApplyIntensity(GameObject instance, float intensity)
        {
            if (Mathf.Approximately(intensity, 1f)) return;

            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var ps in systems)
            {
                var main = ps.main;
                var scale = Mathf.Max(0.05f, intensity);

                main.startSize = ScaleMinMaxCurve(main.startSize, scale);

                // startColor is a struct copy on read; it has to be written back or the
                // change is silently discarded.
                var color = main.startColor;
                if (color.mode == ParticleSystemGradientMode.Color)
                {
                    var c = color.color;
                    color.color = new Color(c.r, c.g, c.b, Mathf.Clamp01(c.a * scale));
                }
                else
                {
                    color.colorMin = new Color(color.colorMin.r, color.colorMin.g, color.colorMin.b,
                        Mathf.Clamp01(color.colorMin.a * scale));
                    color.colorMax = new Color(color.colorMax.r, color.colorMax.g, color.colorMax.b,
                        Mathf.Clamp01(color.colorMax.a * scale));
                }
                main.startColor = color;
            }
        }

        /// <summary>
        /// Turns the prefab's authoring-time playback into "already running" playback:
        /// looping systems loop, one-shots (EyeClose / EyeOpen / TvTurnOff / Teleport) play once
        /// and then hold their final frame, which is what BA's scenario script relied on.
        /// </summary>
        private static void ApplyPlayback(GameObject instance)
        {
            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var ps in systems)
            {
                if (!ps.gameObject.activeInHierarchy) continue;

                var main = ps.main;

                if (!main.loop)
                {
                    // One-shots must start from frame zero when the command runs.
                    // Use withChildren:false so looping child emitters (prewarm rain/snow
                    // sub-systems) are NOT cleared — only this single system is reset.
                    ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
                else if (main.prewarm)
                {
                    // Prewarm in the final scaled coordinate space.
                    ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    var simDur = Mathf.Max(main.duration, 0.5f);
                    ps.Simulate(simDur, false, true, true);
                }

                // Preserve disabled emission on containers that have no particle material.
                if (!ps.isPlaying)
                {
                    ps.Play(false);
                }
            }

            var animators = instance.GetComponentsInChildren<Animator>(true);
            foreach (var animator in animators)
            {
                if (animator == null) continue;
                animator.enabled = true;
                animator.speed = 1f;
                if (animator.runtimeAnimatorController != null && animator.gameObject.activeInHierarchy)
                {
                    animator.Play(0, 0, 0f);
                }
            }
        }

        /// <summary>
        /// Ensures every ParticleSystem under the instance inherits the viewport scale correctly.
        ///
        /// Rule: use Hierarchy mode (so the 0.0125 root scale propagates) UNLESS the particle
        /// was authored in world-space units with scalingMode=Local AND its own startSize is small
        /// (< 25 world units) AND its own localScale is also small (< 10).  Those are particles
        /// already authored in world-space and switching to Hierarchy would shrink them 80x.
        ///
        /// Raises maxParticleSize to 10 on every renderer so Unity's 0.5 cap doesn't clip
        /// full-screen mask quads and large atmospheric particles.
        /// </summary>
        private static List<Renderer> FixupParticleSystems(GameObject instance)
        {
            var reoriented = new List<Renderer>();
            var cam = Camera.main;
            var aspect = cam != null && cam.aspect > 0.001f ? cam.aspect : (16f / 9f);
            var localWorldScale = ArisStudio.Spr.OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var ps in systems)
            {
                if (ps == null) continue;
                var main = ps.main;
                // Off-screen emitters can still send particles into the viewport.
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

                // Determine if this particle was authored in self-contained world units:
                // scalingMode == Local  AND  own localScale < 10  AND  startSize < 25.
                bool keepLocal = false;
                if (main.scalingMode == ParticleSystemScalingMode.Local)
                {
                    float ownScale = Mathf.Max(
                        Mathf.Abs(ps.transform.localScale.x),
                        Mathf.Max(Mathf.Abs(ps.transform.localScale.y), Mathf.Abs(ps.transform.localScale.z)));
                    var sz = main.startSize;
                    float startSz = sz.mode == ParticleSystemCurveMode.Constant
                        ? sz.constant
                        : (sz.mode == ParticleSystemCurveMode.TwoConstants
                            ? Mathf.Max(sz.constantMin, sz.constantMax)
                            : sz.curveMultiplier);
                    keepLocal = (ownScale < 10f) && (startSz < 25f);
                }

                if (keepLocal)
                {
                    if (main.startSize3D)
                    {
                        main.startSizeX = ScaleMinMaxCurve(main.startSizeX, localWorldScale);
                        main.startSizeY = ScaleMinMaxCurve(main.startSizeY, localWorldScale);
                        main.startSizeZ = ScaleMinMaxCurve(main.startSizeZ, localWorldScale);
                    }
                    else
                    {
                        main.startSize = ScaleMinMaxCurve(main.startSize, localWorldScale);
                    }

                    main.startSpeed = ScaleMinMaxCurve(main.startSpeed, localWorldScale);

                    var shape = ps.shape;
                    if (shape.enabled)
                    {
                        shape.scale *= localWorldScale;
                        shape.radius *= localWorldScale;
                    }

                    var vel = ps.velocityOverLifetime;
                    if (vel.enabled)
                    {
                        vel.x = ScaleMinMaxCurve(vel.x, localWorldScale);
                        vel.y = ScaleMinMaxCurve(vel.y, localWorldScale);
                        vel.z = ScaleMinMaxCurve(vel.z, localWorldScale);
                    }
                }
                else
                {
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                }
            }

            var renderers = instance.GetComponentsInChildren<ParticleSystemRenderer>(true);
            foreach (var r in renderers)
            {
                if (r == null) continue;
                if (r.maxParticleSize < 10f)
                {
                    r.maxParticleSize = 10f;
                }
                // sortingFudge is NOT cleared here: ApplyDepthControl() ranks the
                // renderers by exactly that value (FocusLine -900, TvTurnOff's CRT line
                // -10, BigDust's back smoke +200) and only zeroes it afterwards.
            }

            FaceFlatMeshParticles(instance, reoriented);
            return reoriented;
        }

        private static ParticleSystem.MinMaxCurve ScaleMinMaxCurve(ParticleSystem.MinMaxCurve curve, float factor)
        {
            switch (curve.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    curve.constant *= factor;
                    break;
                case ParticleSystemCurveMode.TwoConstants:
                    curve.constantMin *= factor;
                    curve.constantMax *= factor;
                    break;
                case ParticleSystemCurveMode.Curve:
                case ParticleSystemCurveMode.TwoCurves:
                    curve.curveMultiplier *= factor;
                    break;
            }
            return curve;
        }

        /// <summary>
        /// Supply a white vertex color where a missing COLOR stream would zero the shader output.
        /// </summary>
        private void EnsureMeshVertexColors(GameObject instance)
        {
            var filters = instance.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in filters)
            {
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount <= 0) continue;
                if ((src.colors32 != null && src.colors32.Length == src.vertexCount) ||
                    (src.colors != null && src.colors.Length == src.vertexCount))
                {
                    continue;
                }

                var srcId = src.GetInstanceID();
                if (!vertexColorMeshCache.TryGetValue(srcId, out var copy) || copy == null)
                {
                    copy = UnityEngine.Object.Instantiate(src);
                    copy.name = src.name + " (VertexColors)";
                    copy.hideFlags = HideFlags.HideAndDontSave;
                    var whites = new Color32[copy.vertexCount];
                    var white = new Color32(255, 255, 255, 255);
                    for (var i = 0; i < whites.Length; i++) whites[i] = white;
                    copy.colors32 = whites;
                    vertexColorMeshCache[srcId] = copy;
                }

                mf.sharedMesh = copy;
            }
        }

        private static void FaceFlatMeshParticles(GameObject instance, List<Renderer> reoriented)
        {
            // Flat meshes render as two-sided cards.
            var meshRenderers = instance.GetComponentsInChildren<MeshRenderer>(true);
            foreach (var mr in meshRenderers)
            {
                if (mr == null) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    var b = mf.sharedMesh.bounds;
                    if (b.size.z <= Mathf.Max(b.size.x, b.size.y) * 0.05f)
                    {
                        reoriented.Add(mr);
                    }
                }
            }

            var renderers = instance.GetComponentsInChildren<ParticleSystemRenderer>(true);
            foreach (var r in renderers)
            {
                if (r == null) continue;

                // Local-aligned billboards can spin past 90 degrees and expose their back face.
                if ((r.renderMode == ParticleSystemRenderMode.Billboard ||
                     r.renderMode == ParticleSystemRenderMode.Stretch) &&
                    r.alignment == ParticleSystemRenderSpace.Local)
                {
                    reoriented.Add(r);
                    continue;
                }

                if (r.renderMode != ParticleSystemRenderMode.Mesh) continue;
                if (r.mesh == null) continue;

                var bounds = r.mesh.bounds;
                // XY-plane mesh particles already face the camera.
                if (bounds.size.z <= Mathf.Max(bounds.size.x, bounds.size.y) * 0.05f)
                {
                    reoriented.Add(r);
                    continue;
                }

                // flat in Y (the XZ-plane case) - turn to face the camera
                if (bounds.size.y > Mathf.Max(bounds.size.x, bounds.size.z) * 0.05f) continue;

                var ps = r.GetComponent<ParticleSystem>();
                if (ps == null) continue;
                var main = ps.main;
                // Keep simulating particles that can travel into view.
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

                // Only Local / World alignment shares the transform's orientation.
                if (r.alignment == ParticleSystemRenderSpace.View) continue;

                var euler = r.transform.localEulerAngles;
                r.transform.localEulerAngles = new Vector3(euler.x - 90f, euler.y, euler.z);

                reoriented.Add(r);

                // spin inside the new plane instead of tilting the spikes out of it
                if (!main.startRotation3D)
                {
                    var spin = main.startRotation;
                    main.startRotation3D = true;
                    main.startRotationX = 0f;
                    main.startRotationY = spin;
                    main.startRotationZ = 0f;
                }
            }
        }

        private static void DisableAudio(GameObject instance)
        {
            var sources = instance.GetComponentsInChildren<AudioSource>(true);
            foreach (var source in sources)
            {
                if (source == null) continue;
                source.playOnAwake = false;
                source.Stop();
                source.enabled = false;
            }

            var behaviours = instance.GetComponentsInChildren<MonoBehaviour>(true);
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null) continue;
                var typeName = behaviour.GetType().Name;
                if (typeName == "AudioPlayer")
                {
                    behaviour.enabled = false;
                }
            }
        }
    }
}

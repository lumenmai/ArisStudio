using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Spr
{
    public class SprFactory : MonoBehaviour, ISnappableStageModule
    {
        private const string AssetRegistryScope = "Spr";

        public DebugConsole debugConsole;
        public Material defMaterial, commMaterial;

        private GameObject sprBaseGo;

        private string sprDataPath, charDataPath;
        // 官方 Spine 缩放：0.01 * 111 * WorldUnitsPerPixel = 1 / 75 = 0.013333333f
        private const float SprScale = 0.01f * 111f * OfficialScenarioSpace.WorldUnitsPerPixel;

        // 官方动态说话/出场置顶层级段（后排 1..99，前排 100..999，严格低于情绪气泡层与 FrontSide >= 2000）
        private const int BackRowSortingOrderMin = 1;
        private const int BackRowSortingOrderMax = 99;
        private const int FrontRowSortingOrderMin = 100;
        private const int FrontRowSortingOrderMax = 999;
        private const int FrontSideMinSortingOrder = 2000;

        Dictionary<string, GameObject> ssList = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, string> idToAssetName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> spriteSortingOrders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int nextBackRowSortingOrder = BackRowSortingOrderMin;
        private int nextFrontRowSortingOrder = FrontRowSortingOrderMin;
        private bool frontSideSortingEnsured;
        // Dictionary<string, GameObject> charList = new Dictionary<string, GameObject>();

        List<string> showList = new List<string>();
        // 已被显式定位（槽位/坐标/移动/滑入目标/排位结果）的角色；未定位者在 ApplyLayout 中排到最后
        private readonly HashSet<string> positionedSprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool autoLayoutEnabled = false;
        private float autoLayoutSpeed = 0f;

        // 官方 UIScenarioNew 槽位坐标 (2960x1440 Constraint.Fit -> 16:9 1665px * WorldUnitsPerPixel = 20/1665)
        private const float SlotF1X = -925f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF2X = -435f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF3X = 0f;
        private const float SlotF4X = 435f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF5X = 925f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotB1X = -535f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotB2X = 0f;
        private const float SlotB3X = 535f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotBackY = 185f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotFrontScale = 1.0008f;
        private const float SlotBackScale = 0.8f;
        private const float NonSpeakerBrightness = 0.41f;

        // SFill/Comm/Glitch 均为 ZWrite Off，统一 z=0 配合 sortingOrder 排序可彻底消除深度拦截与 Z-fighting
        private static readonly float[] Layout1X = { SlotF3X };
        private static readonly float[] Layout1Z = { 0f };
        private static readonly float[] Layout2X = { SlotF2X, SlotF4X };
        private static readonly float[] Layout2Z = { 0f, 0f };
        private static readonly float[] Layout3X = { SlotF1X, SlotF3X, SlotF5X };
        private static readonly float[] Layout3Z = { 0f, 0f, 0f };
        private static readonly float[] Layout4X = { SlotF1X, SlotF2X, SlotF4X, SlotF5X };
        private static readonly float[] Layout4Z = { 0f, 0f, 0f, 0f };
        private static readonly float[] Layout5X = { SlotF1X, SlotF2X, SlotF3X, SlotF4X, SlotF5X };
        private static readonly float[] Layout5Z = { 0f, 0f, 0f, 0f, 0f };

        private void Start()
        {
            sprBaseGo = GameObject.Find("SprBase").gameObject;
            EnsureFrontSideCanvasAboveCharacters();
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            RuntimeAssetRegistry.Shared.ClearScope(AssetRegistryScope);
        }

        public bool HasActiveTransition
        {
            get
            {
                foreach (var kv in ssList)
                {
                    var sprGo = kv.Value;
                    if (sprGo == null) continue;

                    var sprState = sprGo.GetComponent<SprState>();
                    if (sprState != null && sprState.HasActiveTransition) return true;

                    var sprMove = sprGo.GetComponent<SprMove>();
                    if (sprMove != null && sprMove.HasActiveTransition) return true;

                    var sprAnim = sprGo.GetComponent<SprAnimation>();
                    if (sprAnim != null && sprAnim.HasActiveTransition) return true;
                }

                return false;
            }
        }

        public void SnapActiveTransitionsToEnd()
        {
            var snapshot = new List<GameObject>(ssList.Count);
            foreach (var kv in ssList)
            {
                if (kv.Value != null)
                {
                    snapshot.Add(kv.Value);
                }
            }

            for (var i = 0; i < snapshot.Count; i++)
            {
                var sprGo = snapshot[i];
                if (sprGo == null) continue;

                // 先收口动作（含 falldown 自动隐藏结算），再收口移动/侧滑/特写，最后收口淡入淡出
                var sprAnim = sprGo.GetComponent<SprAnimation>();
                if (sprAnim != null && sprAnim.HasActiveTransition)
                {
                    sprAnim.SnapAnimationToEnd();
                }

                var sprMove = sprGo.GetComponent<SprMove>();
                if (sprMove != null && sprMove.HasActiveTransition)
                {
                    sprMove.SnapTransitionsToEnd();
                }

                var sprState = sprGo.GetComponent<SprState>();
                if (sprState != null && sprState.HasActiveTransition)
                {
                    sprState.SnapTransitionToEnd();
                }
            }
        }

        public void SetSprDataPath(string rootPath)
        {
            if (SafePathResolver.IsHttpRoot(rootPath))
            {
                var trimmed = rootPath.Trim().TrimEnd('/');
                sprDataPath = $"{trimmed}/Spr";
                charDataPath = $"{trimmed}/Character";
            }
            else
            {
                var localRoot = SafePathResolver.StripFileUriPrefix(rootPath);
                sprDataPath = Path.Combine(localRoot, "Spr");
                charDataPath = Path.Combine(localRoot, "Character");
            }

            OldEmoticonScript.SetEmoticonDataPath(rootPath);
        }

        // ReSharper disable Unity.PerformanceAnalysis
        public void Initialize()
        {
            StopAllCoroutines();
            RuntimeAssetRegistry.Shared.ClearScope(AssetRegistryScope);

            foreach (var sprName in ssList)
            {
                if (sprName.Value == null) continue;
                var root = sprName.Value.transform.parent != null
                    ? sprName.Value.transform.parent.gameObject
                    : sprName.Value;
                RuntimeAssetRegistry.DestroyUnityObject(root);
            }

            ssList.Clear();
            idToAssetName.Clear();
            spriteSortingOrders.Clear();
            nextBackRowSortingOrder = BackRowSortingOrderMin;
            nextFrontRowSortingOrder = FrontRowSortingOrderMin;
            showList.Clear();
            positionedSprites.Clear();
            autoLayoutEnabled = false;
            autoLayoutSpeed = 0f;
        }

        private void EnsureFrontSideCanvasAboveCharacters()
        {
            if (frontSideSortingEnsured) return;
            var frontSideGo = GameObject.Find("FrontSide");
            if (frontSideGo == null) return;

            var frontCanvas = frontSideGo.GetComponent<Canvas>();
            if (frontCanvas != null && frontCanvas.sortingOrder < FrontSideMinSortingOrder)
            {
                frontCanvas.sortingOrder = FrontSideMinSortingOrder;
            }
            frontSideSortingEnsured = true;
        }

        private void PromoteCharacterSortingOrder(string id, GameObject sprGo)
        {
            if (string.IsNullOrEmpty(id) || sprGo == null) return;
            EnsureFrontSideCanvasAboveCharacters();

            var sprMove = sprGo.GetComponent<SprMove>();
            var isBackRow = sprMove != null && sprMove.IsBackRow;
            var bandMin = isBackRow ? BackRowSortingOrderMin : FrontRowSortingOrderMin;
            var bandMax = isBackRow ? BackRowSortingOrderMax : FrontRowSortingOrderMax;

            // 若该角色已处于目标排的最高层级，无需重复递增计数器
            if (spriteSortingOrders.TryGetValue(id, out var existingOrder) &&
                existingOrder >= bandMin && existingOrder <= bandMax)
            {
                var currentTop = (isBackRow ? nextBackRowSortingOrder : nextFrontRowSortingOrder) - 1;
                if (existingOrder == currentTop)
                {
                    sprGo.GetComponent<SprState>()?.SetSortingOrder(existingOrder);
                    return;
                }
            }

            if (isBackRow)
            {
                if (nextBackRowSortingOrder > BackRowSortingOrderMax)
                {
                    CompactRowSortingOrders(true);
                }
                var order = Mathf.Clamp(nextBackRowSortingOrder++, BackRowSortingOrderMin, BackRowSortingOrderMax);
                spriteSortingOrders[id] = order;
                sprGo.GetComponent<SprState>()?.SetSortingOrder(order);
            }
            else
            {
                if (nextFrontRowSortingOrder > FrontRowSortingOrderMax)
                {
                    CompactRowSortingOrders(false);
                }
                var order = Mathf.Clamp(nextFrontRowSortingOrder++, FrontRowSortingOrderMin, FrontRowSortingOrderMax);
                spriteSortingOrders[id] = order;
                sprGo.GetComponent<SprState>()?.SetSortingOrder(order);
            }
        }

        private void EnsureCharacterSortingOrderMatchesRow(string id, GameObject sprGo)
        {
            if (string.IsNullOrEmpty(id) || sprGo == null) return;
            var sprMove = sprGo.GetComponent<SprMove>();
            var isBackRow = sprMove != null && sprMove.IsBackRow;
            var bandMin = isBackRow ? BackRowSortingOrderMin : FrontRowSortingOrderMin;
            var bandMax = isBackRow ? BackRowSortingOrderMax : FrontRowSortingOrderMax;

            if (!spriteSortingOrders.TryGetValue(id, out var currentOrder) ||
                currentOrder < bandMin || currentOrder > bandMax)
            {
                PromoteCharacterSortingOrder(id, sprGo);
            }
            else
            {
                sprGo.GetComponent<SprState>()?.SetSortingOrder(currentOrder);
            }
        }

        private void CompactRowSortingOrders(bool isBackRow)
        {
            var bandMin = isBackRow ? BackRowSortingOrderMin : FrontRowSortingOrderMin;
            var bandMax = isBackRow ? BackRowSortingOrderMax : FrontRowSortingOrderMax;

            var rowEntries = new List<(string id, GameObject go, int order)>();
            foreach (var kv in ssList)
            {
                if (kv.Value == null) continue;
                var sprMove = kv.Value.GetComponent<SprMove>();
                var entryBackRow = sprMove != null && sprMove.IsBackRow;
                if (entryBackRow != isBackRow) continue;

                var existing = spriteSortingOrders.TryGetValue(kv.Key, out var o) ? o : bandMin;
                rowEntries.Add((kv.Key, kv.Value, existing));
            }

            rowEntries.Sort((a, b) => a.order.CompareTo(b.order));

            var cursor = bandMin;
            for (var i = 0; i < rowEntries.Count; i++)
            {
                var assigned = Mathf.Min(cursor, bandMax - 1);
                spriteSortingOrders[rowEntries[i].id] = assigned;
                rowEntries[i].go.GetComponent<SprState>()?.SetSortingOrder(assigned);
                if (cursor < bandMax - 1) cursor++;
            }

            if (isBackRow)
            {
                nextBackRowSortingOrder = cursor;
            }
            else
            {
                nextFrontRowSortingOrder = cursor;
            }
        }

        public bool HasLoadedSpr(string id)
        {
            return !string.IsNullOrEmpty(id) && ssList.TryGetValue(id, out var go) && go != null;
        }

        private ScenarioColorFilter? scenarioColorFilter;

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            scenarioColorFilter = filter;
            foreach (var sprite in ssList.Values)
            {
                if (sprite != null) sprite.GetComponent<SprState>()?.SetScenarioColorFilter(filter);
            }
        }

        private void RegisterLoadedSpr(string nameId, GameObject sprGo, IDisposable assetHandle)
        {
            if (ssList.TryGetValue(nameId, out var existingGo) && existingGo != null && existingGo != sprGo)
            {
                showList.Remove(nameId);
                positionedSprites.Remove(nameId);
                spriteSortingOrders.Remove(nameId);
                if (assetHandle == null)
                {
                    var oldRoot = existingGo.transform.parent != null ? existingGo.transform.parent.gameObject : existingGo;
                    RuntimeAssetRegistry.DestroyUnityObject(oldRoot);
                }
            }

            if (assetHandle != null)
            {
                RuntimeAssetRegistry.Shared.RegisterOrReplaceHandle(AssetRegistryScope, nameId, assetHandle);
            }

            ssList[nameId] = sprGo;
            if (scenarioColorFilter.HasValue)
            {
                sprGo.GetComponent<SprState>()?.SetScenarioColorFilter(scenarioColorFilter);
            }
            EnsureCharacterSortingOrderMatchesRow(nameId, sprGo);
        }

        private static Spine.Animation ResolveInitialIdleAnimation(SkeletonData skeletonData, string preferredIdle = null)
        {
            if (skeletonData == null) return null;

            if (!string.IsNullOrEmpty(preferredIdle))
            {
                var preferred = skeletonData.FindAnimation(preferredIdle);
                if (preferred != null) return preferred;
            }

            return skeletonData.FindAnimation("Idle_01")
                ?? skeletonData.FindAnimation("00")
                ?? (skeletonData.Animations != null && skeletonData.Animations.Count > 0
                    ? skeletonData.Animations.Items[0]
                    : null);
        }

        private static bool TryResolveAssetUri(
            string baseDirOrUrl,
            string relativeSubPath,
            out string requestUri,
            DebugConsole console)
        {
            if (SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, relativeSubPath, out requestUri, out _, out var pathError))
            {
                return true;
            }

            var msg = $"Blocked unsafe asset path '{relativeSubPath}': {pathError}";
            Debug.LogError(msg);
            console?.PrintLog($"<color=red>{msg}</color>");
            return false;
        }

        private static void DestroyTemporaryTextures(IList<Texture2D> textures)
        {
            if (textures == null) return;
            for (var i = 0; i < textures.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(textures[i]);
                textures[i] = null;
            }
        }

        private static void DestroyTemporarySpritesAndTextures(List<Sprite> sprites, List<Texture2D> textures)
        {
            if (sprites != null)
            {
                for (var i = 0; i < sprites.Count; i++)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(sprites[i]);
                }
                sprites.Clear();
            }

            if (textures != null)
            {
                for (var i = 0; i < textures.Count; i++)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(textures[i]);
                }
                textures.Clear();
            }
        }

        public bool TryGetCharacterAssetName(string id, out string assetName)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                assetName = null;
                return false;
            }

            return idToAssetName.TryGetValue(id.Trim(), out assetName);
        }

        private void RegisterCharacterAssetName(string nameId, string assetName)
        {
            if (string.IsNullOrWhiteSpace(nameId) || string.IsNullOrWhiteSpace(assetName))
            {
                return;
            }

            idToAssetName[nameId.Trim()] = assetName.Trim();
        }

        public void CreateSprGameObjectWithDef(string nameId, string sprName)
        {
            RegisterCharacterAssetName(nameId, sprName);
            StartCoroutine(LoadAndCreateSprGameObject(nameId, sprName, defMaterial));
        }

        public void CreateSprGameObjectWithComm(string nameId, string sprName)
        {
            RegisterCharacterAssetName(nameId, sprName);
            StartCoroutine(LoadAndCreateSprGameObject(nameId, sprName, commMaterial));
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator LoadAndCreateSprGameObject(string nameId, string sprName, Material stateMaterial)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var trimmedSprName = (sprName ?? string.Empty).Trim();
            if (!TryResolveAssetUri(sprDataPath, $"{trimmedSprName}.atlas", out var atlasUri, debugConsole) ||
                !TryResolveAssetUri(sprDataPath, $"{trimmedSprName}.skel", out var skelUri, debugConsole))
            {
                yield break;
            }

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion)) yield break;
                if (!CheckWebRequestSuccess(uwr, atlasUri, debugConsole)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var normalizedSprName = trimmedSprName.Replace('\\', '/');
            var lastSlash = normalizedSprName.LastIndexOf('/');
            var relDir = lastSlash >= 0 ? normalizedSprName.Substring(0, lastSlash) : string.Empty;
            var defaultPngFile = (lastSlash >= 0 ? normalizedSprName.Substring(lastSlash + 1) : normalizedSprName) + ".png";

            var pageFiles = ParseAtlasPageFiles(atlasTxt);
            if (pageFiles.Count == 0)
            {
                pageFiles.Add(defaultPngFile);
            }

            var textures = new Texture2D[pageFiles.Count];
            for (var i = 0; i < pageFiles.Count; i++)
            {
                var pageFile = pageFiles[i];
                var pageRelPath = string.IsNullOrEmpty(relDir) ? pageFile : $"{relDir}/{pageFile}";
                if (!TryResolveAssetUri(sprDataPath, pageRelPath, out var imgUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }

                byte[] imageData;
                using (var uwr = UnityWebRequest.Get(imgUri))
                {
                    yield return uwr.SendWebRequest();
                    if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    if (!CheckWebRequestSuccess(uwr, imgUri, debugConsole))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                if (!texture.LoadImage(imageData))
                {
                    RuntimeAssetRegistry.DestroyUnityObject(texture);
                    DestroyTemporaryTextures(textures);
                    var msg = $"Failed to decode texture image: {imgUri}";
                    Debug.LogError(msg);
                    debugConsole?.PrintLog($"<color=red>{msg}</color>");
                    yield break;
                }
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                if (!CheckWebRequestSuccess(uwr, skelUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            SkeletonDataAsset sprSkeletonDataAsset;
            SpineAssetHandle assetHandle = null;
            TextAsset atlasTextAsset = null;
            try
            {
                sprSkeletonDataAsset = CreateRuntimeSkeletonDataAsset(
                    trimmedSprName,
                    atlasTxt,
                    textures,
                    skelData,
                    stateMaterial,
                    SprScale,
                    out assetHandle,
                    out atlasTextAsset);
            }
            catch (Exception ex)
            {
                if (assetHandle != null)
                {
                    assetHandle.Dispose();
                }
                else
                {
                    DestroyTemporaryTextures(textures);
                }
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                var msg = $"Failed to parse Spine skeleton '{trimmedSprName}': {ex.Message}";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (sprSkeletonDataAsset == null ||
                !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                assetHandle?.Dispose();
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                yield break;
            }

            if (atlasTextAsset != null)
            {
                RuntimeAssetRegistry.Shared.RegisterTransientObject(AssetRegistryScope, atlasTextAsset);
            }

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            assetHandle.RootObject = sprBaseClone;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);
            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var defaultIdle = ResolveInitialIdleAnimation(skeletonAnimation.Skeleton?.Data);
            if (defaultIdle != null)
            {
                skeletonAnimation.AnimationState.SetAnimation(0, defaultIdle, true);
            }

            ApplyCharacterVerticalCalibration(sprGo);

            sprGo.GetComponent<SprState>().SprInit(defMaterial, commMaterial);
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo, assetHandle);

            debugConsole?.PrintLog($"Load Spr: <color=lime>{nameId}</color>");

            sprGo.SetActive(false);
        }

        public void CreateCustomGameObjectWithDef(string nameId, float scale, string idle, string customName, string[] imgList)
        {
            RegisterCharacterAssetName(nameId, customName);
            StartCoroutine(LoadAndCreateCustomGameObject(nameId, scale, idle, customName, imgList, defMaterial));
        }

        public void CreateCustomGameObjectWithComm(string nameId, float scale, string idle, string customName, string[] imgList)
        {
            RegisterCharacterAssetName(nameId, customName);
            StartCoroutine(LoadAndCreateCustomGameObject(nameId, scale, idle, customName, imgList, commMaterial));
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator LoadAndCreateCustomGameObject(string nameId, float scale, string idle, string customName, string[] imgList,
            Material stateMaterial)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var trimmedCustomName = (customName ?? string.Empty).Trim();
            if (!TryResolveAssetUri(sprDataPath, $"{trimmedCustomName}.atlas", out var atlasUri, debugConsole) ||
                !TryResolveAssetUri(sprDataPath, $"{trimmedCustomName}.skel", out var skelUri, debugConsole))
            {
                yield break;
            }

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion)) yield break;
                if (!CheckWebRequestSuccess(uwr, atlasUri, debugConsole)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var textureList = new List<Texture2D>();
            if (imgList != null)
            {
                for (var i = 0; i < imgList.Length; i++)
                {
                    var imgRel = imgList[i]?.Trim();
                    if (string.IsNullOrEmpty(imgRel)) continue;

                    if (!TryResolveAssetUri(sprDataPath, imgRel, out var imgUri, debugConsole))
                    {
                        DestroyTemporaryTextures(textureList);
                        yield break;
                    }

                    byte[] imageData;
                    using (var uwr = UnityWebRequest.Get(imgUri))
                    {
                        yield return uwr.SendWebRequest();
                        if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                        {
                            DestroyTemporaryTextures(textureList);
                            yield break;
                        }
                        if (!CheckWebRequestSuccess(uwr, imgUri, debugConsole))
                        {
                            DestroyTemporaryTextures(textureList);
                            yield break;
                        }
                        imageData = uwr.downloadHandler.data;
                    }

                    var texture = new Texture2D(1, 1);
                    if (!texture.LoadImage(imageData))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(texture);
                        DestroyTemporaryTextures(textureList);
                        var msg = $"Failed to decode custom texture image: {imgUri}";
                        Debug.LogError(msg);
                        debugConsole?.PrintLog($"<color=red>{msg}</color>");
                        yield break;
                    }
                    texture.name = Path.GetFileNameWithoutExtension(imgRel);
                    textureList.Add(texture);
                }
            }

            if (textureList.Count == 0)
            {
                var msg = $"Custom Spine '{nameId}' has no valid texture images.";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            var textures = textureList.ToArray();

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                if (!CheckWebRequestSuccess(uwr, skelUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            var appliedScale = SprScale * scale;
            SkeletonDataAsset sprSkeletonDataAsset;
            SpineAssetHandle assetHandle = null;
            TextAsset atlasTextAsset = null;
            try
            {
                sprSkeletonDataAsset = CreateRuntimeSkeletonDataAsset(
                    trimmedCustomName,
                    atlasTxt,
                    textures,
                    skelData,
                    stateMaterial,
                    appliedScale,
                    out assetHandle,
                    out atlasTextAsset);
            }
            catch (Exception ex)
            {
                if (assetHandle != null)
                {
                    assetHandle.Dispose();
                }
                else
                {
                    DestroyTemporaryTextures(textures);
                }
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                var msg = $"Failed to parse custom Spine skeleton '{trimmedCustomName}': {ex.Message}";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (sprSkeletonDataAsset == null ||
                !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                assetHandle?.Dispose();
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                yield break;
            }

            if (atlasTextAsset != null)
            {
                RuntimeAssetRegistry.Shared.RegisterTransientObject(AssetRegistryScope, atlasTextAsset);
            }

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            assetHandle.RootObject = sprBaseClone;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);
            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var idleAnim = ResolveInitialIdleAnimation(skeletonAnimation.Skeleton?.Data, idle);
            if (idleAnim != null)
            {
                skeletonAnimation.AnimationState.SetAnimation(0, idleAnim, true);
            }

            ApplyCharacterVerticalCalibration(sprGo);

            sprGo.GetComponent<SprState>().SprInit(defMaterial, commMaterial);
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo, assetHandle);

            debugConsole?.PrintLog($"Load Spr: <color=lime>{nameId}</color>");

            sprGo.SetActive(false);
        }

        private static void ApplyCharacterVerticalCalibration(GameObject sprGo)
        {
            // 官方固定 Char_Pos = (-33, -880) px 相对 Slot_*/TweenController 原点 (SlotPivotWorldY)，不再随骨架高度浮动
            const float officialCharPosX = -33f;
            const float officialCharPosY = -880f;
            var wuPerPx = OfficialScenarioSpace.WorldUnitsPerPixel;
            sprGo.transform.localPosition = new Vector3(
                officialCharPosX * wuPerPx,
                OfficialScenarioSpace.SlotPivotWorldY + officialCharPosY * wuPerPx,
                0f);
        }

        public static IEnumerator LoadRuntimeSkeletonDataAsset(
            string sprPath,
            string skeletonName,
            Material stateMaterial,
            float scale,
            Action<SkeletonDataAsset> onLoaded,
            DebugConsole console = null)
        {
            var atlasPath = $"{sprPath}.atlas";
            var skelPath = $"{sprPath}.skel";

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, atlasPath, console)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var pageFiles = ParseAtlasPageFiles(atlasTxt);
            if (pageFiles.Count == 0)
            {
                pageFiles.Add($"{Path.GetFileName(sprPath)}.png");
            }

            var textures = new Texture2D[pageFiles.Count];
            for (var i = 0; i < pageFiles.Count; i++)
            {
                var pageFile = pageFiles[i];
                var imgPath = ResolveAtlasPagePath(sprPath, pageFile);
                byte[] imageData;
                using (var uwr = UnityWebRequest.Get(imgPath))
                {
                    yield return uwr.SendWebRequest();
                    if (!CheckWebRequestSuccess(uwr, imgPath, console))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                if (!texture.LoadImage(imageData))
                {
                    RuntimeAssetRegistry.DestroyUnityObject(texture);
                    DestroyTemporaryTextures(textures);
                    var msg = $"Failed to decode texture image: {imgPath}";
                    Debug.LogError(msg);
                    console?.PrintLog($"<color=red>{msg}</color>");
                    yield break;
                }
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, skelPath, console))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            onLoaded(CreateRuntimeSkeletonDataAsset(
                skeletonName,
                atlasTxt,
                textures,
                skelData,
                stateMaterial,
                scale));
        }

        public static SkeletonDataAsset CreateRuntimeSkeletonDataAsset(
            string skeletonName,
            string atlasText,
            Texture2D[] textures,
            byte[] skelData,
            Material stateMaterial,
            float scale)
        {
            return CreateRuntimeSkeletonDataAsset(
                skeletonName,
                atlasText,
                textures,
                skelData,
                stateMaterial,
                scale,
                out _,
                out _);
        }

        private static SkeletonDataAsset CreateRuntimeSkeletonDataAsset(
            string skeletonName,
            string atlasText,
            Texture2D[] textures,
            byte[] skelData,
            Material stateMaterial,
            float scale,
            out SpineAssetHandle assetHandle,
            out TextAsset atlasTextAsset)
        {
            assetHandle = new SpineAssetHandle();
            if (textures != null)
            {
                for (var i = 0; i < textures.Length; i++)
                {
                    if (textures[i] != null) assetHandle.Textures.Add(textures[i]);
                }
            }

            atlasTextAsset = new TextAsset(atlasText);
            var materials = new Material[textures.Length];
            for (var i = 0; i < textures.Length; i++)
            {
                var mat = new Material(stateMaterial)
                {
                    mainTexture = textures[i]
                };
                SprState.ConfigureStraightAlphaMode(mat, true);
                materials[i] = mat;
                assetHandle.Materials.Add(mat);
            }

            var sprAtlasAsset = SpineAtlasAsset.CreateRuntimeInstance(atlasTextAsset, materials, true);
            assetHandle.AtlasAsset = sprAtlasAsset;

            var atlas = sprAtlasAsset.GetAtlas();
            if (atlas != null && atlas.Pages != null)
            {
                for (var i = 0; i < atlas.Pages.Count; i++)
                {
                    var page = atlas.Pages[i];
                    if (page != null && page.rendererObject is Material pageMat)
                    {
                        SprState.ConfigureStraightAlphaMode(pageMat, !page.pma);
                    }
                }
            }

            var attachmentLoader = new AtlasAttachmentLoader(atlas);
            var binary = new SkeletonBinary(attachmentLoader)
            {
                Scale = scale
            };

            SkeletonData skeletonData;
            using (var stream = new MemoryStream(skelData))
            {
                skeletonData = binary.ReadSkeletonData(stream);
            }

            skeletonData.Name = Path.GetFileNameWithoutExtension(skeletonName);

            var sprSkeletonDataAsset = ScriptableObject.CreateInstance<SkeletonDataAsset>();
            assetHandle.SkeletonDataAsset = sprSkeletonDataAsset;
            sprSkeletonDataAsset.Clear();
            sprSkeletonDataAsset.atlasAssets = new AtlasAssetBase[] { sprAtlasAsset };
            sprSkeletonDataAsset.scale = scale;
            // SkeletonDataAsset.GetSkeletonData() rejects null skeletonJSON even when skeletonData is populated.
            var skelTextAsset = new TextAsset(string.Empty)
            {
                name = skeletonName
            };
            sprSkeletonDataAsset.skeletonJSON = skelTextAsset;
            assetHandle.SkelTextAsset = skelTextAsset;

            var initMethod = typeof(SkeletonDataAsset).GetMethod(
                "InitializeWithData",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (initMethod == null)
            {
                throw new MissingMethodException(typeof(SkeletonDataAsset).FullName, "InitializeWithData");
            }
            initMethod.Invoke(sprSkeletonDataAsset, new object[] { skeletonData });

            return sprSkeletonDataAsset;
        }

        public static List<string> ParseAtlasPageFiles(string atlasText)
        {
            var pages = new List<string>();
            if (string.IsNullOrEmpty(atlasText)) return pages;

            var lines = atlasText.Replace("\r", string.Empty).Split('\n');
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.Contains(":")) continue;
                if (line.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !pages.Contains(line))
                {
                    pages.Add(line);
                }
            }

            return pages;
        }

        private static string ResolveAtlasPagePath(string sprPath, string pageFile)
        {
            var dirEnd = sprPath.LastIndexOfAny(new[] { '/', '\\' });
            if (dirEnd < 0) return pageFile;

            var baseDir = sprPath.Substring(0, dirEnd);
            if (sprPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                sprPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                sprPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return $"{baseDir}/{pageFile.TrimStart('/', '\\')}";
            }

            return Path.Combine(baseDir, pageFile);
        }

        private static bool CheckWebRequestSuccess(UnityWebRequest uwr, string resourcePath, DebugConsole console)
        {
            if (uwr.result == UnityWebRequest.Result.Success) return true;
            var msg = $"Failed to load {resourcePath}: {uwr.error}";
            Debug.LogError(msg);
            if (console != null) console.PrintLog($"<color=red>{msg}</color>");
            return false;
        }

        public void CreateCharGameObjectWithDef(string nameId, float scale, string charFolder, string[] charImgList)
        {
            RegisterCharacterAssetName(nameId, charFolder);
            StartCoroutine(LoadAndCreateCharacterGameObject(nameId, scale, charFolder, charImgList, defMaterial));
        }

        public void CreateCharGameObjectWithComm(string nameId, float scale, string charFolder, string[] charImgList)
        {
            RegisterCharacterAssetName(nameId, charFolder);
            StartCoroutine(LoadAndCreateCharacterGameObject(nameId, scale, charFolder, charImgList, commMaterial));
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator LoadAndCreateCharacterGameObject(string nameId, float scale, string charFolder, string[] charImgList,
            Material stateMaterial)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var charSpriteDic = new Dictionary<string, Sprite>();
            var createdTextures = new List<Texture2D>();
            var createdSprites = new List<Sprite>();
            Sprite firstSprite = null;
            var trimmedFolder = (charFolder ?? string.Empty).Trim();

            if (charImgList != null)
            {
                foreach (var i in charImgList)
                {
                    var sImg = i?.Trim();
                    if (string.IsNullOrEmpty(sImg)) continue;

                    var relSubPath = string.IsNullOrEmpty(trimmedFolder) ? sImg : $"{trimmedFolder}/{sImg}";
                    if (!TryResolveAssetUri(charDataPath, relSubPath, out var imgUri, debugConsole))
                    {
                        DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                        yield break;
                    }

                    byte[] imageData;
                    using (var uwr = UnityWebRequest.Get(imgUri))
                    {
                        yield return uwr.SendWebRequest();
                        if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                        {
                            DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                            yield break;
                        }
                        if (!CheckWebRequestSuccess(uwr, imgUri, debugConsole))
                        {
                            DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                            yield break;
                        }
                        imageData = uwr.downloadHandler.data;
                    }

                    var texture = new Texture2D(1, 1);
                    if (!texture.LoadImage(imageData))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(texture);
                        DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                        var msg = $"Failed to decode character image: {imgUri}";
                        Debug.LogError(msg);
                        debugConsole?.PrintLog($"<color=red>{msg}</color>");
                        yield break;
                    }

                    var spriteKey = Path.GetFileNameWithoutExtension(sImg);
                    texture.name = spriteKey;
                    createdTextures.Add(texture);

                    var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.4f));
                    sprite.name = spriteKey;
                    createdSprites.Add(sprite);

                    charSpriteDic[spriteKey] = sprite;
                    if (firstSprite == null)
                    {
                        firstSprite = sprite;
                    }
                }
            }

            if (charSpriteDic.Count == 0 || firstSprite == null)
            {
                DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                var msg = $"Failed to load character '{nameId}': no valid sprites loaded from '{trimmedFolder}'.";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                yield break;
            }

            var charBaseClone = Instantiate(sprBaseGo);
            charBaseClone.name = nameId;
            var charGo = charBaseClone.transform.Find("SprObject").gameObject;
            charGo.transform.localScale = new Vector3(scale, scale, 1);

            var handle = new SpriteSetHandle
            {
                RootObject = charBaseClone
            };
            handle.Sprites.AddRange(createdSprites);
            handle.Textures.AddRange(createdTextures);

            Material initialMat = null;
            if (stateMaterial != null)
            {
                initialMat = new Material(stateMaterial)
                {
                    name = stateMaterial.name + " (Instance)",
                    hideFlags = HideFlags.HideAndDontSave
                };
                SprState.ConfigureStraightAlphaMode(initialMat, true);
                handle.Materials.Add(initialMat);
            }

            var charSprite = charGo.AddComponent(typeof(SpriteRenderer)) as SpriteRenderer;
            if (charSprite != null)
            {
                charSprite.sprite = firstSprite;
                if (initialMat != null)
                {
                    charSprite.sharedMaterial = initialMat;
                }
            }

            charGo.GetComponent<SprState>().CharInit(charSpriteDic, defMaterial, commMaterial);
            charGo.GetComponent<OldSprEmotion>().InitEmoticon(scale);

            RegisterLoadedSpr(nameId, charGo, handle);
            charGo.SetActive(false);
        }

        public void DimAllActiveCharacters()
        {
            for (var i = 0; i < showList.Count; i++)
            {
                var s = showList[i];
                if (!ssList.TryGetValue(s, out var sprGo) || sprGo == null) continue;
                var sprState = sprGo.GetComponent<SprState>();
                if (sprState == null || sprState.IsComm || sprState.IsAnySilhouette) continue;
                sprState.HighLight(NonSpeakerBrightness);
            }
        }

        public void TextWithHl(string nameId)
        {
            foreach (var s in showList)
            {
                if (!ssList.TryGetValue(s, out var sprGo) || sprGo == null) continue;
                var isSpeaker = s == nameId;
                if (isSpeaker)
                {
                    PromoteCharacterSortingOrder(s, sprGo);
                }

                var sprState = sprGo.GetComponent<SprState>();
                if (sprState == null || sprState.IsComm) continue;
                if (isSpeaker)
                {
                    sprState.HighLight(1);
                }
                else
                {
                    sprState.HighLight(NonSpeakerBrightness);
                }
            }
        }

        public static bool TryResolveSlotAlias(string token, bool allowBareSlotNumber, out float x, out float defaultZ)
        {
            return TryResolveSlotAlias(token, allowBareSlotNumber, out x, out _, out defaultZ, out _);
        }

        public static bool TryResolveSlotAlias(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out float y,
            out float defaultZ,
            out float slotScale)
        {
            x = 0f;
            y = 0f;
            defaultZ = 0f;
            slotScale = 1f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "f1":
                    x = SlotF1X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f2":
                    x = SlotF2X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f3":
                    x = SlotF3X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f4":
                    x = SlotF4X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f5":
                    x = SlotF5X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "b1":
                    x = SlotB1X;
                    y = SlotBackY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                case "b2":
                    x = SlotB2X;
                    y = SlotBackY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                case "b3":
                    x = SlotB3X;
                    y = SlotBackY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                default:
                    return false;
            }
        }

        public static bool TryParseTargetX(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out bool hasDefaultZ,
            out float defaultZ)
        {
            return TryParseTargetX(token, allowBareSlotNumber, out x, out _, out hasDefaultZ, out defaultZ, out _);
        }

        public static bool TryParseTargetX(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out float y,
            out bool hasDefaultZ,
            out float defaultZ,
            out float slotScale)
        {
            x = 0f;
            y = 0f;
            hasDefaultZ = false;
            defaultZ = 0f;
            slotScale = 1f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            if (allowBareSlotNumber)
            {
                if (TryResolveSlotAlias(token, true, out x, out y, out defaultZ, out slotScale))
                {
                    hasDefaultZ = true;
                    return true;
                }

                return TryParseFloat(token, out x);
            }

            if (TryParseFloat(token, out x))
            {
                return true;
            }

            if (TryResolveSlotAlias(token, false, out x, out y, out defaultZ, out slotScale))
            {
                hasDefaultZ = true;
                return true;
            }

            return false;
        }

        private static bool TryParseFloat(string token, out float value)
        {
            return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseAutoLayoutToggle(string token, out bool enabled)
        {
            enabled = false;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "on":
                case "true":
                case "1":
                    enabled = true;
                    return true;
                case "off":
                case "false":
                case "0":
                    enabled = false;
                    return true;
                default:
                    return false;
            }
        }

        private static float GetSpriteLocalZ(GameObject sprGo, SprMove sprMove)
        {
            var posTransform = sprMove != null && sprMove.sprBase != null
                ? sprMove.sprBase.transform
                : sprGo.transform.parent;
            return posTransform != null ? posTransform.localPosition.z : 0f;
        }

        private static void ApplyDefaultZIfUnset(GameObject sprGo, SprMove sprMove, bool hasDefaultZ, float defaultZ)
        {
            if (hasDefaultZ && Mathf.Abs(GetSpriteLocalZ(sprGo, sprMove)) < 0.5f)
            {
                sprMove.SetZ(defaultZ);
            }
        }

        private void ApplySlotPosition(
            string id,
            GameObject sprGo,
            float targetX,
            float slotY,
            bool hasDefaultZ,
            float defaultZ,
            float slotScale)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprMove.SetX(targetX);
            sprMove.ApplySlotTransform(slotY, slotScale);
            ApplyDefaultZIfUnset(sprGo, sprMove, hasDefaultZ, defaultZ);
            EnsureCharacterSortingOrderMatchesRow(id, sprGo);
            positionedSprites.Add(id);
        }

        private void RemoveFromShowList(string id)
        {
            showList.Remove(id);
            positionedSprites.Remove(id);
        }

        private void SlideSpriteIn(string id, GameObject sprGo, bool fromRight, string[] l)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();

            var targetX = sprMove.GetX();
            if (l.Length >= 4 &&
                TryParseTargetX(l[3], true, out var parsedX, out var slotY, out var hasDefaultZ, out var defaultZ, out var slotScale))
            {
                targetX = parsedX;
                sprMove.ApplySlotTransform(slotY, slotScale);
                ApplyDefaultZIfUnset(sprGo, sprMove, hasDefaultZ, defaultZ);
                positionedSprites.Add(id);
            }

            AddToShowList(id);
            PromoteCharacterSortingOrder(id, sprGo);
            SetSpriteVisibilityDirect(sprGo, true);
            sprMove.SlideInFromSide(fromRight, targetX);
        }

        private void SlideSpriteOut(string id, GameObject sprGo, bool toRight)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprMove.SlideOutToSide(toRight, () =>
            {
                SetSpriteVisibilityDirect(sprGo, false);
                RemoveFromShowList(id);
            });
        }

        private static bool TryParseFallDownAutoHideArg(string token, out bool autoHide)
        {
            autoHide = true;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "keep":
                case "nohide":
                case "stay":
                case "false":
                case "0":
                    autoHide = false;
                    return true;
                case "auto":
                case "autohide":
                case "hide":
                case "true":
                case "1":
                    autoHide = true;
                    return true;
                default:
                    return false;
            }
        }

        private void FallDownSprite(string id, GameObject sprGo, bool toRight, bool autoHide)
        {
            var sprAnim = sprGo.GetComponent<SprAnimation>();
            if (sprAnim == null) return;

            if (autoHide)
            {
                sprAnim.FallDown(toRight, () =>
                {
                    SetSpriteVisibilityDirect(sprGo, false);
                    RemoveFromShowList(id);
                }, restoreBaselineOnComplete: true);
            }
            else
            {
                sprAnim.FallDown(toRight, null, restoreBaselineOnComplete: false);
            }
        }

        private void AddToShowList(string id)
        {
            if (!showList.Contains(id))
            {
                showList.Add(id);
            }
        }

        public void ApplyLayout(float speed = 0f)
        {
            // 收集有效条目 (id, sprGo, orderIndex)，orderIndex 为在 showList 中的先后顺序
            var entries = new List<(string id, GameObject sprGo, int orderIndex, float sortX)>(showList.Count);
            for (var orderIndex = 0; orderIndex < showList.Count; orderIndex++)
            {
                var id = showList[orderIndex];
                if (!ssList.TryGetValue(id, out var sprGo) || sprGo == null) continue;

                var sprMove = sprGo.GetComponent<SprMove>();
                // 显式位于后排槽位 (B1..B3) 的角色不参与前排自动排位，保留其后排坐标与 0.8 缩放
                if (sprMove != null && sprMove.IsBackRow) continue;

                var sortX = sprMove != null && positionedSprites.Contains(id)
                    ? sprMove.GetEffectiveX()
                    : float.PositiveInfinity;
                entries.Add((id, sprGo, orderIndex, sortX));
            }

            var count = entries.Count;
            if (count == 0) return;

            // 稳定排序：已定位者按有效 X 升序，未定位者 (+Inf) 排在最后；相等时按 orderIndex 升序
            entries.Sort((a, b) =>
            {
                var cmp = a.sortX.CompareTo(b.sortX);
                return cmp != 0 ? cmp : a.orderIndex.CompareTo(b.orderIndex);
            });

            for (var i = 0; i < count; i++)
            {
                var sprGo = entries[i].sprGo;
                var sprMove = sprGo.GetComponent<SprMove>();
                if (sprMove == null) continue;

                float targetX;
                float targetZ;
                switch (count)
                {
                    case 1:
                        targetX = Layout1X[i];
                        targetZ = Layout1Z[i];
                        break;
                    case 2:
                        targetX = Layout2X[i];
                        targetZ = Layout2Z[i];
                        break;
                    case 3:
                        targetX = Layout3X[i];
                        targetZ = Layout3Z[i];
                        break;
                    case 4:
                        targetX = Layout4X[i];
                        targetZ = Layout4Z[i];
                        break;
                    case 5:
                        targetX = Layout5X[i];
                        targetZ = Layout5Z[i];
                        break;
                    default:
                        var t = (float)i / (count - 1);
                        targetX = Mathf.Lerp(SlotF1X, SlotF5X, t);
                        targetZ = 0f;
                        break;
                }

                if (speed > 0f)
                {
                    sprMove.Move2X(targetX, speed);
                }
                else
                {
                    sprMove.SetX(targetX);
                }

                var currentZ = GetSpriteLocalZ(sprGo, sprMove);
                if (Mathf.Abs(currentZ) < 0.5f)
                {
                    sprMove.SetZ(targetZ);
                }

                positionedSprites.Add(entries[i].id);
            }
        }

        public void SprCommand(string sprCommand)
        {
            if (string.IsNullOrWhiteSpace(sprCommand)) return;

            var trimmed = sprCommand.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) return;

            if (trimmed.StartsWith("spr", StringComparison.OrdinalIgnoreCase))
            {
                OldSprCommand(trimmed);
            }
            else if (trimmed.StartsWith("s", StringComparison.OrdinalIgnoreCase))
            {
                SCommand(trimmed);
            }
        }

        private static void SetSpriteVisibilityDirect(GameObject sprGo, bool visible)
        {
            var sprState = sprGo.GetComponent<SprState>();
            if (sprState != null) sprState.CancelTransitionState(visible);
            else sprGo.SetActive(visible);
        }

        private void HideAllSprites(bool direct)
        {
            foreach (var kv in ssList)
            {
                if (kv.Value == null || !kv.Value.activeSelf) continue;

                if (direct)
                {
                    SetSpriteVisibilityDirect(kv.Value, false);
                }
                else
                {
                    var sprState = kv.Value.GetComponent<SprState>();
                    if (sprState != null) sprState.Hide();
                }
            }

            showList.Clear();
            positionedSprites.Clear();
        }

        private bool TryHandleLayoutCommand(string[] l)
        {
            if (l.Length < 2) return false;

            if (l[1] == "layout")
            {
                var speed = 0f;
                if (l.Length >= 3 && !TryParseFloat(l[2], out speed))
                {
                    return true;
                }

                ApplyLayout(speed);
                return true;
            }

            if (l[1] == "autolayout")
            {
                if (l.Length < 3 || !TryParseAutoLayoutToggle(l[2], out var enabled))
                {
                    return true;
                }

                var speed = 0f;
                if (l.Length >= 4 && !TryParseFloat(l[3], out speed))
                {
                    return true;
                }

                autoLayoutEnabled = enabled;
                autoLayoutSpeed = enabled ? speed : 0f;
                if (autoLayoutEnabled && showList.Count > 0)
                {
                    ApplyLayout(autoLayoutSpeed);
                }

                return true;
            }

            return false;
        }

        private void SCommand(string sCommand)
        {
            var l = sCommand.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            if ((l.Length == 2 || !ssList.ContainsKey(l[1])) && TryHandleLayoutCommand(l))
            {
                return;
            }

            if (l.Length < 3)
            {
                if (!l[1].StartsWith("//", StringComparison.Ordinal))
                {
                    LogUnknownSprOrCommand(l[1], sCommand);
                }
                return;
            }

            if ((l[1].Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 l[1].Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                !ssList.ContainsKey(l[1]) &&
                TryIsBatchTargetToken(l[2]))
            {
                var direct = l[1].Equals("hideD", StringComparison.OrdinalIgnoreCase);
                if (ssList.TryGetValue(l[2], out var namedSprGo) && namedSprGo != null)
                {
                    if (direct)
                    {
                        SetSpriteVisibilityDirect(namedSprGo, false);
                    }
                    else
                    {
                        var sprState = namedSprGo.GetComponent<SprState>();
                        if (sprState != null) sprState.Hide();
                    }
                    RemoveFromShowList(l[2]);
                    if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                }
                else
                {
                    ExecuteSpriteCommand(l[2], direct ? "hideD" : "hide", l, sCommand);
                }

                return;
            }

            ExecuteSpriteCommand(l[1], l[2], l, sCommand);
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private void OldSprCommand(string sprCommand)
        {
            var l = sprCommand.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            if (TryHandleLayoutCommand(l))
            {
                return;
            }

            if (l.Length < 3)
            {
                if (!l[1].StartsWith("//", StringComparison.Ordinal))
                {
                    LogUnknownSprOrCommand(l[1], sprCommand);
                }
                return;
            }

            ExecuteSpriteCommand(l[2], l[1], l, sprCommand);
        }

        private void LogUnknownSprOrCommand(string id, string sprCommand)
        {
            var msg = $"[ArisStudio] Unknown command or unloaded character '{id}': {sprCommand}";
            Debug.LogWarning(msg);
            if (debugConsole != null)
            {
                debugConsole.PrintLog($"<color=yellow>{msg}</color>");
            }
        }

        private static bool TryIsBatchTargetToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            switch (token.Trim().ToLowerInvariant())
            {
                case "all":
                case "#all":
                case "front":
                case "all_front":
                case "back":
                case "all_back":
                    return true;
                default:
                    return false;
            }
        }

        private bool TryResolveBatchTargets(string id, out List<string> targets, out bool isAllSelector)
        {
            targets = null;
            isAllSelector = false;
            if (string.IsNullOrWhiteSpace(id) || ssList.ContainsKey(id)) return false;

            var normalizedId = id.Trim().ToLowerInvariant();
            bool wantFront;
            bool wantBack;
            switch (normalizedId)
            {
                case "all":
                case "#all":
                    isAllSelector = true;
                    wantFront = true;
                    wantBack = true;
                    break;
                case "front":
                case "all_front":
                    wantFront = true;
                    wantBack = false;
                    break;
                case "back":
                case "all_back":
                    wantFront = false;
                    wantBack = true;
                    break;
                default:
                    return false;
            }

            targets = new List<string>(showList.Count);
            for (var i = 0; i < showList.Count; i++)
            {
                var candidateId = showList[i];
                if (!ssList.TryGetValue(candidateId, out var candidateGo) || candidateGo == null) continue;
                var sprMove = candidateGo.GetComponent<SprMove>();
                var isBackRow = sprMove != null && sprMove.IsBackRow;
                if ((isBackRow && wantBack) || (!isBackRow && wantFront))
                {
                    targets.Add(candidateId);
                }
            }

            return true;
        }

        private void ExecuteSpriteCommand(string id, string verb, string[] l, string sprCommand)
        {
            var normalizedVerb = (verb ?? string.Empty).Trim().ToLowerInvariant();
            if (TryResolveBatchTargets(id, out var batchTargets, out var isAllSelector))
            {
                if (isAllSelector && (normalizedVerb == "hide" || normalizedVerb == "hided"))
                {
                    HideAllSprites(normalizedVerb == "hided");
                    return;
                }

                for (var i = 0; i < batchTargets.Count; i++)
                {
                    var targetId = batchTargets[i];
                    if (ssList.TryGetValue(targetId, out var targetGo) && targetGo != null)
                    {
                        ExecuteSingleSpriteCommand(targetId, targetGo, normalizedVerb, l, suppressAutoLayout: true);
                    }
                }

                if ((normalizedVerb == "hide" || normalizedVerb == "hided") &&
                    autoLayoutEnabled && showList.Count > 0)
                {
                    ApplyLayout(autoLayoutSpeed);
                }
                return;
            }

            if (!ssList.TryGetValue(id, out var sprGo) || sprGo == null)
            {
                if (!string.IsNullOrWhiteSpace(id) && !id.StartsWith("//", StringComparison.Ordinal))
                {
                    LogUnknownSprOrCommand(id, sprCommand);
                }
                return;
            }

            ExecuteSingleSpriteCommand(id, sprGo, normalizedVerb, l, suppressAutoLayout: false);
        }

        private void ExecuteSingleSpriteCommand(
            string id,
            GameObject sprGo,
            string normalizedVerb,
            string[] l,
            bool suppressAutoLayout)
        {
            switch (normalizedVerb)
            {
                // SprState
                case "show":
                case "showd":
                {
                    sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();

                    var hasExplicitPos = false;
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], true, out var targetX, out var slotY, out var hasDefaultZ, out var defaultZ, out var slotScale))
                    {
                        ApplySlotPosition(id, sprGo, targetX, slotY, hasDefaultZ, defaultZ, slotScale);
                        hasExplicitPos = true;
                    }

                    var sprMove = sprGo.GetComponent<SprMove>();
                    if (sprMove != null && !hasExplicitPos)
                    {
                        sprMove.SetX(sprMove.GetX());
                    }

                    PromoteCharacterSortingOrder(id, sprGo);

                    if (normalizedVerb == "showd")
                    {
                        SetSpriteVisibilityDirect(sprGo, true);
                    }
                    else
                    {
                        sprGo.GetComponent<SprState>().Show();
                    }

                    AddToShowList(id);
                    if (!suppressAutoLayout && !hasExplicitPos && autoLayoutEnabled)
                    {
                        ApplyLayout(autoLayoutSpeed);
                    }

                    break;
                }
                case "hide":
                {
                    sprGo.GetComponent<SprState>().Hide();
                    RemoveFromShowList(id);
                    if (!suppressAutoLayout && autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                    break;
                }
                case "hided":
                {
                    SetSpriteVisibilityDirect(sprGo, false);
                    RemoveFromShowList(id);
                    if (!suppressAutoLayout && autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                    break;
                }
                case "hl":
                {
                    if (l.Length >= 4 && TryParseFloat(l[3], out var hlVal))
                    {
                        sprGo.GetComponent<SprState>().HighLight(hlVal);
                    }
                    break;
                }
                case "skin":
                {
                    if (l.Length >= 4) sprGo.GetComponent<SprState>().SetSkin(l[3]);
                    break;
                }
                case "state":
                {
                    if (l.Length >= 4) sprGo.GetComponent<SprState>().SetState(l[3]);
                    break;
                }

                // SprEmotion
                case "emo":
                {
                    if (l.Length >= 4) sprGo.GetComponent<OldSprEmotion>().PlayEmoticon(l[3]);
                    break;
                }
                case "emoinit":
                {
                    sprGo.GetComponent<OldSprEmotion>().InitEmoticon();
                    break;
                }

                // SprAnimation
                case "empty":
                {
                    sprGo.GetComponent<SprAnimation>().Empty();
                    break;
                }
                case "jump":
                {
                    sprGo.GetComponent<SprAnimation>().Jump();
                    break;
                }
                case "hophop":
                {
                    sprGo.GetComponent<SprAnimation>().HopHop();
                    break;
                }
                case "greeting":
                {
                    sprGo.GetComponent<SprAnimation>().Greeting();
                    break;
                }

                // SprMove
                case "pos":
                case "slot":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], true, out var targetX, out var slotY, out var hasDefaultZ, out var defaultZ, out var slotScale))
                    {
                        sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();
                        ApplySlotPosition(id, sprGo, targetX, slotY, hasDefaultZ, defaultZ, slotScale);
                    }
                    break;
                }
                case "x":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], false, out var targetX, out var slotY, out var isNamedSlot, out var defaultZ, out var slotScale))
                    {
                        var sprMove = sprGo.GetComponent<SprMove>();
                        if (sprMove != null)
                        {
                            sprMove.SetX(targetX);
                            if (isNamedSlot)
                            {
                                sprMove.ApplySlotTransform(slotY, slotScale);
                                ApplyDefaultZIfUnset(sprGo, sprMove, true, defaultZ);
                                EnsureCharacterSortingOrderMatchesRow(id, sprGo);
                            }
                        }
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "y":
                {
                    if (l.Length >= 4 && TryParseFloat(l[3], out var yVal))
                    {
                        sprGo.GetComponent<SprMove>().SetY(yVal);
                    }
                    break;
                }
                case "z":
                {
                    if (l.Length >= 4 && TryParseFloat(l[3], out var zVal))
                    {
                        sprGo.GetComponent<SprMove>().SetZ(zVal);
                    }
                    break;
                }
                case "move":
                case "movex":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], false, out var targetX, out var slotY, out var isNamedSlot, out var defaultZ, out var slotScale))
                    {
                        var speed = 0f;
                        if (l.Length >= 5 && !TryParseFloat(l[4], out speed))
                        {
                            break;
                        }

                        var sprMove = sprGo.GetComponent<SprMove>();
                        if (sprMove != null)
                        {
                            if (isNamedSlot)
                            {
                                sprMove.ApplySlotTransform(slotY, slotScale);
                                ApplyDefaultZIfUnset(sprGo, sprMove, true, defaultZ);
                                EnsureCharacterSortingOrderMatchesRow(id, sprGo);
                            }
                            sprMove.Move2X(targetX, speed);
                        }
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "movey":
                {
                    if (l.Length >= 5 &&
                        TryParseFloat(l[3], out var yVal) &&
                        TryParseFloat(l[4], out var speed))
                    {
                        sprGo.GetComponent<SprMove>().Move2Y(yVal, speed);
                    }
                    break;
                }
                case "close":
                {
                    sprGo.GetComponent<SprMove>().Close();
                    break;
                }
                case "back":
                {
                    sprGo.GetComponent<SprMove>().Back();
                    break;
                }
                case "shakex":
                {
                    if (l.Length >= 6 &&
                        TryParseFloat(l[3], out var xa) &&
                        TryParseFloat(l[4], out var xh) &&
                        TryParseFloat(l[5], out var xt))
                    {
                        sprGo.GetComponent<SprMove>().ShakeX(xa, xh, xt);
                    }
                    break;
                }
                case "shakey":
                {
                    if (l.Length >= 6 &&
                        TryParseFloat(l[3], out var ya) &&
                        TryParseFloat(l[4], out var yh) &&
                        TryParseFloat(l[5], out var yt))
                    {
                        sprGo.GetComponent<SprMove>().ShakeY(ya, yh, yt);
                    }
                    break;
                }
                default:
                {
                    switch (normalizedVerb)
                    {
                        case "al":
                            SlideSpriteIn(id, sprGo, true, l);
                            break;
                        case "ar":
                            SlideSpriteIn(id, sprGo, false, l);
                            break;
                        case "dl":
                            SlideSpriteOut(id, sprGo, false);
                            break;
                        case "dr":
                            SlideSpriteOut(id, sprGo, true);
                            break;
                        case "falldownl":
                        {
                            var autoHide = l.Length < 4 || !TryParseFallDownAutoHideArg(l[3], out var parsedAutoHide) || parsedAutoHide;
                            FallDownSprite(id, sprGo, false, autoHide);
                            break;
                        }
                        case "falldownr":
                        {
                            var autoHide = l.Length < 4 || !TryParseFallDownAutoHideArg(l[3], out var parsedAutoHide) || parsedAutoHide;
                            FallDownSprite(id, sprGo, true, autoHide);
                            break;
                        }
                        case "falldownlauto":
                            FallDownSprite(id, sprGo, false, true);
                            break;
                        case "falldownrauto":
                            FallDownSprite(id, sprGo, true, true);
                            break;
                        case "falldownlkeep":
                            FallDownSprite(id, sprGo, false, false);
                            break;
                        case "falldownrkeep":
                            FallDownSprite(id, sprGo, true, false);
                            break;
                        case "stiff":
                            sprGo.GetComponent<SprAnimation>()?.Stiff();
                            break;
                        case "shake":
                            sprGo.GetComponent<SprAnimation>()?.Shake();
                            break;
                        case "signal":
                        case "comm":
                        case "hologram":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetSignal(enabled);
                            break;
                        }
                        case "silhouette":
                        case "black":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetSilhouette(enabled);
                            break;
                        }
                        case "whitesilhouette":
                        case "white":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetWhiteSilhouette(enabled);
                            break;
                        }
                        case "glitch":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetGlitch(enabled);
                            break;
                        }
                        case "filter":
                        {
                            var mode = l.Length >= 4 ? l[3] : "none";
                            var amount = 1f;
                            if (l.Length >= 5 && TryParseFloat(l[4], out var parsedAmount))
                            {
                                amount = Mathf.Clamp01(parsedAmount);
                            }
                            sprGo.GetComponent<SprState>()?.SetColorFilter(mode, amount);
                            break;
                        }
                        case "closed":
                            sprGo.GetComponent<SprMove>()?.Close();
                            break;
                        case "backd":
                            sprGo.GetComponent<SprMove>()?.Back();
                            break;
                    }
                    break;
                }
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Spr
{
    public class SprFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public Material defMaterial, commMaterial;

        private GameObject sprBaseGo;

        private string sprDataPath, charDataPath;
        private const float SprScale = 0.01236364f;


        Dictionary<string, GameObject> ssList = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, string> idToAssetName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Dictionary<string, GameObject> charList = new Dictionary<string, GameObject>();

        List<string> showList = new List<string>();
        private bool autoLayoutEnabled = false;
        private float autoLayoutSpeed = 0f;

        private static readonly float[] Layout1X = { 0f };
        private static readonly float[] Layout1Z = { 0.3f };
        private static readonly float[] Layout2X = { -5.93f, 5.93f };
        private static readonly float[] Layout2Z = { 0.2f, 0.2f };
        private static readonly float[] Layout3X = { -10.37f, 0f, 10.37f };
        private static readonly float[] Layout3Z = { 0.1f, 0.3f, 0.1f };
        private static readonly float[] Layout4X = { -11.2f, -3.75f, 3.75f, 11.2f };
        private static readonly float[] Layout4Z = { 0.1f, 0.25f, 0.25f, 0.1f };
        private static readonly float[] Layout5X = { -10.37f, -5.93f, 0f, 5.93f, 10.37f };
        private static readonly float[] Layout5Z = { 0.1f, 0.2f, 0.3f, 0.2f, 0.1f };

        private void Start()
        {
            sprBaseGo = GameObject.Find("SprBase").gameObject;
        }

        public void SetSprDataPath(string rootPath)
        {
            sprDataPath = Path.Combine(rootPath, "Spr");
            charDataPath = Path.Combine(rootPath, "Character");
        }

        // ReSharper disable Unity.PerformanceAnalysis
        public void Initialize()
        {
            foreach (var sprName in ssList)
            {
                Destroy(GameObject.Find(sprName.Key));
            }

            ssList.Clear();
            idToAssetName.Clear();
            showList.Clear();
            autoLayoutEnabled = false;
            autoLayoutSpeed = 0f;
        }

        public bool HasLoadedSpr(string id)
        {
            return !string.IsNullOrEmpty(id) && ssList.TryGetValue(id, out var go) && go != null;
        }

        private void RegisterLoadedSpr(string nameId, GameObject sprGo)
        {
            if (ssList.TryGetValue(nameId, out var existingGo) && existingGo != null && existingGo != sprGo)
            {
                var oldRoot = existingGo.transform.parent != null ? existingGo.transform.parent.gameObject : existingGo;
                showList.Remove(nameId);
                Destroy(oldRoot);
            }

            ssList[nameId] = sprGo;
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
            var sprPath = Path.Combine(sprDataPath, sprName);
            SkeletonDataAsset sprSkeletonDataAsset = null;
            yield return LoadRuntimeSkeletonDataAsset(
                sprPath,
                sprName,
                stateMaterial,
                SprScale,
                asset => sprSkeletonDataAsset = asset,
                debugConsole);

            if (sprSkeletonDataAsset == null) yield break;

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);

            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            try
            {
                skeletonAnimation.AnimationState.SetAnimation(0, "Idle_01", true);
            }
            catch
            {
                skeletonAnimation.AnimationState.SetAnimation(0, "00", true);
            }

            ApplyCharacterVerticalCalibration(sprGo, sprSkeletonDataAsset, skeletonAnimation, SprScale);

            sprGo.GetComponent<SprState>().SprInit();
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo);

            debugConsole.PrintLog($"Load Spr: <color=lime>{nameId}</color>");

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
            var sprPath = Path.Combine(sprDataPath, customName);
            var atlasPath = $"{sprPath}.atlas";
            var skelPath = $"{sprPath}.skel";

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, atlasPath, debugConsole)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var textures = new Texture2D[imgList.Length];
            for (var i = 0; i < imgList.Length; i++)
            {
                byte[] imageData;
                var imgPath = Path.Combine(sprDataPath, imgList[i].Trim());
                using (var uwr = UnityWebRequest.Get(imgPath))
                {
                    yield return uwr.SendWebRequest();
                    if (!CheckWebRequestSuccess(uwr, imgPath, debugConsole)) yield break;
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                texture.LoadImage(imageData);
                texture.name = Path.GetFileNameWithoutExtension(imgPath);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, skelPath, debugConsole)) yield break;
                skelData = uwr.downloadHandler.data;
            }

            var appliedScale = SprScale * scale;
            var sprSkeletonDataAsset = CreateRuntimeSkeletonDataAsset(
                customName,
                atlasTxt,
                textures,
                skelData,
                stateMaterial,
                appliedScale);

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);

            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            skeletonAnimation.AnimationState.SetAnimation(0, idle, true);

            ApplyCharacterVerticalCalibration(sprGo, sprSkeletonDataAsset, skeletonAnimation, appliedScale);

            sprGo.GetComponent<SprState>().SprInit();
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo);

            debugConsole.PrintLog($"Load Spr: <color=lime>{nameId}</color>");

            sprGo.SetActive(false);
        }

        private static void ApplyCharacterVerticalCalibration(
            GameObject sprGo,
            SkeletonDataAsset skeletonDataAsset,
            SkeletonAnimation skeletonAnimation,
            float appliedScale)
        {
            var heightWorld = 0f;
            var skeletonData = skeletonAnimation != null && skeletonAnimation.Skeleton != null
                ? skeletonAnimation.Skeleton.Data
                : (skeletonDataAsset != null ? skeletonDataAsset.GetSkeletonData(true) : null);

            if (skeletonData != null && skeletonData.Height > 100f)
            {
                heightWorld = skeletonData.Height * appliedScale;
            }
            else if (skeletonAnimation != null && skeletonAnimation.Skeleton != null)
            {
                skeletonAnimation.Update(0f);
                float[] tempBuf = null;
                skeletonAnimation.Skeleton.GetBounds(out _, out _, out _, out var bh, ref tempBuf);
                if (bh > 1f)
                {
                    heightWorld = bh;
                }
            }

            if (heightWorld <= 1f)
            {
                heightWorld = 2436.6f * appliedScale;
            }

            sprGo.transform.localPosition = new Vector3(0f, 0.8f + 0.01f * heightWorld, 0f);

            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove != null)
            {
                sprMove.SetCharacterWorldHeight(heightWorld);
            }

            var sprAnim = sprGo.GetComponent<SprAnimation>();
            if (sprAnim != null)
            {
                sprAnim.SetCharacterWorldHeight(heightWorld);
            }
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
                    if (!CheckWebRequestSuccess(uwr, imgPath, console)) yield break;
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                texture.LoadImage(imageData);
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, skelPath, console)) yield break;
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
            var atlasTextAsset = new TextAsset(atlasText);
            var materials = new Material[textures.Length];
            for (var i = 0; i < textures.Length; i++)
            {
                materials[i] = new Material(stateMaterial)
                {
                    mainTexture = textures[i]
                };
            }

            var sprAtlasAsset = SpineAtlasAsset.CreateRuntimeInstance(atlasTextAsset, materials, true);
            var attachmentLoader = new AtlasAttachmentLoader(sprAtlasAsset.GetAtlas());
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
            sprSkeletonDataAsset.Clear();
            sprSkeletonDataAsset.atlasAssets = new AtlasAssetBase[] { sprAtlasAsset };
            sprSkeletonDataAsset.scale = scale;
            // SkeletonDataAsset.GetSkeletonData() rejects null skeletonJSON even when skeletonData is populated.
            sprSkeletonDataAsset.skeletonJSON = new TextAsset(string.Empty)
            {
                name = skeletonName
            };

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
            var charSpriteDic = new Dictionary<string, Sprite>();
            var charPath = Path.Combine(charDataPath, charFolder);

            var charBaseClone = Instantiate(sprBaseGo);
            charBaseClone.name = nameId;
            var charGo = charBaseClone.transform.Find("SprObject").gameObject;
            charGo.transform.localScale = new Vector3(scale, scale, 1);

            var charSprite = charGo.AddComponent(typeof(SpriteRenderer)) as SpriteRenderer;

            foreach (var i in charImgList)
            {
                var sImg = i.Trim();
                if (sImg == string.Empty) continue;

                byte[] imageData;
                using (var uwr = UnityWebRequest.Get($"{charPath}/{sImg}"))
                {
                    yield return uwr.SendWebRequest();
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                texture.LoadImage(imageData);
                charSpriteDic.Add(
                    sImg.Trim().Split('.')[0],
                    Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.4f)));
            }

            if (charSprite != null)
            {
                charSprite.sprite = charSpriteDic.First().Value;
                charSprite.material = stateMaterial;
            }

            charGo.GetComponent<SprState>().CharInit(charSpriteDic);
            charGo.GetComponent<OldSprEmotion>().InitEmoticon(scale);

            RegisterLoadedSpr(nameId, charGo);
            charGo.SetActive(false);
        }

        public void TextWithHl(string nameId)
        {
            foreach (var s in showList)
            {
                if (!ssList.TryGetValue(s, out var sprGo) || sprGo == null) continue;
                var sprState = sprGo.GetComponent<SprState>();
                if (sprState == null || sprState.IsComm) continue;
                if (s == nameId)
                {
                    sprState.HighLight(1);
                }
                else
                {
                    sprState.HighLight(0.7f);
                }
            }
        }

        public static bool TryResolveSlotAlias(string token, bool allowBareSlotNumber, out float x, out float defaultZ)
        {
            x = 0f;
            defaultZ = 0f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "farleft":
                case "left2":
                case "fl":
                case "p1":
                case "slot1":
                case "#1":
                    x = -10.37f;
                    defaultZ = 0.1f;
                    return true;
                case "left":
                case "l":
                case "p2":
                case "slot2":
                case "#2":
                    x = -5.93f;
                    defaultZ = 0.2f;
                    return true;
                case "center":
                case "mid":
                case "c":
                case "p3":
                case "slot3":
                case "#3":
                    x = 0f;
                    defaultZ = 0.3f;
                    return true;
                case "right":
                case "r":
                case "p4":
                case "slot4":
                case "#4":
                    x = 5.93f;
                    defaultZ = 0.2f;
                    return true;
                case "farright":
                case "right2":
                case "fr":
                case "p5":
                case "slot5":
                case "#5":
                    x = 10.37f;
                    defaultZ = 0.1f;
                    return true;
                case "1":
                    if (!allowBareSlotNumber) return false;
                    x = -10.37f;
                    defaultZ = 0.1f;
                    return true;
                case "2":
                    if (!allowBareSlotNumber) return false;
                    x = -5.93f;
                    defaultZ = 0.2f;
                    return true;
                case "3":
                    if (!allowBareSlotNumber) return false;
                    x = 0f;
                    defaultZ = 0.3f;
                    return true;
                case "4":
                    if (!allowBareSlotNumber) return false;
                    x = 5.93f;
                    defaultZ = 0.2f;
                    return true;
                case "5":
                    if (!allowBareSlotNumber) return false;
                    x = 10.37f;
                    defaultZ = 0.1f;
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
            x = 0f;
            hasDefaultZ = false;
            defaultZ = 0f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            if (allowBareSlotNumber)
            {
                if (TryResolveSlotAlias(token, true, out x, out defaultZ))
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

            if (TryResolveSlotAlias(token, false, out x, out defaultZ))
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
            if (hasDefaultZ && Mathf.Approximately(GetSpriteLocalZ(sprGo, sprMove), 0f))
            {
                sprMove.SetZ(defaultZ);
            }
        }

        private static void ApplySlotPosition(GameObject sprGo, float targetX, bool hasDefaultZ, float defaultZ)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprMove.SetX(targetX);
            ApplyDefaultZIfUnset(sprGo, sprMove, hasDefaultZ, defaultZ);
        }

        private void SlideSpriteIn(string id, GameObject sprGo, bool fromRight, string[] l)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();

            var targetX = sprMove.GetX();
            if (l.Length >= 4 && TryParseTargetX(l[3], true, out var parsedX, out var hasDefaultZ, out var defaultZ))
            {
                targetX = parsedX;
                ApplyDefaultZIfUnset(sprGo, sprMove, hasDefaultZ, defaultZ);
            }

            AddToShowList(id);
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
                showList.Remove(id);
            });
        }

        private void FallDownSprite(string id, GameObject sprGo, bool toRight)
        {
            var sprAnim = sprGo.GetComponent<SprAnimation>();
            if (sprAnim == null) return;

            sprAnim.FallDown(toRight, () =>
            {
                SetSpriteVisibilityDirect(sprGo, false);
                showList.Remove(id);
            });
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
            var activeSprites = new List<GameObject>(showList.Count);
            foreach (var id in showList)
            {
                if (ssList.TryGetValue(id, out var sprGo) && sprGo != null)
                {
                    activeSprites.Add(sprGo);
                }
            }

            var count = activeSprites.Count;
            if (count == 0) return;

            for (var i = 0; i < count; i++)
            {
                var sprGo = activeSprites[i];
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
                        targetX = Mathf.Lerp(-12.0f, 12.0f, t);
                        targetZ = 0.1f + 0.2f * (1f - Mathf.Abs(2f * t - 1f));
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

            if ((l[1] == "hide" || l[1] == "hideD") && l[2].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var direct = l[1] == "hideD";
                if (ssList.TryGetValue(l[2], out var allSprGo) && allSprGo != null)
                {
                    if (direct)
                    {
                        SetSpriteVisibilityDirect(allSprGo, false);
                    }
                    else
                    {
                        var sprState = allSprGo.GetComponent<SprState>();
                        if (sprState != null) sprState.Hide();
                    }
                    showList.Remove(l[2]);
                    if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                }
                else
                {
                    HideAllSprites(direct);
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

        private void ExecuteSpriteCommand(string id, string verb, string[] l, string sprCommand)
        {
            var normalizedVerb = (verb ?? string.Empty).Trim().ToLowerInvariant();
            if ((normalizedVerb == "hide" || normalizedVerb == "hided") &&
                id.Equals("all", StringComparison.OrdinalIgnoreCase) &&
                !ssList.ContainsKey(id))
            {
                HideAllSprites(normalizedVerb == "hided");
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

            switch (normalizedVerb)
            {
                // SprState
                case "show":
                case "showd":
                {
                    sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();

                    var hasExplicitPos = false;
                    if (l.Length >= 4 && TryParseTargetX(l[3], true, out var targetX, out var hasDefaultZ, out var defaultZ))
                    {
                        ApplySlotPosition(sprGo, targetX, hasDefaultZ, defaultZ);
                        hasExplicitPos = true;
                    }

                    var sprMove = sprGo.GetComponent<SprMove>();
                    if (sprMove != null && !hasExplicitPos)
                    {
                        sprMove.SetX(sprMove.GetX());
                    }

                    if (normalizedVerb == "showd")
                    {
                        SetSpriteVisibilityDirect(sprGo, true);
                    }
                    else
                    {
                        sprGo.GetComponent<SprState>().Show();
                    }

                    AddToShowList(id);
                    if (!hasExplicitPos && autoLayoutEnabled)
                    {
                        ApplyLayout(autoLayoutSpeed);
                    }

                    break;
                }
                case "hide":
                {
                    sprGo.GetComponent<SprState>().Hide();
                    showList.Remove(id);
                    if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                    break;
                }
                case "hided":
                {
                    SetSpriteVisibilityDirect(sprGo, false);
                    showList.Remove(id);
                    if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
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
                case "up":
                {
                    sprGo.GetComponent<SprAnimation>().Up();
                    break;
                }
                case "down":
                {
                    sprGo.GetComponent<SprAnimation>().Down();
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
                    if (l.Length >= 4 && TryParseTargetX(l[3], true, out var targetX, out var hasDefaultZ, out var defaultZ))
                    {
                        sprGo.GetComponent<SprAnimation>()?.ResetProceduralPose();
                        ApplySlotPosition(sprGo, targetX, hasDefaultZ, defaultZ);
                    }
                    break;
                }
                case "x":
                {
                    if (l.Length >= 4 && TryParseTargetX(l[3], false, out var targetX, out _, out _))
                    {
                        sprGo.GetComponent<SprMove>().SetX(targetX);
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
                    if (l.Length >= 5 &&
                        TryParseTargetX(l[3], false, out var targetX, out _, out _) &&
                        TryParseFloat(l[4], out var speed))
                    {
                        sprGo.GetComponent<SprMove>().Move2X(targetX, speed);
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
                            FallDownSprite(id, sprGo, false);
                            break;
                        case "falldownr":
                            FallDownSprite(id, sprGo, true);
                            break;
                        case "stiff":
                            sprGo.GetComponent<SprAnimation>()?.Stiff();
                            break;
                    }
                    break;
                }
            }
        }
    }
}
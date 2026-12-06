using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace ArisStudio.Image
{
    public class ImageFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;

        [Header("Background")] public RawImage backgroundImage;
        public ImageShake bgShake;

        [Header("Cover")] public RawImage coverImage;

        private string backgroundDataPath, coverDataPath;

        private float bgShowTimer;
        private const float BgChangeShowTime = 0.5f;
        private bool bgShowing, bgHiding;

        private RawImage bgOverlayImage;
        private Coroutine bgCrossfadeCoroutine;

        private Vector2 defaultCoverAnchoredPos;
        private Vector3 defaultCoverScale = Vector3.one;
        private bool coverDefaultsCaptured;
        private string primaryCoverId;

        Dictionary<string, Texture2D> backgroundList = new Dictionary<string, Texture2D>();
        Dictionary<string, Texture2D> coverList = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, RawImage> activeCovers = new Dictionary<string, RawImage>();

        private void Awake()
        {
            CaptureCoverDefaults();
        }

        private void Update()
        {
            if (bgShowing)
            {
                bgShowTimer += Time.deltaTime;
                if (bgShowTimer >= BgChangeShowTime || bgShowTimer / BgChangeShowTime >= 0.95f)
                {
                    bgShowTimer = 0;
                    backgroundImage.color = new Color(1, 1, 1, 1);
                    bgShowing = false;
                }
                else
                {
                    backgroundImage.color = new Color(1, 1, 1, bgShowTimer / BgChangeShowTime);
                }
            }

            else if (bgHiding)
            {
                bgShowTimer += Time.deltaTime;
                if (bgShowTimer >= BgChangeShowTime || bgShowTimer / BgChangeShowTime >= 0.95f)
                {
                    bgShowTimer = 0;
                    backgroundImage.color = new Color(1, 1, 1, 0);
                    bgHiding = false;
                }
                else
                {
                    backgroundImage.color = new Color(1, 1, 1, 1 - bgShowTimer / BgChangeShowTime);
                }
            }
        }

        public void SetImageDataPath(string rootPath)
        {
            var imageDataPath = Path.Combine(rootPath, "Image");
            backgroundDataPath = Path.Combine(imageDataPath, "Background");
            coverDataPath = Path.Combine(imageDataPath, "Cover");
        }

        public void Initialize()
        {
            CaptureCoverDefaults();
            StopBgCrossfade(clearOverlay: true);
            bgShowing = false;
            bgHiding = false;
            bgShowTimer = 0f;

            backgroundImage.color = Color.black;
            backgroundList.Clear();

            ClearAllCovers();
            coverList.Clear();
        }

        #region Load Image

        public bool HasLoadedBg(string id)
        {
            return !string.IsNullOrEmpty(id) && backgroundList.TryGetValue(id, out var tex) && tex != null;
        }

        public bool HasLoadedCover(string id)
        {
            return !string.IsNullOrEmpty(id) && coverList.TryGetValue(id, out var tex) && tex != null;
        }

        public void LoadBackground(string nameId, string bgName)
        {
            StartCoroutine(LoadImage(nameId, bgName, "Background"));
        }

        public void LoadCover(string nameId, string coverName)
        {
            StartCoroutine(LoadImage(nameId, coverName, "Cover"));
        }


        private IEnumerator LoadImage(string nameId, string imageName, string imageType)
        {
            byte[] imageData;
            var texture = new Texture2D(1, 1);

            switch (imageType)
            {
                case "Background":
                {
                    var imagePath = Path.Combine(backgroundDataPath, imageName);
                    var www = UnityWebRequest.Get(imagePath);
                    yield return www.SendWebRequest();
                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to load {imageType}: {imageName} ({www.error})</color>");
                        yield break;
                    }
                    imageData = www.downloadHandler.data;
                    texture.LoadImage(imageData);
                    backgroundList[nameId] = texture;
                    break;
                }
                case "Cover":
                {
                    var imagePath = Path.Combine(coverDataPath, imageName);
                    var www = UnityWebRequest.Get(imagePath);
                    yield return www.SendWebRequest();
                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to load {imageType}: {imageName} ({www.error})</color>");
                        yield break;
                    }
                    imageData = www.downloadHandler.data;
                    texture.LoadImage(imageData);
                    coverList[nameId] = texture;
                    break;
                }
            }

            debugConsole?.PrintLog($"Loaded {imageType}: <color=lime>{imageName}</color>");
        }

        #endregion

        public void ImageCommand(string imageCommand)
        {
            var l = imageCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            switch (l[0])
            {
                case "bg":
                    switch (l[1])
                    {
                        case "set":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;

                            if (l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var setDuration))
                            {
                                StartBgCrossfade(l[2], setDuration);
                                break;
                            }

                            if (!TryGetLoadedTexture(backgroundList, "Background", l[2], out var bgSetTmp)) break;
                            StopBgCrossfade(clearOverlay: true);
                            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgSetTmp.width, bgSetTmp.height);
                            backgroundImage.texture = bgSetTmp;
                            backgroundImage.color = new Color(1, 1, 1, 0);
                            bgShowTimer = 0f;
                            bgHiding = false;
                            bgShowing = true;
                            break;

                        case "crossfade":
                        case "fade":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;
                            var fadeDuration = BgChangeShowTime;
                            if (l.Length >= 4 && float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDuration))
                            {
                                fadeDuration = parsedDuration;
                            }
                            StartBgCrossfade(l[2], fadeDuration);
                            break;

                        case "change":
                            if (!HasRequiredArg(l, 3, "background id", imageCommand)) break;
                            if (!TryGetLoadedTexture(backgroundList, "Background", l[2], out var bgChangeTmp)) break;
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(bgChangeTmp.width, bgChangeTmp.height);
                            backgroundImage.texture = bgChangeTmp;
                            break;

                        case "show":
                            StopBgCrossfade(clearOverlay: true);
                            backgroundImage.color = new Color(1, 1, 1, 0);
                            bgShowTimer = 0f;
                            bgHiding = false;
                            bgShowing = true;
                            break;
                        case "hide":
                            StopBgCrossfade(clearOverlay: true);
                            bgShowTimer = 0f;
                            bgShowing = false;
                            bgHiding = true;
                            break;

                        case "showD":
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            backgroundImage.color = new Color(1, 1, 1, 1);
                            break;
                        case "hideD":
                            StopBgCrossfade(clearOverlay: true);
                            bgShowing = false;
                            bgHiding = false;
                            backgroundImage.color = new Color(1, 1, 1, 0);
                            break;

                        case "shakeX":
                            bgShake.ShakeX(float.Parse(l[2], CultureInfo.InvariantCulture), float.Parse(l[3], CultureInfo.InvariantCulture), float.Parse(l[4], CultureInfo.InvariantCulture));
                            break;
                        case "shakeY":
                            bgShake.ShakeY(float.Parse(l[2], CultureInfo.InvariantCulture), float.Parse(l[3], CultureInfo.InvariantCulture), float.Parse(l[4], CultureInfo.InvariantCulture));
                            break;
                    }

                    break;

                case "cover":
                    switch (l[1])
                    {
                        case "set":
                            if (!HasRequiredArg(l, 3, "cover id", imageCommand)) break;
                            CaptureCoverDefaults();
                            if (!TryGetLoadedTexture(coverList, "Cover", l[2], out var coverTmp)) break;
                            coverImage.rectTransform.sizeDelta = new Vector2(coverTmp.width, coverTmp.height) / 1.5f;
                            coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos;
                            coverImage.rectTransform.localScale = defaultCoverScale;
                            coverImage.texture = coverTmp;
                            coverImage.gameObject.SetActive(true);
                            primaryCoverId = l[2];
                            break;
                        case "add":
                            if (l.Length >= 3)
                            {
                                ShowAdditionalCover(l);
                            }
                            break;
                        case "show":
                            if (l.Length >= 3)
                            {
                                ShowAdditionalCover(l);
                            }
                            else
                            {
                                coverImage.gameObject.SetActive(true);
                            }
                            break;
                        case "hide":
                            if (l.Length >= 3)
                            {
                                HideCoverById(l[2]);
                            }
                            else
                            {
                                coverImage.gameObject.SetActive(false);
                            }
                            break;
                        case "clear":
                            ClearAllCovers();
                            break;
                    }

                    break;
            }
        }

        private void EnsureBgOverlay()
        {
            if (bgOverlayImage != null || backgroundImage == null) return;

            var overlayGo = new GameObject("BackgroundOverlay", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            overlayGo.transform.SetParent(backgroundImage.transform.parent, false);
            overlayGo.transform.SetSiblingIndex(backgroundImage.transform.GetSiblingIndex() + 1);

            var srcRt = backgroundImage.rectTransform;
            var dstRt = overlayGo.GetComponent<RectTransform>();
            dstRt.anchorMin = srcRt.anchorMin;
            dstRt.anchorMax = srcRt.anchorMax;
            dstRt.pivot = srcRt.pivot;
            dstRt.anchoredPosition = srcRt.anchoredPosition;
            dstRt.sizeDelta = srcRt.sizeDelta;
            dstRt.localRotation = srcRt.localRotation;
            dstRt.localScale = srcRt.localScale;

            bgOverlayImage = overlayGo.GetComponent<RawImage>();
            bgOverlayImage.material = backgroundImage.material;
            bgOverlayImage.raycastTarget = backgroundImage.raycastTarget;
            bgOverlayImage.color = new Color(1, 1, 1, 0);
            overlayGo.SetActive(false);
        }

        private void StopBgCrossfade(bool clearOverlay)
        {
            if (bgCrossfadeCoroutine != null)
            {
                StopCoroutine(bgCrossfadeCoroutine);
                bgCrossfadeCoroutine = null;
            }

            if (clearOverlay && bgOverlayImage != null)
            {
                bgOverlayImage.gameObject.SetActive(false);
                bgOverlayImage.texture = null;
            }
        }

        private bool HasRequiredArg(string[] tokens, int minLength, string missingLabel, string rawCommand)
        {
            if (tokens != null && tokens.Length >= minLength) return true;
            Debug.LogWarning($"[ImageFactory] Missing {missingLabel} in command: {rawCommand}");
            debugConsole?.PrintLog($"<color=yellow>Missing {missingLabel} in command: {rawCommand}</color>");
            return false;
        }

        private bool TryGetLoadedTexture(Dictionary<string, Texture2D> dict, string assetLabel, string id, out Texture2D texture)
        {
            if (!string.IsNullOrEmpty(id) && dict.TryGetValue(id, out texture) && texture != null)
            {
                return true;
            }

            texture = null;
            Debug.LogWarning($"[ImageFactory] {assetLabel} not loaded: {id}");
            debugConsole?.PrintLog($"<color=yellow>{assetLabel} not loaded: {id}</color>");
            return false;
        }

        private void StartBgCrossfade(string bgId, float duration)
        {
            if (!TryGetLoadedTexture(backgroundList, "Background", bgId, out var nextTex))
            {
                return;
            }

            EnsureBgOverlay();

            // Commit interrupted crossfade target if it was already mostly visible.
            if (bgCrossfadeCoroutine != null)
            {
                StopCoroutine(bgCrossfadeCoroutine);
                bgCrossfadeCoroutine = null;
                if (bgOverlayImage != null && bgOverlayImage.gameObject.activeSelf && bgOverlayImage.texture != null && bgOverlayImage.color.a > 0.5f)
                {
                    var prevTex = bgOverlayImage.texture;
                    backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(prevTex.width, prevTex.height);
                    backgroundImage.texture = prevTex;
                    backgroundImage.color = new Color(1, 1, 1, bgOverlayImage.color.a);
                }
            }

            bgShowing = false;
            bgHiding = false;
            bgShowTimer = 0f;

            if (duration <= 0f)
            {
                backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
                backgroundImage.texture = nextTex;
                backgroundImage.color = Color.white;
                if (bgOverlayImage != null)
                {
                    bgOverlayImage.gameObject.SetActive(false);
                    bgOverlayImage.texture = null;
                }
                return;
            }

            bgCrossfadeCoroutine = StartCoroutine(CrossfadeBackgroundCoroutine(nextTex, duration));
        }

        private static Vector2 ComputeBgAspectFillSize(float texWidth, float texHeight)
        {
            const float refW = 1920f;
            const float refH = 1080f;
            const float shakeMargin = 2048f / 1920f; // ~1.0667f
            if (texWidth <= 0f || texHeight <= 0f) return new Vector2(refW * shakeMargin, refH * shakeMargin);
            var scale = Mathf.Max(refW / texWidth, refH / texHeight) * shakeMargin;
            return new Vector2(texWidth * scale, texHeight * scale);
        }

        private IEnumerator CrossfadeBackgroundCoroutine(Texture2D nextTex, float duration)
        {
            bgOverlayImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
            bgOverlayImage.texture = nextTex;
            bgOverlayImage.color = new Color(1, 1, 1, 0);
            bgOverlayImage.gameObject.SetActive(true);

            var startBgColor = backgroundImage.color;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                backgroundImage.color = new Color(startBgColor.r, startBgColor.g, startBgColor.b, Mathf.Lerp(startBgColor.a, 0f, t));
                bgOverlayImage.color = new Color(1f, 1f, 1f, t);
                yield return null;
            }

            backgroundImage.rectTransform.sizeDelta = ComputeBgAspectFillSize(nextTex.width, nextTex.height);
            backgroundImage.texture = nextTex;
            backgroundImage.color = Color.white;

            bgOverlayImage.gameObject.SetActive(false);
            bgOverlayImage.texture = null;
            bgCrossfadeCoroutine = null;
        }

        private void CaptureCoverDefaults()
        {
            if (coverDefaultsCaptured || coverImage == null) return;
            defaultCoverAnchoredPos = coverImage.rectTransform.anchoredPosition;
            defaultCoverScale = coverImage.rectTransform.localScale;
            coverDefaultsCaptured = true;
        }

        private void ShowAdditionalCover(string[] tokens)
        {
            CaptureCoverDefaults();
            if (!HasRequiredArg(tokens, 3, "cover id", string.Empty))
            {
                return;
            }
            var coverId = tokens[2];
            if (!TryGetLoadedTexture(coverList, "Cover", coverId, out var coverTex))
            {
                return;
            }

            var x = tokens.Length >= 4 && float.TryParse(tokens[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0f;
            var y = tokens.Length >= 5 && float.TryParse(tokens[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) ? py : 0f;
            var scale = tokens.Length >= 6 && float.TryParse(tokens[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var ps) ? ps : 1f;

            if (!activeCovers.TryGetValue(coverId, out var targetCover) || targetCover == null)
            {
                var cloneGo = Instantiate(coverImage.gameObject, coverImage.transform.parent);
                cloneGo.name = $"CoverImage_{coverId}";
                cloneGo.transform.SetSiblingIndex(coverImage.transform.GetSiblingIndex() + 1 + activeCovers.Count);
                targetCover = cloneGo.GetComponent<RawImage>();
                activeCovers[coverId] = targetCover;
            }

            targetCover.rectTransform.sizeDelta = new Vector2(coverTex.width, coverTex.height) / 1.5f;
            targetCover.rectTransform.anchoredPosition = defaultCoverAnchoredPos + new Vector2(x, y);
            targetCover.rectTransform.localScale = defaultCoverScale * scale;
            targetCover.texture = coverTex;
            targetCover.color = Color.white;
            targetCover.gameObject.SetActive(true);
        }

        private void HideCoverById(string coverId)
        {
            if (activeCovers.TryGetValue(coverId, out var extraCover) && extraCover != null)
            {
                extraCover.gameObject.SetActive(false);
            }

            if (primaryCoverId == coverId && coverImage != null)
            {
                coverImage.gameObject.SetActive(false);
            }
        }

        private void ClearAllCovers()
        {
            if (coverImage != null)
            {
                coverImage.gameObject.SetActive(false);
                if (coverDefaultsCaptured)
                {
                    coverImage.rectTransform.anchoredPosition = defaultCoverAnchoredPos;
                    coverImage.rectTransform.localScale = defaultCoverScale;
                }
            }
            primaryCoverId = null;

            foreach (var kv in activeCovers)
            {
                if (kv.Value != null)
                {
                    Destroy(kv.Value.gameObject);
                }
            }
            activeCovers.Clear();
        }
    }
}
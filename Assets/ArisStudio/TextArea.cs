using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using ArisStudio.Sound;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class TextArea : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public MainControl mainControl;
        public Text tName, tGroup, tContent;
        public Slider sSlider;
        public Text tSlider;
        public Dropdown dDropdown;
        public Font defaultFont;
        public GameObject br;

        [Header("SelectButtonText")] public Text s1;
        public Text s21, s22, s31, s32, s33;

        private string tmpContent;
        private string rawContent;
        private int tmpContentVisibleLength;
        private bool hasCurrentSpeaker;
        private bool hasCurrentGroup;
        private Dictionary<int, float> currentPauseMap = new Dictionary<int, float>();
        private List<RubySpan> currentRubySpans = new List<RubySpan>();

        private int currentPos;
        private float timer;
        private float nextCharDelay = DefaultTypingInterval;
        private bool typing;
        private float typingInterval = DefaultTypingInterval;

        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";
        private const string OfficialGradientResourceName = "Common_Gradient";
        private const string OfficialNextArrowResourceName = "Common_Graph_Tail";
        private const string OfficialAutoDecoResourceName = "Common_Btn_Normal_Y_S_Pt";
        private const string OfficialAutoDecoObjectName = "OfficialAutoDeco";
        private const string OfficialDialogueGradientObjectName = "OfficialDialogueGradientBg";
        private const string RubyContainerObjectName = "RubyOverlayContainer";
        private const string TypingIntervalPrefKey = "ArisStudio.TypingInterval";
        private const string FontNamePrefKey = "ArisStudio.FontName";
        private const string AutoSecondsPrefKey = "ArisStudio.AutoSeconds";
        private const float DefaultTypingInterval = 0.04f;
        private const float LineIntervalTime = 0.20f;
        private const float DefaultAutoSeconds = 1.5f;
        private const float MinAutoSeconds = 0.375f;
        private const float MaxAutoSeconds = 5.0f;
        private const float BrBounceHalfPeriod = 0.60f;
        private const float BrBounceOffsetY = -18.75f; // Official NextArrow -25px @ 1440p -> -18.75px @ 1080p
        private const float OfficialLineWidth1080p = 1793f;
        private const float OfficialMinSideMargin1080p = 64f;
        private const float OfficialTextAreaHeight1080p = 271f;
        private const float OfficialTextTopHeight1080p = 181f;
        private const float OfficialDialogueTotalHeight1080p = OfficialTextAreaHeight1080p + OfficialTextTopHeight1080p;
        private const float OfficialNextArrowY1080p = 90f;
        private const float OfficialTextLineAlpha = 0.412f;
        private static readonly Color OfficialDialogueBgColor = new Color(16f / 255f, 33f / 255f, 48f / 255f, 0.98f);
        private static readonly Color OfficialStrokeColor = new Color(41f / 255f, 65f / 255f, 90f / 255f, 1f);
        private static readonly Color OfficialNextArrowColor = new Color(90f / 255f, 239f / 255f, 1f, 1f);
        private static readonly Vector2 OfficialNextArrowSize = new Vector2(34f, 21f);
        private static readonly Color OfficialAutoDecoColor = new Color(1f, 1f, 1f, 0.35f);

        private Font activeFont;
        private Font builtinRoundedFont;
        private Font defaultDataFont;
        private string loadedDataFontPath;
        private bool isRestoring;
        private bool hasSavedUserFont;
        private Slider autoSecondsSlider;
        private Text autoSecondsValueText;
        private Button resetTextDefaultsButton;
        private SelectButton cachedSelectButton;
        private Banner cachedBanner;
        private Label cachedLabel;
        private End cachedEnd;
        private bool isFramelessMode;
        private int boxBaseFontSize = 44;
        private UnityEngine.UI.Image textAreaBgImage;
        private UnityEngine.UI.Image textTopBgImage;
        private UnityEngine.UI.Image dialogueGradientBgImage;
        private UnityEngine.UI.Image textLineImage;
        private Texture2D officialGradientTexture;
        private Sprite officialGradientSprite;
        private Sprite officialNextArrowSprite;
        private Sprite officialAutoDecoSprite;
        private Outline8Effect tContentOutline8;
        private Outline8Effect tNameOutline8;
        private Outline8Effect tGroupOutline8;
        private Shadow tContentShadow;
        private RectTransform rubyContainerRect;
        private readonly List<Text> rubyPool = new List<Text>();
        private RectTransform brRectTransform;
        private Vector2 brBaseAnchoredPos;
        private bool hasBrBasePos;
        private float brBounceElapsed;
        private int lastLayoutScreenWidth;
        private int lastLayoutScreenHeight;
        private float lastLayoutCanvasWidth;
        private Rect lastLayoutSafeArea;

        public Font ActiveFont => activeFont;
        public float TypingInterval => typingInterval;
        public float AutoSeconds { get; private set; } = DefaultAutoSeconds;

        public event Action<float> OnAutoSecondsChanged;
        public event Action<string, string, string> OnDialogueDisplayed;
        public event Action<Font> OnFontChanged;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const uint FR_PRIVATE = 0x10;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddFontResourceExW(string lpszFilename, uint fl, IntPtr pdv);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool RemoveFontResourceExW(string lpFileName, uint fl, IntPtr pdv);
#endif

        private void Awake()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(TypingIntervalPrefKey))
                {
                    typingInterval = Mathf.Clamp(PlayerPrefs.GetFloat(TypingIntervalPrefKey), 0f, 0.1f);
                }

                if (PlayerPrefs.HasKey(AutoSecondsPrefKey))
                {
                    AutoSeconds = Mathf.Clamp(PlayerPrefs.GetFloat(AutoSecondsPrefKey), MinAutoSeconds, MaxAutoSeconds);
                }

                EnsureBuiltinRoundedFont();
                if (builtinRoundedFont != null)
                {
                    defaultFont = builtinRoundedFont;
                    SetFont(builtinRoundedFont);
                }
                else
                {
                    activeFont = defaultFont;
                }
                ApplyBlueArchiveDialogueStyle();
            }
            finally
            {
                isRestoring = false;
            }
        }

        private void EnsureBuiltinRoundedFont()
        {
            if (builtinRoundedFont == null)
            {
                builtinRoundedFont = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            }
        }

        private Font GetDefaultFallbackFont()
        {
            EnsureBuiltinRoundedFont();
            return builtinRoundedFont != null ? builtinRoundedFont : defaultFont;
        }

        private void OnDestroy()
        {
            if (officialGradientSprite != null)
            {
                Destroy(officialGradientSprite);
                officialGradientSprite = null;
            }

            if (officialGradientTexture != null)
            {
                Destroy(officialGradientTexture);
                officialGradientTexture = null;
            }

            if (officialNextArrowSprite != null)
            {
                Destroy(officialNextArrowSprite);
                officialNextArrowSprite = null;
            }

            if (officialAutoDecoSprite != null)
            {
                Destroy(officialAutoDecoSprite);
                officialAutoDecoSprite = null;
            }

            UnloadDataFont(false);
        }

        private void ApplyBlueArchiveDialogueStyle()
        {
            var dialogueBgColor = OfficialDialogueBgColor;

            textAreaBgImage = GetComponent<UnityEngine.UI.Image>();
            var textTopTransform = transform.Find("TextTop");
            textTopBgImage = textTopTransform != null ? textTopTransform.GetComponent<UnityEngine.UI.Image>() : null;

            EnsureOfficialGradientSprite();
            EnsureSingleContinuousDialogueGradient(dialogueBgColor);

            if (tName != null)
            {
                tName.fontSize = 64;
                tName.fontStyle = FontStyle.Bold;
                tName.verticalOverflow = VerticalWrapMode.Overflow;
                var nameRect = tName.rectTransform;
                if (nameRect != null)
                {
                    nameRect.anchoredPosition = new Vector2(4f, 6f);
                    nameRect.sizeDelta = new Vector2(nameRect.sizeDelta.x, 108f);
                }

                DisableLegacyOutlines(tName.gameObject);
                tNameOutline8 = EnsureOutline8(tName.gameObject, OfficialStrokeColor, 2.25f);
            }
            if (tGroup != null)
            {
                tGroup.fontSize = 45;
                tGroup.fontStyle = FontStyle.Bold;
                tGroup.verticalOverflow = VerticalWrapMode.Overflow;
                tGroup.color = new Color(124f / 255f, 209f / 255f, 1f, 1f);
                var groupRect = tGroup.rectTransform;
                if (groupRect != null)
                {
                    groupRect.anchoredPosition = new Vector2(20f, 4f);
                    groupRect.sizeDelta = new Vector2(groupRect.sizeDelta.x, 86f);
                }

                DisableLegacyOutlines(tGroup.gameObject);
                tGroupOutline8 = EnsureOutline8(tGroup.gameObject, OfficialStrokeColor, 2.0f);
            }
            if (tContent != null)
            {
                tContent.fontSize = boxBaseFontSize;
                tContent.resizeTextForBestFit = true;
                tContent.resizeTextMinSize = Mathf.Min(28, boxBaseFontSize);
                tContent.resizeTextMaxSize = boxBaseFontSize;
                tContent.lineSpacing = 1.24f;
                var contentRect = tContent.rectTransform;
                if (contentRect != null)
                {
                    contentRect.anchoredPosition = new Vector2(8f, -28f);
                    contentRect.sizeDelta = new Vector2(-12f, 224f);
                }

                DisableLegacyOutlines(tContent.gameObject);
                tContentOutline8 = EnsureOutline8(tContent.gameObject, OfficialStrokeColor, 2.0f);

                tContentShadow = FindNonOutlineShadow(tContent.gameObject) ?? tContent.gameObject.AddComponent<Shadow>();
                tContentShadow.enabled = false;
                tContentShadow.useGraphicAlpha = true;
            }

            if (br != null)
            {
                br.transform.localScale = Vector3.one;
                var brAnimator = br.GetComponent<Animator>();
                if (brAnimator != null)
                {
                    brAnimator.enabled = false;
                }

                brRectTransform = br.GetComponent<RectTransform>();
                if (brRectTransform != null)
                {
                    brRectTransform.sizeDelta = OfficialNextArrowSize;
                }

                var brImage = br.GetComponent<UnityEngine.UI.Image>();
                if (brImage != null)
                {
                    EnsureOfficialNextArrowSprite();
                    if (officialNextArrowSprite != null)
                    {
                        brImage.sprite = officialNextArrowSprite;
                        brImage.type = UnityEngine.UI.Image.Type.Simple;
                    }

                    brImage.color = OfficialNextArrowColor;
                }
            }

            var dividerTransform = transform.Find("TextTop/TextLine");
            var dividerImage = dividerTransform != null ? dividerTransform.GetComponent<UnityEngine.UI.Image>() : null;
            if (dividerImage == null)
            {
                var childImages = GetComponentsInChildren<UnityEngine.UI.Image>(true);
                foreach (var img in childImages)
                {
                    if (img == null || img == textAreaBgImage || img == textTopBgImage || img == dialogueGradientBgImage || img.sprite != null) continue;
                    var rt = img.rectTransform;
                    if (rt != null && rt.sizeDelta.y > 0f && rt.sizeDelta.y <= 6f && img.color.a < 0.5f)
                    {
                        dividerImage = img;
                        break;
                    }
                }
            }

            textLineImage = dividerImage;
            if (textLineImage != null)
            {
                var dividerColor = textLineImage.color;
                dividerColor.a = OfficialTextLineAlpha;
                textLineImage.color = dividerColor;
            }

            ApplyOfficialAutoSelectDeco();
            ApplyOfficialLayoutForViewport(true);

            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(Mathf.Round(typingInterval * 100f));
            }

            if (tSlider != null)
            {
                tSlider.text = $"{typingInterval:F2} s";
            }
        }

        private void EnsureSingleContinuousDialogueGradient(Color dialogueBgColor)
        {
            var existing = transform.Find(OfficialDialogueGradientObjectName);
            GameObject bgGo;
            if (existing != null)
            {
                bgGo = existing.gameObject;
            }
            else
            {
                bgGo = new GameObject(OfficialDialogueGradientObjectName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
                bgGo.layer = gameObject.layer;
                bgGo.transform.SetParent(transform, false);
            }

            bgGo.transform.SetSiblingIndex(0);

            var rt = bgGo.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(0f, OfficialDialogueTotalHeight1080p);
            rt.localScale = Vector3.one;

            dialogueGradientBgImage = bgGo.GetComponent<UnityEngine.UI.Image>();
            dialogueGradientBgImage.raycastTarget = false;
            if (officialGradientSprite != null)
            {
                dialogueGradientBgImage.sprite = officialGradientSprite;
                dialogueGradientBgImage.type = UnityEngine.UI.Image.Type.Simple;
            }
            dialogueGradientBgImage.color = dialogueBgColor;
            dialogueGradientBgImage.enabled = !isFramelessMode;

            // Disable split legacy solid + top gradient images to remove the seam at y=271.
            if (textAreaBgImage != null)
            {
                textAreaBgImage.enabled = false;
            }
            if (textTopBgImage != null)
            {
                textTopBgImage.enabled = false;
            }
        }

        private static void DisableLegacyOutlines(GameObject target)
        {
            if (target == null) return;
            var outlines = target.GetComponents<Outline>();
            for (var i = 0; i < outlines.Length; i++)
            {
                if (outlines[i] != null)
                {
                    outlines[i].enabled = false;
                }
            }
        }

        private static Outline8Effect EnsureOutline8(GameObject target, Color color, float distance)
        {
            var effect = target.GetComponent<Outline8Effect>() ?? target.AddComponent<Outline8Effect>();
            effect.effectColor = color;
            effect.effectDistance = new Vector2(distance, distance);
            effect.useGraphicAlpha = true;
            effect.enabled = true;
            return effect;
        }

        public static void GetHorizontalSafeAreaInsets(float canvasWidth, out float leftInset, out float rightInset)
        {
            leftInset = 0f;
            rightInset = 0f;
            var sw = Screen.width;
            if (sw <= 0 || canvasWidth <= 0f)
            {
                return;
            }

            var safe = Screen.safeArea;
            if (safe.width <= 0f || (safe.xMin <= 0.5f && safe.xMax >= sw - 0.5f))
            {
                return;
            }

            leftInset = Mathf.Max(0f, (safe.xMin / sw) * canvasWidth);
            rightInset = Mathf.Max(0f, ((sw - safe.xMax) / sw) * canvasWidth);
        }

        private float GetParentCanvasWidth()
        {
            var parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas != null)
            {
                var canvasRect = parentCanvas.GetComponent<RectTransform>();
                if (canvasRect != null && canvasRect.rect.width > 1f)
                {
                    return canvasRect.rect.width;
                }
            }

            var parentRect = transform.parent as RectTransform;
            if (parentRect != null && parentRect.rect.width > 1f)
            {
                return parentRect.rect.width;
            }

            return 1920f;
        }

        private void ApplyOfficialLayoutForViewport(bool force)
        {
            var canvasWidth = GetParentCanvasWidth();
            var screenW = Screen.width;
            var screenH = Screen.height;
            var safeArea = Screen.safeArea;

            if (!force &&
                screenW == lastLayoutScreenWidth &&
                screenH == lastLayoutScreenHeight &&
                Mathf.Abs(canvasWidth - lastLayoutCanvasWidth) < 0.5f &&
                safeArea == lastLayoutSafeArea)
            {
                return;
            }

            lastLayoutScreenWidth = screenW;
            lastLayoutScreenHeight = screenH;
            lastLayoutCanvasWidth = canvasWidth;
            lastLayoutSafeArea = safeArea;

            GetHorizontalSafeAreaInsets(canvasWidth, out var safeLeftInset, out var safeRightInset);
            var availableWidth = Mathf.Max(320f, canvasWidth - safeLeftInset - safeRightInset);
            var centerOffsetX = (safeLeftInset - safeRightInset) * 0.5f;

            var rootRect = GetComponent<RectTransform>();
            if (rootRect != null)
            {
                rootRect.anchorMin = new Vector2(0f, 0f);
                rootRect.anchorMax = new Vector2(1f, 0f);
                rootRect.pivot = new Vector2(0.5f, 0f);
                rootRect.anchoredPosition = Vector2.zero;
                rootRect.sizeDelta = new Vector2(0f, OfficialTextAreaHeight1080p);
            }

            if (dialogueGradientBgImage != null)
            {
                var gradRect = dialogueGradientBgImage.rectTransform;
                gradRect.anchorMin = new Vector2(0f, 0f);
                gradRect.anchorMax = new Vector2(1f, 0f);
                gradRect.pivot = new Vector2(0.5f, 0f);
                gradRect.anchoredPosition = Vector2.zero;
                gradRect.sizeDelta = new Vector2(0f, OfficialDialogueTotalHeight1080p);
            }

            var textTopTransform = transform.Find("TextTop");
            var textTopRect = textTopTransform != null ? textTopTransform.GetComponent<RectTransform>() : null;
            if (textTopRect != null)
            {
                textTopRect.anchorMin = new Vector2(0f, 1f);
                textTopRect.anchorMax = new Vector2(1f, 1f);
                textTopRect.pivot = new Vector2(0.5f, 0f);
                textTopRect.anchoredPosition = Vector2.zero;
                textTopRect.sizeDelta = new Vector2(0f, OfficialTextTopHeight1080p);
            }

            var lineWidth = Mathf.Clamp(
                OfficialLineWidth1080p,
                320f,
                Mathf.Max(320f, availableWidth - OfficialMinSideMargin1080p * 2f));

            var textLineRect = textLineImage != null
                ? textLineImage.rectTransform
                : transform.Find("TextTop/TextLine")?.GetComponent<RectTransform>();
            if (textLineRect != null)
            {
                textLineRect.anchorMin = new Vector2(0.5f, 0f);
                textLineRect.anchorMax = new Vector2(0.5f, 0f);
                textLineRect.pivot = new Vector2(0.5f, 0f);
                textLineRect.anchoredPosition = new Vector2(centerOffsetX, 0f);
                textLineRect.sizeDelta = new Vector2(lineWidth, 3f);
            }

            // Apply horizontal safe area inset to top-right Menu as well (0 offset on desktop displays).
            if (transform.parent != null)
            {
                var menuTr = transform.parent.Find("Menu");
                var menuRect = menuTr != null ? menuTr.GetComponent<RectTransform>() : null;
                if (menuRect != null)
                {
                    menuRect.anchorMin = new Vector2(1f, 1f);
                    menuRect.anchorMax = new Vector2(1f, 1f);
                    menuRect.pivot = new Vector2(1f, 1f);
                    menuRect.anchoredPosition = new Vector2(-27f - safeRightInset, -15f);
                }
            }

            if (br != null)
            {
                if (brRectTransform == null)
                {
                    brRectTransform = br.GetComponent<RectTransform>();
                }
                if (brRectTransform != null)
                {
                    brRectTransform.anchorMin = new Vector2(0.5f, 0f);
                    brRectTransform.anchorMax = new Vector2(0.5f, 0f);
                    brRectTransform.pivot = new Vector2(0.5f, 0.5f);
                    brRectTransform.sizeDelta = OfficialNextArrowSize;
                    brRectTransform.localScale = Vector3.one;
                    brBaseAnchoredPos = new Vector2(
                        Mathf.Min(centerOffsetX + lineWidth * 0.5f + 44f, canvasWidth * 0.5f - safeRightInset - 20f),
                        OfficialNextArrowY1080p);
                    hasBrBasePos = true;
                    if (!br.activeInHierarchy)
                    {
                        brRectTransform.anchoredPosition = brBaseAnchoredPos;
                    }
                }
            }

            if (currentRubySpans.Count > 0 && gameObject.activeInHierarchy)
            {
                UpdateRubyOverlays(typing ? currentPos : int.MaxValue);
            }
        }

        private void EnsureOfficialGradientSprite()
        {
            if (officialGradientSprite != null) return;

            var src = Resources.Load<Texture2D>(OfficialGradientResourceName);
            if (src == null) return;

            var row = ReadHorizontalGradientRow(src);
            if (row == null || row.Length == 0) return;

            var height = row.Length;
            var solidAtLeft = row[0].a >= row[height - 1].a;
            var verticalPixels = new Color[height];
            for (var y = 0; y < height; y++)
            {
                // Unity Texture2D y=0 is bottom (adjacent to TextArea), y=height-1 is top (fades to transparent).
                var srcIndex = solidAtLeft ? y : (height - 1 - y);
                verticalPixels[y] = new Color(1f, 1f, 1f, row[srcIndex].a);
            }

            officialGradientTexture = new Texture2D(1, height, TextureFormat.RGBA32, false)
            {
                name = "OfficialTextTopVerticalGradient",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            officialGradientTexture.SetPixels(verticalPixels);
            officialGradientTexture.Apply(false, true);

            officialGradientSprite = Sprite.Create(
                officialGradientTexture,
                new Rect(0f, 0f, 1f, height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect);
        }

        private static Color[] ReadHorizontalGradientRow(Texture2D src)
        {
            if (src == null || src.width <= 0 || src.height <= 0) return null;

            var midY = src.height / 2;
            if (src.isReadable)
            {
                return src.GetPixels(0, midY, src.width, 1);
            }

            // Default-imported Resources textures are non-readable; blit once through a temporary RenderTexture.
            var previousRt = RenderTexture.active;
            var tempRt = RenderTexture.GetTemporary(
                src.width,
                src.height,
                0,
                RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Default);
            Texture2D readableCopy = null;
            try
            {
                Graphics.Blit(src, tempRt);
                RenderTexture.active = tempRt;
                readableCopy = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
                readableCopy.ReadPixels(new Rect(0f, 0f, src.width, src.height), 0, 0);
                readableCopy.Apply(false, false);
                return readableCopy.GetPixels(0, midY, src.width, 1);
            }
            finally
            {
                RenderTexture.active = previousRt;
                RenderTexture.ReleaseTemporary(tempRt);
                if (readableCopy != null)
                {
                    Destroy(readableCopy);
                }
            }
        }

        private void EnsureOfficialNextArrowSprite()
        {
            if (officialNextArrowSprite != null) return;

            var tex = Resources.Load<Texture2D>(OfficialNextArrowResourceName);
            if (tex == null) return;

            officialNextArrowSprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect);
        }

        private void ApplyOfficialAutoSelectDeco()
        {
            if (transform.parent == null) return;

            var autoSelectTransform = transform.parent.Find("Menu/Auto/Select");
            if (autoSelectTransform == null) return;

            if (officialAutoDecoSprite == null)
            {
                var tex = Resources.Load<Texture2D>(OfficialAutoDecoResourceName);
                if (tex == null) return;

                officialAutoDecoSprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0u,
                    SpriteMeshType.FullRect);
            }

            var existing = autoSelectTransform.Find(OfficialAutoDecoObjectName);
            var decoGo = existing != null
                ? existing.gameObject
                : new GameObject(OfficialAutoDecoObjectName, typeof(RectTransform), typeof(UnityEngine.UI.Image));
            if (existing == null)
            {
                decoGo.transform.SetParent(autoSelectTransform, false);
            }

            decoGo.transform.SetSiblingIndex(0);

            var rt = decoGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(10f, 8f);
            rt.offsetMax = new Vector2(-10f, -8f);
            rt.localScale = Vector3.one;

            var img = decoGo.GetComponent<UnityEngine.UI.Image>();
            img.sprite = officialAutoDecoSprite;
            img.type = UnityEngine.UI.Image.Type.Simple;
            img.preserveAspect = false;
            img.color = OfficialAutoDecoColor;
            img.raycastTarget = false;
        }

        private void OnEnable()
        {
            ApplyOfficialLayoutForViewport(false);
        }

        private void OnDisable()
        {
            HideAllRubyOverlays();
        }

        private static Shadow FindNonOutlineShadow(GameObject target)
        {
            if (target == null) return null;
            var shadows = target.GetComponents<Shadow>();
            for (var i = 0; i < shadows.Length; i++)
            {
                if (shadows[i] != null && !(shadows[i] is Outline))
                {
                    return shadows[i];
                }
            }

            return null;
        }

        private void EnsureDialogueVisualRefs()
        {
            if (textAreaBgImage == null)
            {
                textAreaBgImage = GetComponent<UnityEngine.UI.Image>();
            }

            if (textTopBgImage == null)
            {
                var textTopTransform = transform.Find("TextTop");
                textTopBgImage = textTopTransform != null ? textTopTransform.GetComponent<UnityEngine.UI.Image>() : null;
            }

            if (dialogueGradientBgImage == null)
            {
                EnsureOfficialGradientSprite();
                EnsureSingleContinuousDialogueGradient(OfficialDialogueBgColor);
            }

            if (textLineImage == null)
            {
                var dividerTransform = transform.Find("TextTop/TextLine");
                textLineImage = dividerTransform != null ? dividerTransform.GetComponent<UnityEngine.UI.Image>() : null;
            }

            if (tContent != null)
            {
                if (tContentOutline8 == null)
                {
                    DisableLegacyOutlines(tContent.gameObject);
                    tContentOutline8 = EnsureOutline8(tContent.gameObject, OfficialStrokeColor, 2.0f);
                }

                if (tContentShadow == null)
                {
                    tContentShadow = FindNonOutlineShadow(tContent.gameObject) ?? tContent.gameObject.AddComponent<Shadow>();
                    tContentShadow.enabled = false;
                    tContentShadow.useGraphicAlpha = true;
                }
            }
        }

        public void SetFramelessMode(bool frameless)
        {
            EnsureDialogueVisualRefs();
            var modeChanged = isFramelessMode != frameless;
            isFramelessMode = frameless;

            if (textAreaBgImage != null) textAreaBgImage.enabled = false;
            if (textTopBgImage != null) textTopBgImage.enabled = false;
            if (dialogueGradientBgImage != null) dialogueGradientBgImage.enabled = !frameless;
            if (textLineImage != null) textLineImage.enabled = !frameless;
            if (tName != null) tName.gameObject.SetActive(!frameless && hasCurrentSpeaker);
            if (tGroup != null) tGroup.gameObject.SetActive(!frameless && hasCurrentSpeaker && hasCurrentGroup);
            if (frameless && br != null)
            {
                br.SetActive(false);
                ResetBrBounce();
            }

            if (tContent == null) return;

            var contentRect = tContent.rectTransform;
            if (frameless)
            {
                tContent.alignment = TextAnchor.UpperLeft;
                if (contentRect != null)
                {
                    contentRect.anchoredPosition = new Vector2(8f, -72f);
                    contentRect.sizeDelta = new Vector2(-12f, 185f);
                }

                tContent.fontSize = 42;
                tContent.resizeTextForBestFit = true;
                tContent.resizeTextMinSize = 26;
                tContent.resizeTextMaxSize = 42;
                tContent.lineSpacing = 1.32f;

                if (tContentOutline8 != null)
                {
                    tContentOutline8.effectColor = new Color(0f, 0f, 0f, 0.92f);
                    tContentOutline8.effectDistance = new Vector2(1.5f, 1.5f);
                    tContentOutline8.useGraphicAlpha = true;
                }

                if (tContentShadow != null)
                {
                    tContentShadow.enabled = true;
                    tContentShadow.effectColor = new Color(0f, 0f, 0f, 0.75f);
                    tContentShadow.effectDistance = new Vector2(0f, -2.5f);
                    tContentShadow.useGraphicAlpha = true;
                }
            }
            else
            {
                tContent.alignment = TextAnchor.UpperLeft;
                if (contentRect != null)
                {
                    contentRect.anchoredPosition = new Vector2(8f, -28f);
                    contentRect.sizeDelta = new Vector2(-12f, 224f);
                }

                tContent.fontSize = boxBaseFontSize;
                tContent.resizeTextForBestFit = true;
                tContent.resizeTextMaxSize = boxBaseFontSize;
                tContent.resizeTextMinSize = Mathf.Min(28, boxBaseFontSize);
                tContent.lineSpacing = 1.24f;

                if (tContentOutline8 != null)
                {
                    tContentOutline8.effectColor = OfficialStrokeColor;
                    tContentOutline8.effectDistance = new Vector2(2.0f, 2.0f);
                    tContentOutline8.useGraphicAlpha = true;
                }

                if (tContentShadow != null)
                {
                    tContentShadow.enabled = false;
                }
            }

            if (modeChanged && rawContent != null)
            {
                var displayContent = BuildDisplayContent(rawContent, isFramelessMode, hasCurrentSpeaker, out currentPauseMap, out currentRubySpans);
                tmpContent = displayContent == string.Empty ? " " : displayContent;
                tmpContentVisibleLength = tmpContent.RichTextLength();
                if (typing)
                {
                    if (currentPos >= tmpContentVisibleLength)
                    {
                        PlayAllText();
                    }
                    else
                    {
                        tContent.text = tmpContent.RichTextRevealWithHiddenTail(currentPos);
                        UpdateRubyOverlays(currentPos);
                    }
                }
                else
                {
                    tContent.text = tmpContent;
                    UpdateRubyOverlays(int.MaxValue);
                    if (br != null && gameObject.activeSelf)
                    {
                        ResetBrBounce();
                        br.SetActive(!frameless);
                    }
                }
            }
        }

        private void Start()
        {
            if (defaultDataFont == null && activeFont == null)
            {
                var fallbackFont = GetDefaultFallbackFont();
                if (fallbackFont != null)
                {
                    SetFont(fallbackFont);
                }
            }

            var l = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            if (dDropdown != null)
            {
                dDropdown.AddOptions(l.ToList());
            }

            if (PlayerPrefs.HasKey(FontNamePrefKey))
            {
                var savedFontName = PlayerPrefs.GetString(FontNamePrefKey, string.Empty);
                if (!string.IsNullOrEmpty(savedFontName))
                {
                    isRestoring = true;
                    try
                    {
                        var matchedIndex = FindDropdownOptionIndex(dDropdown, savedFontName);
                        if (matchedIndex >= 0)
                        {
                            dDropdown.SetValueWithoutNotify(matchedIndex);
                            var targetFontName = dDropdown.options[matchedIndex].text;
                            var savedFont = Font.CreateDynamicFontFromOSFont(targetFontName, 20);
                            if (savedFont != null)
                            {
                                SetFont(savedFont);
                                hasSavedUserFont = true;
                            }
                        }
                    }
                    finally
                    {
                        isRestoring = false;
                    }
                }
            }

            SetupAutoSecondsSlider();
            SetupResetTextDefaultsButton();
            ApplyOfficialLayoutForViewport(true);
        }

        private void SetupAutoSecondsSlider()
        {
            if (sSlider == null || sSlider.transform.parent == null || autoSecondsSlider != null)
            {
                return;
            }

            var cloneGo = Instantiate(sSlider.gameObject, sSlider.transform.parent);
            cloneGo.name = "AutoDelaySlider";

            var cloneRect = cloneGo.GetComponent<RectTransform>();
            if (cloneRect != null)
            {
                cloneRect.anchoredPosition = new Vector2(cloneRect.anchoredPosition.x, -150f);
            }

            var labelTransform = cloneGo.transform.Find("TypeIntervalText");
            if (labelTransform != null)
            {
                labelTransform.name = "AutoDelayText";
                var labelText = labelTransform.GetComponent<Text>();
                if (labelText != null)
                {
                    labelText.text = "Auto Delay";
                }
            }

            var valueTransform = cloneGo.transform.Find("TypeIntervalValue");
            if (valueTransform != null)
            {
                valueTransform.name = "AutoDelayValue";
                autoSecondsValueText = valueTransform.GetComponent<Text>();
            }
            else if (tSlider != null)
            {
                var fallbackTransform = cloneGo.transform.Find(tSlider.name);
                if (fallbackTransform != null)
                {
                    autoSecondsValueText = fallbackTransform.GetComponent<Text>();
                }
            }

            autoSecondsSlider = cloneGo.GetComponent<Slider>();
            if (autoSecondsSlider == null)
            {
                return;
            }

            // Clear persistent scene-serialized listeners copied from TypeIntervalSlider.
            autoSecondsSlider.onValueChanged = new Slider.SliderEvent();
            autoSecondsSlider.wholeNumbers = false;
            autoSecondsSlider.minValue = MinAutoSeconds;
            autoSecondsSlider.maxValue = MaxAutoSeconds;

            AutoSeconds = Mathf.Clamp(AutoSeconds, MinAutoSeconds, MaxAutoSeconds);
            autoSecondsSlider.SetValueWithoutNotify(AutoSeconds);
            if (autoSecondsValueText != null)
            {
                autoSecondsValueText.text = FormatAutoSeconds(AutoSeconds);
            }

            autoSecondsSlider.onValueChanged.AddListener(HandleAutoSecondsSliderChanged);
        }

        private void HandleAutoSecondsSliderChanged(float rawValue)
        {
            float snapped;
            if (rawValue <= MinAutoSeconds + 0.025f)
            {
                snapped = MinAutoSeconds;
            }
            else if (Mathf.Abs(rawValue - 0.75f) <= 0.03f)
            {
                snapped = 0.75f;
            }
            else
            {
                snapped = Mathf.Round(rawValue * 10f) / 10f;
            }

            AutoSeconds = Mathf.Clamp(snapped, MinAutoSeconds, MaxAutoSeconds);
            if (autoSecondsValueText != null)
            {
                autoSecondsValueText.text = FormatAutoSeconds(AutoSeconds);
            }

            if (!isRestoring)
            {
                PlayerPrefs.SetFloat(AutoSecondsPrefKey, AutoSeconds);
                PlayerPrefs.Save();
            }

            OnAutoSecondsChanged?.Invoke(AutoSeconds);
        }

        private static string FormatAutoSeconds(float seconds)
        {
            if (Mathf.Abs(seconds - Mathf.Round(seconds * 10f) / 10f) < 0.001f)
            {
                return $"{seconds:F1} s";
            }

            if (Mathf.Abs(seconds - Mathf.Round(seconds * 100f) / 100f) < 0.001f)
            {
                return $"{seconds:F2} s";
            }

            return $"{seconds:F3} s";
        }

        private void SetupResetTextDefaultsButton()
        {
            if (sSlider == null || sSlider.transform.parent == null || resetTextDefaultsButton != null)
            {
                return;
            }

            var defaultFontTransform = sSlider.transform.parent.Find("SetDefaultFont");
            if (defaultFontTransform == null)
            {
                return;
            }

            var cloneGo = Instantiate(defaultFontTransform.gameObject, sSlider.transform.parent);
            cloneGo.name = "ResetTextDefaultsButton";

            var cloneRect = cloneGo.GetComponent<RectTransform>();
            if (cloneRect != null)
            {
                cloneRect.anchoredPosition = new Vector2(0f, -265f);
                cloneRect.sizeDelta = new Vector2(460f, 56f);
            }

            var labelText = cloneGo.GetComponentInChildren<Text>(true);
            if (labelText != null)
            {
                labelText.text = "Reset Text Defaults";
            }

            resetTextDefaultsButton = cloneGo.GetComponent<Button>();
            if (resetTextDefaultsButton == null)
            {
                return;
            }

            // Clear persistent scene-serialized listeners copied from SetDefaultFont.
            resetTextDefaultsButton.onClick = new Button.ButtonClickedEvent();
            resetTextDefaultsButton.onClick.AddListener(ResetTextDefaults);
        }

        public void ResetTextDefaults()
        {
            PlayerPrefs.DeleteKey(TypingIntervalPrefKey);
            PlayerPrefs.DeleteKey(AutoSecondsPrefKey);
            PlayerPrefs.DeleteKey(FontNamePrefKey);
            PlayerPrefs.Save();

            typingInterval = DefaultTypingInterval;
            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(4f);
            }

            if (tSlider != null)
            {
                tSlider.text = $"{typingInterval:F2} s";
            }

            AutoSeconds = DefaultAutoSeconds;
            if (autoSecondsSlider != null)
            {
                autoSecondsSlider.SetValueWithoutNotify(AutoSeconds);
            }

            if (autoSecondsValueText != null)
            {
                autoSecondsValueText.text = FormatAutoSeconds(AutoSeconds);
            }

            OnAutoSecondsChanged?.Invoke(AutoSeconds);

            SetDefaultFont();
            if (dDropdown != null)
            {
                dDropdown.SetValueWithoutNotify(0);
            }

            FindObjectOfType<SoundFactory>(true)?.PlayUiClickSfx();
        }

        private static int FindDropdownOptionIndex(Dropdown dropdown, string fontName)
        {
            if (dropdown == null || dropdown.options == null || string.IsNullOrEmpty(fontName))
            {
                return -1;
            }

            for (var i = 0; i < dropdown.options.Count; i++)
            {
                if (string.Equals(dropdown.options[i].text, fontName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private void Update()
        {
            ApplyOfficialLayoutForViewport(false);
            UpdateBrBounce();

            if (!typing) return;

            if (typingInterval <= 0f && !HasPauseAtOrAfter(currentPos))
            {
                PlayAllText();
                return;
            }

            timer += Time.deltaTime;
            var revealedAny = false;
            while (typing && currentPos < tmpContentVisibleLength)
            {
                var requiredDelay = nextCharDelay;
                if (requiredDelay > 0f && timer < requiredDelay)
                {
                    break;
                }

                if (requiredDelay > 0f)
                {
                    timer -= requiredDelay;
                }

                var revealedChar = tmpContent.RichTextCharAt(currentPos);
                currentPos++;
                revealedAny = true;

                if (currentPos >= tmpContentVisibleLength)
                {
                    nextCharDelay = typingInterval;
                    PlayAllText();
                    return;
                }

                var baseDelay = revealedChar == '\n'
                    ? Mathf.Max(typingInterval, LineIntervalTime)
                    : typingInterval;
                nextCharDelay = baseDelay + GetInlinePauseAt(currentPos);
            }

            if (revealedAny && typing)
            {
                tContent.text = tmpContent.RichTextRevealWithHiddenTail(currentPos);
                UpdateRubyOverlays(currentPos);
            }
        }

        private float GetInlinePauseAt(int visibleIndex)
        {
            if (currentPauseMap != null &&
                currentPauseMap.TryGetValue(visibleIndex, out var pauseSec) &&
                pauseSec > 0f)
            {
                return pauseSec;
            }

            return 0f;
        }

        private bool HasPauseAtOrAfter(int visibleIndex)
        {
            if (currentPauseMap == null || currentPauseMap.Count == 0)
            {
                return false;
            }

            foreach (var kv in currentPauseMap)
            {
                if (kv.Key >= visibleIndex && kv.Value > 0f)
                {
                    return true;
                }
            }

            return false;
        }

        private void UpdateBrBounce()
        {
            if (br == null || !br.activeInHierarchy) return;

            if (brRectTransform == null)
            {
                brRectTransform = br.GetComponent<RectTransform>();
                if (brRectTransform == null) return;
            }

            if (!hasBrBasePos)
            {
                brBaseAnchoredPos = brRectTransform.anchoredPosition;
                hasBrBasePos = true;
            }

            brBounceElapsed += VideoExportController.IsActive ? Time.deltaTime : Time.unscaledDeltaTime;
            var u = Mathf.PingPong(brBounceElapsed / BrBounceHalfPeriod, 1f);
            var eased = u * u;
            brRectTransform.anchoredPosition = new Vector2(
                brBaseAnchoredPos.x,
                brBaseAnchoredPos.y + BrBounceOffsetY * eased);
        }

        private void ResetBrBounce()
        {
            brBounceElapsed = 0f;
            if (brRectTransform == null && br != null)
            {
                brRectTransform = br.GetComponent<RectTransform>();
            }

            if (brRectTransform != null)
            {
                if (!hasBrBasePos)
                {
                    brBaseAnchoredPos = brRectTransform.anchoredPosition;
                    hasBrBasePos = true;
                }
                else
                {
                    brRectTransform.anchoredPosition = brBaseAnchoredPos;
                }
            }
        }

        public void SetFont(Font f)
        {
            if (f == null) return;

            activeFont = f;

            if (tName != null) tName.font = f;
            if (tGroup != null) tGroup.font = f;
            if (tContent != null) tContent.font = f;
            for (var i = 0; i < rubyPool.Count; i++)
            {
                if (rubyPool[i] != null) rubyPool[i].font = f;
            }
            if (s1 != null) s1.font = f;
            if (s21 != null) s21.font = f;
            if (s22 != null) s22.font = f;
            if (s31 != null) s31.font = f;
            if (s32 != null) s32.font = f;
            if (s33 != null) s33.font = f;

            EnsureStoryUiReferences();

            if (cachedSelectButton != null)
            {
                cachedSelectButton.SetFont(f);
            }

            if (cachedBanner != null)
            {
                if (cachedBanner.t1 != null) cachedBanner.t1.font = f;
                if (cachedBanner.t21 != null) cachedBanner.t21.font = f;
                if (cachedBanner.t22 != null) cachedBanner.t22.font = f;
            }

            if (cachedLabel != null && cachedLabel.labelText != null)
            {
                cachedLabel.labelText.font = f;
            }

            if (cachedEnd != null)
            {
                if (cachedEnd.endText != null) cachedEnd.endText.font = f;
                if (cachedEnd.endContinue != null)
                {
                    var continueText = cachedEnd.endContinue.GetComponentInChildren<Text>(true);
                    if (continueText != null) continueText.font = f;
                }
            }

            OnFontChanged?.Invoke(f);
        }

        private void EnsureStoryUiReferences()
        {
            if (cachedSelectButton == null)
            {
                cachedSelectButton = mainControl != null && mainControl.selectButton != null
                    ? mainControl.selectButton
                    : FindObjectOfType<SelectButton>(true);
            }

            if (cachedBanner == null)
            {
                cachedBanner = mainControl != null && mainControl.banner != null
                    ? mainControl.banner
                    : FindObjectOfType<Banner>(true);
            }

            if (cachedLabel == null)
            {
                cachedLabel = mainControl != null && mainControl.label != null
                    ? mainControl.label
                    : FindObjectOfType<Label>(true);
            }

            if (cachedEnd == null)
            {
                cachedEnd = mainControl != null
                    ? mainControl.GetComponent<End>() ?? FindObjectOfType<End>(true)
                    : FindObjectOfType<End>(true);
            }
        }

        public void LoadDataFont(string localDataPath)
        {
            UnloadDataFont(true);

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (string.IsNullOrEmpty(localDataPath)) return;

            var fontDir = Path.Combine(localDataPath, "Font");
            if (!Directory.Exists(fontDir)) return;

            string[] allFiles;
            try
            {
                allFiles = Directory.GetFiles(fontDir);
            }
            catch
            {
                return;
            }

            var fontFiles = allFiles
                .Where(p => p.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(GetFontFilePriority)
                .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (fontFiles.Count == 0) return;

            foreach (var fontPath in fontFiles)
            {
                if (TryLoadPrivateFont(fontPath, out var loadedFont, out var matchedName))
                {
                    loadedDataFontPath = fontPath;
                    defaultDataFont = loadedFont;
                    if (!hasSavedUserFont)
                    {
                        SetFont(defaultDataFont);
                    }

                    var fileName = Path.GetFileName(fontPath);
                    if (debugConsole != null)
                    {
                        debugConsole.PrintLog($"Load Data Font: <color=lime>{fileName} ({matchedName})</color>");
                    }
                    return;
                }
            }
#endif
        }

        private void UnloadDataFont(bool restoreFallback)
        {
            var wasUsingDataFont = defaultDataFont != null && activeFont == defaultDataFont;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (!string.IsNullOrEmpty(loadedDataFontPath))
            {
                RemoveFontResourceExW(loadedDataFontPath, FR_PRIVATE, IntPtr.Zero);
                loadedDataFontPath = null;
            }
#endif

            if (defaultDataFont != null)
            {
                Destroy(defaultDataFont);
                defaultDataFont = null;
            }

            if (restoreFallback && wasUsingDataFont)
            {
                var fallbackFont = GetDefaultFallbackFont();
                if (fallbackFont != null)
                {
                    SetFont(fallbackFont);
                }
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static int GetFontFilePriority(string filePath)
        {
            var fileName = Path.GetFileName(filePath);
            if (fileName.IndexOf("ResourceHanRounded", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
            if (fileName.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            return 2;
        }

        private static bool TryLoadPrivateFont(string fontPath, out Font loadedFont, out string matchedName)
        {
            loadedFont = null;
            matchedName = null;

            var candidates = ReadFontNameCandidates(fontPath);
            if (candidates.Count == 0) return false;

            if (AddFontResourceExW(fontPath, FR_PRIVATE, IntPtr.Zero) <= 0)
            {
                return false;
            }

            var osInstalledFonts = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            var osMatched = MatchOsInstalledFontNames(candidates, osInstalledFonts);
            var queryNames = osMatched.Count > 0 ? osMatched.ToArray() : candidates.ToArray();

            var createdFont = Font.CreateDynamicFontFromOSFont(queryNames, 40);
            if (createdFont == null || !VerifyDynamicFontGlyphs(createdFont))
            {
                if (createdFont != null)
                {
                    Destroy(createdFont);
                }
                RemoveFontResourceExW(fontPath, FR_PRIVATE, IntPtr.Zero);
                return false;
            }

            loadedFont = createdFont;
            matchedName = osMatched.Count > 0
                ? osMatched[0]
                : (createdFont.fontNames != null && createdFont.fontNames.Length > 0 && !string.IsNullOrEmpty(createdFont.fontNames[0])
                    ? createdFont.fontNames[0]
                    : queryNames[0]);
            return true;
        }

        private static bool VerifyDynamicFontGlyphs(Font font)
        {
            if (font == null) return false;
            font.RequestCharactersInTexture("阿露便利屋68", 40);
            return font.GetCharacterInfo('露', out _);
        }

        private static List<string> MatchOsInstalledFontNames(List<string> candidates, string[] osInstalledFonts)
        {
            var matched = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                for (var j = 0; j < osInstalledFonts.Length; j++)
                {
                    var osFont = osInstalledFonts[j];
                    if (string.IsNullOrEmpty(osFont)) continue;

                    var isExact = string.Equals(osFont, candidate, StringComparison.OrdinalIgnoreCase);
                    var isGdiTruncated = !isExact &&
                                         candidate.Length > 31 &&
                                         osFont.Length == 31 &&
                                         candidate.StartsWith(osFont, StringComparison.OrdinalIgnoreCase);

                    if ((isExact || isGdiTruncated) && seen.Add(osFont))
                    {
                        matched.Add(osFont);
                    }
                }
            }

            return matched;
        }

        private struct ParsedNameEntry
        {
            public int PlatformRank;
            public int NameIdRank;
            public int LanguageRank;
            public string Value;
        }

        private static List<string> ReadFontNameCandidates(string fontPath)
        {
            var results = new List<string>();
            try
            {
                using (var fs = new FileStream(fontPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 12) return results;

                    var header = new byte[12];
                    if (!ReadExact(fs, header, 0, 12)) return results;

                    var sfntVersion = ReadUInt32BE(header, 0);
                    if (sfntVersion != 0x00010000u &&
                        sfntVersion != 0x4F54544Fu &&
                        sfntVersion != 0x74727565u &&
                        sfntVersion != 0x74797031u)
                    {
                        return results;
                    }

                    var numTables = ReadUInt16BE(header, 4);
                    if (numTables == 0 || fs.Length < 12 + numTables * 16L) return results;

                    var tableDir = new byte[numTables * 16];
                    if (!ReadExact(fs, tableDir, 0, tableDir.Length)) return results;

                    uint nameOffset = 0;
                    uint nameLength = 0;
                    var foundNameTable = false;
                    for (var i = 0; i < numTables; i++)
                    {
                        var entryOffset = i * 16;
                        if (tableDir[entryOffset] == (byte)'n' &&
                            tableDir[entryOffset + 1] == (byte)'a' &&
                            tableDir[entryOffset + 2] == (byte)'m' &&
                            tableDir[entryOffset + 3] == (byte)'e')
                        {
                            nameOffset = ReadUInt32BE(tableDir, entryOffset + 8);
                            nameLength = ReadUInt32BE(tableDir, entryOffset + 12);
                            foundNameTable = true;
                            break;
                        }
                    }

                    if (!foundNameTable || nameLength < 6 || nameLength > 4 * 1024 * 1024) return results;
                    if ((long)nameOffset + nameLength > fs.Length) return results;

                    fs.Seek(nameOffset, SeekOrigin.Begin);
                    var nameData = new byte[nameLength];
                    if (!ReadExact(fs, nameData, 0, (int)nameLength)) return results;

                    ParseNameTable(nameData, results);
                }
            }
            catch
            {
                results.Clear();
            }

            return results;
        }

        private static void ParseNameTable(byte[] nameData, List<string> results)
        {
            if (nameData.Length < 6) return;

            var count = ReadUInt16BE(nameData, 2);
            var storageOffset = ReadUInt16BE(nameData, 4);
            if (storageOffset >= nameData.Length) return;

            var entries = new List<ParsedNameEntry>();
            for (var i = 0; i < count; i++)
            {
                var rec = 6 + i * 12;
                if (rec + 12 > nameData.Length) break;

                var platformId = ReadUInt16BE(nameData, rec);
                var languageId = ReadUInt16BE(nameData, rec + 4);
                var nameId = ReadUInt16BE(nameData, rec + 6);
                var length = ReadUInt16BE(nameData, rec + 8);
                var stringOffset = ReadUInt16BE(nameData, rec + 10);

                if (nameId != 1 && nameId != 4 && nameId != 16) continue;

                var absOffset = storageOffset + stringOffset;
                if (length == 0 || absOffset + length > nameData.Length) continue;

                string decoded;
                int platformRank;
                if (platformId == 3 || platformId == 0)
                {
                    decoded = Encoding.BigEndianUnicode.GetString(nameData, absOffset, length);
                    platformRank = platformId == 3 ? 0 : 1;
                }
                else if (platformId == 1)
                {
                    decoded = Encoding.ASCII.GetString(nameData, absOffset, length);
                    platformRank = 2;
                }
                else
                {
                    continue;
                }

                decoded = decoded?.Trim('\0', ' ', '\t', '\r', '\n');
                if (string.IsNullOrEmpty(decoded)) continue;

                var nameIdRank = nameId == 4 ? 0 : (nameId == 1 ? 1 : 2);
                var languageRank = (platformId == 3 && languageId == 0x0409) || (platformId == 1 && languageId == 0) ? 0 : 1;

                entries.Add(new ParsedNameEntry
                {
                    PlatformRank = platformRank,
                    NameIdRank = nameIdRank,
                    LanguageRank = languageRank,
                    Value = decoded
                });
            }

            entries.Sort((a, b) =>
            {
                var c = a.PlatformRank.CompareTo(b.PlatformRank);
                if (c != 0) return c;
                c = a.NameIdRank.CompareTo(b.NameIdRank);
                if (c != 0) return c;
                return a.LanguageRank.CompareTo(b.LanguageRank);
            });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < entries.Count; i++)
            {
                if (seen.Add(entries[i].Value))
                {
                    results.Add(entries[i].Value);
                }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            var totalRead = 0;
            while (totalRead < count)
            {
                var read = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (read <= 0) return false;
                totalRead += read;
            }
            return true;
        }

        private static ushort ReadUInt16BE(byte[] data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        private static uint ReadUInt32BE(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) |
                   ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) |
                   data[offset + 3];
        }
#endif

        public void SetDefaultFont()
        {
            hasSavedUserFont = false;
            PlayerPrefs.DeleteKey(FontNamePrefKey);
            PlayerPrefs.Save();

            var targetFont = defaultDataFont != null ? defaultDataFont : GetDefaultFallbackFont();
            SetFont(targetFont);
            if (debugConsole != null)
            {
                debugConsole.PrintLog("Set default font");
            }
        }

        public void ChangeFont()
        {
            if (dDropdown == null || dDropdown.options == null || dDropdown.value < 0 || dDropdown.value >= dDropdown.options.Count)
            {
                return;
            }

            var fontName = dDropdown.options[dDropdown.value].text;
            var f = Font.CreateDynamicFontFromOSFont(fontName, 20);
            if (f == null) return;

            SetFont(f);
            if (!isRestoring)
            {
                hasSavedUserFont = true;
                PlayerPrefs.SetString(FontNamePrefKey, fontName);
                PlayerPrefs.Save();
            }

            if (debugConsole != null)
            {
                debugConsole.PrintLog($"Font changed to <color=lime>{f.name}</color>");
            }
        }

        public void SetTypeInterval()
        {
            var value = Mathf.Clamp(sSlider.value / 100f, 0f, 0.1f);
            typingInterval = value;
            if (tSlider != null)
            {
                tSlider.text = $"{value:F2} s";
            }

            if (!isRestoring)
            {
                PlayerPrefs.SetFloat(TypingIntervalPrefKey, typingInterval);
                PlayerPrefs.Save();
            }
        }

        public void SetText(string sName, string sGroup, string sContent)
        {
            mainControl.SetTyping(true);

            if (!gameObject.activeSelf)
            {
                gameObject.SetActive(true);
            }

            HideAllRubyOverlays();

            var resolvedName = StringExt.SubstitutePlaceholders(sName ?? string.Empty);
            var resolvedGroup = StringExt.SubstitutePlaceholders(sGroup ?? string.Empty);

            timer = 0f;
            currentPos = 0;
            hasCurrentSpeaker = !string.IsNullOrWhiteSpace(resolvedName);
            hasCurrentGroup = !string.IsNullOrWhiteSpace(resolvedGroup);

            if (tName != null)
            {
                tName.text = hasCurrentSpeaker ? resolvedName : string.Empty;
                tName.gameObject.SetActive(!isFramelessMode && hasCurrentSpeaker);
            }
            if (tGroup != null)
            {
                tGroup.text = hasCurrentGroup ? resolvedGroup : string.Empty;
                tGroup.gameObject.SetActive(!isFramelessMode && hasCurrentSpeaker && hasCurrentGroup);
            }

            tContent.text = string.Empty;
            rawContent = string.IsNullOrEmpty(sContent) ? string.Empty : sContent.Replace("<br>", "\n");

            var targetFont = activeFont != null ? activeFont : (tContent != null ? tContent.font : null);
            var logReadyRaw = NormalizeConnectedDashes(StringExt.SubstitutePlaceholders(rawContent), targetFont);
            var logCleanContent = StringExt.PreprocessScenarioText(logReadyRaw, out _, out _);

            var displayContent = BuildDisplayContent(rawContent, isFramelessMode, hasCurrentSpeaker, out currentPauseMap, out currentRubySpans);
            tmpContent = displayContent == string.Empty ? " " : displayContent;
            tmpContentVisibleLength = tmpContent.RichTextLength();
            nextCharDelay = typingInterval + GetInlinePauseAt(0);
            typing = true;
            if (br != null)
            {
                br.SetActive(false);
                ResetBrBounce();
            }

            OnDialogueDisplayed?.Invoke(resolvedName, resolvedGroup, logCleanContent);

            if (typingInterval <= 0f && !HasPauseAtOrAfter(0))
            {
                PlayAllText();
            }
            else if (tmpContentVisibleLength > 0)
            {
                tContent.text = tmpContent.RichTextRevealWithHiddenTail(0);
            }
        }

        public static string NormalizeConnectedDashes(string text, Font font)
        {
            if (string.IsNullOrEmpty(text) || font == null || text.IndexOf('\u2014') < 0)
            {
                return text;
            }

            var result = text;
            if (font.HasCharacter('\u2E3B'))
            {
                result = result.Replace("\u2014\u2014\u2014", "\u2E3B");
            }

            if (font.HasCharacter('\u2E3A'))
            {
                result = result.Replace("\u2014\u2014", "\u2E3A");
            }

            return result;
        }

        private string BuildDisplayContent(
            string raw,
            bool frameless,
            bool hasSpeaker,
            out Dictionary<int, float> pauseMap,
            out List<RubySpan> rubySpans)
        {
            var substituted = StringExt.SubstitutePlaceholders(raw);
            var targetFont = activeFont != null ? activeFont : (tContent != null ? tContent.font : null);
            var dashed = NormalizeConnectedDashes(substituted, targetFont);
            var formatted = frameless && hasSpeaker ? FormatFramelessDialogueLines(dashed) : dashed;
            return StringExt.PreprocessScenarioText(formatted, out pauseMap, out rubySpans);
        }

        private static string FormatFramelessDialogueLines(string rawContent)
        {
            if (string.IsNullOrEmpty(rawContent))
            {
                return rawContent;
            }

            var normalized = rawContent.Replace("\r\n", "\n");
            var lines = normalized.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var visibleIdx = 0;
                while (visibleIdx < line.Length)
                {
                    while (visibleIdx < line.Length && char.IsWhiteSpace(line[visibleIdx]))
                    {
                        visibleIdx++;
                    }

                    if (visibleIdx < line.Length && line[visibleIdx] == '<')
                    {
                        var closeIdx = line.IndexOf('>', visibleIdx + 1);
                        if (closeIdx > visibleIdx)
                        {
                            visibleIdx = closeIdx + 1;
                            continue;
                        }
                    }

                    if (visibleIdx < line.Length &&
                        line[visibleIdx] == '[' &&
                        StringExt.IsRecognizedBracketTag(line, visibleIdx, out var closeBracketIdx))
                    {
                        visibleIdx = closeBracketIdx + 1;
                        continue;
                    }

                    break;
                }

                if (visibleIdx >= line.Length)
                {
                    continue;
                }

                var firstVisible = line[visibleIdx];
                if (firstVisible == '\u2015'
                    || ((firstVisible == '\u2014' || firstVisible == '-')
                        && visibleIdx + 1 < line.Length
                        && char.IsWhiteSpace(line[visibleIdx + 1])))
                {
                    continue;
                }

                var prefix = IsFullWidthOpeningPunctuation(firstVisible) ? "\u2015" : "\u2015 ";
                lines[i] = prefix + line;
            }

            return string.Join("\n", lines);
        }

        private static bool IsFullWidthOpeningPunctuation(char c)
        {
            return c == '\uFF08'
                || c == '\u300C'
                || c == '\u300E'
                || c == '\u3010'
                || c == '\u300A'
                || c == '\u3008'
                || c == '\u3014'
                || c == '\u201C'
                || c == '\u2018';
        }

        private void SetTextSize(string size)
        {
            tContent.text = string.Empty;
            var targetSize = boxBaseFontSize;
            switch (size)
            {
                case "big":
                    targetSize = 60;
                    break;
                case "small":
                    targetSize = 32;
                    break;
                case "medium":
                    targetSize = 44;
                    break;
            }

            boxBaseFontSize = targetSize;
            if (!isFramelessMode && tContent != null)
            {
                tContent.fontSize = boxBaseFontSize;
                tContent.resizeTextMaxSize = boxBaseFontSize;
                tContent.resizeTextMinSize = Mathf.Min(28, boxBaseFontSize);
            }
        }

        public void PlayAllText()
        {
            typing = false;
            if (br != null)
            {
                ResetBrBounce();
                br.SetActive(!isFramelessMode);
            }
            currentPos = 0;
            nextCharDelay = typingInterval;
            tContent.text = tmpContent;
            UpdateRubyOverlays(int.MaxValue);
            mainControl.SetTyping(false);
        }

        private void EnsureRubyContainer()
        {
            if (rubyContainerRect != null || tContent == null) return;

            var existing = tContent.transform.Find(RubyContainerObjectName);
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
            }
            else
            {
                go = new GameObject(RubyContainerObjectName, typeof(RectTransform));
                go.layer = tContent.gameObject.layer;
                go.transform.SetParent(tContent.transform, false);
            }

            rubyContainerRect = go.GetComponent<RectTransform>();
            rubyContainerRect.anchorMin = Vector2.zero;
            rubyContainerRect.anchorMax = Vector2.one;
            rubyContainerRect.pivot = tContent.rectTransform.pivot;
            rubyContainerRect.offsetMin = Vector2.zero;
            rubyContainerRect.offsetMax = Vector2.zero;
            rubyContainerRect.localScale = Vector3.one;
        }

        private Text GetOrCreateRubyText(int poolIndex)
        {
            EnsureRubyContainer();
            while (rubyPool.Count <= poolIndex)
            {
                var go = new GameObject($"RubyItem_{rubyPool.Count}", typeof(RectTransform), typeof(Text));
                go.layer = tContent.gameObject.layer;
                go.transform.SetParent(rubyContainerRect, false);

                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(240f, 36f);
                rt.localScale = Vector3.one;

                var txt = go.GetComponent<Text>();
                txt.font = activeFont != null ? activeFont : tContent.font;
                txt.fontStyle = FontStyle.Normal;
                txt.alignment = TextAnchor.LowerCenter;
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.color = Color.white;
                txt.supportRichText = false;
                txt.raycastTarget = false;

                EnsureOutline8(go, OfficialStrokeColor, 1.2f);
                go.SetActive(false);
                rubyPool.Add(txt);
            }

            return rubyPool[poolIndex];
        }

        private void HideAllRubyOverlays()
        {
            for (var i = 0; i < rubyPool.Count; i++)
            {
                if (rubyPool[i] != null && rubyPool[i].gameObject.activeSelf)
                {
                    rubyPool[i].gameObject.SetActive(false);
                }
            }
        }

        private void UpdateRubyOverlays(int revealedVisibleCount)
        {
            if (currentRubySpans == null || currentRubySpans.Count == 0 || tContent == null)
            {
                HideAllRubyOverlays();
                return;
            }

            var currentText = tContent.text;
            if (string.IsNullOrEmpty(currentText))
            {
                HideAllRubyOverlays();
                return;
            }

            var extents = tContent.rectTransform.rect.size;
            if (extents.x <= 1f || extents.y <= 1f)
            {
                HideAllRubyOverlays();
                return;
            }

            var gen = tContent.cachedTextGenerator;
            var settings = tContent.GetGenerationSettings(extents);
            gen.Populate(currentText, settings);

            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0)
            {
                HideAllRubyOverlays();
                return;
            }

            var ppu = tContent.pixelsPerUnit > 0f ? tContent.pixelsPerUnit : 1f;
            var effectiveBodySize = gen.fontSizeUsedForBestFit > 0 ? gen.fontSizeUsedForBestFit : tContent.fontSize;
            var rubyFontSize = Mathf.Max(15, Mathf.RoundToInt(effectiveBodySize * 0.42f));
            var lines = gen.lines;
            var lineCount = gen.lineCount;

            var activeIdx = 0;
            for (var i = 0; i < currentRubySpans.Count; i++)
            {
                var span = currentRubySpans[i];
                if (revealedVisibleCount < span.EndVisibleIndex)
                {
                    continue;
                }

                var startRaw = StringExt.MapVisibleIndexToRawIndex(currentText, span.StartVisibleIndex);
                var endRaw = StringExt.MapVisibleIndexToRawIndex(currentText, span.EndVisibleIndex - 1);
                if (startRaw < 0 || endRaw < 0 || startRaw >= charCount || endRaw >= charCount)
                {
                    continue;
                }

                var startInfo = chars[startRaw];
                var endInfo = chars[endRaw];
                var leftX = startInfo.cursorPos.x / ppu;
                var rightX = (endInfo.cursorPos.x + endInfo.charWidth) / ppu;
                // If the span wraps across lines, anchor over the start line's first character.
                var centerX = Mathf.Abs(startInfo.cursorPos.y - endInfo.cursorPos.y) > effectiveBodySize * 0.5f
                    ? (startInfo.cursorPos.x + startInfo.charWidth * 0.5f) / ppu
                    : (leftX + rightX) * 0.5f;

                var topY = startInfo.cursorPos.y / ppu;
                if (lines != null && lineCount > 0)
                {
                    for (var li = lineCount - 1; li >= 0; li--)
                    {
                        if (startRaw >= lines[li].startCharIdx)
                        {
                            topY = lines[li].topY / ppu;
                            break;
                        }
                    }
                }

                var rubyText = GetOrCreateRubyText(activeIdx++);
                rubyText.text = span.RubyText;
                rubyText.font = activeFont != null ? activeFont : tContent.font;
                rubyText.fontSize = rubyFontSize;
                rubyText.color = tContent.color;

                var outline8 = rubyText.GetComponent<Outline8Effect>();
                if (outline8 != null)
                {
                    outline8.effectColor = isFramelessMode ? new Color(0f, 0f, 0f, 0.92f) : OfficialStrokeColor;
                }

                rubyText.rectTransform.localPosition = new Vector3(centerX, topY + 1f, 0f);
                if (!rubyText.gameObject.activeSelf)
                {
                    rubyText.gameObject.SetActive(true);
                }
            }

            for (var i = activeIdx; i < rubyPool.Count; i++)
            {
                if (rubyPool[i] != null && rubyPool[i].gameObject.activeSelf)
                {
                    rubyPool[i].gameObject.SetActive(false);
                }
            }
        }

        public void TextCommand(string textCommand)
        {
            var l = textCommand.Split(' ');
            switch (l[1])
            {
                case "size":
                    SetTextSize(l[2]);
                    break;

                case "interval":
                    typingInterval = float.Parse(l[2]);
                    sSlider.value = typingInterval * 100;
                    tSlider.text = $"{typingInterval:F2} s";
                    debugConsole.PrintLog($"Set typing interval to {typingInterval} s");
                    break;

                case "font":
                    var f = Font.CreateDynamicFontFromOSFont(l[2], 20);
                    SetFont(f);
                    debugConsole.PrintLog($"Font(Command) changed to <color=lime>{f.name}</color>");
                    break;

                case "hide":
                    gameObject.SetActive(false);
                    break;
            }
        }
    }
}
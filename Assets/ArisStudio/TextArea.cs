using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ArisStudio.Core;
using ArisStudio.Sound;
using ArisStudio.ScreenEffect;
using RichText;
using UnityEngine;
using UiAsset = ArisStudio.ScreenEffect.EffectPng.Asset;
using UnityEngine.UI;

namespace ArisStudio
{
    public class TextArea : MonoBehaviour, ISnappableStageModule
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

        private string tmpContent = string.Empty;
        private string rawContent;
        private PreparsedRichText currentPreparsed = PreparsedRichText.Empty;
        private readonly StringBuilder revealBuilder = new StringBuilder(256);
        private bool hasCurrentSpeaker;
        private bool hasCurrentGroup;

        private int currentPos;
        private float timer;
        private float nextCharDelay = DefaultTypingInterval;
        private bool typing;
        private float typingInterval = DefaultTypingInterval;

        private const string ScopeTextFont = "Text.Font";
        private const string ScopeTextVisual = "Text.Visual";
        internal const string JapaneseReferenceFontCommand = "jp-reference";
        private const string OfficialDialogueGradientObjectName = "OfficialDialogueGradientBg";
        private const string RubyContainerObjectName = "RubyOverlayContainer";
        private const string TypingIntervalPrefKey = "ArisStudio.TypingInterval";
        private const string FontNamePrefKey = "ArisStudio.FontName";
        private const string AutoSecondsPrefKey = "ArisStudio.AutoSeconds";
        private const float DefaultTypingInterval = 0.04f;
        private const float NewlineExtraDelay = 0.20f;
        private const float DefaultAutoSeconds = 1.5f;
        private const float MinAutoSeconds = 0.375f;
        private const float MaxAutoSeconds = 5.0f;
        private const float OfficialMinSideMargin1080p = 64f;
        private const float OfficialTextAreaHeight1080p = 271f;
        private const float OfficialTextTopHeight1080p = 181f;
        // UIScenarioNew/TextBg is rotated +90 degrees. Its right slice is at the top.
        private const int GradientHeightNgui = 663;
        private const float GradientCenterNgui = 272f;
        private const float GradientTopSlice = 200f;
        private const float OfficialTextLineAlpha = 105f / 255f;
        // Official UIScenarioNew/FrontUI/Script Label_Name, Label_Nickname, Label_Script:
        // mEffectDistance = (3.0, 3.0) NGUI units under UIRoot 2960x1440 Fit; ruby outline = 1.2 NGUI units.
        private const float OfficialOutlineDistanceNgui = 3f;
        private const float OfficialRubyOutlineDistanceNgui = 1.2f;
        // Same-glyph baselines measured in the official 1920x1080 client, 11010/589–590.
        private const float OfficialBodyLineStep1080p = 59.7f;
        private const float BodyLineStepTolerance = 0.1f;
        private const float BodyHeightNgui = 278f;
        private const float BodySpacingNgui = 32f;
        // ScenarioScriptInfo.FontSize replaces the prefab's 58 before text layout.
        private const float BodySizeNgui = 64f;
        private const float BodyLocalScale = 1.0008f;
        private const float BodyWidthNgui = 2378f;
        private const int LegacySizeReference = 44; // explicit text size N keeps its original step
        private static readonly Color OfficialTextLineColor = new Color(1f, 1f, 1f, OfficialTextLineAlpha);
        private static readonly Color OfficialDialogueBgColor = new Color(.061409745f, .12759423f, .18867922f, 250f / 255f);
        private static readonly Color OfficialStrokeColor = new Color(41f / 255f, 65f / 255f, 90f / 255f, 1f);
        // NextArrowIcon uses the bottom pivot of the Script widget in UIScenarioNew.prefab,
        // scaled by UIRoot 2960×1440 Fit (k = min(W/2960, H/1440)).
        // Keep its size, offset and bounce in the same NGUI coordinate space.
        private const float LockedNextArrowContainerWidthNgui = 2960f; // UIRoot.manualWidth / Script/UIWidget.mWidth
        private const float LockedNextArrowContainerHeightNgui = 1440f; // UIRoot.manualHeight / Script/UIWidget.mHeight
        private static readonly Vector2 LockedNextArrowOffsetNgui = new Vector2(1254f, 120f); // NextArrowIcon.m_LocalPosition, Script/UIWidget.mPivot=Bottom
        private static readonly Vector2 LockedNextArrowSizeNgui = new Vector2(45f, 28f); // NextArrowIcon/UISprite.mWidth and mHeight
        private const float LockedNextArrowBounceNgui = -25f; // NextArrow/TweenPosition.to.y, from.y=0
        private const float LockedNextArrowHalfPeriod = 0.6f; // NextArrow/TweenPosition.duration, style=PingPong
        private static readonly Color LockedNextArrowColor = new Color(90f / 255f, 239f / 255f, 1f, 1f); // NextArrowIcon/UISprite.mColor rounded to RGB #5AEFFF

        private Font activeFont;
        private Font fontBeforeJapaneseReference;
        internal bool IsSettingScriptLanguage { get; private set; }
        private readonly Dictionary<string, Font> osFontCache = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
        private bool isRestoring;
        private Font userSelectedFont;
        private Slider autoSecondsSlider;
        private Text autoSecondsValueText;
        private Button resetTextDefaultsButton;
        private SelectButton cachedSelectButton;
        private Banner cachedBanner;
        private Label cachedLabel;
        private End cachedEnd;
        private SoundFactory cachedSoundFactory;
        private RectTransform cachedParentCanvasRect;
        private bool parentCanvasRectSearched;
        private bool isFramelessMode;
        private int? explicitBoxSize;
        private float dialogueFit = 1920f / 2960f;
        private float boxLineStep = OfficialBodyLineStep1080p;
        private float currentBoxBodyEm;
        private PreparsedRichText boxSource;
        private bool isBoxBodyShrunk;
        private float userTypingInterval = DefaultTypingInterval;
        private float userAutoSeconds = DefaultAutoSeconds;
        private float exportLockedTypingInterval = DefaultTypingInterval;
        private float exportLockedAutoSeconds = DefaultAutoSeconds;
        private readonly TextGenerator bodyLineStepGenerator = new TextGenerator();
        private UnityEngine.UI.Image textAreaBgImage;
        private UnityEngine.UI.Image textTopBgImage;
        private UnityEngine.UI.Image dialogueGradientBgImage;
        private UnityEngine.UI.Image textLineImage;
        private Texture2D officialGradientTexture;
        private Sprite officialGradientSprite;
        private EffectPng gradient;
        private Outline8Effect tContentOutline8;
        private Outline8Effect tNameOutline8;
        private Outline8Effect tGroupOutline8;
        private Shadow tContentShadow;
        private RectTransform rubyContainerRect;
        private readonly List<Text> rubyPool = new List<Text>();
        private RectTransform brRectTransform;
        private Vector2 brBaseAnchoredPos;
        private float brBounceOffsetY;
        private float brBounceElapsed;
        private int lastLayoutScreenWidth;
        private int lastLayoutScreenHeight;
        private float lastLayoutCanvasWidth;
        private float lastLayoutCanvasHeight;
        private Rect lastLayoutSafeArea;

        public Font ActiveFont => activeFont;
        internal Font ActiveJapaneseBoldFace => IsJapaneseReferenceFontActive ? RuntimeFontResolver.JapaneseBold : null;
        internal Font UiFont => userSelectedFont != null ? userSelectedFont
            : RuntimeFontResolver.Default != null ? RuntimeFontResolver.Default : defaultFont;
        public float TypingInterval => typingInterval;
        public float AutoSeconds { get; private set; } = DefaultAutoSeconds;
        public float CurrentAutoSeconds => AutoSeconds;
        public bool HasActiveTransition => typing;

        public void SnapActiveTransitionsToEnd()
        {
            if (typing)
            {
                PlayAllText();
            }
        }

        public void SetAutoSecondsFromScript(float seconds)
        {
            var clamped = Mathf.Clamp(seconds, 0.05f, 15f);
            AutoSeconds = clamped;

            if (autoSecondsSlider != null)
            {
                autoSecondsSlider.SetValueWithoutNotify(Mathf.Clamp(clamped, autoSecondsSlider.minValue, autoSecondsSlider.maxValue));
            }

            if (autoSecondsValueText != null)
            {
                autoSecondsValueText.text = FormatAutoSeconds(clamped);
            }
        }

        public void SetTypingIntervalForExport(float seconds)
        {
            var clamped = Mathf.Clamp(seconds, 0f, 0.1f);
            exportLockedTypingInterval = clamped;
            typingInterval = clamped;

            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(Mathf.Round(clamped * 100f));
            }

            if (tSlider != null)
            {
                tSlider.text = $"{clamped:F2} s";
            }
        }

        public void SetAutoSecondsForExport(float seconds)
        {
            var clamped = Mathf.Clamp(seconds, 0.05f, 15f);
            exportLockedAutoSeconds = clamped;
            SetAutoSecondsFromScript(clamped);
        }

        // Multiply the final linear blend weight, leaving the official vertex colour intact.
        private float backgroundOpacity = 1f, backgroundFrom, backgroundTo, backgroundDuration, backgroundElapsed;

        private void SetBackgroundOpacity(float value, float seconds)
        {
            backgroundFrom = backgroundOpacity;
            backgroundTo = value;
            backgroundDuration = seconds;
            backgroundElapsed = 0;
            if (seconds == 0) ApplyBackgroundOpacity(value);
        }

        private void ApplyBackgroundOpacity(float value)
        {
            backgroundOpacity = value;
            if (dialogueGradientBgImage != null && dialogueGradientBgImage.material.HasProperty("_AuthorOpacity"))
                dialogueGradientBgImage.material.SetFloat("_AuthorOpacity", value);
        }

        internal void AdvanceBackgroundOpacity(float seconds)
        {
            if (backgroundElapsed >= backgroundDuration) return;
            backgroundElapsed += seconds;
            ApplyBackgroundOpacity(Mathf.Lerp(backgroundFrom, backgroundTo, backgroundElapsed / backgroundDuration));
        }

        public void ResetScriptTextOverrides(bool isVideoExport)
        {
            SetBackgroundOpacity(1f, 0f);
            explicitBoxSize = null;
            if (tContent != null)
            {
                LayoutDialogueBody();
                ValidateLockedBodyLineStep();
            }

            typingInterval = isVideoExport ? exportLockedTypingInterval : userTypingInterval;
            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(Mathf.Clamp(typingInterval * 100f, sSlider.minValue, sSlider.maxValue));
            }
            if (tSlider != null)
            {
                tSlider.text = $"{typingInterval:F2} s";
            }

            var targetAuto = isVideoExport ? exportLockedAutoSeconds : userAutoSeconds;
            SetAutoSecondsFromScript(targetAuto);
            OnAutoSecondsChanged?.Invoke(targetAuto);
        }

        public event Action<float> OnAutoSecondsChanged;
        public event Action<string, string, string> OnDialogueDisplayed;
        public event Action<Font> OnFontChanged;
        internal event Action<Font> OnUiFontChanged;

        private void Awake()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(TypingIntervalPrefKey))
                {
                    typingInterval = Mathf.Clamp(PlayerPrefs.GetFloat(TypingIntervalPrefKey), 0f, 0.1f);
                }
                userTypingInterval = typingInterval;

                if (PlayerPrefs.HasKey(AutoSecondsPrefKey))
                {
                    AutoSeconds = Mathf.Clamp(PlayerPrefs.GetFloat(AutoSecondsPrefKey), MinAutoSeconds, MaxAutoSeconds);
                }
                userAutoSeconds = AutoSeconds;

                RuntimeFontResolver.Reload();
                var initialFont = ApplyChineseReferenceToScene();
                if (initialFont != null)
                {
                    defaultFont = initialFont;
                    SetFont(initialFont);
                }
                else
                {
                    activeFont = defaultFont;
                }
                gradient = new EffectPng(UiAsset.Common_Gradient);
                SetGradientDataPath(mainControl.EffectDataRoot);
                ApplyBlueArchiveDialogueStyle();
            }
            finally
            {
                isRestoring = false;
            }
        }

        // A logical bold style uses the real Chinese bold face. Preserve that style
        // when a font is later switched back to an OS or Japanese font.
        internal static FontStyle GetSemanticFontStyle(Text label)
        {
            if (RuntimeFontResolver.IsChineseBold(label.font))
            {
                return label.fontStyle == FontStyle.Italic || label.fontStyle == FontStyle.BoldAndItalic
                    ? FontStyle.BoldAndItalic : FontStyle.Bold;
            }
            return label.fontStyle;
        }

        internal static void ApplyFont(Text label, Font font, FontStyle? style = null)
        {
            if (label == null) return;
            var semanticStyle = style ?? GetSemanticFontStyle(label);
            if (font == null)
            {
                label.fontStyle = semanticStyle;
                return;
            }
            var bold = semanticStyle == FontStyle.Bold || semanticStyle == FontStyle.BoldAndItalic;
            var face = RuntimeFontResolver.ResolveChineseFace(font, bold);
            if (face != null)
            {
                label.font = face;
                label.fontStyle = semanticStyle == FontStyle.Italic || semanticStyle == FontStyle.BoldAndItalic
                    ? FontStyle.Italic : FontStyle.Normal;
                return;
            }
            label.font = font;
            label.fontStyle = semanticStyle;
        }

        // MXPhoneticText uses the fitted label size, not an inline <size>.
        // ShrinkContent tries successively smaller even/odd sizes in the
        // original half-height box. The reading never sets the base width.
        internal static void FitPhoneticLabel(Text label, int fitted, int original, float unit, float width, float language, float available = float.PositiveInfinity)
        {
            var rect = label.rectTransform;
            var designWidth = Mathf.Max(1f, width / unit);
            int height = 1 + original / 2;
            rect.sizeDelta = new Vector2(designWidth, height);
            rect.localScale = Vector3.one * unit;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.lineSpacing = 1f;
            var probe = label.cachedTextGeneratorForLayout;
            float limit = Mathf.Min(height / language, available);
            for (int size = Mathf.Max(1, fitted / 2); ; size -= 2)
            {
                label.fontSize = size;
                var settings = label.GetGenerationSettings(rect.sizeDelta);
                if (!probe.Populate(label.text, settings)) break;
                if (size > 2 && probe.lineCount * size > limit) continue;
                // UGUI includes face leading between lines even at spacing 1.
                if (probe.lineCount > 1 && probe.lines[0].height > 0)
                    label.lineSpacing = size * label.pixelsPerUnit / probe.lines[0].height;
                break;
            }
        }

        internal static float ResolveRubyY(Text rubyText, Text bodyText, TextGenerator bodyGenerator,
            UICharInfo start, UICharInfo end, int bodySize, float existingY,
            bool forceGlyphAnchor = false, float rowHeightOverride = 0f)
        {
            if (!forceGlyphAnchor && !RuntimeFontResolver.IsChineseBody(bodyText.font) && !RuntimeFontResolver.IsChineseBold(bodyText.font) &&
                bodyText.GetComponent<TitleTracking>() == null)
            {
                return existingY;
            }

            var bodyPpu = bodyText.pixelsPerUnit;
            var rubyPpu = rubyText.pixelsPerUnit;
            if (bodyPpu <= 0f || rubyPpu <= 0f) return existingY;

            var bodySizePixels = bodySize * bodyPpu;
            var bandPixels = Mathf.Max(bodySizePixels, rowHeightOverride * bodyPpu);
            var left = start.cursorPos.x;
            var rowY = start.cursorPos.y;
            // A wrapped annotation stays with the first glyph, just as its horizontal anchor does.
            var last = Mathf.Abs(rowY - end.cursorPos.y) > bodySizePixels * 0.5f ? start : end;
            var right = last.cursorPos.x + last.charWidth;
            var top = float.NegativeInfinity;
            var bodyVertices = bodyGenerator.verts;
            for (var i = 0; i + 3 < bodyVertices.Count; i += 4)
            {
                var first = bodyVertices[i].position;
                var opposite = bodyVertices[i + 2].position;
                if (first.x == opposite.x || first.y == opposite.y) continue;
                var center = (first.x + opposite.x) * 0.5f;
                var glyphTop = Mathf.Max(first.y, opposite.y);
                // The generator indexes cursor positions by raw character but emits quads only
                // for rendered glyphs. Match their geometry so rich text and spaces do not shift indices.
                if (center >= left && center <= right &&
                    glyphTop >= rowY - bandPixels && glyphTop <= rowY + bandPixels * 0.5f)
                {
                    top = Mathf.Max(top, glyphTop);
                }
            }

            var rubyGenerator = rubyText.cachedTextGeneratorForLayout;
            var rubySettings = rubyText.GetGenerationSettings(rubyText.rectTransform.rect.size);
            if (!rubyGenerator.Populate(rubyText.text, rubySettings)) return existingY;
            var bottom = float.PositiveInfinity;
            var rubyVertices = rubyGenerator.verts;
            for (var i = 0; i + 3 < rubyVertices.Count; i += 4)
            {
                var first = rubyVertices[i].position;
                var opposite = rubyVertices[i + 2].position;
                if (first.x == opposite.x || first.y == opposite.y) continue;
                bottom = Mathf.Min(bottom, Mathf.Min(first.y, opposite.y));
            }
            if (float.IsPositiveInfinity(bottom)) return existingY;

            var inkTop = float.IsNegativeInfinity(top) ? rowY : top;
            var gap = Mathf.Max(4f, bodySize * 0.075f);
            return inkTop / bodyPpu + gap - bottom / rubyPpu * rubyText.rectTransform.localScale.y;
        }

        // UGUI backs up to the last ASCII space even when the following CJK run
        // is wider than a whole line. Keep display indices aligned with the script.
        internal static string WrapCjkSpaces(Text label, string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf(' ') < 0 ||
                label.horizontalOverflow != HorizontalWrapMode.Wrap) return text;

            char[] display = null;
            List<int> spaces = null;
            var hasCjk = false;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i == text.Length || text[i] == '\n' || text[i] == '\r')
                {
                    if (hasCjk && spaces != null && spaces.Count > 0)
                    {
                        if (display == null)
                        {
                            if (!HasMatchingSpace(label)) return text;
                            display = text.ToCharArray();
                        }
                        foreach (var index in spaces) display[index] = '\u00a0';
                    }
                    spaces?.Clear();
                    hasCjk = false;
                    continue;
                }

                var c = text[i];
                if (c == '<' || c == '[')
                {
                    var end = text.IndexOf(c == '<' ? '>' : ']', i + 1);
                    if (end > i && text.IndexOf('\n', i, end - i) < 0 && text.IndexOf('\r', i, end - i) < 0)
                    {
                        i = end;
                        continue;
                    }
                }
                if (c == ' ') (spaces ??= new List<int>()).Add(i);
                else if ((c >= '\u3000' && c <= '\u9fff') || (c >= '\uac00' && c <= '\ud7af') ||
                         (c >= '\uf900' && c <= '\ufaff') || (c >= '\uff00' && c <= '\uffef'))
                    hasCjk = true;
            }
            return display == null ? text : new string(display);
        }

        private static bool HasMatchingSpace(Text label)
        {
            var font = label.font;
            if (font == null || !font.dynamic || !font.HasCharacter('\u00a0')) return false;
            var size = label.fontSize;
            var style = label.fontStyle;
            font.RequestCharactersInTexture(" \u00a0", size, style);
            // Unity may synthesize whitespace even when the source file lacks it.
            // Reject zero advance and visible replacement glyphs on custom faces.
            return font.GetCharacterInfo(' ', out var space, size, style) &&
                   font.GetCharacterInfo('\u00a0', out var nbsp, size, style) &&
                   nbsp.advance > 0 && nbsp.advance == space.advance &&
                   nbsp.glyphWidth == space.glyphWidth && nbsp.glyphHeight == space.glyphHeight;
        }

        internal static string ApplyFontForContent(Text label, Font font, string text, FontStyle style)
        {
            // UGUI can use the real face when one bold span covers the whole label.
            // Leave mixed spans in the markup so their relative emphasis still renders.
            if (RuntimeFontResolver.IsChineseBody(font) && !string.IsNullOrEmpty(text))
            {
                var start = 0;
                while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
                var end = text.Length;
                while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
                if (end - start > 7 &&
                    string.Compare(text, start, "<b>", 0, 3, StringComparison.OrdinalIgnoreCase) == 0 &&
                    text.IndexOf("</b>", start + 3, StringComparison.OrdinalIgnoreCase) == end - 4 &&
                    text.IndexOf("<b>", start + 3, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    var boldStyle = style == FontStyle.Italic || style == FontStyle.BoldAndItalic
                        ? FontStyle.BoldAndItalic : FontStyle.Bold;
                    ApplyFont(label, font, boldStyle);
                    return WrapCjkSpaces(label, text.Remove(end - 4, 4).Remove(start, 3));
                }
            }
            ApplyFont(label, font, style);
            return WrapCjkSpaces(label, text);
        }

        internal static PreparsedRichText ApplyFontForContent(Text label, Font font, PreparsedRichText text)
        {
            var renderedText = ApplyFontForContent(label, font, text.ProcessedText, FontStyle.Normal);
            return renderedText == text.ProcessedText
                ? text
                : PreparsedRichText.FromProcessed(renderedText, text.PauseMap, text.RubySpans);
        }

        private void OnDestroy()
        {
            ((IDisposable)bodyLineStepGenerator).Dispose();
            officialGradientSprite = null;
            officialGradientTexture = null;
            gradient?.Dispose();
            osFontCache.Clear();
            RuntimeAssetRegistry.Shared.ClearScope(ScopeTextVisual);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeTextFont);

            RuntimeFontResolver.Release();
        }

        private void OnTransformParentChanged()
        {
            cachedParentCanvasRect = null;
            parentCanvasRectSearched = false;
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
                ApplyFont(tName, tName.font, FontStyle.Bold);
                tName.alignment = TextAnchor.MiddleLeft;
                tName.verticalOverflow = VerticalWrapMode.Overflow;
                var nameRect = tName.rectTransform;
                if (nameRect != null)
                {
                    nameRect.anchorMin = new Vector2(0f, 1f);
                    nameRect.anchorMax = new Vector2(0f, 1f);
                    nameRect.pivot = new Vector2(0f, 0.5f);
                    nameRect.sizeDelta = new Vector2(nameRect.sizeDelta.x, 96f);
                }

                DisableLegacyOutlines(tName.gameObject);
                tNameOutline8 = EnsureOutline8(tName.gameObject, OfficialStrokeColor, OfficialOutlineDistanceNgui * dialogueFit);
            }
            if (tGroup != null)
            {
                ApplyFont(tGroup, tGroup.font, FontStyle.Bold);
                tGroup.alignment = TextAnchor.MiddleLeft;
                tGroup.verticalOverflow = VerticalWrapMode.Overflow;
                tGroup.color = new Color(124f / 255f, 208f / 255f, 1f, 1f);
                var groupRect = tGroup.rectTransform;
                if (groupRect != null)
                {
                    groupRect.anchorMin = new Vector2(1f, 0.5f);
                    groupRect.anchorMax = new Vector2(1f, 0.5f);
                    groupRect.pivot = new Vector2(0f, 0.5f);
                    groupRect.sizeDelta = new Vector2(groupRect.sizeDelta.x, 86f);
                }

                DisableLegacyOutlines(tGroup.gameObject);
                tGroupOutline8 = EnsureOutline8(tGroup.gameObject, OfficialStrokeColor, OfficialOutlineDistanceNgui * dialogueFit);
            }
            if (tContent != null)
            {
                DisableLegacyOutlines(tContent.gameObject);
                tContentOutline8 = EnsureOutline8(tContent.gameObject, OfficialStrokeColor, OfficialOutlineDistanceNgui * dialogueFit);

                tContentShadow = FindNonOutlineShadow(tContent.gameObject) ?? tContent.gameObject.AddComponent<Shadow>();
                tContentShadow.enabled = false;
                tContentShadow.useGraphicAlpha = true;
            }

            if (br != null)
            {
                var brAnimator = br.GetComponent<Animator>();
                if (brAnimator != null)
                {
                    brAnimator.enabled = false;
                }

                brRectTransform = br.GetComponent<RectTransform>();

                var brImage = br.GetComponent<UnityEngine.UI.Image>();
                if (brImage != null)
                {
                    mainControl.UiImages.Bind(brImage, UiAsset.Common_Graph_Tail);
                    brImage.type = UnityEngine.UI.Image.Type.Simple;
                    brImage.color = LockedNextArrowColor;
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
                textLineImage.color = OfficialTextLineColor;
            }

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

            LayoutDialogueGradient(bgGo.GetComponent<RectTransform>(), dialogueFit);

            dialogueGradientBgImage = bgGo.GetComponent<UnityEngine.UI.Image>();
            dialogueGradientBgImage.raycastTarget = false;
            if (officialGradientSprite != null)
            {
                dialogueGradientBgImage.sprite = officialGradientSprite;
                dialogueGradientBgImage.type = UnityEngine.UI.Image.Type.Simple;
            }
            var shader = Resources.Load<Shader>("DialogueGradient");
            if (shader != null && shader.isSupported)
            {
                var material = new Material(shader);
                material.SetFloat("_AuthorOpacity", backgroundOpacity);
                dialogueGradientBgImage.material = material;
                RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeTextVisual, "GradientMaterial", material);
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

        // AS extension, independent of the official #st screen labels. Keep the old
        // 1920-wide offsets and 42-unit face, then project through the actual Fit.
        private const float FramelessReferenceFit = 1920f / 2960f;
        private const int FramelessDefaultSize = 42;
        private const float FramelessStep = 80f; // measured for the old 42-unit face
        private void LayoutFramelessBody(PreparsedRichText parsed)
        {
            float scale = dialogueFit / FramelessReferenceFit;
            float width = 2391f * dialogueFit - 12f * scale;
            // The old 185-high rect extended past the bottom of the stage.
            float height = 359f * dialogueFit - 72f * scale;
            int size = explicitBoxSize ?? FramelessDefaultSize;
            tContent.fontSize = size;
            tContent.resizeTextForBestFit = false;
            tContent.verticalOverflow = VerticalWrapMode.Overflow;
            float step = FramelessStep * size / FramelessDefaultSize;
            float correction = CalibrateLineStep(tContent, bodyLineStepGenerator, step, out _);
            var probe = tContent.cachedTextGeneratorForLayout;
            // Scale the complete run (including inline sizes and ruby) instead of
            // changing the author's size or letting BestFit refit each typed prefix.
            bool mixedSize = parsed.ProcessedText.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) >= 0;
            float zoom;
            for (int reduction = 0; ; reduction += 2)
            {
                float em = Mathf.Max(2f * dialogueFit, size * scale - reduction * dialogueFit);
                zoom = em / size;
                var settings = tContent.GetGenerationSettings(new Vector2(width / zoom, height / (zoom * correction)));
                if (string.IsNullOrEmpty(parsed.ProcessedText) || !probe.Populate(parsed.ProcessedText, settings)) break;
                float required = probe.lineCount * step;
                if (mixedSize && probe.lineCount > 0)
                {
                    // A large inline run can increase both the baseline distance and
                    // the last line's height. Include the run even before it is revealed.
                    var lines = probe.lines;
                    var last = lines[lines.Count - 1];
                    float measured = (lines[0].topY - last.topY + last.height) * correction / tContent.pixelsPerUnit;
                    required = Mathf.Max(required, measured);
                }
                if (required * zoom <= height || em <= 2f * dialogueFit) break;
            }

            var rect = tContent.rectTransform;
            rect.localScale = new Vector3(zoom, zoom * correction, 1f);
            rect.sizeDelta = new Vector2(width / zoom - ((RectTransform)rect.parent).rect.width,
                height / rect.localScale.y);
            rect.anchoredPosition = new Vector2(8f * scale, -72f * scale);
        }

        internal static PreparsedRichText WrapPhoneticBlocks(PreparsedRichText source,
            TextGenerator probe, TextGenerationSettings settings)
        {
            if (!probe.Populate(source.ProcessedText, settings) || probe.lineCount < 2) return source;
            var result = source;
            HashSet<int> breaks = null;
            foreach (var span in source.RubySpans)
            {
                int first = result.GetRawIndex(span.StartVisibleIndex);
                int last = result.GetRawIndex(span.EndVisibleIndex - 1);
                if (first <= 0 || last <= first || result.ProcessedText.IndexOf('\n', first, last - first) >= 0) continue;
                var lines = probe.lines;
                for (int row = 1; row < lines.Count; row++)
                {
                    int next = lines[row].startCharIdx;
                    if (next <= first || next > last || first <= lines[row - 1].startCharIdx) continue;
                    breaks ??= new HashSet<int>();
                    breaks.Add(first);
                    result = PreparsedRichText.FromProcessed(result.ProcessedText.Insert(first, "\n"),
                        source.PauseMap, source.RubySpans, breaks);
                    probe.Populate(result.ProcessedText, settings);
                    break;
                }
            }
            return result;
        }

        // MXPhoneticText.ParseText tries the whole line in two-unit decrements.
        // Explicit sizes use the legacy canvas unit and remain the next line's starting size.
        private void LayoutDialogueBody(PreparsedRichText parsed = null)
        {
            if (tContent == null || tContent.font == null || dialogueFit <= 0f) return;

            bool relayout = parsed == null;
            parsed ??= boxSource ?? currentPreparsed;
            if (isFramelessMode)
            {
                LayoutFramelessBody(parsed);
                return;
            }
            float unit = dialogueFit * BodyLocalScale;
            float width = BodyWidthNgui * unit;
            float height = BodyHeightNgui * unit;
            float language = IsJapaneseReferenceFontActive ? .95f : 1f;
            float initial = explicitBoxSize ?? DefaultBodyEm;
            float unshrunkStep = explicitBoxSize.HasValue
                ? OfficialBodyLineStep1080p + (explicitBoxSize.Value - LegacySizeReference)
                : OfficialBodyLineStep1080p * dialogueFit / (1920f / 2960f);
            float minEm = 2f * unit * language;
            bool sized = parsed.ProcessedText.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) >= 0;
            tContent.resizeTextForBestFit = false;
            tContent.verticalOverflow = VerticalWrapMode.Overflow;
            var probe = tContent.cachedTextGeneratorForLayout;
            float emScale;
            for (int reduction = 0; ; reduction += 2)
            {
                float em = Mathf.Max(minEm, initial - reduction * unit * language);
                // Keep rasterized size readable for line-step probes, and scale <size> spans proportionally.
                int targetFontSize = Mathf.RoundToInt(sized ? initial : Mathf.Max(em, Mathf.Min(initial, 12f)));
                // Supersample only the default boxed face. emScale below keeps its authored size,
                // line step and outline width. Explicit sizes and rich size spans stay in native units.
                if (!sized && !explicitBoxSize.HasValue) targetFontSize *= 2;
                tContent.fontSize = Mathf.Max(1, targetFontSize);
                emScale = em / tContent.fontSize;
                // Keep the locked 16:9 step for unshrunk lines (so 3 CN lines fit without shrinking)
                // and never let shrunk line spacing jump above the unshrunk step.
                float step = reduction == 0 ? unshrunkStep : Mathf.Min(unshrunkStep, em + BodySpacingNgui * unit * language);
                var settings = tContent.GetGenerationSettings(new Vector2(width, height) / emScale);
                settings.lineSpacing = 1f;
                var wrapped = WrapPhoneticBlocks(parsed, probe, settings);
                int rows = Mathf.Max(1, probe.lineCount);
                if (rows <= Mathf.FloorToInt(height / step + .01f) || em <= minEm + 0.001f)
                {
                    isBoxBodyShrunk = reduction > 0;
                    currentBoxBodyEm = em;
                    if (wrapped != currentPreparsed)
                    {
                        currentPreparsed = wrapped;
                        if (relayout)
                        {
                            tmpContent = wrapped.ProcessedText;
                            tContent.text = typing ? wrapped.RevealWithHiddenTail(currentPos, revealBuilder) : tmpContent;
                        }
                    }
                    boxLineStep = step;
                    break;
                }
            }

            var targetStep = boxLineStep / emScale;
            var scaleY = CalibrateLineStep(tContent, bodyLineStepGenerator, targetStep, out var calibratedSteps);
            var rect = tContent.rectTransform;
            // Keep the actual wrap width stable through fractional glyph and baseline correction.
            rect.localScale = new Vector3(emScale, emScale * scaleY, 1f);
            rect.sizeDelta = new Vector2(width / emScale - ((RectTransform)rect.parent).rect.width,
                height / rect.localScale.y);
            ApplyDialogueOutline(tContentOutline8, OfficialOutlineDistanceNgui, emScale, emScale * scaleY);
            PositionBoxBody();

            if (MaxBodyLineStepError(calibratedSteps, targetStep) > BodyLineStepTolerance)
            {
                Debug.LogWarning(FormattableString.Invariant(
                    $"Body line step calibration did not converge: target {targetStep:0.0}, closest steps {calibratedSteps.x:0.00}/{calibratedSteps.y:0.00} (size {tContent.fontSize}, font {tContent.font.name})."), this);
            }
        }

        private bool UsesRoundedDialogueFace => activeFont != null && activeFont == RuntimeFontResolver.Default &&
            activeFont != RuntimeFontResolver.ChineseRegular && activeFont != RuntimeFontResolver.Rounded;

        private float DefaultBodyEm => BodySizeNgui * BodyLocalScale * dialogueFit *
            (IsJapaneseReferenceFontActive ? .95f : 1f);

        private void PositionBoxBody()
        {
            // UGUI UpperLeft ink offsets measured at 1080p against 11010/589–590
            // and the rounded CN samples. Keep these separate from the prefab pivot.
            var rect = tContent.rectTransform;
            bool rounded = UsesRoundedDialogueFace;
            float rise = IsJapaneseReferenceFontActive ? .05f : rounded ? .38f : 0f;
            float bodyEm = currentBoxBodyEm > 0f ? currentBoxBodyEm : DefaultBodyEm;
            // Reserve clearance below the divider only for a first-row
            // reading. Use the complete sentence so typing never moves the line.
            if (currentPreparsed.RubySpans.Count > 0 && bodyLineStepGenerator.Populate(currentPreparsed.ProcessedText,
                tContent.GetGenerationSettings(rect.rect.size)))
            {
                var rows = bodyLineStepGenerator.lines;
                var first = currentPreparsed.GetRawIndex(currentPreparsed.RubySpans[0].StartVisibleIndex);
                if (rows.Count == 1 || (rows.Count > 1 && first < rows[1].startCharIdx)) rise -= .24f;
            }
            float center = BodyWidthNgui * BodyLocalScale * .5f - 1184f;
            rect.anchoredPosition = new Vector2(center * dialogueFit - (rounded ? .05f * bodyEm : 0f),
                (321f - 359f) * dialogueFit + rise * bodyEm);
        }

        internal static float CalibrateLineStep(Text text, TextGenerator generator, float targetStep, out Vector2 calibratedSteps)
        {
            var bestSpacing = text.lineSpacing;
            var bestStep = Vector2.zero;
            var bestError = float.PositiveInfinity;
            var lower = 0f;
            var upper = 32f;
            var spacing = 1f;

            const int maxCalibrationIterations = 18;
            for (var iteration = 0; iteration < maxCalibrationIterations; iteration++)
            {
                text.lineSpacing = spacing;
                if (!TryMeasureLineSteps(text, generator, out var steps)) break;

                var error = MaxBodyLineStepError(steps, targetStep);
                if (error < bestError)
                {
                    bestSpacing = spacing;
                    bestStep = steps;
                    bestError = error;
                }

                if (error <= BodyLineStepTolerance) break;

                if (steps.x + steps.y < 2f * targetStep) lower = spacing;
                else upper = spacing;
                spacing = (lower + upper) * 0.5f;
            }

            text.lineSpacing = bestSpacing;
            // UGUI can quantize glyph positions to whole pixels. Return the correction for the caller's rect.
            var meanStep = (bestStep.x + bestStep.y) * 0.5f;
            var scaleY = bestError > BodyLineStepTolerance && meanStep > 0f ? targetStep / meanStep : 1f;
            calibratedSteps = bestStep * scaleY;
            return scaleY;
        }

        private static bool TryMeasureLineSteps(Text text, TextGenerator generator, out Vector2 steps)
        {
            steps = Vector2.zero;
            var settings = text.GetGenerationSettings(text.rectTransform.rect.size);
            // The probe needs three glyphs even if the displayed text is short or too tall for the box.
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            settings.verticalOverflow = VerticalWrapMode.Overflow;
            if (settings.scaleFactor <= 0f || !generator.Populate("H\nH\nH", settings)) return false;

            var vertices = generator.verts;
            var glyphCount = 0;
            var previousY = 0f;
            for (var i = 0; i + 3 < vertices.Count; i += 4)
            {
                var first = vertices[i].position;
                var opposite = vertices[i + 2].position;
                if (first.x == opposite.x || first.y == opposite.y) continue;

                // Identical glyphs have the same distance from the bottom of the quad to the baseline.
                var y = Mathf.Min(first.y, opposite.y) / settings.scaleFactor;
                if (glyphCount > 0) steps[glyphCount - 1] = previousY - y;
                previousY = y;
                if (++glyphCount == 3) return true;
            }

            return false;
        }

        private static float MaxBodyLineStepError(Vector2 steps, float expected)
        {
            return Mathf.Max(Mathf.Abs(steps.x - expected), Mathf.Abs(steps.y - expected));
        }

        private void ValidateLockedBodyLineStep()
        {
            if (tContent == null || tContent.font == null || isFramelessMode) return;

            // Independent live-client reference for unshrunk text; calibrated step when auto-shrunk.
            var expectedStep = isBoxBodyShrunk
                ? boxLineStep
                : (explicitBoxSize.HasValue
                    ? 59.7f + (explicitBoxSize.Value - 44)
                    : 59.7f * dialogueFit / (1920f / 2960f));
            var measured = TryMeasureLineSteps(tContent, bodyLineStepGenerator, out var steps);
            var rect = tContent.rectTransform;
            var scaleY = transform.InverseTransformVector(rect.TransformVector(Vector3.up)).y;
            var actualSteps = steps * scaleY;
            if (!measured || MaxBodyLineStepError(actualSteps, expectedStep) > BodyLineStepTolerance)
            {
                var actual = measured ? FormattableString.Invariant($"{actualSteps.x:0.00}/{actualSteps.y:0.00}") : "unavailable";
                Debug.LogError(FormattableString.Invariant(
                    $"Body line step deviates from locked official value: expected {expectedStep:0.0}, actual {actual} (size {tContent.fontSize}, font {tContent.font.name})."), this);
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
            if (cachedParentCanvasRect == null && !parentCanvasRectSearched)
            {
                parentCanvasRectSearched = true;
                var parentCanvas = GetComponentInParent<Canvas>();
                if (parentCanvas != null)
                {
                    cachedParentCanvasRect = parentCanvas.GetComponent<RectTransform>();
                }
            }

            if (cachedParentCanvasRect != null && cachedParentCanvasRect.rect.width > 1f)
            {
                return cachedParentCanvasRect.rect.width;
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
            var canvasHeight = cachedParentCanvasRect != null && cachedParentCanvasRect.rect.height > 1f
                ? cachedParentCanvasRect.rect.height
                : screenH;
            var safeArea = Screen.safeArea;

            if (!force &&
                screenW == lastLayoutScreenWidth &&
                screenH == lastLayoutScreenHeight &&
                Mathf.Abs(canvasWidth - lastLayoutCanvasWidth) < 0.5f &&
                Mathf.Abs(canvasHeight - lastLayoutCanvasHeight) < 0.5f &&
                safeArea == lastLayoutSafeArea)
            {
                return;
            }

            lastLayoutScreenWidth = screenW;
            lastLayoutScreenHeight = screenH;
            lastLayoutCanvasWidth = canvasWidth;
            lastLayoutCanvasHeight = canvasHeight;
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

            float fit = Mathf.Min(availableWidth / LockedNextArrowContainerWidthNgui, canvasHeight / LockedNextArrowContainerHeightNgui);
            dialogueFit = fit;
            if (dialogueGradientBgImage != null)
                LayoutDialogueGradient(dialogueGradientBgImage.rectTransform, fit);
            var lineWidth = Mathf.Clamp(
                2391f * fit,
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
                // Both label anchors in the prefab share this bottom-centered Script coordinate system.
                float lineBottom = (361f - 2f) * fit;
                textLineRect.anchoredPosition = new Vector2(centerOffsetX, lineBottom - OfficialTextAreaHeight1080p);
                textLineRect.sizeDelta = new Vector2(lineWidth, 4f * fit);
                if (tName != null && tGroup != null)
                {
                    bool jp = IsJapaneseReferenceFontActive;
                    float unit = fit * (jp ? .95f : 1f);
                    float nameScale = SetLabelEm(tName, 86f * unit);
                    ApplyDialogueOutline(tNameOutline8, OfficialOutlineDistanceNgui, nameScale, nameScale);
                    TextTrackingEffect.Apply(tName, unit / nameScale);
                    // MiddleLeft ink sits below the shared baseline in both reference
                    // faces. The rounded name and club need 8 and 5 px at 1080p.
                    bool rounded = UsesRoundedDialogueFace;
                    float nameRise = jp ? .05f : rounded ? .145f : 0f;
                    float groupRise = jp ? .06f : rounded ? .125f : 0f;
                    var nameRect = tName.rectTransform;
                    nameRect.pivot = new Vector2(0, .5f - nameRise * tName.fontSize / Mathf.Max(1, nameRect.rect.height));
                    nameRect.anchoredPosition = new Vector2(lineWidth * .5f - 1190f * fit,
                        (425.9f - 363f) * fit);
                    float groupScale = SetLabelEm(tGroup, 62f * unit * 1.00080013f, nameScale);
                    ApplyDialogueOutline(tGroupOutline8, OfficialOutlineDistanceNgui, groupScale, groupScale);
                    var groupRect = tGroup.rectTransform;
                    groupRect.anchorMin = groupRect.anchorMax = new Vector2(1, nameRect.pivot.y);
                    groupRect.pivot = new Vector2(0, .5f - groupRise * tGroup.fontSize / Mathf.Max(1, groupRect.rect.height));
                    groupRect.anchoredPosition = new Vector2(25, -8) * (fit / nameScale);
                }
            }

            ApplyLockedNextArrowPlacement(rootRect, fit);
            LayoutDialogueBody();

            if (currentPreparsed.RubySpans.Count > 0 && gameObject.activeInHierarchy)
            {
                UpdateRubyOverlays(typing ? currentPos : int.MaxValue);
            }

            ValidateLockedNextArrowPlacement(rootRect, availableWidth, canvasHeight);
            ValidateLockedBodyLineStep();
        }

        private void ApplyDialogueOutline(Outline8Effect outline, float distanceNgui, float canvasScaleX, float canvasScaleY)
        {
            if (outline == null || dialogueFit <= 0f) return;
            float d = distanceNgui * dialogueFit;
            outline.effectDistance = new Vector2(
                d / Mathf.Max(0.05f, Mathf.Abs(canvasScaleX)),
                d / Mathf.Max(0.05f, Mathf.Abs(canvasScaleY)));
        }

        // Legacy Text rasterizes at integer sizes. Preserve the fractional em in the transform.
        internal static float SetLabelEm(Text label, float em, float parentScale = 1f)
        {
            label.fontSize = Mathf.Max(1, Mathf.RoundToInt(em));
            float scale = em / label.fontSize;
            label.rectTransform.localScale = Vector3.one * (scale / parentScale);
            return scale;
        }

        private void ApplyLockedNextArrowPlacement(RectTransform dialogueRect, float fit)
        {
            if (brRectTransform == null || dialogueRect == null || dialogueRect.rect.width <= 1f || fit <= 0f) return;

            var bottomCenter = new Vector2(0.5f, 0f);
            brRectTransform.anchorMin = bottomCenter;
            brRectTransform.anchorMax = bottomCenter;
            brRectTransform.pivot = new Vector2(0.5f, 0.5f);
            brRectTransform.localScale = Vector3.one;
            brRectTransform.sizeDelta = LockedNextArrowSizeNgui * fit;
            brBaseAnchoredPos = LockedNextArrowOffsetNgui * fit;
            brBounceOffsetY = LockedNextArrowBounceNgui * fit;
            brRectTransform.anchoredPosition = brBaseAnchoredPos;
        }

        private void ValidateLockedNextArrowPlacement(RectTransform dialogueRect, float availableWidth, float canvasHeight)
        {
            if (brRectTransform == null || dialogueRect == null || dialogueRect.rect.width <= 1f || availableWidth <= 1f || canvasHeight <= 1f) return;

            // LOCKED: independent 1920×1080 measurements from ui_geometry/NEXT_ARROW.md and UIRoot 2960×1440 Fit.
            // Keep these independent of the placement constants so a change to those constants or Fit rule can fail this check.
            var expectedOffset = new Vector2(813.4054f, 77.8378f);
            var expectedSize = new Vector2(29.1892f, 18.1622f);
            const float expectedBounce = -16.2162f;
            const float positionAndSizeTolerance = 0.5f;
            const float bounceTolerance = 0.1f;

            var container = dialogueRect.rect;
            var expectedFit = Mathf.Min(availableWidth / 2960f, canvasHeight / 1440f);
            var referenceScale = (1920f / 2960f) / Mathf.Max(1e-6f, expectedFit);
            var arrow = brRectTransform.rect;
            var center = (Vector2)dialogueRect.InverseTransformPoint(brRectTransform.TransformPoint(arrow.center));
            var bottomCenter = new Vector2(container.center.x, container.yMin);
            var actualOffset = (center - bottomCenter) * referenceScale;
            var localWidth = dialogueRect.InverseTransformVector(brRectTransform.TransformVector(Vector3.right * arrow.width));
            var localHeight = dialogueRect.InverseTransformVector(brRectTransform.TransformVector(Vector3.up * arrow.height));
            var actualSize = new Vector2(localWidth.magnitude, localHeight.magnitude) * referenceScale;
            var actualBounce = brBounceOffsetY * referenceScale;

            if (Mathf.Abs(actualOffset.x - expectedOffset.x) > positionAndSizeTolerance ||
                Mathf.Abs(actualOffset.y - expectedOffset.y) > positionAndSizeTolerance ||
                Mathf.Abs(actualSize.x - expectedSize.x) > positionAndSizeTolerance ||
                Mathf.Abs(actualSize.y - expectedSize.y) > positionAndSizeTolerance ||
                Mathf.Abs(actualBounce - expectedBounce) > bounceTolerance)
            {
                Debug.LogError(
                    $"NextArrow placement deviates from locked official value: expected offset {expectedOffset:F2}, " +
                    $"size {expectedSize:F2}, bounce {expectedBounce:F2}; actual offset {actualOffset:F2}, " +
                    $"size {actualSize:F2}, bounce {actualBounce:F2} (1920×1080 reference px, Fit={expectedFit:F5}).", this);
            }
        }

        private static void LayoutDialogueGradient(RectTransform rect, float fit)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.right;
            rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = new Vector2(0, GradientCenterNgui * fit);
            rect.sizeDelta = new Vector2(0, GradientHeightNgui * fit);
            rect.localScale = Vector3.one;
        }

        private void EnsureOfficialGradientSprite()
        {
            if (officialGradientSprite != null) return;

            const int gradientHeight = GradientHeightNgui;
            var verticalPixels = new Color[gradientHeight];

            var src = gradient?.Texture;
            if (src != null && src.isReadable && src.width > 1 && src.height > 0)
            {
                var row = src.GetPixels(0, src.height / 2, src.width, 1);
                var solidAtLeft = row[0].a >= row[row.Length - 1].a;
                for (var y = 0; y < gradientHeight; y++)
                {
                    // UIAtlas Common_Gradient is 300×16, borders L=1 R=200.
                    // Map texel centres once, leaving the 99 centre texels stretchable.
                    float x = y + .5f;
                    float u = x < 1f ? x : x >= gradientHeight - GradientTopSlice
                        ? 300f - (gradientHeight - x)
                        : 1f + (x - 1f) * 99f / (gradientHeight - GradientTopSlice - 1f);
                    float fIdx = Mathf.Clamp((solidAtLeft ? u : 300f - u) * row.Length / 300f - .5f, 0, row.Length - 1);
                    var idx0 = Mathf.Clamp(Mathf.FloorToInt(fIdx), 0, row.Length - 1);
                    var idx1 = Mathf.Clamp(idx0 + 1, 0, row.Length - 1);
                    var frac = fIdx - idx0;
                    var alpha = Mathf.Lerp(row[idx0].a, row[idx1].a, frac);
                    verticalPixels[y] = new Color(1f, 1f, 1f, alpha);
                }
            }
            else
            {
                // Keep the text area dark and ease into full transparency at the top.
                for (var y = 0; y < gradientHeight; y++)
                {
                    var t = (float)y / (gradientHeight - 1);
                    var alpha = Mathf.SmoothStep(1f, 0f, t * t);
                    verticalPixels[y] = new Color(1f, 1f, 1f, alpha);
                }
            }

            officialGradientTexture = new Texture2D(1, gradientHeight, TextureFormat.RGBA32, false)
            {
                name = "OfficialTextTopVerticalGradient",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            officialGradientTexture.SetPixels(verticalPixels);
            officialGradientTexture.Apply(false, true);

            officialGradientSprite = Sprite.Create(
                officialGradientTexture,
                new Rect(0f, 0f, 1f, gradientHeight),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect);

            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeTextVisual, "GradientTexture", officialGradientTexture);
            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeTextVisual, "GradientSprite", officialGradientSprite);
        }

        internal void SetGradientDataPath(string root)
        {
            // If the panel has never been active, Awake will pick up the current root.
            gradient?.Load(root, RefreshGradient);
        }

        private void RefreshGradient()
        {
            // Keep the frameless flag and layout intact while replacing the registered pair.
            officialGradientSprite = null;
            if (dialogueGradientBgImage == null) return;
            EnsureOfficialGradientSprite();
            dialogueGradientBgImage.sprite = officialGradientSprite;
        }

        private void OnEnable()
        {
            ApplyOfficialLayoutForViewport(false);
        }

        private void OnDisable()
        {
            FinishTypingIfActive();
            HideAllRubyOverlays();
        }

        internal void FinishTypingIfActive()
        {
            if (typing) PlayAllText();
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
                if (textLineImage != null)
                {
                    textLineImage.color = OfficialTextLineColor;
                }
            }

            if (tContent != null)
            {
                if (tContentOutline8 == null)
                {
                    DisableLegacyOutlines(tContent.gameObject);
                    tContentOutline8 = EnsureOutline8(tContent.gameObject, OfficialStrokeColor, OfficialOutlineDistanceNgui * dialogueFit);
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

            tContent.alignment = TextAnchor.UpperLeft;
            if (frameless)
            {
                LayoutDialogueBody();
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
                if (modeChanged)
                {
                    LayoutDialogueBody();
                    ValidateLockedBodyLineStep();
                }

                if (tContentOutline8 != null)
                {
                    tContentOutline8.effectColor = OfficialStrokeColor;
                    ApplyDialogueOutline(tContentOutline8, OfficialOutlineDistanceNgui,
                        tContent.rectTransform.localScale.x, tContent.rectTransform.localScale.y);
                    tContentOutline8.useGraphicAlpha = true;
                }

                if (tContentShadow != null)
                {
                    tContentShadow.enabled = false;
                }
            }

            if (modeChanged && rawContent != null)
            {
                RefreshDisplayedText();
                if (!typing && br != null && gameObject.activeSelf)
                {
                    ResetBrBounce();
                    br.SetActive(!frameless);
                }
            }
        }

        private void Start()
        {
            RefreshFontOptions();
            SetupAutoSecondsSlider();
            SetupResetTextDefaultsButton();
            ApplyOfficialLayoutForViewport(true);
        }

        private void RefreshFontOptions()
        {
            if (dDropdown == null) return;
            // Keep the scene's placeholder at index zero across repeated reloads.
            var options = dDropdown.options;
            if (options.Count > 1) options.RemoveRange(1, options.Count - 1);
            dDropdown.SetValueWithoutNotify(0);
            dDropdown.AddOptions(RuntimeFontResolver.CustomNames
                .Concat(Font.GetOSInstalledFontNames() ?? Array.Empty<string>()).ToList());

            if (PlayerPrefs.HasKey(FontNamePrefKey))
            {
                var savedFontName = PlayerPrefs.GetString(FontNamePrefKey, string.Empty);
                if (!string.IsNullOrEmpty(savedFontName))
                {
                    isRestoring = true;
                    try
                    {
                        var matchedIndex = FindDropdownOptionIndex(dDropdown, savedFontName);
                        if (matchedIndex > 0)
                        {
                            dDropdown.SetValueWithoutNotify(matchedIndex);
                            var targetFontName = dDropdown.options[matchedIndex].text;
                            var savedFont = GetNamedFont(targetFontName);
                            if (savedFont != null)
                            {
                                userSelectedFont = savedFont;
                                SetPreferredFont();
                            }
                        }
                    }
                    finally
                    {
                        isRestoring = false;
                    }
                }
            }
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
            userAutoSeconds = AutoSeconds;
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

            var defaultFontButton = defaultFontTransform.GetComponent<Button>();
            if (defaultFontButton != null)
            {
                defaultFontButton.navigation = new Navigation { mode = Navigation.Mode.None };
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
            resetTextDefaultsButton.navigation = new Navigation { mode = Navigation.Mode.None };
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
            userTypingInterval = DefaultTypingInterval;
            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(4f);
            }

            if (tSlider != null)
            {
                tSlider.text = $"{typingInterval:F2} s";
            }

            AutoSeconds = DefaultAutoSeconds;
            userAutoSeconds = DefaultAutoSeconds;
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

            if (cachedSoundFactory == null)
            {
                cachedSoundFactory = FindObjectOfType<SoundFactory>(true);
            }
            cachedSoundFactory?.PlayUiClickSfx();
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
            gradient?.Retry();
            ApplyOfficialLayoutForViewport(false);
            UpdateBrBounce();

            if (!typing) return;

            var visibleLength = currentPreparsed.VisibleLength;
            if (typingInterval <= 0f && !currentPreparsed.HasPauseAtOrAfter(currentPos))
            {
                PlayAllText();
                return;
            }

            timer += VideoExportController.ScenarioRenderDelta;
            var prevPos = currentPos;
            var revealedAny = false;
            while (typing)
            {
                var requiredDelay = nextCharDelay;
                if (requiredDelay > 0f && timer < requiredDelay)
                {
                    break;
                }

                if (currentPos >= visibleLength)
                {
                    PlayAllText();
                    return;
                }

                if (requiredDelay > 0f)
                {
                    timer -= requiredDelay;
                }

                var revealedChar = currentPreparsed.GetVisibleChar(currentPos);
                currentPos++;
                revealedAny = true;

                nextCharDelay = GetDelayAfterCharacter(revealedChar);
            }

            if (revealedAny && typing)
            {
                tContent.text = currentPreparsed.RevealWithHiddenTail(currentPos, revealBuilder);
                if (currentPreparsed.HasRubyEndInRange(prevPos, currentPos))
                {
                    UpdateRubyOverlays(currentPos);
                }
            }
        }

        private float GetDelayAfterCharacter(char revealedChar)
        {
            var inlinePause = currentPreparsed.GetInlinePauseAt(currentPos);
            if (currentPos >= currentPreparsed.VisibleLength) return inlinePause;

            if (revealedChar == '\n' && !isFramelessMode && currentPreparsed.IsBoxedLayoutBreak(currentPos - 1))
                return inlinePause;

            return typingInterval + (revealedChar == '\n' ? NewlineExtraDelay : 0f) + inlinePause;
        }

        private void UpdateBrBounce()
        {
            if (brRectTransform == null || !br.activeInHierarchy) return;

            brBounceElapsed += VideoExportController.ScenarioRenderDelta;
            var u = Mathf.PingPong(brBounceElapsed / LockedNextArrowHalfPeriod, 1f);
            var eased = u * u; // LOCKED: NextArrow/TweenPosition.animationCurve, see ui_geometry/NEXT_ARROW.md.
            brRectTransform.anchoredPosition = new Vector2(
                brBaseAnchoredPos.x,
                brBaseAnchoredPos.y + brBounceOffsetY * eased);
        }

        private void ResetBrBounce()
        {
            brBounceElapsed = 0f;
            if (brRectTransform != null)
            {
                brRectTransform.anchoredPosition = brBaseAnchoredPos;
            }
        }

        public void SetFont(Font f) => SetFont(f, false);

        private void SetFont(Font f, bool japanese)
        {
            if (f == null) return;

            japanese |= f == RuntimeFontResolver.JapaneseRegular;
            if (japanese)
            {
                if (!IsJapaneseReferenceFontActive) fontBeforeJapaneseReference = activeFont;
            }
            else
            {
                fontBeforeJapaneseReference = null;
            }
            IsJapaneseReferenceFontActive = japanese;
            activeFont = f;

            var boldFace = ActiveJapaneseBoldFace;
            if (tName != null)
            {
                ApplyFont(tName, boldFace != null ? boldFace : f, boldFace != null ? FontStyle.Normal : FontStyle.Bold);
            }
            if (tGroup != null)
            {
                ApplyFont(tGroup, boldFace != null ? boldFace : f, boldFace != null ? FontStyle.Normal : FontStyle.Bold);
            }
            if (tContent != null)
            {
                if (rawContent == null || !gameObject.activeSelf)
                {
                    ApplyFont(tContent, f, FontStyle.Normal);
                }
                else
                {
                    RefreshDisplayedText();
                }
                LayoutDialogueBody();
                ValidateLockedBodyLineStep();
            }
            for (var i = 0; i < rubyPool.Count; i++)
            {
                ApplyFont(rubyPool[i], f, FontStyle.Normal);
            }
            ApplyFont(s1, f, FontStyle.Normal);
            ApplyFont(s21, f, FontStyle.Normal);
            ApplyFont(s22, f, FontStyle.Normal);
            ApplyFont(s31, f, FontStyle.Normal);
            ApplyFont(s32, f, FontStyle.Normal);
            ApplyFont(s33, f, FontStyle.Normal);

            EnsureStoryUiReferences();

            if (cachedSelectButton != null)
            {
                cachedSelectButton.SetFont(f);
            }

            if (cachedBanner != null)
            {
                ApplyFont(cachedBanner.t1, f, FontStyle.Bold);
                ApplyFont(cachedBanner.t21, f, FontStyle.Bold);
                ApplyFont(cachedBanner.t22, f, FontStyle.Bold);
            }

            if (cachedLabel != null && cachedLabel.labelText != null)
            {
                cachedLabel.SetScenarioFont(boldFace != null ? boldFace : f, boldFace != null);
            }

            ApplyOfficialLayoutForViewport(true);
            cachedEnd?.SetScenarioFont(f);

            OnFontChanged?.Invoke(f);
        }

        internal bool IsJapaneseReferenceFontActive { get; private set; }

        internal void RestoreFontAfterJapaneseReference()
        {
            if (!IsJapaneseReferenceFontActive) return;

            var previous = fontBeforeJapaneseReference;
            SetFont(previous != null ? previous : UiFont);
        }

        internal void ResetScriptLanguage()
        {
            if (IsJapaneseReferenceFontActive || activeFont != UiFont)
            {
                SetFont(UiFont);
            }
        }

        private void SetScriptLanguage(string language)
        {
            if (language != "zh" && language != "ja")
            {
                debugConsole?.PrintLog($"<color=yellow>Unknown text language: {language}</color>");
                return;
            }

            IsSettingScriptLanguage = true;
            try
            {
                if (language == "zh")
                {
                    RestoreFontAfterJapaneseReference();
                }
                else
                {
                    var font = GetJapaneseReferenceFont();
                    if (font != null)
                    {
                        SetFont(font, true);
                    }
                    else
                    {
                        debugConsole?.PrintLog("<color=yellow>Japanese font unavailable. The current font will be used.</color>");
                    }
                }
            }
            finally
            {
                IsSettingScriptLanguage = false;
            }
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

        internal void ReloadFonts()
        {
            var japanese = IsJapaneseReferenceFontActive;
            // A real bold face uses Normal in UGUI. Preserve its logical weight before unloading it.
            foreach (var label in FindObjectsOfType<Text>(true))
                label.fontStyle = GetSemanticFontStyle(label);
            userSelectedFont = null;
            fontBeforeJapaneseReference = null;
            RuntimeFontResolver.Reload();
            defaultFont = ApplyChineseReferenceToScene();
            SetPreferredFont();
            RefreshFontOptions();
            if (japanese) SetScriptLanguage("ja");
        }

        public void SetDefaultFont()
        {
            userSelectedFont = null;
            PlayerPrefs.DeleteKey(FontNamePrefKey);
            PlayerPrefs.Save();

            SetPreferredFont();
            if (debugConsole != null)
            {
                debugConsole.PrintLog("Set default font");
            }
        }

        private void SetPreferredFont()
        {
            var font = UiFont;
            if (font == null) return;
            SetFont(font);
            OnUiFontChanged?.Invoke(font);
        }

        private Font GetJapaneseReferenceFont() =>
            RuntimeFontResolver.JapaneseRegular ?? RuntimeFontResolver.Rounded;

        internal static Font ApplyChineseReferenceToScene()
        {
            var font = RuntimeFontResolver.Default;
            if (font == null) return null;
            // Replace the legacy, scene-serialized faces at runtime, including inactive labels.
            foreach (var label in FindObjectsOfType<Text>(true))
            {
                ApplyFont(label, font);
            }
            return font;
        }

        private Font GetNamedFont(string fontName, bool allowStem = false)
        {
            if (string.IsNullOrWhiteSpace(fontName))
            {
                return null;
            }

            var trimmed = fontName.Trim();
            var external = RuntimeFontResolver.CustomFont(trimmed, allowStem);
            if (external != null) return external;
            if (allowStem)
            {
                if (trimmed.Equals("default", StringComparison.OrdinalIgnoreCase)) return UiFont;
                var reference = RuntimeFontResolver.ReferenceByName(trimmed);
                if (reference != null) return reference;
            }
            if (osFontCache.TryGetValue(trimmed, out var cached) && cached != null)
            {
                RuntimeAssetRegistry.Shared.TouchKey(ScopeTextFont, trimmed);
                return cached;
            }

            var created = Font.CreateDynamicFontFromOSFont(trimmed, 20);
            if (created != null)
            {
                osFontCache[trimmed] = created;
                RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeTextFont, trimmed, created);
            }

            return created;
        }

        public void ChangeFont()
        {
            if (dDropdown == null || dDropdown.options == null || dDropdown.value < 0 || dDropdown.value >= dDropdown.options.Count)
            {
                return;
            }

            if (dDropdown.value == 0)
            {
                if (!isRestoring) SetDefaultFont();
                return;
            }

            var fontName = dDropdown.options[dDropdown.value].text;
            var f = GetNamedFont(fontName);
            if (f == null) return;

            if (isRestoring)
            {
                SetFont(f);
            }
            else
            {
                userSelectedFont = f;
                SetPreferredFont();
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
            userTypingInterval = value;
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
            => SetText(sName, sGroup, sContent, addToLog: true);

        internal void SetText(string sName, string sGroup, string sContent, bool addToLog)
        {
            FinishTypingIfActive();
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
            rawContent = sContent ?? string.Empty;

            var targetFont = activeFont != null ? activeFont : (tContent != null ? tContent.font : null);
            var substitutedRaw = StringExt.SubstitutePlaceholders(rawContent);
            var dashedRaw = NormalizeConnectedDashes(substitutedRaw, targetFont);

            string logCleanContent;
            if (isFramelessMode && hasCurrentSpeaker)
            {
                logCleanContent = StringExt.PreprocessScenarioText(dashedRaw, out _, out _, skipPlaceholderSubstitution: true);
                var framelessRaw = FormatFramelessDialogueLines(dashedRaw);
                currentPreparsed = PreparsedRichText.Parse(framelessRaw, skipPlaceholderSubstitution: true);
            }
            else
            {
                currentPreparsed = PreparsedRichText.Parse(dashedRaw, skipPlaceholderSubstitution: true);
                logCleanContent = currentPreparsed.ProcessedText;
            }

            if (string.IsNullOrEmpty(currentPreparsed.ProcessedText))
            {
                currentPreparsed = PreparsedRichText.FromProcessed(" ", currentPreparsed.PauseMap, currentPreparsed.RubySpans);
            }

            currentPreparsed = ApplyDialogueContentFont(currentPreparsed);
            tmpContent = currentPreparsed.ProcessedText;
            var visibleLen = currentPreparsed.VisibleLength;
            typing = true;
            if (br != null)
            {
                br.SetActive(false);
                ResetBrBounce();
            }

            if (addToLog) OnDialogueDisplayed?.Invoke(resolvedName, resolvedGroup, logCleanContent);

            if (visibleLen <= 0 || (typingInterval <= 0f && !currentPreparsed.HasPauseAtOrAfter(0)))
            {
                PlayAllText();
                return;
            }

            var initialPause = currentPreparsed.GetInlinePauseAt(0);
            if (initialPause <= 0f)
            {
                // Official TypeWriterEffect parity: reveal the first character immediately on frame 0.
                currentPos = 1;
                if (currentPos >= visibleLen && currentPreparsed.GetInlinePauseAt(currentPos) <= 0f)
                {
                    PlayAllText();
                    return;
                }

                tContent.text = currentPreparsed.RevealWithHiddenTail(currentPos, revealBuilder);
                if (currentPreparsed.HasRubyEndInRange(0, currentPos))
                {
                    UpdateRubyOverlays(currentPos);
                }

                nextCharDelay = GetDelayAfterCharacter(currentPreparsed.GetVisibleChar(0));
            }
            else
            {
                currentPos = 0;
                nextCharDelay = initialPause;
                tContent.text = currentPreparsed.RevealWithHiddenTail(0, revealBuilder);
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

        private PreparsedRichText BuildDisplayPreparsed(string raw, bool frameless, bool hasSpeaker)
        {
            var substituted = StringExt.SubstitutePlaceholders(raw ?? string.Empty);
            var targetFont = activeFont != null ? activeFont : (tContent != null ? tContent.font : null);
            var dashed = NormalizeConnectedDashes(substituted, targetFont);
            var formatted = frameless && hasSpeaker ? FormatFramelessDialogueLines(dashed) : dashed;
            var parsed = PreparsedRichText.Parse(formatted, skipPlaceholderSubstitution: true);
            if (string.IsNullOrEmpty(parsed.ProcessedText))
            {
                parsed = PreparsedRichText.FromProcessed(" ", parsed.PauseMap, parsed.RubySpans);
            }

            return parsed;
        }

        private PreparsedRichText ApplyDialogueContentFont(PreparsedRichText parsed)
        {
            var rendered = ApplyFontForContent(tContent, activeFont, parsed);
            boxSource = !isFramelessMode && rendered.RubySpans.Count > 0 ? rendered : null;
            currentPreparsed = rendered;
            LayoutDialogueBody(rendered);
            ValidateLockedBodyLineStep();
            return currentPreparsed;
        }

        private void RefreshDisplayedText()
        {
            currentPreparsed = ApplyDialogueContentFont(BuildDisplayPreparsed(rawContent, isFramelessMode, hasCurrentSpeaker));
            tmpContent = currentPreparsed.ProcessedText;
            if (!typing)
            {
                tContent.text = tmpContent;
                UpdateRubyOverlays(int.MaxValue);
            }
            else if (currentPos >= currentPreparsed.VisibleLength)
            {
                PlayAllText();
            }
            else
            {
                tContent.text = currentPreparsed.RevealWithHiddenTail(currentPos, revealBuilder);
                UpdateRubyOverlays(currentPos);
            }
        }

        private static string FormatFramelessDialogueLines(string rawContent)
        {
            if (string.IsNullOrEmpty(rawContent))
            {
                return rawContent;
            }

            var normalized = rawContent.Replace("\r\n", "\n").Replace("<br>", "\n").Replace("#n", "\n");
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

                    if (visibleIdx < line.Length &&
                        line[visibleIdx] == '<' &&
                        StringExt.IsSupportedRichTextTag(line, visibleIdx, out var closeIdx))
                    {
                        visibleIdx = closeIdx + 1;
                        continue;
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

        private void SetTextSize(string size, bool hasExtraArguments)
        {
            if (string.IsNullOrWhiteSpace(size))
            {
                return;
            }

            // Layout can reuse the same wrapped text. Keep its revealed
            // prefix and the in-flight typewriter delay on valid resizes.
            var trimmed = size.Trim().ToLowerInvariant();
            var targetSize = explicitBoxSize;
            bool valid = !hasExtraArguments;
            switch (trimmed)
            {
                case "big":
                    targetSize = 60;
                    break;
                case "small":
                    targetSize = 32;
                    break;
                case "medium":
                    targetSize = null;
                    break;
                default:
                    if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericSize) && numericSize > 0)
                    {
                        targetSize = Mathf.Clamp(numericSize, 12, 160);
                    }
                    else valid = false;
                    break;
            }

            explicitBoxSize = targetSize;
            if (tContent != null)
            {
                // Preserve the legacy handling of bad values and extra tokens.
                if (!valid) tContent.text = string.Empty;
                LayoutDialogueBody();
                if (!isFramelessMode && currentPreparsed.RubySpans.Count > 0)
                    UpdateRubyOverlays(typing ? currentPos : int.MaxValue);
                ValidateLockedBodyLineStep();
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
                ApplyFont(txt, activeFont != null ? activeFont : tContent.font, FontStyle.Normal);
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
            var rubySpans = currentPreparsed.RubySpans;
            if (rubySpans == null || rubySpans.Count == 0 || tContent == null)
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

            // A later reading can repack the dynamic font atlas before the
            // first canvas draw. Never cache pre-repack UVs in the draw generator.
            var gen = tContent.cachedTextGeneratorForLayout;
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
            // The generator reports raster pixels. Children inherit the canvas
            // and label transforms, so all positions below use local units.
            var effectiveBodySize = tContent.fontSize;
            var lines = gen.lines;
            var lineCount = gen.lineCount;

            var activeIdx = 0;
            for (var i = 0; i < rubySpans.Count; i++)
            {
                var span = rubySpans[i];
                if (revealedVisibleCount < span.EndVisibleIndex)
                {
                    continue;
                }

                // Prefix indices in RevealWithHiddenTail(revealedVisibleCount) match ProcessedText indices identically
                // for every visible character strictly before revealedVisibleCount.
                var startRaw = currentPreparsed.GetRawIndex(span.StartVisibleIndex);
                var endRaw = currentPreparsed.GetRawIndex(span.EndVisibleIndex - 1);
                if (startRaw < 0 || endRaw < 0 || startRaw >= charCount || endRaw >= charCount)
                {
                    continue;
                }

                var startInfo = chars[startRaw];
                var endInfo = chars[endRaw];
                var leftX = startInfo.cursorPos.x / ppu;
                var rightX = (endInfo.cursorPos.x + endInfo.charWidth) / ppu;
                // If the span wraps across lines, anchor over the start line's first character.
                var rowSize = effectiveBodySize * ppu;
                var centerX = Mathf.Abs(startInfo.cursorPos.y - endInfo.cursorPos.y) > rowSize * 0.5f
                    ? (startInfo.cursorPos.x + startInfo.charWidth * 0.5f) / ppu
                    : (leftX + rightX) * 0.5f;

                int row = 0;
                var topY = startInfo.cursorPos.y / ppu;
                if (lines != null && lineCount > 0)
                {
                    for (var li = lineCount - 1; li >= 0; li--)
                    {
                        if (startRaw >= lines[li].startCharIdx)
                        {
                            row = li;
                            topY = lines[li].topY / ppu;
                            break;
                        }
                    }
                }

                var rubyText = GetOrCreateRubyText(activeIdx++);
                rubyText.text = span.RubyText;
                ApplyFont(rubyText, activeFont != null ? activeFont : tContent.font, FontStyle.Normal);
                if (isFramelessMode)
                {
                    rubyText.horizontalOverflow = HorizontalWrapMode.Overflow;
                    rubyText.lineSpacing = 1f;
                    rubyText.rectTransform.sizeDelta = new Vector2(240f, 36f);
                    rubyText.rectTransform.localScale = Vector3.one;
                    rubyText.fontSize = Mathf.Max(1, Mathf.RoundToInt(effectiveBodySize * .42f));
                }
                else
                {
                    float unit = dialogueFit * BodyLocalScale * (IsJapaneseReferenceFontActive ? .95f : 1f);
                    int em = Mathf.RoundToInt(currentBoxBodyEm / unit);
                    int original = explicitBoxSize.HasValue ? Mathf.RoundToInt(explicitBoxSize.Value / unit) : (int)BodySizeNgui;
                    // Later rows must fit between two locked baselines, including
                    // the existing ink clearance used by ResolveRubyY.
                    float available = row == 0 ? float.PositiveInfinity :
                        (boxLineStep - currentBoxBodyEm) / unit - Mathf.Max(4f, effectiveBodySize * .075f) *
                        tContent.rectTransform.localScale.x / unit;
                    FitPhoneticLabel(rubyText, em, original, unit / tContent.rectTransform.localScale.x,
                        Mathf.Max(startInfo.charWidth / ppu, rightX - leftX), IsJapaneseReferenceFontActive ? .95f : 1f,
                        available);
                }
                rubyText.color = tContent.color;

                var outline8 = rubyText.GetComponent<Outline8Effect>();
                if (outline8 != null)
                {
                    if (isFramelessMode)
                    {
                        outline8.effectColor = new Color(0f, 0f, 0f, 0.92f);
                        outline8.effectDistance = new Vector2(1.2f, 1.2f);
                    }
                    else
                    {
                        float rubyCanvasScaleX = dialogueFit * BodyLocalScale * (IsJapaneseReferenceFontActive ? .95f : 1f);
                        float bodyScaleRatioY = tContent.rectTransform.localScale.y / Mathf.Max(0.05f, tContent.rectTransform.localScale.x);
                        outline8.effectColor = OfficialStrokeColor;
                        ApplyDialogueOutline(outline8, OfficialRubyOutlineDistanceNgui,
                            rubyCanvasScaleX, rubyCanvasScaleX * bodyScaleRatioY);
                    }
                }

                var rubyY = ResolveRubyY(rubyText, tContent, gen, startInfo, endInfo, effectiveBodySize, topY + 1f);
                rubyText.rectTransform.localPosition = new Vector3(centerX, rubyY, 0f);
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
            if (string.IsNullOrWhiteSpace(textCommand))
            {
                return;
            }

            var l = textCommand.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2)
            {
                return;
            }

            var subCmd = l[1].ToLowerInvariant();
            switch (subCmd)
            {
                case "lang":
                    if (l.Length >= 3) SetScriptLanguage(l[2].ToLowerInvariant());
                    break;

                case "size":
                    if (l.Length >= 3)
                    {
                        SetTextSize(l[2], l.Length > 3);
                    }
                    break;

                case "bgalpha":
                    float duration = 0;
                    if ((l.Length == 3 || l.Length == 4) &&
                        float.TryParse(l[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= 1 &&
                        (l.Length == 3 || float.TryParse(l[3], NumberStyles.Float, CultureInfo.InvariantCulture, out duration) &&
                            duration >= 0 && !float.IsInfinity(duration)))
                        SetBackgroundOpacity(value, duration);
                    break;
                case "interval":
                    if (l.Length >= 3 &&
                        float.TryParse(l[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedInterval) &&
                        !float.IsNaN(parsedInterval) && !float.IsInfinity(parsedInterval))
                    {
                        typingInterval = Mathf.Max(0f, parsedInterval);
                        if (sSlider != null)
                        {
                            sSlider.SetValueWithoutNotify(Mathf.Clamp(typingInterval * 100f, sSlider.minValue, sSlider.maxValue));
                        }
                        if (tSlider != null)
                        {
                            tSlider.text = $"{typingInterval:F2} s";
                        }
                        debugConsole?.PrintLog($"Set typing interval to {typingInterval.ToString(CultureInfo.InvariantCulture)} s");
                    }
                    break;

                case "font":
                    var fontName = ExtractCommandRemainderAfterSecondToken(textCommand);
                    if (!string.IsNullOrWhiteSpace(fontName))
                    {
                        var japanese = string.Equals(fontName, JapaneseReferenceFontCommand, StringComparison.OrdinalIgnoreCase);
                        var f = japanese ? GetJapaneseReferenceFont() : GetNamedFont(fontName, true);
                        if (f != null)
                        {
                            SetFont(f, japanese);
                            debugConsole?.PrintLog($"Font(Command) changed to <color=lime>{f.name}</color>");
                        }
                    }
                    break;

                case "hide":
                    gameObject.SetActive(false);
                    break;
            }
        }

        internal static string ExtractCommandRemainderAfterSecondToken(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return string.Empty;
            }

            var i = 0;
            var len = command.Length;
            // Skip leading whitespace + first token ("text")
            while (i < len && char.IsWhiteSpace(command[i])) i++;
            while (i < len && !char.IsWhiteSpace(command[i])) i++;
            // Skip whitespace + second token ("font")
            while (i < len && char.IsWhiteSpace(command[i])) i++;
            while (i < len && !char.IsWhiteSpace(command[i])) i++;
            // Skip whitespace before argument
            while (i < len && char.IsWhiteSpace(command[i])) i++;
            if (i >= len)
            {
                return string.Empty;
            }

            var remainder = command.Substring(i).Trim();
            if (remainder.Length >= 2 &&
                ((remainder[0] == '"' && remainder[remainder.Length - 1] == '"') ||
                 (remainder[0] == '\'' && remainder[remainder.Length - 1] == '\'')))
            {
                remainder = remainder.Substring(1, remainder.Length - 2).Trim();
            }

            return remainder;
        }
    }
}

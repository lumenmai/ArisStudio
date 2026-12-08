using System;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UI.Image;

namespace ArisStudio
{
    public class DialogueLog : MonoBehaviour
    {
        public const int MaxEntries = 200;

        public enum EntryType
        {
            Character,
            Narrator,
            Choice
        }

        private struct LogEntry
        {
            public EntryType Type;
            public string SpeakerId;
            public string SpeakerName;
            public string SpeakerGroup;
            public string Content;
            public AudioClip VoiceClip;
        }

        private sealed class VoiceReplayButtonBinding
        {
            public GameObject CardRoot;
            public AudioClip Clip;
            public Button Button;
            public UiImage Background;
            public Text Label;
            public bool IsDarkTheme;
        }

        private static readonly Color BackdropColor = new Color(14f / 255f, 22f / 255f, 34f / 255f, 0.78f);
        private static readonly Color ModalBorderColor = new Color(198f / 255f, 211f / 255f, 225f / 255f, 1f);
        private static readonly Color ModalBodyColor = new Color(245f / 255f, 247f / 255f, 250f / 255f, 1f);
        private static readonly Color HeaderColor = new Color(250f / 255f, 251f / 255f, 253f / 255f, 1f);
        private static readonly Color HeaderBottomBorderColor = new Color(216f / 255f, 225f / 255f, 236f / 255f, 1f);
        private static readonly Color HeaderTitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f);
        private static readonly Color HeaderAccentColor = new Color(255f / 255f, 238f / 255f, 0f / 255f, 1f);
        private static readonly Color CloseButtonColor = new Color(230f / 255f, 237f / 255f, 245f / 255f, 1f);
        private static readonly Color CloseButtonHighlightColor = new Color(212f / 255f, 225f / 255f, 240f / 255f, 1f);
        private static readonly Color CloseButtonPressedColor = new Color(192f / 255f, 210f / 255f, 230f / 255f, 1f);
        private static readonly Color ListWellBorderColor = new Color(210f / 255f, 220f / 255f, 232f / 255f, 1f);
        private static readonly Color ListWellBgColor = new Color(232f / 255f, 237f / 255f, 243f / 255f, 1f);
        private static readonly Color ScrollbarTrackColor = new Color(212f / 255f, 222f / 255f, 233f / 255f, 1f);
        private static readonly Color ScrollbarHandleColor = new Color(131f / 255f, 154f / 255f, 181f / 255f, 1f);
        private static readonly Color ScrollbarHandleHighlightColor = new Color(91f / 255f, 120f / 255f, 155f / 255f, 1f);
        private static readonly Color ScrollbarHandlePressedColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f);

        private static readonly Color VoiceBtnLightBgColor = new Color(229f / 255f, 240f / 255f, 251f / 255f, 1f);
        private static readonly Color VoiceBtnLightTextColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f);
        private static readonly Color VoiceBtnDarkBgColor = new Color(86f / 255f, 125f / 255f, 166f / 255f, 1f);
        private static readonly Color VoiceBtnActiveBgColor = new Color(42f / 255f, 139f / 255f, 242f / 255f, 1f);

        private static readonly Color StudentBubbleBgColor = Color.white;
        private static readonly Color StudentBubbleShadowColor = new Color(44f / 255f, 63f / 255f, 74f / 255f, 0.22f);
        private static readonly Color PortraitBackingColor = new Color(212f / 255f, 236f / 255f, 252f / 255f, 1f);
        private static readonly Color PortraitShadowColor = new Color(44f / 255f, 63f / 255f, 74f / 255f, 0.20f);
        private static readonly Color MonogramBackingColor = new Color(74f / 255f, 116f / 255f, 158f / 255f, 1f);
        private static readonly Color SpeakerNameColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f);
        private static readonly Color SpeakerGroupColor = new Color(59f / 255f, 130f / 255f, 196f / 255f, 1f);
        private static readonly Color HeaderDividerColor = new Color(44f / 255f, 69f / 255f, 101f / 255f, 0.12f);
        private static readonly Color StudentBodyTextColor = new Color(55f / 255f, 55f / 255f, 55f / 255f, 1f);

        private static readonly Color ChoiceCardBgColor = new Color(51f / 255f, 75f / 255f, 101f / 255f, 1f);
        private static readonly Color ChoiceHeaderStripColor = new Color(66f / 255f, 100f / 255f, 135f / 255f, 1f);
        private static readonly Color ChoiceLabelColor = new Color(124f / 255f, 208f / 255f, 255f / 255f, 1f);
        private static readonly Color ChoiceTextColor = new Color(254f / 255f, 254f / 255f, 254f / 255f, 1f);
        private static readonly Color ChoiceShadowColor = new Color(24f / 255f, 38f / 255f, 54f / 255f, 0.28f);
        private static readonly Color ChoiceRightAccentColor = new Color(124f / 255f, 208f / 255f, 255f / 255f, 0.72f);

        private static readonly Color NarratorBgColor = new Color(227f / 255f, 235f / 255f, 243f / 255f, 1f);
        private static readonly Color NarratorAccentColor = new Color(91f / 255f, 137f / 255f, 184f / 255f, 1f);
        private static readonly Color NarratorTextColor = new Color(43f / 255f, 61f / 255f, 82f / 255f, 1f);
        private static readonly Color NarratorShadowColor = new Color(44f / 255f, 63f / 255f, 74f / 255f, 0.12f);

        private static readonly Color EmptyHintColor = new Color(110f / 255f, 129f / 255f, 150f / 255f, 1f);

        private static readonly string[] AvatarSuffixes = { "_spr", "_home", "_00" };
        private static readonly string[] SecondaryAvatarSuffixes = { "_noweapon", "_weapon" };

        private const float ModalWidth = 1560f;
        private const float ModalHeight = 920f;
        private const float ModalScreenMarginX = 80f;
        private const float ModalScreenMarginY = 64f;
        private const float MinModalWidth = 640f;
        private const float MinModalHeight = 420f;
        private const float ModalBorderThickness = 2f;
        private const float HeaderHeight = 82f;
        private const float HeaderAccentWidth = 132f;
        private const float HeaderAccentHeight = 5f;
        private const float PortraitFrameSize = 86f;
        private const float PortraitBorderThickness = 2f;
        private const float ScrollbarWidth = 14f;
        private const float ScrollbarRightMargin = 10f;
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";

        private readonly List<LogEntry> entries = new List<LogEntry>();
        private readonly List<GameObject> cardObjects = new List<GameObject>();
        private readonly List<Text> cardTexts = new List<Text>();
        private readonly List<VoiceReplayButtonBinding> voiceReplayButtons = new List<VoiceReplayButtonBinding>();

        private readonly Dictionary<string, string> avatarFileIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Sprite> avatarSpriteCache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Texture2D> loadedAvatarTextures = new List<Texture2D>();
        private readonly List<Sprite> loadedAvatarSprites = new List<Sprite>();

        private GameObject overlayRoot;
        private RectTransform overlayRect;
        private RectTransform modalPanelRect;
        private ScrollRect scrollRect;
        private RectTransform contentRect;
        private Text headerTitleText;
        private Text closeButtonText;
        private Text emptyHintText;

        private Font currentFont;
        private Action onOpened;
        private Func<string> localDataPathProvider;
        private Func<string, string> characterAssetResolver;
        private Action playUiClickSfx;
        private SoundFactory soundFactory;
        private bool voiceEventSubscribed;
        private int lastBoundVoiceBeatToken;
        private int pendingAsyncVoiceEntryIndex = -1;
        private AudioClip lastRenderedReplayClip;
        private Vector2 lastOverlaySize;
        private string indexedLocalDataPath;
        private bool hasIndexedAvatarFolder;
        private bool initialized;
        private int syncedCount;
        private bool needsFullRebuild;

        private Sprite roundedRectSprite;
        private Texture2D roundedRectTexture;
        private Sprite topRoundedRectSprite;
        private Texture2D topRoundedRectTexture;
        private Sprite portraitRoundedSprite;
        private Texture2D portraitRoundedTexture;
        private Sprite pillSprite;
        private Texture2D pillTexture;
        private Sprite leftPointerSprite;
        private Texture2D leftPointerTexture;

        public bool IsOpen => overlayRoot != null && overlayRoot.activeSelf;

        private void Update()
        {
            if (!IsOpen)
            {
                return;
            }

            if (overlayRect != null)
            {
                var currentSize = overlayRect.rect.size;
                if ((currentSize - lastOverlaySize).sqrMagnitude > 0.25f)
                {
                    UpdateModalSize();
                    RebuildContentLayout();
                }
            }

            if (voiceReplayButtons.Count > 0)
            {
                RefreshVoiceReplayButtonVisuals(force: false);
            }
        }

        private void OnDestroy()
        {
            if (soundFactory != null && voiceEventSubscribed)
            {
                soundFactory.OnVoicePlayed -= OnSoundFactoryVoicePlayed;
                voiceEventSubscribed = false;
            }

            DestroyGeneratedSprite(ref roundedRectSprite, ref roundedRectTexture);
            DestroyGeneratedSprite(ref topRoundedRectSprite, ref topRoundedRectTexture);
            DestroyGeneratedSprite(ref portraitRoundedSprite, ref portraitRoundedTexture);
            DestroyGeneratedSprite(ref pillSprite, ref pillTexture);
            DestroyGeneratedSprite(ref leftPointerSprite, ref leftPointerTexture);
            ClearAvatarCache();
        }

        public void Initialize(
            Transform frontSideRoot,
            Font initialFont,
            Action onOpenedCallback = null,
            Func<string> localDataPathProvider = null,
            Func<string, string> characterAssetResolver = null,
            Action playUiClickSfxCallback = null)
        {
            onOpened = onOpenedCallback;
            this.localDataPathProvider = localDataPathProvider;
            this.characterAssetResolver = characterAssetResolver;
            playUiClickSfx = playUiClickSfxCallback;

            if (initialFont != null)
            {
                currentFont = initialFont;
            }
            else if (currentFont == null)
            {
                currentFont = ResolveFallbackFont();
            }

            if (initialized && overlayRoot != null)
            {
                SetFont(currentFont);
                return;
            }

            if (frontSideRoot == null)
            {
                Debug.LogWarning("[DialogueLog] Initialize skipped because frontSideRoot is null.");
                return;
            }

            BuildUi(frontSideRoot);
            initialized = true;
            needsFullRebuild = entries.Count > 0;
        }

        public void AddDialogue(string speakerName, string speakerGroup, string content)
        {
            AddDialogue(string.Empty, speakerName, speakerGroup, content);
        }

        public void AddDialogue(string speakerId, string speakerName, string speakerGroup, string content)
        {
            var trimmedId = string.IsNullOrWhiteSpace(speakerId) ? string.Empty : speakerId.Trim();
            var trimmedName = string.IsNullOrWhiteSpace(speakerName) ? string.Empty : speakerName.Trim();
            var trimmedGroup = string.IsNullOrWhiteSpace(speakerGroup) ? string.Empty : speakerGroup.Trim();
            var normalizedContent = NormalizeContent(content);

            if (string.IsNullOrEmpty(trimmedName) && string.IsNullOrWhiteSpace(normalizedContent))
            {
                return;
            }

            var entry = new LogEntry
            {
                Type = string.IsNullOrEmpty(trimmedName) ? EntryType.Narrator : EntryType.Character,
                SpeakerId = trimmedId,
                SpeakerName = trimmedName,
                SpeakerGroup = trimmedGroup,
                Content = normalizedContent
            };

            AppendEntry(entry);
        }

        public void AddChoice(string choiceText)
        {
            var normalizedChoice = NormalizeContent(choiceText);
            if (string.IsNullOrWhiteSpace(normalizedChoice))
            {
                return;
            }

            var entry = new LogEntry
            {
                Type = EntryType.Choice,
                SpeakerId = string.Empty,
                SpeakerName = "老师",
                SpeakerGroup = string.Empty,
                Content = normalizedChoice
            };

            AppendEntry(entry);
        }

        public void Clear()
        {
            entries.Clear();
            syncedCount = 0;
            needsFullRebuild = false;
            pendingAsyncVoiceEntryIndex = -1;
            lastRenderedReplayClip = null;
            DestroyAllCards();
            UpdateEmptyHintVisibility();
        }

        public void Open()
        {
            if (overlayRoot == null || IsOpen)
            {
                return;
            }

            playUiClickSfx?.Invoke();
            overlayRoot.SetActive(true);
            UpdateModalSize();
            SyncCards();
            UpdateEmptyHintVisibility();
            RebuildContentLayout();
            RefreshVoiceReplayButtonVisuals(force: true);

            if (scrollRect != null)
            {
                scrollRect.verticalNormalizedPosition = 0f;
            }

            onOpened?.Invoke();
        }

        public void Close()
        {
            if (overlayRoot != null && overlayRoot.activeSelf)
            {
                if (soundFactory != null && soundFactory.IsReplayingVoice)
                {
                    soundFactory.StopReplayVoice();
                }

                overlayRoot.SetActive(false);
                playUiClickSfx?.Invoke();
            }
        }

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
            }
            else
            {
                Open();
            }
        }

        public void SetFont(Font font)
        {
            if (font == null)
            {
                return;
            }

            currentFont = font;

            if (headerTitleText != null) headerTitleText.font = font;
            if (closeButtonText != null) closeButtonText.font = font;
            if (emptyHintText != null) emptyHintText.font = font;

            for (var i = 0; i < cardTexts.Count; i++)
            {
                if (cardTexts[i] != null)
                {
                    cardTexts[i].font = font;
                }
            }
        }

        private SoundFactory ResolveSoundFactory()
        {
            if (soundFactory == null)
            {
                soundFactory = GetComponent<SoundFactory>();
                if (soundFactory == null)
                {
                    soundFactory = FindObjectOfType<SoundFactory>(true);
                }

                if (soundFactory != null && !voiceEventSubscribed)
                {
                    soundFactory.OnVoicePlayed += OnSoundFactoryVoicePlayed;
                    voiceEventSubscribed = true;
                }
            }

            return soundFactory;
        }

        private AudioClip TryConsumeLatestVoiceClip()
        {
            var sf = ResolveSoundFactory();
            if (sf == null)
            {
                return null;
            }

            var clip = sf.LastPlayedVoiceClip;
            var token = sf.LastPlayedVoiceBeatToken;
            if (clip != null && token != lastBoundVoiceBeatToken)
            {
                lastBoundVoiceBeatToken = token;
                return clip;
            }

            return null;
        }

        private void OnSoundFactoryVoicePlayed(AudioClip clip, int beatToken)
        {
            if (clip == null || pendingAsyncVoiceEntryIndex < 0 || pendingAsyncVoiceEntryIndex >= entries.Count)
            {
                return;
            }

            if (beatToken == lastBoundVoiceBeatToken)
            {
                return;
            }

            var target = entries[pendingAsyncVoiceEntryIndex];
            if (target.VoiceClip != null || target.Type != EntryType.Character)
            {
                pendingAsyncVoiceEntryIndex = -1;
                return;
            }

            target.VoiceClip = clip;
            entries[pendingAsyncVoiceEntryIndex] = target;
            lastBoundVoiceBeatToken = beatToken;
            pendingAsyncVoiceEntryIndex = -1;
            needsFullRebuild = true;

            if (IsOpen)
            {
                SyncCards();
                RebuildContentLayout();
                RefreshVoiceReplayButtonVisuals(force: true);
            }
        }

        private void AppendEntry(LogEntry entry)
        {
            if (entries.Count > 0 && AreEntriesEqual(entries[entries.Count - 1], entry))
            {
                return;
            }

            pendingAsyncVoiceEntryIndex = -1;
            if (entry.VoiceClip == null)
            {
                entry.VoiceClip = TryConsumeLatestVoiceClip();
            }

            var trimmedOldest = false;
            if (entries.Count >= MaxEntries)
            {
                entries.RemoveAt(0);
                trimmedOldest = true;
            }

            entries.Add(entry);

            if (entry.VoiceClip == null && entry.Type == EntryType.Character)
            {
                var sf = ResolveSoundFactory();
                if (sf != null && sf.IsVoiceBusy)
                {
                    pendingAsyncVoiceEntryIndex = entries.Count - 1;
                }
            }

            if (!IsOpen)
            {
                if (trimmedOldest)
                {
                    if (syncedCount > 0)
                    {
                        syncedCount--;
                    }
                    needsFullRebuild = true;
                }
                return;
            }

            if (needsFullRebuild)
            {
                SyncCards();
            }
            else
            {
                if (trimmedOldest && cardObjects.Count > 0)
                {
                    RemoveOldestCard();
                }

                CreateCardForEntry(entry);
                syncedCount = entries.Count;
            }

            UpdateEmptyHintVisibility();
            RebuildContentLayout();
            RefreshVoiceReplayButtonVisuals(force: true);
        }

        private void RebuildContentLayout()
        {
            Canvas.ForceUpdateCanvases();
            if (contentRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
            }
            Canvas.ForceUpdateCanvases();
        }

        private void SyncCards()
        {
            if (contentRect == null)
            {
                return;
            }

            if (needsFullRebuild)
            {
                DestroyAllCards();
                for (var i = 0; i < entries.Count; i++)
                {
                    CreateCardForEntry(entries[i]);
                }

                syncedCount = entries.Count;
                needsFullRebuild = false;
                return;
            }

            if (syncedCount < entries.Count)
            {
                for (var i = syncedCount; i < entries.Count; i++)
                {
                    CreateCardForEntry(entries[i]);
                }

                syncedCount = entries.Count;
            }
        }

        private void RemoveOldestCard()
        {
            if (cardObjects.Count == 0)
            {
                return;
            }

            var oldest = cardObjects[0];
            cardObjects.RemoveAt(0);

            if (oldest != null)
            {
                for (var i = voiceReplayButtons.Count - 1; i >= 0; i--)
                {
                    if (voiceReplayButtons[i].CardRoot == oldest)
                    {
                        voiceReplayButtons.RemoveAt(i);
                    }
                }

                var texts = oldest.GetComponentsInChildren<Text>(true);
                for (var i = 0; i < texts.Length; i++)
                {
                    cardTexts.Remove(texts[i]);
                }
                Destroy(oldest);
            }

            if (syncedCount > 0)
            {
                syncedCount--;
            }
        }

        private void DestroyAllCards()
        {
            for (var i = 0; i < cardObjects.Count; i++)
            {
                if (cardObjects[i] != null)
                {
                    Destroy(cardObjects[i]);
                }
            }

            cardObjects.Clear();
            cardTexts.Clear();
            voiceReplayButtons.Clear();
            lastRenderedReplayClip = null;
        }

        private void UpdateEmptyHintVisibility()
        {
            if (emptyHintText != null)
            {
                emptyHintText.gameObject.SetActive(entries.Count == 0);
            }
        }

        private void BuildUi(Transform frontSideRoot)
        {
            EnsureSprites();

            var uiLayer = frontSideRoot.gameObject.layer;

            overlayRoot = new GameObject("DialogueLogOverlay", typeof(RectTransform));
            overlayRoot.layer = uiLayer;
            overlayRect = overlayRoot.GetComponent<RectTransform>();
            overlayRect.SetParent(frontSideRoot, false);
            StretchFull(overlayRect);
            PlaceOverlayInSiblingOrder(frontSideRoot, overlayRect);

            // Backdrop image + outside-click close button
            var backdropGo = CreateUiObject("Backdrop", overlayRect, uiLayer, out var backdropRt);
            StretchFull(backdropRt);
            var backdropImg = backdropGo.AddComponent<UiImage>();
            backdropImg.color = BackdropColor;
            backdropImg.raycastTarget = true;
            var backdropBtn = backdropGo.AddComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.onClick.AddListener(Close);

            // Centered official LogPanel card frame (1560 x 920, safely clamped to Canvas)
            var modalPanelGo = CreateUiObject("ModalPanel", overlayRect, uiLayer, out modalPanelRect);
            modalPanelRect.anchorMin = new Vector2(0.5f, 0.5f);
            modalPanelRect.anchorMax = new Vector2(0.5f, 0.5f);
            modalPanelRect.pivot = new Vector2(0.5f, 0.5f);
            modalPanelRect.sizeDelta = new Vector2(ModalWidth, ModalHeight);
            modalPanelRect.anchoredPosition = Vector2.zero;

            var modalPanelImg = modalPanelGo.AddComponent<UiImage>();
            modalPanelImg.color = ModalBorderColor;
            modalPanelImg.sprite = roundedRectSprite;
            modalPanelImg.type = UiImage.Type.Sliced;
            modalPanelImg.raycastTarget = true;

            var modalShadow = modalPanelGo.AddComponent<Shadow>();
            modalShadow.effectColor = new Color(0f, 0f, 0f, 0.36f);
            modalShadow.effectDistance = new Vector2(0f, -8f);

            // Light card body (#F5F7FA)
            var modalBodyGo = CreateUiObject("ModalBody", modalPanelRect, uiLayer, out var modalBodyRt);
            StretchWithPadding(modalBodyRt, ModalBorderThickness, ModalBorderThickness, ModalBorderThickness, ModalBorderThickness);
            var modalBodyImg = modalBodyGo.AddComponent<UiImage>();
            modalBodyImg.color = ModalBodyColor;
            modalBodyImg.sprite = roundedRectSprite;
            modalBodyImg.type = UiImage.Type.Sliced;
            modalBodyImg.raycastTarget = true;

            // Official centered top bar (height 82, light surface + centered #2D4664 title + #FFEE00 short bar)
            var headerGo = CreateUiObject("Header", modalBodyRt, uiLayer, out var headerRt);
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.offsetMin = new Vector2(0f, -HeaderHeight);
            headerRt.offsetMax = Vector2.zero;

            var headerImg = headerGo.AddComponent<UiImage>();
            headerImg.color = HeaderColor;
            headerImg.sprite = topRoundedRectSprite;
            headerImg.type = UiImage.Type.Sliced;
            headerImg.raycastTarget = true;

            var headerBottomLineGo = CreateUiObject("HeaderBottomBorder", headerRt, uiLayer, out var headerBottomLineRt);
            headerBottomLineRt.anchorMin = new Vector2(0f, 0f);
            headerBottomLineRt.anchorMax = new Vector2(1f, 0f);
            headerBottomLineRt.pivot = new Vector2(0.5f, 0f);
            headerBottomLineRt.offsetMin = Vector2.zero;
            headerBottomLineRt.offsetMax = new Vector2(0f, 2f);
            var headerBottomLineImg = headerBottomLineGo.AddComponent<UiImage>();
            headerBottomLineImg.color = HeaderBottomBorderColor;
            headerBottomLineImg.raycastTarget = false;

            // Centered short #FFEE00 accent underline beneath title
            var headerAccentGo = CreateUiObject("HeaderAccentLine", headerRt, uiLayer, out var headerAccentRt);
            headerAccentRt.anchorMin = new Vector2(0.5f, 0f);
            headerAccentRt.anchorMax = new Vector2(0.5f, 0f);
            headerAccentRt.pivot = new Vector2(0.5f, 0f);
            headerAccentRt.sizeDelta = new Vector2(HeaderAccentWidth, HeaderAccentHeight);
            headerAccentRt.anchoredPosition = new Vector2(0f, 0f);
            var headerAccentImg = headerAccentGo.AddComponent<UiImage>();
            headerAccentImg.color = HeaderAccentColor;
            headerAccentImg.raycastTarget = false;

            // Centered header title (#2D4664)
            var titleGo = CreateUiObject("Title", headerRt, uiLayer, out var titleRt);
            titleRt.anchorMin = new Vector2(0f, 0f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.pivot = new Vector2(0.5f, 0.5f);
            titleRt.offsetMin = new Vector2(96f, HeaderAccentHeight + 2f);
            titleRt.offsetMax = new Vector2(-96f, 0f);

            headerTitleText = titleGo.AddComponent<Text>();
            headerTitleText.text = "对话记录  LOG";
            headerTitleText.font = currentFont;
            headerTitleText.fontSize = 34;
            headerTitleText.fontStyle = FontStyle.Bold;
            headerTitleText.color = HeaderTitleColor;
            headerTitleText.alignment = TextAnchor.MiddleCenter;
            headerTitleText.raycastTarget = false;

            // Top-right close button ("×", 56x52)
            var closeBtnGo = CreateUiObject("CloseButton", headerRt, uiLayer, out var closeBtnRt);
            closeBtnRt.anchorMin = new Vector2(1f, 0.5f);
            closeBtnRt.anchorMax = new Vector2(1f, 0.5f);
            closeBtnRt.pivot = new Vector2(1f, 0.5f);
            closeBtnRt.sizeDelta = new Vector2(56f, 52f);
            closeBtnRt.anchoredPosition = new Vector2(-20f, 0f);

            var closeBtnImg = closeBtnGo.AddComponent<UiImage>();
            closeBtnImg.color = Color.white;
            closeBtnImg.sprite = roundedRectSprite;
            closeBtnImg.type = UiImage.Type.Sliced;
            closeBtnImg.raycastTarget = true;

            var closeBtn = closeBtnGo.AddComponent<Button>();
            closeBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = closeBtn.colors;
            colors.normalColor = CloseButtonColor;
            colors.highlightedColor = CloseButtonHighlightColor;
            colors.pressedColor = CloseButtonPressedColor;
            colors.selectedColor = CloseButtonColor;
            closeBtn.colors = colors;
            closeBtn.onClick.AddListener(Close);

            // Font-independent geometric "×" icon (two crisp ±45° bars)
            CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarA", 45f);
            CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarB", -45f);

            // Recessed light-gray list container below header
            var listWellBorderGo = CreateUiObject("ListWellBorder", modalBodyRt, uiLayer, out var listWellBorderRt);
            StretchWithPadding(listWellBorderRt, 24f, 24f, HeaderHeight + 14f, 22f);
            var listWellBorderImg = listWellBorderGo.AddComponent<UiImage>();
            listWellBorderImg.color = ListWellBorderColor;
            listWellBorderImg.sprite = roundedRectSprite;
            listWellBorderImg.type = UiImage.Type.Sliced;
            listWellBorderImg.raycastTarget = false;

            var listWellGo = CreateUiObject("ListWell", listWellBorderRt, uiLayer, out var listWellRt);
            StretchWithPadding(listWellRt, 2f, 2f, 2f, 2f);
            var listWellImg = listWellGo.AddComponent<UiImage>();
            listWellImg.color = ListWellBgColor;
            listWellImg.sprite = roundedRectSprite;
            listWellImg.type = UiImage.Type.Sliced;
            listWellImg.raycastTarget = true;

            // ScrollRect inside recessed well
            var scrollViewGo = CreateUiObject("ScrollView", listWellRt, uiLayer, out var scrollViewRt);
            StretchFull(scrollViewRt);

            scrollRect = scrollViewGo.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.inertia = true;
            scrollRect.decelerationRate = 0.135f;
            scrollRect.scrollSensitivity = 42f;

            // Reserve dedicated right gutter for explicit vertical Scrollbar
            var scrollbarGutter = ScrollbarWidth + ScrollbarRightMargin * 2f;
            var viewportGo = CreateUiObject("Viewport", scrollViewRt, uiLayer, out var viewportRt);
            StretchWithPadding(viewportRt, 0f, scrollbarGutter, 0f, 0f);
            var viewportImg = viewportGo.AddComponent<UiImage>();
            viewportImg.color = new Color(0f, 0f, 0f, 0f);
            viewportImg.raycastTarget = true;
            viewportGo.AddComponent<RectMask2D>();

            var contentGo = CreateUiObject("Content", viewportRt, uiLayer, out contentRect);
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(1f, 1f);
            contentRect.pivot = new Vector2(0.5f, 1f);
            contentRect.offsetMin = Vector2.zero;
            contentRect.offsetMax = Vector2.zero;

            var layout = contentGo.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 14f;
            layout.padding = new RectOffset(24, 16, 20, 22);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Explicitly visible vertical Scrollbar
            var scrollbarGo = CreateUiObject("VerticalScrollbar", scrollViewRt, uiLayer, out var scrollbarRt);
            scrollbarRt.anchorMin = new Vector2(1f, 0f);
            scrollbarRt.anchorMax = new Vector2(1f, 1f);
            scrollbarRt.pivot = new Vector2(1f, 0.5f);
            scrollbarRt.offsetMin = new Vector2(-(ScrollbarRightMargin + ScrollbarWidth), 12f);
            scrollbarRt.offsetMax = new Vector2(-ScrollbarRightMargin, -12f);

            var scrollbarTrackImg = scrollbarGo.AddComponent<UiImage>();
            scrollbarTrackImg.color = ScrollbarTrackColor;
            scrollbarTrackImg.sprite = pillSprite;
            scrollbarTrackImg.type = UiImage.Type.Sliced;
            scrollbarTrackImg.raycastTarget = true;

            var slidingAreaGo = CreateUiObject("SlidingArea", scrollbarRt, uiLayer, out var slidingAreaRt);
            StretchWithPadding(slidingAreaRt, 2f, 2f, 2f, 2f);

            var handleGo = CreateUiObject("Handle", slidingAreaRt, uiLayer, out var handleRt);
            StretchFull(handleRt);
            var handleImg = handleGo.AddComponent<UiImage>();
            handleImg.color = Color.white;
            handleImg.sprite = pillSprite;
            handleImg.type = UiImage.Type.Sliced;
            handleImg.raycastTarget = true;

            var scrollbar = scrollbarGo.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handleRt;
            scrollbar.targetGraphic = handleImg;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            var sbColors = scrollbar.colors;
            sbColors.normalColor = ScrollbarHandleColor;
            sbColors.highlightedColor = ScrollbarHandleHighlightColor;
            sbColors.pressedColor = ScrollbarHandlePressedColor;
            sbColors.selectedColor = ScrollbarHandleColor;
            scrollbar.colors = sbColors;

            scrollRect.viewport = viewportRt;
            scrollRect.content = contentRect;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            scrollRect.verticalScrollbarSpacing = 0f;

            // Empty state hint inside Viewport (outside Content layout)
            var emptyGo = CreateUiObject("EmptyHint", viewportRt, uiLayer, out var emptyRt);
            StretchWithPadding(emptyRt, 40f, 40f, 40f, 40f);
            emptyHintText = emptyGo.AddComponent<Text>();
            emptyHintText.text = "暂无对话记录";
            emptyHintText.font = currentFont;
            emptyHintText.fontSize = 26;
            emptyHintText.color = EmptyHintColor;
            emptyHintText.alignment = TextAnchor.MiddleCenter;
            emptyHintText.raycastTarget = false;

            UpdateModalSize();
            overlayRoot.SetActive(false);
        }

        private void UpdateModalSize()
        {
            if (modalPanelRect == null || overlayRect == null)
            {
                return;
            }

            var parentRect = overlayRect.rect;
            lastOverlaySize = parentRect.size;

            if (parentRect.width <= 1f || parentRect.height <= 1f)
            {
                modalPanelRect.sizeDelta = new Vector2(ModalWidth, ModalHeight);
                return;
            }

            var maxW = Mathf.Max(MinModalWidth, parentRect.width - ModalScreenMarginX);
            var maxH = Mathf.Max(MinModalHeight, parentRect.height - ModalScreenMarginY);
            modalPanelRect.sizeDelta = new Vector2(
                Mathf.Min(ModalWidth, maxW),
                Mathf.Min(ModalHeight, maxH));
        }

        private void CreateCardForEntry(LogEntry entry)
        {
            if (contentRect == null)
            {
                return;
            }

            GameObject rowGo;
            switch (entry.Type)
            {
                case EntryType.Choice:
                    rowGo = CreateChoiceRow(entry);
                    break;
                case EntryType.Character:
                    rowGo = CreateStudentRow(entry);
                    break;
                default:
                    rowGo = CreateNarratorRow(entry);
                    break;
            }

            cardObjects.Add(rowGo);
        }

        private GameObject CreateStudentRow(LogEntry entry)
        {
            var uiLayer = contentRect.gameObject.layer;
            var rowGo = CreateUiObject("StudentRow", contentRect, uiLayer, out var rowRt);
            var rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(2, 4, 2, 2);
            rowLayout.spacing = 16f;
            rowLayout.childAlignment = TextAnchor.UpperLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            // Left: 86x86 BA portrait frame (2px white border, #D4ECFC backing, RectMask2D)
            var avatarSprite = ResolveAvatarSprite(entry.SpeakerId);
            var frameGo = CreateUiObject("PortraitFrame", rowRt, uiLayer, out var frameRt);
            var frameLe = frameGo.AddComponent<LayoutElement>();
            frameLe.minWidth = PortraitFrameSize;
            frameLe.preferredWidth = PortraitFrameSize;
            frameLe.minHeight = PortraitFrameSize;
            frameLe.preferredHeight = PortraitFrameSize;
            frameLe.flexibleWidth = 0f;
            frameLe.flexibleHeight = 0f;

            var frameImg = frameGo.AddComponent<UiImage>();
            frameImg.color = Color.white;
            frameImg.sprite = portraitRoundedSprite;
            frameImg.type = UiImage.Type.Sliced;
            frameImg.raycastTarget = false;

            var frameShadow = frameGo.AddComponent<Shadow>();
            frameShadow.effectColor = PortraitShadowColor;
            frameShadow.effectDistance = new Vector2(0f, -2f);

            var clipGo = CreateUiObject("PortraitClip", frameRt, uiLayer, out var clipRt);
            StretchWithPadding(clipRt, PortraitBorderThickness, PortraitBorderThickness, PortraitBorderThickness, PortraitBorderThickness);
            var clipImg = clipGo.AddComponent<UiImage>();
            clipImg.color = avatarSprite != null ? PortraitBackingColor : MonogramBackingColor;
            clipImg.sprite = portraitRoundedSprite;
            clipImg.type = UiImage.Type.Sliced;
            clipImg.raycastTarget = false;
            clipGo.AddComponent<RectMask2D>();

            if (avatarSprite != null)
            {
                var avatarGo = CreateUiObject("AvatarImage", clipRt, uiLayer, out var avatarRt);
                StretchFull(avatarRt);
                var avatarImg = avatarGo.AddComponent<UiImage>();
                avatarImg.sprite = avatarSprite;
                avatarImg.color = Color.white;
                avatarImg.preserveAspect = true;
                avatarImg.raycastTarget = false;

                var aspectFitter = avatarGo.AddComponent<AspectRatioFitter>();
                aspectFitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                var spriteRect = avatarSprite.rect;
                if (spriteRect.height > 0f)
                {
                    aspectFitter.aspectRatio = spriteRect.width / spriteRect.height;
                }
            }
            else
            {
                var monogramGo = CreateUiObject("Monogram", clipRt, uiLayer, out var monogramRt);
                StretchFull(monogramRt);
                var monogramText = CreateStyledText(
                    monogramGo,
                    ExtractMonogram(entry.SpeakerName),
                    36,
                    FontStyle.Bold,
                    Color.white,
                    TextAnchor.MiddleCenter,
                    1.0f);
                monogramText.horizontalOverflow = HorizontalWrapMode.Overflow;
                monogramText.verticalOverflow = VerticalWrapMode.Overflow;
                cardTexts.Add(monogramText);
            }

            // Right: white BA speech bubble with subtle shadow and left pointer notch
            var bubbleGo = CreateUiObject("SpeechBubble", rowRt, uiLayer, out var bubbleRt);
            var bubbleLe = bubbleGo.AddComponent<LayoutElement>();
            bubbleLe.minWidth = 0f;
            bubbleLe.flexibleWidth = 1f;

            var bubbleImg = bubbleGo.AddComponent<UiImage>();
            bubbleImg.color = StudentBubbleBgColor;
            bubbleImg.sprite = roundedRectSprite;
            bubbleImg.type = UiImage.Type.Sliced;
            bubbleImg.raycastTarget = false;

            var bubbleShadow = bubbleGo.AddComponent<Shadow>();
            bubbleShadow.effectColor = StudentBubbleShadowColor;
            bubbleShadow.effectDistance = new Vector2(0f, -3f);

            var bubbleLayout = bubbleGo.AddComponent<VerticalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(20, 20, 14, 16);
            bubbleLayout.spacing = 8f;
            bubbleLayout.childAlignment = TextAnchor.UpperLeft;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childForceExpandWidth = true;
            bubbleLayout.childForceExpandHeight = false;

            // Left pointer triangle pointing toward portrait
            var pointerGo = CreateUiObject("BubblePointer", bubbleRt, uiLayer, out var pointerRt);
            pointerRt.anchorMin = new Vector2(0f, 1f);
            pointerRt.anchorMax = new Vector2(0f, 1f);
            pointerRt.pivot = new Vector2(1f, 1f);
            pointerRt.sizeDelta = new Vector2(10f, 16f);
            pointerRt.anchoredPosition = new Vector2(1.5f, -26f);
            var pointerImg = pointerGo.AddComponent<UiImage>();
            pointerImg.sprite = leftPointerSprite;
            pointerImg.color = StudentBubbleBgColor;
            pointerImg.raycastTarget = false;
            var pointerLe = pointerGo.AddComponent<LayoutElement>();
            pointerLe.ignoreLayout = true;

            // Header row: Name (#2D4664, 26px) + Club (#3B82C4, 20px) + optional right-aligned Voice Replay button
            var headerRowGo = CreateUiObject("SpeakerHeader", bubbleRt, uiLayer, out var headerRowRt);
            var headerRowLayout = headerRowGo.AddComponent<HorizontalLayoutGroup>();
            headerRowLayout.spacing = 10f;
            headerRowLayout.childAlignment = TextAnchor.MiddleLeft;
            headerRowLayout.childControlWidth = true;
            headerRowLayout.childControlHeight = true;
            headerRowLayout.childForceExpandWidth = false;
            headerRowLayout.childForceExpandHeight = false;

            var nameGo = CreateUiObject("SpeakerName", headerRowRt, uiLayer, out _);
            var nameText = CreateStyledText(
                nameGo,
                entry.SpeakerName,
                26,
                FontStyle.Bold,
                SpeakerNameColor,
                TextAnchor.MiddleLeft,
                1.0f);
            cardTexts.Add(nameText);

            if (!string.IsNullOrEmpty(entry.SpeakerGroup))
            {
                var groupGo = CreateUiObject("SpeakerGroup", headerRowRt, uiLayer, out _);
                var groupText = CreateStyledText(
                    groupGo,
                    entry.SpeakerGroup,
                    20,
                    FontStyle.Normal,
                    SpeakerGroupColor,
                    TextAnchor.MiddleLeft,
                    1.0f);
                cardTexts.Add(groupText);
            }

            if (entry.VoiceClip != null)
            {
                var spacerGo = CreateUiObject("HeaderSpacer", headerRowRt, uiLayer, out _);
                var spacerLe = spacerGo.AddComponent<LayoutElement>();
                spacerLe.minWidth = 12f;
                spacerLe.flexibleWidth = 1f;

                CreateVoiceReplayButton(headerRowRt, rowGo, entry.VoiceClip, isDarkTheme: false);
            }

            // Thin divider (rgba(44,69,101,0.12))
            var dividerGo = CreateUiObject("HeaderDivider", bubbleRt, uiLayer, out _);
            var dividerImg = dividerGo.AddComponent<UiImage>();
            dividerImg.color = HeaderDividerColor;
            dividerImg.raycastTarget = false;
            var dividerLe = dividerGo.AddComponent<LayoutElement>();
            dividerLe.minHeight = 2f;
            dividerLe.preferredHeight = 2f;
            dividerLe.flexibleHeight = 0f;

            // Body text (#373737, 25px, lineSpacing 1.3f)
            var bodyGo = CreateUiObject("DialogueBody", bubbleRt, uiLayer, out _);
            var bodyText = CreateStyledText(
                bodyGo,
                entry.Content,
                25,
                FontStyle.Normal,
                StudentBodyTextColor,
                TextAnchor.UpperLeft,
                1.3f);
            cardTexts.Add(bodyText);

            return rowGo;
        }

        private GameObject CreateChoiceRow(LogEntry entry)
        {
            var uiLayer = contentRect.gameObject.layer;
            var rowGo = CreateUiObject("ChoiceRow", contentRect, uiLayer, out var rowRt);
            var rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(160, 4, 2, 2);
            rowLayout.childAlignment = TextAnchor.UpperRight;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = false;

            var bubbleGo = CreateUiObject("ChoiceBubble", rowRt, uiLayer, out var bubbleRt);
            var bubbleImg = bubbleGo.AddComponent<UiImage>();
            bubbleImg.color = ChoiceCardBgColor;
            bubbleImg.sprite = roundedRectSprite;
            bubbleImg.type = UiImage.Type.Sliced;
            bubbleImg.raycastTarget = false;

            var bubbleShadow = bubbleGo.AddComponent<Shadow>();
            bubbleShadow.effectColor = ChoiceShadowColor;
            bubbleShadow.effectDistance = new Vector2(0f, -3f);

            var bubbleLayout = bubbleGo.AddComponent<VerticalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(0, 0, 0, 14);
            bubbleLayout.spacing = 10f;
            bubbleLayout.childAlignment = TextAnchor.UpperLeft;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childForceExpandWidth = true;
            bubbleLayout.childForceExpandHeight = false;

            // Header strip (#426487) with #7CD0FF "老师" label
            var stripGo = CreateUiObject("ChoiceHeaderStrip", bubbleRt, uiLayer, out var stripRt);
            var stripImg = stripGo.AddComponent<UiImage>();
            stripImg.color = ChoiceHeaderStripColor;
            stripImg.sprite = topRoundedRectSprite;
            stripImg.type = UiImage.Type.Sliced;
            stripImg.raycastTarget = false;

            var stripLayout = stripGo.AddComponent<HorizontalLayoutGroup>();
            stripLayout.padding = new RectOffset(20, 16, 8, 8);
            stripLayout.spacing = 10f;
            stripLayout.childAlignment = TextAnchor.MiddleLeft;
            stripLayout.childControlWidth = true;
            stripLayout.childControlHeight = true;
            stripLayout.childForceExpandWidth = false;
            stripLayout.childForceExpandHeight = false;

            var labelGo = CreateUiObject("SenseiLabel", stripRt, uiLayer, out _);
            var labelLe = labelGo.AddComponent<LayoutElement>();
            labelLe.flexibleWidth = 1f;
            var labelText = CreateStyledText(
                labelGo,
                "老师",
                23,
                FontStyle.Bold,
                ChoiceLabelColor,
                TextAnchor.MiddleLeft,
                1.0f);
            cardTexts.Add(labelText);

            if (entry.VoiceClip != null)
            {
                CreateVoiceReplayButton(stripRt, rowGo, entry.VoiceClip, isDarkTheme: true);
            }

            // Body container with matching horizontal padding
            var bodyWrapGo = CreateUiObject("ChoiceBodyWrap", bubbleRt, uiLayer, out var bodyWrapRt);
            var bodyWrapLayout = bodyWrapGo.AddComponent<HorizontalLayoutGroup>();
            bodyWrapLayout.padding = new RectOffset(20, 22, 0, 0);
            bodyWrapLayout.childAlignment = TextAnchor.UpperLeft;
            bodyWrapLayout.childControlWidth = true;
            bodyWrapLayout.childControlHeight = true;
            bodyWrapLayout.childForceExpandWidth = true;
            bodyWrapLayout.childForceExpandHeight = false;

            var bodyGo = CreateUiObject("ChoiceBody", bodyWrapRt, uiLayer, out _);
            var bodyText = CreateStyledText(
                bodyGo,
                entry.Content,
                25,
                FontStyle.Normal,
                ChoiceTextColor,
                TextAnchor.UpperLeft,
                1.3f);
            cardTexts.Add(bodyText);

            // Subtle right-edge accent bar (ignored by VerticalLayoutGroup)
            var accentGo = CreateUiObject("RightAccentBar", bubbleRt, uiLayer, out var accentRt);
            accentRt.anchorMin = new Vector2(1f, 0f);
            accentRt.anchorMax = new Vector2(1f, 1f);
            accentRt.pivot = new Vector2(1f, 0.5f);
            accentRt.offsetMin = new Vector2(-4f, 8f);
            accentRt.offsetMax = new Vector2(0f, -8f);
            var accentImg = accentGo.AddComponent<UiImage>();
            accentImg.color = ChoiceRightAccentColor;
            accentImg.raycastTarget = false;
            var accentLe = accentGo.AddComponent<LayoutElement>();
            accentLe.ignoreLayout = true;

            return rowGo;
        }

        private GameObject CreateNarratorRow(LogEntry entry)
        {
            var uiLayer = contentRect.gameObject.layer;
            var cardGo = CreateUiObject("NarratorCard", contentRect, uiLayer, out var cardRt);
            var cardImg = cardGo.AddComponent<UiImage>();
            cardImg.color = NarratorBgColor;
            cardImg.sprite = roundedRectSprite;
            cardImg.type = UiImage.Type.Sliced;
            cardImg.raycastTarget = false;

            var cardShadow = cardGo.AddComponent<Shadow>();
            cardShadow.effectColor = NarratorShadowColor;
            cardShadow.effectDistance = new Vector2(0f, -2f);

            var cardLayout = cardGo.AddComponent<VerticalLayoutGroup>();
            cardLayout.padding = new RectOffset(24, 22, 14, 14);
            cardLayout.childAlignment = TextAnchor.UpperLeft;
            cardLayout.childControlWidth = true;
            cardLayout.childControlHeight = true;
            cardLayout.childForceExpandWidth = true;
            cardLayout.childForceExpandHeight = false;

            // Left blue accent bar (#5B89B8)
            var barGo = CreateUiObject("LeftAccentBar", cardRt, uiLayer, out var barRt);
            barRt.anchorMin = new Vector2(0f, 0f);
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.offsetMin = new Vector2(0f, 6f);
            barRt.offsetMax = new Vector2(5f, -6f);
            var barImg = barGo.AddComponent<UiImage>();
            barImg.color = NarratorAccentColor;
            barImg.raycastTarget = false;
            var barLe = barGo.AddComponent<LayoutElement>();
            barLe.ignoreLayout = true;

            if (entry.VoiceClip != null)
            {
                var narratorRowGo = CreateUiObject("NarratorBodyRow", cardRt, uiLayer, out var narratorRowRt);
                var narratorRowLayout = narratorRowGo.AddComponent<HorizontalLayoutGroup>();
                narratorRowLayout.spacing = 14f;
                narratorRowLayout.childAlignment = TextAnchor.UpperLeft;
                narratorRowLayout.childControlWidth = true;
                narratorRowLayout.childControlHeight = true;
                narratorRowLayout.childForceExpandWidth = false;
                narratorRowLayout.childForceExpandHeight = false;

                var bodyGo = CreateUiObject("NarratorBody", narratorRowRt, uiLayer, out _);
                var bodyLe = bodyGo.AddComponent<LayoutElement>();
                bodyLe.flexibleWidth = 1f;
                var bodyText = CreateStyledText(
                    bodyGo,
                    entry.Content,
                    24,
                    FontStyle.Normal,
                    NarratorTextColor,
                    TextAnchor.UpperLeft,
                    1.3f);
                cardTexts.Add(bodyText);

                CreateVoiceReplayButton(narratorRowRt, cardGo, entry.VoiceClip, isDarkTheme: false);
            }
            else
            {
                var bodyGo = CreateUiObject("NarratorBody", cardRt, uiLayer, out _);
                var bodyText = CreateStyledText(
                    bodyGo,
                    entry.Content,
                    24,
                    FontStyle.Normal,
                    NarratorTextColor,
                    TextAnchor.UpperLeft,
                    1.3f);
                cardTexts.Add(bodyText);
            }

            return cardGo;
        }

        private void CreateVoiceReplayButton(Transform parent, GameObject cardRoot, AudioClip voiceClip, bool isDarkTheme)
        {
            if (parent == null || voiceClip == null)
            {
                return;
            }

            var uiLayer = parent.gameObject.layer;
            var btnGo = CreateUiObject("VoiceReplayButton", parent, uiLayer, out var btnRt);
            var btnLe = btnGo.AddComponent<LayoutElement>();
            btnLe.minWidth = 106f;
            btnLe.preferredWidth = 106f;
            btnLe.minHeight = 36f;
            btnLe.preferredHeight = 36f;
            btnLe.flexibleWidth = 0f;
            btnLe.flexibleHeight = 0f;

            var btnImg = btnGo.AddComponent<UiImage>();
            btnImg.color = Color.white;
            btnImg.sprite = pillSprite != null ? pillSprite : roundedRectSprite;
            btnImg.type = UiImage.Type.Sliced;
            btnImg.raycastTarget = true;

            var btn = btnGo.AddComponent<Button>();
            btn.targetGraphic = btnImg;
            btn.transition = Selectable.Transition.ColorTint;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            var btnColors = btn.colors;
            btnColors.normalColor = Color.white;
            btnColors.highlightedColor = new Color(0.92f, 0.96f, 1f, 1f);
            btnColors.pressedColor = new Color(0.82f, 0.89f, 0.97f, 1f);
            btnColors.selectedColor = Color.white;
            btn.colors = btnColors;

            var textGo = CreateUiObject("Label", btnRt, uiLayer, out var textRt);
            StretchFull(textRt);
            var labelText = CreateStyledText(
                textGo,
                "▶ 语音",
                19,
                FontStyle.Bold,
                isDarkTheme ? Color.white : VoiceBtnLightTextColor,
                TextAnchor.MiddleCenter,
                1.0f);
            labelText.horizontalOverflow = HorizontalWrapMode.Overflow;
            cardTexts.Add(labelText);

            var capturedClip = voiceClip;
            btn.onClick.AddListener(() => OnVoiceReplayButtonClicked(capturedClip));

            var binding = new VoiceReplayButtonBinding
            {
                CardRoot = cardRoot,
                Clip = capturedClip,
                Button = btn,
                Background = btnImg,
                Label = labelText,
                IsDarkTheme = isDarkTheme
            };
            voiceReplayButtons.Add(binding);

            var sf = ResolveSoundFactory();
            var isPlayingThis = sf != null && sf.ActiveReplayVoiceClip == capturedClip;
            ApplyVoiceReplayButtonVisual(binding, isPlayingThis);
        }

        private void OnVoiceReplayButtonClicked(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }

            var sf = ResolveSoundFactory();
            if (sf == null)
            {
                return;
            }

            sf.ReplayVoiceClip(clip);
            RefreshVoiceReplayButtonVisuals(force: true);
        }

        private void RefreshVoiceReplayButtonVisuals(bool force)
        {
            var sf = ResolveSoundFactory();
            var activeClip = sf != null ? sf.ActiveReplayVoiceClip : null;
            if (!force && activeClip == lastRenderedReplayClip)
            {
                return;
            }

            lastRenderedReplayClip = activeClip;
            for (var i = 0; i < voiceReplayButtons.Count; i++)
            {
                var binding = voiceReplayButtons[i];
                if (binding == null || binding.Button == null) continue;
                ApplyVoiceReplayButtonVisual(binding, activeClip != null && binding.Clip == activeClip);
            }
        }

        private static void ApplyVoiceReplayButtonVisual(VoiceReplayButtonBinding binding, bool isPlaying)
        {
            if (binding == null || binding.Background == null) return;

            if (isPlaying)
            {
                binding.Background.color = VoiceBtnActiveBgColor;
                if (binding.Label != null)
                {
                    binding.Label.text = "■ 停止";
                    binding.Label.color = Color.white;
                }
            }
            else if (binding.IsDarkTheme)
            {
                binding.Background.color = VoiceBtnDarkBgColor;
                if (binding.Label != null)
                {
                    binding.Label.text = "▶ 语音";
                    binding.Label.color = Color.white;
                }
            }
            else
            {
                binding.Background.color = VoiceBtnLightBgColor;
                if (binding.Label != null)
                {
                    binding.Label.text = "▶ 语音";
                    binding.Label.color = VoiceBtnLightTextColor;
                }
            }
        }

        private Text CreateStyledText(
            GameObject go,
            string text,
            int fontSize,
            FontStyle fontStyle,
            Color color,
            TextAnchor alignment,
            float lineSpacing)
        {
            var uiText = go.AddComponent<Text>();
            uiText.font = currentFont;
            uiText.text = TextArea.NormalizeConnectedDashes(text, uiText.font);
            uiText.fontSize = fontSize;
            uiText.fontStyle = fontStyle;
            uiText.color = color;
            uiText.alignment = alignment;
            uiText.lineSpacing = lineSpacing;
            uiText.supportRichText = true;
            uiText.horizontalOverflow = HorizontalWrapMode.Wrap;
            uiText.verticalOverflow = VerticalWrapMode.Overflow;
            uiText.raycastTarget = false;
            return uiText;
        }

        private Sprite ResolveAvatarSprite(string speakerId)
        {
            if (string.IsNullOrWhiteSpace(speakerId))
            {
                return null;
            }

            EnsureAvatarIndex();
            if (avatarFileIndex.Count == 0)
            {
                return null;
            }

            var trimmedId = speakerId.Trim();
            var assetName = characterAssetResolver?.Invoke(trimmedId);
            var cacheKey = string.IsNullOrWhiteSpace(assetName)
                ? trimmedId
                : $"{trimmedId}|{assetName.Trim()}";

            if (avatarSpriteCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            var resolvedPath = FindAvatarFilePath(assetName, trimmedId);
            Sprite resolvedSprite = null;
            if (!string.IsNullOrEmpty(resolvedPath))
            {
                if (!avatarSpriteCache.TryGetValue(resolvedPath, out resolvedSprite))
                {
                    resolvedSprite = LoadSpriteFromFile(resolvedPath);
                    avatarSpriteCache[resolvedPath] = resolvedSprite;
                }
            }

            avatarSpriteCache[cacheKey] = resolvedSprite;
            return resolvedSprite;
        }

        private void EnsureAvatarIndex()
        {
            var rawDataPath = localDataPathProvider?.Invoke();
            var normalizedDataPath = NormalizeLocalDirectoryPath(rawDataPath);

            if (hasIndexedAvatarFolder &&
                string.Equals(indexedLocalDataPath, normalizedDataPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            indexedLocalDataPath = normalizedDataPath;
            hasIndexedAvatarFolder = true;
            avatarFileIndex.Clear();
            ClearAvatarCache();

            if (string.IsNullOrEmpty(normalizedDataPath))
            {
                return;
            }

            // Support both Data/Image/Avatar (project asset layout) and Data/Avatar (custom override).
            IndexAvatarDirectory(Path.Combine(normalizedDataPath, "Image", "Avatar"));
            IndexAvatarDirectory(Path.Combine(normalizedDataPath, "Avatar"));
        }

        private void IndexAvatarDirectory(string directoryPath)
        {
            if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
            {
                return;
            }

            try
            {
                var files = Directory.GetFiles(directoryPath);
                for (var i = 0; i < files.Length; i++)
                {
                    var filePath = files[i];
                    var ext = Path.GetExtension(filePath);
                    if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var key = Path.GetFileNameWithoutExtension(filePath);
                    if (!string.IsNullOrEmpty(key))
                    {
                        avatarFileIndex[key] = filePath;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[DialogueLog] Failed to index avatar directory '{directoryPath}': {e.Message}");
            }
        }

        private string FindAvatarFilePath(string assetName, string speakerId)
        {
            if (!string.IsNullOrWhiteSpace(assetName))
            {
                var match = FindAvatarFileForToken(assetName.Trim());
                if (!string.IsNullOrEmpty(match))
                {
                    return match;
                }
            }

            if (!string.IsNullOrWhiteSpace(speakerId))
            {
                var match = FindAvatarFileForToken(speakerId.Trim());
                if (!string.IsNullOrEmpty(match))
                {
                    return match;
                }
            }

            return null;
        }

        private string FindAvatarFileForToken(string rawToken)
        {
            if (string.IsNullOrWhiteSpace(rawToken))
            {
                return null;
            }

            var candidates = new List<string>(8);
            var primaryBase = StripTrailingSuffixes(rawToken, AvatarSuffixes);
            AddUniqueIgnoreCase(candidates, primaryBase);

            var secondaryBase = StripTrailingSuffixes(primaryBase, SecondaryAvatarSuffixes);
            AddUniqueIgnoreCase(candidates, secondaryBase);

            AddUniqueIgnoreCase(candidates, rawToken);

            for (var i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (TryLookupAvatarCandidate(candidate, out var path))
                {
                    return path;
                }
            }

            return null;
        }

        private bool TryLookupAvatarCandidate(string baseName, out string filePath)
        {
            if (string.IsNullOrEmpty(baseName))
            {
                filePath = null;
                return false;
            }

            string[] patterns =
            {
                $"Student_Portrait_{baseName}",
                $"NPC_Portrait_{baseName}",
                $"{baseName}_Avatar",
                baseName,
                $"CharacterAdaptation_ChooseBtn_{baseName}",
                $"Student_Portrait_{baseName}_Small",
                $"NPC_Portrait_{baseName}_Small",
                $"NPC_Portrait_{baseName}_1",
                $"Student_Portrait_{baseName}_1"
            };

            for (var i = 0; i < patterns.Length; i++)
            {
                if (avatarFileIndex.TryGetValue(patterns[i], out filePath))
                {
                    return true;
                }
            }

            filePath = null;
            return false;
        }

        private Sprite LoadSpriteFromFile(string filePath)
        {
            try
            {
                var bytes = File.ReadAllBytes(filePath);
                if (bytes == null || bytes.Length == 0)
                {
                    return null;
                }

                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };

                if (!tex.LoadImage(bytes, true))
                {
                    Destroy(tex);
                    return null;
                }

                var sprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f),
                    100f);

                loadedAvatarTextures.Add(tex);
                loadedAvatarSprites.Add(sprite);
                return sprite;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[DialogueLog] Failed to load avatar '{filePath}': {e.Message}");
                return null;
            }
        }

        private void ClearAvatarCache()
        {
            avatarSpriteCache.Clear();

            for (var i = 0; i < loadedAvatarSprites.Count; i++)
            {
                if (loadedAvatarSprites[i] != null)
                {
                    Destroy(loadedAvatarSprites[i]);
                }
            }
            loadedAvatarSprites.Clear();

            for (var i = 0; i < loadedAvatarTextures.Count; i++)
            {
                if (loadedAvatarTextures[i] != null)
                {
                    Destroy(loadedAvatarTextures[i]);
                }
            }
            loadedAvatarTextures.Clear();
        }

        private static string NormalizeLocalDirectoryPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return string.Empty;
            }

            var trimmed = rawPath.Trim();
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (trimmed.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring("file:///".Length);
            }
            else if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring("file://".Length);
            }

            return trimmed;
        }

        private static string StripTrailingSuffixes(string value, string[] suffixes)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var current = value;
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var i = 0; i < suffixes.Length; i++)
                {
                    var suffix = suffixes[i];
                    if (current.Length > suffix.Length &&
                        current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        current = current.Substring(0, current.Length - suffix.Length);
                        changed = true;
                        break;
                    }
                }
            }

            return current;
        }

        private static void AddUniqueIgnoreCase(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            list.Add(value);
        }

        private static string ExtractMonogram(string speakerName)
        {
            if (string.IsNullOrWhiteSpace(speakerName))
            {
                return "?";
            }

            var trimmed = speakerName.Trim();
            var ch = trimmed[0];
            return char.IsLetter(ch) ? char.ToUpperInvariant(ch).ToString() : ch.ToString();
        }

        private static void PlaceOverlayInSiblingOrder(Transform frontSideRoot, RectTransform overlayRt)
        {
            overlayRt.SetAsLastSibling();

            var settingArea = frontSideRoot.Find("SettingArea");
            if (settingArea != null)
            {
                overlayRt.SetSiblingIndex(settingArea.GetSiblingIndex());
                return;
            }

            var menu = frontSideRoot.Find("Menu");
            if (menu != null)
            {
                overlayRt.SetSiblingIndex(menu.GetSiblingIndex() + 1);
            }
        }

        private void EnsureSprites()
        {
            if (roundedRectSprite == null)
            {
                CreateRoundedSprite(32, 8, false, out roundedRectSprite, out roundedRectTexture);
            }

            if (topRoundedRectSprite == null)
            {
                CreateRoundedSprite(32, 8, true, out topRoundedRectSprite, out topRoundedRectTexture);
            }

            if (portraitRoundedSprite == null)
            {
                CreateRoundedSprite(24, 6, false, out portraitRoundedSprite, out portraitRoundedTexture);
            }

            if (pillSprite == null)
            {
                CreateRoundedSprite(32, 14, false, out pillSprite, out pillTexture);
            }

            if (leftPointerSprite == null)
            {
                CreateLeftPointerSprite(16, 24, out leftPointerSprite, out leftPointerTexture);
            }
        }

        private static void CreateRoundedSprite(int size, int radius, bool topOnly, out Sprite sprite, out Texture2D texture)
        {
            texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            {
                var py = y + 0.5f;
                for (var x = 0; x < size; x++)
                {
                    var px = x + 0.5f;
                    var alpha = 1f;

                    var inLeft = px < radius;
                    var inRight = px > size - radius;
                    var inTop = py > size - radius;
                    var inBottom = !topOnly && py < radius;

                    if ((inLeft || inRight) && (inTop || inBottom))
                    {
                        var cx = inLeft ? radius : size - radius;
                        var cy = inBottom ? radius : size - radius;
                        var dist = Mathf.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                        alpha = Mathf.Clamp01(radius - dist + 0.5f);
                    }

                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);

            var border = topOnly
                ? new Vector4(radius, 0f, radius, radius)
                : new Vector4(radius, radius, radius, radius);

            sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                border
            );
        }

        private static void CreateLeftPointerSprite(int width, int height, out Sprite sprite, out Texture2D texture)
        {
            texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[width * height];
            var halfHeight = height * 0.5f;
            var slope = halfHeight / width;

            for (var y = 0; y < height; y++)
            {
                var py = y + 0.5f;
                var dy = Mathf.Abs(py - halfHeight);
                for (var x = 0; x < width; x++)
                {
                    var px = x + 0.5f;
                    var maxDy = px * slope;
                    // Distance perpendicular to diagonal edge for smooth anti-aliasing
                    var dist = (maxDy - dy) / Mathf.Sqrt(1f + slope * slope);
                    var alpha = Mathf.Clamp01(dist + 0.5f);
                    pixels[y * width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);

            sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f),
                100f);
        }

        private static void DestroyGeneratedSprite(ref Sprite sprite, ref Texture2D texture)
        {
            if (sprite != null)
            {
                Destroy(sprite);
                sprite = null;
            }

            if (texture != null)
            {
                Destroy(texture);
                texture = null;
            }
        }

        private static GameObject CreateUiObject(string name, Transform parent, int layer, out RectTransform rectTransform)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = layer;
            rectTransform = go.GetComponent<RectTransform>();
            rectTransform.SetParent(parent, false);
            rectTransform.localScale = Vector3.one;
            return go;
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void StretchWithPadding(RectTransform rt, float left, float right, float top, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        private static string NormalizeContent(string content)
        {
            return string.IsNullOrEmpty(content) ? string.Empty : content.Replace("<br>", "\n");
        }

        private static bool AreEntriesEqual(LogEntry a, LogEntry b)
        {
            return a.Type == b.Type &&
                   string.Equals(a.SpeakerId, b.SpeakerId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(a.SpeakerName, b.SpeakerName, StringComparison.Ordinal) &&
                   string.Equals(a.SpeakerGroup, b.SpeakerGroup, StringComparison.Ordinal) &&
                   string.Equals(a.Content, b.Content, StringComparison.Ordinal);
        }

        private static void CreateCloseCrossBar(Transform parent, int uiLayer, string name, float angleDeg)
        {
            var barGo = CreateUiObject(name, parent, uiLayer, out var barRt);
            barRt.anchorMin = new Vector2(0.5f, 0.5f);
            barRt.anchorMax = new Vector2(0.5f, 0.5f);
            barRt.pivot = new Vector2(0.5f, 0.5f);
            barRt.anchoredPosition = Vector2.zero;
            barRt.sizeDelta = new Vector2(26f, 4f);
            barRt.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

            var barImg = barGo.AddComponent<UiImage>();
            barImg.color = HeaderTitleColor;
            barImg.raycastTarget = false;
        }

        private static Font ResolveFallbackFont()
        {
            var rounded = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            if (rounded != null)
            {
                return rounded;
            }

            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
    }
}

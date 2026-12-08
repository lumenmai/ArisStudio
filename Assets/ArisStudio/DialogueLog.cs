using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Core;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.Networking;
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

        private sealed class AvatarAssetHandle : IDisposable
        {
            public Sprite Sprite;
            public Texture2D Texture;
            private bool disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                RuntimeAssetRegistry.DestroyUnityObject(Sprite);
                Sprite = null;
                RuntimeAssetRegistry.DestroyUnityObject(Texture);
                Texture = null;
            }
        }

        private struct AvatarBindWaiter
        {
            public LogCardView Card;
            public int BindVersion;
        }

        private sealed class LogCardView
        {
            public EntryType CardType;
            public GameObject Root;
            public RectTransform RootRect;
            public Text SpeakerNameText;
            public Text BodyText;
            public Text MonogramText;
            public UiImage PortraitBackingImage;
            public UiImage AvatarImage;
            public AspectRatioFitter AvatarAspectFitter;
            public GameObject VoiceButtonRoot;
            public Button VoiceButton;
            public UiImage VoiceCircleImage;
            public UiImage VoiceIconImage;
            public RectTransform VoiceIconRect;
            public AudioClip BoundVoiceClip;
            public int BindVersion;
        }

        private const string AvatarAssetScope = "Log.Avatar";
        private const int MaxConcurrentAvatarLoads = 4;
        private const float OfficialSkewDegrees = 10f;
        private const float SliceScale1440To1080 = 4f / 3f;

        private const string OfficialPopupBgResourceName = "Common_Popup_Bg";
        private const string OfficialPopupBg20ResourceName = "Common_Bg_Raius20px";
        private const string OfficialPopupBg10ResourceName = "Common_Bg_Raius10px";
        private const string OfficialListInboxResourceName = "Common_List_Inbox";
        private const string OfficialCloseIconResourceName = "Common_Icon_Close";
        private const string OfficialFrameBgResourceName = "Common_FrameBg";
        private const string OfficialLineDotResourceName = "Common_Line_Dot";
        private const string OfficialCircleBtnResourceName = "Common_Btn_Circle_W";
        private const string OfficialSoundIconResourceName = "Common_Option_Sound_Full";
        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";

        private static readonly Vector4 PopupBgBorder = new Vector4(48f, 65f, 48f, 145f);
        private static readonly Vector4 PopupBg20Border = new Vector4(22f, 22f, 22f, 22f);
        private static readonly Vector4 PopupBg10Border = new Vector4(11f, 11f, 11f, 11f);
        private static readonly Vector4 ListInboxBorder = new Vector4(35f, 30f, 35f, 8f);
        private static readonly Vector4 LineDotBorder = new Vector4(2f, 2f, 2f, 2f);

        private static readonly Color BackdropColor = new Color(0f, 0f, 0f, 0.871f);
        private static readonly Color HeaderTitleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color HeaderAccentColor = new Color(255f / 255f, 238f / 255f, 0f / 255f, 1f); // #FFEE00
        private static readonly Color CloseIconNormalColor = new Color(21f / 255f, 55f / 255f, 87f / 255f, 1f); // #153757
        private static readonly Color CloseIconHoverColor = new Color(44f / 255f, 88f / 255f, 132f / 255f, 1f);
        private static readonly Color CloseIconPressedColor = new Color(14f / 255f, 38f / 255f, 62f / 255f, 1f);
        private static readonly Color ScrollbarTrackColor = new Color(188f / 255f, 200f / 255f, 214f / 255f, 0.72f);
        private static readonly Color ScrollbarHandleColor = new Color(120f / 255f, 144f / 255f, 172f / 255f, 1f);
        private static readonly Color ScrollbarHandleHighlightColor = new Color(84f / 255f, 114f / 255f, 148f / 255f, 1f);
        private static readonly Color ScrollbarHandlePressedColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f);

        private static readonly Color VoiceIconIdleColor = new Color(45f / 255f, 70f / 255f, 100f / 255f, 1f); // #2D4664
        private static readonly Color VoiceIconPlayingColor = new Color(84f / 255f, 200f / 255f, 248f / 255f, 1f); // #54C8F8
        private static readonly Color VoiceCirclePlayingTint = new Color(236f / 255f, 249f / 255f, 1f, 1f);

        private static readonly Color StudentBubbleUnderColor = new Color(241f / 255f, 241f / 255f, 241f / 255f, 1f); // #F1F1F1
        private static readonly Color StudentBubbleTopColor = Color.white; // #FFFFFF
        private static readonly Color StudentBubbleArrowColor = new Color(245f / 255f, 245f / 255f, 245f / 255f, 1f); // #F5F5F5
        private static readonly Color StudentTextColor = new Color(55f / 255f, 57f / 255f, 60f / 255f, 1f); // #37393C
        private static readonly Color PortraitBackingColor = new Color(212f / 255f, 236f / 255f, 252f / 255f, 1f);
        private static readonly Color MonogramBackingColor = new Color(74f / 255f, 116f / 255f, 158f / 255f, 1f);

        private static readonly Color SenseiCardBgColor = new Color(51f / 255f, 75f / 255f, 101f / 255f, 1f); // #334B65
        private static readonly Color SenseiHeaderBarColor = new Color(66f / 255f, 100f / 255f, 135f / 255f, 1f); // #426487
        private static readonly Color SenseiBodyTextColor = new Color(230f / 255f, 235f / 255f, 243f / 255f, 1f); // #E6EBF3

        private static readonly Color SystemBarBgColor = new Color(44f / 255f, 69f / 255f, 100f / 255f, 1f); // #2C4564
        private static readonly Color EmptyHintColor = new Color(96f / 255f, 116f / 255f, 138f / 255f, 1f);

        private static readonly string[] AvatarSuffixes = { "_spr", "_home", "_00" };
        private static readonly string[] SecondaryAvatarSuffixes = { "_noweapon", "_weapon" };

        private const float ModalWidth = 1812f;
        private const float ModalHeight = 1044f;
        private const float ModalScreenMarginX = 32f;
        private const float ModalScreenMarginY = 20f;
        private const float MinModalWidth = 680f;
        private const float MinModalHeight = 440f;
        private const float HeaderHeight = 108f;
        private const float HeaderAccentWidth = 216f;
        private const float HeaderAccentHeight = 7.5f;
        private const float PortraitFrameWidth = 196.5f;
        private const float PortraitFrameHeight = 159f;
        private const float VoiceCircleWidth = 90f;
        private const float VoiceCircleHeight = 91.5f;
        private const float VoiceIconWidth = 64.5f;
        private const float VoiceIconHeight = 48f;
        private const float ScrollbarWidth = 14f;
        private const float ScrollbarRightMargin = 12f;

        private readonly List<LogEntry> entries = new List<LogEntry>();
        private readonly List<LogCardView> activeCards = new List<LogCardView>();
        private readonly Dictionary<EntryType, Stack<LogCardView>> cardPools = new Dictionary<EntryType, Stack<LogCardView>>
        {
            { EntryType.Character, new Stack<LogCardView>() },
            { EntryType.Choice, new Stack<LogCardView>() },
            { EntryType.Narrator, new Stack<LogCardView>() }
        };
        private readonly List<Text> managedCardTexts = new List<Text>();

        private readonly Dictionary<string, string> avatarRelativePathIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Sprite> avatarSpriteCache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> avatarFailedUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<AvatarBindWaiter>> pendingAvatarWaiters = new Dictionary<string, List<AvatarBindWaiter>>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> avatarLoadQueue = new Queue<string>();
        private readonly HashSet<string> queuedOrLoadingAvatarUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<UnityWebRequest> inFlightAvatarRequests = new List<UnityWebRequest>();
        private int activeAvatarLoaderCount;

        private GameObject overlayRoot;
        private RectTransform overlayRect;
        private RectTransform modalPanelRect;
        private ScrollRect scrollRect;
        private RectTransform contentRect;
        private Text headerTitleText;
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
        private Rect lastSafeArea;
        private string indexedLocalDataPath;
        private bool hasIndexedAvatarFolder;
        private bool initialized;
        private int syncedCount;
        private bool needsCardResync;

        private Sprite popupBgSprite;
        private Sprite bgRadius20Sprite;
        private Sprite bgRadius10Sprite;
        private Sprite listInboxSprite;
        private Sprite closeIconSprite;
        private Sprite frameBgSprite;
        private Sprite lineDotSprite;
        private Sprite circleBtnSprite;
        private Sprite soundIconSprite;
        private Sprite pillSprite;
        private Texture2D pillTexture;
        private readonly List<Sprite> ownedRuntimeSprites = new List<Sprite>();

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
                var currentSafe = Screen.safeArea;
                if ((currentSize - lastOverlaySize).sqrMagnitude > 0.25f || currentSafe != lastSafeArea)
                {
                    UpdateModalSize();
                    RebuildContentLayout();
                }
            }

            if (activeCards.Count > 0)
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

            ClearAvatarCache();

            for (var i = 0; i < ownedRuntimeSprites.Count; i++)
            {
                if (ownedRuntimeSprites[i] != null)
                {
                    Destroy(ownedRuntimeSprites[i]);
                }
            }
            ownedRuntimeSprites.Clear();

            popupBgSprite = null;
            bgRadius20Sprite = null;
            bgRadius10Sprite = null;
            listInboxSprite = null;
            closeIconSprite = null;
            frameBgSprite = null;
            lineDotSprite = null;
            circleBtnSprite = null;
            soundIconSprite = null;

            DestroyGeneratedSprite(ref pillSprite, ref pillTexture);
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
            needsCardResync = entries.Count > 0;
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

            var senseiName = string.IsNullOrWhiteSpace(MainControl.PlayerCallName)
                ? MainControl.DefaultPlayerCallName
                : MainControl.PlayerCallName;

            var entry = new LogEntry
            {
                Type = EntryType.Choice,
                SpeakerId = string.Empty,
                SpeakerName = senseiName,
                SpeakerGroup = string.Empty,
                Content = normalizedChoice
            };

            AppendEntry(entry);
        }

        public void Clear()
        {
            entries.Clear();
            syncedCount = 0;
            needsCardResync = false;
            pendingAsyncVoiceEntryIndex = -1;
            lastRenderedReplayClip = null;
            ReleaseAllActiveCardsToPool();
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
            if (emptyHintText != null) emptyHintText.font = font;

            for (var i = 0; i < managedCardTexts.Count; i++)
            {
                if (managedCardTexts[i] != null)
                {
                    managedCardTexts[i].font = font;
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
            BindVoiceToBeat(pendingAsyncVoiceEntryIndex, clip, beatToken);
        }

        private void BindVoiceToBeat(int entryIndex, AudioClip clip, int beatToken)
        {
            if (clip == null || entryIndex < 0 || entryIndex >= entries.Count)
            {
                return;
            }

            if (beatToken == lastBoundVoiceBeatToken)
            {
                return;
            }

            var target = entries[entryIndex];
            // Allow both Character dialogue and Narrator / L2D frameless lines to receive async voice clips.
            if (target.VoiceClip != null || target.Type == EntryType.Choice)
            {
                pendingAsyncVoiceEntryIndex = -1;
                return;
            }

            target.VoiceClip = clip;
            entries[entryIndex] = target;
            lastBoundVoiceBeatToken = beatToken;
            pendingAsyncVoiceEntryIndex = -1;

            // Incremental in-place update on the single matching pooled card; never trigger full card rebuild.
            if (!needsCardResync && entryIndex < activeCards.Count)
            {
                var card = activeCards[entryIndex];
                if (card != null && card.Root != null)
                {
                    BindVoiceClipToCard(card, clip);
                    if (IsOpen)
                    {
                        if (card.RootRect != null)
                        {
                            LayoutRebuilder.ForceRebuildLayoutImmediate(card.RootRect);
                        }
                        if (contentRect != null)
                        {
                            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
                        }
                        RefreshVoiceReplayButtonVisuals(force: true);
                    }
                }
            }
        }

        private void AppendEntry(LogEntry entry)
        {
            if (entries.Count > 0 && AreEntriesEqual(entries[entries.Count - 1], entry))
            {
                return;
            }

            pendingAsyncVoiceEntryIndex = -1;
            if (entry.VoiceClip == null && entry.Type != EntryType.Choice)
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

            if (entry.VoiceClip == null && (entry.Type == EntryType.Character || entry.Type == EntryType.Narrator))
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
                    needsCardResync = true;
                }
                return;
            }

            if (needsCardResync)
            {
                SyncCards();
            }
            else
            {
                if (trimmedOldest && activeCards.Count > 0)
                {
                    RemoveOldestCard();
                }

                AppendCardForEntry(entry);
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

            if (needsCardResync)
            {
                // Recycle existing pooled cards cleanly instead of destroying GameObjects.
                ReleaseAllActiveCardsToPool();
                for (var i = 0; i < entries.Count; i++)
                {
                    AppendCardForEntry(entries[i]);
                }

                syncedCount = entries.Count;
                needsCardResync = false;
                return;
            }

            if (syncedCount < entries.Count)
            {
                for (var i = syncedCount; i < entries.Count; i++)
                {
                    AppendCardForEntry(entries[i]);
                }

                syncedCount = entries.Count;
            }
        }

        private void AppendCardForEntry(LogEntry entry)
        {
            if (contentRect == null) return;

            var card = AcquireCard(entry.Type);
            BindCard(card, entry);
            activeCards.Add(card);
        }

        private void RemoveOldestCard()
        {
            if (activeCards.Count == 0)
            {
                return;
            }

            var oldest = activeCards[0];
            activeCards.RemoveAt(0);
            ReleaseCardToPool(oldest);

            if (syncedCount > 0)
            {
                syncedCount--;
            }
        }

        private void ReleaseAllActiveCardsToPool()
        {
            for (var i = activeCards.Count - 1; i >= 0; i--)
            {
                ReleaseCardToPool(activeCards[i]);
            }

            activeCards.Clear();
            lastRenderedReplayClip = null;
        }

        private LogCardView AcquireCard(EntryType type)
        {
            if (cardPools.TryGetValue(type, out var pool))
            {
                while (pool.Count > 0)
                {
                    var pooled = pool.Pop();
                    if (pooled != null && pooled.Root != null)
                    {
                        pooled.Root.SetActive(true);
                        pooled.RootRect.SetAsLastSibling();
                        return pooled;
                    }
                }
            }

            switch (type)
            {
                case EntryType.Choice:
                    return BuildSenseiCard();
                case EntryType.Character:
                    return BuildStudentCard();
                default:
                    return BuildSystemCard();
            }
        }

        private void ReleaseCardToPool(LogCardView card)
        {
            if (card == null || card.Root == null) return;

            unchecked { card.BindVersion++; }
            card.BoundVoiceClip = null;
            if (card.VoiceButtonRoot != null)
            {
                card.VoiceButtonRoot.SetActive(false);
            }
            if (card.VoiceIconRect != null)
            {
                card.VoiceIconRect.localScale = Vector3.one;
            }
            if (card.AvatarImage != null)
            {
                card.AvatarImage.sprite = null;
                card.AvatarImage.gameObject.SetActive(false);
            }
            if (card.MonogramText != null)
            {
                card.MonogramText.gameObject.SetActive(false);
            }

            card.Root.SetActive(false);

            if (cardPools.TryGetValue(card.CardType, out var pool))
            {
                pool.Push(card);
            }
        }

        private void BindCard(LogCardView card, LogEntry entry)
        {
            if (card == null) return;

            unchecked { card.BindVersion++; }

            var targetFont = currentFont != null ? currentFont : ResolveFallbackFont();
            var normalizedBody = TextArea.NormalizeConnectedDashes(entry.Content, targetFont);

            switch (card.CardType)
            {
                case EntryType.Character:
                    if (card.SpeakerNameText != null)
                    {
                        card.SpeakerNameText.text = TextArea.NormalizeConnectedDashes(entry.SpeakerName, targetFont);
                    }
                    if (card.BodyText != null)
                    {
                        card.BodyText.text = normalizedBody;
                    }
                    BindStudentPortraitAsync(card, entry.SpeakerId, entry.SpeakerName);
                    break;

                case EntryType.Choice:
                    if (card.SpeakerNameText != null)
                    {
                        var titleName = !string.IsNullOrWhiteSpace(entry.SpeakerName)
                            ? entry.SpeakerName
                            : (!string.IsNullOrWhiteSpace(MainControl.PlayerCallName)
                                ? MainControl.PlayerCallName
                                : MainControl.DefaultPlayerCallName);
                        card.SpeakerNameText.text = TextArea.NormalizeConnectedDashes(titleName, targetFont);
                    }
                    if (card.BodyText != null)
                    {
                        card.BodyText.text = normalizedBody;
                    }
                    break;

                default:
                    if (card.BodyText != null)
                    {
                        card.BodyText.text = normalizedBody;
                    }
                    break;
            }

            BindVoiceClipToCard(card, entry.VoiceClip);
        }

        private void BindVoiceClipToCard(LogCardView card, AudioClip clip)
        {
            if (card == null) return;

            card.BoundVoiceClip = clip;
            if (card.VoiceButtonRoot != null)
            {
                card.VoiceButtonRoot.SetActive(clip != null);
            }

            if (clip != null)
            {
                var sf = ResolveSoundFactory();
                var isPlaying = sf != null && sf.ActiveReplayVoiceClip == clip;
                ApplyVoiceReplayButtonVisual(card, isPlaying);
            }
            else if (card.VoiceIconRect != null)
            {
                card.VoiceIconRect.localScale = Vector3.one;
            }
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
            EnsureSpritesLoaded();

            var uiLayer = frontSideRoot.gameObject.layer;

            overlayRoot = new GameObject("DialogueLogOverlay", typeof(RectTransform));
            overlayRoot.layer = uiLayer;
            overlayRect = overlayRoot.GetComponent<RectTransform>();
            overlayRect.SetParent(frontSideRoot, false);
            StretchFull(overlayRect);
            PlaceOverlayInSiblingOrder(frontSideRoot, overlayRect);

            // Backdrop image (#000000 a=0.871) + outside-click close button.
            var backdropGo = CreateUiObject("Backdrop", overlayRect, uiLayer, out var backdropRt);
            StretchFull(backdropRt);
            var backdropImg = backdropGo.AddComponent<UiImage>();
            backdropImg.color = BackdropColor;
            backdropImg.raycastTarget = true;
            var backdropBtn = backdropGo.AddComponent<Button>();
            backdropBtn.transition = Selectable.Transition.None;
            backdropBtn.onClick.AddListener(Close);

            // Official outer frame: 1812x1044 using Common_Popup_Bg (9-slice 48,65,48,145).
            var modalPanelGo = CreateUiObject("ModalPanel", overlayRect, uiLayer, out modalPanelRect);
            modalPanelRect.anchorMin = new Vector2(0.5f, 0.5f);
            modalPanelRect.anchorMax = new Vector2(0.5f, 0.5f);
            modalPanelRect.pivot = new Vector2(0.5f, 0.5f);
            modalPanelRect.sizeDelta = new Vector2(ModalWidth, ModalHeight);
            modalPanelRect.anchoredPosition = Vector2.zero;

            var modalPanelImg = modalPanelGo.AddComponent<UiImage>();
            var frameSprite = popupBgSprite ?? bgRadius20Sprite ?? bgRadius10Sprite;
            if (frameSprite != null)
            {
                modalPanelImg.sprite = frameSprite;
                modalPanelImg.type = UiImage.Type.Sliced;
                modalPanelImg.fillCenter = true;
                modalPanelImg.pixelsPerUnitMultiplier = SliceScale1440To1080;
            }
            modalPanelImg.color = Color.white;
            modalPanelImg.raycastTarget = true;

            // Header strip aligned to Common_Popup_Bg's baked top band (145 * 0.75 = 108.75px).
            var headerGo = CreateUiObject("Header", modalPanelRect, uiLayer, out var headerRt);
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.offsetMin = new Vector2(0f, -HeaderHeight);
            headerRt.offsetMax = Vector2.zero;

            // Centered header title (52px Bold #2D4664).
            var titleGo = CreateUiObject("Title", headerRt, uiLayer, out var titleRt);
            titleRt.anchorMin = new Vector2(0f, 0f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.pivot = new Vector2(0.5f, 0.5f);
            titleRt.offsetMin = new Vector2(112f, HeaderAccentHeight + 4f);
            titleRt.offsetMax = new Vector2(-112f, -2f);

            headerTitleText = titleGo.AddComponent<Text>();
            headerTitleText.text = "对话记录";
            headerTitleText.font = currentFont;
            headerTitleText.fontSize = 52;
            headerTitleText.fontStyle = FontStyle.Bold;
            headerTitleText.color = HeaderTitleColor;
            headerTitleText.alignment = TextAnchor.MiddleCenter;
            headerTitleText.raycastTarget = false;

            // Centered #FFEE00 accent underline (216 x 7.5).
            var headerAccentGo = CreateUiObject("HeaderAccentLine", headerRt, uiLayer, out var headerAccentRt);
            headerAccentRt.anchorMin = new Vector2(0.5f, 0f);
            headerAccentRt.anchorMax = new Vector2(0.5f, 0f);
            headerAccentRt.pivot = new Vector2(0.5f, 0f);
            headerAccentRt.sizeDelta = new Vector2(HeaderAccentWidth, HeaderAccentHeight);
            headerAccentRt.anchoredPosition = new Vector2(0f, 4f);
            var headerAccentImg = headerAccentGo.AddComponent<UiImage>();
            headerAccentImg.color = HeaderAccentColor;
            headerAccentImg.raycastTarget = false;
            EnsureSkewComponent(headerAccentGo, OfficialSkewDegrees);

            // Top-right borderless close button using Common_Icon_Close (48x49.5, #153757).
            var closeBtnGo = CreateUiObject("CloseButton", headerRt, uiLayer, out var closeBtnRt);
            closeBtnRt.anchorMin = new Vector2(1f, 0.5f);
            closeBtnRt.anchorMax = new Vector2(1f, 0.5f);
            closeBtnRt.pivot = new Vector2(1f, 0.5f);
            closeBtnRt.sizeDelta = new Vector2(72f, 72f);
            closeBtnRt.anchoredPosition = new Vector2(-28f, 0f);

            var closeHitImg = closeBtnGo.AddComponent<UiImage>();
            closeHitImg.color = new Color(0f, 0f, 0f, 0f);
            closeHitImg.raycastTarget = true;

            var closeBtn = closeBtnGo.AddComponent<Button>();
            closeBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            closeBtn.onClick.AddListener(Close);

            if (closeIconSprite != null)
            {
                var closeIconGo = CreateUiObject("Icon", closeBtnRt, uiLayer, out var closeIconRt);
                closeIconRt.anchorMin = new Vector2(0.5f, 0.5f);
                closeIconRt.anchorMax = new Vector2(0.5f, 0.5f);
                closeIconRt.pivot = new Vector2(0.5f, 0.5f);
                closeIconRt.sizeDelta = new Vector2(48f, 49.5f);
                closeIconRt.anchoredPosition = Vector2.zero;

                var closeIconImg = closeIconGo.AddComponent<UiImage>();
                closeIconImg.sprite = closeIconSprite;
                closeIconImg.color = Color.white;
                closeIconImg.preserveAspect = true;
                closeIconImg.raycastTarget = false;

                closeBtn.targetGraphic = closeIconImg;
                closeBtn.transition = Selectable.Transition.ColorTint;
                var closeColors = closeBtn.colors;
                closeColors.normalColor = CloseIconNormalColor;
                closeColors.highlightedColor = CloseIconHoverColor;
                closeColors.pressedColor = CloseIconPressedColor;
                closeColors.selectedColor = CloseIconNormalColor;
                closeColors.fadeDuration = 0.06f;
                closeBtn.colors = closeColors;
            }
            else
            {
                closeBtn.transition = Selectable.Transition.None;
                CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarA", 45f);
                CreateCloseCrossBar(closeBtnRt, uiLayer, "CrossBarB", -45f);
            }

            // Inner recessed scroll box using Common_List_Inbox (9-slice 35,30,35,8).
            var listWellGo = CreateUiObject("ListWell", modalPanelRect, uiLayer, out var listWellRt);
            StretchWithPadding(listWellRt, 42f, 42f, HeaderHeight + 12f, 46f);
            var listWellImg = listWellGo.AddComponent<UiImage>();
            var inboxSprite = listInboxSprite ?? bgRadius10Sprite;
            if (inboxSprite != null)
            {
                listWellImg.sprite = inboxSprite;
                listWellImg.type = UiImage.Type.Sliced;
                listWellImg.fillCenter = true;
                listWellImg.pixelsPerUnitMultiplier = SliceScale1440To1080;
            }
            listWellImg.color = listInboxSprite != null ? Color.white : new Color(0.91f, 0.93f, 0.95f, 1f);
            listWellImg.raycastTarget = true;

            // ScrollRect inside Common_List_Inbox.
            var scrollViewGo = CreateUiObject("ScrollView", listWellRt, uiLayer, out var scrollViewRt);
            StretchWithPadding(scrollViewRt, 8f, 8f, 8f, 12f);

            scrollRect = scrollViewGo.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.inertia = true;
            scrollRect.decelerationRate = 0.135f;
            scrollRect.scrollSensitivity = 46f;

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
            layout.spacing = 18f;
            layout.padding = new RectOffset(28, 22, 22, 26);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Explicit vertical scrollbar.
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

            // Empty state hint inside Viewport.
            var emptyGo = CreateUiObject("EmptyHint", viewportRt, uiLayer, out var emptyRt);
            StretchWithPadding(emptyRt, 40f, 40f, 40f, 40f);
            emptyHintText = emptyGo.AddComponent<Text>();
            emptyHintText.text = "暂无对话记录";
            emptyHintText.font = currentFont;
            emptyHintText.fontSize = 30;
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
            lastSafeArea = Screen.safeArea;

            if (parentRect.width <= 1f || parentRect.height <= 1f)
            {
                modalPanelRect.sizeDelta = new Vector2(ModalWidth, ModalHeight);
                modalPanelRect.anchoredPosition = Vector2.zero;
                return;
            }

            TextArea.GetHorizontalSafeAreaInsets(parentRect.width, out var safeLeft, out var safeRight);
            GetVerticalSafeAreaInsets(parentRect.height, out var safeTop, out var safeBottom);

            var availW = Mathf.Max(MinModalWidth, parentRect.width - safeLeft - safeRight - ModalScreenMarginX);
            var availH = Mathf.Max(MinModalHeight, parentRect.height - safeTop - safeBottom - ModalScreenMarginY);

            modalPanelRect.sizeDelta = new Vector2(
                Mathf.Min(ModalWidth, availW),
                Mathf.Min(ModalHeight, availH));
            modalPanelRect.anchoredPosition = new Vector2(
                (safeLeft - safeRight) * 0.5f,
                (safeBottom - safeTop) * 0.5f);
        }

        private LogCardView BuildStudentCard()
        {
            var uiLayer = contentRect.gameObject.layer;
            var rowGo = CreateUiObject("UIScenarioLog_Student", contentRect, uiLayer, out var rowRt);
            var rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(8, 12, 2, 6);
            rowLayout.spacing = 24f;
            rowLayout.childAlignment = TextAnchor.UpperLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            // Left: Official wide rectangular 10 deg skewed portrait frame (196.5 x 159, Common_FrameBg).
            var frameGo = CreateUiObject("PortraitFrame", rowRt, uiLayer, out var frameRt);
            var frameLe = frameGo.AddComponent<LayoutElement>();
            frameLe.minWidth = PortraitFrameWidth;
            frameLe.preferredWidth = PortraitFrameWidth;
            frameLe.minHeight = PortraitFrameHeight;
            frameLe.preferredHeight = PortraitFrameHeight;
            frameLe.flexibleWidth = 0f;
            frameLe.flexibleHeight = 0f;

            var frameImg = frameGo.AddComponent<UiImage>();
            frameImg.sprite = frameBgSprite ?? bgRadius10Sprite;
            frameImg.type = frameBgSprite != null ? UiImage.Type.Simple : UiImage.Type.Sliced;
            frameImg.color = Color.white;
            frameImg.raycastTarget = false;
            EnsureSkewComponent(frameGo, OfficialSkewDegrees);

            // Clipped portrait viewport matching the 10 deg skewed inner frame.
            var maskGo = CreateUiObject("PortraitMask", frameRt, uiLayer, out var maskRt);
            StretchWithPadding(maskRt, 8f, 8f, 8f, 8f);
            var maskImg = maskGo.AddComponent<UiImage>();
            maskImg.sprite = bgRadius10Sprite;
            maskImg.type = UiImage.Type.Sliced;
            maskImg.color = Color.white;
            maskImg.raycastTarget = false;
            EnsureSkewComponent(maskGo, OfficialSkewDegrees);
            var mask = maskGo.AddComponent<Mask>();
            mask.showMaskGraphic = false;

            var backingGo = CreateUiObject("PortraitBacking", maskRt, uiLayer, out var backingRt);
            StretchFull(backingRt);
            var backingImg = backingGo.AddComponent<UiImage>();
            backingImg.color = MonogramBackingColor;
            backingImg.raycastTarget = false;

            var avatarGo = CreateUiObject("AvatarImage", maskRt, uiLayer, out var avatarRt);
            StretchFull(avatarRt);
            var avatarImg = avatarGo.AddComponent<UiImage>();
            avatarImg.color = Color.white;
            avatarImg.preserveAspect = true;
            avatarImg.raycastTarget = false;
            var aspectFitter = avatarGo.AddComponent<AspectRatioFitter>();
            aspectFitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            avatarGo.SetActive(false);

            var monogramGo = CreateUiObject("Monogram", maskRt, uiLayer, out var monogramRt);
            StretchFull(monogramRt);
            var monogramText = CreateStyledText(
                monogramGo,
                string.Empty,
                48,
                FontStyle.Bold,
                Color.white,
                TextAnchor.MiddleCenter,
                1.0f);
            monogramText.horizontalOverflow = HorizontalWrapMode.Overflow;
            monogramText.verticalOverflow = VerticalWrapMode.Overflow;
            managedCardTexts.Add(monogramText);

            // Right: Official dual-layer 10 deg skewed speech bubble (#F1F1F1 under + #FFFFFF top + rotated Common_Line_Dot arrow).
            var bubbleGo = CreateUiObject("SpeechBubble", rowRt, uiLayer, out var bubbleRt);
            var bubbleLe = bubbleGo.AddComponent<LayoutElement>();
            bubbleLe.minWidth = 0f;
            bubbleLe.minHeight = PortraitFrameHeight;
            bubbleLe.flexibleWidth = 1f;

            // Layer 1: #F1F1F1 bottom backing layer offset slightly downward.
            var underGo = CreateUiObject("BubbleUnderLayer", bubbleRt, uiLayer, out var underRt);
            underRt.anchorMin = Vector2.zero;
            underRt.anchorMax = Vector2.one;
            underRt.pivot = new Vector2(0.5f, 0.5f);
            underRt.offsetMin = new Vector2(0f, -6f);
            underRt.offsetMax = new Vector2(0f, -2f);
            var underImg = underGo.AddComponent<UiImage>();
            underImg.sprite = bgRadius10Sprite;
            underImg.type = UiImage.Type.Sliced;
            underImg.color = StudentBubbleUnderColor;
            underImg.raycastTarget = false;
            EnsureSkewComponent(underGo, OfficialSkewDegrees);
            var underLe = underGo.AddComponent<LayoutElement>();
            underLe.ignoreLayout = true;

            // Official Talk_Arrow pointer: Common_Line_Dot rotated Z 45 deg (#F5F5F5).
            var arrowGo = CreateUiObject("Talk_Arrow", bubbleRt, uiLayer, out var arrowRt);
            arrowRt.anchorMin = new Vector2(0f, 1f);
            arrowRt.anchorMax = new Vector2(0f, 1f);
            arrowRt.pivot = new Vector2(0.5f, 0.5f);
            arrowRt.sizeDelta = new Vector2(28f, 28f);
            arrowRt.anchoredPosition = new Vector2(5f, -52f);
            arrowRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            var arrowImg = arrowGo.AddComponent<UiImage>();
            arrowImg.sprite = lineDotSprite;
            arrowImg.type = lineDotSprite != null ? UiImage.Type.Sliced : UiImage.Type.Simple;
            arrowImg.color = StudentBubbleArrowColor;
            arrowImg.raycastTarget = false;
            var arrowLe = arrowGo.AddComponent<LayoutElement>();
            arrowLe.ignoreLayout = true;

            // Layer 2: #FFFFFF main white card surface.
            var topGo = CreateUiObject("BubbleTopLayer", bubbleRt, uiLayer, out var topRt);
            StretchFull(topRt);
            var topImg = topGo.AddComponent<UiImage>();
            topImg.sprite = bgRadius10Sprite;
            topImg.type = UiImage.Type.Sliced;
            topImg.color = StudentBubbleTopColor;
            topImg.raycastTarget = false;
            EnsureSkewComponent(topGo, OfficialSkewDegrees);
            var topLe = topGo.AddComponent<LayoutElement>();
            topLe.ignoreLayout = true;

            // Bubble content horizontal layout: text column + unskewed right circular speaker button.
            var bubbleLayout = bubbleGo.AddComponent<HorizontalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(36, 26, 20, 22);
            bubbleLayout.spacing = 18f;
            bubbleLayout.childAlignment = TextAnchor.MiddleLeft;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childForceExpandWidth = false;
            bubbleLayout.childForceExpandHeight = false;

            var textColGo = CreateUiObject("TextColumn", bubbleRt, uiLayer, out var textColRt);
            var textColLe = textColGo.AddComponent<LayoutElement>();
            textColLe.minWidth = 0f;
            textColLe.flexibleWidth = 1f;
            var textColLayout = textColGo.AddComponent<VerticalLayoutGroup>();
            textColLayout.spacing = 10f;
            textColLayout.childAlignment = TextAnchor.UpperLeft;
            textColLayout.childControlWidth = true;
            textColLayout.childControlHeight = true;
            textColLayout.childForceExpandWidth = true;
            textColLayout.childForceExpandHeight = false;

            // Official student name only (36px Bold #37393C).
            var nameGo = CreateUiObject("SpeakerName", textColRt, uiLayer, out _);
            var nameText = CreateStyledText(
                nameGo,
                string.Empty,
                36,
                FontStyle.Bold,
                StudentTextColor,
                TextAnchor.MiddleLeft,
                1.05f);
            managedCardTexts.Add(nameText);

            // Dialogue body (31px Bold #37393C).
            var bodyGo = CreateUiObject("DialogueBody", textColRt, uiLayer, out _);
            var bodyText = CreateStyledText(
                bodyGo,
                string.Empty,
                31,
                FontStyle.Bold,
                StudentTextColor,
                TextAnchor.UpperLeft,
                1.32f);
            managedCardTexts.Add(bodyText);

            var card = new LogCardView
            {
                CardType = EntryType.Character,
                Root = rowGo,
                RootRect = rowRt,
                SpeakerNameText = nameText,
                BodyText = bodyText,
                MonogramText = monogramText,
                PortraitBackingImage = backingImg,
                AvatarImage = avatarImg,
                AvatarAspectFitter = aspectFitter
            };

            AttachCircularVoiceButton(bubbleRt, card);
            return card;
        }

        private LogCardView BuildSenseiCard()
        {
            var uiLayer = contentRect.gameObject.layer;
            var rowGo = CreateUiObject("UIScenarioLog_Sensei", contentRect, uiLayer, out var rowRt);
            var rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(204, 18, 2, 6);
            rowLayout.childAlignment = TextAnchor.UpperRight;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = false;

            var bubbleGo = CreateUiObject("SenseiBubble", rowRt, uiLayer, out var bubbleRt);

            // Right-pointing Talk_Arrow: Common_Line_Dot rotated Z 45 deg (#334B65).
            var arrowGo = CreateUiObject("Talk_Arrow", bubbleRt, uiLayer, out var arrowRt);
            arrowRt.anchorMin = new Vector2(1f, 1f);
            arrowRt.anchorMax = new Vector2(1f, 1f);
            arrowRt.pivot = new Vector2(0.5f, 0.5f);
            arrowRt.sizeDelta = new Vector2(28f, 28f);
            arrowRt.anchoredPosition = new Vector2(6f, -48f);
            arrowRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            var arrowImg = arrowGo.AddComponent<UiImage>();
            arrowImg.sprite = lineDotSprite;
            arrowImg.type = lineDotSprite != null ? UiImage.Type.Sliced : UiImage.Type.Simple;
            arrowImg.color = SenseiCardBgColor;
            arrowImg.raycastTarget = false;
            var arrowLe = arrowGo.AddComponent<LayoutElement>();
            arrowLe.ignoreLayout = true;

            // Dual-layer 10 deg skewed deep-blue card (#334B65 body + #426487 clipped top bar).
            var cardVisualGo = CreateUiObject("SenseiCardVisual", bubbleRt, uiLayer, out var cardVisualRt);
            StretchFull(cardVisualRt);
            var cardVisualImg = cardVisualGo.AddComponent<UiImage>();
            cardVisualImg.sprite = bgRadius10Sprite;
            cardVisualImg.type = UiImage.Type.Sliced;
            cardVisualImg.color = SenseiCardBgColor;
            cardVisualImg.raycastTarget = false;
            EnsureSkewComponent(cardVisualGo, OfficialSkewDegrees);
            var cardMask = cardVisualGo.AddComponent<Mask>();
            cardMask.showMaskGraphic = true;
            var cardVisualLe = cardVisualGo.AddComponent<LayoutElement>();
            cardVisualLe.ignoreLayout = true;

            var topBarGo = CreateUiObject("SenseiHeaderBar", cardVisualRt, uiLayer, out var topBarRt);
            topBarRt.anchorMin = new Vector2(0f, 1f);
            topBarRt.anchorMax = new Vector2(1f, 1f);
            topBarRt.pivot = new Vector2(0.5f, 1f);
            topBarRt.offsetMin = new Vector2(-32f, -64f);
            topBarRt.offsetMax = new Vector2(32f, 0f);
            var topBarImg = topBarGo.AddComponent<UiImage>();
            topBarImg.color = SenseiHeaderBarColor;
            topBarImg.raycastTarget = false;

            var bubbleLayout = bubbleGo.AddComponent<VerticalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(34, 28, 12, 20);
            bubbleLayout.spacing = 16f;
            bubbleLayout.childAlignment = TextAnchor.UpperLeft;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childForceExpandWidth = true;
            bubbleLayout.childForceExpandHeight = false;

            // White title ("老师" / MainControl.PlayerCallName, 36px Bold #FFFFFF).
            var nameGo = CreateUiObject("SenseiName", bubbleRt, uiLayer, out _);
            var nameLe = nameGo.AddComponent<LayoutElement>();
            nameLe.minHeight = 44f;
            var nameText = CreateStyledText(
                nameGo,
                MainControl.PlayerCallName,
                36,
                FontStyle.Bold,
                Color.white,
                TextAnchor.MiddleLeft,
                1.0f);
            managedCardTexts.Add(nameText);

            var bodyRowGo = CreateUiObject("SenseiBodyRow", bubbleRt, uiLayer, out var bodyRowRt);
            var bodyRowLayout = bodyRowGo.AddComponent<HorizontalLayoutGroup>();
            bodyRowLayout.spacing = 18f;
            bodyRowLayout.childAlignment = TextAnchor.MiddleLeft;
            bodyRowLayout.childControlWidth = true;
            bodyRowLayout.childControlHeight = true;
            bodyRowLayout.childForceExpandWidth = false;
            bodyRowLayout.childForceExpandHeight = false;

            // Light gray-white choice text (33px #E6EBF3).
            var bodyGo = CreateUiObject("SenseiBody", bodyRowRt, uiLayer, out _);
            var bodyLe = bodyGo.AddComponent<LayoutElement>();
            bodyLe.minWidth = 0f;
            bodyLe.flexibleWidth = 1f;
            var bodyText = CreateStyledText(
                bodyGo,
                string.Empty,
                33,
                FontStyle.Normal,
                SenseiBodyTextColor,
                TextAnchor.UpperLeft,
                1.32f);
            managedCardTexts.Add(bodyText);

            var card = new LogCardView
            {
                CardType = EntryType.Choice,
                Root = rowGo,
                RootRect = rowRt,
                SpeakerNameText = nameText,
                BodyText = bodyText
            };

            AttachCircularVoiceButton(bodyRowRt, card);
            return card;
        }

        private LogCardView BuildSystemCard()
        {
            var uiLayer = contentRect.gameObject.layer;
            var cardGo = CreateUiObject("UIScenarioLog_System", contentRect, uiLayer, out var cardRt);

            // Deep blue #2C4564 10 deg skewed horizontal bar.
            var bgGo = CreateUiObject("SystemBarBg", cardRt, uiLayer, out var bgRt);
            StretchFull(bgRt);
            var bgImg = bgGo.AddComponent<UiImage>();
            bgImg.sprite = bgRadius10Sprite;
            bgImg.type = UiImage.Type.Sliced;
            bgImg.color = SystemBarBgColor;
            bgImg.raycastTarget = false;
            EnsureSkewComponent(bgGo, OfficialSkewDegrees);
            var bgLe = bgGo.AddComponent<LayoutElement>();
            bgLe.ignoreLayout = true;

            var cardLayout = cardGo.AddComponent<HorizontalLayoutGroup>();
            cardLayout.padding = new RectOffset(36, 26, 20, 20);
            cardLayout.spacing = 18f;
            cardLayout.childAlignment = TextAnchor.MiddleLeft;
            cardLayout.childControlWidth = true;
            cardLayout.childControlHeight = true;
            cardLayout.childForceExpandWidth = false;
            cardLayout.childForceExpandHeight = false;

            // Pure white italic narration text (33px Italic #FFFFFF).
            var bodyGo = CreateUiObject("SystemBody", cardRt, uiLayer, out _);
            var bodyLe = bodyGo.AddComponent<LayoutElement>();
            bodyLe.minWidth = 0f;
            bodyLe.flexibleWidth = 1f;
            var bodyText = CreateStyledText(
                bodyGo,
                string.Empty,
                33,
                FontStyle.Italic,
                Color.white,
                TextAnchor.MiddleLeft,
                1.32f);
            managedCardTexts.Add(bodyText);

            var card = new LogCardView
            {
                CardType = EntryType.Narrator,
                Root = cardGo,
                RootRect = cardRt,
                BodyText = bodyText
            };

            AttachCircularVoiceButton(cardRt, card);
            return card;
        }

        private void AttachCircularVoiceButton(Transform parent, LogCardView card)
        {
            var uiLayer = parent.gameObject.layer;
            // Official circular white voice replay button (90 x 91.5, unskewed 0 deg).
            var btnGo = CreateUiObject("VoiceReplayButton", parent, uiLayer, out var btnRt);
            var btnLe = btnGo.AddComponent<LayoutElement>();
            btnLe.minWidth = VoiceCircleWidth;
            btnLe.preferredWidth = VoiceCircleWidth;
            btnLe.minHeight = VoiceCircleHeight;
            btnLe.preferredHeight = VoiceCircleHeight;
            btnLe.flexibleWidth = 0f;
            btnLe.flexibleHeight = 0f;

            var circleImg = btnGo.AddComponent<UiImage>();
            circleImg.sprite = circleBtnSprite ?? pillSprite;
            circleImg.type = circleBtnSprite != null ? UiImage.Type.Simple : UiImage.Type.Sliced;
            circleImg.preserveAspect = circleBtnSprite != null;
            circleImg.color = Color.white;
            circleImg.raycastTarget = true;

            var btn = btnGo.AddComponent<Button>();
            btn.targetGraphic = circleImg;
            btn.transition = Selectable.Transition.ColorTint;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            var cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(0.93f, 0.97f, 1f, 1f);
            cb.pressedColor = new Color(0.84f, 0.91f, 0.98f, 1f);
            cb.selectedColor = Color.white;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;

            // Inner speaker icon (Common_Option_Sound_Full, 64.5 x 48, unskewed).
            var iconGo = CreateUiObject("SoundIcon", btnRt, uiLayer, out var iconRt);
            iconRt.anchorMin = new Vector2(0.5f, 0.5f);
            iconRt.anchorMax = new Vector2(0.5f, 0.5f);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.sizeDelta = new Vector2(VoiceIconWidth, VoiceIconHeight);
            iconRt.anchoredPosition = Vector2.zero;

            var iconImg = iconGo.AddComponent<UiImage>();
            iconImg.sprite = soundIconSprite;
            iconImg.color = VoiceIconIdleColor;
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;

            var capturedCard = card;
            btn.onClick.AddListener(() => OnVoiceReplayButtonClicked(capturedCard));

            card.VoiceButtonRoot = btnGo;
            card.VoiceButton = btn;
            card.VoiceCircleImage = circleImg;
            card.VoiceIconImage = iconImg;
            card.VoiceIconRect = iconRt;

            btnGo.SetActive(false);
        }

        private void OnVoiceReplayButtonClicked(LogCardView card)
        {
            if (card == null || card.BoundVoiceClip == null)
            {
                return;
            }

            var sf = ResolveSoundFactory();
            if (sf == null)
            {
                return;
            }

            sf.ReplayVoiceClip(card.BoundVoiceClip);
            RefreshVoiceReplayButtonVisuals(force: true);
        }

        private void RefreshVoiceReplayButtonVisuals(bool force)
        {
            var sf = ResolveSoundFactory();
            var activeClip = sf != null ? sf.ActiveReplayVoiceClip : null;

            // Animate pulse while any voice clip is actively replaying; otherwise only update on state change.
            if (!force && activeClip == null && lastRenderedReplayClip == null)
            {
                return;
            }

            lastRenderedReplayClip = activeClip;
            var pulsePhase = activeClip != null ? (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 7.5f)) : 0f;

            for (var i = 0; i < activeCards.Count; i++)
            {
                var card = activeCards[i];
                if (card == null || card.VoiceButtonRoot == null || !card.VoiceButtonRoot.activeSelf)
                {
                    continue;
                }

                var isPlaying = activeClip != null && card.BoundVoiceClip == activeClip;
                ApplyVoiceReplayButtonVisual(card, isPlaying, pulsePhase);
            }
        }

        private static void ApplyVoiceReplayButtonVisual(LogCardView card, bool isPlaying, float pulsePhase = 0f)
        {
            if (card == null) return;

            if (isPlaying)
            {
                if (card.VoiceCircleImage != null)
                {
                    card.VoiceCircleImage.color = Color.Lerp(Color.white, VoiceCirclePlayingTint, 0.55f + 0.45f * pulsePhase);
                }
                if (card.VoiceIconImage != null)
                {
                    var brightSky = Color.Lerp(VoiceIconPlayingColor, Color.white, 0.18f * pulsePhase);
                    card.VoiceIconImage.color = brightSky;
                }
                if (card.VoiceIconRect != null)
                {
                    var scale = 1f + 0.08f * pulsePhase;
                    card.VoiceIconRect.localScale = new Vector3(scale, scale, 1f);
                }
            }
            else
            {
                if (card.VoiceCircleImage != null)
                {
                    card.VoiceCircleImage.color = Color.white;
                }
                if (card.VoiceIconImage != null)
                {
                    card.VoiceIconImage.color = VoiceIconIdleColor;
                }
                if (card.VoiceIconRect != null)
                {
                    card.VoiceIconRect.localScale = Vector3.one;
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
            uiText.font = currentFont != null ? currentFont : ResolveFallbackFont();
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

        private void BindStudentPortraitAsync(LogCardView card, string speakerId, string speakerName)
        {
            if (card == null) return;

            // Immediately show crisp monogram fallback with zero main-thread I/O blocking.
            ShowMonogramFallback(card, speakerName);

            if (string.IsNullOrWhiteSpace(speakerId))
            {
                return;
            }

            EnsureAvatarIndex();
            if (avatarRelativePathIndex.Count == 0 || string.IsNullOrEmpty(indexedLocalDataPath))
            {
                return;
            }

            var trimmedId = speakerId.Trim();
            var assetName = characterAssetResolver?.Invoke(trimmedId);
            var relativeSubPath = FindAvatarRelativePath(assetName, trimmedId);
            if (string.IsNullOrEmpty(relativeSubPath))
            {
                return;
            }

            if (!SafePathResolver.TryResolveUnderRoot(
                    indexedLocalDataPath,
                    relativeSubPath,
                    out var requestUri,
                    out _,
                    out _))
            {
                return;
            }

            if (avatarSpriteCache.TryGetValue(requestUri, out var cachedSprite))
            {
                if (cachedSprite != null)
                {
                    RuntimeAssetRegistry.Shared.TouchKey(AvatarAssetScope, requestUri);
                    ApplyAvatarToCard(card, cachedSprite);
                }
                return;
            }

            if (avatarFailedUris.Contains(requestUri))
            {
                return;
            }

            if (!pendingAvatarWaiters.TryGetValue(requestUri, out var waiters))
            {
                waiters = new List<AvatarBindWaiter>(2);
                pendingAvatarWaiters[requestUri] = waiters;
            }

            waiters.Add(new AvatarBindWaiter
            {
                Card = card,
                BindVersion = card.BindVersion
            });

            if (queuedOrLoadingAvatarUris.Add(requestUri))
            {
                avatarLoadQueue.Enqueue(requestUri);
                PumpAvatarLoadWorkers();
            }
        }

        private void PumpAvatarLoadWorkers()
        {
            if (!gameObject.activeInHierarchy)
            {
                return;
            }

            while (activeAvatarLoaderCount < MaxConcurrentAvatarLoads && avatarLoadQueue.Count > 0)
            {
                var uri = avatarLoadQueue.Dequeue();
                activeAvatarLoaderCount++;
                StartCoroutine(LoadAvatarTextureRoutine(uri));
            }
        }

        private IEnumerator LoadAvatarTextureRoutine(string requestUri)
        {
            var capturedScopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AvatarAssetScope);
            Sprite resolvedSprite = null;

            using (var request = UnityWebRequestTexture.GetTexture(requestUri, nonReadable: true))
            {
                inFlightAvatarRequests.Add(request);
                yield return request.SendWebRequest();
                inFlightAvatarRequests.Remove(request);

                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AvatarAssetScope, capturedScopeVersion))
                {
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        var staleTex = DownloadHandlerTexture.GetContent(request);
                        RuntimeAssetRegistry.DestroyUnityObject(staleTex);
                    }
                    activeAvatarLoaderCount = Mathf.Max(0, activeAvatarLoaderCount - 1);
                    yield break;
                }

                if (request.result == UnityWebRequest.Result.Success)
                {
                    var tex = DownloadHandlerTexture.GetContent(request);
                    if (tex != null)
                    {
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.filterMode = FilterMode.Bilinear;
                        resolvedSprite = Sprite.Create(
                            tex,
                            new Rect(0f, 0f, tex.width, tex.height),
                            new Vector2(0.5f, 0.5f),
                            100f);

                        var handle = new AvatarAssetHandle
                        {
                            Sprite = resolvedSprite,
                            Texture = tex
                        };
                        RuntimeAssetRegistry.Shared.RegisterOrReplaceHandle(AvatarAssetScope, requestUri, handle);
                        avatarSpriteCache[requestUri] = resolvedSprite;
                    }
                    else
                    {
                        avatarFailedUris.Add(requestUri);
                    }
                }
                else
                {
                    avatarFailedUris.Add(requestUri);
                }
            }

            queuedOrLoadingAvatarUris.Remove(requestUri);

            if (pendingAvatarWaiters.TryGetValue(requestUri, out var waiters))
            {
                pendingAvatarWaiters.Remove(requestUri);
                if (resolvedSprite != null)
                {
                    for (var i = 0; i < waiters.Count; i++)
                    {
                        var waiter = waiters[i];
                        if (waiter.Card != null &&
                            waiter.Card.Root != null &&
                            waiter.Card.BindVersion == waiter.BindVersion)
                        {
                            ApplyAvatarToCard(waiter.Card, resolvedSprite);
                        }
                    }
                }
            }

            activeAvatarLoaderCount = Mathf.Max(0, activeAvatarLoaderCount - 1);
            PumpAvatarLoadWorkers();
        }

        private static void ShowMonogramFallback(LogCardView card, string speakerName)
        {
            if (card.PortraitBackingImage != null)
            {
                card.PortraitBackingImage.color = MonogramBackingColor;
            }
            if (card.AvatarImage != null)
            {
                card.AvatarImage.sprite = null;
                card.AvatarImage.gameObject.SetActive(false);
            }
            if (card.MonogramText != null)
            {
                card.MonogramText.text = ExtractMonogram(speakerName);
                card.MonogramText.gameObject.SetActive(true);
            }
        }

        private static void ApplyAvatarToCard(LogCardView card, Sprite avatarSprite)
        {
            if (card == null || avatarSprite == null) return;

            if (card.PortraitBackingImage != null)
            {
                card.PortraitBackingImage.color = PortraitBackingColor;
            }
            if (card.MonogramText != null)
            {
                card.MonogramText.gameObject.SetActive(false);
            }
            if (card.AvatarImage != null)
            {
                card.AvatarImage.sprite = avatarSprite;
                card.AvatarImage.gameObject.SetActive(true);
            }
            if (card.AvatarAspectFitter != null && avatarSprite.rect.height > 0f)
            {
                card.AvatarAspectFitter.aspectRatio = avatarSprite.rect.width / avatarSprite.rect.height;
            }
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
            avatarRelativePathIndex.Clear();
            ClearAvatarCache();

            if (string.IsNullOrEmpty(normalizedDataPath))
            {
                return;
            }

            // Support both Data/Image/Avatar (project asset layout) and Data/Avatar (custom override).
            IndexAvatarDirectory(normalizedDataPath, "Image/Avatar");
            IndexAvatarDirectory(normalizedDataPath, "Avatar");
        }

        private void IndexAvatarDirectory(string localRoot, string relativeDir)
        {
            if (!SafePathResolver.TryResolveLocalFileUnderRoot(localRoot, relativeDir, out var directoryPath, out _))
            {
                return;
            }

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

                    var fileName = Path.GetFileName(filePath);
                    var key = Path.GetFileNameWithoutExtension(filePath);
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(fileName))
                    {
                        avatarRelativePathIndex[key] = $"{relativeDir}/{fileName}";
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[DialogueLog] Failed to index avatar directory '{directoryPath}': {e.Message}");
            }
        }

        private string FindAvatarRelativePath(string assetName, string speakerId)
        {
            if (!string.IsNullOrWhiteSpace(assetName))
            {
                var match = FindAvatarRelativePathForToken(assetName.Trim());
                if (!string.IsNullOrEmpty(match))
                {
                    return match;
                }
            }

            if (!string.IsNullOrWhiteSpace(speakerId))
            {
                var match = FindAvatarRelativePathForToken(speakerId.Trim());
                if (!string.IsNullOrEmpty(match))
                {
                    return match;
                }
            }

            return null;
        }

        private string FindAvatarRelativePathForToken(string rawToken)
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
                if (TryLookupAvatarCandidate(candidates[i], out var relPath))
                {
                    return relPath;
                }
            }

            return null;
        }

        private bool TryLookupAvatarCandidate(string baseName, out string relativeSubPath)
        {
            if (string.IsNullOrEmpty(baseName))
            {
                relativeSubPath = null;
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
                if (avatarRelativePathIndex.TryGetValue(patterns[i], out relativeSubPath))
                {
                    return true;
                }
            }

            relativeSubPath = null;
            return false;
        }

        private void ClearAvatarCache()
        {
            StopAllCoroutines();
            for (var i = 0; i < inFlightAvatarRequests.Count; i++)
            {
                var req = inFlightAvatarRequests[i];
                if (req != null)
                {
                    req.Abort();
                    req.Dispose();
                }
            }
            inFlightAvatarRequests.Clear();
            activeAvatarLoaderCount = 0;

            avatarLoadQueue.Clear();
            queuedOrLoadingAvatarUris.Clear();
            pendingAvatarWaiters.Clear();
            avatarSpriteCache.Clear();
            avatarFailedUris.Clear();

            RuntimeAssetRegistry.Shared.ClearScope(AvatarAssetScope);
        }

        private static string NormalizeLocalDirectoryPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || SafePathResolver.IsHttpRoot(rawPath))
            {
                return string.Empty;
            }

            return SafePathResolver.StripFileUriPrefix(rawPath);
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

        private void EnsureSpritesLoaded()
        {
            if (popupBgSprite == null) popupBgSprite = LoadOwnedSprite(OfficialPopupBgResourceName, PopupBgBorder);
            if (bgRadius20Sprite == null) bgRadius20Sprite = LoadOwnedSprite(OfficialPopupBg20ResourceName, PopupBg20Border);
            if (bgRadius10Sprite == null) bgRadius10Sprite = LoadOwnedSprite(OfficialPopupBg10ResourceName, PopupBg10Border);
            if (listInboxSprite == null) listInboxSprite = LoadOwnedSprite(OfficialListInboxResourceName, ListInboxBorder);
            if (closeIconSprite == null) closeIconSprite = LoadOwnedSprite(OfficialCloseIconResourceName, Vector4.zero);
            if (frameBgSprite == null) frameBgSprite = LoadOwnedSprite(OfficialFrameBgResourceName, Vector4.zero);
            if (lineDotSprite == null) lineDotSprite = LoadOwnedSprite(OfficialLineDotResourceName, LineDotBorder);
            if (circleBtnSprite == null) circleBtnSprite = LoadOwnedSprite(OfficialCircleBtnResourceName, Vector4.zero);
            if (soundIconSprite == null) soundIconSprite = LoadOwnedSprite(OfficialSoundIconResourceName, Vector4.zero);

            if (pillSprite == null)
            {
                CreateRoundedSprite(32, 14, false, out pillSprite, out pillTexture);
            }
        }

        private Sprite LoadOwnedSprite(string resourceName, Vector4 border)
        {
            var tex = Resources.Load<Texture2D>(resourceName);
            if (tex == null) return null;

            var clamped = border;
            if (clamped.x + clamped.z >= tex.width)
            {
                clamped.x = 0f;
                clamped.z = 0f;
            }
            if (clamped.y + clamped.w >= tex.height)
            {
                clamped.y = 0f;
                clamped.w = 0f;
            }

            var sprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                clamped);

            ownedRuntimeSprites.Add(sprite);
            return sprite;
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

        private static void GetVerticalSafeAreaInsets(float canvasHeight, out float topInset, out float bottomInset)
        {
            topInset = 0f;
            bottomInset = 0f;
            var sh = Screen.height;
            if (sh <= 0 || canvasHeight <= 0f)
            {
                return;
            }

            var safe = Screen.safeArea;
            if (safe.height <= 0f || (safe.yMin <= 0.5f && safe.yMax >= sh - 0.5f))
            {
                return;
            }

            bottomInset = Mathf.Max(0f, (safe.yMin / sh) * canvasHeight);
            topInset = Mathf.Max(0f, ((sh - safe.yMax) / sh) * canvasHeight);
        }

        private static void EnsureSkewComponent(GameObject go, float degrees)
        {
            if (go == null) return;
            var skew = go.GetComponent<UiSkewEffect>() ?? go.AddComponent<UiSkewEffect>();
            skew.SkewDegrees = degrees;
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
            barRt.sizeDelta = new Vector2(28f, 4f);
            barRt.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

            var barImg = barGo.AddComponent<UiImage>();
            barImg.color = CloseIconNormalColor;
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

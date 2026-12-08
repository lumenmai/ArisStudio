using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using UIImage = UnityEngine.UI.Image;

namespace ArisStudio.Sound
{
    public class SoundFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;

        public Bgm bgm;
        public SoundEffect se;
        public Voice voice;

        private string bgmDataPath, soundEffectDataPath, voiceDataPath, ambienceDataPath;
        public string VoiceDataPath => voiceDataPath;
        public bool IsVoiceBusy => l2dVoiceCoroutine != null || (voice != null && voice.IsPlaying && !voice.IsLooping);
        public AudioClip LastPlayedVoiceClip { get; private set; }
        public string LastPlayedVoiceId { get; private set; }
        public int LastPlayedVoiceBeatToken { get; private set; }
        public event Action<AudioClip, int> OnVoicePlayed;

        private bool isReplayingVoiceClip;
        public bool IsReplayingVoice
        {
            get
            {
                if (!isReplayingVoiceClip) return false;
                var source = GetVoiceAudioSource(createIfMissing: false);
                if (source == null || !source.isPlaying)
                {
                    isReplayingVoiceClip = false;
                    return false;
                }
                return true;
            }
        }

        public AudioClip ActiveReplayVoiceClip
        {
            get
            {
                if (!IsReplayingVoice) return null;
                var source = GetVoiceAudioSource(createIfMissing: false);
                return source != null ? source.clip : null;
            }
        }

        private struct BgmLoopRange
        {
            public readonly float startSec;
            public readonly float endSec;

            public BgmLoopRange(float startSec, float endSec)
            {
                this.startSec = startSec;
                this.endSec = endSec;
            }
        }

        readonly Dictionary<string, AudioClip> bgmList = new Dictionary<string, AudioClip>();
        readonly Dictionary<string, AudioClip> soundEffectList = new Dictionary<string, AudioClip>();
        readonly Dictionary<string, AudioClip> voiceList = new Dictionary<string, AudioClip>();
        readonly Dictionary<string, AudioClip> ambienceList = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, BgmLoopRange> bgmLoopPoints = new Dictionary<string, BgmLoopRange>();

        private bool hasSavedL2dBgm;
        private AudioClip savedL2dBgmClip;
        private bool savedL2dBgmWasPlaying;
        private float savedL2dBgmVolume = 1f;
        private bool savedL2dBgmHasLoop;
        private float savedL2dBgmLoopStart;
        private float savedL2dBgmLoopEnd;

        // Optional BGM voice auto-ducking (default off to match official snapshots)
        private const float BgmDuckAttackSeconds = 0.20f;
        private const float BgmDuckReleaseSeconds = 0.35f;
        private bool bgmDuckEnabled;
        private float bgmDuckFactor = 0.55f;
        private float bgmDuckCurrentScale = 1f;

        // Independent Ambience dual-source crossfade track (unaffected by SE stop)
        private AudioSource ambiencePrimarySource;
        private AudioSource ambienceSecondarySource;
        private int ambienceActiveSlot;
        private float ambienceVolume = 1f;
        private float ambienceClipVolume = 1f;
        private float ambienceFadeScale = 1f;
        private bool ambienceIsFadingOut;
        private float ambienceFadeOutElapsed;
        private float ambienceFadeOutDuration;
        private float ambienceFadeOutStartScale;
        private Coroutine ambienceFadeCoroutine;
        private Coroutine ambienceVolCoroutine;
        private Coroutine ambienceLoadCoroutine;
        private int ambienceRequestVersion;
        private int ambienceVolVersion;
        private int ambienceSessionVersion;
        private bool hasL2dBgmBaselineVolume;
        private float l2dBgmBaselineVolume = 0.3f;
        private int l2dBgmRequestVersion;
        private Coroutine l2dBgmCoroutine;
        private int l2dVoiceRequestVersion;
        private Coroutine l2dVoiceCoroutine;
        private int l2dSfxSessionVersion;
        private sealed class FxAudioChannel
        {
            public AudioSource source;
            public float channelVolume = 1f;
        }
        private readonly Dictionary<string, FxAudioChannel> fxAudioChannels =
            new Dictionary<string, FxAudioChannel>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AudioClip> fxClipCache =
            new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> activeFxRequestVersions =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int fxAudioSessionVersion;
        private int fxAudioRequestCounter;
        private float lastAppliedFxEffectiveScale = -1f;
        private const string MasterVolumePrefKey = "ArisStudio.MasterVolume";
        private const string MasterMutePrefKey = "ArisStudio.MasterMute";
        private const string BgmVolumePrefKey = "ArisStudio.BgmVolume";
        private const string BgmMutePrefKey = "ArisStudio.BgmMute";
        private const string SeVolumePrefKey = "ArisStudio.SeVolume";
        private const string SeMutePrefKey = "ArisStudio.SeMute";
        private const string VoiceVolumePrefKey = "ArisStudio.VoiceVolume";
        private const string VoiceMutePrefKey = "ArisStudio.VoiceMute";

        private static bool sharedAudioPrefsLoaded;
        private static float masterVolume = 1f;
        private static bool masterMuted;
        private static bool bgmMuted;
        private static bool seMuted;
        private static bool voiceMuted;

        public static float MasterVolume
        {
            get
            {
                EnsureSharedAudioPrefsLoaded();
                return masterVolume;
            }
        }

        public static bool MasterMuted
        {
            get
            {
                EnsureSharedAudioPrefsLoaded();
                return masterMuted;
            }
        }

        public static bool BgmMuted
        {
            get
            {
                EnsureSharedAudioPrefsLoaded();
                return bgmMuted;
            }
        }

        public static bool SeMuted
        {
            get
            {
                EnsureSharedAudioPrefsLoaded();
                return seMuted;
            }
        }

        public static bool VoiceMuted
        {
            get
            {
                EnsureSharedAudioPrefsLoaded();
                return voiceMuted;
            }
        }

        private sealed class MuteButtonUi
        {
            public Button button;
            public UIImage background;
            public Text label;
        }

        private Coroutine bgmCommandFadeCoroutine;
        private int bgmCommandFadeVersion;
        private Coroutine endingBgmFadeCoroutine;
        private int endingBgmFadeVersion;

        private bool soundSettingsUiBuilt;
        private bool isRestoringUi;
        private Slider masterSlider;
        private Text masterValueText;
        private MuteButtonUi masterMuteButton;
        private MuteButtonUi bgmMuteButton;
        private MuteButtonUi seMuteButton;
        private MuteButtonUi voiceMuteButton;

        private const string UiClickSfxFileName = "UI_Button_Touch.wav";
        private string cachedUiClickSfxDataPath;
        private bool hasCheckedUiClickSfx;
        private bool hasLocalUiClickSfx;
        private SelectButton cachedSelectButton;

        private void Awake()
        {
            EnsureSharedAudioPrefsLoaded();
            EnsureVoice();
        }

        private void Start()
        {
            SetupSoundSettingsUI();
            RefreshAllVolumes();
        }

        private void Update()
        {
            UpdateBgmDucking();
            UpdateAmbienceFadeOut();

            if (fxAudioChannels.Count == 0) return;

            var effectiveScale = ComputeEffectiveFxGain(1f);
            if (!Mathf.Approximately(effectiveScale, lastAppliedFxEffectiveScale))
            {
                ApplyFxAudioVolumes();
            }
        }

        private void UpdateBgmDucking()
        {
            if (bgm == null) return;

            if (!bgmDuckEnabled)
            {
                if (!Mathf.Approximately(bgmDuckCurrentScale, 1f))
                {
                    bgmDuckCurrentScale = 1f;
                    bgm.SetDuckScale(1f);
                }
                return;
            }

            var target = IsVoiceBusy ? bgmDuckFactor : 1f;
            if (Mathf.Approximately(bgmDuckCurrentScale, target)) return;

            var span = Mathf.Max(0.01f, 1f - bgmDuckFactor);
            var duration = target < bgmDuckCurrentScale ? BgmDuckAttackSeconds : BgmDuckReleaseSeconds;
            var step = (span / duration) * Time.deltaTime;
            bgmDuckCurrentScale = Mathf.MoveTowards(bgmDuckCurrentScale, target, step);
            bgm.SetDuckScale(bgmDuckCurrentScale);
        }

        private static void EnsureSharedAudioPrefsLoaded()
        {
            if (sharedAudioPrefsLoaded) return;
            sharedAudioPrefsLoaded = true;

            masterVolume = PlayerPrefs.HasKey(MasterVolumePrefKey)
                ? Mathf.Clamp01(PlayerPrefs.GetFloat(MasterVolumePrefKey))
                : 1f;
            masterMuted = PlayerPrefs.HasKey(MasterMutePrefKey) && PlayerPrefs.GetInt(MasterMutePrefKey) != 0;
            bgmMuted = PlayerPrefs.HasKey(BgmMutePrefKey) && PlayerPrefs.GetInt(BgmMutePrefKey) != 0;
            seMuted = PlayerPrefs.HasKey(SeMutePrefKey) && PlayerPrefs.GetInt(SeMutePrefKey) != 0;
            voiceMuted = PlayerPrefs.HasKey(VoiceMutePrefKey) && PlayerPrefs.GetInt(VoiceMutePrefKey) != 0;
        }

        public static float ComputeEffectiveGain(float logicalVolume, bool channelMuted)
        {
            EnsureSharedAudioPrefsLoaded();
            if (masterMuted || channelMuted) return 0f;
            return Mathf.Clamp01(logicalVolume * masterVolume);
        }

        public static float ComputeEffectiveBgmGain(float logicalVolume)
        {
            EnsureSharedAudioPrefsLoaded();
            return ComputeEffectiveGain(logicalVolume, bgmMuted);
        }

        public static float ComputeEffectiveSeGain(float logicalVolume)
        {
            EnsureSharedAudioPrefsLoaded();
            return ComputeEffectiveGain(logicalVolume, seMuted);
        }

        public static float ComputeEffectiveVoiceGain(float logicalVolume)
        {
            EnsureSharedAudioPrefsLoaded();
            return ComputeEffectiveGain(logicalVolume, voiceMuted);
        }

        public static float ComputeEffectiveAmbienceGain(float logicalVolume)
        {
            EnsureSharedAudioPrefsLoaded();
            return ComputeEffectiveGain(logicalVolume, false);
        }

        public void RefreshAllVolumes()
        {
            bgm?.ApplyEffectiveVolume();
            se?.ApplyVolumes();
            voice?.ApplyEffectiveVolume();
            ApplyAmbienceVolumes();
            ApplyFxAudioVolumes();
        }

        private void EnsureVoice()
        {
            if (voice != null) return;
            var existing = transform.Find("Voice");
            if (existing != null)
            {
                voice = existing.GetComponent<Voice>();
            }
            if (voice == null)
            {
                var go = existing != null ? existing.gameObject : new GameObject("Voice");
                go.transform.SetParent(transform, false);
                voice = go.GetComponent<Voice>() ?? go.AddComponent<Voice>();
            }
        }

        public void SetSoundDataPath(string rootPath)
        {
            var nextSoundEffectDataPath = Path.Combine(rootPath, "SoundEffect");
            if (!string.Equals(soundEffectDataPath, nextSoundEffectDataPath, StringComparison.Ordinal))
            {
                cachedUiClickSfxDataPath = null;
                hasCheckedUiClickSfx = false;
                hasLocalUiClickSfx = false;
                soundEffectList.Remove(UiClickSfxFileName);
                fxClipCache.Clear();
            }

            bgmDataPath = Path.Combine(rootPath, "Bgm");
            soundEffectDataPath = nextSoundEffectDataPath;
            voiceDataPath = Path.Combine(rootPath, "Voice");
            ambienceDataPath = Path.Combine(rootPath, "Ambience");
        }

        public void Initialize()
        {
            EnsureVoice();
            CancelBgmCommandFade(restoreFadeScale: true);
            CancelEndingBgmFade();
            CancelL2dBgmState();
            CancelL2dVoiceState();
            l2dSfxSessionVersion++;
            StopAllFxAudio();
            ResetAmbienceState();

            bgmDuckEnabled = false;
            bgmDuckFactor = 0.55f;
            bgmDuckCurrentScale = 1f;
            bgm?.SetDuckScale(1f);
            OfflineAudioMixer.SetBgmDucking(false, bgmDuckFactor);

            bgmList.Clear();
            bgmLoopPoints.Clear();
            bgm.Stop();
            bgm.ClearLoopInterval();
            bgm.RefreshVolumeFromSlider();

            soundEffectList.Clear();
            se.ResetState();

            StopReplayVoice();
            LastPlayedVoiceClip = null;
            LastPlayedVoiceId = null;
            voiceList.Clear();
            voice.ResetState();
        }

        #region Settings Sound UI

        private void SetupSoundSettingsUI()
        {
            if (soundSettingsUiBuilt) return;
            if (bgm == null || bgm.vSlider == null || se == null || se.vSlider == null) return;

            var settingSound = bgm.vSlider.transform.parent;
            if (settingSound == null) return;

            EnsureVoice();

            var templateRow = bgm.vSlider.gameObject;
            var bgmLabelText = FindRowLabelText(bgm.vSlider.transform, bgm.vText);
            var seLabelText = FindRowLabelText(se.vSlider.transform, se.vText);
            var buttonSprite = templateRow.transform.Find("Background")?.GetComponent<UIImage>()?.sprite;
            var fallbackFont = bgmLabelText != null ? bgmLabelText.font : null;

            // Clone BgmSetting row twice for Master (top) and Voice (bottom).
            var masterRowGo = Instantiate(templateRow, settingSound);
            masterRowGo.name = "MasterSetting";
            masterSlider = masterRowGo.GetComponent<Slider>();
            var masterLabelText = FindRowLabelText(masterRowGo.transform, null, "BgmV");
            if (masterLabelText != null) masterLabelText.gameObject.name = "MasterLabel";
            masterValueText = FindChildTextByName(masterRowGo.transform, "BgmV");
            if (masterValueText != null) masterValueText.gameObject.name = "MasterV";

            var voiceRowGo = Instantiate(templateRow, settingSound);
            voiceRowGo.name = "VoiceSetting";
            var voiceSlider = voiceRowGo.GetComponent<Slider>();
            var voiceLabelText = FindRowLabelText(voiceRowGo.transform, null, "BgmV");
            if (voiceLabelText != null) voiceLabelText.gameObject.name = "VoiceLabel";
            var voiceValueText = FindChildTextByName(voiceRowGo.transform, "BgmV");
            if (voiceValueText != null) voiceValueText.gameObject.name = "VoiceV";

            // Replace persistent scene-serialized Slider.onValueChanged calls on clones (which point to Bgm.ChangeVolume).
            if (masterSlider != null) masterSlider.onValueChanged = new Slider.SliderEvent();
            if (voiceSlider != null) voiceSlider.onValueChanged = new Slider.SliderEvent();

            // 4 evenly spaced rows + Reset button inside SettingSound (800x720, Y in [-360, +360]).
            ConfigureSoundRowLayout(masterRowGo.transform, masterLabelText, masterValueText, "Master", 235f);
            ConfigureSoundRowLayout(bgm.vSlider.transform, bgmLabelText, bgm.vText, "BGM", 105f);
            ConfigureSoundRowLayout(se.vSlider.transform, seLabelText, se.vText, "SE", -25f);
            ConfigureSoundRowLayout(voiceRowGo.transform, voiceLabelText, voiceValueText, "Voice", -155f);

            masterRowGo.transform.SetSiblingIndex(0);
            bgm.vSlider.transform.SetSiblingIndex(1);
            se.vSlider.transform.SetSiblingIndex(2);
            voiceRowGo.transform.SetSiblingIndex(3);

            var resetButton = CreateResetSoundDefaultsButton(settingSound, buttonSprite, fallbackFont);
            if (resetButton != null)
            {
                resetButton.transform.SetSiblingIndex(4);
                resetButton.onClick.AddListener(ResetSoundDefaults);
            }

            masterMuteButton = CreateMuteButton(masterRowGo.transform, buttonSprite, fallbackFont);
            bgmMuteButton = CreateMuteButton(bgm.vSlider.transform, buttonSprite, fallbackFont);
            seMuteButton = CreateMuteButton(se.vSlider.transform, buttonSprite, fallbackFont);
            voiceMuteButton = CreateMuteButton(voiceRowGo.transform, buttonSprite, fallbackFont);

            isRestoringUi = true;
            try
            {
                if (masterSlider != null) masterSlider.SetValueWithoutNotify(Mathf.Round(MasterVolume * 10f));
                if (masterValueText != null) masterValueText.text = $"{MasterVolume:F1} v";
                voice.BindUI(voiceSlider, voiceValueText);

                UpdateMuteButtonVisual(masterMuteButton, MasterMuted);
                UpdateMuteButtonVisual(bgmMuteButton, BgmMuted);
                UpdateMuteButtonVisual(seMuteButton, SeMuted);
                UpdateMuteButtonVisual(voiceMuteButton, VoiceMuted);
            }
            finally
            {
                isRestoringUi = false;
            }

            if (masterSlider != null) masterSlider.onValueChanged.AddListener(_ => OnMasterSliderChanged());
            if (voiceSlider != null) voiceSlider.onValueChanged.AddListener(_ => voice.ChangeVolume());

            if (masterMuteButton != null) masterMuteButton.button.onClick.AddListener(ToggleMasterMute);
            if (bgmMuteButton != null) bgmMuteButton.button.onClick.AddListener(ToggleBgmMute);
            if (seMuteButton != null) seMuteButton.button.onClick.AddListener(ToggleSeMute);
            if (voiceMuteButton != null) voiceMuteButton.button.onClick.AddListener(ToggleVoiceMute);

            soundSettingsUiBuilt = true;
        }

        private static Text FindRowLabelText(Transform rowTransform, Text excludedText, string excludedName = null)
        {
            if (rowTransform == null) return null;
            var texts = rowTransform.GetComponentsInChildren<Text>(true);
            for (var i = 0; i < texts.Length; i++)
            {
                var t = texts[i];
                if (t == null || t == excludedText) continue;
                if (!string.IsNullOrEmpty(excludedName) && string.Equals(t.gameObject.name, excludedName, StringComparison.Ordinal)) continue;
                if (string.Equals(t.gameObject.name, "MuteButtonText", StringComparison.Ordinal)) continue;
                return t;
            }

            return null;
        }

        private static Text FindChildTextByName(Transform rowTransform, string childName)
        {
            if (rowTransform == null || string.IsNullOrEmpty(childName)) return null;
            var child = rowTransform.Find(childName);
            return child != null ? child.GetComponent<Text>() : null;
        }

        private static void ConfigureSoundRowLayout(Transform rowTransform, Text labelText, Text valueText, string title, float yPos)
        {
            var rowRt = rowTransform as RectTransform;
            if (rowRt != null)
            {
                rowRt.anchorMin = new Vector2(0.5f, 0.5f);
                rowRt.anchorMax = new Vector2(0.5f, 0.5f);
                rowRt.pivot = new Vector2(1f, 0.5f);
                rowRt.sizeDelta = new Vector2(420f, 20f);
                rowRt.anchoredPosition = new Vector2(60f, yPos);
            }

            if (labelText != null)
            {
                labelText.text = title;
                labelText.fontSize = 34;
                var labelRt = labelText.rectTransform;
                labelRt.anchorMin = new Vector2(0.5f, 0.5f);
                labelRt.anchorMax = new Vector2(0.5f, 0.5f);
                labelRt.pivot = new Vector2(0.5f, 0.5f);
                labelRt.anchoredPosition = new Vector2(0f, 38f);
                labelRt.sizeDelta = new Vector2(420f, 50f);
            }

            if (valueText != null)
            {
                valueText.fontSize = 34;
                var valueRt = valueText.rectTransform;
                valueRt.anchorMin = new Vector2(1f, 0.5f);
                valueRt.anchorMax = new Vector2(1f, 0.5f);
                valueRt.pivot = new Vector2(0f, 0.5f);
                valueRt.anchoredPosition = new Vector2(10f, 0f);
                valueRt.sizeDelta = new Vector2(130f, 60f);
            }
        }

        private static MuteButtonUi CreateMuteButton(Transform rowTransform, Sprite buttonSprite, Font font)
        {
            var btnGo = new GameObject("MuteButton", typeof(RectTransform), typeof(CanvasRenderer), typeof(UIImage), typeof(Button));
            btnGo.layer = rowTransform.gameObject.layer;
            btnGo.transform.SetParent(rowTransform, false);

            var rt = btnGo.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = new Vector2(150f, 0f);
            rt.sizeDelta = new Vector2(140f, 48f);

            var img = btnGo.GetComponent<UIImage>();
            if (buttonSprite != null)
            {
                img.sprite = buttonSprite;
                img.type = UIImage.Type.Sliced;
            }

            var btn = btnGo.GetComponent<Button>();
            btn.targetGraphic = img;

            var textGo = new GameObject("MuteButtonText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            textGo.layer = rowTransform.gameObject.layer;
            textGo.transform.SetParent(btnGo.transform, false);

            var textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;

            var label = textGo.GetComponent<Text>();
            if (font != null) label.font = font;
            label.fontSize = 26;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;

            return new MuteButtonUi
            {
                button = btn,
                background = img,
                label = label
            };
        }

        private static Button CreateResetSoundDefaultsButton(Transform settingSound, Sprite buttonSprite, Font font)
        {
            if (settingSound == null) return null;

            var btnGo = new GameObject("ResetSoundDefaultsButton", typeof(RectTransform), typeof(CanvasRenderer), typeof(UIImage), typeof(Button));
            btnGo.layer = settingSound.gameObject.layer;
            btnGo.transform.SetParent(settingSound, false);

            var rt = btnGo.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, -275f);
            rt.sizeDelta = new Vector2(440f, 56f);
            rt.localScale = Vector3.one;

            var img = btnGo.GetComponent<UIImage>();
            if (buttonSprite != null)
            {
                img.sprite = buttonSprite;
                img.type = UIImage.Type.Sliced;
            }
            img.color = Color.white;

            var btn = btnGo.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = btn.colors;
            colors.normalColor = new Color(0.92f, 0.94f, 0.97f, 1f);
            colors.highlightedColor = new Color(0.86f, 0.92f, 0.98f, 1f);
            colors.pressedColor = new Color(0.75f, 0.84f, 0.93f, 1f);
            colors.selectedColor = colors.normalColor;
            btn.colors = colors;

            var textGo = new GameObject("ResetSoundDefaultsText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            textGo.layer = settingSound.gameObject.layer;
            textGo.transform.SetParent(btnGo.transform, false);

            var textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;

            var label = textGo.GetComponent<Text>();
            if (font != null) label.font = font;
            label.text = "Reset Sound Defaults";
            label.fontSize = 28;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = new Color(0.19607843f, 0.19607843f, 0.19607843f, 1f);
            label.raycastTarget = false;

            return btn;
        }

        private static void UpdateMuteButtonVisual(MuteButtonUi ui, bool isMuted)
        {
            if (ui == null) return;

            var bgColor = isMuted
                ? new Color(0.85f, 0.28f, 0.28f, 1f)
                : new Color(0.92f, 0.94f, 0.97f, 1f);
            var highlightColor = isMuted
                ? new Color(0.92f, 0.36f, 0.36f, 1f)
                : new Color(0.98f, 0.98f, 1f, 1f);
            var pressedColor = isMuted
                ? new Color(0.72f, 0.22f, 0.22f, 1f)
                : new Color(0.80f, 0.84f, 0.88f, 1f);

            if (ui.background != null)
            {
                ui.background.color = bgColor;
            }

            if (ui.button != null)
            {
                var colors = ui.button.colors;
                colors.normalColor = bgColor;
                colors.highlightedColor = highlightColor;
                colors.pressedColor = pressedColor;
                colors.selectedColor = bgColor;
                ui.button.colors = colors;
            }

            if (ui.label != null)
            {
                ui.label.text = isMuted ? "Muted" : "Mute";
                ui.label.color = isMuted
                    ? Color.white
                    : new Color(0.19607843f, 0.19607843f, 0.19607843f, 1f);
            }
        }

        private void OnMasterSliderChanged()
        {
            if (isRestoringUi || masterSlider == null) return;

            EnsureSharedAudioPrefsLoaded();
            masterVolume = Mathf.Clamp01(masterSlider.value / 10f);
            if (masterValueText != null) masterValueText.text = $"{masterVolume:F1} v";
            RefreshAllVolumes();

            PlayerPrefs.SetFloat(MasterVolumePrefKey, masterVolume);
            PlayerPrefs.Save();
        }

        private void ToggleMasterMute()
        {
            EnsureSharedAudioPrefsLoaded();
            masterMuted = !masterMuted;
            UpdateMuteButtonVisual(masterMuteButton, masterMuted);
            RefreshAllVolumes();
            PlayerPrefs.SetInt(MasterMutePrefKey, masterMuted ? 1 : 0);
            PlayerPrefs.Save();
            PlayUiClickSfx();
        }

        private void ToggleBgmMute()
        {
            EnsureSharedAudioPrefsLoaded();
            bgmMuted = !bgmMuted;
            UpdateMuteButtonVisual(bgmMuteButton, bgmMuted);
            RefreshAllVolumes();
            PlayerPrefs.SetInt(BgmMutePrefKey, bgmMuted ? 1 : 0);
            PlayerPrefs.Save();
            PlayUiClickSfx();
        }

        private void ToggleSeMute()
        {
            EnsureSharedAudioPrefsLoaded();
            seMuted = !seMuted;
            UpdateMuteButtonVisual(seMuteButton, seMuted);
            RefreshAllVolumes();
            PlayerPrefs.SetInt(SeMutePrefKey, seMuted ? 1 : 0);
            PlayerPrefs.Save();
            PlayUiClickSfx();
        }

        private void ToggleVoiceMute()
        {
            EnsureSharedAudioPrefsLoaded();
            voiceMuted = !voiceMuted;
            UpdateMuteButtonVisual(voiceMuteButton, voiceMuted);
            RefreshAllVolumes();
            PlayerPrefs.SetInt(VoiceMutePrefKey, voiceMuted ? 1 : 0);
            PlayerPrefs.Save();
            PlayUiClickSfx();
        }

        public void ResetSoundDefaults()
        {
            PlayerPrefs.DeleteKey(MasterVolumePrefKey);
            PlayerPrefs.DeleteKey(MasterMutePrefKey);
            PlayerPrefs.DeleteKey(BgmVolumePrefKey);
            PlayerPrefs.DeleteKey(BgmMutePrefKey);
            PlayerPrefs.DeleteKey(SeVolumePrefKey);
            PlayerPrefs.DeleteKey(SeMutePrefKey);
            PlayerPrefs.DeleteKey(VoiceVolumePrefKey);
            PlayerPrefs.DeleteKey(VoiceMutePrefKey);
            PlayerPrefs.Save();

            sharedAudioPrefsLoaded = true;
            masterVolume = 1f;
            masterMuted = false;
            bgmMuted = false;
            seMuted = false;
            voiceMuted = false;

            isRestoringUi = true;
            try
            {
                if (masterSlider != null) masterSlider.SetValueWithoutNotify(10f);
                if (masterValueText != null) masterValueText.text = $"{masterVolume:F1} v";

                if (bgm != null) bgm.SetVolume(0.3f);
                if (se != null) se.SetVolume(1f);
                if (voice != null) voice.SetVolume(1f);

                UpdateMuteButtonVisual(masterMuteButton, masterMuted);
                UpdateMuteButtonVisual(bgmMuteButton, bgmMuted);
                UpdateMuteButtonVisual(seMuteButton, seMuted);
                UpdateMuteButtonVisual(voiceMuteButton, voiceMuted);
            }
            finally
            {
                isRestoringUi = false;
            }

            RefreshAllVolumes();
            PlayUiClickSfx();
        }

        #endregion

        #region Load Sound

        public bool HasLoadedBgm(string id)
        {
            return !string.IsNullOrEmpty(id) && bgmList.TryGetValue(id, out var clip) && clip != null;
        }

        public bool HasLoadedSe(string id)
        {
            return !string.IsNullOrEmpty(id) && soundEffectList.TryGetValue(id, out var clip) && clip != null;
        }

        public bool HasLoadedVoice(string id)
        {
            return !string.IsNullOrEmpty(id) && voiceList.TryGetValue(id, out var clip) && clip != null;
        }

        public bool HasLoadedAmbience(string id)
        {
            return !string.IsNullOrEmpty(id) && TryGetCachedAmbienceClip(id, out _);
        }

        public void LoadBgm(string nameId, string bgmName)
        {
            StartCoroutine(LoadSound(nameId, bgmName, "Bgm"));
        }

        public void LoadSoundEffect(string nameId, string soundEffectName)
        {
            StartCoroutine(LoadSound(nameId, soundEffectName, "SoundEffect"));
        }

        public void LoadVoice(string nameId, string voiceName)
        {
            StartCoroutine(LoadSound(nameId, voiceName, "Voice"));
        }

        public void LoadAmbience(string nameId, string fileName)
        {
            if (string.IsNullOrEmpty(nameId) || string.IsNullOrEmpty(fileName)) return;
            StartCoroutine(LoadAmbienceClipCoroutine(nameId, fileName, ambienceSessionVersion, null));
        }

        private AudioType SelectAudioType(string soundName)
        {
            var lowerName = soundName.ToLowerInvariant();
            if (lowerName.EndsWith(".ogg"))
            {
                return AudioType.OGGVORBIS;
            }
            if (lowerName.EndsWith(".wav"))
            {
                return AudioType.WAV;
            }
            if (lowerName.EndsWith(".mp3"))
            {
                return AudioType.MPEG;
            }
            return AudioType.UNKNOWN;
        }

        private static string BuildSoundPath(string basePath, string relPath)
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

        private IEnumerator LoadSound(string nameId, string soundName, string soundType)
        {
            string basePath;
            Dictionary<string, AudioClip> targetDict;

            switch (soundType)
            {
                case "Bgm":
                    basePath = bgmDataPath;
                    targetDict = bgmList;
                    break;
                case "SoundEffect":
                    basePath = soundEffectDataPath;
                    targetDict = soundEffectList;
                    break;
                case "Voice":
                    basePath = voiceDataPath;
                    targetDict = voiceList;
                    break;
                default:
                    yield break;
            }

            var fullPath = BuildSoundPath(basePath, soundName);
            using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(soundName)))
            {
                yield return www.SendWebRequest();
                if (www.result != UnityWebRequest.Result.Success)
                {
                    debugConsole?.PrintLog($"<color=red>Failed to load {soundType}: {soundName} ({www.error})</color>");
                    yield break;
                }

                var clip = DownloadHandlerAudioClip.GetContent(www);
                if (clip == null)
                {
                    debugConsole?.PrintLog($"<color=red>Failed to decode {soundType}: {soundName}</color>");
                    yield break;
                }

                targetDict[nameId] = clip;
            }

            debugConsole?.PrintLog($"Load {soundType}: <color=lime>{soundName}</color>");
        }

        #endregion

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public void SoundCommand(string soundCommand)
        {
            var l = soundCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            switch (l[0].ToLowerInvariant())
            {
                case "bgm":
                    HandleBgmCommand(l);
                    break;
                case "se":
                    HandleSeCommand(l);
                    break;
                case "voice":
                    HandleVoiceCommand(l);
                    break;
                case "amb":
                case "ambience":
                    AmbienceCommand(soundCommand);
                    break;
            }
        }

        private void HandleBgmCommand(string[] l)
        {
            switch (l[1])
            {
                case "set":
                    if (l.Length < 3) break;
                    if (!bgmList.TryGetValue(l[2], out var bgmClip))
                    {
                        debugConsole?.PrintLog($"<color=red>Bgm not found: {l[2]}</color>");
                        break;
                    }

                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);

                    var hasSetFade = l.Length >= 4 && l[3].Equals("fade", StringComparison.OrdinalIgnoreCase);
                    if (hasSetFade)
                    {
                        var setFadeDuration = 0.8f;
                        if (l.Length >= 5 && TryParseFloat(l[4], out var parsedSetFade))
                        {
                            setFadeDuration = parsedSetFade;
                        }

                        if (setFadeDuration > 0f)
                        {
                            StartBgmSetFade(l[2], bgmClip, setFadeDuration);
                            break;
                        }
                    }

                    CancelBgmCommandFade(restoreFadeScale: true);
                    bgm.SetBgm(bgmClip);
                    if (bgmLoopPoints.TryGetValue(l[2], out var presetLoop))
                    {
                        bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
                    }
                    debugConsole?.PrintLog($"Set Bgm: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    CancelBgmCommandFade(restoreFadeScale: true);
                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);
                    bgm.Play();
                    break;

                case "stop":
                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);

                    var hasStopFade = l.Length >= 3 && l[2].Equals("fade", StringComparison.OrdinalIgnoreCase);
                    if (hasStopFade)
                    {
                        var stopFadeDuration = 1.0f;
                        if (l.Length >= 4 && TryParseFloat(l[3], out var parsedStopFade))
                        {
                            stopFadeDuration = parsedStopFade;
                        }

                        if (stopFadeDuration > 0f && bgm != null && bgm.IsPlaying)
                        {
                            StartBgmStopFade(stopFadeDuration);
                            break;
                        }
                    }

                    CancelBgmCommandFade(restoreFadeScale: true);
                    bgm.Stop();
                    break;

                case "pause":
                    CancelBgmCommandFade(restoreFadeScale: true);
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    bgm.Pause();
                    break;

                case "v":
                case "vol":
                    if (l.Length >= 3 && TryParseFloat(l[2], out var bgmVol))
                    {
                        CancelBgmCommandFade(restoreFadeScale: true);
                        CancelEndingBgmFade();
                        CancelL2dBgmState();
                        bgm.SetVolume(bgmVol);
                    }
                    break;

                case "loop":
                    CancelL2dBgmState();
                    HandleBgmLoopCommand(l);
                    break;

                case "fade":
                    if (l.Length >= 4 && TryParseFloat(l[2], out var targetVol) && TryParseFloat(l[3], out var duration))
                    {
                        CancelBgmCommandFade(restoreFadeScale: false);
                        CancelEndingBgmFade();
                        CancelL2dBgmState();
                        bgm.Fade(targetVol, duration);
                        debugConsole?.PrintLog($"Fade Bgm: <color=lime>{targetVol:F2}</color> ({duration:F2}s)");
                    }
                    break;

                case "once":
                    CancelL2dBgmState();
                    bgm.Once();
                    break;

                case "crossfade":
                    if (l.Length < 3) break;
                    if (!bgmList.TryGetValue(l[2], out var cfClip))
                    {
                        debugConsole?.PrintLog($"<color=red>Bgm not found: {l[2]}</color>");
                        break;
                    }

                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);
                    var cfDuration = 1.0f;
                    if (l.Length >= 4 && TryParseFloat(l[3], out var parsedCfDur))
                    {
                        cfDuration = parsedCfDur;
                    }
                    StartBgmSetFade(l[2], cfClip, cfDuration);
                    break;

                case "duck":
                    HandleBgmDuckCommand(l);
                    break;

                case "down":
                    CancelBgmCommandFade(restoreFadeScale: false);
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    bgm.Down();
                    break;
            }
        }

        private void HandleBgmDuckCommand(string[] l)
        {
            if (l.Length < 3) return;
            var mode = l[2].ToLowerInvariant();
            if (mode == "on" || mode == "true")
            {
                if (l.Length >= 4 && TryParseFloat(l[3], out var parsedFactor))
                {
                    bgmDuckFactor = Mathf.Clamp(parsedFactor, 0.05f, 1f);
                }
                bgmDuckEnabled = true;
                OfflineAudioMixer.SetBgmDucking(true, bgmDuckFactor);
                debugConsole?.PrintLog($"BGM Ducking: <color=lime>ON</color> (factor={bgmDuckFactor:F2})");
            }
            else if (mode == "off" || mode == "false")
            {
                bgmDuckEnabled = false;
                bgmDuckCurrentScale = 1f;
                bgm?.SetDuckScale(1f);
                OfflineAudioMixer.SetBgmDucking(false, bgmDuckFactor);
                debugConsole?.PrintLog("BGM Ducking: <color=lime>OFF</color>");
            }
            else if (TryParseFloat(l[2], out var directFactor))
            {
                bgmDuckFactor = Mathf.Clamp(directFactor, 0.05f, 1f);
                bgmDuckEnabled = bgmDuckFactor < 0.999f;
                if (!bgmDuckEnabled)
                {
                    bgmDuckCurrentScale = 1f;
                    bgm?.SetDuckScale(1f);
                }
                OfflineAudioMixer.SetBgmDucking(bgmDuckEnabled, bgmDuckFactor);
                debugConsole?.PrintLog($"BGM Ducking: <color=lime>{(bgmDuckEnabled ? "ON" : "OFF")}</color> (factor={bgmDuckFactor:F2})");
            }
        }

        private void StartBgmSetFade(string bgmId, AudioClip bgmClip, float duration)
        {
            CancelBgmCommandFade(restoreFadeScale: false);
            if (bgm == null || bgmClip == null) return;

            bgm.SetBgmCrossFade(bgmClip, duration);
            if (bgmLoopPoints.TryGetValue(bgmId, out var presetLoop))
            {
                bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
            }
            debugConsole?.PrintLog($"Crossfade Bgm: <color=lime>{bgmId}</color> ({duration:F2}s)");
        }

        private void StartBgmStopFade(float duration)
        {
            CancelBgmCommandFade(restoreFadeScale: false);
            bgmCommandFadeVersion++;
            bgmCommandFadeCoroutine = StartCoroutine(
                BgmStopFadeCoroutine(bgm.FadeScale, duration, bgmCommandFadeVersion));
        }

        private void CancelBgmCommandFade(bool restoreFadeScale)
        {
            bgmCommandFadeVersion++;
            if (bgmCommandFadeCoroutine != null)
            {
                StopCoroutine(bgmCommandFadeCoroutine);
                bgmCommandFadeCoroutine = null;
            }

            if (restoreFadeScale && bgm != null)
            {
                bgm.SetFadeScale(1f);
            }
        }

        private IEnumerator BgmStopFadeCoroutine(float startScale, float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != bgmCommandFadeVersion || bgm == null) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                bgm.SetFadeScale(Mathf.Lerp(startScale, 0f, t));
                yield return null;
            }

            if (version != bgmCommandFadeVersion) yield break;

            bgm?.Stop();
            bgmCommandFadeCoroutine = null;
        }

        private void HandleBgmLoopCommand(string[] l)
        {
            if (l.Length == 2)
            {
                bgm.Loop();
                return;
            }

            if (l.Length == 3)
            {
                if (l[2].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                    l[2].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    bgm.ClearLoopInterval();
                    debugConsole?.PrintLog("Reset Bgm Loop Interval");
                }
                return;
            }

            if (l.Length == 4)
            {
                if (l[3].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                    l[3].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    bgmLoopPoints.Remove(l[2]);
                    if (bgm.CurrentClip != null && bgmList.TryGetValue(l[2], out var curClip) && bgm.CurrentClip == curClip)
                    {
                        bgm.ClearLoopInterval();
                    }
                    debugConsole?.PrintLog($"Reset Bgm Loop Interval: <color=lime>{l[2]}</color>");
                    return;
                }

                if (TryParseFloat(l[2], out var startSec) && TryParseFloat(l[3], out var endSec))
                {
                    if (bgm.SetLoopInterval(startSec, endSec))
                    {
                        debugConsole?.PrintLog($"Set Bgm Loop: <color=lime>{startSec:F2}s - {endSec:F2}s</color>");
                    }
                    else
                    {
                        debugConsole?.PrintLog($"<color=yellow>Invalid Bgm Loop Interval: {startSec} - {endSec}</color>");
                    }
                }
                return;
            }

            if (l.Length >= 5)
            {
                var targetId = l[2];
                if (!TryParseFloat(l[3], out var startSec) || !TryParseFloat(l[4], out var endSec)) return;

                var valid = startSec >= 0f && startSec < endSec;
                if (valid && bgmList.TryGetValue(targetId, out var targetClip) && targetClip != null)
                {
                    valid = endSec <= targetClip.length;
                }

                if (!valid)
                {
                    debugConsole?.PrintLog($"<color=yellow>Invalid Bgm Loop Interval for {targetId}: {startSec} - {endSec}</color>");
                    return;
                }

                bgmLoopPoints[targetId] = new BgmLoopRange(startSec, endSec);
                if (bgm.CurrentClip != null && bgmList.TryGetValue(targetId, out var activeClip) && bgm.CurrentClip == activeClip)
                {
                    bgm.SetLoopInterval(startSec, endSec);
                }

                debugConsole?.PrintLog($"Set Bgm Loop ({targetId}): <color=lime>{startSec:F2}s - {endSec:F2}s</color>");
            }
        }

        private void HandleSeCommand(string[] l)
        {
            switch (l[1])
            {
                case "set":
                    if (l.Length < 3) break;
                    if (!soundEffectList.TryGetValue(l[2], out var setClip))
                    {
                        debugConsole?.PrintLog($"<color=red>SoundEffect not found: {l[2]}</color>");
                        break;
                    }

                    var setLoop = l.Length >= 4 && l[3].Equals("loop", StringComparison.OrdinalIgnoreCase);
                    se.PlaySoundEffect(l[2], setClip, setLoop);
                    debugConsole?.PrintLog($"Set SoundEffect: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    if (l.Length == 2)
                    {
                        se.Play();
                        break;
                    }

                    if (!soundEffectList.TryGetValue(l[2], out var playClip))
                    {
                        debugConsole?.PrintLog($"<color=red>SoundEffect not found: {l[2]}</color>");
                        break;
                    }

                    var playLoop = l.Length >= 4 && l[3].Equals("loop", StringComparison.OrdinalIgnoreCase);
                    se.PlaySoundEffect(l[2], playClip, playLoop);
                    debugConsole?.PrintLog($"Play SoundEffect: <color=lime>{l[2]}</color>");
                    break;

                case "loop":
                    if (l.Length == 2)
                    {
                        se.Loop();
                        break;
                    }

                    if (!soundEffectList.TryGetValue(l[2], out var loopClip))
                    {
                        debugConsole?.PrintLog($"<color=red>SoundEffect not found: {l[2]}</color>");
                        break;
                    }

                    se.PlaySoundEffect(l[2], loopClip, true);
                    debugConsole?.PrintLog($"Loop SoundEffect: <color=lime>{l[2]}</color>");
                    break;

                case "stop":
                    if (l.Length == 2)
                    {
                        se.Stop();
                    }
                    else
                    {
                        se.Stop(l[2]);
                    }
                    break;

                case "pause":
                    if (l.Length == 2)
                    {
                        se.Pause();
                    }
                    else
                    {
                        se.Pause(l[2]);
                    }
                    break;

                case "v":
                case "vol":
                    if (l.Length == 3 && TryParseFloat(l[2], out var globalVol))
                    {
                        se.SetVolume(globalVol);
                    }
                    else if (l.Length >= 4 && TryParseFloat(l[3], out var channelVol))
                    {
                        se.SetChannelVolume(l[2], channelVol);
                    }
                    break;

                case "once":
                    if (l.Length == 2)
                    {
                        se.Once();
                    }
                    else
                    {
                        se.Once(l[2]);
                    }
                    break;

                case "down":
                    se.Down();
                    break;
            }
        }

        private void HandleVoiceCommand(string[] l)
        {
            EnsureVoice();

            switch (l[1])
            {
                case "set":
                    if (l.Length < 3) break;
                    if (!voiceList.TryGetValue(l[2], out var setClip))
                    {
                        debugConsole?.PrintLog($"<color=red>Voice not found: {l[2]}</color>");
                        break;
                    }

                    CancelL2dVoiceState();
                    if (l.Length >= 4)
                    {
                        if (l[3].Equals("loop", StringComparison.OrdinalIgnoreCase)) voice.Loop();
                        else if (l[3].Equals("once", StringComparison.OrdinalIgnoreCase)) voice.Once();
                    }
                    voice.SetVoice(setClip);
                    RecordPlayedVoice(setClip, l[2]);
                    debugConsole?.PrintLog($"Set Voice: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    if (l.Length == 2)
                    {
                        isReplayingVoiceClip = false;
                        voice.Play();
                        break;
                    }

                    if (!voiceList.TryGetValue(l[2], out var playClip))
                    {
                        debugConsole?.PrintLog($"<color=red>Voice not found: {l[2]}</color>");
                        break;
                    }

                    CancelL2dVoiceState();
                    if (l.Length >= 4)
                    {
                        if (l[3].Equals("loop", StringComparison.OrdinalIgnoreCase)) voice.Loop();
                        else if (l[3].Equals("once", StringComparison.OrdinalIgnoreCase)) voice.Once();
                    }
                    voice.SetVoice(playClip);
                    RecordPlayedVoice(playClip, l[2]);
                    debugConsole?.PrintLog($"Play Voice: <color=lime>{l[2]}</color>");
                    break;

                case "stop":
                    isReplayingVoiceClip = false;
                    CancelL2dVoiceState();
                    voice.Stop();
                    break;

                case "pause":
                    voice.Pause();
                    break;

                case "v":
                case "vol":
                    if (l.Length >= 3 && TryParseFloat(l[2], out var voiceVol))
                    {
                        voice.SetVolume(voiceVol);
                    }
                    break;

                case "loop":
                    voice.Loop();
                    break;

                case "once":
                    voice.Once();
                    break;
            }
        }

        public void FadeOutAndStopBgm(float duration = 1.2f)
        {
            CancelBgmCommandFade(restoreFadeScale: false);
            CancelEndingBgmFade();

            if (bgm == null || !bgm.IsPlaying)
            {
                bgm?.SetFadeScale(1f);
                return;
            }

            if (duration <= 0f)
            {
                bgm.Stop();
                return;
            }

            endingBgmFadeVersion++;
            endingBgmFadeCoroutine = StartCoroutine(
                FadeOutAndStopBgmCoroutine(bgm.FadeScale, duration, endingBgmFadeVersion));
        }

        private void CancelEndingBgmFade()
        {
            endingBgmFadeVersion++;
            if (endingBgmFadeCoroutine != null)
            {
                StopCoroutine(endingBgmFadeCoroutine);
                endingBgmFadeCoroutine = null;
                bgm?.SetFadeScale(1f);
            }
        }

        private IEnumerator FadeOutAndStopBgmCoroutine(float startScale, float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != endingBgmFadeVersion || bgm == null) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                bgm.SetFadeScale(Mathf.Lerp(startScale, 0f, t));
                yield return null;
            }

            if (version != endingBgmFadeVersion) yield break;

            bgm?.Stop();
            endingBgmFadeCoroutine = null;
        }

        #region L2D BGM Linkage

        private float GetBgmSliderVolume()
        {
            if (bgm != null && bgm.vSlider != null)
            {
                return Mathf.Clamp01(bgm.vSlider.value / 10f);
            }

            return 0.3f;
        }

        public void PlayL2dBgm(string bgmIdOrFile, float fadeDuration = 0.6f)
        {
            if (string.IsNullOrEmpty(bgmIdOrFile) || bgm == null) return;

            CancelBgmCommandFade(restoreFadeScale: true);
            CancelEndingBgmFade();

            var isExitingL2d = l2dBgmCoroutine != null && hasL2dBgmBaselineVolume && !hasSavedL2dBgm;
            if (!hasSavedL2dBgm)
            {
                var currentVol = bgm.CurrentVolume;
                var baselineVol = isExitingL2d
                    ? l2dBgmBaselineVolume
                    : (currentVol > 0.01f ? currentVol : GetBgmSliderVolume());
                var isAudiblyPlaying = !isExitingL2d && bgm.IsPlaying && currentVol > 0.01f;

                savedL2dBgmClip = isAudiblyPlaying ? bgm.CurrentClip : null;
                savedL2dBgmWasPlaying = isAudiblyPlaying;
                savedL2dBgmVolume = Mathf.Clamp01(baselineVol);
                savedL2dBgmHasLoop = isAudiblyPlaying && bgm.HasLoopInterval;
                savedL2dBgmLoopStart = savedL2dBgmHasLoop ? bgm.LoopStartSec : 0f;
                savedL2dBgmLoopEnd = savedL2dBgmHasLoop ? bgm.LoopEndSec : 0f;
                hasSavedL2dBgm = true;
            }

            l2dBgmBaselineVolume = savedL2dBgmVolume;
            hasL2dBgmBaselineVolume = true;

            l2dBgmRequestVersion++;
            if (l2dBgmCoroutine != null)
            {
                StopCoroutine(l2dBgmCoroutine);
                l2dBgmCoroutine = null;
            }

            l2dBgmCoroutine = StartCoroutine(
                PlayL2dBgmCoroutine(bgmIdOrFile, fadeDuration, l2dBgmBaselineVolume, l2dBgmRequestVersion));
        }

        public void KeepL2dBgm()
        {
            hasSavedL2dBgm = false;
            savedL2dBgmClip = null;
            savedL2dBgmWasPlaying = false;
            savedL2dBgmHasLoop = false;
            savedL2dBgmLoopStart = 0f;
            savedL2dBgmLoopEnd = 0f;
        }

        public void ExitL2dBgm(bool restorePrevious = false, float fadeDuration = 0.6f)
        {
            CancelBgmCommandFade(restoreFadeScale: true);
            CancelEndingBgmFade();

            var wasTransitioning = l2dBgmCoroutine != null;
            l2dBgmRequestVersion++;
            if (l2dBgmCoroutine != null)
            {
                StopCoroutine(l2dBgmCoroutine);
                l2dBgmCoroutine = null;
            }

            if (bgm == null)
            {
                hasL2dBgmBaselineVolume = false;
                return;
            }

            if (!hasSavedL2dBgm)
            {
                if (!restorePrevious && bgm.IsPlaying)
                {
                    var currentVol = bgm.CurrentVolume;
                    var fallbackBaseline = currentVol > 0.01f ? currentVol : GetBgmSliderVolume();
                    l2dBgmBaselineVolume = fallbackBaseline;
                    hasL2dBgmBaselineVolume = true;
                    l2dBgmCoroutine = StartCoroutine(ExitL2dBgmCoroutine(
                        null, false, fallbackBaseline, false, fadeDuration, l2dBgmRequestVersion, false, 0f, 0f));
                    return;
                }

                hasL2dBgmBaselineVolume = false;
                return;
            }

            var savedClip = savedL2dBgmClip;
            var savedWasPlaying = savedL2dBgmWasPlaying;
            var savedVolume = savedL2dBgmVolume;
            var savedHasLoop = savedL2dBgmHasLoop;
            var savedLoopStart = savedL2dBgmLoopStart;
            var savedLoopEnd = savedL2dBgmLoopEnd;

            var baselineVolume = savedVolume;
            if (!wasTransitioning && bgm.vSlider != null)
            {
                var sliderVol = GetBgmSliderVolume();
                var roundedSaved = Mathf.Round(savedVolume * 10f) / 10f;
                if (Mathf.Abs(sliderVol - roundedSaved) > 0.01f)
                {
                    baselineVolume = sliderVol;
                }
            }

            hasSavedL2dBgm = false;
            savedL2dBgmClip = null;
            savedL2dBgmWasPlaying = false;
            savedL2dBgmVolume = 1f;
            savedL2dBgmHasLoop = false;
            savedL2dBgmLoopStart = 0f;
            savedL2dBgmLoopEnd = 0f;

            l2dBgmBaselineVolume = baselineVolume;
            hasL2dBgmBaselineVolume = true;

            l2dBgmCoroutine = StartCoroutine(ExitL2dBgmCoroutine(
                savedClip, savedWasPlaying, baselineVolume, restorePrevious, fadeDuration, l2dBgmRequestVersion,
                savedHasLoop, savedLoopStart, savedLoopEnd));
        }

        public void RestorePreL2dBgm(float fadeDuration = 0.6f)
        {
            ExitL2dBgm(restorePrevious: true, fadeDuration: fadeDuration);
        }

        private void CancelL2dBgmState(bool restoreBaselineVolumeIfFading = false)
        {
            var wasFading = l2dBgmCoroutine != null;
            l2dBgmRequestVersion++;
            if (l2dBgmCoroutine != null)
            {
                StopCoroutine(l2dBgmCoroutine);
                l2dBgmCoroutine = null;
            }

            if (restoreBaselineVolumeIfFading && wasFading && hasL2dBgmBaselineVolume && bgm != null &&
                bgm.CurrentVolume < l2dBgmBaselineVolume - 0.01f)
            {
                bgm.SetVolume(l2dBgmBaselineVolume);
            }

            hasSavedL2dBgm = false;
            savedL2dBgmClip = null;
            savedL2dBgmWasPlaying = false;
            savedL2dBgmVolume = 1f;
            savedL2dBgmHasLoop = false;
            savedL2dBgmLoopStart = 0f;
            savedL2dBgmLoopEnd = 0f;
            hasL2dBgmBaselineVolume = false;
        }

        private IEnumerator PlayL2dBgmCoroutine(string bgmIdOrFile, float fadeDuration, float targetVolume, int version)
        {
            if (!TryGetCachedBgm(bgmIdOrFile, out var clip))
            {
                var fileName = ResolveL2dBgmFileName(bgmIdOrFile);
                var fullPath = BuildSoundPath(bgmDataPath, fileName);
                using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(fileName)))
                {
                    yield return www.SendWebRequest();
                    if (version != l2dBgmRequestVersion) yield break;

                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to load L2D BGM: {fileName} ({www.error})</color>");
                        l2dBgmCoroutine = null;
                        hasL2dBgmBaselineVolume = false;
                        yield break;
                    }

                    clip = DownloadHandlerAudioClip.GetContent(www);
                    if (clip == null)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to decode L2D BGM: {fileName}</color>");
                        l2dBgmCoroutine = null;
                        hasL2dBgmBaselineVolume = false;
                        yield break;
                    }

                    bgmList[bgmIdOrFile] = clip;
                }
            }

            if (version != l2dBgmRequestVersion) yield break;

            if (bgm.CurrentClip == clip && bgm.IsPlaying)
            {
                if (Mathf.Abs(bgm.CurrentVolume - targetVolume) > 0.01f)
                {
                    yield return FadeBgmVolumeCoroutine(bgm.CurrentVolume, targetVolume, fadeDuration * 0.55f, version);
                    if (version != l2dBgmRequestVersion) yield break;
                }
                l2dBgmCoroutine = null;
                hasL2dBgmBaselineVolume = false;
                yield break;
            }

            if (bgm.IsPlaying)
            {
                yield return FadeBgmVolumeCoroutine(bgm.CurrentVolume, 0f, fadeDuration * 0.45f, version);
                if (version != l2dBgmRequestVersion) yield break;
            }

            bgm.ClearLoopInterval();
            bgm.SetVolume(0f);
            bgm.SetBgm(clip);
            if (bgmLoopPoints.TryGetValue(bgmIdOrFile, out var presetLoop))
            {
                bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
            }

            var clampedTarget = Mathf.Clamp01(targetVolume);
            yield return FadeBgmVolumeCoroutine(0f, clampedTarget, fadeDuration * 0.55f, version);
            if (version != l2dBgmRequestVersion) yield break;

            debugConsole?.PrintLog($"L2D BGM: <color=lime>{bgmIdOrFile}</color>");
            l2dBgmCoroutine = null;
            hasL2dBgmBaselineVolume = false;
        }

        private IEnumerator ExitL2dBgmCoroutine(
            AudioClip savedClip,
            bool savedWasPlaying,
            float baselineVolume,
            bool restorePrevious,
            float fadeDuration,
            int version,
            bool savedHasLoop,
            float savedLoopStart,
            float savedLoopEnd)
        {
            var shouldRestore = restorePrevious && savedWasPlaying && savedClip != null;
            var fadeOutDuration = shouldRestore ? fadeDuration * 0.5f : fadeDuration;

            if (bgm.IsPlaying)
            {
                yield return FadeBgmVolumeCoroutine(bgm.CurrentVolume, 0f, fadeOutDuration, version);
                if (version != l2dBgmRequestVersion) yield break;
            }

            if (shouldRestore)
            {
                bgm.PlayClipAtTime(savedClip, 0f, 0f);
                if (savedHasLoop && savedLoopEnd > savedLoopStart)
                {
                    bgm.SetLoopInterval(savedLoopStart, savedLoopEnd);
                }
                else if (TryFindLoopRangeForClip(savedClip, out var presetLoop))
                {
                    bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
                }

                yield return FadeBgmVolumeCoroutine(0f, baselineVolume, fadeDuration * 0.5f, version);
                if (version != l2dBgmRequestVersion) yield break;
            }
            else
            {
                bgm.Stop();
                bgm.SetVolume(baselineVolume);
            }

            if (version == l2dBgmRequestVersion)
            {
                l2dBgmCoroutine = null;
                hasL2dBgmBaselineVolume = false;
            }
        }

        private bool TryFindLoopRangeForClip(AudioClip clip, out BgmLoopRange range)
        {
            if (clip != null)
            {
                foreach (var kv in bgmList)
                {
                    if (kv.Value == clip && bgmLoopPoints.TryGetValue(kv.Key, out range))
                    {
                        return true;
                    }
                }
            }

            range = default;
            return false;
        }

        private IEnumerator FadeBgmVolumeCoroutine(float startVol, float targetVol, float duration, int version)
        {
            if (duration <= 0.01f)
            {
                bgm.SetVolume(targetVol);
                yield break;
            }

            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != l2dBgmRequestVersion) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                bgm.SetVolume(Mathf.Lerp(startVol, targetVol, t));
                yield return null;
            }

            if (version == l2dBgmRequestVersion)
            {
                bgm.SetVolume(targetVol);
            }
        }

        private bool TryGetCachedBgm(string bgmIdOrFile, out AudioClip clip)
        {
            if (bgmList.TryGetValue(bgmIdOrFile, out clip) && clip != null) return true;

            var stem = Path.GetFileNameWithoutExtension(bgmIdOrFile);
            foreach (var kv in bgmList)
            {
                if (kv.Value == null) continue;
                if (string.Equals(kv.Key, bgmIdOrFile, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
                if (!string.IsNullOrEmpty(stem) && string.Equals(kv.Key, stem, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
            }

            clip = null;
            return false;
        }

        private string ResolveL2dBgmFileName(string bgmIdOrFile)
        {
            if (SelectAudioType(bgmIdOrFile) != AudioType.UNKNOWN)
            {
                return bgmIdOrFile;
            }

            if (!string.IsNullOrEmpty(bgmDataPath) &&
                !bgmDataPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !bgmDataPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                string[] candidates =
                {
                    $"{bgmIdOrFile}.ogg",
                    $"{bgmIdOrFile}.wav",
                    $"{bgmIdOrFile}.mp3",
                    bgmIdOrFile
                };
                for (var i = 0; i < candidates.Length; i++)
                {
                    var localPath = ToLocalFilePath(BuildSoundPath(bgmDataPath, candidates[i]));
                    if (File.Exists(localPath))
                    {
                        return candidates[i];
                    }
                }
            }

            return $"{bgmIdOrFile}.ogg";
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

        private static string ToRequestUrl(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }

        #endregion

        #region L2D Voice Linkage

        public void PlayL2dVoiceSequence(IList<string> voiceSpecs, float gapSeconds = 0.15f, Action onComplete = null)
        {
            CancelL2dVoiceState();
            if (voiceSpecs == null || voiceSpecs.Count == 0)
            {
                onComplete?.Invoke();
                return;
            }

            var specs = new List<string>(voiceSpecs.Count);
            for (var i = 0; i < voiceSpecs.Count; i++)
            {
                var trimmed = voiceSpecs[i]?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    specs.Add(trimmed);
                }
            }

            if (specs.Count == 0)
            {
                onComplete?.Invoke();
                return;
            }

            l2dVoiceCoroutine = StartCoroutine(PlayL2dVoiceSequenceCoroutine(specs, gapSeconds, l2dVoiceRequestVersion, onComplete));
        }

        public void StopVoice()
        {
            isReplayingVoiceClip = false;
            CancelL2dVoiceState();
            voice?.Stop();
        }

        /// <summary>
        /// Stops any currently playing one-shot dialogue or L2D voice (and cancels pending L2D voice queues),
        /// while preserving explicitly looped ambient voice tracks (`voice play <id> loop`).
        /// </summary>
        public void StopNonLoopingVoice()
        {
            isReplayingVoiceClip = false;
            CancelL2dVoiceState();
            if (voice != null && !voice.IsLooping)
            {
                voice.Stop();
            }
        }

        public void StopL2dVoice()
        {
            StopVoice();
        }

        private AudioSource GetVoiceAudioSource(bool createIfMissing)
        {
            if (createIfMissing)
            {
                EnsureVoice();
            }
            if (voice == null) return null;
            var src = voice.GetComponent<AudioSource>();
            if (src == null && createIfMissing)
            {
                src = voice.gameObject.AddComponent<AudioSource>();
                src.playOnAwake = false;
            }
            return src;
        }

        private void RecordPlayedVoice(AudioClip clip, string voiceId)
        {
            if (clip == null) return;
            isReplayingVoiceClip = false;
            LastPlayedVoiceClip = clip;
            LastPlayedVoiceId = voiceId;
            LastPlayedVoiceBeatToken++;
            OnVoicePlayed?.Invoke(clip, LastPlayedVoiceBeatToken);
        }

        /// <summary>
        /// Replays a cached voice clip through the Voice channel for real-time audition (e.g. DialogueLog)
        /// without writing into OfflineAudioMixer. Calling again with the currently replaying clip stops it.
        /// </summary>
        public void ReplayVoiceClip(AudioClip clip)
        {
            if (clip == null) return;

            var source = GetVoiceAudioSource(createIfMissing: true);
            if (source == null) return;

            if (isReplayingVoiceClip && source.isPlaying && source.clip == clip)
            {
                source.Stop();
                isReplayingVoiceClip = false;
                return;
            }

            CancelL2dVoiceState();
            source.Stop();
            source.clip = clip;
            source.loop = false;
            source.volume = ComputeEffectiveVoiceGain(voice != null ? voice.CurrentVolume : 1f);
            source.Play();
            isReplayingVoiceClip = true;
        }

        public void StopReplayVoice()
        {
            if (!isReplayingVoiceClip) return;
            isReplayingVoiceClip = false;
            var source = GetVoiceAudioSource(createIfMissing: false);
            if (source != null && source.isPlaying)
            {
                source.Stop();
            }
        }

        private void CancelL2dVoiceState()
        {
            l2dVoiceRequestVersion++;
            if (l2dVoiceCoroutine != null)
            {
                StopCoroutine(l2dVoiceCoroutine);
                l2dVoiceCoroutine = null;
            }
        }

        private IEnumerator PlayL2dVoiceSequenceCoroutine(List<string> specs, float gapSeconds, int version, Action onComplete)
        {
            for (var i = 0; i < specs.Count; i++)
            {
                if (version != l2dVoiceRequestVersion) yield break;

                var spec = specs[i];
                if (!TryGetCachedVoice(spec, out var clip))
                {
                    var resolvedName = ResolveL2dVoiceFileName(spec);
                    var fullPath = BuildSoundPath(voiceDataPath, resolvedName);
                    using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(resolvedName)))
                    {
                        yield return www.SendWebRequest();
                        if (version != l2dVoiceRequestVersion) yield break;

                        if (www.result != UnityWebRequest.Result.Success)
                        {
                            debugConsole?.PrintLog($"<color=red>Failed to load L2D Voice: {resolvedName} ({www.error})</color>");
                            continue;
                        }

                        clip = DownloadHandlerAudioClip.GetContent(www);
                        if (clip == null)
                        {
                            debugConsole?.PrintLog($"<color=red>Failed to decode L2D Voice: {resolvedName}</color>");
                            continue;
                        }

                        voiceList[spec] = clip;
                    }
                }

                if (version != l2dVoiceRequestVersion) yield break;
                if (clip == null) continue;

                EnsureVoice();
                voice.Once();
                voice.SetVoice(clip);
                RecordPlayedVoice(clip, spec);
                debugConsole?.PrintLog($"L2D Voice: <color=lime>{spec}</color>");

                yield return null;
                while (version == l2dVoiceRequestVersion && voice != null && (voice.IsPlaying || voice.IsPaused))
                {
                    yield return null;
                }

                if (version != l2dVoiceRequestVersion) yield break;

                if (i < specs.Count - 1 && gapSeconds > 0f)
                {
                    var elapsed = 0f;
                    while (elapsed < gapSeconds)
                    {
                        if (version != l2dVoiceRequestVersion) yield break;
                        elapsed += Time.deltaTime;
                        yield return null;
                    }
                }
            }

            if (version == l2dVoiceRequestVersion)
            {
                l2dVoiceCoroutine = null;
                onComplete?.Invoke();
            }
        }

        private bool TryGetCachedVoice(string voiceIdOrFile, out AudioClip clip)
        {
            if (voiceList.TryGetValue(voiceIdOrFile, out clip) && clip != null) return true;

            var stem = Path.GetFileNameWithoutExtension(voiceIdOrFile);
            foreach (var kv in voiceList)
            {
                if (kv.Value == null) continue;
                if (string.Equals(kv.Key, voiceIdOrFile, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
                if (!string.IsNullOrEmpty(stem) && string.Equals(kv.Key, stem, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
            }

            clip = null;
            return false;
        }

        private string ResolveL2dVoiceFileName(string voiceIdOrFile)
        {
            if (SelectAudioType(voiceIdOrFile) != AudioType.UNKNOWN)
            {
                return voiceIdOrFile;
            }

            if (!string.IsNullOrEmpty(voiceDataPath) &&
                !voiceDataPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !voiceDataPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                string[] candidates =
                {
                    $"{voiceIdOrFile}.ogg",
                    $"{voiceIdOrFile}.wav",
                    $"{voiceIdOrFile}.mp3",
                    voiceIdOrFile
                };
                for (var i = 0; i < candidates.Length; i++)
                {
                    var localPath = ToLocalFilePath(BuildSoundPath(voiceDataPath, candidates[i]));
                    if (File.Exists(localPath))
                    {
                        return candidates[i];
                    }
                }
            }

            return $"{voiceIdOrFile}.ogg";
        }

        #endregion

        #region L2D SFX Linkage

        public void PlayUiClickSfx()
        {
            if (HasLocalUiClickSfx() && se != null)
            {
                PlayOneShotSeFromData(UiClickSfxFileName, 1f);
                return;
            }

            PlayFallbackSelectSound();
        }

        private bool HasLocalUiClickSfx()
        {
            if (string.IsNullOrEmpty(soundEffectDataPath))
            {
                return false;
            }

            if (hasCheckedUiClickSfx &&
                string.Equals(cachedUiClickSfxDataPath, soundEffectDataPath, StringComparison.Ordinal))
            {
                return hasLocalUiClickSfx;
            }

            cachedUiClickSfxDataPath = soundEffectDataPath;
            hasCheckedUiClickSfx = true;

            if (soundEffectDataPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                soundEffectDataPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                hasLocalUiClickSfx = false;
                return false;
            }

            var localFilePath = ToLocalFilePath(Path.Combine(soundEffectDataPath, UiClickSfxFileName));
            hasLocalUiClickSfx = File.Exists(localFilePath);
            return hasLocalUiClickSfx;
        }

        private void PlayFallbackSelectSound()
        {
            if (cachedSelectButton == null)
            {
                cachedSelectButton = FindObjectOfType<SelectButton>(true);
            }

            if (cachedSelectButton != null && cachedSelectButton.selectSound != null)
            {
                var effectiveGain = ComputeEffectiveSeGain(se != null ? se.GlobalVolume : 1f);
                cachedSelectButton.selectSound.volume = effectiveGain;
                cachedSelectButton.selectSound.Play();
                if (cachedSelectButton.selectSound.clip != null)
                {
                    OfflineAudioMixer.PlayOneShotDirect(
                        "ui:select",
                        cachedSelectButton.selectSound.clip,
                        effectiveGain,
                        cachedSelectButton.selectSound.pitch);
                }
            }
        }

        public void PlayOneShotSeFromData(string fileName, float volumeScale = 1f)
        {
            PlayOneShotSeInternal(fileName, volumeScale, 1f, silentOnMissing: true);
        }

        public void PlayL2dSfx(string clipName, float volume = 1f, float pitch = 1f)
        {
            PlayOneShotSeInternal(clipName, volume, pitch, silentOnMissing: false);
        }

        private void PlayOneShotSeInternal(string clipName, float volume, float pitch, bool silentOnMissing)
        {
            if (string.IsNullOrEmpty(clipName) || se == null) return;

            if (TryGetCachedSoundEffect(clipName, out var cachedClip))
            {
                se.PlayOneShotWithParams(clipName, cachedClip, volume, pitch);
                return;
            }

            StartCoroutine(LoadAndPlaySfxCoroutine(clipName, volume, pitch, l2dSfxSessionVersion, silentOnMissing));
        }

        private IEnumerator LoadAndPlaySfxCoroutine(string clipName, float volume, float pitch, int sessionVersion, bool silentOnMissing)
        {
            if (string.IsNullOrEmpty(soundEffectDataPath))
            {
                if (!silentOnMissing)
                {
                    debugConsole?.PrintLog($"<color=yellow>L2D SFX path not configured: {clipName}</color>");
                }
                yield break;
            }

            var resolvedName = ResolveL2dSfxFileName(clipName);
            if (string.IsNullOrEmpty(resolvedName))
            {
                if (!silentOnMissing)
                {
                    debugConsole?.PrintLog($"<color=yellow>L2D SFX not found: {clipName}</color>");
                }
                yield break;
            }

            var fullPath = BuildSoundPath(soundEffectDataPath, resolvedName);
            using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(resolvedName)))
            {
                yield return www.SendWebRequest();
                if (sessionVersion != l2dSfxSessionVersion) yield break;

                if (www.result != UnityWebRequest.Result.Success)
                {
                    if (!silentOnMissing)
                    {
                        debugConsole?.PrintLog($"<color=yellow>Failed to load L2D SFX: {resolvedName} ({www.error})</color>");
                    }
                    yield break;
                }

                var clip = DownloadHandlerAudioClip.GetContent(www);
                if (clip == null)
                {
                    if (!silentOnMissing)
                    {
                        debugConsole?.PrintLog($"<color=yellow>Failed to decode L2D SFX: {resolvedName}</color>");
                    }
                    yield break;
                }

                soundEffectList[clipName] = clip;
                se?.PlayOneShotWithParams(clipName, clip, volume, pitch);
            }
        }

        private bool TryGetCachedSoundEffect(string clipName, out AudioClip clip)
        {
            if (soundEffectList.TryGetValue(clipName, out clip) && clip != null) return true;

            var stem = Path.GetFileNameWithoutExtension(clipName);
            foreach (var kv in soundEffectList)
            {
                if (kv.Value == null) continue;
                if (string.Equals(kv.Key, clipName, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
                if (!string.IsNullOrEmpty(stem) && string.Equals(kv.Key, stem, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
                if (!string.IsNullOrEmpty(stem) &&
                    string.Equals(Path.GetFileNameWithoutExtension(kv.Key), stem, StringComparison.OrdinalIgnoreCase))
                {
                    clip = kv.Value;
                    return true;
                }
            }

            clip = null;
            return false;
        }

        private string ResolveL2dSfxFileName(string clipName)
        {
            var isHttp = soundEffectDataPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         soundEffectDataPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            if (isHttp)
            {
                return SelectAudioType(clipName) != AudioType.UNKNOWN ? clipName : $"{clipName}.wav";
            }

            string[] candidates = SelectAudioType(clipName) != AudioType.UNKNOWN
                ? new[] { clipName }
                : new[] { clipName, $"{clipName}.wav", $"{clipName}.ogg", $"{clipName}.mp3" };

            for (var i = 0; i < candidates.Length; i++)
            {
                var localPath = ToLocalFilePath(BuildSoundPath(soundEffectDataPath, candidates[i]));
                if (File.Exists(localPath))
                {
                    return candidates[i];
                }
            }

            return null;
        }

        #endregion

        #region BgFx Companion Audio

        public void PlayFxAudio(string clipName, bool loop, float volume = 1f)
        {
            PlayFxAudio(clipName, clipName, loop, volume, null);
        }

        public void PlayFxAudio(string fxKey, string clipName, bool loop, float volume = 1f, string fallbackClipName = null)
        {
            if (string.IsNullOrEmpty(clipName)) return;
            var key = string.IsNullOrEmpty(fxKey) ? clipName : fxKey;

            StopFxAudio(key);
            var requestVersion = ++fxAudioRequestCounter;
            activeFxRequestVersions[key] = requestVersion;

            if (TryGetCachedFxClip(clipName, out var cachedClip) ||
                (!string.IsNullOrEmpty(fallbackClipName) && TryGetCachedFxClip(fallbackClipName, out cachedClip)))
            {
                PlayFxClipImmediate(key, cachedClip, loop, volume);
                return;
            }

            StartCoroutine(LoadAndPlayFxAudioCoroutine(
                key, clipName, fallbackClipName, loop, volume, requestVersion, fxAudioSessionVersion));
        }

        public void StopFxAudio(string fxKey)
        {
            if (string.IsNullOrEmpty(fxKey)) return;

            activeFxRequestVersions.Remove(fxKey);
            if (fxAudioChannels.TryGetValue(fxKey, out var channel) && channel?.source != null)
            {
                channel.source.Stop();
                channel.source.loop = false;
                channel.source.clip = null;
            }

            OfflineAudioMixer.StopFxAudio(fxKey);
        }

        public void StopAllFxAudio()
        {
            fxAudioSessionVersion++;
            activeFxRequestVersions.Clear();

            foreach (var channel in fxAudioChannels.Values)
            {
                if (channel?.source == null) continue;
                channel.source.Stop();
                channel.source.loop = false;
                channel.source.clip = null;
            }

            OfflineAudioMixer.StopAllFxAudio();
        }

        private float ComputeEffectiveFxGain(float channelVolume)
        {
            var seGlobal = se != null ? se.GlobalVolume : 1f;
            return ComputeEffectiveSeGain(seGlobal * Mathf.Clamp01(channelVolume));
        }

        private void ApplyFxAudioVolumes()
        {
            lastAppliedFxEffectiveScale = ComputeEffectiveFxGain(1f);
            foreach (var channel in fxAudioChannels.Values)
            {
                if (channel?.source == null) continue;
                channel.source.volume = ComputeEffectiveFxGain(channel.channelVolume);
            }
        }

        private bool TryGetCachedFxClip(string clipName, out AudioClip clip)
        {
            if (string.IsNullOrEmpty(clipName))
            {
                clip = null;
                return false;
            }

            if (fxClipCache.TryGetValue(clipName, out clip) && clip != null) return true;
            return TryGetCachedSoundEffect(clipName, out clip);
        }

        private void PlayFxClipImmediate(string fxKey, AudioClip clip, bool loop, float volume)
        {
            if (clip == null) return;

            if (!fxAudioChannels.TryGetValue(fxKey, out var channel) || channel == null || channel.source == null)
            {
                var child = new GameObject($"FX_Audio_{fxKey}");
                child.transform.SetParent(transform, false);
                var src = child.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.spatialBlend = 0f;
                channel = new FxAudioChannel
                {
                    source = src,
                    channelVolume = 1f
                };
                fxAudioChannels[fxKey] = channel;
            }

            channel.channelVolume = Mathf.Clamp01(volume);
            channel.source.Stop();
            channel.source.clip = clip;
            channel.source.loop = loop;
            channel.source.pitch = 1f;
            channel.source.volume = ComputeEffectiveFxGain(channel.channelVolume);
            lastAppliedFxEffectiveScale = ComputeEffectiveFxGain(1f);
            channel.source.Play();

            OfflineAudioMixer.PlayFxAudio(fxKey, clip, loop, channel.channelVolume);
        }

        private IEnumerator LoadAndPlayFxAudioCoroutine(
            string fxKey,
            string clipName,
            string fallbackClipName,
            bool loop,
            float volume,
            int requestVersion,
            int sessionVersion)
        {
            if (string.IsNullOrEmpty(soundEffectDataPath)) yield break;

            var resolvedName = ResolveL2dSfxFileName(clipName);
            if (string.IsNullOrEmpty(resolvedName) && !string.IsNullOrEmpty(fallbackClipName))
            {
                resolvedName = ResolveL2dSfxFileName(fallbackClipName);
            }
            if (string.IsNullOrEmpty(resolvedName)) yield break;

            var fullPath = BuildSoundPath(soundEffectDataPath, resolvedName);
            using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(resolvedName)))
            {
                yield return www.SendWebRequest();
                if (sessionVersion != fxAudioSessionVersion) yield break;
                if (!activeFxRequestVersions.TryGetValue(fxKey, out var activeVersion) || activeVersion != requestVersion)
                {
                    yield break;
                }

                if (www.result != UnityWebRequest.Result.Success) yield break;

                var clip = DownloadHandlerAudioClip.GetContent(www);
                if (clip == null) yield break;

                fxClipCache[clipName] = clip;
                var stem = Path.GetFileNameWithoutExtension(resolvedName);
                if (!string.IsNullOrEmpty(stem))
                {
                    fxClipCache[stem] = clip;
                }

                PlayFxClipImmediate(fxKey, clip, loop, volume);
            }
        }

        #endregion

        #region Ambience Track

        private AudioSource AmbienceActiveSource
        {
            get
            {
                EnsureAmbienceSources();
                return ambienceActiveSlot == 0 ? ambiencePrimarySource : ambienceSecondarySource;
            }
        }

        private AudioSource AmbienceFadeOutSource
        {
            get
            {
                EnsureAmbienceSources();
                return ambienceActiveSlot == 0 ? ambienceSecondarySource : ambiencePrimarySource;
            }
        }

        private void EnsureAmbienceSources()
        {
            if (ambiencePrimarySource == null)
            {
                var existing = transform.Find("Ambience_A");
                var go = existing != null ? existing.gameObject : new GameObject("Ambience_A");
                go.transform.SetParent(transform, false);
                ambiencePrimarySource = go.GetComponent<AudioSource>() ?? go.AddComponent<AudioSource>();
                ambiencePrimarySource.playOnAwake = false;
                ambiencePrimarySource.loop = true;
                ambiencePrimarySource.spatialBlend = 0f;
            }

            if (ambienceSecondarySource == null)
            {
                var existing = transform.Find("Ambience_B");
                var go = existing != null ? existing.gameObject : new GameObject("Ambience_B");
                go.transform.SetParent(transform, false);
                ambienceSecondarySource = go.GetComponent<AudioSource>() ?? go.AddComponent<AudioSource>();
                ambienceSecondarySource.playOnAwake = false;
                ambienceSecondarySource.loop = true;
                ambienceSecondarySource.spatialBlend = 0f;
            }
        }

        private void ResetAmbienceState()
        {
            ambienceSessionVersion++;
            ambienceRequestVersion++;
            ambienceVolVersion++;

            if (ambienceFadeCoroutine != null)
            {
                StopCoroutine(ambienceFadeCoroutine);
                ambienceFadeCoroutine = null;
            }

            if (ambienceVolCoroutine != null)
            {
                StopCoroutine(ambienceVolCoroutine);
                ambienceVolCoroutine = null;
            }

            if (ambienceLoadCoroutine != null)
            {
                StopCoroutine(ambienceLoadCoroutine);
                ambienceLoadCoroutine = null;
            }

            ambienceIsFadingOut = false;
            ambienceFadeOutElapsed = 0f;
            ambienceFadeOutDuration = 0f;
            ambienceFadeOutStartScale = 0f;
            ambienceVolume = 1f;
            ambienceClipVolume = 1f;
            ambienceFadeScale = 1f;
            ambienceActiveSlot = 0;

            if (ambiencePrimarySource != null)
            {
                ambiencePrimarySource.Stop();
                ambiencePrimarySource.clip = null;
            }

            if (ambienceSecondarySource != null)
            {
                ambienceSecondarySource.Stop();
                ambienceSecondarySource.clip = null;
            }

            ambienceList.Clear();
            OfflineAudioMixer.StopAmbience(0f);
        }

        public void AmbienceCommand(string ambCommand)
        {
            if (string.IsNullOrWhiteSpace(ambCommand)) return;
            var l = ambCommand.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (l.Length < 2) return;

            switch (l[1].ToLowerInvariant())
            {
                case "load":
                    if (l.Length >= 4)
                    {
                        var fileRelPath = string.Join(" ", l, 3, l.Length - 3);
                        LoadAmbience(l[2], fileRelPath);
                    }
                    break;

                case "play":
                case "set":
                {
                    if (l.Length < 3) break;
                    var id = l[2];
                    var fadeSec = 0.5f;
                    var clipVol = 1.0f;
                    if (l.Length >= 4 && TryParseFloat(l[3], out var parsedFade))
                    {
                        fadeSec = Mathf.Max(0f, parsedFade);
                    }
                    if (l.Length >= 5 && TryParseFloat(l[4], out var parsedVol))
                    {
                        clipVol = Mathf.Clamp01(parsedVol);
                    }
                    PlayAmbience(id, fadeSec, clipVol);
                    break;
                }

                case "crossfade":
                {
                    if (l.Length < 3) break;
                    var id = l[2];
                    var fadeSec = 1.0f;
                    var clipVol = ambienceClipVolume;
                    if (l.Length >= 4 && TryParseFloat(l[3], out var parsedFade))
                    {
                        fadeSec = Mathf.Max(0f, parsedFade);
                    }
                    if (l.Length >= 5 && TryParseFloat(l[4], out var parsedVol))
                    {
                        clipVol = Mathf.Clamp01(parsedVol);
                    }
                    PlayAmbience(id, fadeSec, clipVol);
                    break;
                }

                case "stop":
                {
                    var fadeSec = 0.5f;
                    if (l.Length >= 3 && TryParseFloat(l[2], out var parsedFade))
                    {
                        fadeSec = Mathf.Max(0f, parsedFade);
                    }
                    StopAmbience(fadeSec);
                    break;
                }

                case "v":
                case "vol":
                {
                    if (l.Length < 3 || !TryParseFloat(l[2], out var targetVol)) break;
                    var fadeSec = 0.3f;
                    if (l.Length >= 4 && TryParseFloat(l[3], out var parsedFade))
                    {
                        fadeSec = Mathf.Max(0f, parsedFade);
                    }
                    SetAmbienceVolume(targetVol, fadeSec);
                    break;
                }
            }
        }

        public void PlayAmbience(string idOrFile, float fadeSec = 0.5f, float clipVol = 1f)
        {
            if (string.IsNullOrEmpty(idOrFile)) return;
            EnsureAmbienceSources();

            ambienceRequestVersion++;
            var version = ambienceRequestVersion;
            if (ambienceLoadCoroutine != null)
            {
                StopCoroutine(ambienceLoadCoroutine);
                ambienceLoadCoroutine = null;
            }

            if (TryGetCachedAmbienceClip(idOrFile, out var clip))
            {
                StartAmbiencePlayback(idOrFile, clip, fadeSec, clipVol, version);
                return;
            }

            var session = ambienceSessionVersion;
            ambienceLoadCoroutine = StartCoroutine(LoadAmbienceClipCoroutine(
                idOrFile,
                idOrFile,
                session,
                loadedClip =>
                {
                    ambienceLoadCoroutine = null;
                    if (version != ambienceRequestVersion || session != ambienceSessionVersion || loadedClip == null)
                    {
                        return;
                    }
                    StartAmbiencePlayback(idOrFile, loadedClip, fadeSec, clipVol, version);
                }));
        }

        public void StopAmbience(float fadeSec = 0.5f)
        {
            ambienceRequestVersion++;
            var version = ambienceRequestVersion;

            if (ambienceLoadCoroutine != null)
            {
                StopCoroutine(ambienceLoadCoroutine);
                ambienceLoadCoroutine = null;
            }

            if (ambienceFadeCoroutine != null)
            {
                StopCoroutine(ambienceFadeCoroutine);
                ambienceFadeCoroutine = null;
            }

            EnsureAmbienceSources();
            var active = AmbienceActiveSource;
            if (fadeSec <= 0.001f || active == null || !active.isPlaying)
            {
                StopAmbienceImmediate();
                return;
            }

            ambienceFadeCoroutine = StartCoroutine(AmbienceStopFadeCoroutine(ambienceFadeScale, fadeSec, version));
        }

        public void SetAmbienceVolume(float targetVol, float fadeSec = 0.3f)
        {
            ambienceVolVersion++;
            var version = ambienceVolVersion;
            if (ambienceVolCoroutine != null)
            {
                StopCoroutine(ambienceVolCoroutine);
                ambienceVolCoroutine = null;
            }

            var clamped = Mathf.Clamp01(targetVol);
            if (fadeSec <= 0.001f)
            {
                ambienceVolume = clamped;
                ApplyAmbienceVolumes();
                return;
            }

            ambienceVolCoroutine = StartCoroutine(AmbienceVolumeFadeCoroutine(ambienceVolume, clamped, fadeSec, version));
        }

        private void StartAmbiencePlayback(string id, AudioClip clip, float fadeSec, float clipVol, int version)
        {
            if (clip == null) return;
            EnsureAmbienceSources();

            if (ambienceFadeCoroutine != null)
            {
                StopCoroutine(ambienceFadeCoroutine);
                ambienceFadeCoroutine = null;
            }

            var prevSource = AmbienceActiveSource;
            var prevPlaying = prevSource != null && prevSource.isPlaying && prevSource.clip != null;
            var prevScale = ambienceClipVolume * ambienceFadeScale;

            var clampedClipVol = Mathf.Clamp01(clipVol);
            var safeFade = Mathf.Max(0f, fadeSec);

            if (prevPlaying && safeFade > 0.001f)
            {
                // Swap slots so previous clip continues seamlessly while fading out on the secondary slot.
                ambienceActiveSlot = 1 - ambienceActiveSlot;
                ambienceIsFadingOut = true;
                ambienceFadeOutStartScale = prevScale;
                ambienceFadeOutDuration = safeFade;
                ambienceFadeOutElapsed = 0f;
            }
            else
            {
                StopAmbienceFadeOutSlot();
            }

            ambienceClipVolume = clampedClipVol;
            var nextSource = AmbienceActiveSource;
            nextSource.Stop();
            nextSource.clip = clip;
            nextSource.loop = true;
            nextSource.time = 0f;

            if (safeFade > 0.001f)
            {
                ambienceFadeScale = 0f;
                var initialGain = ComputeEffectiveAmbienceGain(0f);
                nextSource.volume = initialGain;
                nextSource.Play();
                OfflineAudioMixer.SetAmbience(clip, initialGain, prevPlaying ? safeFade : 0f);
                ambienceFadeCoroutine = StartCoroutine(AmbienceFadeInCoroutine(safeFade, version));
            }
            else
            {
                ambienceFadeScale = 1f;
                var fullGain = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceClipVolume);
                nextSource.volume = fullGain;
                nextSource.Play();
                OfflineAudioMixer.SetAmbience(clip, fullGain, 0f);
            }

            debugConsole?.PrintLog($"Ambience: <color=lime>{id}</color>");
        }

        private void StopAmbienceFadeOutSlot()
        {
            ambienceIsFadingOut = false;
            ambienceFadeOutElapsed = 0f;
            ambienceFadeOutDuration = 0f;
            ambienceFadeOutStartScale = 0f;

            var fadeOut = AmbienceFadeOutSource;
            if (fadeOut != null)
            {
                fadeOut.Stop();
                fadeOut.clip = null;
            }
        }

        private void StopAmbienceImmediate()
        {
            StopAmbienceFadeOutSlot();
            var active = AmbienceActiveSource;
            if (active != null)
            {
                active.Stop();
                active.clip = null;
            }
            ambienceFadeScale = 1f;
            OfflineAudioMixer.StopAmbience(0f);
        }

        private void UpdateAmbienceFadeOut()
        {
            if (!ambienceIsFadingOut) return;
            var fadeOut = AmbienceFadeOutSource;
            if (fadeOut == null || !fadeOut.isPlaying)
            {
                StopAmbienceFadeOutSlot();
                return;
            }

            ambienceFadeOutElapsed += Time.deltaTime;
            var t = ambienceFadeOutDuration > 0f ? Mathf.Clamp01(ambienceFadeOutElapsed / ambienceFadeOutDuration) : 1f;
            fadeOut.volume = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceFadeOutStartScale * (1f - t));
            if (t >= 1f)
            {
                StopAmbienceFadeOutSlot();
            }
        }

        private void ApplyAmbienceVolumes()
        {
            var active = ambiencePrimarySource != null || ambienceSecondarySource != null ? AmbienceActiveSource : null;
            var activeGain = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceClipVolume * ambienceFadeScale);
            if (active != null && active.isPlaying)
            {
                active.volume = activeGain;
                OfflineAudioMixer.SetAmbienceEffectiveGain(activeGain);
            }

            if (ambienceIsFadingOut)
            {
                var fadeOut = AmbienceFadeOutSource;
                if (fadeOut != null && fadeOut.isPlaying)
                {
                    var t = ambienceFadeOutDuration > 0f ? Mathf.Clamp01(ambienceFadeOutElapsed / ambienceFadeOutDuration) : 1f;
                    fadeOut.volume = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceFadeOutStartScale * (1f - t));
                }
            }
        }

        private IEnumerator AmbienceFadeInCoroutine(float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != ambienceRequestVersion) yield break;
                elapsed += Time.deltaTime;
                ambienceFadeScale = Mathf.Clamp01(elapsed / duration);
                ApplyAmbienceVolumes();
                yield return null;
            }

            if (version != ambienceRequestVersion) yield break;
            ambienceFadeScale = 1f;
            ApplyAmbienceVolumes();
            ambienceFadeCoroutine = null;
        }

        private IEnumerator AmbienceStopFadeCoroutine(float startScale, float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != ambienceRequestVersion) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                ambienceFadeScale = Mathf.Lerp(startScale, 0f, t);
                ApplyAmbienceVolumes();
                yield return null;
            }

            if (version != ambienceRequestVersion) yield break;
            StopAmbienceImmediate();
            ambienceFadeCoroutine = null;
        }

        private IEnumerator AmbienceVolumeFadeCoroutine(float startVol, float targetVol, float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != ambienceVolVersion) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                ambienceVolume = Mathf.Lerp(startVol, targetVol, t);
                ApplyAmbienceVolumes();
                yield return null;
            }

            if (version != ambienceVolVersion) yield break;
            ambienceVolume = targetVol;
            ApplyAmbienceVolumes();
            ambienceVolCoroutine = null;
        }

        private bool TryGetCachedAmbienceClip(string idOrFile, out AudioClip clip)
        {
            if (string.IsNullOrEmpty(idOrFile))
            {
                clip = null;
                return false;
            }

            if (ambienceList.TryGetValue(idOrFile, out clip) && clip != null) return true;
            var stem = Path.GetFileNameWithoutExtension(idOrFile);
            if (!string.IsNullOrEmpty(stem) && ambienceList.TryGetValue(stem, out clip) && clip != null) return true;

            if (TryGetCachedSoundEffect(idOrFile, out clip)) return true;
            if (TryGetCachedBgm(idOrFile, out clip)) return true;

            clip = null;
            return false;
        }

        private string ResolveAmbienceFullPath(string fileName, out string resolvedFileName)
        {
            resolvedFileName = fileName;
            string[] roots = { ambienceDataPath, soundEffectDataPath, bgmDataPath };
            string[] candidates = SelectAudioType(fileName) != AudioType.UNKNOWN
                ? new[] { fileName }
                : new[] { fileName, $"{fileName}.ogg", $"{fileName}.wav", $"{fileName}.mp3" };

            for (var r = 0; r < roots.Length; r++)
            {
                var root = roots[r];
                if (string.IsNullOrEmpty(root)) continue;

                var isHttp = root.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             root.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (isHttp)
                {
                    resolvedFileName = SelectAudioType(fileName) != AudioType.UNKNOWN ? fileName : $"{fileName}.ogg";
                    return BuildSoundPath(root, resolvedFileName);
                }

                for (var c = 0; c < candidates.Length; c++)
                {
                    var fullPath = BuildSoundPath(root, candidates[c]);
                    if (File.Exists(ToLocalFilePath(fullPath)))
                    {
                        resolvedFileName = candidates[c];
                        return fullPath;
                    }
                }
            }

            var fallbackRoot = !string.IsNullOrEmpty(ambienceDataPath) ? ambienceDataPath : soundEffectDataPath;
            if (string.IsNullOrEmpty(fallbackRoot)) return null;
            resolvedFileName = SelectAudioType(fileName) != AudioType.UNKNOWN ? fileName : $"{fileName}.ogg";
            return BuildSoundPath(fallbackRoot, resolvedFileName);
        }

        private IEnumerator LoadAmbienceClipCoroutine(string nameId, string fileName, int sessionVersion, Action<AudioClip> onLoaded)
        {
            var fullPath = ResolveAmbienceFullPath(fileName, out var resolvedName);
            if (string.IsNullOrEmpty(fullPath))
            {
                debugConsole?.PrintLog($"<color=red>Ambience path not configured: {fileName}</color>");
                onLoaded?.Invoke(null);
                yield break;
            }

            using (var www = UnityWebRequestMultimedia.GetAudioClip(ToRequestUrl(fullPath), SelectAudioType(resolvedName)))
            {
                yield return www.SendWebRequest();
                if (sessionVersion != ambienceSessionVersion) yield break;

                if (www.result != UnityWebRequest.Result.Success)
                {
                    debugConsole?.PrintLog($"<color=red>Failed to load Ambience: {resolvedName} ({www.error})</color>");
                    onLoaded?.Invoke(null);
                    yield break;
                }

                var clip = DownloadHandlerAudioClip.GetContent(www);
                if (clip == null)
                {
                    debugConsole?.PrintLog($"<color=red>Failed to decode Ambience: {resolvedName}</color>");
                    onLoaded?.Invoke(null);
                    yield break;
                }

                ambienceList[nameId] = clip;
                debugConsole?.PrintLog($"Load Ambience: <color=lime>{resolvedName}</color>");
                onLoaded?.Invoke(clip);
            }
        }

        #endregion
    }
}

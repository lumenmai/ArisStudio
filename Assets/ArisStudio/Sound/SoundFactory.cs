using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ArisStudio.Core;
using Aris.Compiler;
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
        public bool IsScenarioVoicePlaying => voice != null && voice.IsPlaying;
        public bool IsVoiceBusy => l2dVoiceCoroutine != null || (IsScenarioVoicePlaying && !voice.IsLooping);
        public AudioClip LastPlayedVoiceClip { get; private set; }
        public string LastPlayedVoiceId { get; private set; }
        public int LastPlayedVoiceBeatToken { get; private set; }
        public event Action<AudioClip, int> OnVoicePlayed;

        private const string ScopeBgm = "Sound.Bgm";
        private const string ScopeSe = "Sound.Se";
        private const string ScopeVoice = "Sound.Voice";
        private const string ScopeAmb = "Sound.Amb";
        private const string ScopeFx = "Sound.Fx";
        private const string OfficialBgmKeyPrefix = Aris.Compiler.OfficialBgmKey.Prefix;

        private bool isReplayingVoiceClip;
        private AudioSource logVoiceReplaySource;
        public bool IsReplayingVoice
        {
            get
            {
                if (!isReplayingVoiceClip) return false;
                var source = GetLogVoiceReplaySource(createIfMissing: false);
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
                var source = GetLogVoiceReplaySource(createIfMissing: false);
                return source != null ? source.clip : null;
            }
        }

        /// <summary>
        /// Official MX.Audio BGM loop descriptor (mirrors the <co_Play>d__43 fields loopBeginTime /
        /// loopDurationTime / transitionBeginDspTime / offsetDspTime of the retail client).
        /// </summary>
        private struct BgmLoopRange
        {
            public readonly float startSec;
            public readonly float endSec;
            public readonly float transitionSec;
            public readonly float offsetSec;

            public BgmLoopRange(float startSec, float endSec, float transitionSec = 0.2f, float offsetSec = 0f)
            {
                this.startSec = startSec;
                this.endSec = endSec;
                this.transitionSec = transitionSec;
                this.offsetSec = offsetSec;
            }
        }

#pragma warning disable 0649
        [Serializable]
        private sealed class OfficialBgmLoopTableData
        {
            public int version;
            public OfficialBgmLoopEntry[] entries;
        }

        [Serializable]
        private sealed class OfficialBgmLoopEntry
        {
            public string stem;
            public int id;
            public float volume;
            public float loopStart;
            public float loopEnd;
            public float loopTransition;
            public float loopOffset;
        }

        [Serializable]
        private sealed class OfficialBgmTableData
        {
            public int version;
            public OfficialBgmEntry[] entries;
        }

        [Serializable]
        internal sealed class OfficialBgmEntry
        {
            public int Id;
            public string Path;
            public float Volume;
            public float LoopStartTime;
            public float LoopEndTime;
            public float LoopTranstionTime;
            public float LoopOffsetTime;
        }
#pragma warning restore 0649

        private static readonly OfficialTableLoader.Cache<Dictionary<string, OfficialBgmLoopEntry>> OfficialBgmLoops =
            new OfficialTableLoader.Cache<Dictionary<string, OfficialBgmLoopEntry>>(
                "bgm_loop_table.json", LoadOfficialBgmLoops,
                new Dictionary<string, OfficialBgmLoopEntry>(StringComparer.OrdinalIgnoreCase));
        private static readonly OfficialTableLoader.Cache<Dictionary<int, OfficialBgmEntry>> OfficialBgmById =
            new OfficialTableLoader.Cache<Dictionary<int, OfficialBgmEntry>>(
                "bgm_official_table.json", LoadOfficialBgmTable, new Dictionary<int, OfficialBgmEntry>());

        readonly Dictionary<string, AudioClip> bgmList = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> bgmRequestedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly CustomBgmMetadata customMetadata = new CustomBgmMetadata();
        private readonly Dictionary<AudioClip, (string Id, string Path)> customBgmFiles =
            new Dictionary<AudioClip, (string, string)>();
        private readonly Dictionary<AudioClip, (string Id, string Path)> dataBgmFiles =
            new Dictionary<AudioClip, (string, string)>();
        private readonly Dictionary<(string Id, int ScopeVersion), int> pendingBgmLoads =
            new Dictionary<(string Id, int ScopeVersion), int>();
        readonly Dictionary<string, AudioClip> soundEffectList = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, AudioClip> voiceList = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, AudioClip> ambienceList = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, BgmLoopRange> bgmLoopPoints = new Dictionary<string, BgmLoopRange>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> bgmManualLoopOverrides = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool hasSavedL2dBgm;
        private AudioClip savedL2dBgmClip;
        private bool savedL2dBgmWasPlaying;
        private float savedL2dTrackGain = 1f;
        private BgmLoopRange? savedL2dBgmLoop;
        private (AudioClip Clip, BgmLoopRange? Loop) pendingL2dRestore;

        // Optional BGM voice auto-ducking (default off to match official snapshots)
        private const float BgmDuckAttackSeconds = 0.20f;
        private const float BgmDuckReleaseSeconds = 0.35f;
        private bool bgmDuckEnabled;
        private float bgmDuckFactor = 0.55f;
        private float bgmDuckReleaseSpan = 0.45f;
        private float bgmDuckCurrentScale = 1f;

        // Independent Ambience dual-source crossfade track (unaffected by SE stop)
        private AudioSource ambiencePrimarySource;
        private AudioSource ambienceSecondarySource;
        private int ambienceActiveSlot;
        private bool ambiencePaused;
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
        private string activeAmbienceLoadId;
        private int ambienceRequestVersion;
        private int ambienceVolVersion;
        private int ambienceSessionVersion;
        private AudioClip l2dFadeOwner;
        private float l2dRestoreScale;
        private bool exitingL2dBgm;
        private int l2dBgmRequestVersion;
        private Coroutine l2dBgmCoroutine;
        private int l2dVoiceRequestVersion;
        private Coroutine l2dVoiceCoroutine;
        private int l2dSfxSessionVersion;
        private sealed class FxAudioChannel
        {
            public AudioSource source;
            public float channelVolume = 1f;
            public bool coveredByWeather;
            public float MixVolume => coveredByWeather ? 0f : channelVolume;
        }
        private readonly Dictionary<string, FxAudioChannel> fxAudioChannels =
            new Dictionary<string, FxAudioChannel>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AudioClip> fxClipCache =
            new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> activeFxRequestVersions =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal const string WeatherKeyPrefix = "legacy-weather:";
        private readonly Dictionary<string, List<Action<AudioClip>>> pendingFxLoads =
            new Dictionary<string, List<Action<AudioClip>>>(StringComparer.Ordinal);
        private int fxAudioSessionVersion;
        private int fxAudioRequestCounter;
        private bool seVolumeHookBound;
        private bool voiceVolumeHookBound;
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
        private const float ScenarioBgmFadeSeconds = 0.5f;
        private AudioClip pendingScenarioBgm;
        private readonly List<string[]> pendingBgmLoopCommands = new List<string[]>();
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
        private const float UiExpandSfxVolumeScale = 0.42f;
        private const float UiExpandSfxPitch = 1.08f;
        private const string ScopeUi = "Sound.Ui";
        private AudioClip uiClickClip;
        private readonly List<(float volume, float pitch)> pendingUiSounds = new List<(float, float)>();

        private void Awake()
        {
            EnsureSharedAudioPrefsLoaded();
            EnsureVoice();
            BindVolumeHooks();
        }

        private void Start()
        {
            BindVolumeHooks();
            SetupSoundSettingsUI();
            RefreshAllVolumes();
        }

        private void OnDestroy()
        {
            UnbindVolumeHooks();
            CancelL2dBgmState();
            CancelL2dVoiceState();
            ClearAllDynamicAudioLoads();
            StopAllFxAudioInternal(destroyChannels: false);
            fxAudioChannels.Clear();
            fxClipCache.Clear();
            ResetAmbienceState();
            StopReplayVoice();
            if (bgm != null) bgm.ReleaseClips();
            if (se != null) se.ResetState();
            if (voice != null) voice.ResetState();
            soundLoadTokens.Clear();
            bgmList.Clear();
            uiClickClip = null;
            soundEffectList.Clear();
            voiceList.Clear();
            ClearAllAudioAssetScopes();
        }

        private void BindVolumeHooks()
        {
            if (se != null && !seVolumeHookBound)
            {
                se.OnVolumesApplied += ApplyFxAudioVolumes;
                seVolumeHookBound = true;
            }

            if (voice != null && !voiceVolumeHookBound)
            {
                voice.OnEffectiveVolumeChanged += ApplyLogVoiceReplayVolume;
                voiceVolumeHookBound = true;
            }
        }

        private void UnbindVolumeHooks()
        {
            if (se != null && seVolumeHookBound)
            {
                se.OnVolumesApplied -= ApplyFxAudioVolumes;
            }
            seVolumeHookBound = false;

            if (voice != null && voiceVolumeHookBound)
            {
                voice.OnEffectiveVolumeChanged -= ApplyLogVoiceReplayVolume;
            }
            voiceVolumeHookBound = false;
        }

        private static void ClearAllAudioAssetScopes()
        {
            RuntimeAssetRegistry.Shared.ClearScope(ScopeBgm);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeSe);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeUi);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeVoice);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeAmb);
            RuntimeAssetRegistry.Shared.ClearScope(ScopeFx);
        }

        private void Update()
        {
            UpdateBgmDucking();
            UpdateAmbienceFadeOut();
        }

        private void UpdateBgmDucking()
        {
            if (bgm == null) return;

            var target = (bgmDuckEnabled && IsVoiceBusy) ? bgmDuckFactor : 1f;
            if (Mathf.Approximately(bgmDuckCurrentScale, target)) return;

            var isAttack = target < bgmDuckCurrentScale;
            var span = isAttack
                ? Mathf.Max(0.01f, 1f - bgmDuckFactor)
                : Mathf.Max(0.01f, bgmDuckEnabled ? (1f - bgmDuckFactor) : bgmDuckReleaseSpan);
            var duration = isAttack ? BgmDuckAttackSeconds : BgmDuckReleaseSeconds;
            var step = (span / duration) * VideoExportController.ScenarioScaledDelta;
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
            return ComputeEffectiveGain(logicalVolume, seMuted);
        }

        public void RefreshAllVolumes()
        {
            bgm?.ApplyEffectiveVolume();
            se?.ApplyVolumes();
            voice?.ApplyEffectiveVolume();
            ApplyLogVoiceReplayVolume();
            ApplyAmbienceVolumes();
            ApplyFxAudioVolumes();
        }

        private void EnsureVoice()
        {
            if (voice == null)
            {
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

            BindVolumeHooks();
        }

        private static string CombineDataSubPath(string rootPath, string subDir)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) return subDir;
            if (SafePathResolver.IsHttpRoot(rootPath))
            {
                return $"{rootPath.Trim().TrimEnd('/')}/{subDir}";
            }
            return Path.Combine(rootPath, subDir);
        }

        public void SetSoundDataPath(string rootPath)
        {
            var nextSoundEffectDataPath = CombineDataSubPath(rootPath, "SoundEffect");
            if (!string.Equals(soundEffectDataPath, nextSoundEffectDataPath, StringComparison.Ordinal))
            {
                pendingUiSounds.Clear();
                l2dSfxSessionVersion++;
                if (uiClickClip != null) DetachClipFromSources(uiClickClip);
                uiClickClip = null;
                RuntimeAssetRegistry.Shared.ClearScope(ScopeUi);

                StopAllFxAudioInternal(destroyChannels: false);
                fxClipCache.Clear();
                RuntimeAssetRegistry.Shared.ClearScope(ScopeFx);
            }

            bgmDataPath = CombineDataSubPath(rootPath, "Bgm");
            soundEffectDataPath = nextSoundEffectDataPath;
            voiceDataPath = CombineDataSubPath(rootPath, "Voice");
            ambienceDataPath = CombineDataSubPath(rootPath, "Ambience");
        }

        public void Initialize()
        {
            EnsureVoice();
            CancelBgmCommandFade(restoreFadeScale: true);
            CancelEndingBgmFade();
            CancelL2dBgmState();
            CancelL2dVoiceState();
            pendingUiSounds.Clear();
            ClearAllDynamicAudioLoads();
            l2dSfxSessionVersion++;
            StopAllFxAudioInternal(destroyChannels: true);
            fxClipCache.Clear();
            ResetAmbienceState();

            bgmDuckEnabled = false;
            bgmDuckFactor = 0.55f;
            bgmDuckReleaseSpan = 0.45f;
            bgmDuckCurrentScale = 1f;
            bgm?.SetDuckScale(1f);
            OfflineAudioMixer.SetBgmDucking(false, bgmDuckFactor, immediateReset: true);

            soundLoadTokens.Clear();
            bgmList.Clear();
            bgmRequestedNames.Clear();
            customBgmFiles.Clear();
            dataBgmFiles.Clear();
            bgmLoopPoints.Clear();
            bgmManualLoopOverrides.Clear();
            bgm?.ReleaseClips();
            bgm?.RestoreBaselineVolume();

            uiClickClip = null;
            soundEffectList.Clear();
            se?.ResetState();

            StopReplayVoice();
            LastPlayedVoiceClip = null;
            LastPlayedVoiceId = null;
            voiceList.Clear();
            voice?.ResetState();

            OfflineAudioMixer.ClearClipCache();
            preloadSessionVersion++;
            // Destroy native AudioClip assets only after every AudioSource has been stopped and cleared.
            ClearAllAudioAssetScopes();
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
            if (font != null) TextArea.ApplyFont(label, font);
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
            if (font != null) TextArea.ApplyFont(label, font);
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

        public static event Action OnMasterAudioChanged;

        private void OnMasterSliderChanged()
        {
            if (isRestoringUi || masterSlider == null) return;

            EnsureSharedAudioPrefsLoaded();
            masterVolume = Mathf.Clamp01(masterSlider.value / 10f);
            if (masterValueText != null) masterValueText.text = $"{masterVolume:F1} v";
            RefreshAllVolumes();
            OnMasterAudioChanged?.Invoke();

            PlayerPrefs.SetFloat(MasterVolumePrefKey, masterVolume);
            PlayerPrefs.Save();
        }

        private void ToggleMasterMute()
        {
            EnsureSharedAudioPrefsLoaded();
            masterMuted = !masterMuted;
            UpdateMuteButtonVisual(masterMuteButton, masterMuted);
            RefreshAllVolumes();
            OnMasterAudioChanged?.Invoke();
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

                if (bgm != null) bgm.ResetToDefaultVolume(0.3f);
                if (se != null) se.ResetToDefaultVolume(1f);
                if (voice != null) voice.ResetToDefaultVolume(1f);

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
            OnMasterAudioChanged?.Invoke();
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
            return !string.IsNullOrEmpty(id) && ambienceList.TryGetValue(id, out var clip) && clip != null;
        }

        public void InvalidateLoadedBgm(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            soundLoadTokens.Invalidate(ScopeBgm + ":" + id);
            if (bgmList.TryGetValue(id, out var clip))
            {
                bgmList.Remove(id);
                if (clip != null) DetachClipFromSources(clip);
            }
            bgmRequestedNames.Remove(id);
            bgmLoopPoints.Remove(id);
            bgmManualLoopOverrides.Remove(id);
            RuntimeAssetRegistry.Shared.ReleaseKey(ScopeBgm, id);
        }

        public void InvalidateLoadedSe(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            soundLoadTokens.Invalidate(ScopeSe + ":" + id);
            if (soundEffectList.TryGetValue(id, out var clip))
            {
                soundEffectList.Remove(id);
                if (clip != null) DetachClipFromSources(clip);
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(ScopeSe, id);
        }

        public void InvalidateLoadedVoice(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            soundLoadTokens.Invalidate(ScopeVoice + ":" + id);
            if (voiceList.TryGetValue(id, out var clip))
            {
                voiceList.Remove(id);
                if (clip != null) DetachClipFromSources(clip);
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(ScopeVoice, id);
        }

        public void InvalidateLoadedAmbience(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            CancelConflictingAmbiencePlayback(id);
            ambienceLoadTokens.Invalidate(id);
            if (ambienceList.TryGetValue(id, out var clip))
            {
                ambienceList.Remove(id);
                if (clip != null) DetachClipFromSources(clip);
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(ScopeAmb, id);
        }

        private readonly InFlightAssetLoads soundLoadTokens = new InFlightAssetLoads();
        private readonly InFlightAssetLoads ambienceLoadTokens = new InFlightAssetLoads();

        internal bool IsSoundLoading(string type, string id)
        {
            switch (type)
            {
                case "bgm": return soundLoadTokens.Contains(ScopeBgm + ":" + id);
                case "se": return soundLoadTokens.Contains(ScopeSe + ":" + id);
                case "voice": return soundLoadTokens.Contains(ScopeVoice + ":" + id);
                case "amb":
                case "ambience": return ambienceLoadTokens.Contains(id);
                default: return false;
            }
        }

        private int preloadSessionVersion;
        private readonly Dictionary<int, int> activePreloadsBySession = new Dictionary<int, int>();
        public bool HasPendingPreloads =>
            activePreloadsBySession.TryGetValue(preloadSessionVersion, out var count) && count > 0;

        private IEnumerator TrackPreloadSession(int session, InFlightAssetLoads loads, string key, long token, IEnumerator routine)
        {
            activePreloadsBySession.TryGetValue(session, out var count);
            activePreloadsBySession[session] = count + 1;
            try
            {
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally
            {
                loads.Finish(key, token);
                if (activePreloadsBySession.TryGetValue(session, out var current))
                {
                    if (current <= 1) activePreloadsBySession.Remove(session);
                    else activePreloadsBySession[session] = current - 1;
                }
            }
        }

        public void LoadBgm(string nameId, string bgmName)
        {
            var key = ScopeBgm + ":" + nameId;
            var token = soundLoadTokens.Begin(key);
            StartCoroutine(TrackPreloadSession(preloadSessionVersion, soundLoadTokens, key, token,
                LoadBgmRoutine(nameId, bgmName, token)));
        }

        private IEnumerator LoadBgmRoutine(string nameId, string bgmName, long token)
        {
            var key = (nameId, RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeBgm));
            pendingBgmLoads.TryGetValue(key, out var count);
            pendingBgmLoads[key] = count + 1;
            try
            {
                yield return LoadSound(nameId, bgmName, "Bgm", token);
            }
            finally
            {
                if (pendingBgmLoads[key] == 1) pendingBgmLoads.Remove(key);
                else pendingBgmLoads[key]--;
            }
        }

        internal bool IsBgmCommandWaitingForLoad(string command)
        {
            if (!command.StartsWith("bgm ", StringComparison.OrdinalIgnoreCase)) return false;
            var tokens = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return tokens.Length >= 3 && (tokens[1] == "set" || tokens[1] == "crossfade") &&
                   pendingBgmLoads.ContainsKey((tokens[2], RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeBgm)));
        }

        public void LoadSoundEffect(string nameId, string soundEffectName)
        {
            var key = ScopeSe + ":" + nameId;
            var token = soundLoadTokens.Begin(key);
            StartCoroutine(TrackPreloadSession(preloadSessionVersion, soundLoadTokens, key, token,
                LoadSound(nameId, soundEffectName, "SoundEffect", token)));
        }

        public void LoadVoice(string nameId, string voiceName)
        {
            var key = ScopeVoice + ":" + nameId;
            var token = soundLoadTokens.Begin(key);
            StartCoroutine(TrackPreloadSession(preloadSessionVersion, soundLoadTokens, key, token,
                LoadSound(nameId, voiceName, "Voice", token)));
        }

        public void LoadAmbience(string nameId, string fileName)
        {
            if (string.IsNullOrEmpty(nameId) || string.IsNullOrEmpty(fileName)) return;
            CancelConflictingAmbiencePlayback(nameId);
            var token = ambienceLoadTokens.Begin(nameId);
            StartCoroutine(TrackPreloadSession(preloadSessionVersion, ambienceLoadTokens, nameId, token,
                LoadAmbienceClipCoroutine(nameId, fileName, ambienceSessionVersion, token, null)));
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

        private static bool IsValidOfficialRelativeKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\\') >= 0 || path.IndexOf('\0') >= 0 ||
                path.StartsWith("/", StringComparison.Ordinal) || path.EndsWith("/", StringComparison.Ordinal) ||
                path.Contains("://", StringComparison.Ordinal) || path.IndexOf(':') >= 0)
            {
                return false;
            }
            foreach (var seg in path.Split('/'))
            {
                if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..") return false;
            }
            return true;
        }

        private static Dictionary<int, OfficialBgmEntry> LoadOfficialBgmTable(string text)
        {
            var table = JsonUtility.FromJson<OfficialBgmTableData>(text);
            if (table == null || table.version != 1 || table.entries == null || table.entries.Length == 0)
                throw new InvalidDataException("Expected a nonempty BGM table with version 1.");

            var rows = new Dictionary<int, OfficialBgmEntry>(table.entries.Length);
            foreach (var row in table.entries)
            {
                if (row == null || row.Id <= 0 || !IsValidOfficialRelativeKey(row.Path) ||
                    !float.IsFinite(row.Volume) ||
                    !float.IsFinite(row.LoopStartTime) || row.LoopStartTime < 0f ||
                    !float.IsFinite(row.LoopEndTime) || row.LoopEndTime < 0f ||
                    !float.IsFinite(row.LoopTranstionTime) || row.LoopTranstionTime < 0f ||
                    !float.IsFinite(row.LoopOffsetTime) || row.LoopOffsetTime < 0f)
                    throw new InvalidDataException($"Invalid BGM row (ID {row?.Id}).");
                rows.Add(row.Id, row);
            }
            return rows;
        }

        internal static bool TryGetOfficialBgm(int id, out OfficialBgmEntry entry)
        {
            return OfficialBgmById.Value.TryGetValue(id, out entry);
        }

        internal static IReadOnlyDictionary<int, OfficialBgmEntry> OfficialBgmRows => OfficialBgmById.Value;

        private static bool TryGetOfficialBgmForKey(string key, out OfficialBgmEntry entry)
        {
            entry = null;
            return key.StartsWith(OfficialBgmKeyPrefix, StringComparison.Ordinal) &&
                   int.TryParse(key.Substring(OfficialBgmKeyPrefix.Length), NumberStyles.None,
                       CultureInfo.InvariantCulture, out var id) &&
                   TryGetOfficialBgm(id, out entry);
        }

        private static bool TryResolveBgmLoopById(OfficialBgmEntry entry, AudioClip clip, out BgmLoopRange range)
        {
            range = default;
            if (clip == null) return false;

            var endSec = Mathf.Min(entry.LoopEndTime, clip.length);
            if (entry.LoopStartTime > 0f && entry.LoopEndTime <= 0f &&
                clip.length - entry.LoopStartTime >= 1f)
                endSec = clip.length;
            if (entry.LoopEndTime > clip.length + 0.5f)
            {
                Debug.LogWarning(FormattableString.Invariant(
                    $"[BGM] Official ID {entry.Id} loop end {entry.LoopEndTime:0.###}s exceeds the clip length {clip.length:0.###}s."));
            }
            if (entry.LoopStartTime < 0f || endSec - entry.LoopStartTime < 0.1f) return false;

            range = new BgmLoopRange(entry.LoopStartTime, endSec, entry.LoopTranstionTime, entry.LoopOffsetTime);
            return true;
        }

        private static Dictionary<string, OfficialBgmLoopEntry> LoadOfficialBgmLoops(string text)
        {
            var table = JsonUtility.FromJson<OfficialBgmLoopTableData>(text);
            if (table?.entries == null || table.entries.Length == 0)
                throw new InvalidDataException("No BGM loop rows.");

            var rows = new Dictionary<string, OfficialBgmLoopEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in table.entries)
            {
                var stem = Path.GetFileNameWithoutExtension(entry?.stem?.Trim());
                if (string.IsNullOrEmpty(stem) || !float.IsFinite(entry.loopStart) || !float.IsFinite(entry.loopEnd) ||
                    !float.IsFinite(entry.loopTransition) || !float.IsFinite(entry.loopOffset))
                    throw new InvalidDataException("Invalid BGM loop row.");

                rows[stem] = entry;
                var alias = stem.StartsWith("bgm_", StringComparison.OrdinalIgnoreCase) && stem.Length > 4
                    ? stem.Substring(4) : "bgm_" + stem;
                if (!rows.ContainsKey(alias)) rows[alias] = entry;
            }
            return rows;
        }

        private static bool TryLookupOfficialBgmLoop(string fileNameOrId, out OfficialBgmLoopEntry entry)
        {
            var officialBgmLoopTable = OfficialBgmLoops.Value;
            entry = null;
            if (string.IsNullOrWhiteSpace(fileNameOrId) || officialBgmLoopTable.Count == 0)
            {
                return false;
            }

            var stem = Path.GetFileNameWithoutExtension(fileNameOrId.Trim());
            if (string.IsNullOrEmpty(stem)) return false;

            if (officialBgmLoopTable.TryGetValue(stem, out entry)) return true;

            if (stem.StartsWith("bgm_", StringComparison.OrdinalIgnoreCase) && stem.Length > 4)
            {
                return officialBgmLoopTable.TryGetValue(stem.Substring(4), out entry);
            }

            return officialBgmLoopTable.TryGetValue("bgm_" + stem, out entry);
        }

        private static bool TryResolveOfficialBgmLoopRange(string fileNameOrId, AudioClip clip, out BgmLoopRange range)
        {
            range = default;
            if (clip == null || !TryLookupOfficialBgmLoop(fileNameOrId, out var entry) || entry == null)
            {
                return false;
            }

            // loopEnd <= loopStart means "full track loop" (no interval) in the official table.
            if (entry.loopStart < 0f || entry.loopEnd <= entry.loopStart + 0.05f)
            {
                return false;
            }

            // Defensive validation: reject corrupted/overwritten entries instead of hard-chopping audio.
            if (entry.loopEnd - entry.loopStart < 1.0f)
            {
                return false;
            }

            if (entry.loopEnd > clip.length + 0.5f)
            {
                return false;
            }

            var clampedStart = Mathf.Clamp(entry.loopStart, 0f, Mathf.Max(0f, clip.length - 1.5f));
            var clampedEnd = Mathf.Min(entry.loopEnd, clip.length);
            if (clampedEnd - clampedStart < 1.0f)
            {
                return false;
            }

            range = new BgmLoopRange(
                clampedStart,
                clampedEnd,
                Mathf.Clamp(entry.loopTransition, 0f, 3f),
                Mathf.Clamp(entry.loopOffset, -2f, 2f));
            return true;
        }

        private void RegisterBgmLoop(string id, string requested, string resolved, AudioClip clip)
        {
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(requested))
            {
                bgmRequestedNames[id] = requested;
            }
            if (!AssetPaths.IsExtra(resolved))
            {
                dataBgmFiles[clip] = (id, resolved);
                ApplyOfficialBgmLoopIfApplicable(id, requested, clip);
                return;
            }

            // Keep the resolved file (including its extension) even for aliases and implicit loads.
            customBgmFiles[clip] = (id, AssetPaths.Relative(resolved, "Bgm"));
            if (!bgmManualLoopOverrides.Contains(id)) bgmLoopPoints.Remove(id);
        }

        private CustomBgmLoop GetCustomLoop(AudioClip clip)
        {
            if (dataBgmFiles.TryGetValue(clip, out var data))
            {
                if (bgmManualLoopOverrides.Contains(data.Id)) return default;
                // A file alias follows the filename table's ID, never another variant of the clip.
                var id = TryGetOfficialBgmForKey(data.Id, out var row) ? row.Id :
                    TryLookupOfficialBgmLoop(data.Path, out var fileRow) ? fileRow.id : 0;
                return customMetadata.Find(SafePathResolver.ExtraDirectory(bgmDataPath), data.Path, clip, data: true, id: id);
            }
            if (!customBgmFiles.TryGetValue(clip, out var file) || bgmManualLoopOverrides.Contains(file.Id))
                return default;
            // Incremental preview may reuse the AudioClip after only the metadata changed.
            return customMetadata.Find(SafePathResolver.ExtraDirectory(bgmDataPath), file.Path, clip);
        }

        private void ApplyOfficialBgmLoopIfApplicable(string nameId, string fileName, AudioClip clip)
        {
            if (string.IsNullOrEmpty(nameId) || clip == null) return;
            if (bgmManualLoopOverrides.Contains(nameId)) return;

            // Official IDs use only their own row, including rows that specify a full-track loop.
            var hasLoop = TryGetOfficialBgmForKey(nameId, out var entry)
                ? TryResolveBgmLoopById(entry, clip, out var range)
                : TryResolveOfficialBgmLoopRange(fileName, clip, out range) ||
                  (!string.Equals(nameId, fileName, StringComparison.OrdinalIgnoreCase) &&
                   TryResolveOfficialBgmLoopRange(nameId, clip, out range));
            if (hasLoop)
            {
                bgmLoopPoints[nameId] = range;
            }
            else
            {
                bgmLoopPoints.Remove(nameId);
            }
        }

        private void DetachClipFromSources(AudioClip clip)
        {
            if (clip == null) return;

            bgm?.DetachClipIfMatches(clip);
            customBgmFiles.Remove(clip);
            dataBgmFiles.Remove(clip);
            se?.DetachClipIfMatches(clip);
            voice?.DetachClipIfMatches(clip);

            if (logVoiceReplaySource != null && ReferenceEquals(logVoiceReplaySource.clip, clip))
            {
                StopReplayVoice();
            }

            if (ReferenceEquals(LastPlayedVoiceClip, clip))
            {
                LastPlayedVoiceClip = null;
            }

            if (ReferenceEquals(savedL2dBgmClip, clip))
            {
                savedL2dBgmClip = null;
                savedL2dBgmWasPlaying = false;
            }

            if (ambiencePrimarySource != null && ReferenceEquals(ambiencePrimarySource.clip, clip))
            {
                ambiencePrimarySource.Stop();
                ambiencePrimarySource.clip = null;
            }

            if (ambienceSecondarySource != null && ReferenceEquals(ambienceSecondarySource.clip, clip))
            {
                ambienceSecondarySource.Stop();
                ambienceSecondarySource.clip = null;
            }

            foreach (var channel in fxAudioChannels.Values)
            {
                if (channel?.source != null && ReferenceEquals(channel.source.clip, clip))
                {
                    channel.source.Stop();
                    channel.source.loop = false;
                    channel.source.clip = null;
                }
            }
        }

        // Exhaust all supported extensions in Extra before considering any Data candidate.
        private bool TryResolveAudio(string request, string kind, out string resolvedName, out string uri,
            out string error, params string[] roots)
        {
            resolvedName = uri = null;
            error = "Invalid audio path or unavailable media root.";
            var effect = kind == "SoundEffect";
            var exact = SelectAudioType(request) != AudioType.UNKNOWN;
            var extensions = exact ? new[] { "" }
                : effect ? new[] { "", ".wav", ".ogg", ".mp3" }
                : kind == "Ambience" ? new[] { "", ".ogg", ".wav", ".mp3" }
                : new[] { ".ogg", ".wav", ".mp3", "" };
            var hadValidLocation = false;
            foreach (var location in SafePathResolver.MediaLocations(request, roots))
            {
                if (SafePathResolver.IsHttpRoot(location.root))
                {
                    resolvedName = exact ? location.name : location.name + (effect ? ".wav" : ".ogg");
                    return SafePathResolver.TryResolveUnderRoot(location.root, resolvedName, out uri, out _, out error);
                }
                foreach (var extension in extensions)
                {
                    var candidate = location.name + extension;
                    if (!SafePathResolver.TryResolveUnderRoot(location.root, candidate, out var candidateUri,
                        out var local, out error)) return false;
                    hadValidLocation = true;
                    if (!File.Exists(local)) continue;
                    resolvedName = kind == "Bgm" && location.root == SafePathResolver.ExtraDirectory(bgmDataPath)
                        ? AssetPaths.CatalogKey(AssetFolder.Bgm, Path.GetRelativePath(location.root, local).Replace('\\', '/'), true)
                        : candidate;
                    uri = candidateUri;
                    return true;
                }
            }
            error = hadValidLocation ? null : "Invalid audio path or unavailable media root.";
            return false;
        }

        private IEnumerator LoadSound(string nameId, string soundName, string soundType, long token)
        {
            string basePath;
            string scope;
            Dictionary<string, AudioClip> targetDict;

            switch (soundType)
            {
                case "Bgm":
                    basePath = bgmDataPath;
                    scope = ScopeBgm;
                    targetDict = bgmList;
                    break;
                case "SoundEffect":
                    basePath = soundEffectDataPath;
                    scope = ScopeSe;
                    targetDict = soundEffectList;
                    break;
                case "Voice":
                    basePath = voiceDataPath;
                    scope = ScopeVoice;
                    targetDict = voiceList;
                    break;
                default:
                    yield break;
            }

            if (!TryResolveAudio(soundName, soundType, out var resolvedName, out var requestUri, out var pathError, basePath))
            {
                if (!string.IsNullOrEmpty(pathError))
                {
                    debugConsole?.PrintLog($"<color=red>Rejected {soundType} path: {soundName} ({pathError})</color>");
                }
                else
                {
                    debugConsole?.PrintLog($"<color=yellow>{soundType} file not found: {soundName}</color>");
                }
                yield break;
            }

            var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(scope);
            var exportLoadToken = VideoExportController.HasFrameClock ? BeginDynamicAudioLoad() : null;
            try
            {
                using (var www = UnityWebRequestMultimedia.GetAudioClip(requestUri, SelectAudioType(resolvedName)))
                {
                    yield return www.SendWebRequest();
                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        if (RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(scope, scopeVersion))
                        {
                            debugConsole?.PrintLog($"<color=red>Failed to load {soundType}: {soundName} ({www.error})</color>");
                        }
                        yield break;
                    }

                    var clip = DownloadHandlerAudioClip.GetContent(www);
                    if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(scope, scopeVersion) ||
                        !soundLoadTokens.IsCurrent(scope + ":" + nameId, token))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(clip);
                        yield break;
                    }

                    if (clip == null)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to decode {soundType}: {soundName}</color>");
                        yield break;
                    }

                    if (targetDict.TryGetValue(nameId, out var existingClip) &&
                        existingClip != null &&
                        !ReferenceEquals(existingClip, clip))
                    {
                        DetachClipFromSources(existingClip);
                    }

                    RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(scope, nameId, clip);
                    targetDict[nameId] = clip;

                    if (soundType == "Bgm")
                    {
                        RegisterBgmLoop(nameId, soundName, resolvedName, clip);
                    }
                }

                debugConsole?.PrintLog($"Load {soundType}: <color=lime>{soundName}</color>");
            }
            finally
            {
                EndDynamicAudioLoad(exportLoadToken);
            }
        }

        #endregion

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        }

        public void SoundCommand(string soundCommand)
        {
            var l = soundCommand.StartsWith("se ", StringComparison.OrdinalIgnoreCase)
                ? CommandTokenizer.SplitValues(soundCommand)
                : soundCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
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
                    CancelL2dBgmState(handoff: bgm.CurrentClip != bgmClip);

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

                    RequestScenarioBgm(l[2], bgmClip);
                    break;

                case "play":
                    if (pendingScenarioBgm != null) break;
                    if (bgm.IsPlaying)
                    {
                        if (bgmCommandFadeCoroutine != null)
                        {
                            CancelBgmCommandFade(restoreFadeScale: true);
                        }
                        CancelEndingBgmFade();
                        CancelL2dBgmState();
                        if (bgm.IsVolumeFading || bgm.IsMutedByFade)
                        {
                            bgm.RestoreBaselineVolume();
                        }
                        break;
                    }
                    CancelBgmCommandFade(restoreFadeScale: !bgm.IsFadingIn);
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    if (bgm.IsMutedByFade)
                    {
                        bgm.RestoreBaselineVolume();
                    }
                    bgm.Play();
                    break;

                case "stop":
                    CancelEndingBgmFade();
                    CancelL2dBgmState(handoff: true);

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
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    if (pendingScenarioBgm != null)
                    {
                        pendingBgmLoopCommands.Add(l);
                        break;
                    }
                    // A paused fade-in keeps its gain and resumes on the same curve.
                    CancelBgmCommandFade(restoreFadeScale: !bgm.IsFadingIn);
                    bgm.Pause();
                    break;

                case "v":
                case "vol":
                    if (l.Length >= 3 && TryParseFloat(l[2], out var bgmVol))
                    {
                        var fadeScale = bgm.FadeScale;
                        if (pendingScenarioBgm == null) CancelBgmCommandFade(restoreFadeScale: true);
                        CancelEndingBgmFade();
                        CancelL2dBgmState();
                        bgm.SetVolume(bgmVol);
                        if (pendingScenarioBgm != null) bgm.SetFadeScale(fadeScale);
                    }
                    break;

                case "loop":
                    // A rejected interval must not cancel a Memory transition or enter the switch queue.
                    if (!IsValidBgmLoopCommand(l)) break;
                    // Restoring one key must not cancel an unrelated lobby switch or its saved music.
                    if (!IsNamedLoopPolicy(l)) CancelL2dBgmState();
                    if (pendingScenarioBgm != null)
                    {
                        // The key survives a cancelled switch. Keep the playback operation in
                        // order with queued once/range commands without touching the fading source.
                        if (IsNamedLoopPolicy(l)) ApplyNamedLoopPolicy(l[2], l[3] == "full", applyToPlayer: false);
                        pendingBgmLoopCommands.Add(l);
                    }
                    else HandleBgmLoopCommand(l);
                    break;

                case "fade":
                    if (l.Length >= 4 && TryParseFloat(l[2], out var targetVol) && TryParseFloat(l[3], out var duration))
                    {
                        CancelEndingBgmFade();
                        CancelL2dBgmState(handoff: true);
                        if (pendingScenarioBgm != null)
                        {
                            pendingBgmLoopCommands.Add(l);
                            break;
                        }
                        CancelBgmCommandFade(restoreFadeScale: false);
                        bgm.Fade(targetVol, duration);
                        debugConsole?.PrintLog($"Fade Bgm: <color=lime>{targetVol:F2}</color> ({duration:F2}s)");
                    }
                    break;

                case "once":
                    CancelL2dBgmState();
                    if (pendingScenarioBgm != null) pendingBgmLoopCommands.Add(l);
                    else bgm.Once();
                    break;

                case "crossfade":
                    if (l.Length < 3) break;
                    if (!bgmList.TryGetValue(l[2], out var cfClip))
                    {
                        debugConsole?.PrintLog($"<color=red>Bgm not found: {l[2]}</color>");
                        break;
                    }

                    CancelEndingBgmFade();
                    CancelL2dBgmState(handoff: bgm.CurrentClip != cfClip);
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
                    CancelEndingBgmFade();
                    CancelL2dBgmState(handoff: true);
                    if (pendingScenarioBgm != null)
                    {
                        pendingBgmLoopCommands.Add(l);
                        break;
                    }
                    if (bgm != null && bgm.IsPlaying)
                    {
                        StartBgmStopFade(Aris.Compiler.ScriptPreprocessorCore.BgmDownSeconds(l));
                    }
                    else
                    {
                        CancelBgmCommandFade(restoreFadeScale: true);
                        bgm?.Stop();
                    }
                    break;
            }
        }

        private void RequestScenarioBgm(string id, AudioClip clip, float fadeOut = ScenarioBgmFadeSeconds, float? fadeIn = null)
        {
            if (pendingScenarioBgm == clip) return;
            if (pendingScenarioBgm == null && bgm.IsPlaying && bgm.CurrentClip == clip)
            {
                if (bgmCommandFadeCoroutine != null)
                {
                    var currentScale = bgm.FadeScale;
                    CancelBgmCommandFade(restoreFadeScale: false);
                    if (fadeIn.HasValue && fadeIn.Value > 0f && currentScale < 0.999f)
                        bgm.StartFadeIn(fadeIn.Value, fromCurrentScale: true);
                    else
                        bgm.SetFadeScale(1f);
                }
                var wasMutedByFade = bgm.IsMutedByFade;
                if (bgm.IsVolumeFading || wasMutedByFade)
                {
                    bgm.RestoreBaselineVolume();
                    if (wasMutedByFade && fadeIn.HasValue && fadeIn.Value > 0f)
                    {
                        bgm.SetFadeScale(0f);
                        bgm.StartFadeIn(fadeIn.Value);
                    }
                }
                return;
            }

            var hasOldTrack = bgm.IsPlaying;
            CancelBgmCommandFade(restoreFadeScale: false);
            if (hasOldTrack && bgm.ProductionGain > 0f && fadeOut > 0f)
            {
                pendingScenarioBgm = clip;
                bgmCommandFadeCoroutine = StartCoroutine(ChangeScenarioBgm(id, clip, fadeOut, fadeIn));
            }
            else
            {
                PlayScenarioBgm(id, clip, fadeIn);
            }
        }

        private IEnumerator ChangeScenarioBgm(string id, AudioClip clip, float duration, float? fadeIn)
        {
            // The same gain and stop/start events drive the live source and the offline mixer.
            bgm.StopFade();
            var initialGain = bgm.FadeScale;
            var elapsed = 0d;
            while (elapsed < duration)
            {
                yield return null;
                elapsed += VideoExportController.ScenarioRenderDelta;
                bgm.SetFadeScale(Mathf.Lerp(initialGain, 0f, (float)(elapsed / duration)));
            }

            bgm.Stop();
            pendingScenarioBgm = null;
            bgmCommandFadeCoroutine = null;
            PlayScenarioBgm(id, clip, fadeIn);
            var queuedCommands = pendingBgmLoopCommands.ToArray();
            pendingBgmLoopCommands.Clear();
            foreach (var command in queuedCommands)
            {
                if (command == null || command.Length < 2) continue;
                switch (command[1].ToLowerInvariant())
                {
                    case "once":
                        bgm.Once();
                        break;
                    case "loop":
                        HandleBgmLoopCommand(command);
                        break;
                    case "pause":
                        bgm.Pause();
                        break;
                    case "down":
                        if (bgm != null && bgm.IsPlaying) StartBgmStopFade(Aris.Compiler.ScriptPreprocessorCore.BgmDownSeconds(command));
                        break;
                    case "fade":
                        if (command.Length >= 4 &&
                            TryParseFloat(command[2], out var deferredVol) &&
                            TryParseFloat(command[3], out var deferredDur))
                        {
                            bgm.Fade(deferredVol, deferredDur);
                            debugConsole?.PrintLog($"Fade Bgm: <color=lime>{deferredVol:F2}</color> ({deferredDur:F2}s)");
                        }
                        break;
                }
            }
        }

        private void PlayScenarioBgm(string id, AudioClip clip, float? fadeIn, bool memory = false)
        {
            if (bgm.IsMutedByFade)
            {
                bgm.RestoreBaselineVolume();
            }
            var custom = GetCustomLoop(clip);
            var hasLoop = bgmLoopPoints.TryGetValue(id, out var loop) && !custom.Valid &&
                Bgm.IsValidLoopInterval(loop.startSec, loop.endSec, clip.length + 0.001f);
            // useStartFadeIn in the official player applies to playback without a manual loop.
            var official = TryGetOfficialBgmForKey(id, out var entry);
            var gain = official ? entry.Volume : 1f;
            var duration = gain <= 0f ? 0f : fadeIn ?? (hasLoop || custom.Valid ? 0f : ScenarioBgmFadeSeconds);
            bgm.SetBgm(clip, duration > 0f ? 0f : 1f, custom, gain);
            if (hasLoop) bgm.SetLoopInterval(loop.startSec, loop.endSec, loop.transitionSec, loop.offsetSec);
            if (duration > 0f) bgm.StartFadeIn(duration, advanceOnStart: memory);
            debugConsole?.PrintLog($"Set Bgm: <color=lime>{id}</color>");
            var track = official
                ? $"official ID {entry.Id} ({entry.Path})"
                : $"file/alias {id}";
            var interval = bgm.HasCustomLoop
                ? FormattableString.Invariant($"custom hard cut [{custom.Start / (double)clip.frequency:0.######}, {custom.End / (double)clip.frequency:0.######})s")
                : bgm.HasLoopInterval
                ? FormattableString.Invariant(
                    $"{bgm.LoopStartSec:0.###} -> {bgm.LoopEndSec:0.###}s, transition={bgm.LoopTransitionSec:0.###}s, offset={bgm.LoopOffsetSec:0.###}s")
                : "full track";
            Debug.Log($"[BGM] Playing {track}, loop={interval}");
        }

        public void ReplayScenarioBgm(string id)
        {
            if (!bgmList.TryGetValue(id, out var clip)) return;
            CancelBgmCommandFade(restoreFadeScale: true);
            CancelEndingBgmFade();
            CancelL2dBgmState();
            if (!bgm.IsPlaying || bgm.CurrentClip != clip) PlayScenarioBgm(id, clip, 0f);
            else if (bgm.IsVolumeFading || bgm.IsMutedByFade) bgm.RestoreBaselineVolume();
        }

        public void ResetBgmForReplay()
        {
            CancelBgmCommandFade(restoreFadeScale: false);
            CancelEndingBgmFade();
            CancelL2dBgmState();
            ResetAmbiencePlaybackForReplay();
            bgmDuckEnabled = false;
            bgmDuckFactor = 0.55f;
            bgmDuckReleaseSpan = 0.45f;
            bgmDuckCurrentScale = 1f;
            bgm?.SetDuckScale(1f);
            OfflineAudioMixer.SetBgmDucking(false, bgmDuckFactor, immediateReset: true);
            bgmManualLoopOverrides.Clear();
            bgmLoopPoints.Clear();
            foreach (var kv in bgmList)
            {
                if (kv.Value != null && !customBgmFiles.ContainsKey(kv.Value))
                {
                    bgmRequestedNames.TryGetValue(kv.Key, out var reqName);
                    ApplyOfficialBgmLoopIfApplicable(kv.Key, reqName, kv.Value);
                }
            }
            bgm?.ReleaseClips();
            bgm?.RestoreBaselineVolume();
            se?.ResetState();
            voice?.ResetState();
        }

        private void ResetAmbiencePlaybackForReplay()
        {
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

            CancelActiveAmbienceLoad();

            StopAmbienceImmediate();
            ambienceVolume = 1f;
            ambienceClipVolume = 1f;
            ambienceFadeScale = 1f;
            ambienceActiveSlot = 0;
        }

        public void SyncOfflineExportVolumes()
        {
            bgm?.ApplyEffectiveVolume();
            se?.SyncOfflineVolume();
            voice?.ApplyEffectiveVolume();
        }

        public void StopForScenarioVideo()
        {
            CancelBgmCommandFade(restoreFadeScale: false);
            CancelEndingBgmFade();
            CancelL2dBgmState();
            ResetAmbiencePlaybackForReplay();
            bgm?.Stop();
            se?.Stop();
            StopVoice();
            pendingUiSounds.Clear();
            l2dSfxSessionVersion++;
            StopAllFxAudio();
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
                bgmDuckReleaseSpan = Mathf.Max(0.01f, 1f - bgmDuckFactor);
                bgmDuckEnabled = true;
                OfflineAudioMixer.SetBgmDucking(true, bgmDuckFactor);
                debugConsole?.PrintLog($"BGM Ducking: <color=lime>ON</color> (factor={bgmDuckFactor:F2})");
            }
            else if (mode == "off" || mode == "false")
            {
                bgmDuckReleaseSpan = Mathf.Max(0.01f, Mathf.Max(1f - bgmDuckFactor, 1f - bgmDuckCurrentScale));
                bgmDuckEnabled = false;
                OfflineAudioMixer.SetBgmDucking(false, bgmDuckFactor);
                debugConsole?.PrintLog("BGM Ducking: <color=lime>OFF</color>");
            }
            else if (TryParseFloat(l[2], out var directFactor))
            {
                var clamped = Mathf.Clamp(directFactor, 0.05f, 1f);
                var nextEnabled = clamped < 0.999f;
                if (nextEnabled)
                {
                    bgmDuckFactor = clamped;
                    bgmDuckReleaseSpan = Mathf.Max(0.01f, 1f - bgmDuckFactor);
                }
                else
                {
                    bgmDuckReleaseSpan = Mathf.Max(0.01f, Mathf.Max(1f - bgmDuckFactor, 1f - bgmDuckCurrentScale));
                    bgmDuckFactor = clamped;
                }
                bgmDuckEnabled = nextEnabled;
                OfflineAudioMixer.SetBgmDucking(bgmDuckEnabled, bgmDuckFactor);
                debugConsole?.PrintLog($"BGM Ducking: <color=lime>{(bgmDuckEnabled ? "ON" : "OFF")}</color> (factor={bgmDuckFactor:F2})");
            }
        }

        private void StartBgmSetFade(string bgmId, AudioClip bgmClip, float duration)
        {
            if (bgm == null || bgmClip == null) return;
            RequestScenarioBgm(bgmId, bgmClip, duration, duration);
        }

        private void StartBgmStopFade(float duration)
        {
            bgm?.StopFade();
            CancelBgmCommandFade(restoreFadeScale: false);
            if (duration <= 0f || bgm.ProductionGain == 0f)
            {
                bgm.Stop();
                return;
            }
            bgmCommandFadeVersion++;
            bgmCommandFadeCoroutine = StartCoroutine(
                BgmStopFadeCoroutine(bgm.FadeScale, duration, bgmCommandFadeVersion));
        }

        private void CancelBgmCommandFade(bool restoreFadeScale)
        {
            bgmCommandFadeVersion++;
            pendingScenarioBgm = null;
            pendingBgmLoopCommands.Clear();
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
                elapsed += VideoExportController.ScenarioRenderDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                bgm.SetFadeScale(Mathf.Lerp(startScale, 0f, t));
                yield return null;
            }

            if (version != bgmCommandFadeVersion) yield break;

            bgm?.Stop();
            bgmCommandFadeCoroutine = null;
        }

        private static bool IsNamedLoopPolicy(string[] command) =>
            command.Length == 4 &&
            (command[3] == "full" || command[3].Equals("default", StringComparison.OrdinalIgnoreCase));

        private bool IsValidBgmLoopCommand(string[] command)
        {
            if (command.Length == 2 || IsNamedLoopPolicy(command)) return true;
            if (command.Length <= 4 &&
                (command[command.Length - 1].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                 command[command.Length - 1].Equals("off", StringComparison.OrdinalIgnoreCase))) return true;

            var named = command.Length >= 5;
            var first = named ? 3 : 2;
            if (command.Length <= first + 1 || !TryParseFloat(command[first], out var start) ||
                !TryParseFloat(command[first + 1], out var end)) return false;
            var limit = float.PositiveInfinity;
            if (named)
            {
                if (bgmList.TryGetValue(command[2], out var clip) && clip != null) limit = clip.length;
            }
            else
            {
                var clip = pendingScenarioBgm ?? bgm.CurrentClip;
                if (clip != null) limit = clip.length + 0.001f;
            }
            if (Bgm.IsValidLoopInterval(start, end, limit)) return true;
            debugConsole?.PrintLog($"<color=yellow>Invalid Bgm Loop Interval: {start} - {end}</color>");
            return false;
        }

        private void ApplyNamedLoopPolicy(string id, bool full, bool applyToPlayer = true)
        {
            if (full) bgmManualLoopOverrides.Add(id);
            else bgmManualLoopOverrides.Remove(id);
            bgmLoopPoints.Remove(id);
            if (!bgmList.TryGetValue(id, out var clip) || clip == null) return;
            if (!full && dataBgmFiles.TryGetValue(clip, out var data))
            {
                bgmRequestedNames.TryGetValue(id, out var requested);
                ApplyOfficialBgmLoopIfApplicable(id, requested ?? data.Path, clip);
            }

            // A lobby may be holding a snapshot of the very override being removed.
            if (savedL2dBgmClip == clip) savedL2dBgmLoop = null;
            if (pendingL2dRestore.Clip == clip) pendingL2dRestore.Loop = null;
            if (!applyToPlayer || bgm.CurrentClip != clip) return;
            var personal = full ? default : GetCustomLoop(clip);
            if (personal.Valid && bgm.RestorePersonalLoop(personal)) return;
            bgm.ClearLoopInterval();
            bgm.Loop();
            if (bgmLoopPoints.TryGetValue(id, out var range))
                bgm.SetLoopInterval(range.startSec, range.endSec, range.transitionSec, range.offsetSec);
        }

        private void HandleBgmLoopCommand(string[] l)
        {
            if (IsNamedLoopPolicy(l))
            {
                ApplyNamedLoopPolicy(l[2], l[3] == "full");
                return;
            }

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
                    if (l[3].Equals("reset", StringComparison.OrdinalIgnoreCase) &&
                        bgmList.TryGetValue(l[2], out var clip) &&
                        (TryGetOfficialBgmForKey(l[2], out _) || dataBgmFiles.ContainsKey(clip)))
                    {
                        bgmManualLoopOverrides.Remove(l[2]);
                        bgmRequestedNames.TryGetValue(l[2], out var requested);
                        ApplyOfficialBgmLoopIfApplicable(l[2], requested, clip);
                        // The script explicitly selects the table until the next replay.
                        bgmManualLoopOverrides.Add(l[2]);
                        if (bgm.CurrentClip == clip)
                        {
                            if (bgmLoopPoints.TryGetValue(l[2], out var range))
                                bgm.SetLoopInterval(range.startSec, range.endSec, range.transitionSec, range.offsetSec);
                            else
                                bgm.ClearLoopInterval();
                        }
                        return;
                    }

                    bgmManualLoopOverrides.Add(l[2]);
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

                bgmManualLoopOverrides.Add(targetId);
                bgmLoopPoints[targetId] = new BgmLoopRange(startSec, endSec);
                if (bgm.CurrentClip != null && bgmList.TryGetValue(targetId, out var activeClip) && bgm.CurrentClip == activeClip)
                {
                    bgm.SetLoopInterval(startSec, endSec);
                }

                debugConsole?.PrintLog($"Set Bgm Loop ({targetId}): <color=lime>{startSec:F2}s - {endSec:F2}s</color>");
            }
        }

        internal SoundEffect.Replay BeginSeReplay() => se == null ? null : new SoundEffect.Replay(se, soundEffectList);

        private void HandleSeCommand(string[] l)
        {
            switch (l[1])
            {
                case "mode":
                    if (l.Length == 4) se.SetMode(l[2], l[3].Equals("loop", StringComparison.OrdinalIgnoreCase));
                    break;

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

                    var playLoop = l.Length >= 4 ? l[3].Equals("loop", StringComparison.OrdinalIgnoreCase) : se.DefaultLoop(l[2]);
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
                    else if ((l.Length == 4 || l.Length == 5) && TryParseFloat(l[3], out var channelVol))
                    {
                        var seconds = 0f;
                        if (l.Length == 4 || TryParseFloat(l[4], out seconds))
                            se.SetChannelVolume(l[2], channelVol, seconds);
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
                        StopReplayVoice();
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
                    StopReplayVoice();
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
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                bgm.SetFadeScale(Mathf.Lerp(startScale, 0f, t));
                yield return null;
            }

            if (version != endingBgmFadeVersion) yield break;

            bgm?.Stop();
            endingBgmFadeCoroutine = null;
        }

        #region L2D BGM Linkage

        private void RestoreInterruptedL2dGain()
        {
            if (l2dFadeOwner != null && bgm != null && bgm.CurrentClip == l2dFadeOwner)
                bgm.SetFadeScale(l2dRestoreScale);
            l2dFadeOwner = null;
        }

        private void InterruptL2dBgm(bool handoff = false)
        {
            l2dBgmRequestVersion++;
            CancelActiveL2dBgmLoad();
            if (l2dBgmCoroutine != null) StopCoroutine(l2dBgmCoroutine);
            l2dBgmCoroutine = null;
            exitingL2dBgm = false;
            pendingL2dRestore = default;
            // A replacement fade takes over at the current gain. Keep the rollback
            // target until the replacement is ready, in case loading fails.
            if (!handoff) RestoreInterruptedL2dGain();
        }

        public void PlayL2dBgm(string bgmIdOrFile, float fadeDuration = ScenarioBgmFadeSeconds)
        {
            if (string.IsNullOrEmpty(bgmIdOrFile) || bgm == null) return;

            if (bgmCommandFadeCoroutine != null && l2dFadeOwner == null)
            {
                l2dFadeOwner = bgm.CurrentClip;
                l2dRestoreScale = 1f;
            }
            CancelBgmCommandFade(restoreFadeScale: false);
            CancelEndingBgmFade();

            var wasExiting = exitingL2dBgm;
            InterruptL2dBgm(handoff: true);
            if (!hasSavedL2dBgm)
            {
                // Explicit volume (including 0) is independent of a transient fade.
                savedL2dBgmWasPlaying = !wasExiting && bgm.IsPlaying && !bgm.IsMutedByFade;
                savedL2dBgmClip = savedL2dBgmWasPlaying ? bgm.CurrentClip : null;
                savedL2dTrackGain = bgm.TrackGain;
                if (savedL2dBgmWasPlaying && bgm.HasLoopInterval)
                {
                    savedL2dBgmLoop = IsOfficialBgmClip(savedL2dBgmClip)
                        ? new BgmLoopRange(bgm.LoopStartSec, bgm.LoopEndSec, bgm.LoopTransitionSec, bgm.LoopOffsetSec)
                        : new BgmLoopRange(bgm.LoopStartSec, bgm.LoopEndSec);
                }
                hasSavedL2dBgm = true;
            }

            l2dBgmCoroutine = StartCoroutine(PlayL2dBgmCoroutine(bgmIdOrFile, fadeDuration, l2dBgmRequestVersion));
        }

        public void KeepL2dBgm()
        {
            hasSavedL2dBgm = false;
            savedL2dBgmClip = null;
            savedL2dBgmWasPlaying = false;
            savedL2dBgmLoop = null;
        }

        public void ExitL2dBgm(bool restorePrevious = false, float fadeDuration = 0.6f)
        {
            var canExit = bgm != null && (hasSavedL2dBgm || (!restorePrevious && bgm.IsPlaying));
            CancelBgmCommandFade(restoreFadeScale: !canExit && bgm != null && !bgm.IsFadingIn);
            CancelEndingBgmFade();

            InterruptL2dBgm(handoff: canExit);
            if (!canExit) return;

            var savedClip = savedL2dBgmClip;
            var savedWasPlaying = savedL2dBgmWasPlaying;
            // A default command during the outgoing fade can still invalidate the saved interval.
            pendingL2dRestore = (savedClip, savedL2dBgmLoop);
            KeepL2dBgm();
            exitingL2dBgm = true;
            l2dBgmCoroutine = StartCoroutine(ExitL2dBgmCoroutine(
                savedClip, savedWasPlaying, restorePrevious, fadeDuration, l2dBgmRequestVersion,
                savedL2dTrackGain));
        }

        public void RestorePreL2dBgm(float fadeDuration = 0.6f)
        {
            ExitL2dBgm(restorePrevious: true, fadeDuration: fadeDuration);
        }

        private void CancelL2dBgmState(bool handoff = false)
        {
            InterruptL2dBgm(handoff);
            l2dFadeOwner = null;
            KeepL2dBgm();
        }

        private IEnumerator PlayL2dBgmCoroutine(string bgmIdOrFile, float fadeDuration, int version)
        {
            if (!TryGetCachedBgm(bgmIdOrFile, out var clip))
            {
                if (!TryResolveL2dBgmRequest(bgmIdOrFile, out var fileName, out var requestUri, out var pathError))
                {
                    debugConsole?.PrintLog($"<color=red>Rejected L2D BGM path: {bgmIdOrFile} ({pathError})</color>");
                    if (version == l2dBgmRequestVersion)
                    {
                        RestoreInterruptedL2dGain();
                        l2dBgmCoroutine = null;
                    }
                    yield break;
                }

                var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeBgm);
                var loadToken = BeginDynamicAudioLoad();
                activeL2dBgmLoadToken = loadToken;
                try
                {
                    using (var www = UnityWebRequestMultimedia.GetAudioClip(requestUri, SelectAudioType(fileName)))
                    {
                        activeL2dBgmRequest = www;
                        try
                        {
                            yield return www.SendWebRequest();
                        }
                        finally
                        {
                            if (ReferenceEquals(activeL2dBgmRequest, www)) activeL2dBgmRequest = null;
                        }
                        if (www.result != UnityWebRequest.Result.Success)
                        {
                            if (version == l2dBgmRequestVersion && RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeBgm, scopeVersion))
                            {
                                debugConsole?.PrintLog($"<color=red>Failed to load L2D BGM: {fileName} ({www.error})</color>");
                                RestoreInterruptedL2dGain();
                                l2dBgmCoroutine = null;
                            }
                            yield break;
                        }

                        clip = DownloadHandlerAudioClip.GetContent(www);
                        if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeBgm, scopeVersion) ||
                            version != l2dBgmRequestVersion)
                        {
                            RuntimeAssetRegistry.DestroyUnityObject(clip);
                            yield break;
                        }

                        if (clip == null)
                        {
                            debugConsole?.PrintLog($"<color=red>Failed to decode L2D BGM: {fileName}</color>");
                            RestoreInterruptedL2dGain();
                            l2dBgmCoroutine = null;
                            yield break;
                        }

                        if (bgmList.TryGetValue(bgmIdOrFile, out var existingClip) &&
                            existingClip != null &&
                            !ReferenceEquals(existingClip, clip))
                        {
                            DetachClipFromSources(existingClip);
                        }

                        RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeBgm, bgmIdOrFile, clip);
                        bgmList[bgmIdOrFile] = clip;
                        RegisterBgmLoop(bgmIdOrFile, fileName, fileName, clip);
                    }
                }
                finally
                {
                    if (ReferenceEquals(activeL2dBgmLoadToken, loadToken)) activeL2dBgmLoadToken = null;
                    EndDynamicAudioLoad(loadToken);
                }
            }

            if (version != l2dBgmRequestVersion) yield break;

            // Memory restarts even a matching clip. The registered key carries
            // its script override (including off), personal settings and table row.
            if (bgm.IsPlaying && bgm.ProductionGain > 0f && fadeDuration > 0f)
            {
                yield return FadeL2dScale(0f, fadeDuration, version);
                if (version != l2dBgmRequestVersion) yield break;
            }

            l2dFadeOwner = null;
            bgm.Stop();
            var key = dataBgmFiles.TryGetValue(clip, out var data) ? data.Id :
                customBgmFiles.TryGetValue(clip, out var extra) ? extra.Id : bgmIdOrFile;
            PlayScenarioBgm(key, clip, fadeIn: null, memory: true);

            debugConsole?.PrintLog($"L2D BGM: <color=lime>{bgmIdOrFile}</color>");
            l2dBgmCoroutine = null;
        }

        private IEnumerator ExitL2dBgmCoroutine(
            AudioClip savedClip,
            bool savedWasPlaying,
            bool restorePrevious,
            float fadeDuration,
            int version,
            float savedGain)
        {
            var shouldRestore = restorePrevious && savedWasPlaying && savedClip != null;
            var fadeOutDuration = shouldRestore ? fadeDuration * 0.5f : fadeDuration;

            if (bgm.IsPlaying)
            {
                yield return FadeL2dScale(0f, fadeOutDuration, version);
                if (version != l2dBgmRequestVersion) yield break;
            }

            l2dFadeOwner = null;
            var savedLoop = pendingL2dRestore.Loop;
            pendingL2dRestore = default;
            if (shouldRestore)
            {
                var custom = GetCustomLoop(savedClip);
                bgm.SetBgm(savedClip, 0f, savedLoop.HasValue ? default : custom, savedGain);
                if (savedLoop is BgmLoopRange range)
                {
                    bgm.SetLoopInterval(range.startSec, range.endSec, range.transitionSec, range.offsetSec);
                }
                else if (!custom.Valid && TryFindLoopRangeForClip(savedClip, out var presetLoop))
                {
                    bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec, presetLoop.transitionSec, presetLoop.offsetSec);
                }

                yield return FadeL2dScale(1f, fadeDuration * 0.5f, version);
                if (version != l2dBgmRequestVersion) yield break;
            }
            else
            {
                bgm.Stop();
            }

            if (version == l2dBgmRequestVersion)
            {
                l2dBgmCoroutine = null;
                exitingL2dBgm = false;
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

        private bool IsOfficialBgmClip(AudioClip clip)
        {
            foreach (var pair in bgmList)
            {
                if (pair.Value == clip && TryGetOfficialBgmForKey(pair.Key, out _)) return true;
            }
            return false;
        }

        private IEnumerator FadeL2dScale(float target, float duration, int version)
        {
            var start = bgm.FadeScale;
            if (l2dFadeOwner != bgm.CurrentClip)
                l2dRestoreScale = target == 1f || bgm.IsFadingIn ? 1f : start;
            l2dFadeOwner = bgm.CurrentClip;
            bgm.StopFade();
            double elapsed = 0;
            while (elapsed < duration)
            {
                yield return null;
                if (version != l2dBgmRequestVersion) yield break;
                elapsed += VideoExportController.ScenarioRenderDelta;
                bgm.SetFadeScale(Mathf.Lerp(start, target, (float)(elapsed / duration)));
            }
            if (duration <= 0f) bgm.SetFadeScale(target);
            l2dFadeOwner = null;
        }

        private bool TryGetCachedBgm(string bgmIdOrFile, out AudioClip clip)
        {
            if (bgmList.TryGetValue(bgmIdOrFile, out clip) && clip != null) return true;

            var stem = AssetPaths.IsExtra(bgmIdOrFile) ? null : Path.GetFileNameWithoutExtension(bgmIdOrFile);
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

        private bool TryResolveL2dBgmRequest(
            string bgmIdOrFile,
            out string resolvedFileName,
            out string requestUri,
            out string error)
        {
            return TryResolveAudio(bgmIdOrFile, "Bgm", out resolvedFileName, out requestUri, out error, bgmDataPath);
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
            StopReplayVoice();
            CancelL2dVoiceState();
            voice?.Stop();
        }

        /// <summary>
        /// Stops any currently playing one-shot dialogue or L2D voice (and cancels pending L2D voice queues),
        /// while preserving explicitly looped ambient voice tracks (`voice play <id> loop`).
        /// </summary>
        public void StopNonLoopingVoice()
        {
            StopReplayVoice();
            CancelL2dVoiceState();
            voice?.StopNonLoopingVoice();
        }

        public void StopL2dVoice()
        {
            StopVoice();
        }

        private AudioSource GetLogVoiceReplaySource(bool createIfMissing)
        {
            if (logVoiceReplaySource != null) return logVoiceReplaySource;

            var existing = transform.Find("LogVoiceReplaySource");
            if (existing != null)
            {
                logVoiceReplaySource = existing.GetComponent<AudioSource>();
            }

            if (logVoiceReplaySource == null && createIfMissing)
            {
                var go = existing != null ? existing.gameObject : new GameObject("LogVoiceReplaySource");
                go.transform.SetParent(transform, false);
                logVoiceReplaySource = go.GetComponent<AudioSource>() ?? go.AddComponent<AudioSource>();
                logVoiceReplaySource.playOnAwake = false;
                logVoiceReplaySource.loop = false;
                logVoiceReplaySource.spatialBlend = 0f;
            }

            return logVoiceReplaySource;
        }

        private void ApplyLogVoiceReplayVolume()
        {
            if (logVoiceReplaySource == null) return;
            logVoiceReplaySource.volume = ComputeEffectiveVoiceGain(voice != null ? voice.CurrentVolume : 1f);
        }

        private void RecordPlayedVoice(AudioClip clip, string voiceId)
        {
            if (clip == null) return;
            StopReplayVoice();
            LastPlayedVoiceClip = clip;
            LastPlayedVoiceId = voiceId;
            LastPlayedVoiceBeatToken++;
            OnVoicePlayed?.Invoke(clip, LastPlayedVoiceBeatToken);
        }

        /// <summary>
        /// Replays a cached voice clip through an isolated LogVoiceReplaySource for real-time audition (e.g. DialogueLog)
        /// without writing into OfflineAudioMixer or mutating the primary Voice AudioSource state.
        /// Calling again with the currently replaying clip stops it.
        /// </summary>
        public void ReplayVoiceClip(AudioClip clip)
        {
            if (clip == null) return;

            var source = GetLogVoiceReplaySource(createIfMissing: true);
            if (source == null) return;

            if (isReplayingVoiceClip && source.isPlaying && source.clip == clip)
            {
                source.Stop();
                source.clip = null;
                isReplayingVoiceClip = false;
                return;
            }

            CancelL2dVoiceState();
            EnsureVoice();
            voice?.StopNonLoopingVoice();

            source.Stop();
            source.clip = clip;
            source.loop = false;
            source.volume = ComputeEffectiveVoiceGain(voice != null ? voice.CurrentVolume : 1f);
            source.Play();
            isReplayingVoiceClip = true;
        }

        public void StopReplayVoice()
        {
            isReplayingVoiceClip = false;
            var source = GetLogVoiceReplaySource(createIfMissing: false);
            if (source != null)
            {
                if (source.isPlaying)
                {
                    source.Stop();
                }
                source.clip = null;
            }
        }

        private static readonly HashSet<object> globalActiveDynamicAudioLoads = new HashSet<object>();
        private readonly HashSet<object> activeDynamicAudioLoads = new HashSet<object>();
        private object activeL2dVoiceLoadToken;
        private UnityWebRequest activeL2dVoiceRequest;
        private object activeL2dBgmLoadToken;
        private UnityWebRequest activeL2dBgmRequest;
        private object activeAmbienceLoadToken;
        private UnityWebRequest activeAmbienceRequest;

        internal static object BeginGlobalDynamicAudioLoad()
        {
            var token = new object();
            globalActiveDynamicAudioLoads.Add(token);
            return token;
        }

        internal static void EndGlobalDynamicAudioLoad(object token)
        {
            if (token != null) globalActiveDynamicAudioLoads.Remove(token);
        }

        private object BeginDynamicAudioLoad()
        {
            var token = new object();
            activeDynamicAudioLoads.Add(token);
            return token;
        }

        private void EndDynamicAudioLoad(object token)
        {
            if (token != null) activeDynamicAudioLoads.Remove(token);
        }

        private static void AbortAndDisposeRequest(ref UnityWebRequest req)
        {
            var current = req;
            req = null;
            if (current == null) return;
            try { current.Abort(); } catch { }
            try { current.Dispose(); } catch { }
        }

        private void CancelActiveL2dBgmLoad()
        {
            if (activeL2dBgmLoadToken != null)
            {
                EndDynamicAudioLoad(activeL2dBgmLoadToken);
                activeL2dBgmLoadToken = null;
            }
            AbortAndDisposeRequest(ref activeL2dBgmRequest);
        }

        private void CancelConflictingAmbiencePlayback(string id)
        {
            if (string.Equals(activeAmbienceLoadId, id, StringComparison.OrdinalIgnoreCase))
                CancelActiveAmbienceLoad();
        }

        private void CancelActiveAmbienceLoad()
        {
            activeAmbienceLoadId = null;
            if (activeAmbienceLoadToken != null)
            {
                EndDynamicAudioLoad(activeAmbienceLoadToken);
                activeAmbienceLoadToken = null;
            }
            AbortAndDisposeRequest(ref activeAmbienceRequest);
            if (ambienceLoadCoroutine != null) StopCoroutine(ambienceLoadCoroutine);
            ambienceLoadCoroutine = null;
        }

        private void ClearAllDynamicAudioLoads()
        {
            CancelActiveL2dBgmLoad();
            CancelActiveAmbienceLoad();
            if (activeL2dVoiceLoadToken != null)
            {
                EndDynamicAudioLoad(activeL2dVoiceLoadToken);
                activeL2dVoiceLoadToken = null;
            }
            AbortAndDisposeRequest(ref activeL2dVoiceRequest);
            activeDynamicAudioLoads.Clear();
            globalActiveDynamicAudioLoads.Clear();
        }

        private void CancelL2dVoiceState()
        {
            l2dVoiceRequestVersion++;
            if (activeL2dVoiceLoadToken != null)
            {
                EndDynamicAudioLoad(activeL2dVoiceLoadToken);
                activeL2dVoiceLoadToken = null;
            }
            AbortAndDisposeRequest(ref activeL2dVoiceRequest);
            if (l2dVoiceCoroutine != null)
            {
                StopCoroutine(l2dVoiceCoroutine);
                l2dVoiceCoroutine = null;
            }
        }

        public bool HasPendingExportAudioLoads =>
            activeDynamicAudioLoads.Count > 0 || globalActiveDynamicAudioLoads.Count > 0;

        public IEnumerator PreloadExportUiAudioRoutine()
        {
            if (string.IsNullOrEmpty(soundEffectDataPath)) yield break;

            if (uiClickClip == null && TryResolveSfxRequest(UiClickSfxFileName, out _, out var clickUri, out _))
            {
                var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeUi);
                using (var www = UnityWebRequestMultimedia.GetAudioClip(clickUri, AudioType.WAV))
                {
                    yield return www.SendWebRequest();
                    if (www.result == UnityWebRequest.Result.Success &&
                        RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeUi, scopeVersion))
                    {
                        var loaded = DownloadHandlerAudioClip.GetContent(www);
                        if (loaded != null)
                        {
                            uiClickClip = loaded;
                            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeUi, UiClickSfxFileName, uiClickClip);
                        }
                    }
                }
            }

            const string stampFile = "UI_Stamp_ST_01.wav";
            if (!TryGetCachedSoundEffect(stampFile, out _) &&
                TryResolveSfxRequest(stampFile, out var resolvedStamp, out var stampUri, out _))
            {
                var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeSe);
                using (var www = UnityWebRequestMultimedia.GetAudioClip(stampUri, SelectAudioType(resolvedStamp)))
                {
                    yield return www.SendWebRequest();
                    if (www.result == UnityWebRequest.Result.Success &&
                        RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeSe, scopeVersion))
                    {
                        var clip = DownloadHandlerAudioClip.GetContent(www);
                        if (clip != null)
                        {
                            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeSe, stampFile, clip);
                            soundEffectList[stampFile] = clip;
                        }
                    }
                }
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
                    if (!TryResolveL2dVoiceRequest(spec, out var resolvedName, out var requestUri, out var pathError))
                    {
                        debugConsole?.PrintLog($"<color=red>Rejected L2D Voice path: {spec} ({pathError})</color>");
                        continue;
                    }

                    var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeVoice);
                    var loadToken = BeginDynamicAudioLoad();
                    activeL2dVoiceLoadToken = loadToken;
                    try
                    {
                        using (var www = UnityWebRequestMultimedia.GetAudioClip(requestUri, SelectAudioType(resolvedName)))
                        {
                            activeL2dVoiceRequest = www;
                            try
                            {
                                yield return www.SendWebRequest();
                            }
                            finally
                            {
                                if (ReferenceEquals(activeL2dVoiceRequest, www)) activeL2dVoiceRequest = null;
                            }
                            if (www.result != UnityWebRequest.Result.Success)
                            {
                                if (version == l2dVoiceRequestVersion &&
                                    RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeVoice, scopeVersion))
                                {
                                    debugConsole?.PrintLog($"<color=red>Failed to load L2D Voice: {resolvedName} ({www.error})</color>");
                                }
                                if (version != l2dVoiceRequestVersion ||
                                    !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeVoice, scopeVersion))
                                {
                                    yield break;
                                }
                                continue;
                            }

                            clip = DownloadHandlerAudioClip.GetContent(www);
                            if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeVoice, scopeVersion) ||
                                version != l2dVoiceRequestVersion)
                            {
                                RuntimeAssetRegistry.DestroyUnityObject(clip);
                                yield break;
                            }

                            if (clip == null)
                            {
                                debugConsole?.PrintLog($"<color=red>Failed to decode L2D Voice: {resolvedName}</color>");
                                continue;
                            }

                            if (voiceList.TryGetValue(spec, out var existingClip) &&
                                existingClip != null &&
                                !ReferenceEquals(existingClip, clip))
                            {
                                DetachClipFromSources(existingClip);
                            }

                            RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeVoice, spec, clip);
                            voiceList[spec] = clip;
                        }
                    }
                    finally
                    {
                        if (ReferenceEquals(activeL2dVoiceLoadToken, loadToken)) activeL2dVoiceLoadToken = null;
                        EndDynamicAudioLoad(loadToken);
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
                        elapsed += VideoExportController.ScenarioScaledDelta;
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

            var stem = AssetPaths.IsExtra(voiceIdOrFile) ? null : Path.GetFileNameWithoutExtension(voiceIdOrFile);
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

        private bool TryResolveL2dVoiceRequest(
            string voiceIdOrFile,
            out string resolvedFileName,
            out string requestUri,
            out string error)
        {
            return TryResolveAudio(voiceIdOrFile, "Voice", out resolvedFileName, out requestUri, out error, voiceDataPath);
        }

        #endregion

        #region L2D SFX Linkage

        public void PlayUiClickSfx()
        {
            PlayUiSound(1f, 1f);
        }

        public void PlayUiExpandSfx()
        {
            PlayUiSound(UiExpandSfxVolumeScale, UiExpandSfxPitch);
        }

        // Script-defined SE ids can shadow a file name. Keep the UI clip independent.
        private void PlayUiSound(float volume, float pitch)
        {
            if (se == null) return;
            if (uiClickClip != null)
            {
                se.PlayOneShotWithParams(UiClickSfxFileName, uiClickClip, volume, pitch);
                return;
            }
            if (pendingUiSounds.Count > 0)
            {
                pendingUiSounds.Add((volume, pitch));
                return;
            }
            if (string.IsNullOrEmpty(soundEffectDataPath) ||
                !TryResolveSfxRequest(UiClickSfxFileName, out _, out var uri, out _)) return;
            pendingUiSounds.Add((volume, pitch));
            StartCoroutine(LoadUiSound(uri, l2dSfxSessionVersion));
        }

        private IEnumerator LoadUiSound(string uri, int sessionVersion)
        {
            var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeUi);
            var loadToken = BeginDynamicAudioLoad();
            try
            {
                using (var www = UnityWebRequestMultimedia.GetAudioClip(uri, AudioType.WAV))
                {
                    yield return www.SendWebRequest();
                    if (sessionVersion != l2dSfxSessionVersion) yield break;
                    var requests = pendingUiSounds.ToArray();
                    pendingUiSounds.Clear();
                    if (www.result != UnityWebRequest.Result.Success ||
                        !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeUi, scopeVersion)) yield break;
                    uiClickClip = DownloadHandlerAudioClip.GetContent(www);
                    if (uiClickClip == null) yield break;
                    RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeUi, UiClickSfxFileName, uiClickClip);
                    foreach (var request in requests)
                        se?.PlayOneShotWithParams(UiClickSfxFileName, uiClickClip, request.volume, request.pitch);
                }
            }
            finally
            {
                EndDynamicAudioLoad(loadToken);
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

            if (!TryResolveSfxRequest(clipName, out var resolvedName, out var requestUri, out var pathError))
            {
                if (!string.IsNullOrEmpty(pathError))
                {
                    debugConsole?.PrintLog($"<color=red>Rejected SFX path: {clipName} ({pathError})</color>");
                }
                else if (!silentOnMissing)
                {
                    debugConsole?.PrintLog($"<color=yellow>L2D SFX not found: {clipName}</color>");
                }
                yield break;
            }

            var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeSe);
            var loadToken = BeginDynamicAudioLoad();
            try
            {
                using (var www = UnityWebRequestMultimedia.GetAudioClip(requestUri, SelectAudioType(resolvedName)))
                {
                    yield return www.SendWebRequest();
                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        if (!silentOnMissing &&
                            sessionVersion == l2dSfxSessionVersion &&
                            RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeSe, scopeVersion))
                        {
                            debugConsole?.PrintLog($"<color=yellow>Failed to load L2D SFX: {resolvedName} ({www.error})</color>");
                        }
                        yield break;
                    }

                    var clip = DownloadHandlerAudioClip.GetContent(www);
                    if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeSe, scopeVersion) ||
                        sessionVersion != l2dSfxSessionVersion)
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(clip);
                        yield break;
                    }

                    if (clip == null)
                    {
                        if (!silentOnMissing)
                        {
                            debugConsole?.PrintLog($"<color=yellow>Failed to decode L2D SFX: {resolvedName}</color>");
                        }
                        yield break;
                    }

                    if (soundEffectList.TryGetValue(clipName, out var existingClip) &&
                        existingClip != null &&
                        !ReferenceEquals(existingClip, clip))
                    {
                        DetachClipFromSources(existingClip);
                    }

                    RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeSe, clipName, clip);
                    soundEffectList[clipName] = clip;
                    se?.PlayOneShotWithParams(clipName, clip, volume, pitch);
                }
            }
            finally
            {
                EndDynamicAudioLoad(loadToken);
            }
        }

        private bool TryGetCachedSoundEffect(string clipName, out AudioClip clip)
        {
            if (soundEffectList.TryGetValue(clipName, out clip) && clip != null) return true;

            var stem = AssetPaths.IsExtra(clipName) ? null : Path.GetFileNameWithoutExtension(clipName);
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

        private bool TryResolveSfxRequest(
            string clipName,
            out string resolvedFileName,
            out string requestUri,
            out string error)
        {
            return TryResolveAudio(clipName, "SoundEffect", out resolvedFileName, out requestUri, out error, soundEffectDataPath);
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

            var weather = key.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase);
            if (weather && activeFxRequestVersions.ContainsKey(key)) return;
            StopFxAudio(key);
            var requestVersion = ++fxAudioRequestCounter;
            activeFxRequestVersions[key] = requestVersion;

            if ((fxClipCache.TryGetValue(clipName, out var cachedClip) && cachedClip != null) ||
                (!weather && TryGetCachedSoundEffect(clipName, out cachedClip)) ||
                (!string.IsNullOrEmpty(fallbackClipName) && TryGetCachedFxClip(fallbackClipName, out cachedClip)))
            {
                PlayFxClipImmediate(key, cachedClip, loop, volume);
                return;
            }

            if (string.IsNullOrEmpty(soundEffectDataPath) ||
                !TryResolveFxAudio(clipName, fallbackClipName, out var resolvedName, out var uri))
            {
                activeFxRequestVersions.Remove(key);
                return;
            }

            // One download per URI. Each listener can be stopped or superseded independently.
            void Complete(AudioClip clip)
            {
                if (!activeFxRequestVersions.TryGetValue(key, out var current) || current != requestVersion) return;
                if (clip == null)
                {
                    activeFxRequestVersions.Remove(key);
                    return;
                }
                fxClipCache[clipName] = clip;
                PlayFxClipImmediate(key, clip, loop, volume);
            }

            if (pendingFxLoads.TryGetValue(uri, out var listeners))
            {
                listeners.Add(Complete);
                return;
            }
            pendingFxLoads[uri] = new List<Action<AudioClip>> { Complete };
            StartCoroutine(LoadFxAudioCoroutine(resolvedName, uri, fxAudioSessionVersion));
        }

        internal void StopBgFxAudio()
        {
            foreach (var key in new List<string>(activeFxRequestVersions.Keys))
            {
                if (!key.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase)) StopFxAudio(key);
            }
        }

        public void StopFxAudio(string fxKey)
        {
            if (string.IsNullOrEmpty(fxKey)) return;

            activeFxRequestVersions.Remove(fxKey);
            if (fxAudioChannels.TryGetValue(fxKey, out var channel) && channel?.source != null)
            {
                var previous = channel.source.clip;
                channel.source.Stop();
                channel.source.loop = false;
                channel.source.clip = null;
                if (previous != null && fxKey.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase))
                    UpdateWeatherOverlap(previous, false);
            }

            OfflineAudioMixer.StopFxAudio(fxKey);
        }

        public void StopAllFxAudio()
        {
            StopAllFxAudioInternal(destroyChannels: false);
        }

        private void StopAllFxAudioInternal(bool destroyChannels)
        {
            fxAudioSessionVersion++;
            activeFxRequestVersions.Clear();
            pendingFxLoads.Clear();

            foreach (var channel in fxAudioChannels.Values)
            {
                if (channel?.source == null) continue;
                channel.source.Stop();
                channel.source.loop = false;
                channel.source.clip = null;
                if (destroyChannels && channel.source.gameObject != null)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(channel.source.gameObject);
                }
            }

            if (destroyChannels)
            {
                fxAudioChannels.Clear();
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
            foreach (var channel in fxAudioChannels.Values)
            {
                if (channel?.source == null) continue;
                channel.source.volume = ComputeEffectiveFxGain(channel.MixVolume);
            }
        }

        // Keep both timelines so hiding either visual leaves the other at its current position.
        // A matching legacy loop already plays at full gain, so suppress the BG FX copy.
        private void UpdateWeatherOverlap(AudioClip clip, bool visible)
        {
            foreach (var pair in fxAudioChannels)
            {
                var channel = pair.Value;
                if (channel?.source == null || channel.source.clip != clip || !channel.source.loop ||
                    pair.Key.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                channel.coveredByWeather = visible;
                channel.source.volume = ComputeEffectiveFxGain(channel.MixVolume);
                OfflineAudioMixer.SetFxVolume(pair.Key, channel.MixVolume);
            }
        }

        private bool HasWeatherLoop(AudioClip clip)
        {
            foreach (var pair in fxAudioChannels)
                if (pair.Key.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase) &&
                    pair.Value?.source != null && pair.Value.source.clip == clip) return true;
            return false;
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

            var weather = fxKey.StartsWith(WeatherKeyPrefix, StringComparison.OrdinalIgnoreCase);
            if (weather) UpdateWeatherOverlap(clip, true);
            channel.coveredByWeather = loop && !weather && HasWeatherLoop(clip);
            channel.channelVolume = Mathf.Clamp01(volume);
            channel.source.Stop();
            channel.source.clip = clip;
            channel.source.loop = loop;
            channel.source.pitch = 1f;
            channel.source.volume = ComputeEffectiveFxGain(channel.MixVolume);
            channel.source.Play();

            OfflineAudioMixer.PlayFxAudio(fxKey, clip, loop, channel.MixVolume);
        }

        private bool TryResolveFxAudio(string clipName, string fallbackClipName,
            out string resolvedName, out string requestUri)
        {
            if (TryResolveSfxRequest(clipName, out resolvedName, out requestUri, out var error)) return true;
            if (string.IsNullOrEmpty(error) && !string.IsNullOrEmpty(fallbackClipName))
            {
                clipName = fallbackClipName;
                if (TryResolveSfxRequest(clipName, out resolvedName, out requestUri, out error)) return true;
            }
            if (!string.IsNullOrEmpty(error))
                debugConsole?.PrintLog($"<color=red>Rejected FX audio path: {clipName} ({error})</color>");
            return false;
        }

        private IEnumerator LoadFxAudioCoroutine(string resolvedName, string uri, int sessionVersion)
        {
            var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeFx);
            var loadToken = BeginDynamicAudioLoad();
            try
            {
                using (var www = UnityWebRequestMultimedia.GetAudioClip(uri, SelectAudioType(resolvedName)))
                {
                    yield return www.SendWebRequest();
                    if (sessionVersion != fxAudioSessionVersion || !pendingFxLoads.TryGetValue(uri, out var listeners))
                        yield break;
                    pendingFxLoads.Remove(uri);

                    AudioClip clip = null;
                    if (www.result == UnityWebRequest.Result.Success &&
                        RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeFx, scopeVersion))
                    {
                        var stem = Path.GetFileNameWithoutExtension(resolvedName);
                        if (!fxClipCache.TryGetValue(stem, out clip) || clip == null)
                        {
                            clip = DownloadHandlerAudioClip.GetContent(www);
                            if (clip != null)
                            {
                                RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeFx, stem, clip);
                                fxClipCache[stem] = clip;
                            }
                        }
                    }
                    foreach (var complete in listeners) complete(clip);
                }
            }
            finally
            {
                EndDynamicAudioLoad(loadToken);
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

            CancelActiveAmbienceLoad();

            ambienceIsFadingOut = false;
            ambiencePaused = false;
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

            ambienceLoadTokens.Clear();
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
                    if (l.Length == 2 && l[1].Equals("play", StringComparison.OrdinalIgnoreCase))
                    {
                        ResumeAmbience();
                        break;
                    }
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

                case "pause":
                    PauseAmbience();
                    break;

                case "resume":
                    ResumeAmbience();
                    break;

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
                case "fade":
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
            CancelActiveAmbienceLoad();

            if (!ambienceLoadTokens.Contains(idOrFile) && TryGetCachedAmbienceClip(idOrFile, out var clip))
            {
                StartAmbiencePlayback(idOrFile, clip, fadeSec, clipVol, version);
                return;
            }

            var session = ambienceSessionVersion;
            activeAmbienceLoadId = idOrFile;
            ambienceLoadCoroutine = StartCoroutine(LoadAmbienceClipCoroutine(
                idOrFile, idOrFile, session, 0,
                loadedClip =>
                {
                    if (version != ambienceRequestVersion || session != ambienceSessionVersion || loadedClip == null)
                    {
                        return;
                    }
                    StartAmbiencePlayback(idOrFile, loadedClip, fadeSec, clipVol, version);
                }, version));
        }

        public void StopAmbience(float fadeSec = 0.5f)
        {
            ambienceRequestVersion++;
            var version = ambienceRequestVersion;

            CancelActiveAmbienceLoad();

            if (ambienceFadeCoroutine != null)
            {
                StopCoroutine(ambienceFadeCoroutine);
                ambienceFadeCoroutine = null;
            }

            EnsureAmbienceSources();
            var active = AmbienceActiveSource;
            var activePlaying = OfflineAudioMixer.IsRecording
                ? OfflineAudioMixer.IsAmbiencePlaying
                : (active != null && active.isPlaying);
            if (fadeSec <= 0.001f || !activePlaying)
            {
                StopAmbienceImmediate();
                return;
            }

            ambienceFadeCoroutine = StartCoroutine(AmbienceStopFadeCoroutine(ambienceFadeScale, fadeSec, version));
        }

        public void PauseAmbience()
        {
            if (ambiencePaused) return;
            EnsureAmbienceSources();
            var active = AmbienceActiveSource;
            var fadeOut = AmbienceFadeOutSource;
            var hasActive = OfflineAudioMixer.IsRecording
                ? OfflineAudioMixer.IsAmbiencePlaying
                : (active != null && active.isPlaying);
            var hasFadeOut = OfflineAudioMixer.IsRecording
                ? (ambienceIsFadingOut && OfflineAudioMixer.IsAmbienceFadingOut)
                : (ambienceIsFadingOut && fadeOut != null && fadeOut.isPlaying);
            if (!hasActive && !hasFadeOut) return;

            ambiencePaused = true;
            if (active != null && active.isPlaying) active.Pause();
            if (fadeOut != null && fadeOut.isPlaying) fadeOut.Pause();
            OfflineAudioMixer.PauseAmbience();
            debugConsole?.PrintLog("Pause Ambience");
        }

        public void ResumeAmbience()
        {
            if (!ambiencePaused) return;
            EnsureAmbienceSources();
            ambiencePaused = false;

            var active = AmbienceActiveSource;
            if (active != null && active.clip != null)
            {
                active.UnPause();
            }

            if (ambienceIsFadingOut)
            {
                var fadeOut = AmbienceFadeOutSource;
                if (fadeOut != null && fadeOut.clip != null)
                {
                    fadeOut.UnPause();
                }
            }

            ApplyAmbienceVolumes();
            OfflineAudioMixer.ResumeAmbience();
            debugConsole?.PrintLog("Resume Ambience");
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
            var prevPlaying = OfflineAudioMixer.IsRecording
                ? OfflineAudioMixer.IsAmbiencePlaying
                : (prevSource != null && prevSource.isPlaying && prevSource.clip != null);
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

            ambiencePaused = false;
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
            ambiencePaused = false;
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
            if (!ambienceIsFadingOut || ambiencePaused) return;
            var fadeOut = AmbienceFadeOutSource;
            var fadeOutActive = OfflineAudioMixer.IsRecording
                ? OfflineAudioMixer.IsAmbienceFadingOut
                : (fadeOut != null && fadeOut.isPlaying);
            if (!fadeOutActive)
            {
                StopAmbienceFadeOutSlot();
                return;
            }

            ambienceFadeOutElapsed += VideoExportController.ScenarioScaledDelta;
            var t = ambienceFadeOutDuration > 0f ? Mathf.Clamp01(ambienceFadeOutElapsed / ambienceFadeOutDuration) : 1f;
            if (fadeOut != null)
            {
                fadeOut.volume = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceFadeOutStartScale * (1f - t));
            }
            if (t >= 1f)
            {
                StopAmbienceFadeOutSlot();
            }
        }

        private void ApplyAmbienceVolumes()
        {
            var active = ambiencePrimarySource != null || ambienceSecondarySource != null ? AmbienceActiveSource : null;
            var activeGain = ComputeEffectiveAmbienceGain(ambienceVolume * ambienceClipVolume * ambienceFadeScale);
            var hasActive = OfflineAudioMixer.IsRecording
                ? OfflineAudioMixer.IsAmbienceActiveOrPaused
                : (active != null && (active.isPlaying || (ambiencePaused && active.clip != null)));
            if (hasActive)
            {
                if (active != null) active.volume = activeGain;
                OfflineAudioMixer.SetAmbienceEffectiveGain(activeGain);
            }

            if (ambienceIsFadingOut)
            {
                var fadeOut = AmbienceFadeOutSource;
                var hasFadeOut = OfflineAudioMixer.IsRecording
                    ? OfflineAudioMixer.IsAmbienceFadingOut
                    : (fadeOut != null && (fadeOut.isPlaying || (ambiencePaused && fadeOut.clip != null)));
                if (hasFadeOut && fadeOut != null)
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
                if (ambiencePaused)
                {
                    yield return null;
                    continue;
                }
                elapsed += VideoExportController.ScenarioScaledDelta;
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
                if (ambiencePaused)
                {
                    yield return null;
                    continue;
                }
                elapsed += VideoExportController.ScenarioScaledDelta;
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
                if (ambiencePaused)
                {
                    yield return null;
                    continue;
                }
                elapsed += VideoExportController.ScenarioScaledDelta;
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
            var stem = AssetPaths.IsExtra(idOrFile) ? null : Path.GetFileNameWithoutExtension(idOrFile);
            if (!string.IsNullOrEmpty(stem) && ambienceList.TryGetValue(stem, out clip) && clip != null) return true;

            if (TryGetCachedSoundEffect(idOrFile, out clip)) return true;
            if (TryGetCachedBgm(idOrFile, out clip)) return true;

            clip = null;
            return false;
        }

        private bool TryResolveAmbienceRequest(
            string fileName,
            out string resolvedFileName,
            out string requestUri,
            out string error)
        {
            return TryResolveAudio(fileName, "Ambience", out resolvedFileName, out requestUri, out error, ambienceDataPath, soundEffectDataPath, bgmDataPath);
        }

        private IEnumerator LoadAmbienceClipCoroutine(string nameId, string fileName, int sessionVersion,
            long token, Action<AudioClip> onLoaded, int requestVersion = 0)
        {
            var isPlaybackLoad = onLoaded != null;
            var loadToken = isPlaybackLoad ? BeginDynamicAudioLoad() : null;
            if (isPlaybackLoad) activeAmbienceLoadToken = loadToken;
            try
            {
                // A declared alias is not a file path. Let its owner finish, keeping the
                // offline render clock blocked just as for a dynamic audio request.
                if (isPlaybackLoad && ambienceLoadTokens.Contains(nameId))
                {
                    ambienceList.TryGetValue(nameId, out var previous);
                    while (ambienceLoadTokens.Contains(nameId))
                    {
                        if (sessionVersion != ambienceSessionVersion || requestVersion != ambienceRequestVersion) yield break;
                        yield return null;
                    }
                    if (sessionVersion == ambienceSessionVersion && requestVersion == ambienceRequestVersion &&
                        ambienceList.TryGetValue(nameId, out var loaded) && !ReferenceEquals(previous, loaded))
                    {
                        onLoaded(loaded);
                    }
                    yield break;
                }

                if (!TryResolveAmbienceRequest(fileName, out var resolvedName, out var requestUri, out var pathError))
                {
                    debugConsole?.PrintLog($"<color=red>Rejected Ambience path: {fileName} ({pathError})</color>");
                    yield break;
                }

                var scopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(ScopeAmb);
                using (var www = UnityWebRequestMultimedia.GetAudioClip(requestUri, SelectAudioType(resolvedName)))
                {
                    if (isPlaybackLoad) activeAmbienceRequest = www;
                    try
                    {
                        yield return www.SendWebRequest();
                    }
                    finally
                    {
                        if (isPlaybackLoad && ReferenceEquals(activeAmbienceRequest, www)) activeAmbienceRequest = null;
                    }
                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        if (sessionVersion == ambienceSessionVersion &&
                            RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeAmb, scopeVersion))
                        {
                            debugConsole?.PrintLog($"<color=red>Failed to load Ambience: {resolvedName} ({www.error})</color>");
                            onLoaded?.Invoke(null);
                        }
                        yield break;
                    }

                    var clip = DownloadHandlerAudioClip.GetContent(www);
                    if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(ScopeAmb, scopeVersion) ||
                        sessionVersion != ambienceSessionVersion ||
                        (isPlaybackLoad
                            ? requestVersion != ambienceRequestVersion || ambienceLoadTokens.Contains(nameId)
                            : !ambienceLoadTokens.IsCurrent(nameId, token)))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(clip);
                        yield break;
                    }

                    if (clip == null)
                    {
                        debugConsole?.PrintLog($"<color=red>Failed to decode Ambience: {resolvedName}</color>");
                        onLoaded?.Invoke(null);
                        yield break;
                    }

                    if (ambienceList.TryGetValue(nameId, out var existingClip) &&
                        existingClip != null &&
                        !ReferenceEquals(existingClip, clip))
                    {
                        DetachClipFromSources(existingClip);
                    }

                    RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(ScopeAmb, nameId, clip);
                    ambienceList[nameId] = clip;
                    debugConsole?.PrintLog($"Load Ambience: <color=lime>{resolvedName}</color>");
                    onLoaded?.Invoke(clip);
                }
            }
            finally
            {
                if (isPlaybackLoad)
                {
                    if (ReferenceEquals(activeAmbienceLoadToken, loadToken))
                    {
                        activeAmbienceLoadToken = null;
                        activeAmbienceLoadId = null;
                        ambienceLoadCoroutine = null;
                    }
                    EndDynamicAudioLoad(loadToken);
                }
            }
        }

        #endregion
    }
}

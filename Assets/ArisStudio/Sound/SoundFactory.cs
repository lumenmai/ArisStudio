using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Sound
{
    public class SoundFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;

        public Bgm bgm;
        public SoundEffect se;
        public Voice voice;

        private string bgmDataPath, soundEffectDataPath, voiceDataPath;
        public string VoiceDataPath => voiceDataPath;
        public bool IsVoiceBusy => l2dVoiceCoroutine != null || (voice != null && voice.IsPlaying && !voice.IsLooping);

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
        readonly Dictionary<string, BgmLoopRange> bgmLoopPoints = new Dictionary<string, BgmLoopRange>();

        private bool hasSavedL2dBgm;
        private AudioClip savedL2dBgmClip;
        private bool savedL2dBgmWasPlaying;
        private float savedL2dBgmVolume = 1f;
        private bool hasL2dBgmBaselineVolume;
        private float l2dBgmBaselineVolume = 0.3f;
        private int l2dBgmRequestVersion;
        private Coroutine l2dBgmCoroutine;
        private int l2dVoiceRequestVersion;
        private Coroutine l2dVoiceCoroutine;
        private int l2dSfxSessionVersion;
        private Coroutine endingBgmFadeCoroutine;
        private int endingBgmFadeVersion;
        private AudioSource endingBgmSource;
        private float endingBgmRestoreVolume;
        private bool hasEndingBgmRestoreVolume;

        private const string UiClickSfxFileName = "UI_Button_Touch.wav";
        private string cachedUiClickSfxDataPath;
        private bool hasCheckedUiClickSfx;
        private bool hasLocalUiClickSfx;
        private SelectButton cachedSelectButton;

        private void Awake()
        {
            EnsureVoice();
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
            }

            bgmDataPath = Path.Combine(rootPath, "Bgm");
            soundEffectDataPath = nextSoundEffectDataPath;
            voiceDataPath = Path.Combine(rootPath, "Voice");
        }

        public void Initialize()
        {
            EnsureVoice();
            CancelEndingBgmFade();
            CancelL2dBgmState();
            CancelL2dVoiceState();
            l2dSfxSessionVersion++;

            bgmList.Clear();
            bgmLoopPoints.Clear();
            bgm.Stop();
            bgm.ClearLoopInterval();
            bgm.RefreshVolumeFromSlider();

            soundEffectList.Clear();
            se.ResetState();

            voiceList.Clear();
            voice.ResetState();
        }

        #region Load Sound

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
            using (var www = UnityWebRequestMultimedia.GetAudioClip(fullPath, SelectAudioType(soundName)))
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

            switch (l[0])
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
                    bgm.SetBgm(bgmClip);
                    if (bgmLoopPoints.TryGetValue(l[2], out var presetLoop))
                    {
                        bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
                    }
                    debugConsole?.PrintLog($"Set Bgm: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);
                    bgm.Play();
                    break;

                case "stop":
                    CancelEndingBgmFade();
                    CancelL2dBgmState(restoreBaselineVolumeIfFading: true);
                    bgm.Stop();
                    break;

                case "pause":
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    bgm.Pause();
                    break;

                case "v":
                case "vol":
                    if (l.Length >= 3 && TryParseFloat(l[2], out var bgmVol))
                    {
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

                case "down":
                    CancelEndingBgmFade();
                    CancelL2dBgmState();
                    bgm.Down();
                    break;
            }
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
                    debugConsole?.PrintLog($"Set Voice: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    if (l.Length == 2)
                    {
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
                    debugConsole?.PrintLog($"Play Voice: <color=lime>{l[2]}</color>");
                    break;

                case "stop":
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
            CancelEndingBgmFade();

            if (bgm == null) return;
            var bgmSource = bgm.GetComponent<AudioSource>();
            if (bgmSource == null || !bgmSource.isPlaying) return;

            var savedVolume = bgmSource.volume;
            if (duration <= 0f)
            {
                bgm.Stop();
                bgmSource.volume = savedVolume;
                return;
            }

            endingBgmSource = bgmSource;
            endingBgmRestoreVolume = savedVolume;
            hasEndingBgmRestoreVolume = true;
            endingBgmFadeVersion++;
            endingBgmFadeCoroutine = StartCoroutine(
                FadeOutAndStopBgmCoroutine(bgmSource, savedVolume, duration, endingBgmFadeVersion));
        }

        private void CancelEndingBgmFade()
        {
            endingBgmFadeVersion++;
            if (endingBgmFadeCoroutine != null)
            {
                StopCoroutine(endingBgmFadeCoroutine);
                endingBgmFadeCoroutine = null;
            }

            if (hasEndingBgmRestoreVolume && endingBgmSource != null)
            {
                endingBgmSource.volume = endingBgmRestoreVolume;
            }

            endingBgmSource = null;
            hasEndingBgmRestoreVolume = false;
        }

        private IEnumerator FadeOutAndStopBgmCoroutine(AudioSource bgmSource, float startVolume, float duration, int version)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                if (version != endingBgmFadeVersion || bgmSource == null) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                bgmSource.volume = Mathf.Lerp(startVolume, 0f, t);
                yield return null;
            }

            if (version != endingBgmFadeVersion) yield break;

            bgm?.Stop();
            if (bgmSource != null)
            {
                bgmSource.volume = startVolume;
            }

            endingBgmFadeCoroutine = null;
            endingBgmSource = null;
            hasEndingBgmRestoreVolume = false;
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

            l2dBgmCoroutine = StartCoroutine(PlayL2dBgmCoroutine(bgmIdOrFile, fadeDuration, l2dBgmRequestVersion));
        }

        public void ExitL2dBgm(bool restorePrevious = false, float fadeDuration = 0.6f)
        {
            var wasTransitioning = l2dBgmCoroutine != null;
            l2dBgmRequestVersion++;
            if (l2dBgmCoroutine != null)
            {
                StopCoroutine(l2dBgmCoroutine);
                l2dBgmCoroutine = null;
            }

            if (!hasSavedL2dBgm || bgm == null)
            {
                hasL2dBgmBaselineVolume = false;
                return;
            }

            var savedClip = savedL2dBgmClip;
            var savedWasPlaying = savedL2dBgmWasPlaying;
            var savedVolume = savedL2dBgmVolume;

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

            l2dBgmBaselineVolume = baselineVolume;
            hasL2dBgmBaselineVolume = true;

            l2dBgmCoroutine = StartCoroutine(ExitL2dBgmCoroutine(
                savedClip, savedWasPlaying, baselineVolume, restorePrevious, fadeDuration, l2dBgmRequestVersion));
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
            hasL2dBgmBaselineVolume = false;
        }

        private IEnumerator PlayL2dBgmCoroutine(string bgmIdOrFile, float fadeDuration, int version)
        {
            if (!TryGetCachedBgm(bgmIdOrFile, out var clip))
            {
                var fileName = ResolveL2dBgmFileName(bgmIdOrFile);
                var fullPath = BuildSoundPath(bgmDataPath, fileName);
                using (var www = UnityWebRequestMultimedia.GetAudioClip(fullPath, SelectAudioType(fileName)))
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
                if (Mathf.Abs(bgm.CurrentVolume - savedL2dBgmVolume) > 0.01f)
                {
                    yield return FadeBgmVolumeCoroutine(bgm.CurrentVolume, savedL2dBgmVolume, fadeDuration * 0.55f, version);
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
            bgm.SetBgm(clip);
            if (bgmLoopPoints.TryGetValue(bgmIdOrFile, out var presetLoop))
            {
                bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
            }
            bgm.SetVolume(0f);

            var targetVolume = Mathf.Clamp01(savedL2dBgmVolume);
            yield return FadeBgmVolumeCoroutine(0f, targetVolume, fadeDuration * 0.55f, version);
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
            int version)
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
            CancelL2dVoiceState();
            voice?.Stop();
        }

        public void StopL2dVoice()
        {
            StopVoice();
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
                cachedSelectButton.selectSound.Play();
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
    }
}

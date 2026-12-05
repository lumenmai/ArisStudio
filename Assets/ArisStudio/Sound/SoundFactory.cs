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
            bgmDataPath = Path.Combine(rootPath, "Bgm");
            soundEffectDataPath = Path.Combine(rootPath, "SoundEffect");
            voiceDataPath = Path.Combine(rootPath, "Voice");
        }

        public void Initialize()
        {
            EnsureVoice();

            bgmList.Clear();
            bgmLoopPoints.Clear();
            bgm.Stop();
            bgm.ClearLoopInterval();
            bgm.ChangeVolume();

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

                    bgm.SetBgm(bgmClip);
                    if (bgmLoopPoints.TryGetValue(l[2], out var presetLoop))
                    {
                        bgm.SetLoopInterval(presetLoop.startSec, presetLoop.endSec);
                    }
                    debugConsole?.PrintLog($"Set Bgm: <color=lime>{l[2]}</color>");
                    break;

                case "play":
                    bgm.Play();
                    break;

                case "stop":
                    bgm.Stop();
                    break;

                case "pause":
                    bgm.Pause();
                    break;

                case "v":
                case "vol":
                    if (l.Length >= 3 && TryParseFloat(l[2], out var bgmVol))
                    {
                        bgm.SetVolume(bgmVol);
                    }
                    break;

                case "loop":
                    HandleBgmLoopCommand(l);
                    break;

                case "fade":
                    if (l.Length >= 4 && TryParseFloat(l[2], out var targetVol) && TryParseFloat(l[3], out var duration))
                    {
                        bgm.Fade(targetVol, duration);
                        debugConsole?.PrintLog($"Fade Bgm: <color=lime>{targetVol:F2}</color> ({duration:F2}s)");
                    }
                    break;

                case "once":
                    bgm.Once();
                    break;

                case "down":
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

                    if (l.Length >= 4)
                    {
                        if (l[3].Equals("loop", StringComparison.OrdinalIgnoreCase)) voice.Loop();
                        else if (l[3].Equals("once", StringComparison.OrdinalIgnoreCase)) voice.Once();
                    }
                    voice.SetVoice(playClip);
                    debugConsole?.PrintLog($"Play Voice: <color=lime>{l[2]}</color>");
                    break;

                case "stop":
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
    }
}

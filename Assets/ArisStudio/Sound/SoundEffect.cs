using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.Sound
{
    public class SoundEffect : MonoBehaviour
    {
        private const int MaxChannels = 16;
        private const string SeVolumePrefKey = "ArisStudio.SeVolume";

        public Slider vSlider;
        public Text vText;

        private class SeChannel
        {
            public AudioSource source;
            public string activeId;
            public float channelVolume = 1f;
            public bool isPaused;
            public bool isUiSound;
            public int startOrder;
        }

        private readonly List<SeChannel> channels = new List<SeChannel>();
        private readonly Dictionary<string, float> idVolumes = new Dictionary<string, float>();
        private readonly Dictionary<string, bool> loopModes = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private SeChannel lastUsedChannel;
        private int nextStartOrder;
        private float globalVolume = 1f;
        private bool initialized;

        private bool down;
        private float downTime;
        private const float ChangeDownTime = 1;
        private float ov;
        private bool isRestoring;

        public float GlobalVolume => globalVolume;
        public event Action OnVolumesApplied;

        private void Awake()
        {
            EnsureInitialized();
        }

        private void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;

            var primary = GetComponent<AudioSource>();
            if (primary == null)
            {
                primary = gameObject.AddComponent<AudioSource>();
            }
            primary.playOnAwake = false;

            channels.Add(new SeChannel
            {
                source = primary,
                channelVolume = 1f
            });

            if (PlayerPrefs.HasKey(SeVolumePrefKey))
            {
                isRestoring = true;
                try
                {
                    globalVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(SeVolumePrefKey));
                    userBaselineVolume = globalVolume;
                    if (vSlider != null) vSlider.SetValueWithoutNotify(Mathf.Round(globalVolume * 10f));
                    if (vText != null) vText.text = $"{globalVolume:F1} v";
                    ApplyVolumes();
                }
                finally
                {
                    isRestoring = false;
                }
            }
            else if (vSlider != null)
            {
                globalVolume = Mathf.Clamp01(vSlider.value / 10f);
                userBaselineVolume = globalVolume;
                if (vText != null) vText.text = $"{globalVolume:F1} v";
                ApplyVolumes();
            }
            else
            {
                globalVolume = primary.volume;
                userBaselineVolume = globalVolume;
                ApplyVolumes();
            }
        }

        private float userBaselineVolume = 1f;

        private sealed class VolumeRamp
        {
            internal string Id;
            internal float From, To, Duration, Elapsed;
        }

        private readonly List<VolumeRamp> volumeRamps = new List<VolumeRamp>();

        internal void AdvanceChannelVolumes(float seconds)
        {
            for (int i = volumeRamps.Count - 1; i >= 0; i--)
            {
                var ramp = volumeRamps[i];
                ramp.Elapsed += seconds;
                var remaining = 1f - Mathf.Clamp01(ramp.Elapsed / ramp.Duration);
                ApplyChannelVolume(ramp.Id, ramp.To + (ramp.From - ramp.To) * remaining * remaining);
                if (remaining == 0f) volumeRamps.RemoveAt(i);
            }
        }

        private void Update()
        {
            AdvanceChannelVolumes(VideoExportController.ScenarioRenderDelta);
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (!ch.source.isPlaying && !ch.isPaused && ch.activeId != null)
                {
                    ch.activeId = null;
                }
            }

            AdvanceDown(Time.deltaTime);
        }

        private void AdvanceDown(float seconds)
        {
            if (!down) return;
            downTime += seconds;

            if (downTime >= ChangeDownTime || downTime / ChangeDownTime >= 0.95f)
            {
                downTime = 0;
                globalVolume = 0f;
                ApplyVolumes();
                down = false;
            }
            else
            {
                globalVolume = (1f - Mathf.Clamp01(downTime / ChangeDownTime)) * ov;
                ApplyVolumes();
            }
        }

        public void ResetState()
        {
            EnsureInitialized();
            Stop();
            for (var i = 0; i < channels.Count; i++)
            {
                if (channels[i]?.source != null)
                {
                    channels[i].source.clip = null;
                }
            }
            idVolumes.Clear();
            loopModes.Clear();
            volumeRamps.Clear();
            lastUsedChannel = null;
            down = false;
            globalVolume = userBaselineVolume;
            if (vSlider != null) vSlider.SetValueWithoutNotify(Mathf.Round(globalVolume * 10f));
            if (vText != null) vText.text = $"{globalVolume:F1} v";
            ApplyVolumes();
        }

        public void SyncOfflineVolume()
        {
            OfflineAudioMixer.SetSeGlobalVolume(globalVolume);
        }

        public void DetachClipIfMatches(AudioClip clip)
        {
            if (clip == null) return;
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch?.source != null && ReferenceEquals(ch.source.clip, clip))
                {
                    StopChannel(ch);
                    ch.source.clip = null;
                    if (lastUsedChannel == ch)
                    {
                        lastUsedChannel = null;
                    }
                }
            }
        }

        public void SetSoundEffect(AudioClip ac)
        {
            PlaySoundEffect(ac != null ? ac.name : string.Empty, ac, false);
        }

        public bool DefaultLoop(string id) => loopModes.TryGetValue(id, out var loop) && loop;

        public void SetMode(string id, bool loop)
        {
            loopModes[id] = loop;
            foreach (var ch in channels)
            {
                if (!ch.isUiSound && ch.activeId == id && (ch.source.isPlaying || ch.isPaused))
                    ch.source.loop = loop;
            }
            OfflineAudioMixer.SetSeMode(id, loop);
        }

        public void PlaySoundEffect(string id, AudioClip ac, bool loop = false)
        {
            if (ac == null) return;
            EnsureInitialized();
            down = false;
            // One mode change may have made several overlapping one-shots loop.
            foreach (var ch in channels)
                if (!ch.isUiSound && ch.activeId == id && ch.source.loop) StopChannel(ch);
            StartEffect(id, ac, loop, 0, false, false);
        }

        private void StartEffect(string id, AudioClip ac, bool loop, int sample, bool paused, bool restoring)
        {
            var target = AcquireChannel();
            target.activeId = id;
            target.isUiSound = false;
            target.channelVolume = GetIdVolume(id);
            target.source.clip = ac;
            target.source.loop = loop;
            target.source.pitch = 1f;
            target.source.volume = ComputeChannelSourceVolume(target.channelVolume);
            target.isPaused = paused;
            target.startOrder = ++nextStartOrder;
            if (sample > 0) target.source.timeSamples = sample;
            target.source.Play();
            if (paused) target.source.Pause();
            OfflineAudioMixer.PlaySeChannel(id, ac, loop, target.channelVolume, 1f,
                restoring: restoring, sample: sample, paused: paused);

            lastUsedChannel = target;
        }

        public void PlayOneShotWithParams(string id, AudioClip clip, float volume = 1f, float pitch = 1f)
        {
            if (clip == null) return;
            EnsureInitialized();
            down = false;

            var target = AcquireChannel();
            target.activeId = id;
            target.isUiSound = true;
            target.channelVolume = Mathf.Clamp01(volume);
            target.source.clip = clip;
            target.source.loop = false;
            target.source.pitch = Mathf.Clamp(pitch, 0.25f, 3f);
            target.source.volume = ComputeChannelSourceVolume(target.channelVolume);
            target.isPaused = false;
            target.startOrder = ++nextStartOrder;
            target.source.Play();
            OfflineAudioMixer.PlaySeChannel(id, clip, false, target.channelVolume, target.source.pitch, isUiSound: true);

            lastUsedChannel = target;
        }

        // During a seek, simulate source positions without playing past one-shots.
        // Only paused sources and live loops are materialized at the target.
        internal sealed class Replay
        {
            private sealed class Instance
            {
                public string Id;
                public AudioClip Clip;
                public double Position;
                public bool Loop;
                public bool Paused;
            }

            private readonly List<Instance> voices = new List<Instance>();
            private readonly SoundEffect owner;
            private readonly IReadOnlyDictionary<string, AudioClip> clips;
            private Instance last;

            public Replay(SoundEffect owner, IReadOnlyDictionary<string, AudioClip> clips)
            {
                this.owner = owner;
                this.clips = clips;
            }

            public void Apply(string[] tokens)
            {
                if (tokens.Length < 2) return;
                var verb = tokens[1];
                var id = tokens.Length > 2 ? tokens[2] : null;
                bool loop = tokens.Length > 3 && tokens[3].Equals("loop", StringComparison.OrdinalIgnoreCase);
                switch (verb)
                {
                    case "mode":
                        if (id == null || tokens.Length != 4) return;
                        owner.loopModes[id] = loop;
                        foreach (var v in voices) if (v.Id == id) v.Loop = loop;
                        return;
                    case "pause":
                        foreach (var v in voices) if (id == null || v.Id == id) v.Paused = true;
                        return;
                    case "down":
                        owner.Down();
                        return;
                    case "stop":
                        voices.RemoveAll(v => id == null || v.Id == id);
                        return;
                    case "once":
                        foreach (var v in voices) if (id == null ? v == last : v.Id == id) v.Loop = false;
                        return;
                    case "play" when id == null:
                        foreach (var v in voices) v.Paused = false;
                        return;
                    case "loop" when id == null:
                        if (last != null) last.Loop = true;
                        return;
                    case "set":
                    case "play":
                    case "loop":
                        if (id == null || !clips.TryGetValue(id, out var clip) || clip == null || clip.samples <= 0) return;
                        owner.down = false;
                        voices.RemoveAll(v => v.Id == id && v.Loop);
                        if (voices.Count >= MaxChannels)
                        {
                            int oldest = voices.FindIndex(v => !v.Loop);
                            voices.RemoveAt(Math.Max(0, oldest));
                        }
                        loop |= verb == "loop" || (verb == "play" && tokens.Length == 3 && owner.DefaultLoop(id));
                        last = new Instance { Id = id, Clip = clip, Loop = loop };
                        voices.Add(last);
                        return;
                }
            }

            public void Advance(float seconds)
            {
                owner.AdvanceDown(seconds);
                for (var i = voices.Count - 1; i >= 0; i--)
                {
                    var voice = voices[i];
                    if (voice.Paused) continue;
                    var frames = voice.Clip.samples;
                    voice.Position += Math.Round((double)seconds * voice.Clip.frequency);
                    if (voice.Position < frames) continue;
                    if (!voice.Loop) voices.RemoveAt(i);
                    else voice.Position = double.IsInfinity(voice.Position) ? 0 : voice.Position % frames;
                }
            }

            public void Restore()
            {
                foreach (var v in voices)
                {
                    if (!v.Loop && !v.Paused) continue;
                    owner.StartEffect(v.Id, v.Clip, v.Loop, (int)v.Position, v.Paused, true);
                }
                // Skipping a historical one-shot must not retarget a bare once/loop.
                if (last == null || !voices.Contains(last) || (!last.Loop && !last.Paused))
                    owner.lastUsedChannel = null;
            }
        }

        private SeChannel AcquireChannel()
        {
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (!ch.source.isPlaying && !ch.isPaused)
                {
                    return ch;
                }
            }

            if (channels.Count < MaxChannels)
            {
                var child = new GameObject($"SE_Channel_{channels.Count}");
                child.transform.SetParent(transform, false);
                var src = child.AddComponent<AudioSource>();
                src.playOnAwake = false;

                var created = new SeChannel
                {
                    source = src,
                    channelVolume = 1f
                };
                channels.Add(created);
                return created;
            }

            SeChannel evict = null;
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (!ch.source.loop && (evict == null || ch.startOrder < evict.startOrder))
                {
                    evict = ch;
                }
            }

            if (evict == null)
            {
                for (var i = 0; i < channels.Count; i++)
                {
                    var ch = channels[i];
                    if (evict == null || ch.startOrder < evict.startOrder)
                    {
                        evict = ch;
                    }
                }
            }

            evict.source.Stop();
            evict.isPaused = false;
            evict.activeId = null;
            return evict;
        }

        private float GetIdVolume(string id)
        {
            return !string.IsNullOrEmpty(id) && idVolumes.TryGetValue(id, out var vol) ? vol : 1f;
        }

        private float ComputeChannelSourceVolume(float channelVolume)
        {
            return SoundFactory.ComputeEffectiveSeGain(globalVolume * channelVolume);
        }

        public void ApplyVolumes()
        {
            OfflineAudioMixer.SetSeGlobalVolume(globalVolume);
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                ch.source.volume = ComputeChannelSourceVolume(ch.channelVolume);
            }
            OnVolumesApplied?.Invoke();
        }

        public void Play()
        {
            EnsureInitialized();
            var resumedAny = false;

            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch.isPaused && ch.source.clip != null)
                {
                    ch.isPaused = false;
                    ch.source.UnPause();
                    resumedAny = true;
                }
            }

            if (!resumedAny && lastUsedChannel != null && lastUsedChannel.source.clip != null && !lastUsedChannel.source.isPlaying)
            {
                lastUsedChannel.source.Play();
                OfflineAudioMixer.PlaySeChannel(lastUsedChannel.activeId, lastUsedChannel.source.clip,
                    lastUsedChannel.source.loop, lastUsedChannel.channelVolume, lastUsedChannel.source.pitch, lastUsedChannel.isUiSound);
            }
            OfflineAudioMixer.ResumeSe();
        }

        public void Pause()
        {
            EnsureInitialized();
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch.source.isPlaying)
                {
                    ch.source.Pause();
                    ch.isPaused = true;
                }
            }
            OfflineAudioMixer.PauseSe();
        }

        public void Pause(string id)
        {
            EnsureInitialized();
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch.activeId == id && ch.source.isPlaying)
                {
                    ch.source.Pause();
                    ch.isPaused = true;
                }
            }
            OfflineAudioMixer.PauseSe(id);
        }

        internal void StopScenarioSounds()
        {
            foreach (var channel in channels)
            {
                if (channel.isUiSound || channel.activeId == null) continue;
                StopChannel(channel);
                if (lastUsedChannel == channel) lastUsedChannel = null;
            }
            OfflineAudioMixer.StopSe(scenarioOnly: true);
        }

        public void Stop()
        {
            EnsureInitialized();
            down = false;
            for (var i = 0; i < channels.Count; i++)
            {
                StopChannel(channels[i]);
            }
            lastUsedChannel = null;
            OfflineAudioMixer.StopSe();
        }

        public void Stop(string id)
        {
            EnsureInitialized();
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch.activeId == id)
                {
                    StopChannel(ch);
                    if (lastUsedChannel == ch)
                    {
                        lastUsedChannel = null;
                    }
                }
            }
            OfflineAudioMixer.StopSe(id);
        }

        private static void StopChannel(SeChannel ch)
        {
            ch.source.Stop();
            ch.source.loop = false;
            ch.source.pitch = 1f;
            ch.activeId = null;
            ch.isPaused = false;
        }

        public void Loop()
        {
            EnsureInitialized();
            if (lastUsedChannel != null)
            {
                lastUsedChannel.source.loop = true;
                OfflineAudioMixer.SetSeLoopLast();
            }
        }

        public void Once()
        {
            EnsureInitialized();
            if (lastUsedChannel != null)
            {
                lastUsedChannel.source.loop = false;
                OfflineAudioMixer.SetSeOnce();
            }
        }

        public void Once(string id)
        {
            EnsureInitialized();
            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (ch.activeId == id)
                {
                    ch.source.loop = false;
                }
            }
            OfflineAudioMixer.SetSeOnce(id);
        }

        public void SetVolume(float v)
        {
            EnsureInitialized();
            down = false;
            globalVolume = Mathf.Clamp01(v);
            ApplyVolumes();
        }

        public void ResetToDefaultVolume(float defaultVolume)
        {
            EnsureInitialized();
            down = false;
            globalVolume = Mathf.Clamp01(defaultVolume);
            userBaselineVolume = globalVolume;
            if (vSlider != null) vSlider.SetValueWithoutNotify(Mathf.Round(globalVolume * 10f));
            if (vText != null) vText.text = $"{globalVolume:F1} v";
            ApplyVolumes();
        }

        public void SetChannelVolume(string id, float v, float seconds = 0f)
        {
            EnsureInitialized();
            if (!(seconds >= 0f) || float.IsInfinity(seconds) || !(v >= 0f && v <= 1f)) return;
            volumeRamps.RemoveAll(ramp => ramp.Id == id);
            var from = GetIdVolume(id);
            if (seconds == 0f || from == v) ApplyChannelVolume(id, v);
            else volumeRamps.Add(new VolumeRamp { Id = id, From = from, To = v, Duration = seconds });
        }

        private void ApplyChannelVolume(string id, float v)
        {
            var clamped = Mathf.Clamp01(v);
            idVolumes[id] = clamped;
            OfflineAudioMixer.SetSeChannelVolume(id, clamped);

            for (var i = 0; i < channels.Count; i++)
            {
                var ch = channels[i];
                if (!ch.isUiSound && ch.activeId == id)
                {
                    ch.channelVolume = clamped;
                    ch.source.volume = ComputeChannelSourceVolume(ch.channelVolume);
                }
            }
        }

        public void ChangeVolume()
        {
            ApplySliderVolume(saveToPrefs: !isRestoring);
        }

        private void ApplySliderVolume(bool saveToPrefs)
        {
            EnsureInitialized();
            down = false;
            if (vSlider != null)
            {
                globalVolume = Mathf.Clamp01(vSlider.value / 10f);
            }
            if (vText != null) vText.text = $"{globalVolume:F1} v";
            ApplyVolumes();

            if (saveToPrefs)
            {
                userBaselineVolume = globalVolume;
                PlayerPrefs.SetFloat(SeVolumePrefKey, globalVolume);
                PlayerPrefs.Save();
            }
        }

        public void Down()
        {
            EnsureInitialized();
            ov = globalVolume;
            downTime = 0f;
            down = true;
        }
    }
}

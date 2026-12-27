using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ArisStudio.Sound
{
    /// <summary>
    /// Deterministic virtual-time audio mixer for offline video export.
    /// Runs strictly on rendered video frame boundaries (independent of Unity FMOD wall-clock DSP),
    /// eliminating A/V drift regardless of whether rendering is faster or slower than real-time.
    /// </summary>
    public static class OfflineAudioMixer
    {
        private const int OutputChannels = 2;
        private const int MaxSeVoices = 32;
        private const float TailEndOfClipFadeSec = 0.6f;

        private sealed class CachedClip
        {
            public readonly float[] Samples;
            public readonly int Channels;
            public readonly int Frequency;
            public readonly int Frames;

            public CachedClip(float[] samples, int channels, int frequency)
            {
                Samples = samples;
                Channels = Math.Max(1, channels);
                Frequency = Math.Max(1, frequency);
                Frames = samples.Length / Channels;
            }
        }

        private sealed class SeVoice
        {
            public string Id;
            public CachedClip Clip;
            public double FramePos;
            public bool Loop;
            public bool Paused;
            public float ChannelVolume;
            public float Pitch;
            public float LastGain;
            public bool DirectEffectiveGain;
            public bool IsFx;
            public bool IsUiSound;
            public int StartOrder;
        }

        private static readonly Dictionary<int, CachedClip> ClipCache = new Dictionary<int, CachedClip>();
        private static readonly List<SeVoice> SeVoices = new List<SeVoice>();

        private static bool isRecording;
        private static int outputSampleRate = 48000;
        private static int targetFps = 60;
        private static long totalSamplesWritten;
        private static FileStream wavStream;
        private static BinaryWriter wavWriter;
        private static byte[] pcmScratch = Array.Empty<byte>();
        private static int nextSeOrder;

        // BGM state
        private static CachedClip bgmClip;
        private static double bgmFramePos;
        private static bool bgmPlaying;
        internal static bool IsBgmPlaying => bgmPlaying;
        private static CustomBgmLoop customLoop;
        private static bool bgmLoop = true;
        private static bool bgmHasLoopInterval;
        private static double bgmLoopStartFrame;
        private static double bgmLoopEndFrame;
        private static float bgmLoopTransitionSec = 0.2f;
        private static float bgmLoopOffsetSec;
        private static bool bgmLoopHasWrapped;

        // Outgoing loop "ring tail" voice: when the main BGM wraps back to the loop start, the
        // outgoing stream keeps playing here so its natural reverb / outro is never chopped.
        private static CachedClip loopTailClip;
        private static double loopTailFramePos;
        private static bool loopTailActive;
        private static long loopTailPlayedSamples;
        private static long loopTailFadeTotalSamples;
        private static float bgmTargetGain;
        private static float bgmLastGain;

        // Secondary fading-out BGM slot (official 0.5s old-BGM fadeout on BGM switch)
        private static CachedClip fadeOutBgmClip;
        private static double fadeOutBgmFramePos;
        private static bool fadeOutBgmLoop;
        private static CustomBgmLoop fadeOutCustomLoop;
        private static bool fadeOutBgmHasLoopInterval;
        private static double fadeOutBgmLoopStartFrame;
        private static double fadeOutBgmLoopEndFrame;
        private static float fadeOutBgmStartGain;
        private static long fadeOutBgmElapsedSamples;
        private static long fadeOutBgmTotalSamples;

        // BGM voice ducking state (0.20s attack, 0.35s release)
        private const double BgmDuckAttackSeconds = 0.20;
        private const double BgmDuckReleaseSeconds = 0.35;
        private static bool bgmDuckEnabled;
        private static float bgmDuckFactor = 0.55f;
        private static float bgmDuckReleaseSpan = 0.45f;
        private static float bgmDuckCurrentScale = 1f;

        // Independent Ambience dual-slot crossfade track (unaffected by SE stop)
        private static CachedClip ambClip;
        private static double ambFramePos;
        private static bool ambPlaying;
        private static bool ambPaused;
        private static float ambTargetGain;
        private static float ambLastGain;

        private static CachedClip fadeOutAmbClip;
        private static double fadeOutAmbFramePos;
        private static float fadeOutAmbStartGain;
        private static long fadeOutAmbElapsedSamples;
        private static long fadeOutAmbTotalSamples;

        // Voice state
        private static CachedClip voiceClip;
        private static double voiceFramePos;
        private static bool voicePlaying;
        private static bool voicePaused;
        private static bool voiceLoop;
        private static float voiceTargetGain;
        private static float voiceLastGain;

        // Scenario Video audio track (extracted via FFmpeg during offline export)
        private static CachedClip videoAudioClip;
        private static double videoAudioFramePos;
        private static bool videoAudioPlaying;
        private static bool videoAudioPaused;
        private static float videoAudioTargetGain;
        private static float videoAudioLastGain;

        // SE global volume (from SoundEffect)
        private static float seGlobalVolume = 1f;

        private static float SanitizeGain(float g) => float.IsFinite(g) ? Mathf.Clamp01(g) : 0f;
        private static float SanitizePitch(float p) => float.IsFinite(p) ? Mathf.Clamp(p, 0.25f, 3f) : 1f;

        public static bool IsRecording => isRecording;

        internal static bool IsAmbiencePlaying =>
            isRecording && ambPlaying && !ambPaused && ambClip != null;

        internal static bool IsAmbienceActiveOrPaused =>
            isRecording && ambPlaying && ambClip != null;

        internal static bool IsAmbienceFadingOut =>
            isRecording && fadeOutAmbClip != null && fadeOutAmbTotalSamples > 0;

        public static bool IsVoicePlaying =>
            isRecording && voicePlaying && !voicePaused && voiceClip != null &&
            (voiceLoop || voiceFramePos < voiceClip.Frames);

        public static bool IsNonLoopingVoicePlaying =>
            isRecording && voicePlaying && !voicePaused && !voiceLoop &&
            voiceClip != null && voiceFramePos < voiceClip.Frames;

        public static void ClearClipCache()
        {
            ClipCache.Clear();
        }

        public static bool Begin(string wavPath, int sampleRate, int fps)
        {
            Abort();

            try
            {
                var dir = Path.GetDirectoryName(wavPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                outputSampleRate = Math.Max(8000, sampleRate);
                targetFps = Math.Max(1, fps);
                totalSamplesWritten = 0;

                wavStream = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                wavWriter = new BinaryWriter(wavStream);
                WriteWavHeaderPlaceholder(wavWriter, outputSampleRate, OutputChannels);

                ResetPlaybackState();
                isRecording = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[OfflineAudioMixer] Failed to initialize WAV writer: {ex}");
                Abort();
                return false;
            }
        }

        public static void ResetPlaybackState()
        {
            bgmClip = null;
            bgmFramePos = 0;
            bgmPlaying = false;
            bgmLoop = true;
            customLoop = default;
            bgmHasLoopInterval = false;
            bgmLoopStartFrame = 0;
            bgmLoopEndFrame = 0;
            bgmLoopTransitionSec = 0.2f;
            bgmLoopOffsetSec = 0f;
            bgmLoopHasWrapped = false;
            bgmTargetGain = 0f;
            bgmLastGain = 0f;
            ResetLoopTail();

            fadeOutBgmClip = null;
            fadeOutBgmFramePos = 0;
            fadeOutBgmLoop = false;
            fadeOutBgmHasLoopInterval = false;
            fadeOutBgmLoopStartFrame = 0;
            fadeOutBgmLoopEndFrame = 0;
            fadeOutBgmStartGain = 0f;
            fadeOutBgmElapsedSamples = 0;
            fadeOutBgmTotalSamples = 0;

            bgmDuckEnabled = false;
            bgmDuckFactor = 0.55f;
            bgmDuckReleaseSpan = 0.45f;
            bgmDuckCurrentScale = 1f;

            ambClip = null;
            ambFramePos = 0.0;
            ambPlaying = false;
            ambPaused = false;
            ambTargetGain = 0f;
            ambLastGain = 0f;

            fadeOutAmbClip = null;
            fadeOutAmbFramePos = 0.0;
            fadeOutAmbStartGain = 0f;
            fadeOutAmbElapsedSamples = 0;
            fadeOutAmbTotalSamples = 0;

            voiceClip = null;
            voiceFramePos = 0;
            voicePlaying = false;
            voicePaused = false;
            voiceLoop = false;
            voiceTargetGain = 0f;
            voiceLastGain = 0f;

            videoAudioClip = null;
            videoAudioFramePos = 0.0;
            videoAudioPlaying = false;
            videoAudioPaused = false;
            videoAudioTargetGain = 0f;
            videoAudioLastGain = 0f;

            SeVoices.Clear();
            nextSeOrder = 0;
        }

        private static CachedClip GetOrDecodeClip(AudioClip clip)
        {
            if (clip == null) return null;
            var id = clip.GetInstanceID();
            if (ClipCache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            try
            {
                if (clip.loadState == AudioDataLoadState.Unloaded)
                {
                    clip.LoadAudioData();
                }

                var frames = clip.samples;
                var channels = Math.Max(1, clip.channels);
                var freq = Math.Max(1, clip.frequency);
                if (frames <= 0)
                {
                    return null;
                }

                var data = new float[frames * channels];
                if (!clip.GetData(data, 0))
                {
                    Debug.LogWarning($"[OfflineAudioMixer] AudioClip.GetData failed for '{clip.name}'.");
                    return null;
                }

                cached = new CachedClip(data, channels, freq);
                ClipCache[id] = cached;
                return cached;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OfflineAudioMixer] Failed to decode AudioClip '{clip.name}': {ex.Message}");
                return null;
            }
        }

        #region BGM Hooks

        public static void SetBgm(AudioClip clip, float startSec, bool loop, float effectiveGain, float oldFadeOutSec = 0f)
        {
            if (!isRecording) return;
            var nextClip = GetOrDecodeClip(clip);
            if (oldFadeOutSec > 0f && bgmPlaying && bgmClip != null && bgmClip != nextClip && bgmTargetGain > 0.0001f)
            {
                fadeOutBgmClip = bgmClip;
                fadeOutBgmFramePos = bgmFramePos;
                fadeOutBgmLoop = bgmLoop;
                fadeOutCustomLoop = customLoop;
                fadeOutBgmHasLoopInterval = bgmHasLoopInterval;
                fadeOutBgmLoopStartFrame = bgmLoopStartFrame;
                fadeOutBgmLoopEndFrame = bgmLoopEndFrame;
                fadeOutBgmStartGain = bgmTargetGain;
                fadeOutBgmElapsedSamples = 0;
                fadeOutBgmTotalSamples = Math.Max(1L, (long)Math.Round(oldFadeOutSec * outputSampleRate));
            }
            else if (oldFadeOutSec <= 0f)
            {
                fadeOutBgmClip = null;
            }

            bgmClip = nextClip;
            customLoop = default;
            bgmLoop = loop;
            bgmHasLoopInterval = false;
            bgmLoopStartFrame = 0;
            bgmLoopEndFrame = 0;
            bgmLoopHasWrapped = false;
            bgmFramePos = bgmClip != null
                ? Math.Max(0.0, Math.Min(startSec * bgmClip.Frequency, Math.Max(0, bgmClip.Frames - 1)))
                : 0.0;
            bgmTargetGain = SanitizeGain(effectiveGain);
            bgmLastGain = bgmTargetGain;
            bgmPlaying = bgmClip != null;
            ResetLoopTail();
        }

        public static void PlayBgm()
        {
            if (!isRecording || bgmClip == null) return;
            if (customLoop.Valid && !bgmPlaying && !bgmLoop && bgmFramePos >= customLoop.End)
            {
                bgmFramePos = 0.0;
            }
            else if (!bgmPlaying && !bgmLoop && bgmFramePos >= bgmClip.Frames)
            {
                bgmFramePos = 0.0;
            }
            bgmPlaying = true;
        }

        internal static void SetCustomBgmLoop(CustomBgmLoop range)
        {
            if (!isRecording || bgmClip == null) return;
            ClearBgmLoopInterval();
            customLoop = range;
            if (bgmFramePos >= range.End) bgmFramePos = range.Start;
        }

        private static void ResetLoopTail()
        {
            loopTailClip = null;
            loopTailFramePos = 0;
            loopTailActive = false;
            loopTailPlayedSamples = 0;
            loopTailFadeTotalSamples = 0;
        }

        private static void StartLoopTail(CachedClip clip, double startFrame)
        {
            if (clip == null || startFrame >= clip.Frames - 1)
            {
                ResetLoopTail();
                return;
            }

            loopTailClip = clip;
            loopTailFramePos = startFrame;
            loopTailActive = true;
            loopTailPlayedSamples = 0;

            var roomSeconds = (clip.Frames - startFrame) / Math.Max(1.0, (double)clip.Frequency);
            var roomOutSamples = (long)Math.Round(roomSeconds * outputSampleRate);
            var transitionOutSamples = (long)Math.Round(bgmLoopTransitionSec * outputSampleRate);
            var wantsExplicitFade = bgmLoopTransitionSec > 0.25f || roomSeconds <= 0.3;
            loopTailFadeTotalSamples = wantsExplicitFade
                ? Math.Min(Math.Max(1L, transitionOutSamples), Math.Max(1L, roomOutSamples))
                : 0L;
        }

        public static void PauseBgm()
        {
            if (!isRecording) return;
            bgmPlaying = false;
        }

        public static void StopBgm()
        {
            if (!isRecording) return;
            bgmPlaying = false;
            bgmFramePos = 0.0;
            bgmLoopHasWrapped = false;
            bgmLastGain = 0f;
            fadeOutBgmClip = null;
            ResetLoopTail();
        }

        public static void SetBgmLoop(bool loop)
        {
            if (!isRecording) return;
            bgmLoop = loop;
            if (!loop)
            {
                bgmHasLoopInterval = false;
            }
        }

        public static void SetBgmLoopInterval(float startSec, float endSec, float transitionSec = 0.2f, float offsetSec = 0f)
        {
            if (!isRecording || bgmClip == null) return;
            if (startSec < 0f || startSec >= endSec) return;
            customLoop = default;
            bgmHasLoopInterval = true;
            bgmLoop = true;
            bgmLoopStartFrame = startSec * bgmClip.Frequency;
            bgmLoopEndFrame = Math.Min(endSec * bgmClip.Frequency, bgmClip.Frames);
            bgmLoopTransitionSec = float.IsFinite(transitionSec) ? Mathf.Max(0f, transitionSec) : 0.2f;
            bgmLoopOffsetSec = float.IsFinite(offsetSec) ? Mathf.Clamp(offsetSec, -0.5f, 0.5f) : 0f;
            bgmLoopHasWrapped = false;
            ResetLoopTail();
            if (bgmFramePos >= bgmLoopEndFrame)
            {
                bgmFramePos = bgmLoopStartFrame;
            }
        }

        public static void ClearBgmLoopInterval()
        {
            if (!isRecording) return;
            customLoop = default;
            bgmHasLoopInterval = false;
            bgmLoopStartFrame = 0;
            bgmLoopEndFrame = 0;
            bgmLoopHasWrapped = false;
            ResetLoopTail();
        }

        public static void SetBgmEffectiveGain(float effectiveGain)
        {
            if (!isRecording) return;
            bgmTargetGain = SanitizeGain(effectiveGain);
        }

        public static void SetBgmDucking(bool enabled, float factor, bool immediateReset = false)
        {
            bgmDuckEnabled = enabled;
            var clampedFactor = float.IsFinite(factor) ? Mathf.Clamp(factor, 0.05f, 1f) : 0.55f;
            if (immediateReset)
            {
                bgmDuckFactor = clampedFactor;
                bgmDuckReleaseSpan = Math.Max(0.01f, 1f - bgmDuckFactor);
                bgmDuckCurrentScale = 1f;
                return;
            }

            if (enabled)
            {
                bgmDuckFactor = clampedFactor;
                bgmDuckReleaseSpan = Math.Max(0.01f, 1f - bgmDuckFactor);
            }
            else
            {
                bgmDuckReleaseSpan = Math.Max(0.01f, Math.Max(1f - bgmDuckFactor, 1f - bgmDuckCurrentScale));
                bgmDuckFactor = clampedFactor;
            }
        }

        #endregion

        #region Ambience Hooks

        public static void SetAmbience(AudioClip clip, float effectiveGain, float oldFadeOutSec = 0f)
        {
            if (!isRecording) return;
            var nextClip = GetOrDecodeClip(clip);
            if (oldFadeOutSec > 0f && ambPlaying && ambClip != null && ambTargetGain > 0.0001f)
            {
                fadeOutAmbClip = ambClip;
                fadeOutAmbFramePos = ambFramePos;
                fadeOutAmbStartGain = ambTargetGain;
                fadeOutAmbElapsedSamples = 0;
                fadeOutAmbTotalSamples = Math.Max(1L, (long)Math.Round(oldFadeOutSec * outputSampleRate));
            }
            else if (oldFadeOutSec <= 0f)
            {
                fadeOutAmbClip = null;
            }

            ambClip = nextClip;
            ambFramePos = 0.0;
            ambPaused = false;
            ambTargetGain = SanitizeGain(effectiveGain);
            ambLastGain = ambTargetGain;
            ambPlaying = ambClip != null;
        }

        public static void PauseAmbience()
        {
            if (!isRecording) return;
            ambPaused = true;
        }

        public static void ResumeAmbience()
        {
            if (!isRecording) return;
            ambPaused = false;
        }

        public static void SetAmbienceEffectiveGain(float effectiveGain)
        {
            if (!isRecording) return;
            ambTargetGain = SanitizeGain(effectiveGain);
        }

        public static void StopAmbience(float fadeOutSec = 0f)
        {
            if (!isRecording) return;
            if (fadeOutSec > 0f && ambPlaying && ambClip != null && ambTargetGain > 0.0001f)
            {
                fadeOutAmbClip = ambClip;
                fadeOutAmbFramePos = ambFramePos;
                fadeOutAmbStartGain = ambTargetGain;
                fadeOutAmbElapsedSamples = 0;
                fadeOutAmbTotalSamples = Math.Max(1L, (long)Math.Round(fadeOutSec * outputSampleRate));
            }
            else if (fadeOutSec <= 0f)
            {
                fadeOutAmbClip = null;
            }

            ambPlaying = false;
            ambPaused = false;
            ambClip = null;
            ambFramePos = 0.0;
            ambTargetGain = 0f;
            ambLastGain = 0f;
        }

        #endregion

        #region Voice Hooks

        public static void SetVoice(AudioClip clip, bool loop, float effectiveGain)
        {
            if (!isRecording) return;
            voiceClip = GetOrDecodeClip(clip);
            voiceFramePos = 0.0;
            voiceLoop = loop;
            voicePaused = false;
            voiceTargetGain = SanitizeGain(effectiveGain);
            voiceLastGain = voiceTargetGain;
            voicePlaying = voiceClip != null;
        }

        public static void PlayVoice()
        {
            if (!isRecording || voiceClip == null) return;
            if (!voicePlaying && !voicePaused && !voiceLoop && voiceFramePos >= voiceClip.Frames)
            {
                voiceFramePos = 0.0;
            }
            voicePaused = false;
            voicePlaying = true;
        }

        public static void PauseVoice()
        {
            if (!isRecording) return;
            voicePaused = true;
        }

        public static void StopVoice()
        {
            if (!isRecording) return;
            voicePlaying = false;
            voicePaused = false;
            voiceFramePos = 0.0;
            voiceLastGain = 0f;
        }

        public static void SetVoiceLoop(bool loop)
        {
            if (!isRecording) return;
            voiceLoop = loop;
        }

        public static void SetVoiceEffectiveGain(float effectiveGain)
        {
            if (!isRecording) return;
            voiceTargetGain = SanitizeGain(effectiveGain);
        }

        #endregion

        #region Video Audio Hooks

        public static void SetVideoAudio(float[] samples, int channels, int sampleRate, float effectiveGain)
        {
            if (!isRecording) return;
            if (samples == null || samples.Length == 0 || channels <= 0 || sampleRate <= 0)
            {
                StopVideoAudio();
                return;
            }
            videoAudioClip = new CachedClip(samples, channels, sampleRate);
            videoAudioFramePos = 0.0;
            videoAudioPaused = false;
            videoAudioTargetGain = SanitizeGain(effectiveGain);
            videoAudioLastGain = videoAudioTargetGain;
            videoAudioPlaying = videoAudioClip.Frames > 0;
        }

        public static void SetVideoAudioEffectiveGain(float effectiveGain)
        {
            if (!isRecording) return;
            videoAudioTargetGain = SanitizeGain(effectiveGain);
        }

        public static void PauseVideoAudio()
        {
            if (!isRecording) return;
            videoAudioPaused = true;
        }

        public static void ResumeVideoAudio()
        {
            if (!isRecording) return;
            videoAudioPaused = false;
        }

        public static void StopVideoAudio()
        {
            if (!isRecording) return;
            videoAudioPlaying = false;
            videoAudioPaused = false;
            videoAudioClip = null;
            videoAudioFramePos = 0.0;
            videoAudioTargetGain = 0f;
            videoAudioLastGain = 0f;
        }

        #endregion

        #region SE / OneShot Hooks

        public static void SetSeGlobalVolume(float globalVol)
        {
            if (!isRecording) return;
            seGlobalVolume = SanitizeGain(globalVol);
        }

        public static void PlaySeChannel(string id, AudioClip clip, bool loop, float channelVolume, float pitch, bool isUiSound = false,
            bool restoring = false, int sample = 0, bool paused = false)
        {
            if (!isRecording || clip == null) return;
            var cached = GetOrDecodeClip(clip);
            if (cached == null) return;

            if (!restoring && !isUiSound && !string.IsNullOrEmpty(id))
            {
                for (var i = SeVoices.Count - 1; i >= 0; i--)
                {
                    if (IsScenarioSe(SeVoices[i], id) && SeVoices[i].Loop)
                    {
                        SeVoices.RemoveAt(i);
                    }
                }
            }

            EnsureSeVoiceCapacity();

            var safeVol = SanitizeGain(channelVolume);
            var gain = SanitizeGain(SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * safeVol));
            SeVoices.Add(new SeVoice
            {
                Id = id,
                Clip = cached,
                FramePos = sample,
                Loop = loop,
                Paused = paused,
                ChannelVolume = safeVol,
                Pitch = SanitizePitch(pitch),
                LastGain = gain,
                DirectEffectiveGain = false,
                IsUiSound = isUiSound,
                StartOrder = ++nextSeOrder
            });
        }

        public static void PlayOneShotDirect(string id, AudioClip clip, float effectiveGain, float pitch = 1f)
        {
            if (!isRecording || clip == null) return;
            var cached = GetOrDecodeClip(clip);
            if (cached == null) return;

            EnsureSeVoiceCapacity();

            var clampedGain = SanitizeGain(effectiveGain);
            SeVoices.Add(new SeVoice
            {
                Id = id,
                Clip = cached,
                FramePos = 0.0,
                Loop = false,
                Paused = false,
                ChannelVolume = clampedGain,
                Pitch = SanitizePitch(pitch),
                LastGain = clampedGain,
                DirectEffectiveGain = true,
                StartOrder = ++nextSeOrder
            });
        }

        public static void PlayFxAudio(string fxKey, AudioClip clip, bool loop, float volume)
        {
            if (!isRecording || string.IsNullOrEmpty(fxKey) || clip == null) return;
            var cached = GetOrDecodeClip(clip);
            if (cached == null) return;

            var fxId = "fx:" + fxKey;
            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                if (SeVoices[i].IsFx && string.Equals(SeVoices[i].Id, fxId, StringComparison.OrdinalIgnoreCase))
                {
                    SeVoices.RemoveAt(i);
                }
            }

            EnsureSeVoiceCapacity();

            var clampedVol = SanitizeGain(volume);
            var gain = SanitizeGain(SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * clampedVol));
            SeVoices.Add(new SeVoice
            {
                Id = fxId,
                Clip = cached,
                FramePos = 0.0,
                Loop = loop,
                Paused = false,
                ChannelVolume = clampedVol,
                Pitch = 1f,
                LastGain = gain,
                DirectEffectiveGain = false,
                IsFx = true,
                StartOrder = ++nextSeOrder
            });
        }

        private static void EnsureSeVoiceCapacity()
        {
            if (SeVoices.Count < MaxSeVoices) return;

            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                var v = SeVoices[i];
                if (!v.Loop && (v.Clip == null || v.FramePos >= v.Clip.Frames))
                {
                    SeVoices.RemoveAt(i);
                }
            }

            while (SeVoices.Count >= MaxSeVoices)
            {
                var evictIndex = FindEvictionCandidate(requireNonLoop: true, requireNonFx: true);
                if (evictIndex < 0) evictIndex = FindEvictionCandidate(requireNonLoop: true, requireNonFx: false);
                if (evictIndex < 0) evictIndex = FindEvictionCandidate(requireNonLoop: false, requireNonFx: true);
                if (evictIndex < 0) evictIndex = FindEvictionCandidate(requireNonLoop: false, requireNonFx: false);
                if (evictIndex < 0) break;

                SeVoices.RemoveAt(evictIndex);
            }
        }

        private static int FindEvictionCandidate(bool requireNonLoop, bool requireNonFx)
        {
            var bestIndex = -1;
            var bestOrder = int.MaxValue;
            for (var i = 0; i < SeVoices.Count; i++)
            {
                var v = SeVoices[i];
                if (requireNonLoop && v.Loop) continue;
                if (requireNonFx && v.IsFx) continue;
                if (v.StartOrder < bestOrder)
                {
                    bestOrder = v.StartOrder;
                    bestIndex = i;
                }
            }
            return bestIndex;
        }

        internal static void SetFxVolume(string fxKey, float volume)
        {
            if (!isRecording) return;
            var id = "fx:" + fxKey;
            var safeVol = SanitizeGain(volume);
            foreach (var voice in SeVoices)
            {
                if (!voice.IsFx || !string.Equals(voice.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                voice.ChannelVolume = safeVol;
                voice.LastGain = SanitizeGain(SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * safeVol));
            }
        }

        public static void StopFxAudio(string fxKey)
        {
            if (!isRecording || string.IsNullOrEmpty(fxKey)) return;
            var fxId = "fx:" + fxKey;
            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                if (SeVoices[i].IsFx && string.Equals(SeVoices[i].Id, fxId, StringComparison.OrdinalIgnoreCase))
                {
                    SeVoices.RemoveAt(i);
                }
            }
        }

        public static void StopAllFxAudio()
        {
            if (!isRecording) return;
            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                if (SeVoices[i].IsFx)
                {
                    SeVoices.RemoveAt(i);
                }
            }
        }

        public static void SetSeChannelVolume(string id, float channelVol)
        {
            if (!isRecording || string.IsNullOrEmpty(id)) return;
            var clamped = SanitizeGain(channelVol);
            for (var i = 0; i < SeVoices.Count; i++)
            {
                if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsUiSound && !SeVoices[i].IsFx && SeVoices[i].Id == id)
                {
                    SeVoices[i].ChannelVolume = clamped;
                }
            }
        }

        public static void PauseSe(string id = null)
        {
            if (!isRecording) return;
            for (var i = 0; i < SeVoices.Count; i++)
            {
                if (SeVoices[i].DirectEffectiveGain || SeVoices[i].IsFx) continue;
                if (id == null || SeVoices[i].Id == id)
                {
                    SeVoices[i].Paused = true;
                }
            }
        }

        public static void ResumeSe()
        {
            if (!isRecording) return;
            for (var i = 0; i < SeVoices.Count; i++)
            {
                if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsFx)
                {
                    SeVoices[i].Paused = false;
                }
            }
        }

        public static void StopSe(string id = null, bool scenarioOnly = false)
        {
            if (!isRecording) return;
            if (id == null)
            {
                for (var i = SeVoices.Count - 1; i >= 0; i--)
                {
                    if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsFx &&
                        (!scenarioOnly || !SeVoices[i].IsUiSound))
                    {
                        SeVoices.RemoveAt(i);
                    }
                }
                return;
            }

            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsFx && SeVoices[i].Id == id)
                {
                    SeVoices.RemoveAt(i);
                }
            }
        }

        private static bool IsScenarioSe(SeVoice voice, string id) =>
            !voice.IsUiSound && !voice.IsFx && !voice.DirectEffectiveGain && voice.Id == id;

        public static void SetSeMode(string id, bool loop)
        {
            if (!isRecording) return;
            foreach (var voice in SeVoices)
            {
                if (!IsScenarioSe(voice, id)) continue;
                // A finished one-shot is removed on the next mixing pass.
                if (!voice.Loop && voice.FramePos >= voice.Clip.Frames) continue;
                voice.Loop = loop;
            }
        }

        public static void SetSeOnce(string id = null)
        {
            if (!isRecording) return;
            if (id == null)
            {
                for (var i = SeVoices.Count - 1; i >= 0; i--)
                {
                    if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsFx)
                    {
                        SeVoices[i].Loop = false;
                        break;
                    }
                }
                return;
            }

            for (var i = 0; i < SeVoices.Count; i++)
            {
                if (!SeVoices[i].IsFx && SeVoices[i].Id == id)
                {
                    SeVoices[i].Loop = false;
                }
            }
        }

        public static void SetSeLoopLast()
        {
            if (!isRecording || SeVoices.Count == 0) return;
            for (var i = SeVoices.Count - 1; i >= 0; i--)
            {
                if (!SeVoices[i].DirectEffectiveGain && !SeVoices[i].IsFx)
                {
                    SeVoices[i].Loop = true;
                    break;
                }
            }
        }

        #endregion

        #region Per-Frame Mixing & Finalize

        public static void MixFrame(int frameIndex)
        {
            if (!isRecording || wavWriter == null) return;

            var startSample = (long)Math.Round(frameIndex * (double)outputSampleRate / targetFps);
            var endSample = (long)Math.Round((frameIndex + 1) * (double)outputSampleRate / targetFps);
            var sampleCount = (int)Math.Max(1, endSample - startSample);
            var byteCount = sampleCount * OutputChannels * 2;
            if (pcmScratch.Length < byteCount)
            {
                pcmScratch = new byte[byteCount];
            }

            var bgmStartGain = bgmLastGain;
            var bgmEndGain = bgmTargetGain;
            bgmLastGain = bgmEndGain;

            var voiceStartGain = voiceLastGain;
            var voiceEndGain = voiceTargetGain;
            voiceLastGain = voiceEndGain;

            var ambStartGain = ambLastGain;
            var ambEndGain = ambTargetGain;
            ambLastGain = ambEndGain;

            var videoAudioStartGain = videoAudioLastGain;
            var videoAudioEndGain = videoAudioTargetGain;
            videoAudioLastGain = videoAudioEndGain;

            var bgmStep = bgmClip != null ? (double)bgmClip.Frequency / outputSampleRate : 0.0;
            var fadeOutBgmStep = fadeOutBgmClip != null ? (double)fadeOutBgmClip.Frequency / outputSampleRate : 0.0;
            var ambStep = ambClip != null ? (double)ambClip.Frequency / outputSampleRate : 0.0;
            var fadeOutAmbStep = fadeOutAmbClip != null ? (double)fadeOutAmbClip.Frequency / outputSampleRate : 0.0;
            var voiceStep = voiceClip != null ? (double)voiceClip.Frequency / outputSampleRate : 0.0;
            var videoAudioStep = videoAudioClip != null ? (double)videoAudioClip.Frequency / outputSampleRate : 0.0;

            var duckAttackSpan = Math.Max(0.01, 1.0 - bgmDuckFactor);
            var duckReleaseSpan = Math.Max(0.01, bgmDuckEnabled ? (1.0 - bgmDuckFactor) : bgmDuckReleaseSpan);
            var duckAttackStep = (float)(duckAttackSpan / Math.Max(1.0, BgmDuckAttackSeconds * outputSampleRate));
            var duckReleaseStep = (float)(duckReleaseSpan / Math.Max(1.0, BgmDuckReleaseSeconds * outputSampleRate));

            var invCount = sampleCount > 1 ? 1.0f / (sampleCount - 1) : 1.0f;

            // Precompute per-SE start/end gains for smooth interpolation across the frame.
            for (var s = 0; s < sampleCount; s++)
            {
                var t = s * invCount;
                float mixL = 0f;
                float mixR = 0f;

                var voiceActiveForDuck = voicePlaying && !voicePaused && !voiceLoop &&
                                         voiceClip != null && voiceFramePos < voiceClip.Frames;
                var duckTarget = (bgmDuckEnabled && voiceActiveForDuck) ? bgmDuckFactor : 1f;
                if (bgmDuckCurrentScale > duckTarget)
                {
                    bgmDuckCurrentScale = Math.Max(duckTarget, bgmDuckCurrentScale - duckAttackStep);
                }
                else if (bgmDuckCurrentScale < duckTarget)
                {
                    bgmDuckCurrentScale = Math.Min(duckTarget, bgmDuckCurrentScale + duckReleaseStep);
                }

                if (bgmPlaying && bgmClip != null)
                {
                    if (customLoop.Valid)
                    {
                        bgmPlaying = AdvanceCustomLoop(ref bgmFramePos, customLoop, bgmLoop);
                    }
                    else if (bgmHasLoopInterval && bgmLoopEndFrame > bgmLoopStartFrame)
                    {
                        var clampedOffset = Mathf.Clamp(bgmLoopOffsetSec, -0.5f, 0.5f);
                        var baseWrapFrame = Math.Min((double)bgmClip.Frames, bgmLoopEndFrame);
                        // Match Bgm.cs ScheduleNextLoopSegment: offset nudges only the initial wrap
                        // boundary so every subsequent cycle stays exactly (loopEnd - loopStart) without drift.
                        var wrapFrame = bgmLoopHasWrapped
                            ? baseWrapFrame
                            : Math.Min((double)bgmClip.Frames, bgmLoopEndFrame - clampedOffset * bgmClip.Frequency);
                        if (wrapFrame <= bgmLoopStartFrame) wrapFrame = baseWrapFrame;
                        if (bgmFramePos >= wrapFrame)
                        {
                            // Hand the outgoing stream to the ring-tail voice so its reverb / outro
                            // keeps sounding underneath the freshly restarted loop pass.
                            StartLoopTail(bgmClip, wrapFrame);
                            bgmFramePos = bgmLoopStartFrame + (bgmFramePos - wrapFrame);
                            bgmLoopHasWrapped = true;
                        }
                    }
                    else if (bgmFramePos >= bgmClip.Frames)
                    {
                        if (bgmLoop && bgmClip.Frames > 0)
                        {
                            bgmFramePos %= bgmClip.Frames;
                        }
                        else
                        {
                            bgmPlaying = false;
                        }
                    }

                    if (bgmPlaying)
                    {
                        SampleStereo(bgmClip, bgmFramePos, out var l, out var r, customLoop, bgmLoop);
                        var g = (bgmStartGain + (bgmEndGain - bgmStartGain) * t) * bgmDuckCurrentScale;
                        mixL += l * g;
                        mixR += r * g;
                        bgmFramePos += bgmStep;
                    }
                }

                if (bgmPlaying && loopTailActive && loopTailClip != null)
                {
                    if (loopTailFramePos >= loopTailClip.Frames)
                    {
                        loopTailActive = false;
                    }
                    else
                    {
                        var tailScale = 1f;
                        if (loopTailFadeTotalSamples > 0)
                        {
                            if (loopTailPlayedSamples >= loopTailFadeTotalSamples)
                            {
                                loopTailActive = false;
                                tailScale = 0f;
                            }
                            else
                            {
                                tailScale = 1f - (float)((double)loopTailPlayedSamples / loopTailFadeTotalSamples);
                            }
                        }

                        if (loopTailActive)
                        {
                            var tailFadeFrames = TailEndOfClipFadeSec * loopTailClip.Frequency;
                            var remainingFrames = loopTailClip.Frames - loopTailFramePos;
                            if (remainingFrames < tailFadeFrames)
                            {
                                tailScale *= (float)Math.Max(0.0, remainingFrames / tailFadeFrames);
                            }

                            SampleStereo(loopTailClip, loopTailFramePos, out var tL, out var tR);
                            var tailGain = (bgmStartGain + (bgmEndGain - bgmStartGain) * t) * bgmDuckCurrentScale * tailScale;
                            mixL += tL * tailGain;
                            mixR += tR * tailGain;
                            loopTailFramePos += bgmStep;
                            loopTailPlayedSamples++;
                        }
                    }
                }

                if (fadeOutBgmClip != null && fadeOutBgmTotalSamples > 0)
                {
                    if (fadeOutBgmElapsedSamples >= fadeOutBgmTotalSamples)
                    {
                        fadeOutBgmClip = null;
                    }
                    else
                    {
                        if (fadeOutCustomLoop.Valid)
                        {
                            if (!AdvanceCustomLoop(ref fadeOutBgmFramePos, fadeOutCustomLoop, fadeOutBgmLoop))
                                fadeOutBgmClip = null;
                        }
                        else if (fadeOutBgmHasLoopInterval && fadeOutBgmLoopEndFrame > fadeOutBgmLoopStartFrame)
                        {
                            if (fadeOutBgmFramePos >= fadeOutBgmLoopEndFrame)
                            {
                                fadeOutBgmFramePos = fadeOutBgmLoopStartFrame + (fadeOutBgmFramePos - fadeOutBgmLoopEndFrame);
                            }
                        }
                        else if (fadeOutBgmFramePos >= fadeOutBgmClip.Frames)
                        {
                            if (fadeOutBgmLoop && fadeOutBgmClip.Frames > 0)
                            {
                                fadeOutBgmFramePos %= fadeOutBgmClip.Frames;
                            }
                            else
                            {
                                fadeOutBgmClip = null;
                            }
                        }

                        if (fadeOutBgmClip != null)
                        {
                            var fadeRatio = 1f - (float)((double)fadeOutBgmElapsedSamples / fadeOutBgmTotalSamples);
                            var g = fadeOutBgmStartGain * Mathf.Clamp01(fadeRatio) * bgmDuckCurrentScale;
                            SampleStereo(fadeOutBgmClip, fadeOutBgmFramePos, out var l, out var r, fadeOutCustomLoop, fadeOutBgmLoop);
                            mixL += l * g;
                            mixR += r * g;
                            fadeOutBgmFramePos += fadeOutBgmStep;
                            fadeOutBgmElapsedSamples++;
                        }
                    }
                }

                if (ambPlaying && !ambPaused && ambClip != null)
                {
                    if (ambFramePos >= ambClip.Frames)
                    {
                        if (ambClip.Frames > 0)
                        {
                            ambFramePos %= ambClip.Frames;
                        }
                        else
                        {
                            ambPlaying = false;
                        }
                    }

                    if (ambPlaying)
                    {
                        SampleStereo(ambClip, ambFramePos, out var l, out var r);
                        var g = ambStartGain + (ambEndGain - ambStartGain) * t;
                        mixL += l * g;
                        mixR += r * g;
                        ambFramePos += ambStep;
                    }
                }

                if (!ambPaused && fadeOutAmbClip != null && fadeOutAmbTotalSamples > 0)
                {
                    if (fadeOutAmbElapsedSamples >= fadeOutAmbTotalSamples)
                    {
                        fadeOutAmbClip = null;
                    }
                    else
                    {
                        if (fadeOutAmbFramePos >= fadeOutAmbClip.Frames && fadeOutAmbClip.Frames > 0)
                        {
                            fadeOutAmbFramePos %= fadeOutAmbClip.Frames;
                        }

                        var fadeRatio = 1f - (float)((double)fadeOutAmbElapsedSamples / fadeOutAmbTotalSamples);
                        var g = fadeOutAmbStartGain * Mathf.Clamp01(fadeRatio);
                        SampleStereo(fadeOutAmbClip, fadeOutAmbFramePos, out var l, out var r);
                        mixL += l * g;
                        mixR += r * g;
                        fadeOutAmbFramePos += fadeOutAmbStep;
                        fadeOutAmbElapsedSamples++;
                    }
                }

                if (voicePlaying && !voicePaused && voiceClip != null)
                {
                    if (voiceFramePos >= voiceClip.Frames)
                    {
                        if (voiceLoop && voiceClip.Frames > 0)
                        {
                            voiceFramePos %= voiceClip.Frames;
                        }
                        else
                        {
                            voicePlaying = false;
                        }
                    }

                    if (voicePlaying)
                    {
                        SampleStereo(voiceClip, voiceFramePos, out var l, out var r);
                        var g = voiceStartGain + (voiceEndGain - voiceStartGain) * t;
                        mixL += l * g;
                        mixR += r * g;
                        voiceFramePos += voiceStep;
                    }
                }

                if (videoAudioPlaying && !videoAudioPaused && videoAudioClip != null)
                {
                    if (videoAudioFramePos >= videoAudioClip.Frames)
                    {
                        videoAudioPlaying = false;
                    }
                    else
                    {
                        SampleStereo(videoAudioClip, videoAudioFramePos, out var l, out var r);
                        var g = videoAudioStartGain + (videoAudioEndGain - videoAudioStartGain) * t;
                        mixL += l * g;
                        mixR += r * g;
                        videoAudioFramePos += videoAudioStep;
                    }
                }

                for (var i = SeVoices.Count - 1; i >= 0; i--)
                {
                    var v = SeVoices[i];
                    if (v.Paused || v.Clip == null) continue;

                    if (v.FramePos >= v.Clip.Frames)
                    {
                        if (v.Loop && v.Clip.Frames > 0)
                        {
                            v.FramePos %= v.Clip.Frames;
                        }
                        else
                        {
                            SeVoices.RemoveAt(i);
                            continue;
                        }
                    }

                    var targetGain = v.DirectEffectiveGain
                        ? v.ChannelVolume
                        : SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * v.ChannelVolume);
                    var g = v.LastGain + (targetGain - v.LastGain) * t;
                    SampleStereo(v.Clip, v.FramePos, out var l, out var r);
                    mixL += l * g;
                    mixR += r * g;
                    v.FramePos += (double)v.Clip.Frequency * v.Pitch / outputSampleRate;
                }

                var pcmL = FloatToPcm16(SoftClip(mixL));
                var pcmR = FloatToPcm16(SoftClip(mixR));
                var offset = s * 4;
                pcmScratch[offset] = (byte)(pcmL & 0xFF);
                pcmScratch[offset + 1] = (byte)((pcmL >> 8) & 0xFF);
                pcmScratch[offset + 2] = (byte)(pcmR & 0xFF);
                pcmScratch[offset + 3] = (byte)((pcmR >> 8) & 0xFF);
            }

            for (var i = 0; i < SeVoices.Count; i++)
            {
                var v = SeVoices[i];
                v.LastGain = v.DirectEffectiveGain
                    ? v.ChannelVolume
                    : SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * v.ChannelVolume);
            }

            wavWriter.Write(pcmScratch, 0, byteCount);
            totalSamplesWritten += sampleCount;
        }

        public static void Finish()
        {
            if (!isRecording) return;
            isRecording = false;

            try
            {
                if (wavWriter != null && wavStream != null)
                {
                    wavWriter.Flush();
                    var dataBytes = (uint)Math.Min(uint.MaxValue - 36, totalSamplesWritten * OutputChannels * 2);
                    wavStream.Seek(4, SeekOrigin.Begin);
                    wavWriter.Write(dataBytes + 36);
                    wavStream.Seek(40, SeekOrigin.Begin);
                    wavWriter.Write(dataBytes);
                    wavWriter.Flush();
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[OfflineAudioMixer] Failed to finalize WAV header: {ex}");
            }
            finally
            {
                CloseStream();
                ResetPlaybackState();
                ClipCache.Clear();
            }
        }

        public static void Abort()
        {
            isRecording = false;
            CloseStream();
            ResetPlaybackState();
            ClipCache.Clear();
        }

        private static void CloseStream()
        {
            try { wavWriter?.Dispose(); } catch { }
            try { wavStream?.Dispose(); } catch { }
            wavWriter = null;
            wavStream = null;
        }

        private static bool AdvanceCustomLoop(ref double position, CustomBgmLoop range, bool repeat)
        {
            if (position < range.End) return true;
            if (!repeat) return false;
            // Carry fractional overshoot across wraps when resampling to 48 kHz.
            position = range.Start + (position - range.End);
            return true;
        }

        private static void SampleStereo(CachedClip clip, double framePos, out float left, out float right,
            CustomBgmLoop range = default, bool repeat = false)
        {
            var idx0 = (int)framePos;
            if (idx0 < 0) idx0 = 0;
            if (idx0 >= clip.Frames)
            {
                left = 0f;
                right = 0f;
                return;
            }

            var idx1 = idx0 + 1 < clip.Frames ? idx0 + 1 : idx0;
            // The interpolation neighbour must not leak the first frame of the discarded outro.
            if (range.Valid && idx0 + 1 >= range.End) idx1 = repeat ? range.Start : idx0;
            var frac = (float)(framePos - idx0);
            var ch = clip.Channels;
            var samples = clip.Samples;

            if (ch == 1)
            {
                var val = samples[idx0] + (samples[idx1] - samples[idx0]) * frac;
                left = val;
                right = val;
            }
            else
            {
                var base0 = idx0 * ch;
                var base1 = idx1 * ch;
                left = samples[base0] + (samples[base1] - samples[base0]) * frac;
                right = samples[base0 + 1] + (samples[base1 + 1] - samples[base0 + 1]) * frac;
            }
        }

        private static float SoftClip(float x)
        {
            if (!float.IsFinite(x)) return 0f;
            if (x > 0.95f) return 0.95f + 0.05f * (float)Math.Tanh((x - 0.95f) / 0.05f);
            if (x < -0.95f) return -0.95f + 0.05f * (float)Math.Tanh((x + 0.95f) / 0.05f);
            return x;
        }

        private static short FloatToPcm16(float x)
        {
            if (!float.IsFinite(x)) return 0;
            var clamped = Mathf.Clamp(x, -1f, 1f);
            return (short)Mathf.RoundToInt(clamped * 32767f);
        }

        private static void WriteWavHeaderPlaceholder(BinaryWriter w, int sampleRate, int channels)
        {
            var blockAlign = (short)(channels * 2);
            var byteRate = sampleRate * blockAlign;
            w.Write(new[] { 'R', 'I', 'F', 'F' });
            w.Write((uint)36);
            w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' });
            w.Write((uint)16);
            w.Write((ushort)1); // PCM
            w.Write((ushort)channels);
            w.Write((uint)sampleRate);
            w.Write((uint)byteRate);
            w.Write((ushort)blockAlign);
            w.Write((ushort)16);
            w.Write(new[] { 'd', 'a', 't', 'a' });
            w.Write((uint)0);
        }

        #endregion
    }
}

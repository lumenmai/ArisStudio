using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.Sound
{
    public class Bgm : MonoBehaviour
    {
        private const string BgmVolumePrefKey = "ArisStudio.BgmVolume";
        private const double LoopScheduleLeadTime = 0.15;
        private const double DspStartSafetyDelay = 0.04;
        private const float DefaultLoopTransitionSec = 0.2f;
        // An outgoing loop tail is faded over its final stretch so files that were cut mid-phrase
        // (ending at full level) never produce an end-of-clip click.
        private const float TailEndOfClipFadeSec = 0.6f;
        // loopOffset is a scheduling nudge, not a musical shift: keep it well inside the lead time.
        private const float MaxLoopOffsetSec = 0.5f;


        public Slider vSlider;
        public Text vText;

        private AudioSource bgm;
        private AudioSource loopCompanionSource;

        private AudioClip currentClip;
        private int activeSlot;
        private bool loopEnabled = true;
        private bool isPaused;
        private float pausedTimeSec;
        private CustomBgmLoop customLoop;
        private AudioClip loopRegion;
        private int pausedFrame;

        // DSP sample-accurate dual-source intro+loop scheduler state
        private bool hasLoopInterval;
        private float loopStartSec;
        private float loopEndSec;
        private float loopTransitionSec = DefaultLoopTransitionSec;
        private float loopOffsetSec;
        private bool dspLoopActive;
        private double currentSegmentEndDsp;
        private bool nextSegmentScheduled;
        private double nextSegmentStartDsp;
        private double nextSegmentEndDsp;

        // Outgoing "ring tail" source: keeps playing past loopEndSec so the natural reverb / outro
        // baked into the file is never hard-chopped (official MX.Audio.BGMPlayer behaviour).
        private AudioSource tailSrc;
        private float tailFadeElapsed;
        private float tailFadeDuration;

        // DSP anchor of the currently playing primary source, used to attach a loop interval
        // without re-anchoring (SetBgm + SetLoopInterval are called back-to-back).
        private double primaryPlayStartDsp;
        private float primaryPlayStartOffsetSec;

        private bool mutedByFade;
        private float logicalVolume = 0.3f;
        private float userBaselineVolume = 0.3f;
        private float fadeScale = 1f;
        private float duckScale = 1f;
        private bool isRestoring;

        private Coroutine fadeCoroutine;
        private bool isStartFadeIn;

        public bool IsMutedByFade => mutedByFade;
        public bool IsFading => fadeCoroutine != null;
        public bool IsFadingIn => fadeCoroutine != null && isStartFadeIn;
        public bool IsVolumeFading => fadeCoroutine != null && !isStartFadeIn;

        private AudioSource ActiveSource
        {
            get
            {
                EnsureSources();
                return activeSlot == 0 ? bgm : loopCompanionSource;
            }
        }

        private AudioSource InactiveSource
        {
            get
            {
                EnsureSources();
                return activeSlot == 0 ? loopCompanionSource : bgm;
            }
        }

        public AudioClip CurrentClip
        {
            get
            {
                EnsureSources();
                if (currentClip != null) return currentClip;
                var src = ActiveSource;
                return src != null ? src.clip : null;
            }
        }

        public bool IsPlaying
        {
            get
            {
                EnsureSources();
                if (isPaused) return false;
                if (OfflineAudioMixer.IsRecording) return OfflineAudioMixer.IsBgmPlaying;
                if (dspLoopActive && currentClip != null) return true;
                return (bgm != null && bgm.isPlaying) ||
                       (loopCompanionSource != null && loopCompanionSource.isPlaying);
            }
        }

        public float CurrentTime
        {
            get
            {
                EnsureSources();
                if (isPaused) return pausedTimeSec;
                if (customLoop.Valid) return CustomFrame / (float)currentClip.frequency;
                var src = ActiveSource;
                if (src != null && src.isPlaying) return src.time;
                var other = InactiveSource;
                if (other != null && other.isPlaying) return other.time;
                return src != null ? src.time : 0f;
            }
        }

        public float CurrentVolume => logicalVolume;
        public float UserBaselineVolume => userBaselineVolume;
        public float FadeScale => fadeScale;
        // Official AudioSource volume is clamped before the user/mixer gain.
        internal float TrackGain { get; private set; } = 1f;
        internal float ProductionGain => TrackGain * fadeScale;
        public float DuckScale => duckScale;
        public bool HasLoopInterval => hasLoopInterval;
        internal bool HasCustomLoop => customLoop.Valid;
        public float LoopStartSec => loopStartSec;
        public float LoopEndSec => loopEndSec;
        internal float LoopTransitionSec => loopTransitionSec;
        internal float LoopOffsetSec => loopOffsetSec;

        private void Awake()
        {
            EnsureSources();
            RestoreSavedVolume();
        }

        private void EnsureSources()
        {
            if (bgm == null)
            {
                bgm = GetComponent<AudioSource>();
            }

            if (loopCompanionSource == null)
            {
                var existing = transform.Find("BgmLoopCompanion");
                if (existing != null)
                {
                    loopCompanionSource = existing.GetComponent<AudioSource>();
                }
                if (loopCompanionSource == null)
                {
                    var go = existing != null ? existing.gameObject : new GameObject("BgmLoopCompanion");
                    go.transform.SetParent(transform, false);
                    loopCompanionSource = go.GetComponent<AudioSource>() ?? go.AddComponent<AudioSource>();
                }
                loopCompanionSource.playOnAwake = false;
                loopCompanionSource.spatialBlend = 0f;
            }
        }

        private float ComputeBaseEffectiveVolume()
        {
            return SoundFactory.ComputeEffectiveBgmGain(logicalVolume * ProductionGain);
        }

        private float ComputeRealtimeEffectiveVolume()
        {
            return Mathf.Clamp01(ComputeBaseEffectiveVolume() * duckScale);
        }

        private void ResetDspLoopRuntimeState()
        {
            ClearLoopTail();
            dspLoopActive = false;
            nextSegmentScheduled = false;
            currentSegmentEndDsp = 0.0;
            nextSegmentStartDsp = 0.0;
            nextSegmentEndDsp = 0.0;
        }

        private void StopPrimarySources()
        {
            EnsureSources();
            ResetDspLoopRuntimeState();
            primaryPlayStartDsp = 0.0;
            primaryPlayStartOffsetSec = 0f;
            if (bgm != null) bgm.Stop();
            if (loopCompanionSource != null) loopCompanionSource.Stop();
            activeSlot = 0;
        }

        private static int SecondsToClampedSamples(AudioClip clip, float sec)
        {
            if (clip == null || clip.samples <= 0) return 0;
            var target = Mathf.RoundToInt(sec * clip.frequency);
            return Mathf.Clamp(target, 0, Math.Max(0, clip.samples - 1));
        }

        private float LoopOffsetClamped => Mathf.Clamp(loopOffsetSec, -MaxLoopOffsetSec, MaxLoopOffsetSec);

        private float TailGainScale(AudioSource src)
        {
            if (src == null || !ReferenceEquals(src, tailSrc)) return 1f;

            var scale = 1f;
            if (tailFadeDuration > 0f)
            {
                scale *= 1f - Mathf.Clamp01(tailFadeElapsed / tailFadeDuration);
            }

            var clip = src.clip;
            if (clip != null && clip.length > TailEndOfClipFadeSec * 2f)
            {
                var remaining = clip.length - src.time;
                if (remaining < TailEndOfClipFadeSec)
                {
                    scale *= Mathf.Clamp01(remaining / TailEndOfClipFadeSec);
                }
            }

            return Mathf.Clamp01(scale);
        }

        private void ClearLoopTail()
        {
            tailSrc = null;
            tailFadeElapsed = 0f;
            tailFadeDuration = 0f;
        }

        /// <summary>
        /// Official dual-source handoff: the outgoing segment keeps playing past loopEndSec as a
        /// ring tail so the natural reverb / outro baked into the file is never chopped, while the
        /// incoming segment starts cleanly on the loopStart downbeat.
        /// </summary>
        private void BeginOutgoingLoopTail(AudioSource outgoing)
        {
            var clip = currentClip;
            if (outgoing == null || clip == null)
            {
                ClearLoopTail();
                return;
            }

            var tailRoom = clip.length - loopEndSec;
            if (tailRoom <= 0.05f || !outgoing.isPlaying)
            {
                outgoing.Stop();
                ClearLoopTail();
                return;
            }

            tailSrc = outgoing;
            tailFadeElapsed = 0f;

            // Explicit transition cut, or not enough audio left to ring out: fade instead of
            // letting two melodies clash. Otherwise the tail simply decays to the end of the clip.
            if (loopTransitionSec > 0.25f || tailRoom <= 0.3f)
            {
                tailFadeDuration = Mathf.Clamp(Mathf.Max(0.02f, loopTransitionSec), 0.02f, tailRoom);
            }
            else
            {
                tailFadeDuration = 0f;
            }
        }

        private void ScheduleNextLoopSegment()
        {
            if (!hasLoopInterval || currentClip == null || loopEndSec <= loopStartSec) return;

            var nextSrc = InactiveSource;
            if (nextSrc == null) return;

            var nowDsp = AudioSettings.dspTime;
            // Boundaries advance by exactly one loop length, so the loop never drifts even
            // when loopOffset nudges the scheduled start.
            var boundary = Math.Max(nowDsp + 0.05, currentSegmentEndDsp);
            var startDsp = Math.Max(nowDsp + 0.02, boundary - LoopOffsetClamped);
            var segDur = Math.Max(0.02, (double)loopEndSec - loopStartSec);

            if (ReferenceEquals(tailSrc, nextSrc))
            {
                ClearLoopTail();
            }

            nextSrc.Stop();
            nextSrc.clip = currentClip;
            nextSrc.loop = false;
            nextSrc.volume = ComputeRealtimeEffectiveVolume();
            nextSrc.timeSamples = SecondsToClampedSamples(currentClip, loopStartSec);
            nextSrc.PlayScheduled(startDsp);

            nextSegmentStartDsp = startDsp;
            nextSegmentEndDsp = boundary + segDur;
            nextSegmentScheduled = true;
        }

        private void StartDspLoopFromTime(float startTimeSec)
        {
            EnsureSources();
            if (!hasLoopInterval || currentClip == null || loopEndSec <= loopStartSec) return;

            StopPrimarySources();

            var clampedStart = Mathf.Clamp(startTimeSec, 0f, Mathf.Max(0f, currentClip.length - 0.01f));
            if (clampedStart >= loopEndSec - 0.01f)
            {
                clampedStart = loopStartSec;
            }

            var src = ActiveSource;
            if (src == null) return;

            var nowDsp = AudioSettings.dspTime;
            var startDsp = nowDsp + DspStartSafetyDelay;
            var segDur = Math.Max(0.02, (double)loopEndSec - clampedStart);

            src.clip = currentClip;
            src.loop = false;
            src.volume = ComputeRealtimeEffectiveVolume();
            src.timeSamples = SecondsToClampedSamples(currentClip, clampedStart);
            src.PlayScheduled(startDsp);

            primaryPlayStartDsp = startDsp;
            primaryPlayStartOffsetSec = clampedStart;

            dspLoopActive = true;
            currentSegmentEndDsp = startDsp + segDur;
            nextSegmentScheduled = false;

            var effectiveLead = LoopScheduleLeadTime + Math.Max(0.0, LoopOffsetClamped);
            if (segDur <= effectiveLead + 0.05)
            {
                ScheduleNextLoopSegment();
            }
        }

        private void AttachDspLoopToActivePlayback()
        {
            EnsureSources();
            if (!hasLoopInterval || currentClip == null || loopEndSec <= loopStartSec) return;

            var src = ActiveSource;
            var other = InactiveSource;
            if (src == null) return;

            if (other != null && !ReferenceEquals(other, tailSrc))
            {
                other.Stop();
            }

            if (!src.isPlaying)
            {
                StartDspLoopFromTime(loopStartSec);
                return;
            }

            var curSec = src.time;
            if (curSec >= loopEndSec - 0.02f)
            {
                StartDspLoopFromTime(loopStartSec);
                return;
            }

            // Attach on the DSP timeline the source was actually started on instead of
            // re-anchoring on "now". SetBgm + SetLoopInterval are issued back-to-back within one
            // frame, and re-anchoring there was the source of the audible initial-loop jitter.
            var nowDsp = AudioSettings.dspTime;
            var anchoredEnd = primaryPlayStartDsp > 0.0
                ? primaryPlayStartDsp + (double)loopEndSec - primaryPlayStartOffsetSec
                : nowDsp + Math.Max(0.02, (double)loopEndSec - curSec);

            if (anchoredEnd <= nowDsp + 0.02)
            {
                anchoredEnd = nowDsp + Math.Max(0.02, (double)loopEndSec - curSec);
            }

            src.loop = false;
            dspLoopActive = true;
            currentSegmentEndDsp = anchoredEnd;
            nextSegmentScheduled = false;

            var effectiveLead = LoopScheduleLeadTime + Math.Max(0.0, LoopOffsetClamped);
            if (anchoredEnd - nowDsp <= effectiveLead + 0.05)
            {
                ScheduleNextLoopSegment();
            }
        }

        private void Update()
        {
            if (tailSrc != null)
            {
                if (!tailSrc.isPlaying)
                {
                    ClearLoopTail();
                }
                else if (tailFadeDuration > 0f)
                {
                    tailFadeElapsed += VideoExportController.ScenarioRenderDelta;
                    if (tailFadeElapsed >= tailFadeDuration)
                    {
                        tailSrc.Stop();
                        ClearLoopTail();
                    }
                    else
                    {
                        ApplyRealtimeVolumesOnly();
                    }
                }
                else if (tailSrc.clip != null && tailSrc.clip.length - tailSrc.time < TailEndOfClipFadeSec)
                {
                    ApplyRealtimeVolumesOnly();
                }
            }

            if (dspLoopActive && !isPaused && hasLoopInterval && currentClip != null)
            {
                var nowDsp = AudioSettings.dspTime;

                var effectiveLead = LoopScheduleLeadTime + Math.Max(0.0, LoopOffsetClamped);
                if (!nextSegmentScheduled && nowDsp >= currentSegmentEndDsp - effectiveLead)
                {
                    ScheduleNextLoopSegment();
                }

                if (nextSegmentScheduled && nowDsp >= nextSegmentStartDsp + 0.01)
                {
                    var outgoing = ActiveSource;
                    activeSlot = 1 - activeSlot;
                    currentSegmentEndDsp = nextSegmentEndDsp;
                    nextSegmentScheduled = false;
                    BeginOutgoingLoopTail(outgoing);
                }

                // Defensive recovery if a long frame hitch or focus stall causes both scheduled segments to expire.
                if (nowDsp > currentSegmentEndDsp + 0.25 &&
                    (bgm == null || !bgm.isPlaying) &&
                    (loopCompanionSource == null || !loopCompanionSource.isPlaying))
                {
                    StartDspLoopFromTime(loopStartSec);
                }
            }
        }

        // Schedule the intro once. Unity loops the exact PCM region natively, including
        // 50 ms intervals shorter than a single slow Update. Neither source plays the outro.
        private int CustomFrame => bgm.isPlaying ? bgm.timeSamples :
            loopCompanionSource.isPlaying ? customLoop.Start + loopCompanionSource.timeSamples : 0;

        private void StartCustomPlayback(int frame)
        {
            if (OfflineAudioMixer.IsRecording) return;
            var start = AudioSettings.dspTime + DspStartSafetyDelay;
            var boundary = start + Math.Max(0, customLoop.Start - frame) / (double)currentClip.frequency;
            if (frame < customLoop.Start)
            {
                bgm.loop = false;
                bgm.timeSamples = frame;
                bgm.PlayScheduled(start);
                bgm.SetScheduledEndTime(boundary);
            }
            loopCompanionSource.clip = loopRegion;
            loopCompanionSource.loop = loopEnabled;
            loopCompanionSource.timeSamples = Mathf.Clamp(frame - customLoop.Start, 0, loopRegion.samples - 1);
            loopCompanionSource.PlayScheduled(boundary);
        }

        // Change only the loop policy. SetBgm would reset playback, pause and fades.
        internal bool RestorePersonalLoop(CustomBgmLoop range)
        {
            if (!range.Valid || currentClip == null) return false;
            if (customLoop.Valid && range.Start == customLoop.Start && range.End == customLoop.End)
            {
                Loop();
                return true;
            }

            var playing = IsPlaying;
            var frame = SecondsToClampedSamples(currentClip, CurrentTime);
            if (frame >= range.End) frame = range.Start;
            ClearLoopIntervalInternal(notifyOffline: false, resumeWithoutInterval: false);
            if (!PrepareCustomLoop(range)) return false;
            StopPrimarySources();
            loopEnabled = true;
            if (bgm != null) bgm.clip = currentClip;
            ApplyRealtimeVolumesOnly();
            if (isPaused)
            {
                pausedFrame = frame;
                pausedTimeSec = frame / (float)currentClip.frequency;
            }
            else if (playing) StartCustomPlayback(frame);
            OfflineAudioMixer.SetBgmLoop(true);
            OfflineAudioMixer.SetCustomBgmLoop(range);
            return true;
        }

        private bool PrepareCustomLoop(CustomBgmLoop range)
        {
            if (!range.Valid) return false;
            if (!OfflineAudioMixer.IsRecording)
            {
                var frames = range.End - range.Start;
                var channels = currentClip.channels;
                loopRegion = AudioClip.Create("BGM loop", frames, channels, currentClip.frequency, false);
                // Keep scratch memory bounded for long tracks.
                const int chunk = 65536;
                var buffer = new float[Math.Min(chunk, frames) * channels];
                for (var i = 0; i < frames; i += chunk)
                {
                    if (i > 0 && frames - i < chunk) buffer = new float[(frames - i) * channels];
                    if (currentClip.GetData(buffer, range.Start + i) && loopRegion.SetData(buffer, i)) continue;
                    ReleaseCustomLoop();
                    return false;
                }
            }
            customLoop = range;
            return true;
        }

        private void ReleaseCustomLoop()
        {
            customLoop = default;
            if (loopRegion == null) return;
            if (loopCompanionSource != null)
            {
                loopCompanionSource.Stop();
                loopCompanionSource.clip = null;
            }
            Destroy(loopRegion);
            loopRegion = null;
        }

        private void OnDestroy()
        {
            if (customLoop.Valid && bgm != null) bgm.Stop();
            ReleaseCustomLoop();
        }

        public void SetBgm(AudioClip ac, float initialFadeScale = 1f) => SetBgm(ac, initialFadeScale, default);

        internal void SetBgm(AudioClip ac, float initialFadeScale, CustomBgmLoop range, float trackGain = 1f)
        {
            EnsureSources();
            TrackGain = Mathf.Clamp01(trackGain);
            StopFade();
            mutedByFade = false;
            isPaused = false;


            fadeScale = Mathf.Clamp01(initialFadeScale);
            ClearLoopIntervalInternal(notifyOffline: false, resumeWithoutInterval: false);
            StopPrimarySources();

            currentClip = ac;
            loopEnabled = true;
            var src = ActiveSource;
            if (src != null)
            {
                src.clip = ac;
                src.loop = true;
                src.time = 0f;
            }

            var baseGain = ComputeBaseEffectiveVolume();
            ApplyRealtimeVolumesOnly();
            if (src != null && ac != null)
            {
                if (PrepareCustomLoop(range))
                {
                    StartCustomPlayback(0);
                }
                else
                {
                    primaryPlayStartDsp = AudioSettings.dspTime;
                    primaryPlayStartOffsetSec = 0f;
                    src.Play();
                }
            }
            OfflineAudioMixer.SetBgm(ac, 0f, true, baseGain);
            if (customLoop.Valid) OfflineAudioMixer.SetCustomBgmLoop(customLoop);
        }

        public void StartFadeIn(float duration, bool fromCurrentScale = false, bool advanceOnStart = false)
        {
            StopFade();
            if (duration <= 0f)
            {
                SetFadeScale(1f);
                return;
            }
            isStartFadeIn = true;
            fadeCoroutine = StartCoroutine(FadeInRoutine(duration, fromCurrentScale ? fadeScale : 0f, advanceOnStart));
        }

        private IEnumerator FadeInRoutine(float duration, float startScale, bool advanceOnStart)
        {
            // Memory consumes the first unscaled tick before yielding. SetBgm has
            // already primed both sources at zero, so the first mixed frame ramps.
            double elapsed = advanceOnStart && !isPaused ? VideoExportController.ScenarioRenderDelta : 0d;
            SetFadeScale(Mathf.Lerp(startScale, 1f, (float)(elapsed / duration)));
            while (elapsed < duration)
            {
                yield return null;
                if (isPaused) continue;
                elapsed += VideoExportController.ScenarioRenderDelta;
                fadeScale = Mathf.Lerp(startScale, 1f, (float)(elapsed / duration));
                ApplyEffectiveVolume();
            }

            fadeScale = 1f;
            ApplyEffectiveVolume();
            isStartFadeIn = false;
            fadeCoroutine = null;
        }

        public void PlayClipAtTime(AudioClip clip, float startTime, float volume, float trackGain = 1f)
        {
            EnsureSources();
            if (bgm == null || clip == null) return;
            StopFade();
            mutedByFade = false;
            isPaused = false;
            fadeScale = 1f;
            ClearLoopIntervalInternal(notifyOffline: false, resumeWithoutInterval: false);
            StopPrimarySources();

            currentClip = clip;
            loopEnabled = true;
            var clampedTime = Mathf.Clamp(startTime, 0f, Mathf.Max(0f, clip.length - 0.05f));

            var src = ActiveSource;
            src.clip = clip;
            src.loop = true;
            src.time = clampedTime;

            TrackGain = Mathf.Clamp01(trackGain);
            logicalVolume = Mathf.Clamp01(volume);
            var baseGain = ComputeBaseEffectiveVolume();
            ApplyRealtimeVolumesOnly();
            primaryPlayStartDsp = AudioSettings.dspTime;
            primaryPlayStartOffsetSec = clampedTime;
            src.Play();
            OfflineAudioMixer.SetBgm(clip, clampedTime, true, baseGain);
        }

        public void Play()
        {
            EnsureSources();
            if (currentClip == null && ActiveSource != null)
            {
                currentClip = ActiveSource.clip;
            }
            if (currentClip == null) return;

            if (isPaused)
            {
                isPaused = false;
                if (customLoop.Valid)
                {
                    StartCustomPlayback(pausedFrame);
                }
                else if (hasLoopInterval)
                {
                    StartDspLoopFromTime(pausedTimeSec);
                }
                else
                {
                    var src = ActiveSource;
                    if (src != null)
                    {
                        src.UnPause();
                        primaryPlayStartDsp = AudioSettings.dspTime;
                        primaryPlayStartOffsetSec = src.time;
                    }
                }
            }
            else if (!IsPlaying)
            {
                if (customLoop.Valid)
                {
                    StartCustomPlayback(0);
                }
                else if (hasLoopInterval)
                {
                    StartDspLoopFromTime(0f);
                }
                else
                {
                    var src = ActiveSource;
                    if (src != null)
                    {
                        src.clip = currentClip;
                        src.loop = loopEnabled;
                        src.volume = ComputeRealtimeEffectiveVolume();
                        primaryPlayStartDsp = AudioSettings.dspTime;
                        primaryPlayStartOffsetSec = src.time;
                        src.Play();
                    }
                }
            }

            OfflineAudioMixer.PlayBgm();
        }

        public void Pause()
        {
            EnsureSources();
            if (!IsPlaying) return;

            pausedTimeSec = CurrentTime;
            isPaused = true;

            if (customLoop.Valid)
            {
                pausedFrame = CustomFrame;
                StopPrimarySources();
            }
            else if (dspLoopActive)
            {
                // Cancel any scheduled companion segment so paused audio never fires spuriously.
                InactiveSource?.Stop();
                ActiveSource?.Pause();
                ResetDspLoopRuntimeState();
            }
            else
            {
                ActiveSource?.Pause();
            }

            OfflineAudioMixer.PauseBgm();
        }

        public void Stop()
        {
            EnsureSources();
            StopFade();
            // Keep the reason for a zero logical volume until the next playback request.
            isPaused = false;
            pausedTimeSec = 0f;
            StopPrimarySources();
            fadeScale = 1f;
            ApplyEffectiveVolume();
            OfflineAudioMixer.StopBgm();
        }

        public void ReleaseClips()
        {
            Stop();
            ClearLoopIntervalInternal(notifyOffline: true, resumeWithoutInterval: false);
            currentClip = null;
            if (bgm != null) bgm.clip = null;
            if (loopCompanionSource != null) loopCompanionSource.clip = null;
        }

        public void DetachClipIfMatches(AudioClip clip)
        {
            if (clip == null) return;
            if (ReferenceEquals(currentClip, clip) ||
                (bgm != null && ReferenceEquals(bgm.clip, clip)) ||
                (loopCompanionSource != null && ReferenceEquals(loopCompanionSource.clip, clip)))
            {
                ReleaseClips();
            }
        }

        public void Loop()
        {
            EnsureSources();
            loopEnabled = true;
            if (customLoop.Valid) loopCompanionSource.loop = true;
            else if (!dspLoopActive && ActiveSource != null)
            {
                ActiveSource.loop = true;
            }
            OfflineAudioMixer.SetBgmLoop(true);
        }

        public void Once()
        {
            EnsureSources();
            loopEnabled = false;
            if (customLoop.Valid)
            {
                loopCompanionSource.loop = false;
                OfflineAudioMixer.SetBgmLoop(false);
                return;
            }
            ClearLoopIntervalInternal(notifyOffline: true, resumeWithoutInterval: true);
            if (ActiveSource != null)
            {
                ActiveSource.loop = false;
            }
            OfflineAudioMixer.SetBgmLoop(false);
        }

        internal static bool IsValidLoopInterval(float startSec, float endSec, float maxEnd)
        {
            return float.IsFinite(startSec) && float.IsFinite(endSec) &&
                   startSec >= 0f && endSec - startSec >= 0.1f && endSec <= maxEnd;
        }

        public bool SetLoopInterval(
            float startSec,
            float endSec,
            float transitionSec = DefaultLoopTransitionSec,
            float offsetSec = 0f)
        {
            EnsureSources();
            var clip = CurrentClip;
            if (clip == null || !IsValidLoopInterval(startSec, endSec, clip.length + 0.001f)) return false;

            if (customLoop.Valid) ClearLoopInterval();
            hasLoopInterval = true;
            loopStartSec = startSec;
            loopEndSec = Mathf.Min(endSec, clip.length);
            loopTransitionSec = Mathf.Max(0f, transitionSec);
            loopOffsetSec = Mathf.Clamp(offsetSec, -2f, 2f);
            loopEnabled = true;

            if (IsPlaying && !isPaused)
            {
                AttachDspLoopToActivePlayback();
            }

            OfflineAudioMixer.SetBgmLoopInterval(loopStartSec, loopEndSec, loopTransitionSec, loopOffsetSec);
            return true;
        }

        public void ClearLoopInterval()
        {
            ClearLoopIntervalInternal(notifyOffline: true, resumeWithoutInterval: true);
        }

        private void ClearLoopIntervalInternal(bool notifyOffline, bool resumeWithoutInterval)
        {
            var wasDspActive = dspLoopActive || (customLoop.Valid && (isPaused || IsPlaying));
            var resumeTime = wasDspActive && !isPaused ? CurrentTime : pausedTimeSec;
            ReleaseCustomLoop();

            hasLoopInterval = false;
            loopStartSec = 0f;
            loopEndSec = 0f;
            loopTransitionSec = DefaultLoopTransitionSec;
            loopOffsetSec = 0f;
            ResetDspLoopRuntimeState();

            if (wasDspActive && resumeWithoutInterval && currentClip != null)
            {
                // Re-start active source without SetScheduledEndTime so Unity does not stop at old loopEndSec.
                StopPrimarySources();
                var src = ActiveSource;
                if (src != null)
                {
                    src.clip = currentClip;
                    src.loop = loopEnabled;
                    var clampedResume = Mathf.Clamp(resumeTime, 0f, Mathf.Max(0f, currentClip.length - 0.02f));
                    src.time = clampedResume;
                    src.volume = ComputeRealtimeEffectiveVolume();
                    primaryPlayStartDsp = AudioSettings.dspTime;
                    primaryPlayStartOffsetSec = clampedResume;
                    src.Play();
                    if (isPaused) src.Pause();
                }
            }

            if (notifyOffline)
            {
                OfflineAudioMixer.ClearBgmLoopInterval();
            }
        }

        public void SetVolume(float v)
        {
            EnsureSources();
            StopFade();
            mutedByFade = false;
            fadeScale = 1f;
            logicalVolume = Mathf.Clamp01(v);
            ApplyEffectiveVolume();
        }

        public void SetFadeScale(float scale)
        {
            EnsureSources();
            fadeScale = Mathf.Clamp01(scale);
            ApplyEffectiveVolume();
        }

        public void SetDuckScale(float scale)
        {
            EnsureSources();
            var clamped = Mathf.Clamp(scale, 0.05f, 1f);
            if (Mathf.Approximately(duckScale, clamped)) return;
            duckScale = clamped;
            ApplyRealtimeVolumesOnly();
        }

        public void ApplyEffectiveVolume()
        {
            ApplyEffectiveVolumeAndReturnBase();
        }

        private float ApplyEffectiveVolumeAndReturnBase()
        {
            EnsureSources();
            var baseGain = ComputeBaseEffectiveVolume();
            ApplyRealtimeVolumesOnly();
            // Pass un-ducked base gain to OfflineAudioMixer; it applies its own sample-accurate ducking envelope.
            OfflineAudioMixer.SetBgmEffectiveGain(baseGain);
            return baseGain;
        }

        private void ApplyRealtimeVolumesOnly()
        {
            var realtimeVol = ComputeRealtimeEffectiveVolume();
            if (bgm != null) bgm.volume = realtimeVol * TailGainScale(bgm);
            if (loopCompanionSource != null) loopCompanionSource.volume = realtimeVol * TailGainScale(loopCompanionSource);
        }

        public void ChangeVolume()
        {
            ApplySliderVolume(saveToPrefs: !isRestoring);
        }

        public void RefreshVolumeFromSlider()
        {
            ApplySliderVolume(saveToPrefs: false);
        }

        public void RestoreBaselineVolume()
        {
            EnsureSources();
            StopFade();
            mutedByFade = false;
            fadeScale = 1f;
            logicalVolume = userBaselineVolume;
            ApplyVolumeUI(logicalVolume);
            ApplyEffectiveVolume();
        }

        public void ResetToDefaultVolume(float defaultVolume)
        {
            EnsureSources();
            StopFade();
            mutedByFade = false;
            fadeScale = 1f;
            logicalVolume = Mathf.Clamp01(defaultVolume);
            userBaselineVolume = logicalVolume;
            ApplyVolumeUI(logicalVolume);
            ApplyEffectiveVolume();
        }

        private void ApplySliderVolume(bool saveToPrefs)
        {
            EnsureSources();
            StopFade();
            mutedByFade = false;
            fadeScale = 1f;
            logicalVolume = vSlider != null ? Mathf.Clamp01(vSlider.value / 10f) : logicalVolume;
            if (vText != null) vText.text = $"{logicalVolume:F1} v";
            if (saveToPrefs)
            {
                userBaselineVolume = logicalVolume;
                PlayerPrefs.SetFloat(BgmVolumePrefKey, logicalVolume);
                PlayerPrefs.Save();
            }
            ApplyEffectiveVolume();
        }

        private void RestoreSavedVolume()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(BgmVolumePrefKey))
                {
                    logicalVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(BgmVolumePrefKey));
                }
                else if (vSlider != null)
                {
                    logicalVolume = Mathf.Clamp01(vSlider.value / 10f);
                }
                else
                {
                    logicalVolume = Mathf.Clamp01(bgm != null ? bgm.volume : 0.3f);
                }

                userBaselineVolume = logicalVolume;
                ApplyVolumeUI(logicalVolume);
                ApplyEffectiveVolume();
            }
            finally
            {
                isRestoring = false;
            }
        }

        public void Fade(float targetVol, float duration)
        {
            EnsureSources();
            StopFade();
            mutedByFade = false;
            targetVol = Mathf.Clamp01(targetVol);

            if (duration <= 0f)
            {
                SetVolume(targetVol);
                mutedByFade = targetVol <= 0.0001f;
                return;
            }

            fadeCoroutine = StartCoroutine(FadeRoutine(targetVol, duration));
        }

        private IEnumerator FadeRoutine(float targetVol, float duration)
        {
            var startVol = logicalVolume * fadeScale;
            fadeScale = 1f;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.Clamp01(elapsed / duration);
                logicalVolume = Mathf.Lerp(startVol, targetVol, t);
                ApplyEffectiveVolume();
                yield return null;
            }

            logicalVolume = targetVol;
            mutedByFade = targetVol <= 0.0001f;
            ApplyEffectiveVolume();
            fadeCoroutine = null;
        }

        public void StopFade()
        {
            isStartFadeIn = false;
            if (fadeCoroutine == null) return;
            StopCoroutine(fadeCoroutine);
            fadeCoroutine = null;
        }

        private void ApplyVolumeUI(float v)
        {
            // BgmSetting slider uses WholeNumbers=1 (0..10); avoid OnValueChanged overwriting exact volume.
            if (vSlider != null) vSlider.SetValueWithoutNotify(Mathf.Round(v * 10f));
            if (vText != null) vText.text = $"{v:F1} v";
        }
    }
}

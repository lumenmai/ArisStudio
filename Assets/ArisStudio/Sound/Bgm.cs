using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.Sound
{
    public class Bgm : MonoBehaviour
    {
        private const string BgmVolumePrefKey = "ArisStudio.BgmVolume";
        private const float DefaultSwitchFadeOutSeconds = 0.5f;
        private const float ChangeDownTime = 1f;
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
        private AudioSource fadeOutSource;

        private AudioClip currentClip;
        private int activeSlot;
        private bool loopEnabled = true;
        private bool isPaused;
        private float pausedTimeSec;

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

        // Overlapping fade-out source state (for default 0.5s switch & true crossfade)
        private bool isFadingOutOldBgm;
        private float oldBgmFadeElapsed;
        private float oldBgmFadeDuration;
        private float oldBgmFadeStartBaseVol;
        private bool oldBgmFadeHasLoopInterval;
        private float oldBgmFadeLoopStartSec;
        private float oldBgmFadeLoopEndSec;

        private bool down;
        private float downTime;
        private float ov;
        private float logicalVolume = 0.3f;
        private float fadeScale = 1f;
        private float duckScale = 1f;
        private bool isRestoring;

        private Coroutine fadeCoroutine;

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
                var src = ActiveSource;
                if (src != null && src.isPlaying) return src.time;
                var other = InactiveSource;
                if (other != null && other.isPlaying) return other.time;
                return src != null ? src.time : 0f;
            }
        }

        public float CurrentVolume => logicalVolume;
        public float FadeScale => fadeScale;
        public float DuckScale => duckScale;
        public bool HasLoopInterval => hasLoopInterval;
        public float LoopStartSec => loopStartSec;
        public float LoopEndSec => loopEndSec;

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

        private void EnsureFadeOutSource()
        {
            if (fadeOutSource != null) return;
            var existing = transform.Find("BgmFadeOut");
            if (existing != null)
            {
                fadeOutSource = existing.GetComponent<AudioSource>();
            }
            if (fadeOutSource == null)
            {
                var go = existing != null ? existing.gameObject : new GameObject("BgmFadeOut");
                go.transform.SetParent(transform, false);
                fadeOutSource = go.GetComponent<AudioSource>() ?? go.AddComponent<AudioSource>();
            }
            fadeOutSource.playOnAwake = false;
            fadeOutSource.spatialBlend = 0f;
        }

        private float ComputeBaseEffectiveVolume()
        {
            return SoundFactory.ComputeEffectiveBgmGain(logicalVolume * fadeScale);
        }

        private float ComputeRealtimeEffectiveVolume()
        {
            return Mathf.Clamp01(ComputeBaseEffectiveVolume() * duckScale);
        }

        private void StopOldBgmFadeOut()
        {
            isFadingOutOldBgm = false;
            oldBgmFadeElapsed = 0f;
            oldBgmFadeDuration = 0f;
            oldBgmFadeStartBaseVol = 0f;
            oldBgmFadeHasLoopInterval = false;
            oldBgmFadeLoopStartSec = 0f;
            oldBgmFadeLoopEndSec = 0f;
            if (fadeOutSource != null)
            {
                fadeOutSource.Stop();
                fadeOutSource.clip = null;
            }
        }

        private void StartOldBgmFadeOut(
            AudioClip oldClip,
            float oldTime,
            bool oldLoop,
            float startBaseVol,
            float duration,
            bool oldHasLoopInterval,
            float oldLoopStart,
            float oldLoopEnd)
        {
            if (oldClip == null || startBaseVol <= 0.0001f || duration <= 0f)
            {
                StopOldBgmFadeOut();
                return;
            }

            EnsureFadeOutSource();
            fadeOutSource.Stop();
            fadeOutSource.clip = oldClip;
            fadeOutSource.loop = oldLoop;
            fadeOutSource.time = Mathf.Clamp(oldTime, 0f, Mathf.Max(0f, oldClip.length - 0.02f));
            fadeOutSource.volume = Mathf.Clamp01(startBaseVol * duckScale);
            fadeOutSource.Play();

            oldBgmFadeStartBaseVol = startBaseVol;
            oldBgmFadeDuration = duration;
            oldBgmFadeElapsed = 0f;
            oldBgmFadeHasLoopInterval = oldHasLoopInterval && oldLoopEnd > oldLoopStart;
            oldBgmFadeLoopStartSec = oldLoopStart;
            oldBgmFadeLoopEndSec = oldLoopEnd;
            isFadingOutOldBgm = true;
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

            if (segDur <= LoopScheduleLeadTime + 0.05)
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

            if (anchoredEnd - nowDsp <= LoopScheduleLeadTime + 0.05)
            {
                ScheduleNextLoopSegment();
            }
        }

        private void Update()
        {
            if (isFadingOutOldBgm && !isPaused && fadeOutSource != null)
            {
                if (oldBgmFadeHasLoopInterval && fadeOutSource.isPlaying && fadeOutSource.time >= oldBgmFadeLoopEndSec)
                {
                    fadeOutSource.time = oldBgmFadeLoopStartSec;
                }

                oldBgmFadeElapsed += Time.deltaTime;
                var t = oldBgmFadeDuration > 0f ? Mathf.Clamp01(oldBgmFadeElapsed / oldBgmFadeDuration) : 1f;
                fadeOutSource.volume = Mathf.Clamp01(oldBgmFadeStartBaseVol * (1f - t) * duckScale);
                if (t >= 1f || !fadeOutSource.isPlaying)
                {
                    StopOldBgmFadeOut();
                }
            }

            if (tailSrc != null)
            {
                if (!tailSrc.isPlaying)
                {
                    ClearLoopTail();
                }
                else if (tailFadeDuration > 0f)
                {
                    tailFadeElapsed += Time.deltaTime;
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
            }

            if (dspLoopActive && !isPaused && hasLoopInterval && currentClip != null)
            {
                var nowDsp = AudioSettings.dspTime;

                if (!nextSegmentScheduled && nowDsp >= currentSegmentEndDsp - LoopScheduleLeadTime)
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

            if (!down) return;
            downTime += Time.deltaTime;

            if (downTime >= ChangeDownTime || downTime / ChangeDownTime >= 0.95f)
            {
                downTime = 0;
                logicalVolume = 0f;
                ApplyEffectiveVolume();
                down = false;
            }
            else
            {
                logicalVolume = (1f - Mathf.Clamp01(downTime / ChangeDownTime)) * ov;
                ApplyEffectiveVolume();
            }
        }

        public void SetBgm(AudioClip ac, float initialFadeScale = 1f)
        {
            EnsureSources();
            StopFade();
            down = false;
            isPaused = false;

            var switchFadeOutSec = 0f;
            if (initialFadeScale > 0f && IsPlaying && currentClip != null && currentClip != ac)
            {
                switchFadeOutSec = DefaultSwitchFadeOutSeconds;
                StartOldBgmFadeOut(
                    currentClip,
                    CurrentTime,
                    loopEnabled,
                    ComputeBaseEffectiveVolume(),
                    switchFadeOutSec,
                    hasLoopInterval,
                    loopStartSec,
                    loopEndSec);
            }
            else if (initialFadeScale <= 0f)
            {
                StopOldBgmFadeOut();
            }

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
                primaryPlayStartDsp = AudioSettings.dspTime;
                primaryPlayStartOffsetSec = 0f;
                src.Play();
            }
            OfflineAudioMixer.SetBgm(ac, 0f, true, baseGain, switchFadeOutSec);
        }

        /// <summary>
        /// True dual-source overlapping crossfade: old track fades out smoothly on fadeOutSource
        /// while the new track simultaneously fades in from 0 to target volume on the primary source.
        /// </summary>
        public void SetBgmCrossFade(AudioClip ac, float duration)
        {
            EnsureSources();
            StopFade();
            down = false;
            isPaused = false;

            if (ac == null)
            {
                Stop();
                return;
            }

            if (duration <= 0.001f)
            {
                SetBgm(ac, initialFadeScale: 1f);
                return;
            }

            var oldFadeOutSec = 0f;
            if (IsPlaying && currentClip != null && currentClip != ac)
            {
                oldFadeOutSec = duration;
                StartOldBgmFadeOut(
                    currentClip,
                    CurrentTime,
                    loopEnabled,
                    ComputeBaseEffectiveVolume(),
                    oldFadeOutSec,
                    hasLoopInterval,
                    loopStartSec,
                    loopEndSec);
            }
            else
            {
                StopOldBgmFadeOut();
            }

            fadeScale = 0f;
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
            if (src != null)
            {
                primaryPlayStartDsp = AudioSettings.dspTime;
                primaryPlayStartOffsetSec = 0f;
                src.Play();
            }

            OfflineAudioMixer.SetBgm(ac, 0f, true, baseGain, oldFadeOutSec);
            fadeCoroutine = StartCoroutine(CrossFadeInRoutine(duration));
        }

        private IEnumerator CrossFadeInRoutine(float duration)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                fadeScale = Mathf.Clamp01(elapsed / duration);
                ApplyEffectiveVolume();
                yield return null;
            }

            fadeScale = 1f;
            ApplyEffectiveVolume();
            fadeCoroutine = null;
        }

        public void PlayClipAtTime(AudioClip clip, float startTime, float volume)
        {
            EnsureSources();
            if (bgm == null || clip == null) return;
            StopFade();
            StopOldBgmFadeOut();
            down = false;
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

            logicalVolume = Mathf.Clamp01(volume);
            ApplyVolumeUI(logicalVolume);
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
                if (fadeOutSource != null && isFadingOutOldBgm)
                {
                    fadeOutSource.UnPause();
                }

                if (hasLoopInterval)
                {
                    StartDspLoopFromTime(pausedTimeSec);
                }
                else
                {
                    ActiveSource?.UnPause();
                }
            }
            else if (!IsPlaying)
            {
                if (hasLoopInterval)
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

            if (dspLoopActive)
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

            if (fadeOutSource != null && fadeOutSource.isPlaying)
            {
                fadeOutSource.Pause();
            }
            OfflineAudioMixer.PauseBgm();
        }

        public void Stop()
        {
            EnsureSources();
            StopFade();
            StopOldBgmFadeOut();
            down = false;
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
            if (fadeOutSource != null) fadeOutSource.clip = null;
        }

        public void DetachClipIfMatches(AudioClip clip)
        {
            if (clip == null) return;
            if (fadeOutSource != null && ReferenceEquals(fadeOutSource.clip, clip))
            {
                StopOldBgmFadeOut();
            }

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
            if (!dspLoopActive && ActiveSource != null)
            {
                ActiveSource.loop = true;
            }
            OfflineAudioMixer.SetBgmLoop(true);
        }

        public void Once()
        {
            EnsureSources();
            loopEnabled = false;
            ClearLoopIntervalInternal(notifyOffline: true, resumeWithoutInterval: true);
            if (ActiveSource != null)
            {
                ActiveSource.loop = false;
            }
            OfflineAudioMixer.SetBgmLoop(false);
        }

        public bool SetLoopInterval(
            float startSec,
            float endSec,
            float transitionSec = DefaultLoopTransitionSec,
            float offsetSec = 0f)
        {
            EnsureSources();
            var clip = CurrentClip;
            if (clip == null) return false;
            if (startSec < 0f || startSec >= endSec || endSec > clip.length + 0.001f) return false;
            if (endSec - startSec < 0.1f) return false;

            hasLoopInterval = true;
            loopStartSec = startSec;
            loopEndSec = Mathf.Min(endSec, clip.length);
            loopTransitionSec = Mathf.Clamp(transitionSec, 0f, 3f);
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
            var wasDspActive = dspLoopActive;
            var resumeTime = wasDspActive && !isPaused ? CurrentTime : pausedTimeSec;

            hasLoopInterval = false;
            loopStartSec = 0f;
            loopEndSec = 0f;
            loopTransitionSec = DefaultLoopTransitionSec;
            loopOffsetSec = 0f;
            ResetDspLoopRuntimeState();

            if (wasDspActive && resumeWithoutInterval && !isPaused && currentClip != null)
            {
                // Re-start active source without SetScheduledEndTime so Unity does not stop at old loopEndSec.
                StopPrimarySources();
                var src = ActiveSource;
                if (src != null)
                {
                    src.clip = currentClip;
                    src.loop = loopEnabled;
                    src.time = Mathf.Clamp(resumeTime, 0f, Mathf.Max(0f, currentClip.length - 0.02f));
                    src.volume = ComputeRealtimeEffectiveVolume();
                    src.Play();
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
            down = false;
            fadeScale = 1f;
            logicalVolume = Mathf.Clamp01(v);
            ApplyVolumeUI(logicalVolume);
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
            if (isFadingOutOldBgm && fadeOutSource != null)
            {
                var t = oldBgmFadeDuration > 0f ? Mathf.Clamp01(oldBgmFadeElapsed / oldBgmFadeDuration) : 1f;
                fadeOutSource.volume = Mathf.Clamp01(oldBgmFadeStartBaseVol * (1f - t) * duckScale);
            }
        }

        public void ChangeVolume()
        {
            ApplySliderVolume(saveToPrefs: !isRestoring);
        }

        public void RefreshVolumeFromSlider()
        {
            ApplySliderVolume(saveToPrefs: false);
        }

        private void ApplySliderVolume(bool saveToPrefs)
        {
            EnsureSources();
            StopFade();
            down = false;
            fadeScale = 1f;
            logicalVolume = vSlider != null ? Mathf.Clamp01(vSlider.value / 10f) : logicalVolume;
            if (vText != null) vText.text = $"{logicalVolume:F1} v";
            ApplyEffectiveVolume();

            if (saveToPrefs)
            {
                PlayerPrefs.SetFloat(BgmVolumePrefKey, logicalVolume);
                PlayerPrefs.Save();
            }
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
            down = false;
            targetVol = Mathf.Clamp01(targetVol);

            if (duration <= 0f)
            {
                SetVolume(targetVol);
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
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                logicalVolume = Mathf.Lerp(startVol, targetVol, t);
                ApplyVolumeUI(logicalVolume);
                ApplyEffectiveVolume();
                yield return null;
            }

            logicalVolume = targetVol;
            ApplyVolumeUI(logicalVolume);
            ApplyEffectiveVolume();
            fadeCoroutine = null;
        }

        private void StopFade()
        {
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

        public void Down()
        {
            EnsureSources();
            StopFade();
            ov = logicalVolume * fadeScale;
            fadeScale = 1f;
            downTime = 0f;
            down = true;
        }
    }
}

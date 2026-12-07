using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.Sound
{
    public class Bgm : MonoBehaviour
    {
        private const string BgmVolumePrefKey = "ArisStudio.BgmVolume";

        public Slider vSlider;
        public Text vText;

        private AudioSource bgm;
        private AudioSource fadeOutSource;
        private bool isFadingOutOldBgm;
        private float oldBgmFadeElapsed;
        private float oldBgmFadeDuration;
        private float oldBgmFadeStartVol;
        private const float DefaultSwitchFadeOutSeconds = 0.5f;

        private bool down;
        private float downTime;
        private const float ChangeDownTime = 1;
        private float ov;
        private float logicalVolume = 0.3f;
        private float fadeScale = 1f;
        private bool isRestoring;

        private bool hasLoopInterval;
        private float loopStartSec;
        private float loopEndSec;
        private float lastPlaybackTime;
        private Coroutine fadeCoroutine;

        public AudioClip CurrentClip
        {
            get
            {
                EnsureSource();
                return bgm != null ? bgm.clip : null;
            }
        }

        public bool IsPlaying
        {
            get
            {
                EnsureSource();
                return bgm != null && bgm.isPlaying;
            }
        }

        public float CurrentTime
        {
            get
            {
                EnsureSource();
                return bgm != null ? bgm.time : 0f;
            }
        }

        public float CurrentVolume => logicalVolume;
        public float FadeScale => fadeScale;

        private void Awake()
        {
            EnsureSource();
            RestoreSavedVolume();
        }

        private void EnsureSource()
        {
            if (bgm == null)
            {
                bgm = GetComponent<AudioSource>();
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

        private void StopOldBgmFadeOut()
        {
            isFadingOutOldBgm = false;
            oldBgmFadeElapsed = 0f;
            oldBgmFadeDuration = 0f;
            oldBgmFadeStartVol = 0f;
            if (fadeOutSource != null)
            {
                fadeOutSource.Stop();
                fadeOutSource.clip = null;
            }
        }

        private void StartOldBgmFadeOut(AudioClip oldClip, float oldTime, bool oldLoop, float startVol, float duration)
        {
            if (oldClip == null || startVol <= 0.0001f || duration <= 0f)
            {
                StopOldBgmFadeOut();
                return;
            }

            EnsureFadeOutSource();
            fadeOutSource.Stop();
            fadeOutSource.clip = oldClip;
            fadeOutSource.loop = oldLoop;
            fadeOutSource.time = Mathf.Clamp(oldTime, 0f, Mathf.Max(0f, oldClip.length - 0.02f));
            fadeOutSource.volume = startVol;
            fadeOutSource.Play();

            oldBgmFadeStartVol = startVol;
            oldBgmFadeDuration = duration;
            oldBgmFadeElapsed = 0f;
            isFadingOutOldBgm = true;
        }

        private void Update()
        {
            if (isFadingOutOldBgm && fadeOutSource != null)
            {
                oldBgmFadeElapsed += Time.deltaTime;
                var t = oldBgmFadeDuration > 0f ? Mathf.Clamp01(oldBgmFadeElapsed / oldBgmFadeDuration) : 1f;
                fadeOutSource.volume = oldBgmFadeStartVol * (1f - t);
                if (t >= 1f || !fadeOutSource.isPlaying)
                {
                    StopOldBgmFadeOut();
                }
            }

            if (bgm != null && hasLoopInterval && bgm.isPlaying && bgm.clip != null)
            {
                var currentTime = bgm.time;
                // Handle both crossing endSec and wrap-around at clip end when endSec is near clip.length.
                if (currentTime >= loopEndSec || (lastPlaybackTime > currentTime && lastPlaybackTime >= loopStartSec))
                {
                    bgm.time = loopStartSec;
                    lastPlaybackTime = loopStartSec;
                }
                else
                {
                    lastPlaybackTime = currentTime;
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
            EnsureSource();
            StopFade();
            down = false;

            var switchFadeOutSec = 0f;
            if (initialFadeScale > 0f && bgm.isPlaying && bgm.clip != null && bgm.clip != ac)
            {
                switchFadeOutSec = DefaultSwitchFadeOutSeconds;
                StartOldBgmFadeOut(bgm.clip, bgm.time, bgm.loop, bgm.volume, switchFadeOutSec);
            }
            else if (initialFadeScale <= 0f)
            {
                StopOldBgmFadeOut();
            }

            fadeScale = Mathf.Clamp01(initialFadeScale);
            ClearLoopInterval();
            bgm.clip = ac;
            bgm.loop = true;
            lastPlaybackTime = 0f;
            ApplyEffectiveVolume();
            bgm.Play();
            OfflineAudioMixer.SetBgm(ac, 0f, true, bgm.volume, switchFadeOutSec);
        }

        public void PlayClipAtTime(AudioClip clip, float startTime, float volume)
        {
            EnsureSource();
            if (bgm == null || clip == null) return;
            StopFade();
            down = false;
            fadeScale = 1f;
            ClearLoopInterval();
            bgm.clip = clip;
            bgm.loop = true;
            var clampedTime = Mathf.Clamp(startTime, 0f, Mathf.Max(0f, clip.length - 0.05f));
            bgm.time = clampedTime;
            lastPlaybackTime = clampedTime;
            logicalVolume = Mathf.Clamp01(volume);
            ApplyVolumeUI(logicalVolume);
            ApplyEffectiveVolume();
            bgm.Play();
            OfflineAudioMixer.SetBgm(clip, clampedTime, true, bgm.volume);
        }

        public void Play()
        {
            EnsureSource();
            bgm.Play();
            OfflineAudioMixer.PlayBgm();
        }

        public void Pause()
        {
            EnsureSource();
            bgm.Pause();
            if (fadeOutSource != null && fadeOutSource.isPlaying)
            {
                fadeOutSource.Pause();
            }
            OfflineAudioMixer.PauseBgm();
        }

        public void Stop()
        {
            EnsureSource();
            StopFade();
            StopOldBgmFadeOut();
            down = false;
            lastPlaybackTime = 0f;
            bgm.Stop();
            fadeScale = 1f;
            ApplyEffectiveVolume();
            OfflineAudioMixer.StopBgm();
        }

        public void Loop()
        {
            EnsureSource();
            bgm.loop = true;
            OfflineAudioMixer.SetBgmLoop(true);
        }

        public void Once()
        {
            EnsureSource();
            ClearLoopInterval();
            bgm.loop = false;
            OfflineAudioMixer.SetBgmLoop(false);
        }

        public bool SetLoopInterval(float startSec, float endSec)
        {
            EnsureSource();
            if (bgm.clip == null) return false;
            if (startSec < 0f || startSec >= endSec || endSec > bgm.clip.length) return false;

            hasLoopInterval = true;
            loopStartSec = startSec;
            loopEndSec = endSec;
            bgm.loop = true;

            if (bgm.isPlaying && bgm.time >= loopEndSec)
            {
                bgm.time = loopStartSec;
                lastPlaybackTime = loopStartSec;
            }
            else
            {
                lastPlaybackTime = bgm.time;
            }

            OfflineAudioMixer.SetBgmLoopInterval(startSec, endSec);
            return true;
        }

        public void ClearLoopInterval()
        {
            hasLoopInterval = false;
            loopStartSec = 0f;
            loopEndSec = 0f;
            lastPlaybackTime = 0f;
            OfflineAudioMixer.ClearBgmLoopInterval();
        }

        public void SetVolume(float v)
        {
            EnsureSource();
            StopFade();
            down = false;
            fadeScale = 1f;
            logicalVolume = Mathf.Clamp01(v);
            ApplyVolumeUI(logicalVolume);
            ApplyEffectiveVolume();
        }

        public void SetFadeScale(float scale)
        {
            EnsureSource();
            fadeScale = Mathf.Clamp01(scale);
            ApplyEffectiveVolume();
        }

        public void ApplyEffectiveVolume()
        {
            EnsureSource();
            if (bgm == null) return;
            bgm.volume = SoundFactory.ComputeEffectiveBgmGain(logicalVolume * fadeScale);
            OfflineAudioMixer.SetBgmEffectiveGain(bgm.volume);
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
            EnsureSource();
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
            EnsureSource();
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
            EnsureSource();
            StopFade();
            ov = logicalVolume * fadeScale;
            fadeScale = 1f;
            downTime = 0f;
            down = true;
        }
    }
}

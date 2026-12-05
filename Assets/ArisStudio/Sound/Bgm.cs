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

        private bool down;
        private float downTime;
        private const float ChangeDownTime = 1;
        private float ov;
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

        public float CurrentVolume
        {
            get
            {
                EnsureSource();
                return bgm != null ? bgm.volume : 0f;
            }
        }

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

        private void Update()
        {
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
                bgm.volume = 0;
                down = false;
            }
            else
            {
                bgm.volume = (1f - Mathf.Clamp01(downTime / ChangeDownTime)) * ov;
            }
        }

        public void SetBgm(AudioClip ac)
        {
            EnsureSource();
            StopFade();
            down = false;
            ClearLoopInterval();
            bgm.clip = ac;
            bgm.loop = true;
            lastPlaybackTime = 0f;
            bgm.Play();
        }

        public void PlayClipAtTime(AudioClip clip, float startTime, float volume)
        {
            EnsureSource();
            if (bgm == null || clip == null) return;
            StopFade();
            down = false;
            ClearLoopInterval();
            bgm.clip = clip;
            bgm.loop = true;
            var clampedTime = Mathf.Clamp(startTime, 0f, Mathf.Max(0f, clip.length - 0.05f));
            bgm.time = clampedTime;
            lastPlaybackTime = clampedTime;
            var clampedVol = Mathf.Clamp01(volume);
            bgm.volume = clampedVol;
            ApplyVolumeUI(clampedVol);
            bgm.Play();
        }

        public void Play()
        {
            EnsureSource();
            bgm.Play();
        }

        public void Pause()
        {
            EnsureSource();
            bgm.Pause();
        }

        public void Stop()
        {
            EnsureSource();
            StopFade();
            down = false;
            lastPlaybackTime = 0f;
            bgm.Stop();
        }

        public void Loop()
        {
            EnsureSource();
            bgm.loop = true;
        }

        public void Once()
        {
            EnsureSource();
            ClearLoopInterval();
            bgm.loop = false;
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

            return true;
        }

        public void ClearLoopInterval()
        {
            hasLoopInterval = false;
            loopStartSec = 0f;
            loopEndSec = 0f;
            lastPlaybackTime = 0f;
        }

        public void SetVolume(float v)
        {
            EnsureSource();
            StopFade();
            down = false;
            v = Mathf.Clamp01(v);
            ApplyVolumeUI(v);
            bgm.volume = v;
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
            var vTmp = vSlider != null ? Mathf.Clamp01(vSlider.value / 10f) : bgm.volume;
            if (vText != null) vText.text = $"{vTmp:F1} v";
            bgm.volume = vTmp;

            if (saveToPrefs)
            {
                PlayerPrefs.SetFloat(BgmVolumePrefKey, vTmp);
                PlayerPrefs.Save();
            }
        }

        private void RestoreSavedVolume()
        {
            if (!PlayerPrefs.HasKey(BgmVolumePrefKey)) return;

            isRestoring = true;
            try
            {
                SetVolume(PlayerPrefs.GetFloat(BgmVolumePrefKey));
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
            var startVol = bgm.volume;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                var vol = Mathf.Lerp(startVol, targetVol, t);
                bgm.volume = vol;
                ApplyVolumeUI(vol);
                yield return null;
            }

            bgm.volume = targetVol;
            ApplyVolumeUI(targetVol);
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
            ov = bgm.volume;
            downTime = 0f;
            down = true;
        }
    }
}

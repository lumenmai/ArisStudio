using System;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio.Sound
{
    public class Voice : MonoBehaviour
    {
        private const string VoiceVolumePrefKey = "ArisStudio.VoiceVolume";

        public Slider vSlider;
        public Text vText;

        private AudioSource voice;
        private float volume = 1f;
        private bool loopEnabled;
        private bool isPaused;
        private bool isRestoring;

        public bool IsPlaying => OfflineAudioMixer.IsRecording
            ? OfflineAudioMixer.IsVoicePlaying
            : (voice != null && voice.isPlaying);
        public bool IsPaused => isPaused;
        public bool IsLooping => loopEnabled || (voice != null && voice.loop);
        public float CurrentVolume => volume;
        public event Action OnEffectiveVolumeChanged;

        private void Awake()
        {
            EnsureSource();
            RestoreSavedVolume();
        }

        private void EnsureSource()
        {
            if (voice != null) return;
            voice = GetComponent<AudioSource>();
            if (voice == null)
            {
                voice = gameObject.AddComponent<AudioSource>();
            }

            voice.playOnAwake = false;
            voice.loop = loopEnabled;
            voice.volume = SoundFactory.ComputeEffectiveVoiceGain(volume);
        }

        public void ResetState()
        {
            EnsureSource();
            voice.Stop();
            voice.clip = null;
            loopEnabled = false;
            isPaused = false;
            voice.loop = false;
            volume = userBaselineVolume;
            ApplyVolumeUI(volume);
            ApplyEffectiveVolume();
        }

        private float userBaselineVolume = 1f;

        public void SetVoice(AudioClip ac)
        {
            if (ac == null) return;
            EnsureSource();
            voice.Stop();
            voice.clip = ac;
            voice.loop = loopEnabled;
            ApplyEffectiveVolume();
            isPaused = false;
            voice.Play();
            OfflineAudioMixer.SetVoice(ac, loopEnabled, voice.volume);
        }

        public void Play()
        {
            EnsureSource();
            var wasPaused = isPaused;
            isPaused = false;
            if (voice.clip != null && !voice.isPlaying)
            {
                if (wasPaused) voice.UnPause();
                else voice.Play();
            }
            OfflineAudioMixer.PlayVoice();
        }

        public void Pause()
        {
            EnsureSource();
            if (IsPlaying)
            {
                if (voice.isPlaying) voice.Pause();
                isPaused = true;
            }
            OfflineAudioMixer.PauseVoice();
        }

        public void Stop()
        {
            EnsureSource();
            isPaused = false;
            voice.Stop();
            OfflineAudioMixer.StopVoice();
        }

        public void StopNonLoopingVoice()
        {
            if (!IsLooping)
            {
                Stop();
            }
        }

        public void DetachClipIfMatches(AudioClip clip)
        {
            if (clip == null || voice == null) return;
            if (ReferenceEquals(voice.clip, clip))
            {
                Stop();
                voice.clip = null;
            }
        }

        public void Loop()
        {
            loopEnabled = true;
            EnsureSource();
            voice.loop = true;
            OfflineAudioMixer.SetVoiceLoop(true);
        }

        public void Once()
        {
            loopEnabled = false;
            EnsureSource();
            voice.loop = false;
            OfflineAudioMixer.SetVoiceLoop(false);
        }

        public void SetVolume(float v)
        {
            volume = Mathf.Clamp01(v);
            EnsureSource();
            ApplyEffectiveVolume();
        }

        public void ResetToDefaultVolume(float defaultVolume)
        {
            EnsureSource();
            volume = Mathf.Clamp01(defaultVolume);
            userBaselineVolume = volume;
            ApplyVolumeUI(volume);
            ApplyEffectiveVolume();
        }

        public void BindUI(Slider slider, Text text)
        {
            vSlider = slider;
            vText = text;
            isRestoring = true;
            try
            {
                ApplyVolumeUI(volume);
                ApplyEffectiveVolume();
            }
            finally
            {
                isRestoring = false;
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

        public void ApplyEffectiveVolume()
        {
            EnsureSource();
            if (voice == null) return;
            voice.volume = SoundFactory.ComputeEffectiveVoiceGain(volume);
            OfflineAudioMixer.SetVoiceEffectiveGain(voice.volume);
            OnEffectiveVolumeChanged?.Invoke();
        }

        private void ApplySliderVolume(bool saveToPrefs)
        {
            EnsureSource();
            if (vSlider != null)
            {
                volume = Mathf.Clamp01(vSlider.value / 10f);
            }
            if (vText != null) vText.text = $"{volume:F1} v";
            ApplyEffectiveVolume();

            if (saveToPrefs)
            {
                userBaselineVolume = volume;
                PlayerPrefs.SetFloat(VoiceVolumePrefKey, volume);
                PlayerPrefs.Save();
            }
        }

        private void RestoreSavedVolume()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(VoiceVolumePrefKey))
                {
                    volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VoiceVolumePrefKey));
                }
                else if (vSlider != null)
                {
                    volume = Mathf.Clamp01(vSlider.value / 10f);
                }
                else
                {
                    volume = 1f;
                }

                userBaselineVolume = volume;
                ApplyVolumeUI(volume);
                ApplyEffectiveVolume();
            }
            finally
            {
                isRestoring = false;
            }
        }

        private void ApplyVolumeUI(float v)
        {
            if (vSlider != null) vSlider.SetValueWithoutNotify(Mathf.Round(v * 10f));
            if (vText != null) vText.text = $"{v:F1} v";
        }
    }
}

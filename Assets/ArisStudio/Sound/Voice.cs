using UnityEngine;

namespace ArisStudio.Sound
{
    public class Voice : MonoBehaviour
    {
        private AudioSource voice;
        private float volume = 1f;
        private bool loopEnabled;

        private void Awake()
        {
            EnsureSource();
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
            voice.volume = volume;
        }

        public void ResetState()
        {
            EnsureSource();
            voice.Stop();
            voice.clip = null;
            loopEnabled = false;
            voice.loop = false;
            volume = 1f;
            voice.volume = volume;
        }

        public void SetVoice(AudioClip ac)
        {
            if (ac == null) return;
            EnsureSource();
            voice.Stop();
            voice.clip = ac;
            voice.loop = loopEnabled;
            voice.volume = volume;
            voice.Play();
        }

        public void Play()
        {
            EnsureSource();
            if (voice.clip != null && !voice.isPlaying)
            {
                voice.Play();
            }
        }

        public void Pause()
        {
            EnsureSource();
            voice.Pause();
        }

        public void Stop()
        {
            EnsureSource();
            voice.Stop();
        }

        public void Loop()
        {
            loopEnabled = true;
            EnsureSource();
            voice.loop = true;
        }

        public void Once()
        {
            loopEnabled = false;
            EnsureSource();
            voice.loop = false;
        }

        public void SetVolume(float v)
        {
            volume = Mathf.Clamp01(v);
            EnsureSource();
            voice.volume = volume;
        }
    }
}

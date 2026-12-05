using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class OldEmoticonScript : MonoBehaviour
    {
        private struct EmotionAlias
        {
            public readonly string ChildName;
            public readonly string AudioResourceName;

            public EmotionAlias(string childName, string audioResourceName)
            {
                ChildName = childName;
                AudioResourceName = audioResourceName;
            }
        }

        private const string RuntimeZzzKey = "__RuntimeZzz";
        private const float ZzzDuration = 1.4f;

        private static readonly Dictionary<string, EmotionAlias> AliasMap =
            new Dictionary<string, EmotionAlias>(StringComparer.OrdinalIgnoreCase)
            {
                { "Zzz", new EmotionAlias(RuntimeZzzKey, null) },

                { "Angry", new EmotionAlias("Aggro", "SFX_Emoticon_Motion_Angry") },
                { "Motion_Angry", new EmotionAlias("Aggro", "SFX_Emoticon_Motion_Angry") },
                { "AngryNew", new EmotionAlias("Aggro", "SFX_Emoticon_Motion_Angry") },
                { "SFX_Emoticon_Motion_Angry", new EmotionAlias("Aggro", "SFX_Emoticon_Motion_Angry") },

                { "Dot", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Dot") },
                { "Motion_Dot", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Dot") },
                { "DotNew", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Dot") },
                { "SFX_Emoticon_Motion_Dot", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Dot") },

                { "Exclaim", new EmotionAlias("E", "SFX_Emoticon_Motion_Exclaim") },
                { "Motion_Exclaim", new EmotionAlias("E", "SFX_Emoticon_Motion_Exclaim") },
                { "ExclaimNew", new EmotionAlias("E", "SFX_Emoticon_Motion_Exclaim") },
                { "SFX_Emoticon_Motion_Exclaim", new EmotionAlias("E", "SFX_Emoticon_Motion_Exclaim") },

                { "Music", new EmotionAlias("Note", "SFX_Emoticon_Motion_Music") },
                { "Motion_Music", new EmotionAlias("Note", "SFX_Emoticon_Motion_Music") },
                { "MusicNew", new EmotionAlias("Note", "SFX_Emoticon_Motion_Music") },
                { "SFX_Emoticon_Motion_Music", new EmotionAlias("Note", "SFX_Emoticon_Motion_Music") },

                { "Question", new EmotionAlias("Q", "SFX_Emoticon_Motion_Question") },
                { "Motion_Question", new EmotionAlias("Q", "SFX_Emoticon_Motion_Question") },
                { "QuestionNew", new EmotionAlias("Q", "SFX_Emoticon_Motion_Question") },
                { "SFX_Emoticon_Motion_Question", new EmotionAlias("Q", "SFX_Emoticon_Motion_Question") },

                { "Respond", new EmotionAlias("Idea", "SFX_Emoticon_Motion_Respond") },
                { "Motion_Respond", new EmotionAlias("Idea", "SFX_Emoticon_Motion_Respond") },
                { "RespondNew", new EmotionAlias("Idea", "SFX_Emoticon_Motion_Respond") },
                { "SFX_Emoticon_Motion_Respond", new EmotionAlias("Idea", "SFX_Emoticon_Motion_Respond") },

                { "Surprise", new EmotionAlias("EQ", "SFX_Emoticon_Motion_Surprise") },
                { "Motion_Surprise", new EmotionAlias("EQ", "SFX_Emoticon_Motion_Surprise") },
                { "SurpriseNew", new EmotionAlias("EQ", "SFX_Emoticon_Motion_Surprise") },
                { "SFX_Emoticon_Motion_Surprise", new EmotionAlias("EQ", "SFX_Emoticon_Motion_Surprise") },

                { "Upset", new EmotionAlias("Sad", "SFX_Emoticon_Motion_Upset") },
                { "Motion_Upset", new EmotionAlias("Sad", "SFX_Emoticon_Motion_Upset") },
                { "UpsetNew", new EmotionAlias("Sad", "SFX_Emoticon_Motion_Upset") },
                { "SFX_Emoticon_Motion_Upset", new EmotionAlias("Sad", "SFX_Emoticon_Motion_Upset") },

                { "ChatNew", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Chat") },
                { "Motion_Chat", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Chat") },
                { "SFX_Emoticon_Motion_Chat", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Chat") },

                { "HeartNew", new EmotionAlias("Heart", "SFX_Emoticon_Motion_Heart") },
                { "Motion_Heart", new EmotionAlias("Heart", "SFX_Emoticon_Motion_Heart") },
                { "SFX_Emoticon_Motion_Heart", new EmotionAlias("Heart", "SFX_Emoticon_Motion_Heart") },

                { "ShyNew", new EmotionAlias("Shy", "SFX_Emoticon_Motion_Shy") },
                { "Motion_Shy", new EmotionAlias("Shy", "SFX_Emoticon_Motion_Shy") },
                { "SFX_Emoticon_Motion_Shy", new EmotionAlias("Shy", "SFX_Emoticon_Motion_Shy") },

                { "SweatNew", new EmotionAlias("Sweat", "SFX_Emoticon_Motion_Sweat") },
                { "Motion_Sweat", new EmotionAlias("Sweat", "SFX_Emoticon_Motion_Sweat") },
                { "SFX_Emoticon_Motion_Sweat", new EmotionAlias("Sweat", "SFX_Emoticon_Motion_Sweat") },

                { "TwinkleNew", new EmotionAlias("Twinkle", "SFX_Emoticon_Motion_Twinkle") },
                { "Motion_Twinkle", new EmotionAlias("Twinkle", "SFX_Emoticon_Motion_Twinkle") },
                { "SFX_Emoticon_Motion_Twinkle", new EmotionAlias("Twinkle", "SFX_Emoticon_Motion_Twinkle") },
                { "Sparkle", new EmotionAlias("Twinkle", "SFX_Emoticon_Motion_Twinkle") },
            };

        private static readonly Dictionary<string, Vector2> EmotionTargetLocalPos =
            new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase)
            {
                { "E", new Vector2(-2.54f, 16.27f) },
                { "Q", new Vector2(-2.67f, 14.14f) },
                { "Twinkle", new Vector2(-3.80f, 15.02f) },
                { "Heart", new Vector2(-4.20f, 16.00f) },
                { "Sweat", new Vector2(-2.67f, 15.02f) },
                { "Aggro", new Vector2(-2.20f, 14.39f) },
                { "Sad", new Vector2(-2.67f, 15.02f) },
                { "Shy", new Vector2(-3.53f, 15.45f) },
                { "Idea", new Vector2(-3.73f, 15.45f) },
                { "Note", new Vector2(-3.60f, 15.02f) },
                { "Chat", new Vector2(-2.90f, 14.20f) },
                { "EQ", new Vector2(-3.75f, 15.15f) },
                { RuntimeZzzKey, new Vector2(-2.34f, 13.76f) },
                { "Zzz", new Vector2(-2.34f, 13.76f) },
            };

        private static readonly Dictionary<string, AudioClip> CachedClips = new Dictionary<string, AudioClip>();
        private static Sprite cachedZzzSprite;

        private GameObject gm;
        private Animator anim;
        private bool playing;
        private string animName;

        private AudioSource overrideAudioSource;
        private AudioSource disabledLegacyAudio;
        private GameObject zzzObject;
        private SpriteRenderer zzzRenderer;
        private Coroutine zzzCoroutine;

        public void EmoPlay(string emoticon)
        {
            if (string.IsNullOrEmpty(emoticon)) return;

            StopCurrentEmotion();
            if (!gameObject.activeInHierarchy) return;

            var targetChildName = emoticon;
            string audioResourceName = null;

            if (AliasMap.TryGetValue(emoticon, out var alias))
            {
                targetChildName = alias.ChildName;
                audioResourceName = alias.AudioResourceName;
            }

            if (targetChildName == RuntimeZzzKey)
            {
                PlayRuntimeZzz();
                return;
            }

            var targetTf = transform.Find(targetChildName);
            if (targetTf == null)
            {
                for (int i = 0; i < transform.childCount; i++)
                {
                    var child = transform.GetChild(i);
                    if (child.name.Equals(targetChildName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetTf = child;
                        targetChildName = child.name;
                        break;
                    }
                }
            }

            if (targetTf == null)
            {
                Debug.LogWarning($"[OldEmoticonScript] Emoticon not found: {emoticon}");
                return;
            }

            ApplyEmotionLocalPosition(targetChildName, targetTf.localPosition);

            animName = targetChildName;
            gm = targetTf.gameObject;
            anim = gm.GetComponent<Animator>();

            AudioClip overrideClip = null;
            if (!string.IsNullOrEmpty(audioResourceName))
            {
                overrideClip = LoadCachedClip(audioResourceName);
            }

            var legacyAudio = gm.GetComponent<AudioSource>();
            if (overrideClip != null)
            {
                if (legacyAudio != null)
                {
                    legacyAudio.enabled = false;
                    disabledLegacyAudio = legacyAudio;
                }

                gm.SetActive(true);
                EnsureOverrideAudioSource();
                if (CanPlayAudioSource(overrideAudioSource))
                {
                    overrideAudioSource.PlayOneShot(overrideClip);
                }
            }
            else
            {
                if (legacyAudio != null)
                {
                    legacyAudio.enabled = true;
                }

                gm.SetActive(true);
            }

            playing = true;
        }

        private void ApplyEmotionLocalPosition(string emotionKey, Vector3 childLocalPos)
        {
            if (!EmotionTargetLocalPos.TryGetValue(emotionKey, out var target)) return;

            var scale = transform.localScale;
            transform.localPosition = new Vector3(
                target.x - childLocalPos.x * scale.x,
                target.y - childLocalPos.y * scale.y,
                -1f);
        }

        private static bool CanPlayAudioSource(AudioSource audioSource)
        {
            return audioSource != null && audioSource.enabled && audioSource.gameObject.activeInHierarchy;
        }

        private void Update()
        {
            if (!playing || anim == null) return;
            var animTmp = anim.GetCurrentAnimatorStateInfo(0);

            if (!(animTmp.normalizedTime > 0.99f) || !animTmp.IsName(animName)) return;
            gm.SetActive(false);
            RestoreDisabledLegacyAudio();
            playing = false;
        }

        private void OnDisable()
        {
            StopCurrentEmotion();
        }

        private void StopCurrentEmotion()
        {
            if (zzzCoroutine != null)
            {
                StopCoroutine(zzzCoroutine);
                zzzCoroutine = null;
            }

            if (zzzObject != null && zzzObject.activeSelf)
            {
                zzzObject.SetActive(false);
            }

            if (overrideAudioSource != null && overrideAudioSource.isPlaying)
            {
                overrideAudioSource.Stop();
            }

            if (gm != null && gm.activeSelf)
            {
                gm.SetActive(false);
            }

            RestoreDisabledLegacyAudio();
            playing = false;
        }

        private void RestoreDisabledLegacyAudio()
        {
            if (disabledLegacyAudio != null)
            {
                disabledLegacyAudio.enabled = true;
                disabledLegacyAudio = null;
            }
        }

        private void EnsureOverrideAudioSource()
        {
            if (overrideAudioSource != null) return;

            overrideAudioSource = GetComponent<AudioSource>();
            if (overrideAudioSource == null)
            {
                overrideAudioSource = gameObject.AddComponent<AudioSource>();
            }
            overrideAudioSource.playOnAwake = false;
            overrideAudioSource.loop = false;
            overrideAudioSource.spatialBlend = 0f;
        }

        private static AudioClip LoadCachedClip(string resourceName)
        {
            if (!CachedClips.TryGetValue(resourceName, out var clip) || clip == null)
            {
                clip = Resources.Load<AudioClip>(resourceName);
                CachedClips[resourceName] = clip;
            }
            return clip;
        }

        private void PlayRuntimeZzz()
        {
            if (!gameObject.activeInHierarchy) return;

            EnsureZzzObject();
            if (zzzRenderer == null || zzzRenderer.sprite == null)
            {
                Debug.LogWarning("[OldEmoticonScript] Zzz sprite not found in Resources/Zzz.");
                return;
            }

            ApplyEmotionLocalPosition(RuntimeZzzKey, Vector3.zero);
            zzzObject.SetActive(true);
            zzzCoroutine = StartCoroutine(PlayZzzRoutine());
        }

        private void EnsureZzzObject()
        {
            if (cachedZzzSprite == null)
            {
                cachedZzzSprite = Resources.Load<Sprite>("Zzz");
            }

            if (zzzObject == null)
            {
                zzzObject = new GameObject("Zzz");
                zzzObject.transform.SetParent(transform, false);
                zzzRenderer = zzzObject.AddComponent<SpriteRenderer>();
                zzzRenderer.sortingOrder = 1;
            }

            if (zzzRenderer.sprite == null && cachedZzzSprite != null)
            {
                zzzRenderer.sprite = cachedZzzSprite;
            }
        }

        private IEnumerator PlayZzzRoutine()
        {
            var tf = zzzObject.transform;
            var startPos = new Vector3(0.2f, -0.25f, 0f);
            var endPos = new Vector3(0.95f, 0.75f, 0f);
            var elapsed = 0f;

            while (elapsed < ZzzDuration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / ZzzDuration);

                // Gentle diagonal drift with subtle horizontal sway.
                var pos = Vector3.Lerp(startPos, endPos, t);
                pos.x += Mathf.Sin(t * Mathf.PI * 2f) * 0.08f;
                tf.localPosition = pos;
                tf.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(t * Mathf.PI * 2f) * 8f);

                // Pop-in scale, then hold steady.
                var scale = t < 0.15f
                    ? Mathf.Lerp(0.45f, 1.08f, t / 0.15f)
                    : t < 0.25f
                        ? Mathf.Lerp(1.08f, 1.0f, (t - 0.15f) / 0.10f)
                        : 1.0f;
                tf.localScale = new Vector3(scale, scale, 1f);

                // Smooth fade in and fade out.
                var alpha = t < 0.15f
                    ? Mathf.Lerp(0f, 1f, t / 0.15f)
                    : t > 0.7f
                        ? Mathf.Lerp(1f, 0f, (t - 0.7f) / 0.3f)
                        : 1f;
                zzzRenderer.color = new Color(1f, 1f, 1f, alpha);

                yield return null;
            }

            zzzObject.SetActive(false);
            zzzCoroutine = null;
        }
    }
}
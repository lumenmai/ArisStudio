using UnityEngine;

namespace ArisStudio.Spr
{
    public class OldSprEmotion : MonoBehaviour
    {
        private static readonly Vector3 DefaultEmotionLocalPos = new Vector3(-3.5f, 15.0f, -1f);
        private GameObject emo;

        private void EnsureEmotionObject()
        {
            if (emo == null)
            {
                var emoTf = transform.Find("Emotion");
                if (emoTf != null)
                {
                    emo = emoTf.gameObject;
                }
            }
        }

        public void InitEmoticon()
        {
            EnsureEmotionObject();
            if (emo == null) return;
            emo.transform.localPosition = DefaultEmotionLocalPos;
        }

        public void InitEmoticon(float scale)
        {
            EnsureEmotionObject();
            if (emo == null) return;
            emo.transform.localPosition = DefaultEmotionLocalPos;
            emo.transform.localScale = new Vector3(emo.transform.localScale.x / scale, emo.transform.localScale.y / scale, scale);
        }

        public void PlayEmoticon(string emoticon)
        {
            if (!gameObject.activeInHierarchy) return;
            EnsureEmotionObject();
            if (emo == null || !emo.activeInHierarchy) return;
            var emoScript = emo.GetComponent<OldEmoticonScript>();
            if (emoScript != null)
            {
                emoScript.EmoPlay(emoticon);
            }
        }
    }
}
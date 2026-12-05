using UnityEngine;

namespace ArisStudio.Spr
{
    public class OldSprEmotion : MonoBehaviour
    {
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
            emo.transform.position = new Vector3(-3.5f, 16, -1);
        }

        public void InitEmoticon(float scale)
        {
            EnsureEmotionObject();
            if (emo == null) return;
            emo.transform.position = new Vector3(-3.5f, 16, -1);
            emo.transform.localScale = new Vector3(emo.transform.localScale.x / scale, emo.transform.localScale.y / scale, scale);
        }

        public void PlayEmoticon(string emoticon)
        {
            EnsureEmotionObject();
            if (emo == null) return;
            emo.GetComponent<OldEmoticonScript>().EmoPlay(emoticon);
        }
    }
}
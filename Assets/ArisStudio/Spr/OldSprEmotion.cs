using UnityEngine;

namespace ArisStudio.Spr
{
    public class OldSprEmotion : MonoBehaviour
    {
        // Official 2960x1665 (FitWidth) 16:9 scenario coordinate conversion:
        // Main Camera orthoSize = 10 -> visible height = 20 wu = 1665 NGUI px.
        private const float OfficialWuPerPx = 20f / 1665f;
        private const float OfficialSlotPivotWorldY = 10.8f;
        private const float OfficialEmoticonOffsetPxX = -257f;
        private const float OfficialEmoticonOffsetPxY = 388f;
        private const float OfficialEmoticonLocalZ = -1f;

        // Relative to SprBase origin (0, 0, 0), where screen center is at local Y = SlotPivotWorldY (10.8):
        // Front row (SlotScale=1, CloseUp=1): world = (slotX - 3.087087, 15.460661, z - 1).
        // Back row (SlotScale=0.8), CloseUp (1.2x), and SprAnimation scale/rotate around SlotPivotWorldY automatically.
        private static readonly Vector3 OfficialEmoticonLocalPos = new Vector3(
            OfficialEmoticonOffsetPxX * OfficialWuPerPx,
            OfficialSlotPivotWorldY + OfficialEmoticonOffsetPxY * OfficialWuPerPx,
            OfficialEmoticonLocalZ);

        // Sprites are authored at 100 PPU (1 px = 0.01 local wu), so scaling Emotion by 100 * WuPerPx
        // makes 1 NGUI pixel equal exactly WuPerPx = 20 / 1665 world units.
        private static readonly Vector3 OfficialEmoticonLocalScale = new Vector3(
            100f * OfficialWuPerPx,
            100f * OfficialWuPerPx,
            1f);

        private GameObject emo;

        private void EnsureEmotionObject()
        {
            if (emo == null)
            {
                var emoTf = transform.Find("Emotion");
                if (emoTf == null && transform.parent != null)
                {
                    emoTf = transform.parent.Find("Emotion");
                }
                if (emoTf != null)
                {
                    emo = emoTf.gameObject;
                }
            }

            if (emo == null) return;

            // Reparent Emotion from SprObject to SprBase (transform.parent) so it follows slot/closeup/action
            // transforms without being affected by SprObject.localPosition or static Char localScale.
            var sprBaseTf = transform.parent;
            if (sprBaseTf != null && emo.transform.parent != sprBaseTf)
            {
                emo.transform.SetParent(sprBaseTf, false);
            }
        }

        private void ApplyOfficialEmoticonTransform()
        {
            if (emo == null) return;

            var sprBaseTf = transform.parent;
            if (sprBaseTf != null && emo.transform.parent == sprBaseTf)
            {
                emo.transform.localPosition = OfficialEmoticonLocalPos;
                emo.transform.localRotation = Quaternion.identity;
                emo.transform.localScale = OfficialEmoticonLocalScale;
                return;
            }

            // Fallback when SprObject has no parent SprBase.
            var ls = transform.localScale;
            var invX = Mathf.Abs(ls.x) > 1e-4f ? 1f / ls.x : 1f;
            var invY = Mathf.Abs(ls.y) > 1e-4f ? 1f / ls.y : 1f;
            var lp = transform.localPosition;
            emo.transform.localPosition = new Vector3(
                (OfficialEmoticonLocalPos.x - lp.x) * invX,
                (OfficialEmoticonLocalPos.y - lp.y) * invY,
                OfficialEmoticonLocalZ);
            emo.transform.localRotation = Quaternion.identity;
            emo.transform.localScale = new Vector3(
                OfficialEmoticonLocalScale.x * invX,
                OfficialEmoticonLocalScale.y * invY,
                1f);
        }

        private void OnEnable()
        {
            if (emo != null && emo.transform.parent == transform.parent && !emo.activeSelf)
            {
                emo.SetActive(true);
            }
        }

        private void OnDisable()
        {
            if (emo == null) return;
            var emoScript = emo.GetComponent<OldEmoticonScript>();
            if (emoScript != null)
            {
                emoScript.StopAndHide();
            }
            if (emo.transform.parent == transform.parent && emo.activeSelf)
            {
                emo.SetActive(false);
            }
        }

        public void InitEmoticon()
        {
            EnsureEmotionObject();
            if (emo == null) return;
            ApplyOfficialEmoticonTransform();
        }

        public void InitEmoticon(float scale)
        {
            // Emotion is reparented onto SprBase and therefore decoupled from static Char localScale.
            InitEmoticon();
        }

        public void PlayEmoticon(string emoticon)
        {
            if (!gameObject.activeInHierarchy) return;
            EnsureEmotionObject();
            if (emo == null) return;
            ApplyOfficialEmoticonTransform();
            if (!emo.activeSelf)
            {
                emo.SetActive(true);
            }
            if (!emo.activeInHierarchy) return;
            var emoScript = emo.GetComponent<OldEmoticonScript>();
            if (emoScript != null)
            {
                emoScript.EmoPlay(emoticon);
            }
        }
    }
}

using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ArisStudio
{
    public class SettingMenu : MonoBehaviour
    {
        public GameObject settingArea;
        private SoundFactory soundFactory;

        private void Start()
        {
            ResolveSoundFactory();
            AttachAutoClickSfx("Auto/Default");
            AttachAutoClickSfx("Auto/Select");
        }

        public void ChangeMenuState()
        {
            ResolveSoundFactory()?.PlayUiClickSfx();
            settingArea.SetActive(!settingArea.activeSelf);
        }

        public void Change2Preview()
        {
            Screen.SetResolution(512, 256, false);
            SceneManager.LoadScene("Preview");
        }

        private SoundFactory ResolveSoundFactory()
        {
            if (soundFactory == null)
            {
                soundFactory = FindObjectOfType<SoundFactory>(true);
            }

            return soundFactory;
        }

        private void AttachAutoClickSfx(string childPath)
        {
            var child = transform.Find(childPath);
            var button = child != null ? child.GetComponent<Button>() : null;
            if (button != null)
            {
                button.onClick.AddListener(() => ResolveSoundFactory()?.PlayUiClickSfx());
            }
        }
    }
}
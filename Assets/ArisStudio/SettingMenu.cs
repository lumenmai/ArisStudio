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
        private OfficialTopBarPopup topBarPopup;

        private void Start()
        {
            ResolveSoundFactory();
            AttachAutoClickSfx("Auto/Default");
            AttachAutoClickSfx("Auto/Select");
            EnsureTopBarPopup();
        }

        public void ChangeMenuState()
        {
            if (VideoExportController.IsActive) return;
            ResolveSoundFactory()?.PlayUiClickSfx();
            var popup = EnsureTopBarPopup();

            if (settingArea != null && settingArea.activeSelf)
            {
                settingArea.SetActive(false);
                popup?.CloseMenuPopup();
                return;
            }

            if (popup != null)
            {
                popup.ToggleMenuPopup();
            }
            else if (settingArea != null)
            {
                settingArea.SetActive(!settingArea.activeSelf);
            }
        }

        private OfficialTopBarPopup EnsureTopBarPopup()
        {
            if (topBarPopup == null)
            {
                topBarPopup = GetComponent<OfficialTopBarPopup>() ?? gameObject.AddComponent<OfficialTopBarPopup>();
            }

            topBarPopup.Initialize(this, settingArea);
            return topBarPopup;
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
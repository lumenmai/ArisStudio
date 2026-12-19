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
            var mc = FindObjectOfType<MainControl>(true);
            var popup = EnsureTopBarPopup();

            if (settingArea != null && settingArea.activeSelf)
            {
                settingArea.SetActive(false);
                popup?.CloseMenuPopup();
                return;
            }

            // After an ending holds the black overlay without restoring AUTO/MENU,
            // pressing M opens SettingArea directly above End so the user can load another script or exit.
            if (settingArea != null && mc != null && mc.IsEndingOverlayActive)
            {
                popup?.CloseMenuPopup();
                var endParent = mc.EndingOverlayContainer;
                if (endParent != null && settingArea.transform.parent == endParent.parent &&
                    settingArea.transform.GetSiblingIndex() < endParent.GetSiblingIndex())
                {
                    settingArea.transform.SetSiblingIndex(endParent.GetSiblingIndex());
                }
                settingArea.SetActive(true);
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
            var mc = FindObjectOfType<MainControl>(true);
            if (topBarPopup == null)
            {
                var host = mc != null ? mc.gameObject : gameObject;
                topBarPopup = host.GetComponent<OfficialTopBarPopup>()
                              ?? GetComponent<OfficialTopBarPopup>()
                              ?? host.AddComponent<OfficialTopBarPopup>();
            }

            topBarPopup.Initialize(this, settingArea, mc);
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
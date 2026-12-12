using System.Collections;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Core;
using ArisStudio.Spr;
using Spine.Unity;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace StatePreview
{
    public class PreSpr : MonoBehaviour
    {
        public Text stateText;

        public GameObject sprBaseGo;
        public Material defMaterial;
        public InputField sprNameInputField;

        private string sprGoName;

        private const float SprScale = 0.015f;
        private string sprDataPath;
        private SkeletonAnimation skeletonAnimation;

        private string cutDataPath;

        private List<Texture2D> cutTextures = new List<Texture2D>();

        private void Start()
        {
            RuntimeFontResolver.Reload();
            ArisStudio.TextArea.ApplyChineseReferenceToScene();
            var rootPath = Directory.GetParent(Application.dataPath).ToString();
            var localDataPath = Path.Combine(rootPath, "Data");
            sprDataPath = Path.Combine(localDataPath, "Spr");

            cutDataPath = Path.Combine(localDataPath, "Cut");
            if (Directory.Exists(cutDataPath) == false)
            {
                Directory.CreateDirectory(cutDataPath);
            }
        }

        private void OnDestroy() => RuntimeFontResolver.Release();

        public void ReturnArisStudio()
        {
            Screen.SetResolution(1280, 720, false);
            SceneManager.LoadScene("ArisStudio");
        }

        public void GenSpr()
        {
            cutTextures.Clear();
            StartCoroutine(GenPng());
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator GenPng()
        {
            var anim = skeletonAnimation.Skeleton.Data.Animations;
            foreach (var a in anim)
            {
                stateText.text = a.Name;
                skeletonAnimation.AnimationState.SetAnimation(0, a, false);
                yield return new WaitForEndOfFrame();
                var tex = new Texture2D(256, 256, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(Vector2.zero, new Vector2(256, 256)), 0, 0);
                tex.Apply();

                cutTextures.Add(tex);
            }

            // 拼接图片 6列
            var cutTexture = new Texture2D(256 * 6, 256 * (cutTextures.Count / 6 + 1), TextureFormat.RGBA32, false);
            for (var i = 0; i < cutTextures.Count; i++)
            {
                var x = i % 6;
                var y = i / 6;
                var rect = new Rect(x * 256, y * 256, 256, 256);
                cutTexture.SetPixels((int)rect.x, (int)rect.y, (int)rect.width, (int)rect.height, cutTextures[i].GetPixels());
            }

            cutTexture.Apply();

            var bytes = cutTexture.EncodeToPNG();
            var cutPath = Path.Combine(cutDataPath, $"{sprGoName}.png");
            File.WriteAllBytes(cutPath, bytes);
        }

        public void CreateSprGameObjectWithDef()
        {
            if (!string.IsNullOrEmpty(sprGoName))
            {
                Destroy(GameObject.Find(sprGoName));
            }

            StartCoroutine(LoadAndCreateSprGameObject(sprNameInputField.text, defMaterial));
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator LoadAndCreateSprGameObject(string sprName, Material stateMaterial)
        {
            var sprPath = Path.Combine(sprDataPath, sprName);
            SkeletonDataAsset sprSkeletonDataAsset = null;
            yield return SprFactory.LoadRuntimeSkeletonDataAsset(
                sprPath,
                sprName,
                stateMaterial,
                SprScale,
                asset => sprSkeletonDataAsset = asset);

            if (sprSkeletonDataAsset == null) yield break;

            sprGoName = sprName;

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = sprName;

            skeletonAnimation = SkeletonAnimation.AddToGameObject(sprBaseClone, sprSkeletonDataAsset);

            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            skeletonAnimation.gameObject.transform.position = new Vector3(-6, -16, 0);
        }
    }
}

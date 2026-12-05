using System;
using System.Collections;
using ArisStudio.Sound;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class End : MonoBehaviour
    {
        private const string StampSfxFileName = "UI_Stamp_ST_01.wav";
        private const float StampSfxDelaySeconds = 0.30f;
        private const float EndingBgmFadeDurationSeconds = 1.2f;

        public GameObject endFinish, endContinue;
        public Text endText;

        private SoundFactory soundFactory;
        private Coroutine stampSfxCoroutine;

        public void Configure(SoundFactory sf)
        {
            soundFactory = sf;
        }

        public void EndCommand(string endCommand)
        {
            if (string.IsNullOrWhiteSpace(endCommand)) return;

            ExtractFinishTextAndOutsideCommand(endCommand, out var finishTitle, out var outsideCommand);
            var tokens = outsideCommand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var keepBgm = false;
            var mute = false;
            for (var i = 2; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("keepbgm", StringComparison.OrdinalIgnoreCase))
                {
                    keepBgm = true;
                }
                else if (tokens[i].Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    mute = true;
                }
            }

            switch (tokens[1].ToLowerInvariant())
            {
                case "finish":
                    StopStampSfxCoroutine();
                    if (endContinue != null) endContinue.SetActive(false);
                    if (endText != null) endText.text = finishTitle;
                    if (endFinish != null) endFinish.SetActive(true);

                    if (!mute)
                    {
                        stampSfxCoroutine = StartCoroutine(PlayStampSfxAfterDelay(StampSfxDelaySeconds));
                    }

                    if (!keepBgm)
                    {
                        soundFactory?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
                        soundFactory?.StopVoice();
                    }
                    break;

                case "continue":
                    StopStampSfxCoroutine();
                    if (endFinish != null) endFinish.SetActive(false);
                    if (endContinue != null) endContinue.SetActive(true);

                    if (!keepBgm)
                    {
                        soundFactory?.FadeOutAndStopBgm(EndingBgmFadeDurationSeconds);
                    }
                    break;

                case "clear":
                    Clear();
                    break;
            }
        }

        public void Clear()
        {
            StopStampSfxCoroutine();
            if (endContinue != null) endContinue.SetActive(false);
            if (endFinish != null) endFinish.SetActive(false);
        }

        private static void ExtractFinishTextAndOutsideCommand(string endCommand, out string finishTitle, out string outsideCommand)
        {
            var firstTick = endCommand.IndexOf('`');
            if (firstTick < 0)
            {
                finishTitle = string.Empty;
                outsideCommand = endCommand;
                return;
            }

            var secondTick = endCommand.IndexOf('`', firstTick + 1);
            if (secondTick > firstTick)
            {
                finishTitle = endCommand.Substring(firstTick + 1, secondTick - firstTick - 1);
                outsideCommand = endCommand.Remove(firstTick, secondTick - firstTick + 1);
            }
            else
            {
                finishTitle = endCommand.Substring(firstTick + 1);
                outsideCommand = endCommand.Substring(0, firstTick);
            }
        }

        private void StopStampSfxCoroutine()
        {
            if (stampSfxCoroutine == null) return;
            StopCoroutine(stampSfxCoroutine);
            stampSfxCoroutine = null;
        }

        private IEnumerator PlayStampSfxAfterDelay(float delaySeconds)
        {
            if (delaySeconds > 0f)
            {
                yield return new WaitForSeconds(delaySeconds);
            }

            stampSfxCoroutine = null;
            soundFactory?.PlayOneShotSeFromData(StampSfxFileName, 1f);
        }
    }
}
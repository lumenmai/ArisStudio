using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class DebugConsole : MonoBehaviour
    {
        private const int MaxLogLines = 200;
        private const int MaxLogChars = 8000;

        public MainControl mainControl;

        public Text debugText, fpsText;
        public InputField consoleInputField;

        private readonly Queue<string> logLines = new Queue<string>();
        private int totalLogChars;

        private void Update()
        {
            if (fpsText == null) return;
            var dt = Time.unscaledDeltaTime;
            var fpsNow = dt > 0f ? 1f / dt : 0f;
            fpsText.text = $"{fpsNow:F2} FPS";
        }

        public void PrintLog(string debugMessage)
        {
            if (debugText == null) return;
            var line = debugMessage ?? string.Empty;
            logLines.Enqueue(line);
            totalLogChars += line.Length + 1;

            while (logLines.Count > MaxLogLines || (totalLogChars > MaxLogChars && logLines.Count > 1))
            {
                var dropped = logLines.Dequeue();
                totalLogChars -= dropped.Length + 1;
            }

            var sb = new StringBuilder(Math.Max(64, totalLogChars));
            foreach (var entry in logLines)
            {
                sb.Append(entry).Append('\n');
            }
            debugText.text = sb.ToString();
        }

        public void RunCommand()
        {
            consoleInputField.ActivateInputField();
            var sTmp = consoleInputField.text.Trim();
            if (sTmp == string.Empty) return;

            mainControl.PreLoad(sTmp);
            mainControl.RunText(sTmp);
            PrintLog($"> <color=cyan><b>{sTmp}</b></color>");
            consoleInputField.text = string.Empty;
        }
    }
}
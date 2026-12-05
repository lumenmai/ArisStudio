using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using RichText;
using UnityEngine;
using UnityEngine.UI;

namespace ArisStudio
{
    public class TextArea : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public MainControl mainControl;
        public Text tName, tGroup, tContent;
        public Slider sSlider;
        public Text tSlider;
        public Dropdown dDropdown;
        public Font defaultFont;
        public GameObject br;

        [Header("SelectButtonText")] public Text s1;
        public Text s21, s22, s31, s32, s33;

        private string tmpContent;

        private int currentPos;
        private float timer;
        private bool typing;
        private float typingInterval = 0.04f;

        private const string BuiltinRoundedFontResourceName = "ResourceHanRoundedCN-Medium";
        private const string TypingIntervalPrefKey = "ArisStudio.TypingInterval";
        private const string FontNamePrefKey = "ArisStudio.FontName";

        private Font activeFont;
        private Font builtinRoundedFont;
        private Font defaultDataFont;
        private string loadedDataFontPath;
        private bool isRestoring;
        private bool hasSavedUserFont;
        private SelectButton cachedSelectButton;
        private Banner cachedBanner;
        private Label cachedLabel;
        private End cachedEnd;

        public Font ActiveFont => activeFont;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const uint FR_PRIVATE = 0x10;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddFontResourceExW(string lpszFilename, uint fl, IntPtr pdv);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool RemoveFontResourceExW(string lpFileName, uint fl, IntPtr pdv);
#endif

        private void Awake()
        {
            isRestoring = true;
            try
            {
                if (PlayerPrefs.HasKey(TypingIntervalPrefKey))
                {
                    typingInterval = Mathf.Clamp(PlayerPrefs.GetFloat(TypingIntervalPrefKey), 0f, 0.1f);
                }

                EnsureBuiltinRoundedFont();
                if (builtinRoundedFont != null)
                {
                    defaultFont = builtinRoundedFont;
                    SetFont(builtinRoundedFont);
                }
                else
                {
                    activeFont = defaultFont;
                }
                ApplyBlueArchiveDialogueStyle();
            }
            finally
            {
                isRestoring = false;
            }
        }

        private void EnsureBuiltinRoundedFont()
        {
            if (builtinRoundedFont == null)
            {
                builtinRoundedFont = Resources.Load<Font>(BuiltinRoundedFontResourceName);
            }
        }

        private Font GetDefaultFallbackFont()
        {
            EnsureBuiltinRoundedFont();
            return builtinRoundedFont != null ? builtinRoundedFont : defaultFont;
        }

        private void OnDestroy()
        {
            UnloadDataFont(false);
        }

        private void ApplyBlueArchiveDialogueStyle()
        {
            var dialogueBgColor = new Color(19f / 255f, 32f / 255f, 45f / 255f, 0.90f);

            var bgImage = GetComponent<UnityEngine.UI.Image>();
            if (bgImage != null)
            {
                bgImage.color = dialogueBgColor;
            }

            var textTopTransform = transform.Find("TextTop");
            var topImage = textTopTransform != null ? textTopTransform.GetComponent<UnityEngine.UI.Image>() : null;
            if (topImage != null)
            {
                topImage.color = dialogueBgColor;
            }

            if (tName != null) tName.fontSize = 56;
            if (tGroup != null)
            {
                tGroup.fontSize = 32;
                tGroup.fontStyle = FontStyle.Normal;
                tGroup.color = new Color(124f / 255f, 208f / 255f, 255f / 255f, 1f);
            }
            if (tContent != null)
            {
                tContent.fontSize = 40;
                tContent.lineSpacing = 1.2f;
            }

            var dividerTransform = transform.Find("TextTop/TextLine");
            var dividerImage = dividerTransform != null ? dividerTransform.GetComponent<UnityEngine.UI.Image>() : null;
            if (dividerImage == null)
            {
                var childImages = GetComponentsInChildren<UnityEngine.UI.Image>(true);
                foreach (var img in childImages)
                {
                    if (img == null || img == bgImage || img == topImage || img.sprite != null) continue;
                    var rt = img.rectTransform;
                    if (rt != null && rt.sizeDelta.y > 0f && rt.sizeDelta.y <= 6f && img.color.a < 0.5f)
                    {
                        dividerImage = img;
                        break;
                    }
                }
            }

            if (dividerImage != null)
            {
                var dividerColor = dividerImage.color;
                dividerColor.a = 0.67f;
                dividerImage.color = dividerColor;
            }

            if (sSlider != null)
            {
                sSlider.SetValueWithoutNotify(Mathf.Round(typingInterval * 100f));
            }

            if (tSlider != null)
            {
                tSlider.text = $"{typingInterval:F2} s";
            }
        }

        private void Start()
        {
            if (defaultDataFont == null && activeFont == null)
            {
                var fallbackFont = GetDefaultFallbackFont();
                if (fallbackFont != null)
                {
                    SetFont(fallbackFont);
                }
            }

            var l = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            if (dDropdown != null)
            {
                dDropdown.AddOptions(l.ToList());
            }

            if (PlayerPrefs.HasKey(FontNamePrefKey))
            {
                var savedFontName = PlayerPrefs.GetString(FontNamePrefKey, string.Empty);
                if (!string.IsNullOrEmpty(savedFontName))
                {
                    isRestoring = true;
                    try
                    {
                        var matchedIndex = FindDropdownOptionIndex(dDropdown, savedFontName);
                        if (matchedIndex >= 0)
                        {
                            dDropdown.SetValueWithoutNotify(matchedIndex);
                            var targetFontName = dDropdown.options[matchedIndex].text;
                            var savedFont = Font.CreateDynamicFontFromOSFont(targetFontName, 20);
                            if (savedFont != null)
                            {
                                SetFont(savedFont);
                                hasSavedUserFont = true;
                            }
                        }
                    }
                    finally
                    {
                        isRestoring = false;
                    }
                }
            }
        }

        private static int FindDropdownOptionIndex(Dropdown dropdown, string fontName)
        {
            if (dropdown == null || dropdown.options == null || string.IsNullOrEmpty(fontName))
            {
                return -1;
            }

            for (var i = 0; i < dropdown.options.Count; i++)
            {
                if (string.Equals(dropdown.options[i].text, fontName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private void Update()
        {
            if (!typing) return;

            timer += Time.deltaTime;
            if (timer < typingInterval) return;

            timer = 0;
            currentPos++;
            tContent.text = tmpContent.RichTextSubString(currentPos);

            if (currentPos >= tmpContent.RichTextLength())
            {
                PlayAllText();
            }
        }

        public void SetFont(Font f)
        {
            if (f == null) return;

            activeFont = f;

            if (tName != null) tName.font = f;
            if (tGroup != null) tGroup.font = f;
            if (tContent != null) tContent.font = f;
            if (s1 != null) s1.font = f;
            if (s21 != null) s21.font = f;
            if (s22 != null) s22.font = f;
            if (s31 != null) s31.font = f;
            if (s32 != null) s32.font = f;
            if (s33 != null) s33.font = f;

            EnsureStoryUiReferences();

            if (cachedSelectButton != null)
            {
                cachedSelectButton.SetFont(f);
            }

            if (cachedBanner != null)
            {
                if (cachedBanner.t1 != null) cachedBanner.t1.font = f;
                if (cachedBanner.t21 != null) cachedBanner.t21.font = f;
                if (cachedBanner.t22 != null) cachedBanner.t22.font = f;
            }

            if (cachedLabel != null && cachedLabel.labelText != null)
            {
                cachedLabel.labelText.font = f;
            }

            if (cachedEnd != null)
            {
                if (cachedEnd.endText != null) cachedEnd.endText.font = f;
                if (cachedEnd.endContinue != null)
                {
                    var continueText = cachedEnd.endContinue.GetComponentInChildren<Text>(true);
                    if (continueText != null) continueText.font = f;
                }
            }
        }

        private void EnsureStoryUiReferences()
        {
            if (cachedSelectButton == null)
            {
                cachedSelectButton = mainControl != null && mainControl.selectButton != null
                    ? mainControl.selectButton
                    : FindObjectOfType<SelectButton>(true);
            }

            if (cachedBanner == null)
            {
                cachedBanner = mainControl != null && mainControl.banner != null
                    ? mainControl.banner
                    : FindObjectOfType<Banner>(true);
            }

            if (cachedLabel == null)
            {
                cachedLabel = mainControl != null && mainControl.label != null
                    ? mainControl.label
                    : FindObjectOfType<Label>(true);
            }

            if (cachedEnd == null)
            {
                cachedEnd = mainControl != null
                    ? mainControl.GetComponent<End>() ?? FindObjectOfType<End>(true)
                    : FindObjectOfType<End>(true);
            }
        }

        public void LoadDataFont(string localDataPath)
        {
            UnloadDataFont(true);

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (string.IsNullOrEmpty(localDataPath)) return;

            var fontDir = Path.Combine(localDataPath, "Font");
            if (!Directory.Exists(fontDir)) return;

            string[] allFiles;
            try
            {
                allFiles = Directory.GetFiles(fontDir);
            }
            catch
            {
                return;
            }

            var fontFiles = allFiles
                .Where(p => p.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(GetFontFilePriority)
                .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (fontFiles.Count == 0) return;

            foreach (var fontPath in fontFiles)
            {
                if (TryLoadPrivateFont(fontPath, out var loadedFont, out var matchedName))
                {
                    loadedDataFontPath = fontPath;
                    defaultDataFont = loadedFont;
                    if (!hasSavedUserFont)
                    {
                        SetFont(defaultDataFont);
                    }

                    var fileName = Path.GetFileName(fontPath);
                    if (debugConsole != null)
                    {
                        debugConsole.PrintLog($"Load Data Font: <color=lime>{fileName} ({matchedName})</color>");
                    }
                    return;
                }
            }
#endif
        }

        private void UnloadDataFont(bool restoreFallback)
        {
            var wasUsingDataFont = defaultDataFont != null && activeFont == defaultDataFont;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (!string.IsNullOrEmpty(loadedDataFontPath))
            {
                RemoveFontResourceExW(loadedDataFontPath, FR_PRIVATE, IntPtr.Zero);
                loadedDataFontPath = null;
            }
#endif

            if (defaultDataFont != null)
            {
                Destroy(defaultDataFont);
                defaultDataFont = null;
            }

            if (restoreFallback && wasUsingDataFont)
            {
                var fallbackFont = GetDefaultFallbackFont();
                if (fallbackFont != null)
                {
                    SetFont(fallbackFont);
                }
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static int GetFontFilePriority(string filePath)
        {
            var fileName = Path.GetFileName(filePath);
            if (fileName.IndexOf("ResourceHanRounded", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
            if (fileName.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            return 2;
        }

        private static bool TryLoadPrivateFont(string fontPath, out Font loadedFont, out string matchedName)
        {
            loadedFont = null;
            matchedName = null;

            var candidates = ReadFontNameCandidates(fontPath);
            if (candidates.Count == 0) return false;

            if (AddFontResourceExW(fontPath, FR_PRIVATE, IntPtr.Zero) <= 0)
            {
                return false;
            }

            var osInstalledFonts = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            var osMatched = MatchOsInstalledFontNames(candidates, osInstalledFonts);
            var queryNames = osMatched.Count > 0 ? osMatched.ToArray() : candidates.ToArray();

            var createdFont = Font.CreateDynamicFontFromOSFont(queryNames, 40);
            if (createdFont == null || !VerifyDynamicFontGlyphs(createdFont))
            {
                if (createdFont != null)
                {
                    Destroy(createdFont);
                }
                RemoveFontResourceExW(fontPath, FR_PRIVATE, IntPtr.Zero);
                return false;
            }

            loadedFont = createdFont;
            matchedName = osMatched.Count > 0
                ? osMatched[0]
                : (createdFont.fontNames != null && createdFont.fontNames.Length > 0 && !string.IsNullOrEmpty(createdFont.fontNames[0])
                    ? createdFont.fontNames[0]
                    : queryNames[0]);
            return true;
        }

        private static bool VerifyDynamicFontGlyphs(Font font)
        {
            if (font == null) return false;
            font.RequestCharactersInTexture("阿露便利屋68", 40);
            return font.GetCharacterInfo('露', out _);
        }

        private static List<string> MatchOsInstalledFontNames(List<string> candidates, string[] osInstalledFonts)
        {
            var matched = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                for (var j = 0; j < osInstalledFonts.Length; j++)
                {
                    var osFont = osInstalledFonts[j];
                    if (string.IsNullOrEmpty(osFont)) continue;

                    var isExact = string.Equals(osFont, candidate, StringComparison.OrdinalIgnoreCase);
                    var isGdiTruncated = !isExact &&
                                         candidate.Length > 31 &&
                                         osFont.Length == 31 &&
                                         candidate.StartsWith(osFont, StringComparison.OrdinalIgnoreCase);

                    if ((isExact || isGdiTruncated) && seen.Add(osFont))
                    {
                        matched.Add(osFont);
                    }
                }
            }

            return matched;
        }

        private struct ParsedNameEntry
        {
            public int PlatformRank;
            public int NameIdRank;
            public int LanguageRank;
            public string Value;
        }

        private static List<string> ReadFontNameCandidates(string fontPath)
        {
            var results = new List<string>();
            try
            {
                using (var fs = new FileStream(fontPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 12) return results;

                    var header = new byte[12];
                    if (!ReadExact(fs, header, 0, 12)) return results;

                    var sfntVersion = ReadUInt32BE(header, 0);
                    if (sfntVersion != 0x00010000u &&
                        sfntVersion != 0x4F54544Fu &&
                        sfntVersion != 0x74727565u &&
                        sfntVersion != 0x74797031u)
                    {
                        return results;
                    }

                    var numTables = ReadUInt16BE(header, 4);
                    if (numTables == 0 || fs.Length < 12 + numTables * 16L) return results;

                    var tableDir = new byte[numTables * 16];
                    if (!ReadExact(fs, tableDir, 0, tableDir.Length)) return results;

                    uint nameOffset = 0;
                    uint nameLength = 0;
                    var foundNameTable = false;
                    for (var i = 0; i < numTables; i++)
                    {
                        var entryOffset = i * 16;
                        if (tableDir[entryOffset] == (byte)'n' &&
                            tableDir[entryOffset + 1] == (byte)'a' &&
                            tableDir[entryOffset + 2] == (byte)'m' &&
                            tableDir[entryOffset + 3] == (byte)'e')
                        {
                            nameOffset = ReadUInt32BE(tableDir, entryOffset + 8);
                            nameLength = ReadUInt32BE(tableDir, entryOffset + 12);
                            foundNameTable = true;
                            break;
                        }
                    }

                    if (!foundNameTable || nameLength < 6 || nameLength > 4 * 1024 * 1024) return results;
                    if ((long)nameOffset + nameLength > fs.Length) return results;

                    fs.Seek(nameOffset, SeekOrigin.Begin);
                    var nameData = new byte[nameLength];
                    if (!ReadExact(fs, nameData, 0, (int)nameLength)) return results;

                    ParseNameTable(nameData, results);
                }
            }
            catch
            {
                results.Clear();
            }

            return results;
        }

        private static void ParseNameTable(byte[] nameData, List<string> results)
        {
            if (nameData.Length < 6) return;

            var count = ReadUInt16BE(nameData, 2);
            var storageOffset = ReadUInt16BE(nameData, 4);
            if (storageOffset >= nameData.Length) return;

            var entries = new List<ParsedNameEntry>();
            for (var i = 0; i < count; i++)
            {
                var rec = 6 + i * 12;
                if (rec + 12 > nameData.Length) break;

                var platformId = ReadUInt16BE(nameData, rec);
                var languageId = ReadUInt16BE(nameData, rec + 4);
                var nameId = ReadUInt16BE(nameData, rec + 6);
                var length = ReadUInt16BE(nameData, rec + 8);
                var stringOffset = ReadUInt16BE(nameData, rec + 10);

                if (nameId != 1 && nameId != 4 && nameId != 16) continue;

                var absOffset = storageOffset + stringOffset;
                if (length == 0 || absOffset + length > nameData.Length) continue;

                string decoded;
                int platformRank;
                if (platformId == 3 || platformId == 0)
                {
                    decoded = Encoding.BigEndianUnicode.GetString(nameData, absOffset, length);
                    platformRank = platformId == 3 ? 0 : 1;
                }
                else if (platformId == 1)
                {
                    decoded = Encoding.ASCII.GetString(nameData, absOffset, length);
                    platformRank = 2;
                }
                else
                {
                    continue;
                }

                decoded = decoded?.Trim('\0', ' ', '\t', '\r', '\n');
                if (string.IsNullOrEmpty(decoded)) continue;

                var nameIdRank = nameId == 4 ? 0 : (nameId == 1 ? 1 : 2);
                var languageRank = (platformId == 3 && languageId == 0x0409) || (platformId == 1 && languageId == 0) ? 0 : 1;

                entries.Add(new ParsedNameEntry
                {
                    PlatformRank = platformRank,
                    NameIdRank = nameIdRank,
                    LanguageRank = languageRank,
                    Value = decoded
                });
            }

            entries.Sort((a, b) =>
            {
                var c = a.PlatformRank.CompareTo(b.PlatformRank);
                if (c != 0) return c;
                c = a.NameIdRank.CompareTo(b.NameIdRank);
                if (c != 0) return c;
                return a.LanguageRank.CompareTo(b.LanguageRank);
            });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < entries.Count; i++)
            {
                if (seen.Add(entries[i].Value))
                {
                    results.Add(entries[i].Value);
                }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            var totalRead = 0;
            while (totalRead < count)
            {
                var read = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (read <= 0) return false;
                totalRead += read;
            }
            return true;
        }

        private static ushort ReadUInt16BE(byte[] data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        private static uint ReadUInt32BE(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) |
                   ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) |
                   data[offset + 3];
        }
#endif

        public void SetDefaultFont()
        {
            hasSavedUserFont = false;
            PlayerPrefs.DeleteKey(FontNamePrefKey);
            PlayerPrefs.Save();

            var targetFont = defaultDataFont != null ? defaultDataFont : GetDefaultFallbackFont();
            SetFont(targetFont);
            if (debugConsole != null)
            {
                debugConsole.PrintLog("Set default font");
            }
        }

        public void ChangeFont()
        {
            if (dDropdown == null || dDropdown.options == null || dDropdown.value < 0 || dDropdown.value >= dDropdown.options.Count)
            {
                return;
            }

            var fontName = dDropdown.options[dDropdown.value].text;
            var f = Font.CreateDynamicFontFromOSFont(fontName, 20);
            if (f == null) return;

            SetFont(f);
            if (!isRestoring)
            {
                hasSavedUserFont = true;
                PlayerPrefs.SetString(FontNamePrefKey, fontName);
                PlayerPrefs.Save();
            }

            if (debugConsole != null)
            {
                debugConsole.PrintLog($"Font changed to <color=lime>{f.name}</color>");
            }
        }

        public void SetTypeInterval()
        {
            var value = Mathf.Clamp(sSlider.value / 100f, 0f, 0.1f);
            typingInterval = value;
            if (tSlider != null)
            {
                tSlider.text = $"{value:F2} s";
            }

            if (!isRestoring)
            {
                PlayerPrefs.SetFloat(TypingIntervalPrefKey, typingInterval);
                PlayerPrefs.Save();
            }
        }

        public void SetText(string sName, string sGroup, string sContent)
        {
            mainControl.SetTyping(true);

            if (!gameObject.activeSelf)
            {
                gameObject.SetActive(true);
            }

            timer = 0;
            tName.text = sName == string.Empty ? " " : sName;
            tGroup.text = sGroup == string.Empty ? " " : sGroup;
            tContent.text = string.Empty;
            tmpContent = sContent == string.Empty ? " " : sContent.Replace("<br>", "\n");
            typing = true;
            br.SetActive(false);
        }

        private void SetTextSize(string size)
        {
            tContent.text = string.Empty;
            switch (size)
            {
                case "big":
                    tContent.fontSize = 60;
                    break;
                case "small":
                    tContent.fontSize = 32;
                    break;
                case "medium":
                    tContent.fontSize = 40;
                    break;
            }
        }

        public void PlayAllText()
        {
            typing = false;
            br.SetActive(true);
            currentPos = 0;
            tContent.text = tmpContent;
            mainControl.SetTyping(false);
        }

        public void TextCommand(string textCommand)
        {
            var l = textCommand.Split(' ');
            switch (l[1])
            {
                case "size":
                    SetTextSize(l[2]);
                    break;

                case "interval":
                    typingInterval = float.Parse(l[2]);
                    sSlider.value = typingInterval * 100;
                    tSlider.text = $"{typingInterval:F2} s";
                    debugConsole.PrintLog($"Set typing interval to {typingInterval} s");
                    break;

                case "font":
                    var f = Font.CreateDynamicFontFromOSFont(l[2], 20);
                    SetFont(f);
                    debugConsole.PrintLog($"Font(Command) changed to <color=lime>{f.name}</color>");
                    break;

                case "hide":
                    gameObject.SetActive(false);
                    break;
            }
        }
    }
}
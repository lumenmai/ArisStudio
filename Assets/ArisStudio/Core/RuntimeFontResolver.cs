using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace ArisStudio.Core
{
    // The scene owns the external reference fonts. Unity owns the built-in rounded faces.
    internal static class RuntimeFontResolver
    {
        internal const string JapaneseBundle = "arisstudio-jp-reference-fonts";
        private const string ChineseBundle = "cn-scenario-fonts.bundle";
        private const string ChineseNormal = "MainFont.otf";
        private const string ChineseHeavy = "MainFont_Bold.otf";
        private const string JapaneseNormal = "ShinMGoUpr-Medium.otf";
        private const string JapaneseHeavy = "ShinMGoUpr-DeBold.otf";
        private static readonly Dictionary<string, string> CustomPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Font> CustomFonts = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Object> Owned = new List<Object>();

        internal static Font Rounded { get; private set; }
        internal static Font Default { get; private set; }
        internal static Font DefaultBold { get; private set; }
        internal static Font ChineseRegular { get; private set; }
        internal static Font ChineseBold { get; private set; }
        internal static Font JapaneseRegular { get; private set; }
        internal static Font JapaneseBold { get; private set; }
        internal static IEnumerable<string> CustomNames => CustomPaths.Keys;

        internal static void Release()
        {
            Default = DefaultBold = Rounded = ChineseRegular = ChineseBold = JapaneseRegular = JapaneseBold = null;
            CustomPaths.Clear();
            CustomFonts.Clear();
            ReleaseFrom(0);
        }

        private static void ReleaseFrom(int first)
        {
            for (int i = Owned.Count - 1; i >= first; i--)
            {
                var asset = Owned[i];
                Owned.RemoveAt(i);
                // The player can unload bundles before scene OnDestroy on quit.
                if (asset == null) continue;
                if (asset is AssetBundle bundle) bundle.Unload(true);
                else Object.Destroy(asset);
            }
        }

        internal static void Reload()
        {
            Release();
            Rounded = Resources.Load<Font>("ResourceHanRoundedCN-Medium");
            Default = Resources.Load<Font>("ResourceHanRoundedCN-Regular");
            DefaultBold = Resources.Load<Font>("ResourceHanRoundedCN-Bold");
            ScanFonts(official: false);
            var data = ScanFonts(official: true);
            (ChineseRegular, ChineseBold) = LoadPair(data, "CN", ChineseNormal, ChineseHeavy, ChineseBundle, '中');
            if (Default == null || DefaultBold == null)
            {
                Default = ChineseRegular != null ? ChineseRegular : Rounded;
                DefaultBold = ChineseBold;
            }
            (JapaneseRegular, JapaneseBold) = LoadPair(data, "JP", JapaneseNormal, JapaneseHeavy, JapaneseBundle, 'あ');
        }

        internal static bool IsChineseBody(Font font) =>
            font != null && (font == Default || font == ChineseRegular);

        internal static bool IsChineseBold(Font font) =>
            font != null && (font == DefaultBold || font == ChineseBold);

        internal static Font ResolveChineseFace(Font font, bool bold)
        {
            if (font == null) return null;
            // A script may explicitly request MainFont_Bold as its body face.
            if (font == ChineseBold) return ChineseBold;
            if (font == ChineseRegular) return bold ? ChineseBold : ChineseRegular;
            if (font == Default || font == DefaultBold) return bold ? DefaultBold : Default;
            return null;
        }

        internal static Font ReferenceByName(string name)
        {
            // Preserve the legacy editor's explicit Medium names independently of the default.
            var compact = name.Replace(" ", "");
            if (compact.Equals("ResourceHanRoundedCN", StringComparison.OrdinalIgnoreCase) ||
                compact.Equals("ResourceHanRoundedCN-Medium", StringComparison.OrdinalIgnoreCase))
                return Rounded;
            // KeiEditor's font selector stores either the file name or its stem.
            if (name.Equals(ChineseNormal, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(Path.GetFileNameWithoutExtension(ChineseNormal), StringComparison.OrdinalIgnoreCase))
                return ChineseRegular != null ? ChineseRegular : Default;
            if (name.Equals(ChineseHeavy, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(Path.GetFileNameWithoutExtension(ChineseHeavy), StringComparison.OrdinalIgnoreCase))
                return ChineseBold != null ? ChineseBold : Default;
            return null;
        }

        private static string ScanFonts(bool official)
        {
            var folder = official ? "Data" : "Extra";
            try
            {
                var parent = Path.Combine(Directory.GetParent(Application.dataPath).FullName, folder);
                var root = Path.Combine(parent, "Fonts");
                if (Directory.Exists(parent)) RuntimeFontArchive.RejectLink(parent);
                if (!Directory.Exists(root))
                {
                    if (official) return null;
                    Directory.CreateDirectory(root);
                }
                RuntimeFontArchive.RejectLink(root);
                try { RuntimeFontArchive.Import(root, official); }
                catch (Exception ex) { Debug.LogWarning($"[ArisStudio] {folder}/Fonts ZIP scan skipped: {ex.Message}"); }

                if (official) return root;
                foreach (var path in Directory.GetFiles(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(path);
                    if (!RuntimeFontArchive.IsFace(name) || CustomPaths.ContainsKey(name) ||
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                    CustomPaths.Add(name, path);
                }
                return root;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ArisStudio] Cannot scan {folder}/Fonts: {ex.Message}");
                return null;
            }
        }

        internal static Font CustomFont(string name, bool allowStem)
        {
            if (!CustomPaths.TryGetValue(name, out var path))
            {
                if (!allowStem) return null;
                path = CustomPaths.Values.FirstOrDefault(p =>
                    Path.GetFileNameWithoutExtension(p).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (path == null) return null;
            }
            if (CustomFonts.TryGetValue(path, out var cached)) return cached;
            var font = LoadFile(path);
            CustomFonts[path] = font;
            return font;
        }

        private static Font LoadFile(string path)
        {
            try
            {
                RuntimeFontArchive.Validate(path);
                var direct = new Font(Path.GetFullPath(path));
                if (direct.dynamic)
                {
                    Owned.Add(direct);
                    return direct;
                }
                Object.Destroy(direct);
                // OS name lookup can silently substitute a different face, even after
                // process-private Windows registration. Keep the original font bytes.
                var bundle = AssetBundle.LoadFromMemory(LegacyFontData.Wrap(path));
                if (bundle == null) throw new InvalidDataException("Cannot create legacy font");
                try
                {
                    var font = bundle.LoadAsset<Font>("assets/face");
                    if (font == null || !font.dynamic) throw new InvalidDataException("No dynamic font");
                    Owned.Add(bundle);
                    Debug.Log($"[ArisStudio] Loaded {Path.GetFileName(path)} via in-memory UGUI font");
                    return font;
                }
                catch
                {
                    bundle.Unload(true);
                    throw;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ArisStudio] Cannot load {Path.GetFileName(path)}: {ex.Message}");
                return null;
            }
        }

        private static bool HasGlyph(Font font, char sample)
        {
            if (font == null || !font.dynamic || !font.HasCharacter(sample)) return false;
            font.RequestCharactersInTexture(sample.ToString(), 40);
            return font.GetCharacterInfo(sample, out var info, 40) && info.advance > 0;
        }

        private static (Font, Font) LoadPair(string data, string language, string normal, string heavy,
            string bundleName, char sample)
        {
            if (data != null)
            {
                var pair = TryLoadPair(data, language, normal, heavy, bundleName, sample);
                if (pair.Item1 != null) return pair;
            }
            var fallback = language == "CN" && Default != null && DefaultBold != null ? Default : Rounded;
            Debug.Log($"[ArisStudio] {language}_FONT=fallback {fallback?.name}");
            return (null, null);
        }

        private static (Font, Font) TryLoadPair(string root, string language, string normal, string heavy,
            string bundleName, char sample)
        {
            var normalPath = Path.Combine(root, normal);
            var heavyPath = Path.Combine(root, heavy);
            if (File.Exists(normalPath) && File.Exists(heavyPath))
            {
                int first = Owned.Count;
                try
                {
                    var regular = LoadFile(normalPath);
                    var bold = LoadFile(heavyPath);
                    if (HasGlyph(regular, sample) && HasGlyph(bold, sample))
                    {
                        Debug.Log($"[ArisStudio] {language}_FONT=raw {normal} / {heavy}");
                        return (regular, bold);
                    }
                    Debug.LogWarning($"[ArisStudio] {language} font pair failed glyph check");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ArisStudio] Cannot check {language} font pair: {ex.Message}");
                }
                ReleaseFrom(first);
            }

            var path = Path.Combine(root, bundleName);
            if (File.Exists(path))
            {
                AssetBundle bundle = null;
                try
                {
                    RuntimeFontArchive.Validate(path);
                    bundle = AssetBundle.LoadFromFile(path);
                    if (bundle == null) throw new InvalidDataException("Cannot load bundle");
                    var assets = bundle.GetAllAssetNames();
                    Font Face(string name)
                    {
                        var asset = assets.FirstOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
                        return asset == null ? null : bundle.LoadAsset<Font>(asset);
                    }
                    var regular = Face(normal);
                    var bold = Face(heavy);
                    if (!HasGlyph(regular, sample) || !HasGlyph(bold, sample))
                        throw new InvalidDataException("Incomplete or unusable font pair");
                    Owned.Add(bundle);
                    Debug.Log($"[ArisStudio] {language}_FONT=bundle {bundleName}");
                    return (regular, bold);
                }
                catch (Exception ex)
                {
                    if (bundle != null) bundle.Unload(true);
                    Debug.LogWarning($"[ArisStudio] Cannot load {bundleName}: {ex.Message}");
                }
            }
            return (null, null);
        }
    }

    // Unity 2022.3's path constructor can return a Font with no dynamic
    // glyph atlas for legacy UGUI. Supply the same bytes as an in-memory dynamic
    // Font, with an empty atlas and the built-in font shader. Nothing is cached
    // on disk. This serialized layout is specific to the pinned Windows player.
    internal static class LegacyFontData
    {
        internal static byte[] Wrap(string path)
        {
            if (Application.unityVersion != "2022.3.62f3c1" ||
                (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor))
                throw new NotSupportedException("Unsupported Unity font serialization version");

            using var input = File.OpenRead(path);
            if (input.Length > 256L * 1024 * 1024) throw new InvalidDataException("Font too large");
            if (FontEngine.LoadFontFace(path, 1000) != FontEngineError.Success)
                throw new InvalidDataException("TextCore rejected the font");
            UnityEngine.TextCore.FaceInfo face;
            try { face = FontEngine.GetFaceInfo(); }
            finally { FontEngine.UnloadFontFace(); }
            if (face.pointSize <= 0) throw new InvalidDataException("Invalid font metrics");

            using var data = new MemoryStream((int)input.Length + 4096);
            using var w = new BinaryWriter(data);
            void Align(int n) { while (data.Position % n != 0) w.Write((byte)0); }
            void CString(string s) { w.Write(Encoding.UTF8.GetBytes(s)); w.Write((byte)0); }
            void Text(string s)
            {
                var bytes = Encoding.UTF8.GetBytes(s);
                w.Write(bytes.Length);
                w.Write(bytes);
                Align(4);
            }
            void Ref(long id, int file = 0) { w.Write(file); w.Write(id); }
            void Ints(params int[] values) { foreach (var value in values) w.Write(value); }
            void Big(int i) => w.Write(IPAddress.HostToNetworkOrder(i));
            void Long(long i) => w.Write(IPAddress.HostToNetworkOrder(i));

            // UnityFS, one uncompressed block, one SerializedFile (v22).
            var id = Guid.NewGuid().ToString("N");
            CString("UnityFS");
            Big(8);
            CString("5.x.x");
            CString(Application.unityVersion);
            var sizeOffset = data.Position;
            Long(0);
            const int directoryBytes = 16 + 4 + 10 + 4 + 20 + 37; // hash, counts, block, node, CAB name
            Big(directoryBytes);
            Big(directoryBytes);
            Big(0x240);
            Align(16);
            w.Write(new byte[16]);
            Big(1);
            var blockOffset = data.Position;
            Big(0);
            Big(0);
            w.Write((short)0);
            Big(1);
            Long(0);
            var nodeOffset = data.Position;
            Long(0);
            Big(4);
            CString("CAB-" + id);
            Align(16);

            var start = data.Position;
            data.Position += 48;
            CString(Application.unityVersion);
            w.Write(19); // StandaloneWindows64
            w.Write(false); // no type tree
            void Type(int classId, string layoutHash)
            {
                w.Write(classId);
                w.Write(false);
                w.Write((short)-1);
                for (int i = 0; i < layoutHash.Length; i += 2)
                    w.Write(Convert.ToByte(layoutHash.Substring(i, 2), 16));
            }
            w.Write(4);
            Type(142, "97da5f4688e45a57c8b42d4f42497297"); // AssetBundle
            Type(21, "c60098ac66a28b50aa0580db11bf018c"); // Material
            Type(28, "31f65ae343f671bf462f15c1b41e9768"); // Texture2D
            Type(128, "6a15532222689268bc8a148f4e84e7ab"); // Font
            w.Write(4);
            Align(4);
            var directory = data.Position;
            data.Position += 4 * 24;
            Ints(0, 1); // no scripts, one external reference
            w.Write((byte)0);
            Ints(0, 0, 14, 0, 0);
            CString("Library/unity default resources");
            w.Write(0);
            w.Write((byte)0);
            var metadataSize = (int)(data.Position - start - 48);
            Align(16);
            var objects = data.Position;
            var offsets = new long[4];
            var lengths = new int[4];
            void Record(int index, Action write)
            {
                Align(8);
                offsets[index] = data.Position - objects;
                write();
                lengths[index] = (int)(data.Position - objects - offsets[index]);
            }

            // The bundle exposes one font, preloading its material and atlas.
            Record(0, () =>
            {
                Text(id);
                w.Write(4);
                Ref(10101, 1);
                Ref(2);
                Ref(3);
                Ref(4);
                w.Write(1);
                Text("assets/face");
                Ints(0, 4);
                Ref(4);
                Ints(0, 0);
                Ref(0);
                w.Write(1);
                Text(id);
                Ints(0, 0, 0, 7, 0);
            });
            // Material uses the built-in UI font shader and references texture 3.
            Record(1, () =>
            {
                Text("Font Material");
                Ref(10101, 1);
                Ints(0, 0, 4, 0, -1, 0, 0, 1);
                Text("_MainTex");
                Ref(3);
                w.Write(1f);
                w.Write(1f);
                Ints(0, 0, 0, 0, 1);
                Text("_Color");
                for (int i = 0; i < 4; i++) w.Write(1f);
                w.Write(0);
            });
            // Empty Texture2D. Unity allocates the atlas on the first glyph request.
            Record(2, () =>
            {
                Text("Font Texture");
                Ints(4, 0, 0, 0, 0, 0, 4, 1, 0, 0, 0, 0, 0, 2, 1, 1);
                w.Write(new byte[48]);
            });
            Record(3, () =>
            {
                // Import settings match Unity dynamic fonts at 16 pt, rounded advances.
                Text(Path.GetFileNameWithoutExtension(path));
                var scale = 16f / face.pointSize;
                w.Write(face.lineHeight * scale);
                Ref(2);
                w.Write(16f);
                Ref(3);
                w.Write(0);
                w.Write(1f);
                Ints(0, 1, -2, 0, 0);
                w.Write(0.1f);
                w.Write((int)input.Length);
                input.CopyTo(data);
                Align(4);
                w.Write(face.ascentLine * scale);
                w.Write(face.descentLine * scale);
                Ints(0, 1);
                Text(face.familyName ?? "");
                Ints(0, 0);
                w.Write(false);
                w.Write(true);
            });

            // Patch sizes and relative offsets after the variable-length font data.
            var size = (int)(data.Length - start);
            data.Position = sizeOffset;
            Long(data.Length);
            data.Position = blockOffset;
            Big(size);
            Big(size);
            data.Position = nodeOffset;
            Long(size);
            data.Position = start + 8;
            Big(22);
            data.Position = start + 20;
            Big(metadataSize);
            Long(size);
            Long(objects - start);
            data.Position = directory;
            for (int i = 0; i < 4; i++)
            {
                w.Write((long)i + 1);
                w.Write(offsets[i]);
                w.Write(lengths[i]);
                w.Write(i);
            }
            return data.ToArray();
        }
    }
}

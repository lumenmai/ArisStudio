using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aris.Compiler
{
    // Keep overlay keys distinct from Data keys in both catalog snapshots, including
    // when the same file exists in both roots. Never infer siblings of arbitrary URLs.
    public static class AssetPaths
    {
        public static string Folder(AssetFolder folder)
        {
            if (folder == AssetFolder.Background || folder == AssetFolder.Cover) return "Image/" + folder;
            return folder == AssetFolder.L2d ? "L2D" : folder.ToString();
        }

        public static string ExtraRoot(string root, string expectedName = "Data")
        {
            if (string.IsNullOrEmpty(root)) return null;
            var dir = new DirectoryInfo(root);
            return dir.Parent != null && dir.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(dir.Parent.FullName, "Extra") : null;
        }

        public static bool IsExtra(string name) =>
            name.StartsWith("Extra/", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Extra\\", StringComparison.OrdinalIgnoreCase);

        public static string Relative(string name, string folder)
        {
            if (!IsExtra(name)) return name;
            var prefix = "Extra/" + folder + "/";
            return name.Substring(name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix.Length : 6);
        }

        public static string CatalogKey(AssetFolder folder, string file, bool extra) =>
            extra ? "Extra/" + Folder(folder) + "/" + file : file;

        public static string Key(AssetFolder folder, string name, bool extra) =>
            CatalogKey(folder, extra ? Relative(name, Folder(folder)) : name, extra);

        // Preserve existing v1 fingerprints for catalogs without the new media categories.
        public static bool IncludeInSnapshot(AssetFolder folder, int count) =>
            count != 0 || (folder != AssetFolder.Video && folder != AssetFolder.Ambience);
    }

    // Shared by the compiler and runtime (including explicit loads and compiled scripts).
    public sealed class PortraitIndex
    {
        private readonly Dictionary<string, string> files;
        private readonly Dictionary<string, List<string>> directories =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public PortraitIndex(IReadOnlyList<string> names)
        {
            files = AssetResolver.Index(names);
            foreach (var file in names)
            {
                var split = file.LastIndexOf('/');
                if (split < 0) continue;
                var dir = file.Substring(0, split);
                if (!directories.TryGetValue(dir, out var items)) directories.Add(dir, items = new List<string>());
                items.Add(file.Substring(split + 1));
            }
        }

        public bool TryFind(string candidate, bool suffix, out string assetName, out string[] images)
        {
            assetName = string.Empty;
            images = null;
            if (string.IsNullOrEmpty(candidate)) return false;
            var key = AssetResolver.LookupKey(candidate);
            if (key == null) return false;
            var overlay = AssetPaths.Key(AssetFolder.Spr, key, true);
            if ((suffix && Match(overlay + "_spr", out assetName, out images)) ||
                Match(overlay, out assetName, out images)) return true;
            if (AssetPaths.IsExtra(key)) return false;
            return (suffix && Match(key + "_spr", out assetName, out images)) ||
                Match(key, out assetName, out images);
        }

        private bool Match(string key, out string name, out string[] images)
        {
            name = key;
            images = null;
            if (files.ContainsKey(key + ".skel") || files.ContainsKey(key + ".atlas")) return true;
            if (directories.TryGetValue(key, out var children))
            {
                var stem = key.Substring(key.LastIndexOf('/') + 1);
                var skeletons = children.Where(f => f.EndsWith(".skel", StringComparison.OrdinalIgnoreCase))
                    .Select(f => f.Substring(0, f.Length - 5)).ToArray();
                var selected = skeletons.FirstOrDefault(f => f.Equals(stem, StringComparison.OrdinalIgnoreCase))
                    ?? skeletons.FirstOrDefault(f => f.Equals(stem + "_spr", StringComparison.OrdinalIgnoreCase))
                    ?? (skeletons.Length == 1 ? skeletons[0] : null);
                if (selected != null)
                {
                    name = key + "/" + selected;
                    return true;
                }
                // Never interpret atlas pages as static expressions.
                if (skeletons.Length == 0 && !children.Any(f => f.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase)))
                {
                    var pngs = children.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (pngs.Length > 0)
                    {
                        images = pngs;
                        return true;
                    }
                }
            }
            if (!files.TryGetValue(key, out var file)) return false;
            if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && file.LastIndexOf('/') > 0 &&
                !files.ContainsKey(key.Substring(0, key.Length - 4) + ".skel"))
            {
                images = new[] { file.Substring(file.LastIndexOf('/') + 1) };
                name = key.Substring(0, key.LastIndexOf('/'));
                return true;
            }
            var dot = key.LastIndexOf('.');
            name = dot > key.LastIndexOf('/') + 1 ? key.Substring(0, dot) : key;
            return true;
        }
    }

    // Resolution is fixed to the Windows player's case and extension rules on every platform.
    public sealed class AssetResolver : IAssetResolver
    {
        private static readonly string[] Background = { ".jpg", ".png", ".jpeg" };
        private static readonly string[] Cover = { ".png", ".jpg", ".jpeg" };
        private static readonly string[] Audio = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] Effect = { ".wav", ".ogg", ".mp3" };
        private readonly Dictionary<AssetFolder, Lazy<Dictionary<string, string>>> folders =
            new Dictionary<AssetFolder, Lazy<Dictionary<string, string>>>();

        private readonly Lazy<PortraitIndex> portraits;

        public AssetResolver(IAssetCatalog catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            portraits = new Lazy<PortraitIndex>(() => new PortraitIndex(catalog.GetRelativeFiles(AssetFolder.Spr)));
            foreach (AssetFolder folder in Enum.GetValues(typeof(AssetFolder)))
                folders.Add(folder, new Lazy<Dictionary<string, string>>(() => Index(catalog.GetRelativeFiles(folder))));
        }

        internal static Dictionary<string, string> Index(IReadOnlyList<string> files)
        {
            var index = new Dictionary<string, string>(files.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (index.TryGetValue(file, out var previous))
                    throw new ArgumentException($"Ambiguous asset paths '{previous}' and '{file}'.");
                index.Add(file, file);
            }
            return index;
        }

        // Only a normalized relative key can match the catalog. Keep the request spelling for emission.
        internal static string LookupKey(string path)
        {
            path = path.Trim().Trim('"').Replace('\\', '/');
            if (path.Length == 0 || path[0] == '/' || path.IndexOf(':') >= 0 || path.IndexOf('\0') >= 0)
                return null;
            var segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
                if (segment == "." || segment == "..") return null;
            return string.Join("/", segments);
        }

        public bool TryResolveSprite(string candidate, bool trySprSuffixFirst, out string assetName)
        {
            assetName = string.Empty;
            if (string.IsNullOrEmpty(candidate)) return false;
            foreach (var c in candidate)
                if (char.IsWhiteSpace(c)) return false;
            if (!portraits.Value.TryFind(candidate, trySprSuffixFirst, out var matched, out var images)) return false;
            // Retain an explicit image selection in the preload.
            assetName = images != null && candidate.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? matched + "/" + images[0] : matched;
            return true;
        }

        public string ResolveFile(AssetKind kind, string requestedName, out bool exists)
        {
            if (kind == AssetKind.Sprite)
            {
                exists = TryResolveSprite(requestedName, false, out var portrait);
                return exists ? portrait : requestedName ?? string.Empty;
            }
            AssetFolder folder;
            string[] extensions;
            switch (kind)
            {
                case AssetKind.Background: folder = AssetFolder.Background; extensions = Background; break;
                case AssetKind.Cover: folder = AssetFolder.Cover; extensions = Cover; break;
                case AssetKind.Bgm: folder = AssetFolder.Bgm; extensions = Audio; break;
                case AssetKind.Effect: folder = AssetFolder.SoundEffect; extensions = Effect; break;
                case AssetKind.Voice: folder = AssetFolder.Voice; extensions = Audio; break;
                case AssetKind.Video: folder = AssetFolder.Video; extensions = new[] { ".mp4" }; break;
                case AssetKind.L2d:
                case AssetKind.SpineBackground: folder = AssetFolder.L2d; extensions = new[] { ".skel" }; break;
                case AssetKind.Ambience: folder = AssetFolder.Ambience; extensions = Audio; break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }

            exists = false;
            if (string.IsNullOrEmpty(requestedName)) return string.Empty;
            var key = LookupKey(requestedName);
            if (key != null)
            {
                var match = FindLayer(kind, folder, key, extensions, true);
                if (match == null && !AssetPaths.IsExtra(key))
                    match = FindLayer(kind, folder, requestedName, extensions, false);
                if (match != null)
                {
                    exists = true;
                    return match;
                }
            }

            var slash = Math.Max(requestedName.LastIndexOf('/'), requestedName.LastIndexOf('\\'));
            var dot = requestedName.LastIndexOf('.');
            return dot > slash + 1 && dot < requestedName.Length - 1 ? requestedName : requestedName + extensions[0];
        }

        private string FindLayer(AssetKind kind, AssetFolder folder, string name, string[] extensions, bool extra)
        {
            if (kind == AssetKind.SpineBackground || kind == AssetKind.L2d)
            {
                var normalized = LookupKey(name);
                if (normalized == null) return null;
                var relative = AssetPaths.Relative(normalized, "L2D");
                var allowNested = relative.IndexOf('/') < 0;
                if (kind == AssetKind.SpineBackground && !relative.StartsWith("SpineBG/", StringComparison.OrdinalIgnoreCase))
                {
                    var scenario = FindSkeleton(folder, "SpineBG/" + relative, extra, allowNested);
                    if (scenario != null) return scenario;
                }
                return FindSkeleton(folder, relative, extra, allowNested)
                    ?? FindSkeleton(AssetFolder.Spr, AssetPaths.Relative(normalized, "Spr"), extra, AssetPaths.Relative(normalized, "Spr").IndexOf('/') < 0);
            }
            var match = FindFile(folder, AssetPaths.Key(folder, name, extra), extensions);
            if (match == null && kind == AssetKind.Ambience)
                match = FindFile(AssetFolder.SoundEffect, AssetPaths.Key(AssetFolder.SoundEffect, name, extra), extensions)
                    ?? FindFile(AssetFolder.Bgm, AssetPaths.Key(AssetFolder.Bgm, name, extra), extensions);
            return match;
        }

        private string FindSkeleton(AssetFolder folder, string name, bool extra, bool allowNested)
        {
            var key = AssetPaths.Key(folder, name, extra);
            if (key.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase)) key = key.Substring(0, key.Length - 6);
            if (!key.EndsWith(".skel", StringComparison.OrdinalIgnoreCase)) key += ".skel";
            var index = folders[folder].Value;
            if (index.ContainsKey(key)) return key;
            if (!allowNested) return null;
            var nested = key.Substring(0, key.Length - 5) + "/" + key.Substring(key.LastIndexOf('/') + 1);
            return index.ContainsKey(nested) ? nested : null;
        }

        private string FindFile(AssetFolder folder, string name, string[] extensions)
        {
            var index = folders[folder].Value;
            if (index.ContainsKey(LookupKey(name))) return name;
            foreach (var extension in extensions)
            {
                var candidate = name + extension;
                var key = LookupKey(candidate);
                if (key != null && index.ContainsKey(key)) return candidate;
            }
            return null;
        }
    }
}

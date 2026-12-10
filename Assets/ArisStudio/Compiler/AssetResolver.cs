using System;
using System.Collections.Generic;

namespace Aris.Compiler
{
    // Resolution is fixed to the Windows player's case and extension rules on every platform.
    public sealed class AssetResolver : IAssetResolver
    {
        private static readonly string[] Background = { ".jpg", ".png", ".jpeg" };
        private static readonly string[] Cover = { ".png", ".jpg", ".jpeg" };
        private static readonly string[] Audio = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] Effect = { ".wav", ".ogg", ".mp3" };
        private readonly Dictionary<AssetFolder, Lazy<Dictionary<string, string>>> folders =
            new Dictionary<AssetFolder, Lazy<Dictionary<string, string>>>();

        public AssetResolver(IAssetCatalog catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            foreach (AssetFolder folder in Enum.GetValues(typeof(AssetFolder)))
                folders.Add(folder, new Lazy<Dictionary<string, string>>(() => Index(catalog.GetRelativeFiles(folder))));
        }

        private static Dictionary<string, string> Index(IReadOnlyList<string> files)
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
        private static string LookupKey(string path)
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
            return (trySprSuffixFirst && TrySprite(candidate + "_spr", out assetName)) ||
                TrySprite(candidate, out assetName);
        }

        private bool TrySprite(string name, out string assetName)
        {
            assetName = string.Empty;
            var key = LookupKey(name);
            if (key == null) return false;
            var sprites = folders[AssetFolder.Spr].Value;
            if (sprites.ContainsKey(key + ".skel") || sprites.ContainsKey(key + ".atlas"))
            {
                assetName = name;
                return true;
            }
            // The legacy directory enumeration also accepts an exact filename, stripping its extension.
            if (!sprites.TryGetValue(key, out var file)) return false;
            var prefix = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1;
            var matched = name.Substring(0, prefix) + file.Substring(file.LastIndexOf('/') + 1);
            var dot = matched.LastIndexOf('.');
            assetName = dot > 0 ? matched.Substring(0, dot) : matched;
            return true;
        }

        public string ResolveFile(AssetKind kind, string requestedName, out bool exists)
        {
            AssetFolder folder;
            string[] extensions;
            switch (kind)
            {
                case AssetKind.Background: folder = AssetFolder.Background; extensions = Background; break;
                case AssetKind.Cover: folder = AssetFolder.Cover; extensions = Cover; break;
                case AssetKind.Bgm: folder = AssetFolder.Bgm; extensions = Audio; break;
                case AssetKind.Effect: folder = AssetFolder.SoundEffect; extensions = Effect; break;
                case AssetKind.Voice: folder = AssetFolder.Voice; extensions = Audio; break;
                case AssetKind.Ambience: folder = AssetFolder.SoundEffect; extensions = Audio; break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }

            exists = false;
            if (string.IsNullOrEmpty(requestedName)) return string.Empty;
            if (LookupKey(requestedName) != null)
            {
                var match = FindFile(folder, requestedName, extensions);
                if (match == null && kind == AssetKind.Ambience)
                    match = FindFile(AssetFolder.Bgm, requestedName, extensions);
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

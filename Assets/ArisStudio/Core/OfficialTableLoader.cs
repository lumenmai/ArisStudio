using System;
using System.IO;
using Aris.Compiler;
using UnityEngine;

namespace ArisStudio.Core
{
    internal static class OfficialTableLoader
    {
        private static string dataRoot;
        internal static event Action OnDataRootChanged;

        internal static void SetDataRoot(string root)
        {
            dataRoot = string.IsNullOrWhiteSpace(root) || SafePathResolver.IsHttpRoot(root) ? null : root;
            // Re-selecting the same workspace also refreshes tables installed or replaced in place.
            OnDataRootChanged?.Invoke();
        }

        internal static bool TryLoadTableText(string fileName, out string text, out string resolvedPath)
        {
            text = resolvedPath = null;
            if (dataRoot == null || string.IsNullOrWhiteSpace(fileName) ||
                fileName.Contains("/") || fileName.Contains("\\") ||
                !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;

            try
            {
                // TryResolveMedia checks the sibling Extra/Tables before Data/Tables.
                if (!SafePathResolver.TryResolveMedia(Path.Combine(dataRoot, "Tables"), fileName,
                        out _, out var path, out _) || !File.Exists(path)) return false;
                var file = new FileInfo(path);
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return false;

                var normalizedDataRoot = Path.GetFullPath(dataRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var extraRootRaw = AssetPaths.ExtraRoot(dataRoot);
                var normalizedExtraRoot = string.IsNullOrWhiteSpace(extraRootRaw)
                    ? null
                    : Path.GetFullPath(extraRootRaw)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var fullPath = Path.GetFullPath(path);
                var comparison = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                var logicalRoot = !string.IsNullOrEmpty(normalizedExtraRoot) &&
                    (fullPath.StartsWith(normalizedExtraRoot + Path.DirectorySeparatorChar, comparison) ||
                     string.Equals(fullPath, normalizedExtraRoot, comparison))
                    ? normalizedExtraRoot
                    : normalizedDataRoot;

                // Stop at the logical Data/Extra root so workspaces under an outer OneDrive/Junction still load official tables.
                for (var dir = file.Directory; dir != null; dir = dir.Parent)
                {
                    if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                    var dirFull = dir.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.Equals(dirFull, logicalRoot, comparison))
                        break;
                }

                var content = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(content)) return false;
                text = content;
                resolvedPath = path;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OfficialTables] Could not read {fileName}: {ex.Message}");
                return false;
            }
        }

        // One static cache per table. Only failed loads retry, on demand, without per-frame I/O.
        internal sealed class Cache<T> where T : class
        {
            private readonly string fileName;
            private readonly Func<string, T> parse;
            private readonly T fallback;
            private T loaded;
            private double nextRetry;
            private bool warned;

            internal Cache(string fileName, Func<string, T> parse, T fallback = null)
            {
                this.fileName = fileName;
                this.parse = parse;
                this.fallback = fallback;
                OnDataRootChanged += Reset;
            }

            private void Reset()
            {
                loaded = null;
                nextRetry = 0;
                warned = false;
            }

            internal T Value
            {
                get
                {
                    if (loaded != null) return loaded;
                    if (dataRoot == null || Time.realtimeSinceStartupAsDouble < nextRetry) return fallback;
                    nextRetry = Time.realtimeSinceStartupAsDouble + 3;
                    if (!TryLoadTableText(fileName, out var text, out _)) return fallback;
                    try
                    {
                        loaded = parse(text);
                        return loaded;
                    }
                    catch (Exception ex)
                    {
                        if (!warned) Debug.LogWarning($"[OfficialTables] Invalid {fileName}: {ex.Message}");
                        warned = true;
                        return fallback;
                    }
                }
            }
        }
    }
}

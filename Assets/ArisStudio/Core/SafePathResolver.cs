using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Aris.Compiler;

namespace ArisStudio.Core
{
    /// <summary>
    /// Security helper for validating relative script/asset paths against configured data roots,
    /// preventing directory traversal (..), arbitrary local file probing, unauthorized external URLs (SSRF),
    /// and unsafe external process command-line arguments.
    /// </summary>
    public static class SafePathResolver
    {
        private static readonly HashSet<string> AllowedFfmpegPresets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ultrafast",
            "superfast",
            "veryfast",
            "faster",
            "fast",
            "medium",
            "slow",
            "slower",
            "veryslow"
        };

        public static bool IsHttpRoot(string rootPathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(rootPathOrUrl))
            {
                return false;
            }

            var trimmed = rootPathOrUrl.Trim();
            return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        // Only factories supply these category roots. Script paths are always checked
        // against the selected category, never against the application directory.
        public static string ExtraDirectory(string dataDirectory)
        {
            if (string.IsNullOrEmpty(dataDirectory) || IsHttpRoot(dataDirectory)) return null;
            var directory = new DirectoryInfo(StripFileUriPrefix(dataDirectory));
            var parent = directory.Parent;
            if (parent == null) return null;
            var folder = directory.Name;
            if (parent.Name.Equals("Image", StringComparison.OrdinalIgnoreCase) ||
                parent.Name.Equals("L2D", StringComparison.OrdinalIgnoreCase) ||
                (parent.Name.Equals("Effect", StringComparison.OrdinalIgnoreCase) &&
                 folder.Equals("Emoticon", StringComparison.OrdinalIgnoreCase)))
            {
                folder = Path.Combine(parent.Name, folder);
                parent = parent.Parent;
            }
            var extra = AssetPaths.ExtraRoot(parent?.FullName);
            return extra == null ? null : Path.Combine(extra, folder);
        }

        public static IEnumerable<(string root, string name)> MediaLocations(string request, params string[] dataDirectories)
        {
            if (!IsSafeRelativeSubpath(request)) yield break;
            var name = request.Trim().Trim('"').Replace('\\', '/');
            foreach (var data in dataDirectories)
            {
                var extra = ExtraDirectory(data);
                if (extra == null) continue;
                var category = Path.GetFileName(extra);
                if (category == "Background" || category == "Cover") category = "Image/" + category;
                else if (category == "SpineBG") category = "L2D/SpineBG";
                else if (category == "Emoticon") category = "Effect/Emoticon";
                var relative = AssetPaths.Relative(name, category);
                if (IsSafeRelativeSubpath(relative)) yield return (extra, relative);
            }
            if (AssetPaths.IsExtra(name)) yield break;
            foreach (var data in dataDirectories)
                if (!string.IsNullOrEmpty(data)) yield return (data, name);
        }

        public static bool TryResolveMedia(string dataDirectory, string request,
            out string uri, out string localPath, out string error)
            => TryResolveMedia(dataDirectory, request, out uri, out localPath, out error, out _);

        internal static bool TryResolveMedia(string dataDirectory, string request,
            out string uri, out string localPath, out string error, out bool fromPublic)
        {
            fromPublic = false;
            uri = localPath = null;
            error = "Invalid media path or unavailable media root.";
            foreach (var location in MediaLocations(request, dataDirectory))
            {
                if (!TryResolveUnderRoot(location.root, location.name, out uri, out localPath, out error)) return false;
                if (localPath == null || File.Exists(localPath)) return true;
            }
            // An explicit Extra request stays in Extra. Preserve the original missing
            // path for factory error handlers when there is no matching public PNG.
            if (localPath != null && TryPublicEffect(dataDirectory, request.Trim().Trim('"'), out var fallback))
            {
                localPath = fallback;
                uri = new Uri(fallback).AbsoluteUri;
                fromPublic = true;
            }
            return uri != null;
        }

        // In both the editor and the player the local Data root is a sibling of
        // Public. Only flat effect PNGs and the Emoticon category have a third layer.
        internal static bool TryPublicEffect(string dataDirectory, string name, out string path)
        {
            path = null;
            if (string.IsNullOrEmpty(dataDirectory) || IsHttpRoot(dataDirectory) ||
                !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                !IsSafeRelativeSubpath(name)) return false;

            var category = new DirectoryInfo(StripFileUriPrefix(dataDirectory));
            name = name.Replace('\\', '/');
            if (name.StartsWith("Emoticon/", StringComparison.OrdinalIgnoreCase))
            {
                category = new DirectoryInfo(Path.Combine(category.FullName, "Emoticon"));
                name = name.Substring("Emoticon/".Length);
            }
            if (name.Contains('/')) return false;
            bool emoticon = category.Name.Equals("Emoticon", StringComparison.OrdinalIgnoreCase);
            var effect = emoticon ? category.Parent : category;
            var data = effect?.Parent;
            if (data?.Parent == null || !data.Name.Equals("Data", StringComparison.OrdinalIgnoreCase) ||
                !effect.Name.Equals("Effect", StringComparison.OrdinalIgnoreCase)) return false;

            var root = Path.Combine(data.Parent.FullName, "Public");
            var folder = Path.Combine(root, "Effect");
            if (!PhysicalDirectory(root) || !PhysicalDirectory(folder)) return false;
            if (emoticon)
            {
                folder = Path.Combine(folder, "Emoticon");
                if (!PhysicalDirectory(folder)) return false;
            }
            var file = new FileInfo(Path.Combine(folder, name));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            path = file.FullName;
            return true;

            static bool PhysicalDirectory(string directory)
            {
                var info = new DirectoryInfo(directory);
                return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0;
            }
        }

        /// <summary>
        /// Validates a relative path under <paramref name="baseDirOrUrl"/> and returns a safe URI for UnityWebRequest
        /// plus the normalized local file path (when backed by the local filesystem).
        /// Rejects embedded schemes (http://, file://, etc.), rooted paths, UNC paths, and '..' escapes.
        /// </summary>
        public static bool TryResolveUnderRoot(
            string baseDirOrUrl,
            string relativeSubPath,
            out string resolvedRequestUri,
            out string resolvedLocalPath,
            out string error)
        {
            resolvedRequestUri = null;
            resolvedLocalPath = null;
            error = null;

            if (string.IsNullOrWhiteSpace(baseDirOrUrl))
            {
                error = "Base directory is not configured.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(relativeSubPath))
            {
                error = "Asset relative path is empty.";
                return false;
            }

            var cleanedRel = relativeSubPath.Trim().Trim('"');
            if (cleanedRel.Length == 0)
            {
                error = "Asset relative path is empty.";
                return false;
            }

            if (cleanedRel.IndexOf("://", StringComparison.Ordinal) >= 0 ||
                cleanedRel.StartsWith("//", StringComparison.Ordinal) ||
                cleanedRel.StartsWith("\\\\", StringComparison.Ordinal))
            {
                error = $"External URI or UNC path is not permitted in relative asset reference: '{cleanedRel}'.";
                return false;
            }

            if (cleanedRel.IndexOf('\0') >= 0)
            {
                error = "Null byte in path is not permitted.";
                return false;
            }

            // Reject drive-rooted or slash-rooted paths in untrusted relative arguments.
            if (Path.IsPathRooted(cleanedRel) ||
                cleanedRel.StartsWith("/", StringComparison.Ordinal) ||
                cleanedRel.StartsWith("\\", StringComparison.Ordinal) ||
                cleanedRel.IndexOf(':') >= 0)
            {
                error = $"Rooted path is not permitted in relative asset reference: '{cleanedRel}'.";
                return false;
            }

            var normalizedSegments = cleanedRel.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (normalizedSegments.Length == 0)
            {
                error = "Asset relative path has no valid segments.";
                return false;
            }

            for (var i = 0; i < normalizedSegments.Length; i++)
            {
                var seg = normalizedSegments[i];
                if (seg == "." || seg == "..")
                {
                    error = $"Path traversal segment '{seg}' is not permitted in '{cleanedRel}'.";
                    return false;
                }
            }

            if (IsHttpRoot(baseDirOrUrl))
            {
                return TryResolveUnderHttpRoot(baseDirOrUrl.Trim(), normalizedSegments, out resolvedRequestUri, out error);
            }

            var localBase = StripFileUriPrefix(baseDirOrUrl.Trim());
            if (string.IsNullOrWhiteSpace(localBase))
            {
                error = "Local base directory is invalid.";
                return false;
            }

            try
            {
                var fullBase = Path.GetFullPath(localBase)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var relOsPath = string.Join(Path.DirectorySeparatorChar.ToString(), normalizedSegments);
                var candidateFull = Path.GetFullPath(Path.Combine(fullBase, relOsPath));

                var basePrefix = fullBase + Path.DirectorySeparatorChar;
                var comparison = IsCaseInsensitivePlatform()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                if (!candidateFull.StartsWith(basePrefix, comparison) &&
                    !string.Equals(candidateFull, fullBase, comparison))
                {
                    error = $"Resolved path escapes base directory: '{cleanedRel}'.";
                    return false;
                }

                // Reject symlinks/junctions inside the base root while allowing an outer OneDrive/junction hosting the workspace.
                var checkPath = candidateFull;
                while (!string.IsNullOrEmpty(checkPath))
                {
                    if ((File.Exists(checkPath) || Directory.Exists(checkPath)) &&
                        (File.GetAttributes(checkPath) & FileAttributes.ReparsePoint) != 0)
                    {
                        error = $"Resolved path traverses a symbolic link or junction: '{cleanedRel}'.";
                        return false;
                    }

                    if (string.Equals(checkPath, fullBase, comparison))
                    {
                        break;
                    }

                    var parent = Path.GetDirectoryName(checkPath);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, checkPath, comparison))
                    {
                        break;
                    }

                    checkPath = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                resolvedLocalPath = candidateFull;
                resolvedRequestUri = new Uri(candidateFull).AbsoluteUri;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid path '{cleanedRel}': {ex.Message}";
                return false;
            }
        }

        public static bool IsSafeRelativeSubpath(string relativeSubPath)
        {
            if (string.IsNullOrWhiteSpace(relativeSubPath))
            {
                return false;
            }

            var cleanedRel = relativeSubPath.Trim().Trim('"');
            if (cleanedRel.Length == 0 || cleanedRel.IndexOf('\0') >= 0)
            {
                return false;
            }

            if (cleanedRel.IndexOf("://", StringComparison.Ordinal) >= 0 ||
                cleanedRel.StartsWith("//", StringComparison.Ordinal) ||
                cleanedRel.StartsWith("\\\\", StringComparison.Ordinal) ||
                Path.IsPathRooted(cleanedRel) ||
                cleanedRel.StartsWith("/", StringComparison.Ordinal) ||
                cleanedRel.StartsWith("\\", StringComparison.Ordinal) ||
                cleanedRel.IndexOf(':') >= 0)
            {
                return false;
            }

            var segments = cleanedRel.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return false;
            }

            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i] == "." || segments[i] == "..")
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Convenience overload resolving a local filesystem path strictly confined under <paramref name="localBaseDir"/>.
        /// </summary>
        public static bool TryResolveUnderRoot(
            string localBaseDir,
            string relativeSubPath,
            out string resolvedLocalPath)
        {
            return TryResolveLocalFileUnderRoot(localBaseDir, relativeSubPath, out resolvedLocalPath, out _);
        }

        /// <summary>
        /// Resolves a local file path strictly confined under <paramref name="localBaseDir"/>.
        /// Returns false if <paramref name="localBaseDir"/> is an HTTP URL or if traversal is attempted.
        /// </summary>
        public static bool TryResolveLocalFileUnderRoot(
            string localBaseDir,
            string relativeSubPath,
            out string resolvedLocalPath,
            out string error)
        {
            resolvedLocalPath = null;
            if (IsHttpRoot(localBaseDir))
            {
                error = "Operation requires a local filesystem root.";
                return false;
            }

            return TryResolveUnderRoot(localBaseDir, relativeSubPath, out _, out resolvedLocalPath, out error) &&
                   !string.IsNullOrEmpty(resolvedLocalPath);
        }

        public static string StripFileUriPrefix(string pathOrUri)
        {
            if (string.IsNullOrWhiteSpace(pathOrUri))
            {
                return string.Empty;
            }

            var trimmed = pathOrUri.Trim();
            if (!trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) && parsed.IsFile)
            {
                return parsed.LocalPath;
            }

            var withoutScheme = trimmed.Substring("file://".Length);
            if (withoutScheme.Length >= 3 && withoutScheme[0] == '/' && withoutScheme[2] == ':')
            {
                return withoutScheme.Substring(1);
            }

            return withoutScheme;
        }

        public static string NormalizeFfmpegPreset(string preset, string fallback = "veryfast")
        {
            if (string.IsNullOrWhiteSpace(preset))
            {
                return fallback;
            }

            var trimmed = preset.Trim().ToLowerInvariant();
            return AllowedFfmpegPresets.Contains(trimmed) ? trimmed : fallback;
        }

        /// <summary>
        /// Safely quotes a single Windows/CommandLineToArgvW argument, escaping embedded quotes
        /// and doubling trailing backslashes before closing or embedded quotes.
        /// </summary>
        public static string QuoteCommandArgument(string arg)
        {
            if (string.IsNullOrEmpty(arg))
            {
                return "\"\"";
            }

            var sb = new StringBuilder(arg.Length + 8);
            sb.Append('"');
            var backslashCount = 0;
            for (var i = 0; i < arg.Length; i++)
            {
                var c = arg[i];
                if (c == '\\')
                {
                    backslashCount++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashCount * 2 + 1);
                    sb.Append('"');
                    backslashCount = 0;
                }
                else
                {
                    if (backslashCount > 0)
                    {
                        sb.Append('\\', backslashCount);
                        backslashCount = 0;
                    }
                    sb.Append(c);
                }
            }

            if (backslashCount > 0)
            {
                sb.Append('\\', backslashCount * 2);
            }

            sb.Append('"');
            return sb.ToString();
        }

        private static bool TryResolveUnderHttpRoot(
            string httpBaseUrl,
            string[] segments,
            out string resolvedRequestUri,
            out string error)
        {
            resolvedRequestUri = null;
            error = null;

            var normalizedBase = httpBaseUrl.EndsWith("/", StringComparison.Ordinal)
                ? httpBaseUrl
                : httpBaseUrl + "/";

            if (!Uri.TryCreate(normalizedBase, UriKind.Absolute, out var baseUri) ||
                (!string.Equals(baseUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                error = $"Invalid HTTP base URL: '{httpBaseUrl}'.";
                return false;
            }

            var escapedSegments = new string[segments.Length];
            for (var i = 0; i < segments.Length; i++)
            {
                escapedSegments[i] = Uri.EscapeDataString(segments[i]);
            }

            var relUriText = string.Join("/", escapedSegments);
            if (!Uri.TryCreate(baseUri, relUriText, out var combined) ||
                !string.Equals(combined.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(combined.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                combined.Port != baseUri.Port ||
                !combined.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal))
            {
                error = "Resolved URL escaped configured HTTP data root.";
                return false;
            }

            resolvedRequestUri = combined.AbsoluteUri;
            return true;
        }

        private static bool IsCaseInsensitivePlatform()
        {
            var platform = Environment.OSVersion.Platform;
            return platform == PlatformID.Win32NT ||
                   platform == PlatformID.Win32Windows ||
                   platform == PlatformID.Win32S ||
                   platform == PlatformID.WinCE;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aris.Compiler;
using ArisStudio.Core;
using ArisStudio.Sound;

namespace ArisStudio
{
    internal sealed class UnityAssetCatalog : IAssetCatalog
    {
        private readonly Dictionary<AssetFolder, IReadOnlyList<string>> folders =
            new Dictionary<AssetFolder, IReadOnlyList<string>>();
        private IReadOnlyDictionary<int, SoundFactory.OfficialBgmEntry> snapshotRows;
        private string snapshotId;

        public string SnapshotId
        {
            get
            {
                // Share the parsed external table with playback. Catalogs can outlive a reload.
                var rows = SoundFactory.OfficialBgmRows;
                if (!ReferenceEquals(rows, snapshotRows))
                {
                    snapshotId = ComputeSnapshotId(rows.Values);
                    snapshotRows = rows;
                }
                return snapshotId;
            }
        }

        internal UnityAssetCatalog(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || SafePathResolver.IsHttpRoot(root)) root = null;
            else if (root.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                root = Uri.TryCreate(root, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;

            foreach (AssetFolder folder in Enum.GetValues(typeof(AssetFolder)))
                folders.Add(folder, ReadMedia(root, folder));
        }

        public IReadOnlyList<string> GetRelativeFiles(AssetFolder folder) => folders[folder];

        public bool TryGetOfficialBgm(int id, out OfficialBgmRow row)
        {
            if (SoundFactory.TryGetOfficialBgm(id, out var entry))
            {
                row = new OfficialBgmRow(entry.Id, entry.Path, entry.Volume, entry.LoopStartTime,
                    entry.LoopEndTime, entry.LoopTranstionTime, entry.LoopOffsetTime);
                return true;
            }
            row = default;
            return false;
        }

        internal static IReadOnlyList<string> ReadMedia(string root, AssetFolder folder)
        {
            var data = ReadFolder(root, folder);
            var extra = ReadFolder(AssetPaths.ExtraRoot(root), folder);
            if (extra.Count == 0) return data;
            return Array.AsReadOnly(data.Concat(extra.Select(file => AssetPaths.CatalogKey(folder, file, true)))
                .OrderBy(file => file, StringComparer.Ordinal).ToArray());
        }

        private static IReadOnlyList<string> ReadFolder(string root, AssetFolder folder)
        {
            var subdir = AssetPaths.Folder(folder);
            if (root == null || !SafePathResolver.TryResolveUnderRoot(root, subdir, out var directory))
                return Array.Empty<string>();

            var files = new List<string>();
            var start = new DirectoryInfo(directory);
            var normalizedRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Do not follow a junction inside the logical Data/Extra root or its descendants,
            // while allowing workspaces hosted under an outer junction/OneDrive/mount point.
            for (var parent = start; parent != null; parent = parent.Parent)
            {
                if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                    return Array.Empty<string>();
                var parentFull = parent.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(parentFull, normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    break;
            }
            Collect(start, "", files);
            files.Sort(StringComparer.Ordinal);
            return files.AsReadOnly();
        }

        private static void Collect(DirectoryInfo directory, string prefix, List<string> files)
        {
            FileSystemInfo[] entries;
            try { entries = directory.GetFileSystemInfos(); }
            catch (UnauthorizedAccessException) { return; }
            catch (IOException) { return; }
            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var name = prefix + entry.Name;
                if (entry is DirectoryInfo child) Collect(child, name + "/", files);
                else files.Add(name);
            }
        }

        private string ComputeSnapshotId(IEnumerable<SoundFactory.OfficialBgmEntry> rows)
        {
            var bgmDigest = CompilerFingerprint.Hash(writer =>
            {
                var entries = rows.OrderBy(row => row.Id).ToArray();
                writer.Write(entries.Length);
                foreach (var row in entries)
                {
                    writer.Write(row.Id);
                    CompilerFingerprint.WriteString(writer, row.Path);
                    CompilerFingerprint.WriteFloat(writer, row.Volume);
                    CompilerFingerprint.WriteFloat(writer, row.LoopStartTime);
                    CompilerFingerprint.WriteFloat(writer, row.LoopEndTime);
                    CompilerFingerprint.WriteFloat(writer, row.LoopTranstionTime);
                    CompilerFingerprint.WriteFloat(writer, row.LoopOffsetTime);
                }
            });
            return CompilerFingerprint.Hex(CompilerFingerprint.Hash(writer =>
            {
                CompilerFingerprint.WriteString(writer, "aris.asset-catalog/windows-v1");
                foreach (AssetFolder folder in Enum.GetValues(typeof(AssetFolder)))
                {
                    if (!AssetPaths.IncludeInSnapshot(folder, folders[folder].Count)) continue;
                    CompilerFingerprint.WriteString(writer, folder.ToString());
                    writer.Write(folders[folder].Count);
                    foreach (var file in folders[folder]) CompilerFingerprint.WriteString(writer, file);
                }
                writer.Write(bgmDigest.Length);
                writer.Write(bgmDigest);
            }));
        }
    }
}

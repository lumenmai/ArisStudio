using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace ArisStudio.Core
{
    internal static class RuntimeFontArchive
    {
        private const int MaxEntries = 256;
        private const long MaxBytes = 256L * 1024 * 1024;
        private static readonly uint[] CrcTable = BuildCrcTable();

        internal static bool IsFace(string name)
        {
            var ext = Path.GetExtension(name);
            return ext.Equals(".otf", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBundle(string name) =>
            name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(RuntimeFontResolver.JapaneseBundle, StringComparison.OrdinalIgnoreCase);

        internal static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Reparse point rejected: {path}");
        }

        internal static void Import(string root, bool official)
        {
            if (Directory.GetFiles(root, "*.zip").Length == 0) return;
            var path = Path.Combine(root, ".font-import.lock");
            if (File.Exists(path)) RejectLink(path);
            FileStream handle = null;
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    // Keep ownership and removal atomic when two players start together.
                    handle = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, 4096, FileOptions.DeleteOnClose);
                    break;
                }
                catch (IOException) when (attempt < 5) { Thread.Sleep(60); }
            }

            using (handle)
            {
                foreach (var zip in Directory.GetFiles(root, "*.zip"))
                {
                    if (!Path.GetExtension(zip).Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        RejectLink(zip);
                        ImportOne(root, zip, official);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[ArisStudio] Font ZIP retained: {Path.GetFileName(zip)} ({ex.Message})");
                    }
                }
            }
        }

        private static void ImportOne(string root, string zip, bool official)
        {
            var stage = Path.Combine(root, ".font-stage-" + Guid.NewGuid().ToString("N"));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var installed = new List<string>();
            var alreadyInstalled = false;
            var keepSource = official;
            var source = new FileInfo(zip);
            var originalSize = source.Length;
            var originalTime = source.LastWriteTimeUtc;
            if (originalSize > MaxBytes + 1024 * 1024) throw new InvalidDataException("ZIP too large");
            Directory.CreateDirectory(stage);
            try
            {
                RejectLink(stage);
                using (var stream = File.OpenRead(zip))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count > MaxEntries) throw new InvalidDataException("Too many entries");
                    // Preserve mixed Extra ZIPs and skip already imported faces on later scans.
                    if (!official)
                    {
                        foreach (var entry in archive.Entries)
                            if (IsBundle(entry.Name)) { keepSource = true; break; }
                    }
                    var remaining = MaxBytes;
                    var buffer = new byte[65536];
                    foreach (var entry in archive.Entries)
                    {
                        var name = SafeLeaf(entry);
                        if (entry.Length < 0 || entry.Length > remaining)
                            throw new InvalidDataException("Expanded size exceeds 256 MiB");
                        remaining -= entry.Length;
                        // Flatten wrapper directories. No archive path ever creates a directory.
                        if (name == null || (!IsFace(name) && !(official && IsBundle(name))))
                        {
                            CopyChecked(entry, Stream.Null, buffer);
                            continue;
                        }
                        var dest = Path.Combine(root, name);
                        // Never replace an installed face when rescanning retained ZIPs.
                        if (keepSource && File.Exists(dest))
                        {
                            RejectLink(dest);
                            alreadyInstalled = true;
                            continue;
                        }
                        if (!names.Add(name) || File.Exists(dest) || Directory.Exists(dest))
                            throw new IOException($"Font name conflict: {name}");
                        var temp = Path.Combine(stage, name);
                        using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            CopyChecked(entry, output, buffer);
                        Validate(temp);
                        VerifyFontContent(temp);
                    }
                }
                if (names.Count == 0 && !alreadyInstalled) throw new InvalidDataException("No supported font files");
                foreach (var name in names)
                {
                    var path = Path.Combine(root, name);
                    File.Move(Path.Combine(stage, name), path);
                    installed.Add(path);
                    Validate(path);
                }
                Directory.Delete(stage);
                source.Refresh();
                RejectLink(zip);
                if (source.Length != originalSize || source.LastWriteTimeUtc != originalTime)
                    throw new IOException("ZIP changed during import");
                if (!keepSource) File.Delete(zip);
            }
            catch
            {
                foreach (var path in installed) TryRemove(path);
                if (Directory.Exists(stage))
                {
                    RejectLink(stage);
                    foreach (var name in names) TryRemove(Path.Combine(stage, name));
                    Directory.Delete(stage);
                }
                throw;
            }
            if (names.Count > 0)
                Debug.Log($"[ArisStudio] Imported {names.Count} fonts from {Path.GetFileName(zip)} (kept source: {keepSource})");
        }

        // A structurally plausible header alone is insufficient to discard a user's archive.
        private static void VerifyFontContent(string path)
        {
            if (IsFace(path))
            {
                if (FontEngine.LoadFontFace(path, 16) != FontEngineError.Success)
                    throw new InvalidDataException($"Unreadable font: {Path.GetFileName(path)}");
                FontEngine.UnloadFontFace();
                return;
            }
            var bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null) throw new InvalidDataException("Unreadable UnityFS bundle");
            try
            {
                if (bundle.LoadAllAssets<Font>().Length == 0)
                    throw new InvalidDataException("No fonts in UnityFS bundle");
            }
            finally { bundle.Unload(true); }
        }

        private static void TryRemove(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { Debug.LogWarning($"[ArisStudio] Font rollback failed: {ex.Message}"); }
        }

        private static string SafeLeaf(ZipArchiveEntry entry)
        {
            var attr = entry.ExternalAttributes;
            var kind = (attr >> 16) & 0xf000;
            if ((attr & (int)FileAttributes.ReparsePoint) != 0 ||
                (kind != 0 && kind != 0x8000 && kind != 0x4000))
                throw new InvalidDataException($"Link or special file: {entry.FullName}");
            var path = entry.FullName.Replace('\\', '/');
            var directory = path.EndsWith("/", StringComparison.Ordinal);
            if (directory) path = path.Substring(0, path.Length - 1);
            if (path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path))
                throw new InvalidDataException($"Absolute ZIP path: {entry.FullName}");
            var parts = path.Split('/');
            foreach (var part in parts)
            {
                if (part.Length == 0 || part.Length > 255 || part == ".." ||
                    part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(":"))
                    throw new InvalidDataException($"Unsafe ZIP path: {entry.FullName}");
                var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (stem == "CON" || stem == "AUX" || stem == "NUL" || stem == "PRN" ||
                    stem == "CONIN$" || stem == "CONOUT$" || stem == "CLOCK$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                     "0123456789¹²³".IndexOf(stem[3]) >= 0))
                    throw new InvalidDataException($"Reserved ZIP path: {entry.FullName}");
            }
            if (directory || kind == 0x4000 || (attr & (int)FileAttributes.Directory) != 0)
            {
                if (entry.Length != 0) throw new InvalidDataException($"Invalid directory: {path}");
                return null;
            }
            return parts[parts.Length - 1];
        }

        // Unity's Mono ZipArchive reader does not verify the stored CRC on extraction.
        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                var value = i;
                for (int bit = 0; bit < 8; bit++)
                    value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
                table[i] = value;
            }
            return table;
        }

        private static void CopyChecked(ZipArchiveEntry entry, Stream output, byte[] buffer)
        {
            long left = entry.Length;
            uint crc = uint.MaxValue;
            using (var input = entry.Open())
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    left -= read;
                    if (left < 0) throw new InvalidDataException($"Invalid length: {entry.FullName}");
                    for (int i = 0; i < read; i++) crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
                    output.Write(buffer, 0, read);
                }
            }
            if (left != 0 || ~crc != entry.Crc32) throw new InvalidDataException($"Corrupt entry: {entry.FullName}");
        }

        private static uint Read32(BinaryReader reader) =>
            ((uint)reader.ReadByte() << 24) | ((uint)reader.ReadByte() << 16) |
            ((uint)reader.ReadByte() << 8) | reader.ReadByte();

        internal static void Validate(string path)
        {
            RejectLink(path);
            using (var input = File.OpenRead(path))
            using (var reader = new BinaryReader(input))
            {
                var magic = Read32(reader);
                if (IsBundle(Path.GetFileName(path)))
                {
                    if (magic != 0x556e6974 || Read32(reader) != 0x79465300 || Read32(reader) < 6)
                        throw new InvalidDataException("Invalid UnityFS header");
                    for (int i = 0; i < 2; i++)
                        while (reader.ReadByte() != 0)
                            if (input.Position > 512) throw new InvalidDataException("Invalid UnityFS version");
                    var size = ((long)Read32(reader) << 32) | Read32(reader);
                    if (size != input.Length || input.Position + 12 >= size)
                        throw new InvalidDataException("Invalid UnityFS size");
                    return;
                }
                if (Path.GetExtension(path).Equals(".ttc", StringComparison.OrdinalIgnoreCase))
                {
                    var version = Read32(reader);
                    var count = Read32(reader);
                    if (magic != 0x74746366 || (version != 0x10000 && version != 0x20000) || count == 0 || count > 256)
                        throw new InvalidDataException("Invalid TTC header");
                    for (int i = 0; i < count; i++)
                    {
                        input.Position = 12 + i * 4;
                        input.Position = Read32(reader);
                        CheckFace(reader, Read32(reader));
                    }
                }
                else CheckFace(reader, magic);
            }
        }

        private static void CheckFace(BinaryReader reader, uint magic)
        {
            var stream = reader.BaseStream;
            var count = Read32(reader) >> 16;
            Read32(reader);
            if ((magic != 0x10000 && magic != 0x4f54544f && magic != 0x74727565) ||
                count == 0 || count > 4096 || stream.Position + count * 16 > stream.Length)
                throw new InvalidDataException("Invalid SFNT header");
            bool head = false, cmap = false, outlines = false;
            for (var i = 0; i < count; i++)
            {
                var tag = Read32(reader);
                Read32(reader);
                var offset = Read32(reader);
                var size = Read32(reader);
                if ((long)offset + size > stream.Length) throw new InvalidDataException("Truncated SFNT table");
                if (size == 0) continue;
                head |= tag == 0x68656164 && size >= 54; // head
                cmap |= tag == 0x636d6170; // cmap
                outlines |= tag == 0x676c7966 || tag == 0x43464620 || tag == 0x43464632; // glyf, CFF, CFF2
            }
            if (!head || !cmap || !outlines) throw new InvalidDataException("Missing SFNT tables");
        }
    }
}

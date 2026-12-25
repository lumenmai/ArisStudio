using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using UnityEngine;

namespace ArisStudio.Sound
{
    // Both playback paths use the same half-open interval in source sample frames.
    internal readonly struct CustomBgmLoop
    {
        public readonly int Start;
        public readonly int End;
        public bool Valid => End > Start;

        public CustomBgmLoop(AudioClip clip, double start, double end)
        {
            Start = (int)Math.Round(start * clip.frequency);
            End = end >= clip.length ? clip.samples : Math.Min(clip.samples, (int)Math.Round(end * clip.frequency));
        }
    }

    internal sealed class CustomBgmMetadata
    {
        [DataContract]
        private sealed class Metadata
        {
            [DataMember] public int version { get; set; }
            [DataMember] public Dictionary<string, Entry> bgm { get; set; }
            [DataMember] public Dictionary<string, Entry> dataBgm { get; set; }
            [DataMember] public Dictionary<string, Entry> dataBgmById { get; set; }
        }

        [DataContract]
        private sealed class Entry
        {
            [DataMember] public object loopStart { get; set; }
            [DataMember] public object loopEnd { get; set; }
        }

        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Entry> dataEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Entry> byId = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private string cachedPath;
        private DateTime modified;
        private long size;

        private void Refresh(string file)
        {
            var info = new FileInfo(file);
            if (info.Exists && cachedPath == file && modified == info.LastWriteTimeUtc && size == info.Length) return;

            cachedPath = null;
            entries.Clear();
            dataEntries.Clear();
            byId.Clear();
            if (!info.Exists) return;
            var reader = new DataContractJsonSerializer(typeof(Metadata),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            using (var stream = File.OpenRead(file))
            {
                // The JSON reader in Unity's Mono runtime does not consume a UTF-8 BOM.
                if (stream.ReadByte() != 0xef || stream.ReadByte() != 0xbb || stream.ReadByte() != 0xbf)
                    stream.Position = 0;
                var meta = (Metadata)reader.ReadObject(stream);
                if (meta?.version == 1 && meta.bgm != null)
                    foreach (var pair in meta.bgm) entries[pair.Key.Replace('\\', '/')] = pair.Value;
                if (meta?.version == 1 && meta.dataBgm != null)
                    foreach (var pair in meta.dataBgm) dataEntries[pair.Key.Replace('\\', '/')] = pair.Value;
                if (meta?.version == 1 && meta.dataBgmById != null)
                    foreach (var pair in meta.dataBgmById) byId[pair.Key.Replace('\\', '/')] = pair.Value;
            }
            modified = info.LastWriteTimeUtc;
            size = info.Length;
            cachedPath = file;
        }

        private static double Seconds(object value)
        {
            // Reject JSON strings and booleans even when convertible to a number.
            if (value == null) return 0;
            return value is int || value is long || value is decimal || value is double
                ? Convert.ToDouble(value) : double.NaN;
        }

        public CustomBgmLoop Find(string directory, string relativePath, AudioClip clip, bool data = false, int id = 0)
        {
            try
            {
                Refresh(Path.Combine(Path.GetDirectoryName(directory), "custom_meta.json"));
                Entry entry;
                if (data)
                {
                    // Data overrides are exact relative filenames, never legacy Extra aliases.
                    var path = relativePath.Replace('\\', '/');
                    if ((id <= 0 || !byId.TryGetValue(id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + path, out entry)) &&
                        !dataEntries.TryGetValue(path, out entry)) return default;
                }
                else if (!entries.TryGetValue(relativePath, out entry) &&
                    !entries.TryGetValue(Path.GetFileName(relativePath), out entry) &&
                    !entries.TryGetValue(Path.GetFileNameWithoutExtension(relativePath), out entry)) return default;
                if (entry == null) return default;

                var start = Seconds(entry.loopStart);
                var end = Seconds(entry.loopEnd);
                if (!double.IsFinite(start) || !double.IsFinite(end)) return default;
                start = Math.Max(0, start);
                if (end <= 0 || end >= clip.length) end = clip.length;
                if ((float)(end - start) < 0.05f) return default;
                if (start <= 0.001 && end >= clip.length - 0.001)
                    return data ? new CustomBgmLoop(clip, 0, clip.length) : default;
                return new CustomBgmLoop(clip, start, end);
            }
            catch (Exception)
            {
                // Optional file, including an incomplete save. Retry on the next load or preview.
                cachedPath = null;
                entries.Clear();
                dataEntries.Clear();
                byId.Clear();
                return default;
            }
        }
    }
}

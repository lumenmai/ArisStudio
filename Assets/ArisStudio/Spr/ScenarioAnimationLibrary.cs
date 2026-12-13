using System;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Spr
{
    // Field names are the version 1 wire format shared with the asset worker.
    internal static class ScenarioAnimationLibrary
    {
        [Serializable]
        internal sealed class Track
        {
            public string prop;
            public float[] keys;
            public bool stepped;
        }

        [Serializable]
        internal sealed class EmoNode
        {
            public string spriteName;
            public int width, height;
            public float initX, initY, pivotX, pivotY;
            public float initScaleX = 1f, initScaleY = 1f, initRotZ, initAlpha = 1f;
            public float hideAt = -1f;
            public int parentIndex = -1;
            public Track[] tracks;
        }

        [Serializable]
        internal sealed class EmoClip
        {
            public string key;
            public float duration;
            public EmoNode[] nodes;
            [NonSerialized] public bool procedural;
        }

        [Serializable]
        internal sealed class CharacterAction
        {
            public string name;
            public float duration;
            public Track[] tracks;
        }

        [Serializable]
        private sealed class Emoticons
        {
            public int version;
            public EmoClip[] clips;
        }

        [Serializable]
        private sealed class Actions
        {
            public int version;
            public CharacterAction[] actions;
        }

        private static readonly Table<EmoClip> Emotions = new Table<EmoClip>("EmoticonAnimations.json", ParseEmotions);
        private static readonly Table<CharacterAction> Motions = new Table<CharacterAction>("CharacterActions.json", ParseActions);

        internal static void SetDataRoot(string root)
        {
            var directory = string.IsNullOrWhiteSpace(root) ? null :
                SafePathResolver.IsHttpRoot(root) ? root.Trim().TrimEnd('/') + "/Effect" :
                Path.Combine(SafePathResolver.StripFileUriPrefix(root), "Effect");
            Emotions.Load(directory);
            Motions.Load(directory);
        }

        internal static EmoClip GetEmoticon(string key) => Emotions.Get(key);
        internal static CharacterAction GetAction(string name) => Motions.Get(name);

        // Never replace the data under a running playback. A later trigger sees the new table.
        private sealed class Table<T> where T : class
        {
            private readonly string file;
            private readonly Func<string, Dictionary<string, T>> parse;
            private string directory;
            private Dictionary<string, T> entries;
            private UnityWebRequest pending;
            private float retryAt;
            private bool warned;

            internal Table(string file, Func<string, Dictionary<string, T>> parse)
            {
                this.file = file;
                this.parse = parse;
            }

            internal void Load(string path)
            {
                var previous = pending;
                pending = null;
                previous?.Dispose();
                directory = path;
                entries = null;
                warned = false;
                retryAt = 0f;
                Retry();
            }

            internal T Get(string key)
            {
                if (entries == null) Retry();
                return entries != null && entries.TryGetValue(key, out var item) ? item : null;
            }

            private void Retry()
            {
                if (directory == null || pending != null || Time.realtimeSinceStartup < retryAt) return;
                retryAt = Time.realtimeSinceStartup + 3f;
                try
                {
                    // TryResolveMedia checks Extra first and can return a validated but missing Data path.
                    if (!SafePathResolver.TryResolveMedia(directory, file, out var uri, out var local, out _))
                    {
                        Warn("unavailable");
                        return;
                    }

                    if (local != null)
                    {
                        if (File.Exists(local)) Decode(File.ReadAllText(local));
                        else Warn("missing");
                        return;
                    }

                    var request = pending = UnityWebRequest.Get(uri);
                    request.redirectLimit = 0;
                    request.timeout = 15;
                    request.SendWebRequest().completed += _ =>
                    {
                        if (pending != request) return;
                        pending = null;
                        using (request)
                        {
                            if (request.result == UnityWebRequest.Result.Success) Decode(request.downloadHandler.text);
                            else Warn("download failed");
                        }
                    };
                }
                catch (Exception ex)
                {
                    pending?.Dispose();
                    pending = null;
                    Warn(ex.GetType().Name);
                }
            }

            private void Decode(string json)
            {
                try
                {
                    var table = string.IsNullOrWhiteSpace(json) ? null : parse(json);
                    if (table == null || table.Count == 0) Warn("empty, invalid or unsupported version");
                    else entries = table;
                }
                catch (Exception ex)
                {
                    Warn(ex.GetType().Name);
                }
            }

            private void Warn(string reason)
            {
                if (warned) return;
                warned = true;
                Debug.LogWarning($"[ScenarioAnimation] {file}: {reason}. Using procedural animation.");
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool ValidTracks(Track[] tracks, int stride)
        {
            if (tracks == null) return false;
            var props = new HashSet<string>(StringComparer.Ordinal);
            foreach (var track in tracks)
            {
                var keys = track?.keys;
                if (keys == null || keys.Length == 0 || keys.Length % stride != 0 ||
                    !props.Add(track.prop)) return false;
                if (stride == 2)
                {
                    if (track.prop is not ("LocalPosX" or "LocalPosY" or "LocalScaleX" or "LocalScaleY" or "LocalEulerZ" or "Alpha"))
                        return false;
                }
                else if (track.prop is not ("PosX" or "PosY" or "ScaleY" or "RotZ" or "RotW")) return false;

                for (var i = 0; i < keys.Length; i++)
                    if (!Finite(keys[i]) || (i >= stride && i % stride == 0 && keys[i] <= keys[i - stride]))
                        return false;
            }
            return stride == 2 || (props.Count > 0 && props.Contains("RotZ") == props.Contains("RotW"));
        }

        private static bool ValidNodes(EmoNode[] nodes)
        {
            if (nodes == null || nodes.Length == 0 || nodes.Length > 128) return false;
            foreach (var node in nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.spriteName) ||
                    node.width <= 0 || node.height <= 0 || !Finite(node.initX) || !Finite(node.initY) ||
                    !Finite(node.pivotX) || !Finite(node.pivotY) || !Finite(node.initScaleX) ||
                    !Finite(node.initScaleY) || !Finite(node.initRotZ) || !Finite(node.initAlpha) ||
                    !Finite(node.hideAt) || !ValidTracks(node.tracks, 2)) return false;
                // A parent may come later in the file. Reject cycles and dangling indices.
                var parent = node.parentIndex;
                for (var depth = 1; parent != -1; depth++)
                {
                    if (parent < 0 || parent >= nodes.Length || nodes[parent] == null || depth >= nodes.Length)
                        return false;
                    parent = nodes[parent].parentIndex;
                }
            }
            return true;
        }

        private static Dictionary<string, EmoClip> ParseEmotions(string json)
        {
            var data = JsonUtility.FromJson<Emoticons>(json);
            if (data?.version != 1 || data.clips == null) return null;
            var result = new Dictionary<string, EmoClip>(StringComparer.Ordinal);
            foreach (var clip in data.clips)
            {
                if (string.IsNullOrWhiteSpace(clip?.key) || !Finite(clip.duration) || clip.duration <= 0f ||
                    !ValidNodes(clip.nodes)) continue;
                result.Add(clip.key, clip);
            }
            return result;
        }

        private static Dictionary<string, CharacterAction> ParseActions(string json)
        {
            var data = JsonUtility.FromJson<Actions>(json);
            if (data?.version != 1 || data.actions == null) return null;
            var result = new Dictionary<string, CharacterAction>(StringComparer.Ordinal);
            foreach (var action in data.actions)
            {
                if (string.IsNullOrWhiteSpace(action?.name) || !Finite(action.duration) || action.duration <= 0f ||
                    !ValidTracks(action.tracks, 5)) continue;
                result.Add(action.name, action);
            }
            return result;
        }
    }
}

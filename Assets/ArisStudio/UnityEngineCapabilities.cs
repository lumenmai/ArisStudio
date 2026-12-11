using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Aris.Compiler;
using UnityEngine;

namespace ArisStudio
{
    internal sealed class UnityEngineCapabilities : IEngineCapabilities
    {
        internal static readonly UnityEngineCapabilities Instance = new UnityEngineCapabilities();

        private static readonly Lazy<string> Profile = new Lazy<string>(ComputeProfileId);

        private static string ComputeProfileId()
        {
            var tableDigest = CompilerFingerprint.Hash(writer =>
            {
                var rows = OfficialTransitions.Value;
                writer.Write(rows?.Count ?? 0);
                if (rows == null) return;
                foreach (var row in rows.Values.OrderBy(row => row.Name))
                {
                    writer.Write((ulong)row.Name);
                    CompilerFingerprint.WriteString(writer, row.TransitionOut);
                    CompilerFingerprint.WriteString(writer, row.TransitionIn);
                    writer.Write(row.TransitionOutDuration);
                    writer.Write(row.TransitionInDuration);
                    CompilerFingerprint.WriteString(writer, row.TransitionOutResource);
                    CompilerFingerprint.WriteString(writer, row.TransitionInResource);
                }
            });
            return CompilerFingerprint.Hex(CompilerFingerprint.Hash(writer =>
            {
                // Bump the capability version when the staged-transition alias or direction rules change.
                CompilerFingerprint.WriteString(writer, CompilerFingerprint.StagedTransitionVersion);
                writer.Write(tableDigest.Length);
                writer.Write(tableDigest);
            }));
        }

        public string ProfileId => Profile.Value;

        public bool SupportsStagedTransition(string type) =>
            ScreenEffect.TransitionController.SupportsStagedTransition(type);

        public IOfficialTransitionResult LookupOfficialTransition(string idToken)
        {
            var rows = OfficialTransitions.Value;
            if (rows == null) return OfficialTransitionResult.Failure(TransitionStatus.TableUnavailable);
            if (!rows.TryGetValue(idToken, out var row)) return OfficialTransitionResult.Failure(TransitionStatus.UnknownId);
            return OfficialTransitionResult.Resolve(this, row.TransitionOut, row.TransitionOutResource,
                row.TransitionOutDuration, row.TransitionIn, row.TransitionInResource, row.TransitionInDuration);
        }

        [Serializable]
        private sealed class OfficialTransitionRow
        {
            public long Name;
            public string TransitionOut;
            public string TransitionIn;
            public int TransitionOutDuration;
            public int TransitionInDuration;
            public string TransitionOutResource;
            public string TransitionInResource;
        }

        [Serializable]
        private sealed class OfficialTransitionTable
        {
            public OfficialTransitionRow[] Entries;
        }

        private static readonly Lazy<Dictionary<string, OfficialTransitionRow>> OfficialTransitions =
            new Lazy<Dictionary<string, OfficialTransitionRow>>(LoadOfficialTransitionTable);

        private static Dictionary<string, OfficialTransitionRow> LoadOfficialTransitionTable()
        {
            const string resource = "scenario_transition_table";
            try
            {
                var asset = Resources.Load<TextAsset>(resource);
                if (asset == null)
                    throw new InvalidDataException("Resource missing.");
                var table = JsonUtility.FromJson<OfficialTransitionTable>(asset.text);
                if (table?.Entries == null || table.Entries.Length == 0)
                    throw new InvalidDataException("No transition rows.");
                var rows = new Dictionary<string, OfficialTransitionRow>(table.Entries.Length, StringComparer.Ordinal);
                foreach (var row in table.Entries)
                {
                    if (row == null || row.Name <= 0 || string.IsNullOrWhiteSpace(row.TransitionOut) ||
                        string.IsNullOrWhiteSpace(row.TransitionIn) ||
                        row.TransitionOutDuration <= 0 || row.TransitionInDuration <= 0)
                        throw new InvalidDataException($"Invalid transition row (ID {row?.Name}).");
                    rows.Add(row.Name.ToString(CultureInfo.InvariantCulture), row);
                }
                return rows;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ScriptPreprocessor] Could not load {resource}.json: {ex.Message}");
                return null;
            }
        }
    }
}

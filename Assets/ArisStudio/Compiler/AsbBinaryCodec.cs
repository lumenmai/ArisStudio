using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.CompilerServices;
using ArisStudio;

[assembly: InternalsVisibleTo("Aris.Compiler.Tests")]

namespace Aris.Compiler
{
    internal static class AsbWire
    {
        internal static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }

        internal static void Tag(BinaryWriter w, string tag) => w.Write(Encoding.ASCII.GetBytes(tag));
        internal static void Expect(BinaryReader r, string tag) =>
            Check(Encoding.ASCII.GetString(Bytes(r, 4)) == tag, "Expected " + tag.Replace("\0", "\\0") + " tag.");

        internal static void Version(BinaryReader r)
        {
            ushort major = r.ReadUInt16(), minor = r.ReadUInt16();
            Check(major == 1 && minor == 0, "Unsupported format version " + major + "." + minor + " (expected 1.0).");
        }

        internal static void Blob(BinaryWriter w, byte[] bytes) { w.Write((uint)bytes.Length); w.Write(bytes); }
        internal static void Str(BinaryWriter w, string text) => Blob(w, AsbText.Utf8.GetBytes(text));
        internal static byte[] Blob(BinaryReader r) => Bytes(r, r.ReadUInt32());
        internal static string Str(BinaryReader r) => AsbText.Utf8.GetString(Blob(r));
        internal static long Remaining(BinaryReader r) => r.BaseStream.Length - r.BaseStream.Position;
        internal static byte[] Bytes(BinaryReader r, ulong length)
        {
            Check(length <= int.MaxValue && length <= (ulong)Remaining(r), "Invalid binary payload length.");
            var bytes = r.ReadBytes((int)length);
            Check(bytes.Length == (int)length, "Truncated binary payload.");
            return bytes;
        }
        internal static int Count(BinaryReader r, int minBytes)
        {
            uint n = r.ReadUInt32();
            Check(n <= int.MaxValue && n <= Remaining(r) / minBytes, "Invalid binary record count.");
            return (int)n;
        }
        internal static void End(BinaryReader r) => Check(Remaining(r) == 0, "Unexpected trailing bytes.");
        internal static float Seconds(BinaryReader r)
        {
            float value = r.ReadSingle();
            Check(value >= 0 && !float.IsInfinity(value), "Invalid time.");
            return value == 0 ? 0 : value;
        }
        internal static void Seconds(BinaryWriter w, float value)
        {
            Check(value >= 0 && !float.IsInfinity(value), "Invalid time.");
            w.Write(value == 0 ? 0f : value);
        }
        internal static byte[] Encode(Action<BinaryWriter> write)
        {
            using (var s = new MemoryStream())
            using (var w = new BinaryWriter(s)) { write(w); return s.ToArray(); }
        }
    }

    public sealed class AsbString
    {
        public ulong Id { get; }
        public byte[] Canonical { get; }
        public string Text => AsbText.Printable(Canonical);
        public List<int> SourceLines { get; } = new List<int>();
        internal string Presentation;
        internal int FieldOffset;
        internal AsbString(ulong id, byte[] canonical) { Id = id; Canonical = canonical; }

        internal void CheckSame(byte[] bytes, int line, int offset = 0)
        {
            if (!Canonical.SequenceEqual(bytes))
                throw new InvalidDataException("STRT collision " + Id.ToString("X16") + " at lines " +
                    string.Join(",", SourceLines) + " (field offset " + FieldOffset + ") and " + line + " (field offset " + offset + "): " +
                    BitConverter.ToString(AsbText.Digest(Canonical)) + " / " + BitConverter.ToString(AsbText.Digest(bytes)));
        }
    }

    public sealed class AsbDocument
    {
        public byte[] SourceSha256 { get; internal set; }
        public string CompilerVersion { get; internal set; }
        public string ProfileId { get; internal set; }
        public string SnapshotId { get; internal set; }
        public List<AsbString> Strings { get; } = new List<AsbString>();
        public ScriptPreprocessResult Script { get; } = new ScriptPreprocessResult();
        internal readonly List<List<AsbPart>> Instructions = new List<List<AsbPart>>();

        public AsbString Find(ulong id)
        {
            int lo = 0, hi = Strings.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                var entry = Strings[mid];
                if (entry.Id == id) return entry;
                if (entry.Id < id) lo = mid + 1; else hi = mid - 1;
            }
            return null;
        }
    }

    public static class AsbBinaryCodec
    {
        public const string CompilerVersion = "1.0.0";

        public static byte[] Write(byte[] source, string profileId, string snapshotId, ScriptPreprocessResult script) =>
            Write(source, profileId, snapshotId, script, AsbText.Id);

        internal static byte[] Write(byte[] source, string profileId, string snapshotId, ScriptPreprocessResult script,
            Func<byte[], ulong> contentId)
        {
            AsbText.Utf8.GetCharCount(source);
            var strings = new SortedDictionary<ulong, AsbString>();
            var pcs = new List<ulong>();
            var offsets = new List<ulong>();
            byte[] code = AsbWire.Encode(w =>
            {
                AsbWire.Str(w, profileId);
                AsbWire.Str(w, snapshotId);
                w.Write(script.ImplicitPreloadCommands.Count);
                foreach (var preload in script.ImplicitPreloadCommands) AsbWire.Str(w, preload);
                w.Write(script.ExpandedLines.Count);
                for (int pc = 0; pc < script.ExpandedLines.Count; pc++)
                {
                    int line = script.ExpandedToSourceLine[pc];
                    pcs.Add((ulong)w.BaseStream.Position);
                    var parts = AsbText.Parts(script.ExpandedLines[pc]);
                    w.Write((byte)1);
                    w.Write(parts.Count);
                    int fieldOffset = 0;
                    foreach (var p in parts)
                    {
                        w.Write((byte)(p.Visible ? 1 : 0));
                        if (p.Visible)
                        {
                            byte[] bytes;
                            try { bytes = AsbText.Canonical(p.Text); }
                            catch (InvalidDataException e) { throw new InvalidDataException("Source line " + line + ": " + e.Message, e); }
                            var id = contentId(bytes);
                            if (strings.TryGetValue(id, out var known)) known.CheckSame(bytes, line, fieldOffset);
                            else
                            {
                                known = new AsbString(id, bytes) { FieldOffset = fieldOffset };
                                known.SourceLines.Add(line);
                                strings.Add(id, known);
                            }
                            w.Write(id);
                        }
                        AsbWire.Str(w, p.Text);
                        fieldOffset += p.Text.Length;
                    }
                }
            });
            byte[] strt = AsbWire.Encode(w =>
            {
                w.Write(strings.Count);
                foreach (var entry in strings.Values)
                {
                    offsets.Add((ulong)w.BaseStream.Position);
                    w.Write(entry.Id);
                    AsbWire.Blob(w, entry.Canonical);
                }
            });
            byte[] idx = AsbWire.Encode(w =>
            {
                w.Write(offsets.Count);
                foreach (var offset in offsets) w.Write(offset);
                w.Write(pcs.Count);
                for (int i = 0; i < pcs.Count; i++) { w.Write(pcs[i]); w.Write(script.ExpandedToSourceLine[i]); }
                var rows = script.ScenarioLines.Where((row, pc) => row.Start == pc).ToArray();
                w.Write(rows.Length);
                foreach (var row in rows)
                {
                    w.Write(row.Start); w.Write(row.End); w.Write(row.SourceStart); w.Write(row.SourceEnd);
                    AsbWire.Seconds(w, row.WaitSeconds);
                    w.Write((byte)row.Markers); w.Write((byte)row.Owner); w.Write(row.LastVideoRelease);
                    w.Write((byte)(row.Transition.HasValue ? 1 : 0));
                    if (row.Transition is ScenarioTransitionTiming t)
                    {
                        AsbWire.Str(w, t.CoverType); AsbWire.Str(w, t.RevealType);
                        AsbWire.Seconds(w, t.CoverSeconds); AsbWire.Seconds(w, t.RevealSeconds);
                    }
                }
            });
            return AsbWire.Encode(w =>
            {
                AsbWire.Tag(w, "ASB\0"); w.Write((ushort)1); w.Write((ushort)0);
                w.Write(AsbText.Digest(source)); AsbWire.Str(w, CompilerVersion);
                Chunk(w, "CODE", code); Chunk(w, "STRT", strt); Chunk(w, "IDX ", idx);
            });
        }

        private static void Chunk(BinaryWriter w, string tag, byte[] bytes)
        {
            AsbWire.Tag(w, tag); w.Write((ulong)bytes.Length); w.Write(bytes);
        }

        private static BinaryReader Chunk(BinaryReader r, string tag)
        {
            AsbWire.Expect(r, tag);
            return new BinaryReader(new MemoryStream(AsbWire.Bytes(r, r.ReadUInt64()), false));
        }

        public static AsbDocument Read(byte[] bytes)
        {
            using (var r = new BinaryReader(new MemoryStream(bytes, false)))
            {
                AsbWire.Expect(r, "ASB\0"); AsbWire.Version(r);
                var doc = new AsbDocument { SourceSha256 = AsbWire.Bytes(r, 32), CompilerVersion = AsbWire.Str(r) };
                var pcs = new List<ulong>();
                var offsets = new List<ulong>();
                using (var c = Chunk(r, "CODE")) ReadCode(c, doc, pcs);
                using (var s = Chunk(r, "STRT"))
                {
                    int n = AsbWire.Count(s, 12);
                    for (int i = 0; i < n; i++)
                    {
                        offsets.Add((ulong)s.BaseStream.Position);
                        ulong id = s.ReadUInt64();
                        var canonical = AsbWire.Blob(s);
                        AsbWire.Check((i == 0 || doc.Strings[i - 1].Id < id) && AsbText.Id(canonical) == id,
                            "Invalid STRT order or hash.");
                        doc.Strings.Add(new AsbString(id, canonical));
                    }
                    AsbWire.End(s);
                }
                using (var idx = Chunk(r, "IDX ")) ReadIndex(idx, doc, offsets, pcs);
                AsbWire.End(r);
                for (int pc = 0; pc < pcs.Count; pc++)
                {
                    int line = doc.Script.ExpandedToSourceLine[pc];
                    // Older compilers emitted unchecked touch commands. Reject them before a player
                    // enters a row whose hotspot can never be registered.
                    var command = doc.Script.ExpandedLines[pc];
                    if (ScenarioAdvanceRules.Keyword(command) == "touch")
                        AsbWire.Check(ScriptPreprocessorCore.TryReadTouch(command, out _, out _, out _, out _),
                            "Source line " + line + ": touch requires four finite numbers.");
                    foreach (var p in doc.Instructions[pc])
                    {
                        if (!p.Visible) continue;
                        var entry = doc.Find(p.Id);
                        AsbWire.Check(entry != null, "Unknown CODE string ID.");
                        entry.CheckSame(AsbText.Canonical(p.Text), line);
                        if (entry.Presentation == null) entry.Presentation = p.Text;
                        if (entry.SourceLines.Count == 0 || entry.SourceLines[entry.SourceLines.Count-1] != line)
                            entry.SourceLines.Add(line);
                    }
                }
                AsbWire.Check(doc.Strings.All(e => e.Presentation != null), "Unreferenced STRT entry.");
                return doc;
            }
        }

        private static void ReadCode(BinaryReader r, AsbDocument doc, List<ulong> pcs)
        {
            doc.ProfileId = AsbWire.Str(r); doc.SnapshotId = AsbWire.Str(r);
            int preloads = AsbWire.Count(r, 4);
            for (int i = 0; i < preloads; i++) doc.Script.ImplicitPreloadCommands.Add(AsbWire.Str(r));
            int count = AsbWire.Count(r, 5);
            for (int i = 0; i < count; i++)
            {
                pcs.Add((ulong)r.BaseStream.Position);
                AsbWire.Check(r.ReadByte() == 1, "Unknown CODE opcode.");
                int n = AsbWire.Count(r, 5);
                var parts = new List<AsbPart>();
                var text = new StringBuilder();
                for (int j = 0; j < n; j++)
                {
                    byte tag = r.ReadByte();
                    AsbWire.Check(tag <= 1, "Invalid CODE part tag.");
                    ulong id = tag == 1 ? r.ReadUInt64() : 0;
                    var p = new AsbPart(AsbWire.Str(r), tag == 1) { Id = id };
                    text.Append(p.Text);
                    parts.Add(p);
                }
                string command = text.ToString();
                var expected = AsbText.Parts(command);
                AsbWire.Check(parts.Count == expected.Count &&
                    !parts.Where((p, j) => p.Text != expected[j].Text || p.Visible != expected[j].Visible).Any(),
                    "CODE parts disagree with command grammar.");
                doc.Script.ExpandedLines.Add(command);
                doc.Instructions.Add(parts);
            }
            AsbWire.End(r);
        }

        private static void ReadIndex(BinaryReader r, AsbDocument doc, List<ulong> offsets, List<ulong> pcs)
        {
            AsbWire.Check(AsbWire.Count(r, 8) == offsets.Count, "Invalid string offset count.");
            foreach (var offset in offsets) AsbWire.Check(r.ReadUInt64() == offset, "Invalid string offset.");
            AsbWire.Check(AsbWire.Count(r, 12) == pcs.Count, "Invalid PC count.");
            foreach (var offset in pcs)
            {
                AsbWire.Check(r.ReadUInt64() == offset, "Invalid PC offset.");
                int line = r.ReadInt32();
                AsbWire.Check(line > 0, "Invalid source line.");
                doc.Script.ExpandedToSourceLine.Add(line);
            }
            int rows = AsbWire.Count(r, 27);
            for (int i = 0; i < rows; i++)
            {
                int start = r.ReadInt32(), end = r.ReadInt32(), first = r.ReadInt32(), last = r.ReadInt32();
                float wait = AsbWire.Seconds(r);
                byte markers = r.ReadByte(), owner = r.ReadByte();
                int release = r.ReadInt32();
                byte transition = r.ReadByte();
                AsbWire.Check(start == doc.Script.ScenarioLines.Count && end > start && end <= pcs.Count &&
                    first > 0 && last >= first && markers <= 7 && owner <= 13 &&
                    (release == -1 || (release >= start && release < end)) && transition <= 1,
                    "Invalid scenario row or hasTransition flag.");
                ScenarioTransitionTiming? timing = null;
                if (transition == 1)
                {
                    AsbWire.Check(owner == (byte)ScenarioAdvanceOwner.Transition, "Transition row must have Transition owner.");
                    timing = new ScenarioTransitionTiming(AsbWire.Str(r), AsbWire.Str(r), AsbWire.Seconds(r), AsbWire.Seconds(r));
                    AsbWire.Check(doc.Script.ExpandedLines[start] == "transition __cover" &&
                        doc.Script.ExpandedLines[end-1] == "transition __reveal", "Invalid transition endpoints.");
                }
                var row = new ScenarioLineInfo(start, end, first, last, wait, (ScenarioLineMarkers)markers,
                    (ScenarioAdvanceOwner)owner, release, timing);
                AsbWire.Check((byte)row.Owner == owner, "Invalid row owner for wait.");
                for (int pc = start; pc < end; pc++)
                {
                    int source = doc.Script.ExpandedToSourceLine[pc];
                    AsbWire.Check(source >= first && source <= last, "PC source line outside scenario row.");
                    doc.Script.ScenarioLines.Add(row);
                }
            }
            AsbWire.Check(doc.Script.ScenarioLines.Count == pcs.Count, "Incomplete IDX row coverage.");
            AsbWire.End(r);
        }
    }
}

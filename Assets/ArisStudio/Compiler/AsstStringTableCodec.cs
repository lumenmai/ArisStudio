using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Aris.Compiler
{
    public sealed class AsstStringTable
    {
        public string Locale { get; }
        public SortedDictionary<ulong, string> Entries { get; } = new SortedDictionary<ulong, string>();
        public AsstStringTable(string locale) { Locale = locale; }
    }

    public sealed class AsbLocalization
    {
        // Indexed by PC, then by visible operand. Commands and branch operands stay in CODE.
        public string[][] Fields { get; internal set; }
        public List<AsbString> MissingIds { get; } = new List<AsbString>();
        public List<ulong> StaleIds { get; } = new List<ulong>();
    }

    public static class AsstStringTableCodec
    {
        public static AsstStringTable Export(AsbDocument doc, string locale)
        {
            var table = new AsstStringTable(locale);
            foreach (var e in doc.Strings) table.Entries.Add(e.Id, AsbText.Template(e.Presentation));
            return table;
        }

        public static byte[] Write(AsstStringTable table) => AsbWire.Encode(w =>
        {
            AsbWire.Tag(w, "ASST"); w.Write((ushort)1); w.Write((ushort)0);
            AsbWire.Str(w, table.Locale); w.Write(table.Entries.Count);
            foreach (var item in table.Entries) { w.Write(item.Key); AsbWire.Str(w, item.Value); }
        });

        public static AsstStringTable Read(byte[] bytes)
        {
            using (var r = new BinaryReader(new MemoryStream(bytes, false)))
            {
                AsbWire.Expect(r, "ASST"); AsbWire.Version(r);
                var table = new AsstStringTable(AsbWire.Str(r));
                int count = AsbWire.Count(r, 12);
                ulong previous = 0;
                for (int i = 0; i < count; i++)
                {
                    ulong id = r.ReadUInt64();
                    AsbWire.Check(i == 0 || id > previous, "ASST IDs must be strictly increasing.");
                    table.Entries.Add(id, AsbWire.Str(r)); previous = id;
                }
                AsbWire.End(r);
                return table;
            }
        }

        private static int Occurrences(string text, string token)
        {
            int count = 0, offset = 0;
            while ((offset = text.IndexOf(token, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++; offset += token.Length;
            }
            return count;
        }

        private static string Bind(string template, string source)
        {
            var result = new StringBuilder();
            var pauses = AsbText.Pauses(source);
            int slot = 0;
            for (int i = 0; i < template.Length; i++)
            {
                char c = template[i];
                if (c == '\\')
                {
                    AsbWire.Check(++i < template.Length && (template[i] == '\\' || template[i] == '['),
                        "Invalid ASST escape.");
                    result.Append(template[i]);
                }
                else if (c == '[' && string.CompareOrdinal(template, i, "[wa]", 0, 4) == 0)
                {
                    AsbWire.Check(slot < pauses.Count, "Extra ASST pause slot.");
                    result.Append(pauses[slot++]); i += 3;
                }
                else result.Append(c);
            }
            var text = result.ToString();
            AsbWire.Check(slot == pauses.Count && AsbText.Pauses(text).SequenceEqual(pauses),
                "ASST pause slots must match source pauses.");
            foreach (var placeholder in new[] { "[USERNAME]", "[CALLNAME]" })
                AsbWire.Check(Occurrences(text, placeholder) == Occurrences(source, placeholder),
                    "ASST placeholder mismatch: " + placeholder);
            return text;
        }

        public static AsbLocalization Apply(AsbDocument doc, AsstStringTable table = null)
        {
            var result = new AsbLocalization { Fields = new string[doc.Instructions.Count][] };
            if (table != null)
            {
                foreach (var item in doc.Strings)
                    if (!table.Entries.ContainsKey(item.Id)) result.MissingIds.Add(item);
                foreach (var id in table.Entries.Keys)
                    if (doc.Find(id) == null) result.StaleIds.Add(id);
            }
            for (int pc = 0; pc < doc.Instructions.Count; pc++)
            {
                var fields = new List<string>();
                foreach (var p in doc.Instructions[pc])
                {
                    if (!p.Visible) continue;
                    string source = AsbText.Display(p.Text);
                    if (table != null && table.Entries.TryGetValue(p.Id, out string template))
                    {
                        try { fields.Add(Bind(template, source)); }
                        catch (InvalidDataException ex) { throw new InvalidDataException(p.Id.ToString("X16") + ": " + ex.Message, ex); }
                    }
                    else fields.Add(source);
                }
                result.Fields[pc] = fields.ToArray();
            }
            return result;
        }
    }

    public sealed class AsbI18nDiff
    {
        public List<AsbString> Added { get; } = new List<AsbString>();
        public List<AsbString> Removed { get; } = new List<AsbString>();
        public List<AsbString> Unchanged { get; } = new List<AsbString>();

        public static AsbI18nDiff Compare(AsbDocument oldDoc, AsbDocument newDoc)
        {
            var diff = new AsbI18nDiff();
            var a = oldDoc.Strings; var b = newDoc.Strings;
            int i = 0, j = 0;
            while (i < a.Count || j < b.Count)
            {
                if (j == b.Count || (i < a.Count && a[i].Id < b[j].Id)) diff.Removed.Add(a[i++]);
                else if (i == a.Count || b[j].Id < a[i].Id) diff.Added.Add(b[j++]);
                else
                {
                    a[i++].CheckSame(b[j].Canonical, b[j].SourceLines[0]);
                    diff.Unchanged.Add(b[j++]);
                }
            }
            return diff;
        }
    }
}

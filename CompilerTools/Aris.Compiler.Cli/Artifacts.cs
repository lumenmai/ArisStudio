using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aris.Compiler.Cli;

internal sealed record StringItem(string Id, string Text, int[] SourceLines)
{
    internal static StringItem From(AsbString e) => new(e.Id.ToString("X16"), e.Text, e.SourceLines.ToArray());
}
internal sealed record DiffParams(string? OldPath = null, string? NewPath = null, byte[]? OldBase64 = null,
    byte[]? NewBase64 = null, string? Lang = null);
internal sealed record DiffReport(StringItem[] Added, StringItem[] Removed, StringItem[] Unchanged,
    StringItem[] Missing, string[] Stale)
{
    public int AddedCount => Added.Length;
    public int RemovedCount => Removed.Length;
    public int UnchangedCount => Unchanged.Length;
}
internal sealed record CompileReport(string? DocId, long Revision, long DocVersion, string SourceSha256,
    string ProfileId, string SnapshotId, Diagnostic[] Diagnostics,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArtifactSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArtifactBase64,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OutputPath,
    int StringCount, int InstructionCount, int BeatCount, int PreloadCount);

internal static class Artifacts
{
    private const long MaxArtifactReadBytes = 128L * 1024 * 1024;

    private static bool IsSymlinkOrMountPoint(FileSystemInfo info)
    {
        if (!info.Exists) return false;
        // LinkTarget is non-null for symlinks and Windows NTFS junctions/mount points,
        // while staying null for OneDrive Files On-Demand and WOF-compressed reparse points.
        return info.LinkTarget != null;
    }

    internal static void EnsureNoReparsePointInPath(string fullPath, bool requireExistingLeaf, string? logicalRoot = null)
    {
        var fileLeaf = new FileInfo(fullPath);
        if (fileLeaf.Exists && IsSymlinkOrMountPoint(fileLeaf))
            throw new UnauthorizedAccessException($"Refusing to access symlink/reparse point '{fullPath}'.");
        var dirLeaf = new DirectoryInfo(fullPath);
        if (requireExistingLeaf && dirLeaf.Exists && IsSymlinkOrMountPoint(dirLeaf))
            throw new UnauthorizedAccessException($"Refusing to access symlink/reparse point '{fullPath}'.");

        if (string.IsNullOrWhiteSpace(logicalRoot))
            return;

        var normalizedRoot = Path.GetFullPath(logicalRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullNormalized = Path.GetFullPath(fullPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullNormalized.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, comparison))
            return;

        // Only reject symlinks/junctions inside logicalRoot so outer host junctions/mounts remain supported.
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(fullPath) ?? string.Empty);
             dir != null;
             dir = dir.Parent)
        {
            var dirNormalized = dir.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(dirNormalized, normalizedRoot, comparison))
                break;
            if (dir.Exists && IsSymlinkOrMountPoint(dir))
                throw new UnauthorizedAccessException($"Refusing to traverse symlink/junction directory '{dir.FullName}'.");
        }
    }

    private static string ValidateOutputFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0)
            throw new ArgumentException("Invalid output path.");
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(Path.GetFileName(full)))
            throw new ArgumentException($"Invalid output file path '{path}'.");
        if (Directory.Exists(full))
            throw new IOException($"Output path is an existing directory: '{full}'.");
        EnsureNoReparsePointInPath(full, requireExistingLeaf: false);
        return full;
    }

    private static byte[] ReadBoundedArtifactBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0)
            throw new ArgumentException("Invalid artifact path.");
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists)
            throw new FileNotFoundException($"File not found: '{full}'.", full);
        EnsureNoReparsePointInPath(full, requireExistingLeaf: true);
        if (info.Length > MaxArtifactReadBytes)
            throw new InvalidDataException($"Artifact file exceeds maximum size ({MaxArtifactReadBytes} bytes): '{full}'.");
        return File.ReadAllBytes(full);
    }

    internal static void AtomicWrite(string path, byte[] bytes)
    {
        string full = ValidateOutputFilePath(path);
        string dir = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Output directory does not exist: '{dir}'.");
        string temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, full, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    internal static CompileReport Compile(Generation g, string text, string? docId, long version,
        string? output, string? map = null)
    {
        byte[] source = CompilerService.Utf8.GetBytes(text);
        string body = text.StartsWith('\uFEFF') ? text[1..] : text;
        var script = ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split(body, "normal"),
            g.Capabilities, g.Catalog, g.Resolver, validateReferences: true);
        var diagnostics = CompilerService.DiagnosticsFor(script, g).ToList();
        byte[]? artifact = null;
        string? hash = null;
        int strings = 0;
        if (!diagnostics.Any(d => d.Severity == "error"))
        {
            try
            {
                artifact = AsbBinaryCodec.Write(source, g.Ids.ProfileId, g.Ids.SnapshotId, script);
                var doc = AsbBinaryCodec.Read(artifact);
                strings = doc.Strings.Count;
                hash = Convert.ToHexStringLower(SHA256.HashData(artifact));
                if (map != null)
                    AtomicWrite(map, JsonSerializer.SerializeToUtf8Bytes(doc.Strings.Select(StringItem.From).ToArray(),
                        WireJson.Default.StringItemArray));
                if (output != null) AtomicWrite(output, artifact);
            }
            catch (InvalidDataException ex)
            {
                diagnostics.Add(new Diagnostic("error", null, ex.Message, "InvalidArtifact"));
                artifact = null; hash = null;
            }
        }
        return new(docId, version, version, Convert.ToHexStringLower(SHA256.HashData(source)),
            g.Ids.ProfileId, g.Ids.SnapshotId, diagnostics.ToArray(), hash, output == null && artifact != null ? Convert.ToBase64String(artifact) : null,
            hash != null ? output : null, strings, script.ExpandedLines.Count,
            script.ScenarioLines.Where((row, pc) => row.Start == pc).Count(), script.ImplicitPreloadCommands.Count);
    }

    internal static DiffReport Diff(DiffParams p)
    {
        static AsbDocument Load(string? path, byte[]? bytes)
        {
            if ((path == null) == (bytes == null)) throw RpcFault.Invalid("Supply exactly one path or base64 per artifact.");
            var raw = bytes ?? ReadBoundedArtifactBytes(path!);
            try { return AsbBinaryCodec.Read(raw); }
            catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated ASB binary.", ex); }
        }
        var a = Load(p.OldPath, p.OldBase64);
        var b = Load(p.NewPath, p.NewBase64);
        var diff = AsbI18nDiff.Compare(a, b);
        AsbLocalization? overlay = null;
        if (p.Lang != null)
        {
            var langBytes = ReadBoundedArtifactBytes(p.Lang);
            try { overlay = AsstStringTableCodec.Apply(b, AsstStringTableCodec.Read(langBytes)); }
            catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated ASST string table.", ex); }
        }
        return new(diff.Added.Select(StringItem.From).ToArray(), diff.Removed.Select(StringItem.From).ToArray(),
            diff.Unchanged.Select(StringItem.From).ToArray(), overlay?.MissingIds.Select(StringItem.From).ToArray() ?? [],
            overlay?.StaleIds.Select(id => id.ToString("X16")).ToArray() ?? []);
    }

    internal static int Run(string[] args)
    {
        var config = Configuration.Default;
        bool diff = args[0] == "--i18n-diff", export = args[0] == "export-str";
        int firstOption = diff ? 3 : 2;
        if (args.Length < firstOption) throw new ArgumentException("Missing artifact command input.");
        string? output = null, map = null, lang = null;
        for (int i = firstOption; i < args.Length; i++)
        {
            string key = args[i];
            if (key == "--json" && diff) continue;
            if (++i >= args.Length) throw new ArgumentException("Missing value for " + key);
            string value = args[i];
            switch (key)
            {
                case "-o" or "--out" when !diff: output = value; break;
                case "--lang" when diff || export: lang = value; break;
                case "--emit-str-map" when !diff && !export: map = value; break;
                case "--data-root" when !diff && !export: config = config with { DataRoot = value }; break;
                case "--asset-index" when !diff && !export: config = config with { AssetIndexDir = value }; break;
                case "--transition-table" when !diff && !export: config = config with { TransitionTablePath = value }; break;
                case "--bgm-table" when !diff && !export: config = config with { BgmTablePath = value }; break;
                default: throw new ArgumentException("Unknown option " + key);
            }
        }
        if (diff)
        {
            Console.WriteLine(JsonSerializer.Serialize(Diff(new(args[1], args[2], Lang: lang)), WireJson.Default.DiffReport));
            return 0;
        }
        if (output == null) throw new ArgumentException("Missing -o output path.");
        var paths = new[] { args[1], output, map }.Where(s => s != null).Select(s => Path.GetFullPath(s!)).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new ArgumentException("Source, artifact and map paths must be distinct.");
        var bytes = ReadBoundedArtifactBytes(args[1]);
        if (export)
        {
            var table = AsstStringTableCodec.Export(AsbBinaryCodec.Read(bytes), lang ?? "und");
            AtomicWrite(output, AsstStringTableCodec.Write(table));
            return 0;
        }
        var generation = Generation.Load(config, args[1]);
        foreach (var warning in generation.Warnings) Console.Error.WriteLine($"warning: {warning}");
        var report = Compile(generation, CompilerService.Utf8.GetString(bytes), null, 0, output, map);
        foreach (var d in report.Diagnostics) Console.Error.WriteLine(d);
        Console.WriteLine(JsonSerializer.Serialize(report, WireJson.Default.CompileReport));
        return report.ArtifactSha256 == null ? 1 : 0;
    }
}

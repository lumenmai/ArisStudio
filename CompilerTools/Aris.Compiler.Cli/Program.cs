using System.Text.Json;

namespace Aris.Compiler.Cli;

internal static class Program
{
    private const string Usage = "aris-compiler (--server | diagnostics <script.txt> [--entry-mode normal|hotPreview]) " +
        "[--data-root <Data>] [--asset-index <AssetIndex>] [--transition-table <json>] [--bgm-table <json>]\n" +
        "aris-compiler format <script.txt> [--check] [--stdout]\n" +
        "aris-compiler compile <script.txt> -o <script.asb> [--emit-str-map <map.json>] [catalog options]\n" +
        "aris-compiler --i18n-diff <old.asb> <new.asb> [--json] [--lang <pack.str>]\n" +
        "aris-compiler export-str <script.asb> -o <pack.str> [--lang <locale>]";

    private static int Format(string[] args)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal) ||
            args.Skip(2).Any(arg => arg is not ("--check" or "--stdout"))) throw new ArgumentException(Usage);
        string text = CompilerService.Utf8.GetString(File.ReadAllBytes(args[1]));
        string formatted = ScriptFormatter.Format(text);
        bool check = args.Contains("--check");
        if (!check || args.Contains("--stdout"))
        {
            using var output = Console.OpenStandardOutput();
            output.Write(CompilerService.Utf8.GetBytes(formatted));
        }
        return check && text != formatted ? 1 : 0;
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] is "compile" or "--i18n-diff" or "export-str") return Artifacts.Run(args);
            if (args.Length > 0 && args[0] is "format" or "--format") return Format(args);
            if (args.Length == 0 || args[0] is not ("--server" or "diagnostics")) throw new ArgumentException(Usage);
            var server = args[0] == "--server";
            var config = Configuration.Default;
            string? script = null;
            string mode = "normal";
            for (var i = 1; i < args.Length; i++)
            {
                var key = args[i];
                if (!key.StartsWith("--", StringComparison.Ordinal) && !server && script is null)
                {
                    script = key;
                    continue;
                }
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) throw new ArgumentException(Usage);
                var value = args[i];
                switch (key)
                {
                    case "--data-root": config = config with { DataRoot = value }; break;
                    case "--asset-index": config = config with { AssetIndexDir = value }; break;
                    case "--transition-table": config = config with { TransitionTablePath = value }; break;
                    case "--bgm-table": config = config with { BgmTablePath = value }; break;
                    case "--entry-mode" when !server && value is "normal" or "hotPreview": mode = value; break;
                    default: throw new ArgumentException(Usage);
                }
            }
            if (!server && script == null) throw new ArgumentException(Usage);
            var generation = Generation.Load(config, script);
            var service = new CompilerService(generation);
            if (server)
            {
                new RpcServer(service).Run(Console.OpenStandardInput(), Console.OpenStandardOutput());
                return 0;
            }
            var text = CompilerService.Utf8.GetString(File.ReadAllBytes(script!));
            var result = service.Diagnostics(new(text, 0, mode));
            result = result with { Diagnostics = [.. result.Diagnostics, .. generation.Warnings.Select(w => new Diagnostic("warning", null, w))] };
            Console.Error.WriteLine(JsonSerializer.Serialize(result, WireJson.Default.DiagnosticsResult));
            return result.Diagnostics.Any(d => d.Severity == "error") ? 1 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return ex switch
            {
                InvalidDataException or EndOfStreamException or System.Text.DecoderFallbackException => 1,
                ArgumentException => 2,
                _ => 3
            };
        }
    }
}

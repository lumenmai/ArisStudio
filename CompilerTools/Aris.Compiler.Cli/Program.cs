using System.Text.Json;

namespace Aris.Compiler.Cli;

internal static class Program
{
    private const string Usage = "aris-compiler (--server | diagnostics <script.txt> [--entry-mode normal|hotPreview]) " +
        "[--data-root <Data>] [--asset-index <AssetIndex>] [--transition-table <json>] [--bgm-table <json>]";

    public static int Main(string[] args)
    {
        try
        {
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
            var service = new CompilerService(Generation.Load(config));
            if (server)
            {
                new RpcServer(service).Run(Console.OpenStandardInput(), Console.OpenStandardOutput());
                return 0;
            }
            var text = CompilerService.Utf8.GetString(File.ReadAllBytes(script!));
            var result = service.Diagnostics(new(text, 0, mode));
            Console.Error.WriteLine(JsonSerializer.Serialize(result, WireJson.Default.DiagnosticsResult));
            return result.Diagnostics.Any(d => d.Severity == "error") ? 1 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return ex switch
            {
                InvalidDataException or System.Text.DecoderFallbackException => 1,
                ArgumentException => 2,
                _ => 3
            };
        }
    }
}

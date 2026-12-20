using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

internal static class Test
{
    internal static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    internal static void Equal<T>(T expected, T actual, string label) =>
        Require(EqualityComparer<T>.Default.Equals(expected, actual), $"{label}: expected '{expected}', got '{actual}'.");

    public static int Main(string[] args)
    {
        try
        {
            TableTests.Run();
            if (args is ["--tables", var transitions, var bgms])
            {
                TableTests.Reference(transitions, bgms);
                return 0;
            }
            IndexFallbackTests.Run(Configuration.Default);
            CatalogTests.CheckExtra(Configuration.Default);
            CstTests.Edges();
            // ASB edge cases exercise one numeric transition without redistributing reference data.
            var overlap = new TransitionRow(375948222, "bgoverlap", "bgoverlap", 200, 1, "", "");
            var standalone = new Generation(Configuration.Default, new CliEngineCapabilities(new([overlap])),
                Generation.Load(Configuration.Default).Catalog, []);
            AsbTests.Edges(standalone);
            InteractionTests.Run(standalone);

            var golden = Environment.GetEnvironmentVariable("ARIS_GOLDEN_DIR");
            string? runtime = null, native = null, indexDir = null;
            bool indexOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--runtime" when i + 1 < args.Length: runtime = args[++i]; break;
                    case "--native" when i + 1 < args.Length: native = args[++i]; break;
                    case "--asset-index":
                        indexOnly = true;
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                            indexDir = Path.GetFullPath(args[++i]);
                        break;
                    default: throw new ArgumentException("Usage: Aris.Compiler.Tests [--runtime <dir>] [--asset-index [dir]] [--native <aris-compiler.exe>] | --tables <transition.json> <bgm.json>");
                }
            }
            if (indexDir != null) runtime ??= Directory.GetParent(indexDir)?.FullName;
            if (string.IsNullOrWhiteSpace(golden))
                Console.WriteLine("Skipping golden snapshots. Set ARIS_GOLDEN_DIR to the directory containing manifest.json to enable them.");
            else runtime ??= golden;
            if (runtime == null)
            {
                if (indexOnly || native != null) throw new ArgumentException("Specify --runtime <dir> for index or native checks.");
                Console.WriteLine("Skipping reference catalog checks. Use --runtime <dir> with Data/Tables and AssetIndex to enable them.");
                return 0;
            }
            runtime = Path.GetFullPath(runtime);
            var data = Path.Combine(runtime, "Data");
            var transition = Path.Combine(data, "Tables", "scenario_transition_table.json");
            var bgm = Path.Combine(data, "Tables", "bgm_official_table.json");
            TableTests.Reference(transition, bgm);
            var config = new Configuration(indexOnly ? null : data, indexOnly ? indexDir ?? Path.Combine(runtime, "AssetIndex") : null,
                transition, bgm);
            var generation = Generation.Load(config);
            CatalogTests.Run(runtime, generation);
            if (native != null) NativeTests.Run(native, config);
            if (!string.IsNullOrWhiteSpace(golden)) GoldenTests.Run(golden, generation);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

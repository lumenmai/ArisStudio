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
            var workspace = new DirectoryInfo(Environment.GetEnvironmentVariable("ARIS_TEST_WORKSPACE") ?? AppContext.BaseDirectory);
            while (workspace != null && !Directory.Exists(Path.Combine(workspace.FullName, GoldenTests.RelativeDirectory)))
                workspace = workspace.Parent;
            if (workspace == null) throw new DirectoryNotFoundException("Workspace golden fixtures not found.");
            var assets = Path.Combine(workspace.FullName, "repos/ArisStudio/Assets/ArisStudio");
            string Fixture(string folder, string name)
            {
                var external = Path.Combine(workspace.FullName, "runtime/ArisStudio/Data/Tables", name);
                return File.Exists(external) ? external : Path.Combine(assets, folder, "Resources", name);
            }
            var transition = Fixture("ScreenEffect", "scenario_transition_table.json");
            var bgm = Fixture("Sound", "bgm_official_table.json");
            TableTests.Reference(transition, bgm);
            bool indexOnly = args.Contains("--asset-index");
            args = args.Where(a => a != "--asset-index").ToArray();
            var config = new Configuration(indexOnly ? null : Path.Combine(workspace.FullName, "runtime/ArisStudio/Data"),
                indexOnly ? Path.Combine(workspace.FullName, "runtime/ArisStudio/AssetIndex") : null,
                transition, bgm);
            var g = Generation.Load(config);
            IndexFallbackTests.Run(config);
            CstTests.Edges();
            AsbTests.Edges(g);
            InteractionTests.Run(g);
            CatalogTests.Run(workspace.FullName, g);
            if (args is ["--native", var exe]) NativeTests.Run(exe, config);
            else if (args.Length != 0) throw new ArgumentException("Usage: Aris.Compiler.Tests [--asset-index] [--native <aris-compiler.exe>] | --tables <transition.json> <bgm.json>");
            GoldenTests.Run(workspace.FullName, g);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

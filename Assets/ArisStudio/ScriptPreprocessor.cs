using System.Runtime.CompilerServices;
using Aris.Compiler;
using ArisStudio;

[assembly: TypeForwardedTo(typeof(ScenarioLineMarkers))]
[assembly: TypeForwardedTo(typeof(ScenarioLineInfo))]
[assembly: TypeForwardedTo(typeof(PreprocessedScript))]
[assembly: TypeForwardedTo(typeof(ScriptPreprocessResult))]

namespace ArisStudio
{
    public static class ScriptPreprocessor
    {
        public static PreprocessedScript Process(string[] rawLines, string localDataRoot)
        {
            var catalog = new UnityAssetCatalog(localDataRoot);
            return ScriptPreprocessorCore.Process(rawLines, UnityEngineCapabilities.Instance, catalog, new AssetResolver(catalog), VideoExportController.ScriptFrameRate);
        }

        public static ScriptPreprocessResult ProcessDetailed(string[] rawLines, string localDataRoot)
        {
            var catalog = new UnityAssetCatalog(localDataRoot);
            return ScriptPreprocessorCore.ProcessDetailed(rawLines, UnityEngineCapabilities.Instance, catalog, new AssetResolver(catalog));
        }
    }
}

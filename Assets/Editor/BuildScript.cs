using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ArisStudio.Editor
{
    // Unity 2022.3 maps PDB paths for packages but leaves absolute Bee paths
    // in project assemblies. Run for both BuildPlayer and -buildWindows64Player.
    internal sealed class PortableSymbolPaths : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            var summary = report.summary;
            if (summary.platform != BuildTarget.StandaloneWindows64 || (summary.options & BuildOptions.Development) != 0)
                return;

            var outputPath = summary.outputPath;
            var managed = Path.Combine(Path.GetDirectoryName(outputPath),
                Path.GetFileNameWithoutExtension(outputPath) + "_Data", "Managed");
            if (!Directory.Exists(managed))
                return; // IL2CPP does not ship the Mono player assemblies.

            foreach (var name in new[] { "Assembly-CSharp", "Aris.Compiler", "spine-csharp", "spine-unity" })
            {
                var path = Path.Combine(managed, name + ".dll");
                if (!File.Exists(path)) continue;

                var bytes = File.ReadAllBytes(path);
                if (!MakeSymbolPathPortable(bytes)) continue;

                // Replace only the output copy, never write through a Bee cache hard link.
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Replace(temp, path, null);
                Debug.Log($"[BuildScript] Made CodeView path portable in {name}.dll");
            }
        }

        private static bool MakeSymbolPathPortable(byte[] bytes)
        {
            // Locate IMAGE_DIRECTORY_ENTRY_DEBUG (data directory #6) in the
            // PE32 / PE32+ optional header. A build without symbols needs no edit.
            int Read32(int offset) => BitConverter.ToInt32(bytes, offset);
            int Read16(int offset) => BitConverter.ToUInt16(bytes, offset);
            var pe = Read32(0x3c);
            var optional = pe + 24;
            var directories = optional + (Read16(optional) == 0x20b ? 112 : 96);
            if (Read32(directories - 4) <= 6) return false;
            var rva = Read32(directories + 6 * 8);
            var size = Read32(directories + 6 * 8 + 4);
            if (rva == 0 || size == 0) return false;

            // Map the directory RVA through its containing section. Only edit
            // RSDS data referenced by an actual IMAGE_DEBUG_TYPE_CODEVIEW entry.
            var section = optional + Read16(pe + 20);
            for (int i = 0; i < Read16(pe + 6); i++, section += 40)
            {
                var offset = rva - Read32(section + 12);
                if (offset < 0 || offset >= Read32(section + 16)) continue;

                var directory = Read32(section + 20) + offset;
                var changed = false;
                for (int entry = directory; entry + 28 <= directory + size; entry += 28)
                {
                    if (Read32(entry + 12) != 2) continue;
                    var length = Read32(entry + 16);
                    var record = Read32(entry + 24);
                    const int header = 24; // RSDS + GUID + age
                    if (length <= header || Read32(record) != 0x53445352) continue;

                    var start = record + header;
                    var end = Array.IndexOf(bytes, (byte)0, start, length - header);
                    if (end < 0) throw new BuildFailedException("Unterminated CodeView path.");
                    var path = Encoding.UTF8.GetString(bytes, start, end - start).Replace('\\', '/');
                    var file = Path.GetFileName(path);
                    if (file == path) continue;
                    Array.Clear(bytes, start, end - start);
                    Encoding.UTF8.GetBytes(file, 0, file.Length, bytes, start);
                    changed = true;
                }
                return changed;
            }
            throw new BuildFailedException("Invalid PE debug directory.");
        }
    }

    public static class BuildScript
    {
        private const string DefaultOutputPath = "Build/Windows64/ArisStudio.exe";

        public static void BuildWindows64()
        {
            var outputPath = GetCommandLineArg("-buildOutput") ?? DefaultOutputPath;
            var fullOutputPath = Path.GetFullPath(outputPath);
            var outputDir = Path.GetDirectoryName(fullOutputPath);
            if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            var scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                scenes = new[]
                {
                    "Assets/Scenes/ArisStudio.unity",
                    "Assets/Scenes/Preview.unity"
                };
            }

            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = fullOutputPath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            Debug.Log($"[BuildScript] Building Windows x64 (Mono) to: {fullOutputPath}");
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
            {
                Debug.LogError($"[BuildScript] Build failed: {summary.result} (errors: {summary.totalErrors})");
                if (Application.isBatchMode)
                {
                    EditorApplication.Exit(1);
                }
                return;
            }

            Debug.Log($"[BuildScript] Build succeeded: {summary.outputPath} ({summary.totalSize} bytes)");
            if (Application.isBatchMode)
            {
                EditorApplication.Exit(0);
            }
        }

        private static string GetCommandLineArg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }
    }
}

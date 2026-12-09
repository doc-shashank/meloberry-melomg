using Melomg.Application.Abstractions;
using Melomg.Domain.Models;

namespace Melomg.Infrastructure;

public sealed class MelomgStorageOptions
{
    public const string PinnedOnnxRuntimeVersion = "1.20.1";
    public const string PinnedDirectMlVersion = "1.15.2";

    public string AppDataDirectory { get; set; } = ResolveDefaultAppDataDirectory();
    public string SettingsDbPath => Path.Combine(AppDataDirectory, "melomg_settings.db");
    public string CacheDirectory => Path.Combine(AppDataDirectory, "cache");
    public string DocumentCacheDirectory => Path.Combine(CacheDirectory, "docs");
    public string ModelsDirectory => Path.Combine(AppDataDirectory, "models");
    public string BuiltInModelPath => Path.Combine(ModelsDirectory, OnnxModelProfile.LegacyBuiltInModelFileName);
    public string PretrainedModelPath => Path.Combine(ModelsDirectory, OnnxModelProfile.PretrainedModelName);
    public string RuntimeBaseDirectory => Path.Combine(AppDataDirectory, "runtime");
    public static string CurrentRuntimeIdentifier =>
        OperatingSystem.IsWindows() ? "win-x64" :
        OperatingSystem.IsMacOS() ? (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "osx-arm64" : "osx-x64") :
        (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "linux-arm64" : "linux-x64");

    public string RuntimeRootDirectory => Path.Combine(RuntimeBaseDirectory, "onnxruntime", CurrentRuntimeIdentifier);
    public string RuntimeManifestPath => Path.Combine(RuntimeRootDirectory, "manifest.json");

    public bool AutoInstallRuntime { get; set; } =
        !string.Equals(Environment.GetEnvironmentVariable("MELOMG_OFFLINE"), "1", StringComparison.OrdinalIgnoreCase);
    public string DefaultRuntimeProvider { get; set; } = OperatingSystem.IsWindows() ? "directml" : "cpu";
    public bool VerifyNativeLoadOnInstall { get; set; } = true;

    public string DirectMlRuntimePackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime.directml/1.20.1/microsoft.ml.onnxruntime.directml.1.20.1.nupkg";
    public string DirectMlRedistPackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ai.directml/1.15.2/microsoft.ai.directml.1.15.2.nupkg";
    public string CpuRuntimePackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.20.1/microsoft.ml.onnxruntime.1.20.1.nupkg";
    public string PretrainedModelDownloadUrl { get; set; } =
        "https://huggingface.co/wybxc/DocLayout-YOLO-DocStructBench-onnx/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_docstructbench_imgsz1024.onnx";

    public string? ExpectedDirectMlRuntimeSha256 { get; set; } =
        "6763468507b7cfc777b1334b3e174c11a540ddacb7bd4354bc2e0ec89e56eec2";
    public string? ExpectedDirectMlRedistSha256 { get; set; } =
        "9f07482559087088a4dba4ae76eeeee1fad3f7077a92ccfbdb439c6bc2964c09";
    public string? ExpectedCpuRuntimeSha256 { get; set; } =
        "9c32108e9a1c78b090a95c2a219f244dd5f067d4caf68fb0f967103f3f20839c";
    public string? ExpectedPretrainedModelSha256 { get; set; } =
        "fece9af02f618b603ff7921ccec6861d13e7e1f9830e091dfb7e8ad9311e5b21";
    public bool RequirePinnedSha256 { get; set; } = true;

    public TimeSpan AutoInstallConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public HttpMessageHandler? HttpMessageHandlerOverride { get; set; }

    internal static string DefaultUnoverriddenAppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meloberry", "melomg");

    private static string ResolveDefaultAppDataDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("MELOMG_APP_DATA")
            ?? Environment.GetEnvironmentVariable("MELOMG_APPDATA");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? Path.GetFullPath(overrideDir)
            : DefaultUnoverriddenAppDataDirectory;
    }

    internal void TryMigrateLegacyAppDataIfNeeded()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MELOMG_APP_DATA")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MELOMG_APPDATA")))
        {
            return;
        }

        if (!string.Equals(
                Path.GetFullPath(AppDataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(DefaultUnoverriddenAppDataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string legacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meloberry");
        if (!Directory.Exists(legacyRoot))
            return;

        try
        {
            string legacyOrtDir = Path.Combine(legacyRoot, "runtime", "onnxruntime");
            string targetOrtDir = Path.Combine(AppDataDirectory, "runtime", "onnxruntime");
            if (Directory.Exists(legacyOrtDir) && !Directory.Exists(targetOrtDir))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetOrtDir)!);
                Directory.Move(legacyOrtDir, targetOrtDir);
            }
        }
        catch { }

        try
        {
            string legacyPretrained = Path.Combine(legacyRoot, "models", OnnxModelProfile.PretrainedModelName);
            if (File.Exists(legacyPretrained) && !File.Exists(PretrainedModelPath))
            {
                Directory.CreateDirectory(ModelsDirectory);
                File.Move(legacyPretrained, PretrainedModelPath);
            }
        }
        catch { }

        try
        {
            string legacySettings = Path.Combine(legacyRoot, "melomg_settings.db");
            if (File.Exists(legacySettings) && !File.Exists(SettingsDbPath))
            {
                Directory.CreateDirectory(AppDataDirectory);
                File.Move(legacySettings, SettingsDbPath);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    string legacySidecar = legacySettings + suffix;
                    string targetSidecar = SettingsDbPath + suffix;
                    if (File.Exists(legacySidecar) && !File.Exists(targetSidecar))
                        File.Move(legacySidecar, targetSidecar);
                }
            }
        }
        catch { }
    }
}

public sealed class WorkingDirectoryProvider : IWorkingDirectoryProvider
{
    public string GetCurrentDirectory() => Directory.GetCurrentDirectory();
    public string NormalizeDirectoryPath(string? explicitPath) =>
        string.IsNullOrWhiteSpace(explicitPath) ? Directory.GetCurrentDirectory() : Path.GetFullPath(explicitPath.Trim());
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
}

internal static class PathFileHelpers
{
    public static string ResolveCanonicalFilePath(string path)
    {
        string full = Path.GetFullPath(path.Trim());
        try
        {
            var info = new FileInfo(full);
            if (info.Exists && info.ResolveLinkTarget(returnFinalTarget: true) is { } resolved)
                return Path.GetFullPath(resolved.FullName);
        }
        catch { }
        return full;
    }

    public static bool IsPathInsideDirectory(string candidatePath, string rootDirectory)
    {
        string fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullCand = Path.GetFullPath(candidatePath);
        return fullCand.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    public static void TryDeleteFileSilent(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }
}

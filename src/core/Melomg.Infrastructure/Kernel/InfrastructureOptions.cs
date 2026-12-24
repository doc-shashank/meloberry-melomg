using Melomg.Application.Kernel;

namespace Melomg.Infrastructure.Kernel;

public sealed class MelomgStorageOptions
{
    public const string PinnedOnnxRuntimeVersion = "1.20.1";
    public const string PinnedDirectMlVersion = "1.15.2";
    public const string PretrainedModelName = "doclayout_yolo_docstructbench_imgsz1024.onnx";

    public string AppDataDirectory { get; set; } = ResolveDefaultAppDataDirectory();
    public string SettingsDbPath => Path.Combine(AppDataDirectory, "melomg_settings.db");
    public string CacheDirectory => Path.Combine(AppDataDirectory, "cache");
    public string DocumentCacheDirectory => Path.Combine(CacheDirectory, "docs");
    public string ModelsDirectory => Path.Combine(AppDataDirectory, "models");
    public string PretrainedModelPath => Path.Combine(ModelsDirectory, PretrainedModelName);
    public string RuntimeBaseDirectory => Path.Combine(AppDataDirectory, "runtime");
    public static string CurrentRuntimeIdentifier => "win-x64";

    public string RuntimeRootDirectory => Path.Combine(RuntimeBaseDirectory, "onnxruntime", CurrentRuntimeIdentifier);
    public string RuntimeManifestPath => Path.Combine(RuntimeRootDirectory, "manifest.json");

    public bool AutoInstallRuntime { get; set; } =
        !string.Equals(Environment.GetEnvironmentVariable("MELOMG_OFFLINE"), "1", StringComparison.OrdinalIgnoreCase);
    public string DefaultRuntimeProvider { get; set; } = "directml";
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
        var overrideDir = Environment.GetEnvironmentVariable("MELOMG_APP_DATA");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? Path.GetFullPath(overrideDir)
            : DefaultUnoverriddenAppDataDirectory;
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

public sealed class FileSystemWorkspaceService : IWorkspaceFileSystem
{
    public void EnsureDirectoryExists(string directoryPath)
    {
        if (!string.IsNullOrWhiteSpace(directoryPath))
            Directory.CreateDirectory(directoryPath);
    }

    public void TryDeleteDirectoryRecursive(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
                Directory.Delete(directoryPath, recursive: true);
        }
        catch { }
    }

    public void TryRollbackMovedProjectPdf(string sourcePdfPath, string movedPdfPath, string projectDirectory, bool projectDirExisted)
    {
        if (!string.Equals(sourcePdfPath, movedPdfPath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(movedPdfPath) && !File.Exists(sourcePdfPath))
                    File.Move(movedPdfPath, sourcePdfPath);
            }
            catch { }
        }

        if (!projectDirExisted && Directory.Exists(projectDirectory))
        {
            try
            {
                foreach (var dbFile in Directory.EnumerateFiles(projectDirectory, "Doc_*.db*"))
                {
                    try { File.Delete(dbFile); } catch { }
                }
                string figsDir = Path.Combine(projectDirectory, "figures");
                if (Directory.Exists(figsDir) && !Directory.EnumerateFileSystemEntries(figsDir).Any())
                    Directory.Delete(figsDir, recursive: false);
                if (!Directory.EnumerateFileSystemEntries(projectDirectory).Any())
                    Directory.Delete(projectDirectory, recursive: false);
            }
            catch { }
        }
    }

    public async Task WriteTextFileAsync(string outputPath, string content, CancellationToken cancellationToken = default)
    {
        string? parentDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        await File.WriteAllTextAsync(outputPath, content, cancellationToken);
    }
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

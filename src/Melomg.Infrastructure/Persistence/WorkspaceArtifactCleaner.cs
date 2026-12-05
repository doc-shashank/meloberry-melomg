using Microsoft.Data.Sqlite;

namespace Melomg.Infrastructure.Persistence;

internal static class WorkspaceArtifactCleaner
{
    internal static void TryCleanupWorkspaceArtifacts(
        string storageDirectory,
        string databasePath,
        bool removeGeneratedImages,
        bool throwOnDatabaseDeleteFailure)
    {
        if (!Directory.Exists(storageDirectory) && !File.Exists(databasePath))
            return;

        if (File.Exists(databasePath))
            TryDeleteDatabaseFileWithRetry(databasePath, throwOnFailure: throwOnDatabaseDeleteFailure);

        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            string sidecar = databasePath + suffix;
            if (File.Exists(sidecar))
                TryDeleteDatabaseFileWithRetry(sidecar, throwOnFailure: false);
        }

        var qaManifest = Path.Combine(storageDirectory, ".qa_overlays");
        TryDeleteFileSilent(qaManifest);

        foreach (var subName in new[] { "pages", "qa_overlay" })
        {
            string subDir = Path.Combine(storageDirectory, subName);
            if (!Directory.Exists(subDir)) continue;
            if (removeGeneratedImages)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(subDir, "page_*.*"))
                        TryDeleteFileSilent(f);
                }
                catch { }
            }
            TryDeleteEmptyDirectorySilent(subDir);
        }

        var figuresDir = Path.Combine(storageDirectory, "figures");
        if (Directory.Exists(figuresDir))
        {
            if (removeGeneratedImages)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(figuresDir))
                    {
                        string name = Path.GetFileName(f);
                        if (name.StartsWith("fig_", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Fig_", StringComparison.Ordinal) ||
                            string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteFileSilent(f);
                        }
                    }
                }
                catch { }
            }
            TryDeleteEmptyDirectorySilent(figuresDir);
        }

        // Delete containing folder ONLY if completely empty — never deletes user PDFs or unrelated files.
        TryDeleteEmptyDirectorySilent(storageDirectory);
        TryCleanupEmptyCacheAncestors(storageDirectory);
    }

    private static void TryCleanupEmptyCacheAncestors(string storageDirectory)
    {
        try
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(storageDirectory));
            if (string.IsNullOrWhiteSpace(parent)) return;

            string parentName = Path.GetFileName(parent);
            if (string.Equals(parentName, "melomg", StringComparison.OrdinalIgnoreCase))
            {
                string? grandParent = Path.GetDirectoryName(parent);
                if (!string.IsNullOrWhiteSpace(grandParent) &&
                    string.Equals(Path.GetFileName(grandParent), ".meloberry", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteEmptyDirectorySilent(parent);
                    TryDeleteEmptyDirectorySilent(grandParent);
                }
            }
            else if (string.Equals(parentName, "docs", StringComparison.OrdinalIgnoreCase))
            {
                string? grandParent = Path.GetDirectoryName(parent);
                if (!string.IsNullOrWhiteSpace(grandParent) &&
                    string.Equals(Path.GetFileName(grandParent), "cache", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteEmptyDirectorySilent(parent);
                    TryDeleteEmptyDirectorySilent(grandParent);
                }
            }
        }
        catch { }
    }

    internal static void TryDeleteDatabaseFileWithRetry(string filePath, bool throwOnFailure)
    {
        const int maxAttempts = 6;
        Exception? lastError = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                File.SetAttributes(filePath, FileAttributes.Normal);
                File.Delete(filePath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (attempt < maxAttempts)
                {
                    Thread.Sleep(25 * attempt);
                }
            }
        }

        if (throwOnFailure && File.Exists(filePath))
            throw new IOException($"Failed to delete workspace database '{filePath}': {lastError?.Message}", lastError);
    }

    internal static void TryDeleteFileSilent(string path) => PathFileHelpers.TryDeleteFileSilent(path);

    internal static void TryDeleteEmptyDirectorySilent(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch { }
    }
}

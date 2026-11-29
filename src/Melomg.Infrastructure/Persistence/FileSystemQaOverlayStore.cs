using Melomg.Application.Abstractions;

namespace Melomg.Infrastructure.Persistence;

internal sealed class FileSystemQaOverlayStore : IQaOverlayStore
{
    private const string ManifestFileName = ".qa_overlays";

    public void Track(string workspaceStorageDir, IReadOnlyList<RenderedPageArtifact> artifacts)
    {
        try
        {
            Directory.CreateDirectory(workspaceStorageDir);
            string manifestPath = Path.Combine(workspaceStorageDir, ManifestFileName);
            var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(manifestPath))
            {
                foreach (var line in File.ReadAllLines(manifestPath))
                    if (!string.IsNullOrWhiteSpace(line)) tracked.Add(line.Trim());
            }

            foreach (var art in artifacts)
                if (!string.IsNullOrWhiteSpace(art.OutputImagePath)) tracked.Add(Path.GetFullPath(art.OutputImagePath));

            File.WriteAllLines(manifestPath, tracked);
        }
        catch { }
    }

    public int Cleanup(string workspaceStorageDir)
    {
        int cleanedCount = 0;
        var candidateFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string manifestPath = Path.Combine(workspaceStorageDir, ManifestFileName);
        string protectedWorkspace = Path.GetFullPath(workspaceStorageDir);
        string workspacePrefix = protectedWorkspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string protectedFigures = Path.GetFullPath(Path.Combine(workspaceStorageDir, "figures"));

        try
        {
            if (File.Exists(manifestPath))
            {
                foreach (var line in File.ReadAllLines(manifestPath))
                    if (!string.IsNullOrWhiteSpace(line)) candidateFiles.Add(Path.GetFullPath(line.Trim()));
            }
        }
        catch { }

        foreach (string subName in new[] { "pages", "qa_overlay" })
        {
            string subDir = Path.Combine(workspaceStorageDir, subName);
            try
            {
                if (Directory.Exists(subDir))
                    foreach (var file in Directory.GetFiles(subDir, "*_overlay.*"))
                        candidateFiles.Add(Path.GetFullPath(file));
            }
            catch { }
        }

        foreach (var filePath in candidateFiles)
        {
            try
            {
                if (!IsSafeOverlayImageFile(filePath)) continue;
                string? parent = Path.GetDirectoryName(filePath);
                File.Delete(filePath);
                cleanedCount++;
                if (!string.IsNullOrWhiteSpace(parent)) candidateDirs.Add(Path.GetFullPath(parent));
            }
            catch { }
        }

        try { if (File.Exists(manifestPath)) File.Delete(manifestPath); } catch { }

        foreach (var dir in candidateDirs)
        {
            try
            {
                if (string.Equals(dir, protectedWorkspace, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dir, protectedFigures, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool underWorkspace = dir.StartsWith(workspacePrefix, StringComparison.OrdinalIgnoreCase);
                if (underWorkspace && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir, recursive: false);
            }
            catch { }
        }

        return cleanedCount;
    }

    private static bool IsSafeOverlayImageFile(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Path.GetFileNameWithoutExtension(filePath).EndsWith("_overlay", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!File.Exists(filePath) || (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
            return false;

        Span<byte> hdr = stackalloc byte[8];
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        int read = fs.Read(hdr);
        bool isPng = read >= 8 && hdr[0] == 0x89 && hdr[1] == 0x50 && hdr[2] == 0x4E && hdr[3] == 0x47;
        bool isJpg = read >= 3 && hdr[0] == 0xFF && hdr[1] == 0xD8 && hdr[2] == 0xFF;
        return isPng || isJpg;
    }
}

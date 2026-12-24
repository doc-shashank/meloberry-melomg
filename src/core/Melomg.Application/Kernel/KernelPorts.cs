namespace Melomg.Application.Kernel;

public sealed record RenderedRgbBitmap(int Width, int Height, int Dpi, byte[] RgbPixels, string RenderEngine);

public interface IIdGenerator
{
    string NewDocumentId();
    string NewFigureId();
}

public interface IWorkingDirectoryProvider
{
    string GetCurrentDirectory();
    string NormalizeDirectoryPath(string? explicitPath);
    bool DirectoryExists(string path);
    bool FileExists(string path);
}

public interface IWorkspaceFileSystem
{
    void EnsureDirectoryExists(string directoryPath);
    void TryDeleteDirectoryRecursive(string directoryPath);
    void TryRollbackMovedProjectPdf(string sourcePdfPath, string movedPdfPath, string projectDirectory, bool projectDirExisted);
    Task WriteTextFileAsync(string outputPath, string content, CancellationToken cancellationToken = default);
}

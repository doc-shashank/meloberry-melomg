using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Melomg.Application;
using Melomg.Application.Abstractions;
using Melomg.Application.UseCases.Diagnostics;
using Melomg.Application.UseCases.Extraction;
using Melomg.Application.UseCases.Models;
using Melomg.Domain.Documents;
using Melomg.Domain.Models;
using Melomg.Infrastructure;
using Melomg.Infrastructure.Onnx;
using Melomg.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Melomg.UnitTests;

public sealed class RuntimeAndCacheHygieneTests
{
    [Fact]
    public async Task OnnxRuntimeManager_SkipsModelWhenNotRequired_RepairsMissingOrCorrupt_And_SkipsIdenticalForce()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_hygiene_{Guid.NewGuid():N}");
        try
        {
            var ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            var modelBytes = OnnxProtobufEngine.BuildCompactDocLayoutOnnxModel(1024, 1024, 17);
            var handler = new CountingMockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/doclayout.onnx"] = modelBytes
            });

            var opts = new MelomgStorageOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                DefaultRuntimeProvider = "cpu",
                VerifyNativeLoadOnInstall = false,
                AutoInstallRuntime = true,
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx",
                ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedPretrainedModelSha256 = Sha256Hex(modelBytes),
                HttpMessageHandlerOverride = handler
            };

            var engine = new OnnxProtobufEngine(opts);
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var mgr = new OnnxRuntimeManager(opts, engine, sessionHost);

            // 1. requirePretrainedModel: false skips 40 MB model download
            var s1 = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: false);
            Assert.True(s1.IsInstalled);
            Assert.False(s1.PretrainedModelInstalled);
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(0, handler.GetCount("https://test.local/doclayout.onnx"));

            // 2. requirePretrainedModel: true auto-downloads missing model without re-downloading DLLs
            var s2 = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: true);
            Assert.True(s2.IsInstalled);
            Assert.True(s2.PretrainedModelInstalled);
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));

            // 3. Force = true skips re-downloading identical verified model
            var forceRes = await mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true, Force: true));
            Assert.True(forceRes.IsSuccess);
            Assert.Equal(2, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));

            // 4. Corrupt pretrained model on disk is detected and repaired
            await File.WriteAllBytesAsync(opts.PretrainedModelPath, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D]);
            var corruptStatus = await mgr.GetStatusAsync();
            Assert.False(corruptStatus.PretrainedModelInstalled);

            var repaired = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: true);
            Assert.True(repaired.PretrainedModelInstalled);
            Assert.Equal(2, handler.GetCount("https://test.local/doclayout.onnx"));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CacheStore_ClearsCachedDocs_PreservesProjectDocs_And_PrunesStaleRegistry()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_cache_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var wd = new WorkingDirectoryProvider();
            var onnxEngine = new OnnxProtobufEngine(opts);
            var settingsRepo = new SqliteModelSettingsRepository(opts, onnxEngine);
            var qaStore = new FileSystemQaOverlayStore();
            var repo = new SqliteDocumentWorkspaceRepository(settingsRepo, wd, qaStore);
            var cacheStore = new DocumentCacheStore(opts, settingsRepo, qaStore);

            string userPdf = Path.Combine(tempRoot, "book.pdf");
            await File.WriteAllTextAsync(userPdf, "%PDF-1.4\n");

            // Standard cached doc in AppData cache/docs/
            string cachedDir = Path.Combine(opts.DocumentCacheDirectory, "Doc_cached1");
            var cachedDoc = PdfDocument.Create(
                "Doc_cached1", "Cached Book", userPdf, userPdf, new string('a', 64), cachedDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Standard, retainDatabase: true).Value;
            await repo.CreateDocumentAsync(cachedDoc);

            // Project doc in user project folder
            string projectDir = Path.Combine(tempRoot, "project_book");
            string projectPdf = Path.Combine(projectDir, "book.pdf");
            Directory.CreateDirectory(projectDir);
            await File.WriteAllTextAsync(projectPdf, "%PDF-1.4\n");
            var projectDoc = PdfDocument.Create(
                "Doc_proj1", "Project Book", projectPdf, projectPdf, new string('b', 64), projectDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Project, retainDatabase: true).Value;
            await repo.CreateDocumentAsync(projectDoc);

            var statusHandler = new GetCacheStatusHandler(cacheStore);
            var clearHandler = new ClearCacheHandler(cacheStore);

            var status = (await statusHandler.HandleAsync(new GetCacheStatusQuery())).Value;
            Assert.Equal(1, status.CachedDocumentCount);
            Assert.True(status.TotalBytes > 0);

            var cleared = (await clearHandler.HandleAsync(new ClearCacheCommand(IncludeProjects: false))).Value;
            Assert.True(cleared.RemovedDocuments >= 1);
            Assert.True(cleared.FreedBytes > 0);
            Assert.False(Directory.Exists(cachedDir));
            Assert.True(File.Exists(userPdf));
            Assert.True(File.Exists(Path.Combine(projectDir, "Doc_proj1.db")));
            Assert.True(File.Exists(projectPdf));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OnnxRuntimeManager_CancellationDoesNotDeadlockGate_ConcurrentInstallsDownloadOnce_And_ShaCheckedWithoutPinnedFlag()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_rt_lock_{Guid.NewGuid():N}");
        try
        {
            var ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            var modelBytes = OnnxProtobufEngine.BuildCompactDocLayoutOnnxModel(1024, 1024, 17);
            var handler = new CountingMockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/doclayout.onnx"] = modelBytes
            });

            var opts = new MelomgStorageOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                DefaultRuntimeProvider = "cpu",
                VerifyNativeLoadOnInstall = false,
                RequirePinnedSha256 = false,
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx",
                ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedPretrainedModelSha256 = Sha256Hex(modelBytes),
                HttpMessageHandlerOverride = handler
            };

            var engine = new OnnxProtobufEngine(opts);
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var mgr = new OnnxRuntimeManager(opts, engine, sessionHost);

            // 1. Pre-cancelled InstallAsync must not deadlock _gate
            using var preCancelled = new CancellationTokenSource();
            preCancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true), cancellationToken: preCancelled.Token));

            // 2. Concurrent installs serialize cleanly and only download once
            var tasks = Enumerable.Range(0, 3)
                .Select(_ => mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true)))
                .ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.All(results, r => Assert.True(r.IsSuccess));
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));
            Assert.Empty(Directory.GetFiles(opts.RuntimeRootDirectory, ".manifest.*.tmp"));

            // 3. Corrupt model is still detected when RequirePinnedSha256 = false if ExpectedPretrainedModelSha256 is set
            await File.WriteAllBytesAsync(opts.PretrainedModelPath, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D]);
            var corruptStatus = await mgr.GetStatusAsync();
            Assert.False(corruptStatus.PretrainedModelInstalled);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NativeOnnxRuntimeSessionHost_EvictsStaleEntries_And_DefersDisposalWhileLeased()
    {
        using var host = new NativeOnnxRuntimeSessionHost();
        var oldSession = new TrackingDisposable();
        var newSession = new TrackingDisposable();

        var oldEntry = new NativeOnnxRuntimeSessionHost.CachedSessionEntry(
            oldSession, "onnxruntime-cpu", "images", 1024, 1024, null);
        Assert.True(oldEntry.TryAcquireLease());

        host.RegisterAndEvictStaleEntriesLocked(@"C:\models\doclayout.onnx", @"C:\models\doclayout.onnx|cpu|1|1024x1024|", oldEntry);
        Assert.Equal(1, host.CachedSessionCount);

        var newEntry = new NativeOnnxRuntimeSessionHost.CachedSessionEntry(
            newSession, "onnxruntime-cpu", "images", 1024, 1024, null);
        Assert.True(newEntry.TryAcquireLease());

        host.RegisterAndEvictStaleEntriesLocked(@"C:\models\doclayout.onnx", @"C:\models\doclayout.onnx|cpu|2|1024x1024|", newEntry);
        Assert.Equal(1, host.CachedSessionCount);
        Assert.False(oldSession.IsDisposed);

        oldEntry.ReleaseLease();
        Assert.True(oldSession.IsDisposed);

        newEntry.ReleaseLease();
        Assert.False(newSession.IsDisposed);
    }

    [Fact]
    public async Task CacheStore_RespectsTempAgeGuard_PrunesMissingSourcePdf_And_PreservesProjectPdfAndFigures()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_cache_edge_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string freshTemp = Path.Combine(Path.GetTempPath(), $"melomg_oneshot_fresh_{Guid.NewGuid():N}");
        string agedTemp = Path.Combine(Path.GetTempPath(), $"melomg_oneshot_aged_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(freshTemp);
            Directory.CreateDirectory(agedTemp);
            await File.WriteAllBytesAsync(Path.Combine(agedTemp, "stale.bin"), [1, 2, 3, 4]);
            Directory.SetLastWriteTimeUtc(agedTemp, DateTime.UtcNow.AddMinutes(-20));

            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var wd = new WorkingDirectoryProvider();
            var onnxEngine = new OnnxProtobufEngine(opts);
            var settingsRepo = new SqliteModelSettingsRepository(opts, onnxEngine);
            var qaStore = new FileSystemQaOverlayStore();
            var repo = new SqliteDocumentWorkspaceRepository(settingsRepo, wd, qaStore);
            var cacheStore = new DocumentCacheStore(opts, settingsRepo, qaStore);

            // Missing source PDF entry
            string missingPdf = Path.Combine(tempRoot, "deleted_book.pdf");
            string staleCacheDir = Path.Combine(opts.DocumentCacheDirectory, "Doc_stale1");
            var staleDoc = PdfDocument.Create(
                "Doc_stale1", "Deleted Book", missingPdf, missingPdf, new string('c', 64), staleCacheDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Standard, retainDatabase: true,
                sourceCanonicalPath: missingPdf).Value;
            await repo.CreateDocumentAsync(staleDoc);

            // Project doc with PDF + extracted figure
            string projectDir = Path.Combine(tempRoot, "project_keep");
            string projectPdf = Path.Combine(projectDir, "book.pdf");
            string projectFigs = Path.Combine(projectDir, "figures");
            Directory.CreateDirectory(projectFigs);
            var pdfPayload = new byte[4096];
            Array.Fill(pdfPayload, (byte)'P');
            await File.WriteAllBytesAsync(projectPdf, pdfPayload);
            string keptFig = Path.Combine(projectFigs, "fig_1.png");
            await File.WriteAllBytesAsync(keptFig, [1, 2, 3]);

            var projectDoc = PdfDocument.Create(
                "Doc_proj_keep", "Project Keep", projectPdf, projectPdf, new string('d', 64), projectDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Project, retainDatabase: true,
                sourceCanonicalPath: projectPdf).Value;
            await repo.CreateDocumentAsync(projectDoc);

            var status = await cacheStore.GetCacheStatusAsync();
            Assert.True(status.StaleRegistryCount >= 1);

            var cleared = await cacheStore.ClearCacheAsync(includeProjects: true);
            Assert.True(Directory.Exists(freshTemp));
            Assert.False(Directory.Exists(agedTemp));
            Assert.False(Directory.Exists(staleCacheDir));
            Assert.True(File.Exists(projectPdf));
            Assert.True(File.Exists(keptFig));
            Assert.False(File.Exists(Path.Combine(projectDir, "Doc_proj_keep.db")));
            Assert.True(cleared.FreedBytes < pdfPayload.LongLength + 100000);
        }
        finally
        {
            try { if (Directory.Exists(freshTemp)) Directory.Delete(freshTemp, recursive: true); } catch { }
            try { if (Directory.Exists(agedTemp)) Directory.Delete(agedTemp, recursive: true); } catch { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ExtractFigures_InvalidatesHeuristicDedupAfterModelChange_And_DefaultsNonProjectOutputToCwd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_dedup_{Guid.NewGuid():N}");
        var cwdDir = Path.Combine(tempRoot, "cwd");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(cwdDir);
        try
        {
            var pdfPath = Path.Combine(tempRoot, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            var services = new ServiceCollection();
            services.AddApplication();
            services.AddInfrastructure(o =>
            {
                o.AppDataDirectory = appData;
                o.AutoInstallRuntime = false;
            });
            services.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(cwdDir));

            await using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var extract = scope.ServiceProvider.GetRequiredService<ExtractFiguresHandler>();
            var setModel = scope.ServiceProvider.GetRequiredService<SetModelHandler>();

            // 1. Initial --retain-db extract under heuristic-fallback writes to cwd (not cache/docs/Doc_*/figures)
            var res1 = await extract.HandleAsync(new ExtractFiguresCommand(
                pdfPath, Selectors: ["all"], RetainDatabase: true, Offline: true));
            Assert.True(res1.IsSuccess, res1.Error?.Description);
            Assert.Equal(cwdDir, res1.Value.OutputDirectory);
            string docId1 = res1.Value.DocumentId;

            // 2. Direct extract by Doc_id without -o also writes to cwd
            var resDirect = await extract.HandleAsync(new ExtractFiguresCommand(docId1, Selectors: ["all"], Offline: true));
            Assert.True(resDirect.IsSuccess, resDirect.Error?.Description);
            Assert.Equal(cwdDir, resDirect.Value.OutputDirectory);

            // 3. Switch active model to a custom ONNX file -> dedup must invalidate heuristic-fallback cache
            var customModelPath = Path.Combine(tempRoot, "custom_layout_imgsz640.onnx");
            await File.WriteAllBytesAsync(customModelPath, OnnxProtobufEngine.BuildCompactDocLayoutOnnxModel(640, 640, 17));
            var setRes = await setModel.HandleAsync(new SetModelCommand(customModelPath));
            Assert.True(setRes.IsSuccess, setRes.Error?.Description);

            var res2 = await extract.HandleAsync(new ExtractFiguresCommand(
                pdfPath, Selectors: ["all"], RetainDatabase: true, Offline: true));
            Assert.True(res2.IsSuccess, res2.Error?.Description);
            Assert.NotEqual(docId1, res2.Value.DocumentId);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class TrackingDisposable : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }

    private sealed class FixedWorkingDirectoryProvider(string cwd) : IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => cwd;
        public string NormalizeDirectoryPath(string? explicitPath) =>
            string.IsNullOrWhiteSpace(explicitPath) ? cwd : Path.GetFullPath(explicitPath.Trim());
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private sealed class CountingMockDownloadHandler(Dictionary<string, byte[]> payloads) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

        public int GetCount(string url) => _counts.GetValueOrDefault(url, 0);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            _counts[url] = _counts.GetValueOrDefault(url, 0) + 1;

            if (payloads.TryGetValue(url, out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] BuildZipArchive(params (string EntryPath, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = zip.CreateEntry(path);
                using var s = entry.Open();
                s.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] BuildFakePeBytes(string tag)
    {
        var bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        var tagBytes = Encoding.ASCII.GetBytes(tag);
        Array.Copy(tagBytes, 0, bytes, 64, Math.Min(tagBytes.Length, 128));
        return bytes;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Melomg.Infrastructure.Onnx;

public sealed record NeuralFigureBox(BoundingBox NormalizedBox, double Confidence, FigureCategory Category, string ClassLabel);

public sealed record NeuralTextRegion(BoundingBox NormalizedBox, double Confidence, bool IsTitle);

public sealed record NeuralLayoutOutput(
    IReadOnlyList<NeuralFigureBox> Figures,
    IReadOnlyList<BoundingBox> CaptionNormalizedBoxes,
    IReadOnlyList<NeuralTextRegion>? TextRegions = null);

/// <summary>
/// Manages dynamic Win32 loading of AppData-hosted ONNX Runtime DLLs (DirectML GPU + CPU fallback)
/// and pooled <see cref="InferenceSession"/> caching.
/// </summary>
public sealed class NativeOnnxRuntimeSessionHost : IDisposable
{
    private sealed record NativeLoadSnapshot(string VersionDir, nint OnnxRuntimeHandle);

    private static readonly object ResolverGate = new();
    private static bool s_resolverInstalled;
    private static NativeOnnxRuntimeSessionHost? s_activeHost;

    private readonly object _hostGate = new();
    private readonly object _sessionCacheGate = new();
    private readonly ReaderWriterLockSlim _inferenceLock = new(LockRecursionPolicy.NoRecursion);
    private readonly ConcurrentDictionary<string, CachedSessionEntry> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<nint> _auxiliaryHandles = [];

    private volatile NativeLoadSnapshot? _nativeSnapshot;
    private string? _loadedVersionDir;
    private string? _loadedProvider;
    private nint _dllDirectoryCookie;
    private nint _directMlHandle;
    private nint _providersSharedHandle;
    private nint _onnxRuntimeHandle;
    private bool _disposed;

    internal sealed class CachedSessionEntry(
        IDisposable sessionResource, string activeEngine, string inputName,
        int inputWidth, int inputHeight, IReadOnlyList<string>? customClasses)
    {
        private readonly object _stateGate = new();
        private int _refCount;
        private bool _disposed;

        public IDisposable SessionResource { get; } = sessionResource;
        public InferenceSession Session => (InferenceSession)SessionResource;
        public string ActiveEngine { get; } = activeEngine;
        public string InputName { get; } = inputName;
        public int InputWidth { get; } = inputWidth;
        public int InputHeight { get; } = inputHeight;
        public IReadOnlyList<string>? CustomClasses { get; } = customClasses;
        public object DirectMlGate { get; } = new();

        public bool TryAcquireLease()
        {
            lock (_stateGate)
            {
                if (_disposed) return false;
                _refCount++;
                return true;
            }
        }

        public void ReleaseLease()
        {
            bool disposeNow = false;
            lock (_stateGate)
            {
                if (_refCount > 0) _refCount--;
                if (_disposed && _refCount == 0)
                    disposeNow = true;
            }
            if (disposeNow)
            {
                try { SessionResource.Dispose(); } catch { }
            }
        }

        public void MarkForDisposal()
        {
            bool disposeNow = false;
            lock (_stateGate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_refCount == 0)
                    disposeNow = true;
            }
            if (disposeNow)
            {
                try { SessionResource.Dispose(); } catch { }
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint AddDllDirectory(string newDirectory);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDllDirectory(nint cookie);

    public bool TryEnsureLoaded(string versionDir, string provider, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(versionDir) || !Directory.Exists(versionDir))
        {
            errorMessage = $"Runtime directory '{versionDir}' does not exist.";
            return false;
        }

        string ortFileName = OperatingSystem.IsWindows() ? "onnxruntime.dll"
            : OperatingSystem.IsMacOS() ? "libonnxruntime.dylib"
            : "libonnxruntime.so";
        string ortDll = Path.Combine(versionDir, ortFileName);
        if (!File.Exists(ortDll))
        {
            errorMessage = $"Missing '{ortDll}'.";
            return false;
        }

        lock (_hostGate)
        {
            if (_disposed) { errorMessage = "ONNX session host is disposed."; return false; }

            if (string.Equals(_loadedVersionDir, versionDir, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_loadedProvider, provider, StringComparison.OrdinalIgnoreCase) &&
                _onnxRuntimeHandle != 0)
            {
                return true;
            }

            UnloadHandlesLocked();
            InstallDllImportResolverOnce(this);

            try
            {
                if (OperatingSystem.IsWindows())
                    _dllDirectoryCookie = AddDllDirectory(versionDir);

                if (OperatingSystem.IsWindows() && string.Equals(provider, "directml", StringComparison.OrdinalIgnoreCase))
                {
                    string dmlDll = Path.Combine(versionDir, "DirectML.dll");
                    if (File.Exists(dmlDll) && NativeLibrary.TryLoad(dmlDll, out nint dmlHandle))
                        _directMlHandle = dmlHandle;
                }

                string sharedFileName = OperatingSystem.IsWindows() ? "onnxruntime_providers_shared.dll"
                    : OperatingSystem.IsMacOS() ? "libonnxruntime_providers_shared.dylib"
                    : "libonnxruntime_providers_shared.so";
                string sharedDll = Path.Combine(versionDir, sharedFileName);
                if (File.Exists(sharedDll) && NativeLibrary.TryLoad(sharedDll, out nint sharedHandle))
                    _providersSharedHandle = sharedHandle;

                if (!NativeLibrary.TryLoad(ortDll, out nint ortHandle))
                {
                    UnloadHandlesLocked();
                    errorMessage = $"Failed to load native library '{ortDll}'.";
                    return false;
                }

                _onnxRuntimeHandle = ortHandle;
                _loadedVersionDir = versionDir;
                _loadedProvider = provider;
                _nativeSnapshot = new NativeLoadSnapshot(versionDir, ortHandle);
                return true;
            }
            catch (Exception ex)
            {
                UnloadHandlesLocked();
                errorMessage = ex.Message;
                return false;
            }
        }
    }

    public bool TryRunLayoutDetection(
        string versionDir, string provider, string modelPath, IReadOnlyList<string>? fallbackClasses,
        RenderedRgbBitmap pageBitmap, double confidenceThreshold, double iouThreshold,
        out NeuralLayoutOutput output, out string activeEngine, out string? errorMessage,
        int fallbackInputWidth = 1024, int fallbackInputHeight = 1024)
    {
        output = new NeuralLayoutOutput([], []);
        activeEngine = "managed-fallback";
        errorMessage = null;

        if (!TryEnsureLoaded(versionDir, provider, out errorMessage))
            return false;

        _inferenceLock.EnterReadLock();
        try
        {
            if (_disposed || _nativeSnapshot is null)
            {
                errorMessage = "ONNX runtime was unloaded.";
                return false;
            }

            var entry = GetOrCreateSession(modelPath, provider, fallbackClasses, fallbackInputWidth, fallbackInputHeight);
            try
            {
                activeEngine = entry.ActiveEngine;

                var (tensorData, scale, padX, padY) = YoloLayoutDecoder.LetterboxRgbToNchwFloat(
                    pageBitmap.RgbPixels, pageBitmap.Width, pageBitmap.Height, entry.InputWidth, entry.InputHeight);

                var inputTensor = new DenseTensor<float>(tensorData, [1, 3, entry.InputHeight, entry.InputWidth]);
                bool isDirectMl = string.Equals(entry.ActiveEngine, "onnxruntime-directml", StringComparison.OrdinalIgnoreCase);
                if (isDirectMl)
                {
                    lock (entry.DirectMlGate)
                    {
                        return RunSessionAndDecode(entry, inputTensor, scale, padX, padY, pageBitmap.Width, pageBitmap.Height, confidenceThreshold, iouThreshold, out output);
                    }
                }

                return RunSessionAndDecode(entry, inputTensor, scale, padX, padY, pageBitmap.Width, pageBitmap.Height, confidenceThreshold, iouThreshold, out output);
            }
            finally
            {
                entry.ReleaseLease();
            }
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            _inferenceLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Runs a generic single-image-input ONNX model (e.g., segmentation or DBNet bitmap text detector)
    /// reusing the pooled DirectML/CPU <see cref="InferenceSession"/> host.
    /// </summary>
    public bool TryRunSingleImageModel(
        string versionDir, string provider, string modelPath,
        float[] inputNchwData, int inputWidth, int inputHeight,
        out float[] outputData, out int[] outputDims, out string? errorMessage)
    {
        outputData = [];
        outputDims = [];
        errorMessage = null;

        if (!TryEnsureLoaded(versionDir, provider, out errorMessage))
            return false;

        _inferenceLock.EnterReadLock();
        try
        {
            if (_disposed || _nativeSnapshot is null)
            {
                errorMessage = "ONNX runtime was unloaded.";
                return false;
            }

            var entry = GetOrCreateSession(modelPath, provider, fallbackClasses: null, inputWidth, inputHeight);
            try
            {
                var inputTensor = new DenseTensor<float>(inputNchwData, [1, 3, inputHeight, inputWidth]);
                bool isDirectMl = string.Equals(entry.ActiveEngine, "onnxruntime-directml", StringComparison.OrdinalIgnoreCase);

                void Execute(out float[] dataOut, out int[] dimsOut)
                {
                    using var results = entry.Session.Run([NamedOnnxValue.CreateFromTensor(entry.InputName, inputTensor)]);
                    var first = results.FirstOrDefault();
                    if (first is null)
                    {
                        dataOut = [];
                        dimsOut = [];
                        return;
                    }
                    var outTensor = first.AsTensor<float>();
                    dataOut = outTensor is DenseTensor<float> dense ? dense.Buffer.ToArray() : outTensor.ToArray();
                    dimsOut = outTensor.Dimensions.ToArray();
                }

                if (isDirectMl)
                {
                    lock (entry.DirectMlGate)
                        Execute(out outputData, out outputDims);
                }
                else
                {
                    Execute(out outputData, out outputDims);
                }

                return outputData.Length > 0 && outputDims.Length >= 2;
            }
            finally
            {
                entry.ReleaseLease();
            }
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            _inferenceLock.ExitReadLock();
        }
    }

    public void UnloadAllForUninstall()
    {
        lock (_hostGate)
        {
            if (_disposed) return;
            UnloadHandlesLocked();
        }
    }

    public void Dispose()
    {
        lock (_hostGate)
        {
            if (_disposed) return;
            _disposed = true;
            UnloadHandlesLocked();
        }

        lock (ResolverGate)
        {
            if (ReferenceEquals(s_activeHost, this))
                s_activeHost = null;
        }

        _inferenceLock.Dispose();
    }

    private CachedSessionEntry GetOrCreateSession(
        string modelPath,
        string requestedProvider,
        IReadOnlyList<string>? fallbackClasses,
        int fallbackInputWidth,
        int fallbackInputHeight)
    {
        int defaultW = fallbackInputWidth > 0 ? fallbackInputWidth : 1024;
        int defaultH = fallbackInputHeight > 0 ? fallbackInputHeight : 1024;
        long ticks = File.GetLastWriteTimeUtc(modelPath).Ticks;
        string fullModelPath = Path.GetFullPath(modelPath);
        string fallbackKey = fallbackClasses is { Count: > 0 } ? string.Join(",", fallbackClasses) : string.Empty;
        string cacheKey = $"{fullModelPath}|{requestedProvider}|{ticks}|{defaultW}x{defaultH}|{fallbackKey}";

        if (_sessions.TryGetValue(cacheKey, out var existing) && existing.TryAcquireLease())
            return existing;

        lock (_sessionCacheGate)
        {
            if (_sessions.TryGetValue(cacheKey, out existing) && existing.TryAcquireLease())
                return existing;

            var (session, activeEngine) = CreateSessionWithProviderFallback(modelPath, requestedProvider);
            var inputMeta = session.InputMetadata.FirstOrDefault();
            string inputName = string.IsNullOrWhiteSpace(inputMeta.Key) ? "images" : inputMeta.Key;
            int[] dims = inputMeta.Value?.Dimensions ?? [1, 3, defaultH, defaultW];
            int inputH = dims.Length >= 4 && dims[2] > 0 ? dims[2] : defaultH;
            int inputW = dims.Length >= 4 && dims[3] > 0 ? dims[3] : defaultW;

            var embeddedClasses = ExtractClassesFromModelMetadata(session.ModelMetadata.CustomMetadataMap);
            var effectiveClasses = embeddedClasses is { Count: > 0 } ? embeddedClasses : (fallbackClasses is { Count: > 0 } ? fallbackClasses : null);

            var created = new CachedSessionEntry(
                session, activeEngine, inputName, inputW, inputH, effectiveClasses);
            created.TryAcquireLease();
            RegisterAndEvictStaleEntriesLocked(fullModelPath, cacheKey, created);

            return created;
        }
    }

    internal int CachedSessionCount => _sessions.Count;

    internal void RegisterAndEvictStaleEntriesLocked(string fullModelPath, string cacheKey, CachedSessionEntry created)
    {
        _sessions[cacheKey] = created;

        string modelPrefix = $"{fullModelPath}|";
        foreach (var staleKey in _sessions.Keys.Where(k =>
            k.StartsWith(modelPrefix, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(k, cacheKey, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (_sessions.TryRemove(staleKey, out var staleEntry))
                staleEntry.MarkForDisposal();
        }
    }

    private static bool RunSessionAndDecode(
        CachedSessionEntry entry,
        DenseTensor<float> inputTensor,
        float scale, float padX, float padY,
        int origWidth, int origHeight,
        double confidenceThreshold, double iouThreshold,
        out NeuralLayoutOutput output)
    {
        output = new NeuralLayoutOutput([], []);
        using var results = entry.Session.Run([NamedOnnxValue.CreateFromTensor(entry.InputName, inputTensor)]);
        var first = results.FirstOrDefault();
        if (first is null) return true;

        var outTensor = first.AsTensor<float>();
        float[] flat = outTensor is DenseTensor<float> dense ? dense.Buffer.ToArray() : outTensor.ToArray();

        output = YoloLayoutDecoder.DecodeYoloOutput(
            flat, outTensor.Dimensions, entry.InputWidth, entry.InputHeight, scale, padX, padY,
            origWidth, origHeight, confidenceThreshold, iouThreshold, entry.CustomClasses);
        return true;
    }

    private static (InferenceSession Session, string ActiveEngine) CreateSessionWithProviderFallback(string modelPath, string requestedProvider)
    {
        if (string.Equals(requestedProvider, "directml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var dmlOptions = new SessionOptions
                {
                    EnableMemoryPattern = false,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
                };
                dmlOptions.AppendExecutionProvider_DML(0);
                return (new InferenceSession(modelPath, dmlOptions), "onnxruntime-directml");
            }
            catch (Exception ex) when (!IsNonRecoverableModelError(ex)) { }
        }

        using var cpuOptions = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        return (new InferenceSession(modelPath, cpuOptions), "onnxruntime-cpu");
    }

    private static bool IsNonRecoverableModelError(Exception ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException)
            return true;

        if (ex is OnnxRuntimeException ortEx)
        {
            string msg = ortEx.Message ?? string.Empty;
            return msg.Contains("InvalidProtobuf", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("INVALID_PROTOBUF", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("NoSuchFile", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("NO_SUCHFILE", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("InvalidGraph", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("INVALID_GRAPH", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Load model", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("failed:Protobuf", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static IReadOnlyList<string>? ExtractClassesFromModelMetadata(IDictionary<string, string>? customMeta)
    {
        if (customMeta is null || customMeta.Count == 0) return null;
        if (customMeta.TryGetValue("melomg_classes", out var rawCsv) &&
            TryParseClassNamesEntry("melomg_classes", rawCsv) is { Count: > 0 } csvParsed)
            return csvParsed;
        if (customMeta.TryGetValue("names", out var rawNames) &&
            TryParseClassNamesEntry("names", rawNames) is { Count: > 0 } dictParsed)
            return dictParsed;
        return null;
    }

    internal static IReadOnlyList<string>? TryParseClassNamesEntry(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (string.Equals(key, "melomg_classes", StringComparison.OrdinalIgnoreCase))
        {
            var parsed = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parsed.Length > 0 ? parsed : null;
        }
        return string.Equals(key, "names", StringComparison.OrdinalIgnoreCase) ? ParsePythonDictClassNames(value) : null;
    }

    internal static IReadOnlyList<string>? ParsePythonDictClassNames(string rawNames)
    {
        var map = new Dictionary<int, string>();
        int maxIdx = -1;
        foreach (var part in rawNames.Trim('{', '}', ' ').Split(','))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            string keyToken = part[..colon].Trim().Trim('\'', '"', ' ');
            if (!int.TryParse(keyToken, out int idx) || idx < 0) continue;
            string val = part[(colon + 1)..].Trim().Trim('\'', '"', ' ');
            if (!string.IsNullOrWhiteSpace(val))
            {
                map[idx] = val;
                if (idx > maxIdx) maxIdx = idx;
            }
        }
        if (map.Count == 0 || maxIdx > 4096) return null;

        var result = new string[maxIdx + 1];
        Array.Fill(result, string.Empty);
        foreach (var (k, v) in map) result[k] = v;
        return result;
    }

    private void UnloadHandlesLocked()
    {
        _nativeSnapshot = null;
        _inferenceLock.EnterWriteLock();
        try
        {
            lock (_sessionCacheGate)
            {
                foreach (var key in _sessions.Keys.ToList())
                    if (_sessions.TryRemove(key, out var entry)) entry.MarkForDisposal();
            }

            while (_auxiliaryHandles.TryTake(out nint aux))
                if (aux != 0) { try { NativeLibrary.Free(aux); } catch { } }

            FreeHandle(ref _onnxRuntimeHandle);
            FreeHandle(ref _providersSharedHandle);
            FreeHandle(ref _directMlHandle);

            if (_dllDirectoryCookie != 0)
            {
                if (OperatingSystem.IsWindows())
            try { RemoveDllDirectory(_dllDirectoryCookie); } catch { }
                _dllDirectoryCookie = 0;
            }

            _loadedVersionDir = null;
            _loadedProvider = null;
        }
        finally
        {
            _inferenceLock.ExitWriteLock();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();

        static void FreeHandle(ref nint handle)
        {
            if (handle == 0) return;
            nint toFree = handle;
            handle = 0;
            try { NativeLibrary.Free(toFree); } catch { }
        }
    }

    private static void InstallDllImportResolverOnce(NativeOnnxRuntimeSessionHost host)
    {
        lock (ResolverGate)
        {
            s_activeHost = host;
            if (s_resolverInstalled) return;
            try { NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, ResolveOnnxNativeLibrary); }
            catch (InvalidOperationException) { }
            s_resolverInstalled = true;
        }
    }

    private static nint ResolveOnnxNativeLibrary(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        var host = s_activeHost;
        var snapshot = host?._nativeSnapshot;
        if (host is null || snapshot is null || string.IsNullOrWhiteSpace(snapshot.VersionDir)) return 0;

        string cleanName = Path.GetFileNameWithoutExtension(libraryName);
        if (string.Equals(cleanName, "onnxruntime", StringComparison.OrdinalIgnoreCase) && snapshot.OnnxRuntimeHandle != 0)
            return snapshot.OnnxRuntimeHandle;

        string ext = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        string fileName = libraryName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
            ? libraryName
            : $"{libraryName}{ext}";
        string candidate = Path.Combine(snapshot.VersionDir, fileName);
        if (!File.Exists(candidate) && !OperatingSystem.IsWindows() && !fileName.StartsWith("lib", StringComparison.Ordinal))
        {
            string libCandidate = Path.Combine(snapshot.VersionDir, $"lib{fileName}");
            if (File.Exists(libCandidate))
                candidate = libCandidate;
        }

        if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out nint depHandle))
        {
            host._auxiliaryHandles.Add(depHandle);
            return depHandle;
        }
        return 0;
    }

    public static (float[] TensorData, float Scale, float PadX, float PadY) LetterboxRgbToNchwFloat(
        byte[] rgbPixels, int srcWidth, int srcHeight, int targetWidth, int targetHeight) =>
        YoloLayoutDecoder.LetterboxRgbToNchwFloat(rgbPixels, srcWidth, srcHeight, targetWidth, targetHeight);

    public static NeuralLayoutOutput DecodeYoloOutput(
        ReadOnlySpan<float> data, ReadOnlySpan<int> dims, int inputW, int inputH, float scale, float padX, float padY,
        int origWidth, int origHeight, double confidenceThreshold, double iouThreshold, IReadOnlyList<string>? customClasses = null) =>
        YoloLayoutDecoder.DecodeYoloOutput(data, dims, inputW, inputH, scale, padX, padY, origWidth, origHeight, confidenceThreshold, iouThreshold, customClasses);
}

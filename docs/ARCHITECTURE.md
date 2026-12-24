# `melomg` Architecture

`melomg` is a **2D Matrix Modular Monolith** combining **4 Horizontal Clean Architecture layers** (`src/core/` + `src/apps/`, compile-time `.csproj` boundaries) with **6 Vertical Domains + `Application/Orchestration/`** (IL-level isolation with **0 exceptions**). All rules are enforced automatically by `tests/Melomg.ArchitectureTests/CleanCliDependencyRuleTests.cs`.

---

## 1. Horizontal Layer & Dependency Matrix

| Layer / Project | Location | Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- |
| `Melomg.Domain` | `src/core/Melomg.Domain` | None (pure .NET BCL) | Any project/NuGet package, `System.Console`, public entity ctors/setters |
| `Melomg.Application` | `src/core/Melomg.Application` | `Melomg.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` | Infrastructure, CLI, SQLite, ONNX Runtime, WinRT, `System.Console`, direct `File`/`Directory`/`FileInfo`/`DirectoryInfo`, `Environment.GetEnvironmentVariable` |
| `Melomg.Infrastructure` | `src/core/Melomg.Infrastructure` | `Melomg.Application`, `Microsoft.Data.Sqlite`, `Microsoft.ML.OnnxRuntime.Managed`, `PDFiumCore`, DI Abstractions | CLI, any `Meloberry.*` project |
| `Melomg.Cli` | `src/apps/Melomg.Cli` | `Melomg.Application`, `Melomg.Infrastructure` (**`Hosting/` only**), DI | Infrastructure outside `Melomg.Cli.Hosting`, direct SQLite/ONNX/`System.Console` in commands |

---

## 2. Vertical Domain Isolation Matrix (0 Exceptions)

Every type in `Melomg.{Domain,Application,Infrastructure}.<Domain>.*` may reference only its allowed target domains (`VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies`):

| Source Domain | Allowed Target Domains | Ownership Across Layers |
| :--- | :--- | :--- |
| `Kernel` | `Kernel` | `Result`, `Error`, `IndexedListReorderer`, `MelomgVersion`, `IndexErrors`, `IIdGenerator`, `IWorkingDirectoryProvider`, `IWorkspaceFileSystem`, `RenderedRgbBitmap`, `MelomgStorageOptions`, `WorkingDirectoryProvider`, `FileSystemWorkspaceService`, `MonotonicTimestampIdGenerator`, `SqliteSettingsDatabase`, `KernelJsonContext` |
| `Documents` | `Kernel`, `Documents` | `PdfDocument`, `DocumentFigure`, `DocumentTable`, `DocumentSectionPartitioner`, `DocumentText`, `FigureLabelMask`, `BoundingBox`, `PolygonRegion`, `FigureVocabulary`, `FigureSequenceAnalyzer`, `FigureQueryParser`, `DocumentErrors`, `FigureErrors`, `LintErrors`, `AddressResolver`, document/figure/mask/cache handlers & ports, `SqliteDocumentWorkspaceRepository`, `SqliteWorkspaceMapper`, `DocumentCacheStore`, `FileSystemQaOverlayStore`, `WorkspaceArtifactCleaner`, `RgbCanvasPrimitives`, `PixelContourExtractor`, `DocumentsJsonContext` |
| `Models` | `Kernel`, `Documents`, `Models` | `OnnxModelProfile`, `ModelSlotProfile`, `ModelErrors`, `RuntimeErrors`, model/runtime ports & handlers, `OnnxProtobufEngine`, `OnnxProtobufCodec`, `OnnxRuntimeManager`, `NativeOnnxRuntimeSessionHost`, `RuntimePackageDownloader`, `YoloLayoutDecoder`, `SqliteModelSettingsRepository`, `RuntimeManifestJsonContext` |
| `PdfAnalysis` | `Kernel`, `Documents`, `Models`, `PdfAnalysis` | `IPdfPageRenderer`, `IPdfIngestionEngine`, `IPdfTextExtractor`, `IPdfTableExtractor`, `IPdfVectorExporter`, `ISubPanelDetector`, `IFigureLabelDetector`, `PdfiumPageRenderer`, `PdfObjectScanner`, `PdfContentStreamParser`, `PdfToUnicodeDecoder`, `PdfSceneModels`, `PdfTextStructureExtractor`, `PdfTableStructureExtractor`, `PdfVectorSvgExporter`, `SubPanelDetector`, `PageFigureDetector`, `CaptionAnchorMatcher`, `VisualBoxRefiner`, `HybridOnnxPdfIngestionEngine` |
| `Extraction` | `Kernel`, `Documents`, `Models`, `PdfAnalysis`, `Extraction` | `ExtractionOptions`, `RenderPageOptions`, `IFigureImageExtractor`, `IPageSnapshotExporter`, `IFigureContourSegmenter`, `IBitmapTextBoxDetector`, `ImageCoordinatesDocument`, `RenderPagesHandler`, `PngJpegFigureExtractor`, `Encoders/` (`PngRgbEncoder`, `JpegBaselineEncoder`), `ImageObfuscator`, `OverlayDrawer`, `OnnxAuxiliaryRunners`, `FigureMetadataJsonContext`, `FigureManifestJsonContext`, `ImageCoordinatesJsonContext` |
| `Configuration` | `Kernel`, `Documents`, `Models`, `Extraction`, `Configuration` | `MelomgDefaultsProfile`, `IDefaultSettingsRepository`, `IControlPanelHost`, `GetDefaults`/`UpdateDefaults`/`ResetDefaults`/`GetControlPanelState` handlers, `SqliteDefaultsRepository`, `HttpControlPanelHost`, `ControlPanelPageBuilder`, `ControlPanelJsonContext`, `DefaultsSettingsJsonContext` |
| `Orchestration` *(App only)* | Any domain | Multi-domain workflows: `IngestPdfHandler`, `ExtractFiguresHandler`, `ExtractTextHandler`, `BundleDocumentHandler`, `GetTargetHandler`, `ListFigureMasksHandler`, `AutoMaskFigureLabelsHandler`, `LintDocumentHandler`, `PdfAnalysisOrchestratorHelper` |

---

## 3. Per-Domain DI Composition

* **Application (`AddApplication()`):** Composes `AddKernel()` -> `AddDocumentsDomain()` -> `AddModelsDomain()` -> `AddExtractionDomain()` -> `AddConfigurationDomain()` -> `AddOrchestration()`.
* **Infrastructure (`AddInfrastructure()`):** Composes `AddInfrastructureKernel()` -> `AddInfrastructureDocumentsDomain()` -> `AddInfrastructureModelsDomain()` -> `AddInfrastructurePdfAnalysisDomain()` -> `AddInfrastructureExtractionDomain()` -> `AddInfrastructureConfigurationDomain()`.

---

## 4. Persistence & Output Artifacts

### Settings SQLite Database (`melomg_settings.db`)
Bootstrapped centrally by `Kernel/SqliteSettingsDatabase` so `Documents`, `Models`, and `Configuration` repositories share connection pragmas and tables without cross-domain coupling:
- `DocumentRegistry` & `FigureEntityIndex` (owned by `Documents/SqliteDocumentWorkspaceRepository` & `DocumentCacheStore`)
- `ModelSlots` (owned by `Models/SqliteModelSettingsRepository`)
- `DefaultSettings` (owned by `Configuration/SqliteDefaultsRepository`)

### Document SQLite Database (`Doc_<d/t>.db`)
- `DocumentMeta`: `Id`, `Title`, `SourcePdfPath`, `StoredPdfPath`, `Sha256Hash`, `ModelName`, `ConfidenceThreshold`, `IngestedAtUtc`, `WorkspaceMode`, `RetainDatabase`, `VocabPrefixesJson`, `VocabNumberingStyle`, `SourceCanonicalPath`, `SourceSha256`, `SourceFileSizeBytes`, `SourceLastWriteTimeUtc`
- `DocumentPages`: `PageNumber`, `WidthPts`, `HeightPts`, `RotationDegrees`
- `DocumentFigures`: `Id`, `SortIndex`, `PageNumber`, `PageFigureIndex`, `Category`, `BboxX..H`, `Confidence`, `Caption`, `Label`, `Source`, `LastExtractedPath`, `CaptionBboxX..H`, `VocabPrefix`, `FigureNumber`, `NormalizedNumber`
- `DocumentFigureMasks`: `FigureId`, `MaskIndex`, `BboxX..H`, `LabelText`, `Style`, `ColorHex`, `PolygonJson`
- `DocumentTextBlocks`: `BlockIndex`, `PageNumber`, `Kind`, `HeadingLevel`, `Text`, `BboxX..H`, `FontSize`, `IsBold`, `IsItalic`

Unsupported figure categories or malformed persisted rows fail fast with `InvalidDataException` on workspace load.

---

## 5. Concurrency, Cleanup & Integrity Guarantees

- **SQLite Concurrency**: Settings and workspace SQLite connections set `Default Timeout=5` and `PRAGMA busy_timeout = 5000`; write connections enable `PRAGMA journal_mode = WAL`. Directory discovery ignores inaccessible subdirectories (`IgnoreInaccessible = true`).
- **Cross-Process Monotonic IDs**: `Kernel/MonotonicTimestampIdGenerator` coordinates `.melomg_id_clock` access via a per-clock Windows named `Mutex` (`Local\MelomgIdClock_<sha256>`) with bounded exclusive file-lock retries.
- **Safe Workspace Cleanup**:
  - `rm` deletes only melomg-owned artifacts (`Doc_*.db`, `-wal`/`-shm`, `.qa_overlays`, generated `page_*` / `fig_*` / `Fig_*` / `manifest.json`) and removes directories only when empty.
  - QA overlay cleanup (`Documents/FileSystemQaOverlayStore`) removes only verified `*_overlay.{png,jpg}` files and only deletes empty directories strictly inside the workspace root (never external user directories).
  - Standard `ingest` and one-shot `extract --retain-db` clean up uncommitted workspace folders on failure via `IWorkspaceFileSystem` so zero orphaned `Doc_*` directories remain.
- **Refresh Snapshot Integrity**: `ingest --refresh` updates `Sha256Hash`, `Pages`, and `IngestedAtUtc` alongside refreshed figure detections so subsequent `check` runs validate against the updated PDF.

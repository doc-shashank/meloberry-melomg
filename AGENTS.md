# AGENTS.md — `melomg` Repository Guide

## Mandatory Agent Directives

1. **Unreleased Repository — Breaking Changes Allowed, Zero Backward Compatibility:** This repository is currently unreleased with no production user base. Breaking changes can happen and should be allowed to happen freely. There must be **no provision for maintaining backward compatibility** at all—do not add legacy migration logic, deprecated env-var aliases, retired model/schema shims, or backward-compatibility fallbacks. Remove obsolete code cleanly and update callers/tests directly.
2. **Keep `AGENTS.md` Synchronized:** Always update `AGENTS.md` whenever the workspace directory structure changes (files or folders added, removed, renamed, or moved).
3. **Always Ask Alignment Questions Before Planning:** Before drafting any implementation plan, ask the user concise alignment and clarifying questions to confirm scope, contracts, and edge cases.
4. **Always Follow 2D Clean Architecture for C#:** Strictly maintain the **Horizontal Clean Architecture** layers (`src/core/` + `src/apps/`) and **6 Vertical Domains + `Application/Orchestration/`** isolation rules enforced with **0 exceptions** by `Melomg.ArchitectureTests`:
   - **`Melomg.Domain`** (`src/core/Melomg.Domain`): Zero project or third-party NuGet dependencies, zero `System.Console` usage, and encapsulates entities (`PdfDocument`, `DocumentFigure`, `OnnxModelProfile`, `MelomgDefaultsProfile`) with private constructors and non-public property setters.
   - **`Melomg.Application`** (`src/core/Melomg.Application`): Depends **only** on `Melomg.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions` (never Infrastructure, CLI, SQLite, ONNX Runtime, WinRT, `System.Console`, direct `File`/`Directory`/`FileInfo`/`DirectoryInfo` I/O, or `Environment.GetEnvironmentVariable`).
   - **`Melomg.Infrastructure`** (`src/core/Melomg.Infrastructure`): Implements per-domain Application ports and owns SQLite persistence, PDFiumCore PDF rendering, ONNX Runtime, image encoding, HTTP control panel, and filesystem I/O.
   - **`Melomg.Cli`** (`src/apps/Melomg.Cli`): Depends on `Melomg.Application` (and `Melomg.Infrastructure` **only** in `Melomg.Cli.Hosting`). No type outside `Melomg.Cli.Hosting` may reference `Melomg.Infrastructure`; command classes must never reference SQLite, ONNX Runtime, or `System.Console` (always write through `IConsole`).
   - **Vertical Domain Isolation**: `Kernel` -> `Kernel`; `Documents` -> `Kernel, Documents`; `Models` -> `Kernel, Documents, Models`; `PdfAnalysis` -> `Kernel, Documents, Models, PdfAnalysis`; `Extraction` -> `Kernel, Documents, Models, PdfAnalysis, Extraction`; `Configuration` -> `Kernel, Documents, Models, Extraction, Configuration`; only `Application/Orchestration/` may coordinate arbitrary domains.
5. **Always Prompt for Git Commit & Push:** After completing and verifying a plan, always ask the user whether they would like to `git commit` and/or `git push` the changes.

---

## Workspace Directory Structure

```text
melomg/
├── .agents/
│   └── environment.json                      # Repo-scoped cloud environment setup (NuGet restore)
├── .gitignore
├── AGENTS.md
├── Directory.Build.props
├── LICENSE.txt
├── Melomg.sln
├── README.md
├── app/                                      # (gitignored) Release Windows x64 publish output (app/melomg/melomg.exe)
├── bin/                                      # (gitignored) Build & test outputs (dotnet/debug, dotnet/release, dotnet/tests, obj/)
├── docs/
│   ├── AI_AGENT_PLAYBOOK.md
│   ├── ARCHITECTURE.md
│   ├── COMMANDS.md
│   └── ONNX_AND_DETECTION.md
├── scripts/
│   ├── common/
│   │   └── installer-common.inc.iss          # Shared Inno Setup 6 helpers mirrored from Meloberry scripts/common/
│   └── melomg.iss                            # Inno Setup 6 Windows x64 installer script (Meloberry-MELOMG-<ver>-Setup.exe, registry discovery + PATH)
├── src/
│   ├── Directory.Build.props
│   ├── core/
│   │   ├── Melomg.Domain/
│   │   │   ├── Melomg.Domain.csproj
│   │   │   ├── Kernel/
│   │   │   │   ├── IndexedListReorderer.cs
│   │   │   │   ├── KernelErrors.cs
│   │   │   │   ├── MelomgVersion.cs
│   │   │   │   └── Result.cs
│   │   │   ├── Documents/
│   │   │   │   ├── BoundingBox.cs
│   │   │   │   ├── DocumentErrors.cs
│   │   │   │   ├── DocumentFigure.cs
│   │   │   │   ├── DocumentText.cs
│   │   │   │   ├── FigureLabelMask.cs
│   │   │   │   ├── FigureQueryParser.cs
│   │   │   │   ├── FigureSequenceAnalyzer.cs
│   │   │   │   ├── FigureVocabulary.cs
│   │   │   │   ├── PdfDocument.cs
│   │   │   │   └── PolygonRegion.cs
│   │   │   ├── Models/
│   │   │   │   ├── ModelErrors.cs
│   │   │   │   └── OnnxModelProfile.cs
│   │   │   ├── Extraction/
│   │   │   │   └── ExtractionOptions.cs
│   │   │   └── Configuration/
│   │   │       └── MelomgDefaultsProfile.cs
│   │   ├── Melomg.Application/
│   │   │   ├── Melomg.Application.csproj
│   │   │   ├── DependencyInjection.cs
│   │   │   ├── Kernel/
│   │   │   │   └── KernelPorts.cs
│   │   │   ├── Documents/
│   │   │   │   ├── AddressResolver.cs
│   │   │   │   ├── CacheUseCases.cs
│   │   │   │   ├── DocumentDtos.cs
│   │   │   │   ├── DocumentQueryAndDeleteUseCases.cs
│   │   │   │   ├── DocumentsPorts.cs
│   │   │   │   ├── FigureMaskUseCases.cs
│   │   │   │   └── FigureUseCases.cs
│   │   │   ├── Models/
│   │   │   │   ├── ModelAndRuntimeUseCases.cs
│   │   │   │   └── ModelsPorts.cs
│   │   │   ├── PdfAnalysis/
│   │   │   │   └── PdfAnalysisPorts.cs
│   │   │   ├── Extraction/
│   │   │   │   ├── ExtractionPorts.cs
│   │   │   │   └── RenderPagesUseCase.cs
│   │   │   ├── Configuration/
│   │   │   │   ├── ConfigurationPorts.cs
│   │   │   │   └── ConfigurationUseCases.cs
│   │   │   └── Orchestration/
│   │   │       ├── DiagnosticsUseCases.cs
│   │   │       ├── ExtractFiguresUseCase.cs
│   │   │       ├── ExtractTextUseCase.cs
│   │   │       ├── FigureLabelMaskOrchestrationUseCases.cs
│   │   │       ├── GetTargetUseCase.cs
│   │   │       ├── IngestPdfUseCase.cs
│   │   │       └── PdfAnalysisOrchestratorHelper.cs
│   │   └── Melomg.Infrastructure/
│   │       ├── Melomg.Infrastructure.csproj
│   │       ├── DependencyInjection.cs
│   │       ├── Kernel/
│   │       │   ├── InfrastructureOptions.cs
│   │       │   ├── KernelJsonContext.cs
│   │       │   ├── MonotonicTimestampIdGenerator.cs
│   │       │   └── SqliteSettingsDatabase.cs
│   │       ├── Documents/
│   │       │   ├── DocumentCacheStore.cs
│   │       │   ├── DocumentsJsonContext.cs
│   │       │   ├── FileSystemQaOverlayStore.cs
│   │       │   ├── PixelContourExtractor.cs
│   │       │   ├── RgbCanvasPrimitives.cs
│   │       │   ├── SqliteDocumentWorkspaceRepository.cs
│   │       │   ├── SqliteWorkspaceMapper.cs
│   │       │   └── WorkspaceArtifactCleaner.cs
│   │       ├── Models/
│   │       │   ├── ModelsJsonContext.cs
│   │       │   ├── NativeOnnxRuntimeSessionHost.cs
│   │       │   ├── OnnxProtobufCodec.cs
│   │       │   ├── OnnxProtobufEngine.cs
│   │       │   ├── OnnxRuntimeManager.cs
│   │       │   ├── RuntimePackageDownloader.cs
│   │       │   ├── SqliteModelSettingsRepository.cs
│   │       │   └── YoloLayoutDecoder.cs
│   │       ├── PdfAnalysis/
│   │       │   ├── CaptionAnchorMatcher.cs
│   │       │   ├── HybridOnnxPdfIngestionEngine.cs
│   │       │   ├── PageFigureDetector.cs
│   │       │   ├── PdfContentStreamParser.cs
│   │       │   ├── PdfObjectScanner.cs
│   │       │   ├── PdfSceneModels.cs
│   │       │   ├── PdfTableStructureExtractor.cs
│   │       │   ├── PdfTextStructureExtractor.cs
│   │       │   ├── PdfToUnicodeDecoder.cs
│   │       │   ├── PdfVectorSvgExporter.cs
│   │       │   ├── PdfiumPageRenderer.cs
│   │       │   ├── SubPanelDetector.cs
│   │       │   └── VisualBoxRefiner.cs
│   │       ├── Extraction/
│   │       │   ├── Encoders/
│   │       │   │   ├── JpegBaselineEncoder.cs
│   │       │   │   └── PngRgbEncoder.cs
│   │       │   ├── ExtractionJsonContext.cs
│   │       │   ├── ImageObfuscator.cs
│   │       │   ├── OnnxAuxiliaryRunners.cs
│   │       │   ├── OverlayDrawer.cs
│   │       │   └── PngJpegFigureExtractor.cs
│   │       └── Configuration/
│   │           ├── ConfigurationJsonContext.cs
│   │           ├── ControlPanelPageBuilder.cs
│   │           ├── HttpControlPanelHost.cs
│   │           └── SqliteDefaultsRepository.cs
│   └── apps/
│       └── Melomg.Cli/
│           ├── Melomg.Cli.csproj
│           ├── Program.cs
│           ├── Abstractions/
│           │   ├── CliAbstractions.cs
│           │   ├── CliCommandHelpers.cs
│           │   └── MelomgCliJsonContext.cs
│           ├── Commands/
│           │   ├── BatchCliCommand.cs
│           │   ├── BatchJsonReader.cs
│           │   ├── BatchStepExecutor.cs
│           │   ├── BundleCliCommand.cs
│           │   ├── CacheCliCommand.cs
│           │   ├── ConfigCliCommand.cs
│           │   ├── DiagnosticsCliCommands.cs
│           │   ├── DocumentCliCommands.cs
│           │   ├── ExtractAndRenderCliCommands.cs
│           │   ├── FigureCliCommands.cs
│           │   ├── MaskCliCommand.cs
│           │   ├── ModelAndRuntimeCliCommands.cs
│           │   ├── PrimeAndSpecCliCommands.cs
│           │   └── TextCliCommand.cs
│           ├── Hosting/
│           │   └── CliApplicationRunner.cs
│           └── Parsing/
│               └── CommandDispatcher.cs
└── tests/
    ├── Directory.Build.props
    ├── Melomg.ArchitectureTests/
    │   ├── Melomg.ArchitectureTests.csproj
    │   └── CleanCliDependencyRuleTests.cs
    ├── Melomg.CliTests/
    │   ├── Melomg.CliTests.csproj
    │   ├── BugFixCliRegressionTests.cs
    │   ├── DualBootAndCommandsTests.cs
    │   ├── NewCapabilitiesCliTests.cs
    │   ├── Phase36ContractTests.cs
    │   └── TestCliHarness.cs
    └── Melomg.UnitTests/
        ├── Melomg.UnitTests.csproj
        ├── BugFixRegressionTests.cs
        ├── DomainAndOrderingTests.cs
        ├── FigureQueryParserAndDedupTests.cs
        ├── MonotonicIdGeneratorTests.cs
        ├── NewCapabilitiesAndFixesTests.cs
        ├── OnnxAndPdfIngestionTests.cs
        ├── OnnxRuntimeAndYoloTests.cs
        ├── PageFigureDetectorTests.cs
        ├── PdfParserUnitTests.cs
        ├── PdfToUnicodeDecoderTests.cs
        ├── Phase1To6FeatureTests.cs
        ├── RuntimeAndCacheHygieneTests.cs
        ├── TestOnnxModelBuilder.cs
        ├── VisualAndCaptionRefinerTests.cs
        └── WorkspaceAndLintTests.cs
```

---

## File-by-File Architecture & Purpose Summary

### Root Solution & Build Configuration
* **`Melomg.sln`**: Visual Studio solution organizing `src/core/` (`Domain`, `Application`, `Infrastructure`), `src/apps/` (`Cli`), and `tests/` (`UnitTests`, `CliTests`, `ArchitectureTests`).
* **`Directory.Build.props`, `src/Directory.Build.props`, `tests/Directory.Build.props`**: Shared MSBuild properties setting the unified `<VersionPrefix>` (`0.1.0`), invariant globalization, and centralized output paths under `bin/dotnet/{debug,release,tests}` and `bin/obj/`.
* **`scripts/melomg.iss`**: Inno Setup 6 Windows x64 installer script packaging `melomg.exe`, PDFium/ONNX libraries, and docs into `{MeloberryInstallDir}\MELOMG` (fallback `{autopf}\Meloberry\MELOMG`) with Windows registry discovery and optional `PATH` registration.

### `src/core/Melomg.Domain` (`net10.0`, Zero Dependencies)
* **`Kernel/`**: `Result`/`Error`/`ErrorType`, `IndexedListReorderer` (`IIndexedEntity`, `ReorderMode`), `MelomgVersion` (capabilities & version resolver), and `IndexErrors`.
* **`Documents/`**: `PdfDocument`, `DocumentFigure` (`FigureCategory`: `Figure | Diagram | Chart | Table | Formula | Box | Algorithm | Region`), `DocumentTable` (`ExtractedTable` + GFM Markdown renderer), `DocumentSectionPartitioner` (heading/page-wise section router & figure linker), `BoundingBox`/`PdfQuad`/`PixelRect`, `PolygonRegion`, `FigureLabelMask`, `DocumentText` (`DocumentTextBlock`, `ExtractedTextDocument`), `FigureVocabulary`/`FigureNumberNormalizer`, `FigureSequenceAnalyzer`, `FigureQueryParser`, and `DocumentErrors`/`FigureErrors`/`LintErrors`.
* **`Models/`**: `OnnxModelProfile`, `ModelSlotProfile`/`ModelRole`, and `ModelErrors`/`RuntimeErrors`.
* **`Extraction/`**: `ExtractionOptions` (`TableOutputFormat`, `BundleAssetLayout`, `--coords`, `--tight-label-masks`, `--split-panels`, `--preserve-vectors`) and `RenderPageOptions`.
* **`Configuration/`**: `MelomgDefaultsProfile` encapsulated settings entity.

### `src/core/Melomg.Application` (`net10.0`, Domain + DI Abstractions Only)
* **`DependencyInjection.cs`**: Per-domain DI composition (`AddKernel`, `AddDocumentsDomain`, `AddModelsDomain`, `AddExtractionDomain`, `AddConfigurationDomain`, `AddOrchestration`).
* **`Kernel/KernelPorts.cs`**: `IIdGenerator`, `IWorkingDirectoryProvider`, `IWorkspaceFileSystem`, and `RenderedRgbBitmap`.
* **`Documents/`**: `DocumentsPorts` (`IDocumentWorkspaceRepository`, `IQaOverlayStore`, `IDocumentCacheStore`), `AddressResolver`, `DocumentDtos`, `ListDocumentsHandler`, `DeleteTargetHandler`, `AddManualFigureHandler`, `PatchTargetHandler`, `AddFigureMaskHandler`, `RemoveFigureMaskHandler`, `ClearFigureMasksHandler`, `GetCacheStatusHandler`, `ClearCacheHandler`.
* **`Models/`**: `ModelsPorts` (`IModelSettingsRepository`, `IOnnxModelInspector`, `IOnnxRuntimeManager`) and `ModelAndRuntimeUseCases` (`GetModelInfo`, `SetModel`, `SetModelThreshold`, `ResetModel`, `GetRuntimeStatus`, `InstallRuntime`, `UninstallRuntime`).
* **`PdfAnalysis/PdfAnalysisPorts.cs`**: `IPdfPageRenderer`/`IPdfRenderSession`, `IPdfIngestionEngine`, `IFigureLabelDetector`, `IPdfTextExtractor`, `IPdfTableExtractor`, `IPdfVectorExporter`, `ISubPanelDetector`, `PdfIngestionAnalysis`, `SourcePdfIdentity`, `DetectedFigureCandidate`, `DetectedTextLabel`, `DetectedSubPanel`.
* **`Extraction/`**: `ExtractionPorts` (`IFigureImageExtractor`, `IPageSnapshotExporter`, `IFigureContourSegmenter`, `IBitmapTextBoxDetector`, `ImageCoordinatesDocument`, `ImageElementCoordinate`) and `RenderPagesHandler`.
* **`Configuration/`**: `ConfigurationPorts` (`IDefaultSettingsRepository`, `IControlPanelHost`) and `ConfigurationUseCases` (`GetDefaults`, `UpdateDefaults`, `ResetDefaults`, `GetControlPanelState`).
* **`Orchestration/`**: Multi-domain workflows (`IngestPdfHandler`, `ExtractFiguresHandler`, `ExtractTextHandler`, `BundleDocumentHandler`, `GetTargetHandler`, `ListFigureMasksHandler`, `AutoMaskFigureLabelsHandler`, `LintDocumentHandler`, `PdfAnalysisOrchestratorHelper`).

### `src/core/Melomg.Infrastructure` (`net10.0`, Per-Domain Adapters)
* **`DependencyInjection.cs`**: Per-domain DI composition (`AddInfrastructureKernel`, `AddInfrastructureDocumentsDomain`, `AddInfrastructureModelsDomain`, `AddInfrastructurePdfAnalysisDomain`, `AddInfrastructureExtractionDomain`, `AddInfrastructureConfigurationDomain`).
* **`Kernel/`**: `MelomgStorageOptions`, `WorkingDirectoryProvider`, `FileSystemWorkspaceService`, `PathFileHelpers`, `MonotonicTimestampIdGenerator`, `SqliteSettingsDatabase` (shared `melomg_settings.db` connection/bootstrap), `KernelJsonContext`.
* **`Documents/`**: `SqliteDocumentWorkspaceRepository`, `SqliteWorkspaceMapper`, `DocumentCacheStore`, `FileSystemQaOverlayStore`, `WorkspaceArtifactCleaner`, `RgbCanvasPrimitives`, `PixelContourExtractor` (tight bounds, contour tracing, opt-in ink snapping, oriented PCA quad fitting), `DocumentsJsonContext`.
* **`Models/`**: `SqliteModelSettingsRepository`, `OnnxProtobufEngine`, `OnnxProtobufCodec`, `OnnxRuntimeManager`, `NativeOnnxRuntimeSessionHost`, `RuntimePackageDownloader`, `YoloLayoutDecoder` (open multi-category decoding), `RuntimeManifestJsonContext`.
* **`PdfAnalysis/`**: `PdfiumPageRenderer`, `HybridOnnxPdfIngestionEngine`, `PdfObjectScanner`, `PdfContentStreamParser`, `PdfToUnicodeDecoder`, `PdfSceneModels`, `PdfTextStructureExtractor`, `PdfTableStructureExtractor`, `PdfVectorSvgExporter`, `SubPanelDetector`, `PageFigureDetector`, `CaptionAnchorMatcher`, `VisualBoxRefiner`.
* **`Extraction/`**: `PngJpegFigureExtractor`, `Encoders/` (`PngRgbEncoder`, `JpegBaselineEncoder`), `ImageObfuscator`, `OverlayDrawer`, `OnnxAuxiliaryRunners` (`OnnxSegmentationRunner`, `OnnxTextBoxDetector`), `FigureMetadataJsonContext`, `FigureManifestJsonContext`, `ImageCoordinatesJsonContext`.
* **`Configuration/`**: `SqliteDefaultsRepository`, `HttpControlPanelHost`, `ControlPanelPageBuilder`, `ControlPanelJsonContext`, `DefaultsSettingsJsonContext`.

### `src/apps/Melomg.Cli` (`net10.0`, `win-x64` CLI Composition Root)
* **`Hosting/CliApplicationRunner.cs`**: Composition root (`AddCli`, `BuildServiceProvider`, `ExecuteAsync`) — the sole namespace permitted to reference `Melomg.Infrastructure`.
* **`Parsing/CommandDispatcher.cs`**, **`Abstractions/`**, **`Commands/`**: Stateless 20-verb CLI (`prime`, `spec`, `version`, `ingest`, `get`, `ls`, `rm`, `patch`, `add`, `mask`, `extract`, `text`, `bundle`, `render`, `batch`, `check`, `model`, `runtime`, `cache`, `config`) with source-generated `MelomgCliJsonContext`.

### `tests/` (xUnit Test Suites)
* **`Melomg.ArchitectureTests/`**: Enforces horizontal Clean Architecture layers, 6-domain + `Orchestration` 2D vertical isolation (0 exceptions), zero direct filesystem/environment calls in Application, `CliOutsideHosting` Infrastructure isolation, domain entity encapsulation, open `FigureCategory` coverage, zero `System.Console`, and unified assembly versioning.
* **`Melomg.CliTests/`** & **`Melomg.UnitTests/`**: End-to-end CLI contract, domain, SQLite, PDF parsing, ONNX, extraction, table, bundle, and regression tests.

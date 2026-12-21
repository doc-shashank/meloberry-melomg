# AGENTS.md — `melomg` Repository Guide

## Mandatory Agent Directives

1. **Unreleased Repository — Breaking Changes Allowed, Zero Backward Compatibility:** This repository is currently unreleased with no production user base. Breaking changes can happen and should be allowed to happen freely. There must be **no provision for maintaining backward compatibility** at all—do not add legacy migration logic, deprecated env-var aliases, retired model/schema shims, or backward-compatibility fallbacks. Remove obsolete code cleanly and update callers/tests directly.
2. **Keep `AGENTS.md` Synchronized:** Always update `AGENTS.md` whenever the workspace directory structure changes (files or folders added, removed, renamed, or moved).
3. **Always Ask Alignment Questions Before Planning:** Before drafting any implementation plan, ask the user concise alignment and clarifying questions to confirm scope, contracts, and edge cases.
4. **Always Follow Clean Architecture for C#:** Strictly maintain the 4-layer Clean Architecture dependency rules enforced by `Melomg.ArchitectureTests`:
   - **`Melomg.Domain`** has **zero** project or third-party NuGet dependencies, zero `System.Console` usage, and encapsulates entities (`PdfDocument`, `DocumentFigure`, `OnnxModelProfile`) with private constructors and non-public property setters.
   - **`Melomg.Application`** depends **only** on `Melomg.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions` (never Infrastructure, CLI, SQLite, ONNX Runtime, WinRT, or `System.Console`).
   - **`Melomg.Infrastructure`** implements Application port interfaces (`Melomg.Application.Abstractions`) and owns SQLite persistence, PDFiumCore PDF rendering, ONNX Runtime, image encoding, and filesystem I/O.
   - **`Melomg.Cli`** depends on `Melomg.Application` (and `Melomg.Infrastructure` **only** in the composition root `Hosting/CliApplicationRunner.cs`). Command classes in `Melomg.Cli.Commands` must never directly reference `Melomg.Infrastructure`, `Microsoft.Data.Sqlite`, `Microsoft.ML.OnnxRuntime`, or `System.Console` (always write through `IConsole`).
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
│   ├── Melomg.Domain/
│   │   ├── Melomg.Domain.csproj
│   │   ├── Common/
│   │   │   ├── IndexedListReorderer.cs
│   │   │   ├── MelomgVersion.cs
│   │   │   └── Result.cs
│   │   ├── Documents/
│   │   │   ├── BoundingBox.cs
│   │   │   ├── DocumentFigure.cs
│   │   │   ├── DocumentText.cs
│   │   │   ├── FigureLabelMask.cs
│   │   │   ├── FigureSequenceAnalyzer.cs
│   │   │   ├── FigureVocabulary.cs
│   │   │   ├── PdfDocument.cs
│   │   │   └── PolygonRegion.cs
│   │   ├── Errors/
│   │   │   └── DomainErrors.cs
│   │   ├── Extraction/
│   │   │   ├── ExtractionOptions.cs
│   │   │   └── FigureQueryParser.cs
│   │   └── Models/
│   │       ├── MelomgDefaultsProfile.cs
│   │       └── OnnxModelProfile.cs
│   ├── Melomg.Application/
│   │   ├── Melomg.Application.csproj
│   │   ├── DependencyInjection.cs
│   │   ├── Abstractions/
│   │   │   └── Ports.cs
│   │   ├── Addressing/
│   │   │   └── AddressResolver.cs
│   │   └── UseCases/
│   │       ├── Config/
│   │       │   └── ConfigUseCases.cs
│   │       ├── Diagnostics/
│   │       │   ├── CacheUseCases.cs
│   │       │   └── DiagnosticsUseCases.cs
│   │       ├── Documents/
│   │       │   ├── DocumentDtos.cs
│   │       │   ├── DocumentQueryAndDeleteUseCases.cs
│   │       │   └── IngestPdfUseCase.cs
│   │       ├── Extraction/
│   │       │   ├── ExtractFiguresUseCase.cs
│   │       │   ├── ExtractTextUseCase.cs
│   │       │   └── RenderPagesUseCase.cs
│   │       ├── Figures/
│   │       │   ├── FigureMaskUseCases.cs
│   │       │   └── FigureUseCases.cs
│   │       └── Models/
│   │           └── ModelAndRuntimeUseCases.cs
│   ├── Melomg.Infrastructure/
│   │   ├── Melomg.Infrastructure.csproj
│   │   ├── DependencyInjection.cs
│   │   ├── InfrastructureOptions.cs
│   │   ├── Extraction/
│   │   │   ├── Encoders/
│   │   │   │   ├── JpegBaselineEncoder.cs
│   │   │   │   └── PngRgbEncoder.cs
│   │   │   ├── ImageObfuscator.cs
│   │   │   ├── OverlayDrawer.cs
│   │   │   ├── PixelContourExtractor.cs
│   │   │   ├── PngJpegFigureExtractor.cs
│   │   │   └── RgbCanvasPrimitives.cs
│   │   ├── Onnx/
│   │   │   ├── NativeOnnxRuntimeSessionHost.cs
│   │   │   ├── OnnxAuxiliaryRunners.cs
│   │   │   ├── OnnxProtobufCodec.cs
│   │   │   ├── OnnxProtobufEngine.cs
│   │   │   ├── OnnxRuntimeManager.cs
│   │   │   ├── RuntimePackageDownloader.cs
│   │   │   └── YoloLayoutDecoder.cs
│   │   ├── Pdf/
│   │   │   ├── CaptionAnchorMatcher.cs
│   │   │   ├── HybridOnnxPdfIngestionEngine.cs
│   │   │   ├── PageFigureDetector.cs
│   │   │   ├── PdfContentStreamParser.cs
│   │   │   ├── PdfObjectScanner.cs
│   │   │   ├── PdfSceneModels.cs
│   │   │   ├── PdfTextStructureExtractor.cs
│   │   │   ├── PdfToUnicodeDecoder.cs
│   │   │   ├── PdfiumPageRenderer.cs
│   │   │   └── VisualBoxRefiner.cs
│   │   ├── Persistence/
│   │   │   ├── DocumentCacheStore.cs
│   │   │   ├── FileSystemQaOverlayStore.cs
│   │   │   ├── SqliteDocumentWorkspaceRepository.cs
│   │   │   ├── SqliteModelSettingsRepository.cs
│   │   │   ├── SqliteWorkspaceMapper.cs
│   │   │   └── WorkspaceArtifactCleaner.cs
│   │   ├── Serialization/
│   │   │   └── InfrastructureJsonContext.cs
│   │   ├── Services/
│   │   │   └── MonotonicTimestampIdGenerator.cs
│   │   └── Web/
│   │       ├── ControlPanelPageBuilder.cs
│   │       └── HttpControlPanelHost.cs
│   └── Melomg.Cli/
│       ├── Melomg.Cli.csproj
│       ├── Program.cs
│       ├── Abstractions/
│       │   ├── CliAbstractions.cs
│       │   ├── CliCommandHelpers.cs
│       │   └── MelomgCliJsonContext.cs
│       ├── Commands/
│       │   ├── BatchCliCommand.cs
│       │   ├── BatchJsonReader.cs
│       │   ├── BatchStepExecutor.cs
│       │   ├── CacheCliCommand.cs
│       │   ├── ConfigCliCommand.cs
│       │   ├── DiagnosticsCliCommands.cs
│       │   ├── DocumentCliCommands.cs
│       │   ├── ExtractAndRenderCliCommands.cs
│       │   ├── FigureCliCommands.cs
│       │   ├── MaskCliCommand.cs
│       │   ├── ModelAndRuntimeCliCommands.cs
│       │   ├── PrimeAndSpecCliCommands.cs
│       │   └── TextCliCommand.cs
│       ├── Hosting/
│       │   └── CliApplicationRunner.cs
│       └── Parsing/
│           └── CommandDispatcher.cs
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
        ├── RuntimeAndCacheHygieneTests.cs
        ├── VisualAndCaptionRefinerTests.cs
        └── WorkspaceAndLintTests.cs
```

---

## File-by-File Architecture & Purpose Summary

### Root Solution & Build Configuration
* **`Melomg.sln`**: Visual Studio solution organizing the 4 `src/` Clean Architecture projects (`Domain`, `Application`, `Infrastructure`, `Cli`) and 3 `tests/` xUnit suites (`UnitTests`, `CliTests`, `ArchitectureTests`).
* **`Directory.Build.props`, `src/Directory.Build.props`, `tests/Directory.Build.props`**: Shared MSBuild properties setting the unified `<VersionPrefix>` (`0.1.0`), invariant globalization, and centralized output paths under `bin/dotnet/{debug,release,tests}` and `bin/obj/`.
* **`.gitignore`**: Ignores build/publish directories (`bin/`, `obj/`, `/app/`), compiled native/managed binaries, ONNX weights, SQLite runtime files (`*.db*`, `.melomg_id_clock`), and OS/editor files.
* **`scripts/melomg.iss`**: Inno Setup 6 Windows x64 installer script packaging `melomg.exe`, PDFium/ONNX libraries, and docs into `{MeloberryInstallDir}\MELOMG` (fallback `{autopf}\Meloberry\MELOMG`) with Windows registry discovery (`Software\Quartz Technologies\Melomg`) and optional `PATH` registration.
* **`AGENTS.md`**: Agent operating directives, repository layout map, and architectural file summaries.

### Documentation (`README.md`, `docs/`)
* **`README.md`**: High-level product overview, crop-only and image/diagram-only guarantees, entity ID / `#` addressing syntax, global flags, exit codes, and license notice.
* **`docs/COMMANDS.md`**: Complete 16-verb stateless CLI reference and strict validation contracts.
* **`docs/AI_AGENT_PLAYBOOK.md`**: Minimal-token agent usage workflows, anomaly-only QA, manifest generation, and `mby` handoff recipes.
* **`docs/ARCHITECTURE.md`**: 4-layer Clean Architecture diagram, SQLite schema (`DocumentMeta`, `DocumentPages`, `DocumentFigures`, `DocumentFigureMasks`), concurrency rules, and safe cleanup guarantees.
* **`docs/ONNX_AND_DETECTION.md`**: AppData ONNX Runtime provisioning, pinned SHA-256 verification, allowlist-only YOLO decoding, and table/box/formula structural exclusion.

---

### `src/Melomg.Domain` (Core Domain — `net10.0`, Zero Dependencies)
* **`Melomg.Domain.csproj`**: Pure `.NET 10` library with `TreatWarningsAsErrors`.
* **`Common/Result.cs`**: Discriminated `Result` / `Result<TValue>`, `Error`, and `ErrorType` (`Failure`, `Validation`, `NotFound`, `Conflict`) for exception-free error propagation.
* **`Common/IndexedListReorderer.cs`**: Shared 1-based list insertion, removal-with-shift, and `ReorderMode` (`Exchange`/`Shift`) invariant logic via `IIndexedEntity`.
* **`Common/MelomgVersion.cs`**: Resolves unified semantic version metadata and exposes the CLI capability list (`extract.naturalQuery`, `extract.dedupPdf`, `prime.agentsMd`).
* **`Documents/PdfDocument.cs`**: Aggregate root encapsulating workspace mode (`Standard`/`Project`), DB retention, source dedup metadata (`SourceCanonicalPath`, `SourceSha256`, `SourceFileSizeBytes`, `SourceLastWriteTimeUtc`), `PdfPageInfo` records, figures, vocabulary refresh, snapshot refresh, reordering, deletion, and number/sub-panel lookup (`FindFiguresByNumber`).
* **`Documents/DocumentFigure.cs`**: Figure entity restricted strictly to `FigureCategory` (`Figure`, `Diagram`, `Chart`), `DetectionSource`, crop-box unioning (`GetEffectiveCropBox`), caption/number metadata resolution, and per-figure label masks.
* **`Documents/BoundingBox.cs`**: Value objects for top-left PDF-point geometry (`BoundingBox`, `NormalizedBoundingBox`, `PixelRect`), page bounds validation/clamping, and IoU/containment math.
* **`Documents/FigureLabelMask.cs`**: Value object for label redaction masks (`ObfuscationStyle`: `Solid`, `Blur`, `Pixelate`, `Whiteout`) with 6-digit hex RGB validation and parsing.
* **`Documents/FigureVocabulary.cs`**: `DocumentVocabulary` builder and `FigureNumberNormalizer` regex engine for parsing figure captions, rejecting inline prose references and non-figure artifacts (`Table`, `Box`, `Equation`, etc.), stripping visual prefixes, normalizing lookup numbers, and filename sanitization.
* **`Documents/FigureSequenceAnalyzer.cs`**: Post-ingest/lint sequence anomaly detector reporting duplicate numbers, out-of-order numbers, sequence gaps, low-confidence detections, unnumbered figures, and high-signal `SuspectPages`.
* **`Errors/DomainErrors.cs`**: Strongly typed error factories (`IndexErrors`, `DocumentErrors`, `FigureErrors`, `ModelErrors`, `RuntimeErrors`, `LintErrors`).
* **`Extraction/FigureQueryParser.cs`**: Natural figure query and selector parser (`extract.naturalQuery`) that strips natural prefixes (`Figure`, `Fig.`, `Diagram`, `Chart`, `Plate`, `Image`, leading `#`) and coalesces unquoted multi-token prefixes while preserving `all`, `fN`, `pN`, `Fig_*`, and `n:...`.
* **`Extraction/ExtractionOptions.cs`**: Validated `ExtractionOptions` and `RenderPageOptions` records for PNG/JPG format, quality presets (`low`/`medium`/`high`/`max`/1..100), DPI (72–600), padding, naming modes (`number`/`id`), and glob/regex mask pattern matching with ReDoS timeout protection.
* **`Models/OnnxModelProfile.cs`**: Entity representing built-in or custom ONNX layout model metadata and validated confidence/IoU thresholds.

---

### `src/Melomg.Application` (Use Cases & Ports — `net10.0`)
* **`Melomg.Application.csproj` & `DependencyInjection.cs`**: Application library referencing only `Melomg.Domain` and DI abstractions; registers `AddressResolver` and all scoped use-case handlers in `AddApplication()`.
* **`Abstractions/Ports.cs`**: Outward port interfaces and DTO/record contracts (`IIdGenerator`, `IWorkingDirectoryProvider`, `IDocumentWorkspaceRepository`, `IModelSettingsRepository`, `IOnnxModelInspector`, `IPdfPageRenderer`/`IPdfRenderSession`, `IFigureLabelDetector`, `IPageSnapshotExporter`, `IQaOverlayStore`, `IOnnxRuntimeManager`, `IPdfIngestionEngine`, `IFigureImageExtractor`, `SourcePdfIdentity`).
* **`Addressing/AddressResolver.cs`**: Parses and resolves `Doc_*`, `Fig_*`, `#<num>`, `#f<idx>`, `#p<page>`, `#n:<raw>`, and natural-query fragments/selectors (delegating selector parsing to `FigureQueryParser`), plus filesystem-vs-ID routing (`LooksLikeEntityIdAddress`).
* **`UseCases/Documents/DocumentDtos.cs`, `IngestPdfUseCase.cs`, `DocumentQueryAndDeleteUseCases.cs`**: Document/figure view DTOs (`ViewMode`, `DocumentVocabularyDto`, `FigureOutlineDto`, `FigureIdsDto`, `FigureFullDto`, `FigureAnomalyDto`, `DocumentFigureMappingHelper`), `IngestPdfHandler` (standard, project-mode move with rollback, reopen, and `--refresh`), `ListDocumentsHandler`, `GetTargetHandler` (`outline`/`full`/`ids` views and filters), and `DeleteTargetHandler`.
* **`UseCases/Extraction/ExtractFiguresUseCase.cs` & `RenderPagesUseCase.cs`**: `ExtractFiguresHandler` (workspace extraction, one-shot PDF extraction, and `extract.dedupPdf` automatic reuse of matching retained `Doc_*` stores on `--retain-db`) and `RenderPagesHandler` (delegating QA overlay lifecycle tracking to `IQaOverlayStore`).
* **`UseCases/Figures/FigureUseCases.cs` & `FigureMaskUseCases.cs`**: `AddManualFigureHandler`, `PatchTargetHandler` (document title or figure metadata/reordering), and label-mask handlers (`List`, `Add`, `AutoMask`, `Remove`, `Clear`) with shared mutation helpers.
* **`UseCases/Models/ModelAndRuntimeUseCases.cs`**: `ModelResolutionHelper`, `RuntimeModelActivationHelper`, active ONNX model inspection/set/threshold/reset handlers, and AppData ONNX Runtime status/install/uninstall handlers.
* **`UseCases/Diagnostics/DiagnosticsUseCases.cs`**: `LintDocumentHandler` verifying workspace structure, stored PDF SHA-256 integrity, figure/caption/mask page bounds, extracted image headers, and sequence anomalies.

---

### `src/Melomg.Infrastructure` (Adapters & Engines — `net10.0-windows10.0.19041.0`)
* **`Melomg.Infrastructure.csproj`, `DependencyInjection.cs`, `InfrastructureOptions.cs`**: Windows-targeted infrastructure assembly configuring `MelomgStorageOptions` (AppData paths, pinned ONNX Runtime/DirectML/DocLayout-YOLO URLs & SHA-256 digests), `WorkingDirectoryProvider`, shared `PathFileHelpers` (canonical path resolution, containment checks, silent deletion), and `AddInfrastructure()` DI wiring.
* **`Pdf/HybridOnnxPdfIngestionEngine.cs` & `PdfSceneModels.cs`**: Hybrid PDF ingestion orchestrator (`_sceneCache`, `ComputeSourcePdfIdentityAsync`, `AnalyzePdfAsync`, `DetectLabelsInRegionAsync`) and extracted PDF scene geometry models (`ParsedPageScene`, `ParsedTextSpan`, `ParsedVectorShape`, `ParsedImagePlacement`, `ParsedPdfFormXObject`, `ParsedPageResources`, `PageCaptionAnchor`).
* **`Pdf/PdfObjectScanner.cs`, `PdfToUnicodeDecoder.cs`, `PdfContentStreamParser.cs`**: Low-level PDF indirect object and `ObjStm` scanner (Flate/PNG predictors, `/MediaBox`/`/CropBox` normalization, page tree/rotation resolution), ToUnicode CMap and hex/CID string decoder, and content-stream interpreter (`q`/`Q` state stack, text/CTM matrices, inline images, Form XObjects).
* **`Pdf/VisualBoxRefiner.cs`, `CaptionAnchorMatcher.cs`, `PageFigureDetector.cs`**: Rendered visual feature augmentation (`IsUniformShadedProseBox`, running header/footer trimming, caption-barriered label expansion, visual ink edge snapping), two-pass caption anchor extraction/assignment, and multi-signal page figure detector (candidate clustering, IoU NMS fusion, contained sub-figure preservation, and reading-order sorting).
* **`Pdf/PdfiumPageRenderer.cs`**: Cross-platform `PDFiumCore` full-page and region crop renderer operating on in-memory streams (zero file locks).
* **`Extraction/PngJpegFigureExtractor.cs` & `Extraction/Encoders/` (`PngRgbEncoder.cs`, `JpegBaselineEncoder.cs`)**: Implements `IFigureImageExtractor` and `IPageSnapshotExporter`—renders crops/pages, applies saved and auto-detected masks, writes collision-safe filenames, `.meta.json` sidecars, and `manifest.json`, validates PNG/JPEG magic bytes, and delegates encoding to pure-managed `PngRgbEncoder` and `JpegBaselineEncoder`.
* **`Extraction/ImageObfuscator.cs`, `OverlayDrawer.cs`, `RgbCanvasPrimitives.cs`**: RGB pixel-buffer utilities for solid/whiteout/3-pass box-blur/pixelate redaction, QA bounding-box/badge/caption/mask overlays, and shared crop-bounds and line/rectangle drawing primitives.
* **`Onnx/NativeOnnxRuntimeSessionHost.cs` & `Onnx/YoloLayoutDecoder.cs`**: Dynamic Win32 DLL loading (`AddDllDirectory` + `NativeLibrary.SetDllImportResolver`) for AppData-hosted DirectML/CPU ONNX Runtime, thread-safe cached `InferenceSession` management, letterbox NCHW preprocessing, and allowlist-only YOLOv5/v8/v10 decoding (`YoloLayoutDecoder`).
* **`Onnx/OnnxProtobufEngine.cs` & `Onnx/OnnxProtobufCodec.cs`**: Pure-.NET ONNX protobuf parser/validator (`IOnnxModelInspector`), binary protobuf/varint codec and compact built-in ONNX model generator (`OnnxProtobufCodec`), and managed-fallback grid layout inference engine.
* **`Onnx/OnnxRuntimeManager.cs` & `Onnx/RuntimePackageDownloader.cs`**: Downloads, SHA-256-verifies, PE-validates (`RuntimePackageDownloader`), stages with rollback, and uninstalls AppData ONNX Runtime DLLs and DocLayout-YOLO weights with deferred locked-file cleanup.
* **`Persistence/FileSystemQaOverlayStore.cs`, `SqliteModelSettingsRepository.cs`, `SqliteDocumentWorkspaceRepository.cs`, `SqliteWorkspaceMapper.cs`, `WorkspaceArtifactCleaner.cs`**: Tracked QA overlay lifecycle store (`FileSystemQaOverlayStore`), SQLite persistence for AppData settings/registry (`melomg_settings.db`) and per-document workspace databases (`Doc_*.db`), schema/row mapping (`SqliteWorkspaceMapper`), workspace discovery, dedup lookup (`FindDocumentBySourcePdfAsync`), and safe artifact cleanup (`WorkspaceArtifactCleaner`).
* **`Serialization/InfrastructureJsonContext.cs`**: Trim-safe `System.Text.Json` source-generation contexts for model settings, sidecar metadata, figure manifests, and runtime manifests.
* **`Services/MonotonicTimestampIdGenerator.cs`**: Cross-process monotonic `Doc_*` / `Fig_*` ID generator coordinated via a named Windows `Mutex` and `.melomg_id_clock` file.

---

### `src/Melomg.Cli` (Stateless CLI Composition Root — `net10.0-windows10.0.19041.0`)
* **`Melomg.Cli.csproj` & `Program.cs`**: Executable project (`AssemblyName=melomg`, trimmed single-file Release publish renamed to `app/meloberry-melomg-<Version>.exe`) wiring Ctrl+C cancellation into `CliApplicationRunner.ExecuteAsync`.
* **`Hosting/CliApplicationRunner.cs`**: Composition root (`CliServiceRegistration.AddCli`, `BuildServiceProvider`, `ExecuteAsync`) resolving `--app-data` / `MELOMG_APP_DATA` and wiring Application, Infrastructure, and all 16 CLI commands.
* **`Parsing/CommandDispatcher.cs`**: Option allowlists (`ValueOptions`, `BooleanFlagOptions`), argument parsing (`-o`/`-v`/`-h`/`--`/`--json`/`--silent`), per-command `AllowedOptions` enforcement, help rendering, and scoped handler dispatch.
* **`Abstractions/CliAbstractions.cs`, `CliCommandHelpers.cs`, `MelomgCliJsonContext.cs`**: `IConsole` (`SystemConsole`), `CliCommand`/`CommandDescriptor`/`ICommandHandler`, exit codes (`0`–`4`), shared parsing/output/patch-property helpers, and trim-safe source-generated JSON envelope serialization (`MelomgCliJsonContext`).
* **`Commands/PrimeAndSpecCliCommands.cs`**: `prime` (grammar card + `--format agents-md`), `spec`, and `version` (with `capabilities` array) discovery commands.
* **`Commands/DocumentCliCommands.cs`**: `ingest`, `get`, `ls`, and `rm` workspace management commands.
* **`Commands/FigureCliCommands.cs` & `Commands/MaskCliCommand.cs`**: `patch`, `add`, and `mask` figure editing and redaction commands.
* **`Commands/ExtractAndRenderCliCommands.cs`**: `extract` and `render` figure cropping and QA page-rendering commands.
* **`Commands/DiagnosticsCliCommands.cs`**: `check` workspace integrity and lint verification command.
* **`Commands/ModelAndRuntimeCliCommands.cs`**: `model` and `runtime <status|install|uninstall>` ONNX model and AppData runtime management commands.
* **`Commands/BatchCliCommand.cs`, `BatchJsonReader.cs`, `BatchStepExecutor.cs`**: `batch <file|->` strict-typed sequential JSON operation runner with typed JSON readers (`BatchJsonReader`) and unified op-descriptor dispatch (`BatchStepExecutor`) supporting `$0.id` and `$prev.id` interpolation.

---

### `tests/` (xUnit Test Suites — `net10.0-windows10.0.19041.0`)
* **`Melomg.ArchitectureTests/` (`Melomg.ArchitectureTests.csproj`, `CleanCliDependencyRuleTests.cs`)**: Reflection- and IL-based architecture tests enforcing Clean Architecture dependency rules, domain entity encapsulation, strict visual `FigureCategory` allowlist, zero `System.Console` calls, and unified assembly versioning.
* **`Melomg.CliTests/` (`Melomg.CliTests.csproj`, `TestCliHarness.cs`, `DualBootAndCommandsTests.cs`, `BugFixCliRegressionTests.cs`, `Phase36ContractTests.cs`)**: Shared `TestConsole` and PDF/workspace harness (`TestCliHarness`) plus end-to-end CLI command, JSON envelope, addressing, batch execution, error exit-code, bug regression, and Phase 3.6 contract (`version --json` capabilities, `prime --format agents-md`, natural query extraction, and `extract.dedupPdf` store reuse) tests.
* **`Melomg.UnitTests/` (`Melomg.UnitTests.csproj`, `DomainAndOrderingTests.cs`, `FigureQueryParserAndDedupTests.cs`, `WorkspaceAndLintTests.cs`, `OnnxAndPdfIngestionTests.cs`, `OnnxRuntimeAndYoloTests.cs`, `MonotonicIdGeneratorTests.cs`, `BugFixRegressionTests.cs`, `PdfToUnicodeDecoderTests.cs`, `PdfParserUnitTests.cs`, `VisualAndCaptionRefinerTests.cs`, `PageFigureDetectorTests.cs`)**: Unit and integration tests covering domain invariants, natural query parsing, caption/vocabulary normalization, SQLite persistence and linting, ToUnicode CMap decoding, raw PDF object/content-stream parsing, visual box refinement and caption matching, multi-signal page figure detection, ONNX protobuf/YOLO decoding, runtime install/uninstall, monotonic ID generation, and bug regressions.

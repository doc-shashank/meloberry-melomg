# ONNX Runtime & Open Multi-Category Detection Pipeline

Specification for AppData ONNX Runtime provisioning, open multi-category layout decoding (no allowlist), PDF vocabulary extraction, table reconstruction, vector/chemical scheme preservation, and sub-panel splitting.

## 1. Runtime Management (`runtime`)

Native runtime libraries (`onnxruntime.dll`, `onnxruntime_providers_shared.dll`, `DirectML.dll`) and `doclayout_yolo_docstructbench_imgsz1024.onnx` live in `--app-data` (`<appData>/runtime/onnxruntime/win-x64/1.20.1/` and `<appData>/models/`).

- **Auto-Install**: Installs `directml` when missing unless `--offline` or `MELOMG_OFFLINE=1` is set (degrading cleanly to `managed-fallback`). Under `--json`, download progress lines are suppressed so `stderr` stays clean.
- **Pinned Integrity & Rollback**: Enforces pinned SHA-256 digests (`RequirePinnedSha256 = true` by default) against immutable NuGet packages and the pinned Hugging Face commit for `doclayout_yolo_docstructbench_imgsz1024.onnx`, validates `MZ` PE headers and ONNX protobuf structure, and rolls back on load failure.
- **Dynamic Input Size & Metadata Priority**: `OnnxProtobufEngine` infers input dimensions from `imgsz<N>` filenames (e.g., `1024x1024`) when an ONNX graph uses symbolic/dynamic dims, preserves `EmbeddedClasses` separately from fallback defaults, and prioritizes `melomg_classes` over `names` (supporting quoted JSON keys and sparse class indices).
- **Thread-Safe Native Session Lifecycle**: Auxiliary DLL handles are tracked in a lock-free `ConcurrentBag<nint>` (eliminating loader-lock AB-BA deadlocks), `SessionOptions` handles are deterministically disposed, and native handle teardown is exception-safe.

## 2. Open Multi-Category Detection & Extraction Pipeline

```mermaid
flowchart LR
    PDF["PDF Page"] --> Scan["Two-Pass Vocab & Caption Scan (Figures, Tables, Formulas, Boxes, Algorithms)"]
    PDF --> Render["PdfiumPageRenderer"]
    Render --> ORT["ONNX Runtime / Managed Fallback"]
    ORT --> Map["Open Category Mapper: figure | diagram | chart | table | formula | box | algorithm | region"]
    Scan --> Map
    Map --> Out["Image Crops + Table Markdown + .coords.json + Sub-Panels + Raw Vector SVGs"]
```

- **Open Category Mapping**: `DocStructBenchClasses` indices are preserved intact during YOLO decoding and mapped across `figure`, `diagram`, `chart`, `table`, `formula`, `box`, `algorithm`, and `region` (fallback for any custom model class), plus `figure_caption`, `table_caption`, and `formula_caption`.
- **Tables, Callout Boxes & Compact Vector Schemes**:
  - `ClusterVectorRegionsGrid` classifies gridded tables and borderless `booktabs` rule-tables as `Table`, bordered/shaded callout boxes as `Box`, and preserves compact multi-segment vector/chemical schemes.
  - `PdfTableStructureExtractor` reconstructs ruled and borderless tables into structured GFM pipe tables (`--table-format markdown|both` and inline in `melomg text` / `melomg bundle`).
  - `PdfVectorSvgExporter` exports raw vector paths and text spans as standalone `<stem>.svg` files via `--preserve-vectors`.
  - `SubPanelDetector` detects lettered sub-panels (`(a)`, `(b)`, `(c)`) or whitespace gutters and emits individual sub-panel crops via `--split-panels`.
- **Precision Label Obfuscation & Universal Coordinates**:
  - `--coords` writes lightweight tool-agnostic `<stem>.coords.json` files (`bboxPts`, `bboxPx`, `bboxNorm`, `polygonPx`, `polygonNorm`).
  - `--tight-label-masks` (opt-in, off by default) snaps label masks directly to contrasting glyph ink pixels; `--mask-padding <0..20>` controls mask margin (default `1`).
  - `OnnxTextBoxDetector` fits PCA-oriented quads around rotated bitmap text components.

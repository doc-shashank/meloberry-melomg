# `melomg` Command Reference

All commands are strictly verb-first, stateless, and non-interactive. Pass `-` for `<file|->` to read JSON from `stdin`.

| Command | Syntax | Description |
| :--- | :--- | :--- |
| `prime` | `melomg prime [--format grammar\|agents-md]` *(or `melomg` / `melomg --help`)* | Print compact AI-agent grammar card or embeddable `AGENTS.md` reference |
| `spec` | `melomg spec [topic...]` | Micro-specs for `extract`, `bundle`, `patch`, `mask`, `batch`, `vocab`, `onnx`, `errors` |
| `ingest` | `melomg ingest <pdf\|dir\|docId> [-o dir] [--project] [--refresh] [--confidence n] [--model p] [--title t] [--offline] [--retain-db] [--quiet] [--verbose]` | Ingest PDF (defaults DB to `.meloberry/melomg/` unless `-o`/`--project`); returns `vocab`, `anomalies`, `suspectPages`, and `outline` |
| `get` | `melomg get <addr> [--view outline\|full\|ids] [--page n] [--category figure\|diagram\|chart\|table\|formula\|box\|algorithm\|region] [--min-conf n]` | Inspect document or extracted item (`outline` default) |
| `ls` | `melomg ls [dir]` | List discovered workspaces (scans CWD and `.meloberry/melomg/`) |
| `extract` | `melomg extract <addr\|pdf> [nums\|all...] [-o dir] [--format png\|jpg] [--dpi 72..600] [--quality q] [--padding n] [--include-caption] [--mask-all] [--mask-match pat] [--mask-style s] [--mask-color hex] [--mask-padding 0..20] [--tight-label-masks] [--no-masks] [--detect-labels] [--coords] [--table-format image\|markdown\|both] [--split-panels] [--preserve-vectors] [--tight-bounds] [--contour] [--meta] [--manifest] [--keep-overlay] [--retain-db] [--offline] [--quiet] [--verbose]` | Extract figure/diagram/chart/table/formula/box/algorithm regions (PNG/JPG crops, GFM table `.md`, standalone `.coords.json`, opt-in `--tight-label-masks`, `--split-panels`, `--preserve-vectors` `.svg`, `--tight-bounds`, `--contour`) |
| `text` | `melomg text <pdf\|docId\|docId#pN> [--pages range\|all] [--heading query] [--level 1..4] [--no-tables] [--format markdown\|json] [--include-captions] [--include-headers] [--no-dehyphenate] [--refresh] [-o file]` | Extract structured headings (H1–H4), paragraphs, list items, and reconstructed Markdown tables in reading order |
| `bundle` | `melomg bundle <pdf\|docId\|docId#pN> [-o dir] [--split heading\|page\|none] [--split-level 1..4] [--folder-threshold 1..4] [--heading query] [--pages range\|all] [--no-images] [--asset-layout assigned\|bulk] [--table-format image\|markdown\|both] [--coords] [--tight-label-masks] [--split-panels] [--preserve-vectors] [--meta] [--retain-db] [--offline]` | Combined heading/page-wise text + image + table bundle with singular higher-level files, flat lower-level folders carrying parent breadcrumbs, and configurable `assigned` vs. `bulk` asset routing |
| `patch` | `melomg patch <addr> [file\|-] [--set k=v]... [--move idx:shift\|exchange]` | Update doc `title` or item `bbox`, `caption`, `label`, `num`, `category`, or order |
| `add` | `melomg add <docId> <p> <x> <y> <w> <h> [--category figure\|diagram\|chart\|table\|formula\|box\|algorithm\|region] [--num n] [--caption t] [--label t] [--index i]`<br>`melomg add <docId> <file\|->` | Manually register any category bounding box |
| `mask` | `melomg mask <figAddr> <ls\|add\|auto\|rm\|clear> [args...] [--polygon "x1,y1;..."]` | Manage rectangular or arbitrary polygon label redaction masks on a figure |
| `render` | `melomg render <docId> <page\|all> [-o dir] [--format png\|jpg] [--dpi n] [--quality q] [--overlay]` | Render full PDF pages for QA inspection |
| `rm` | `melomg rm <addr>` | Delete document workspace artifacts (never user PDFs/unrelated files) or a single figure immediately |
| `check` | `melomg check <addr> [--quiet] [--verbose]` | Verify PDF SHA-256, figure/caption/mask page bounds, extracted image headers, and sequence/duplicate anomalies (`--quiet` omits warnings; `--verbose` reports checked figure count & PDF verification) |
| `batch` | `melomg batch <file\|-> [-o dir]` | Execute strict-typed JSON op array sequentially (`ingest`, `get`, `extract`, `patch`, `add`, `mask` incl. `add`, `render`, `check`, `rm`) with `$0.id` / `$prev.id` interpolation |
| `model` | `melomg model <info\|set\|threshold\|reset> [args...] [--role layout\|segmentation\|text-det]` | Inspect, set, tune thresholds, or reset layout or Tier-2 auxiliary ONNX model slots |
| `runtime` | `melomg runtime <status\|install\|uninstall> [--provider directml\|cpu] [--skip-model] [--keep-model] [--force]` | Manage AppData ONNX Runtime DLLs and DocLayout-YOLO weights (verified via pinned SHA-256 digests) |
| `config` | `melomg config <ui\|get\|set\|reset> [key=value...] [--no-wait] [--open] [--port n]` | Launch the localhost Control Panel webpage (`config ui`) or manage persisted default settings |
| `version` | `melomg version` *(or `-v` / `--version`)* | Print CLI version, .NET runtime, and supported contract capabilities |

## Strict Validation Notes

- **Path vs. Entity ID Routing**: Files or directories on disk (including filenames starting with `Doc_` or `Fig_`, e.g., `Doc_sample.pdf`) are always treated as filesystem paths rather than entity IDs.
- **Literal Number Escaping (`#n:<raw>` / `n:<raw>`)**: Always matches literal figure numbers and never falls back to 1-based figure indices.
- **Target & Filter Hygiene**: `extract <docId>#<num>` rejects extra trailing selectors; `get <singleFigure>` rejects list filters (`--page`, `--category`, `--min-conf`); `patch` on a figure requires at least one field; `add` rejects specifying both `--index` and a 7th positional index; per-command option allowlists reject flags belonging to other commands with `Cli.InvalidOption`.
- **Single Workspace per Project Directory**: `ingest --project -o <dir>` returns exit `4` (`Project.AlreadyExists`) if `<dir>` already contains a `Doc_*.db` workspace.
- **JSON Help & Error Envelopes**: `<cmd> --help --json` emits a valid JSON envelope on `stdout`. Failed `check --json` exits `2`, writes `0` bytes to `stdout`, and emits `Lint.Failed` with the full `LintReportResponse` inside `error.details` on `stderr` (with lowercase `"warning"`/`"error"` severities).

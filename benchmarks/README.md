# PdfLexer Benchmarking Guide

PdfLexer's benchmarking suite covers three layers:

1. **Internal & .NET Competitor Micro/Macro Suite (`util/PdfLexer.Benchmarks`)** via BenchmarkDotNet (`net8.0` / `net10.0`).
2. **Automated Regression Tracking (`benchmarks/compare_bdn.py`, `scripts/bench-compare.*`, GitHub Actions)** with statistical significance testing and allocation regression gates.
3. **Cross-Ecosystem Polyglot Harness (`benchmarks/`)** comparing PdfLexer against MuPDF/PyMuPDF, qpdf/pikepdf, Poppler, pdfcpu, PDFium, Apache PDFBox 3.x, pdfjs-dist, PdfPig, PdfSharp, and iTextSharp.

---

## 1. Internal BenchmarkDotNet Suite

### Categories
- `Internal`: Regression suite covering `Core` (lexing, strings, dictionaries, content streams, lazy/eager/mapped open, stream filters — Flate/PNG predictor/LZW/CCITT/Ascii85/AsciiHex/RunLength), `Writing` (multi-page PDF creation and tagged `StructuralBuilder` + `OutlineBuilder` generation), `Document` (in-memory/streaming/dedup merge including 15× shared-template deduplication, split, encrypted RC4/AES reading, save/rewrite), `Text` (`TextScanner`, `SimpleWordScanner`, `StructuredText`), `Content` (`ContentModelParser` parse & mutable round-trip, `SinglePassRedactor`, `ImageScanner`), and `Validation` (`PdfValidator`).
- `Compare`: Head-to-head .NET comparisons vs `PdfPig`, `PdfSharp` (declared AGPLv3 via `PdfSharpLicense.SetAgplLicense()` for `6.5.0`), `iTextSharp.LGPLv2.Core`, and `PDFiumCore` (including `ArabicCIDTrueType.pdf` CID/CMap and `freeculture.pdf` large-document text extraction).
- `Experiments`: Historical micro-experiments excluded from default CI tracking.

### Commands
```bash
# Quick smoke validation across Internal suite (1 warmup / 1 iteration, InProcess)
dotnet run --project util/PdfLexer.Benchmarks/PdfLexer.Benchmarks.csproj -c Release -f net10.0 -- \
  --profile smoke --anyCategories Internal

# CI profile (3 warmups / 10 iterations + Memory & Exception diagnosers + Full JSON)
dotnet run --project util/PdfLexer.Benchmarks/PdfLexer.Benchmarks.csproj -c Release -f net10.0 -- \
  --profile ci --anyCategories Internal

# Full profile with standard BDN filter
dotnet run --project util/PdfLexer.Benchmarks/PdfLexer.Benchmarks.csproj -c Release -f net10.0 -- \
  --profile full --filter "*TextCompare*"

# Override corpus directory (falls back to tracked test/pdfs/pdfjs/ per file)
PDFLEXER_BENCH_CORPUS=/path/to/pdfs dotnet run --project util/PdfLexer.Benchmarks/PdfLexer.Benchmarks.csproj -c Release -f net10.0 -- \
  --profile ci --anyCategories Internal
```

---

## 2. Local A/B Git Worktree Comparison

Compare any base git ref (`main`, commit SHA, tag) against your current working tree using an isolated temporary `git worktree` (automatically cleaned up on exit):

```powershell
# Windows (PowerShell)
./scripts/bench-compare.ps1 -BaseRef main -Profile ci -Filter "*MergeBenchmark*"
```

```bash
# Linux / macOS
./scripts/bench-compare.sh --base-ref main --profile ci --filter "*MergeBenchmark*"
```

You can also diff any two BenchmarkDotNet `*-report-full.json` directories directly:

```bash
python3 benchmarks/compare_bdn.py \
  --base path/to/base/results \
  --head path/to/head/results \
  --out diff.md \
  --fail-on-regression
```

`compare_bdn.py` runs **Mann-Whitney U** (`n >= 4`) or **Welch's t-test** (`n >= 2`) on per-iteration workload timings and flags managed allocation regressions exceeding `2.0%`.

---

## 3. GitHub Actions CI Tracking

- **`.github/workflows/dotnet.yml`**: Builds `PdfLexer.Benchmarks` and runs `--profile smoke --anyCategories Internal` on every push/PR to prevent benchmark bit-rot.
- **`.github/workflows/benchmarks.yml`**:
  - **PR Diff**: Triggered when a PR has the `run-benchmarks` label (or via `workflow_dispatch` with `mode=compare`). Runs `./scripts/bench-compare.sh` on the same VM and posts/updates a Markdown latency + allocation table on the PR.
  - **History Tracking**: Triggered on pushes to `main` and version tags `v*.*.*`. Automatically bootstraps an orphan `gh-pages` branch on first run if one does not exist, then exports both latency and managed allocation metrics to `gh-pages` (`dev/bench/latency` and `dev/bench/alloc`) using `benchmark-action/github-action-benchmark`. Requires repository `Pages` enabled from `gh-pages` (GitHub Actions `contents: write` permission).
  - **Self-hosted runner support**: Set repository variable `BENCHMARK_RUNNER` (defaults to `ubuntu-latest`).

---

## 3a. Formal Longitudinal Performance History (`benchmarks/history/`)

To keep tracked, human-readable release baselines in git across all three benchmark layers (`bdn-internal`, `bdn-compare`, and `polyglot`), use `benchmarks/record_results.py`:

```bash
# Record Internal BDN baseline -> benchmarks/history/bdn-internal.jsonl + INTERNAL_PERF.md + snapshots/bdn-internal/<label>.json.gz
python3 benchmarks/record_results.py record \
  --kind bdn-internal \
  --from test/results/bdn-internal-baseline/results \
  --label v0.1.33-win \
  --notes "Release candidate Windows .NET 10 Internal CI profile"

# Record .NET Cross-Library Compare baseline -> DOTNET_COMPARE.md + snapshots/bdn-compare/<label>.json.gz
python3 benchmarks/record_results.py record \
  --kind bdn-compare \
  --from test/results/bdn-compare-baseline/results \
  --label v0.1.33-win \
  --notes "Release candidate .NET Compare (PdfLexer vs PdfPig, PdfSharp, PDFiumCore)"

# Record Cross-Ecosystem Polyglot baseline -> POLYGLOT_COMPARE.md + snapshots/polyglot/<label>.json.gz
python3 benchmarks/record_results.py record \
  --kind polyglot \
  --from benchmarks/results/latest.json \
  --label v0.1.33-linux \
  --notes "Docker full cross-ecosystem matrix"
```

Compare new runs against `latest` or any recorded label (hardware/OS differences are flagged automatically in the diff header):

```bash
# Compare BDN results against latest recorded snapshot
python3 benchmarks/compare_bdn.py --kind bdn-internal --base latest --head ./bench-artifacts/results --out bench-diff.md

# Compare Polyglot results against latest recorded snapshot
python3 benchmarks/record_results.py compare-polyglot --base latest --head benchmarks/results/latest.json --out polyglot-diff.md
```

---

## 4. Cross-Ecosystem Polyglot Harness

### Uniform Runner Contract

Every runner under `benchmarks/runners/` (including `.NET`, `NativeAOT`, `Python`, `Go`, `C++`, `Node`, and `Java PDFBox 3.x`) accepts:
```
--task text|words|merge|split|images|rewrite
--manifest <path/to/corpus.json>
--suite <suite_name>
--warmup <N>
--iters <N>
--mode mem|disk
[--library <name>]
[--corpus-dir <override_dir>]
[--list-libraries]
```

Workloads & key runners:
- **Tasks**: `text` (raw glyph stream vs reading-order layout, labeled per row), `words` (word/spatial extraction including `pdflexer-structured`), `merge` (including `merge-dedup` 15× `canvas.pdf` showing output size ratios), `split`, `images` (`pdflexer` + `ImageSharpExts`, `pdfium`, `pymupdf`, `pdfimages`, `pdfcpu`), and `rewrite` (`pdflexer`, `pdflexer-lazy`, `pdfsharp`, `itextsharp`, `pymupdf`, `pikepdf`/`qpdf`, `pypdf`, `pdfcpu`, `pdfbox`, `mutool`).
- **Docker base & engine versions**: `benchmarks/Dockerfile` uses `mcr.microsoft.com/dotnet/sdk:10.0-resolute` (Ubuntu 26.04 LTS) with `openjdk-21-jdk-headless` + `maven` for PDFBox 3.x. Note that `pymupdf` and `pikepdf` Python wheels bundle current upstream `MuPDF` and `libqpdf` engines directly inside Python packages (independent of apt `mupdf-tools`/`libqpdf-dev`), and exact versions are probed dynamically via `--list-libraries` and CLI version flags.

Each run writes a single JSON object (schema v1) to stdout:
```json
{
  "schema_version": 1,
  "library": "pdflexer",
  "version": "1.0.0.0",
  "runtime": ".NET 10.0.x",
  "ecosystem": "dotnet",
  "task": "text",
  "suite": "text-standard",
  "mode": "mem",
  "input_bytes": 1984319,
  "input_files": 4,
  "iterations_us": [12340.5, 12110.2],
  "summary": {
    "median_us": 12225.35,
    "mean_us": 12225.35,
    "p95_us": 12340.5,
    "stddev_us": 162.8,
    "min_us": 12110.2,
    "max_us": 12340.5,
    "mb_per_sec": 154.78,
    "pages_per_sec": 3353.69
  },
  "peak_rss_bytes": 54525952,
  "verification": {
    "pages": 41,
    "chars": 123456,
    "words": 21000,
    "images": 0,
    "output_bytes": 0,
    "checksum": "sha256..."
  }
}
```

### Local Execution

```bash
# Auto-discovers installed ecosystems (skips missing ones cleanly)
python3 benchmarks/run.py \
  --suites text-standard,text-large,merge-batch,merge-dedup,split-standard,images,rewrite \
  --tasks text,words,merge,split,images,rewrite \
  --modes mem,disk \
  --warmup 1 \
  --iters 5
```

### Full Matrix via Docker (Steady-State + Cold CLI `hyperfine`)

```bash
# Build all ecosystems (.NET 10 + NativeAOT, PyMuPDF, pikepdf, pypdf, pypdfium2, Go pdfcpu, C++ Poppler & qpdf, Java PDFBox 3.x, Node pdfjs-dist, hyperfine)
docker build -f benchmarks/Dockerfile -t pdflexer-bench .

# Run full cross-language steady-state + cold CLI matrix
docker run --rm -v "$(pwd)/benchmarks/results:/work/benchmarks/results" pdflexer-bench \
  --suites text-standard,text-large,merge-batch,merge-dedup,split-standard,images,rewrite \
  --tasks text,words,merge,split,images,rewrite \
  --modes mem,disk,cli \
  --warmup 2 \
  --iters 5
```

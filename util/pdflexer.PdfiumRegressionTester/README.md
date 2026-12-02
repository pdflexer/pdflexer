# PdfLexer PdfiumRegressionTester

Candidate-release regression testing suite for **PdfLexer** using **PDFiumCore** as an external visual and text oracle.

## Suites

- `quicksave` — incremental/existing document save roundtrip (`QuickSave`)
- `rebuild` — page content scanner + zlib stream rewrite (`Rebuild`)
- `dedup` — resource deduplication & unused resource removal (`Dedup`)
- `model-rebuild` — `ContentModelParser<decimal>` + `ContentModelWriter<decimal>` roundtrip (`ModelRebuild`, default `--max-pages 10`)
- `merge` — streaming multi-PDF merge + per-PDF split roundtrip (`MergeSuiteRunner`)
- `text` — glyph/unicode/origin comparison between PdfLexer `TextScanner` and PDFium (`TextTests` + `baselines/text-exceptions.json`)
- `semantic` (alias `semantic-text`) — structured reading-order/word/line/paragraph JSON snapshot + review heuristics (`SemanticTextTests`)
- `all` — runs all 7 suites and emits both per-suite reports and a rolled-up top-level report

## Quickstart Commands

### 1. Single-PDF Triage & Debugging

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  --type rebuild --data util/pdflexer.PdfiumRegressionTester `
  --pdf test/pdfs/pdfjs/clippath.pdf --output test/results/manual --ppp 2 --strict
```

Or via the helper wrapper:

```powershell
./util/pdflexer.PdfiumRegressionTester/run-single.ps1 -Pdf test/pdfs/pdfjs/issue6387.pdf -Type text
```

### 2. Full Parallel Candidate-Release Validation

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  --type all --data util/pdflexer.PdfiumRegressionTester `
  --pdfs test/pdfs/pdfjs --include-need-repair `
  --output test/results/release-candidate --workers 6 --ppp 2 --timeout-sec 60 --strict
```

Cross-platform wrappers:

- Windows / PowerShell: `./util/pdflexer.PdfiumRegressionTester/run-parallel.ps1 -Type all -Workers 6 -Ppp 2`
- Linux / macOS: `./util/pdflexer.PdfiumRegressionTester/run.sh all`

### 3. Fast CI Smoke Verification

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  --type all --data util/pdflexer.PdfiumRegressionTester `
  --pdfs test/pdfs/pdfjs --pdf-list util/pdflexer.PdfiumRegressionTester/baselines/ci-smoke-pdfs.txt `
  --output test/results/ci-smoke --workers 2 --ppp 2 --strict
```

### 4. Candidate-vs-Previous-Release Diff (`compare-runs`)

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  compare-runs --data util/pdflexer.PdfiumRegressionTester `
  --baseline-run latest --candidate-run test/results/release-candidate `
  --out test/results/release-delta.md
```

(`--baseline-run` and `--candidate-run` accept a run output folder, a `summary.json(.gz)` file, a recorded label from `baselines/run-history.jsonl`, or `latest`.)

### 5. Record Release / Milestone Runs (`record-run`)

Append a validated run to the tracked longitudinal ledger (`baselines/run-history.jsonl`), regenerate `baselines/RELEASE_HISTORY.md`, and save a compact portable snapshot under `baselines/snapshots/<label>.summary.json.gz`:

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  record-run --from test/results/release-candidate --data util/pdflexer.PdfiumRegressionTester `
  --label v0.1.33-rc1 --notes "Full 667-PDF release candidate sweep at ppp=2"
```

### 6. Traceable Baseline Updates (`update-baseline`)

Preview changes safely with `--dry-run` (refuses to absorb regressions unless `--allow-regressions` is explicitly supplied):

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  update-baseline --suite rebuild --from test/results/release-candidate `
  --data util/pdflexer.PdfiumRegressionTester --only-improvements `
  --category bug-fixed --reason "CMap initialization resolved missing glyph diffs" --dry-run
```

### 7. Download Optional Corpus `.link` PDFs (`download`)

```powershell
dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- `
  download --pdfs test/pdfs/pdfjs --timeout-sec 60 --max-concurrency 4
```

## Interpreting Run Outputs (`summary.md`, `summary.json`, `report.html`)

Every run generates three triage artifacts in `--output`:

1. **`summary.md`** — Start here. Summarizes run metadata (git commit, PdfLexer & PDFiumCore versions, `ppp`, compare mode, workers), outcome & status counts, grouped regressions/crashes/timeouts/improvements, and slowest PDFs.
2. **`report.html`** — Self-contained interactive artifact index (works offline via `file://`). Filter by `Interesting`, `Regressions`, `Crashes / Timeouts`, `Improvements`, `Differences`, `Errors`, `New Tests`, or `Skipped`, and click diff thumbnails to compare Baseline / Candidate / Diff Mask / Overlay side-by-side along with content dumps (`_b*.txt`, `_c*.txt`, `_b*_raw.txt`), text diffs (`_cc_*.txt`, `_bc_*.txt`, `_rects.pdf`), and semantic diffs (`_semantic.diff.txt`, `_semantic_review.txt`, `_semantic_overlay.pdf`).
3. **`summary.json`** — Machine-readable `RunSummary` consumed by `compare-runs` and `update-baseline`.

## Text Exceptions Governance (`baselines/text-exceptions.json`)

Known skips and character-level ignores for the `text` suite live in `baselines/text-exceptions.json` and are validated at load time against duplicate PDFs, duplicate JSON keys, missing reasons, or invalid categories:

- `accepted-difference`: intentional/harmless differences (e.g., non-breaking spaces, ligature splitting)
- `temp-suppression`: temporary suppression awaiting a PdfLexer fix or targeted unit test
- `pdfium-limitation`: PDFium spacing/omission quirks where Adobe Reader / PdfLexer behavior is preferred
- `malformed-pdf`: structurally broken input PDFs

## Exit Codes & `--strict`

- **Default mode**: exits non-zero on `Regression`, `WorkerCrash`, `Timeout`, or unhandled runner/CLI errors.
- **`--strict` mode**: also exits non-zero on `MatchErrorIncrease`, `StatusChanged`, or `NewTest` failures (`Differences` or `PdfLexerError`).

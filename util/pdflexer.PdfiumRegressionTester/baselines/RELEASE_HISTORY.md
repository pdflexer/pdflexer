# Candidate Release Regression History

_Auto-generated from [`run-history.jsonl`](run-history.jsonl) by `record-run`. Do not edit manually; add entries with `record-run`._

## Run Overview

| Date (UTC) | Label | Commit | PDFium | ppp / Mode | Suites | Evaluated (Skipped) | Match | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg / Imp | Duration | Snapshot |
| --- | --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: | --- |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | `157.0.8100.0` | `2` / `Exact` | 7 | 4595 (74) | 4237 | 228 | 17 | 29 | 84 | 0 | 15 / 277 | 288.9 s | [`.json.gz`](snapshots/hardening-2026-12-02.summary.json.gz) |

## Per-Suite Trends

### `quicksave`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 644 (96.6%) | 9 | 3 | 5 | 6 | 0 | 0 | 68 | 52.5 s |

### `rebuild`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 640 (96.0%) | 13 | 3 | 5 | 6 | 0 | 0 | 70 | 56.4 s |

### `dedup`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 644 (96.6%) | 9 | 3 | 5 | 6 | 0 | 0 | 68 | 53.6 s |

### `model-rebuild`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 593 (74) | 512 (86.3%) | 65 | 5 | 5 | 6 | 0 | 15 | 71 | 27.5 s |

### `merge`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 620 (93.0%) | 9 | 0 | 5 | 33 | 0 | 0 | 0 | 36.5 s |

### `text`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 516 (77.4%) | 123 | 3 | 4 | 21 | 0 | 0 | 0 | 24.0 s |

### `semantic`

| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-12-01 | `hardening-2026-12-02` | `3b59a15` | 667 | 661 (99.1%) | 0 | 0 | 0 | 6 | 0 | 0 | 0 | 37.9 s |

## Recorded Runs & Notes

### `hardening-2026-12-02` — 2026-12-01 (FAIL)

- **Commit / Versions**: `3b59a15` on `hardening` | PdfLexer `1.0.0.0` | PDFiumCore `157.0.8100.0`
- **Environment**: `.NET 10.0.15` on `Microsoft Windows 10.0.26200` | `ppp=2`, `mode=Exact`, `strict=False`, `workers=6`, `maxPages=unlimited`
- **Notes**: Full 667-PDF corpus (including need_repair/) across all 7 suites at ppp=2 (Exact), PDFiumCore 157.0.8100, CMap/codepage init enabled, model-rebuild --max-pages 10 (74 skipped). 0 regressions on quicksave/rebuild/dedup/merge; 15 model-rebuild diffs are ppp=1->ppp=2 subpixel baseline shifts (0 regressions at ppp=1); src/PdfLexer unchanged from f9e2333.
- **Compare candidate against this run**:
  ```powershell
  dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- compare-runs --data util/pdflexer.PdfiumRegressionTester --baseline-run hardening-2026-12-02 --candidate-run <candidate-dir> --out test/results/delta.md
  ```


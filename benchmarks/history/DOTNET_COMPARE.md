# PdfLexer Cross-Library .NET Benchmark History

_Auto-generated from [`bdn-compare.jsonl`](bdn-compare.jsonl) by `benchmarks/record_results.py`. Do not edit manually._

> **Hardware Comparability Note**: Latency (`Mean`/`Median`) is host- and CPU-dependent, whereas **Allocated Bytes** and **relative competitor ratios (`vs PdfLexer`)** are generally comparable across builds and runners. `compare_bdn.py` flags host mismatches automatically.

## Run Overview

| Date (UTC) | Label | Commit | Profile | Benchmarks | Runtime / OS | CPU | Snapshot | Notes |
| --- | --- | --- | --- | ---: | --- | --- | --- | --- |
| 2026-12-02 | `hardening-2026-12-02-win` | `3b59a15` | `ci` | 56 | `.NET 10.0.15 (10.0.15, 10.0.1526.53008) / Windows 11 (10.0.26300.9974)` | `Unknown processor` | [`.json.gz`](snapshots/bdn-compare/hardening-2026-12-02-win.json.gz) | Full .NET Compare suite (--profile ci --in-process, 10 iterations) on Windows .NET 10 comparing PdfLexer vs PdfPig 0.1.16, PdfSharp 6.5.0, PDFiumCore 157.0.8100. |

## Latest Cross-Library .NET Comparison (`hardening-2026-12-02-win`)

- **Competitor Packages**: `BenchmarkDotNet` 0.15.8, `PDFiumCore` 157.0.8100, `PdfPig` 0.1.16, `PdfSharp` 6.5.0, `System.Text.Encoding.CodePages` 10.0.1

### `ContentStreamCompareBenchmark`

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `PdfLexerJustScan` | 4.26 µs | 4.28 µs | 2.33 KB | baseline | baseline | — |
| `PdfLexerParseOps` | 15.58 µs | 15.23 µs | 11.54 KB | 3.66x | 4.96x | — |
| `PdfPig` | 23.65 µs | 23.63 µs | 32.01 KB | 5.56x | 13.75x | — |

### `DictionaryCompareBenchmark`

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `PdfLexerSpan` | 28.46 µs | 28.81 µs | 24.16 KB | baseline | baseline | — |
| `PdfPig` | 48.00 µs | 47.92 µs | 64.80 KB | 1.69x | 2.68x | — |

### `ImageCompareBenchmark` (`TestPdf=canvas.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ExtractImagesPdfLexer` | 6.17 ms | 5.85 ms | 1.60 MB | baseline | baseline | — |
| `ExtractImagesPdfiumCore` | 7.85 ms | 7.84 ms | 42.55 KB | 1.27x | 0.03x | — |

### `ImageCompareBenchmark` (`TestPdf=ccitt(...)e.pdf [26]`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ExtractImagesPdfLexer` | 63.86 µs | 63.75 µs | 67.80 KB | baseline | baseline | — |
| `ExtractImagesPdfiumCore` | 159.50 µs | 157.12 µs | 6.02 KB | 2.50x | 0.09x | — |

### `ImageCompareBenchmark` (`TestPdf=cmykjpeg.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ExtractImagesPdfLexer` | 1.03 ms | 1.03 ms | 352.80 KB | baseline | baseline | — |
| `ExtractImagesPdfiumCore` | 1.42 ms | 1.40 ms | 1.11 KB | 1.38x | 0.00x | — |

### `ImageCompareBenchmark` (`TestPdf=image(...)e.pdf [25]`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ExtractImagesPdfLexer` | 149.93 µs | 150.03 µs | 67.94 KB | baseline | baseline | — |
| `ExtractImagesPdfiumCore` | 312.73 µs | 312.49 µs | 8.92 KB | 2.09x | 0.13x | — |

### `MergeCompareBenchmark` (`Mode=Disk`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `MergePdfLexer` | 8.57 ms | 8.55 ms | 9.03 MB | baseline | baseline | — |
| `MergePdfLexerStreaming` | 10.46 ms | 10.50 ms | 7.09 MB | 1.22x | 0.79x | — |
| `MergePdfSharp` | 26.68 ms | 26.68 ms | 23.57 MB | 3.11x | 2.61x | — |
| `MergePdfPig` | 144.02 ms | 143.21 ms | 148.57 MB | 16.80x | 16.45x | — |

### `MergeCompareBenchmark` (`Mode=Memory`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `MergePdfLexerStreaming` | 6.75 ms | 6.79 ms | 7.06 MB | 0.93x | 0.99x | — |
| `MergePdfLexer` | 7.30 ms | 7.19 ms | 7.10 MB | baseline | baseline | — |
| `MergePdfSharp` | 21.12 ms | 21.10 ms | 23.55 MB | 2.89x | 3.32x | — |
| `MergePdfPig` | 142.56 ms | 141.23 ms | 146.64 MB | 19.52x | 20.67x | — |

### `SaveRewriteCompareBenchmark`

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `PdfLexerLazyCopy` | 1.96 ms | 1.96 ms | 2.17 MB | 0.97x | 0.98x | — |
| `PdfLexerSaveTo` | 2.02 ms | 2.02 ms | 2.21 MB | baseline | baseline | — |
| `PdfSharpCopy` | 5.29 ms | 5.26 ms | 6.94 MB | 2.62x | 3.14x | — |
| `PdfPigCopy` | 53.45 ms | 53.92 ms | 64.40 MB | 26.44x | 29.12x | — |

### `SplitCompareBenchmark`

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `SplitPdfLexerStreaming` | 5.16 ms | 5.18 ms | 5.76 MB | 0.99x | 0.99x | — |
| `SplitPdfLexer` | 5.22 ms | 5.23 ms | 5.81 MB | baseline | baseline | — |
| `SplitPdfSharp` | 13.38 ms | 13.09 ms | 22.30 MB | 2.56x | 3.83x | — |
| `SplitPdfPig` | 72.22 ms | 70.99 ms | 80.24 MB | 13.84x | 13.80x | — |

### `TextCompareBenchmark` (`TestPdf=Arabi(...)e.pdf [21]`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 210.14 µs | 207.67 µs | 253.95 KB | baseline | baseline | — |
| `ReadTxtPdfiumCore` | 495.02 µs | 494.00 µs | 167 B | 2.36x | 0.00x | — |
| `ReadTxtPdfPig` | 501.41 µs | 490.68 µs | 637.87 KB | 2.39x | 2.51x | — |

### `TextCompareBenchmark` (`TestPdf=TAMReview.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 8.01 ms | 8.01 ms | 2.55 MB | baseline | baseline | — |
| `ReadTxtPdfiumCore` | 29.76 ms | 29.78 ms | 1.75 KB | 3.72x | 0.00x | — |
| `ReadTxtPdfPig` | 48.95 ms | 48.23 ms | 59.51 MB | 6.11x | 23.32x | — |

### `TextCompareBenchmark` (`TestPdf=bug1669099.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 2.01 ms | 2.01 ms | 1.69 MB | baseline | baseline | — |
| `ReadTxtPdfiumCore` | 4.65 ms | 4.67 ms | 215 B | 2.32x | 0.00x | — |
| `ReadTxtPdfPig` | 7.22 ms | 7.05 ms | 7.06 MB | 3.59x | 4.17x | — |

### `TextCompareBenchmark` (`TestPdf=freeculture.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 65.18 ms | 64.51 ms | 17.29 MB | baseline | baseline | — |
| `ReadTxtPdfPig` | 176.32 ms | 176.31 ms | 294.05 MB | 2.71x | 17.01x | — |
| `ReadTxtPdfiumCore` | 277.28 ms | 278.28 ms | 25.52 KB | 4.25x | 0.00x | — |

### `TextCompareBenchmark` (`TestPdf=issue1905.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 1.47 ms | 1.45 ms | 895.31 KB | baseline | baseline | — |
| `ReadTxtPdfPig` | 3.92 ms | 3.88 ms | 5.73 MB | 2.67x | 6.55x | — |
| `ReadTxtPdfiumCore` | 4.32 ms | 4.32 ms | 217 B | 2.95x | 0.00x | — |

### `TextCompareBenchmark` (`TestPdf=tracemonkey.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `ReadTxtPdfLexer` | 11.71 ms | 11.54 ms | 2.86 MB | baseline | baseline | — |
| `ReadTxtPdfiumCore` | 45.83 ms | 45.77 ms | 1.62 KB | 3.91x | 0.00x | — |
| `ReadTxtPdfPig` | 52.66 ms | 52.34 ms | 51.84 MB | 4.50x | 18.12x | — |

### `WordCompareBenchmark` (`TestPdf=TAMReview.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `WordsPdfLexer` | 15.66 ms | 15.79 ms | 12.98 MB | baseline | baseline | — |
| `WordsPdfiumCore` | 28.71 ms | 28.52 ms | 1.75 KB | 1.83x | 0.00x | — |
| `WordsPdfPig` | 60.46 ms | 61.30 ms | 64.29 MB | 3.86x | 4.95x | — |

### `WordCompareBenchmark` (`TestPdf=bug1669099.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `WordsPdfLexer` | 2.08 ms | 2.08 ms | 1.91 MB | baseline | baseline | — |
| `WordsPdfiumCore` | 4.46 ms | 4.48 ms | 217 B | 2.14x | 0.00x | — |
| `WordsPdfPig` | 8.32 ms | 8.50 ms | 7.15 MB | 4.00x | 3.75x | — |

### `WordCompareBenchmark` (`TestPdf=tracemonkey.pdf`)

| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `WordsPdfLexer` | 19.70 ms | 19.71 ms | 14.95 MB | baseline | baseline | — |
| `WordsPdfiumCore` | 41.23 ms | 41.05 ms | 1.62 KB | 2.09x | 0.00x | — |
| `WordsPdfPig` | 67.44 ms | 67.12 ms | 60.30 MB | 3.42x | 4.03x | — |

## Recorded Runs & Diff Commands

### `hardening-2026-12-02-win` (2026-12-02)

- **Commit**: `3b59a15` | **Profile**: `ci` | **Host**: `Unknown processor` / `Windows 11 (10.0.26300.9974)` (`.NET 10.0.15 (10.0.15, 10.0.1526.53008)`)
- **Notes**: Full .NET Compare suite (--profile ci --in-process, 10 iterations) on Windows .NET 10 comparing PdfLexer vs PdfPig 0.1.16, PdfSharp 6.5.0, PDFiumCore 157.0.8100.
- **Compare new run against this baseline**:
  ```bash
  python3 benchmarks/compare_bdn.py --kind bdn-compare --base hardening-2026-12-02-win --head <new-bdn-results-dir> --out bench-diff.md
  ```

# PdfLexer Internal BenchmarkDotNet History

_Auto-generated from [`bdn-internal.jsonl`](bdn-internal.jsonl) by `benchmarks/record_results.py`. Do not edit manually._

> **Hardware Comparability Note**: Latency (`Mean`/`Median`) is host- and CPU-dependent, whereas **Allocated Bytes** and **relative competitor ratios (`vs PdfLexer`)** are generally comparable across builds and runners. `compare_bdn.py` flags host mismatches automatically.

## Run Overview

| Date (UTC) | Label | Commit | Profile | Benchmarks | Runtime / OS | CPU | Snapshot | Notes |
| --- | --- | --- | --- | ---: | --- | --- | --- | --- |
| 2026-12-02 | `hardening-2026-12-02-win` | `3b59a15` | `ci` | 95 | `.NET 10.0.15 (10.0.15, 10.0.1526.53008) / Windows 11 (10.0.26300.9974)` | `Unknown processor` | [`.json.gz`](snapshots/bdn-internal/hardening-2026-12-02-win.json.gz) | Full Internal suite (--profile ci --in-process, 10 iterations, 95 benchmarks) on Windows .NET 10. |

## Latest Internal Benchmark Results (`hardening-2026-12-02-win`)

### `ContentStreamBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `PdfLexerJustScan` | 3.61 µs | 3.61 µs | 15.28 ns | 2.33 KB | 9 | — | — |
| `PdfLexerParseOps` | 18.09 µs | 18.87 µs | 3.05 µs | 11.54 KB | 10 | — | — |

### `DictionaryBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `PdfLexerSequence` | 25.22 µs | 25.21 µs | 375.45 ns | 24.16 KB | 9 | — | — |
| `PdfLexerSpan` | 23.95 µs | 23.93 µs | 141.25 ns | 24.16 KB | 10 | — | — |
| `PdfLexerSpanLazy` | 24.65 µs | 24.70 µs | 636.05 ns | 24.16 KB | 10 | — | — |
| `PdfLexerSpanNoCache` | 24.03 µs | 24.00 µs | 174.40 ns | 24.16 KB | 9 | — | — |

### `EncryptedReadBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `OpenAndReadEncryptedText[TestPdf=passw(...)2.pdf [22]]` | 35.26 µs | 34.99 µs | 1.11 µs | 58.82 KB | 10 | — | — |
| `OpenAndReadEncryptedText[TestPdf=passw(...)3.pdf [22]]` | 126.40 µs | 126.72 µs | 1.76 µs | 85.39 KB | 10 | — | — |
| `OpenAndReadEncryptedText[TestPdf=passw(...)6.pdf [21]]` | 37.17 µs | 36.87 µs | 2.47 µs | 61.28 KB | 10 | — | — |
| `OpenAndReadEncryptedText[TestPdf=passw(...)8.pdf [21]]` | 125.14 µs | 125.45 µs | 1.72 µs | 82.50 KB | 10 | — | — |
| `OpenAndReadEncryptedText[TestPdf=passw(...)d.pdf [30]]` | 1.42 ms | 1.42 ms | 18.88 µs | 1.60 MB | 10 | — | — |
| `OpenEncrypted[TestPdf=passw(...)2.pdf [22]]` | 14.00 µs | 14.05 µs | 428.70 ns | 10.45 KB | 10 | — | — |
| `OpenEncrypted[TestPdf=passw(...)3.pdf [22]]` | 102.64 µs | 102.74 µs | 564.62 ns | 37.03 KB | 9 | — | — |
| `OpenEncrypted[TestPdf=passw(...)6.pdf [21]]` | 14.00 µs | 14.08 µs | 686.86 ns | 12.67 KB | 10 | — | — |
| `OpenEncrypted[TestPdf=passw(...)8.pdf [21]]` | 99.79 µs | 99.21 µs | 1.05 µs | 33.65 KB | 9 | — | — |
| `OpenEncrypted[TestPdf=passw(...)d.pdf [30]]` | 1.41 ms | 1.40 ms | 34.33 µs | 1.55 MB | 10 | — | — |

### `FilterBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `Ascii85Decode` | 177.06 µs | 176.58 µs | 1.49 µs | 242 B | 8 | — | — |
| `AsciiHexDecode` | 219.08 µs | 235.98 µs | 37.26 µs | 96 B | 10 | — | — |
| `CcittDecode` | 4.48 µs | 4.66 µs | 483.43 ns | 5.21 KB | 10 | — | — |
| `FlateDecode` | 9.28 µs | 9.18 µs | 233.80 ns | 280 B | 8 | — | — |
| `FlateDecodePngPredictor` | 78.02 µs | 79.43 µs | 12.51 µs | 10.77 KB | 10 | — | — |
| `FlateEncode` | 25.56 µs | 25.26 µs | 3.65 µs | 18.06 KB | 10 | — | — |
| `LzwDecode` | 6.77 µs | 6.79 µs | 53.60 ns | 68.30 KB | 9 | — | — |
| `RunLengthDecode` | 25.87 µs | 25.74 µs | 351.03 ns | 280 B | 8 | — | — |

### `ImageBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `ExtractImagesPdfLexer[TestPdf=canvas.pdf]` | 5.38 ms | 5.36 ms | 71.81 µs | 1.60 MB | 10 | — | — |
| `ExtractImagesPdfLexer[TestPdf=ccitt(...)e.pdf [26]]` | 63.97 µs | 64.03 µs | 259.75 ns | 67.80 KB | 9 | — | — |
| `ExtractImagesPdfLexer[TestPdf=cmykjpeg.pdf]` | 1.09 ms | 1.06 ms | 43.20 µs | 352.82 KB | 10 | — | — |
| `ExtractImagesPdfLexer[TestPdf=image(...)e.pdf [25]]` | 148.18 µs | 148.18 µs | 670.90 ns | 67.94 KB | 10 | — | — |

### `LexingBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `SeqLookup` | 57.85 µs | 57.12 µs | 1.18 µs | 0 B | 9 | — | — |
| `SpanLookup` | 17.13 µs | 16.58 µs | 915.40 ns | 0 B | 8 | — | — |

### `MergeBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `MergeDiskMappedStreaming` | 9.06 ms | 8.87 ms | 824.75 µs | 8.04 MB | 10 | — | — |
| `MergeInMemory` | 7.11 ms | 7.23 ms | 707.96 µs | 8.04 MB | 10 | — | — |
| `MergeStreaming` | 6.10 ms | 6.06 ms | 225.36 µs | 8.01 MB | 10 | — | — |
| `MergeStreamingDedup` | 16.34 ms | 16.24 ms | 1.56 ms | 9.07 MB | 10 | — | — |

### `MergeDedupBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `MergeInMemory` | 4.94 ms | 4.68 ms | 919.37 µs | 6.52 MB | 10 | — | — |
| `MergeStreaming` | 3.62 ms | 3.72 ms | 285.90 µs | 6.49 MB | 10 | — | — |
| `MergeStreamingDedup` | 5.56 ms | 5.62 ms | 212.85 µs | 3.32 MB | 9 | — | — |

### `ModelBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `ParseModelDecimal[TestPdf=bug1669099.pdf]` | 5.78 ms | 5.76 ms | 49.83 µs | 5.58 MB | 9 | — | — |
| `ParseModelDecimal[TestPdf=issue1905.pdf]` | 10.35 ms | 10.35 ms | 32.37 µs | 3.43 MB | 10 | — | — |
| `ParseModelDecimal[TestPdf=tracemonkey.pdf]` | 136.97 ms | 136.37 ms | 15.64 ms | 28.93 MB | 10 | — | — |
| `ParseModelDouble[TestPdf=bug1669099.pdf]` | 2.70 ms | 2.69 ms | 7.31 µs | 4.33 MB | 9 | — | — |
| `ParseModelDouble[TestPdf=issue1905.pdf]` | 2.00 ms | 2.00 ms | 9.72 µs | 2.67 MB | 10 | — | — |
| `ParseModelDouble[TestPdf=tracemonkey.pdf]` | 23.79 ms | 23.75 ms | 733.75 µs | 23.63 MB | 10 | — | — |
| `ParseModelFloat[TestPdf=bug1669099.pdf]` | 2.69 ms | 2.70 ms | 19.89 µs | 3.66 MB | 10 | — | — |
| `ParseModelFloat[TestPdf=issue1905.pdf]` | 2.08 ms | 2.08 ms | 6.96 µs | 2.22 MB | 9 | — | — |
| `ParseModelFloat[TestPdf=tracemonkey.pdf]` | 27.88 ms | 27.31 ms | 1.99 ms | 19.94 MB | 9 | — | — |
| `ParseModifyAndWriteDouble[TestPdf=bug1669099.pdf]` | 3.99 ms | 3.99 ms | 57.39 µs | 4.10 MB | 8 | — | — |
| `ParseModifyAndWriteDouble[TestPdf=issue1905.pdf]` | 5.42 ms | 5.34 ms | 215.88 µs | 3.34 MB | 9 | — | — |
| `ParseModifyAndWriteDouble[TestPdf=tracemonkey.pdf]` | 64.57 ms | 64.05 ms | 2.17 ms | 23.18 MB | 9 | — | — |

### `OpenAndReadBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `OpenDiskFileStream` | 1.92 ms | 1.95 ms | 133.38 µs | 1.25 MB | 10 | — | — |
| `OpenDiskMapped` | 1.92 ms | 1.93 ms | 55.12 µs | 912.21 KB | 10 | — | — |
| `OpenDiskReadBytes` | 1.69 ms | 1.69 ms | 134.70 µs | 2.59 MB | 9 | — | — |
| `OpenEagerMemory` | 718.65 µs | 718.44 µs | 4.66 µs | 1.03 MB | 8 | — | — |
| `OpenLazyMemory` | 681.17 µs | 674.41 µs | 13.28 µs | 893.71 KB | 8 | — | — |
| `OpenLazyStream` | 934.81 µs | 934.07 µs | 5.36 µs | 1.24 MB | 8 | — | — |

### `PdfCreationBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `CreateMultiPagePdf` | 1.32 ms | 1.32 ms | 28.96 µs | 717.11 KB | 8 | — | — |
| `CreateTaggedPdfWithOutlines` | 1.24 ms | 1.23 ms | 18.08 µs | 805.60 KB | 8 | — | — |

### `RedactionBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `RedactAndSave[TestPdf=bug859204.pdf]` | 131.23 µs | 131.20 µs | 445.16 ns | 224.42 KB | 9 | — | — |
| `RedactAndSave[TestPdf=tracemonkey.pdf]` | 9.31 ms | 9.30 ms | 59.08 µs | 7.23 MB | 10 | — | — |
| `RedactCharacters[TestPdf=bug859204.pdf]` | 132.34 µs | 129.86 µs | 19.03 µs | 96.51 KB | 10 | — | — |
| `RedactCharacters[TestPdf=tracemonkey.pdf]` | 8.76 ms | 8.74 ms | 70.41 µs | 6.67 MB | 9 | — | — |

### `SaveRewriteBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `EagerCopy` | 3.55 ms | 3.74 ms | 408.01 µs | 4.52 MB | 8 | — | — |
| `LazyCopy` | 3.62 ms | 3.60 ms | 432.19 µs | 4.39 MB | 10 | — | — |
| `LazyCopyPageTree` | 3.04 ms | 3.06 ms | 127.65 µs | 4.40 MB | 10 | — | — |
| `LazyModifyAndSave` | 3.84 ms | 3.93 ms | 682.17 µs | 4.41 MB | 10 | — | — |
| `LazyModifyNoPagesAndSave` | 91.16 µs | 91.23 µs | 856.42 ns | 222.06 KB | 9 | — | — |

### `SplitBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `SplitFromStream` | 4.42 ms | 4.38 ms | 207.72 µs | 5.21 MB | 10 | — | — |
| `SplitInMemory` | 3.79 ms | 3.76 ms | 181.97 µs | 4.94 MB | 9 | — | — |
| `SplitStreaming` | 3.81 ms | 3.85 ms | 226.04 µs | 4.90 MB | 9 | — | — |

### `StringBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `AdvancePastLiteral` | 34.25 ns | 33.91 ns | 1.28 ns | 0 B | 10 | — | — |
| `AdvancePastLiteralLong` | 41.22 ns | 40.21 ns | 2.82 ns | 0 B | 10 | — | — |
| `SpanString` | 374.68 ns | 372.75 ns | 11.25 ns | 1000 B | 10 | — | — |

### `TextExtractionBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `StructuredTextDeduplicated[TestPdf=Arabi(...)e.pdf [21]]` | 255.48 µs | 249.48 µs | 11.73 µs | 411.92 KB | 9 | — | — |
| `StructuredTextDeduplicated[TestPdf=TAMReview.pdf]` | 60.27 ms | 59.82 ms | 3.16 ms | 96.35 MB | 10 | — | — |
| `StructuredTextDeduplicated[TestPdf=bug1669099.pdf]` | 2.84 ms | 2.82 ms | 97.33 µs | 3.00 MB | 10 | — | — |
| `StructuredTextDeduplicated[TestPdf=tracemonkey.pdf]` | 81.02 ms | 81.48 ms | 2.23 ms | 100.13 MB | 10 | — | — |
| `StructuredTextDocstrum[TestPdf=Arabi(...)e.pdf [21]]` | 235.76 µs | 235.64 µs | 1.19 µs | 368.31 KB | 9 | — | — |
| `StructuredTextDocstrum[TestPdf=TAMReview.pdf]` | 91.08 ms | 89.18 ms | 3.78 ms | 99.72 MB | 9 | — | — |
| `StructuredTextDocstrum[TestPdf=bug1669099.pdf]` | 2.89 ms | 2.88 ms | 128.72 µs | 2.88 MB | 10 | — | — |
| `StructuredTextDocstrum[TestPdf=tracemonkey.pdf]` | 102.61 ms | 103.35 ms | 6.21 ms | 99.67 MB | 10 | — | — |
| `StructuredTextRaw[TestPdf=Arabi(...)e.pdf [21]]` | 272.21 µs | 269.89 µs | 19.99 µs | 348.03 KB | 10 | — | — |
| `StructuredTextRaw[TestPdf=TAMReview.pdf]` | 39.60 ms | 39.32 ms | 1.68 ms | 60.26 MB | 10 | — | — |
| `StructuredTextRaw[TestPdf=bug1669099.pdf]` | 2.65 ms | 2.63 ms | 80.50 µs | 2.60 MB | 10 | — | — |
| `StructuredTextRaw[TestPdf=tracemonkey.pdf]` | 50.87 ms | 50.87 ms | 681.37 µs | 63.09 MB | 9 | — | — |
| `TextScanner[TestPdf=Arabi(...)e.pdf [21]]` | 210.13 µs | 209.32 µs | 9.03 µs | 253.95 KB | 10 | — | — |
| `TextScanner[TestPdf=TAMReview.pdf]` | 8.09 ms | 8.06 ms | 297.21 µs | 2.55 MB | 9 | — | — |
| `TextScanner[TestPdf=bug1669099.pdf]` | 2.07 ms | 2.06 ms | 107.75 µs | 1.69 MB | 10 | — | — |
| `TextScanner[TestPdf=tracemonkey.pdf]` | 11.22 ms | 11.22 ms | 62.29 µs | 2.86 MB | 9 | — | — |
| `WordScanner[TestPdf=Arabi(...)e.pdf [21]]` | 223.92 µs | 224.21 µs | 5.19 µs | 267.55 KB | 10 | — | — |
| `WordScanner[TestPdf=TAMReview.pdf]` | 13.27 ms | 13.14 ms | 407.85 µs | 12.98 MB | 9 | — | — |
| `WordScanner[TestPdf=bug1669099.pdf]` | 2.38 ms | 2.40 ms | 122.32 µs | 1.91 MB | 10 | — | — |
| `WordScanner[TestPdf=tracemonkey.pdf]` | 17.36 ms | 17.30 ms | 225.92 µs | 14.95 MB | 10 | — | — |

### `ValidationBenchmark`

| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `ValidateDocument[TestPdf=TAMReview.pdf]` | 97.68 µs | 97.59 µs | 1.38 µs | 162.73 KB | 8 | — | — |
| `ValidateDocument[TestPdf=canvas.pdf]` | 13.33 µs | 13.24 µs | 1.29 µs | 17.24 KB | 10 | — | — |
| `ValidateDocument[TestPdf=tracemonkey.pdf]` | 113.79 µs | 109.98 µs | 6.68 µs | 233.82 KB | 10 | — | — |

## Recorded Runs & Diff Commands

### `hardening-2026-12-02-win` (2026-12-02)

- **Commit**: `3b59a15` | **Profile**: `ci` | **Host**: `Unknown processor` / `Windows 11 (10.0.26300.9974)` (`.NET 10.0.15 (10.0.15, 10.0.1526.53008)`)
- **Notes**: Full Internal suite (--profile ci --in-process, 10 iterations, 95 benchmarks) on Windows .NET 10.
- **Compare new run against this baseline**:
  ```bash
  python3 benchmarks/compare_bdn.py --kind bdn-internal --base hardening-2026-12-02-win --head <new-bdn-results-dir> --out bench-diff.md
  ```

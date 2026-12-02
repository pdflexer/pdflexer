# PdfLexer Cross-Ecosystem Polyglot Benchmark History

_Auto-generated from [`polyglot.jsonl`](polyglot.jsonl) by `benchmarks/record_results.py`. Do not edit manually._

## Run Overview

| Date (UTC) | Label | Commit | Libraries | Results | Host OS / CPU | Snapshot | Notes |
| --- | --- | --- | --- | ---: | --- | --- | --- |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `3b59a15` | `itextsharp, pdfium, pdflexer, pdflexer-dedup, pdflexer-lazy, pdflexer-streaming, pdflexer-structured, pdfpig, pdfsharp` | 78 | `Windows 10 / AMD64 Family 25 Model 97 Stepping 2, AuthenticAMD` | [`.json.gz`](snapshots/polyglot/hardening-2026-12-02-dotnet-win.json.gz) | Local Windows .NET 10 steady-state cross-library sweep (PdfLexer, PdfPig, PdfSharp, iTextSharp, PDFiumCore); non-.NET runners skipped locally (use Docker for full cross-ecosystem matrix). |

## Latest Cross-Ecosystem Matrix (`hardening-2026-12-02-dotnet-win`)

### `images` — `images` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 6.57 ms | 6.56 ms | 6.58 ms | 77.39 | 761.6 | 33.2 MB | 1.00x | 0.24x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 27.34 ms | 27.62 ms | 29.36 ms | 18.58 | 182.9 | 54.6 MB | 4.17x | baseline |

### `images` — `images` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 5.81 ms | 5.81 ms | 5.89 ms | 87.41 | 860.1 | 34.0 MB | 1.00x | 0.23x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 25.51 ms | 25.79 ms | 28.00 ms | 19.92 | 196.0 | 52.6 MB | 4.39x | baseline |

### `merge-batch` — `merge` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 14.95 ms | 14.91 ms | 15.88 ms | 129.38 | 2876.8 | 48.3 MB | 1.00x | 0.99x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 15.12 ms | 15.16 ms | 15.52 ms | 127.93 | 2844.6 | 48.4 MB | 1.01x | baseline |
| 3 | `pdflexer-dedup` (`1.0.0`) | .NET 10.0.15 | 29.02 ms | 29.02 ms | 30.44 ms | 66.64 | 1481.7 | 55.3 MB | 1.94x | 1.92x |
| 4 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 35.34 ms | 35.76 ms | 38.83 ms | 54.73 | 1216.9 | 59.1 MB | 2.36x | 2.34x |
| 5 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 67.25 ms | 68.93 ms | 74.09 ms | 28.75 | 639.4 | 63.3 MB | 4.50x | 4.45x |
| 6 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 339.78 ms | 343.46 ms | 436.38 ms | 5.69 | 126.5 | 129.5 MB | 22.73x | 22.48x |

### `merge-batch` — `merge` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 12.44 ms | 12.69 ms | 13.58 ms | 155.43 | 3456.0 | 57.7 MB | 1.00x | baseline |
| 2 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 12.84 ms | 12.87 ms | 13.20 ms | 150.64 | 3349.6 | 57.2 MB | 1.03x | 1.03x |
| 3 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 24.36 ms | 26.19 ms | 35.20 ms | 79.38 | 1765.0 | 66.8 MB | 1.96x | 1.96x |
| 4 | `pdflexer-dedup` (`1.0.0`) | .NET 10.0.15 | 26.67 ms | 27.89 ms | 32.85 ms | 72.52 | 1612.5 | 65.8 MB | 2.14x | 2.14x |
| 5 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 31.85 ms | 33.18 ms | 40.61 ms | 60.73 | 1350.3 | 68.0 MB | 2.56x | 2.56x |
| 6 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 301.30 ms | 307.37 ms | 398.09 ms | 6.42 | 142.7 | 129.1 MB | 24.22x | 24.22x |

### `merge-dedup` — `merge` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 11.59 ms | 11.83 ms | 12.66 ms | 186.26 | 2588.6 | 46.1 MB | 1.00x | 0.98x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 11.86 ms | 12.07 ms | 13.65 ms | 182.00 | 2529.4 | 46.5 MB | 1.02x | baseline |
| 3 | `pdflexer-dedup` (`1.0.0`) | .NET 10.0.15 | 18.73 ms | 18.60 ms | 19.59 ms | 115.27 | 1601.9 | 58.8 MB | 1.62x | 1.58x |
| 4 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 26.40 ms | 26.42 ms | 37.34 ms | 81.75 | 1136.2 | 54.1 MB | 2.28x | 2.23x |
| 5 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 37.87 ms | 36.88 ms | 38.15 ms | 57.00 | 792.2 | 58.8 MB | 3.27x | 3.19x |
| 6 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 225.29 ms | 250.64 ms | 310.97 ms | 9.58 | 133.2 | 83.3 MB | 19.44x | 19.00x |

### `merge-dedup` — `merge` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 7.25 ms | 7.42 ms | 8.36 ms | 297.58 | 4135.6 | 52.3 MB | 1.00x | 0.93x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 7.78 ms | 7.74 ms | 8.84 ms | 277.31 | 3853.9 | 52.4 MB | 1.07x | baseline |
| 3 | `pdflexer-dedup` (`1.0.0`) | .NET 10.0.15 | 12.31 ms | 12.20 ms | 12.81 ms | 175.36 | 2437.1 | 56.4 MB | 1.70x | 1.58x |
| 4 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 13.31 ms | 13.73 ms | 14.98 ms | 162.13 | 2253.1 | 65.4 MB | 1.83x | 1.71x |
| 5 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 15.11 ms | 17.45 ms | 27.20 ms | 142.86 | 1985.4 | 67.7 MB | 2.08x | 1.94x |
| 6 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 209.73 ms | 249.67 ms | 353.88 ms | 10.29 | 143.0 | 83.5 MB | 28.91x | 26.94x |

### `rewrite` — `rewrite` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 14.90 ms | 14.89 ms | 15.68 ms | 124.70 | 2819.7 | 50.9 MB | 1.00x | baseline |
| 2 | `pdflexer-lazy` (`1.0.0`) | .NET 10.0.15 | 15.45 ms | 15.26 ms | 16.20 ms | 120.21 | 2718.2 | 50.6 MB | 1.04x | 1.04x |
| 3 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 39.06 ms | 38.66 ms | 44.87 ms | 47.55 | 1075.3 | 62.8 MB | 2.62x | 2.62x |
| 4 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 63.04 ms | 63.84 ms | 68.69 ms | 29.46 | 666.3 | 65.3 MB | 4.23x | 4.23x |

### `rewrite` — `rewrite` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer-lazy` (`1.0.0`) | .NET 10.0.15 | 13.26 ms | 13.07 ms | 13.51 ms | 140.03 | 3166.3 | 55.7 MB | 1.00x | 0.99x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 13.41 ms | 13.57 ms | 14.12 ms | 138.52 | 3132.3 | 56.3 MB | 1.01x | baseline |
| 3 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 19.81 ms | 21.41 ms | 28.48 ms | 93.77 | 2120.4 | 71.7 MB | 1.49x | 1.48x |
| 4 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 31.13 ms | 30.85 ms | 38.60 ms | 59.67 | 1349.3 | 65.6 MB | 2.35x | 2.32x |

### `split-standard` — `split` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 20.93 ms | 20.92 ms | 23.16 ms | 77.05 | 1767.8 | 51.0 MB | 1.00x | baseline |
| 2 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 21.10 ms | 21.20 ms | 21.81 ms | 76.42 | 1753.5 | 51.1 MB | 1.01x | 1.01x |
| 3 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 43.69 ms | 47.01 ms | 56.93 ms | 36.91 | 847.0 | 62.3 MB | 2.09x | 2.09x |
| 4 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 85.80 ms | 88.14 ms | 94.57 ms | 18.79 | 431.2 | 63.6 MB | 4.10x | 4.10x |
| 5 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 313.27 ms | 281.78 ms | 362.37 ms | 5.15 | 118.1 | 127.7 MB | 14.97x | 14.97x |

### `split-standard` — `split` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer-streaming` (`1.0.0`) | .NET 10.0.15 | 18.78 ms | 18.47 ms | 20.15 ms | 85.88 | 1970.5 | 54.4 MB | 1.00x | 0.98x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 19.14 ms | 18.63 ms | 19.99 ms | 84.23 | 1932.7 | 52.8 MB | 1.02x | baseline |
| 3 | `itextsharp` (`3.8.8`) | .NET 10.0.15 | 27.77 ms | 32.12 ms | 43.94 ms | 58.08 | 1332.6 | 61.6 MB | 1.48x | 1.45x |
| 4 | `pdfsharp` (`6.5.0`) | .NET 10.0.15 | 42.05 ms | 43.58 ms | 56.23 ms | 38.35 | 880.0 | 66.4 MB | 2.24x | 2.20x |
| 5 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 287.29 ms | 274.95 ms | 380.95 ms | 5.61 | 128.8 | 125.6 MB | 15.30x | 15.01x |

### `text-large` — `text` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 171.33 ms | 203.82 ms | 382.32 ms | 23.88 | 2270.5 | 83.9 MB | 1.00x | baseline |
| 2 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 279.36 ms | 280.38 ms | 286.16 ms | 14.64 | 1392.5 | 44.3 MB | 1.63x | 1.63x |
| 3 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 322.35 ms | 361.21 ms | 557.34 ms | 12.69 | 1206.8 | 116.2 MB | 1.88x | 1.88x |
| 4 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 434.59 ms | 439.55 ms | 528.05 ms | 9.41 | 895.1 | 94.4 MB | 2.54x | 2.54x |

### `text-large` — `text` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 123.47 ms | 191.43 ms | 445.06 ms | 33.13 | 3150.6 | 86.3 MB | 1.00x | baseline |
| 2 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 264.24 ms | 264.36 ms | 268.67 ms | 15.48 | 1472.1 | 48.8 MB | 2.14x | 2.14x |
| 3 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 296.76 ms | 340.37 ms | 508.49 ms | 13.79 | 1310.8 | 114.9 MB | 2.40x | 2.40x |
| 4 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 368.10 ms | 383.70 ms | 434.04 ms | 11.11 | 1056.8 | 97.2 MB | 2.98x | 2.98x |

### `text-large` — `words` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 222.89 ms | 231.13 ms | 320.96 ms | 18.35 | 1745.3 | 92.6 MB | 1.00x | baseline |
| 2 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 271.82 ms | 272.78 ms | 276.02 ms | 15.05 | 1431.1 | 44.9 MB | 1.22x | 1.22x |
| 3 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 367.19 ms | 414.92 ms | 577.25 ms | 11.14 | 1059.4 | 119.6 MB | 1.65x | 1.65x |
| 4 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 402.33 ms | 445.88 ms | 582.02 ms | 10.17 | 966.9 | 94.6 MB | 1.80x | 1.80x |

### `text-large` — `words` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 135.64 ms | 187.11 ms | 364.13 ms | 30.16 | 2867.9 | 92.4 MB | 1.00x | baseline |
| 2 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 266.18 ms | 267.40 ms | 272.99 ms | 15.37 | 1461.4 | 48.5 MB | 1.96x | 1.96x |
| 3 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 356.61 ms | 372.73 ms | 443.99 ms | 11.47 | 1090.8 | 97.5 MB | 2.63x | 2.63x |
| 4 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 413.34 ms | 422.31 ms | 563.71 ms | 9.90 | 941.1 | 112.4 MB | 3.05x | 3.05x |

### `text-standard` — `text` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 98.02 ms | 96.68 ms | 100.79 ms | 19.31 | 418.3 | 51.2 MB | 1.00x | 0.59x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 167.33 ms | 160.42 ms | 179.26 ms | 11.31 | 245.0 | 133.3 MB | 1.71x | baseline |
| 3 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 245.88 ms | 278.56 ms | 415.82 ms | 7.70 | 166.8 | 138.1 MB | 2.51x | 1.47x |
| 4 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 272.35 ms | 270.94 ms | 383.03 ms | 6.95 | 150.5 | 120.2 MB | 2.78x | 1.63x |

### `text-standard` — `text` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 87.63 ms | 87.73 ms | 88.28 ms | 21.59 | 467.9 | 53.5 MB | 1.00x | 0.60x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 146.17 ms | 143.53 ms | 177.94 ms | 12.95 | 280.5 | 143.8 MB | 1.67x | baseline |
| 3 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 375.56 ms | 365.60 ms | 455.90 ms | 5.04 | 109.2 | 119.0 MB | 4.29x | 2.57x |
| 4 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 394.74 ms | 321.46 ms | 504.51 ms | 4.79 | 103.9 | 133.1 MB | 4.50x | 2.70x |

### `text-standard` — `words` (`mode=disk`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 92.37 ms | 92.32 ms | 94.92 ms | 20.49 | 443.9 | 51.2 MB | 1.00x | 0.38x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 244.16 ms | 217.40 ms | 248.02 ms | 7.75 | 167.9 | 134.8 MB | 2.64x | baseline |
| 3 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 245.13 ms | 294.56 ms | 452.86 ms | 7.72 | 167.3 | 112.9 MB | 2.65x | 1.00x |
| 4 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 265.19 ms | 304.32 ms | 412.96 ms | 7.14 | 154.6 | 133.3 MB | 2.87x | 1.09x |

### `text-standard` — `words` (`mode=mem`)

| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `pdfium` (`157.0.8100.0`) | .NET 10.0.15 | 89.75 ms | 89.83 ms | 91.22 ms | 21.09 | 456.8 | 53.3 MB | 1.00x | 0.72x |
| 2 | `pdflexer` (`1.0.0`) | .NET 10.0.15 | 124.61 ms | 155.46 ms | 230.85 ms | 15.19 | 329.0 | 140.9 MB | 1.39x | baseline |
| 3 | `pdflexer-structured` (`1.0.0`) | .NET 10.0.15 | 234.32 ms | 293.00 ms | 503.78 ms | 8.08 | 175.0 | 142.2 MB | 2.61x | 1.88x |
| 4 | `pdfpig` (`0.1.16`) | .NET 10.0.15 | 409.48 ms | 362.03 ms | 502.84 ms | 4.62 | 100.1 | 112.1 MB | 4.56x | 3.29x |

## PdfLexer Longitudinal Trend

| Date (UTC) | Label | Suite | Task | Mode | Library | Median | MB/s | Peak RSS | Rank | vs Fastest |
| --- | --- | --- | --- | --- | --- | ---: | ---: | ---: | --- | ---: |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `images` | `images` | `disk` | `pdflexer` | 27.34 ms | 18.58 | 54.6 MB | 2/2 | 4.17x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `images` | `images` | `mem` | `pdflexer` | 25.51 ms | 19.92 | 52.6 MB | 2/2 | 4.39x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `disk` | `pdflexer-streaming` | 14.95 ms | 129.38 | 48.3 MB | 1/6 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `disk` | `pdflexer` | 15.12 ms | 127.93 | 48.4 MB | 2/6 | 1.01x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `disk` | `pdflexer-dedup` | 29.02 ms | 66.64 | 55.3 MB | 3/6 | 1.94x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `mem` | `pdflexer` | 12.44 ms | 155.43 | 57.7 MB | 1/6 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `mem` | `pdflexer-streaming` | 12.84 ms | 150.64 | 57.2 MB | 2/6 | 1.03x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-batch` | `merge` | `mem` | `pdflexer-dedup` | 26.67 ms | 72.52 | 65.8 MB | 4/6 | 2.14x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `disk` | `pdflexer-streaming` | 11.59 ms | 186.26 | 46.1 MB | 1/6 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `disk` | `pdflexer` | 11.86 ms | 182.00 | 46.5 MB | 2/6 | 1.02x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `disk` | `pdflexer-dedup` | 18.73 ms | 115.27 | 58.8 MB | 3/6 | 1.62x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `mem` | `pdflexer-streaming` | 7.25 ms | 297.58 | 52.3 MB | 1/6 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `mem` | `pdflexer` | 7.78 ms | 277.31 | 52.4 MB | 2/6 | 1.07x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `merge-dedup` | `merge` | `mem` | `pdflexer-dedup` | 12.31 ms | 175.36 | 56.4 MB | 3/6 | 1.70x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `rewrite` | `rewrite` | `disk` | `pdflexer` | 14.90 ms | 124.70 | 50.9 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `rewrite` | `rewrite` | `disk` | `pdflexer-lazy` | 15.45 ms | 120.21 | 50.6 MB | 2/4 | 1.04x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `rewrite` | `rewrite` | `mem` | `pdflexer-lazy` | 13.26 ms | 140.03 | 55.7 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `rewrite` | `rewrite` | `mem` | `pdflexer` | 13.41 ms | 138.52 | 56.3 MB | 2/4 | 1.01x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `split-standard` | `split` | `disk` | `pdflexer` | 20.93 ms | 77.05 | 51.0 MB | 1/5 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `split-standard` | `split` | `disk` | `pdflexer-streaming` | 21.10 ms | 76.42 | 51.1 MB | 2/5 | 1.01x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `split-standard` | `split` | `mem` | `pdflexer-streaming` | 18.78 ms | 85.88 | 54.4 MB | 1/5 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `split-standard` | `split` | `mem` | `pdflexer` | 19.14 ms | 84.23 | 52.8 MB | 2/5 | 1.02x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `text` | `disk` | `pdflexer` | 171.33 ms | 23.88 | 83.9 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `text` | `disk` | `pdflexer-structured` | 434.59 ms | 9.41 | 94.4 MB | 4/4 | 2.54x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `text` | `mem` | `pdflexer` | 123.47 ms | 33.13 | 86.3 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `text` | `mem` | `pdflexer-structured` | 368.10 ms | 11.11 | 97.2 MB | 4/4 | 2.98x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `words` | `disk` | `pdflexer` | 222.89 ms | 18.35 | 92.6 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `words` | `disk` | `pdflexer-structured` | 402.33 ms | 10.17 | 94.6 MB | 4/4 | 1.80x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `words` | `mem` | `pdflexer` | 135.64 ms | 30.16 | 92.4 MB | 1/4 | 1.00x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-large` | `words` | `mem` | `pdflexer-structured` | 356.61 ms | 11.47 | 97.5 MB | 3/4 | 2.63x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `text` | `disk` | `pdflexer` | 167.33 ms | 11.31 | 133.3 MB | 2/4 | 1.71x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `text` | `disk` | `pdflexer-structured` | 245.88 ms | 7.70 | 138.1 MB | 3/4 | 2.51x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `text` | `mem` | `pdflexer` | 146.17 ms | 12.95 | 143.8 MB | 2/4 | 1.67x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `text` | `mem` | `pdflexer-structured` | 394.74 ms | 4.79 | 133.1 MB | 4/4 | 4.50x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `words` | `disk` | `pdflexer` | 244.16 ms | 7.75 | 134.8 MB | 2/4 | 2.64x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `words` | `disk` | `pdflexer-structured` | 265.19 ms | 7.14 | 133.3 MB | 4/4 | 2.87x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `words` | `mem` | `pdflexer` | 124.61 ms | 15.19 | 140.9 MB | 2/4 | 1.39x |
| 2026-12-02 | `hardening-2026-12-02-dotnet-win` | `text-standard` | `words` | `mem` | `pdflexer-structured` | 234.32 ms | 8.08 | 142.2 MB | 3/4 | 2.61x |

## Recorded Runs & Diff Commands

### `hardening-2026-12-02-dotnet-win` (2026-12-02)

- **Commit**: `3b59a15` | **Host**: `Windows 10` / `AMD64 Family 25 Model 97 Stepping 2, AuthenticAMD`
- **Notes**: Local Windows .NET 10 steady-state cross-library sweep (PdfLexer, PdfPig, PdfSharp, iTextSharp, PDFiumCore); non-.NET runners skipped locally (use Docker for full cross-ecosystem matrix).
- **Compare new polyglot run against this baseline**:
  ```bash
  python3 benchmarks/record_results.py compare-polyglot --base hardening-2026-12-02-dotnet-win --head benchmarks/results/latest.json --out polyglot-diff.md
  ```

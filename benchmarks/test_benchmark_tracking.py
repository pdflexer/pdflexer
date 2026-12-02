#!/usr/bin/env python3
"""Unit tests for benchmarks/record_results.py and benchmarks/compare_bdn.py."""

from __future__ import annotations

import gzip
import json
import sys
import tempfile
import unittest
from pathlib import Path

BENCH_DIR = Path(__file__).resolve().parent
if str(BENCH_DIR) not in sys.path:
    sys.path.insert(0, str(BENCH_DIR))

import compare_bdn  # noqa: E402
import record_results  # noqa: E402


def _make_bdn_report(
    cpu: str = "AMD Ryzen 9",
    os_ver: str = "Windows 11",
    benchmarks: list[dict] | None = None,
) -> dict:
    if benchmarks is None:
        benchmarks = [
            {
                "Type": "PdfLexer.Benchmarks.Text.TextExtractionBenchmark",
                "Method": "ExtractWords",
                "MethodTitle": "ExtractWords",
                "DisplayInfo": "TextExtractionBenchmark.ExtractWords",
                "Parameters": "File=tracemonkey.pdf",
                "Baseline": False,
                "Statistics": {
                    "Mean": 1_000_000.0,
                    "Median": 990_000.0,
                    "StandardDeviation": 25_000.0,
                    "OriginalValues": [980_000.0, 990_000.0, 1_010_000.0, 1_020_000.0],
                },
                "Memory": {"BytesAllocatedPerOperation": 4096},
                "Measurements": [
                    {"IterationMode": "Workload", "IterationStage": "Pilot", "Operations": 1, "Nanoseconds": 5_000_000.0},
                    {"IterationMode": "Workload", "IterationStage": "Result", "Operations": 2, "Nanoseconds": 1_960_000.0},
                    {"IterationMode": "Workload", "IterationStage": "Result", "Operations": 2, "Nanoseconds": 1_980_000.0},
                    {"IterationMode": "Workload", "IterationStage": "Result", "Operations": 2, "Nanoseconds": 2_020_000.0},
                    {"IterationMode": "Workload", "IterationStage": "Result", "Operations": 2, "Nanoseconds": 2_040_000.0},
                ],
            }
        ]
    return {
        "Title": "TestRun",
        "HostEnvironmentInfo": {
            "OsVersion": os_ver,
            "ProcessorName": cpu,
            "Architecture": "X64",
            "RuntimeVersion": ".NET 10.0.15",
            "IsInContainer": False,
        },
        "Benchmarks": benchmarks,
    }


def _make_polyglot_payload(
    os_name: str = "Windows 11",
    cpu: str = "AMD64",
    lexer_med: float = 5000.0,
    lexer_rss: int = 40_000_000,
    pig_med: float = 15000.0,
) -> dict:
    return {
        "metadata": {
            "timestamp_utc": "2026-12-02T10:00:00Z",
            "git_commit": "abc1234",
            "git_branch": "hardening",
            "os": os_name,
            "arch": "AMD64",
            "cpu": cpu,
            "cpu_count": 16,
            "manifest": str(BENCH_DIR / "corpus.json"),
            "warmup": 1,
            "iters": 5,
        },
        "results": [
            {
                "suite": "text-standard",
                "task": "text",
                "mode": "mem",
                "library": "pdflexer",
                "version": "1.0.0",
                "ecosystem": "dotnet",
                "runtime": ".NET 10.0",
                "input_bytes": 1_000_000,
                "peak_rss_bytes": lexer_rss,
                "summary": {
                    "median_us": lexer_med,
                    "mean_us": lexer_med,
                    "p95_us": lexer_med * 1.1,
                    "mb_per_sec": 200.0,
                    "pages_per_sec": 4000.0,
                },
                "verification": {"pages": 41, "chars": 120000, "words": 0},
            },
            {
                "suite": "text-standard",
                "task": "text",
                "mode": "mem",
                "library": "pdfpig",
                "version": "0.1.16",
                "ecosystem": "dotnet",
                "runtime": ".NET 10.0",
                "input_bytes": 1_000_000,
                "peak_rss_bytes": 80_000_000,
                "summary": {
                    "median_us": pig_med,
                    "mean_us": pig_med,
                    "p95_us": pig_med * 1.1,
                    "mb_per_sec": 66.7,
                    "pages_per_sec": 1333.0,
                },
                "verification": {"pages": 41, "chars": 120000, "words": 0},
            },
        ],
    }


class BenchmarkTrackingTests(unittest.TestCase):
    def test_sanitize_label_rejects_reserved_and_unsafe(self) -> None:
        self.assertEqual(record_results.sanitize_label("v0.1.33-rc1_win"), "v0.1.33-rc1_win")
        for bad in ("", "   ", "latest", "LATEST", "../escape", "a/b", "a\\b", "bad label"):
            with self.assertRaises(ValueError):
                record_results.sanitize_label(bad)

    def test_bdn_internal_record_snapshot_and_compare_bdn(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            hdir = root / "history"
            run1_dir = root / "run1"
            run1_dir.mkdir()
            (run1_dir / "Text-report-full.json").write_text(
                json.dumps(_make_bdn_report()),
                encoding="utf-8",
            )

            # Dry run leaves no files
            rc_dry = record_results.main([
                "record", "--kind", "bdn-internal", "--from", str(run1_dir),
                "--label", "v0.1.0", "--history-dir", str(hdir), "--dry-run",
            ])
            self.assertEqual(rc_dry, 0)
            self.assertFalse((hdir / "bdn-internal.jsonl").exists())

            # Record v0.1.0
            rc = record_results.main([
                "record", "--kind", "bdn-internal", "--from", str(run1_dir),
                "--label", "v0.1.0", "--history-dir", str(hdir),
                "--commit", "111aaaa", "--notes", "Initial | baseline",
            ])
            self.assertEqual(rc, 0)

            snap = hdir / "snapshots" / "bdn-internal" / "v0.1.0.json.gz"
            self.assertTrue(snap.exists())
            with gzip.open(snap, "rt", encoding="utf-8") as fh:
                snap_json = json.load(fh)
            # Pilot measurements stripped, Workload Result kept
            self.assertEqual(len(snap_json["Benchmarks"][0]["Measurements"]), 4)

            # Duplicate label rejected without --overwrite
            rc_dup = record_results.main([
                "record", "--kind", "bdn-internal", "--from", str(run1_dir),
                "--label", "v0.1.0", "--history-dir", str(hdir),
            ])
            self.assertEqual(rc_dup, 1)

            # Compare against 'latest' (identical -> exit 0, p=1.0)
            diff1 = root / "diff1.md"
            rc_self = compare_bdn.main([
                "--kind", "bdn-internal", "--history-dir", str(hdir),
                "--base", "latest", "--head", str(run1_dir),
                "--out", str(diff1), "--fail-on-regression",
            ])
            self.assertEqual(rc_self, 0)
            self.assertIn("1.0000", diff1.read_text(encoding="utf-8"))

            # Slower + different host in run2 -> exit 1 + host mismatch warning
            run2_dir = root / "run2"
            run2_dir.mkdir()
            slower_bench = _make_bdn_report(cpu="Intel Xeon", os_ver="Ubuntu 24.04")["Benchmarks"][0]
            slower_bench["Statistics"]["Mean"] = 2_000_000.0
            slower_bench["Statistics"]["Median"] = 2_000_000.0
            for m in slower_bench["Measurements"]:
                m["Nanoseconds"] *= 2.0
            (run2_dir / "Text-report-full.json").write_text(
                json.dumps(_make_bdn_report(cpu="Intel Xeon", os_ver="Ubuntu 24.04", benchmarks=[slower_bench])),
                encoding="utf-8",
            )

            diff2 = root / "diff2.md"
            rc_reg = compare_bdn.main([
                "--kind", "bdn-internal", "--history-dir", str(hdir),
                "--base", "v0.1.0", "--head", str(run2_dir),
                "--out", str(diff2), "--fail-on-regression",
            ])
            self.assertEqual(rc_reg, 1)
            diff2_txt = diff2.read_text(encoding="utf-8")
            self.assertIn("Host mismatch warning", diff2_txt)
            self.assertIn("**Slower**", diff2_txt)

            # Overwrite updates ledger cleanly
            rc_ow = record_results.main([
                "record", "--kind", "bdn-internal", "--from", str(run2_dir),
                "--label", "v0.1.0", "--history-dir", str(hdir), "--overwrite",
            ])
            self.assertEqual(rc_ow, 0)
            self.assertEqual(len(record_results.load_history(hdir, "bdn-internal")), 1)
            self.assertTrue((hdir / "INTERNAL_PERF.md").exists())

    def test_bdn_compare_ratios_and_markdown(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            hdir = root / "history"
            cdir = root / "cmp"
            cdir.mkdir()

            b_lex = _make_bdn_report()["Benchmarks"][0]
            b_lex["Type"] = "PdfLexer.Benchmarks.Text.TextCompareBenchmark"
            b_lex["Method"] = "ReadTxtPdfLexer"
            b_lex["Baseline"] = True
            b_lex["Statistics"]["Mean"] = 1_000_000.0
            b_lex["Memory"]["BytesAllocatedPerOperation"] = 2048

            b_pig = _make_bdn_report()["Benchmarks"][0]
            b_pig["Type"] = "PdfLexer.Benchmarks.Text.TextCompareBenchmark"
            b_pig["Method"] = "ReadTxtPdfPig"
            b_pig["Baseline"] = False
            b_pig["Statistics"]["Mean"] = 4_000_000.0
            b_pig["Memory"]["BytesAllocatedPerOperation"] = 8192

            (cdir / "Compare-report-full.json").write_text(
                json.dumps(_make_bdn_report(benchmarks=[b_lex, b_pig])),
                encoding="utf-8",
            )

            rc = record_results.main([
                "record", "--kind", "bdn-compare", "--from", str(cdir),
                "--label", "cmp-v1", "--history-dir", str(hdir), "--notes", "Compare test",
            ])
            self.assertEqual(rc, 0)
            entries = record_results.load_history(hdir, "bdn-compare")
            self.assertEqual(len(entries), 1)
            by_m = {b["method"]: b for b in entries[0]["benchmarks"]}
            self.assertEqual(by_m["ReadTxtPdfPig"]["ratio_vs_pdflexer"], 4.0)
            self.assertEqual(by_m["ReadTxtPdfPig"]["alloc_ratio_vs_pdflexer"], 4.0)
            md = (hdir / "DOTNET_COMPARE.md").read_text(encoding="utf-8")
            self.assertIn("4.00x", md)
            self.assertIn("baseline", md)

    def test_polyglot_record_and_compare_polyglot(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            hdir = root / "history"
            p1 = root / "p1.json"
            p1.write_text(json.dumps(_make_polyglot_payload()), encoding="utf-8")

            rc = record_results.main([
                "record", "--kind", "polyglot", "--from", str(p1),
                "--label", "poly-v1", "--history-dir", str(hdir), "--notes", "Win baseline",
            ])
            self.assertEqual(rc, 0)

            snap = hdir / "snapshots" / "polyglot" / "poly-v1.json.gz"
            self.assertTrue(snap.exists())
            with gzip.open(snap, "rt", encoding="utf-8") as fh:
                snap_data = json.load(fh)
            self.assertEqual(snap_data["metadata"]["manifest"], "benchmarks/corpus.json")

            # Candidate slows PdfLexer & changes OS
            p2 = root / "p2.json"
            p2.write_text(
                json.dumps(_make_polyglot_payload(os_name="Linux 6.8", cpu="x86_64", lexer_med=7000.0, lexer_rss=60_000_000)),
                encoding="utf-8",
            )
            diff_out = root / "poly-diff.md"
            rc_cmp = record_results.main([
                "compare-polyglot", "--history-dir", str(hdir),
                "--base", "latest", "--head", str(p2),
                "--out", str(diff_out), "--fail-on-regression",
            ])
            self.assertEqual(rc_cmp, 1)
            diff_txt = diff_out.read_text(encoding="utf-8")
            self.assertIn("Host mismatch warning", diff_txt)
            self.assertIn("Slower", diff_txt)
            self.assertIn("RSS REGRESSION", diff_txt)

            # Record second entry and verify trend table
            rc2 = record_results.main([
                "record", "--kind", "polyglot", "--from", str(p2),
                "--label", "poly-v2", "--history-dir", str(hdir),
            ])
            self.assertEqual(rc2, 0)
            md = (hdir / "POLYGLOT_COMPARE.md").read_text(encoding="utf-8")
            self.assertIn("poly-v1", md)
            self.assertIn("poly-v2", md)
            self.assertIn("PdfLexer Longitudinal Trend", md)


if __name__ == "__main__":
    unittest.main()

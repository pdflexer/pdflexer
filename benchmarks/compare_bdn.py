#!/usr/bin/env python3
"""
Compare two BenchmarkDotNet `*-report-full.json` directories/files (base vs head)
using statistical significance testing (Mann-Whitney U / Welch t-test) on
per-iteration workload measurements and exact managed allocation ratio checks.

Also supports exporting BenchmarkDotNet JSON results to github-action-benchmark's
`customSmallerIsBetter` JSON format for latency and managed allocations.
"""

from __future__ import annotations

import argparse
import glob
import gzip
import json
import math
import os
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple


@dataclass
class BenchEntry:
    key: str
    title: str
    samples_ns: List[float]
    mean_ns: float
    median_ns: float
    stddev_ns: float
    allocated_bytes: Optional[float]
    source_file: str


def find_bdn_json_files(target: str) -> List[Path]:
    p = Path(target)
    if p.is_file():
        return [p]
    if not p.exists():
        raise FileNotFoundError(f"Benchmark JSON path does not exist: {target}")
    matches = sorted(p.rglob("*-report-full.json"))
    if not matches:
        # Fallback if a directory contains generic .json or .json.gz files
        matches = sorted(p.rglob("*.json"))
    if not matches:
        matches = sorted(p.rglob("*.json.gz"))
    return matches


def resolve_bdn_target(target: str, history_dir: Optional[str], kind: str) -> str:
    if Path(target).exists():
        return target
    if not history_dir:
        return target

    hdir = Path(history_dir)
    key = target.strip()
    ledger = hdir / f"{kind}.jsonl"

    if key.lower() == "latest":
        if ledger.exists():
            entries = [
                json.loads(line)
                for line in ledger.read_text(encoding="utf-8").splitlines()
                if line.strip()
            ]
            for entry in reversed(entries):
                snap = entry.get("snapshot_path")
                if snap:
                    cand = hdir / snap
                    if cand.exists():
                        return str(cand)
        return target

    for cand in (
        hdir / "snapshots" / kind / f"{key}.json.gz",
        hdir / "snapshots" / kind / key,
    ):
        if cand.exists():
            return str(cand)

    if ledger.exists():
        entries = [
            json.loads(line)
            for line in ledger.read_text(encoding="utf-8").splitlines()
            if line.strip()
        ]
        for entry in reversed(entries):
            if str(entry.get("label", "")).lower() == key.lower() and entry.get("snapshot_path"):
                cand = hdir / entry["snapshot_path"]
                if cand.exists():
                    return str(cand)

    return target


def benchmark_key(b: Dict[str, Any]) -> str:
    type_name = b.get("Type") or ""
    method = b.get("Method") or b.get("MethodTitle") or b.get("DisplayInfo") or "Unknown"
    params = (b.get("Parameters") or "").strip()
    base = f"{type_name}.{method}" if type_name else method
    return f"{base}[{params}]" if params else base


def extract_workload_samples_ns(b: Dict[str, Any]) -> List[float]:
    measurements = b.get("Measurements") or []
    result_samples: List[float] = []
    actual_samples: List[float] = []
    for m in measurements:
        if m.get("IterationMode") != "Workload":
            continue
        ops = m.get("Operations") or 1
        ns = m.get("Nanoseconds")
        if ns is None or ops <= 0:
            continue
        per_op = float(ns) / float(ops)
        stage = m.get("IterationStage")
        if stage == "Result":
            result_samples.append(per_op)
        elif stage == "Actual":
            actual_samples.append(per_op)
    if result_samples:
        return result_samples
    if actual_samples:
        return actual_samples
    stats = b.get("Statistics") or {}
    orig = stats.get("OriginalValues")
    if isinstance(orig, list) and orig:
        return [float(x) for x in orig]
    mean = stats.get("Mean")
    return [float(mean)] if mean is not None else []


def load_bdn_directory(target: str) -> Tuple[Dict[str, BenchEntry], Dict[str, Any]]:
    files = find_bdn_json_files(target)
    if not files:
        raise FileNotFoundError(f"No BenchmarkDotNet JSON report files found under: {target}")

    entries: Dict[str, BenchEntry] = {}
    host_info: Dict[str, Any] = {}
    for file_path in files:
        if file_path.suffix.lower() == ".gz":
            with gzip.open(file_path, "rt", encoding="utf-8") as fh:
                data = json.load(fh)
        else:
            with file_path.open("r", encoding="utf-8") as fh:
                data = json.load(fh)
        if not host_info and isinstance(data.get("HostEnvironmentInfo"), dict):
            host_info = data["HostEnvironmentInfo"]
        for b in data.get("Benchmarks") or []:
            key = benchmark_key(b)
            samples = extract_workload_samples_ns(b)
            stats = b.get("Statistics") or {}
            mean_ns = float(stats["Mean"]) if stats.get("Mean") is not None else (
                sum(samples) / len(samples) if samples else float("nan")
            )
            median_ns = float(stats["Median"]) if stats.get("Median") is not None else (
                median(samples) if samples else float("nan")
            )
            stddev_ns = float(stats["StandardDeviation"]) if stats.get("StandardDeviation") is not None else (
                stddev(samples) if len(samples) > 1 else 0.0
            )
            mem = b.get("Memory") or {}
            alloc = mem.get("BytesAllocatedPerOperation")
            alloc_val = float(alloc) if alloc is not None else None
            entries[key] = BenchEntry(
                key=key,
                title=b.get("DisplayInfo") or key,
                samples_ns=samples,
                mean_ns=mean_ns,
                median_ns=median_ns,
                stddev_ns=stddev_ns,
                allocated_bytes=alloc_val,
                source_file=str(file_path),
            )
    return entries, host_info


def mean(xs: Sequence[float]) -> float:
    return sum(xs) / len(xs) if xs else float("nan")


def median(xs: Sequence[float]) -> float:
    if not xs:
        return float("nan")
    s = sorted(xs)
    n = len(s)
    mid = n // 2
    if n % 2 == 1:
        return s[mid]
    return 0.5 * (s[mid - 1] + s[mid])


def variance(xs: Sequence[float]) -> float:
    if len(xs) < 2:
        return 0.0
    m = mean(xs)
    return sum((x - m) ** 2 for x in xs) / (len(xs) - 1)


def stddev(xs: Sequence[float]) -> float:
    return math.sqrt(variance(xs))


def mann_whitney_u_pvalue(xs: Sequence[float], ys: Sequence[float]) -> Optional[float]:
    n1, n2 = len(xs), len(ys)
    if n1 == 0 or n2 == 0:
        return None

    combined: List[Tuple[float, int]] = [(v, 0) for v in xs] + [(v, 1) for v in ys]
    combined.sort(key=lambda t: t[0])

    ranks = [0.0] * len(combined)
    tie_correction_sum = 0.0
    i = 0
    while i < len(combined):
        j = i + 1
        while j < len(combined) and combined[j][0] == combined[i][0]:
            j += 1
        avg_rank = 0.5 * ((i + 1) + j)
        for k in range(i, j):
            ranks[k] = avg_rank
        t = j - i
        if t > 1:
            tie_correction_sum += t * t * t - t
        i = j

    r1 = sum(ranks[idx] for idx, (_, grp) in enumerate(combined) if grp == 0)
    u1 = r1 - n1 * (n1 + 1) / 2.0
    u2 = n1 * n2 - u1
    u = min(u1, u2)

    n = n1 + n2
    if n <= 1:
        return 1.0
    mu = n1 * n2 / 2.0
    sigma_sq = (n1 * n2 / 12.0) * ((n + 1.0) - tie_correction_sum / (n * (n - 1.0)))
    if sigma_sq <= 0.0:
        return 1.0
    sigma = math.sqrt(sigma_sq)
    # Continuity correction
    z = (abs(u - mu) - 0.5) / sigma if abs(u - mu) > 0.5 else 0.0
    return max(0.0, min(1.0, math.erfc(z / math.sqrt(2.0))))


def _betacf(a: float, b: float, x: float) -> float:
    max_iter = 200
    eps = 3.0e-12
    fpmin = 1.0e-30
    qab = a + b
    qap = a + 1.0
    qam = a - 1.0
    c = 1.0
    d = 1.0 - qab * x / qap
    if abs(d) < fpmin:
        d = fpmin
    d = 1.0 / d
    h = d
    for m in range(1, max_iter + 1):
        m2 = 2 * m
        aa = m * (b - m) * x / ((qam + m2) * (a + m2))
        d = 1.0 + aa * d
        if abs(d) < fpmin:
            d = fpmin
        c = 1.0 + aa / c
        if abs(c) < fpmin:
            c = fpmin
        d = 1.0 / d
        h *= d * c
        aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2))
        d = 1.0 + aa * d
        if abs(d) < fpmin:
            d = fpmin
        c = 1.0 + aa / c
        if abs(c) < fpmin:
            c = fpmin
        d = 1.0 / d
        delta = d * c
        h *= delta
        if abs(delta - 1.0) < eps:
            break
    return h


def _betainc(a: float, b: float, x: float) -> float:
    if x <= 0.0:
        return 0.0
    if x >= 1.0:
        return 1.0
    bt = math.exp(
        math.lgamma(a + b) - math.lgamma(a) - math.lgamma(b) + a * math.log(x) + b * math.log(1.0 - x)
    )
    if x < (a + 1.0) / (a + b + 2.0):
        return bt * _betacf(a, b, x) / a
    return 1.0 - bt * _betacf(b, a, 1.0 - x) / b


def welch_t_pvalue(xs: Sequence[float], ys: Sequence[float]) -> Optional[float]:
    n1, n2 = len(xs), len(ys)
    if n1 < 2 or n2 < 2:
        return None
    v1 = variance(xs)
    v2 = variance(ys)
    se1 = v1 / n1
    se2 = v2 / n2
    se_sum = se1 + se2
    if se_sum <= 0.0:
        return 1.0 if mean(xs) == mean(ys) else 0.0
    t_stat = abs(mean(xs) - mean(ys)) / math.sqrt(se_sum)
    df_num = se_sum * se_sum
    df_den = (se1 * se1) / (n1 - 1) + (se2 * se2) / (n2 - 1)
    if df_den <= 0.0:
        return 1.0
    df = df_num / df_den
    x = df / (df + t_stat * t_stat)
    p = _betainc(0.5 * df, 0.5, x)
    return max(0.0, min(1.0, p))


def format_time_ns(ns: float) -> str:
    if math.isnan(ns):
        return "NA"
    if ns < 1_000.0:
        return f"{ns:.2f} ns"
    if ns < 1_000_000.0:
        return f"{ns / 1_000.0:.2f} µs"
    if ns < 1_000_000_000.0:
        return f"{ns / 1_000_000.0:.2f} ms"
    return f"{ns / 1_000_000_000.0:.3f} s"


def format_bytes(b: Optional[float]) -> str:
    if b is None or math.isnan(b):
        return "NA"
    if b == 0:
        return "0 B"
    if b < 1024.0:
        return f"{b:.0f} B"
    if b < 1024.0 * 1024.0:
        return f"{b / 1024.0:.2f} KB"
    return f"{b / (1024.0 * 1024.0):.2f} MB"


def format_pct(pct: Optional[float]) -> str:
    if pct is None or math.isnan(pct):
        return "NA"
    sign = "+" if pct > 0 else ""
    return f"{sign}{pct:.2f}%"


def compare_entries(
    base_map: Dict[str, BenchEntry],
    head_map: Dict[str, BenchEntry],
    alpha: float,
    min_effect_pct: float,
    alloc_threshold_pct: float,
) -> List[Dict[str, Any]]:
    all_keys = sorted(set(base_map.keys()) | set(head_map.keys()))
    rows: List[Dict[str, Any]] = []

    for key in all_keys:
        base = base_map.get(key)
        head = head_map.get(key)
        if base is None or head is None:
            rows.append(
                {
                    "key": key,
                    "status": "Added" if base is None else "Removed",
                    "base_mean_ns": base.mean_ns if base else None,
                    "head_mean_ns": head.mean_ns if head else None,
                    "lat_pct": None,
                    "p_value": None,
                    "lat_verdict": "Added" if base is None else "Removed",
                    "base_alloc_b": base.allocated_bytes if base else None,
                    "head_alloc_b": head.allocated_bytes if head else None,
                    "alloc_pct": None,
                    "alloc_verdict": "N/A",
                    "n_base": len(base.samples_ns) if base else 0,
                    "n_head": len(head.samples_ns) if head else 0,
                }
            )
            continue

        b_mean = base.mean_ns
        h_mean = head.mean_ns
        lat_pct = ((h_mean - b_mean) / b_mean * 100.0) if b_mean > 0 else 0.0

        n_b = len(base.samples_ns)
        n_h = len(head.samples_ns)
        if n_b >= 4 and n_h >= 4:
            p_val = mann_whitney_u_pvalue(base.samples_ns, head.samples_ns)
            test_name = "MWU"
        elif n_b >= 2 and n_h >= 2:
            p_val = welch_t_pvalue(base.samples_ns, head.samples_ns)
            test_name = "Welch"
        else:
            p_val = None
            test_name = "LowN"

        if n_b >= 3 and n_h >= 3 and p_val is not None:
            if abs(lat_pct) >= min_effect_pct and p_val < alpha:
                lat_verdict = "Faster" if lat_pct < 0 else "Slower"
            else:
                lat_verdict = "Same"
        else:
            if abs(lat_pct) >= min_effect_pct:
                lat_verdict = ("Faster*" if lat_pct < 0 else "Slower*") + f" (n={min(n_b, n_h)})"
            else:
                lat_verdict = f"Same (n={min(n_b, n_h)})"

        b_alloc = base.allocated_bytes
        h_alloc = head.allocated_bytes
        if b_alloc is None or h_alloc is None:
            alloc_pct = None
            alloc_verdict = "NA"
        elif b_alloc == 0 and h_alloc == 0:
            alloc_pct = 0.0
            alloc_verdict = "Same"
        elif b_alloc == 0 and h_alloc > 0:
            alloc_pct = float("inf")
            alloc_verdict = "REGRESSION"
        else:
            alloc_pct = (h_alloc - b_alloc) / b_alloc * 100.0
            if alloc_pct > alloc_threshold_pct:
                alloc_verdict = "REGRESSION"
            elif alloc_pct < -alloc_threshold_pct:
                alloc_verdict = "Improved"
            else:
                alloc_verdict = "Same"

        rows.append(
            {
                "key": key,
                "status": "Compared",
                "base_mean_ns": b_mean,
                "head_mean_ns": h_mean,
                "lat_pct": lat_pct,
                "p_value": p_val,
                "test_name": test_name,
                "lat_verdict": lat_verdict,
                "base_alloc_b": b_alloc,
                "head_alloc_b": h_alloc,
                "alloc_pct": alloc_pct,
                "alloc_verdict": alloc_verdict,
                "n_base": n_b,
                "n_head": n_h,
            }
        )

    return rows


def render_markdown(
    rows: List[Dict[str, Any]],
    base_host: Dict[str, Any],
    head_host: Dict[str, Any],
    alpha: float,
    min_effect_pct: float,
    alloc_threshold_pct: float,
) -> str:
    compared = [r for r in rows if r["status"] == "Compared"]
    faster = sum(1 for r in compared if r["lat_verdict"] == "Faster")
    slower = sum(1 for r in compared if r["lat_verdict"] == "Slower")
    same = sum(1 for r in compared if r["lat_verdict"].startswith("Same"))
    alloc_reg = sum(1 for r in compared if r["alloc_verdict"] == "REGRESSION")

    lines = [
        "<!-- pdflexer-benchmark-diff -->",
        "## PdfLexer BenchmarkDiff Summary",
        "",
        f"- **Compared**: {len(compared)} | **Faster**: {faster} | **Slower**: {slower} | **Same**: {same} | **Alloc Regressions (>{alloc_threshold_pct:.1f}%)**: {alloc_reg}",
        f"- **Thresholds**: `alpha={alpha}`, `min_effect={min_effect_pct:.1f}%`, `alloc_regression>{alloc_threshold_pct:.1f}%`",
    ]
    if base_host or head_host:
        b_rt = base_host.get("RuntimeVersion", "unknown")
        h_rt = head_host.get("RuntimeVersion", "unknown")
        lines.append(f"- **Runtime**: Base `{b_rt}` vs Head `{h_rt}`")
        b_cpu = (base_host.get("ProcessorName") or "").strip()
        h_cpu = (head_host.get("ProcessorName") or "").strip()
        b_os = (base_host.get("OsVersion") or "").strip()
        h_os = (head_host.get("OsVersion") or "").strip()
        if b_cpu or h_cpu or b_os or h_os:
            lines.append(f"- **Host**: Base `{b_cpu or 'unknown'} / {b_os or 'unknown'}` vs Head `{h_cpu or 'unknown'} / {h_os or 'unknown'}`")
        cpu_mismatch = bool(b_cpu and h_cpu and b_cpu != h_cpu)
        os_mismatch = bool(b_os and h_os and b_os != h_os)
        if cpu_mismatch or os_mismatch:
            lines.append("")
            lines.append(
                f"> **Host mismatch warning**: Base and Head ran on different hardware/OS "
                f"(`{b_cpu or 'unknown'} / {b_os or 'unknown'}` vs `{h_cpu or 'unknown'} / {h_os or 'unknown'}`). "
                f"Managed allocations remain directly comparable; treat latency deltas as directional only."
            )
    lines.append("")
    lines.append(
        "| Benchmark | Base Mean | Head Mean | Latency Δ | p-value | Verdict | Base Alloc | Head Alloc | Alloc Δ | Alloc Status |"
    )
    lines.append(
        "| --- | ---: | ---: | ---: | ---: | :---: | ---: | ---: | ---: | :---: |"
    )

    for r in rows:
        b_mean_s = format_time_ns(r["base_mean_ns"]) if r["base_mean_ns"] is not None else "—"
        h_mean_s = format_time_ns(r["head_mean_ns"]) if r["head_mean_ns"] is not None else "—"
        lat_d = format_pct(r["lat_pct"]) if r["lat_pct"] is not None else "—"
        p_s = f"{r['p_value']:.4f}" if r["p_value"] is not None else "n/a"
        b_alloc_s = format_bytes(r["base_alloc_b"]) if r["base_alloc_b"] is not None else "—"
        h_alloc_s = format_bytes(r["head_alloc_b"]) if r["head_alloc_b"] is not None else "—"
        if r["alloc_pct"] is None:
            alloc_d = "—"
        elif math.isinf(r["alloc_pct"]):
            alloc_d = "+inf%"
        else:
            alloc_d = format_pct(r["alloc_pct"])

        verdict = r["lat_verdict"]
        if verdict == "Slower":
            verdict = "**Slower**"
        elif verdict == "Faster":
            verdict = "**Faster**"
        alloc_status = r["alloc_verdict"]
        if alloc_status == "REGRESSION":
            alloc_status = "**REGRESSION**"

        lines.append(
            f"| `{r['key']}` | {b_mean_s} | {h_mean_s} | {lat_d} | {p_s} | {verdict} | {b_alloc_s} | {h_alloc_s} | {alloc_d} | {alloc_status} |"
        )

    lines.append("")
    if any(r["lat_verdict"].endswith(")") and "*" in r["lat_verdict"] for r in rows):
        lines.append("> `*` Low sample count (`n < 3`, e.g. `--profile smoke`); statistical significance requires `n >= 3`.")
        lines.append("")
    return "\n".join(lines)


def export_ghab(entries: Dict[str, BenchEntry], latency_path: Optional[str], alloc_path: Optional[str]) -> None:
    if latency_path:
        payload = [
            {
                "name": e.key,
                "unit": "us",
                "value": round(e.mean_ns / 1_000.0, 4),
                "range": f"± {round(e.stddev_ns / 1_000.0, 4)} us",
            }
            for e in sorted(entries.values(), key=lambda x: x.key)
            if not math.isnan(e.mean_ns)
        ]
        Path(latency_path).parent.mkdir(parents=True, exist_ok=True)
        Path(latency_path).write_text(json.dumps(payload, indent=2), encoding="utf-8")

    if alloc_path:
        payload = [
            {
                "name": e.key,
                "unit": "B",
                "value": round(e.allocated_bytes, 2),
            }
            for e in sorted(entries.values(), key=lambda x: x.key)
            if e.allocated_bytes is not None and not math.isnan(e.allocated_bytes)
        ]
        Path(alloc_path).parent.mkdir(parents=True, exist_ok=True)
        Path(alloc_path).write_text(json.dumps(payload, indent=2), encoding="utf-8")


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Diff BenchmarkDotNet *-report-full.json results or export GHAB metrics.")
    parser.add_argument("--base", help="Base BenchmarkDotNet artifacts/results directory, *-report-full.json(.gz), recorded label, or 'latest'.")
    parser.add_argument("--head", required=True, help="Head BenchmarkDotNet artifacts/results directory, *-report-full.json(.gz), recorded label, or 'latest'.")
    parser.add_argument("--history-dir", default=str(Path(__file__).resolve().parent / "history"), help="Benchmark history directory for resolving labels/'latest'.")
    parser.add_argument("--kind", choices=["bdn-internal", "bdn-compare"], default="bdn-internal", help="Benchmark ledger kind for resolving labels/'latest'.")
    parser.add_argument("--out", help="Optional Markdown output path.")
    parser.add_argument("--json-out", help="Optional structured JSON diff output path.")
    parser.add_argument("--alpha", type=float, default=0.05, help="Significance threshold (default: 0.05).")
    parser.add_argument("--min-effect-pct", type=float, default=3.0, help="Minimum latency change %% to classify Faster/Slower (default: 3.0).")
    parser.add_argument("--alloc-threshold-pct", type=float, default=2.0, help="Allocation regression threshold %% (default: 2.0).")
    parser.add_argument("--fail-on-regression", action="store_true", help="Exit 1 if any Slower or allocation regression is detected.")
    parser.add_argument("--export-ghab-latency", help="Export head latency metrics to github-action-benchmark customSmallerIsBetter JSON.")
    parser.add_argument("--export-ghab-alloc", help="Export head managed allocation metrics to github-action-benchmark customSmallerIsBetter JSON.")
    args = parser.parse_args(argv)

    head_resolved = resolve_bdn_target(args.head, args.history_dir, args.kind)
    head_map, head_host = load_bdn_directory(head_resolved)

    if args.export_ghab_latency or args.export_ghab_alloc:
        export_ghab(head_map, args.export_ghab_latency, args.export_ghab_alloc)
        if not args.base:
            return 0

    if not args.base:
        parser.error("--base is required unless only --export-ghab-* is specified.")

    base_resolved = resolve_bdn_target(args.base, args.history_dir, args.kind)
    base_map, base_host = load_bdn_directory(base_resolved)
    rows = compare_entries(base_map, head_map, args.alpha, args.min_effect_pct, args.alloc_threshold_pct)
    md = render_markdown(rows, base_host, head_host, args.alpha, args.min_effect_pct, args.alloc_threshold_pct)

    print(md)

    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(md, encoding="utf-8")

    if args.json_out:
        json_path = Path(args.json_out)
        json_path.parent.mkdir(parents=True, exist_ok=True)
        json_path.write_text(json.dumps({"rows": rows}, indent=2), encoding="utf-8")

    if args.fail_on_regression:
        has_reg = any(
            r["lat_verdict"] == "Slower" or r["alloc_verdict"] == "REGRESSION"
            for r in rows
        )
        if has_reg:
            return 1

    return 0


if __name__ == "__main__":
    sys.exit(main())

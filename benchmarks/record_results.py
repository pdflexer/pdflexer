#!/usr/bin/env python3
"""
Record and compare formal longitudinal performance baselines across all three
PdfLexer benchmark layers:

- bdn-internal : BenchmarkDotNet Internal suite (--anyCategories Internal)
- bdn-compare  : BenchmarkDotNet cross-library .NET suite (--anyCategories Compare)
- polyglot     : Cross-ecosystem polyglot suite (benchmarks/run.py JSON output)

Outputs tracked ledgers (<history-dir>/<kind>.jsonl), portable compressed
snapshots (<history-dir>/snapshots/<kind>/<label>.json.gz), and auto-generated
Markdown reports (INTERNAL_PERF.md, DOTNET_COMPARE.md, POLYGLOT_COMPARE.md).
"""

from __future__ import annotations

import argparse
import datetime as dt
import gzip
import json
import math
import os
import re
import statistics
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent
DEFAULT_HISTORY_DIR = SCRIPT_DIR / "history"
KINDS = ("bdn-internal", "bdn-compare", "polyglot")

if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import compare_bdn  # noqa: E402


MARKDOWN_NAMES = {
    "bdn-internal": "INTERNAL_PERF.md",
    "bdn-compare": "DOTNET_COMPARE.md",
    "polyglot": "POLYGLOT_COMPARE.md",
}


def sanitize_label(label: str) -> str:
    trimmed = (label or "").strip()
    if not trimmed:
        raise ValueError("Benchmark history label cannot be empty.")
    if trimmed.lower() == "latest":
        raise ValueError("Label 'latest' is reserved.")
    if ".." in trimmed or "/" in trimmed or "\\" in trimmed:
        raise ValueError(f"Label '{trimmed}' cannot contain path separators or '..'.")
    for ch in trimmed:
        if not (ch.isascii() and (ch.isalnum() or ch in "._-")):
            raise ValueError(
                f"Label '{trimmed}' contains invalid character '{ch}'. "
                "Allowed: ASCII letters, digits, '.', '_', '-'."
            )
    return trimmed


def get_git_info() -> Tuple[Optional[str], Optional[str]]:
    def _run(args: Sequence[str]) -> Optional[str]:
        try:
            res = subprocess.run(
                list(args),
                cwd=str(REPO_ROOT),
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                timeout=10,
            )
            if res.returncode == 0:
                val = res.stdout.strip()
                return val or None
        except Exception:
            return None
        return None

    sha = _run(["git", "rev-parse", "--short", "HEAD"])
    br = _run(["git", "rev-parse", "--abbrev-ref", "HEAD"])
    if br == "HEAD":
        br = None
    return sha, br


def read_csproj_packages(csproj_path: Path) -> Dict[str, str]:
    packages: Dict[str, str] = {}
    if not csproj_path.exists():
        return packages
    try:
        tree = ET.parse(csproj_path)
        for elem in tree.getroot().iter("PackageReference"):
            name = elem.attrib.get("Include")
            ver = elem.attrib.get("Version")
            if name and ver:
                packages[name] = ver
    except Exception:
        pass
    return packages


def load_history(history_dir: Path, kind: str) -> List[Dict[str, Any]]:
    ledger = history_dir / f"{kind}.jsonl"
    if not ledger.exists():
        return []
    entries: List[Dict[str, Any]] = []
    for line in ledger.read_text(encoding="utf-8").splitlines():
        if line.strip():
            entries.append(json.loads(line))
    return entries


def save_history(history_dir: Path, kind: str, entries: List[Dict[str, Any]]) -> Path:
    history_dir.mkdir(parents=True, exist_ok=True)
    ledger = history_dir / f"{kind}.jsonl"
    content = "\n".join(json.dumps(e, separators=(",", ":"), ensure_ascii=False) for e in entries)
    if content:
        content += "\n"
    ledger.write_text(content, encoding="utf-8")
    return ledger


def resolve_snapshot(history_dir: Path, kind: str, ref: str) -> Path:
    candidate = Path(ref)
    if candidate.is_file():
        return candidate
    if candidate.is_dir():
        if kind == "polyglot":
            latest = candidate / "latest.json"
            if latest.exists():
                return latest
            matches = sorted(candidate.glob("polyglot-*.json"))
            if matches:
                return matches[-1]
            gz = sorted(candidate.glob("*.json.gz"))
            if gz:
                return gz[-1]
        else:
            for name in ("summary.json", "summary.json.gz"):
                p = candidate / name
                if p.exists():
                    return p
            files = compare_bdn.find_bdn_json_files(str(candidate))
            if files:
                return files[0]
        raise FileNotFoundError(f"No {kind} JSON report found inside directory: {ref}")

    key = ref.strip()
    entries = load_history(history_dir, kind)
    if key.lower() == "latest":
        for entry in reversed(entries):
            snap = entry.get("snapshot_path")
            if snap:
                p = history_dir / snap
                if p.exists():
                    return p
        raise FileNotFoundError(f"No recorded {kind} snapshot found in {history_dir / (kind + '.jsonl')}.")

    for cand in (
        history_dir / "snapshots" / kind / f"{key}.json.gz",
        history_dir / "snapshots" / kind / key,
    ):
        if cand.exists():
            return cand

    for entry in reversed(entries):
        if str(entry.get("label", "")).lower() == key.lower() and entry.get("snapshot_path"):
            p = history_dir / entry["snapshot_path"]
            if p.exists():
                return p

    raise FileNotFoundError(f"Unable to resolve {kind} baseline '{ref}' (checked path and {history_dir}).")


def _load_json_or_gz(path: Path) -> Dict[str, Any]:
    if path.suffix.lower() == ".gz":
        with gzip.open(path, "rt", encoding="utf-8") as fh:
            return json.load(fh)
    return json.loads(path.read_text(encoding="utf-8"))


def _write_json_gz(path: Path, payload: Dict[str, Any]) -> int:
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = json.dumps(payload, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    with gzip.open(path, "wb", compresslevel=9) as gz:
        gz.write(raw)
    return path.stat().st_size


def _make_host_tag(os_name: str, cpu_name: str) -> str:
    os_low = os_name.lower()
    if "windows" in os_low:
        os_tok = "win"
    elif "linux" in os_low or "ubuntu" in os_low:
        os_tok = "linux"
    elif "darwin" in os_low or "mac" in os_low:
        os_tok = "macos"
    else:
        os_tok = re.sub(r"[^a-z0-9]+", "-", os_low).strip("-") or "host"
    cpu_clean = re.sub(r"[^A-Za-z0-9]+", "-", cpu_name).strip("-").lower()
    cpu_short = "-".join([p for p in cpu_clean.split("-") if p][:4]) or "cpu"
    return f"{os_tok}-{cpu_short}"


def _format_pct_delta(base_val: Optional[float], head_val: Optional[float]) -> str:
    if base_val is None or head_val is None or math.isnan(base_val) or math.isnan(head_val):
        return "—"
    if base_val == 0 and head_val == 0:
        return "0.0%"
    if base_val <= 0:
        return "—"
    pct = (head_val - base_val) / base_val * 100.0
    sign = "+" if pct > 0 else ""
    return f"{sign}{pct:.1f}%"


def _md_cell(val: Any) -> str:
    return str(val if val is not None else "").replace("\r", " ").replace("\n", " ").replace("|", "\\|")


def _extract_bdn_records(source: str) -> Tuple[Dict[str, Any], Dict[str, Any], List[Dict[str, Any]]]:
    files = compare_bdn.find_bdn_json_files(source)
    if not files:
        raise FileNotFoundError(f"No BenchmarkDotNet JSON files found under: {source}")

    host_raw: Dict[str, Any] = {}
    title = ""
    portable_benchmarks: List[Dict[str, Any]] = []
    summaries_by_key: Dict[str, Dict[str, Any]] = {}

    for fp in files:
        data = _load_json_or_gz(fp)
        if not host_raw and isinstance(data.get("HostEnvironmentInfo"), dict):
            host_raw = dict(data["HostEnvironmentInfo"])
        if not title and data.get("Title"):
            title = str(data["Title"])

        for b in data.get("Benchmarks") or []:
            key = compare_bdn.benchmark_key(b)
            samples = compare_bdn.extract_workload_samples_ns(b)
            stats = b.get("Statistics") or {}
            mean_ns = float(stats["Mean"]) if stats.get("Mean") is not None else (
                sum(samples) / len(samples) if samples else float("nan")
            )
            median_ns = float(stats["Median"]) if stats.get("Median") is not None else (
                statistics.median(samples) if samples else float("nan")
            )
            stddev_ns = float(stats["StandardDeviation"]) if stats.get("StandardDeviation") is not None else (
                statistics.stdev(samples) if len(samples) > 1 else 0.0
            )
            mem = b.get("Memory") or {}
            alloc = mem.get("BytesAllocatedPerOperation")
            alloc_val = float(alloc) if alloc is not None else None

            filtered_measurements = [
                {
                    "IterationMode": m.get("IterationMode"),
                    "IterationStage": m.get("IterationStage"),
                    "Operations": m.get("Operations", 1),
                    "Nanoseconds": m.get("Nanoseconds"),
                }
                for m in (b.get("Measurements") or [])
                if m.get("IterationMode") == "Workload"
                and m.get("IterationStage") in ("Result", "Actual")
                and m.get("Nanoseconds") is not None
            ]

            compact_bench = {
                "Type": b.get("Type") or "",
                "Method": b.get("Method") or "",
                "MethodTitle": b.get("MethodTitle") or b.get("Method") or "",
                "DisplayInfo": b.get("DisplayInfo") or key,
                "Parameters": (b.get("Parameters") or "").strip(),
                "Baseline": bool(b.get("Baseline", False)),
                "Statistics": {
                    "Mean": None if math.isnan(mean_ns) else mean_ns,
                    "Median": None if math.isnan(median_ns) else median_ns,
                    "StandardDeviation": None if math.isnan(stddev_ns) else stddev_ns,
                    "OriginalValues": list(stats.get("OriginalValues") or samples),
                },
                "Memory": {
                    "BytesAllocatedPerOperation": alloc_val,
                },
                "Measurements": filtered_measurements,
            }

            if key in summaries_by_key:
                # Replace earlier entry on duplicate key
                portable_benchmarks = [x for x in portable_benchmarks if compare_bdn.benchmark_key(x) != key]
            portable_benchmarks.append(compact_bench)

            summaries_by_key[key] = {
                "key": key,
                "type": b.get("Type") or "",
                "method": b.get("Method") or b.get("MethodTitle") or key,
                "parameters": (b.get("Parameters") or "").strip(),
                "is_baseline": bool(b.get("Baseline", False)),
                "mean_ns": None if math.isnan(mean_ns) else round(mean_ns, 3),
                "median_ns": None if math.isnan(median_ns) else round(median_ns, 3),
                "stddev_ns": None if math.isnan(stddev_ns) else round(stddev_ns, 3),
                "allocated_bytes": None if alloc_val is None or math.isnan(alloc_val) else round(alloc_val, 2),
                "samples": len(samples),
            }

    if not summaries_by_key:
        raise ValueError(f"Zero benchmarks extracted from '{source}'.")

    # Sort deterministically by key
    ordered_keys = sorted(summaries_by_key.keys())
    summaries = [summaries_by_key[k] for k in ordered_keys]

    os_str = str(host_raw.get("OsVersion") or "").strip()
    cpu_str = str(host_raw.get("ProcessorName") or "").strip()
    arch_str = str(host_raw.get("Architecture") or "").strip()
    rt_str = str(host_raw.get("RuntimeVersion") or "").strip()
    is_docker = bool(host_raw.get("IsInContainer", False))

    host_meta = {
        "os": os_str or "unknown",
        "cpu": cpu_str or "unknown",
        "arch": arch_str or "unknown",
        "runtime": rt_str or "unknown",
        "is_docker": is_docker,
        "host_tag": _make_host_tag(os_str or "unknown", cpu_str or "unknown"),
    }

    snapshot_payload = {
        "Title": title or "PdfLexer.Benchmarks",
        "HostEnvironmentInfo": host_raw,
        "Benchmarks": portable_benchmarks,
    }

    return host_meta, snapshot_payload, summaries


def _annotate_bdn_compare_ratios(benchmarks: List[Dict[str, Any]]) -> None:
    groups: Dict[Tuple[str, str], List[Dict[str, Any]]] = {}
    for b in benchmarks:
        groups.setdefault((b["type"], b["parameters"]), []).append(b)

    for items in groups.values():
        baseline_item = next((x for x in items if x.get("is_baseline")), None)
        if baseline_item is None:
            baseline_item = next(
                (
                    x for x in items
                    if "pdflexer" in x["method"].lower()
                    and "streaming" not in x["method"].lower()
                    and "lazy" not in x["method"].lower()
                ),
                None,
            )
        if baseline_item is None:
            baseline_item = next((x for x in items if "pdflexer" in x["method"].lower()), None)

        if baseline_item is None:
            continue

        baseline_item["is_baseline"] = True
        base_mean = baseline_item.get("mean_ns")
        base_alloc = baseline_item.get("allocated_bytes")

        for x in items:
            m = x.get("mean_ns")
            if base_mean and base_mean > 0 and m is not None:
                x["ratio_vs_pdflexer"] = round(m / base_mean, 3)
            else:
                x["ratio_vs_pdflexer"] = None

            a = x.get("allocated_bytes")
            if base_alloc is not None and a is not None:
                if base_alloc == 0 and a == 0:
                    x["alloc_ratio_vs_pdflexer"] = 1.0
                elif base_alloc > 0:
                    x["alloc_ratio_vs_pdflexer"] = round(a / base_alloc, 3)
                else:
                    x["alloc_ratio_vs_pdflexer"] = None
            else:
                x["alloc_ratio_vs_pdflexer"] = None


def _infer_bdn_profile(summaries: List[Dict[str, Any]]) -> str:
    counts = sorted(int(s.get("samples") or 0) for s in summaries if int(s.get("samples") or 0) > 0)
    if not counts:
        return "ci"
    med = statistics.median(counts)
    if med <= 1:
        return "smoke"
    if med <= 12:
        return "ci"
    return "full"


def _annotate_polyglot_results(results: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    groups: Dict[Tuple[str, str, str], List[Dict[str, Any]]] = {}
    for r in results:
        groups.setdefault((r["suite"], r["task"], r["mode"]), []).append(r)

    compact_rows: List[Dict[str, Any]] = []
    for (suite, task, mode) in sorted(groups.keys()):
        items = sorted(groups[(suite, task, mode)], key=lambda x: x["summary"]["median_us"])
        fastest = items[0]["summary"]["median_us"] if items else 0.0
        lexer_item = next((x for x in items if x["library"].lower() == "pdflexer"), None)
        lexer_med = lexer_item["summary"]["median_us"] if lexer_item else None

        for rank, it in enumerate(items, start=1):
            s = it["summary"]
            med = float(s["median_us"])
            rel_fast = round(med / fastest, 3) if fastest > 0 else 1.0
            rel_lexer = round(med / lexer_med, 3) if lexer_med and lexer_med > 0 else None
            compact_rows.append({
                "suite": suite,
                "task": task,
                "mode": mode,
                "library": it["library"],
                "version": it.get("version", ""),
                "ecosystem": it.get("ecosystem", ""),
                "runtime": it.get("runtime", ""),
                "rank": rank,
                "group_size": len(items),
                "median_us": round(med, 3),
                "mean_us": round(float(s["mean_us"]), 3),
                "p95_us": round(float(s["p95_us"]), 3),
                "mb_per_sec": round(float(s.get("mb_per_sec", 0.0)), 2),
                "pages_per_sec": round(float(s.get("pages_per_sec", 0.0)), 2),
                "peak_rss_bytes": it.get("peak_rss_bytes"),
                "ratio_vs_fastest": rel_fast,
                "ratio_vs_pdflexer": rel_lexer,
                "flags": list(it.get("flags") or []),
            })
    return compact_rows


def _normalize_polyglot_snapshot(raw: Dict[str, Any], commit: Optional[str], branch: Optional[str]) -> Dict[str, Any]:
    clone = json.loads(json.dumps(raw))
    meta = clone.setdefault("metadata", {})
    if commit and not meta.get("git_commit"):
        meta["git_commit"] = commit
    if commit:
        meta["git_commit"] = commit
    if branch:
        meta["git_branch"] = branch
    manifest_str = str(meta.get("manifest") or "")
    if manifest_str:
        try:
            rel = Path(manifest_str).resolve().relative_to(REPO_ROOT.resolve())
            meta["manifest"] = str(rel).replace("\\", "/")
        except Exception:
            if manifest_str.endswith("corpus.json"):
                meta["manifest"] = "benchmarks/corpus.json"
    return clone


def _build_bdn_markdown(kind: str, entries: List[Dict[str, Any]]) -> str:
    is_compare = kind == "bdn-compare"
    title = (
        "# PdfLexer Cross-Library .NET Benchmark History"
        if is_compare
        else "# PdfLexer Internal BenchmarkDotNet History"
    )
    ledger_name = f"{kind}.jsonl"
    lines = [
        title,
        "",
        f"_Auto-generated from [`{ledger_name}`]({ledger_name}) by `benchmarks/record_results.py`. Do not edit manually._",
        "",
        "> **Hardware Comparability Note**: Latency (`Mean`/`Median`) is host- and CPU-dependent, whereas **Allocated Bytes** and **relative competitor ratios (`vs PdfLexer`)** are generally comparable across builds and runners. `compare_bdn.py` flags host mismatches automatically.",
        "",
        "## Run Overview",
        "",
        "| Date (UTC) | Label | Commit | Profile | Benchmarks | Runtime / OS | CPU | Snapshot | Notes |",
        "| --- | --- | --- | --- | ---: | --- | --- | --- | --- |",
    ]

    ordered = list(reversed(entries))
    for e in ordered:
        date_s = str(e.get("run_timestamp_utc") or e.get("recorded_at_utc") or "")[:10]
        commit_s = f"`{e['git_commit']}`" if e.get("git_commit") else "-"
        host = e.get("host") or {}
        rt_os = f"{host.get('runtime', 'unknown')} / {host.get('os', 'unknown')}"
        snap = e.get("snapshot_path")
        snap_s = f"[`.json.gz`]({snap})" if snap else "-"
        notes_s = _md_cell(e.get("notes") or "")
        lines.append(
            f"| {date_s} | `{_md_cell(e['label'])}` | {commit_s} | `{_md_cell(e.get('profile', 'ci'))}` | "
            f"{len(e.get('benchmarks') or [])} | `{_md_cell(rt_os)}` | `{_md_cell(host.get('cpu', 'unknown'))}` | "
            f"{snap_s} | {notes_s} |"
        )
    lines.append("")

    latest = ordered[0]
    prev = ordered[1] if len(ordered) > 1 else None
    prev_map = {b["key"]: b for b in (prev.get("benchmarks") or [])} if prev else {}

    if is_compare:
        lines.append(f"## Latest Cross-Library .NET Comparison (`{latest['label']}`)")
        lines.append("")
        pkgs = latest.get("packages") or {}
        if pkgs:
            pkg_str = ", ".join(f"`{k}` {v}" for k, v in sorted(pkgs.items()))
            lines.append(f"- **Competitor Packages**: {pkg_str}")
            lines.append("")

        groups: Dict[Tuple[str, str], List[Dict[str, Any]]] = {}
        for b in latest.get("benchmarks") or []:
            groups.setdefault((b["type"], b["parameters"]), []).append(b)

        for (btype, params) in sorted(groups.keys()):
            short_type = btype.split(".")[-1] if btype else "Benchmarks"
            hdr = f"### `{short_type}`" + (f" (`{params}`)" if params else "")
            lines.append(hdr)
            lines.append("")
            lines.append("| Method | Mean | Median | Allocated | vs PdfLexer | Alloc vs PdfLexer | Mean Δ vs Prev |")
            lines.append("| --- | ---: | ---: | ---: | ---: | ---: | ---: |")
            items = sorted(groups[(btype, params)], key=lambda x: (x.get("mean_ns") is None, x.get("mean_ns") or 0.0))
            for b in items:
                mean_s = compare_bdn.format_time_ns(b["mean_ns"]) if b.get("mean_ns") is not None else "NA"
                med_s = compare_bdn.format_time_ns(b["median_ns"]) if b.get("median_ns") is not None else "NA"
                alloc_s = compare_bdn.format_bytes(b.get("allocated_bytes"))
                rel_s = "baseline" if b.get("is_baseline") else (
                    f"{b['ratio_vs_pdflexer']:.2f}x" if b.get("ratio_vs_pdflexer") is not None else "-"
                )
                alloc_rel_s = "baseline" if b.get("is_baseline") else (
                    f"{b['alloc_ratio_vs_pdflexer']:.2f}x" if b.get("alloc_ratio_vs_pdflexer") is not None else "-"
                )
                pb = prev_map.get(b["key"])
                delta_s = _format_pct_delta(pb.get("mean_ns") if pb else None, b.get("mean_ns"))
                lines.append(
                    f"| `{_md_cell(b['method'])}` | {mean_s} | {med_s} | {alloc_s} | {rel_s} | {alloc_rel_s} | {delta_s} |"
                )
            lines.append("")
    else:
        lines.append(f"## Latest Internal Benchmark Results (`{latest['label']}`)")
        lines.append("")
        groups_by_type: Dict[str, List[Dict[str, Any]]] = {}
        for b in latest.get("benchmarks") or []:
            groups_by_type.setdefault(b["type"], []).append(b)

        for btype in sorted(groups_by_type.keys()):
            short_type = btype.split(".")[-1] if btype else "Benchmarks"
            lines.append(f"### `{short_type}`")
            lines.append("")
            lines.append("| Benchmark | Mean | Median | StdDev | Allocated | Samples | Mean Δ vs Prev | Alloc Δ vs Prev |")
            lines.append("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
            for b in groups_by_type[btype]:
                name = b["method"] + (f"[{b['parameters']}]" if b.get("parameters") else "")
                mean_s = compare_bdn.format_time_ns(b["mean_ns"]) if b.get("mean_ns") is not None else "NA"
                med_s = compare_bdn.format_time_ns(b["median_ns"]) if b.get("median_ns") is not None else "NA"
                sd_s = compare_bdn.format_time_ns(b["stddev_ns"]) if b.get("stddev_ns") is not None else "NA"
                alloc_s = compare_bdn.format_bytes(b.get("allocated_bytes"))
                pb = prev_map.get(b["key"])
                lat_d = _format_pct_delta(pb.get("mean_ns") if pb else None, b.get("mean_ns"))
                alloc_d = _format_pct_delta(pb.get("allocated_bytes") if pb else None, b.get("allocated_bytes"))
                lines.append(
                    f"| `{_md_cell(name)}` | {mean_s} | {med_s} | {sd_s} | {alloc_s} | {b.get('samples', 0)} | {lat_d} | {alloc_d} |"
                )
            lines.append("")

    lines.append("## Recorded Runs & Diff Commands")
    lines.append("")
    for e in ordered:
        host = e.get("host") or {}
        lines.append(f"### `{e['label']}` ({str(e.get('run_timestamp_utc') or '')[:10]})")
        lines.append("")
        lines.append(
            f"- **Commit**: `{e.get('git_commit') or 'unknown'}` | **Profile**: `{e.get('profile', 'ci')}` | "
            f"**Host**: `{host.get('cpu', 'unknown')}` / `{host.get('os', 'unknown')}` (`{host.get('runtime', 'unknown')}`)"
        )
        if e.get("notes"):
            lines.append(f"- **Notes**: {e['notes']}")
        if e.get("snapshot_path"):
            lines.append("- **Compare new run against this baseline**:")
            lines.append("  ```bash")
            lines.append(
                f"  python3 benchmarks/compare_bdn.py --kind {kind} --base {e['label']} "
                "--head <new-bdn-results-dir> --out bench-diff.md"
            )
            lines.append("  ```")
        lines.append("")

    return "\n".join(lines)


def _fmt_us(us: Optional[float]) -> str:
    if us is None or math.isnan(us):
        return "NA"
    if us < 1_000.0:
        return f"{us:.1f} µs"
    if us < 1_000_000.0:
        return f"{us / 1_000.0:.2f} ms"
    return f"{us / 1_000_000.0:.3f} s"


def _fmt_rss(b: Optional[int]) -> str:
    if not b or b <= 0:
        return "n/a"
    if b < 1024:
        return f"{b} B"
    if b < 1024 * 1024:
        return f"{b / 1024.0:.1f} KB"
    return f"{b / (1024.0 * 1024.0):.1f} MB"


def _build_polyglot_markdown(entries: List[Dict[str, Any]]) -> str:
    lines = [
        "# PdfLexer Cross-Ecosystem Polyglot Benchmark History",
        "",
        "_Auto-generated from [`polyglot.jsonl`](polyglot.jsonl) by `benchmarks/record_results.py`. Do not edit manually._",
        "",
        "## Run Overview",
        "",
        "| Date (UTC) | Label | Commit | Libraries | Results | Host OS / CPU | Snapshot | Notes |",
        "| --- | --- | --- | --- | ---: | --- | --- | --- |",
    ]

    ordered = list(reversed(entries))
    for e in ordered:
        date_s = str(e.get("run_timestamp_utc") or e.get("recorded_at_utc") or "")[:10]
        commit_s = f"`{e['git_commit']}`" if e.get("git_commit") else "-"
        libs = ", ".join(e.get("libraries") or [])
        host = e.get("host") or {}
        host_s = f"{host.get('os', 'unknown')} / {host.get('cpu', 'unknown')}"
        snap = e.get("snapshot_path")
        snap_s = f"[`.json.gz`]({snap})" if snap else "-"
        lines.append(
            f"| {date_s} | `{_md_cell(e['label'])}` | {commit_s} | `{_md_cell(libs)}` | "
            f"{len(e.get('rows') or [])} | `{_md_cell(host_s)}` | {snap_s} | {_md_cell(e.get('notes') or '')} |"
        )
    lines.append("")

    latest = ordered[0]
    lines.append(f"## Latest Cross-Ecosystem Matrix (`{latest['label']}`)")
    lines.append("")
    groups: Dict[Tuple[str, str, str], List[Dict[str, Any]]] = {}
    for row in latest.get("rows") or []:
        groups.setdefault((row["suite"], row["task"], row["mode"]), []).append(row)

    for (suite, task, mode) in sorted(groups.keys()):
        items = sorted(groups[(suite, task, mode)], key=lambda x: x["median_us"])
        lines.append(f"### `{suite}` — `{task}` (`mode={mode}`)")
        lines.append("")
        lines.append("| Rank | Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | vs Fastest | vs PdfLexer |")
        lines.append("| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
        for r in items:
            vs_lex = "baseline" if r["library"].lower() == "pdflexer" else (
                f"{r['ratio_vs_pdflexer']:.2f}x" if r.get("ratio_vs_pdflexer") is not None else "-"
            )
            lines.append(
                f"| {r.get('rank', '-')} | `{_md_cell(r['library'])}` (`{_md_cell(r.get('version', ''))}`) | "
                f"{_md_cell(r.get('runtime', ''))} | {_fmt_us(r['median_us'])} | {_fmt_us(r['mean_us'])} | "
                f"{_fmt_us(r['p95_us'])} | {r.get('mb_per_sec', 0.0):.2f} | {r.get('pages_per_sec', 0.0):.1f} | "
                f"{_fmt_rss(r.get('peak_rss_bytes'))} | {r.get('ratio_vs_fastest', 1.0):.2f}x | {vs_lex} |"
            )
        lines.append("")

    # Longitudinal PdfLexer trend across recorded runs
    lexer_keys: List[Tuple[str, str, str, str]] = []
    seen_lk = set()
    for e in entries:
        for r in e.get("rows") or []:
            if r["library"].lower().startswith("pdflexer"):
                k = (r["suite"], r["task"], r["mode"], r["library"])
                if k not in seen_lk:
                    seen_lk.add(k)
                    lexer_keys.append(k)

    if lexer_keys:
        lines.append("## PdfLexer Longitudinal Trend")
        lines.append("")
        lines.append("| Date (UTC) | Label | Suite | Task | Mode | Library | Median | MB/s | Peak RSS | Rank | vs Fastest |")
        lines.append("| --- | --- | --- | --- | --- | --- | ---: | ---: | ---: | --- | ---: |")
        for e in ordered:
            date_s = str(e.get("run_timestamp_utc") or "")[:10]
            for r in e.get("rows") or []:
                if not r["library"].lower().startswith("pdflexer"):
                    continue
                lines.append(
                    f"| {date_s} | `{_md_cell(e['label'])}` | `{r['suite']}` | `{r['task']}` | `{r['mode']}` | "
                    f"`{r['library']}` | {_fmt_us(r['median_us'])} | {r.get('mb_per_sec', 0.0):.2f} | "
                    f"{_fmt_rss(r.get('peak_rss_bytes'))} | {r.get('rank', '-')}/{r.get('group_size', '-')} | "
                    f"{r.get('ratio_vs_fastest', 1.0):.2f}x |"
                )
        lines.append("")

    lines.append("## Recorded Runs & Diff Commands")
    lines.append("")
    for e in ordered:
        host = e.get("host") or {}
        lines.append(f"### `{e['label']}` ({str(e.get('run_timestamp_utc') or '')[:10]})")
        lines.append("")
        lines.append(
            f"- **Commit**: `{e.get('git_commit') or 'unknown'}` | "
            f"**Host**: `{host.get('os', 'unknown')}` / `{host.get('cpu', 'unknown')}`"
        )
        if e.get("notes"):
            lines.append(f"- **Notes**: {e['notes']}")
        if e.get("snapshot_path"):
            lines.append("- **Compare new polyglot run against this baseline**:")
            lines.append("  ```bash")
            lines.append(
                f"  python3 benchmarks/record_results.py compare-polyglot --base {e['label']} "
                "--head benchmarks/results/latest.json --out polyglot-diff.md"
            )
            lines.append("  ```")
        lines.append("")

    return "\n".join(lines)


def cmd_record(args: argparse.Namespace) -> int:
    try:
        safe_label = sanitize_label(args.label)
    except ValueError as exc:
        print(str(exc), file=sys.stderr)
        return 2

    history_dir = Path(args.history_dir).resolve()
    entries = load_history(history_dir, args.kind)
    existing_idx = next(
        (i for i, e in enumerate(entries) if str(e.get("label", "")).lower() == safe_label.lower()),
        -1,
    )
    if existing_idx >= 0 and not args.overwrite:
        print(
            f"Label '{safe_label}' already exists in {history_dir / (args.kind + '.jsonl')}. "
            "Pass --overwrite to replace it.",
            file=sys.stderr,
        )
        return 1

    git_sha, git_branch = get_git_info()
    commit_override = args.commit.strip() if args.commit else None
    recorded_at = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    notes = args.notes.strip() if args.notes and args.notes.strip() else None

    snapshot_rel = None if args.no_snapshot else f"snapshots/{args.kind}/{safe_label}.json.gz"

    if args.kind in ("bdn-internal", "bdn-compare"):
        host_meta, snapshot_payload, bench_summaries = _extract_bdn_records(args.source)
        if args.kind == "bdn-compare":
            _annotate_bdn_compare_ratios(bench_summaries)
        profile = (args.profile or "").strip().lower() or _infer_bdn_profile(bench_summaries)
        packages = read_csproj_packages(REPO_ROOT / "util" / "PdfLexer.Benchmarks" / "PdfLexer.Benchmarks.csproj")
        entry: Dict[str, Any] = {
            "schema_version": 1,
            "kind": args.kind,
            "label": safe_label,
            "recorded_at_utc": recorded_at,
            "run_timestamp_utc": recorded_at,
            "git_commit": commit_override or git_sha,
            "git_branch": git_branch,
            "profile": profile,
            "host": host_meta,
            "packages": packages if args.kind == "bdn-compare" else {k: v for k, v in packages.items() if k == "BenchmarkDotNet"},
            "snapshot_path": snapshot_rel,
            "notes": notes,
            "benchmarks": bench_summaries,
        }
    else:
        src_path = resolve_snapshot(history_dir, "polyglot", args.source)
        raw = _load_json_or_gz(src_path)
        meta = raw.get("metadata") or {}
        final_commit = commit_override or meta.get("git_commit") or git_sha
        final_branch = meta.get("git_branch") or git_branch
        snapshot_payload = _normalize_polyglot_snapshot(raw, final_commit, final_branch)
        rows = _annotate_polyglot_results(raw.get("results") or [])
        if not rows:
            print(f"No polyglot benchmark results found in '{src_path}'.", file=sys.stderr)
            return 1
        os_s = str(meta.get("os") or "unknown")
        cpu_s = str(meta.get("cpu") or "unknown")
        host_meta = {
            "os": os_s,
            "cpu": cpu_s,
            "arch": str(meta.get("arch") or "unknown"),
            "cpu_count": int(meta.get("cpu_count") or 0),
            "host_tag": _make_host_tag(os_s, cpu_s),
        }
        libs = sorted({r["library"] for r in rows}, key=str.lower)
        entry = {
            "schema_version": 1,
            "kind": "polyglot",
            "label": safe_label,
            "recorded_at_utc": recorded_at,
            "run_timestamp_utc": str(meta.get("timestamp_utc") or recorded_at),
            "git_commit": final_commit,
            "git_branch": final_branch,
            "warmup": meta.get("warmup"),
            "iters": meta.get("iters"),
            "host": host_meta,
            "libraries": libs,
            "snapshot_path": snapshot_rel,
            "notes": notes,
            "rows": rows,
        }

    if args.dry_run:
        count = len(entry.get("benchmarks") or entry.get("rows") or [])
        print(
            f"[dry-run] Would record {args.kind} '{safe_label}' "
            f"(commit={entry.get('git_commit') or 'unknown'}, items={count}, "
            f"snapshot={snapshot_rel or 'none'}, overwrite={existing_idx >= 0})."
        )
        return 0

    snap_bytes = None
    snap_path: Optional[Path] = None
    if snapshot_rel:
        snap_path = history_dir / snapshot_rel
        snap_bytes = _write_json_gz(snap_path, snapshot_payload)

    if existing_idx >= 0:
        entries[existing_idx] = entry
    else:
        entries.append(entry)

    ledger_path = save_history(history_dir, args.kind, entries)
    md_name = MARKDOWN_NAMES[args.kind]
    md_path = history_dir / md_name
    md_text = (
        _build_polyglot_markdown(entries)
        if args.kind == "polyglot"
        else _build_bdn_markdown(args.kind, entries)
    )
    md_path.write_text(md_text, encoding="utf-8")

    print(f"Recorded '{safe_label}' in {ledger_path}")
    print(f"Updated report at {md_path}")
    if snap_path is not None and snap_bytes is not None:
        print(f"Saved snapshot at {snap_path} ({snap_bytes / 1024.0:.1f} KB)")
    return 0


def cmd_compare_polyglot(args: argparse.Namespace) -> int:
    history_dir = Path(args.history_dir).resolve()
    base_path = resolve_snapshot(history_dir, "polyglot", args.base)
    head_path = resolve_snapshot(history_dir, "polyglot", args.head)

    base_raw = _load_json_or_gz(base_path)
    head_raw = _load_json_or_gz(head_path)

    base_meta = base_raw.get("metadata") or {}
    head_meta = head_raw.get("metadata") or {}

    base_rows = {(r["suite"], r["task"], r["mode"], r["library"]): r for r in _annotate_polyglot_results(base_raw.get("results") or [])}
    head_rows = {(r["suite"], r["task"], r["mode"], r["library"]): r for r in _annotate_polyglot_results(head_raw.get("results") or [])}

    keys = sorted(set(base_rows.keys()) | set(head_rows.keys()))
    if args.only_pdflexer:
        keys = [k for k in keys if k[3].lower().startswith("pdflexer")]

    lines = [
        "# PdfLexer Polyglot Benchmark Comparison",
        "",
        f"- **Base**: `{base_path}` (commit `{base_meta.get('git_commit') or 'unknown'}`, `{base_meta.get('os', 'unknown')}` / `{base_meta.get('cpu', 'unknown')}`)",
        f"- **Head**: `{head_path}` (commit `{head_meta.get('git_commit') or 'unknown'}`, `{head_meta.get('os', 'unknown')}` / `{head_meta.get('cpu', 'unknown')}`)",
        f"- **Thresholds**: latency `>= {args.min_effect_pct:.1f}%`, peak RSS `>= {args.rss_threshold_pct:.1f}%`",
        "",
    ]

    b_os, h_os = (base_meta.get("os") or "").strip(), (head_meta.get("os") or "").strip()
    b_cpu, h_cpu = (base_meta.get("cpu") or "").strip(), (head_meta.get("cpu") or "").strip()
    if (b_os and h_os and b_os != h_os) or (b_cpu and h_cpu and b_cpu != h_cpu):
        lines.append(
            f"> **Host mismatch warning**: Base and Head ran on different hardware/OS "
            f"(`{b_cpu or 'unknown'} / {b_os or 'unknown'}` vs `{h_cpu or 'unknown'} / {h_os or 'unknown'}`). "
            "Treat absolute latency and RSS deltas as directional only."
        )
        lines.append("")

    compared_rows: List[Dict[str, Any]] = []
    for k in keys:
        b = base_rows.get(k)
        h = head_rows.get(k)
        suite, task, mode, lib = k
        if b is None or h is None:
            compared_rows.append({
                "suite": suite, "task": task, "mode": mode, "library": lib,
                "status": "Added" if b is None else "Removed",
                "base_med": b["median_us"] if b else None,
                "head_med": h["median_us"] if h else None,
                "lat_pct": None,
                "verdict": "Added" if b is None else "Removed",
                "base_rss": b.get("peak_rss_bytes") if b else None,
                "head_rss": h.get("peak_rss_bytes") if h else None,
                "rss_pct": None,
                "rss_verdict": "N/A",
                "rel_change": "-",
            })
            continue

        b_med, h_med = b["median_us"], h["median_us"]
        lat_pct = ((h_med - b_med) / b_med * 100.0) if b_med > 0 else 0.0
        if lat_pct <= -args.min_effect_pct:
            verdict = "Faster"
        elif lat_pct >= args.min_effect_pct:
            verdict = "Slower"
        else:
            verdict = "Same"

        b_rss, h_rss = b.get("peak_rss_bytes"), h.get("peak_rss_bytes")
        if b_rss and h_rss and b_rss > 0:
            rss_pct = (h_rss - b_rss) / b_rss * 100.0
            if rss_pct >= args.rss_threshold_pct:
                rss_verdict = "RSS REGRESSION"
            elif rss_pct <= -args.rss_threshold_pct:
                rss_verdict = "RSS Improved"
            else:
                rss_verdict = "Same"
        else:
            rss_pct = None
            rss_verdict = "NA"

        rel_change = f"{b.get('ratio_vs_fastest', 1.0):.2f}x -> {h.get('ratio_vs_fastest', 1.0):.2f}x"
        compared_rows.append({
            "suite": suite, "task": task, "mode": mode, "library": lib,
            "status": "Compared",
            "base_med": b_med, "head_med": h_med, "lat_pct": lat_pct, "verdict": verdict,
            "base_rss": b_rss, "head_rss": h_rss, "rss_pct": rss_pct, "rss_verdict": rss_verdict,
            "rel_change": rel_change,
        })

    pdflexer_rows = [r for r in compared_rows if r["library"].lower().startswith("pdflexer")]
    if pdflexer_rows:
        lines.append("## PdfLexer Delta Summary")
        lines.append("")
        lines.append("| Suite | Task | Mode | Library | Base Median | Head Median | Latency Δ | Verdict | Base RSS | Head RSS | RSS Δ | RSS Status | vs Fastest |")
        lines.append("| --- | --- | --- | --- | ---: | ---: | ---: | :---: | ---: | ---: | ---: | :---: | --- |")
        for r in pdflexer_rows:
            lat_d = f"{'+' if r['lat_pct'] > 0 else ''}{r['lat_pct']:.2f}%" if r["lat_pct"] is not None else "-"
            rss_d = f"{'+' if r['rss_pct'] > 0 else ''}{r['rss_pct']:.2f}%" if r["rss_pct"] is not None else "-"
            lines.append(
                f"| `{r['suite']}` | `{r['task']}` | `{r['mode']}` | `{r['library']}` | "
                f"{_fmt_us(r['base_med'])} | {_fmt_us(r['head_med'])} | {lat_d} | {r['verdict']} | "
                f"{_fmt_rss(r['base_rss'])} | {_fmt_rss(r['head_rss'])} | {rss_d} | {r['rss_verdict']} | {r['rel_change']} |"
            )
        lines.append("")

    if not args.only_pdflexer:
        lines.append("## All Libraries")
        lines.append("")
        lines.append("| Suite | Task | Mode | Library | Base Median | Head Median | Latency Δ | Verdict | Base RSS | Head RSS | RSS Δ | RSS Status | vs Fastest |")
        lines.append("| --- | --- | --- | --- | ---: | ---: | ---: | :---: | ---: | ---: | ---: | :---: | --- |")
        for r in compared_rows:
            lat_d = f"{'+' if r['lat_pct'] > 0 else ''}{r['lat_pct']:.2f}%" if r["lat_pct"] is not None else "-"
            rss_d = f"{'+' if r['rss_pct'] > 0 else ''}{r['rss_pct']:.2f}%" if r["rss_pct"] is not None else "-"
            lines.append(
                f"| `{r['suite']}` | `{r['task']}` | `{r['mode']}` | `{r['library']}` | "
                f"{_fmt_us(r['base_med'])} | {_fmt_us(r['head_med'])} | {lat_d} | {r['verdict']} | "
                f"{_fmt_rss(r['base_rss'])} | {_fmt_rss(r['head_rss'])} | {rss_d} | {r['rss_verdict']} | {r['rel_change']} |"
            )
        lines.append("")

    md = "\n".join(lines)
    print(md)
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(md, encoding="utf-8")

    if args.fail_on_regression:
        has_reg = any(
            r["library"].lower().startswith("pdflexer")
            and (r["verdict"] == "Slower" or r["rss_verdict"] == "RSS REGRESSION")
            for r in compared_rows
        )
        if has_reg:
            return 1
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Record and compare PdfLexer benchmark history across runs.")
    sub = parser.add_subparsers(dest="command", required=True)

    rec = sub.add_parser("record", help="Record a BDN Internal, BDN Compare, or Polyglot benchmark run.")
    rec.add_argument("--kind", required=True, choices=list(KINDS), help="Benchmark layer to record.")
    rec.add_argument("--from", dest="source", required=True, help="Source directory or JSON file.")
    rec.add_argument("--label", required=True, help="Release or milestone label (e.g., v0.1.33-win).")
    rec.add_argument("--history-dir", default=str(DEFAULT_HISTORY_DIR), help="History directory (default: benchmarks/history).")
    rec.add_argument("--notes", help="Optional notes describing run conditions or findings.")
    rec.add_argument("--commit", help="Optional git commit SHA override.")
    rec.add_argument("--profile", help="Optional profile tag (smoke | ci | full).")
    rec.add_argument("--no-snapshot", action="store_true", help="Skip saving compressed snapshot JSON.")
    rec.add_argument("--overwrite", action="store_true", help="Overwrite existing entry with the same --label.")
    rec.add_argument("--dry-run", action="store_true", help="Preview metrics without writing files.")
    rec.set_defaults(func=cmd_record)

    cmp_p = sub.add_parser("compare-polyglot", help="Compare two polyglot JSON runs or recorded labels.")
    cmp_p.add_argument("--base", required=True, help="Baseline polyglot file, dir, recorded label, or 'latest'.")
    cmp_p.add_argument("--head", required=True, help="Candidate polyglot file, dir, recorded label, or 'latest'.")
    cmp_p.add_argument("--history-dir", default=str(DEFAULT_HISTORY_DIR), help="History directory (default: benchmarks/history).")
    cmp_p.add_argument("--out", help="Optional Markdown report path.")
    cmp_p.add_argument("--min-effect-pct", type=float, default=5.0, help="Latency change %% threshold (default: 5.0).")
    cmp_p.add_argument("--rss-threshold-pct", type=float, default=10.0, help="Peak RSS regression %% threshold (default: 10.0).")
    cmp_p.add_argument("--only-pdflexer", action="store_true", help="Show only PdfLexer rows.")
    cmp_p.add_argument("--fail-on-regression", action="store_true", help="Exit 1 if any PdfLexer row regresses in latency or RSS.")
    cmp_p.set_defaults(func=cmd_compare_polyglot)

    return parser


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    sys.exit(main())

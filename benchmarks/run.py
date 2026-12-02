#!/usr/bin/env python3
"""
Cross-ecosystem polyglot benchmark orchestrator for PdfLexer.

Discovers available steady-state runners (.NET, NativeAOT, Python, Go, C++, Node.js)
and optional hyperfine CLI tools, executes selected suites/tasks/modes in isolated
subprocesses for accurate Peak RSS, cross-checks verification metrics, and writes
timestamped JSON + Markdown reports under benchmarks/results/.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import os
import platform
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple


REPO_ROOT = Path(__file__).resolve().parent.parent
BENCH_DIR = REPO_ROOT / "benchmarks"
RUNNERS_DIR = BENCH_DIR / "runners"
RESULTS_DIR = BENCH_DIR / "results"
DEFAULT_MANIFEST = BENCH_DIR / "corpus.json"


def run_cmd(cmd: Sequence[str], cwd: Optional[Path] = None, timeout: int = 300) -> subprocess.CompletedProcess:
    return subprocess.run(
        list(cmd),
        cwd=str(cwd or REPO_ROOT),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
    )


def format_time_us(us: float) -> str:
    if us < 1_000.0:
        return f"{us:.1f} µs"
    if us < 1_000_000.0:
        return f"{us / 1_000.0:.2f} ms"
    return f"{us / 1_000_000.0:.3f} s"


def format_bytes(b: Optional[int]) -> str:
    if not b or b <= 0:
        return "n/a"
    if b < 1024:
        return f"{b} B"
    if b < 1024 * 1024:
        return f"{b / 1024.0:.1f} KB"
    return f"{b / (1024.0 * 1024.0):.1f} MB"


def ascii_bar(ratio: float, width: int = 16) -> str:
    # ratio >= 1.0 where 1.0 is fastest; bar length proportional to relative speed (1 / ratio)
    speed = min(1.0, 1.0 / ratio) if ratio > 0 else 0.0
    filled = max(1, int(round(speed * width)))
    return "█" * filled + "░" * (width - filled)


def ensure_dotnet_runner() -> Tuple[Optional[List[str]], Optional[str]]:
    csproj = RUNNERS_DIR / "dotnet" / "PdfLexer.PolyglotBench.csproj"
    dll = RUNNERS_DIR / "dotnet" / "bin" / "Release" / "net10.0" / "PdfLexer.PolyglotBench.dll"
    if not shutil.which("dotnet"):
        return None, "dotnet SDK not on PATH"

    needs_build = not dll.exists()
    if not needs_build:
        dll_mtime = dll.stat().st_mtime
        src_files = [csproj, RUNNERS_DIR / "dotnet" / "Program.cs"]
        if any(f.exists() and f.stat().st_mtime > dll_mtime for f in src_files):
            needs_build = True

    if needs_build:
        assets = RUNNERS_DIR / "dotnet" / "obj" / "project.assets.json"
        has_release_assets = (
            assets.exists()
            and assets.stat().st_mtime >= csproj.stat().st_mtime
            and "Microsoft.SourceLink.GitHub" in assets.read_text(encoding="utf-8", errors="ignore")
        )
        if not has_release_assets:
            nuget_cache = Path.home() / ".nuget" / "packages"
            restored = False
            if nuget_cache.exists():
                res = run_cmd(["dotnet", "restore", str(csproj), "-p:Configuration=Release", "--source", str(nuget_cache)])
                restored = (res.returncode == 0 and "Microsoft.SourceLink.GitHub" in assets.read_text(encoding="utf-8", errors="ignore")) if assets.exists() else False
            if not restored:
                res = run_cmd(["dotnet", "restore", str(csproj), "-p:Configuration=Release"])
                if res.returncode != 0:
                    return None, f"dotnet restore failed: {(res.stderr or res.stdout).strip()[:200]}"
        res = run_cmd([
            "dotnet", "build", str(csproj),
            "-c", "Release", "--no-restore",
            "--disable-build-servers", "-p:UseSharedCompilation=false", "-m:1",
        ])
        if res.returncode != 0:
            return None, f"dotnet build failed: {(res.stderr or res.stdout).strip()[:200]}"

    return ["dotnet", str(dll)], None


def find_aot_runner() -> Optional[Path]:
    ext = ".exe" if os.name == "nt" else ""
    candidates = [
        RUNNERS_DIR / "dotnet-aot" / "aot-publish" / f"PdfLexer.AotBenchCli{ext}",
        Path(f"/opt/pdflexer-aot/PdfLexer.AotBenchCli{ext}"),
    ]
    for c in candidates:
        if c.exists():
            return c
    return None


def discover_runners(skip_build: bool = False) -> Tuple[List[Dict[str, Any]], List[Dict[str, str]]]:
    available_libs: List[Dict[str, Any]] = []
    skipped: List[Dict[str, str]] = []

    def probe_runner(ecosystem: str, base_cmd: List[str]) -> None:
        res = run_cmd([*base_cmd, "--list-libraries"])
        if res.returncode != 0:
            skipped.append({"ecosystem": ecosystem, "library": "*", "reason": (res.stderr or res.stdout).strip()[:180]})
            return
        try:
            data = json.loads(res.stdout)
        except json.JSONDecodeError as exc:
            skipped.append({"ecosystem": ecosystem, "library": "*", "reason": f"Invalid catalog JSON: {exc}"})
            return
        runtime = data.get("runtime", ecosystem)
        for lib in data.get("libraries", []):
            if lib.get("available", True):
                available_libs.append({
                    "ecosystem": ecosystem,
                    "runtime": runtime,
                    "library": lib["library"],
                    "version": lib.get("version", "unknown"),
                    "tasks": set(lib.get("tasks", [])),
                    "modes": set(lib.get("modes", [])),
                    "base_cmd": base_cmd,
                })
            else:
                skipped.append({
                    "ecosystem": ecosystem,
                    "library": lib.get("library", "?"),
                    "reason": lib.get("reason", "not installed"),
                })

    # 1. .NET steady-state runner
    if skip_build:
        dll = RUNNERS_DIR / "dotnet" / "bin" / "Release" / "net10.0" / "PdfLexer.PolyglotBench.dll"
        if dll.exists() and shutil.which("dotnet"):
            probe_runner("dotnet", ["dotnet", str(dll)])
        else:
            skipped.append({"ecosystem": "dotnet", "library": "*", "reason": "not built (--skip-build)"})
    else:
        dotnet_cmd, err = ensure_dotnet_runner()
        if dotnet_cmd:
            probe_runner("dotnet", dotnet_cmd)
        else:
            skipped.append({"ecosystem": "dotnet", "library": "*", "reason": err or "unavailable"})

    # 2. .NET NativeAOT runner (optional if published)
    aot_bin = find_aot_runner()
    if aot_bin:
        probe_runner("dotnet-aot", [str(aot_bin)])
    else:
        skipped.append({"ecosystem": "dotnet-aot", "library": "pdflexer-aot", "reason": "NativeAOT binary not published (built in Docker or via dotnet publish)"})

    # 3. Python runner
    py_runner = RUNNERS_DIR / "python" / "runner.py"
    if py_runner.exists():
        probe_runner("python", [sys.executable, str(py_runner)])

    # 4. Node.js (pdfjs-dist)
    node_exe = shutil.which("node")
    node_runner = RUNNERS_DIR / "node-pdfjs" / "runner.mjs"
    if node_exe and node_runner.exists():
        probe_runner("node", [node_exe, str(node_runner)])
    else:
        skipped.append({"ecosystem": "node", "library": "pdfjs-dist", "reason": "node not installed"})

    # 5. Go (pdfcpu)
    ext = ".exe" if os.name == "nt" else ""
    go_bin = RUNNERS_DIR / "go-pdfcpu" / f"pdfcpu-runner{ext}"
    if not go_bin.exists() and not skip_build and shutil.which("go"):
        res = run_cmd(["go", "build", "-o", str(go_bin), "."], cwd=RUNNERS_DIR / "go-pdfcpu")
        if res.returncode != 0:
            skipped.append({"ecosystem": "go", "library": "pdfcpu", "reason": f"go build failed: {(res.stderr or res.stdout).strip()[:160]}"})
    if go_bin.exists():
        probe_runner("go", [str(go_bin)])
    else:
        if not shutil.which("go"):
            skipped.append({"ecosystem": "go", "library": "pdfcpu", "reason": "go toolchain not installed"})

    # 6. C++ Poppler
    poppler_bin = RUNNERS_DIR / "cpp-poppler" / f"poppler-runner{ext}"
    if not poppler_bin.exists() and not skip_build and shutil.which("make") and shutil.which("g++"):
        res = run_cmd(["make"], cwd=RUNNERS_DIR / "cpp-poppler")
        if res.returncode != 0:
            skipped.append({"ecosystem": "cpp", "library": "poppler-cpp", "reason": "make failed (libpoppler-cpp-dev missing?)"})
    if poppler_bin.exists():
        probe_runner("cpp", [str(poppler_bin)])
    elif not shutil.which("g++"):
        skipped.append({"ecosystem": "cpp", "library": "poppler-cpp", "reason": "g++/libpoppler-cpp-dev not installed"})

    # 7. C++ QPDF
    qpdf_bin = RUNNERS_DIR / "cpp-qpdf" / f"qpdf-runner{ext}"
    if not qpdf_bin.exists() and not skip_build and shutil.which("make") and shutil.which("g++"):
        res = run_cmd(["make"], cwd=RUNNERS_DIR / "cpp-qpdf")
        if res.returncode != 0:
            skipped.append({"ecosystem": "cpp", "library": "qpdf", "reason": "make failed (libqpdf-dev missing?)"})
    if qpdf_bin.exists():
        probe_runner("cpp", [str(qpdf_bin)])
    elif not shutil.which("g++"):
        skipped.append({"ecosystem": "cpp", "library": "qpdf", "reason": "g++/libqpdf-dev not installed"})

    # 8. Java Apache PDFBox 3.x (requires Java 17+)
    java_exe = shutil.which("java")
    pdfbox_dir = RUNNERS_DIR / "java-pdfbox"
    pdfbox_jar = pdfbox_dir / "target" / "pdfbox-runner.jar"
    if not java_exe:
        skipped.append({"ecosystem": "java", "library": "pdfbox", "reason": "java not installed"})
    else:
        jres = run_cmd([java_exe, "-version"], timeout=15)
        jtxt = (jres.stderr or "") + "\n" + (jres.stdout or "")
        jm = re.search(r'version\s+"(\d+)(?:\.(\d+))?', jtxt)
        jmajor = int(jm.group(1)) if jm else 0
        if jmajor < 17:
            skipped.append({"ecosystem": "java", "library": "pdfbox", "reason": f"Java 17+ required for PDFBox 3.x (found Java {jmajor or 'unknown'})"})
        else:
            if not pdfbox_jar.exists() and not skip_build and shutil.which("mvn"):
                bres = run_cmd(["mvn", "-q", "-DskipTests", "package"], cwd=pdfbox_dir, timeout=300)
                if bres.returncode != 0:
                    skipped.append({"ecosystem": "java", "library": "pdfbox", "reason": f"mvn package failed: {(bres.stderr or bres.stdout).strip()[:160]}"})
            if pdfbox_jar.exists():
                probe_runner("java", [java_exe, "-jar", str(pdfbox_jar)])
            elif not shutil.which("mvn"):
                skipped.append({"ecosystem": "java", "library": "pdfbox", "reason": "pdfbox-runner.jar not built and maven not installed"})

    return available_libs, skipped


def probe_cli_version(tool: str, aot_bin: Optional[Path] = None) -> str:
    try:
        if tool == "pdflexer-aot-cli" and aot_bin:
            res = run_cmd([str(aot_bin), "--list-libraries"], timeout=15)
            if res.returncode == 0:
                data = json.loads(res.stdout)
                libs = data.get("libraries") or []
                if libs and libs[0].get("version"):
                    return str(libs[0]["version"])
        elif tool == "pdftotext":
            res = run_cmd(["pdftotext", "-v"], timeout=15)
            txt = (res.stderr or "") + "\n" + (res.stdout or "")
            m = re.search(r"version\s+([0-9]+(?:\.[0-9]+)+)", txt, re.IGNORECASE)
            if m:
                return m.group(1)
        elif tool == "pdfimages":
            res = run_cmd(["pdfimages", "-v"], timeout=15)
            txt = (res.stderr or "") + "\n" + (res.stdout or "")
            m = re.search(r"version\s+([0-9]+(?:\.[0-9]+)+)", txt, re.IGNORECASE)
            if m:
                return m.group(1)
        elif tool == "qpdf":
            res = run_cmd(["qpdf", "--version"], timeout=15)
            m = re.search(r"version\s+([0-9]+(?:\.[0-9]+)+)", res.stdout or "", re.IGNORECASE)
            if m:
                return m.group(1)
        elif tool == "mutool":
            res = run_cmd(["mutool", "-v"], timeout=15)
            txt = (res.stderr or "") + "\n" + (res.stdout or "")
            m = re.search(r"version\s+([0-9]+(?:\.[0-9]+)+)", txt, re.IGNORECASE)
            if m:
                return m.group(1)
        elif tool == "pdfcpu":
            res = run_cmd(["pdfcpu", "version"], timeout=15)
            txt = (res.stdout or "") + "\n" + (res.stderr or "")
            m = re.search(r"v?([0-9]+\.[0-9]+\.[0-9]+)", txt)
            if m:
                return m.group(1)
    except Exception:
        pass
    return tool


def probe_linux_peak_rss(cmdline: str) -> int:
    time_bin = Path("/usr/bin/time")
    if os.name == "nt" or not time_bin.exists():
        return 0
    try:
        res = run_cmd([str(time_bin), "-v", "sh", "-c", cmdline], timeout=300)
        txt = (res.stderr or "") + "\n" + (res.stdout or "")
        m = re.search(r"Maximum resident set size \(kbytes\):\s*(\d+)", txt)
        if m:
            return int(m.group(1)) * 1024
    except Exception:
        pass
    return 0


def run_cli_hyperfine(
    suite_name: str,
    task: str,
    files: List[Dict[str, Any]],
    repo_root: Path,
    default_root: str,
    corpus_dir: Optional[str],
    warmup: int,
    iters: int,
) -> Tuple[List[Dict[str, Any]], List[Dict[str, str]]]:
    results: List[Dict[str, Any]] = []
    skipped: List[Dict[str, str]] = []

    hyperfine = shutil.which("hyperfine")
    if not hyperfine:
        skipped.append({"ecosystem": "cli", "library": "*", "reason": "hyperfine not installed"})
        return results, skipped

    base_dir = Path(corpus_dir).resolve() if corpus_dir else (repo_root / default_root).resolve()
    resolved_paths: List[Path] = []
    total_bytes = 0
    total_pages = 0
    for f in files:
        fp = (base_dir / f["path"]).resolve()
        if not fp.exists():
            fp = (repo_root / default_root / f["path"]).resolve()
        resolved_paths.append(fp)
        total_bytes += fp.stat().st_size
        total_pages += int(f.get("pages", 0))

    aot_bin = find_aot_runner()
    with tempfile.TemporaryDirectory(prefix="pdflexer-cli-bench-") as tmp_str:
        tmp = Path(tmp_str)
        # (name, version, runtime, cmdline, output_paths, output_dirs)
        commands: List[Tuple[str, str, str, str, List[Path], List[Path]]] = []

        if task in ("text", "words"):
            if aot_bin:
                outs = [tmp / f"aot_{i}.txt" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'"{aot_bin}" cli-text "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("pdflexer-aot-cli", probe_cli_version("pdflexer-aot-cli", aot_bin), "NativeAOT CLI", cmd, outs, []))
            if shutil.which("pdftotext"):
                outs = [tmp / f"poppler_{i}.txt" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'pdftotext "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("pdftotext-cli", probe_cli_version("pdftotext"), "Poppler CLI", cmd, outs, []))
            if shutil.which("mutool"):
                outs = [tmp / f"mutool_{i}.txt" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'mutool draw -F txt -o "{o}" "{p}"' for p, o in zip(resolved_paths, outs))
                commands.append(("mutool-cli", probe_cli_version("mutool"), "MuPDF CLI", cmd, outs, []))
        elif task == "merge":
            in_args = " ".join(f'"{p}"' for p in resolved_paths)
            if aot_bin:
                out_f = tmp / "aot_merge.pdf"
                commands.append(("pdflexer-aot-cli", probe_cli_version("pdflexer-aot-cli", aot_bin), "NativeAOT CLI", f'"{aot_bin}" cli-merge "{out_f}" {in_args}', [out_f], []))
            if shutil.which("qpdf"):
                out_f = tmp / "qpdf_merge.pdf"
                commands.append(("qpdf-cli", probe_cli_version("qpdf"), "qpdf CLI", f'qpdf --empty --pages {in_args} -- "{out_f}"', [out_f], []))
            if shutil.which("mutool"):
                out_f = tmp / "mutool_merge.pdf"
                commands.append(("mutool-cli", probe_cli_version("mutool"), "MuPDF CLI", f'mutool merge -o "{out_f}" {in_args}', [out_f], []))
            if shutil.which("pdfcpu"):
                out_f = tmp / "pdfcpu_merge.pdf"
                commands.append(("pdfcpu-cli", probe_cli_version("pdfcpu"), "pdfcpu CLI", f'pdfcpu merge -q -c disable -m create "{out_f}" {in_args}', [out_f], []))
        elif task == "split":
            if aot_bin:
                dirs = [tmp / f"aot_split_{i}" for i in range(len(resolved_paths))]
                for d in dirs:
                    d.mkdir(exist_ok=True)
                cmd = " && ".join(f'"{aot_bin}" cli-split "{p}" "{d}"' for p, d in zip(resolved_paths, dirs))
                commands.append(("pdflexer-aot-cli", probe_cli_version("pdflexer-aot-cli", aot_bin), "NativeAOT CLI", cmd, [], dirs))
            if shutil.which("qpdf"):
                dirs = [tmp / f"qpdf_split_{i}" for i in range(len(resolved_paths))]
                for d in dirs:
                    d.mkdir(exist_ok=True)
                cmd = " && ".join(f'qpdf --split-pages "{p}" "{d / "page_%d.pdf"}"' for p, d in zip(resolved_paths, dirs))
                commands.append(("qpdf-cli", probe_cli_version("qpdf"), "qpdf CLI", cmd, [], dirs))
            if shutil.which("pdfcpu"):
                dirs = [tmp / f"pdfcpu_split_{i}" for i in range(len(resolved_paths))]
                for d in dirs:
                    d.mkdir(exist_ok=True)
                cmd = " && ".join(f'pdfcpu split -q -c disable -m span "{p}" "{d}" 1' for p, d in zip(resolved_paths, dirs))
                commands.append(("pdfcpu-cli", probe_cli_version("pdfcpu"), "pdfcpu CLI", cmd, [], dirs))
        elif task == "images":
            if shutil.which("pdfimages"):
                dirs = [tmp / f"pdfimages_{i}" for i in range(len(resolved_paths))]
                for d in dirs:
                    d.mkdir(exist_ok=True)
                cmd = " && ".join(f'pdfimages -all "{p}" "{d / "img"}"' for p, d in zip(resolved_paths, dirs))
                commands.append(("pdfimages-cli", probe_cli_version("pdfimages"), "Poppler CLI", cmd, [], dirs))
            if shutil.which("pdfcpu"):
                dirs = [tmp / f"pdfcpu_img_{i}" for i in range(len(resolved_paths))]
                for d in dirs:
                    d.mkdir(exist_ok=True)
                cmd = " && ".join(f'pdfcpu extract -q -c disable -m image "{p}" "{d}"' for p, d in zip(resolved_paths, dirs))
                commands.append(("pdfcpu-cli", probe_cli_version("pdfcpu"), "pdfcpu CLI", cmd, [], dirs))
        elif task == "rewrite":
            if aot_bin:
                outs = [tmp / f"aot_rw_{i}.pdf" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'"{aot_bin}" cli-rewrite "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("pdflexer-aot-cli", probe_cli_version("pdflexer-aot-cli", aot_bin), "NativeAOT CLI", cmd, outs, []))
            if shutil.which("qpdf"):
                outs = [tmp / f"qpdf_rw_{i}.pdf" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'qpdf "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("qpdf-cli", probe_cli_version("qpdf"), "qpdf CLI", cmd, outs, []))
            if shutil.which("mutool"):
                outs = [tmp / f"mutool_rw_{i}.pdf" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'mutool clean "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("mutool-cli", probe_cli_version("mutool"), "MuPDF CLI", cmd, outs, []))
            if shutil.which("pdfcpu"):
                outs = [tmp / f"pdfcpu_rw_{i}.pdf" for i in range(len(resolved_paths))]
                cmd = " && ".join(f'pdfcpu optimize -q -c disable "{p}" "{o}"' for p, o in zip(resolved_paths, outs))
                commands.append(("pdfcpu-cli", probe_cli_version("pdfcpu"), "pdfcpu CLI", cmd, outs, []))
        else:
            return results, skipped

        input_bytes_eff = total_bytes
        pages_eff = total_pages
        files_eff = len(resolved_paths)

        for name, ver, runtime, cmdline, out_files, out_dirs in commands:
            json_out = tmp / f"{name}.json"
            hf_cmd = [
                hyperfine,
                "--warmup", str(warmup),
                "--runs", str(iters),
                "--export-json", str(json_out),
                "-n", name,
                cmdline,
            ]
            res = run_cmd(hf_cmd, timeout=300)
            if res.returncode != 0 or not json_out.exists():
                skipped.append({"ecosystem": "cli", "library": name, "reason": (res.stderr or res.stdout).strip()[:160]})
                continue
            hf_data = json.loads(json_out.read_text(encoding="utf-8"))
            entry = hf_data["results"][0]
            times_us = [float(t) * 1e6 for t in entry.get("times", [])]
            median_us = float(entry["median"]) * 1e6
            mean_us = float(entry["mean"]) * 1e6
            stddev_us = float(entry.get("stddev") or 0.0) * 1e6
            min_us = float(entry["min"]) * 1e6
            max_us = float(entry["max"]) * 1e6
            s = sorted(times_us) if times_us else [median_us]
            p95_idx = min(len(s) - 1, max(0, math.ceil(0.95 * len(s)) - 1))
            sec = median_us / 1e6

            out_bytes = 0
            out_chars = 0
            out_words = 0
            out_images = 0
            for of in out_files:
                if of.exists():
                    out_bytes += of.stat().st_size
                    if task in ("text", "words"):
                        txt = of.read_text(encoding="utf-8", errors="replace")
                        ws = txt.split()
                        out_words += len(ws)
                        out_chars += sum(len(w) for w in ws)
            for od in out_dirs:
                if od.exists():
                    for child in od.iterdir():
                        if child.is_file():
                            out_bytes += child.stat().st_size
                            if task == "images":
                                out_images += 1

            peak_rss = probe_linux_peak_rss(cmdline)
            results.append({
                "schema_version": 1,
                "library": name,
                "version": ver,
                "runtime": runtime,
                "ecosystem": "cli",
                "task": task,
                "suite": suite_name,
                "mode": "cli",
                "input_bytes": input_bytes_eff,
                "input_files": files_eff,
                "iterations_us": [round(x, 3) for x in times_us],
                "summary": {
                    "median_us": round(median_us, 3),
                    "mean_us": round(mean_us, 3),
                    "p95_us": round(s[p95_idx], 3),
                    "stddev_us": round(stddev_us, 3),
                    "min_us": round(min_us, 3),
                    "max_us": round(max_us, 3),
                    "mb_per_sec": round((input_bytes_eff / (1024 * 1024)) / sec, 3) if sec > 0 else 0.0,
                    "pages_per_sec": round(pages_eff / sec, 3) if sec > 0 else 0.0,
                },
                "peak_rss_bytes": peak_rss,
                "verification": {
                    "pages": pages_eff,
                    "chars": out_chars,
                    "words": out_words,
                    "images": out_images,
                    "output_bytes": out_bytes,
                    "checksum": "",
                },
            })

    return results, skipped


def verify_results(results: List[Dict[str, Any]], manifest_pages_by_suite: Dict[str, int]) -> List[Dict[str, Any]]:
    anomalies: List[Dict[str, Any]] = []
    groups: Dict[Tuple[str, str, str], List[Dict[str, Any]]] = {}
    for r in results:
        groups.setdefault((r["suite"], r["task"], r["mode"]), []).append(r)

    for (suite, task, mode), items in groups.items():
        expected_pages = manifest_pages_by_suite.get(suite, 0)
        for item in items:
            v = item["verification"]
            if mode != "cli" and expected_pages > 0 and v.get("pages") != expected_pages:
                item.setdefault("flags", []).append("PAGE_MISMATCH")
                anomalies.append({
                    "suite": suite, "task": task, "mode": mode, "library": item["library"],
                    "flag": "PAGE_MISMATCH",
                    "detail": f"Expected {expected_pages} pages, got {v.get('pages')}",
                })

            if task in ("text", "words") and (v.get("chars", 0) <= 0 or v.get("words", 0) <= 0):
                item.setdefault("flags", []).append("ZERO_OUTPUT")
                anomalies.append({
                    "suite": suite, "task": task, "mode": mode, "library": item["library"],
                    "flag": "ZERO_OUTPUT",
                    "detail": f"chars={v.get('chars')}, words={v.get('words')}",
                })

            if task in ("merge", "split", "rewrite") and v.get("output_bytes", 0) <= 0:
                item.setdefault("flags", []).append("ZERO_OUTPUT")
                anomalies.append({
                    "suite": suite, "task": task, "mode": mode, "library": item["library"],
                    "flag": "ZERO_OUTPUT",
                    "detail": "output_bytes == 0",
                })

            if task == "images" and (v.get("images", 0) <= 0 or v.get("output_bytes", 0) <= 0):
                item.setdefault("flags", []).append("ZERO_OUTPUT")
                anomalies.append({
                    "suite": suite, "task": task, "mode": mode, "library": item["library"],
                    "flag": "ZERO_OUTPUT",
                    "detail": f"images={v.get('images', 0)}, output_bytes={v.get('output_bytes', 0)}",
                })

        if mode != "cli" and task in ("text", "words"):
            non_zero_chars = [x["verification"]["chars"] for x in items if x["verification"].get("chars", 0) > 0]
            if len(non_zero_chars) >= 2:
                med_chars = statistics.median(non_zero_chars)
                for item in items:
                    c = item["verification"].get("chars", 0)
                    if med_chars > 0 and abs(c - med_chars) / med_chars > 0.25:
                        item.setdefault("flags", []).append("CHAR_DELTA")
                        anomalies.append({
                            "suite": suite, "task": task, "mode": mode, "library": item["library"],
                            "flag": "CHAR_DELTA",
                            "detail": f"chars={c} differs >25% from group median {int(med_chars)}",
                        })

    return anomalies


def get_git_metadata() -> Tuple[Optional[str], Optional[str]]:
    sha_res = run_cmd(["git", "rev-parse", "--short", "HEAD"])
    sha = sha_res.stdout.strip() if sha_res.returncode == 0 and sha_res.stdout.strip() else None
    br_res = run_cmd(["git", "rev-parse", "--abbrev-ref", "HEAD"])
    branch_raw = br_res.stdout.strip() if br_res.returncode == 0 else ""
    branch = branch_raw if branch_raw and branch_raw != "HEAD" else None
    return sha, branch


def get_text_extraction_kind(library: str, task: str) -> str:
    lib = library.lower()
    if task == "text":
        if lib in ("pdflexer", "pdflexer-aot", "pdfpig"):
            return "Raw glyph stream"
        return "Layout / reading order"
    if lib in ("pdflexer", "pdflexer-aot"):
        return "Word-segmented"
    return "Spatial / layout words"


def render_markdown(
    metadata: Dict[str, Any],
    available_libs: List[Dict[str, Any]],
    skipped: List[Dict[str, str]],
    results: List[Dict[str, Any]],
    failures: List[Dict[str, str]],
    anomalies: List[Dict[str, Any]],
) -> str:
    lines = [
        "# PdfLexer Cross-Ecosystem Polyglot Benchmark Report",
        "",
        f"- **Timestamp (UTC)**: {metadata['timestamp_utc']}",
    ]
    if metadata.get("git_commit"):
        branch_part = f" (`{metadata['git_branch']}`)" if metadata.get("git_branch") else ""
        lines.append(f"- **Git**: `{metadata['git_commit']}`{branch_part}")
    lines.extend([
        f"- **Host OS**: `{metadata['os']}` ({metadata['arch']})",
        f"- **CPU**: `{metadata['cpu']}` ({metadata['cpu_count']} logical cores)",
        f"- **Manifest**: `{metadata['manifest']}` | **Warmup**: {metadata['warmup']} | **Iterations**: {metadata['iters']}",
        "",
        "## Executed vs Skipped Runners",
        "",
        f"- **Available Libraries ({len(available_libs)})**: " +
        (", ".join(f"`{x['library']}` ({x['ecosystem']} {x['version']})" for x in available_libs) or "none"),
    ])
    if skipped:
        lines.append("- **Skipped / Unavailable**:")
        for s in skipped:
            lines.append(f"  - `{s['ecosystem']}` / `{s['library']}`: {s['reason']}")
    lines.append("")

    groups: Dict[Tuple[str, str, str], List[Dict[str, Any]]] = {}
    for r in results:
        groups.setdefault((r["suite"], r["task"], r["mode"]), []).append(r)

    has_text_tables = False
    for (suite, task, mode) in sorted(groups.keys()):
        items = sorted(groups[(suite, task, mode)], key=lambda x: x["summary"]["median_us"])
        fastest = items[0]["summary"]["median_us"]
        in_mb = items[0]["input_bytes"] / (1024.0 * 1024.0)
        pages = items[0]["verification"].get("pages", 0)
        is_text_task = task in ("text", "words")
        if is_text_task:
            has_text_tables = True
        lines.append(f"### Suite `{suite}` — Task `{task}` (`mode={mode}`, {in_mb:.2f} MB, {pages} pages)")
        lines.append("")
        if is_text_task:
            lines.append("| Library | Extraction Kind | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | Rel | Speed Bar | Verification |")
            lines.append("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |")
        else:
            lines.append("| Library | Runtime | Median | Mean | P95 | MB/s | Pages/s | Peak RSS | Rel | Speed Bar | Verification |")
            lines.append("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |")
        for it in items:
            s = it["summary"]
            v = it["verification"]
            rel = (s["median_us"] / fastest) if fastest > 0 else 1.0
            bar = ascii_bar(rel)
            if is_text_task:
                ver_str = f"{v.get('pages', 0)}p / {v.get('chars', 0)}c / {v.get('words', 0)}w"
            elif task == "images":
                ver_str = f"{v.get('images', 0)} imgs / {format_bytes(v.get('output_bytes', 0))}" + (" (CLI)" if mode == "cli" else "")
            else:
                in_b = it["input_bytes"]
                out_b = v.get("output_bytes", 0)
                ratio_s = f" ({out_b / in_b:.2f}x in)" if in_b > 0 and out_b > 0 else ""
                ver_str = f"{v.get('pages', 0)}p / {format_bytes(out_b)}{ratio_s}" + (" (CLI)" if mode == "cli" else "")
            flags = it.get("flags") or []
            if flags:
                ver_str += " [" + ",".join(flags) + "]"
            if is_text_task:
                kind = get_text_extraction_kind(it["library"], task)
                lines.append(
                    f"| `{it['library']}` (`{it['version']}`) | {kind} | {it['runtime']} | {format_time_us(s['median_us'])} | "
                    f"{format_time_us(s['mean_us'])} | {format_time_us(s['p95_us'])} | {s['mb_per_sec']:.2f} | "
                    f"{s['pages_per_sec']:.1f} | {format_bytes(it.get('peak_rss_bytes'))} | {rel:.2f}x | `{bar}` | {ver_str} |"
                )
            else:
                lines.append(
                    f"| `{it['library']}` (`{it['version']}`) | {it['runtime']} | {format_time_us(s['median_us'])} | "
                    f"{format_time_us(s['mean_us'])} | {format_time_us(s['p95_us'])} | {s['mb_per_sec']:.2f} | "
                    f"{s['pages_per_sec']:.1f} | {format_bytes(it.get('peak_rss_bytes'))} | {rel:.2f}x | `{bar}` | {ver_str} |"
                )
        lines.append("")

    if has_text_tables:
        lines.append("> **Text Extraction Kind**: *Raw glyph stream* reads decoded PDF glyphs in content-stream order without spatial sorting/layout reconstruction; *Word-segmented* groups adjacent glyphs into words; *Spatial / layout* performs geometric line/reading-order layout reconstruction or word bounding-box segmentation.")
        lines.append("")

    if anomalies:
        lines.append("## Verification Anomalies")
        lines.append("")
        lines.append("| Suite | Task | Mode | Library | Flag | Detail |")
        lines.append("| --- | --- | --- | --- | --- | --- |")
        for a in anomalies:
            lines.append(f"| `{a['suite']}` | `{a['task']}` | `{a['mode']}` | `{a['library']}` | **{a['flag']}** | {a['detail']} |")
        lines.append("")
    else:
        lines.append("## Verification")
        lines.append("")
        lines.append("All executed verification checks passed (page counts, non-zero output, and cross-library text consistency within threshold).")
        lines.append("")

    if failures:
        lines.append("## Execution Failures")
        lines.append("")
        for f in failures:
            lines.append(f"- `{f['suite']}` / `{f['task']}` / `{f['mode']}` / `{f['library']}`: {f['error']}")
        lines.append("")

    return "\n".join(lines)


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Orchestrate cross-ecosystem PDF benchmarks.")
    parser.add_argument("--manifest", default=str(DEFAULT_MANIFEST), help="Path to corpus.json.")
    parser.add_argument("--suites", default="text-standard,merge-batch,split-standard", help="Comma-separated suite names (or 'all').")
    parser.add_argument("--tasks", default="text,words,merge,split", help="Comma-separated tasks.")
    parser.add_argument("--modes", default="mem,disk", help="Comma-separated modes (mem,disk,cli).")
    parser.add_argument("--libraries", default="", help="Optional comma-separated library filter.")
    parser.add_argument("--warmup", type=int, default=1, help="Warmup iterations per run.")
    parser.add_argument("--iters", type=int, default=5, help="Measured iterations per run.")
    parser.add_argument("--corpus-dir", default="", help="Optional external corpus directory override.")
    parser.add_argument("--skip-build", action="store_true", help="Do not auto-build runners.")
    parser.add_argument("--require-all", action="store_true", help="Fail if any expected runner is unavailable.")
    args = parser.parse_args(argv)

    manifest_path = Path(args.manifest).resolve()
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    suites_dict = manifest["suites"]

    requested_suites = list(suites_dict.keys()) if args.suites.strip().lower() == "all" else [
        s.strip() for s in args.suites.split(",") if s.strip()
    ]
    requested_tasks = [t.strip().lower() for t in args.tasks.split(",") if t.strip()]
    requested_modes = [m.strip().lower() for m in args.modes.split(",") if m.strip()]
    lib_filter = {x.strip().lower() for x in args.libraries.split(",") if x.strip()}

    available_libs, skipped = discover_runners(skip_build=args.skip_build)
    if args.require_all and skipped:
        print("Required runners missing:", json.dumps(skipped, indent=2), file=sys.stderr)
        return 2

    results: List[Dict[str, Any]] = []
    failures: List[Dict[str, str]] = []
    manifest_pages_by_suite = {
        sname: sum(int(f.get("pages", 0)) for f in sinfo["files"])
        for sname, sinfo in suites_dict.items()
    }

    for suite_name in requested_suites:
        if suite_name not in suites_dict:
            print(f"Warning: suite '{suite_name}' not in manifest; skipping.", file=sys.stderr)
            continue
        suite_info = suites_dict[suite_name]
        suite_tasks = [t for t in suite_info.get("tasks", []) if t in requested_tasks]

        for task in suite_tasks:
            for mode in requested_modes:
                if mode == "cli":
                    cli_res, cli_skip = run_cli_hyperfine(
                        suite_name, task, suite_info["files"], REPO_ROOT,
                        manifest.get("default_root", "test/pdfs/pdfjs"),
                        args.corpus_dir or None, args.warmup, args.iters,
                    )
                    results.extend(cli_res)
                    skipped.extend(cli_skip)
                    continue

                for lib in available_libs:
                    if lib_filter and lib["library"].lower() not in lib_filter:
                        continue
                    if task not in lib["tasks"] or mode not in lib["modes"]:
                        continue

                    cmd = [
                        *lib["base_cmd"],
                        "--task", task,
                        "--manifest", str(manifest_path),
                        "--suite", suite_name,
                        "--warmup", str(args.warmup),
                        "--iters", str(args.iters),
                        "--mode", mode,
                        "--library", lib["library"],
                    ]
                    if args.corpus_dir:
                        cmd += ["--corpus-dir", args.corpus_dir]

                    print(f"Running [{suite_name}] {task} ({mode}) -> {lib['library']}...", flush=True)
                    res = run_cmd(cmd, timeout=300)
                    if res.returncode != 0:
                        failures.append({
                            "suite": suite_name, "task": task, "mode": mode, "library": lib["library"],
                            "error": (res.stderr or res.stdout).strip()[:240],
                        })
                        continue
                    try:
                        # Last non-empty line in case runtime emitted warnings
                        json_line = [ln for ln in res.stdout.splitlines() if ln.strip().startswith("{")][-1]
                        parsed = json.loads(json_line)
                        results.append(parsed)
                    except Exception as exc:
                        failures.append({
                            "suite": suite_name, "task": task, "mode": mode, "library": lib["library"],
                            "error": f"Failed to parse JSON output ({exc}): {res.stdout[:200]}",
                        })

    anomalies = verify_results(results, manifest_pages_by_suite)

    # Deduplicate skipped entries cleanly
    uniq_skipped: List[Dict[str, str]] = []
    seen_skip = set()
    for s in skipped:
        k = (s["ecosystem"], s["library"], s["reason"])
        if k not in seen_skip:
            seen_skip.add(k)
            uniq_skipped.append(s)

    git_commit, git_branch = get_git_metadata()
    metadata = {
        "timestamp_utc": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "git_commit": git_commit,
        "git_branch": git_branch,
        "os": f"{platform.system()} {platform.release()}",
        "arch": platform.machine(),
        "cpu": platform.processor() or "unknown",
        "cpu_count": os.cpu_count() or 0,
        "manifest": str(manifest_path),
        "warmup": args.warmup,
        "iters": args.iters,
    }

    md = render_markdown(metadata, available_libs, uniq_skipped, results, failures, anomalies)
    RESULTS_DIR.mkdir(parents=True, exist_ok=True)
    stamp = dt.datetime.now(dt.timezone.utc).strftime("%Y%m%d-%H%M%S")
    json_payload = {
        "metadata": metadata,
        "available_libraries": [
            {k: (sorted(v) if isinstance(v, set) else v) for k, v in x.items() if k != "base_cmd"}
            for x in available_libs
        ],
        "skipped": uniq_skipped,
        "results": results,
        "anomalies": anomalies,
        "failures": failures,
    }

    (RESULTS_DIR / f"polyglot-{stamp}.json").write_text(json.dumps(json_payload, indent=2), encoding="utf-8")
    (RESULTS_DIR / f"polyglot-{stamp}.md").write_text(md, encoding="utf-8")
    (RESULTS_DIR / "latest.json").write_text(json.dumps(json_payload, indent=2), encoding="utf-8")
    (RESULTS_DIR / "latest.md").write_text(md, encoding="utf-8")

    print("\n" + md)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())

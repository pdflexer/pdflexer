#!/usr/bin/env python3
"""Polyglot steady-state PDF benchmark runner for Python PDF libraries."""

from __future__ import annotations

import argparse
import hashlib
import importlib
import importlib.metadata
import io
import json
import os
import platform
import sys
import time
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional, Tuple


def _import_pymupdf():
    try:
        return importlib.import_module("pymupdf")
    except ImportError:
        return importlib.import_module("fitz")


def probe_libraries() -> List[Dict[str, Any]]:
    specs = [
        ("pymupdf", "pymupdf", ["text", "words", "merge", "split", "images", "rewrite"], ["mem", "disk"]),
        ("pikepdf", "pikepdf", ["merge", "split", "rewrite"], ["mem", "disk"]),
        ("pypdf", "pypdf", ["text", "words", "merge", "split", "rewrite"], ["mem", "disk"]),
        ("pypdfium2", "pypdfium2", ["text", "words"], ["mem", "disk"]),
    ]
    out: List[Dict[str, Any]] = []
    for lib_name, mod_name, tasks, modes in specs:
        try:
            mod = _import_pymupdf() if lib_name == "pymupdf" else importlib.import_module(mod_name)
            ver = getattr(mod, "__version__", None)
            if not ver and lib_name == "pymupdf":
                ver = getattr(mod, "VersionBind", None)
            if not ver:
                try:
                    ver = importlib.metadata.version(lib_name)
                except Exception:
                    ver = "unknown"
            out.append({
                "library": lib_name,
                "version": str(ver or "unknown"),
                "available": True,
                "tasks": tasks,
                "modes": modes,
            })
        except Exception as exc:
            out.append({
                "library": lib_name,
                "version": None,
                "available": False,
                "reason": str(exc),
                "tasks": tasks,
                "modes": modes,
            })
    return out


def get_peak_rss_bytes() -> int:
    if sys.platform == "win32":
        try:
            import ctypes
            from ctypes import wintypes

            class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
                _fields_ = [
                    ("cb", wintypes.DWORD),
                    ("PageFaultCount", wintypes.DWORD),
                    ("PeakWorkingSetSize", ctypes.c_size_t),
                    ("WorkingSetSize", ctypes.c_size_t),
                    ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                    ("PagefileUsage", ctypes.c_size_t),
                    ("PeakPagefileUsage", ctypes.c_size_t),
                ]

            counters = PROCESS_MEMORY_COUNTERS()
            counters.cb = ctypes.sizeof(PROCESS_MEMORY_COUNTERS)
            handle = ctypes.windll.kernel32.GetCurrentProcess()
            if ctypes.windll.psapi.GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
                return int(counters.PeakWorkingSetSize)
        except Exception:
            return 0
    else:
        import resource
        rss = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss
        return int(rss if sys.platform == "darwin" else rss * 1024)
    return 0


def load_corpus_files(manifest_path: str, suite_name: str, corpus_dir: Optional[str], mode: str) -> List[Dict[str, Any]]:
    full_manifest = Path(manifest_path).resolve()
    repo_root = full_manifest.parent.parent
    data = json.loads(full_manifest.read_text(encoding="utf-8"))
    default_rel = data.get("default_root", "test/pdfs/pdfjs")
    base_dir = Path(corpus_dir).resolve() if corpus_dir else (repo_root / default_rel).resolve()

    preload = mode == "mem"
    suite = data["suites"][suite_name]
    files = []
    for item in suite["files"]:
        rel = item["path"]
        fp = (base_dir / rel).resolve()
        if not fp.exists():
            fp = (repo_root / default_rel / rel).resolve()
        raw_bytes = fp.read_bytes() if preload else None
        size = len(raw_bytes) if raw_bytes is not None else fp.stat().st_size
        files.append({
            "path": str(fp),
            "size": size,
            "bytes": raw_bytes,
            "manifest_pages": int(item.get("pages", 0)),
        })
    return files


def count_text_metrics(text_chunks: List[str], compute_checksum: bool) -> Tuple[int, int, str]:
    chars = 0
    words = 0
    h = hashlib.sha256() if compute_checksum else None
    for chunk in text_chunks:
        for w in chunk.split():
            words += 1
            chars += len(w)
            if h is not None:
                h.update(w.encode("utf-8"))
    return chars, words, (h.hexdigest() if h is not None else "")


def count_word_list_metrics(word_list: List[str], compute_checksum: bool) -> Tuple[int, int, str]:
    chars = 0
    words = 0
    h = hashlib.sha256() if compute_checksum else None
    for w in word_list:
        if not w:
            continue
        words += 1
        chars += sum(1 for ch in w if not ch.isspace())
        if h is not None:
            h.update(w.encode("utf-8"))
    return chars, words, (h.hexdigest() if h is not None else "")


def run_pymupdf(task: str, mode: str, files: List[Dict[str, Any]], compute_checksum: bool) -> Dict[str, Any]:
    fitz = _import_pymupdf()

    is_mem = mode == "mem"
    pages = 0
    if task == "text":
        chunks: List[str] = []
        for f in files:
            doc = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
            try:
                pages += len(doc)
                for page in doc:
                    chunks.append(page.get_text("text"))
            finally:
                doc.close()
        chars, words, cksum = count_text_metrics(chunks, compute_checksum)
        return {"pages": pages, "chars": chars, "words": words, "output_bytes": 0, "checksum": cksum}

    if task == "words":
        word_strs: List[str] = []
        for f in files:
            doc = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
            try:
                pages += len(doc)
                for page in doc:
                    for w in page.get_text("words"):
                        word_strs.append(w[4])
            finally:
                doc.close()
        chars, words, cksum = count_word_list_metrics(word_strs, compute_checksum)
        return {"pages": pages, "chars": chars, "words": words, "output_bytes": 0, "checksum": cksum}

    if task == "merge":
        out = fitz.open()
        try:
            for f in files:
                src = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
                try:
                    pages += len(src)
                    out.insert_pdf(src)
                finally:
                    src.close()
            raw = out.tobytes()
            cksum = hashlib.sha256(raw).hexdigest() if compute_checksum else ""
            return {"pages": pages, "chars": 0, "words": 0, "output_bytes": len(raw), "checksum": cksum}
        finally:
            out.close()

    if task == "split":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            src = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
            try:
                pages += len(src)
                for i in range(len(src)):
                    single = fitz.open()
                    try:
                        single.insert_pdf(src, from_page=i, to_page=i)
                        raw = single.tobytes()
                        out_bytes += len(raw)
                        if h is not None:
                            h.update(raw)
                    finally:
                        single.close()
            finally:
                src.close()
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    if task == "images":
        img_count = 0
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            doc = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
            try:
                pages += len(doc)
                for page in doc:
                    for info in page.get_images(full=True):
                        xref = info[0]
                        pix = fitz.Pixmap(doc, xref)
                        try:
                            px_len = len(pix.samples)
                            img_count += 1
                            out_bytes += px_len
                            if h is not None:
                                h.update(f"{pix.width}x{pix.height}:{px_len}".encode("ascii"))
                        finally:
                            pix = None
            finally:
                doc.close()
        return {
            "pages": pages,
            "chars": 0,
            "words": 0,
            "images": img_count,
            "output_bytes": out_bytes,
            "checksum": (h.hexdigest() if h else ""),
        }

    if task == "rewrite":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            doc = fitz.open(stream=f["bytes"], filetype="pdf") if is_mem else fitz.open(f["path"])
            try:
                pages += len(doc)
                raw = doc.tobytes()
                out_bytes += len(raw)
                if h is not None:
                    h.update(raw)
            finally:
                doc.close()
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    raise ValueError(f"Unsupported task '{task}' for pymupdf")


def run_pikepdf(task: str, mode: str, files: List[Dict[str, Any]], compute_checksum: bool) -> Dict[str, Any]:
    import pikepdf

    is_mem = mode == "mem"
    pages = 0
    if task == "merge":
        out = pikepdf.Pdf.new()
        opened = []
        try:
            for f in files:
                src = pikepdf.open(io.BytesIO(f["bytes"])) if is_mem else pikepdf.open(f["path"])
                opened.append(src)
                pages += len(src.pages)
                out.pages.extend(src.pages)
            buf = io.BytesIO()
            out.save(buf)
            raw = buf.getvalue()
            cksum = hashlib.sha256(raw).hexdigest() if compute_checksum else ""
            return {"pages": pages, "chars": 0, "words": 0, "output_bytes": len(raw), "checksum": cksum}
        finally:
            for src in opened:
                src.close()
            out.close()

    if task == "split":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            src = pikepdf.open(io.BytesIO(f["bytes"])) if is_mem else pikepdf.open(f["path"])
            try:
                pages += len(src.pages)
                for page in src.pages:
                    single = pikepdf.Pdf.new()
                    try:
                        single.pages.append(page)
                        buf = io.BytesIO()
                        single.save(buf)
                        raw = buf.getvalue()
                        out_bytes += len(raw)
                        if h is not None:
                            h.update(raw)
                    finally:
                        single.close()
            finally:
                src.close()
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    if task == "rewrite":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            src = pikepdf.open(io.BytesIO(f["bytes"])) if is_mem else pikepdf.open(f["path"])
            try:
                pages += len(src.pages)
                buf = io.BytesIO()
                src.save(buf)
                raw = buf.getvalue()
                out_bytes += len(raw)
                if h is not None:
                    h.update(raw)
            finally:
                src.close()
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    raise ValueError(f"Unsupported task '{task}' for pikepdf")


def run_pypdf(task: str, mode: str, files: List[Dict[str, Any]], compute_checksum: bool) -> Dict[str, Any]:
    import pypdf

    is_mem = mode == "mem"
    pages = 0
    if task in ("text", "words"):
        chunks: List[str] = []
        for f in files:
            reader = pypdf.PdfReader(io.BytesIO(f["bytes"])) if is_mem else pypdf.PdfReader(f["path"])
            pages += len(reader.pages)
            for page in reader.pages:
                chunks.append(page.extract_text() or "")
        chars, words, cksum = count_text_metrics(chunks, compute_checksum)
        return {"pages": pages, "chars": chars, "words": words, "output_bytes": 0, "checksum": cksum}

    if task == "merge":
        writer = pypdf.PdfWriter()
        for f in files:
            reader = pypdf.PdfReader(io.BytesIO(f["bytes"])) if is_mem else pypdf.PdfReader(f["path"])
            pages += len(reader.pages)
            for page in reader.pages:
                writer.add_page(page)
        buf = io.BytesIO()
        writer.write(buf)
        raw = buf.getvalue()
        cksum = hashlib.sha256(raw).hexdigest() if compute_checksum else ""
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": len(raw), "checksum": cksum}

    if task == "split":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            reader = pypdf.PdfReader(io.BytesIO(f["bytes"])) if is_mem else pypdf.PdfReader(f["path"])
            pages += len(reader.pages)
            for page in reader.pages:
                writer = pypdf.PdfWriter()
                writer.add_page(page)
                buf = io.BytesIO()
                writer.write(buf)
                raw = buf.getvalue()
                out_bytes += len(raw)
                if h is not None:
                    h.update(raw)
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    if task == "rewrite":
        out_bytes = 0
        h = hashlib.sha256() if compute_checksum else None
        for f in files:
            reader = pypdf.PdfReader(io.BytesIO(f["bytes"])) if is_mem else pypdf.PdfReader(f["path"])
            pages += len(reader.pages)
            writer = pypdf.PdfWriter()
            writer.append(reader)
            buf = io.BytesIO()
            writer.write(buf)
            raw = buf.getvalue()
            out_bytes += len(raw)
            if h is not None:
                h.update(raw)
        return {"pages": pages, "chars": 0, "words": 0, "output_bytes": out_bytes, "checksum": (h.hexdigest() if h else "")}

    raise ValueError(f"Unsupported task '{task}' for pypdf")


def run_pypdfium2(task: str, mode: str, files: List[Dict[str, Any]], compute_checksum: bool) -> Dict[str, Any]:
    import pypdfium2 as pdfium

    if task not in ("text", "words"):
        raise ValueError(f"Unsupported task '{task}' for pypdfium2")

    is_mem = mode == "mem"
    pages = 0
    if task == "text":
        chunks: List[str] = []
        for f in files:
            doc = pdfium.PdfDocument(f["bytes"]) if is_mem else pdfium.PdfDocument(f["path"])
            try:
                pages += len(doc)
                for i in range(len(doc)):
                    page = doc[i]
                    textpage = page.get_textpage()
                    try:
                        chunks.append(textpage.get_text_range())
                    finally:
                        textpage.close()
                        page.close()
            finally:
                doc.close()
        chars, words, cksum = count_text_metrics(chunks, compute_checksum)
        return {"pages": pages, "chars": chars, "words": words, "output_bytes": 0, "checksum": cksum}

    # task == "words": extract words and query spatial character bounding boxes
    chars = 0
    words = 0
    box_accum = 0.0
    h = hashlib.sha256() if compute_checksum else None
    for f in files:
        doc = pdfium.PdfDocument(f["bytes"]) if is_mem else pdfium.PdfDocument(f["path"])
        try:
            pages += len(doc)
            for i in range(len(doc)):
                page = doc[i]
                textpage = page.get_textpage()
                try:
                    n_chars = textpage.count_chars()
                    txt = textpage.get_text_range()
                    idx = 0
                    n = len(txt)
                    while idx < n:
                        while idx < n and txt[idx].isspace():
                            idx += 1
                        start = idx
                        while idx < n and not txt[idx].isspace():
                            idx += 1
                        if idx > start:
                            words += 1
                            chars += idx - start
                            if start < n_chars:
                                l, b, r, t = textpage.get_charbox(start)
                                if idx - 1 > start and idx - 1 < n_chars:
                                    l2, b2, r2, t2 = textpage.get_charbox(idx - 1)
                                    box_accum += (r2 - l) + (t2 - b)
                                else:
                                    box_accum += (r - l) + (t - b)
                            if h is not None:
                                h.update(txt[start:idx].encode("utf-8"))
                finally:
                    textpage.close()
                    page.close()
        finally:
            doc.close()
    if box_accum != box_accum:
        words -= 1
    return {"pages": pages, "chars": chars, "words": words, "output_bytes": 0, "checksum": (h.hexdigest() if h else "")}


RUNNERS: Dict[str, Callable[[str, str, List[Dict[str, Any]], bool], Dict[str, Any]]] = {
    "pymupdf": run_pymupdf,
    "pikepdf": run_pikepdf,
    "pypdf": run_pypdf,
    "pypdfium2": run_pypdfium2,
}


def main() -> int:
    parser = argparse.ArgumentParser(description="Python PDF ecosystem benchmark runner")
    parser.add_argument("--list-libraries", action="store_true")
    parser.add_argument("--task", choices=["text", "words", "merge", "split", "images", "rewrite"])
    parser.add_argument("--manifest")
    parser.add_argument("--suite")
    parser.add_argument("--warmup", type=int, default=1)
    parser.add_argument("--iters", type=int, default=5)
    parser.add_argument("--mode", choices=["mem", "disk"], default="mem")
    parser.add_argument("--library", default="pymupdf")
    parser.add_argument("--corpus-dir")
    args = parser.parse_args()

    catalog = probe_libraries()
    if args.list_libraries:
        print(json.dumps({
            "ecosystem": "python",
            "runtime": f"Python {platform.python_version()}",
            "libraries": catalog,
        }, indent=2))
        return 0

    if not args.task or not args.manifest or not args.suite:
        parser.error("--task, --manifest, and --suite are required.")

    lib_info = next((x for x in catalog if x["library"] == args.library), None)
    if not lib_info or not lib_info["available"]:
        print(json.dumps({"error": f"Library '{args.library}' is not available."}), file=sys.stderr)
        return 3

    fn = RUNNERS[args.library]
    files = load_corpus_files(args.manifest, args.suite, args.corpus_dir, args.mode)
    input_bytes = sum(f["size"] for f in files)
    manifest_pages = sum(f["manifest_pages"] for f in files)

    for _ in range(args.warmup):
        fn(args.task, args.mode, files, False)

    timings_us: List[float] = []
    for _ in range(args.iters):
        t0 = time.perf_counter_ns()
        fn(args.task, args.mode, files, False)
        t1 = time.perf_counter_ns()
        timings_us.append((t1 - t0) / 1000.0)

    peak_rss_bytes = get_peak_rss_bytes()
    final_metrics = fn(args.task, args.mode, files, True)

    s = sorted(timings_us)
    n = len(s)
    mean_us = sum(s) / n
    median_us = s[n // 2] if n % 2 == 1 else 0.5 * (s[n // 2 - 1] + s[n // 2])
    p95_idx = min(n - 1, max(0, int((0.95 * n) + 0.999999) - 1))
    p95_us = s[p95_idx]
    stddev_us = (sum((x - mean_us) ** 2 for x in s) / (n - 1)) ** 0.5 if n > 1 else 0.0
    sec = median_us / 1_000_000.0
    mb_per_sec = ((input_bytes / (1024.0 * 1024.0)) / sec) if sec > 0 else 0.0
    pages = final_metrics.get("pages") or manifest_pages
    pages_per_sec = (pages / sec) if sec > 0 else 0.0

    payload = {
        "schema_version": 1,
        "library": args.library,
        "version": lib_info["version"],
        "runtime": f"Python {platform.python_version()}",
        "ecosystem": "python",
        "task": args.task,
        "suite": args.suite,
        "mode": args.mode,
        "input_bytes": input_bytes,
        "input_files": len(files),
        "iterations_us": [round(x, 3) for x in timings_us],
        "summary": {
            "median_us": round(median_us, 3),
            "mean_us": round(mean_us, 3),
            "p95_us": round(p95_us, 3),
            "stddev_us": round(stddev_us, 3),
            "min_us": round(s[0], 3),
            "max_us": round(s[-1], 3),
            "mb_per_sec": round(mb_per_sec, 3),
            "pages_per_sec": round(pages_per_sec, 3),
        },
        "peak_rss_bytes": peak_rss_bytes,
        "verification": {
            "pages": pages,
            "chars": final_metrics.get("chars", 0),
            "words": final_metrics.get("words", 0),
            "images": final_metrics.get("images", 0),
            "output_bytes": final_metrics.get("output_bytes", 0),
            "checksum": final_metrics.get("checksum", ""),
        },
    }
    print(json.dumps(payload))
    return 0


if __name__ == "__main__":
    sys.exit(main())

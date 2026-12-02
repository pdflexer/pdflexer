import crypto from 'node:crypto';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { performance } from 'node:perf_hooks';

const require = createRequire(import.meta.url);

function getPackageVersion() {
  try {
    return require('pdfjs-dist/package.json').version || 'unknown';
  } catch {
    return 'unknown';
  }
}

async function loadPdfJs() {
  try {
    const mod = await import('pdfjs-dist/legacy/build/pdf.mjs');
    return { ok: true, mod };
  } catch (err) {
    return { ok: false, reason: String(err?.message || err) };
  }
}

function parseArgs(argv) {
  const opts = {
    listLibraries: false,
    task: '',
    manifest: '',
    suite: '',
    warmup: 1,
    iters: 5,
    mode: 'mem',
    library: 'pdfjs-dist',
    corpusDir: '',
  };
  for (let i = 0; i < argv.length; i++) {
    switch (argv[i]) {
      case '--list-libraries': opts.listLibraries = true; break;
      case '--task': opts.task = argv[++i].toLowerCase(); break;
      case '--manifest': opts.manifest = argv[++i]; break;
      case '--suite': opts.suite = argv[++i]; break;
      case '--warmup': opts.warmup = parseInt(argv[++i], 10); break;
      case '--iters': opts.iters = parseInt(argv[++i], 10); break;
      case '--mode': opts.mode = argv[++i].toLowerCase(); break;
      case '--library': opts.library = argv[++i].toLowerCase(); break;
      case '--corpus-dir': opts.corpusDir = argv[++i]; break;
    }
  }
  return opts;
}

function loadCorpus(manifestPath, suiteName, corpusDir, mode) {
  const fullManifest = path.resolve(manifestPath);
  const repoRoot = path.dirname(path.dirname(fullManifest));
  const data = JSON.parse(fs.readFileSync(fullManifest, 'utf8'));
  const defaultRel = data.default_root || 'test/pdfs/pdfjs';
  const baseDir = corpusDir ? path.resolve(corpusDir) : path.resolve(repoRoot, defaultRel);
  const suite = data.suites[suiteName];
  if (!suite) throw new Error(`Suite '${suiteName}' not found.`);

  const preload = mode === 'mem';
  return suite.files.map((item) => {
    let fp = path.resolve(baseDir, item.path);
    if (!fs.existsSync(fp)) {
      fp = path.resolve(repoRoot, defaultRel, item.path);
    }
    const bytes = preload ? fs.readFileSync(fp) : null;
    const size = preload ? bytes.length : fs.statSync(fp).size;
    return {
      path: fp,
      size,
      bytes,
      manifestPages: item.pages || 0,
    };
  });
}

async function runOnce(pdfjs, task, mode, files, computeChecksum) {
  let pages = 0;
  let chars = 0;
  let words = 0;
  let layoutAccum = 0;
  const isWords = task === 'words';
  const hash = computeChecksum ? crypto.createHash('sha256') : null;

  for (const f of files) {
    const raw = mode === 'mem' ? new Uint8Array(f.bytes) : new Uint8Array(fs.readFileSync(f.path));
    const loadingTask = pdfjs.getDocument({
      data: raw,
      verbosity: pdfjs.VerbosityLevel?.ERRORS ?? 0,
      disableFontFace: true,
      useSystemFonts: false,
      isEvalSupported: false,
    });
    const doc = await loadingTask.promise;
    try {
      pages += doc.numPages;
      for (let p = 1; p <= doc.numPages; p++) {
        const page = await doc.getPage(p);
        const content = await page.getTextContent();
        for (const item of content.items) {
          const str = item.str || '';
          if (isWords && item.transform) {
            layoutAccum += (item.transform[4] || 0) + (item.width || 0) + (item.height || 0);
          }
          for (const w of str.split(/\s+/)) {
            if (!w) continue;
            words++;
            chars += w.length;
            if (hash) hash.update(w, 'utf8');
          }
        }
        page.cleanup();
      }
    } finally {
      if (typeof doc.destroy === 'function') {
        await doc.destroy();
      } else {
        await loadingTask.destroy();
      }
    }
  }

  if (Number.isNaN(layoutAccum)) words--;
  return {
    pages,
    chars,
    words,
    outputBytes: 0,
    checksum: hash ? hash.digest('hex') : '',
  };
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const pdfjsStatus = await loadPdfJs();
  const ver = pdfjsStatus.ok ? (pdfjsStatus.mod.version || getPackageVersion()) : null;

  if (opts.listLibraries) {
    console.log(JSON.stringify({
      ecosystem: 'node',
      runtime: `Node.js ${process.version}`,
      libraries: [
        {
          library: 'pdfjs-dist',
          version: ver,
          available: pdfjsStatus.ok,
          reason: pdfjsStatus.ok ? undefined : pdfjsStatus.reason,
          tasks: ['text', 'words'],
          modes: ['mem', 'disk'],
        },
      ],
    }, null, 2));
    return;
  }

  if (!pdfjsStatus.ok) {
    console.error(`pdfjs-dist is not installed: ${pdfjsStatus.reason}`);
    process.exit(3);
  }
  if (opts.task !== 'text' && opts.task !== 'words') {
    console.error(`Unsupported task '${opts.task}' for node-pdfjs.`);
    process.exit(2);
  }

  const files = loadCorpus(opts.manifest, opts.suite, opts.corpusDir, opts.mode);
  const inputBytes = files.reduce((acc, f) => acc + f.size, 0);
  const manifestPages = files.reduce((acc, f) => acc + f.manifestPages, 0);

  for (let w = 0; w < opts.warmup; w++) {
    await runOnce(pdfjsStatus.mod, opts.task, opts.mode, files, false);
  }

  const timingsUs = [];
  for (let i = 0; i < opts.iters; i++) {
    const t0 = performance.now();
    await runOnce(pdfjsStatus.mod, opts.task, opts.mode, files, false);
    const t1 = performance.now();
    timingsUs.push((t1 - t0) * 1000.0);
  }

  const maxRssKb = process.resourceUsage().maxRSS || 0;
  const finalMetrics = await runOnce(pdfjsStatus.mod, opts.task, opts.mode, files, true);

  const sorted = [...timingsUs].sort((a, b) => a - b);
  const n = sorted.length;
  const meanUs = sorted.reduce((a, b) => a + b, 0) / n;
  const medianUs = n % 2 === 1 ? sorted[(n - 1) >> 1] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
  const p95Idx = Math.min(n - 1, Math.max(0, Math.ceil(0.95 * n) - 1));
  const p95Us = sorted[p95Idx];
  const stddevUs = n > 1 ? Math.sqrt(sorted.reduce((a, x) => a + (x - meanUs) ** 2, 0) / (n - 1)) : 0.0;
  const sec = medianUs / 1_000_000.0;
  const pages = finalMetrics.pages || manifestPages;

  console.log(JSON.stringify({
    schema_version: 1,
    library: 'pdfjs-dist',
    version: ver,
    runtime: `Node.js ${process.version}`,
    ecosystem: 'node',
    task: opts.task,
    suite: opts.suite,
    mode: opts.mode,
    input_bytes: inputBytes,
    input_files: files.length,
    iterations_us: timingsUs.map((x) => Number(x.toFixed(3))),
    summary: {
      median_us: Number(medianUs.toFixed(3)),
      mean_us: Number(meanUs.toFixed(3)),
      p95_us: Number(p95Us.toFixed(3)),
      stddev_us: Number(stddevUs.toFixed(3)),
      min_us: Number(sorted[0].toFixed(3)),
      max_us: Number(sorted[n - 1].toFixed(3)),
      mb_per_sec: Number((sec > 0 ? (inputBytes / (1024 * 1024)) / sec : 0).toFixed(3)),
      pages_per_sec: Number((sec > 0 ? pages / sec : 0).toFixed(3)),
    },
    peak_rss_bytes: maxRssKb * 1024,
    verification: {
      pages,
      chars: finalMetrics.chars,
      words: finalMetrics.words,
      output_bytes: 0,
      checksum: finalMetrics.checksum,
    },
  }));
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});

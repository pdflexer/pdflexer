using PDFiumCore;
using PdfLexer.Content;
using PdfLexer.Images;
using PdfLexer.Serializers;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PdfLexer.PolyglotBench
{
    internal static class Program
    {
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void InitLicenses()
        {
            // PdfSharp 6.5.0 introduced dual licensing (AGPLv3 or Commercial) requiring explicit declaration.
            PdfSharp.PdfSharpLicense.SetAgplLicense();
        }

        private sealed class RunOptions
        {
            public string Task { get; set; }
            public string Manifest { get; set; }
            public string Suite { get; set; }
            public int Warmup { get; set; } = 1;
            public int Iters { get; set; } = 5;
            public string Mode { get; set; } = "mem";
            public string Library { get; set; } = "pdflexer";
            public string CorpusDir { get; set; }
            public bool ListLibraries { get; set; }
        }

        private sealed class CorpusFile
        {
            public string FullPath { get; init; }
            public long FileSize { get; init; }
            public byte[] Bytes { get; init; }
            public int ManifestPages { get; init; }
        }

        private sealed class IterationMetrics
        {
            public int Pages { get; set; }
            public long Chars { get; set; }
            public long Words { get; set; }
            public long Images { get; set; }
            public long OutputBytes { get; set; }
            public string Checksum { get; set; } = "";
        }

        private static int Main(string[] args)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            CMaps.AddKnownPdfCMaps();

            var opts = ParseArgs(args);
            if (opts.ListLibraries)
            {
                PrintLibraryCatalog();
                return 0;
            }

            if (string.IsNullOrWhiteSpace(opts.Task) ||
                string.IsNullOrWhiteSpace(opts.Manifest) ||
                string.IsNullOrWhiteSpace(opts.Suite))
            {
                Console.Error.WriteLine("Usage: --task <text|words|merge|split> --manifest <path> --suite <name> [--warmup N] [--iters N] [--mode mem|disk] [--library <name>] [--corpus-dir <dir>]");
                return 2;
            }

            var files = LoadCorpusFiles(opts.Manifest, opts.Suite, opts.CorpusDir, opts.Mode);
            long totalInputBytes = files.Sum(f => f.FileSize);
            int manifestTotalPages = files.Sum(f => f.ManifestPages);

            if (opts.Library == "pdfium")
            {
                fpdfview.FPDF_InitLibrary();
            }

            // Warmup (untimed, no hashing)
            for (int w = 0; w < opts.Warmup; w++)
            {
                _ = ExecuteOnce(opts.Library, opts.Task, opts.Mode, files, computeChecksum: false);
            }

            // Timed iterations (pure library execution, no SHA-256)
            var timingsUs = new double[opts.Iters];
            for (int it = 0; it < opts.Iters; it++)
            {
                long t0 = Stopwatch.GetTimestamp();
                _ = ExecuteOnce(opts.Library, opts.Task, opts.Mode, files, computeChecksum: false);
                long t1 = Stopwatch.GetTimestamp();
                timingsUs[it] = (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency;
            }

            // Capture Peak RSS before the untimed verification pass
            long peakRss = GetPeakRssBytes();

            // Dedicated untimed verification pass
            var finalMetrics = ExecuteOnce(opts.Library, opts.Task, opts.Mode, files, computeChecksum: true);

            WriteResultJson(opts, files.Count, totalInputBytes, manifestTotalPages, timingsUs, peakRss, finalMetrics);
            return 0;
        }

        private static RunOptions ParseArgs(string[] args)
        {
            var opts = new RunOptions();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--list-libraries": opts.ListLibraries = true; break;
                    case "--task": opts.Task = args[++i].ToLowerInvariant(); break;
                    case "--manifest": opts.Manifest = args[++i]; break;
                    case "--suite": opts.Suite = args[++i]; break;
                    case "--warmup": opts.Warmup = int.Parse(args[++i]); break;
                    case "--iters": opts.Iters = int.Parse(args[++i]); break;
                    case "--mode": opts.Mode = args[++i].ToLowerInvariant(); break;
                    case "--library": opts.Library = args[++i].ToLowerInvariant(); break;
                    case "--corpus-dir": opts.CorpusDir = args[++i]; break;
                }
            }
            return opts;
        }

        private static void PrintLibraryCatalog()
        {
            var items = new[]
            {
                ("pdflexer", GetVer(typeof(PdfDocument)), new[] { "text", "words", "merge", "split", "images", "rewrite" }, new[] { "mem", "disk" }),
                ("pdflexer-lazy", GetVer(typeof(PdfDocument)), new[] { "rewrite" }, new[] { "mem", "disk" }),
                ("pdflexer-structured", GetVer(typeof(PdfDocument)), new[] { "text", "words" }, new[] { "mem", "disk" }),
                ("pdflexer-streaming", GetVer(typeof(PdfDocument)), new[] { "merge", "split" }, new[] { "mem", "disk" }),
                ("pdflexer-dedup", GetVer(typeof(PdfDocument)), new[] { "merge" }, new[] { "mem", "disk" }),
                ("pdfpig", GetVer(typeof(UglyToad.PdfPig.PdfDocument)), new[] { "text", "words", "merge", "split" }, new[] { "mem", "disk" }),
                ("pdfsharp", GetVer(typeof(PdfSharp.Pdf.PdfDocument)), new[] { "merge", "split", "rewrite" }, new[] { "mem", "disk" }),
                ("pdfium", GetVer(typeof(fpdfview)), new[] { "text", "words", "images" }, new[] { "mem", "disk" }),
                ("itextsharp", GetVer(typeof(iTextSharp.text.pdf.PdfReader)), new[] { "merge", "split", "rewrite" }, new[] { "mem", "disk" })
            };

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("ecosystem", "dotnet");
                w.WriteString("runtime", $".NET {Environment.Version}");
                w.WriteStartArray("libraries");
                foreach (var (name, ver, tasks, modes) in items)
                {
                    w.WriteStartObject();
                    w.WriteString("library", name);
                    w.WriteString("version", ver);
                    w.WriteBoolean("available", true);
                    w.WriteStartArray("tasks");
                    foreach (var t in tasks) w.WriteStringValue(t);
                    w.WriteEndArray();
                    w.WriteStartArray("modes");
                    foreach (var m in modes) w.WriteStringValue(m);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        private static string GetVer(Type t)
        {
            var asm = t.Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            var fileVer = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            if (!string.IsNullOrWhiteSpace(fileVer))
            {
                return fileVer;
            }
            return asm.GetName().Version?.ToString() ?? "unknown";
        }

        private static List<CorpusFile> LoadCorpusFiles(string manifestPath, string suiteName, string corpusOverride, string mode)
        {
            var fullManifest = Path.GetFullPath(manifestPath);
            var manifestDir = Path.GetDirectoryName(fullManifest)!;
            var repoRoot = Directory.GetParent(manifestDir)?.FullName ?? manifestDir;

            using var doc = JsonDocument.Parse(File.ReadAllText(fullManifest));
            var root = doc.RootElement;
            var defaultRel = root.GetProperty("default_root").GetString() ?? "test/pdfs/pdfjs";
            var baseDir = !string.IsNullOrWhiteSpace(corpusOverride)
                ? Path.GetFullPath(corpusOverride)
                : Path.GetFullPath(Path.Combine(repoRoot, defaultRel));

            if (!root.GetProperty("suites").TryGetProperty(suiteName, out var suiteEl))
            {
                throw new InvalidOperationException($"Suite '{suiteName}' not found in '{fullManifest}'.");
            }

            bool preload = IsMem(mode);
            var result = new List<CorpusFile>();
            foreach (var f in suiteEl.GetProperty("files").EnumerateArray())
            {
                var rel = f.GetProperty("path").GetString()!;
                var fullPath = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (!File.Exists(fullPath))
                {
                    fullPath = Path.GetFullPath(Path.Combine(repoRoot, defaultRel, rel));
                }
                if (!File.Exists(fullPath))
                {
                    throw new FileNotFoundException($"Corpus file missing: {fullPath}", fullPath);
                }

                int pages = f.TryGetProperty("pages", out var pgEl) ? pgEl.GetInt32() : 0;
                byte[] bytes = preload ? File.ReadAllBytes(fullPath) : null;
                long size = preload ? bytes!.Length : new FileInfo(fullPath).Length;
                result.Add(new CorpusFile
                {
                    FullPath = fullPath,
                    FileSize = size,
                    Bytes = bytes,
                    ManifestPages = pages
                });
            }
            return result;
        }

        private static IterationMetrics ExecuteOnce(string library, string task, string mode, List<CorpusFile> files, bool computeChecksum)
        {
            return (library, task) switch
            {
                ("pdflexer", "text") => RunPdfLexerText(mode, files, computeChecksum),
                ("pdflexer", "words") => RunPdfLexerWords(mode, files, computeChecksum),
                ("pdflexer-structured", "text") => RunPdfLexerStructuredText(mode, files, computeChecksum),
                ("pdflexer-structured", "words") => RunPdfLexerStructuredWords(mode, files, computeChecksum),
                ("pdflexer", "merge") => RunPdfLexerMerge(mode, files, streaming: false, dedup: false, computeChecksum),
                ("pdflexer-streaming", "merge") => RunPdfLexerMerge(mode, files, streaming: true, dedup: false, computeChecksum),
                ("pdflexer-dedup", "merge") => RunPdfLexerMerge(mode, files, streaming: true, dedup: true, computeChecksum),
                ("pdflexer", "split") => RunPdfLexerSplit(mode, files, streaming: false, computeChecksum),
                ("pdflexer-streaming", "split") => RunPdfLexerSplit(mode, files, streaming: true, computeChecksum),

                ("pdfpig", "text") => RunPdfPigText(mode, files, computeChecksum),
                ("pdfpig", "words") => RunPdfPigWords(mode, files, computeChecksum),
                ("pdfpig", "merge") => RunPdfPigMerge(mode, files, computeChecksum),
                ("pdfpig", "split") => RunPdfPigSplit(mode, files, computeChecksum),

                ("pdfsharp", "merge") => RunPdfSharpMerge(mode, files, computeChecksum),
                ("pdfsharp", "split") => RunPdfSharpSplit(mode, files, computeChecksum),

                ("pdfium", "text") => RunPdfiumText(mode, files, computeChecksum),
                ("pdfium", "words") => RunPdfiumWords(mode, files, computeChecksum),

                ("itextsharp", "merge") => RunITextMerge(mode, files, computeChecksum),
                ("itextsharp", "split") => RunITextSplit(mode, files, computeChecksum),
                ("itextsharp", "rewrite") => RunITextRewrite(mode, files, computeChecksum),

                ("pdflexer", "images") => RunPdfLexerImages(mode, files, computeChecksum),
                ("pdfium", "images") => RunPdfiumImages(mode, files, computeChecksum),

                ("pdflexer", "rewrite") => RunPdfLexerRewrite(mode, files, lazyCopy: false, computeChecksum),
                ("pdflexer-lazy", "rewrite") => RunPdfLexerRewrite(mode, files, lazyCopy: true, computeChecksum),
                ("pdfsharp", "rewrite") => RunPdfSharpRewrite(mode, files, computeChecksum),

                _ => throw new NotSupportedException($"Unsupported combination library='{library}', task='{task}'.")
            };
        }

        private static bool IsMem(string mode) => mode == "mem";

        private static IterationMetrics RunPdfLexerText(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> utf8Buf = stackalloc byte[8];

            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                foreach (var page in doc.Pages)
                {
                    bool inWord = false;
                    using var scanner = new TextScanner(doc.Context, page);
                    while (scanner.Advance())
                    {
                        if (scanner.Glyph.MultiChar != null)
                        {
                            foreach (var ch in scanner.Glyph.MultiChar)
                            {
                                RecordChar(ch, ref m, ref inWord, sha, utf8Buf);
                            }
                        }
                        else
                        {
                            RecordChar(scanner.Glyph.Char, ref m, ref inWord, sha, utf8Buf);
                        }
                    }
                    if (inWord) m.Words++;
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfLexerWords(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                foreach (var page in doc.Pages)
                {
                    using var scanner = new SimpleWordScanner(doc.Context, page);
                    while (scanner.Advance())
                    {
                        var word = scanner.CurrentWord;
                        if (!string.IsNullOrEmpty(word))
                        {
                            m.Words++;
                            m.Chars += CountNonWhitespace(word);
                            if (sha != null)
                            {
                                sha.AppendData(Encoding.UTF8.GetBytes(word));
                            }
                        }
                    }
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfLexerStructuredText(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> utf8Buf = stackalloc byte[8];
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                foreach (var page in doc.Pages)
                {
                    var st = page.GetStructuredText(doc.Context);
                    var text = st.GetText();
                    bool inWord = false;
                    foreach (var ch in text)
                    {
                        RecordChar(ch, ref m, ref inWord, sha, utf8Buf);
                    }
                    if (inWord) m.Words++;
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfLexerStructuredWords(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                foreach (var page in doc.Pages)
                {
                    var st = page.GetStructuredText(doc.Context);
                    foreach (var w in st.Words)
                    {
                        if (!string.IsNullOrEmpty(w.Text))
                        {
                            _ = w.BoundingBox;
                            m.Words++;
                            m.Chars += CountNonWhitespace(w.Text);
                            if (sha != null) sha.AppendData(Encoding.UTF8.GetBytes(w.Text));
                        }
                    }
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfLexerMerge(string mode, List<CorpusFile> files, bool streaming, bool dedup, bool computeChecksum)
        {
            var m = new IterationMetrics();
            if (streaming)
            {
                using var ms = new MemoryStream();
                using var sw = dedup ? new StreamingWriter(ms, dedupXobj: true, inMemoryDedup: true) : new StreamingWriter(ms);
                foreach (var f in files)
                {
                    using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                    m.Pages += doc.Pages.Count;
                    foreach (var p in doc.Pages)
                    {
                        sw.AddPage(p);
                    }
                }
                sw.Complete(new PdfDictionary());
                m.OutputBytes = ms.Length;
                if (computeChecksum) m.Checksum = HashStream(ms);
                return m;
            }
            else
            {
                using var finished = PdfDocument.Create();
                var opened = new List<PdfDocument>(files.Count);
                try
                {
                    foreach (var f in files)
                    {
                        var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                        opened.Add(doc);
                        m.Pages += doc.Pages.Count;
                        finished.Pages.AddRange(doc.Pages);
                    }
                    using var ms = new MemoryStream();
                    finished.SaveTo(ms);
                    m.OutputBytes = ms.Length;
                    if (computeChecksum) m.Checksum = HashStream(ms);
                    return m;
                }
                finally
                {
                    foreach (var d in opened) d.Dispose();
                }
            }
        }

        private static IterationMetrics RunPdfLexerSplit(string mode, List<CorpusFile> files, bool streaming, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                for (int i = 0; i < doc.Pages.Count; i++)
                {
                    using var ms = new MemoryStream();
                    if (streaming)
                    {
                        using var sw = new StreamingWriter(ms);
                        sw.AddPage(doc.Pages[i]);
                        sw.Complete(new PdfDictionary());
                    }
                    else
                    {
                        using var outDoc = PdfDocument.Create();
                        outDoc.Pages.Add(doc.Pages[i]);
                        outDoc.SaveTo(ms);
                    }
                    m.OutputBytes += ms.Length;
                    if (sha != null) AppendStreamHash(sha, ms);
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfPigText(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> utf8Buf = stackalloc byte[8];

            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? UglyToad.PdfPig.PdfDocument.Open(f.Bytes) : UglyToad.PdfPig.PdfDocument.Open(f.FullPath);
                m.Pages += doc.NumberOfPages;
                for (int i = 0; i < doc.NumberOfPages; i++)
                {
                    var pg = doc.GetPage(i + 1);
                    bool inWord = false;
                    foreach (var letter in pg.Letters)
                    {
                        foreach (var ch in letter.Value)
                        {
                            RecordChar(ch, ref m, ref inWord, sha, utf8Buf);
                        }
                    }
                    if (inWord) m.Words++;
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfPigWords(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? UglyToad.PdfPig.PdfDocument.Open(f.Bytes) : UglyToad.PdfPig.PdfDocument.Open(f.FullPath);
                m.Pages += doc.NumberOfPages;
                for (int i = 0; i < doc.NumberOfPages; i++)
                {
                    var pg = doc.GetPage(i + 1);
                    foreach (var w in pg.GetWords())
                    {
                        if (!string.IsNullOrEmpty(w.Text))
                        {
                            m.Words++;
                            m.Chars += CountNonWhitespace(w.Text);
                            if (sha != null) sha.AppendData(Encoding.UTF8.GetBytes(w.Text));
                        }
                    }
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfPigMerge(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var finished = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? UglyToad.PdfPig.PdfDocument.Open(f.Bytes) : UglyToad.PdfPig.PdfDocument.Open(f.FullPath);
                m.Pages += doc.NumberOfPages;
                for (int i = 0; i < doc.NumberOfPages; i++)
                {
                    finished.AddPage(doc, i + 1);
                }
            }
            var bytes = finished.Build();
            m.OutputBytes = bytes.Length;
            if (computeChecksum) m.Checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfPigSplit(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? UglyToad.PdfPig.PdfDocument.Open(f.Bytes) : UglyToad.PdfPig.PdfDocument.Open(f.FullPath);
                m.Pages += doc.NumberOfPages;
                for (int i = 0; i < doc.NumberOfPages; i++)
                {
                    using var output = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
                    output.AddPage(doc, i + 1);
                    var bytes = output.Build();
                    m.OutputBytes += bytes.Length;
                    if (sha != null) sha.AppendData(bytes);
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfSharpMerge(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var finished = new PdfSharp.Pdf.PdfDocument();
            foreach (var f in files)
            {
                using var input = IsMem(mode) ? new MemoryStream(f.Bytes, writable: false) : null;
                using var doc = IsMem(mode)
                    ? PdfSharp.Pdf.IO.PdfReader.Open(input!, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import)
                    : PdfSharp.Pdf.IO.PdfReader.Open(f.FullPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                m.Pages += doc.PageCount;
                for (int i = 0; i < doc.PageCount; i++)
                {
                    finished.AddPage(doc.Pages[i]);
                }
            }
            using var ms = new MemoryStream();
            finished.Save(ms, closeStream: false);
            m.OutputBytes = ms.Length;
            if (computeChecksum) m.Checksum = HashStream(ms);
            return m;
        }

        private static IterationMetrics RunPdfSharpSplit(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var input = IsMem(mode) ? new MemoryStream(f.Bytes, writable: false) : null;
                using var doc = IsMem(mode)
                    ? PdfSharp.Pdf.IO.PdfReader.Open(input!, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import)
                    : PdfSharp.Pdf.IO.PdfReader.Open(f.FullPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                m.Pages += doc.PageCount;
                for (int i = 0; i < doc.PageCount; i++)
                {
                    using var outDoc = new PdfSharp.Pdf.PdfDocument();
                    outDoc.Version = doc.Version;
                    outDoc.AddPage(doc.Pages[i]);
                    using var ms = new MemoryStream();
                    outDoc.Save(ms, closeStream: false);
                    m.OutputBytes += ms.Length;
                    if (sha != null) AppendStreamHash(sha, ms);
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfiumText(string mode, List<CorpusFile> files, bool computeChecksum) =>
            RunPdfiumTextOrWords(mode, files, computeWordBoxes: false, computeChecksum);

        private static IterationMetrics RunPdfiumWords(string mode, List<CorpusFile> files, bool computeChecksum) =>
            RunPdfiumTextOrWords(mode, files, computeWordBoxes: true, computeChecksum);

        private static unsafe IterationMetrics RunPdfiumTextOrWords(string mode, List<CorpusFile> files, bool computeWordBoxes, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> utf8Buf = stackalloc byte[8];
            double boxAccum = 0;

            foreach (var f in files)
            {
                FpdfDocumentT doc;
                byte[] pinnedArr = IsMem(mode) ? f.Bytes : null;
                fixed (byte* p = pinnedArr)
                {
                    doc = IsMem(mode)
                        ? fpdfview.FPDF_LoadMemDocument((IntPtr)p, f.Bytes.Length, null)
                        : fpdfview.FPDF_LoadDocument(f.FullPath, null);
                    if (doc == null)
                    {
                        throw new InvalidOperationException($"PDFium failed to load '{f.FullPath}'.");
                    }

                    try
                    {
                        int pgs = fpdfview.FPDF_GetPageCount(doc);
                        m.Pages += pgs;
                        for (int i = 0; i < pgs; i++)
                        {
                            var pg = fpdfview.FPDF_LoadPage(doc, i);
                            var txt = fpdf_text.FPDFTextLoadPage(pg);
                            try
                            {
                                int cc = fpdf_text.FPDFTextCountChars(txt);
                                if (cc <= 0) continue;

                                var buf = ArrayPool<char>.Shared.Rent(cc + 1);
                                try
                                {
                                    ref ushort dst = ref MemoryMarshal.Cast<char, ushort>(buf.AsSpan())[0];
                                    int written = fpdf_text.FPDFTextGetText(txt, 0, cc, ref dst);
                                    int len = Math.Max(0, written - 1);
                                    var span = buf.AsSpan(0, len);
                                    if (!computeWordBoxes)
                                    {
                                        bool inWord = false;
                                        for (int idx = 0; idx < span.Length; idx++)
                                        {
                                            char c = span[idx];
                                            if (char.IsWhiteSpace(c))
                                            {
                                                inWord = false;
                                            }
                                            else
                                            {
                                                m.Chars++;
                                                if (!inWord)
                                                {
                                                    m.Words++;
                                                    inWord = true;
                                                }
                                                if (sha != null)
                                                {
                                                    int nb = Encoding.UTF8.GetBytes(span.Slice(idx, 1), utf8Buf);
                                                    sha.AppendData(utf8Buf.Slice(0, nb));
                                                }
                                            }
                                        }
                                    }
                                    else
                                    {
                                        // Segment words and query spatial bounding boxes via FPDFTextGetCharBox
                                        int idx = 0;
                                        int textCharIdx = 0;
                                        while (idx < span.Length)
                                        {
                                            while (idx < span.Length && char.IsWhiteSpace(span[idx]))
                                            {
                                                idx++;
                                                textCharIdx++;
                                            }
                                            int start = idx;
                                            int startCharIdx = textCharIdx;
                                            while (idx < span.Length && !char.IsWhiteSpace(span[idx]))
                                            {
                                                idx++;
                                                textCharIdx++;
                                            }
                                            if (idx > start)
                                            {
                                                m.Words++;
                                                m.Chars += idx - start;
                                                double l = 0, r = 0, b = 0, t = 0;
                                                if (startCharIdx < cc)
                                                {
                                                    fpdf_text.FPDFTextGetCharBox(txt, startCharIdx, ref l, ref r, ref b, ref t);
                                                    if (textCharIdx - 1 > startCharIdx && textCharIdx - 1 < cc)
                                                    {
                                                        double l2 = 0, r2 = 0, b2 = 0, t2 = 0;
                                                        fpdf_text.FPDFTextGetCharBox(txt, textCharIdx - 1, ref l2, ref r2, ref b2, ref t2);
                                                        boxAccum += r2 - l + (t2 - b);
                                                    }
                                                    else
                                                    {
                                                        boxAccum += r - l + (t - b);
                                                    }
                                                }
                                                if (sha != null)
                                                {
                                                    for (int k = start; k < idx; k++)
                                                    {
                                                        int nb = Encoding.UTF8.GetBytes(span.Slice(k, 1), utf8Buf);
                                                        sha.AppendData(utf8Buf.Slice(0, nb));
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                finally
                                {
                                    ArrayPool<char>.Shared.Return(buf);
                                }
                            }
                            finally
                            {
                                fpdf_text.FPDFTextClosePage(txt);
                                fpdfview.FPDF_ClosePage(pg);
                            }
                        }
                    }
                    finally
                    {
                        fpdfview.FPDF_CloseDocument(doc);
                    }
                }
            }

            if (double.IsNaN(boxAccum)) m.Words--; // prevent DCE of boxAccum
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunITextMerge(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var ms = new MemoryStream();
            using var document = new iTextSharp.text.Document();
            using var copy = new iTextSharp.text.pdf.PdfCopy(document, ms) { CloseStream = false };
            document.Open();
            foreach (var f in files)
            {
                using var reader = IsMem(mode)
                    ? new iTextSharp.text.pdf.PdfReader(f.Bytes)
                    : new iTextSharp.text.pdf.PdfReader(f.FullPath);
                m.Pages += reader.NumberOfPages;
                for (int p = 1; p <= reader.NumberOfPages; p++)
                {
                    copy.AddPage(copy.GetImportedPage(reader, p));
                }
            }
            document.Close();
            m.OutputBytes = ms.Length;
            if (computeChecksum) m.Checksum = HashStream(ms);
            return m;
        }

        private static IterationMetrics RunITextSplit(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            foreach (var f in files)
            {
                using var reader = IsMem(mode)
                    ? new iTextSharp.text.pdf.PdfReader(f.Bytes)
                    : new iTextSharp.text.pdf.PdfReader(f.FullPath);
                m.Pages += reader.NumberOfPages;
                for (int p = 1; p <= reader.NumberOfPages; p++)
                {
                    using var ms = new MemoryStream();
                    using var document = new iTextSharp.text.Document();
                    using var copy = new iTextSharp.text.pdf.PdfCopy(document, ms) { CloseStream = false };
                    document.Open();
                    copy.AddPage(copy.GetImportedPage(reader, p));
                    document.Close();
                    m.OutputBytes += ms.Length;
                    if (sha != null) AppendStreamHash(sha, ms);
                }
            }
            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfLexerImages(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> metaBuf = stackalloc byte[16];

            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                foreach (var page in doc.Pages)
                {
                    using var scanner = new ImageScanner(doc.Context, page);
                    while (scanner.Advance())
                    {
                        if (scanner.TryGetImage(out var img))
                        {
                            using var imgSharp = img.GetImageSharp(doc.Context);
                            int bpp = imgSharp.PixelType.BitsPerPixel;
                            long pxBytes = (long)imgSharp.Width * imgSharp.Height * Math.Max(1, bpp / 8);
                            m.Images++;
                            m.OutputBytes += pxBytes;
                            if (sha != null)
                            {
                                BitConverter.TryWriteBytes(metaBuf[..4], imgSharp.Width);
                                BitConverter.TryWriteBytes(metaBuf[4..8], imgSharp.Height);
                                BitConverter.TryWriteBytes(metaBuf[8..16], pxBytes);
                                sha.AppendData(metaBuf);
                            }
                        }
                    }
                }
            }

            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static unsafe IterationMetrics RunPdfiumImages(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Span<byte> metaBuf = stackalloc byte[16];

            foreach (var f in files)
            {
                FpdfDocumentT doc;
                GCHandle? pin = null;
                if (IsMem(mode))
                {
                    pin = GCHandle.Alloc(f.Bytes, GCHandleType.Pinned);
                    doc = fpdfview.FPDF_LoadMemDocument(pin.Value.AddrOfPinnedObject(), f.Bytes!.Length, null);
                }
                else
                {
                    doc = fpdfview.FPDF_LoadDocument(f.FullPath, null);
                }

                try
                {
                    int pgCount = fpdfview.FPDF_GetPageCount(doc);
                    m.Pages += pgCount;
                    for (int p = 0; p < pgCount; p++)
                    {
                        var page = fpdfview.FPDF_LoadPage(doc, p);
                        try
                        {
                            int count = fpdf_edit.FPDFPageCountObjects(page);
                            for (int i = 0; i < count; i++)
                            {
                                var obj = fpdf_edit.FPDFPageGetObject(page, i);
                                CollectPdfiumImages(obj, ref m, sha, metaBuf);
                            }
                        }
                        finally
                        {
                            fpdfview.FPDF_ClosePage(page);
                        }
                    }
                }
                finally
                {
                    fpdfview.FPDF_CloseDocument(doc);
                    pin?.Free();
                }
            }

            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static void CollectPdfiumImages(FpdfPageobjectT obj, ref IterationMetrics m, IncrementalHash sha, Span<byte> metaBuf)
        {
            int objType = fpdf_edit.FPDFPageObjGetType(obj);
            if (objType == 5) // FPDF_PAGEOBJ_FORM
            {
                int count = fpdf_edit.FPDFFormObjCountObjects(obj);
                for (int i = 0; i < count; i++)
                {
                    var child = fpdf_edit.FPDFFormObjGetObject(obj, (ushort)i);
                    CollectPdfiumImages(child, ref m, sha, metaBuf);
                }
            }
            else if (objType == 3) // FPDF_PAGEOBJ_IMAGE
            {
                var bmp = fpdf_edit.FPDFImageObjGetBitmap(obj);
                if (bmp == null) return;
                try
                {
                    int w = fpdfview.FPDFBitmapGetWidth(bmp);
                    int h = fpdfview.FPDFBitmapGetHeight(bmp);
                    int stride = fpdfview.FPDFBitmapGetStride(bmp);
                    IntPtr buf = fpdfview.FPDFBitmapGetBuffer(bmp);
                    if (w <= 0 || h <= 0 || buf == IntPtr.Zero) return;
                    long pxBytes = (long)stride * h;
                    m.Images++;
                    m.OutputBytes += pxBytes;
                    if (sha != null)
                    {
                        BitConverter.TryWriteBytes(metaBuf[..4], w);
                        BitConverter.TryWriteBytes(metaBuf[4..8], h);
                        BitConverter.TryWriteBytes(metaBuf[8..16], pxBytes);
                        sha.AppendData(metaBuf);
                    }
                }
                finally
                {
                    fpdfview.FPDFBitmapDestroy(bmp);
                }
            }
        }

        private static IterationMetrics RunPdfLexerRewrite(string mode, List<CorpusFile> files, bool lazyCopy, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

            foreach (var f in files)
            {
                using var doc = IsMem(mode) ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                m.Pages += doc.Pages.Count;
                using var ms = new MemoryStream();
                if (lazyCopy)
                {
                    using var outDoc = PdfDocument.Create();
                    outDoc.Pages.AddRange(doc.Pages);
                    outDoc.SaveTo(ms);
                }
                else
                {
                    doc.SaveTo(ms);
                }
                m.OutputBytes += ms.Length;
                if (sha != null) AppendStreamHash(sha, ms);
            }

            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunPdfSharpRewrite(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

            foreach (var f in files)
            {
                using var srcDoc = IsMem(mode)
                    ? PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(f.Bytes, writable: false), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import)
                    : PdfSharp.Pdf.IO.PdfReader.Open(f.FullPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                using var outDoc = new PdfSharp.Pdf.PdfDocument();
                foreach (var page in srcDoc.Pages)
                {
                    outDoc.AddPage(page);
                }
                int pgCount = outDoc.PageCount;
                using var ms = new MemoryStream();
                outDoc.Save(ms, false);
                m.Pages += pgCount;
                m.OutputBytes += ms.Length;
                if (sha != null) AppendStreamHash(sha, ms);
            }

            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static IterationMetrics RunITextRewrite(string mode, List<CorpusFile> files, bool computeChecksum)
        {
            var m = new IterationMetrics();
            using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

            foreach (var f in files)
            {
                using var reader = IsMem(mode)
                    ? new iTextSharp.text.pdf.PdfReader(f.Bytes)
                    : new iTextSharp.text.pdf.PdfReader(f.FullPath);
                using var ms = new MemoryStream();
                using var stamper = new iTextSharp.text.pdf.PdfStamper(reader, ms);
                stamper.Writer.CloseStream = false;
                stamper.Close();
                m.Pages += reader.NumberOfPages;
                m.OutputBytes += ms.Length;
                if (sha != null) AppendStreamHash(sha, ms);
            }

            if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return m;
        }

        private static void RecordChar(char c, ref IterationMetrics m, ref bool inWord, IncrementalHash sha, Span<byte> utf8Buf)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
                return;
            }
            m.Chars++;
            if (!inWord)
            {
                m.Words++;
                inWord = true;
            }
            if (sha != null)
            {
                ReadOnlySpan<char> single = stackalloc char[1] { c };
                int nb = Encoding.UTF8.GetBytes(single, utf8Buf);
                sha.AppendData(utf8Buf.Slice(0, nb));
            }
        }

        private static long CountNonWhitespace(string s)
        {
            long count = 0;
            foreach (char c in s)
            {
                if (!char.IsWhiteSpace(c)) count++;
            }
            return count;
        }

        private static string HashStream(MemoryStream ms)
        {
            if (ms.TryGetBuffer(out var seg))
            {
                return Convert.ToHexString(SHA256.HashData(seg.AsSpan())).ToLowerInvariant();
            }
            return Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
        }

        private static void AppendStreamHash(IncrementalHash sha, MemoryStream ms)
        {
            if (ms.TryGetBuffer(out var seg))
            {
                sha.AppendData(seg.AsSpan());
            }
            else
            {
                sha.AppendData(ms.ToArray());
            }
        }

        private static long GetPeakRssBytes()
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/self/status"))
            {
                foreach (var line in File.ReadLines("/proc/self/status"))
                {
                    if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
                    {
                        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && long.TryParse(parts[1], out long kb))
                        {
                            return kb * 1024L;
                        }
                    }
                }
            }

            using var proc = Process.GetCurrentProcess();
            return proc.PeakWorkingSet64;
        }

        private static void WriteResultJson(
            RunOptions opts,
            int inputFiles,
            long inputBytes,
            int manifestPages,
            double[] timingsUs,
            long peakRss,
            IterationMetrics metrics)
        {
            var sorted = (double[])timingsUs.Clone();
            Array.Sort(sorted);
            double n = sorted.Length;
            double meanUs = timingsUs.Average();
            double medianUs = sorted.Length % 2 == 1
                ? sorted[sorted.Length / 2]
                : 0.5 * (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]);
            int p95Idx = Math.Min(sorted.Length - 1, (int)Math.Ceiling(0.95 * sorted.Length) - 1);
            double p95Us = sorted[Math.Max(0, p95Idx)];
            double variance = sorted.Length > 1
                ? timingsUs.Sum(x => (x - meanUs) * (x - meanUs)) / (sorted.Length - 1)
                : 0.0;
            double stddevUs = Math.Sqrt(variance);
            double minUs = sorted[0];
            double maxUs = sorted[^1];
            double sec = medianUs / 1_000_000.0;
            double mbPerSec = sec > 0 ? (inputBytes / (1024.0 * 1024.0)) / sec : 0.0;
            int pages = metrics.Pages > 0 ? metrics.Pages : manifestPages;
            double pagesPerSec = sec > 0 ? pages / sec : 0.0;

            string version = opts.Library switch
            {
                "pdfpig" => GetVer(typeof(UglyToad.PdfPig.PdfDocument)),
                "pdfsharp" => GetVer(typeof(PdfSharp.Pdf.PdfDocument)),
                "pdfium" => GetVer(typeof(fpdfview)),
                "itextsharp" => GetVer(typeof(iTextSharp.text.pdf.PdfReader)),
                _ => GetVer(typeof(PdfDocument))
            };

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("schema_version", 1);
                w.WriteString("library", opts.Library);
                w.WriteString("version", version);
                w.WriteString("runtime", $".NET {Environment.Version}");
                w.WriteString("ecosystem", "dotnet");
                w.WriteString("task", opts.Task);
                w.WriteString("suite", opts.Suite);
                w.WriteString("mode", opts.Mode);
                w.WriteNumber("input_bytes", inputBytes);
                w.WriteNumber("input_files", inputFiles);

                w.WriteStartArray("iterations_us");
                foreach (var t in timingsUs) w.WriteNumberValue(Math.Round(t, 3));
                w.WriteEndArray();

                w.WriteStartObject("summary");
                w.WriteNumber("median_us", Math.Round(medianUs, 3));
                w.WriteNumber("mean_us", Math.Round(meanUs, 3));
                w.WriteNumber("p95_us", Math.Round(p95Us, 3));
                w.WriteNumber("stddev_us", Math.Round(stddevUs, 3));
                w.WriteNumber("min_us", Math.Round(minUs, 3));
                w.WriteNumber("max_us", Math.Round(maxUs, 3));
                w.WriteNumber("mb_per_sec", Math.Round(mbPerSec, 3));
                w.WriteNumber("pages_per_sec", Math.Round(pagesPerSec, 3));
                w.WriteEndObject();

                w.WriteNumber("peak_rss_bytes", peakRss);

                w.WriteStartObject("verification");
                w.WriteNumber("pages", pages);
                w.WriteNumber("chars", metrics.Chars);
                w.WriteNumber("words", metrics.Words);
                w.WriteNumber("images", metrics.Images);
                w.WriteNumber("output_bytes", metrics.OutputBytes);
                w.WriteString("checksum", metrics.Checksum);
                w.WriteEndObject();

                w.WriteEndObject();
            }

            Console.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }
}

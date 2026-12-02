using PdfLexer.Content;
using PdfLexer.Serializers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PdfLexer.AotBenchCli
{
    internal static class Program
    {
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

            if (args.Length > 0 && args[0] == "cli-text")
            {
                return RunCliText(args[1], args[2]);
            }
            if (args.Length > 0 && args[0] == "cli-merge")
            {
                return RunCliMerge(args[1], args.Skip(2).ToArray());
            }
            if (args.Length > 0 && args[0] == "cli-split")
            {
                return RunCliSplit(args[1], args[2]);
            }
            if (args.Length > 0 && args[0] == "cli-rewrite")
            {
                return RunCliRewrite(args[1], args[2]);
            }

            string task = null, manifest = null, suite = null, mode = "mem", library = "pdflexer-aot", corpusDir = null;
            int warmup = 1, iters = 5;
            bool listLibraries = false;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--list-libraries": listLibraries = true; break;
                    case "--task": task = args[++i].ToLowerInvariant(); break;
                    case "--manifest": manifest = args[++i]; break;
                    case "--suite": suite = args[++i]; break;
                    case "--warmup": warmup = int.Parse(args[++i]); break;
                    case "--iters": iters = int.Parse(args[++i]); break;
                    case "--mode": mode = args[++i].ToLowerInvariant(); break;
                    case "--library": library = args[++i].ToLowerInvariant(); break;
                    case "--corpus-dir": corpusDir = args[++i]; break;
                }
            }

            if (listLibraries)
            {
                PrintCatalog();
                return 0;
            }

            if (string.IsNullOrWhiteSpace(task) || string.IsNullOrWhiteSpace(manifest) || string.IsNullOrWhiteSpace(suite))
            {
                Console.Error.WriteLine("Usage: --task <text|words|merge|split|rewrite> --manifest <path> --suite <name> [...] OR cli-text / cli-merge / cli-split / cli-rewrite");
                return 2;
            }

            var files = LoadCorpusFiles(manifest, suite, corpusDir, mode);
            long inputBytes = files.Sum(f => f.FileSize);
            int manifestPages = files.Sum(f => f.ManifestPages);

            for (int w = 0; w < warmup; w++)
            {
                _ = ExecuteOnce(library, task, mode, files, computeChecksum: false);
            }

            var timingsUs = new double[iters];
            for (int it = 0; it < iters; it++)
            {
                long t0 = Stopwatch.GetTimestamp();
                _ = ExecuteOnce(library, task, mode, files, computeChecksum: false);
                long t1 = Stopwatch.GetTimestamp();
                timingsUs[it] = (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency;
            }

            long peakRss = GetPeakRssBytes();
            var finalMetrics = ExecuteOnce(library, task, mode, files, computeChecksum: true);

            WriteResultJson(library, task, suite, mode, files.Count, inputBytes, manifestPages, timingsUs, peakRss, finalMetrics);
            return 0;
        }

        private static int RunCliText(string inputPath, string outputPath)
        {
            using var doc = PdfDocument.Open(inputPath);
            using var fs = File.Create(outputPath);
            using var sw = new StreamWriter(fs, new UTF8Encoding(false));
            foreach (var page in doc.Pages)
            {
                using var reader = new SimpleWordScanner(doc.Context, page);
                bool first = true;
                while (reader.Advance())
                {
                    if (!first) sw.Write(' ');
                    sw.Write(reader.CurrentWord);
                    first = false;
                }
                sw.WriteLine();
            }
            return 0;
        }

        private static int RunCliMerge(string outputPath, string[] inputPaths)
        {
            using var fs = File.Create(outputPath);
            using var sw = new StreamingWriter(fs);
            foreach (var p in inputPaths)
            {
                using var doc = PdfDocument.Open(p);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return 0;
        }

        private static int RunCliSplit(string inputPath, string outDir)
        {
            Directory.CreateDirectory(outDir);
            using var doc = PdfDocument.Open(inputPath);
            for (int i = 0; i < doc.Pages.Count; i++)
            {
                var outPath = Path.Combine(outDir, $"page_{i + 1:D4}.pdf");
                using var fs = File.Create(outPath);
                using var sw = new StreamingWriter(fs);
                sw.AddPage(doc.Pages[i]);
                sw.Complete(new PdfDictionary());
            }
            return 0;
        }

        private static int RunCliRewrite(string inputPath, string outputPath)
        {
            using var doc = PdfDocument.Open(inputPath);
            using var fs = File.Create(outputPath);
            doc.SaveTo(fs);
            return 0;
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

        private static void PrintCatalog()
        {
            var ver = GetVer(typeof(PdfDocument));
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("ecosystem", "dotnet-aot");
                w.WriteString("runtime", $".NET {Environment.Version} NativeAOT");
                w.WriteStartArray("libraries");

                WriteLib(w, "pdflexer-aot", ver, new[] { "text", "words", "merge", "split", "rewrite" });
                WriteLib(w, "pdflexer-aot-lazy", ver, new[] { "rewrite" });
                WriteLib(w, "pdflexer-aot-structured", ver, new[] { "text", "words" });
                WriteLib(w, "pdflexer-aot-streaming", ver, new[] { "merge", "split" });

                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));

            static void WriteLib(Utf8JsonWriter w, string name, string ver, string[] tasks)
            {
                w.WriteStartObject();
                w.WriteString("library", name);
                w.WriteString("version", ver);
                w.WriteBoolean("available", true);
                w.WriteStartArray("tasks");
                foreach (var t in tasks) w.WriteStringValue(t);
                w.WriteEndArray();
                w.WriteStartArray("modes");
                w.WriteStringValue("mem");
                w.WriteStringValue("disk");
                w.WriteEndArray();
                w.WriteEndObject();
            }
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

            var suiteEl = root.GetProperty("suites").GetProperty(suiteName);
            bool preload = mode == "mem";
            var result = new List<CorpusFile>();
            foreach (var f in suiteEl.GetProperty("files").EnumerateArray())
            {
                var rel = f.GetProperty("path").GetString()!;
                var fullPath = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (!File.Exists(fullPath))
                {
                    fullPath = Path.GetFullPath(Path.Combine(repoRoot, defaultRel, rel));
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
            bool isMem = mode == "mem";
            bool streaming = library.Contains("streaming", StringComparison.Ordinal);
            bool structured = library.Contains("structured", StringComparison.Ordinal);
            var m = new IterationMetrics();

            if (task == "text")
            {
                using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                Span<byte> utf8Buf = stackalloc byte[8];
                foreach (var f in files)
                {
                    using var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                    m.Pages += doc.Pages.Count;
                    foreach (var page in doc.Pages)
                    {
                        bool inWord = false;
                        if (structured)
                        {
                            var text = page.GetStructuredText(doc.Context).GetText();
                            foreach (var ch in text)
                            {
                                RecordChar(ch, ref m, ref inWord, sha, utf8Buf);
                            }
                        }
                        else
                        {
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
                        }
                        if (inWord) m.Words++;
                    }
                }
                if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                return m;
            }
            if (task == "words")
            {
                using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                foreach (var f in files)
                {
                    using var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                    m.Pages += doc.Pages.Count;
                    foreach (var page in doc.Pages)
                    {
                        if (structured)
                        {
                            var st = page.GetStructuredText(doc.Context);
                            foreach (var sw in st.Words)
                            {
                                if (!string.IsNullOrEmpty(sw.Text))
                                {
                                    _ = sw.BoundingBox;
                                    m.Words++;
                                    foreach (var c in sw.Text) { if (!char.IsWhiteSpace(c)) m.Chars++; }
                                    if (sha != null) sha.AppendData(Encoding.UTF8.GetBytes(sw.Text));
                                }
                            }
                        }
                        else
                        {
                            using var scanner = new SimpleWordScanner(doc.Context, page);
                            while (scanner.Advance())
                            {
                                var w = scanner.CurrentWord;
                                if (!string.IsNullOrEmpty(w))
                                {
                                    m.Words++;
                                    foreach (var c in w) { if (!char.IsWhiteSpace(c)) m.Chars++; }
                                    if (sha != null) sha.AppendData(Encoding.UTF8.GetBytes(w));
                                }
                            }
                        }
                    }
                }
                if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                return m;
            }
            if (task == "merge")
            {
                if (streaming)
                {
                    using var ms = new MemoryStream();
                    using var sw = new StreamingWriter(ms);
                    foreach (var f in files)
                    {
                        using var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                        m.Pages += doc.Pages.Count;
                        foreach (var p in doc.Pages) sw.AddPage(p);
                    }
                    sw.Complete(new PdfDictionary());
                    m.OutputBytes = ms.Length;
                    if (computeChecksum) m.Checksum = Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
                    return m;
                }
                using var finished = PdfDocument.Create();
                var opened = new List<PdfDocument>(files.Count);
                try
                {
                    foreach (var f in files)
                    {
                        var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
                        opened.Add(doc);
                        m.Pages += doc.Pages.Count;
                        finished.Pages.AddRange(doc.Pages);
                    }
                    using var ms = new MemoryStream();
                    finished.SaveTo(ms);
                    m.OutputBytes = ms.Length;
                    if (computeChecksum) m.Checksum = Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
                    return m;
                }
                finally
                {
                    foreach (var d in opened) d.Dispose();
                }
            }
            if (task == "split")
            {
                using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                foreach (var f in files)
                {
                    using var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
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
                        if (sha != null) sha.AppendData(ms.ToArray());
                    }
                }
                if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                return m;
            }
            if (task == "rewrite")
            {
                bool lazyCopy = library.Contains("lazy", StringComparison.Ordinal);
                using var sha = computeChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                foreach (var f in files)
                {
                    using var doc = isMem ? PdfDocument.Open(f.Bytes) : PdfDocument.Open(f.FullPath);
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
                    if (sha != null) sha.AppendData(ms.ToArray());
                }
                if (sha != null) m.Checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                return m;
            }

            throw new NotSupportedException($"Unsupported task '{task}'.");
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
            string library,
            string task,
            string suite,
            string mode,
            int inputFiles,
            long inputBytes,
            int manifestPages,
            double[] timingsUs,
            long peakRss,
            IterationMetrics metrics)
        {
            var sorted = (double[])timingsUs.Clone();
            Array.Sort(sorted);
            double meanUs = timingsUs.Average();
            double medianUs = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : 0.5 * (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]);
            int p95Idx = Math.Min(sorted.Length - 1, (int)Math.Ceiling(0.95 * sorted.Length) - 1);
            double p95Us = sorted[Math.Max(0, p95Idx)];
            double variance = sorted.Length > 1 ? timingsUs.Sum(x => (x - meanUs) * (x - meanUs)) / (sorted.Length - 1) : 0.0;
            double stddevUs = Math.Sqrt(variance);
            double sec = medianUs / 1_000_000.0;
            double mbPerSec = sec > 0 ? (inputBytes / (1024.0 * 1024.0)) / sec : 0.0;
            int pages = metrics.Pages > 0 ? metrics.Pages : manifestPages;
            double pagesPerSec = sec > 0 ? pages / sec : 0.0;
            var ver = GetVer(typeof(PdfDocument));

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("schema_version", 1);
                w.WriteString("library", library);
                w.WriteString("version", ver);
                w.WriteString("runtime", $".NET {Environment.Version} NativeAOT");
                w.WriteString("ecosystem", "dotnet-aot");
                w.WriteString("task", task);
                w.WriteString("suite", suite);
                w.WriteString("mode", mode);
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
                w.WriteNumber("min_us", Math.Round(sorted[0], 3));
                w.WriteNumber("max_us", Math.Round(sorted[^1], 3));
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

using PDFiumCore;
using System;
using System.IO;
using System.Text;

namespace PdfLexer.Benchmarks
{
    /// <summary>
    /// Resolves repository paths and loads PDFs for benchmarks from tracked test fixtures
    /// or an optional PDFLEXER_BENCH_CORPUS override directory.
    /// </summary>
    public static class BenchmarkCorpus
    {
        private static readonly object InitLock = new object();
        private static bool _initialized;
        private static bool _pdfiumInitialized;
        private static string _repoRoot;

        public static string RepoRoot
        {
            get
            {
                if (_repoRoot != null)
                {
                    return _repoRoot;
                }

                _repoRoot = ResolveRepoRoot();
                return _repoRoot;
            }
        }

        public static string DefaultPdfRoot => Path.Combine(RepoRoot, "test", "pdfs", "pdfjs");

        public static string CorpusRoot
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("PDFLEXER_BENCH_CORPUS");
                if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
                {
                    return Path.GetFullPath(env);
                }
                return DefaultPdfRoot;
            }
        }

        public static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_initialized)
                {
                    return;
                }

                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                CMaps.AddKnownPdfCMaps();
                _initialized = true;
            }
        }

        public static void InitPdfium()
        {
            EnsureInitialized();
            if (_pdfiumInitialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_pdfiumInitialized)
                {
                    return;
                }

                fpdfview.FPDF_InitLibrary();
                _pdfiumInitialized = true;
            }
        }

        public static string GetPdfPath(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("PDF name cannot be empty.", nameof(name));
            }

            var normalized = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? name
                : name + ".pdf";

            var corpusPath = Path.Combine(CorpusRoot, normalized);
            if (File.Exists(corpusPath))
            {
                return corpusPath;
            }

            if (!string.Equals(CorpusRoot, DefaultPdfRoot, StringComparison.OrdinalIgnoreCase))
            {
                var fallbackPath = Path.Combine(DefaultPdfRoot, normalized);
                if (File.Exists(fallbackPath))
                {
                    return fallbackPath;
                }
            }

            var repoTestRoot = Path.Combine(RepoRoot, "test", "pdfs");
            foreach (var extraDir in new[] { Path.Combine(repoTestRoot, "pdfrs"), repoTestRoot })
            {
                var extraPath = Path.Combine(extraDir, normalized);
                if (File.Exists(extraPath))
                {
                    return extraPath;
                }
            }

            throw new FileNotFoundException(
                $"Benchmark PDF '{normalized}' was not found in '{CorpusRoot}' or fallback test corpus directories.",
                corpusPath);
        }

        public static byte[] ReadPdfBytes(string name)
        {
            EnsureInitialized();
            return File.ReadAllBytes(GetPdfPath(name));
        }

        public static string TryGetOptionalImgsDir()
        {
            var dir = Path.Combine(RepoRoot, "test", "imgs");
            if (Directory.Exists(dir))
            {
                foreach (var _ in Directory.EnumerateFiles(dir, "*.pdf"))
                {
                    return dir;
                }
            }
            return null;
        }

        private static string ResolveRepoRoot()
        {
            var starts = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
            foreach (var start in starts)
            {
                if (string.IsNullOrWhiteSpace(start))
                {
                    continue;
                }

                var dir = new DirectoryInfo(Path.GetFullPath(start));
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "PdfLexer.sln")))
                    {
                        return dir.FullName;
                    }
                    dir = dir.Parent;
                }
            }

            throw new DirectoryNotFoundException(
                $"Could not locate repository root containing PdfLexer.sln starting from '{AppContext.BaseDirectory}' or '{Environment.CurrentDirectory}'.");
        }
    }
}

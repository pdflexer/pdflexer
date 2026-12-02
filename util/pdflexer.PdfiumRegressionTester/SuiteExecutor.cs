using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using pdflexer.PdfiumRegressionTester.Tests;
using PdfLexer;

namespace pdflexer.PdfiumRegressionTester;

internal static class SuiteExecutor
{
    public static readonly string[] AllSuites =
    {
        "quicksave",
        "rebuild",
        "dedup",
        "model-rebuild",
        "merge",
        "text",
        "semantic"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string NormalizeSuiteName(string suite)
    {
        return suite.Trim().ToLowerInvariant() switch
        {
            "semantic-text" => "semantic",
            var other => other
        };
    }

    public static List<string> ParseSuites(string typeArg)
    {
        if (string.IsNullOrWhiteSpace(typeArg))
        {
            return new List<string> { "rebuild" };
        }

        var raw = typeArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var suites = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in raw)
        {
            if (item.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in AllSuites)
                {
                    if (seen.Add(s))
                    {
                        suites.Add(s);
                    }
                }
                continue;
            }

            var norm = NormalizeSuiteName(item);
            if (!AllSuites.Contains(norm, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Unknown test suite '{item}'. Valid suites: {string.Join(", ", AllSuites)}, all.");
            }

            if (seen.Add(norm))
            {
                suites.Add(norm);
            }
        }

        return suites;
    }

    public static string ResolveDataDir(string? dataArg)
    {
        if (!string.IsNullOrWhiteSpace(dataArg) && dataArg != ".")
        {
            return Path.GetFullPath(dataArg);
        }

        if (File.Exists(Path.Combine(Environment.CurrentDirectory, "rebuild.pdf-info.jsonl"))
            || Directory.Exists(Path.Combine(Environment.CurrentDirectory, "baselines")))
        {
            return Path.GetFullPath(Environment.CurrentDirectory);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "util", "pdflexer.PdfiumRegressionTester");
            if (File.Exists(Path.Combine(candidate, "rebuild.pdf-info.jsonl")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        return Path.GetFullPath(string.IsNullOrWhiteSpace(dataArg) ? "." : dataArg);
    }

    public static Dictionary<string, ErrInfo> LoadBaseline(string dataDir, string suite)
    {
        var map = new Dictionary<string, ErrInfo>(StringComparer.Ordinal);
        var path = Path.Combine(dataDir, suite + ".pdf-info.jsonl");
        if (!File.Exists(path))
        {
            return map;
        }

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var info = JsonSerializer.Deserialize<ErrInfo>(line, JsonOptions);
            if (info != null && !string.IsNullOrEmpty(info.PdfName))
            {
                map[info.PdfName] = info;
            }
        }
        return map;
    }

    public static List<string> DiscoverPdfs(
        string? pdfsDir,
        bool includeNeedRepair,
        string[]? pdfPaths,
        string? pdfListPath,
        string? filterGlob)
    {
        var collected = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(string p)
        {
            var full = Path.GetFullPath(p);
            if (!File.Exists(full))
            {
                throw new FileNotFoundException($"Input PDF not found: {p}", full);
            }
            if (seen.Add(full))
            {
                collected.Add(full);
            }
        }

        if (pdfPaths != null && pdfPaths.Length > 0)
        {
            foreach (var p in pdfPaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    AddIfValid(p);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(pdfListPath))
        {
            if (!File.Exists(pdfListPath))
            {
                throw new FileNotFoundException($"PDF list file not found: {pdfListPath}", pdfListPath);
            }

            var listDir = Path.GetDirectoryName(Path.GetFullPath(pdfListPath)) ?? Environment.CurrentDirectory;
            foreach (var rawLine in File.ReadLines(pdfListPath))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                {
                    continue;
                }

                string resolved;
                if (Path.IsPathRooted(line))
                {
                    resolved = line;
                }
                else if (!string.IsNullOrWhiteSpace(pdfsDir) && File.Exists(Path.Combine(pdfsDir, line)))
                {
                    resolved = Path.Combine(pdfsDir, line);
                }
                else if (File.Exists(Path.Combine(listDir, line)))
                {
                    resolved = Path.Combine(listDir, line);
                }
                else
                {
                    resolved = !string.IsNullOrWhiteSpace(pdfsDir) ? Path.Combine(pdfsDir, line) : line;
                }

                AddIfValid(resolved);
            }
        }

        if (collected.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(pdfsDir) || !Directory.Exists(pdfsDir))
            {
                throw new DirectoryNotFoundException("No --pdf/--pdf-list files provided and --pdfs directory was not found.");
            }

            foreach (var f in Directory.GetFiles(pdfsDir, "*.pdf", SearchOption.TopDirectoryOnly))
            {
                AddIfValid(f);
            }

            if (includeNeedRepair)
            {
                var repairDir = Path.Combine(pdfsDir, "need_repair");
                if (Directory.Exists(repairDir))
                {
                    foreach (var f in Directory.GetFiles(repairDir, "*.pdf", SearchOption.TopDirectoryOnly))
                    {
                        AddIfValid(f);
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(filterGlob))
        {
            var regex = GlobToRegex(filterGlob);
            collected = collected.Where(p => regex.IsMatch(Path.GetFileName(p))).ToList();
        }

        collected.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
        return collected;
    }

    public static int GetEffectiveMaxPages(string suite, int? maxPagesArg)
    {
        if (maxPagesArg.HasValue)
        {
            return maxPagesArg.Value <= 0 ? 0 : maxPagesArg.Value;
        }
        return suite == "model-rebuild" ? 10 : 0;
    }

    public static (List<string> Eligible, List<SkippedPdfRecord> Skipped) FilterByMaxPages(
        IReadOnlyList<string> pdfs,
        string suite,
        int? maxPagesArg)
    {
        var limit = GetEffectiveMaxPages(suite, maxPagesArg);
        if (limit <= 0)
        {
            return (pdfs.ToList(), new List<SkippedPdfRecord>());
        }

        var eligible = new List<string>(pdfs.Count);
        var skipped = new List<SkippedPdfRecord>();

        foreach (var file in pdfs)
        {
            try
            {
                using var doc = PdfDocument.Open(File.ReadAllBytes(file));
                var pageCount = doc.Pages.Count;
                if (pageCount > limit)
                {
                    skipped.Add(new SkippedPdfRecord
                    {
                        PdfName = Path.GetFileName(file),
                        InputPath = file,
                        PageCount = pageCount,
                        Reason = $"Page count {pageCount} exceeds --max-pages limit ({limit})."
                    });
                    continue;
                }
            }
            catch
            {
                // Let the suite runner surface corrupt/encrypted PDF errors cleanly
            }

            eligible.Add(file);
        }

        return (eligible, skipped);
    }

    public static List<FileTestOutcome> RunBatchInProcess(
        SuiteRunConfig config,
        IReadOnlyList<string> pdfPaths,
        Dictionary<string, ErrInfo> baselineMap,
        string workerTag = "",
        Action<string>? onStartPdf = null,
        Action<FileTestOutcome>? onCompletedOutcome = null,
        bool consoleProgress = true)
    {
        Directory.CreateDirectory(config.OutputDir);
        var outcomes = new List<FileTestOutcome>(pdfPaths.Count);

        switch (config.Suite)
        {
            case "text":
            {
                var tester = new TextTests(NullLogger.Instance, dataDir: config.DataDir);
                foreach (var file in pdfPaths)
                {
                    if (consoleProgress) { Console.WriteLine($"Starting {file}"); }
                    onStartPdf?.Invoke(file);
                    CheckTestFaultInjection(file);

                    var outcome = tester.RunOneDetailed(file, config.OutputDir, baselineMap, config.AlwaysDumpOverlays);
                    outcomes.Add(outcome);
                    onCompletedOutcome?.Invoke(outcome);
                }
                break;
            }
            case "semantic":
            {
                var semanticTester = new SemanticTextTests();
                foreach (var file in pdfPaths)
                {
                    if (consoleProgress) { Console.WriteLine($"Starting {file}"); }
                    onStartPdf?.Invoke(file);
                    CheckTestFaultInjection(file);

                    var outcome = semanticTester.RunOneDetailed(
                        file,
                        config.OutputDir,
                        config.DataDir,
                        baselineMap,
                        config.KeepOutputs,
                        config.AlwaysDumpOverlays);
                    outcomes.Add(outcome);
                    onCompletedOutcome?.Invoke(outcome);
                }
                break;
            }
            case "merge":
            {
                var mergeRunner = new MergeSuiteRunner(baselineMap, config);
                var mergeOutcomes = mergeRunner.RunBatch(
                    pdfPaths,
                    workerTag,
                    file =>
                    {
                        if (consoleProgress) { Console.WriteLine($"Starting {file}"); }
                        onStartPdf?.Invoke(file);
                        CheckTestFaultInjection(file);
                    },
                    outcome =>
                    {
                        outcomes.Add(outcome);
                        onCompletedOutcome?.Invoke(outcome);
                    });
                if (outcomes.Count == 0 && mergeOutcomes.Count > 0)
                {
                    outcomes.AddRange(mergeOutcomes);
                }
                break;
            }
            case "quicksave":
            case "dedup":
            case "rebuild":
            case "model-rebuild":
            {
                ITest suite = config.Suite switch
                {
                    "quicksave" => new QuickSave(),
                    "dedup" => new Dedup(),
                    "rebuild" => new Rebuild(),
                    "model-rebuild" => new ModelRebuild(),
                    _ => throw new InvalidOperationException($"Unsupported suite: {config.Suite}")
                };

                var runner = new TestRunner(baselineMap, config);
                foreach (var file in pdfPaths)
                {
                    if (consoleProgress) { Console.WriteLine($"Starting {file}"); }
                    onStartPdf?.Invoke(file);
                    CheckTestFaultInjection(file);

                    var outcome = runner.RunTest(suite, file, config.OutputDir);
                    outcomes.Add(outcome);
                    onCompletedOutcome?.Invoke(outcome);
                }
                break;
            }
            default:
                throw new ArgumentException($"Unknown suite '{config.Suite}'.");
        }

        return outcomes;
    }

    public static void WriteSuiteLogs(
        string outputDir,
        string suite,
        string index,
        IReadOnlyList<FileTestOutcome> outcomes)
    {
        Directory.CreateDirectory(outputDir);
        var logPrefix = suite + index;

        using var lo = new FileStream(Path.Combine(outputDir, logPrefix + ".log"), FileMode.Create, FileAccess.Write, FileShare.Read);
        using var er = new FileStream(Path.Combine(outputDir, logPrefix + ".err.jsonl"), FileMode.Create, FileAccess.Write, FileShare.Read);
        using var re = new FileStream(Path.Combine(outputDir, logPrefix + ".res.jsonl"), FileMode.Create, FileAccess.Write, FileShare.Read);

        using var writer = new StreamWriter(lo);
        using var errInfo = new StreamWriter(er);
        using var summary = new StreamWriter(re);

        foreach (var outcome in outcomes)
        {
            writer.WriteLine($"[{outcome.PdfName}] {outcome.RunResult} ({outcome.Info.Status}) ({outcome.DurationMs} ms) {outcome.Message}");
            errInfo.WriteLine(JsonSerializer.Serialize(outcome.Info));
            summary.WriteLine(JsonSerializer.Serialize(new
            {
                Result = outcome.RunResult.ToString(),
                Status = outcome.Info.Status.ToString(),
                outcome.PdfName,
                outcome.Message,
                outcome.DurationMs,
                outcome.ChangedPixels,
                outcome.TotalPixels,
                outcome.DiffRatio,
                outcome.ReviewWarnings,
                outcome.NotApplicableReason,
                ReviewPath = outcome.Artifacts.SemanticReviewTxt
            }));
        }
    }

    private static void CheckTestFaultInjection(string filePath)
    {
        var name = Path.GetFileName(filePath);
        var crashTarget = Environment.GetEnvironmentVariable("PDFLEXER_TEST_CRASH_PDF");
        if (!string.IsNullOrWhiteSpace(crashTarget) && name.Equals(crashTarget, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"[FaultInjection] Simulating worker crash on {name}");
            Console.Error.Flush();
            Environment.Exit(139);
        }

        var hangTarget = Environment.GetEnvironmentVariable("PDFLEXER_TEST_HANG_PDF");
        if (!string.IsNullOrWhiteSpace(hangTarget) && name.Equals(hangTarget, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"[FaultInjection] Simulating worker hang on {name}");
            Console.Error.Flush();
            Thread.Sleep(Timeout.Infinite);
        }
    }

    private static Regex GlobToRegex(string glob)
    {
        var escaped = Regex.Escape(glob)
            .Replace("\\*", ".*")
            .Replace("\\?", ".");
        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

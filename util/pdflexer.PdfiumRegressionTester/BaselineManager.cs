using System.Text;
using System.Text.Json;

namespace pdflexer.PdfiumRegressionTester;

internal static class BaselineManager
{
    public static readonly IReadOnlySet<string> AllowedCategories = new HashSet<string>(StringComparer.Ordinal)
    {
        "bug-fixed",
        "intentional-change",
        "pdfium-discrepancy",
        "malformed-pdf",
        "accepted-non-goal"
    };

    public static int UpdateBaseline(
        string suiteArg,
        string fromPath,
        string dataDir,
        string reason,
        string category = "bug-fixed",
        bool onlyImprovements = false,
        bool all = false,
        bool allowRegressions = false,
        bool dryRun = false)
    {
        var suite = SuiteExecutor.NormalizeSuiteName(suiteArg);
        if (!SuiteExecutor.AllSuites.Contains(suite, StringComparer.Ordinal))
        {
            Console.Error.WriteLine($"Unknown suite '{suiteArg}'.");
            return 2;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            Console.Error.WriteLine("--reason is required when updating baselines.");
            return 2;
        }

        if (!AllowedCategories.Contains(category))
        {
            Console.Error.WriteLine($"Invalid --category '{category}'. Allowed: {string.Join(", ", AllowedCategories)}");
            return 2;
        }

        var resolvedData = SuiteExecutor.ResolveDataDir(dataDir);
        var baselinePath = Path.Combine(resolvedData, suite + ".pdf-info.jsonl");
        var baseline = SuiteExecutor.LoadBaseline(resolvedData, suite);
        var candidates = LoadCandidateEntries(fromPath, suite);

        if (candidates.Count == 0)
        {
            Console.Error.WriteLine($"No candidate outcomes found for suite '{suite}' at '{fromPath}'.");
            return 1;
        }

        var improvements = new List<(string Pdf, ErrInfo NewInfo, string Msg)>();
        var regressions = new List<(string Pdf, ErrInfo NewInfo, string Msg)>();
        var newEntries = new List<(string Pdf, ErrInfo NewInfo, string Msg)>();
        var errorIncreases = new List<(string Pdf, ErrInfo NewInfo, string Msg)>();
        var statusChanges = new List<(string Pdf, ErrInfo NewInfo, string Msg)>();
        var crashedOrTimedOut = new List<string>();

        foreach (var cand in candidates.OrderBy(c => c.PdfName, StringComparer.OrdinalIgnoreCase))
        {
            if (cand.Status is TestStatus.WorkerCrash or TestStatus.Timeout)
            {
                crashedOrTimedOut.Add($"{cand.PdfName} ({cand.Status})");
                continue;
            }

            baseline.TryGetValue(cand.PdfName, out var existing);
            var (runResult, message, _) = TransitionClassifier.Classify(existing, cand);

            switch (runResult)
            {
                case RunResult.Improvement:
                    improvements.Add((cand.PdfName, cand, message));
                    break;
                case RunResult.Regression:
                    regressions.Add((cand.PdfName, cand, message));
                    break;
                case RunResult.NewTest:
                    newEntries.Add((cand.PdfName, cand, message));
                    break;
                case RunResult.MatchErrorIncrease:
                    errorIncreases.Add((cand.PdfName, cand, message));
                    break;
                case RunResult.StatusChanged:
                    statusChanges.Add((cand.PdfName, cand, message));
                    break;
            }
        }

        Console.WriteLine($"Baseline delta for '{suite}': {improvements.Count} improvements, {regressions.Count} regressions, {newEntries.Count} new, {errorIncreases.Count} error-increases, {statusChanges.Count} status-changes, {crashedOrTimedOut.Count} crash/timeout skipped.");

        if (!onlyImprovements && (regressions.Count > 0 || errorIncreases.Count > 0) && !allowRegressions)
        {
            Console.Error.WriteLine("Refusing to absorb regressions or error increases without --allow-regressions (or pass --only-improvements).");
            foreach (var r in regressions.Take(20))
            {
                Console.Error.WriteLine($"  REGRESSION: {r.Pdf} — {r.Msg}");
            }
            foreach (var e in errorIncreases.Take(20))
            {
                Console.Error.WriteLine($"  ERROR_INCREASE: {e.Pdf} — {e.Msg}");
            }
            return 1;
        }

        var now = DateTime.UtcNow.ToString("O");
        var commit = ReportGenerator.TryGetGitSha(resolvedData);
        var updatedMap = new Dictionary<string, ErrInfo>(baseline, StringComparer.Ordinal);
        var applied = new List<(string Pdf, string Kind, string Detail)>();

        void Apply(string pdf, ErrInfo info, string kind, string detail)
        {
            var copy = new ErrInfo
            {
                PdfName = info.PdfName,
                Errs = info.Errs,
                ErrCount = info.ErrCount,
                FailedPages = info.FailedPages,
                Failure = info.Failure,
                FailureMsg = info.FailureMsg,
                Status = info.Status,
                Category = category,
                Reason = reason,
                UpdatedAt = now,
                Commit = commit
            };
            updatedMap[pdf] = copy;
            applied.Add((pdf, kind, detail));
        }

        foreach (var item in improvements)
        {
            Apply(item.Pdf, item.NewInfo, "Improvement", item.Msg);
        }

        if (!onlyImprovements)
        {
            foreach (var item in newEntries)
            {
                Apply(item.Pdf, item.NewInfo, "NewTest", item.Msg);
            }
            foreach (var item in statusChanges)
            {
                Apply(item.Pdf, item.NewInfo, "StatusChanged", item.Msg);
            }
            if (allowRegressions || all)
            {
                foreach (var item in regressions)
                {
                    Apply(item.Pdf, item.NewInfo, "Regression", item.Msg);
                }
                foreach (var item in errorIncreases)
                {
                    Apply(item.Pdf, item.NewInfo, "MatchErrorIncrease", item.Msg);
                }
            }
        }

        Console.WriteLine($"Entries to apply: {applied.Count} (dry-run={dryRun}).");
        if (dryRun)
        {
            foreach (var a in applied.Take(30))
            {
                Console.WriteLine($"  [dry-run] {a.Kind}: {a.Pdf} — {a.Detail}");
            }
            return 0;
        }

        Directory.CreateDirectory(resolvedData);
        var sortedEntries = updatedMap.Values
            .OrderBy(e => e.PdfName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.PdfName, StringComparer.Ordinal)
            .ToList();

        using (var fs = File.Create(baselinePath))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            foreach (var entry in sortedEntries)
            {
                sw.WriteLine(JsonSerializer.Serialize(entry));
            }
        }

        AppendChangelogEntry(resolvedData, suite, category, reason, commit, now, applied, improvements.Count, regressions.Count, newEntries.Count);
        Console.WriteLine($"Updated {baselinePath} ({sortedEntries.Count} total entries).");
        return 0;
    }

    internal static List<ErrInfo> LoadCandidateEntries(string fromPath, string suite)
    {
        var full = Path.GetFullPath(fromPath);
        if (File.Exists(full))
        {
            if (full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                var summary = RunComparer.LoadSummary(full);
                return summary.Outcomes
                    .Where(o => string.Equals(o.Suite, suite, StringComparison.OrdinalIgnoreCase))
                    .Select(o => o.Info)
                    .ToList();
            }
            else
            {
                return ReadErrJsonl(full);
            }
        }

        if (Directory.Exists(full))
        {
            var candidates = new[]
            {
                Path.Combine(full, suite, "summary.json"),
                Path.Combine(full, suite, "summary.json.gz"),
                Path.Combine(full, "summary.json"),
                Path.Combine(full, "summary.json.gz"),
                Path.Combine(full, suite, $"{suite}.err.jsonl"),
                Path.Combine(full, $"{suite}.err.jsonl")
            };

            foreach (var c in candidates)
            {
                if (File.Exists(c))
                {
                    var loaded = LoadCandidateEntries(c, suite);
                    if (loaded.Count > 0)
                    {
                        return loaded;
                    }
                }
            }
        }

        return new List<ErrInfo>();
    }

    private static List<ErrInfo> ReadErrJsonl(string path)
    {
        var list = new List<ErrInfo>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var info = JsonSerializer.Deserialize<ErrInfo>(line);
            if (info != null && !string.IsNullOrEmpty(info.PdfName))
            {
                list.Add(info);
            }
        }
        return list;
    }

    private static void AppendChangelogEntry(
        string dataDir,
        string suite,
        string category,
        string reason,
        string? commit,
        string timestampUtc,
        List<(string Pdf, string Kind, string Detail)> applied,
        int impCount,
        int regCount,
        int newCount)
    {
        var baselinesDir = Path.Combine(dataDir, "baselines");
        Directory.CreateDirectory(baselinesDir);
        var changelogPath = Path.Combine(baselinesDir, "baseline-changelog.md");
        if (!File.Exists(changelogPath))
        {
            File.WriteAllText(changelogPath, "# Baseline Changelog\n\n");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"## {timestampUtc[..10]} — `{suite}` ({category})");
        sb.AppendLine();
        sb.AppendLine($"- **Reason**: {reason}");
        sb.AppendLine($"- **Commit**: `{commit ?? "unknown"}` | **Updated**: `{applied.Count}` (`+{newCount}` new, `{impCount}` improvements, `{regCount}` regressions)");
        foreach (var item in applied.Take(30))
        {
            sb.AppendLine($"  - `{item.Pdf}` ({item.Kind}): {item.Detail}");
        }
        if (applied.Count > 30)
        {
            sb.AppendLine($"  - ... +{applied.Count - 30} more");
        }
        sb.AppendLine();

        File.AppendAllText(changelogPath, sb.ToString());
    }
}

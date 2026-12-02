using System.Text;
using System.Text.Json;

namespace pdflexer.PdfiumRegressionTester;

internal static class RunComparer
{
    public static int CompareRuns(string baselinePath, string candidatePath, string outPath, bool strict = false)
    {
        var baseSummary = LoadSummary(baselinePath);
        var candSummary = LoadSummary(candidatePath);

        var baseBySuite = GroupBySuite(baseSummary);
        var candBySuite = GroupBySuite(candSummary);

        var allSuites = baseBySuite.Keys
            .Union(candBySuite.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Candidate vs Baseline Release Comparison");
        sb.AppendLine();
        sb.AppendLine($"- **Baseline Run**: `{Path.GetFullPath(baselinePath)}` (commit `{baseSummary.Metadata.GitCommit ?? "unknown"}`, ppp={baseSummary.Metadata.Ppp}, mode={baseSummary.Metadata.CompareMode})");
        sb.AppendLine($"- **Candidate Run**: `{Path.GetFullPath(candidatePath)}` (commit `{candSummary.Metadata.GitCommit ?? "unknown"}`, ppp={candSummary.Metadata.Ppp}, mode={candSummary.Metadata.CompareMode})");
        sb.AppendLine();

        sb.AppendLine("## Per-Suite Delta Summary");
        sb.AppendLine();
        sb.AppendLine("| Suite | Baseline Files | Candidate Files | Regressions | Crashes/Timeouts | Error Increases | Status Changes | Improvements | New | Removed |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");

        var allTransitions = new List<FileTestOutcome>();
        var removedEntries = new List<(string Suite, string PdfName, TestStatus PrevStatus)>();

        foreach (var suite in allSuites)
        {
            baseBySuite.TryGetValue(suite, out var baseMap);
            candBySuite.TryGetValue(suite, out var candMap);
            baseMap ??= new Dictionary<string, FileTestOutcome>(StringComparer.OrdinalIgnoreCase);
            candMap ??= new Dictionary<string, FileTestOutcome>(StringComparer.OrdinalIgnoreCase);

            int reg = 0, crash = 0, inc = 0, chg = 0, imp = 0, nw = 0, rem = 0;

            foreach (var kvp in candMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                baseMap.TryGetValue(kvp.Key, out var baseOutcome);
                var (res, msg, prevStatus) = TransitionClassifier.Classify(baseOutcome?.Info, kvp.Value.Info);

                var deltaOutcome = new FileTestOutcome
                {
                    Suite = suite,
                    PdfName = kvp.Key,
                    InputPath = kvp.Value.InputPath,
                    RunResult = res,
                    PreviousStatus = prevStatus,
                    Info = kvp.Value.Info,
                    Message = msg,
                    DurationMs = kvp.Value.DurationMs,
                    ChangedPixels = kvp.Value.ChangedPixels,
                    TotalPixels = kvp.Value.TotalPixels,
                    DiffRatio = kvp.Value.DiffRatio,
                    Artifacts = kvp.Value.Artifacts
                };
                allTransitions.Add(deltaOutcome);

                switch (res)
                {
                    case RunResult.Regression: reg++; break;
                    case RunResult.WorkerCrash:
                    case RunResult.Timeout: crash++; break;
                    case RunResult.MatchErrorIncrease: inc++; break;
                    case RunResult.StatusChanged: chg++; break;
                    case RunResult.Improvement: imp++; break;
                    case RunResult.NewTest: nw++; break;
                }
            }

            foreach (var kvp in baseMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!candMap.ContainsKey(kvp.Key))
                {
                    rem++;
                    removedEntries.Add((suite, kvp.Key, kvp.Value.Info.Status));
                }
            }

            sb.AppendLine($"| `{suite}` | {baseMap.Count} | {candMap.Count} | {reg} | {crash} | {inc} | {chg} | {imp} | {nw} | {rem} |");
        }
        sb.AppendLine();

        AppendDeltaList(sb, "Regressions", allTransitions.Where(o => o.RunResult == RunResult.Regression).ToList());
        AppendDeltaList(sb, "Crashes & Timeouts", allTransitions.Where(o => o.RunResult is RunResult.WorkerCrash or RunResult.Timeout).ToList());
        AppendDeltaList(sb, "Error Count Increases", allTransitions.Where(o => o.RunResult == RunResult.MatchErrorIncrease).ToList());
        AppendDeltaList(sb, "Status Changes", allTransitions.Where(o => o.RunResult == RunResult.StatusChanged).ToList());
        AppendDeltaList(sb, "Improvements & Fixes", allTransitions.Where(o => o.RunResult == RunResult.Improvement).ToList());
        AppendDeltaList(sb, "New Failing Tests", allTransitions.Where(o => o.RunResult == RunResult.NewTest && o.Info.Status is TestStatus.Differences or TestStatus.PdfLexerError).ToList());

        if (removedEntries.Count > 0)
        {
            sb.AppendLine($"## Removed / Missing from Candidate ({removedEntries.Count})");
            sb.AppendLine();
            foreach (var r in removedEntries.Take(50))
            {
                sb.AppendLine($"- `[{r.Suite}] {r.PdfName}` (was `{r.PrevStatus}`)");
            }
            if (removedEntries.Count > 50)
            {
                sb.AppendLine($"- ... +{removedEntries.Count - 50} more");
            }
            sb.AppendLine();
        }

        var fullOut = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut) ?? Environment.CurrentDirectory);
        File.WriteAllText(fullOut, sb.ToString());
        Console.WriteLine($"Wrote run comparison report to {fullOut}");

        return ExitCodeEvaluator.Evaluate(allTransitions, strict);
    }

    internal static RunSummary LoadSummary(string path)
    {
        var full = Path.GetFullPath(path);
        var jsonFile = Directory.Exists(full) ? Path.Combine(full, "summary.json") : full;
        if (!File.Exists(jsonFile))
        {
            throw new FileNotFoundException($"summary.json not found at '{jsonFile}'.", jsonFile);
        }

        return JsonSerializer.Deserialize<RunSummary>(File.ReadAllText(jsonFile), ReportGenerator.ReportJsonOptions)
            ?? throw new InvalidDataException($"Unable to deserialize RunSummary from '{jsonFile}'.");
    }

    private static Dictionary<string, Dictionary<string, FileTestOutcome>> GroupBySuite(RunSummary summary)
    {
        var map = new Dictionary<string, Dictionary<string, FileTestOutcome>>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in summary.Outcomes)
        {
            if (!map.TryGetValue(o.Suite, out var inner))
            {
                inner = new Dictionary<string, FileTestOutcome>(StringComparer.OrdinalIgnoreCase);
                map[o.Suite] = inner;
            }
            inner[o.PdfName] = o;
        }
        return map;
    }

    private static void AppendDeltaList(StringBuilder sb, string title, List<FileTestOutcome> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine($"## {title} ({items.Count})");
        sb.AppendLine();
        foreach (var o in items.Take(100))
        {
            var prev = o.PreviousStatus.HasValue ? $"{o.PreviousStatus.Value} -> " : string.Empty;
            sb.AppendLine($"- `[{o.Suite}] {o.PdfName}` ({prev}`{o.Info.Status}`) — {o.Message}");
        }
        if (items.Count > 100)
        {
            sb.AppendLine($"- ... +{items.Count - 100} more");
        }
        sb.AppendLine();
    }
}

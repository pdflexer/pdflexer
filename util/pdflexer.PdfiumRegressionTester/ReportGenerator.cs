using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PDFiumCore;
using PdfLexer;

namespace pdflexer.PdfiumRegressionTester;

internal static class ReportGenerator
{
    internal static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly RunResult[] ResultDisplayOrder =
    {
        RunResult.Regression,
        RunResult.WorkerCrash,
        RunResult.Timeout,
        RunResult.MatchErrorIncrease,
        RunResult.StatusChanged,
        RunResult.Improvement,
        RunResult.NewTest,
        RunResult.Match
    };

    private static readonly TestStatus[] StatusDisplayOrder =
    {
        TestStatus.WorkerCrash,
        TestStatus.Timeout,
        TestStatus.PdfLexerError,
        TestStatus.PdfiumError,
        TestStatus.Differences,
        TestStatus.PdfLexerSkip,
        TestStatus.Match
    };

    public static RunMetadata CreateMetadata(
        string workingDir,
        int ppp,
        CompareMode compareMode,
        bool strict,
        int workers,
        int timeoutSec,
        int? maxPages,
        bool keepOutputs,
        long durationMs)
    {
        return new RunMetadata
        {
            GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
            GitCommit = TryGetGitSha(workingDir),
            PdfLexerVersion = typeof(PdfDocument).Assembly.GetName().Version?.ToString(),
            PdfiumVersion = typeof(fpdfview).Assembly.GetName().Version?.ToString(),
            RuntimeFramework = RuntimeInformation.FrameworkDescription,
            OsDescription = RuntimeInformation.OSDescription,
            Ppp = ppp,
            CompareMode = compareMode.ToString(),
            Strict = strict,
            Workers = workers,
            TimeoutSec = timeoutSec,
            MaxPages = maxPages,
            KeepOutputs = keepOutputs,
            DurationMs = durationMs
        };
    }

    public static RunSummary WriteSuiteReport(
        SuiteRunConfig config,
        IReadOnlyList<FileTestOutcome> outcomes,
        IReadOnlyList<SkippedPdfRecord> skippedByLimit,
        long durationMs,
        int exitCode)
    {
        Directory.CreateDirectory(config.OutputDir);
        var sorted = outcomes
            .OrderBy(o => GetSortPriority(o))
            .ThenBy(o => o.PdfName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var summary = new RunSummary
        {
            Kind = "suite",
            Suite = config.Suite,
            Metadata = CreateMetadata(
                config.DataDir,
                config.Ppp,
                config.CompareMode,
                config.Strict,
                config.Workers,
                config.TimeoutSec,
                config.MaxPages,
                config.KeepOutputs,
                durationMs),
            RunResultCounts = CountByResult(sorted),
            StatusCounts = CountByStatus(sorted),
            Outcomes = sorted,
            SkippedByFilter = skippedByLimit.ToList(),
            ExitCode = exitCode
        };

        File.WriteAllText(Path.Combine(config.OutputDir, "summary.json"), JsonSerializer.Serialize(summary, ReportJsonOptions));
        File.WriteAllText(Path.Combine(config.OutputDir, "summary.md"), BuildSuiteMarkdown(summary));
        File.WriteAllText(Path.Combine(config.OutputDir, "report.html"), BuildSuiteHtml(summary));
        return summary;
    }

    public static RunSummary WriteMultiSuiteRollup(
        string outputRoot,
        RunMetadata metadata,
        IReadOnlyList<(string Suite, string OutputDir, RunSummary Summary)> suiteSummaries,
        int exitCode)
    {
        Directory.CreateDirectory(outputRoot);

        var combinedOutcomes = new List<FileTestOutcome>();
        var combinedSkipped = new List<SkippedPdfRecord>();
        var suiteRefs = new List<SuiteSummaryRef>();

        foreach (var (suite, suiteOutDir, summary) in suiteSummaries)
        {
            var relPrefix = Tests.TestRunner.MakeRelativePath(outputRoot, suiteOutDir);
            if (relPrefix == ".")
            {
                relPrefix = string.Empty;
            }

            suiteRefs.Add(new SuiteSummaryRef
            {
                Suite = suite,
                SummaryJsonPath = CombineRelative(relPrefix, "summary.json"),
                SummaryMdPath = CombineRelative(relPrefix, "summary.md"),
                ReportHtmlPath = CombineRelative(relPrefix, "report.html"),
                TotalFiles = summary.Outcomes.Count,
                SkippedByFilterCount = summary.SkippedByFilter.Count,
                RunResultCounts = summary.RunResultCounts,
                StatusCounts = summary.StatusCounts,
                DurationMs = summary.Metadata.DurationMs,
                ExitCode = summary.ExitCode
            });

            foreach (var o in summary.Outcomes)
            {
                combinedOutcomes.Add(PrefixArtifacts(o, relPrefix));
            }
            combinedSkipped.AddRange(summary.SkippedByFilter);
        }

        var rollup = new RunSummary
        {
            Kind = "multi-suite",
            Suite = "all",
            Metadata = metadata,
            RunResultCounts = CountByResult(combinedOutcomes),
            StatusCounts = CountByStatus(combinedOutcomes),
            Outcomes = combinedOutcomes.OrderBy(GetSortPriority).ThenBy(o => o.Suite).ThenBy(o => o.PdfName, StringComparer.OrdinalIgnoreCase).ToList(),
            SkippedByFilter = combinedSkipped,
            Suites = suiteRefs,
            ExitCode = exitCode
        };

        File.WriteAllText(Path.Combine(outputRoot, "summary.json"), JsonSerializer.Serialize(rollup, ReportJsonOptions));
        File.WriteAllText(Path.Combine(outputRoot, "summary.md"), BuildRollupMarkdown(rollup));
        File.WriteAllText(Path.Combine(outputRoot, "report.html"), BuildRollupHtml(rollup));
        return rollup;
    }

    private static string BuildSuiteMarkdown(RunSummary summary)
    {
        var sb = new StringBuilder();
        var verdict = summary.ExitCode == 0 ? "PASS" : "FAIL";
        sb.AppendLine($"# Regression Summary: `{summary.Suite}` ({verdict})");
        sb.AppendLine();
        sb.AppendLine($"- **Interactive Report**: [report.html](report.html)");
        sb.AppendLine($"- **Machine Summary**: [summary.json](summary.json)");
        AppendMetadataTable(sb, summary.Metadata, summary.Outcomes.Count, summary.SkippedByFilter.Count, summary.ExitCode);

        sb.AppendLine("## Outcome Counts");
        sb.AppendLine();
        sb.AppendLine("| Outcome | Count |");
        sb.AppendLine("| --- | ---: |");
        foreach (var r in ResultDisplayOrder)
        {
            summary.RunResultCounts.TryGetValue(r.ToString(), out var c);
            sb.AppendLine($"| `{r}` | {c} |");
        }
        sb.AppendLine();

        sb.AppendLine("## Status Counts");
        sb.AppendLine();
        sb.AppendLine("| Status | Count |");
        sb.AppendLine("| --- | ---: |");
        foreach (var s in StatusDisplayOrder)
        {
            summary.StatusCounts.TryGetValue(s.ToString(), out var c);
            sb.AppendLine($"| `{s}` | {c} |");
        }
        sb.AppendLine();

        AppendGroupedOutcomeSection(sb, "Regressions", summary.Outcomes.Where(o => o.RunResult == RunResult.Regression).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Worker Crashes & Timeouts", summary.Outcomes.Where(o => o.RunResult is RunResult.WorkerCrash or RunResult.Timeout).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Match Error Increases", summary.Outcomes.Where(o => o.RunResult == RunResult.MatchErrorIncrease).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Status Changes (Neutral)", summary.Outcomes.Where(o => o.RunResult == RunResult.StatusChanged).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Improvements", summary.Outcomes.Where(o => o.RunResult == RunResult.Improvement).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "New Tests", summary.Outcomes.Where(o => o.RunResult == RunResult.NewTest).ToList(), maxItems: 60);

        sb.AppendLine("## Outcomes by Final Status (Non-Match)");
        sb.AppendLine();
        AppendStatusGroup(sb, "PdfLexerError", summary.Outcomes.Where(o => o.Info.Status == TestStatus.PdfLexerError).ToList(), 50);
        AppendStatusGroup(sb, "PdfiumError", summary.Outcomes.Where(o => o.Info.Status == TestStatus.PdfiumError).ToList(), 50);
        AppendStatusGroup(sb, "Differences", summary.Outcomes.Where(o => o.Info.Status == TestStatus.Differences).ToList(), 50);
        AppendStatusGroup(sb, "Skip (PdfLexerSkip)", summary.Outcomes.Where(o => o.Info.Status == TestStatus.PdfLexerSkip).ToList(), 50);

        var matchCount = summary.Outcomes.Count(o => o.Info.Status == TestStatus.Match);
        sb.AppendLine($"- **`Match`**: {matchCount} PDF(s) matched cleanly.");
        sb.AppendLine();

        if (summary.SkippedByFilter.Count > 0)
        {
            sb.AppendLine($"## Skipped by Page Limit ({summary.SkippedByFilter.Count})");
            sb.AppendLine();
            foreach (var skip in summary.SkippedByFilter.Take(25))
            {
                sb.AppendLine($"- `{skip.PdfName}` ({skip.PageCount} pages) — {skip.Reason}");
            }
            if (summary.SkippedByFilter.Count > 25)
            {
                sb.AppendLine($"- ... +{summary.SkippedByFilter.Count - 25} more");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Slowest PDFs (Top 15)");
        sb.AppendLine();
        sb.AppendLine("| PDF | Duration (ms) | Outcome | Status | Changed Pixels |");
        sb.AppendLine("| --- | ---: | --- | --- | ---: |");
        foreach (var o in summary.Outcomes.OrderByDescending(x => x.DurationMs).Take(15))
        {
            sb.AppendLine($"| `{o.PdfName}` | {o.DurationMs} | `{o.RunResult}` | `{o.Info.Status}` | {o.ChangedPixels:N0} |");
        }

        return sb.ToString();
    }

    private static string BuildRollupMarkdown(RunSummary rollup)
    {
        var sb = new StringBuilder();
        var verdict = rollup.ExitCode == 0 ? "PASS" : "FAIL";
        sb.AppendLine($"# Candidate Release Regression Summary ({verdict})");
        sb.AppendLine();
        sb.AppendLine($"- **Interactive Report**: [report.html](report.html)");
        sb.AppendLine($"- **Machine Summary**: [summary.json](summary.json)");
        AppendMetadataTable(sb, rollup.Metadata, rollup.Outcomes.Count, 0, rollup.ExitCode);

        sb.AppendLine("## Suite Breakdown");
        sb.AppendLine();
        sb.AppendLine("| Suite | Files | Exit | Duration (ms) | Regressions | Crashes/Timeouts | Improvements | Differences | PdfLexerError | PdfiumError | Match | Report |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (var s in rollup.Suites)
        {
            int R(RunResult r) => s.RunResultCounts.TryGetValue(r.ToString(), out var c) ? c : 0;
            int S(TestStatus st) => s.StatusCounts.TryGetValue(st.ToString(), out var c) ? c : 0;
            var ct = R(RunResult.WorkerCrash) + R(RunResult.Timeout);
            sb.AppendLine($"| `{s.Suite}` | {s.TotalFiles} | {s.ExitCode} | {s.DurationMs} | {R(RunResult.Regression)} | {ct} | {R(RunResult.Improvement)} | {S(TestStatus.Differences)} | {S(TestStatus.PdfLexerError)} | {S(TestStatus.PdfiumError)} | {S(TestStatus.Match)} | [report.html]({s.ReportHtmlPath}) |");
        }
        sb.AppendLine();

        AppendGroupedOutcomeSection(sb, "Regressions Across All Suites", rollup.Outcomes.Where(o => o.RunResult == RunResult.Regression).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Crashes & Timeouts Across All Suites", rollup.Outcomes.Where(o => o.RunResult is RunResult.WorkerCrash or RunResult.Timeout).ToList(), maxItems: 100);
        AppendGroupedOutcomeSection(sb, "Improvements Across All Suites", rollup.Outcomes.Where(o => o.RunResult == RunResult.Improvement).ToList(), maxItems: 100);

        return sb.ToString();
    }

    private static void AppendMetadataTable(StringBuilder sb, RunMetadata meta, int totalFiles, int skippedByLimit, int exitCode)
    {
        sb.AppendLine();
        sb.AppendLine("| Setting | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Generated (UTC) | `{meta.GeneratedAtUtc}` |");
        sb.AppendLine($"| Git Commit | `{meta.GitCommit ?? "unknown"}` |");
        sb.AppendLine($"| PdfLexer Version | `{meta.PdfLexerVersion ?? "unknown"}` |");
        sb.AppendLine($"| PDFiumCore Version | `{meta.PdfiumVersion ?? "unknown"}` |");
        sb.AppendLine($"| Runtime / OS | `{meta.RuntimeFramework}` / `{meta.OsDescription}` |");
        sb.AppendLine($"| Render `ppp` / Mode | `{meta.Ppp}` / `{meta.CompareMode}` |");
        sb.AppendLine($"| Strict / Workers / Timeout | `{meta.Strict}` / `{meta.Workers}` / `{meta.TimeoutSec}s` |");
        sb.AppendLine($"| Files Evaluated (Skipped) | `{totalFiles}` (`{skippedByLimit}`) |");
        sb.AppendLine($"| Duration / Exit Code | `{meta.DurationMs} ms` / `{exitCode}` |");
        sb.AppendLine();
    }

    private static void AppendGroupedOutcomeSection(StringBuilder sb, string title, List<FileTestOutcome> items, int maxItems)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine($"## {title} ({items.Count})");
        sb.AppendLine();
        foreach (var o in items.Take(maxItems))
        {
            var detail = !string.IsNullOrWhiteSpace(o.Message)
                ? o.Message
                : o.Info.FailureMsg ?? string.Empty;
            var pixels = o.ChangedPixels > 0 ? $" | pixels={o.ChangedPixels:N0} ({o.DiffRatio:P2})" : string.Empty;
            var link = o.Artifacts.DiffImages.FirstOrDefault()
                ?? o.Artifacts.SemanticDiffTxt
                ?? o.Artifacts.TextDiffFiles.FirstOrDefault()
                ?? o.Artifacts.CandidatePdf;
            var linkPart = !string.IsNullOrEmpty(link) ? $" | [artifact]({link})" : string.Empty;
            sb.AppendLine($"- `[{o.Suite}] {o.PdfName}` → `{o.Info.Status}` ({o.DurationMs} ms){pixels} — {detail}{linkPart}");
        }
        if (items.Count > maxItems)
        {
            sb.AppendLine($"- ... +{items.Count - maxItems} more (see `report.html`)");
        }
        sb.AppendLine();
    }

    private static void AppendStatusGroup(StringBuilder sb, string label, List<FileTestOutcome> items, int maxItems)
    {
        if (items.Count == 0)
        {
            sb.AppendLine($"- **`{label}`**: 0");
            return;
        }

        sb.AppendLine($"- **`{label}`**: {items.Count}");
        foreach (var o in items.Take(maxItems))
        {
            var msg = o.Info.FailureMsg ?? o.Message;
            var pages = o.Info.FailedPages is { Count: > 0 } ? $" pages=[{string.Join(',', o.Info.FailedPages.Take(10))}]" : string.Empty;
            sb.AppendLine($"  - `{o.PdfName}`{pages}{(string.IsNullOrWhiteSpace(msg) ? string.Empty : $" — {msg}")}");
        }
        if (items.Count > maxItems)
        {
            sb.AppendLine($"  - ... +{items.Count - maxItems} more");
        }
    }

    private static string BuildSuiteHtml(RunSummary summary)
    {
        return BuildHtmlDocument(
            title: $"PdfLexer Regression Report — {summary.Suite}",
            summary: summary,
            suiteLinks: null);
    }

    private static string BuildRollupHtml(RunSummary rollup)
    {
        return BuildHtmlDocument(
            title: "PdfLexer Candidate Release Regression Report",
            summary: rollup,
            suiteLinks: rollup.Suites);
    }

    private static string BuildHtmlDocument(
        string title,
        RunSummary summary,
        IReadOnlyList<SuiteSummaryRef>? suiteLinks)
    {
        var sb = new StringBuilder();
        var verdictClass = summary.ExitCode == 0 ? "badge-pass" : "badge-fail";
        var verdictText = summary.ExitCode == 0 ? "PASS" : "FAIL";

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.AppendLine($"<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>{H(title)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("""
        :root { --bg:#0f172a; --card:#1e293b; --muted:#94a3b8; --text:#e2e8f0; --border:#334155; --red:#ef4444; --green:#22c55e; --amber:#f59e0b; --blue:#38bdf8; --purple:#a855f7; }
        * { box-sizing: border-box; }
        body { margin:0; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background:var(--bg); color:var(--text); line-height:1.45; }
        header { padding:20px 28px; border-bottom:1px solid var(--border); background:#111827; display:flex; flex-wrap:wrap; justify-content:space-between; align-items:center; gap:12px; }
        h1 { margin:0; font-size:20px; }
        .meta { color:var(--muted); font-size:13px; margin-top:4px; }
        .badge { display:inline-block; padding:3px 10px; border-radius:999px; font-size:12px; font-weight:600; }
        .badge-pass { background:#14532d; color:#86efac; }
        .badge-fail { background:#7f1d1d; color:#fca5a5; }
        .badge-warn { background:#78350f; color:#fde68a; }
        .badge-info { background:#1e3a8a; color:#bfdbfe; }
        .badge-neutral { background:#334155; color:#cbd5e1; }
        main { padding:20px 28px; max-width:1600px; margin:0 auto; }
        .kpis { display:grid; grid-template-columns:repeat(auto-fit, minmax(145px, 1fr)); gap:12px; margin-bottom:20px; }
        .kpi { background:var(--card); border:1px solid var(--border); border-radius:8px; padding:12px 14px; cursor:pointer; }
        .kpi:hover { border-color:var(--blue); }
        .kpi .label { font-size:12px; color:var(--muted); }
        .kpi .val { font-size:24px; font-weight:700; margin-top:2px; }
        .suites { display:grid; grid-template-columns:repeat(auto-fit, minmax(220px, 1fr)); gap:12px; margin-bottom:20px; }
        .suite-card { background:var(--card); border:1px solid var(--border); border-radius:8px; padding:12px 14px; }
        .suite-card a { color:var(--blue); text-decoration:none; font-weight:600; }
        .controls { display:flex; flex-wrap:wrap; gap:8px; align-items:center; margin-bottom:14px; }
        .tab { background:var(--card); border:1px solid var(--border); color:var(--text); padding:6px 12px; border-radius:6px; cursor:pointer; font-size:13px; }
        .tab.active { background:#0284c7; border-color:#38bdf8; color:#fff; font-weight:600; }
        input[type=search], select { background:var(--card); border:1px solid var(--border); color:var(--text); padding:7px 10px; border-radius:6px; font-size:13px; }
        input[type=search] { min-width:260px; flex:1; max-width:420px; }
        table { width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--border); border-radius:8px; overflow:hidden; font-size:13px; }
        th, td { text-align:left; padding:9px 12px; border-bottom:1px solid var(--border); vertical-align:top; }
        th { background:#0b1220; color:var(--muted); font-weight:600; position:sticky; top:0; }
        tr:hover { background:rgba(56,189,248,0.06); }
        .links a { color:var(--blue); text-decoration:none; margin-right:8px; white-space:nowrap; display:inline-block; font-size:12px; }
        .links a:hover { text-decoration:underline; }
        .thumb { max-width:96px; max-height:64px; border:1px solid var(--border); border-radius:4px; cursor:pointer; display:block; margin-top:4px; background:#000; }
        .err { color:#fca5a5; font-size:12px; margin-top:4px; word-break:break-word; }
        .muted { color:var(--muted); font-size:12px; }
        dialog { background:#0f172a; color:var(--text); border:1px solid var(--border); border-radius:10px; max-width:94vw; max-height:92vh; padding:16px; }
        dialog::backdrop { background:rgba(0,0,0,0.78); }
        .modal-grid { display:grid; grid-template-columns:repeat(auto-fit, minmax(260px, 1fr)); gap:12px; margin-top:10px; }
        .modal-grid img { width:100%; border:1px solid var(--border); border-radius:6px; background:#fff; }
        """);
        sb.AppendLine("</style></head><body>");

        sb.AppendLine("<header><div>");
        sb.AppendLine($"<h1>{H(title)} <span class=\"badge {verdictClass}\">{verdictText} (exit {summary.ExitCode})</span></h1>");
        sb.AppendLine($"<div class=\"meta\">Commit: <code>{H(summary.Metadata.GitCommit ?? "unknown")}</code> | PdfLexer: <code>{H(summary.Metadata.PdfLexerVersion ?? "?")}</code> | PDFiumCore: <code>{H(summary.Metadata.PdfiumVersion ?? "?")}</code> | ppp={summary.Metadata.Ppp} | mode={H(summary.Metadata.CompareMode)} | workers={summary.Metadata.Workers} | duration={summary.Metadata.DurationMs} ms</div>");
        sb.AppendLine("</div></header>");

        sb.AppendLine("<main>");

        int CountR(RunResult r) => summary.RunResultCounts.TryGetValue(r.ToString(), out var c) ? c : 0;
        int CountS(TestStatus s) => summary.StatusCounts.TryGetValue(s.ToString(), out var c) ? c : 0;

        sb.AppendLine("<div class=\"kpis\">");
        AppendKpi(sb, "Total Runs", summary.Outcomes.Count, "all");
        AppendKpi(sb, "Regressions", CountR(RunResult.Regression), "regressions");
        AppendKpi(sb, "Crashes & Timeouts", CountR(RunResult.WorkerCrash) + CountR(RunResult.Timeout), "crashes");
        AppendKpi(sb, "Improvements", CountR(RunResult.Improvement), "improvements");
        AppendKpi(sb, "Differences", CountS(TestStatus.Differences), "differences");
        AppendKpi(sb, "Errors", CountS(TestStatus.PdfLexerError) + CountS(TestStatus.PdfiumError), "errors");
        AppendKpi(sb, "New Tests", CountR(RunResult.NewTest), "new");
        AppendKpi(sb, "Match", CountS(TestStatus.Match), "match");
        sb.AppendLine("</div>");

        if (suiteLinks is { Count: > 0 })
        {
            sb.AppendLine("<div class=\"suites\">");
            foreach (var sr in suiteLinks)
            {
                var sc = sr.ExitCode == 0 ? "badge-pass" : "badge-fail";
                var rCount = sr.RunResultCounts.TryGetValue(nameof(RunResult.Regression), out var rc) ? rc : 0;
                var iCount = sr.RunResultCounts.TryGetValue(nameof(RunResult.Improvement), out var ic) ? ic : 0;
                sb.AppendLine($"<div class=\"suite-card\"><div><a href=\"{H(sr.ReportHtmlPath)}\">{H(sr.Suite)}</a> <span class=\"badge {sc}\">exit {sr.ExitCode}</span></div>");
                sb.AppendLine($"<div class=\"muted\">{sr.TotalFiles} files | {sr.DurationMs} ms | reg={rCount} | imp={iCount}</div>");
                sb.AppendLine($"<div class=\"links\" style=\"margin-top:6px\"><a href=\"{H(sr.SummaryMdPath)}\">summary.md</a><a href=\"{H(sr.SummaryJsonPath)}\">summary.json</a></div></div>");
            }
            sb.AppendLine("</div>");
        }

        sb.AppendLine("""
        <div class="controls">
          <button class="tab active" data-filter="interesting">Interesting</button>
          <button class="tab" data-filter="regressions">Regressions</button>
          <button class="tab" data-filter="crashes">Crashes / Timeouts</button>
          <button class="tab" data-filter="improvements">Improvements</button>
          <button class="tab" data-filter="differences">Differences</button>
          <button class="tab" data-filter="errors">Errors</button>
          <button class="tab" data-filter="new">New Tests</button>
          <button class="tab" data-filter="skipped">Skipped</button>
          <button class="tab" data-filter="all">All</button>
          <input type="search" id="searchBox" placeholder="Filter by PDF name, suite, or message...">
          <select id="sortSelect">
            <option value="priority">Sort: Triage Priority</option>
            <option value="duration">Sort: Slowest First</option>
            <option value="pixels">Sort: Most Changed Pixels</option>
            <option value="name">Sort: PDF Name</option>
          </select>
          <span class="muted" id="rowCount"></span>
        </div>
        """);

        sb.AppendLine("<table id=\"resultsTable\"><thead><tr>");
        sb.AppendLine("<th>Suite / PDF</th><th>Outcome</th><th>Status</th><th>Metrics</th><th>Details</th><th>Artifacts &amp; Visual Diff</th>");
        sb.AppendLine("</tr></thead><tbody>");

        foreach (var o in summary.Outcomes)
        {
            var isInteresting = o.RunResult != RunResult.Match || o.Info.Status != TestStatus.Match || o.ReviewWarnings > 0;
            var outcomeBadge = o.RunResult switch
            {
                RunResult.Regression or RunResult.WorkerCrash or RunResult.Timeout => "badge-fail",
                RunResult.MatchErrorIncrease or RunResult.StatusChanged => "badge-warn",
                RunResult.Improvement => "badge-pass",
                RunResult.NewTest => "badge-info",
                _ => "badge-neutral"
            };
            var statusBadge = o.Info.Status switch
            {
                TestStatus.Match => "badge-pass",
                TestStatus.Differences or TestStatus.PdfLexerError or TestStatus.WorkerCrash or TestStatus.Timeout => "badge-fail",
                TestStatus.PdfiumError => "badge-warn",
                _ => "badge-neutral"
            };

            var detailText = !string.IsNullOrWhiteSpace(o.Message)
                ? o.Message
                : o.Info.FailureMsg ?? o.NotApplicableReason ?? string.Empty;
            var searchBlob = $"{o.Suite} {o.PdfName} {o.RunResult} {o.Info.Status} {detailText}".ToLowerInvariant();

            sb.Append($"<tr data-suite=\"{H(o.Suite)}\" data-result=\"{o.RunResult}\" data-status=\"{o.Info.Status}\" data-interesting=\"{(isInteresting ? "1" : "0")}\" data-duration=\"{o.DurationMs}\" data-pixels=\"{o.ChangedPixels}\" data-name=\"{H(o.PdfName)}\" data-search=\"{H(searchBlob)}\">");
            sb.Append($"<td><div class=\"muted\">{H(o.Suite)}</div><strong>{H(o.PdfName)}</strong>");
            if (o.Info.FailedPages is { Count: > 0 })
            {
                sb.Append($"<div class=\"muted\">failed pages: {H(string.Join(", ", o.Info.FailedPages.Take(20)))}{(o.Info.FailedPages.Count > 20 ? " ..." : string.Empty)}</div>");
            }
            sb.Append("</td>");
            sb.Append($"<td><span class=\"badge {outcomeBadge}\">{o.RunResult}</span>");
            if (o.PreviousStatus.HasValue)
            {
                sb.Append($"<div class=\"muted\">prev: {o.PreviousStatus.Value}</div>");
            }
            sb.Append("</td>");
            sb.Append($"<td><span class=\"badge {statusBadge}\">{o.Info.Status}</span>");
            if (o.Info.ErrCount > 0)
            {
                sb.Append($"<div class=\"muted\">errs: {o.Info.ErrCount}</div>");
            }
            sb.Append("</td>");
            sb.Append($"<td><div>{o.DurationMs} ms</div>");
            if (o.ChangedPixels > 0)
            {
                sb.Append($"<div class=\"muted\">{o.ChangedPixels:N0} px ({o.DiffRatio:P2})</div>");
            }
            if (o.ReviewWarnings > 0)
            {
                sb.Append($"<div class=\"muted\">warnings: {o.ReviewWarnings}</div>");
            }
            sb.Append("</td>");

            sb.Append("<td>");
            if (!string.IsNullOrWhiteSpace(detailText))
            {
                sb.Append($"<div>{H(detailText)}</div>");
            }
            if (!string.IsNullOrWhiteSpace(o.Info.FailureMsg) && !string.Equals(detailText, o.Info.FailureMsg, StringComparison.Ordinal))
            {
                sb.Append($"<div class=\"err\">{H(o.Info.FailureMsg)}</div>");
            }
            if (o.Info.Errs is { Count: > 0 })
            {
                sb.Append($"<div class=\"err\">{H(string.Join(" | ", o.Info.Errs.Take(3)))}</div>");
            }
            sb.Append("</td>");

            sb.Append("<td class=\"links\">");
            AppendArtifactsCell(sb, o);
            sb.AppendLine("</td></tr>");
        }

        sb.AppendLine("</tbody></table>");
        sb.AppendLine("<dialog id=\"imgDialog\"><div style=\"display:flex;justify-content:space-between;align-items:center\"><strong id=\"dlgTitle\"></strong><button class=\"tab\" onclick=\"document.getElementById('imgDialog').close()\">Close</button></div><div class=\"modal-grid\" id=\"dlgBody\"></div></dialog>");
        sb.AppendLine("""
        <script>
        (function(){
          var activeFilter = 'interesting';
          var tbody = document.querySelector('#resultsTable tbody');
          var rows = Array.prototype.slice.call(tbody.querySelectorAll('tr'));
          var search = document.getElementById('searchBox');
          var sortSel = document.getElementById('sortSelect');
          var countEl = document.getElementById('rowCount');
          rows.forEach(function(r, idx){ r.dataset.idx = idx; });

          function matchesFilter(r, f){
            var res = r.dataset.result;
            var st = r.dataset.status;
            if (f === 'all') return true;
            if (f === 'interesting') return r.dataset.interesting === '1';
            if (f === 'regressions') return res === 'Regression' || res === 'MatchErrorIncrease';
            if (f === 'crashes') return res === 'WorkerCrash' || res === 'Timeout';
            if (f === 'improvements') return res === 'Improvement';
            if (f === 'differences') return st === 'Differences';
            if (f === 'errors') return st === 'PdfLexerError' || st === 'PdfiumError';
            if (f === 'new') return res === 'NewTest';
            if (f === 'skipped') return st === 'PdfLexerSkip';
            if (f === 'match') return st === 'Match';
            return true;
          }

          function apply(){
            var q = (search.value || '').trim().toLowerCase();
            var mode = sortSel.value;
            var sorted = rows.slice().sort(function(a,b){
              if (mode === 'duration') return Number(b.dataset.duration) - Number(a.dataset.duration);
              if (mode === 'pixels') return Number(b.dataset.pixels) - Number(a.dataset.pixels);
              if (mode === 'name') return a.dataset.name.localeCompare(b.dataset.name);
              return Number(a.dataset.idx) - Number(b.dataset.idx);
            });
            var shown = 0;
            sorted.forEach(function(r){
              tbody.appendChild(r);
              var ok = matchesFilter(r, activeFilter) && (!q || r.dataset.search.indexOf(q) !== -1);
              r.style.display = ok ? '' : 'none';
              if (ok) shown++;
            });
            countEl.textContent = shown + ' / ' + rows.length + ' shown';
          }

          function setFilter(f){
            activeFilter = f;
            document.querySelectorAll('.tab[data-filter]').forEach(function(b){
              b.classList.toggle('active', b.dataset.filter === f);
            });
            apply();
          }

          document.querySelectorAll('.tab[data-filter], .kpi[data-filter]').forEach(function(el){
            el.addEventListener('click', function(){ setFilter(el.dataset.filter); });
          });
          search.addEventListener('input', apply);
          sortSel.addEventListener('change', apply);

          window.openDiffModal = function(title, itemsJson){
            var dlg = document.getElementById('imgDialog');
            document.getElementById('dlgTitle').textContent = title;
            var body = document.getElementById('dlgBody');
            body.innerHTML = '';
            JSON.parse(itemsJson).forEach(function(item){
              var card = document.createElement('div');
              var lbl = document.createElement('div');
              lbl.className = 'muted';
              lbl.textContent = item.label;
              var img = document.createElement('img');
              img.src = item.src;
              card.appendChild(lbl);
              card.appendChild(img);
              body.appendChild(card);
            });
            dlg.showModal();
          };
          apply();
        })();
        </script>
        """);
        sb.AppendLine("</main></body></html>");
        return sb.ToString();
    }

    private static void AppendKpi(StringBuilder sb, string label, int value, string filter)
    {
        sb.AppendLine($"<div class=\"kpi\" data-filter=\"{filter}\"><div class=\"label\">{H(label)}</div><div class=\"val\">{value}</div></div>");
    }

    private static void AppendArtifactsCell(StringBuilder sb, FileTestOutcome o)
    {
        var a = o.Artifacts;
        void Link(string? href, string label)
        {
            if (!string.IsNullOrWhiteSpace(href))
            {
                sb.Append($"<a href=\"{H(href)}\">{H(label)}</a>");
            }
        }

        Link(a.CandidatePdf, "candidate.pdf");
        for (var i = 0; i < a.DiffImages.Count; i++)
        {
            Link(a.DiffImages[i], $"diff[{i}]");
        }
        for (var i = 0; i < a.OverlayImages.Count; i++)
        {
            Link(a.OverlayImages[i], $"overlay[{i}]");
        }
        for (var i = 0; i < a.BaselineImages.Count; i++)
        {
            Link(a.BaselineImages[i], $"base[{i}].png");
        }
        for (var i = 0; i < a.CandidateImages.Count; i++)
        {
            Link(a.CandidateImages[i], $"cand[{i}].png");
        }
        for (var i = 0; i < a.BaselineContentDumps.Count; i++)
        {
            Link(a.BaselineContentDumps[i], $"b_ops[{i}].txt");
        }
        for (var i = 0; i < a.CandidateContentDumps.Count; i++)
        {
            Link(a.CandidateContentDumps[i], $"c_ops[{i}].txt");
        }
        for (var i = 0; i < a.RawContentDumps.Count; i++)
        {
            Link(a.RawContentDumps[i], $"b_raw[{i}].txt");
        }
        foreach (var td in a.TextDiffFiles)
        {
            Link(td, Path.GetFileName(td));
        }
        Link(a.TextValuesFile, "values.txt");
        Link(a.TextRectsOverlayPdf, "rects.pdf");
        Link(a.SemanticDiffTxt, "semantic.diff.txt");
        Link(a.SemanticReviewTxt, "review.txt");
        Link(a.SemanticOverlayPdf, "overlay.pdf");
        Link(a.SemanticSnapshotJson, "snapshot.json");

        var firstImg = a.OverlayImages.FirstOrDefault() ?? a.DiffImages.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstImg))
        {
            var modalItems = new List<object>();
            if (a.BaselineImages.Count > 0) modalItems.Add(new { label = "Baseline", src = a.BaselineImages[0] });
            if (a.CandidateImages.Count > 0) modalItems.Add(new { label = "Candidate", src = a.CandidateImages[0] });
            if (a.DiffImages.Count > 0) modalItems.Add(new { label = "Diff Mask", src = a.DiffImages[0] });
            if (a.OverlayImages.Count > 0) modalItems.Add(new { label = "Overlay", src = a.OverlayImages[0] });
            var itemsJson = JsonSerializer.Serialize(modalItems);
            sb.Append($"<img class=\"thumb\" src=\"{H(firstImg)}\" alt=\"diff\" onclick=\"openDiffModal('{H(o.PdfName)}', '{H(itemsJson)}')\">");
        }
    }

    private static FileTestOutcome PrefixArtifacts(FileTestOutcome o, string relPrefix)
    {
        if (string.IsNullOrEmpty(relPrefix))
        {
            return o;
        }

        string? P(string? path) => string.IsNullOrEmpty(path) ? null : CombineRelative(relPrefix, path);
        List<string> PL(List<string> paths) => paths.Select(p => CombineRelative(relPrefix, p)).ToList();

        return new FileTestOutcome
        {
            Suite = o.Suite,
            PdfName = o.PdfName,
            InputPath = o.InputPath,
            RunResult = o.RunResult,
            PreviousStatus = o.PreviousStatus,
            Info = o.Info,
            Message = o.Message,
            DurationMs = o.DurationMs,
            ChangedPixels = o.ChangedPixels,
            TotalPixels = o.TotalPixels,
            DiffRatio = o.DiffRatio,
            ReviewWarnings = o.ReviewWarnings,
            NotApplicableReason = o.NotApplicableReason,
            Artifacts = new ArtifactLinks
            {
                CandidatePdf = P(o.Artifacts.CandidatePdf),
                DiffImages = PL(o.Artifacts.DiffImages),
                BaselineImages = PL(o.Artifacts.BaselineImages),
                CandidateImages = PL(o.Artifacts.CandidateImages),
                OverlayImages = PL(o.Artifacts.OverlayImages),
                BaselineContentDumps = PL(o.Artifacts.BaselineContentDumps),
                CandidateContentDumps = PL(o.Artifacts.CandidateContentDumps),
                RawContentDumps = PL(o.Artifacts.RawContentDumps),
                TextDiffFiles = PL(o.Artifacts.TextDiffFiles),
                TextValuesFile = P(o.Artifacts.TextValuesFile),
                TextRectsOverlayPdf = P(o.Artifacts.TextRectsOverlayPdf),
                SemanticSnapshotJson = P(o.Artifacts.SemanticSnapshotJson),
                SemanticReviewTxt = P(o.Artifacts.SemanticReviewTxt),
                SemanticOverlayPdf = P(o.Artifacts.SemanticOverlayPdf),
                SemanticDiffTxt = P(o.Artifacts.SemanticDiffTxt)
            }
        };
    }

    private static string CombineRelative(string prefix, string path)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return path.Replace('\\', '/');
        }
        return (prefix.TrimEnd('/', '\\') + "/" + path.TrimStart('/', '\\')).Replace('\\', '/');
    }

    private static int GetSortPriority(FileTestOutcome o)
    {
        return o.RunResult switch
        {
            RunResult.Regression => 0,
            RunResult.WorkerCrash => 1,
            RunResult.Timeout => 2,
            RunResult.MatchErrorIncrease => 3,
            RunResult.StatusChanged => 4,
            RunResult.Improvement => 5,
            RunResult.NewTest => 6,
            _ => 7
        };
    }

    private static Dictionary<string, int> CountByResult(IEnumerable<FileTestOutcome> outcomes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var o in outcomes)
        {
            var key = o.RunResult.ToString();
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        return counts;
    }

    private static Dictionary<string, int> CountByStatus(IEnumerable<FileTestOutcome> outcomes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var o in outcomes)
        {
            var key = o.Info.Status.ToString();
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        return counts;
    }

    internal static string? TryGetGitSha(string workingDir) => TryRunGit(workingDir, "rev-parse --short HEAD");

    internal static string? TryGetGitBranch(string workingDir)
    {
        var branch = TryRunGit(workingDir, "rev-parse --abbrev-ref HEAD");
        return string.IsNullOrWhiteSpace(branch) || string.Equals(branch, "HEAD", StringComparison.Ordinal)
            ? null
            : branch;
    }

    private static string? TryRunGit(string workingDir, string gitArgs)
    {
        try
        {
            var psi = new ProcessStartInfo("git", gitArgs)
            {
                WorkingDirectory = Directory.Exists(workingDir) ? workingDir : Environment.CurrentDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(1500);
            return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}

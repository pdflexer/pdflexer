using System.CommandLine;
using System.Diagnostics;
using pdflexer.PdfiumRegressionTester;

PdfRuntimeInitializer.EnsureTextAndEncodingInitialized();

var dataOption = new Option<string>(
    name: "--data",
    getDefaultValue: () => ".",
    description: "Path where baseline files live.");

var outputOption = new Option<string>(
    name: "--output",
    getDefaultValue: () => "./results",
    description: "Path where results should be stored.");

var pdfRootOption = new Option<string?>(
    name: "--pdfs",
    description: "Directory containing input PDFs.");

var includeNeedRepairOption = new Option<bool>(
    name: "--include-need-repair",
    getDefaultValue: () => false,
    description: "Include PDFs under <pdfs>/need_repair/.");

var pdfPathsOption = new Option<string[]>(
    name: "--pdf",
    description: "Explicit input PDF path (repeatable).");

var pdfListOption = new Option<string?>(
    name: "--pdf-list",
    description: "Path to a newline-delimited list of PDFs to run.");

var filterOption = new Option<string?>(
    name: "--filter",
    description: "Glob filter applied to PDF filenames (e.g. '*issue*').");

var typeOption = new Option<string>(
    name: "--type",
    getDefaultValue: () => "rebuild",
    description: "Comma-separated suites or 'all': quicksave, rebuild, dedup, model-rebuild, merge, text, semantic.");

var maxPagesOption = new Option<int?>(
    name: "--max-pages",
    description: "Maximum page count per PDF (default: 10 for model-rebuild, unlimited for others; 0 = unlimited).");

var pppOption = new Option<int>(
    name: "--ppp",
    getDefaultValue: () => 2,
    description: "Render scale (pixels per point) for visual comparisons (1-8).");

var compareModeOption = new Option<string>(
    name: "--compare-mode",
    getDefaultValue: () => "exact",
    description: "Comparison mode: exact | visual.");

var timeoutSecOption = new Option<int>(
    name: "--timeout-sec",
    getDefaultValue: () => 60,
    description: "Per-PDF timeout in seconds for worker processes (0 = unlimited).");

var workersOption = new Option<int>(
    name: "--workers",
    getDefaultValue: () => 1,
    description: "Number of isolated child worker processes.");

var keepOutputsOption = new Option<bool>(
    name: "--keep-outputs",
    getDefaultValue: () => false,
    description: "Retain candidate PDFs and overlays even for passing tests.");

var alwaysDumpOverlaysOption = new Option<bool>(
    name: "--always-dump-overlays",
    getDefaultValue: () => false,
    description: "Write overlay PDFs even for passing files.");

var strictOption = new Option<bool>(
    name: "--strict",
    getDefaultValue: () => false,
    description: "Fail on regressions, error increases, status changes, crashes, timeouts, and failing new tests.");

var indexOption = new Option<string>(
    name: "--index",
    getDefaultValue: () => string.Empty,
    description: "Optional suffix index for output log/jsonl files.");

var workerOption = new Option<bool>(
    name: "--worker",
    getDefaultValue: () => false,
    description: "Internal worker execution mode.")
{
    IsHidden = true
};

var manifestOption = new Option<string?>(
    name: "--manifest",
    description: "Internal worker manifest path.")
{
    IsHidden = true
};

var workerResultOption = new Option<string?>(
    name: "--worker-result",
    description: "Internal worker output JSONL path.")
{
    IsHidden = true
};

var rootCommand = new RootCommand("PdfLexer candidate-release regression tester");
rootCommand.AddOption(dataOption);
rootCommand.AddOption(outputOption);
rootCommand.AddOption(pdfRootOption);
rootCommand.AddOption(includeNeedRepairOption);
rootCommand.AddOption(pdfPathsOption);
rootCommand.AddOption(pdfListOption);
rootCommand.AddOption(filterOption);
rootCommand.AddOption(typeOption);
rootCommand.AddOption(maxPagesOption);
rootCommand.AddOption(pppOption);
rootCommand.AddOption(compareModeOption);
rootCommand.AddOption(timeoutSecOption);
rootCommand.AddOption(workersOption);
rootCommand.AddOption(keepOutputsOption);
rootCommand.AddOption(alwaysDumpOverlaysOption);
rootCommand.AddOption(strictOption);
rootCommand.AddOption(indexOption);
rootCommand.AddOption(workerOption);
rootCommand.AddOption(manifestOption);
rootCommand.AddOption(workerResultOption);

int returnCode = 0;

// Subcommand: download
var dlPdfsOption = new Option<string>("--pdfs", description: "Directory containing *.link files.") { IsRequired = true };
var dlTimeoutOption = new Option<int>("--timeout-sec", getDefaultValue: () => 60, description: "Per-request HTTP timeout in seconds.");
var dlConcurrencyOption = new Option<int>("--max-concurrency", getDefaultValue: () => 4, description: "Maximum concurrent downloads.");
var downloadCommand = new Command("download", "Download missing .link PDFs into the corpus directory.");
downloadCommand.AddOption(dlPdfsOption);
downloadCommand.AddOption(dlTimeoutOption);
downloadCommand.AddOption(dlConcurrencyOption);
downloadCommand.SetHandler(async (pdfs, timeoutSec, concurrency) =>
{
    returnCode = await CorpusDownloader.DownloadAsync(pdfs, timeoutSec, concurrency);
}, dlPdfsOption, dlTimeoutOption, dlConcurrencyOption);
rootCommand.AddCommand(downloadCommand);

// Subcommand: update-baseline
var ubSuiteOption = new Option<string>("--suite", description: "Suite to update (quicksave, rebuild, dedup, model-rebuild, merge, text, semantic).") { IsRequired = true };
var ubFromOption = new Option<string>("--from", description: "Run output directory, summary.json, or .err.jsonl path.") { IsRequired = true };
var ubDataOption = new Option<string>("--data", getDefaultValue: () => ".", description: "Baseline directory containing *.pdf-info.jsonl.");
var ubReasonOption = new Option<string>("--reason", description: "Required rationale for the baseline update.") { IsRequired = true };
var ubCategoryOption = new Option<string>("--category", getDefaultValue: () => "bug-fixed", description: "Category: bug-fixed | intentional-change | pdfium-discrepancy | malformed-pdf | accepted-non-goal.");
var ubOnlyImpOption = new Option<bool>("--only-improvements", getDefaultValue: () => false, description: "Apply only Improvement transitions.");
var ubAllOption = new Option<bool>("--all", getDefaultValue: () => false, description: "Apply all non-crash/non-timeout transitions (requires --allow-regressions if regressions exist).");
var ubAllowRegOption = new Option<bool>("--allow-regressions", getDefaultValue: () => false, description: "Explicitly permit absorbing regressions into the baseline.");
var ubDryRunOption = new Option<bool>("--dry-run", getDefaultValue: () => false, description: "Print delta without modifying baseline files or changelog.");

var updateBaselineCommand = new Command("update-baseline", "Deterministically update stored *.pdf-info.jsonl baselines with rationale tracking.");
updateBaselineCommand.AddOption(ubSuiteOption);
updateBaselineCommand.AddOption(ubFromOption);
updateBaselineCommand.AddOption(ubDataOption);
updateBaselineCommand.AddOption(ubReasonOption);
updateBaselineCommand.AddOption(ubCategoryOption);
updateBaselineCommand.AddOption(ubOnlyImpOption);
updateBaselineCommand.AddOption(ubAllOption);
updateBaselineCommand.AddOption(ubAllowRegOption);
updateBaselineCommand.AddOption(ubDryRunOption);
updateBaselineCommand.SetHandler((context) =>
{
    returnCode = BaselineManager.UpdateBaseline(
        context.ParseResult.GetValueForOption(ubSuiteOption)!,
        context.ParseResult.GetValueForOption(ubFromOption)!,
        context.ParseResult.GetValueForOption(ubDataOption) ?? ".",
        context.ParseResult.GetValueForOption(ubReasonOption)!,
        context.ParseResult.GetValueForOption(ubCategoryOption) ?? "bug-fixed",
        context.ParseResult.GetValueForOption(ubOnlyImpOption),
        context.ParseResult.GetValueForOption(ubAllOption),
        context.ParseResult.GetValueForOption(ubAllowRegOption),
        context.ParseResult.GetValueForOption(ubDryRunOption));
});
rootCommand.AddCommand(updateBaselineCommand);

// Subcommand: compare-runs
var crBaselineOption = new Option<string>("--baseline-run", description: "Baseline run directory, summary.json(.gz), recorded release label, or 'latest'.") { IsRequired = true };
var crCandidateOption = new Option<string>("--candidate-run", description: "Candidate run directory, summary.json(.gz), recorded release label, or 'latest'.") { IsRequired = true };
var crDataOption = new Option<string>("--data", getDefaultValue: () => ".", description: "Baseline directory for resolving 'latest' or recorded release labels.");
var crOutOption = new Option<string>("--out", getDefaultValue: () => "./run-comparison.md", description: "Output Markdown report path.");
var crStrictOption = new Option<bool>("--strict", getDefaultValue: () => false, description: "Fail on error increases, status changes, or failing new tests in addition to regressions.");

var compareRunsCommand = new Command("compare-runs", "Compare two regression run summaries (candidate release vs previous release).");
compareRunsCommand.AddOption(crBaselineOption);
compareRunsCommand.AddOption(crCandidateOption);
compareRunsCommand.AddOption(crDataOption);
compareRunsCommand.AddOption(crOutOption);
compareRunsCommand.AddOption(crStrictOption);
compareRunsCommand.SetHandler((baselineRun, candidateRun, crData, outFile, crStrict) =>
{
    returnCode = RunComparer.CompareRuns(baselineRun, candidateRun, outFile, crStrict, crData);
}, crBaselineOption, crCandidateOption, crDataOption, crOutOption, crStrictOption);
rootCommand.AddCommand(compareRunsCommand);

// Subcommand: record-run
var rrFromOption = new Option<string>("--from", description: "Run output directory or summary.json(.gz) to record.") { IsRequired = true };
var rrDataOption = new Option<string>("--data", getDefaultValue: () => ".", description: "Baseline directory where baselines/run-history.jsonl lives.");
var rrLabelOption = new Option<string>("--label", description: "Release or milestone label (e.g., v0.1.33-rc1 or hardening-2026-12-02).") { IsRequired = true };
var rrNotesOption = new Option<string?>("--notes", description: "Optional reviewer notes describing context or known findings.");
var rrCommitOption = new Option<string?>("--commit", description: "Optional git commit SHA override (defaults to run summary Commit / HEAD).");
var rrSaveSnapshotOption = new Option<bool>("--save-snapshot", getDefaultValue: () => true, description: "Save compressed portable snapshot under baselines/snapshots/ for future compare-runs.");
var rrOverwriteOption = new Option<bool>("--overwrite", getDefaultValue: () => false, description: "Overwrite an existing history entry with the same --label.");
var rrDryRunOption = new Option<bool>("--dry-run", getDefaultValue: () => false, description: "Print recorded metrics without writing history, markdown, or snapshot files.");

var recordRunCommand = new Command("record-run", "Record a regression run into the tracked longitudinal ledger, RELEASE_HISTORY.md, and portable snapshot.");
recordRunCommand.AddOption(rrFromOption);
recordRunCommand.AddOption(rrDataOption);
recordRunCommand.AddOption(rrLabelOption);
recordRunCommand.AddOption(rrNotesOption);
recordRunCommand.AddOption(rrCommitOption);
recordRunCommand.AddOption(rrSaveSnapshotOption);
recordRunCommand.AddOption(rrOverwriteOption);
recordRunCommand.AddOption(rrDryRunOption);
recordRunCommand.SetHandler((context) =>
{
    returnCode = RunHistoryManager.RecordRun(
        context.ParseResult.GetValueForOption(rrFromOption)!,
        context.ParseResult.GetValueForOption(rrDataOption) ?? ".",
        context.ParseResult.GetValueForOption(rrLabelOption)!,
        context.ParseResult.GetValueForOption(rrNotesOption),
        context.ParseResult.GetValueForOption(rrCommitOption),
        context.ParseResult.GetValueForOption(rrSaveSnapshotOption),
        context.ParseResult.GetValueForOption(rrOverwriteOption),
        context.ParseResult.GetValueForOption(rrDryRunOption));
});
rootCommand.AddCommand(recordRunCommand);

rootCommand.SetHandler(async (context) =>
{
    var isWorker = context.ParseResult.GetValueForOption(workerOption);
    if (isWorker)
    {
        var manifest = context.ParseResult.GetValueForOption(manifestOption)
            ?? throw new ArgumentException("--manifest is required with --worker");
        var workerResult = context.ParseResult.GetValueForOption(workerResultOption)
            ?? throw new ArgumentException("--worker-result is required with --worker");
        returnCode = WorkerCoordinator.RunWorkerMode(manifest, workerResult);
        return;
    }

    var totalSw = Stopwatch.StartNew();
    var dataArg = context.ParseResult.GetValueForOption(dataOption);
    var outputArg = context.ParseResult.GetValueForOption(outputOption) ?? "./results";
    var pdfRoot = context.ParseResult.GetValueForOption(pdfRootOption);
    var includeNeedRepair = context.ParseResult.GetValueForOption(includeNeedRepairOption);
    var pdfPaths = context.ParseResult.GetValueForOption(pdfPathsOption) ?? Array.Empty<string>();
    var pdfList = context.ParseResult.GetValueForOption(pdfListOption);
    var filter = context.ParseResult.GetValueForOption(filterOption);
    var typeArg = context.ParseResult.GetValueForOption(typeOption) ?? "rebuild";
    var maxPages = context.ParseResult.GetValueForOption(maxPagesOption);
    var ppp = context.ParseResult.GetValueForOption(pppOption);
    var compareModeStr = context.ParseResult.GetValueForOption(compareModeOption) ?? "exact";
    var timeoutSec = context.ParseResult.GetValueForOption(timeoutSecOption);
    var workers = context.ParseResult.GetValueForOption(workersOption);
    var keepOutputs = context.ParseResult.GetValueForOption(keepOutputsOption);
    var alwaysDumpOverlays = context.ParseResult.GetValueForOption(alwaysDumpOverlaysOption);
    var strict = context.ParseResult.GetValueForOption(strictOption);
    var index = context.ParseResult.GetValueForOption(indexOption) ?? string.Empty;

    if (ppp < 1 || ppp > 8)
    {
        Console.Error.WriteLine("--ppp must be between 1 and 8.");
        returnCode = 2;
        return;
    }

    if (!TryParseCompareMode(compareModeStr, out var compareMode))
    {
        Console.Error.WriteLine($"Invalid --compare-mode '{compareModeStr}'. Expected 'exact' or 'visual'.");
        returnCode = 2;
        return;
    }

    List<string> suites;
    try
    {
        suites = SuiteExecutor.ParseSuites(typeArg);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        returnCode = 2;
        return;
    }

    var dataDir = SuiteExecutor.ResolveDataDir(dataArg);
    var outputRoot = Path.GetFullPath(outputArg);
    Directory.CreateDirectory(outputRoot);

    List<string> discoveredPdfs;
    try
    {
        discoveredPdfs = SuiteExecutor.DiscoverPdfs(pdfRoot, includeNeedRepair, pdfPaths, pdfList, filter);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        returnCode = 1;
        return;
    }

    if (discoveredPdfs.Count == 0)
    {
        Console.Error.WriteLine("No PDF files matched the input selection.");
        returnCode = 1;
        return;
    }

    var isMultiSuite = suites.Count > 1;
    var forceWorkers = Environment.GetEnvironmentVariable("PDFLEXER_TEST_FORCE_WORKERS") == "1";
    var anyFailure = false;
    var suiteSummaries = new List<(string Suite, string OutputDir, RunSummary Summary)>();

    foreach (var suite in suites)
    {
        var suiteSw = Stopwatch.StartNew();
        var suiteOutput = isMultiSuite ? Path.Combine(outputRoot, suite) : outputRoot;
        Directory.CreateDirectory(suiteOutput);

        var baselineMap = SuiteExecutor.LoadBaseline(dataDir, suite);
        var (eligiblePdfs, skippedByLimit) = SuiteExecutor.FilterByMaxPages(discoveredPdfs, suite, maxPages);

        var config = new SuiteRunConfig
        {
            Suite = suite,
            DataDir = dataDir,
            OutputDir = suiteOutput,
            PdfsDir = pdfRoot,
            Ppp = ppp,
            CompareMode = compareMode,
            MaxPages = SuiteExecutor.GetEffectiveMaxPages(suite, maxPages),
            TimeoutSec = timeoutSec,
            Workers = workers,
            KeepOutputs = keepOutputs,
            AlwaysDumpOverlays = alwaysDumpOverlays,
            Strict = strict,
            IncludeNeedRepair = includeNeedRepair,
            Index = index
        };

        Console.WriteLine($"=== Suite '{suite}': {eligiblePdfs.Count} PDF(s), {skippedByLimit.Count} skipped by page limit, workers={workers}, ppp={ppp}, mode={compareMode} ===");

        List<FileTestOutcome> outcomes;
        if (workers > 1 || forceWorkers)
        {
            outcomes = await WorkerCoordinator.RunSuiteWithWorkersAsync(config, eligiblePdfs, baselineMap);
        }
        else
        {
            outcomes = SuiteExecutor.RunBatchInProcess(config, eligiblePdfs, baselineMap, index);
        }

        suiteSw.Stop();
        SuiteExecutor.WriteSuiteLogs(suiteOutput, suite, index, outcomes);

        var suiteExit = ExitCodeEvaluator.Evaluate(outcomes, strict);
        if (suiteExit != 0)
        {
            anyFailure = true;
        }

        var suiteSummary = ReportGenerator.WriteSuiteReport(config, outcomes, skippedByLimit, suiteSw.ElapsedMilliseconds, suiteExit);
        suiteSummaries.Add((suite, suiteOutput, suiteSummary));
        PrintSuiteSummary(suite, outcomes, skippedByLimit.Count, suiteSw.ElapsedMilliseconds, suiteExit);
    }

    totalSw.Stop();
    returnCode = anyFailure ? 1 : 0;

    if (isMultiSuite)
    {
        var meta = ReportGenerator.CreateMetadata(
            dataDir,
            ppp,
            compareMode,
            strict,
            workers,
            timeoutSec,
            maxPages,
            keepOutputs,
            totalSw.ElapsedMilliseconds);
        ReportGenerator.WriteMultiSuiteRollup(outputRoot, meta, suiteSummaries, returnCode);
    }

    Console.WriteLine($"Report: {Path.Combine(outputRoot, "report.html")}");
});

await rootCommand.InvokeAsync(args);
return returnCode;

static bool TryParseCompareMode(string value, out CompareMode mode)
{
    switch (value.Trim().ToLowerInvariant())
    {
        case "exact":
            mode = CompareMode.Exact;
            return true;
        case "visual":
        case "visualtolerance":
            mode = CompareMode.VisualTolerance;
            return true;
        default:
            mode = CompareMode.Exact;
            return false;
    }
}

static void PrintSuiteSummary(string suite, IReadOnlyList<FileTestOutcome> outcomes, int skippedCount, long durationMs, int exitCode)
{
    var byResult = outcomes
        .GroupBy(o => o.RunResult)
        .OrderBy(g => g.Key.ToString())
        .Select(g => $"{g.Key}={g.Count()}");
    var byStatus = outcomes
        .GroupBy(o => o.Info.Status)
        .OrderBy(g => g.Key.ToString())
        .Select(g => $"{g.Key}={g.Count()}");

    Console.WriteLine($"[{suite}] done in {durationMs}ms (exit={exitCode}, skipped={skippedCount}) | Results: {string.Join(", ", byResult)} | Status: {string.Join(", ", byStatus)}");
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace pdflexer.PdfiumRegressionTester;

internal static class RunHistoryManager
{
    public const string HistoryFileName = "run-history.jsonl";
    public const string HistoryMarkdownName = "RELEASE_HISTORY.md";
    public const string SnapshotsFolderName = "snapshots";

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static string SanitizeLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            throw new ArgumentException("Release/run label cannot be empty.", nameof(label));
        }

        var trimmed = label.Trim();
        if (trimmed.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Label 'latest' is reserved.", nameof(label));
        }

        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\'))
        {
            throw new ArgumentException($"Label '{trimmed}' cannot contain path separators or '..'.", nameof(label));
        }

        foreach (var ch in trimmed)
        {
            var isAsciiLetterOrDigit = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9');
            if (!isAsciiLetterOrDigit && ch != '.' && ch != '_' && ch != '-')
            {
                throw new ArgumentException($"Label '{trimmed}' contains invalid character '{ch}'. Allowed: ASCII letters, digits, '.', '_', '-'.", nameof(label));
            }
        }

        return trimmed;
    }

    internal static string? TryResolveSnapshotPath(string dataDir, string labelOrLatest)
    {
        if (string.IsNullOrWhiteSpace(labelOrLatest))
        {
            return null;
        }

        var resolvedData = SuiteExecutor.ResolveDataDir(dataDir);
        var baselinesDir = Path.Combine(resolvedData, "baselines");
        var snapshotsDir = Path.Combine(baselinesDir, SnapshotsFolderName);
        var key = labelOrLatest.Trim();

        if (key.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            var history = LoadHistory(resolvedData);
            var latestWithSnapshot = history.LastOrDefault(h => !string.IsNullOrWhiteSpace(h.SnapshotPath));
            if (latestWithSnapshot?.SnapshotPath != null)
            {
                var candidate = Path.Combine(baselinesDir, latestWithSnapshot.SnapshotPath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        var directExact = Path.Combine(snapshotsDir, key);
        if (File.Exists(directExact))
        {
            return directExact;
        }

        var directGzip = Path.Combine(snapshotsDir, key + ".summary.json.gz");
        if (File.Exists(directGzip))
        {
            return directGzip;
        }

        var entries = LoadHistory(resolvedData);
        var match = entries.LastOrDefault(e => e.Label.Equals(key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.SnapshotPath));
        if (match?.SnapshotPath != null)
        {
            var resolved = Path.Combine(baselinesDir, match.SnapshotPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(resolved))
            {
                return resolved;
            }
        }

        return null;
    }

    internal static List<RunHistoryEntry> LoadHistory(string dataDir)
    {
        var resolvedData = SuiteExecutor.ResolveDataDir(dataDir);
        var historyPath = Path.Combine(resolvedData, "baselines", HistoryFileName);
        var entries = new List<RunHistoryEntry>();
        if (!File.Exists(historyPath))
        {
            return entries;
        }

        foreach (var line in File.ReadLines(historyPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var entry = JsonSerializer.Deserialize<RunHistoryEntry>(line, CompactJsonOptions);
            if (entry != null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    public static int RecordRun(
        string fromPath,
        string dataDir,
        string label,
        string? notes = null,
        string? commitOverride = null,
        bool saveSnapshot = true,
        bool overwrite = false,
        bool dryRun = false)
    {
        string safeLabel;
        try
        {
            safeLabel = SanitizeLabel(label);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        RunSummary summary;
        try
        {
            summary = RunComparer.LoadSummary(fromPath, dataDir);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or JsonException)
        {
            Console.Error.WriteLine($"Unable to load run summary from '{fromPath}': {ex.Message}");
            return 1;
        }

        if (summary.Outcomes.Count == 0)
        {
            Console.Error.WriteLine($"Run summary at '{fromPath}' contains zero outcomes.");
            return 1;
        }

        var resolvedData = SuiteExecutor.ResolveDataDir(dataDir);
        var baselinesDir = Path.Combine(resolvedData, "baselines");
        var history = LoadHistory(resolvedData);

        var existingIdx = history.FindIndex(e => e.Label.Equals(safeLabel, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0 && !overwrite)
        {
            Console.Error.WriteLine($"Run label '{safeLabel}' already exists in {HistoryFileName}. Pass --overwrite to replace it.");
            return 1;
        }

        var (suiteMetrics, backfilledSkipped) = BuildSuiteMetrics(summary, fromPath);
        var commit = !string.IsNullOrWhiteSpace(commitOverride)
            ? commitOverride.Trim()
            : (!string.IsNullOrWhiteSpace(summary.Metadata.GitCommit)
                ? summary.Metadata.GitCommit
                : ReportGenerator.TryGetGitSha(resolvedData));
        var branch = ReportGenerator.TryGetGitBranch(resolvedData);
        var snapshotRelPath = saveSnapshot ? $"{SnapshotsFolderName}/{safeLabel}.summary.json.gz" : null;
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

        var entry = new RunHistoryEntry
        {
            Label = safeLabel,
            RecordedAtUtc = DateTime.UtcNow.ToString("O"),
            RunGeneratedAtUtc = summary.Metadata.GeneratedAtUtc,
            GitCommit = commit,
            GitBranch = branch,
            PdfLexerVersion = summary.Metadata.PdfLexerVersion,
            PdfiumVersion = summary.Metadata.PdfiumVersion,
            RuntimeFramework = summary.Metadata.RuntimeFramework,
            OsDescription = summary.Metadata.OsDescription,
            Ppp = summary.Metadata.Ppp,
            CompareMode = summary.Metadata.CompareMode,
            Strict = summary.Metadata.Strict,
            Workers = summary.Metadata.Workers,
            MaxPages = summary.Metadata.MaxPages,
            DurationMs = summary.Metadata.DurationMs,
            ExitCode = summary.ExitCode,
            TotalFiles = suiteMetrics.Sum(s => s.TotalFiles),
            UniquePdfs = summary.Outcomes.Select(o => o.PdfName).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            SkippedByFilterCount = suiteMetrics.Sum(s => s.SkippedByFilterCount),
            SnapshotPath = snapshotRelPath,
            Notes = cleanNotes,
            Suites = suiteMetrics
        };

        if (dryRun)
        {
            Console.WriteLine($"[dry-run] Would record '{entry.Label}' (commit={entry.GitCommit ?? "unknown"}, branch={entry.GitBranch ?? "unknown"}, suites={entry.Suites.Count}, evaluated={entry.TotalFiles}, skipped={entry.SkippedByFilterCount}, snapshot={snapshotRelPath ?? "none"}, overwrite={overwrite && existingIdx >= 0}).");
            foreach (var s in entry.Suites)
            {
                Console.WriteLine($"  - {s.Suite}: total={s.TotalFiles}, skipped={s.SkippedByFilterCount}, match={s.Match}, diff={s.Differences}, lexerErr={s.PdfLexerError}, pdfiumErr={s.PdfiumError}, skip={s.PdfLexerSkip}, crash={s.WorkerCrash}, to={s.Timeout}, reg={s.Regressions}, imp={s.Improvements}");
            }
            return 0;
        }

        Directory.CreateDirectory(baselinesDir);
        long? snapshotBytes = null;
        string? snapshotFullPath = null;
        if (snapshotRelPath != null)
        {
            snapshotFullPath = Path.Combine(baselinesDir, snapshotRelPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotFullPath)!);
            WriteCompactSnapshot(snapshotFullPath, summary, commit, suiteMetrics, backfilledSkipped);
            snapshotBytes = new FileInfo(snapshotFullPath).Length;
        }

        if (existingIdx >= 0)
        {
            history[existingIdx] = entry;
        }
        else
        {
            history.Add(entry);
        }

        var historyPath = Path.Combine(baselinesDir, HistoryFileName);
        using (var fs = File.Create(historyPath))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            foreach (var h in history)
            {
                sw.WriteLine(JsonSerializer.Serialize(h, CompactJsonOptions));
            }
        }

        var markdownPath = Path.Combine(baselinesDir, HistoryMarkdownName);
        File.WriteAllText(markdownPath, BuildHistoryMarkdown(history), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.WriteLine($"Recorded run '{entry.Label}' in {historyPath}");
        Console.WriteLine($"Updated release history table at {markdownPath}");
        if (snapshotFullPath != null && snapshotBytes.HasValue)
        {
            Console.WriteLine($"Saved portable snapshot at {snapshotFullPath} ({snapshotBytes.Value / 1024.0:F1} KB)");
        }

        return 0;
    }

    private static (List<SuiteHistoryMetrics> Metrics, List<SkippedPdfRecord> AllSkipped) BuildSuiteMetrics(
        RunSummary summary,
        string fromPath)
    {
        var refBySuite = summary.Suites.ToDictionary(s => s.Suite, StringComparer.OrdinalIgnoreCase);
        var grouped = summary.Outcomes
            .GroupBy(o => o.Suite, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => GetSuiteOrderIndex(g.Key))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var fullFrom = Path.GetFullPath(fromPath);
        var fromIsDir = Directory.Exists(fullFrom);
        var allSkipped = new List<SkippedPdfRecord>(summary.SkippedByFilter);
        var seenSkippedKeys = new HashSet<string>(
            allSkipped.Select(s => $"{s.PdfName}|{s.Reason}|{s.PageCount}"),
            StringComparer.OrdinalIgnoreCase);

        var metrics = new List<SuiteHistoryMetrics>(grouped.Count);

        foreach (var g in grouped)
        {
            var suiteName = g.Key;
            refBySuite.TryGetValue(suiteName, out var sRef);

            int skippedCount = sRef != null
                ? sRef.SkippedByFilterCount
                : (summary.Suites.Count == 0 ? summary.SkippedByFilter.Count : 0);

            if (skippedCount == 0 && fromIsDir && grouped.Count > 1)
            {
                var childSummaryPath = Path.Combine(fullFrom, suiteName, "summary.json");
                var childGzipPath = Path.Combine(fullFrom, suiteName, "summary.json.gz");
                var childPath = File.Exists(childSummaryPath) ? childSummaryPath : (File.Exists(childGzipPath) ? childGzipPath : null);
                if (childPath != null)
                {
                    try
                    {
                        var childSummary = RunComparer.LoadSummary(childPath);
                        if (childSummary.SkippedByFilter.Count > 0)
                        {
                            skippedCount = childSummary.SkippedByFilter.Count;
                            foreach (var rec in childSummary.SkippedByFilter)
                            {
                                var dedupKey = $"{rec.PdfName}|{rec.Reason}|{rec.PageCount}";
                                if (seenSkippedKeys.Add(dedupKey))
                                {
                                    allSkipped.Add(rec);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Ignore unreadable child summary; retain 0 skipped count.
                    }
                }
            }

            int match = 0, diff = 0, lexErr = 0, pdfiumErr = 0, skip = 0, crash = 0, timeout = 0;
            int reg = 0, imp = 0, inc = 0, chg = 0, nw = 0, warn = 0;

            foreach (var o in g)
            {
                switch (o.Info.Status)
                {
                    case TestStatus.Match: match++; break;
                    case TestStatus.Differences: diff++; break;
                    case TestStatus.PdfLexerError: lexErr++; break;
                    case TestStatus.PdfiumError: pdfiumErr++; break;
                    case TestStatus.PdfLexerSkip: skip++; break;
                    case TestStatus.WorkerCrash: crash++; break;
                    case TestStatus.Timeout: timeout++; break;
                }

                switch (o.RunResult)
                {
                    case RunResult.Regression: reg++; break;
                    case RunResult.Improvement: imp++; break;
                    case RunResult.MatchErrorIncrease: inc++; break;
                    case RunResult.StatusChanged: chg++; break;
                    case RunResult.NewTest: nw++; break;
                }

                warn += o.ReviewWarnings;
            }

            var durationMs = sRef?.DurationMs ?? summary.Metadata.DurationMs;
            var exitCode = sRef?.ExitCode ?? summary.ExitCode;

            metrics.Add(new SuiteHistoryMetrics
            {
                Suite = suiteName,
                TotalFiles = g.Count(),
                SkippedByFilterCount = skippedCount,
                ExitCode = exitCode,
                DurationMs = durationMs,
                Match = match,
                Differences = diff,
                PdfLexerError = lexErr,
                PdfiumError = pdfiumErr,
                PdfLexerSkip = skip,
                WorkerCrash = crash,
                Timeout = timeout,
                Regressions = reg,
                Improvements = imp,
                ErrorIncreases = inc,
                StatusChanges = chg,
                NewTests = nw,
                ReviewWarnings = warn
            });
        }

        return (metrics, allSkipped);
    }

    private static int GetSuiteOrderIndex(string suite)
    {
        for (var i = 0; i < SuiteExecutor.AllSuites.Length; i++)
        {
            if (SuiteExecutor.AllSuites[i].Equals(suite, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return SuiteExecutor.AllSuites.Length;
    }

    private static void WriteCompactSnapshot(
        string path,
        RunSummary source,
        string? commit,
        List<SuiteHistoryMetrics> suiteMetrics,
        List<SkippedPdfRecord> allSkipped)
    {
        var metricsBySuite = suiteMetrics.ToDictionary(m => m.Suite, StringComparer.OrdinalIgnoreCase);

        var portable = new RunSummary
        {
            SchemaVersion = source.SchemaVersion,
            Kind = source.Kind,
            Suite = source.Suite,
            Metadata = new RunMetadata
            {
                GeneratedAtUtc = source.Metadata.GeneratedAtUtc,
                GitCommit = commit,
                PdfLexerVersion = source.Metadata.PdfLexerVersion,
                PdfiumVersion = source.Metadata.PdfiumVersion,
                RuntimeFramework = source.Metadata.RuntimeFramework,
                OsDescription = source.Metadata.OsDescription,
                Ppp = source.Metadata.Ppp,
                CompareMode = source.Metadata.CompareMode,
                Strict = source.Metadata.Strict,
                Workers = source.Metadata.Workers,
                TimeoutSec = source.Metadata.TimeoutSec,
                MaxPages = source.Metadata.MaxPages,
                KeepOutputs = false,
                DurationMs = source.Metadata.DurationMs
            },
            RunResultCounts = new Dictionary<string, int>(source.RunResultCounts, StringComparer.Ordinal),
            StatusCounts = new Dictionary<string, int>(source.StatusCounts, StringComparer.Ordinal),
            Outcomes = source.Outcomes.Select(o => new FileTestOutcome
            {
                Suite = o.Suite,
                PdfName = o.PdfName,
                InputPath = string.Empty,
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
                Artifacts = new ArtifactLinks()
            }).ToList(),
            SkippedByFilter = allSkipped.Select(s => new SkippedPdfRecord
            {
                PdfName = s.PdfName,
                InputPath = string.Empty,
                PageCount = s.PageCount,
                Reason = s.Reason
            }).ToList(),
            Suites = source.Suites.Select(s => new SuiteSummaryRef
            {
                Suite = s.Suite,
                SummaryJsonPath = string.Empty,
                SummaryMdPath = string.Empty,
                ReportHtmlPath = string.Empty,
                TotalFiles = s.TotalFiles,
                SkippedByFilterCount = metricsBySuite.TryGetValue(s.Suite, out var m) ? m.SkippedByFilterCount : s.SkippedByFilterCount,
                RunResultCounts = new Dictionary<string, int>(s.RunResultCounts, StringComparer.Ordinal),
                StatusCounts = new Dictionary<string, int>(s.StatusCounts, StringComparer.Ordinal),
                DurationMs = s.DurationMs,
                ExitCode = s.ExitCode
            }).ToList(),
            ExitCode = source.ExitCode
        };

        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.SmallestSize);
        JsonSerializer.Serialize(gz, portable, CompactJsonOptions);
    }

    internal static string BuildHistoryMarkdown(IReadOnlyList<RunHistoryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Candidate Release Regression History");
        sb.AppendLine();
        sb.AppendLine($"_Auto-generated from [`{HistoryFileName}`]({HistoryFileName}) by `record-run`. Do not edit manually; add entries with `record-run`._");
        sb.AppendLine();

        var ordered = entries
            .Select((entry, index) => (entry, index))
            .OrderByDescending(x => x.entry.RunGeneratedAtUtc, StringComparer.Ordinal)
            .ThenByDescending(x => x.index)
            .Select(x => x.entry)
            .ToList();

        sb.AppendLine("## Run Overview");
        sb.AppendLine();
        sb.AppendLine("| Date (UTC) | Label | Commit | PDFium | ppp / Mode | Suites | Evaluated (Skipped) | Match | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg / Imp | Duration | Snapshot |");
        sb.AppendLine("| --- | --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: | --- |");

        foreach (var e in ordered)
        {
            var dateStr = FormatDateUtc(e.RunGeneratedAtUtc);
            var commitStr = string.IsNullOrWhiteSpace(e.GitCommit) ? "-" : $"`{MdCell(e.GitCommit)}`";
            var pdfiumStr = string.IsNullOrWhiteSpace(e.PdfiumVersion) ? "-" : $"`{MdCell(e.PdfiumVersion)}`";
            var match = e.Suites.Sum(s => s.Match);
            var diff = e.Suites.Sum(s => s.Differences);
            var lexErr = e.Suites.Sum(s => s.PdfLexerError);
            var pdfiumErr = e.Suites.Sum(s => s.PdfiumError);
            var skip = e.Suites.Sum(s => s.PdfLexerSkip);
            var crashTo = e.Suites.Sum(s => s.WorkerCrash + s.Timeout);
            var reg = e.Suites.Sum(s => s.Regressions);
            var imp = e.Suites.Sum(s => s.Improvements);
            var evalStr = e.SkippedByFilterCount > 0 ? $"{e.TotalFiles} ({e.SkippedByFilterCount})" : e.TotalFiles.ToString();
            var durStr = FormatDuration(e.DurationMs);
            var snapStr = string.IsNullOrWhiteSpace(e.SnapshotPath)
                ? "-"
                : $"[`.json.gz`]({MdCell(e.SnapshotPath)})";

            sb.AppendLine($"| {dateStr} | `{MdCell(e.Label)}` | {commitStr} | {pdfiumStr} | `{e.Ppp}` / `{MdCell(e.CompareMode)}` | {e.Suites.Count} | {evalStr} | {match} | {diff} | {lexErr} | {pdfiumErr} | {skip} | {crashTo} | {reg} / {imp} | {durStr} | {snapStr} |");
        }
        sb.AppendLine();

        var suiteNames = ordered
            .SelectMany(e => e.Suites.Select(s => s.Suite))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(GetSuiteOrderIndex)
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (suiteNames.Count > 0)
        {
            sb.AppendLine("## Per-Suite Trends");
            sb.AppendLine();

            foreach (var suiteName in suiteNames)
            {
                sb.AppendLine($"### `{suiteName}`");
                sb.AppendLine();
                sb.AppendLine("| Date (UTC) | Label | Commit | Evaluated (Skipped) | Match (%) | Diff | LexerErr | PDFiumErr | Skip | Crash/TO | Reg | Imp | Duration |");
                sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");

                foreach (var e in ordered)
                {
                    var s = e.Suites.FirstOrDefault(x => x.Suite.Equals(suiteName, StringComparison.OrdinalIgnoreCase));
                    if (s == null)
                    {
                        continue;
                    }

                    var dateStr = FormatDateUtc(e.RunGeneratedAtUtc);
                    var commitStr = string.IsNullOrWhiteSpace(e.GitCommit) ? "-" : $"`{MdCell(e.GitCommit)}`";
                    var evalStr = s.SkippedByFilterCount > 0 ? $"{s.TotalFiles} ({s.SkippedByFilterCount})" : s.TotalFiles.ToString();
                    var pct = s.TotalFiles > 0 ? (100.0 * s.Match / s.TotalFiles) : 0.0;
                    var crashTo = s.WorkerCrash + s.Timeout;

                    sb.AppendLine($"| {dateStr} | `{MdCell(e.Label)}` | {commitStr} | {evalStr} | {s.Match} ({pct:F1}%) | {s.Differences} | {s.PdfLexerError} | {s.PdfiumError} | {s.PdfLexerSkip} | {crashTo} | {s.Regressions} | {s.Improvements} | {FormatDuration(s.DurationMs)} |");
                }
                sb.AppendLine();
            }
        }

        sb.AppendLine("## Recorded Runs & Notes");
        sb.AppendLine();
        foreach (var e in ordered)
        {
            var statusLabel = e.ExitCode == 0 ? "PASS" : "FAIL";
            var branchPart = string.IsNullOrWhiteSpace(e.GitBranch) ? string.Empty : $" on `{e.GitBranch}`";
            sb.AppendLine($"### `{e.Label}` — {FormatDateUtc(e.RunGeneratedAtUtc)} ({statusLabel})");
            sb.AppendLine();
            sb.AppendLine($"- **Commit / Versions**: `{e.GitCommit ?? "unknown"}`{branchPart} | PdfLexer `{e.PdfLexerVersion ?? "unknown"}` | PDFiumCore `{e.PdfiumVersion ?? "unknown"}`");
            sb.AppendLine($"- **Environment**: `{e.RuntimeFramework}` on `{e.OsDescription}` | `ppp={e.Ppp}`, `mode={e.CompareMode}`, `strict={e.Strict}`, `workers={e.Workers}`, `maxPages={e.MaxPages?.ToString() ?? "unlimited"}`");
            if (!string.IsNullOrWhiteSpace(e.Notes))
            {
                sb.AppendLine($"- **Notes**: {e.Notes}");
            }
            if (!string.IsNullOrWhiteSpace(e.SnapshotPath))
            {
                sb.AppendLine($"- **Compare candidate against this run**:");
                sb.AppendLine("  ```powershell");
                sb.AppendLine($"  dotnet run --project util/pdflexer.PdfiumRegressionTester -c Release -f net10.0 -- compare-runs --data util/pdflexer.PdfiumRegressionTester --baseline-run {e.Label} --candidate-run <candidate-dir> --out test/results/delta.md");
                sb.AppendLine("  ```");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string FormatDateUtc(string isoUtc)
    {
        return isoUtc.Length >= 10 ? isoUtc[..10] : isoUtc;
    }

    private static string FormatDuration(long durationMs)
    {
        if (durationMs < 1000)
        {
            return $"{durationMs} ms";
        }
        return $"{durationMs / 1000.0:F1} s";
    }

    private static string MdCell(string? value)
    {
        return (value ?? string.Empty)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Replace("|", "\\|");
    }
}

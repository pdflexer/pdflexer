using System.Text.Json.Serialization;

namespace pdflexer.PdfiumRegressionTester;

public enum TestStatus
{
    PdfLexerError = 0,
    PdfLexerSkip = 1,
    Differences = 2,
    PdfiumError = 3,
    Match = 4,
    WorkerCrash = 5,
    Timeout = 6
}

public enum RunResult
{
    NewTest,
    Regression,
    MatchErrorIncrease,
    Improvement,
    Match,
    StatusChanged,
    WorkerCrash,
    Timeout
}

public class ErrInfo
{
    public string PdfName { get; set; } = null!;
    public List<string>? Errs { get; set; }
    public int ErrCount { get; set; }
    public List<int>? FailedPages { get; set; }
    public bool Failure { get; set; }
    public string? FailureMsg { get; set; }
    public TestStatus Status { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UpdatedAt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Commit { get; set; }
}

internal sealed class ArtifactLinks
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CandidatePdf { get; set; }

    public List<string> DiffImages { get; init; } = new();
    public List<string> BaselineImages { get; init; } = new();
    public List<string> CandidateImages { get; init; } = new();
    public List<string> OverlayImages { get; init; } = new();
    public List<string> BaselineContentDumps { get; init; } = new();
    public List<string> CandidateContentDumps { get; init; } = new();
    public List<string> RawContentDumps { get; init; } = new();
    public List<string> TextDiffFiles { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextValuesFile { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextRectsOverlayPdf { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SemanticSnapshotJson { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SemanticReviewTxt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SemanticOverlayPdf { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SemanticDiffTxt { get; set; }
}

internal sealed class FileTestOutcome
{
    public required string Suite { get; init; }
    public required string PdfName { get; init; }
    public required string InputPath { get; init; }
    public required RunResult RunResult { get; init; }
    public TestStatus? PreviousStatus { get; init; }
    public required ErrInfo Info { get; init; }
    public string Message { get; init; } = string.Empty;
    public long DurationMs { get; init; }
    public long ChangedPixels { get; init; }
    public long TotalPixels { get; init; }
    public double DiffRatio { get; init; }
    public int ReviewWarnings { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NotApplicableReason { get; init; }

    public ArtifactLinks Artifacts { get; init; } = new();
}

internal sealed class SkippedPdfRecord
{
    public required string PdfName { get; init; }
    public required string InputPath { get; init; }
    public int PageCount { get; init; }
    public required string Reason { get; init; }
}

internal sealed class SuiteRunConfig
{
    public required string Suite { get; init; }
    public required string DataDir { get; init; }
    public required string OutputDir { get; init; }
    public string? PdfsDir { get; init; }
    public int Ppp { get; init; } = 2;
    public CompareMode CompareMode { get; init; } = CompareMode.Exact;
    public int? MaxPages { get; init; }
    public int TimeoutSec { get; init; } = 60;
    public int Workers { get; init; } = 1;
    public bool KeepOutputs { get; init; }
    public bool AlwaysDumpOverlays { get; init; }
    public bool Strict { get; init; }
    public bool IncludeNeedRepair { get; init; }
    public string Index { get; init; } = string.Empty;
}

internal sealed class RunMetadata
{
    public required string GeneratedAtUtc { get; init; }
    public string? GitCommit { get; init; }
    public string? PdfLexerVersion { get; init; }
    public string? PdfiumVersion { get; init; }
    public required string RuntimeFramework { get; init; }
    public required string OsDescription { get; init; }
    public int Ppp { get; init; }
    public string CompareMode { get; init; } = "Exact";
    public bool Strict { get; init; }
    public int Workers { get; init; }
    public int TimeoutSec { get; init; }
    public int? MaxPages { get; init; }
    public bool KeepOutputs { get; init; }
    public long DurationMs { get; init; }
}

internal sealed class SuiteSummaryRef
{
    public required string Suite { get; init; }
    public required string SummaryJsonPath { get; init; }
    public required string SummaryMdPath { get; init; }
    public required string ReportHtmlPath { get; init; }
    public int TotalFiles { get; init; }
    public int SkippedByFilterCount { get; init; }
    public Dictionary<string, int> RunResultCounts { get; init; } = new();
    public Dictionary<string, int> StatusCounts { get; init; } = new();
    public long DurationMs { get; init; }
    public int ExitCode { get; init; }
}

internal sealed class RunSummary
{
    public int SchemaVersion { get; init; } = 1;
    public required string Kind { get; init; } // "suite" or "multi-suite"
    public string? Suite { get; init; }
    public required RunMetadata Metadata { get; init; }
    public Dictionary<string, int> RunResultCounts { get; init; } = new();
    public Dictionary<string, int> StatusCounts { get; init; } = new();
    public List<FileTestOutcome> Outcomes { get; init; } = new();
    public List<SkippedPdfRecord> SkippedByFilter { get; init; } = new();
    public List<SuiteSummaryRef> Suites { get; init; } = new();
    public int ExitCode { get; init; }
}

internal sealed class RunHistoryEntry
{
    public int SchemaVersion { get; init; } = 1;
    public required string Label { get; init; }
    public required string RecordedAtUtc { get; init; }
    public required string RunGeneratedAtUtc { get; init; }
    public string? GitCommit { get; init; }
    public string? GitBranch { get; init; }
    public string? PdfLexerVersion { get; init; }
    public string? PdfiumVersion { get; init; }
    public required string RuntimeFramework { get; init; }
    public required string OsDescription { get; init; }
    public int Ppp { get; init; }
    public string CompareMode { get; init; } = "Exact";
    public bool Strict { get; init; }
    public int Workers { get; init; }
    public int? MaxPages { get; init; }
    public long DurationMs { get; init; }
    public int ExitCode { get; init; }
    public int TotalFiles { get; init; }
    public int UniquePdfs { get; init; }
    public int SkippedByFilterCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SnapshotPath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Notes { get; init; }

    public List<SuiteHistoryMetrics> Suites { get; init; } = new();
}

internal sealed class SuiteHistoryMetrics
{
    public required string Suite { get; init; }
    public int TotalFiles { get; init; }
    public int SkippedByFilterCount { get; init; }
    public int ExitCode { get; init; }
    public long DurationMs { get; init; }
    public int Match { get; init; }
    public int Differences { get; init; }
    public int PdfLexerError { get; init; }
    public int PdfiumError { get; init; }
    public int PdfLexerSkip { get; init; }
    public int WorkerCrash { get; init; }
    public int Timeout { get; init; }
    public int Regressions { get; init; }
    public int Improvements { get; init; }
    public int ErrorIncreases { get; init; }
    public int StatusChanges { get; init; }
    public int NewTests { get; init; }
    public int ReviewWarnings { get; init; }
}

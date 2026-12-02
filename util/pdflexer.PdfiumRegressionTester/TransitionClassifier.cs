namespace pdflexer.PdfiumRegressionTester;

internal static class TransitionClassifier
{
    public static (RunResult Result, string Message, TestStatus? PreviousStatus) Classify(ErrInfo? baseline, ErrInfo current)
    {
        if (current.Status == TestStatus.WorkerCrash)
        {
            var msg = string.IsNullOrWhiteSpace(current.FailureMsg)
                ? "Worker process crashed."
                : current.FailureMsg!;
            return (RunResult.WorkerCrash, msg, baseline != null ? NormalizeStatus(baseline) : null);
        }

        if (current.Status == TestStatus.Timeout)
        {
            var msg = string.IsNullOrWhiteSpace(current.FailureMsg)
                ? "Worker timed out."
                : current.FailureMsg!;
            return (RunResult.Timeout, msg, baseline != null ? NormalizeStatus(baseline) : null);
        }

        if (baseline == null)
        {
            var pages = current.FailedPages?.Count ?? 0;
            var msg = current.Status switch
            {
                TestStatus.Match => "New test matched.",
                TestStatus.Differences => $"New test has differences on {pages} page(s).",
                TestStatus.PdfLexerSkip => $"New test skipped: {current.FailureMsg ?? "unsupported"}",
                TestStatus.PdfiumError => $"New test hit PDFium error: {current.FailureMsg ?? "baseline load/render error"}",
                TestStatus.PdfLexerError => $"New test failed with PdfLexer error: {current.FailureMsg ?? "error"}",
                _ => $"New test completed with {current.Status}."
            };
            return (RunResult.NewTest, msg, null);
        }

        var prevStatus = NormalizeStatus(baseline);
        var basePages = NormalizePages(baseline.FailedPages);
        var candPages = NormalizePages(current.FailedPages);

        if (prevStatus == current.Status)
        {
            if (!basePages.SequenceEqual(candPages))
            {
                var hasNewFailedPages = candPages.Any(p => !basePages.Contains(p));
                if (!hasNewFailedPages && candPages.Count < basePages.Count)
                {
                    if (current.ErrCount > baseline.ErrCount)
                    {
                        return (RunResult.Regression, $"Failed pages reduced ({basePages.Count} -> {candPages.Count}) but error count increased ({baseline.ErrCount} -> {current.ErrCount}).", prevStatus);
                    }
                    return (RunResult.Improvement, $"Failed pages reduced ({basePages.Count} -> {candPages.Count}).", prevStatus);
                }

                return (RunResult.Regression, $"Failed pages changed ([{string.Join(',', basePages)}] -> [{string.Join(',', candPages)}]).", prevStatus);
            }

            if (current.ErrCount > baseline.ErrCount)
            {
                return (RunResult.MatchErrorIncrease, $"Error count increased ({baseline.ErrCount} -> {current.ErrCount}).", prevStatus);
            }

            if (current.ErrCount < baseline.ErrCount)
            {
                return (RunResult.Improvement, $"Error count decreased ({baseline.ErrCount} -> {current.ErrCount}).", prevStatus);
            }

            return (RunResult.Match, string.Empty, prevStatus);
        }

        var transition = ClassifyStatusChange(prevStatus, current.Status);
        return (transition, $"Status to {current.Status} from {prevStatus}", prevStatus);
    }

    public static TestStatus NormalizeStatus(ErrInfo info)
    {
        if (info.Failure && info.Status == TestStatus.Match)
        {
            return TestStatus.PdfLexerError;
        }
        if (info.Failure && info.Status == TestStatus.PdfLexerError)
        {
            return TestStatus.PdfLexerError;
        }
        if (info.FailedPages != null && info.FailedPages.Count > 0 && info.Status == TestStatus.Match)
        {
            return TestStatus.Differences;
        }
        return info.Status;
    }

    private static RunResult ClassifyStatusChange(TestStatus from, TestStatus to)
    {
        return (from, to) switch
        {
            (_, TestStatus.Match) => RunResult.Improvement,
            (TestStatus.PdfLexerError, TestStatus.Differences) => RunResult.Improvement,

            (TestStatus.Match, TestStatus.Differences) => RunResult.Regression,
            (TestStatus.Match, TestStatus.PdfLexerError) => RunResult.Regression,
            (TestStatus.Match, TestStatus.PdfLexerSkip) => RunResult.Regression,
            (TestStatus.Differences, TestStatus.PdfLexerError) => RunResult.Regression,
            (TestStatus.Differences, TestStatus.PdfLexerSkip) => RunResult.Regression,
            (TestStatus.PdfLexerSkip, TestStatus.PdfLexerError) => RunResult.Regression,
            (TestStatus.PdfiumError, TestStatus.PdfLexerError) => RunResult.Regression,

            // Explicit non-improvement transitions: e.g. Differences -> PdfiumError, PdfLexerError -> PdfLexerSkip
            (TestStatus.Match, TestStatus.PdfiumError) => RunResult.StatusChanged,
            (TestStatus.Differences, TestStatus.PdfiumError) => RunResult.StatusChanged,
            (TestStatus.PdfLexerError, TestStatus.PdfLexerSkip) => RunResult.StatusChanged,
            (TestStatus.PdfLexerError, TestStatus.PdfiumError) => RunResult.StatusChanged,
            (TestStatus.PdfLexerSkip, TestStatus.Differences) => RunResult.StatusChanged,
            (TestStatus.PdfLexerSkip, TestStatus.PdfiumError) => RunResult.StatusChanged,
            (TestStatus.PdfiumError, TestStatus.Differences) => RunResult.StatusChanged,
            (TestStatus.PdfiumError, TestStatus.PdfLexerSkip) => RunResult.StatusChanged,

            _ => RunResult.StatusChanged
        };
    }

    private static List<int> NormalizePages(List<int>? pages)
    {
        if (pages == null || pages.Count == 0)
        {
            return new List<int>();
        }

        return pages.Distinct().OrderBy(x => x).ToList();
    }
}

internal static class ExitCodeEvaluator
{
    public static int Evaluate(IEnumerable<FileTestOutcome> outcomes, bool strict)
    {
        return ShouldFail(outcomes, strict) ? 1 : 0;
    }

    public static bool ShouldFail(IEnumerable<FileTestOutcome> outcomes, bool strict)
    {
        foreach (var outcome in outcomes)
        {
            switch (outcome.RunResult)
            {
                case RunResult.Regression:
                case RunResult.WorkerCrash:
                case RunResult.Timeout:
                    return true;
                case RunResult.MatchErrorIncrease:
                case RunResult.StatusChanged:
                    if (strict)
                    {
                        return true;
                    }
                    break;
                case RunResult.NewTest:
                    if (strict && outcome.Info.Status is TestStatus.Differences or TestStatus.PdfLexerError)
                    {
                        return true;
                    }
                    break;
            }
        }

        return false;
    }
}

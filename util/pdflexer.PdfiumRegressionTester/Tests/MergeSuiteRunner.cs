using System.Diagnostics;
using PdfLexer;
using PdfLexer.Serializers;

namespace pdflexer.PdfiumRegressionTester.Tests;

internal sealed class MergeSuiteRunner
{
    private readonly Dictionary<string, ErrInfo> _baseline;
    private readonly SuiteRunConfig _config;

    public MergeSuiteRunner(Dictionary<string, ErrInfo> baseline, SuiteRunConfig config)
    {
        _baseline = baseline;
        _config = config;
    }

    public List<FileTestOutcome> RunBatch(
        IReadOnlyList<string> pdfPaths,
        string workerTag = "",
        Action<string>? onStartPdf = null,
        Action<FileTestOutcome>? onCompletedOutcome = null)
    {
        Directory.CreateDirectory(_config.OutputDir);
        var outcomes = new List<FileTestOutcome>(pdfPaths.Count);
        var tag = string.IsNullOrWhiteSpace(workerTag) ? string.Empty : $"_{workerTag}";
        var mergedPath = Path.Combine(_config.OutputDir, $"all_merged{tag}.pdf");

        var mergedItems = new List<(string FilePath, int StartPage, int EndPage, List<string> Errors, int ErrorCount, long ElapsedMs)>();

        try
        {
            using (var fo = File.Create(mergedPath))
            using (var sw = new StreamingWriter(fo))
            {
                foreach (var file in pdfPaths)
                {
                    onStartPdf?.Invoke(file);
                    var fileSw = Stopwatch.StartNew();
                    var nm = Path.GetFileName(file);
                    try
                    {
                        using var ctx = new ParsingContext(new ParsingOptions { MaxErrorRetention = 10, ThrowOnErrors = false });
                        using var fr = File.OpenRead(file);
                        using var doc = PdfDocument.Open(fr);
                        if (doc.Trailer.Get(PdfName.Encrypt) != null)
                        {
                            fileSw.Stop();
                            var skipInfo = new ErrInfo
                            {
                                PdfName = nm,
                                Status = TestStatus.PdfLexerSkip,
                                FailureMsg = "Encrypted PDF skipped in merge suite.",
                                FailedPages = new List<int>(),
                                Errs = new List<string>()
                            };
                            var skipOutcome = BuildOutcome(file, skipInfo, fileSw.ElapsedMilliseconds, new ArtifactLinks(), 0, 0, 0);
                            outcomes.Add(skipOutcome);
                            onCompletedOutcome?.Invoke(skipOutcome);
                            continue;
                        }

                        var start = sw.PageCount;
                        foreach (var pg in doc.Pages)
                        {
                            sw.AddPage(pg);
                        }
                        fileSw.Stop();
                        mergedItems.Add((file, start, sw.PageCount, ctx.ParsingErrors.ToList(), ctx.ErrorCount, fileSw.ElapsedMilliseconds));
                    }
                    catch (PdfLexerPasswordException)
                    {
                        fileSw.Stop();
                        var skipInfo = new ErrInfo
                        {
                            PdfName = nm,
                            Status = TestStatus.PdfLexerSkip,
                            FailureMsg = "PdfLexerPasswordException",
                            FailedPages = new List<int>(),
                            Errs = new List<string>()
                        };
                        var skipOutcome = BuildOutcome(file, skipInfo, fileSw.ElapsedMilliseconds, new ArtifactLinks(), 0, 0, 0);
                        outcomes.Add(skipOutcome);
                        onCompletedOutcome?.Invoke(skipOutcome);
                    }
                    catch (NotSupportedException ex) when (ex.Message.Contains("encryption", StringComparison.OrdinalIgnoreCase))
                    {
                        fileSw.Stop();
                        var skipInfo = new ErrInfo
                        {
                            PdfName = nm,
                            Status = TestStatus.PdfLexerSkip,
                            FailureMsg = "NotSupportedException - encryption",
                            FailedPages = new List<int>(),
                            Errs = new List<string>()
                        };
                        var skipOutcome = BuildOutcome(file, skipInfo, fileSw.ElapsedMilliseconds, new ArtifactLinks(), 0, 0, 0);
                        outcomes.Add(skipOutcome);
                        onCompletedOutcome?.Invoke(skipOutcome);
                    }
                    catch (Exception ex)
                    {
                        fileSw.Stop();
                        var errInfo = new ErrInfo
                        {
                            PdfName = nm,
                            Status = TestStatus.PdfLexerError,
                            Failure = true,
                            FailureMsg = ex.Message,
                            ErrCount = 1,
                            Errs = new List<string> { ex.Message },
                            FailedPages = new List<int>()
                        };
                        var errOutcome = BuildOutcome(file, errInfo, fileSw.ElapsedMilliseconds, new ArtifactLinks(), 0, 0, 0);
                        outcomes.Add(errOutcome);
                        onCompletedOutcome?.Invoke(errOutcome);
                    }
                }

                sw.Complete(new PdfDictionary());
            }

            if (mergedItems.Count > 0)
            {
                using var allFs = File.OpenRead(mergedPath);
                using var all = PdfDocument.Open(allFs);

                foreach (var (pdf, start, end, errs, errCount, prepMs) in mergedItems)
                {
                    onStartPdf?.Invoke(pdf);
                    var sw = Stopwatch.StartNew();
                    var nm = Path.GetFileName(pdf);
                    var bn = Path.GetFileNameWithoutExtension(pdf);
                    var candidatePath = Path.Combine(_config.OutputDir, nm);
                    var artifacts = new ArtifactLinks();
                    long totalChangedPixels = 0;
                    long totalPixels = 0;
                    double maxDiffRatio = 0d;

                    ErrInfo info;
                    try
                    {
                        using (var doc = PdfDocument.Create())
                        {
                            for (var i = start; i < end; i++)
                            {
                                doc.Pages.Add(all.Pages[i]);
                            }
                            using var fo = File.Create(candidatePath);
                            doc.SaveTo(fo);
                        }

                        var comparer = new Compare(
                            Path.Combine(_config.OutputDir, bn),
                            _config.Ppp,
                            new CompareArtifactOptions { SaveVisualDiffArtifacts = true });
                        var pgs = comparer.CompareAllPages(pdf, candidatePath, _config.CompareMode);

                        var changedPages = new List<int>();
                        var pagesToDump = new List<int>();
                        var hasBaselineError = false;
                        var hasCandidateChanges = false;
                        string? firstPdfiumErr = null;

                        for (var i = 0; i < pgs.Count; i++)
                        {
                            var pg = pgs[i];
                            totalChangedPixels += pg.ChangedPixels;
                            totalPixels += pg.TotalPixels;
                            if (pg.DiffRatio > maxDiffRatio)
                            {
                                maxDiffRatio = pg.DiffRatio;
                            }

                            if (!pg.HadChanges)
                            {
                                continue;
                            }

                            if (pg.Type == ChangeType.ErrorBaseline)
                            {
                                hasBaselineError = true;
                                firstPdfiumErr ??= pg.Error ?? $"PDFium baseline error on page {i}.";
                                continue;
                            }

                            hasCandidateChanges = true;
                            changedPages.Add(i);

                            if (!string.IsNullOrEmpty(pg.DiffImage))
                            {
                                artifacts.DiffImages.Add(TestRunner.MakeRelativePath(_config.OutputDir, pg.DiffImage));
                            }
                            if (!string.IsNullOrEmpty(pg.BaselineImage))
                            {
                                artifacts.BaselineImages.Add(TestRunner.MakeRelativePath(_config.OutputDir, pg.BaselineImage));
                            }
                            if (!string.IsNullOrEmpty(pg.CandidateImage))
                            {
                                artifacts.CandidateImages.Add(TestRunner.MakeRelativePath(_config.OutputDir, pg.CandidateImage));
                            }
                            if (!string.IsNullOrEmpty(pg.OverlayImage))
                            {
                                artifacts.OverlayImages.Add(TestRunner.MakeRelativePath(_config.OutputDir, pg.OverlayImage));
                            }

                            if (pg.Type is ChangeType.ChangesFound or ChangeType.MissingCandidate or ChangeType.MissingBaseline)
                            {
                                pagesToDump.Add(i);
                            }
                            else if (!string.IsNullOrEmpty(pg.Error))
                            {
                                errs.Add(pg.Error);
                            }
                        }

                        info = new ErrInfo
                        {
                            PdfName = nm,
                            Errs = errs,
                            ErrCount = errCount,
                            FailedPages = changedPages,
                            FailureMsg = hasBaselineError && !hasCandidateChanges ? firstPdfiumErr : null,
                            Status = hasCandidateChanges
                                ? TestStatus.Differences
                                : hasBaselineError
                                    ? TestStatus.PdfiumError
                                    : TestStatus.Match
                        };

                        if (pagesToDump.Count > 0)
                        {
                            TestRunner.DumpChangedPagesLazily(pdf, candidatePath, _config.OutputDir, bn, pagesToDump, artifacts, info);
                        }
                    }
                    catch (Exception ex)
                    {
                        info = new ErrInfo
                        {
                            PdfName = nm,
                            Status = TestStatus.PdfLexerError,
                            Failure = true,
                            FailureMsg = ex.Message,
                            ErrCount = errCount + 1,
                            Errs = errs.Append(ex.Message).ToList(),
                            FailedPages = new List<int>()
                        };
                    }

                    sw.Stop();
                    var outcome = BuildOutcome(pdf, info, prepMs + sw.ElapsedMilliseconds, artifacts, totalChangedPixels, totalPixels, maxDiffRatio);
                    var isCleanPass = outcome.Info.Status == TestStatus.Match
                        && outcome.RunResult is RunResult.Match or RunResult.NewTest;
                    if (!_config.KeepOutputs && isCleanPass)
                    {
                        TestRunner.TryDeleteFile(candidatePath);
                    }
                    else if (File.Exists(candidatePath))
                    {
                        artifacts.CandidatePdf = TestRunner.MakeRelativePath(_config.OutputDir, candidatePath);
                    }

                    outcomes.Add(outcome);
                    onCompletedOutcome?.Invoke(outcome);
                }
            }
        }
        finally
        {
            if (!_config.KeepOutputs)
            {
                TestRunner.TryDeleteFile(mergedPath);
            }
        }

        return outcomes;
    }

    private FileTestOutcome BuildOutcome(
        string filePath,
        ErrInfo info,
        long durationMs,
        ArtifactLinks artifacts,
        long changedPixels,
        long totalPixels,
        double diffRatio)
    {
        _baseline.TryGetValue(info.PdfName, out var baseline);
        var (runResult, message, prevStatus) = TransitionClassifier.Classify(baseline, info);
        return new FileTestOutcome
        {
            Suite = _config.Suite,
            PdfName = info.PdfName,
            InputPath = filePath,
            RunResult = runResult,
            PreviousStatus = prevStatus,
            Info = info,
            Message = message,
            DurationMs = durationMs,
            ChangedPixels = changedPixels,
            TotalPixels = totalPixels,
            DiffRatio = diffRatio,
            Artifacts = artifacts
        };
    }
}

using System.Diagnostics;
using PdfLexer;
using PdfLexer.Content;

namespace pdflexer.PdfiumRegressionTester.Tests;

internal interface ITest
{
    (List<string>, int) RunTest(string inputPath, string outputPath);
}

internal class TestRunner
{
    private readonly Dictionary<string, ErrInfo> _existing;
    private readonly SuiteRunConfig _config;

    public TestRunner(Dictionary<string, ErrInfo> errorInfo, SuiteRunConfig? config = null)
    {
        _existing = errorInfo;
        _config = config ?? new SuiteRunConfig
        {
            Suite = "unknown",
            DataDir = ".",
            OutputDir = "."
        };
    }

    public FileTestOutcome RunTest(ITest test, string filePath, string output)
    {
        var sw = Stopwatch.StartNew();
        var nm = Path.GetFileName(filePath);
        var artifacts = new ArtifactLinks();
        var outputPdf = Path.Combine(output, nm);

        ErrInfo result;
        long totalChangedPixels = 0;
        long totalPixels = 0;
        double maxDiffRatio = 0d;

        try
        {
            result = GetTestResults(test, filePath, output, outputPdf, artifacts, ref totalChangedPixels, ref totalPixels, ref maxDiffRatio);
        }
        catch (Exception ex)
        {
            result = new ErrInfo
            {
                PdfName = nm,
                Status = TestStatus.PdfLexerError,
                Failure = true,
                FailureMsg = ex.Message,
                ErrCount = 1,
                Errs = new List<string> { ex.Message },
                FailedPages = new List<int>()
            };
        }

        _existing.TryGetValue(nm, out var baseline);
        var (runResult, message, prevStatus) = TransitionClassifier.Classify(baseline, result);

        var isCleanPass = result.Status == TestStatus.Match
            && runResult is RunResult.Match or RunResult.NewTest;
        if (!_config.KeepOutputs && isCleanPass)
        {
            TryDeleteFile(outputPdf);
        }
        else if (File.Exists(outputPdf))
        {
            artifacts.CandidatePdf = MakeRelativePath(output, outputPdf);
        }

        sw.Stop();
        return new FileTestOutcome
        {
            Suite = _config.Suite,
            PdfName = nm,
            InputPath = filePath,
            RunResult = runResult,
            PreviousStatus = prevStatus,
            Info = result,
            Message = message,
            DurationMs = sw.ElapsedMilliseconds,
            ChangedPixels = totalChangedPixels,
            TotalPixels = totalPixels,
            DiffRatio = maxDiffRatio,
            Artifacts = artifacts
        };
    }

    private ErrInfo GetTestResults(
        ITest test,
        string filePath,
        string output,
        string outputPdf,
        ArtifactLinks artifacts,
        ref long totalChangedPixels,
        ref long totalPixels,
        ref double maxDiffRatio)
    {
        var nm = Path.GetFileName(filePath);
        var thisRun = new ErrInfo
        {
            PdfName = nm,
            FailedPages = new List<int>(),
            Errs = new List<string>()
        };

        try
        {
            var (errs, errcnt) = test.RunTest(filePath, outputPdf);
            thisRun.Errs = errs ?? new List<string>();
            thisRun.ErrCount = errcnt;
        }
        catch (PdfLexerPasswordException)
        {
            thisRun.Status = TestStatus.PdfLexerSkip;
            thisRun.FailureMsg = "PdfLexerPasswordException";
            return thisRun;
        }
        catch (NotSupportedException ex)
        {
            if (ex.Message.Contains("encryption", StringComparison.OrdinalIgnoreCase))
            {
                thisRun.Status = TestStatus.PdfLexerSkip;
                thisRun.FailureMsg = "NotSupportedException - encryption";
            }
            else
            {
                thisRun.Status = TestStatus.PdfLexerError;
                thisRun.Failure = true;
                thisRun.FailureMsg = ex.Message;
            }
            return thisRun;
        }
        catch (Exception ex)
        {
            thisRun.Status = TestStatus.PdfLexerError;
            thisRun.Failure = true;
            thisRun.FailureMsg = ex.Message;
            return thisRun;
        }

        var bn = Path.GetFileNameWithoutExtension(filePath);
        var comparer = new Compare(
            Path.Combine(output, bn),
            _config.Ppp,
            new CompareArtifactOptions { SaveVisualDiffArtifacts = true });
        var pgs = comparer.CompareAllPages(filePath, outputPdf, _config.CompareMode);

        var changedPages = new List<int>();
        var pagesToDump = new List<int>();
        var hasBaselinePdfiumError = false;
        var hasCandidateFailure = false;
        string? firstPdfiumError = null;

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
                hasBaselinePdfiumError = true;
                firstPdfiumError ??= pg.Error ?? $"PDFium baseline error on page {i}.";
                continue;
            }

            hasCandidateFailure = true;
            changedPages.Add(i);

            if (!string.IsNullOrEmpty(pg.DiffImage))
            {
                artifacts.DiffImages.Add(MakeRelativePath(output, pg.DiffImage));
            }
            if (!string.IsNullOrEmpty(pg.BaselineImage))
            {
                artifacts.BaselineImages.Add(MakeRelativePath(output, pg.BaselineImage));
            }
            if (!string.IsNullOrEmpty(pg.CandidateImage))
            {
                artifacts.CandidateImages.Add(MakeRelativePath(output, pg.CandidateImage));
            }
            if (!string.IsNullOrEmpty(pg.OverlayImage))
            {
                artifacts.OverlayImages.Add(MakeRelativePath(output, pg.OverlayImage));
            }

            if (pg.Type is ChangeType.ChangesFound or ChangeType.MissingCandidate or ChangeType.MissingBaseline)
            {
                pagesToDump.Add(i);
            }
            else if (!string.IsNullOrEmpty(pg.Error))
            {
                thisRun.Errs.Add(pg.Error);
                thisRun.FailureMsg ??= pg.Error;
            }
        }

        if (pagesToDump.Count > 0)
        {
            DumpChangedPagesLazily(filePath, outputPdf, output, bn, pagesToDump, artifacts, thisRun);
        }

        if (hasCandidateFailure)
        {
            thisRun.Status = TestStatus.Differences;
        }
        else if (hasBaselinePdfiumError)
        {
            thisRun.Status = TestStatus.PdfiumError;
            thisRun.FailureMsg ??= firstPdfiumError;
        }
        else
        {
            thisRun.Status = TestStatus.Match;
        }

        thisRun.FailedPages = changedPages;
        return thisRun;
    }

    internal static void DumpChangedPagesLazily(
        string baselinePdfPath,
        string candidatePdfPath,
        string outputDir,
        string baseName,
        IReadOnlyList<int> pageIndices,
        ArtifactLinks artifacts,
        ErrInfo errInfo)
    {
        PdfDocument? fb = null;
        PdfDocument? fc = null;
        try
        {
            try
            {
                fb = PdfDocument.Open(File.ReadAllBytes(baselinePdfPath));
            }
            catch (Exception ex)
            {
                errInfo.Errs?.Add($"Baseline dump open failed: {ex.Message}");
            }

            try
            {
                if (File.Exists(candidatePdfPath))
                {
                    fc = PdfDocument.Open(File.ReadAllBytes(candidatePdfPath));
                }
            }
            catch (Exception ex)
            {
                errInfo.Errs?.Add($"Candidate dump open failed: {ex.Message}");
            }

            foreach (var pageIndex in pageIndices)
            {
                if (fc != null)
                {
                    var candPath = Path.Combine(outputDir, $"{baseName}_c{pageIndex}.txt");
                    using (var fco = File.Create(candPath))
                    {
                        DumpPageContent(fc, pageIndex, fco);
                    }
                    artifacts.CandidateContentDumps.Add(MakeRelativePath(outputDir, candPath));
                }

                if (fb != null)
                {
                    var basePath = Path.Combine(outputDir, $"{baseName}_b{pageIndex}.txt");
                    using (var fbo = File.Create(basePath))
                    {
                        DumpPageContent(fb, pageIndex, fbo);
                    }
                    artifacts.BaselineContentDumps.Add(MakeRelativePath(outputDir, basePath));

                    var rawPath = Path.Combine(outputDir, $"{baseName}_b{pageIndex}_raw.txt");
                    using (var fbr = File.Create(rawPath))
                    {
                        DumpRawPageContent(fb, pageIndex, fbr);
                    }
                    artifacts.RawContentDumps.Add(MakeRelativePath(outputDir, rawPath));
                }
            }
        }
        finally
        {
            fb?.Dispose();
            fc?.Dispose();
        }
    }

    internal static string MakeRelativePath(string rootDir, string filePath)
    {
        try
        {
            return Path.GetRelativePath(rootDir, filePath).Replace('\\', '/');
        }
        catch
        {
            return filePath;
        }
    }

    internal static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void DumpPageContent(PdfDocument doc, int pg, Stream output)
    {
        if (doc.Pages.Count <= pg) { return; }
        var scanner = new PageContentScanner(doc.Context, doc.Pages[pg]);
        while (scanner.Advance())
        {
            var data = scanner.GetCurrentData();
            output.Write(data);
            output.WriteByte((byte)'\n');
        }
    }

    private static void DumpRawPageContent(PdfDocument doc, int pg, Stream output)
    {
        if (doc.Pages == null || doc.Pages.Count <= pg) { return; }
        var page = doc.Pages[pg];
        var contents = page.NativeObject.Get(PdfName.Contents)?.Resolve();
        switch (contents)
        {
            case PdfArray arr:
                foreach (var item in arr)
                {
                    var str = item.GetAsOrNull<PdfStream>();
                    if (str != null)
                    {
                        using var wo = str.Contents.GetDecodedStream();
                        wo.CopyTo(output);
                        output.WriteByte((byte)'\n');
                    }
                }
                break;
            case PdfStream stream:
                {
                    using var wo = stream.Contents.GetDecodedStream();
                    wo.CopyTo(output);
                    output.WriteByte((byte)'\n');
                }
                break;
        }
    }
}

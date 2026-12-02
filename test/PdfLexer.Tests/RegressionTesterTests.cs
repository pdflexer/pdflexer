using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using pdflexer.PdfiumRegressionTester;
using PdfLexer.DOM;
using PdfLexer.Writing;
using Xunit;

namespace PdfLexer.Tests;

public class RegressionTesterTests
{
    [Fact]
    public void TransitionClassifier_Handles_All_Critical_Transitions()
    {
        // Regression regressions vs non-improvement status changes
        var diffToPdfium = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.PdfiumError });
        Assert.Equal(RunResult.StatusChanged, diffToPdfium.Result);
        Assert.NotEqual(RunResult.Improvement, diffToPdfium.Result);

        var lexerErrToSkip = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.PdfLexerError },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.PdfLexerSkip });
        Assert.Equal(RunResult.StatusChanged, lexerErrToSkip.Result);
        Assert.NotEqual(RunResult.Improvement, lexerErrToSkip.Result);

        var matchToDiff = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } });
        Assert.Equal(RunResult.Regression, matchToDiff.Result);

        var diffToMatch = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match });
        Assert.Equal(RunResult.Improvement, diffToMatch.Result);

        var errToDiff = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.PdfLexerError },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } });
        Assert.Equal(RunResult.Improvement, errToDiff.Result);

        // Failed pages subset vs new failed page
        var subsetImproved = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0, 1 } },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 1 } });
        Assert.Equal(RunResult.Improvement, subsetImproved.Result);

        var newPageFailed = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 1 } });
        Assert.Equal(RunResult.Regression, newPageFailed.Result);

        // Error count changes
        var errIncreased = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, ErrCount = 1 },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, ErrCount = 3 });
        Assert.Equal(RunResult.MatchErrorIncrease, errIncreased.Result);

        // Legacy Failure / FailedPages normalization
        var legacyFailure = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, Failure = true },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match });
        Assert.Equal(RunResult.Improvement, legacyFailure.Result);

        // WorkerCrash / Timeout
        var crash = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.WorkerCrash, FailureMsg = "segfault" });
        Assert.Equal(RunResult.WorkerCrash, crash.Result);

        var timeout = TransitionClassifier.Classify(
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match },
            new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Timeout, FailureMsg = "timed out" });
        Assert.Equal(RunResult.Timeout, timeout.Result);
    }

    [Fact]
    public void ExitCodeEvaluator_Honors_Default_And_Strict_Modes()
    {
        FileTestOutcome Outcome(RunResult r, TestStatus s = TestStatus.Match) => new()
        {
            Suite = "rebuild",
            PdfName = "x.pdf",
            InputPath = "x.pdf",
            RunResult = r,
            Info = new ErrInfo { PdfName = "x.pdf", Status = s }
        };

        Assert.False(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.Match), Outcome(RunResult.Improvement) }, strict: false));
        Assert.False(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.MatchErrorIncrease), Outcome(RunResult.StatusChanged) }, strict: false));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.MatchErrorIncrease) }, strict: true));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.StatusChanged) }, strict: true));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.NewTest, TestStatus.Differences) }, strict: true));
        Assert.False(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.NewTest, TestStatus.Match) }, strict: true));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.Regression, TestStatus.Differences) }, strict: false));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.WorkerCrash, TestStatus.WorkerCrash) }, strict: false));
        Assert.True(ExitCodeEvaluator.ShouldFail(new[] { Outcome(RunResult.Timeout, TestStatus.Timeout) }, strict: false));
    }

    [Fact]
    public void TextExceptionStore_Loads_Real_Config_And_Rejects_Duplicates()
    {
        var repoRoot = PathUtil.GetPathFromSegmentOfCurrent("pdflexer");
        var jsonPath = Path.Combine(repoRoot, "util", "pdflexer.PdfiumRegressionTester", "baselines", "text-exceptions.json");
        var store = TextExceptionStore.Load(jsonPath);

        Assert.Equal(15, store.Skips.Count);
        Assert.Equal(17, store.Ignores.Count);
        Assert.DoesNotContain(store.Skips.Keys, k => k.EndsWith(".pdf.pdf", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(store.Ignores.Keys, k => k.EndsWith(".pdf.pdf", StringComparison.OrdinalIgnoreCase));

        Assert.True(store.Ignores.TryGetValue("__issue1317.pdf", out var issue1317));
        Assert.Contains(937, issue1317!.BaselineIgnores);
        Assert.Contains(173, issue1317.CandidateIgnores);
        Assert.Contains(1120, issue1317.CandidateIgnores);
        Assert.Contains(8208, issue1317.CandidateIgnores);

        // Duplicate skip entry rejected
        Assert.Throws<InvalidDataException>(() => TextExceptionStore.Parse("""
        {
          "schemaVersion": 1,
          "skips": [
            { "pdf": "a.pdf", "category": "malformed-pdf", "reason": "r1" },
            { "pdf": "A.pdf", "category": "malformed-pdf", "reason": "r2" }
          ],
          "ignores": []
        }
        """));

        // Duplicate ignore entry rejected
        Assert.Throws<InvalidDataException>(() => TextExceptionStore.Parse("""
        {
          "schemaVersion": 1,
          "skips": [],
          "ignores": [
            { "pdf": "b.pdf", "category": "accepted-difference", "reason": "r1", "baselineIgnores": [], "candidateIgnores": [1] },
            { "pdf": "b.pdf", "category": "accepted-difference", "reason": "r2", "baselineIgnores": [], "candidateIgnores": [2] }
          ]
        }
        """));

        // Duplicate JSON property key rejected
        Assert.Throws<InvalidDataException>(() => TextExceptionStore.Parse("""
        {
          "schemaVersion": 1,
          "skips": [],
          "skips": [],
          "ignores": []
        }
        """));

        // Invalid category and .pdf.pdf rejected
        Assert.Throws<InvalidDataException>(() => TextExceptionStore.Parse("""
        {
          "schemaVersion": 1,
          "skips": [
            { "pdf": "bad.pdf.pdf", "category": "malformed-pdf", "reason": "r1" }
          ],
          "ignores": []
        }
        """));

        Assert.Throws<InvalidDataException>(() => TextExceptionStore.Parse("""
        {
          "schemaVersion": 1,
          "skips": [
            { "pdf": "ok.pdf", "category": "unknown-cat", "reason": "r1" }
          ],
          "ignores": []
        }
        """));
    }

    [Fact]
    public void Scope_Disposes_In_Lifo_Order_And_Is_Idempotent()
    {
        var order = new List<int>();
        var scope = new Scope();
        scope.Add(() => order.Add(1));
        scope.Add(() => order.Add(2));
        scope.Add(() => order.Add(3));
        scope.Dispose();
        scope.Dispose();

        Assert.Equal(new[] { 3, 2, 1 }, order);
    }

    [Fact]
    public void Compare_Classifies_Errors_Matches_And_Diffs_Accurately()
    {
        using var ws = new TemporaryWorkspace();
        var missingBase = Path.Combine(ws.TempPath, "missing_base.pdf");
        var missingCand = Path.Combine(ws.TempPath, "missing_cand.pdf");
        var pdfA = CreateSingleTextPdf(ws.TempPath, "a.pdf", "Hello World");
        var pdfSame = CreateSingleTextPdf(ws.TempPath, "a_copy.pdf", "Hello World");
        var pdfDiff = CreateSingleTextPdf(ws.TempPath, "b.pdf", "Different Text 12345");

        var comparer = new Compare(Path.Combine(ws.TempPath, "out", "test"), 2, new CompareArtifactOptions { SaveVisualDiffArtifacts = true });

        // Missing baseline logs baseline path
        var errBase = comparer.CompareAllPages(missingBase, pdfA);
        Assert.Single(errBase);
        Assert.Equal(ChangeType.ErrorBaseline, errBase[0].Type);
        Assert.Contains("missing_base.pdf", errBase[0].Error);

        // Missing candidate returns ErrorCandidate (and logs candidate path)
        var errCand = comparer.CompareAllPages(pdfA, missingCand);
        Assert.Single(errCand);
        Assert.Equal(ChangeType.ErrorCandidate, errCand[0].Type);
        Assert.Contains("missing_cand.pdf", errCand[0].Error);

        // Identical PDFs return NoChanges, ChangedPixels == 0, and write zero PNG files
        var matchRes = comparer.CompareAllPages(pdfA, pdfSame);
        Assert.Single(matchRes);
        Assert.False(matchRes[0].HadChanges);
        Assert.Equal(ChangeType.NoChanges, matchRes[0].Type);
        Assert.Equal(0, matchRes[0].ChangedPixels);
        Assert.True(matchRes[0].TotalPixels > 0);
        Assert.Null(matchRes[0].DiffImage);
        Assert.False(Directory.Exists(Path.Combine(ws.TempPath, "out")));

        // Differing PDFs write mask + baseline/candidate/overlay PNGs
        var diffRes = comparer.CompareAllPages(pdfA, pdfDiff);
        Assert.Single(diffRes);
        Assert.True(diffRes[0].HadChanges);
        Assert.Equal(ChangeType.ChangesFound, diffRes[0].Type);
        Assert.True(diffRes[0].ChangedPixels > 0);
        Assert.True(diffRes[0].DiffRatio > 0);
        Assert.True(File.Exists(diffRes[0].DiffImage));
        Assert.True(File.Exists(diffRes[0].BaselineImage));
        Assert.True(File.Exists(diffRes[0].CandidateImage));
        Assert.True(File.Exists(diffRes[0].OverlayImage));

        // Visual tolerance also detects major text change
        var visualRes = comparer.CompareAllPagesVisual(pdfA, pdfDiff);
        Assert.Single(visualRes);
        Assert.True(visualRes[0].HadChanges);
        Assert.True(File.Exists(visualRes[0].DiffImage));
    }

    [Fact]
    public void SemanticTextTests_Separates_NotApplicable_From_Warnings_And_Writes_MultiField_Diff()
    {
        using var ws = new TemporaryWorkspace();
        var pdfA = CreateSingleTextPdf(ws.TempPath, "tiny_a.pdf", "Hi");
        var pdfB = CreateSingleTextPdf(ws.TempPath, "tiny_b.pdf", "Bye");

        var outA = Path.Combine(ws.TempPath, "outA");
        var outB = Path.Combine(ws.TempPath, "outB");

        var semantic = new SemanticTextTests();
        var resA = semantic.RunOne(pdfA, outA, writeOverlay: false);
        var resB = semantic.RunOne(pdfB, outB, writeOverlay: false);

        // Tiny PDF is not applicable -> ReviewWarnings must be empty and NotApplicableReason populated
        Assert.Empty(resA.ReviewWarnings);
        Assert.False(string.IsNullOrWhiteSpace(resA.NotApplicableReason));
        Assert.True(File.Exists(resA.ReviewPath));
        var reviewText = File.ReadAllText(resA.ReviewPath);
        Assert.Contains("not_applicable_reason:", reviewText);

        // Multi-line structured semantic diff should capture multiple differing fields
        var diffPath = Path.Combine(ws.TempPath, "semantic.diff.txt");
        SemanticDiffWriter.WriteDiff(resA.SnapshotPath, resB.SnapshotPath, diffPath, maxDifferences: 25);
        var diffText = File.ReadAllText(diffPath);
        Assert.Contains("changed_pages: 1", diffText);
        Assert.Contains("[1]", diffText);
        Assert.Contains("[2]", diffText);
        Assert.Contains("$.Pages[0].", diffText);
    }

    [Fact]
    public async Task WorkerCoordinator_Runs_MultiWorker_And_Isolates_Crashes_And_Timeouts()
    {
        using var ws = new TemporaryWorkspace();
        var pdf1 = CreateSingleTextPdf(ws.TempPath, "p1_ok.pdf", "First Page");
        var pdf2 = CreateSingleTextPdf(ws.TempPath, "p2_fault.pdf", "Second Page");
        var pdf3 = CreateSingleTextPdf(ws.TempPath, "p3_ok.pdf", "Third Page");
        var pdf4 = CreateSingleTextPdf(ws.TempPath, "p4_ok.pdf", "Fourth Page");
        var pdfs = new[] { pdf1, pdf2, pdf3, pdf4 };

        var outMulti = Path.Combine(ws.TempPath, "multi");
        var multiCfg = new SuiteRunConfig
        {
            Suite = "rebuild",
            DataDir = ws.TempPath,
            OutputDir = outMulti,
            Ppp = 2,
            TimeoutSec = 30,
            Workers = 2
        };
        var multiOutcomes = await WorkerCoordinator.RunSuiteWithWorkersAsync(multiCfg, pdfs, new Dictionary<string, ErrInfo>());
        Assert.Equal(4, multiOutcomes.Count);
        Assert.All(multiOutcomes, o =>
        {
            Assert.Equal(TestStatus.Match, o.Info.Status);
            Assert.Equal(RunResult.NewTest, o.RunResult);
        });

        // Crash isolation inside a multi-PDF chunk (chunkSizeOverride = 4)
        var outCrash = Path.Combine(ws.TempPath, "crash");
        var crashCfg = new SuiteRunConfig
        {
            Suite = "rebuild",
            DataDir = ws.TempPath,
            OutputDir = outCrash,
            Ppp = 2,
            TimeoutSec = 30,
            Workers = 1
        };
        try
        {
            Environment.SetEnvironmentVariable("PDFLEXER_TEST_CRASH_PDF", "p2_fault.pdf");
            var crashOutcomes = await WorkerCoordinator.RunSuiteWithWorkersAsync(crashCfg, pdfs, new Dictionary<string, ErrInfo>(), chunkSizeOverride: 4);
            Assert.Equal(4, crashOutcomes.Count);
            var crashed = Assert.Single(crashOutcomes, o => o.PdfName == "p2_fault.pdf");
            Assert.Equal(TestStatus.WorkerCrash, crashed.Info.Status);
            Assert.Equal(RunResult.WorkerCrash, crashed.RunResult);

            var survivors = crashOutcomes.Where(o => o.PdfName != "p2_fault.pdf").ToList();
            Assert.Equal(3, survivors.Count);
            Assert.All(survivors, o => Assert.Equal(TestStatus.Match, o.Info.Status));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PDFLEXER_TEST_CRASH_PDF", null);
        }

        // Timeout isolation inside a multi-PDF chunk (chunkSizeOverride = 4, timeout = 2s)
        var outTimeout = Path.Combine(ws.TempPath, "timeout");
        var timeoutCfg = new SuiteRunConfig
        {
            Suite = "rebuild",
            DataDir = ws.TempPath,
            OutputDir = outTimeout,
            Ppp = 2,
            TimeoutSec = 2,
            Workers = 1
        };
        try
        {
            Environment.SetEnvironmentVariable("PDFLEXER_TEST_HANG_PDF", "p2_fault.pdf");
            var timeoutOutcomes = await WorkerCoordinator.RunSuiteWithWorkersAsync(timeoutCfg, pdfs, new Dictionary<string, ErrInfo>(), chunkSizeOverride: 4);
            Assert.Equal(4, timeoutOutcomes.Count);
            var timedOut = Assert.Single(timeoutOutcomes, o => o.PdfName == "p2_fault.pdf");
            Assert.Equal(TestStatus.Timeout, timedOut.Info.Status);
            Assert.Equal(RunResult.Timeout, timedOut.RunResult);

            var survivors = timeoutOutcomes.Where(o => o.PdfName != "p2_fault.pdf").ToList();
            Assert.Equal(3, survivors.Count);
            Assert.All(survivors, o => Assert.Equal(TestStatus.Match, o.Info.Status));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PDFLEXER_TEST_HANG_PDF", null);
        }
    }

    [Fact]
    public void ReportGenerator_BaselineManager_And_RunComparer_Work_EndToEnd()
    {
        using var ws = new TemporaryWorkspace();
        var dataDir = Path.Combine(ws.TempPath, "data");
        Directory.CreateDirectory(dataDir);

        // Seed baseline with two sorted entries (b.pdf has Differences, a.pdf has Match)
        var baseJsonl = Path.Combine(dataDir, "rebuild.pdf-info.jsonl");
        File.WriteAllLines(baseJsonl, new[]
        {
            System.Text.Json.JsonSerializer.Serialize(new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, FailedPages = new List<int>() }),
            System.Text.Json.JsonSerializer.Serialize(new ErrInfo { PdfName = "b.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } })
        });

        // Create run1 (improvement on b.pdf, regression on <script>bad.pdf to test HTML escaping)
        var run1Dir = Path.Combine(ws.TempPath, "run1");
        var cfg1 = new SuiteRunConfig { Suite = "rebuild", DataDir = dataDir, OutputDir = run1Dir, Ppp = 2 };
        var outcomes1 = new List<FileTestOutcome>
        {
            new()
            {
                Suite = "rebuild",
                PdfName = "a.pdf",
                InputPath = "a.pdf",
                RunResult = RunResult.Match,
                PreviousStatus = TestStatus.Match,
                Info = new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, FailedPages = new List<int>() },
                DurationMs = 15
            },
            new()
            {
                Suite = "rebuild",
                PdfName = "b.pdf",
                InputPath = "b.pdf",
                RunResult = RunResult.Improvement,
                PreviousStatus = TestStatus.Differences,
                Info = new ErrInfo { PdfName = "b.pdf", Status = TestStatus.Match, FailedPages = new List<int>() },
                Message = "Status to Match from Differences",
                DurationMs = 25
            }
        };
        ReportGenerator.WriteSuiteReport(cfg1, outcomes1, new List<SkippedPdfRecord>(), 40, exitCode: 0);
        Assert.True(File.Exists(Path.Combine(run1Dir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(run1Dir, "summary.md")));
        Assert.True(File.Exists(Path.Combine(run1Dir, "report.html")));

        // Verify HTML encoding and artifact references in report.html
        var run2Dir = Path.Combine(ws.TempPath, "run2");
        var cfg2 = new SuiteRunConfig { Suite = "rebuild", DataDir = dataDir, OutputDir = run2Dir, Ppp = 2 };
        var outcomes2 = new List<FileTestOutcome>
        {
            new()
            {
                Suite = "rebuild",
                PdfName = "a.pdf",
                InputPath = "a.pdf",
                RunResult = RunResult.Regression,
                PreviousStatus = TestStatus.Match,
                Info = new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 }, FailureMsg = "bad <script>alert(1)</script>" },
                Message = "Status to Differences from Match",
                DurationMs = 30,
                ChangedPixels = 120,
                TotalPixels = 1000,
                DiffRatio = 0.12,
                Artifacts = new ArtifactLinks { DiffImages = new List<string> { "a_b0_c0.png" } }
            },
            outcomes1[1]
        };
        ReportGenerator.WriteSuiteReport(cfg2, outcomes2, new List<SkippedPdfRecord>(), 55, exitCode: 1);
        var html2 = File.ReadAllText(Path.Combine(run2Dir, "report.html"));
        Assert.DoesNotContain("<script>alert(1)</script>", html2);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html2);
        Assert.Contains("a_b0_c0.png", html2);

        // BaselineManager refuses to absorb regressions without --allow-regressions
        var refuseCode = BaselineManager.UpdateBaseline("rebuild", run2Dir, dataDir, "test update", dryRun: false);
        Assert.Equal(1, refuseCode);
        Assert.DoesNotContain("baseline-changelog.md", Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories));

        // --only-improvements updates b.pdf cleanly, writes deterministic sorted JSONL & changelog
        var impCode = BaselineManager.UpdateBaseline("rebuild", run2Dir, dataDir, "Fixed b.pdf", category: "bug-fixed", onlyImprovements: true, dryRun: false);
        Assert.Equal(0, impCode);
        var updatedBaseline = SuiteExecutor.LoadBaseline(dataDir, "rebuild");
        Assert.Equal(TestStatus.Match, updatedBaseline["a.pdf"].Status);
        Assert.Equal(TestStatus.Match, updatedBaseline["b.pdf"].Status);
        Assert.Equal("Fixed b.pdf", updatedBaseline["b.pdf"].Reason);
        var changelogPath = Path.Combine(dataDir, "baselines", "baseline-changelog.md");
        Assert.True(File.Exists(changelogPath));
        Assert.Contains("Fixed b.pdf", File.ReadAllText(changelogPath));

        // RunComparer compares run1 (baseline release) vs run2 (candidate release)
        var diffMd = Path.Combine(ws.TempPath, "release-diff.md");
        var cmpCode = RunComparer.CompareRuns(run1Dir, run2Dir, diffMd);
        Assert.Equal(1, cmpCode);
        var diffContent = File.ReadAllText(diffMd);
        Assert.Contains("Regressions (1)", diffContent);
        Assert.Contains("`[rebuild] a.pdf`", diffContent);
    }

    [Fact]
    public void RunHistoryManager_Records_History_Snapshots_And_Integrates_With_CompareRuns()
    {
        using var ws = new TemporaryWorkspace();
        var dataDir = Path.Combine(ws.TempPath, "data");
        var run1Root = Path.Combine(ws.TempPath, "run1");
        var run1Rebuild = Path.Combine(run1Root, "rebuild");
        var run1Model = Path.Combine(run1Root, "model-rebuild");

        Directory.CreateDirectory(dataDir);

        var rebuildOutcomes = new List<FileTestOutcome>
        {
            new()
            {
                Suite = "rebuild",
                PdfName = "a.pdf",
                InputPath = @"C:\local\corpus\a.pdf",
                RunResult = RunResult.Match,
                PreviousStatus = TestStatus.Match,
                Info = new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, FailedPages = new List<int>() },
                DurationMs = 10,
                Artifacts = new ArtifactLinks { CandidatePdf = @"C:\local\out\a.pdf" }
            },
            new()
            {
                Suite = "rebuild",
                PdfName = "b.pdf",
                InputPath = @"C:\local\corpus\b.pdf",
                RunResult = RunResult.Improvement,
                PreviousStatus = TestStatus.Differences,
                Info = new ErrInfo { PdfName = "b.pdf", Status = TestStatus.Match, FailedPages = new List<int>() },
                DurationMs = 20,
                Artifacts = new ArtifactLinks { DiffImages = new List<string> { "b_b0_c0.png" } }
            }
        };

        var modelOutcomes = new List<FileTestOutcome>
        {
            new()
            {
                Suite = "model-rebuild",
                PdfName = "a.pdf",
                InputPath = @"C:\local\corpus\a.pdf",
                RunResult = RunResult.Match,
                PreviousStatus = TestStatus.Match,
                Info = new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Match, FailedPages = new List<int>() },
                DurationMs = 15
            }
        };
        var modelSkipped = new List<SkippedPdfRecord>
        {
            new() { PdfName = "big.pdf", InputPath = @"C:\local\corpus\big.pdf", PageCount = 42, Reason = "pages=42 > max-pages=10" }
        };

        var rebuildSummary = ReportGenerator.WriteSuiteReport(
            new SuiteRunConfig { Suite = "rebuild", DataDir = dataDir, OutputDir = run1Rebuild, Ppp = 2 },
            rebuildOutcomes,
            new List<SkippedPdfRecord>(),
            30,
            exitCode: 0);
        var modelSummary = ReportGenerator.WriteSuiteReport(
            new SuiteRunConfig { Suite = "model-rebuild", DataDir = dataDir, OutputDir = run1Model, Ppp = 2, MaxPages = 10 },
            modelOutcomes,
            modelSkipped,
            15,
            exitCode: 0);

        ReportGenerator.WriteMultiSuiteRollup(
            run1Root,
            ReportGenerator.CreateMetadata(dataDir, ppp: 2, CompareMode.Exact, strict: false, workers: 2, timeoutSec: 60, maxPages: 10, keepOutputs: false, durationMs: 45),
            new[]
            {
                ("rebuild", run1Rebuild, rebuildSummary),
                ("model-rebuild", run1Model, modelSummary)
            },
            exitCode: 0);

        // Invalid label rejected
        Assert.Equal(2, RunHistoryManager.RecordRun(run1Root, dataDir, "latest"));
        Assert.Equal(2, RunHistoryManager.RecordRun(run1Root, dataDir, "../bad"));

        // Dry-run writes nothing
        Assert.Equal(0, RunHistoryManager.RecordRun(run1Root, dataDir, "v0.1.0", notes: "Dry run check", dryRun: true));
        Assert.False(File.Exists(Path.Combine(dataDir, "baselines", RunHistoryManager.HistoryFileName)));

        // Record v0.1.0 cleanly
        Assert.Equal(0, RunHistoryManager.RecordRun(run1Root, dataDir, "v0.1.0", notes: "Initial baseline | note", commitOverride: "abc1234"));

        var historyPath = Path.Combine(dataDir, "baselines", RunHistoryManager.HistoryFileName);
        var historyMdPath = Path.Combine(dataDir, "baselines", RunHistoryManager.HistoryMarkdownName);
        var snapshotPath = Path.Combine(dataDir, "baselines", RunHistoryManager.SnapshotsFolderName, "v0.1.0.summary.json.gz");

        Assert.True(File.Exists(historyPath));
        Assert.True(File.Exists(historyMdPath));
        Assert.True(File.Exists(snapshotPath));

        var history = RunHistoryManager.LoadHistory(dataDir);
        Assert.Single(history);
        Assert.Equal("v0.1.0", history[0].Label);
        Assert.Equal("abc1234", history[0].GitCommit);
        Assert.Equal(3, history[0].TotalFiles);
        Assert.Equal(2, history[0].UniquePdfs);
        Assert.Equal(1, history[0].SkippedByFilterCount);

        // Verify snapshot strips local paths and artifacts while preserving outcomes & skipped records
        var loadedSnapshot = RunComparer.LoadSummary("v0.1.0", dataDir);
        Assert.Equal(3, loadedSnapshot.Outcomes.Count);
        Assert.All(loadedSnapshot.Outcomes, o =>
        {
            Assert.Equal(string.Empty, o.InputPath);
            Assert.Empty(o.Artifacts.DiffImages);
            Assert.Null(o.Artifacts.CandidatePdf);
        });
        Assert.Single(loadedSnapshot.SkippedByFilter);
        Assert.Equal(string.Empty, loadedSnapshot.SkippedByFilter[0].InputPath);

        // Duplicate label refused unless --overwrite
        Assert.Equal(1, RunHistoryManager.RecordRun(run1Root, dataDir, "v0.1.0", overwrite: false));
        Assert.Equal(0, RunHistoryManager.RecordRun(run1Root, dataDir, "v0.1.0", notes: "Updated note", commitOverride: "def5678", overwrite: true));
        history = RunHistoryManager.LoadHistory(dataDir);
        Assert.Single(history);
        Assert.Equal("def5678", history[0].GitCommit);
        Assert.Equal("Updated note", history[0].Notes);

        // Record a second run with a regression and verify compare-runs against 'latest' (now v0.2.0) and 'v0.1.0'
        var run2Root = Path.Combine(ws.TempPath, "run2");
        var run2Rebuild = Path.Combine(run2Root, "rebuild");
        var run2Outcomes = new List<FileTestOutcome>
        {
            new()
            {
                Suite = "rebuild",
                PdfName = "a.pdf",
                InputPath = @"C:\local\corpus\a.pdf",
                RunResult = RunResult.Regression,
                PreviousStatus = TestStatus.Match,
                Info = new ErrInfo { PdfName = "a.pdf", Status = TestStatus.Differences, FailedPages = new List<int> { 0 } },
                DurationMs = 12
            },
            rebuildOutcomes[1]
        };
        var run2RebuildSummary = ReportGenerator.WriteSuiteReport(
            new SuiteRunConfig { Suite = "rebuild", DataDir = dataDir, OutputDir = run2Rebuild, Ppp = 2 },
            run2Outcomes,
            new List<SkippedPdfRecord>(),
            25,
            exitCode: 1);
        ReportGenerator.WriteMultiSuiteRollup(
            run2Root,
            ReportGenerator.CreateMetadata(dataDir, ppp: 2, CompareMode.Exact, strict: false, workers: 2, timeoutSec: 60, maxPages: 10, keepOutputs: false, durationMs: 25),
            new[] { ("rebuild", run2Rebuild, run2RebuildSummary) },
            exitCode: 1);

        var diffLatestMd = Path.Combine(ws.TempPath, "diff-vs-latest.md");
        Assert.Equal(1, RunComparer.CompareRuns("latest", run2Root, diffLatestMd, dataDir: dataDir));
        Assert.Contains("`[rebuild] a.pdf`", File.ReadAllText(diffLatestMd));

        var diffLabelMd = Path.Combine(ws.TempPath, "diff-vs-label.md");
        Assert.Equal(1, RunComparer.CompareRuns("v0.1.0", run2Root, diffLabelMd, dataDir: dataDir));
        Assert.Contains("Regressions (1)", File.ReadAllText(diffLabelMd));

        Assert.Equal(0, RunHistoryManager.RecordRun(run2Root, dataDir, "v0.2.0", notes: "Candidate rc2", commitOverride: "ghi9012"));
        history = RunHistoryManager.LoadHistory(dataDir);
        Assert.Equal(2, history.Count);

        var md = File.ReadAllText(historyMdPath);
        Assert.Contains("v0.1.0", md);
        Assert.Contains("v0.2.0", md);
        Assert.Contains("### `rebuild`", md);
        Assert.Contains("### `model-rebuild`", md);
        Assert.Contains("1 (1)", md); // model-rebuild evaluated (skipped)
    }

    private static string CreateSingleTextPdf(string dir, string name, string text)
    {
        var path = Path.Combine(dir, name);
        using var doc = PdfDocument.Create();
        var pg = doc.AddPage();
        using (var writer = pg.GetWriter())
        {
            writer.Font(Base14.Helvetica, 14)
                  .TextMove(72, 700)
                  .Text(text);
        }
        using var fs = File.Create(path);
        doc.SaveTo(fs);
        return path;
    }
}

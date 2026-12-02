using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using PDFiumCore;
using PdfLexer;
using PdfLexer.Content;
using PdfLexer.DOM;
using PdfLexer.Fonts;
using pdflexer.PdfiumRegressionTester.Tests;

namespace pdflexer.PdfiumRegressionTester;

internal class CharInfo
{
    public float X { get; set; }
    public float Y { get; set; }
    public char C { get; set; }
    public uint Cp { get; set; }
    public float Llx { get; set; }
    public float Lly { get; set; }
    public float Urx { get; set; }
    public float Ury { get; set; }
    public string Font { get; set; } = string.Empty;
}

internal sealed class SpatialCharIndex<T>
{
    private const float CellSize = 5.0f;
    private readonly Dictionary<(int CellX, int CellY), List<T>> _cells = new();
    private readonly Func<T, float> _getX;
    private readonly Func<T, float> _getY;

    public SpatialCharIndex(Func<T, float> getX, Func<T, float> getY)
    {
        _getX = getX;
        _getY = getY;
    }

    public void Add(T item)
    {
        var x = _getX(item);
        var y = _getY(item);
        if (!float.IsFinite(x) || !float.IsFinite(y))
        {
            return;
        }

        var key = ToCell(x, y);
        if (!_cells.TryGetValue(key, out var list))
        {
            list = new List<T>(4);
            _cells[key] = list;
        }
        list.Add(item);
    }

    public double NearestDistance(float x, float y, Func<T, bool>? predicate = null)
    {
        var (dist, _) = Nearest(x, y, predicate);
        return dist;
    }

    public (double Dist, T? Item) Nearest(float x, float y, Func<T, bool>? predicate = null)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || _cells.Count == 0)
        {
            return (double.MaxValue, default);
        }

        var (cx, cy) = ToCell(x, y);
        double bestDistSq = double.MaxValue;
        T? bestItem = default;

        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (!_cells.TryGetValue((cx + dx, cy + dy), out var bucket))
                {
                    continue;
                }

                for (var i = 0; i < bucket.Count; i++)
                {
                    var item = bucket[i];
                    if (predicate != null && !predicate(item))
                    {
                        continue;
                    }

                    var ix = _getX(item);
                    var iy = _getY(item);
                    var ddx = (double)x - ix;
                    var ddy = (double)y - iy;
                    var distSq = ddx * ddx + ddy * ddy;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestItem = item;
                    }
                }
            }
        }

        if (bestDistSq == double.MaxValue)
        {
            return (double.MaxValue, default);
        }

        return (Math.Sqrt(bestDistSq), bestItem);
    }

    private static (int CellX, int CellY) ToCell(float x, float y)
    {
        return ((int)MathF.Floor(x / CellSize), (int)MathF.Floor(y / CellSize));
    }
}

internal class TextTests
{
    private readonly ILogger _logger;
    private readonly TextExceptionStore _exceptions;

    public TextTests(ILogger logger, TextExceptionStore? exceptions = null, string? dataDir = null)
    {
        _logger = logger;
        PdfRuntimeInitializer.EnsurePdfiumInitialized();
        if (exceptions != null)
        {
            _exceptions = exceptions;
        }
        else
        {
            var resolved = TextExceptionStore.ResolvePath(dataDir);
            _exceptions = resolved != null
                ? TextExceptionStore.Load(resolved)
                : TextExceptionStore.Parse("{\"schemaVersion\":1,\"skips\":[],\"ignores\":[]}");
        }
    }

    public bool RunOne(string pdf, string output, bool alwaysDumpOverlays = false)
    {
        var outcome = RunOneDetailed(pdf, output, null, alwaysDumpOverlays);
        return outcome.Info.Status is TestStatus.Match or TestStatus.PdfLexerSkip or TestStatus.PdfiumError;
    }

    internal FileTestOutcome RunOneDetailed(
        string pdf,
        string output,
        Dictionary<string, ErrInfo>? baselineMap = null,
        bool alwaysDumpOverlays = false)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(output);

        var name = Path.GetFileName(pdf);
        var baseName = Path.GetFileNameWithoutExtension(name);
        var artifacts = new ArtifactLinks();
        var info = new ErrInfo
        {
            PdfName = name,
            Errs = new List<string>(),
            FailedPages = new List<int>()
        };

        if (_exceptions.Skips.TryGetValue(name, out var skipEntry))
        {
            info.Status = TestStatus.PdfLexerSkip;
            info.FailureMsg = $"{skipEntry.Category}: {skipEntry.Reason}";
            info.Category = skipEntry.Category;
            info.Reason = skipEntry.Reason;
            return FinalizeOutcome(pdf, info, baselineMap, sw, artifacts);
        }

        _exceptions.Ignores.TryGetValue(name, out var ignores);
        ignores ??= new IgnoreSetup();

        try
        {
            using var ctx = new ParsingContext(new ParsingOptions { MaxErrorRetention = 10, ThrowOnErrors = false });
            using var doc = PdfDocument.Open(File.ReadAllBytes(pdf));
            info.Errs = ctx.ParsingErrors.ToList();
            info.ErrCount = ctx.ErrorCount;

            using var docScope = new Scope();
            var pdoc = fpdfview.FPDF_LoadDocument(pdf, null);
            if (pdoc == null)
            {
                var err = fpdfview.FPDF_GetLastError();
                _logger.LogWarning("[{PdfName}] PDFium failure: {Error}", name, err);
                info.Status = TestStatus.PdfiumError;
                info.FailureMsg = $"PDFium failed to open document: {err}";
                return FinalizeOutcome(pdf, info, baselineMap, sw, artifacts);
            }
            docScope.Add(() => fpdfview.FPDF_CloseDocument(pdoc));

            var pdfiumPageCount = fpdfview.FPDF_GetPageCount(pdoc);
            var baseValues = new HashSet<uint>();
            var candValues = new HashSet<uint>();
            var pageOverlayRecords = new List<PageOverlayData>();

            var success = true;
            var pi = 1;
            var font = Standard14Font.GetTimesRoman();

            foreach (var page in doc.Pages)
            {
                var pageIndex = pi - 1;
                if (pageIndex >= pdfiumPageCount)
                {
                    info.Status = TestStatus.Differences;
                    info.FailedPages.Add(pageIndex);
                    info.Errs.Add($"Page {pi} missing in PDFium (count {pdfiumPageCount}).");
                    success = false;
                    pi++;
                    continue;
                }

                var reader = new TextScanner(doc.Context, page);
                var candIndex = new SpatialCharIndex<(float x, float y, char c)>(v => v.x, v => v.y);
                var candCharIndex = new SpatialCharIndex<CharInfo>(v => v.X, v => v.Y);
                var unmatched = new List<(float x, float y, char c)>();
                var chars = new Dictionary<string, CharInfo>();

                while (reader.Advance())
                {
                    var glyphChars = reader.Glyph.MultiChar ?? $"{reader.Glyph.Char}";
                    var rect = reader.GetCurrentBoundingBox();
                    var (dx, dy) = reader.GetCurrentTextPos();
                    var fx = (float)dx;
                    var fy = (float)dy;
                    var fontName = reader.GraphicsState.FontResourceName?.Value ?? "uk";
                    var cp = reader.Glyph.CodePoint ?? 0;

                    foreach (var c in glyphChars)
                    {
                        if (c == '\n' || c == '\r' || c == ' ' || c == '-' || c == '\u00A0' || c == '\u0010')
                        {
                            continue;
                        }

                        if (c == 'ﬁ' || c == (char)64257)
                        {
                            AddCandidateChar(fx, fy, 'f', fontName, cp, rect, candIndex, candCharIndex, chars);
                            AddCandidateChar(fx, fy, 'i', fontName, cp, rect, candIndex, candCharIndex, chars);
                        }
                        else if (c == '\uFB02')
                        {
                            AddCandidateChar(fx, fy, 'f', fontName, cp, rect, candIndex, candCharIndex, chars);
                            AddCandidateChar(fx, fy, 'l', fontName, cp, rect, candIndex, candCharIndex, chars);
                        }
                        else
                        {
                            AddCandidateChar(fx, fy, c, fontName, cp, rect, candIndex, candCharIndex, chars);
                        }
                    }
                }

                using var pageScope = new Scope();
                var ppg = fpdfview.FPDF_LoadPage(pdoc, pageIndex);
                if (ppg == null)
                {
                    info.Status = TestStatus.PdfiumError;
                    info.FailureMsg = $"PDFium failed to load page {pi}: {fpdfview.FPDF_GetLastError()}";
                    return FinalizeOutcome(pdf, info, baselineMap, sw, artifacts);
                }
                pageScope.Add(() => fpdfview.FPDF_ClosePage(ppg));

                var txt = fpdf_text.FPDFTextLoadPage(ppg);
                if (txt == null)
                {
                    info.Status = TestStatus.PdfiumError;
                    info.FailureMsg = $"PDFium failed to load text page {pi}: {fpdfview.FPDF_GetLastError()}";
                    return FinalizeOutcome(pdf, info, baselineMap, sw, artifacts);
                }
                pageScope.Add(() => fpdf_text.FPDFTextClosePage(txt));

                var baseIndex = new SpatialCharIndex<(float x, float y, char c)>(v => v.x, v => v.y);
                var unmatched2 = new List<(float x, float y, char c)>();
                var chars2 = new Dictionary<string, (float x, float y, char c)>();
                var pageAnnotations = new PageOverlayData(page);

                var cnt = fpdf_text.FPDFTextCountChars(txt);
                for (var i = 0; i < cnt; i++)
                {
                    double llx = 0, lly = 0, urx = 0, ury = 0;
                    fpdf_text.FPDFTextGetCharBox(txt, i, ref llx, ref urx, ref lly, ref ury);
                    var c = (char)fpdf_text.FPDFTextGetUnicode(txt, i);
                    if (c == '\n' || c == '\r' || c == ' ' || c == '-' || c == '\u0002')
                    {
                        continue;
                    }

                    double x = 0, y = 0;
                    fpdf_text.FPDFTextGetCharOrigin(txt, i, ref x, ref y);
                    var fx = (float)x;
                    var fy = (float)y;

                    var key = $"{x:0.0}{y:0.0}{c}";
                    if (!chars.TryGetValue(key, out _))
                    {
                        var dist = candIndex.NearestDistance(fx, fy, item => item.c == c);
                        if (dist > 0.01)
                        {
                            var ci = (int)c;
                            baseValues.Add((uint)ci);
                            if (!ignores.BaselineIgnores.Contains(ci))
                            {
                                unmatched2.Add((fx, fy, c));
                                var (dd, cc) = candCharIndex.Nearest(fx, fy);
                                var label = cc != null && dd < 5
                                    ? $"b:{(int)c} c:{(int)cc.C} cp: {cc.Cp} cf: {cc.Font}"
                                    : $"b:{(int)c}";
                                var fontSize = cc != null && dd < 5 ? 0.5 : 0.1;
                                pageAnnotations.BaselineMisses.Add((llx, lly, urx - llx, ury - lly, x, y, label, fontSize));
                            }
                        }
                    }

                    chars2[key] = (fx, fy, c);
                    baseIndex.Add((fx, fy, c));
                }

                foreach (var kvp in chars)
                {
                    if (!chars2.TryGetValue(kvp.Key, out _))
                    {
                        var val = kvp.Value;
                        var dist = baseIndex.NearestDistance(val.X, val.Y, item => item.c == val.C);
                        if (dist > 0.01)
                        {
                            var ci = (int)val.C;
                            candValues.Add(val.C);
                            if (!ignores.CandidateIgnores.Contains(ci))
                            {
                                unmatched.Add((val.X, val.Y, val.C));
                                var label = $"c:{(int)val.C} cp: {val.Cp} cf: {val.Font}";
                                pageAnnotations.CandidateMisses.Add((val.Llx, val.Lly, val.Urx - val.Llx, val.Ury - val.Lly, val.X, val.Y, label));
                            }
                        }
                    }
                }

                var result = FormatUnmatched(unmatched);
                var result2 = FormatUnmatched(unmatched2);
                if (result != result2)
                {
                    var foc = Path.Combine(output, $"{baseName}_cc_{pi}.txt");
                    var fob = Path.Combine(output, $"{baseName}_bc_{pi}.txt");
                    File.WriteAllText(foc, result);
                    File.WriteAllText(fob, result2);
                    artifacts.TextDiffFiles.Add(TestRunner.MakeRelativePath(output, foc));
                    artifacts.TextDiffFiles.Add(TestRunner.MakeRelativePath(output, fob));
                    info.FailedPages.Add(pageIndex);
                    success = false;
                }

                pageOverlayRecords.Add(pageAnnotations);
                pi++;
            }

            if (!success && (candValues.Count > 0 || baseValues.Count > 0))
            {
                var valout = Path.Combine(output, $"{baseName}_values.txt");
                File.WriteAllText(valout, "cand:\n" + string.Join(',', candValues) + "\nbase:\n" + string.Join(',', baseValues) + "\n");
                artifacts.TextValuesFile = TestRunner.MakeRelativePath(output, valout);
            }

            if (!success || alwaysDumpOverlays)
            {
                var pdfo = Path.Combine(output, $"{baseName}_rects.pdf");
                WriteRectsOverlayPdf(doc, pageOverlayRecords, font, pdfo);
                artifacts.TextRectsOverlayPdf = TestRunner.MakeRelativePath(output, pdfo);
            }

            info.Status = success ? TestStatus.Match : TestStatus.Differences;
        }
        catch (PdfLexerPasswordException)
        {
            info.Status = TestStatus.PdfLexerSkip;
            info.FailureMsg = "PdfLexerPasswordException";
        }
        catch (NotSupportedException ex) when (ex.Message.Contains("encryption", StringComparison.OrdinalIgnoreCase))
        {
            info.Status = TestStatus.PdfLexerSkip;
            info.FailureMsg = "NotSupportedException - encryption";
        }
        catch (Exception ex)
        {
            info.Status = TestStatus.PdfLexerError;
            info.Failure = true;
            info.FailureMsg = ex.Message;
            info.ErrCount++;
            info.Errs.Add(ex.Message);
        }

        return FinalizeOutcome(pdf, info, baselineMap, sw, artifacts);
    }

    private static void AddCandidateChar(
        float x,
        float y,
        char c,
        string fontName,
        uint cp,
        PdfRect<double> rect,
        SpatialCharIndex<(float x, float y, char c)> candIndex,
        SpatialCharIndex<CharInfo> candCharIndex,
        Dictionary<string, CharInfo> chars)
    {
        candIndex.Add((x, y, c));
        var ci = new CharInfo
        {
            C = c,
            Font = fontName,
            X = x,
            Y = y,
            Llx = (float)rect.LLx,
            Lly = (float)rect.LLy,
            Urx = (float)rect.URx,
            Ury = (float)rect.URy,
            Cp = cp
        };
        candCharIndex.Add(ci);
        chars[$"{x:0.0}{y:0.0}{c}"] = ci;
    }

    private static string FormatUnmatched(List<(float x, float y, char c)> items)
    {
        if (items.Count == 0)
        {
            return string.Empty;
        }

        var op = new StringBuilder();
        foreach (var grp in items.OrderBy(x => x.y).GroupBy(x => x.y))
        {
            foreach (var v in grp.OrderBy(x => x.x))
            {
                op.Append($"{v.x:0.0} {v.y:0.0} {(int)v.c} {v.c}\n");
            }
        }
        return op.ToString();
    }

    private static void WriteRectsOverlayPdf(
        PdfDocument sourceDoc,
        List<PageOverlayData> pageRecords,
        IWritableFont font,
        string outputPdf)
    {
        using var doc2 = PdfDocument.Create();
        foreach (var record in pageRecords)
        {
            var pg = doc2.AddPage();
            pg.MediaBox = record.SourcePage.MediaBox;

            var form = XObjForm.FromPage(record.SourcePage);
            using var writer = pg.GetWriter();
            writer.Form(form)
                  .SetStrokingRGB(0, 255, 0);

            var words = new SimpleWordScanner(sourceDoc.Context, record.SourcePage);
            while (words.Advance())
            {
                var bb = words.GetWordBoundingBox();
                writer
                    .LineWidth(0.5)
                    .Rect(bb.LLx, bb.LLy, bb.Width(), bb.Height())
                    .Stroke();
            }

            writer.SetStrokingRGB(255, 0, 0);
            foreach (var miss in record.BaselineMisses)
            {
                writer.LineWidth(0.01)
                      .Rect(miss.Llx, miss.Lly, miss.W, miss.H)
                      .Stroke();
                writer.Circle(miss.X, miss.Y, 0.05).Stroke();
                writer.Font(font, miss.FontSize)
                      .TextMove(miss.X + 1, miss.Y - 1)
                      .Text(miss.Label)
                      .EndText();
            }

            writer.SetStrokingRGB(0, 0, 0);
            foreach (var miss in record.CandidateMisses)
            {
                writer.LineWidth(0.05)
                      .Rect(miss.Llx, miss.Lly, miss.W, miss.H)
                      .Stroke();
                writer.Circle(miss.X, miss.Y, 0.1).Stroke();
                writer.Font(font, 0.5)
                      .TextMove(miss.X + 1, miss.Y - 2)
                      .Text(miss.Label)
                      .EndText();
            }
        }

        using var fs = File.Create(outputPdf);
        doc2.SaveTo(fs);
    }

    private static FileTestOutcome FinalizeOutcome(
        string pdf,
        ErrInfo info,
        Dictionary<string, ErrInfo>? baselineMap,
        Stopwatch sw,
        ArtifactLinks artifacts)
    {
        sw.Stop();
        ErrInfo? baseline = null;
        baselineMap?.TryGetValue(info.PdfName, out baseline);
        var (runResult, message, prevStatus) = TransitionClassifier.Classify(baseline, info);
        return new FileTestOutcome
        {
            Suite = "text",
            PdfName = info.PdfName,
            InputPath = pdf,
            RunResult = runResult,
            PreviousStatus = prevStatus,
            Info = info,
            Message = message,
            DurationMs = sw.ElapsedMilliseconds,
            Artifacts = artifacts
        };
    }

    private sealed class PageOverlayData
    {
        public PdfPage SourcePage { get; }
        public List<(double Llx, double Lly, double W, double H, double X, double Y, string Label, double FontSize)> BaselineMisses { get; } = new();
        public List<(double Llx, double Lly, double W, double H, double X, double Y, string Label)> CandidateMisses { get; } = new();

        public PageOverlayData(PdfPage sourcePage)
        {
            SourcePage = sourcePage;
        }
    }
}

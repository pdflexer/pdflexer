using PDFiumCore;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace pdflexer.PdfiumRegressionTester;

public sealed class CompareArtifactOptions
{
    public bool SaveVisualDiffArtifacts { get; init; }
}

public class Compare
{
    private const int Delta = 2;
    private const int MaxRenderDimension = 16384;
    private const long MaxRenderPixels = 64_000_000L;
    private const double AbsurdDimensionLimit = 1_000_000d;

    private static readonly VisualCompareOptions DefaultVisualOptions = new();
    private readonly int _ppp;
    private readonly string _prefix;
    private readonly CompareArtifactOptions _artifactOptions;

    public Compare(string outputPrefix, int ppp = 2)
        : this(outputPrefix, ppp, null)
    {
    }

    public Compare(string outputPrefix, int ppp, CompareArtifactOptions? artifactOptions)
    {
        if (ppp <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ppp), "Render scale (ppp) must be positive.");
        }

        _ppp = ppp;
        _prefix = outputPrefix;
        _artifactOptions = artifactOptions ?? new CompareArtifactOptions();
        PdfRuntimeInitializer.EnsurePdfiumInitialized();
    }

    public List<CompareResult> CompareAllPages(string baselinePath, string candidatePath)
    {
        return CompareAllPages(baselinePath, candidatePath, CompareMode.Exact);
    }

    public List<CompareResult> CompareAllPagesVisual(string baselinePath, string candidatePath, VisualCompareOptions? options = null)
    {
        return CompareAllPages(baselinePath, candidatePath, CompareMode.VisualTolerance, options);
    }

    public List<CompareResult> CompareAllPages(string baselinePath, string candidatePath, CompareMode mode, VisualCompareOptions? options = null)
    {
        using var d = new Scope();
        var results = new List<CompareResult>();
        var docB = fpdfview.FPDF_LoadDocument(baselinePath, null);
        if (docB == null)
        {
            results.Add(new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorBaseline,
                Error = $"unable to open baseline document ({baselinePath}): {fpdfview.FPDF_GetLastError()}"
            });
            return results;
        }

        d.Add(() => fpdfview.FPDF_CloseDocument(docB));
        var totalBase = fpdfview.FPDF_GetPageCount(docB);

        var docC = fpdfview.FPDF_LoadDocument(candidatePath, null);
        if (docC == null)
        {
            results.Add(new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorCandidate,
                Error = $"unable to open candidate document ({candidatePath}): {fpdfview.FPDF_GetLastError()}"
            });
            return results;
        }
        d.Add(() => fpdfview.FPDF_CloseDocument(docC));
        var totalCand = fpdfview.FPDF_GetPageCount(docC);
        var maxPages = Math.Max(totalBase, totalCand);
        for (var i = 0; i < maxPages; i++)
        {
            results.Add(ComparePage(docB, docC, i, i, mode, options));
        }
        return results;
    }

    public CompareResult ComparePage(FpdfDocumentT baseline, FpdfDocumentT candidate, int baselinePageNum, int candidatePageNum)
    {
        return ComparePage(baseline, candidate, baselinePageNum, candidatePageNum, CompareMode.Exact);
    }

    public CompareResult ComparePageVisual(FpdfDocumentT baseline, FpdfDocumentT candidate, int baselinePageNum, int candidatePageNum, VisualCompareOptions? options = null)
    {
        return ComparePage(baseline, candidate, baselinePageNum, candidatePageNum, CompareMode.VisualTolerance, options);
    }

    public CompareResult ComparePage(FpdfDocumentT baseline, FpdfDocumentT candidate, int baselinePageNum, int candidatePageNum, CompareMode mode, VisualCompareOptions? options = null)
    {
        var totalBase = fpdfview.FPDF_GetPageCount(baseline);
        var totalCand = fpdfview.FPDF_GetPageCount(candidate);
        if (baselinePageNum >= totalBase)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.MissingBaseline
            };
        }
        if (candidatePageNum >= totalCand)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.MissingCandidate
            };
        }

        using var d = new Scope();

        var pgb = fpdfview.FPDF_LoadPage(baseline, baselinePageNum);
        if (pgb == null)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorBaseline,
                Error = $"FPDF_LoadPage failed for baseline page {baselinePageNum}: {fpdfview.FPDF_GetLastError()}"
            };
        }
        d.Add(() => fpdfview.FPDF_ClosePage(pgb));

        var pgc = fpdfview.FPDF_LoadPage(candidate, candidatePageNum);
        if (pgc == null)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorCandidate,
                Error = $"FPDF_LoadPage failed for candidate page {candidatePageNum}: {fpdfview.FPDF_GetLastError()}"
            };
        }
        d.Add(() => fpdfview.FPDF_ClosePage(pgc));

        using var sizeBase = new FS_SIZEF_();
        using var sizeCand = new FS_SIZEF_();
        var result = fpdfview.FPDF_GetPageSizeByIndexF(baseline, baselinePageNum, sizeBase);
        if (result == 0)
        {
            return new CompareResult { HadChanges = true, Type = ChangeType.ErrorBaseline, Error = "FPDF_GetPageSizeByIndexF failed for baseline." };
        }
        result = fpdfview.FPDF_GetPageSizeByIndexF(candidate, candidatePageNum, sizeCand);
        if (result == 0)
        {
            return new CompareResult { HadChanges = true, Type = ChangeType.ErrorCandidate, Error = "FPDF_GetPageSizeByIndexF failed for candidate." };
        }

        if (!float.IsFinite(sizeBase.Width) || !float.IsFinite(sizeBase.Height) || sizeBase.Width <= 0 || sizeBase.Height <= 0)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorBaseline,
                Error = $"Invalid baseline page dimensions ({sizeBase.Width}x{sizeBase.Height}) on page {baselinePageNum}."
            };
        }
        if (!float.IsFinite(sizeCand.Width) || !float.IsFinite(sizeCand.Height) || sizeCand.Width <= 0 || sizeCand.Height <= 0)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorCandidate,
                Error = $"Invalid candidate page dimensions ({sizeCand.Width}x{sizeCand.Height}) on page {candidatePageNum}."
            };
        }

        double rawWBase = (double)sizeBase.Width * _ppp;
        double rawHBase = (double)sizeBase.Height * _ppp;
        double rawWCand = (double)sizeCand.Width * _ppp;
        double rawHCand = (double)sizeCand.Height * _ppp;

        if (rawWBase > AbsurdDimensionLimit || rawHBase > AbsurdDimensionLimit)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorBaseline,
                Error = $"Baseline page {baselinePageNum} render dimensions ({rawWBase:0}x{rawHBase:0}) exceed safety limit."
            };
        }
        if (rawWCand > AbsurdDimensionLimit || rawHCand > AbsurdDimensionLimit)
        {
            return new CompareResult
            {
                HadChanges = true,
                Type = ChangeType.ErrorCandidate,
                Error = $"Candidate page {candidatePageNum} render dimensions ({rawWCand:0}x{rawHCand:0}) exceed safety limit."
            };
        }

        // Compute a shared downscale factor if either page exceeds safe pixel/dimension bounds
        var scale = 1.0;
        var maxDim = Math.Max(Math.Max(rawWBase, rawHBase), Math.Max(rawWCand, rawHCand));
        if (maxDim > MaxRenderDimension)
        {
            scale = Math.Min(scale, MaxRenderDimension / maxDim);
        }

        var maxPixels = Math.Max(rawWBase * rawHBase, rawWCand * rawHCand);
        if (maxPixels * scale * scale > MaxRenderPixels)
        {
            scale = Math.Min(scale, Math.Sqrt(MaxRenderPixels / maxPixels));
        }

        var pwb = Math.Max(1, (int)Math.Floor(rawWBase * scale));
        var phb = Math.Max(1, (int)Math.Floor(rawHBase * scale));
        var pwc = Math.Max(1, (int)Math.Floor(rawWCand * scale));
        var phc = Math.Max(1, (int)Math.Floor(rawHCand * scale));

        var bmb = fpdfview.FPDFBitmapCreateEx(
            pwb,
            phb,
            (int)FPDFBitmapFormat.BGRA,
            IntPtr.Zero,
            0);
        if (bmb == null)
        {
            return new CompareResult { HadChanges = true, Type = ChangeType.ErrorBaseline, Error = "FPDFBitmapCreateEx failed for baseline" };
        }
        d.Add(() => fpdfview.FPDFBitmapDestroy(bmb));

        var bmc = fpdfview.FPDFBitmapCreateEx(
            pwc,
            phc,
            (int)FPDFBitmapFormat.BGRA,
            IntPtr.Zero,
            0);
        if (bmc == null)
        {
            return new CompareResult { HadChanges = true, Type = ChangeType.ErrorCandidate, Error = "FPDFBitmapCreateEx failed for candidate" };
        }
        d.Add(() => fpdfview.FPDFBitmapDestroy(bmc));

        fpdfview.FPDF_RenderPageBitmap(bmb, pgb, 0, 0,
            pwb,
            phb,
            0,
            (int)(RenderFlags.DisableImageAntialiasing | RenderFlags.RenderForPrinting));
        fpdfview.FPDF_RenderPageBitmap(bmc, pgc, 0, 0,
            pwc,
            phc,
            0,
            (int)(RenderFlags.DisableImageAntialiasing | RenderFlags.RenderForPrinting));

        var suffix = mode == CompareMode.Exact ? ".png" : "_visual.png";
        var path = $"{_prefix}_b{baselinePageNum}_c{candidatePageNum}{suffix}";
        return mode == CompareMode.Exact
            ? RunCompareExact(bmb, pwb, phb, bmc, pwc, phc, path)
            : RunCompareVisualTolerance(bmb, pwb, phb, bmc, pwc, phc, path, options ?? DefaultVisualOptions);
    }

    private unsafe CompareResult RunCompareExact(
        FpdfBitmapT bmp,
        int w1,
        int h1,
        FpdfBitmapT bmc,
        int w2,
        int h2,
        string output)
    {
        var ptrB = (byte*)fpdfview.FPDFBitmapGetBuffer(bmp).ToPointer();
        var ptrC = (byte*)fpdfview.FPDFBitmapGetBuffer(bmc).ToPointer();
        var strideB = fpdfview.FPDFBitmapGetStride(bmp);
        var strideC = fpdfview.FPDFBitmapGetStride(bmc);

        var w = Math.Max(w1, w2);
        var h = Math.Max(h1, h2);
        var totalPixels = (long)w * h;
        long changedPixels = 0;

        var sameDimensions = w1 == w2 && h1 == h2;
        var rowByteLength = w1 * 4;

        for (var y = 0; y < h; y++)
        {
            var inB = y < h1;
            var inC = y < h2;
            if (!inB || !inC)
            {
                changedPixels += w;
                continue;
            }

            var rowPtrB = ptrB + (long)y * strideB;
            var rowPtrC = ptrC + (long)y * strideC;

            if (sameDimensions)
            {
                var spanB = new ReadOnlySpan<byte>(rowPtrB, rowByteLength);
                var spanC = new ReadOnlySpan<byte>(rowPtrC, rowByteLength);
                if (spanB.SequenceEqual(spanC))
                {
                    continue;
                }
            }

            var sharedW = Math.Min(w1, w2);
            for (var x = 0; x < sharedW; x++)
            {
                var off = x * 4;
                if (PixelsDifferExact(rowPtrB + off, rowPtrC + off))
                {
                    changedPixels++;
                }
            }

            if (w > sharedW)
            {
                changedPixels += (w - sharedW);
            }
        }

        if (changedPixels == 0)
        {
            return new CompareResult
            {
                HadChanges = false,
                Type = ChangeType.NoChanges,
                ChangedPixels = 0,
                TotalPixels = totalPixels,
                DiffRatio = 0d
            };
        }

        EnsureParentDirectory(output);

        var samePix = new Bgra32(0, 0, 0, 255);
        var diffPix = new Bgra32(255, 255, 255, 255);
        using var maskImage = new Image<Bgra32>(w, h);

        string? baselineImagePath = null;
        string? candidateImagePath = null;
        string? overlayImagePath = null;
        Image<Bgra32>? overlayImage = null;

        if (_artifactOptions.SaveVisualDiffArtifacts)
        {
            var baseNoExt = Path.Combine(
                Path.GetDirectoryName(output) ?? string.Empty,
                Path.GetFileNameWithoutExtension(output));
            baselineImagePath = baseNoExt + "_baseline.png";
            candidateImagePath = baseNoExt + "_candidate.png";
            overlayImagePath = baseNoExt + "_overlay.png";

            using var imgB = CreateImageFromBitmap(ptrB, strideB, w1, h1);
            using var imgC = CreateImageFromBitmap(ptrC, strideC, w2, h2);
            imgB.SaveAsPng(baselineImagePath);
            imgC.SaveAsPng(candidateImagePath);
            overlayImage = new Image<Bgra32>(w, h);
        }

        try
        {
            var redHighlight = new Bgra32(255, 40, 40, 255);
            var whiteBg = new Bgra32(255, 255, 255, 255);

            for (var y = 0; y < h; y++)
            {
                var inB = y < h1;
                var inC = y < h2;
                var rowPtrB = inB ? ptrB + (long)y * strideB : null;
                var rowPtrC = inC ? ptrC + (long)y * strideC : null;

                for (var x = 0; x < w; x++)
                {
                    var both = inB && inC && x < w1 && x < w2;
                    bool differs;
                    if (!both)
                    {
                        differs = true;
                    }
                    else
                    {
                        var off = x * 4;
                        differs = PixelsDifferExact(rowPtrB + off, rowPtrC + off);
                    }

                    maskImage[x, y] = differs ? diffPix : samePix;

                    if (overlayImage != null)
                    {
                        Bgra32 basePixel;
                        if (inB && x < w1)
                        {
                            var off = x * 4;
                            basePixel = new Bgra32(rowPtrB[off + 2], rowPtrB[off + 1], rowPtrB[off], rowPtrB[off + 3]);
                        }
                        else
                        {
                            basePixel = whiteBg;
                        }

                        overlayImage[x, y] = differs
                            ? Blend(basePixel, redHighlight, 0.78f)
                            : basePixel;
                    }
                }
            }

            maskImage.SaveAsPng(output);
            overlayImage?.SaveAsPng(overlayImagePath!);
        }
        finally
        {
            overlayImage?.Dispose();
        }

        return new CompareResult
        {
            HadChanges = true,
            Type = ChangeType.ChangesFound,
            DiffImage = output,
            BaselineImage = baselineImagePath,
            CandidateImage = candidateImagePath,
            OverlayImage = overlayImagePath,
            ChangedPixels = changedPixels,
            TotalPixels = totalPixels,
            DiffRatio = totalPixels > 0 ? (double)changedPixels / totalPixels : 0d
        };
    }

    private static unsafe bool PixelsDifferExact(byte* a, byte* b)
    {
        var aA = a[3];
        var bA = b[3];
        if (aA == 0 && bA == 0)
        {
            return false;
        }

        return Math.Abs(a[2] - b[2]) >= Delta
            || Math.Abs(a[1] - b[1]) >= Delta
            || Math.Abs(a[0] - b[0]) >= Delta
            || Math.Abs(aA - bA) >= Delta;
    }

    private unsafe CompareResult RunCompareVisualTolerance(
        FpdfBitmapT bmp,
        int w1,
        int h1,
        FpdfBitmapT bmc,
        int w2,
        int h2,
        string output,
        VisualCompareOptions options)
    {
        var ptrB = (byte*)fpdfview.FPDFBitmapGetBuffer(bmp).ToPointer();
        var ptrC = (byte*)fpdfview.FPDFBitmapGetBuffer(bmc).ToPointer();
        var strideB = fpdfview.FPDFBitmapGetStride(bmp);
        var strideC = fpdfview.FPDFBitmapGetStride(bmc);

        using var imgB = CreateImageFromBitmap(ptrB, strideB, w1, h1);
        using var imgC = CreateImageFromBitmap(ptrC, strideC, w2, h2);

        var w = Math.Max(w1, w2);
        var h = Math.Max(h1, h2);
        var totalPixels = (long)w * h;
        var rawDiff = new bool[w, h];
        var significantDiff = new bool[w, h];

        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                if (!PixelsDiffer(imgB, w1, h1, imgC, w2, h2, x, y, options))
                {
                    continue;
                }

                if (HasLocalMatch(imgB, w1, h1, imgC, w2, h2, x, y, options))
                {
                    continue;
                }

                rawDiff[x, y] = true;
            }
        }

        var significantPixels = MarkSignificantComponents(rawDiff, significantDiff, w, h, options);
        if (significantPixels < options.MinPageDiffPixels)
        {
            return new CompareResult
            {
                HadChanges = false,
                Type = ChangeType.NoChanges,
                ChangedPixels = significantPixels,
                TotalPixels = totalPixels,
                DiffRatio = totalPixels > 0 ? (double)significantPixels / totalPixels : 0d
            };
        }

        EnsureParentDirectory(output);
        SaveVisualDiff(imgB, w1, h1, significantDiff, rawDiff, w, h, output);

        string? baselineImagePath = null;
        string? candidateImagePath = null;
        if (_artifactOptions.SaveVisualDiffArtifacts)
        {
            var baseNoExt = Path.Combine(
                Path.GetDirectoryName(output) ?? string.Empty,
                Path.GetFileNameWithoutExtension(output));
            baselineImagePath = baseNoExt + "_baseline.png";
            candidateImagePath = baseNoExt + "_candidate.png";
            imgB.SaveAsPng(baselineImagePath);
            imgC.SaveAsPng(candidateImagePath);
        }

        return new CompareResult
        {
            HadChanges = true,
            Type = ChangeType.ChangesFound,
            DiffImage = output,
            BaselineImage = baselineImagePath,
            CandidateImage = candidateImagePath,
            OverlayImage = output,
            ChangedPixels = significantPixels,
            TotalPixels = totalPixels,
            DiffRatio = totalPixels > 0 ? (double)significantPixels / totalPixels : 0d
        };
    }

    private static bool PixelsDiffer(Image<Bgra32> baseline, int w1, int h1, Image<Bgra32> candidate, int w2, int h2, int x, int y, VisualCompareOptions options)
    {
        var inBaseline = x < w1 && y < h1;
        var inCandidate = x < w2 && y < h2;
        if (!inBaseline || !inCandidate)
        {
            return true;
        }

        var a = baseline[x, y];
        var b = candidate[x, y];
        if (Math.Abs(GetLuminance(a) - GetLuminance(b)) > options.LuminanceThreshold)
        {
            return true;
        }

        return Math.Abs(a.A - b.A) > options.AlphaThreshold;
    }

    private static bool HasLocalMatch(Image<Bgra32> baseline, int w1, int h1, Image<Bgra32> candidate, int w2, int h2, int x, int y, VisualCompareOptions options)
    {
        if (x >= w1 || y >= h1)
        {
            return false;
        }

        var baselinePixel = baseline[x, y];
        for (var dx = -options.LocalSearchRadius; dx <= options.LocalSearchRadius; dx++)
        {
            var nx = x + dx;
            if (nx < 0 || nx >= w2)
            {
                continue;
            }

            for (var dy = -options.LocalSearchRadius; dy <= options.LocalSearchRadius; dy++)
            {
                var ny = y + dy;
                if (ny < 0 || ny >= h2)
                {
                    continue;
                }

                var candidatePixel = candidate[nx, ny];
                if (Math.Abs(GetLuminance(baselinePixel) - GetLuminance(candidatePixel)) <= options.LuminanceThreshold &&
                    Math.Abs(baselinePixel.A - candidatePixel.A) <= options.AlphaThreshold)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int MarkSignificantComponents(bool[,] rawDiff, bool[,] significantDiff, int w, int h, VisualCompareOptions options)
    {
        var visited = new bool[w, h];
        var queue = new Queue<(int X, int Y)>();
        var component = new List<(int X, int Y)>();
        int significantPixels = 0;

        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                if (!rawDiff[x, y] || visited[x, y])
                {
                    continue;
                }

                queue.Enqueue((x, y));
                visited[x, y] = true;
                component.Clear();
                var minX = x;
                var maxX = x;
                var minY = y;
                var maxY = y;

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    component.Add(current);
                    if (current.X < minX) { minX = current.X; }
                    if (current.X > maxX) { maxX = current.X; }
                    if (current.Y < minY) { minY = current.Y; }
                    if (current.Y > maxY) { maxY = current.Y; }

                    for (var dx = -1; dx <= 1; dx++)
                    {
                        for (var dy = -1; dy <= 1; dy++)
                        {
                            if (dx == 0 && dy == 0)
                            {
                                continue;
                            }

                            var nx = current.X + dx;
                            var ny = current.Y + dy;
                            if (nx < 0 || nx >= w || ny < 0 || ny >= h)
                            {
                                continue;
                            }

                            if (!rawDiff[nx, ny] || visited[nx, ny])
                            {
                                continue;
                            }

                            visited[nx, ny] = true;
                            queue.Enqueue((nx, ny));
                        }
                    }
                }

                var area = component.Count;
                var width = maxX - minX + 1;
                var height = maxY - minY + 1;
                var longestSpan = Math.Max(width, height);
                var significant = area >= options.MinComponentArea ||
                    (longestSpan >= options.MinComponentSpan && area >= options.MinLineComponentArea);

                if (!significant)
                {
                    continue;
                }

                significantPixels += area;
                foreach (var pixel in component)
                {
                    significantDiff[pixel.X, pixel.Y] = true;
                }
            }
        }

        return significantPixels;
    }

    private static void SaveVisualDiff(Image<Bgra32> baseline, int w1, int h1, bool[,] significantDiff, bool[,] rawDiff, int w, int h, string output)
    {
        using var diffImage = new Image<Bgra32>(w, h);
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                var basePixel = x < w1 && y < h1
                    ? baseline[x, y]
                    : new Bgra32(255, 255, 255, 255);

                if (significantDiff[x, y])
                {
                    diffImage[x, y] = Blend(basePixel, new Bgra32(255, 40, 40, 255), 0.85f);
                    continue;
                }

                if (rawDiff[x, y])
                {
                    diffImage[x, y] = Blend(basePixel, new Bgra32(0, 200, 255, 255), 0.40f);
                    continue;
                }

                diffImage[x, y] = basePixel;
            }
        }

        diffImage.SaveAsPng(output);
    }

    private static Bgra32 Blend(Bgra32 background, Bgra32 overlay, float amount)
    {
        var inverse = 1f - amount;
        return new Bgra32(
            (byte)(background.R * inverse + overlay.R * amount),
            (byte)(background.G * inverse + overlay.G * amount),
            (byte)(background.B * inverse + overlay.B * amount),
            255);
    }

    private static int GetLuminance(Bgra32 pixel)
    {
        return (pixel.R * 299 + pixel.G * 587 + pixel.B * 114) / 1000;
    }

    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static unsafe Image<Bgra32> CreateImageFromBitmap(byte* ptr, int stride, int w, int h)
    {
        if (stride == w * 4)
        {
            return Image.WrapMemory<Bgra32>(ptr, w, h);
        }

        var image = new Image<Bgra32>(w, h);
        for (var y = 0; y < h; y++)
        {
            var row = ptr + (long)y * stride;
            for (var x = 0; x < w; x++)
            {
                var off = x * 4;
                image[x, y] = new Bgra32(row[off + 2], row[off + 1], row[off], row[off + 3]);
            }
        }
        return image;
    }
}

public enum CompareMode
{
    Exact,
    VisualTolerance
}

public sealed class VisualCompareOptions
{
    public int LuminanceThreshold { get; init; } = 12;
    public int AlphaThreshold { get; init; } = 12;
    public int LocalSearchRadius { get; init; } = 1;
    public int MinComponentArea { get; init; } = 16;
    public int MinLineComponentArea { get; init; } = 8;
    public int MinComponentSpan { get; init; } = 12;
    public int MinPageDiffPixels { get; init; } = 24;
}

public class CompareResult
{
    public bool HadChanges { get; internal set; }
    public ChangeType Type { get; internal set; }
    public string? DiffImage { get; internal set; }
    public string? BaselineImage { get; internal set; }
    public string? CandidateImage { get; internal set; }
    public string? OverlayImage { get; internal set; }
    public long ChangedPixels { get; internal set; }
    public long TotalPixels { get; internal set; }
    public double DiffRatio { get; internal set; }
    public string? Error { get; set; }
}

public enum ChangeType
{
    NoChanges,
    ErrorBaseline,
    ErrorCandidate,
    MissingBaseline,
    MissingCandidate,
    ChangesFound
}

public class Scope : IDisposable
{
    private readonly List<Action> _actions = new();

    public void Add(Action a)
    {
        _actions.Add(a);
    }

    public void Dispose()
    {
        for (var i = _actions.Count - 1; i >= 0; i--)
        {
            try
            {
                _actions[i]();
            }
            catch
            {
            }
        }
        _actions.Clear();
    }
}

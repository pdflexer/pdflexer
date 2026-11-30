using PdfLexer.DOM;

namespace PdfLexer.Content;

public ref struct ImageScanner
{
    private readonly ParsingContext Context;
    private readonly PdfDictionary Page;
    private PageContentScanner Scanner;

    public GfxState<double> GraphicsState;


    public ImageScanner(ParsingContext ctx, PdfDictionary page)
    {
        Context = ctx;
        Scanner = new PageContentScanner(ctx, page, true);
        GraphicsState = new GfxState<double>();
        Page = page;
        lastDoImg = null;
    }

    public PdfRect<double> GetCurrentSize()
    {
        if (Scanner.CurrentOperator == PdfOperatorType.BI
            || Scanner.CurrentOperator == PdfOperatorType.EI
            || Scanner.CurrentOperator == PdfOperatorType.Do)
        {
            return GraphicsState.CTM.GetTransformedBoundingBox(new PdfRect<double>
            {
                LLx = 0,
                LLy = 0,
                URx = 1,
                URy = 1
            });
        }
        return new PdfRect<double> { LLx = 0, LLy = 0, URx = 0, URy = 0 };
    }

    public bool Advance()
    {
        lastDoImg = null;
        while (Scanner.Advance())
        {
            var op = Scanner.CurrentOperator;
            switch (op)
            {
                case PdfOperatorType.EOC:
                    return false;
                case PdfOperatorType.q:
                case PdfOperatorType.Q:
                case PdfOperatorType.cm:
                    if (Scanner.TryGetCurrentOperation(out var gso))
                    {
                        gso.Apply(ref GraphicsState);
                    }
                    continue;
                case PdfOperatorType.BI:
                case PdfOperatorType.EI:
                    return true;
                case PdfOperatorType.Do:
                    if (TryGetXObjImage(out lastDoImg))
                    {
                        return true;
                    }
                    break;
            }
        }
        return false;
    }
    private PdfStream? lastDoImg;

    public bool TryGetImage([NotNullWhen(true)] out PdfImage image)
    {
        if (Scanner.CurrentOperator == PdfOperatorType.BI || Scanner.CurrentOperator == PdfOperatorType.EI)
        {
            if (!Scanner.TryGetCurrentOperation(out var gso))
            {
                image = null!;
                return false;
            }
            var iim = (InlineImage_Op)gso;
            image = GetImage(iim.ConvertToStream(Scanner.Resources));
            return true;
        }
        else if (Scanner.CurrentOperator == PdfOperatorType.Do)
        {
            if (lastDoImg == null)
            {
                throw new PdfLexerException("No last image with Do operator.");
            }
            image = GetImage(lastDoImg);
            return true;
        }
        else
        {
            image = null!;
            return false;
        }
    }

    private bool TryGetXObjImage([NotNullWhen(true)] out PdfStream img)
    {
        if (!Scanner.TryGetCurrentOperation(out var op))
        {
            img = null!;
            return false;
        }
        var doOp = (Do_Op)op;
        if (Scanner.TryGetXObject(doOp.name, out var str, out var isForm))
        {
            if (!isForm
                && str.Dictionary.TryGetValue<PdfName>(PdfName.Subtype, out var st, false)
                && st == PdfName.Image)
            {
                img = str;
                return true;
            }
            img = null!;
            return false;
        }

        Context.Error($"{doOp.name} Do called but not found in resources.");
        img = null!;
        return false;
    }

    private PdfImage GetImage(PdfStream stream)
    {
        var rect = GetCurrentSize();
        return new PdfImage
        {
            X = rect.LLx,
            Y = rect.LLy,
            W = rect.URx - rect.LLx,
            H = rect.URy - rect.LLy,
            XObj = stream
        };
    }

    public void Dispose()
    {
        Scanner.Dispose();
    }
}

public sealed class PdfImage
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public XObjImage XObj { get; set; } = null!;

    // TODO need to pass through access default colorspaces if 
    // they exist in Resources dict for Device* overrides

    internal PdfImage()
    {

    }
}

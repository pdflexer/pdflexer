using PdfLexer.DOM;
using PdfLexer.Writing;
using System.Numerics;

namespace PdfLexer.Content.Model;

/// <summary>
/// Form content. This is analogous to a /Form Do PDF operation.
/// </summary>
/// <typeparam name="T"></typeparam>
public class FormContent<T> : IContentGroup<T> where T : struct, IFloatingPoint<T>
{
    public ContentType Type { get; } = ContentType.Form;
    public required GfxState<T> GraphicsState { get; set; }
    public required PdfStream Stream { get; set; }

    public bool CompatibilitySection { get; set; }
    
    /// <summary>
    /// Parent page of this form. Required if resources are
    /// not included in form resource dictionary.
    /// </summary>
    public PdfDictionary? ParentPage { get; set; }


    public void Write(ContentWriter<T> writer)
    {
        writer.Form(Stream);
    }

    public List<IContentNode<T>> Parse()
    {
        var parser = new ContentModelParser<T>(ParsingContext.Current, ParentPage ?? new PdfDictionary(), Stream, GraphicsState);
        return parser.Parse();
    }

    public PdfRect<T> GetBoundingBox()
    {
        var form = (XObjForm)Stream;
        var ctm = GraphicsState.CTM;
        if (Stream.Dictionary.TryGetValue<PdfArray>(PdfName.Matrix, out var mtx, false) && mtx.Count >= 6)
        {
            var fm = new GfxMatrix<T>(
                FPC<T>.Util.FromPdfNumber<T>(mtx[0].GetAs<PdfNumber>()),
                FPC<T>.Util.FromPdfNumber<T>(mtx[1].GetAs<PdfNumber>()),
                FPC<T>.Util.FromPdfNumber<T>(mtx[2].GetAs<PdfNumber>()),
                FPC<T>.Util.FromPdfNumber<T>(mtx[3].GetAs<PdfNumber>()),
                FPC<T>.Util.FromPdfNumber<T>(mtx[4].GetAs<PdfNumber>()),
                FPC<T>.Util.FromPdfNumber<T>(mtx[5].GetAs<PdfNumber>()));
            ctm = fm * ctm;
        }
        var bb = form.BBox != null && form.BBox.NativeObject.Count >= 4
            ? form.BBox.ToContentModel<T>()
            : new PdfRect<T> { LLx = T.Zero, LLy = T.Zero, URx = T.One, URy = T.One };
        return ctm.GetTransformedBoundingBox(bb);
    }

    // not able to accurately get bounding box for form
    // without fully processing it


    IContentNode<T>? IContentItem<T>.CopyArea(PdfRect<T> rect)
    {
        throw new NotSupportedException("Area copying not supported for forms. Complete action on individual content items inside form.");
    }

    (IContentNode<T>? Inside, IContentNode<T>? Outside) IContentItem<T>.Split(PdfRect<T> rect)
    {
        throw new NotSupportedException("Area splitting not supported for forms. Complete action on individual content items inside form.");
    }

    public void Transform(GfxMatrix<T> transformation)
    {
        GraphicsState = GraphicsState with
        {
            CTM = transformation * GraphicsState.CTM,
            Clipping = GraphicsState.Clipping == null ? null :
                GraphicsState.Clipping.Select(x => { var c = x.ShallowClone(); c.TM = transformation * c.TM; return c; }).ToList(),
            ExtDict = GraphicsState.ExtDict == null ? null :
                GraphicsState.ExtDict with { CTM = transformation * GraphicsState.ExtDict.CTM }

        };
    }

    public void TransformInitial(GfxMatrix<T> transformation)
    {
        GraphicsState = GraphicsState with
        {
            CTM = GraphicsState.CTM * transformation,
            Clipping = GraphicsState.Clipping == null ? null :
                GraphicsState.Clipping.Select(x => { var c = x.ShallowClone(); c.TM = c.TM * transformation; return c; }).ToList(),
            ExtDict = GraphicsState.ExtDict == null ? null :
                GraphicsState.ExtDict with { CTM = GraphicsState.ExtDict.CTM * transformation }

        };
    }


    public void ClipExcept(PdfRect<T> rect)
    {
        throw new NotSupportedException("ClipExcept not supported for forms. Complete action on individual content items inside form.");
    }

    public void ClipFrom(GfxState<T> other)
    {
        throw new NotSupportedException("ClipFrom not supported for forms. Complete action on individual content items inside form.");
    }
}

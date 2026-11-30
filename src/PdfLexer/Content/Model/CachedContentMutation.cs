using PdfLexer.DOM;
using PdfLexer.Writing;
using System.Numerics;
using System.Runtime.CompilerServices;
using PdfLexer.Fonts;

namespace PdfLexer.Content.Model;

public class CachedContentMutation : CachedContentMutation<double>
{
    public CachedContentMutation(Func<IContentGroup<double>, IEnumerable<IContentGroup<double>>> mutation) : base(mutation)
    {
    }

    public CachedContentMutation(Func<IContentNode<double>, IEnumerable<IContentNode<double>>> mutation) : base(mutation)
    {

    }

    public CachedContentMutation(Func<IContentGroup<double>, IContentGroup<double>> mutation) : base(mutation) { }

    public CachedContentMutation(Func<IContentNode<double>, IContentNode<double>> mutation) : base(mutation) { }
}

/// <summary>
/// Helper class for recursively applying mutations to content groups across nested forms.
/// 
/// Includes internal caching to increase performance in cases where form are re-used 
/// across multiple pages.
/// </summary>
/// <typeparam name="T"></typeparam>
public class CachedContentMutation<T> where T : struct, IFloatingPoint<T>
{
    private Func<IContentNode<T>, IEnumerable<IContentNode<T>>> _mutation;
    private readonly ConditionalWeakTable<PdfStream, Dictionary<FormCacheKey, List<CachedFormEntry>>> _cache =
        new();

    /// <summary>
    /// Create mutation helper with func that applies mutation to content node returning enumerable result.
    /// </summary>
    /// <param name="mutation"></param>
    public CachedContentMutation(Func<IContentNode<T>, IEnumerable<IContentNode<T>>> mutation)
    {
        _mutation = mutation;
    }

    public CachedContentMutation(Func<IContentGroup<T>, IEnumerable<IContentGroup<T>>> mutation)
    {
        _mutation = WrapCompat(mutation);
    }

    /// <summary>
    /// Create mutation helper with func that applies mutation to content node returning single (or none/null) content node result.
    /// </summary>
    /// <param name="mutation"></param>
    public CachedContentMutation(Func<IContentNode<T>, IContentNode<T>?> mutation)
    {
        _mutation = Wrap(mutation);
    }

    public CachedContentMutation(Func<IContentGroup<T>, IContentGroup<T>?> mutation)
    {
        _mutation = WrapCompat(mutation);
    }

    /// <summary>
    /// Applies the mutation to a list of content nodes.
    /// 
    /// If any content nodes are forms these are parsed into content nodes themselves and
    /// mutation applied recursively.
    /// </summary>
    /// <param name="content"></param>
    /// <returns></returns>
    public List<IContentNode<T>> Apply(List<IContentNode<T>> content)
    {
        var newContents = new List<IContentNode<T>>();
        foreach (var item in content)
        {
            if (item is FormContent<T> nested)
            {
                var frm = RecursivelyApply(nested);
                if (frm != null)
                {
                    newContents.Add(frm);
                }
                
            }
            else if (item is MarkedContentGroup<T> mcg)
            {
                var children = Apply(mcg.Children);
                if (children.Count > 0)
                {
                    var newMcg = new MarkedContentGroup<T>(mcg.Tag)
                    {
                        GraphicsState = mcg.GraphicsState,
                        CompatibilitySection = mcg.CompatibilitySection
                    };
                    newMcg.Children.AddRange(children);
                    newContents.Add(newMcg);
                }
            }
            else
            {
                newContents.AddRange(_mutation(item).Where(x=> x != null));
            }

        }
        return newContents;
    }

    /// <summary>
    /// Applies the mutation to a list of legacy content groups.
    /// </summary>
    public List<IContentGroup<T>> Apply(List<IContentGroup<T>> content)
    {
        return Apply(content.Cast<IContentNode<T>>().ToList()).Cast<IContentGroup<T>>().ToList();
    }

    /// <summary>
    /// Applies the mutation to all content of a page including nested forms.
    /// </summary>
    /// <param name="page"></param>
    /// <returns></returns>
    public PdfPage Apply(PdfPage page)
    {
        var model = page.GetContentNodes<T>(false);
        var mutated = Apply(model);

        PdfPage newPage = page.NativeObject.CloneShallow();
        var res = new PdfDictionary();
        newPage.Resources = res;
        using var writer = newPage.GetWriter<T>(PageWriteMode.Replace);
        writer.AddContent(mutated);
        return newPage;
    }

    private FormContent<T>? RecursivelyApply(FormContent<T> form)
    {
        var cacheKey = new FormCacheKey(
            form.GraphicsState.CTM,
            GetClippingHash(form.GraphicsState.Clipping),
            GetInheritedStateHash(form.GraphicsState));
        if (_cache.TryGetValue(form.Stream, out var result)
            && result.TryGetValue(cacheKey, out var matches))
        {
            foreach (var cached in matches)
            {
                if (!ClippingEqual(cached.Clipping, form.GraphicsState.Clipping)
                    || !InheritedStateEqual(cached.State, form.GraphicsState))
                {
                    continue;
                }

                if (cached.Form == null) { return null; }
                return new FormContent<T>
                {
                    GraphicsState = form.GraphicsState with { Clipping = null },
                    Stream = cached.Form.NativeObject
                };
            }
        }

        var parser = new ContentModelParser<T>(ParsingContext.Current, form.ParentPage ?? new PdfDictionary(), form.Stream, form.GraphicsState with { Prev = null, Clipping = null, Text = new TxtState<T>() });
        var content = parser.Parse();

        // PageContentScanner(ctx, page, form) already applies /Matrix and /BBox clipping when present.
        // Only synthesize a fallback clip when /BBox is missing or malformed.
        var bbox = form.Stream.Dictionary.Get<PdfArray>(PdfName.BBox);
        PdfRect<T>? fallbackBox = null;
        if (bbox == null || bbox.Count < 4)
        {
            var effectiveCtm = form.GraphicsState.CTM;
            if (form.Stream.Dictionary.TryGetValue<PdfArray>(PdfName.Matrix, out var mtx, false) && mtx.Count >= 6)
            {
                var fm = new GfxMatrix<T>(
                    FPC<T>.Util.FromPdfNumber<T>(mtx[0].GetAs<PdfNumber>()),
                    FPC<T>.Util.FromPdfNumber<T>(mtx[1].GetAs<PdfNumber>()),
                    FPC<T>.Util.FromPdfNumber<T>(mtx[2].GetAs<PdfNumber>()),
                    FPC<T>.Util.FromPdfNumber<T>(mtx[3].GetAs<PdfNumber>()),
                    FPC<T>.Util.FromPdfNumber<T>(mtx[4].GetAs<PdfNumber>()),
                    FPC<T>.Util.FromPdfNumber<T>(mtx[5].GetAs<PdfNumber>()));
                effectiveCtm = fm * effectiveCtm;
            }
            fallbackBox = effectiveCtm.GetTransformedBoundingBox(((PdfRectangle)PageSizeHelpers.GetMediaBox(PageSize.LETTER)).ToContentModel<T>());
        }
        ApplyClipping(content, form.GraphicsState, fallbackBox);

        var newContents = Apply(content);

        if (newContents.Count == 0)
        {
            AddToCache(null);
            return null;
        }

        // these were in a form, need to "undo" the applied CTM
        if (!form.GraphicsState.CTM.IsIdentity)
        {
            if (!form.GraphicsState.CTM.Invert(out var inv))
            {
                throw new PdfLexerException("Unable to invert matrix for form.");
            }

            foreach (var item in newContents)
            {
                if (item is IContentItem<T> leaf)
                {
                    leaf.TransformInitial(inv);
                }
            }
        }

        PdfRect<T>? bb = default;

        foreach (var item in newContents)
        {
            var cbb = item.GetBoundingBox();
            if (bb == null)
            {
                bb = cbb;
            }
            else
            {
                bb = new PdfRect<T>
                {
                    LLx = T.Min(bb.LLx, cbb.LLx),
                    URx = T.Max(bb.URx, cbb.URx),
                    LLy = T.Min(bb.LLy, cbb.LLy),
                    URy = T.Max(bb.URy, cbb.URy),
                };
            }
        }

        var xObj = new XObjForm();
        var resources = new PdfDictionary();

        // TODO revisit this, do we need to expand?
        xObj.BBox = PdfRectangle.FromContentModel(bb! with {
            LLx = bb.LLx - FPC<T>.V100, 
            LLy = bb.LLy - FPC<T>.V100, 
            URx = bb.URx + FPC<T>.V100, 
            URy = bb.URy + FPC<T>.V100
        });
        xObj.NativeObject.Dictionary[PdfName.Resources] = resources;
        var writer = new ContentWriter<T>(resources);
        writer.AddContent(newContents);
        xObj.NativeObject.Contents = writer.Complete();

        AddToCache(xObj);

        return new FormContent<T>
        {
            GraphicsState = form.GraphicsState with { Clipping = null },
            Stream = xObj.NativeObject
        };

        void AddToCache(XObjForm? value)
        {
            if (result == null)
            {
                result = new Dictionary<FormCacheKey, List<CachedFormEntry>>();
                _cache.Add(form.Stream, result);
            }

            if (!result.TryGetValue(cacheKey, out var entries))
            {
                entries = new List<CachedFormEntry>();
                result[cacheKey] = entries;
            }

            entries.Add(new CachedFormEntry(
                CloneClipping(form.GraphicsState.Clipping),
                form.GraphicsState with { Prev = null, Clipping = null, Text = new TxtState<T>() },
                value));
        }
    }

    private static void ApplyClipping(IEnumerable<IContentNode<T>> nodes, GfxState<T> outerState, PdfRect<T>? fallbackBox)
    {
        foreach (var item in nodes)
        {
            switch (item)
            {
                case FormContent<T> nestedForm:
                    var gs = nestedForm.GraphicsState;
                    if (outerState.Clipping != null)
                    {
                        var clipping = gs.Clipping != null
                            ? gs.Clipping.ToList()
                            : new List<IClippingSection<T>>();
                        clipping.AddRange(outerState.Clipping);
                        gs = gs with { Clipping = clipping };
                    }
                    if (fallbackBox != null)
                    {
                        gs = gs.ClipExcept(fallbackBox);
                    }
                    nestedForm.GraphicsState = gs;
                    break;
                case MarkedContentGroup<T> mcg:
                    ApplyClipping(mcg.Children, outerState, fallbackBox);
                    break;
                case IContentItem<T> leaf:
                    leaf.ClipFrom(outerState);
                    if (fallbackBox != null)
                    {
                        leaf.ClipExcept(fallbackBox);
                    }
                    break;
            }
        }
    }

    private static int GetInheritedStateHash(GfxState<T> gs)
    {
        var hash = new HashCode();
        hash.Add(gs.TextMode);
        AddPdfObjectHash(ref hash, gs.FontObject);
        hash.Add(gs.FontSize);
        hash.Add(gs.TextHScale);
        hash.Add(gs.TextRise);
        hash.Add(gs.CharSpacing);
        hash.Add(gs.WordSpacing);
        hash.Add(gs.TextLeading);
        hash.Add(gs.LineWidth);
        hash.Add(gs.LineCap);
        hash.Add(gs.LineJoin);
        hash.Add(gs.MiterLimit);
        hash.Add(gs.Flatness);
        hash.Add(gs.RenderingIntent);
        AddPdfObjectHash(ref hash, gs.ColorSpace);
        AddPdfObjectHash(ref hash, gs.ColorSpaceStroking);
        AddColorOpHash(ref hash, gs.Color);
        AddColorOpHash(ref hash, gs.ColorStroking);
        if (gs.Dashing != null)
        {
            hash.Add(gs.Dashing.dashPhase);
            hash.Add(gs.Dashing.dashArray.Count);
            foreach (var d in gs.Dashing.dashArray)
            {
                hash.Add(d);
            }
        }
        if (gs.ExtDict != null)
        {
            hash.Add(gs.ExtDict.CTM);
            AddPdfObjectHash(ref hash, gs.ExtDict.Dict);
        }
        return hash.ToHashCode();
    }

    private static void AddColorOpHash(ref HashCode hash, IPdfOperation? op)
    {
        if (op == null)
        {
            hash.Add(0);
            return;
        }
        hash.Add(op.Type);
        switch (op)
        {
            case rg_Op<T> c: hash.Add(c.r); hash.Add(c.g); hash.Add(c.b); break;
            case RG_Op<T> c: hash.Add(c.r); hash.Add(c.g); hash.Add(c.b); break;
            case g_Op<T> c: hash.Add(c.gray); break;
            case G_Op<T> c: hash.Add(c.gray); break;
            case k_Op<T> c: hash.Add(c.c); hash.Add(c.m); hash.Add(c.y); hash.Add(c.k); break;
            case K_Op<T> c: hash.Add(c.c); hash.Add(c.m); hash.Add(c.y); hash.Add(c.k); break;
            case sc_Op<T> c:
                hash.Add(c.colorInfo.Count);
                foreach (var v in c.colorInfo) hash.Add(v);
                break;
            case SC_Op<T> c:
                hash.Add(c.colorInfo.Count);
                foreach (var v in c.colorInfo) hash.Add(v);
                break;
            case scn_Op<T> c:
                hash.Add(c.name);
                hash.Add(RuntimeHelpers.GetHashCode(c.Pattern));
                hash.Add(c.colorInfo.Count);
                foreach (var v in c.colorInfo) hash.Add(v);
                break;
            case SCN_Op<T> c:
                hash.Add(c.name);
                hash.Add(RuntimeHelpers.GetHashCode(c.Pattern));
                hash.Add(c.colorInfo.Count);
                foreach (var v in c.colorInfo) hash.Add(v);
                break;
            default:
                hash.Add(op);
                break;
        }
    }

    private static bool InheritedStateEqual(GfxState<T> a, GfxState<T> b)
    {
        if (a.TextMode != b.TextMode
            || !PdfObjectEqual(a.FontObject, b.FontObject)
            || a.FontSize != b.FontSize
            || a.TextHScale != b.TextHScale
            || a.TextRise != b.TextRise
            || a.CharSpacing != b.CharSpacing
            || a.WordSpacing != b.WordSpacing
            || a.TextLeading != b.TextLeading
            || a.LineWidth != b.LineWidth
            || a.LineCap != b.LineCap
            || a.LineJoin != b.LineJoin
            || a.MiterLimit != b.MiterLimit
            || a.Flatness != b.Flatness
            || a.RenderingIntent != b.RenderingIntent
            || !PdfObjectEqual(a.ColorSpace, b.ColorSpace)
            || !PdfObjectEqual(a.ColorSpaceStroking, b.ColorSpaceStroking))
        {
            return false;
        }

        if (!ColorOpEqual(a.Color, b.Color) || !ColorOpEqual(a.ColorStroking, b.ColorStroking))
        {
            return false;
        }

        if (!DashEqual(a.Dashing, b.Dashing))
        {
            return false;
        }

        return ExtDictEqual(a.ExtDict, b.ExtDict);
    }

    private static bool ColorOpEqual(IPdfOperation? a, IPdfOperation? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.GetType() != b.GetType()) return false;
        return a switch
        {
            rg_Op<T> x => b is rg_Op<T> y && x.r == y.r && x.g == y.g && x.b == y.b,
            RG_Op<T> x => b is RG_Op<T> y && x.r == y.r && x.g == y.g && x.b == y.b,
            g_Op<T> x => b is g_Op<T> y && x.gray == y.gray,
            G_Op<T> x => b is G_Op<T> y && x.gray == y.gray,
            k_Op<T> x => b is k_Op<T> y && x.c == y.c && x.m == y.m && x.y == y.y && x.k == y.k,
            K_Op<T> x => b is K_Op<T> y && x.c == y.c && x.m == y.m && x.y == y.y && x.k == y.k,
            sc_Op<T> x => b is sc_Op<T> y && x.colorInfo.SequenceEqual(y.colorInfo),
            SC_Op<T> x => b is SC_Op<T> y && x.colorInfo.SequenceEqual(y.colorInfo),
            scn_Op<T> x => b is scn_Op<T> y && x.name == y.name && ReferenceEquals(x.Pattern, y.Pattern) && x.colorInfo.SequenceEqual(y.colorInfo),
            SCN_Op<T> x => b is SCN_Op<T> y && x.name == y.name && ReferenceEquals(x.Pattern, y.Pattern) && x.colorInfo.SequenceEqual(y.colorInfo),
            _ => Equals(a, b)
        };
    }

    private static bool DashEqual(d_Op<T>? a, d_Op<T>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        return a.dashPhase == b.dashPhase && a.dashArray.SequenceEqual(b.dashArray);
    }

    private static bool ExtDictEqual(ExtGraphicsDict<T>? a, ExtGraphicsDict<T>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        return a.CTM == b.CTM && PdfObjectEqual(a.Dict, b.Dict);
    }

    private static void AddPdfObjectHash(ref HashCode hash, IPdfObject? obj, int depth = 0)
    {
        if (obj == null)
        {
            hash.Add(0);
            return;
        }

        if (obj is NewIndirectRef nir)
        {
            obj = nir.Object;
        }

        if (obj is PdfIndirectRef ir)
        {
            hash.Add(ir);
            return;
        }

        if (obj is PdfLazyObject || obj is PdfStream)
        {
            hash.Add(RuntimeHelpers.GetHashCode(obj));
            return;
        }

        switch (obj)
        {
            case PdfDictionary dict:
                if (depth >= 2)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(dict));
                    return;
                }
                hash.Add(dict.Count);
                if (dict.Count <= 32)
                {
                    int dictAcc = 0;
                    foreach (var (k, v) in dict)
                    {
                        var entryHash = new HashCode();
                        entryHash.Add(k);
                        AddPdfObjectHash(ref entryHash, v, depth + 1);
                        dictAcc ^= entryHash.ToHashCode();
                    }
                    hash.Add(dictAcc);
                }
                else
                {
                    hash.Add(RuntimeHelpers.GetHashCode(dict));
                }
                break;
            case PdfArray arr:
                if (depth >= 2)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(arr));
                    return;
                }
                hash.Add(arr.Count);
                int limit = Math.Min(arr.Count, 16);
                for (var i = 0; i < limit; i++)
                {
                    AddPdfObjectHash(ref hash, arr[i], depth + 1);
                }
                break;
            default:
                hash.Add(obj);
                break;
        }
    }

    private static bool PdfObjectEqual(IPdfObject? a, IPdfObject? b, int depth = 0)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;

        if (a is NewIndirectRef nira) a = nira.Object;
        if (b is NewIndirectRef nirb) b = nirb.Object;
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;

        if (a is PdfIndirectRef || b is PdfIndirectRef)
        {
            return Equals(a, b);
        }

        if (a is PdfLazyObject || b is PdfLazyObject || a is PdfStream || b is PdfStream)
        {
            return ReferenceEquals(a, b);
        }

        if (a.Type != b.Type) return false;

        switch (a)
        {
            case PdfDictionary da when b is PdfDictionary db:
                if (depth >= 2 || da.Count > 32) return ReferenceEquals(da, db);
                if (da.Count != db.Count) return false;
                foreach (var (k, va) in da)
                {
                    if (!db.TryGetValue(k, out var vb) || !PdfObjectEqual(va, vb, depth + 1))
                    {
                        return false;
                    }
                }
                return true;
            case PdfArray aa when b is PdfArray ab:
                if (depth >= 2) return ReferenceEquals(aa, ab);
                if (aa.Count != ab.Count) return false;
                for (var i = 0; i < aa.Count; i++)
                {
                    if (!PdfObjectEqual(aa[i], ab[i], depth + 1))
                    {
                        return false;
                    }
                }
                return true;
            default:
                return Equals(a, b);
        }
    }

    private static int GetClippingHash(List<IClippingSection<T>>? clipping)
    {
        if (clipping == null)
        {
            return 0;
        }

        var hash = new HashCode();
        hash.Add(clipping.Count);
        foreach (var clip in clipping)
        {
            hash.Add(clip.GetType());
            if (clip is ClippingInfo<T> pathClip)
            {
                hash.Add(pathClip.TM);
                hash.Add(pathClip.EvenOdd);
                hash.Add(pathClip.Path.Count);
                foreach (var path in pathClip.Path)
                {
                    hash.Add(path);
                }
            }
            else if (clip is TextClippingInfo<T> textClip)
            {
                hash.Add(textClip.TM);
                hash.Add(textClip.LineMatrix);
                hash.Add(textClip.NewLine);
                hash.Add(textClip.Glyphs.Count);
                foreach (var glyph in textClip.Glyphs)
                {
                    hash.Add(glyph.Shift);
                    hash.Add(glyph.Bytes);
                    AddGlyphHash(ref hash, glyph.Glyph);
                }
            }
            else
            {
                hash.Add(clip.TM);
            }
        }

        return hash.ToHashCode();
    }

    private static void AddGlyphHash(ref HashCode hash, Glyph? glyph)
    {
        if (glyph == null)
        {
            hash.Add(0);
            return;
        }

        hash.Add(glyph.Char);
        hash.Add(glyph.MultiChar);
        hash.Add(glyph.w0);
        hash.Add(glyph.w1);
        hash.Add(glyph.IsWordSpace);
        hash.Add(glyph.CodePoint);
        hash.Add(glyph.CID);
        hash.Add(glyph.Undefined);
        hash.Add(glyph.Name);
        hash.Add(glyph.GuessedUnicode);
        if (glyph.BBox == null)
        {
            hash.Add(0);
            return;
        }

        hash.Add(glyph.BBox.Length);
        foreach (var value in glyph.BBox)
        {
            hash.Add(value);
        }
    }

    private static List<IClippingSection<T>>? CloneClipping(List<IClippingSection<T>>? clipping)
    {
        return clipping?.Select(x => x.ShallowClone()).ToList();
    }

    private static bool ClippingEqual(List<IClippingSection<T>>? a, List<IClippingSection<T>>? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        if (a.Count != b.Count) return false;

        for (var i = 0; i < a.Count; i++)
        {
            var c1 = a[i];
            var c2 = b[i];
            if (c1.GetType() != c2.GetType())
            {
                return false;
            }

            if (c1 is ClippingInfo<T> ci1 && c2 is ClippingInfo<T> ci2)
            {
                if (ci1.TM != ci2.TM) { return false; }
                if (ci1.EvenOdd != ci2.EvenOdd) { return false; }
                if (ci1.Path.Count != ci2.Path.Count) { return false; }
                if (!ci1.Path.SequenceEqual(ci2.Path)) { return false; }
                continue;
            }

            if (c1 is TextClippingInfo<T> tc1 && c2 is TextClippingInfo<T> tc2)
            {
                if (tc1.TM != tc2.TM) { return false; }
                if (tc1.LineMatrix != tc2.LineMatrix) { return false; }
                if (tc1.NewLine != tc2.NewLine) { return false; }
                if (tc1.Glyphs.Count != tc2.Glyphs.Count) { return false; }
                for (var g = 0; g < tc1.Glyphs.Count; g++)
                {
                    if (!GlyphEqual(tc1.Glyphs[g], tc2.Glyphs[g])) { return false; }
                }
                continue;
            }

            if (c1.TM != c2.TM)
            {
                return false;
            }
        }

        return true;
    }

    private static bool GlyphEqual(GlyphOrShift<T> a, GlyphOrShift<T> b)
    {
        if (a.Shift != b.Shift || a.Bytes != b.Bytes)
        {
            return false;
        }

        return GlyphEqual(a.Glyph, b.Glyph);
    }

    private static bool GlyphEqual(Glyph? a, Glyph? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        if (a.Char != b.Char) return false;
        if (a.MultiChar != b.MultiChar) return false;
        if (a.w0 != b.w0 || a.w1 != b.w1) return false;
        if (a.IsWordSpace != b.IsWordSpace) return false;
        if (a.CodePoint != b.CodePoint || a.CID != b.CID) return false;
        if (a.Undefined != b.Undefined) return false;
        if (a.Name != b.Name) return false;
        if (a.GuessedUnicode != b.GuessedUnicode) return false;

        if (a.BBox == null && b.BBox == null) return true;
        if (a.BBox == null || b.BBox == null) return false;
        if (a.BBox.Length != b.BBox.Length) return false;
        for (var i = 0; i < a.BBox.Length; i++)
        {
            if (a.BBox[i] != b.BBox[i]) return false;
        }
        return true;
    }

    private static Func<IContentNode<T>, IEnumerable<IContentNode<T>>> Wrap(Func<IContentNode<T>, IContentNode<T>?> single)
    {
        IEnumerable<IContentNode<T>> Wrapped(IContentNode<T> input)
        {
            var r = single(input);
            if (r != null)
            {
                yield return r;
            }
        }
        return Wrapped;
    }

    private static Func<IContentNode<T>, IEnumerable<IContentNode<T>>> WrapCompat(Func<IContentGroup<T>, IEnumerable<IContentGroup<T>>> mutation)
    {
        IEnumerable<IContentNode<T>> Wrapped(IContentNode<T> input)
        {
            if (input is not IContentGroup<T> group)
            {
                throw new InvalidOperationException($"Legacy content-group mutation cannot handle node type {input.GetType().Name}.");
            }
            foreach (var item in mutation(group))
            {
                yield return item;
            }
        }
        return Wrapped;
    }

    private static Func<IContentNode<T>, IEnumerable<IContentNode<T>>> WrapCompat(Func<IContentGroup<T>, IContentGroup<T>?> single)
    {
        IEnumerable<IContentNode<T>> Wrapped(IContentNode<T> input)
        {
            if (input is not IContentGroup<T> group)
            {
                throw new InvalidOperationException($"Legacy content-group mutation cannot handle node type {input.GetType().Name}.");
            }
            var result = single(group);
            if (result != null)
            {
                yield return result;
            }
        }
        return Wrapped;
    }

    private readonly record struct FormCacheKey(GfxMatrix<T> CTM, int ClippingHash, int StateHash);

    private sealed record CachedFormEntry(List<IClippingSection<T>>? Clipping, GfxState<T> State, XObjForm? Form);
}

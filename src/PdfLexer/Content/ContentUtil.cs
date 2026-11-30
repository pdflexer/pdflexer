using PdfLexer.DOM;
using PdfLexer.Filters;

namespace PdfLexer.Content;

public class ContentUtil
{
    public static PdfDictionary ConvertInlineImagesToXObjs(ParsingContext ctx, PdfPage page, bool clone = false)
        => ConvertInlineImagesToXObjs(
            ctx,
            page.NativeObject,
            new Dictionary<PdfStream, (PdfStream Stream, PdfIndirectRef? Ref, bool Changed)>(ReferenceEqualityComparer.Instance),
            new HashSet<PdfStream>(ReferenceEqualityComparer.Instance),
            clone);

    private static PdfStreamContents RunSingle(ParsingContext ctx, Func<PdfDictionary> getXObjs, Func<PdfDictionary> getResources, PdfStream str, out bool changed)
    {
        var fw = new ZLibLexerStream();
        var last = 0;
        PdfDictionary? xobjs = null;
        PdfDictionary? resources = null;
        using var buff = str.Contents.GetDecodedBuffer();
        using var scanner = buff.GetScanner(ctx);

        while (scanner.Advance())
        {
            if (scanner.CurrentOperator == PdfOperatorType.EI && scanner.TryGetCurrentOperation<double>(out var op))
            {
                if (xobjs == null)
                {
                    xobjs = getXObjs();
                    resources = getResources();
                }
                var im = (InlineImage_Op<double>)op;
                var i = 1;
                var nm = "Im" + i;
                while (xobjs.ContainsKey(nm))
                {
                    i++;
                    nm = "Im" + i;
                }
                var imageStream = im.ConvertToStream(resources!);
                xobjs[nm] = imageStream.Indirect();

                var start = scanner.Items[scanner.Position - 2].StartAt;
                var end = scanner.Items[scanner.Position].StartAt + 2;
                fw.Stream.Write(scanner.Data.Slice(last, start - last)); // up to BI
                fw.Stream.WriteByte((byte)'\n');
                last = end;
                Do_Op.WriteLn(nm, fw.Stream);
            }
        }

        if (last != 0)
        {
            changed = true;
            fw.Stream.Write(scanner.Data.Slice(last));
            return fw.Complete();
        }
        else
        {
            changed = false;
            return str.Contents;
        }
    }

    private static PdfDictionary ConvertInlineImagesToXObjs(
        ParsingContext ctx,
        PdfDictionary page,
        Dictionary<PdfStream, (PdfStream Stream, PdfIndirectRef? Ref, bool Changed)> visited,
        HashSet<PdfStream> active,
        bool clone = false)
    {
        var (pu, getXObjs, getResources, _) = UpdateForms(ctx, page, visited, active, clone);
        page = pu;

        var content = page.Get(PdfName.Contents);
        if (content == null) { return page; }
        switch (content.Type)
        {
            case PdfObjectType.StreamObj:
                var single = (PdfStream)content;
                var rawContent = page[PdfName.Contents];
                var updatedContents = RunSingle(ctx, getXObjs, getResources, single, out var changed);
                if (changed || rawContent is not PdfIndirectRef)
                {
                    page[PdfName.Contents] = new PdfStream(updatedContents).Indirect();
                }
                break;
            case PdfObjectType.ArrayObj:
                var arr = (PdfArray)content;
                var newArr = new PdfArray();
                var anyChanged = false;
                foreach (var item in arr)
                {
                    var ss = item.GetAsOrNull<PdfStream>();
                    if (ss == null)
                    {
                        newArr.Add(item);
                        continue;
                    }
                    var updatedItemContents = RunSingle(ctx, getXObjs, getResources, ss, out var itemChanged);
                    if (itemChanged || item is not PdfIndirectRef)
                    {
                        anyChanged = true;
                        newArr.Add(new PdfStream(updatedItemContents).Indirect());
                    }
                    else
                    {
                        newArr.Add(item);
                    }
                }
                if (anyChanged)
                {
                    page[PdfName.Contents] = newArr;
                }
                break;
        }

        return page;
    }

    private static (PdfStream Stream, PdfIndirectRef? Ref, bool Changed) ConvertInlineImagesToXObjsForm(
        ParsingContext ctx,
        PdfStream form,
        Dictionary<PdfStream, (PdfStream Stream, PdfIndirectRef? Ref, bool Changed)> visited,
        HashSet<PdfStream> active,
        bool clone = false)
    {
        if (visited.TryGetValue(form, out var cached))
        {
            return cached;
        }
        if (!active.Add(form))
        {
            return (form, null, false);
        }

        try
        {
            var (dict, getXObjs, getResources, formsChanged) = UpdateForms(ctx, form.Dictionary, visited, active, clone);
            var newContents = RunSingle(ctx, getXObjs, getResources, form, out var streamChanged);

            if (!formsChanged && !streamChanged)
            {
                var result = (form, (PdfIndirectRef?)null, false);
                visited[form] = result;
                return result;
            }

            if (streamChanged)
            {
                var newForm = new PdfStream(dict, newContents);
                var newRef = newForm.Indirect();
                var result = (newForm, (PdfIndirectRef?)newRef, true);
                visited[form] = result;
                return result;
            }

            if (clone)
            {
                var newForm = new PdfStream(dict, form.Contents, false);
                var newRef = newForm.Indirect();
                var result = (newForm, (PdfIndirectRef?)newRef, true);
                visited[form] = result;
                return result;
            }
            else
            {
                // form.Dictionary was updated in-place; keep existing indirect reference in parent.
                var result = (form, (PdfIndirectRef?)null, false);
                visited[form] = result;
                return result;
            }
        }
        finally
        {
            active.Remove(form);
        }
    }

    private static (PdfDictionary Main, Func<PdfDictionary> GetXObjs, Func<PdfDictionary> GetResources, bool Changed) UpdateForms(
        ParsingContext ctx,
        PdfDictionary pageOrForm,
        Dictionary<PdfStream, (PdfStream Stream, PdfIndirectRef? Ref, bool Changed)> visited,
        HashSet<PdfStream> active,
        bool clone = false)
    {
        if (clone)
        {
            pageOrForm = pageOrForm.CloneShallow();
        }

        var existingPr = pageOrForm.Get<PdfDictionary>(PdfName.Resources);
        var existingXo = existingPr?.Get<PdfDictionary>(PdfName.XObject);
        PdfDictionary? pr = null;
        PdfDictionary? xo = null;

        PdfDictionary EnsureResources()
        {
            if (pr != null)
            {
                return pr;
            }
            if (clone)
            {
                pr = existingPr != null ? existingPr.CloneShallow() : new PdfDictionary();
                pageOrForm[PdfName.Resources] = pr;
            }
            else
            {
                pr = pageOrForm.GetOrCreateValue<PdfDictionary>(PdfName.Resources);
            }
            return pr;
        }

        PdfDictionary EnsureXObjs()
        {
            if (xo != null)
            {
                return xo;
            }
            var res = EnsureResources();
            if (clone)
            {
                xo = existingXo != null ? existingXo.CloneShallow() : new PdfDictionary();
                res[PdfName.XObject] = xo;
            }
            else
            {
                xo = res.GetOrCreateValue<PdfDictionary>(PdfName.XObject);
            }
            return xo;
        }

        var changed = false;
        if (existingXo != null)
        {
            foreach (var (name, item) in existingXo.ToList())
            {
                var xoi = item.Resolve().GetAsOrNull<PdfStream>();
                if (xoi == null) { continue; }
                if (xoi.Dictionary.Get<PdfName>(PdfName.Subtype) == PdfName.Form)
                {
                    var (updatedForm, updatedRef, formChanged) = ConvertInlineImagesToXObjsForm(ctx, xoi, visited, active, clone);
                    if (formChanged)
                    {
                        EnsureXObjs()[name] = updatedRef ?? updatedForm.Indirect();
                        changed = true;
                    }
                    else if (item is not PdfIndirectRef)
                    {
                        EnsureXObjs()[name] = xoi.Indirect();
                        changed = true;
                    }
                }
            }
        }

        return (pageOrForm, EnsureXObjs, EnsureResources, changed);
    }
}

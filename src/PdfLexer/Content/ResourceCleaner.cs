using System.Text;
using PdfLexer.DOM;

namespace PdfLexer.Content;

internal class ResourceCleaner
{
    private static readonly PdfName GName = new("G", false);
    private static readonly PdfName APName = new("AP", false);
    private static readonly PdfName DAName = new("DA", false);

    private readonly PdfPage _page;

    public ResourceCleaner(PdfPage page)
    {
        _page = page;
    }

    public void CleanUnusedResources()
    {
        var ctx = ParsingContext.Current;
        var pageResources = _page.NativeObject.Get<PdfDictionary>(PdfName.Resources);
        if (pageResources == null)
        {
            return;
        }

        var hasXObjs = pageResources.TryGetValue<PdfDictionary>(PdfName.XObject, out var origXObjs, errorOnMismatch: false) && origXObjs.Count > 0;
        var hasFonts = pageResources.TryGetValue<PdfDictionary>(PdfName.Font, out var origFonts, errorOnMismatch: false) && origFonts.Count > 0;
        if (!hasXObjs && !hasFonts)
        {
            return;
        }

        var xObjs = new HashSet<PdfName>();
        var usedFonts = new HashSet<PdfName>();
        var visitedEdges = new HashSet<(PdfStream Stream, PdfDictionary Caller)>();
        var pendingStreams = new Queue<(PdfStream Stream, PdfDictionary Resources)>();

        // 1. Scan page content stream(s) (handles multi-stream /Contents arrays and split ops)
        using var pageScanner = new PageContentScanner(ctx, _page, flattenForms: false);
        while (pageScanner.Advance())
        {
            var opType = pageScanner.CurrentOperator;
            if (!IsRelevantOperator(opType, pageResources))
            {
                continue;
            }

            var parsed = pageScanner.TryGetCurrentOperation(out var op);
            if (!HandleOperator(opType, parsed, op, pageResources, _page.NativeObject, xObjs, usedFonts, visitedEdges, pendingStreams))
            {
                return;
            }
        }

        // 2. Scan page annotations (/AP appearance streams and /DA default appearance strings)
        if (!ScanAnnotations(ctx, pageResources, xObjs, usedFonts, visitedEdges, pendingStreams))
        {
            return;
        }

        // 3. Scan all queued auxiliary streams (Form XObjects, /SMask /G, Tiling Patterns, /AP streams, Type 3 /CharProcs)
        while (pendingStreams.Count > 0)
        {
            var (stream, streamResources) = pendingStreams.Dequeue();
            DecodedStreamContents buffer;
            try
            {
                buffer = stream.Contents.GetDecodedBuffer(true);
            }
            catch
            {
                return;
            }
            using (buffer)
            {
                using var scanner = buffer.GetScanner(ctx);
                while (scanner.Advance())
                {
                    var opType = scanner.CurrentOperator;
                    if (!IsRelevantOperator(opType, streamResources))
                    {
                        continue;
                    }

                    var parsed = scanner.TryGetCurrentOperation<double>(out var op);
                    if (!HandleOperator(opType, parsed, op, streamResources, stream.Dictionary, xObjs, usedFonts, visitedEdges, pendingStreams))
                    {
                        return;
                    }
                }
            }
        }

        PdfDictionary? newXObj = null;
        if (hasXObjs)
        {
            foreach (var key in origXObjs!.Keys)
            {
                if (!xObjs.Contains(key))
                {
                    newXObj ??= origXObjs.CloneShallow();
                    newXObj.Remove(key);
                }
            }
        }

        PdfDictionary? newFonts = null;
        if (hasFonts)
        {
            foreach (var key in origFonts!.Keys)
            {
                if (!usedFonts.Contains(key))
                {
                    newFonts ??= origFonts.CloneShallow();
                    newFonts.Remove(key);
                }
            }
        }

        if (newXObj == null && newFonts == null)
        {
            return;
        }

        var res = pageResources.CloneShallow();
        if (newXObj != null)
        {
            res[PdfName.XObject] = newXObj;
        }
        if (newFonts != null)
        {
            res[PdfName.Font] = newFonts;
        }

        _page.Resources = res;
    }

    private static bool IsRelevantOperator(PdfOperatorType opType, PdfDictionary currentResources) => opType switch
    {
        PdfOperatorType.Do => true,
        PdfOperatorType.Tf => true,
        PdfOperatorType.gs => currentResources.TryGetValue<PdfDictionary>(PdfName.ExtGState, out var gs, errorOnMismatch: false) && gs.Count > 0,
        PdfOperatorType.SCN or PdfOperatorType.scn => currentResources.TryGetValue<PdfDictionary>(PdfName.Pattern, out var pat, errorOnMismatch: false) && pat.Count > 0,
        _ => false,
    };

    private static bool HandleOperator(
        PdfOperatorType opType,
        bool parsed,
        IPdfOperation<double>? op,
        PdfDictionary currentResources,
        PdfDictionary caller,
        HashSet<PdfName> xObjs,
        HashSet<PdfName> usedFonts,
        HashSet<(PdfStream, PdfDictionary)> visitedEdges,
        Queue<(PdfStream, PdfDictionary)> pendingStreams)
    {
        switch (opType)
        {
            case PdfOperatorType.Do:
                if (!parsed || op is not Do_Op dOp)
                {
                    return false;
                }
                xObjs.Add(dOp.name);
                if (TryGetForm(currentResources, dOp.name, out var formStream))
                {
                    EnqueueStream(formStream, currentResources, caller, visitedEdges, pendingStreams);
                }
                return true;

            case PdfOperatorType.Tf:
                if (!parsed || op is not Tf_Op tf)
                {
                    return false;
                }
                usedFonts.Add(tf.font);
                if (TryGetFont(currentResources, tf.font, out var fontDict) &&
                    fontDict.TryGetValue<PdfName>(PdfName.Subtype, out var st, errorOnMismatch: false) &&
                    st == PdfName.Type3)
                {
                    return EnqueueType3CharProcs(fontDict, currentResources, visitedEdges, pendingStreams);
                }
                return true;

            case PdfOperatorType.gs:
                if (!parsed || op is not gs_Op gsOp)
                {
                    return false;
                }
                if (currentResources.TryGetValue<PdfDictionary>(PdfName.ExtGState, out var gsDict, errorOnMismatch: false) &&
                    gsDict.TryGetValue<PdfDictionary>(gsOp.name, out var gsd, errorOnMismatch: false))
                {
                    if (gsd.TryGetValue(PdfName.SMask, out var smaskObj))
                    {
                        smaskObj = smaskObj.Resolve();
                        if (smaskObj is PdfDictionary smaskDict)
                        {
                            if (smaskDict.TryGetValue<PdfStream>(GName, out var gStream, errorOnMismatch: false))
                            {
                                EnqueueStream(gStream, currentResources, caller, visitedEdges, pendingStreams);
                            }
                            else if (smaskDict.TryGetValue(GName, out var gObj) && gObj.Resolve().Type != PdfObjectType.NullObj)
                            {
                                return false;
                            }
                        }
                    }

                    if (gsd.TryGetValue<PdfArray>(PdfName.Font, out var fontArr, errorOnMismatch: false) &&
                        fontArr.Count > 0 &&
                        fontArr[0].Resolve() is PdfDictionary gsFont &&
                        gsFont.TryGetValue<PdfName>(PdfName.Subtype, out var gsFontSub, errorOnMismatch: false) &&
                        gsFontSub == PdfName.Type3)
                    {
                        if (!EnqueueType3CharProcs(gsFont, currentResources, visitedEdges, pendingStreams))
                        {
                            return false;
                        }
                    }
                }
                return true;

            case PdfOperatorType.SCN:
            case PdfOperatorType.scn:
                if (!parsed)
                {
                    return false;
                }
                PdfName? patName = op switch
                {
                    SCN_Op scnUpper => scnUpper.name,
                    scn_Op scnLower => scnLower.name,
                    _ => null,
                };
                if (patName != null &&
                    currentResources.TryGetValue<PdfDictionary>(PdfName.Pattern, out var patterns, errorOnMismatch: false) &&
                    patterns.TryGetValue(patName, out var patObj) &&
                    patObj.Resolve() is PdfStream patStream)
                {
                    EnqueueStream(patStream, currentResources, caller, visitedEdges, pendingStreams);
                }
                return true;

            default:
                return true;
        }
    }

    private bool ScanAnnotations(
        ParsingContext ctx,
        PdfDictionary pageResources,
        HashSet<PdfName> xObjs,
        HashSet<PdfName> usedFonts,
        HashSet<(PdfStream, PdfDictionary)> visitedEdges,
        Queue<(PdfStream, PdfDictionary)> pendingStreams)
    {
        if (!_page.NativeObject.TryGetValue<PdfArray>(PdfName.Annots, out var annots, errorOnMismatch: false))
        {
            return true;
        }

        foreach (var item in annots)
        {
            if (item.Resolve() is not PdfDictionary annot)
            {
                continue;
            }

            if (annot.TryGetValue<PdfDictionary>(APName, out var ap, errorOnMismatch: false))
            {
                foreach (var apVal in ap.Values)
                {
                    var resolved = apVal.Resolve();
                    if (resolved is PdfStream apStream)
                    {
                        EnqueueStream(apStream, pageResources, annot, visitedEdges, pendingStreams);
                    }
                    else if (resolved is PdfDictionary apStates)
                    {
                        foreach (var stateVal in apStates.Values)
                        {
                            if (stateVal.Resolve() is PdfStream stateStream)
                            {
                                EnqueueStream(stateStream, pageResources, apStates, visitedEdges, pendingStreams);
                            }
                        }
                    }
                }
            }

            var da = GetDefaultAppearance(annot);
            if (da != null && !string.IsNullOrEmpty(da.Value))
            {
                var bytes = Encoding.Latin1.GetBytes(da.Value);
                using var lexInfo = RentedStreamLexInfo.Create(ctx, bytes);
                var daScanner = new ContentStreamScanner(ctx, bytes, lexInfo);
                while (daScanner.Advance())
                {
                    var opType = daScanner.CurrentOperator;
                    if (!IsRelevantOperator(opType, pageResources))
                    {
                        continue;
                    }

                    var parsed = daScanner.TryGetCurrentOperation<double>(out var op);
                    if (!HandleOperator(opType, parsed, op, pageResources, annot, xObjs, usedFonts, visitedEdges, pendingStreams))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static PdfString? GetDefaultAppearance(PdfDictionary annot)
    {
        var current = annot;
        var depth = 0;
        while (current != null && depth < 16)
        {
            if (current.TryGetValue<PdfString>(DAName, out var da, errorOnMismatch: false))
            {
                return da;
            }
            if (!current.TryGetValue<PdfDictionary>(PdfName.Parent, out var parent, errorOnMismatch: false) ||
                ReferenceEquals(parent, current))
            {
                break;
            }
            current = parent;
            depth++;
        }
        return null;
    }

    private static void EnqueueStream(
        PdfStream stream,
        PdfDictionary parentResources,
        PdfDictionary caller,
        HashSet<(PdfStream, PdfDictionary)> visitedEdges,
        Queue<(PdfStream, PdfDictionary)> pendingStreams)
    {
        if (!visitedEdges.Add((stream, caller)))
        {
            return;
        }
        var childRes = PageContentScanner.GetResources(parentResources, stream.Dictionary.Get<PdfDictionary>(PdfName.Resources));
        pendingStreams.Enqueue((stream, childRes));
    }

    private static bool EnqueueType3CharProcs(
        PdfDictionary fontDict,
        PdfDictionary parentResources,
        HashSet<(PdfStream, PdfDictionary)> visitedEdges,
        Queue<(PdfStream, PdfDictionary)> pendingStreams)
    {
        if (!fontDict.TryGetValue<PdfDictionary>(PdfName.CharProcs, out var charProcs, errorOnMismatch: false))
        {
            return false;
        }

        var fontRes = PageContentScanner.GetResources(parentResources, fontDict.Get<PdfDictionary>(PdfName.Resources));
        foreach (var kvp in charProcs)
        {
            var resolved = kvp.Value.Resolve();
            if (resolved is PdfStream charStream)
            {
                if (visitedEdges.Add((charStream, fontDict)))
                {
                    pendingStreams.Enqueue((charStream, fontRes));
                }
            }
            else if (resolved.Type != PdfObjectType.NullObj)
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryGetForm(PdfDictionary resources, PdfName name, [NotNullWhen(true)] out PdfStream? found)
    {
        found = null;
        if (resources.TryGetValue<PdfDictionary>(PdfName.XObject, out var xobj, errorOnMismatch: false) &&
            xobj.TryGetValue(name, out var formObj) &&
            formObj.Resolve() is PdfStream stream &&
            stream.Dictionary.TryGetValue<PdfName>(PdfName.Subtype, out var st, errorOnMismatch: false) &&
            st == PdfName.Form)
        {
            found = stream;
            return true;
        }
        return false;
    }

    private static bool TryGetFont(PdfDictionary resources, PdfName name, [NotNullWhen(true)] out PdfDictionary? found)
    {
        if (resources.TryGetValue<PdfDictionary>(PdfName.Font, out var fonts, errorOnMismatch: false) &&
            fonts.TryGetValue<PdfDictionary>(name, out found, errorOnMismatch: false))
        {
            return true;
        }
        found = null;
        return false;
    }
}

using PdfLexer.IO;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;

namespace PdfLexer.Lexing;

internal static class ReadingExtensions
{
    public static IPdfObject ReadWrappedFromStream(this IPdfDataSource source, ParsingContext ctx, XRefEntry xref)
    {
        if (source.Disposed) { throw new ObjectDisposedException("Attempted to get object from disposed data source."); }
        // TODO
        // quick path if xref offsets known
        using var stream = source.GetStream(ctx, xref.Offset);
        var reader = ctx.Options.CreateReader(stream);
        try
        {
            var scanner = new PipeScanner(ctx, reader);
            scanner.SkipExpected(PdfTokenType.NumericObj);
            scanner.SkipExpected(PdfTokenType.NumericObj);
            scanner.SkipExpected(PdfTokenType.StartObj);
            xref.KnownObjType = scanner.Peek();
            xref.KnownObjStart = (int)scanner.GetStartOffset();
            ctx.CurrentOffset = xref.Offset + xref.KnownObjStart;
            var obj = scanner.GetCurrentObject();
            xref.KnownObjLength = (int)scanner.GetOffset() - xref.KnownObjStart;
            var nxt = scanner.Peek();
            if (nxt == PdfTokenType.EndObj)
            {
                return obj;
            }
            else if (nxt == PdfTokenType.StartStream)
            {
                scanner.SkipCurrent();
                xref.KnownStreamStart = (int)scanner.GetOffset();
            }
            else
            {
                ctx.Error($"XRef obj did not end with endobj: {xref.Reference.ObjectNumber} {xref.Reference.Generation}");
                return obj;
            }

            if (!(obj is PdfDictionary dict))
            {
                ctx.Error($"Obj followed by startstream was {obj.Type} instead of dictionary ({xref.Reference.ObjectNumber} {xref.Reference.Generation})");
                xref.KnownStreamStart = 0;
                return obj;
            }

            if (!dict.TryGetValue<PdfNumber>(PdfName.Length, out var streamLength))
            {
                ctx.Error("Pdf dictionary followed by start stream token did not contain /Length.");
                streamLength = PdfCommonNumbers.Zero;
            }

            var contents = new PdfXRefStreamContents(source, xref, streamLength);
            contents.Filters = dict.GetOptionalValue<IPdfObject>(PdfName.Filter);
            contents.DecodeParams = dict.GetOptionalValue<IPdfObject>(PdfName.DecodeParms);
            return new PdfStream(dict, contents, false);
        }
        finally
        {
            reader.Complete();
        }
    }

    public static void WriteWrappedFromStream(this IPdfDataSource source, ParsingContext ctx, XRefEntry xref, Stream output)
    {
        if (source.Disposed) { throw new ObjectDisposedException("Attempted to get object data from disposed data source."); }
        // TODO
        // quick path if xref offsets known
        using var stream = source.GetStream(ctx, xref.Offset);
        var reader = ctx.Options.CreateReader(stream);
        IPdfObject obj;
        try
        {
            var scanner = new PipeScanner(ctx, reader);
            scanner.SkipExpected(PdfTokenType.NumericObj);
            scanner.SkipExpected(PdfTokenType.NumericObj);
            scanner.SkipExpected(PdfTokenType.StartObj);
            xref.KnownObjType = scanner.Peek();
            xref.KnownObjStart = (int)scanner.GetStartOffset();

            var dat = scanner.GetAndSkipCurrentData();
            foreach (var seg in dat)
            {
                output.Write(seg.Span);
            }

            xref.KnownObjLength = (int)scanner.GetOffset() - xref.KnownObjStart;
            var nxt = scanner.Peek();
            if (nxt == PdfTokenType.EndObj)
            {
                return;
            }
            else if (nxt == PdfTokenType.StartStream)
            {
                scanner.SkipCurrent();
                xref.KnownStreamStart = (int)scanner.GetOffset();
            }
            else
            {
                ctx.Error($"XRef obj did not end with endobj: {xref.Reference.ObjectNumber} {xref.Reference.Generation}");
                return;
            }
            obj = ctx.GetPdfItem(PdfObjectType.DictionaryObj, in dat);
        }
        finally
        {
            reader.Complete();
        }

        if (!(obj is PdfDictionary dict))
        {
            ctx.Error($"Obj followed by startstream was {obj.Type} instead of dictionary ({xref.Reference.ObjectNumber} {xref.Reference.Generation})");
            xref.KnownStreamStart = 0;
            return;
        }

        if (!dict.TryGetValue<PdfNumber>(PdfName.Length, out var streamLength))
        {
            ctx.Error("Pdf dictionary followed by start stream token did not contain /Length.");
            streamLength = PdfCommonNumbers.Zero;
        }

        PdfName? filterName = CommonUtil.GetFirstFilter(dict);

        output.Write(IndirectSequences.stream);
        output.WriteByte((byte)'\n');
        using var so = ctx.GetStreamOfContents(xref, filterName, streamLength);
        so.CopyTo(output);
        output.WriteByte((byte)'\n');
        output.Write(IndirectSequences.endstream);
    }

    internal static IPdfObject GetWrappedFromSpan(this IPdfDataSource source, ParsingContext ctx, XRefEntry xref)
    {
        if (source.Disposed) { throw new ObjectDisposedException("Attempted to get object from disposed data source."); }
        // TODO
        // quick path if xref offsets known
        // set xref offsets
        source.GetData(ctx, xref.Offset, -1, out var data);
        var scanner = new Scanner(ctx, data, 0, source.Document);
        scanner.SkipExpected(PdfTokenType.NumericObj);
        scanner.SkipExpected(PdfTokenType.NumericObj);
        scanner.SkipExpected(PdfTokenType.StartObj);
        var obj = scanner.GetCurrentObject();
        var nxt = scanner.Peek();
        if (nxt == PdfTokenType.EndObj)
        {
            return obj;
        }
        else if (nxt == PdfTokenType.StartStream)
        {
            if (!(obj is PdfDictionary dict))
            {
                ctx.Error($"Pdf dictionary followed by startstream was {obj.Type} instead of dictionary.");
                return obj;
            }
            if (!dict.TryGetValue<PdfNumber>(PdfName.Length, out var streamLength))
            {
                ctx.Error("Pdf dictionary followed by start stream token did not contain /Length.");
                streamLength = PdfCommonNumbers.Zero;
            }

            var startPos = scanner.Position + scanner.CurrentLength;
            scanner.SkipCurrent(); // start stream
            int reqLength = streamLength;
            if (reqLength < 0 || reqLength > scanner.Data.Length - scanner.Position)
            {
                scanner.Position = scanner.Data.Length;
            }
            else
            {
                scanner.Advance(reqLength);
            }
            var endstream = scanner.Peek();
            int safeLength;
            if (endstream != PdfTokenType.EndStream)
            {
                ctx.Error("Endstream not found at end of stream when parsing indirect object.");
                scanner.Position = startPos; // + streamLength - Math.Min(data.Length, 100); need to be smarter than this for content without filter
                if (scanner.TryFindEndStream(startPos) && scanner.Position >= startPos)
                {
                    ctx.Error("Found endstream in contents, using repaired length.");
                    safeLength = scanner.Position - startPos;
                    streamLength = new PdfIntNumber(safeLength);
                    dict[PdfName.Length] = streamLength;
                }
                else
                {
                    safeLength = Math.Clamp(reqLength, 0, Math.Max(0, data.Length - startPos));
                }
            }
            else
            {
                safeLength = reqLength;
            }
            var contents = new PdfExistingStreamContents(source, xref.Offset + startPos, safeLength, xref.Reference.GetId());
            contents.Filters = dict.GetOptionalValue<IPdfObject>(PdfName.Filter);
            contents.DecodeParams = dict.GetOptionalValue<IPdfObject>(PdfName.DecodeParms);
            var stream = new PdfStream(dict, contents, false);

            return stream;
        }
        ctx.Error("Indirect object not followed by endobj token: " + CommonUtil.GetDataErrorInfo(data, scanner.Position));
        return obj;
    }

    internal static void UnwrapAndCopyFromSpan(this IPdfDataSource source, ParsingContext ctx, XRefEntry xref, WritingContext wtx)
    {
        if (source.Disposed) { throw new ObjectDisposedException("Attempted to get object data from disposed data source."); }
        // TODO
        // quick path if xref offsets known
        // set xref offsets
        if (source.Document.IsEncrypted)
        {
            throw new NotSupportedException("Copying raw data from encrypted PDF is not supported.");
        }
        source.GetData(ctx, xref.Offset, xref.MaxLength, out var data);
        var scanner = new Scanner(ctx, data, 0);
        scanner.SkipExpected(PdfTokenType.NumericObj);
        scanner.SkipExpected(PdfTokenType.NumericObj);
        scanner.SkipExpected(PdfTokenType.StartObj);
        CopyRawObjFromSpan(source, ctx, ref scanner, wtx);
    }

    internal static void CopyRawObjFromSpan(this IPdfDataSource source, ParsingContext ctx, ref Scanner scanner, WritingContext wtx, bool expectEndObj = true)
    {
        var objType = scanner.Peek();
        if ((int)objType > 7)
        {
            ctx.Error($"Data for indirect object was not a valid type: {objType}.");
            wtx.SerializeObject(PdfNull.Value);
            return;
        }
        var objLength = scanner.SkipObject();
        var objStart = scanner.Position - objLength;
        if (!expectEndObj)
        {
            wtx.Stream.Write(scanner.Data.Slice(objStart, objLength));
            return;
        }
        var type = scanner.Peek();
        if (type == PdfTokenType.EndObj)
        {
            wtx.Stream.Write(scanner.Data.Slice(objStart, objLength));
            return;
        }
        else if (type == PdfTokenType.StartStream)

        {
            if (objType != PdfTokenType.DictionaryStart)
            {
                ctx.Error($"Indirect object followed by startstream was {objType} instead of dictionary.");
                wtx.Stream.Write(scanner.Data.Slice(objStart, objLength));
                return;
            }

            scanner.SkipCurrent(); // startstream
            var startPos = scanner.Position;

            var dict = (PdfDictionary)ctx.GetKnownPdfItem(PdfObjectType.DictionaryObj, scanner.Data, objStart, objLength, source.Document, Eagerness.Lazy);
            if (!dict.TryGetValue<PdfNumber>(PdfName.Length, out var streamLength, errorOnMismatch: false))
            {
                ctx.Error("Pdf dictionary followed by start stream token did not contain /Length.");
                streamLength = PdfCommonNumbers.Zero;
            }

            int reqLength = streamLength;
            if (reqLength < 0 || reqLength > scanner.Data.Length - scanner.Position)
            {
                scanner.Position = scanner.Data.Length;
            }
            else
            {
                scanner.Advance(reqLength);
            }
            var eosByLength = scanner.Position;
            var endstream = scanner.Peek();
            if (endstream == PdfTokenType.EndStream)
            {
                scanner.SkipCurrent();
                wtx.Stream.Write(scanner.Data.Slice(objStart, scanner.Position - objStart));
            }
            else
            {
                ctx.Error("Endstream not found at end of stream when parsing when copying data.");
                if (endstream == PdfTokenType.EOS)
                {
                    scanner.Position = Math.Max(startPos, scanner.Data.Length - Math.Min(scanner.Data.Length, 100));
                }
                if (!scanner.TryFindEndStream(startPos))
                {
                    ctx.Error("Unable to find endstream in contents, writing provided length.");
                    // no way to repair this.. simply write existing data length
                    wtx.Stream.Write(scanner.Data.Slice(objStart, Math.Max(0, eosByLength - objStart)));
                    wtx.Stream.WriteByte((byte)'\n');
                    wtx.Stream.Write(IndirectSequences.endstream);
                    return;
                }

                ctx.Error("Found endstream in contents, using repaired length.");
                streamLength = new PdfIntNumber(scanner.Position - startPos);
                dict[PdfName.Length] = streamLength;
                var contents = new PdfByteArrayStreamContents(scanner.Data.Slice(startPos, scanner.Position - startPos).ToArray());
                var stream = new PdfStream(dict, contents);
                contents.Filters = dict.GetOptionalValue<IPdfObject>(PdfName.Filter);
                contents.DecodeParams = dict.GetOptionalValue<IPdfObject>(PdfName.DecodeParms);
                wtx.SerializeObject(stream, true);
            }
            return;
        }
        else
        {
            ctx.Error($"endobj not found after object while copying data, found: {type}");
            wtx.Stream.Write(scanner.Data.Slice(objStart, objLength));
            return;
        }
    }
}

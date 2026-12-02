using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;
using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PdfLexer.Serializers;

public class WritingContext
{
    private const int DenseWrittenCap = 1_048_576;
    private static byte[] oef = new byte[] { (byte)'%', (byte)'%', (byte)'E', (byte)'O', (byte)'F', (byte)'\n' };
    private static byte[] obj0 = Encoding.ASCII.GetBytes("0000000000 65535 f \n");

    private struct WrittenObjEntry
    {
        public long OS;
        public XRef Ref;
    }

    // objects that have been written
    private WrittenObjEntry[] _writtenDense = new WrittenObjEntry[32];
    private Dictionary<int, (long OS, XRef Ref)>? _writtenSparse;
    private int _maxObjNum;

    private readonly Action<Stream, PdfIndirectRef> _serializeRef;
    private readonly Action<Stream, PdfIndirectRef> _writeRefAsIs;

    internal int NewDocId = PdfDocument.GetNextId();
    internal Stream Stream { get; }
    internal Serializers Serializers { get; }
    internal RefTracker Tracker { get; }

    public WritingContext(Stream stream)
    {
        Stream = stream;
        Serializers = new Serializers();
        Tracker ??= new RefTracker(NewDocId, 1);
        _serializeRef = SerializeRef;
        _writeRefAsIs = Serializers.WriteRefAsIs;
    }

    internal WritingContext(Stream stream, int nextId, int docId) : this(stream)
    {
        Tracker = new RefTracker(docId, nextId);
        NewDocId = docId;
    }

    private bool IsWritten(int objNum)
    {
        if ((uint)objNum < (uint)_writtenDense.Length)
        {
            return _writtenDense[objNum].Ref.ObjectNumber != 0;
        }
        return _writtenSparse != null && _writtenSparse.ContainsKey(objNum);
    }

    private bool TryGetWritten(int objNum, out long os, out XRef xref)
    {
        if ((uint)objNum < (uint)_writtenDense.Length)
        {
            ref readonly var e = ref _writtenDense[objNum];
            if (e.Ref.ObjectNumber != 0)
            {
                os = e.OS;
                xref = e.Ref;
                return true;
            }
            os = 0;
            xref = default!;
            return false;
        }
        if (_writtenSparse != null && _writtenSparse.TryGetValue(objNum, out var pair))
        {
            os = pair.OS;
            xref = pair.Ref;
            return true;
        }
        os = 0;
        xref = default!;
        return false;
    }

    private void SetWritten(int objNum, long os, XRef xref)
    {
        Debug.Assert(xref.ObjectNumber != 0);
        if (objNum > _maxObjNum)
        {
            _maxObjNum = objNum;
        }
        if ((uint)objNum < (uint)DenseWrittenCap)
        {
            if (objNum >= _writtenDense.Length)
            {
                int newLen = _writtenDense.Length;
                while (newLen <= objNum)
                {
                    newLen = newLen >= DenseWrittenCap / 2 ? DenseWrittenCap : newLen * 2;
                }
                Array.Resize(ref _writtenDense, newLen);
            }
            _writtenDense[objNum] = new WrittenObjEntry { OS = os, Ref = xref };
        }
        else
        {
            (_writtenSparse ??= new Dictionary<int, (long, XRef)>())[objNum] = (os, xref);
        }
    }

    public void Initialize(decimal version)
    {
        Stream.Write(Encoding.ASCII.GetBytes($"%PDF-{version.ToString("0.0", CultureInfo.InvariantCulture)}"));
        Stream.WriteByte((byte)'\n');
        Stream.WriteByte((byte)'%');
        Stream.WriteByte(250);
        Stream.WriteByte(251);
        Stream.WriteByte(252);
        Stream.WriteByte(253);
        Stream.WriteByte((byte)'\n');
    }

    internal void AddSavedObject(IPdfObject obj, PdfIndirectRef xref) => Tracker.AddSavedObject(obj, xref);

    public void Complete(PdfDictionary trailer)
    {
        completing = true;

        // localize
        reused.Clear();
        Recurse(trailer, reused);

        WriteDeferred();

        var mos = _maxObjNum;

        Span<byte> headerBuf = stackalloc byte[64];
        var os = Stream.Position;
        "xref\n0 "u8.CopyTo(headerBuf);
        if (!Utf8Formatter.TryFormat(mos + 1, headerBuf.Slice(7), out var count))
        {
            throw new ApplicationException("TODO");
        }
        int hpos = 7 + count;
        headerBuf[hpos++] = (byte)'\n';
        obj0.CopyTo(headerBuf.Slice(hpos));
        Stream.Write(headerBuf.Slice(0, hpos + obj0.Length));

        Span<byte> xrefBuf = stackalloc byte[1280]; // 64 * 20 bytes
        int buffered = 0;
        var d10 = new StandardFormat('D', 10);
        var d5 = new StandardFormat('D', 5);

        for (var i = 1; i < mos + 1; i++)
        {
            var entry = xrefBuf.Slice(buffered, 20);
            if (!TryGetWritten(i, out var writtenOs, out var writtenRef))
            {
                "0000000000 00001 f \n"u8.CopyTo(entry);
            }
            else
            {
                if (!Utf8Formatter.TryFormat(writtenOs, entry, out int c10, d10) || c10 != 10)
                {
                    throw new ApplicationException("TODO");
                }
                entry[10] = (byte)' ';
                if (!Utf8Formatter.TryFormat(writtenRef.Generation, entry.Slice(11), out int c5, d5) || c5 != 5)
                {
                    throw new ApplicationException("TODO");
                }
                " n \n"u8.CopyTo(entry.Slice(16));
            }
            buffered += 20;
            if (buffered == xrefBuf.Length)
            {
                Stream.Write(xrefBuf);
                buffered = 0;
            }
        }
        if (buffered > 0)
        {
            Stream.Write(xrefBuf.Slice(0, buffered));
        }

        Stream.Write("trailer\n"u8);
        trailer["Size"] = new PdfIntNumber(mos + 1);
        Serializers.DictionarySerializer.WriteToStream(trailer, Stream, _serializeRef);
        Span<byte> tailBuf = stackalloc byte[64];
        "\nstartxref\n"u8.CopyTo(tailBuf);
        if (!Utf8Formatter.TryFormat(os, tailBuf.Slice(11), out count))
        {
            throw new ApplicationException("TODO");
        }
        int tpos = 11 + count;
        tailBuf[tpos++] = (byte)'\n';
        oef.CopyTo(tailBuf.Slice(tpos));
        Stream.Write(tailBuf.Slice(0, tpos + oef.Length));
        Tracker.Reset();
    }

    internal void SerializeRef(Stream str, PdfIndirectRef ir)
    {
        ir = Resolve(ir);
        Serializers.WriteRefAsIs(str, ir);
    }
    internal void SerializeObject(IPdfObject obj, bool writeAnyIr = false)
    {
        Serializers.SerializeObject(Stream, obj, writeAnyIr ? _writeRefAsIs : _serializeRef);
    }

    private PdfIndirectRef Resolve(PdfIndirectRef ir)
    {
        if (!Tracker.TryGetLocalRef(ir, out var result, false))
        {
            throw new ApplicationException("Attempted to write external indirect reference that had not been localized in this context: " + ir.Reference);
        }
        return result;
    }

    internal bool IsKnown(PdfIndirectRef ir) => Tracker.IsTracked(ir);

    public PdfIndirectRef Localize(PdfIndirectRef ir) => Tracker.Localize(ir);

    private HashSet<PdfIndirectRef> reused = new HashSet<PdfIndirectRef>();
    public PdfIndirectRef WriteIndirectObject(PdfIndirectRef ir)
    {
        reused.Clear();
        reused.Add(ir);
        return WriteIndirectObject(ir, reused);
    }

    internal void WriteExistingData(ParsingContext ctx, XRefEntry entry)
    {
        Debug.Assert(entry.Reference.ObjectNumber != 0);
        SetWritten(entry.Reference.ObjectNumber, Stream.Position, entry.Reference);
        WriteObjStart(entry.Reference);
        entry.CopyUnwrappedData(ctx, this);
        WriteObjEnd();
    }

    internal PdfIndirectRef WriteIndirectObject(PdfIndirectRef ir, HashSet<PdfIndirectRef> refStack)
    {
        var obj = ir.GetObject();
    Parse:
        switch (obj)
        {
            case PdfLazyObject lz:
                if (lz.HasLazyIndirect || lz.IsModified || lz.Source.Disposed)
                {
                    obj = lz.Resolve();
                    goto Parse; // sorry
                }
                break;
            case PdfStream str:
                Recurse(str.Dictionary, refStack);
                break;
            case PdfDictionary dict:
                Recurse(dict, refStack);
                break;
            case PdfArray array:
                Recurse(array, refStack);
                break;
            default:
                break;
        }
        return WriteCurrentIfNeeded();

        PdfIndirectRef WriteCurrentIfNeeded()
        {
            var local = Localize(ir);

            if (TryGetWritten(local.Reference.ObjectNumber, out _, out var infoRef))
            {
                if (infoRef.Generation == local.Reference.Generation)
                {
                    return local;
                }
                else if (infoRef.Generation > local.Reference.Generation)
                {
                    local.Reference = infoRef;
                    return local;
                }
                // existing less than current, break through and overwrite
            }
            if (obj.Type == PdfObjectType.NullObj) { return local; }
            if (local.DeferWriting && !completing)
            {
                if (!deferred.Contains(obj))
                {
                    deferredObjects.Add((obj, local));
                    deferred.Add(obj);
                }
                return local;
            }
            SetWritten(local.Reference.ObjectNumber, Stream.Position, local.Reference);
            WriteObjStart(local.Reference);
            SerializeObject(obj);
            WriteObjEnd();
            return local;
        }
    }


    private void HandleSingle(IPdfObject obj, HashSet<PdfIndirectRef> refStack)
    {
        var toCheck = obj;
        if (obj.IsLazy)
        {
            var lz = (PdfLazyObject)obj;
            if (lz.HasLazyIndirect || lz.IsModified || lz.Source.Disposed)
            {
                toCheck = lz.Resolve();
            }
            else
            {
                return;
            }
        }
        switch (toCheck.Type)
        {
            case PdfObjectType.DictionaryObj:
                Recurse((PdfDictionary)toCheck, refStack);
                return;
            case PdfObjectType.ArrayObj:
                Recurse((PdfArray)toCheck, refStack);
                return;
            case PdfObjectType.IndirectRefObj:
                HandleNestedIndirect((PdfIndirectRef)toCheck);
                return;
        }

        void HandleNestedIndirect(PdfIndirectRef nir)
        {
            if (Tracker.TryGetLocalRef(nir, out var lr, true) && IsWritten(lr.Reference.ObjectNumber))
            {
                return;
            }

            if (refStack.Contains(nir))
            {
                Localize(nir); // we've hit this reference before but this occurence may not be localized
                return;
            }

            refStack.Add(nir);
            WriteIndirectObject(nir, refStack);
        }
    }

    private void Recurse(PdfDictionary obj, HashSet<PdfIndirectRef> refStack)
    {
        foreach (var item in obj.Values)
        {
            Debug.Assert(item != null);
            HandleSingle(item, refStack);
        }
    }

    private void Recurse(PdfArray arr, HashSet<PdfIndirectRef> refStack)
    {
        for (var i = 0; i < arr.Count; i++)
        {
            Debug.Assert(arr[i] != null);
            HandleSingle(arr[i], refStack);
        }
    }

    private bool completing = false;
    private List<(IPdfObject obj, PdfIndirectRef iref)> deferredObjects = new List<(IPdfObject obj, PdfIndirectRef iref)>();
    private HashSet<IPdfObject> deferred = new HashSet<IPdfObject>();
    private void WriteDeferred()
    {
        foreach (var (obj, local) in deferredObjects)
        {
            if (IsWritten(local.Reference.ObjectNumber))
            {
                continue;
            }
            SetWritten(local.Reference.ObjectNumber, Stream.Position, local.Reference);
            WriteObjStart(local.Reference);
            SerializeObject(obj);
            WriteObjEnd();
        }
    }

    private void WriteObjStart(XRef xref)
    {
        Debug.Assert(xref.ObjectNumber != 0);
        Span<byte> buf = stackalloc byte[40];
        if (!Utf8Formatter.TryFormat(xref.ObjectNumber, buf, out var written))
        {
            throw new ApplicationException("Unable for write Object number integer: " + xref);
        }
        buf[written++] = (byte)' ';
        if (!Utf8Formatter.TryFormat(xref.Generation, buf.Slice(written), out var genWritten))
        {
            throw new ApplicationException("Unable for write generation integer: " + xref);
        }
        written += genWritten;
        " obj\n"u8.CopyTo(buf.Slice(written));
        Stream.Write(buf.Slice(0, written + 5));
    }
    private void WriteObjEnd()
    {
        Stream.Write("\nendobj\n"u8);
    }
}

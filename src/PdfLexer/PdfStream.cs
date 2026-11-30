using PdfLexer.Content;
using PdfLexer.IO;
using PdfLexer.Parsers.Structure;
using System.Buffers;

namespace PdfLexer;

/// <summary>
/// Pdf stream object
/// </summary>
public class PdfStream : PdfObject
{
    public PdfStream()
    {
        Dictionary = new PdfDictionary();
        _contents = PdfStreamContents.Empty;
        streamModified = true;
    }

    public PdfStream(PdfStreamContents contents)
    {
        Dictionary = new PdfDictionary();
        _contents = contents;
        contents.UpdateStreamDictionary(Dictionary);
        streamModified = true;
    }

    public PdfStream(PdfDictionary dictionary, PdfStreamContents contents)
    {
        Dictionary = dictionary;
        _contents = contents;
        contents.UpdateStreamDictionary(Dictionary);
        streamModified = true;
    }

    internal PdfStream(PdfDictionary dictionary, PdfStreamContents contents, bool modified)
    {
        Dictionary = dictionary;
        _contents = contents;
        if (modified)
        {
            contents.UpdateStreamDictionary(Dictionary);
        }
        streamModified = modified;
    }
    /// <summary>
    /// Dictionary portion of the Stream object.
    /// </summary>
    public PdfDictionary Dictionary { get; }
    /// <summary>
    /// Stream portion of the Pdf Object
    /// </summary>
    public PdfStreamContents Contents
    {
        get => _contents;
        set
        {
            streamModified = true;
            value.UpdateStreamDictionary(Dictionary);
            _contents = value;
        }
    }
    internal bool streamModified { get; set; }
    internal PdfStreamContents _contents { get; set; }
    public override PdfObjectType Type => PdfObjectType.StreamObj;
    public override bool IsModified => Dictionary.IsModified || streamModified;

    // /Length required
    // /Filter /DecodeParms -> if filters
    // /F, /FFilter, /FDecodeParms -> external file

    /// <summary>
    /// clones stream / dict shallow
    /// </summary>
    /// <returns></returns>
    public PdfStream CloneShallow()
    {
        return new PdfStream(Dictionary.CloneShallow(), _contents);
    }
}

/// <summary>
/// Contents of a Pdf stream.
/// </summary>
public abstract class PdfStreamContents
{
    public static PdfStreamContents Empty { get; } = new PdfByteArrayStreamContents(Array.Empty<byte>());
    /// <summary>
    /// Designates if contents are encrypted
    /// </summary>
    public virtual bool IsEncrypted { get; } = false;
    internal virtual ulong ObjectId => 0;
    /// <summary>
    /// Reads data of the stream.
    /// </summary>
    /// <param name="destination"></param>
    public abstract Stream GetEncodedData();
    /// <summary>
    /// Copies contents to the provided stream.
    /// </summary>
    /// <param name="destination"></param>
    public abstract void CopyEncodedData(Stream destination);
    /// <summary>
    /// Length of the stream (compressed, if applicable).
    /// </summary>
    public abstract int Length { get; }
    /// <summary>
    /// Filter entry for Dict.
    /// </summary>
    internal IPdfObject? Filters { get; set; }
    /// <summary>
    /// DecodeParms entry for Dict.
    /// </summary>
    internal IPdfObject? DecodeParams { get; set; }
    /// <summary>
    /// Decoded data cache
    /// </summary>
    internal byte[]? DecodedData { get; private set; }

    internal IPdfDataSource? Source { get; set; }
    /// <summary>
    /// Updates the stream dictionary with this streams filter information
    /// </summary>
    /// <param name="dict"></param>
    internal virtual void UpdateStreamDictionary(PdfDictionary dict)
    {
        IPdfObject? dcp = null;
        dict.TryGetValue(PdfName.DecodeParms, out dcp);
        IPdfObject? fv = null;
        dict.TryGetValue(PdfName.Filter, out fv);
        IPdfObject? fl = null;
        dict.TryGetValue(PdfName.Length, out fl);

        if (DecodeParams != dcp || Filters != fv || Length != (fl?.GetAs<PdfNumber>() ?? 0)
            || (fl == null && Length == 0)
            )
        {
            if (DecodeParams != null)
            {
                dict[PdfName.DecodeParms] = DecodeParams;
            }
            else if (dcp != null)
            {
                dict.Remove(PdfName.DecodeParms);
            }

            if (Filters != null)
            {
                dict[PdfName.Filter] = Filters;
            }
            else if (fv != null)
            {
                dict.Remove(PdfName.Filter);
            }
            dict[PdfName.Length] = new PdfIntNumber(Length);
        }
    }

    public DecodedStreamContents GetDecodedBuffer() => GetDecodedBuffer(true);

    /// <summary>
    /// Gets the decoded data for this stream.
    /// </summary>
    /// <param name="ctx"></param>
    /// <returns></returns>
    internal DecodedStreamContents GetDecodedBuffer(bool cache = false)
    {
        if (cache && StreamContentsCache.StaticCache.Value != null)
        {
            return StreamContentsCache.StaticCache.Value.GetOrDecodeBuffer(this);
        }
        if (DecodedData != null)
        {
            return new ArrayContents(DecodedData);
        }

        if (Length == 0 && Filters == null && !(Source?.IsEncrypted ?? false) && this is not PdfXRefStreamContents)
        {
            return new ArrayContents(Array.Empty<byte>());
        }

        // TODO make this smarter
        var size = (int)Math.Min(1_048_000L, Math.Max(256L, (long)Math.Max(0, Length) * 15L));
        var rented = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            using var str = GetDecodedStream();
            var l = str.Fill(rented);
            if (l == 0)
            {
                ArrayPool<byte>.Shared.Return(rented);
                rented = null!;
                return new ArrayContents(Array.Empty<byte>());
            }
            if (l == rented.Length)
            {
                // slow fallback
                using var ms = new MemoryStream();
                str.CopyTo(ms);
                var totalLength = checked(l + (int)ms.Length);
                var second = ArrayPool<byte>.Shared.Rent(totalLength);
                try
                {
                    Buffer.BlockCopy(rented, 0, second, 0, rented.Length);
                    ms.Position = 0;
                    ms.TryFillArray(second, (int)ms.Length, l);
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(second);
                    throw;
                }
                ArrayPool<byte>.Shared.Return(rented);
                rented = null!;
                return new RentedArrayContents(second, totalLength);
            }
            var result = new RentedArrayContents(rented, l);
            rented = null!;
            return result;
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }


    /// <summary>
    /// Gets the decoded data for this stream.
    /// </summary>
    /// <param name="ctx"></param>
    /// <returns></returns>
    public byte[] GetDecodedData()
    {
        if (DecodedData != null)
        {
            return DecodedData;
        }
        using var stream = GetDecodedStream();
        if (stream is MemoryStream ms)
        {
            DecodedData = ms.ToArray();
        }
        else
        {
            if (stream.CanSeek)
            {
                DecodedData = new byte[stream.Length];
                FillData(stream);
            }
            else
            {
                // don't know length, have to copy
                using var copy = ParsingContext.Current?.GetTemporaryStream() ?? new MemoryStream();
                stream.CopyTo(copy);
                DecodedData = new byte[copy.Length];
                copy.Seek(0, SeekOrigin.Begin);
                FillData(copy);
            }
        }

        return DecodedData;

        void FillData(Stream str)
        {
            int pos = 0;
            int read;
            while ((read = str.Read(DecodedData, pos, (int)str.Length - pos)) > 0)
            {
                pos += read;
            }
        }
    }
    /// <summary>
    /// Gets the decoded data as a stream.
    /// </summary>
    /// <param name="ctx"></param>
    /// <returns></returns>
    public Stream GetDecodedStream()
    {
        var ctx = ParsingContext.Current;
        if (DecodedData != null)
        {
            return new MemoryStream(DecodedData);
        }

        var obj = Filters?.Resolve();
        var parms = DecodeParams?.Resolve();
        var source = GetEncodedData();
        try
        {
            if (obj == null || obj.Type == PdfObjectType.NullObj)
            {
                if (Source?.IsEncrypted ?? false)
                {
                    source = Source.Document.Decryption.Decrypt(ctx, ObjectId, Encryption.CryptoType.Streams, source);
                }
                return source;
            }

            if (obj.Type == PdfObjectType.ArrayObj)
            {
                var arr = obj.GetAs<PdfArray>();

                // decrypt only if no crypt filter
                if (!arr.Any(x => x.GetAsOrNull<PdfName>() == "Crypt"))
                {
                    if (Source?.IsEncrypted ?? false)
                    {
                        source = Source.Document.Decryption.Decrypt(ctx, ObjectId, Encryption.CryptoType.Streams, source);
                    }
                }

                PdfArray? parmArray = null;
                PdfDictionary? singleParmDict = null;
                if (parms != null && parms.Type != PdfObjectType.NullObj)
                {
                    if (parms.Type == PdfObjectType.ArrayObj)
                    {
                        parmArray = parms.GetAs<PdfArray>();
                    }
                    else if (parms.Type == PdfObjectType.DictionaryObj)
                    {
                        singleParmDict = parms.GetAs<PdfDictionary>();
                    }
                }

                for (var i = 0; i < arr.Count; i++)
                {
                    var filter = arr[i].GetAs<PdfName>();
                    var dictObj = parmArray != null && parmArray.Count > i
                        ? parmArray[i]?.Resolve()
                        : (i == 0 ? singleParmDict : null);
                    var dict = dictObj?.Type == PdfObjectType.DictionaryObj
                        ? dictObj.GetAs<PdfDictionary>()
                        : null;
                    source = DecodeSingle(filter, source, dict);
                }
                return source;
            }
            else
            {
                var filter = obj.GetAs<PdfName>();
                if (filter != "Crypt" && (Source?.IsEncrypted ?? false))
                {
                    source = Source.Document.Decryption.Decrypt(ctx, ObjectId, Encryption.CryptoType.Streams, source);
                }

                PdfDictionary? currentParms = null;
                if (parms != null && parms.Type != PdfObjectType.NullObj)
                {
                    if (parms.Type == PdfObjectType.DictionaryObj)
                    {
                        currentParms = parms.GetAs<PdfDictionary>();
                    }
                    else if (parms.Type == PdfObjectType.ArrayObj)
                    {
                        var arr = parms.GetAs<PdfArray>();
                        if (arr.Count > 0)
                        {
                            var first = arr[0]?.Resolve();
                            if (first?.Type == PdfObjectType.DictionaryObj)
                            {
                                currentParms = first.GetAs<PdfDictionary>();
                            }
                        }
                    }
                }
                return DecodeSingle(filter, source, currentParms ?? new PdfDictionary());
            }
        }
        catch
        {
            source.Dispose();
            throw;
        }

        Stream DecodeSingle(PdfName filterName, Stream input, PdfDictionary? decodeParams)
        {
            var decode = ParsingContext.GetDecoder(filterName, Source?.Document);
            if (decode is Filters.CryptFilter cf)
            {
                return cf.Decode(input, decodeParams, ObjectId, ctx ?? ParsingContext.Current);
            }
            if (ctx != null)
            {
                return decode.Decode(input, decodeParams, ctx.Error);
            }
            else
            {
                return decode.Decode(input, decodeParams);
            }
        }
    }
}

/// <summary>
/// Contents of a Pdf stream.
/// </summary>
internal class PdfExistingStreamContents : PdfStreamContents
{
    public override bool IsEncrypted => Source!.IsEncrypted;
    internal override ulong ObjectId => ObjectNumber;
    internal long Offset { get; }
    internal ulong ObjectNumber { get; }
    public PdfExistingStreamContents(IPdfDataSource source, long offset, int length, ulong objectNumber)
    {
        Source = source;
        Offset = offset;
        Length = length;
        ObjectNumber = objectNumber;
    }

    public override int Length { get; }
    /// <summary>
    /// Copies contents to the provided stream.
    /// </summary>
    /// <param name="destination"></param>
    public override void CopyEncodedData(Stream destination)
    {
        if (Source!.IsEncrypted)
        {
            throw new NotSupportedException("Pdf encryption is not supported for copying.");
        }
        Source.CopyData(Offset, Length, destination);
    }

    public override Stream GetEncodedData()
    {
        return Source!.GetDataAsStream(ParsingContext.Current, Offset, Length);
    }
}

/// <summary>
/// Contents of a Pdf stream.
/// </summary>
internal class PdfXRefStreamContents : PdfStreamContents
{
    public override bool IsEncrypted => Source?.IsEncrypted ?? false;
    internal override ulong ObjectId => XRef.Reference.GetId();
    internal XRefEntry XRef { get; }
    public PdfXRefStreamContents(IPdfDataSource source, XRefEntry xref, int predictedLength)
    {
        Source = source;
        XRef = xref;
        Length = predictedLength;
    }

    public override int Length { get; }
    /// <summary>
    /// Copies contents to the provided stream.
    /// </summary>
    /// <param name="destination"></param>
    public override void CopyEncodedData(Stream destination)
    {
        if (Source!.IsEncrypted)
        {
            throw new NotSupportedException("Pdf encryption is not supported.");
        }
        using var str = ParsingContext.Current.GetStreamOfContents(XRef, CommonUtil.GetFirstFilterFromList(Filters), Length);
        str.CopyTo(destination);
    }

    public override Stream GetEncodedData()
    {
        return ParsingContext.Current.GetStreamOfContents(XRef, CommonUtil.GetFirstFilterFromList(Filters), Length);
    }
}

/// <summary>
/// Contents of a Pdf stream.
/// </summary>
public class PdfByteArrayStreamContents : PdfStreamContents
{
    public byte[] Contents;
    public PdfByteArrayStreamContents(byte[] contents)
    {
        Contents = contents;
    }

    public PdfByteArrayStreamContents(byte[] contents, PdfName filter, PdfDictionary? decodeParams)
    {
        Contents = contents;
        Filters = new PdfArray { filter };
        if (decodeParams != null)
        {
            DecodeParams = new PdfArray { decodeParams };
        }
    }

    /// <summary>
    /// Length of the stream (compressed, if applicable).
    /// </summary>
    public override int Length => Contents?.Length ?? 0;

    /// <summary>
    /// Copies contents to the provided stream.
    /// </summary>
    /// <param name="destination"></param>
    public override void CopyEncodedData(Stream destination)
    {
        destination.Write(Contents);
    }

    public override Stream GetEncodedData() => new MemoryStream(Contents);
}

/// <summary>
/// Contents of a Pdf stream represented by an external file.
/// TODO
/// </summary>
public class PdfFileStreamContents : PdfStreamContents
{
    internal IPdfObject Specification;
    public PdfFileStreamContents(IPdfObject specification)
    {
        Specification = specification;
    }

    /// <summary>
    /// Length of the stream (compressed, if applicable).
    /// </summary>
    public override int Length => 0;

    /// <summary>
    /// Copies contents to the provided stream.
    /// </summary>
    /// <param name="destination"></param>
    public override void CopyEncodedData(Stream destination)
    {
        throw new NotImplementedException();
    }

    public override Stream GetEncodedData() => throw new NotImplementedException();
}

public abstract class DecodedStreamContents : IDisposable
{
    public abstract ReadOnlySpan<byte> GetData();
    public virtual bool TryGetLexInfo(ParsingContext ctx, [NotNullWhen(true)] out RentedStreamLexInfo? contents) { contents = null; return false; }
    public void Dispose()
    {
        Users -= 1;
        if (Users > 0)
        {
            return;
        }
        DisposeFinal();
    }
    internal int Users = 0;
    public ContentStreamScanner GetScanner(ParsingContext ctx)
    {
        if (TryGetLexInfo(ctx, out var cached))
        {
            return new ContentStreamScanner(ctx, GetData(), cached);
        }
        //var data = GetData();
        //var li = RentedStreamLexInfo.Create(ctx, data);
        return new ContentStreamScanner(ctx, GetData());
    }

    public abstract void DisposeFinal();
}

internal class RentedArrayContents : DecodedStreamContents
{
    private byte[] _data;
    private int _length;
    private RentedStreamLexInfo? _cached;

    public RentedArrayContents(byte[] data, int length)
    {
        _data = data;
        _length = length;
    }
    public override void DisposeFinal()
    {
        if (_data != null)
        {
            ArrayPool<byte>.Shared.Return(_data);
        }
        _data = null!;
        if (_cached != null)
        {
            _cached.Dispose();
        }
        _cached = null;
    }

    public override bool TryGetLexInfo(ParsingContext ctx, [NotNullWhen(true)] out RentedStreamLexInfo? contents)
    {
        if (_cached != null) { contents = _cached; return true; }
        var data = GetData();
        var span = ContentStreamScanner.FillListWithLexedItems(ctx, data, out var arr);
        _cached = new RentedStreamLexInfo(arr, span.Length);
        contents = _cached;
        return true;
    }

    public override ReadOnlySpan<byte> GetData()
    {
        if (_data == null) { throw new ObjectDisposedException("GetData() called on disposed DecodedStreamContents."); }
        ReadOnlySpan<byte> spanned = _data;
        return spanned.Slice(0, _length);
    }
}

internal class ArrayContents : DecodedStreamContents
{
    private byte[] _data;
    private RentedStreamLexInfo? _cached;

    public ArrayContents(byte[] data)
    {
        _data = data;
    }
    public override void DisposeFinal()
    {
        _data = null!;
        _cached?.Dispose();
        _cached = null;
    }

    public override bool TryGetLexInfo(ParsingContext ctx, [NotNullWhen(true)] out RentedStreamLexInfo? contents)
    {
        if (_cached != null) { contents = _cached; return true; }
        var data = GetData();
        var span = ContentStreamScanner.FillListWithLexedItems(ctx, data, out var arr);
        _cached = new RentedStreamLexInfo(arr, span.Length);
        contents = _cached;
        return true;
    }

    public override ReadOnlySpan<byte> GetData()
    {
        if (_data == null) { throw new ObjectDisposedException("GetData() called on disposed DecodedStreamContents."); }
        return _data;
    }
}

public class StreamContentsCache : IStreamContentsCache
{
    internal static AsyncLocal<IStreamContentsCache?> StaticCache = new AsyncLocal<IStreamContentsCache?>();
    private Dictionary<PdfStreamContents, DecodedStreamContents> cache = new();
    public StreamContentsCache()
    {
        StaticCache.Value = this;
    }

    public DecodedStreamContents GetOrDecodeBuffer(PdfStreamContents stream)
    {
        if (cache.TryGetValue(stream, out var decoded))
        {
            decoded.Users += 1;
            return decoded;
        }

        var buffer = stream.GetDecodedBuffer(false);
        cache[stream] = buffer;
        buffer.Users = 2; // cache and requestor
        return buffer;
    }

    public void Clear()
    {
        Dispose();
    }

    public void Dispose()
    {
        foreach (var item in cache.Values)
        {
            item.Dispose();
        }
        cache.Clear();
        if (ReferenceEquals(StaticCache.Value, this))
        {
            StaticCache.Value = null;
        }
    }
}

public interface IStreamContentsCache : IDisposable
{
    DecodedStreamContents GetOrDecodeBuffer(PdfStreamContents stream);
}
public class StreamUsageBasedCache : IStreamContentsCache
{
    private Dictionary<PdfStreamContents, TrackedContents> cache = new();
    private DateTime LastCleaned;
    public StreamUsageBasedCache()
    {
        LastCleaned = DateTime.UtcNow;
        StreamContentsCache.StaticCache.Value = this;
    }

    public DecodedStreamContents GetOrDecodeBuffer(PdfStreamContents stream)
    {
        if (cache.TryGetValue(stream, out var usage))
        {
            usage.Contents.Users += 1;
            usage.LastRead = DateTime.UtcNow;
            return usage.Contents;
        }

        var buffer = stream.GetDecodedBuffer(false);
        cache[stream] = new TrackedContents(buffer);
        buffer.Users = 2; // cache and requestor
        return buffer;
    }

    /// <summary>
    /// Clears cached stream contents that have not been accessed
    /// since the last time CleanUsused() was called.
    /// </summary>
    public void CleanUnused()
    {
        var toRemove = new List<KeyValuePair<PdfStreamContents, TrackedContents>>();
        foreach (var kvp in cache)
        {
            if (kvp.Value.LastRead < LastCleaned)
            {
                toRemove.Add(kvp);
            }
        }
        foreach (var kvp in toRemove)
        {
            cache.Remove(kvp.Key);
            kvp.Value.Contents.Dispose();
        }
        LastCleaned = DateTime.UtcNow;
    }

    public void Clear()
    {
        Dispose();
    }

    public void Dispose()
    {
        foreach (var item in cache.Values)
        {
            item.Contents.Dispose();
        }
        cache.Clear();
        if (StreamContentsCache.StaticCache.Value == this)
        {
            StreamContentsCache.StaticCache.Value = null;
        }
    }

    class TrackedContents
    {
        public TrackedContents(DecodedStreamContents contents)
        {
            Contents = contents;
            LastRead = DateTime.UtcNow; ;
        }
        public DateTime LastRead { get; set; }
        public DecodedStreamContents Contents { get; set; }
    }

}

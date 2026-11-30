namespace PdfLexer.Filters;

internal class CryptFilter : IDecoder
{
    private PdfDocument _doc;

    public CryptFilter(PdfDocument doc)
    {
        _doc = doc;
    }
    public Stream Decode(Stream stream, PdfDictionary? filterParams)
    {
        var ctx = ParsingContext.Current;
        return Decode(stream, filterParams, ctx.CurrentReference, ctx);
    }

    internal Stream Decode(Stream stream, PdfDictionary? filterParams, ulong objectId, ParsingContext ctx)
    {
        return _doc.Decryption.DecryptCryptStream(ctx, objectId, filterParams, stream);
    }
        
    
}

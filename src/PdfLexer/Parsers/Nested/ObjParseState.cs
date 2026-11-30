namespace PdfLexer.Parsers.Nested;

internal enum ParseState
{
    None,
    ReadArray,
    ReadDict
}

internal struct ObjParseState
{
    public ParseState State { get; set; }
    public PdfName CurrentKey { get; set; }
    public PdfDictionary Dict { get; set; }
    public PdfArray Array { get; set; }
    public List<IPdfObject> Bag { get; set; }

    public bool IsParsing()
    {
        return State != ParseState.None;
    }

    public PdfArray GetArrayFromBag(PdfDocument? doc)
    {
        var arr = new PdfArray(new List<IPdfObject>(Bag.Count));
        for (var i=0;i<Bag.Count;i++)
        {
            var item = Bag[i];
            if ((item is PdfIntNumber || item is PdfLongNumber)
                && i + 2 < Bag.Count
                && Bag[i+1] is PdfIntNumber num2
                && Bag[i+2] is IndirectRefToken)
            {
                if (doc == null) { throw new PdfLexerException("Indirect reference found without source doc."); }
                long objNum = item is PdfIntNumber i1 ? i1.Value : ((PdfLongNumber)item).Value;
                arr.Add(new ExistingIndirectRef(doc, objNum, num2.Value));
                i+=2;
            } else
            {
                arr.Add(item);
            }
        }
        arr.ArrayModified = false;
        return arr;
    }

    public PdfDictionary GetDictionaryFromBag(ParsingContext ctx, PdfDocument? doc)
    {
        var dict = new PdfDictionary(Bag.Count / 2);
        bool key = true;
        PdfName? name = null;
        for (var i=0;i<Bag.Count;i++)
        {
            var item = Bag[i];
            if (key)
            {
                if (item is PdfName nm)
                {
                    name = nm;
                } else
                {
                    var typeDesc = item is IndirectRefToken ? "R" : item.Type.ToString();
                    ctx.Error($"Pdf dictionary was malformed, expected PdfName for key, got {typeDesc}");
                    continue;
                }
            } else if (name != null)
            {
                if ((item is PdfIntNumber || item is PdfLongNumber)
                    && i + 2 < Bag.Count
                    && Bag[i+1] is PdfIntNumber num2
                    && Bag[i+2] is IndirectRefToken)
                {

                    if (doc == null) { throw new PdfLexerException("Indirect reference found without source doc."); }
                    long objNum = item is PdfIntNumber i1 ? i1.Value : ((PdfLongNumber)item).Value;
                    dict[name] = new ExistingIndirectRef(doc, objNum, num2.Value);
                    i+=2;
                } else
                {
                    dict[name] = item;
                }
                
            }
            key = !key;
        }
        dict.DictionaryModified = false;
        return dict;
    }
}

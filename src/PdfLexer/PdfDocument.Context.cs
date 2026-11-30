using PdfLexer.Encryption;
using PdfLexer.Filters;
using PdfLexer.IO;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;
using System.Runtime.CompilerServices;

namespace PdfLexer;

internal class ObjLocation
{
    public XRef Reference { get; set; }
    public long Location { get; set; }
    public PdfObjectType ObjType { get; set; }
}

public sealed partial class PdfDocument
{
    internal string? OwnerPass { get; set; }
    internal string? UserPass { get; set; }
    internal Dictionary<ulong, WeakReference<IPdfObject>> IndirectCache = new Dictionary<ulong, WeakReference<IPdfObject>>();
    internal ConditionalWeakTable<IPdfObject, XRefEntry> IndirectLookup = new ConditionalWeakTable<IPdfObject, XRefEntry>();
    internal Dictionary<int, IPdfDataSource> LoadedStreams = new Dictionary<int, IPdfDataSource>();
    internal Dictionary<ulong, XRefEntry> XRefs = null!;
    internal bool IsEncrypted { get; set; } = false;
    internal bool ForceEager { get; set; } = false;
    internal IDecryptionHandler Decryption { get; private set; }
    internal List<IDisposable> disposables = new List<IDisposable>();
    internal List<ObjLocation>? searchedXRefs;

    public IPdfDataSource MainDocSource { get; private set; }

    internal CryptFilter CryptFilter { get; }

    public XRef? GetXRef(IPdfObject obj)
    {
        if (IndirectLookup.TryGetValue(obj, out var xr))
        {
            return xr.Reference;
        }
        return null;
    }

    internal void Initialize(ParsingContext ctx, IPdfDataSource pdf)
    {
        MainDocSource = pdf;
        disposables.Add(MainDocSource);
        var (xr, tr) = ctx.XRefParser.LoadCrossReferences(pdf);
        XRefs = xr;
        Trailer = tr ?? new PdfDictionary();
        if (IsEncrypted)
        {
            IsEncrypted = false; // encryption handlers set encrypted true again when setup completed
            ForceEager = true;
            var enc = tr!.Get<PdfDictionary>(PdfName.Encrypt); // not null if set encrypt true;
            if (enc != null)
            {
                var filter = enc.Get<PdfName>(PdfName.Filter);
                switch (filter?.Value)
                {
                    case "Standard":
                    case null:
                        Decryption = new StandardEncryption(this, tr ?? new PdfDictionary());
                        break;
                    default:
                        throw new PdfLexerException($"Encryption of type {filter.Value} is not supported.");
                }
            }
        }

        // TODO clean doc id during parsing up
        // foreach (var item in Trailer.Values)
        // {
        //     if (item.Type == PdfObjectType.IndirectRefObj)
        //     {
        //         var eir = (ExistingIndirectRef)item;
        //         eir.SourceId = DocumentId;
        //     }
        // }

        var cat = Trailer.GetOptionalValue<PdfDictionary>(PdfName.Root);
        if (cat == null ||
            (cat.GetOptionalValue<PdfName>(PdfName.TypeName) != PdfName.Catalog && !cat.ContainsKey(PdfName.Pages)))
        {

            using var repairStream = MainDocSource.GetStream(ctx, 0);
            var matched = StructuralRepairs.RepairFindLastMatching(ctx, repairStream, PdfTokenType.DictionaryStart, x =>
            {
                if (x.Type != PdfObjectType.DictionaryObj)
                {
                    return false;
                }
                var dict = x.GetAs<PdfDictionary>();
                if (dict.GetOptionalValue<PdfName>(PdfName.TypeName)?.Value == PdfName.Catalog.Value)
                {
                    return true;
                }
                return false;
            })?.GetAs<PdfDictionary>();
            if (matched != null && cat == null)
            {
                cat = matched;
            }
            else if (matched != null && matched.ContainsKey(PdfName.Pages))
            {
                cat = matched;
            }
        }
        Catalog = cat ?? new PdfDictionary();

        var v = ctx.GetHeaderVersion(MainDocSource);
        if (v >= 1.4m && cat != null)
        {
            var ver = cat.Get<PdfName>(PdfName.Version);
            if (ver != null)
            {
                if (decimal.TryParse(ver.Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var cv))
                {
                    v = cv;
                }
            }
        }

        var pagesRef = cat?.GetOptionalValue<PdfDictionary>(PdfName.Pages);
        Pages = new();
        if (ctx.Options.LoadPageTree && pagesRef != null)
        {
            foreach (var pg in CommonUtil.EnumeratePageTree(pagesRef))
            {
                pg.SourceVersion = v;
                Pages.Add(pg);
            }
        }
        PdfVersion = v ?? 1.5m;
    }
}

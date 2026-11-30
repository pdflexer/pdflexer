using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using PdfLexer.DOM;

#if NET6_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace PdfLexer;

internal static class CommonUtil
{

    internal static byte[] Terminators = new byte[16] { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20,
        (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%' };

    internal static byte[] WhiteSpaces = new byte[6] { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20 };

    internal static byte[] EOLs = new byte[2] { (byte)'\r', (byte)'\n' };

    // internal static byte[] numeric = new byte[13] { (byte)'0', (byte)'1', (byte)'2', (byte)'3', (byte)'4', (byte)'5', (byte)'6',
    // (byte)'7', (byte)'8', (byte)'9', (byte)'.', (byte)'-', (byte)'+'};
    internal static byte[] ints = new byte[12] { (byte)'0', (byte)'1', (byte)'2', (byte)'3', (byte)'4', (byte)'5', (byte)'6',
     (byte)'7', (byte)'8', (byte)'9', (byte)'-', (byte)'+'};
    // special characters that allow us to stop scanning and confirm the token is a numeric
    // internal static byte[] numTers = new byte[11] { (byte)'.',
    //     (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%' };
    public static bool IsWhiteSpace(ReadOnlySpan<char> chars, int location)
    {
        var c = chars[location];
        return c == 0x00
               || c == 0x09
               || c == 0x0A
               || c == 0x0C
               || c == 0x0D
               || c == 0x20;
    }

    public static void FillArray(this Stream stream, byte[] array, int requiredBytes = -1)
    {
        if (!TryFillArray(stream, array, requiredBytes))
        {
            throw new PdfLexerException("unable to fill array from stream");
        }
    }

    public static int Fill(this Stream stream, byte[] array)
    {
        var l = array.Length;
        int total = 0;
        int read;
        while ((read = stream.Read(array, total, l - total)) > 0)
        {
            total += read;
        }
        return total;
    }

    public static bool TryFillArray(this Stream stream, byte[] array, int requiredBytes = -1, int offset=0)
    {
        if (requiredBytes < 0) { requiredBytes = array.Length-offset; }
        int total = offset;
        int read;
        while ((read = stream.Read(array, total, requiredBytes - total+offset)) > 0)
        {
            total += read;
        }
        if (total != requiredBytes + offset)
        {
            // for (var i=total; i < requiredBytes; i++)
            // {
            //     array[i] = 0;
            // }
            return false;
        }
        return true;
    }

    public static bool IsWhiteSpace(byte b)
    {
        return b == 0x00
               || b == 0x09
               || b == 0x0A
               || b == 0x0C
               || b == 0x0D
               || b == 0x20;
    }

    public static bool IsNonBinary(byte b)
    {
        return (b < 123 && b > 31)
               || b == 0x00
               || b == 0x00
               || b == 0x0A
               || b == 0x0C
               || b == 0x0D
               || b == 0x20;
    }

    public static PdfName? GetFirstFilter(PdfDictionary streamDict)
    {
        PdfName? filterName = null;
        var filter = streamDict.Get(PdfName.Filter);
        switch (filter)
        {
            case PdfArray arr:
                filterName = arr.FirstOrDefault()?.GetAs<PdfName>();
                break;
            case PdfName nm:
                filterName = nm;
                break;
        }
        return filterName;
    }

    public static PdfName? GetFirstFilterFromList(IPdfObject? filters)
    {
        if (filters == null) { return null; }
        PdfName? filterName = null;
        switch (filters)
        {
            case PdfArray arr:
                filterName = arr.FirstOrDefault()?.GetAs<PdfName>();
                break;
            case PdfName nm:
                filterName = nm;
                break;
        }
        return filterName;
    }

    public static PdfPage RecursePage(PdfPage obj)
    {
        obj = obj.NativeObject.CloneShallow();
        obj.Parent = null;
        RecursiveLoad(obj.NativeObject);
        return obj;
    }
    public static void RecursiveLoad(IPdfObject obj) => RecursiveLoad(obj, new HashSet<object>(ReferenceEqualityComparer.Instance), 0, Math.Max(1, ParsingContext.Current.Options.MaxNestingDepth));
    internal static void RecursiveLoad(IPdfObject obj, HashSet<object> refStack, int depth = 0, int maxDepth = 128)
    {
        var stack = new Stack<IPdfObject>();
        stack.Push(obj);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            if (current is PdfIndirectRef ir)
            {
                if (!refStack.Add(ir))
                {
                    continue;
                }
                current = ir.GetObject();
            }

            if (current is PdfLazyObject lz)
            {
                if (!refStack.Add(lz))
                {
                    continue;
                }
                current = lz.Resolve();
            }

            if (refStack.Contains(current))
            {
                continue;
            }

            switch (current)
            {
                case PdfStream str:
                    {
                        refStack.Add(current);
                        stack.Push(str.Dictionary);
                        var ms = new MemoryStream();
                        using var data = str.Contents.GetEncodedData();
                        data.CopyTo(ms);
                        var f = str.Contents.Filters;
                        var fp = str.Contents.DecodeParams;
                        var newContents = new PdfByteArrayStreamContents(ms.ToArray());
                        newContents.Filters = f;
                        newContents.DecodeParams = fp;
                        str.Contents = newContents;
                        break;
                    }
                case PdfDictionary dict:
                    refStack.Add(current);
                    foreach (var (_, v) in dict)
                    {
                        stack.Push(v);
                    }
                    break;
                case PdfArray array:
                    refStack.Add(current);
                    for (int i = array.Count - 1; i >= 0; i--)
                    {
                        stack.Push(array[i]);
                    }
                    break;
                default:
                    break;
            }
        }
    }

    private enum RecurseFrameKind : byte
    {
        Visit,
        Post,
        ExitContainer
    }

    private readonly struct RecurseFrame
    {
        public readonly RecurseFrameKind Kind;
        public readonly IPdfObject Obj;
        public readonly PdfIndirectRef? IrRef;
        public readonly int DirectDepth;

        public RecurseFrame(RecurseFrameKind kind, IPdfObject obj, PdfIndirectRef? irRef, int directDepth)
        {
            Kind = kind;
            Obj = obj;
            IrRef = irRef;
            DirectDepth = directDepth;
        }
    }

    private static void PushDictChildren(Stack<RecurseFrame> stack, PdfDictionary dict, int childDepth, bool ordered, List<IPdfObject> scratch)
    {
        if (dict.Count == 0)
        {
            return;
        }
        int start = scratch.Count;
        if (ordered)
        {
            foreach (var k in dict.Keys.OrderBy(x => x.Value))
            {
                scratch.Add(dict[k]);
            }
        }
        else
        {
            foreach (var v in dict.Values)
            {
                scratch.Add(v);
            }
        }
        for (int i = scratch.Count - 1; i >= start; i--)
        {
            stack.Push(new RecurseFrame(RecurseFrameKind.Visit, scratch[i], null, childDepth));
        }
        scratch.RemoveRange(start, scratch.Count - start);
    }

    internal static void Recurse(IPdfObject obj, HashSet<PdfIndirectRef> refStack, Action<IPdfObject, PdfIndirectRef?> pre, Action<IPdfObject, PdfIndirectRef?> post, bool ordered = false, PdfIndirectRef? irRef = null)
    {
        var maxDepth = Math.Max(1, ParsingContext.Current.Options.MaxNestingDepth);
        var activeContainers = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<RecurseFrame>();
        var scratch = new List<IPdfObject>();
        stack.Push(new RecurseFrame(RecurseFrameKind.Visit, obj, irRef, 0));

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            if (frame.Kind == RecurseFrameKind.ExitContainer)
            {
                activeContainers.Remove(frame.Obj);
                continue;
            }
            if (frame.Kind == RecurseFrameKind.Post)
            {
                post(frame.Obj, frame.IrRef);
                continue;
            }

            if (frame.DirectDepth >= maxDepth)
            {
                throw new PdfLexerException($"Maximum nesting depth ({maxDepth}) exceeded.");
            }
            if (frame.Obj is PdfIndirectRef irf && refStack.Contains(irf))
            {
                continue;
            }

            pre(frame.Obj, frame.IrRef);

            switch (frame.Obj)
            {
                case PdfIndirectRef ir:
                    refStack.Add(ir);
                    stack.Push(new RecurseFrame(RecurseFrameKind.Visit, ir.GetObject(), ir, 0));
                    continue;
                case PdfLazyObject lz:
                    {
                        var resolved = lz.Resolve();
                        stack.Push(new RecurseFrame(RecurseFrameKind.Post, resolved, frame.IrRef, frame.DirectDepth));
                        stack.Push(new RecurseFrame(RecurseFrameKind.Visit, resolved, null, frame.DirectDepth));
                        continue;
                    }
                case PdfStream str:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(str.Dictionary))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, str.Dictionary, null, 0));
                        PushDictChildren(stack, str.Dictionary, frame.DirectDepth + 1, ordered, scratch);
                    }
                    break;
                case PdfDictionary dict:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(dict))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, dict, null, 0));
                        PushDictChildren(stack, dict, frame.DirectDepth + 1, ordered, scratch);
                    }
                    break;
                case PdfArray array:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(array))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, array, null, 0));
                        for (int i = array.Count - 1; i >= 0; i--)
                        {
                            stack.Push(new RecurseFrame(RecurseFrameKind.Visit, array[i], null, frame.DirectDepth + 1));
                        }
                    }
                    break;
                default:
                    post(frame.Obj, frame.IrRef);
                    break;
            }
        }
    }

    internal static void Recurse(IPdfObject obj, HashSet<PdfIndirectRef> refStack, Func<IPdfObject, bool> skip, Action<IPdfObject, PdfIndirectRef?> objWork, bool ordered = false, PdfIndirectRef? irRef = null)
    {
        var maxDepth = Math.Max(1, ParsingContext.Current.Options.MaxNestingDepth);
        var activeContainers = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<RecurseFrame>();
        var scratch = new List<IPdfObject>();
        stack.Push(new RecurseFrame(RecurseFrameKind.Visit, obj, irRef, 0));

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            if (frame.Kind == RecurseFrameKind.ExitContainer)
            {
                activeContainers.Remove(frame.Obj);
                continue;
            }
            if (frame.Kind == RecurseFrameKind.Post)
            {
                objWork(frame.Obj, frame.IrRef);
                continue;
            }

            if (frame.DirectDepth >= maxDepth)
            {
                throw new PdfLexerException($"Maximum nesting depth ({maxDepth}) exceeded.");
            }
            if (skip(frame.Obj) || (frame.Obj is PdfIndirectRef irf && refStack.Contains(irf)))
            {
                continue;
            }

            switch (frame.Obj)
            {
                case PdfIndirectRef ir:
                    refStack.Add(ir);
                    stack.Push(new RecurseFrame(RecurseFrameKind.Visit, ir.GetObject(), ir, 0));
                    continue;
                case PdfLazyObject lz:
                    {
                        var resolved = lz.Resolve();
                        stack.Push(new RecurseFrame(RecurseFrameKind.Post, resolved, frame.IrRef, frame.DirectDepth));
                        stack.Push(new RecurseFrame(RecurseFrameKind.Visit, resolved, null, frame.DirectDepth));
                        continue;
                    }
                case PdfStream str:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(str.Dictionary))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, str.Dictionary, null, 0));
                        PushDictChildren(stack, str.Dictionary, frame.DirectDepth + 1, ordered, scratch);
                    }
                    break;
                case PdfDictionary dict:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(dict))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, dict, null, 0));
                        PushDictChildren(stack, dict, frame.DirectDepth + 1, ordered, scratch);
                    }
                    break;
                case PdfArray array:
                    stack.Push(new RecurseFrame(RecurseFrameKind.Post, frame.Obj, frame.IrRef, frame.DirectDepth));
                    if (activeContainers.Add(array))
                    {
                        stack.Push(new RecurseFrame(RecurseFrameKind.ExitContainer, array, null, 0));
                        for (int i = array.Count - 1; i >= 0; i--)
                        {
                            stack.Push(new RecurseFrame(RecurseFrameKind.Visit, array[i], null, frame.DirectDepth + 1));
                        }
                    }
                    break;
                default:
                    objWork(frame.Obj, frame.IrRef);
                    break;
            }
        }
    }

    private readonly struct PageTreeFrame
    {
        public readonly PdfDictionary Dict;
        public readonly PdfDictionary? Resources;
        public readonly PdfArray? MediaBox;
        public readonly PdfArray? CropBox;
        public readonly PdfNumber? Rotate;
        public readonly ExistingIndirectRef? Irf;

        public PageTreeFrame(PdfDictionary dict, PdfDictionary? resources, PdfArray? mediabox, PdfArray? cropbox, PdfNumber? rotate, ExistingIndirectRef? irf)
        {
            Dict = dict;
            Resources = resources;
            MediaBox = mediabox;
            CropBox = cropbox;
            Rotate = rotate;
            Irf = irf;
        }
    }

    /// <summary>
    /// Enumerates the PDF page tree.
    /// </summary>
    /// <param name="dict">Pdf catalog.</param>
    /// <returns>Page dictionaries.</returns>
    public static IEnumerable<PdfPage> EnumeratePageTree(PdfDictionary dict) => EnumeratePages(dict, null, null, null, null, null, new HashSet<object>(ReferenceEqualityComparer.Instance), 0, Math.Max(1, ParsingContext.Current.Options.MaxNestingDepth));
    internal static IEnumerable<PdfPage> EnumeratePages(PdfDictionary dict,
        PdfDictionary? resources, PdfArray? mediabox, PdfArray? cropbox, PdfNumber? rotate, ExistingIndirectRef? irf,
        HashSet<object> read, int depth = 0, int maxDepth = 0)
    {
        var stack = new Stack<PageTreeFrame>();
        stack.Push(new PageTreeFrame(dict, resources, mediabox, cropbox, rotate, irf));

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            if (!read.Add(frame.Dict))
            {
                continue;
            }
            // Inheritible items if not provided in page dict:
            // Resources required (dictionary)
            // MediaBox required (rectangle)
            // CropBox => default to MediaBox (rectangle)
            // Rotate (integer)
            var type = frame.Dict.Get<PdfName>(PdfName.TypeName);
            if (type == null) { continue; }
            switch (type.Value)
            {
                case "Pages":
                    var res = frame.Resources;
                    var mb = frame.MediaBox;
                    var cb = frame.CropBox;
                    var rot = frame.Rotate;
                    if (frame.Dict.TryGetValue<PdfDictionary>(PdfName.Resources, out var next))
                    {
                        res = next;
                    }
                    if (frame.Dict.TryGetValue<PdfArray>(PdfName.MediaBox, out var thisMediaBox))
                    {
                        mb = thisMediaBox;
                    }
                    if (frame.Dict.TryGetValue<PdfArray>(PdfName.CropBox, out var thisCropBox))
                    {
                        cb = thisCropBox;
                    }
                    if (frame.Dict.TryGetValue<PdfNumber>(PdfName.Rotate, out var thisRotate))
                    {
                        rot = thisRotate;
                    }

                    var kids = frame.Dict.Get<PdfArray>(PdfName.Kids);
                    if (kids == null) { continue; }
                    for (int i = kids.Count - 1; i >= 0; i--)
                    {
                        var child = kids[i];
                        var ir = child as ExistingIndirectRef;
                        var pg = child.Resolve();
                        if (pg.Type != PdfObjectType.DictionaryObj)
                        {
                            // TODO warn
                            continue;
                        }
                        var instance = pg.GetAs<PdfDictionary>();
                        if (read.Contains(instance))
                        {
                            // TODO warn
                            continue;
                        }

                        stack.Push(new PageTreeFrame(instance, res, mb, cb, rot, ir));
                    }
                    break;
                case "Page":
                    if (!frame.Dict.ContainsKey(PdfName.Resources) && frame.Resources != null)
                    {
                        frame.Dict[PdfName.Resources] = frame.Resources;
                    }
                    if (!frame.Dict.ContainsKey(PdfName.MediaBox) && frame.MediaBox != null)
                    {
                        frame.Dict[PdfName.MediaBox] = frame.MediaBox;
                    }
                    if (!frame.Dict.ContainsKey(PdfName.CropBox) && frame.CropBox != null)
                    {
                        frame.Dict[PdfName.CropBox] = frame.CropBox;
                    }
                    if (!frame.Dict.ContainsKey(PdfName.Rotate) && frame.Rotate != null)
                    {
                        frame.Dict[PdfName.Rotate] = frame.Rotate;
                    }
                    var pgg = frame.Irf == null ? new PdfPage(frame.Dict) : new PdfPage(frame.Dict, frame.Irf);
                    yield return pgg;
                    break;
            }
        }
    }

    internal static Exception DisplayDataErrorException(ReadOnlySpan<byte> data, int i, string prefixInfo)
    {
        if (i < 0 || i >= data.Length)
        {
            i = Math.Max(data.Length - 10, 0);
        }
        var count = data.Length > i + 25 ? 25 : data.Length - i;
        return new PdfLexerException(prefixInfo + ": '" + Encoding.ASCII.GetString(data.Slice(i, count)) + "'");
    }

    internal static string DisplayDataError(ReadOnlySpan<byte> data, int i, string prefixInfo)
    {
        if (i < 0 || i >= data.Length)
        {
            i = Math.Max(data.Length - 10, 0);
        }
        var count = data.Length > i + 25 ? 25 : data.Length - i;
        return prefixInfo + ": '" + Encoding.ASCII.GetString(data.Slice(i, count)) + "'";
    }

    internal static string GetDataErrorInfo(ReadOnlySpan<byte> data, int i)
    {
        if (i + 1 > data.Length || i < 0)
        {
            i = Math.Max(data.Length - 10, 0);
        }
        var count = data.Length > i + 25 ? 25 : data.Length - i;
        return Encoding.ASCII.GetString(data.Slice(i, count));
    }

    internal static Exception DisplayDataErrorException(ref SequenceReader<byte> reader, string prefixInfo)
    {
        var count = reader.Remaining > 25 ? 25 : reader.Remaining;
        return new PdfLexerException(prefixInfo + ": '" + Encoding.ASCII.GetString(reader.Sequence.Slice(reader.Position, count).ToArray()) + "'");
    }

    internal static string GetDataErrorInfo(ref SequenceReader<byte> reader)
    {
        var count = reader.Remaining > 25 ? 25 : reader.Remaining;
        return Encoding.ASCII.GetString(reader.Sequence.Slice(reader.Position, count).ToArray());
    }

    internal static Exception DisplayDataErrorException(ReadOnlySequence<byte> sequence, SequencePosition position, string prefixInfo)
    {
        var count = sequence.Length > 25 ? 25 : sequence.Length;

        return new PdfLexerException(prefixInfo + ": '" + Encoding.ASCII.GetString(sequence.Slice(position, count).ToArray()) + "'");
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SkipWhiteSpace(ReadOnlySpan<byte> bytes, ref int i)
    {
        ReadOnlySpan<byte> local = bytes;
        for (; i < local.Length; i++)
        {
            byte b = local[i];
            if (b == 0x00 ||
                b == 0x09 ||
                b == 0x0A ||
                b == 0x0C ||
                b == 0x0D ||
                b == 0x20)
            {
                continue;
            }

            return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SkipWhiteSpaceArray(ReadOnlySpan<byte> bytes, ref int i)
    {
        ReadOnlySpan<byte> local = bytes;
        ReadOnlySpan<byte> whitespaces = WhiteSpaces;
        for (; i < local.Length; i++)
        {
            if (whitespaces.IndexOf(local[i]) > -1)
            {
                continue;
            }

            return;
        }
    }

    internal static byte[] TokenTerms = new byte[] { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20,
        (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%',
         (byte)'+', (byte)'-', (byte)'.' };

    internal static byte[] TokenTermsAll = new byte[] { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20,
        (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%',
         (byte)'+', (byte)'-', (byte)'.', 48, 49, 50, 51, 52, 53, 54, 55, 56, 57 };




    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ScanTokenEnd3(ReadOnlySpan<byte> bytes, ref int pos)
    {
        ReadOnlySpan<byte> local = bytes;
        ReadOnlySpan<byte> terms = TokenTermsAll;
        for (; pos < local.Length; pos++)
        {
            var b = local[pos];
            if (
                terms.IndexOf(b) > -1
                )
            {
                return;
            }
        }
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ScanTokenEnd2(ReadOnlySpan<byte> bytes, ref int pos)
    {
        ReadOnlySpan<byte> local = bytes;
        ReadOnlySpan<byte> terms = TokenTerms;
        for (; pos < local.Length; pos++)
        {
            var b = local[pos];
            if (
                terms.IndexOf(b) > -1
                || (b > 47 && b < 58)
                )
            {
                return;
            }
        }
    }

    private static byte[] TokenTerms256 = new byte[32] { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20,
        (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%',
         (byte)'+', (byte)'-', (byte)'.', 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 57, 57, 57 };
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static unsafe void ScanTokenEnd(ReadOnlySpan<byte> bytes, ref int pos)
    {
        ReadOnlySpan<byte> local = bytes;

#if NET6_0_OR_GREATER
        if (Avx2.IsSupported)
        {
            fixed (byte* p = TokenTerms256)
            {
                Vector256<byte> termarray = Avx2.LoadVector256(p);

                for (; pos < local.Length; pos++)
                {
                    var b = local[pos];
                    var searcharray = Vector256.Create(b);
                    var equals = Avx2.CompareEqual(termarray, searcharray);
                    if (Avx2.MoveMask(equals) != 0)
                    {
                        return;
                    }
                }
            }
        }
#endif

        for (; pos < local.Length; pos++)
        {
            // ugly but benched better than Span IndexOf / IndexOfAny alternatives
            // TODO rebench with extra number chars
            var b = local[pos];
            
            if (
                b == 0x00 || b == 0x09 || b == 0x0A || b == 0x0C || b == 0x0D || b == 0x20
                || b == (byte)'(' || b == (byte)')' || b == (byte)'<' || b == (byte)'>'
                || b == (byte)'[' || b == (byte)']' || b == (byte)'{' || b == (byte)'}'
                || b == (byte)'/' || b == (byte)'%'
                || (b > 47 && b < 58) // number start
                || b == (byte)'+' || b == (byte)'-' || b == (byte)'.'
                )
            {
                return;
            }
        }
    }



    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDelimiterOrWhiteSpace(byte b)
    {
        return b == 0x00 || b == 0x09 || b == 0x0A || b == 0x0C || b == 0x0D || b == 0x20
            || b == (byte)'(' || b == (byte)')' || b == (byte)'<' || b == (byte)'>'
            || b == (byte)'[' || b == (byte)']' || b == (byte)'{' || b == (byte)'}'
            || b == (byte)'/' || b == (byte)'%';
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsEndOfToken(byte b)
    {
        // ugly but benched better than Span IndexOf / IndexOfAny alternatives
        // TODO rebench with extra number chars
        if (
            b == 0x00 || b == 0x09 || b == 0x0A || b == 0x0C || b == 0x0D || b == 0x20
            || b == (byte)'(' || b == (byte)')' || b == (byte)'<' || b == (byte)'>'
            || b == (byte)'[' || b == (byte)']' || b == (byte)'{' || b == (byte)'}'
            || b == (byte)'/' || b == (byte)'%'
            || (b > 47 && b < 58) // number start
            || b == (byte)'+' || b == (byte)'-' || b == (byte)'.')
        {
            return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int SkipWhiteSpaces(ReadOnlySpan<byte> bytes, int location)
    {
        ReadOnlySpan<byte> localBuffer = bytes;
        for (var i = location; i < bytes.Length; i++)
        {
            byte val = localBuffer[i];
            if (val != 0x00 &&
                val != 0x09 &&
                val != 0x0A &&
                val != 0x0C &&
                val != 0x0D &&
                val != 0x20)
            {
                return i;
            }
        }
        return -1;
    }

    public static PdfObjectType GetEnumType<T>() where T : IPdfObject
    {
        var type = typeof(T);
        if (type == typeof(PdfNumber))
        {
            return PdfObjectType.NumericObj;
        }
        else if (type == typeof(PdfDictionary))
        {
            return PdfObjectType.DictionaryObj;
        }
        else if (type == typeof(PdfArray))
        {
            return PdfObjectType.ArrayObj;
        }
        throw new NotImplementedException("EnumType not implemented for " + typeof(T).Name);
    }
}

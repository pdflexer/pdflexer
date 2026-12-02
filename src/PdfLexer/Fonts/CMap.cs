using System.Runtime.CompilerServices;
using System.Text;

namespace PdfLexer.Fonts;

public class CMapData
{
    public CMapData(List<CRange> ranges, Dictionary<uint, CResult> mapping, bool vertical)
    {
        Ranges = ranges;
        Mapping = mapping;
        Vertical = vertical;
    }
    public List<CRange> Ranges { get; set; }
    public Dictionary<uint, CResult> Mapping { get; set; }
    public bool Vertical { get; set; }
}

public struct CResult
{
    public uint Code;
    public string MultiChar;
}

public struct CRange
{
    public uint Start;
    public uint End;
    public int Bytes;

    public static int EstimateByteSize(List<CRange> ranges, uint cid)
    {
        var bytes = ranges.Select(x => x.Bytes).ToHashSet();
        foreach (var rng in ranges)
        {
            if (cid >= rng.Start && cid <= rng.End)
            {
                return rng.Bytes;
            }
        }

        if (bytes.Contains(1) && cid < 256)
        {
            return 1;
        }
        else if (bytes.Contains(2) && cid <= 0xFFFF)
        {
            return 2;
        }
        else if (bytes.Contains(3) && cid <= 0xFFFFFF)
        {
            return 3;
        }
        else if (bytes.Contains(4))
        {
            return 4;
        }
        else
        {
            return cid < 256 ? 1 : 2; // fallback
        }
    }
}

internal interface ICodeRange
{
    uint Start { get; }
    uint End { get; }
}

internal readonly struct RangeTable<T> where T : struct, ICodeRange
{
    private readonly T[]? _ranges;
    private readonly bool _sortedNonOverlapping;

    public RangeTable(List<T>? ranges)
    {
        if (ranges == null || ranges.Count == 0)
        {
            _ranges = null;
            _sortedNonOverlapping = false;
            return;
        }

        var sorted = ranges.ToArray();
        Array.Sort(sorted, static (a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : a.End.CompareTo(b.End);
        });

        bool nonOverlapping = true;
        for (int i = 0; i + 1 < sorted.Length; i++)
        {
            if (sorted[i].End >= sorted[i + 1].Start)
            {
                nonOverlapping = false;
                break;
            }
        }

        _ranges = nonOverlapping ? sorted : ranges.ToArray();
        _sortedNonOverlapping = nonOverlapping;
    }

    public bool HasRanges => _ranges != null;
    public T[]? Ranges => _ranges;

    public bool TryFind(uint cp, out T match)
    {
        var ranges = _ranges;
        if (ranges == null)
        {
            match = default;
            return false;
        }

        if (_sortedNonOverlapping)
        {
            int lo = 0;
            int hi = ranges.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                ref readonly var r = ref ranges[mid];
                if (cp < r.Start)
                {
                    hi = mid - 1;
                }
                else if (cp > r.End)
                {
                    lo = mid + 1;
                }
                else
                {
                    match = r;
                    return true;
                }
            }
        }
        else
        {
            for (int i = ranges.Length - 1; i >= 0; i--)
            {
                ref readonly var r = ref ranges[i];
                if (cp >= r.Start && cp <= r.End)
                {
                    match = r;
                    return true;
                }
            }
        }

        match = default;
        return false;
    }
}

internal readonly struct BfRange : ICodeRange
{
    private static readonly UnicodeEncoding Utf16BeBom = new UnicodeEncoding(true, true, false);
    private static readonly UnicodeEncoding Utf16Be = new UnicodeEncoding(true, false, false);

    public uint Start { get; }
    public uint End { get; }
    public readonly uint BaseCode;
    public readonly byte[]? BaseBytes;

    public BfRange(uint start, uint end, uint baseCode, byte[]? baseBytes)
    {
        Start = start;
        End = end;
        BaseCode = baseCode;
        BaseBytes = baseBytes;
    }

    public bool TryMap(uint cp, out char ch, out string? multiChar)
    {
        if (cp < Start || cp > End)
        {
            ch = default;
            multiChar = null;
            return false;
        }

        uint offset = cp - Start;
        if (BaseBytes == null)
        {
            byte lo = (byte)((BaseCode & 0xFFu) + offset);
            uint code = (BaseCode & 0xFF00u) | lo;
            ch = (code >= 0xD800u && code <= 0xDFFFu) ? '\uFFFD' : (char)code;
            multiChar = null;
            return true;
        }

        Span<byte> buf = BaseBytes.Length <= 256 ? stackalloc byte[BaseBytes.Length] : new byte[BaseBytes.Length];
        BaseBytes.CopyTo(buf);
        buf[buf.Length - 1] = (byte)(buf[buf.Length - 1] + offset);

        string value = (buf.Length > 2 && buf[0] == 0xFE && buf[1] == 0xFF)
            ? Utf16BeBom.GetString(buf)
            : Utf16Be.GetString(buf);

        if (value.Length == 1)
        {
            ch = value[0];
            multiChar = null;
        }
        else
        {
            ch = default;
            multiChar = value;
        }
        return true;
    }
}

internal readonly struct CidRange : ICodeRange
{
    public uint Start { get; }
    public uint End { get; }
    public readonly uint BaseCid;

    public CidRange(uint start, uint end, uint baseCid)
    {
        Start = start;
        End = end;
        BaseCid = baseCid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Map(uint cp) => BaseCid + (cp - Start);
}

internal sealed class BfRangeMap
{
    private readonly RangeTable<BfRange> _table;

    public BfRangeMap(List<BfRange> ranges) => _table = new RangeTable<BfRange>(ranges);

    public bool TryMap(uint cp, out char ch, out string? multiChar)
    {
        if (_table.TryFind(cp, out var range))
        {
            return range.TryMap(cp, out ch, out multiChar);
        }

        ch = default;
        multiChar = null;
        return false;
    }
}

internal class CMap
{
    private List<CRange>[] rangeSets = new List<CRange>[4];
    private Dictionary<uint, CResult>? mapping;
    private readonly RangeTable<CidRange> _cidRanges;
    internal List<CRange> Ranges;

    public CMap(List<CRange> ranges, Dictionary<uint, CResult>? mapping = null, List<CidRange>? cidRanges = null)
    {
        foreach (var range in ranges)
        {
            var b = range.Bytes - 1;
            if (rangeSets[b] == null)
            {
                rangeSets[b] = new List<CRange>();
            }
            rangeSets[b].Add(range);
        }
        this.mapping = mapping;
        Ranges = ranges;
        _cidRanges = new RangeTable<CidRange>(cidRanges);
    }

    public bool HasMapping => (mapping != null && mapping.Count > 0) || _cidRanges.HasRanges;
    internal CidRange[]? CidRanges => _cidRanges.Ranges;

    public bool TryGetMapping([NotNullWhen(true)]out Dictionary<uint, CResult>? val)
    {
        val = null;
        if (mapping == null) { return false; }
        val = mapping;
        return true;
    }

    public bool TryGetFallback(uint cp, out CResult val)
    {
        if (mapping != null && mapping.TryGetValue(cp, out val))
        {
            return true;
        }
        if (_cidRanges.TryFind(cp, out var r))
        {
            val = new CResult { Code = r.Map(cp) };
            return true;
        }
        val = default;
        return false;
    }

    public uint GetCID(uint cp)
    {
        if (mapping != null && mapping.TryGetValue(cp, out var cr))
        {
            return cr.Code;
        }
        if (_cidRanges.TryFind(cp, out var r))
        {
            return r.Map(cp);
        }
        return cp;
    }

    internal bool TryFindCodePointForCid(uint cid, out uint cp)
    {
        var ranges = _cidRanges.Ranges;
        if (ranges != null)
        {
            for (int i = ranges.Length - 1; i >= 0; i--)
            {
                ref readonly var r = ref ranges[i];
                ulong len = (ulong)r.End - r.Start;
                if (cid >= r.BaseCid && (ulong)(cid - r.BaseCid) <= len)
                {
                    cp = r.Start + (cid - r.BaseCid);
                    return true;
                }
            }
        }
        cp = 0;
        return false;
    }

    public uint GetCodePoint(ReadOnlySpan<byte> data, int os, out int l)
    {
        uint c = 0;
        var imax = 4;
        var cl = data.Length - os;
        if (cl < 4) { imax = cl; }
        for (var i = 0; i < imax; i++)
        {
            c = (uint)(c << 8) | data[os + i];
            var rangeSet = rangeSets[i];
            if (rangeSet == null) { continue; }
            foreach (var range in rangeSet)
            {
                if (range.Start <= c && c <= range.End)
                {
                    l = i + 1;
                    return c;
                }
            }
        }
        l = 0;
        return 0;
    }

}

public class GlobalCMapProvider : ICMapProvider
{
    private static Dictionary<string, ICMapProvider> providers = new();

    public static ICMapProvider Instance { get; } = new GlobalCMapProvider();
    public GlobalCMapProvider()
    {

    }
    public static void AddProvider(ICMapProvider provider)
    {
        lock(providers)
        {
            foreach (var cmap in provider.GetProvidedNames())
            {
                providers[cmap.ToLower()] = provider;
            }
        }
    }

    private static ConditionalWeakTable<string, CMapData>
        globalCache = new ConditionalWeakTable<string, CMapData>();

    public CMapData? GetCMapData(string name)
    {
        name = name.ToLower();
        lock (globalCache)
        {
            if (globalCache.TryGetValue(name, out var data))
            {
                return data;
            }
        }
        ICMapProvider? provider = null;
        lock (providers)
        {
            if (!providers.TryGetValue(name, out provider))
            {
                return null;
            }
        }
        var result =  provider.GetCMapData(name);
        if (result == null) { return null; }
        lock (globalCache)
        {
            globalCache.AddOrUpdate(name, result);
        }
        return result;
    }

    public IEnumerable<string> GetProvidedNames()
    {
        lock (providers)
        {
            return providers.Keys.ToList();
        }
    }
}

public interface ICMapProvider
{
    IEnumerable<string> GetProvidedNames();
    CMapData? GetCMapData(string name);
}
using System.Diagnostics.CodeAnalysis;

namespace PdfLexer.Parsers;

internal class NameCache
{
    internal Dictionary<ulong, PdfName> Cache = new Dictionary<ulong, PdfName>();
    public NameCache()
    {

    }

    public bool TryGetName(ReadOnlySpan<byte> data, out ulong key, [NotNullWhen(true)] out PdfName value)
    {
        key = 0;
        if (data.Length > 9)
        {
            value = null!;
            return false;
        }

        for (int i = 1; i < data.Length; i++)
        {
            key = key | ((ulong)data[i] << 8 * (i - 1));
        }

        if (Cache.TryGetValue(key, out var item))
        {
            value = item;
            return true;
        }
        value = null!;
        return false;
    }
    public void AddValue(ulong key, PdfName value)
    {
        if (Cache.Count >= 100_000)
        {
            return;
        }
        bool safe = true;
        ulong check = key;
        for (int i = 0; i < 8; i++)
        {
            byte b = (byte)(check & 0xFF);
            if (b == 0)
            {
                break;
            }
            if (b < 0x21 || b > 0x7E
                || b == (byte)'(' || b == (byte)')' || b == (byte)'<' || b == (byte)'>'
                || b == (byte)'[' || b == (byte)']' || b == (byte)'{' || b == (byte)'}'
                || b == (byte)'/' || b == (byte)'%' || b == (byte)'#')
            {
                safe = false;
                break;
            }
            check >>= 8;
        }
        if (safe)
        {
            value.CacheValue = key;
        }
        Cache[key] = value;
    }
}

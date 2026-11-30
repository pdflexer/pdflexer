using System.Buffers;
using System.Text;

namespace PdfLexer.Serializers;

internal class NameSerializer : ISerializer<PdfName>
{
    private static Encoding Iso88591 = Encoding.GetEncoding("ISO-8859-1"); // StandardEncoding
    public void WriteToStream(PdfName obj, Stream stream) => WriteToStreamInternal(obj, stream);
    internal static void WriteToStreamInternal(PdfName obj, Stream stream)
    {
        if (obj.Value.Length == 0) { stream.WriteByte((byte)'/'); return; }
        if (obj.Value.Length < 50)
        {
            Span<byte> bytes = stackalloc byte[obj.Value.Length * 3+1];
            var written = GetBytesInternal(obj, bytes);
            stream.Write(bytes.Slice(0, written));
        }
        else
        {
            var buffer = ArrayPool<byte>.Shared.Rent(obj.Value.Length * 3+1);
            try
            {
                var written = GetBytesInternal(obj, buffer);
                stream.Write(buffer, 0, written);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        return;
    }

    public int GetBytes(PdfName obj, Span<byte> data) => GetBytesInternal(obj, data);

    internal static int GetBytesInternal(PdfName obj, Span<byte> data)
    {
        if (obj.CacheValue > 0)
        {
            return WriteCached(obj, data);
        }

        if (obj.Value.Length == 0) { data[0] = (byte)'/'; return 1; }

        if (data.Length < 150)
        {
            Span<char> chars = stackalloc char[data.Length];
            var count = ReplaceChars(obj, chars);
            return Iso88591.GetBytes(chars.Slice(0, count), data);
        } else
        {
            var array = ArrayPool<char>.Shared.Rent(data.Length);
            try
            {
                Span<char> buffer = array;
                var count = ReplaceChars(obj, buffer);
                return Iso88591.GetBytes(buffer.Slice(0, count), data);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(array);
            }
        }
    }

    private static int ReplaceChars(PdfName obj, Span<char> data)
    {
        data[0] = '/';
        var ci = 1; // TODO perf analysis
        for (var i = 0; i < obj.Value.Length; i++)
        {
            var cc = obj.Value[i];
            if (cc < 0x21 || cc > 0x7E
                || cc == '(' || cc == ')' || cc == '<'
                || cc == '>' || cc == '[' || cc == ']' || cc == '{' || cc == '}' || cc == '/'
                || cc == '%' || cc == '#')
            {
                data[ci++] = '#';
                var hex = ((int)(cc & 0xFF)).ToString("X2");
                data[ci++] = hex[0];
                data[ci++] = hex[1];
            }
            else
            {
                data[ci++] = cc;
            }
        }

        return ci;
    }

    private static int WriteCached(PdfName obj, Span<byte> data)
    {
        data[0] = (byte)'/';
        ulong val = obj.CacheValue;
        for (var i = 1; i < 9; i++)
        {
            var cv = (byte)(val & 0xFF);
            if (cv == 0)
            {
                return i;
            }
            data[i] = cv;
            val = val >> 8;
        }
        return 9;
    }

    private static char[] needsEscaping = new char[]
    {
        (char) 0, (char) 9, (char) 10, (char) 12, (char) 13, (char) 32,
        '(', ')', '<', '>', '[', ']', '{', '}', '/', '%', '#'
    };
}

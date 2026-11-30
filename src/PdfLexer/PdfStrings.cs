using PdfLexer.Parsers;
using PdfLexer.Serializers;
using System.Buffers;
using System.IO;

namespace PdfLexer;

// TODO support binary data
/// <summary>
/// Pdf string object.
/// </summary>
public class PdfString : PdfObject, IEquatable<PdfString>
{
    /// <summary>
    /// Type of Pdf string.
    /// </summary>
    public PdfStringType StringType {get; }
    /// <summary>
    /// Encoding of the Pdf string.
    /// When creating a new PDF String <see cref="PdfTextEncodingType.Calculate"/>
    /// can be used to automatically calculate which encoding shoudl be used
    /// </summary>
    public PdfTextEncodingType Encoding {get; }

    /// <summary>
    /// Creates a new Pdf string object with PdfDocument encoding
    /// and literal string type.
    /// </summary>
    /// <param name="value"></param>
    public PdfString(string value)
    {
        Value = value;
        Encoding = PdfTextEncodingType.PdfDocument;
        StringType = PdfStringType.Literal;
    }
    /// <summary>
    /// Creates a new Pdf string object.
    /// </summary>
    /// <param name="value">Text value of string</param>
    /// <param name="type">Type of string to create.</param>
    /// <param name="encoding">Encoding to use when writing string.</param>
    public PdfString(string value, PdfStringType type, PdfTextEncodingType encoding)
    {
        Value = value;
        Encoding = encoding;
        StringType = type;
    }
    internal byte[]? RawBytes { get; }
    internal PdfString(string value, PdfStringType type, PdfTextEncodingType encoding, byte[]? rawBytes)
    {
        Value = value;
        Encoding = encoding;
        StringType = type;
        RawBytes = rawBytes;
    }
    public string Value { get; }
    public override PdfObjectType Type => PdfObjectType.StringObj;

    public override bool Equals(object? obj)
    {
        return obj is PdfString str && Equals(str);
    }

    public virtual bool Equals(PdfString? other)
    {
        if (other is null)
        {
            return false;
        }
        if (RawBytes != null || other.RawBytes != null)
        {
            return RawBytes != null
                && other.RawBytes != null
                && RawBytes.AsSpan().SequenceEqual(other.RawBytes);
        }
        return Value.Equals(other.Value);
    }

    public override int GetHashCode()
    {
        if (RawBytes != null)
        {
            var hc = new HashCode();
            hc.Add(1);
            hc.AddBytes(RawBytes);
            return hc.ToHashCode();
        }
        return Value.GetHashCode();
    }

    public static bool operator ==(PdfString? n1, PdfString? n2)
    {
        if (n1 is null && n2 is null) { return true; }
        if (n1 is null || n2 is null) return false;
        if (ReferenceEquals(n1, n2)) { return true; }
        if (ReferenceEquals(n1, null)) { return false; }
        if (ReferenceEquals(n2, null)) { return false; }
        return n1.Equals(n2);
    }

    public static bool operator !=(PdfString? n1, PdfString? n2) => !(n1 == n2);

    public byte[] GetRawBytes()
    {
        if (RawBytes != null)
        {
            return (byte[])RawBytes.Clone();
        }
        if (Encoding == PdfTextEncodingType.UTF16BE)
        {
            var temp = System.Text.Encoding.BigEndianUnicode.GetBytes(Value);
            var padded = new byte[temp.Length + 2];
            padded[0] = 0xFE; padded[1] = 0xFF;
            temp.CopyTo(padded, 2);
            return padded;
        } else if(Encoding == PdfTextEncodingType.PdfDocument)
        {
            // TODO fix when we do real pdf doc encoding
            return StringParser.Iso88591.GetBytes(Value);
        }else
        {
            return System.Text.Encoding.Unicode.GetBytes(Value);
        }
    }

    public override string ToString()
    {
        int len = Math.Max(Value?.Length ?? 0, RawBytes?.Length ?? 0);
        var buffer = ArrayPool<byte>.Shared.Rent(len * 8 + 16); // overkill find better solution
        try
        {
            var i = StringSerializer.GetBytesInternal(this, buffer);
            return System.Text.Encoding.ASCII.GetString(buffer, 0, i);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>
/// Type of pdf string
/// </summary>
public enum PdfStringType
{
    Literal,
    Hex
}

/// <summary>
/// Pdf text encoding type
/// </summary>
public enum PdfTextEncodingType
{
    Calculate,
    PdfDocument,
    UTF16BE
}

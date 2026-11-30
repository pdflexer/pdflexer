using PdfLexer.Lexing;
using System.Buffers;
using System.Buffers.Text;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace PdfLexer.Content;

internal interface IFloatingPointConverter
{
    decimal ToDecimal<T>(T value) where T : IFloatingPoint<T>;
    double ToDouble<T>(T value) where T : IFloatingPoint<T>;
    PdfNumber ToPdfNumber<T>(T value) where T : IFloatingPoint<T>;
    T FromDecimal<T>(decimal value) where T : IFloatingPoint<T>;
    T FromDouble<T>(double value) where T : IFloatingPoint<T>;
    T FromPdfNumber<T>(PdfNumber value) where T : IFloatingPoint<T>;
    void Write<T>(T value, Stream stream) where T : IFloatingPoint<T>;
    T Parse<T>(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op);
}

internal class DecimalFPConverter : IFloatingPointConverter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal ToDecimal<T>(T value) where T : IFloatingPoint<T>
    {
        return Unsafe.As<T, decimal>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToDouble<T>(T value) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, decimal>(ref value);
        return (double)val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDecimal<T>(decimal value) where T : IFloatingPoint<T>
    {
        return Unsafe.As<decimal, T>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDouble<T>(double value) where T : IFloatingPoint<T>
    {
        var dec = (decimal)value;
        return Unsafe.As<decimal, T>(ref dec);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromPdfNumber<T>(PdfNumber value) where T : IFloatingPoint<T>
    {
        var val = (decimal)value;
        return Unsafe.As<decimal, T>(ref val);
    }


    public void Write<T>(T value, Stream stream) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, decimal>(ref value);
        PdfNumberFormatting.WriteDecimal(val, stream);
    }

    public T Parse<T>(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out decimal val, out _))
        {
            ctx.Error("Bad decimal found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return Unsafe.As<decimal, T>(ref val);
    }

    public PdfNumber ToPdfNumber<T>(T value) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, decimal>(ref value);
        return new PdfDecimalNumber(val);
    }
}

// TODO -> inlining probably does nothing the way it's used

internal class DoubleFPConverter : IFloatingPointConverter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal ToDecimal<T>(T value) where T : IFloatingPoint<T>
    {
        var db = Unsafe.As<T, double>(ref value);
        return (decimal)db;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDecimal<T>(decimal value) where T : IFloatingPoint<T>
    {
        var db = (double)value;
        return Unsafe.As<double, T>(ref db);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToDouble<T>(T value) where T : IFloatingPoint<T>
    {
        return Unsafe.As<T, double>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDouble<T>(double value) where T : IFloatingPoint<T>
    {
        return Unsafe.As<double, T>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromPdfNumber<T>(PdfNumber value) where T : IFloatingPoint<T>
    {
        var val = (double)value;
        return Unsafe.As<double, T>(ref val);
    }
    public void Write<T>(T value, Stream stream) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, double>(ref value);
        PdfNumberFormatting.WriteDouble(val, stream);
    }

    public T Parse<T>(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out double val, out _))
        {
            ctx.Error("Bad decimal found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return Unsafe.As<double, T>(ref val);
    }

    public PdfNumber ToPdfNumber<T>(T value) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, double>(ref value);
        return new PdfDoubleNumber(val);
    }
}
internal class FloatFPConverter : IFloatingPointConverter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal ToDecimal<T>(T value) where T : IFloatingPoint<T>
    {
        var db = Unsafe.As<T, float>(ref value);
        return (decimal)db;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDecimal<T>(decimal value) where T : IFloatingPoint<T>
    {
        var db = (float)value;
        return Unsafe.As<float, T>(ref db);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToDouble<T>(T value) where T : IFloatingPoint<T>
    {
        var fl = Unsafe.As<T, float>(ref value);
        return (double)fl;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromDouble<T>(double value) where T : IFloatingPoint<T>
    {
        var fl = (float)value;
        return Unsafe.As<float, T>(ref fl);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T FromPdfNumber<T>(PdfNumber value) where T : IFloatingPoint<T>
    {
        var val = (float)value;
        return Unsafe.As<float, T>(ref val);
    }

    public PdfNumber ToPdfNumber<T>(T value) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, float>(ref value);
        return new PdfDoubleNumber(val);
    }

    public void Write<T>(T value, Stream stream) where T : IFloatingPoint<T>
    {
        var val = Unsafe.As<T, float>(ref value);
        PdfNumberFormatting.WriteFloat(val, stream);
    }

    public T Parse<T>(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out float val, out _))
        {
            ctx.Error("Bad decimal found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return Unsafe.As<float, T>(ref val);
    }
}

internal static class PdfNumberFormatting
{
    public static int FormatDouble(double val, Span<byte> destination)
    {
        if (!double.IsFinite(val) || val == 0.0)
        {
            if (destination.Length < 1) return -1;
            destination[0] = (byte)'0';
            return 1;
        }
        if (destination.Length >= 32)
        {
            if (!Utf8Formatter.TryFormat(val, destination, out int written))
            {
                return -1;
            }
            int eIdx = destination[..written].IndexOfAny((byte)'E', (byte)'e');
            if (eIdx < 0)
            {
                return TrimAndNormalize(destination, written);
            }
            Span<byte> sciScratch = stackalloc byte[32];
            destination[..written].CopyTo(sciScratch);
            return ExpandScientificToFixed(sciScratch[..written], eIdx, destination);
        }
        Span<byte> scratch = stackalloc byte[32];
        if (!Utf8Formatter.TryFormat(val, scratch, out int len))
        {
            return -1;
        }
        return FormatRealFromScratch(scratch[..len], destination);
    }

    public static int FormatFloat(float val, Span<byte> destination)
    {
        if (!float.IsFinite(val) || val == 0.0f)
        {
            if (destination.Length < 1) return -1;
            destination[0] = (byte)'0';
            return 1;
        }
        if (destination.Length >= 32)
        {
            if (!Utf8Formatter.TryFormat(val, destination, out int written))
            {
                return -1;
            }
            int eIdx = destination[..written].IndexOfAny((byte)'E', (byte)'e');
            if (eIdx < 0)
            {
                return TrimAndNormalize(destination, written);
            }
            Span<byte> sciScratch = stackalloc byte[32];
            destination[..written].CopyTo(sciScratch);
            return ExpandScientificToFixed(sciScratch[..written], eIdx, destination);
        }
        Span<byte> scratch = stackalloc byte[32];
        if (!Utf8Formatter.TryFormat(val, scratch, out int len))
        {
            return -1;
        }
        return FormatRealFromScratch(scratch[..len], destination);
    }

    public static int FormatDecimal(decimal val, Span<byte> destination)
    {
        if (val == 0m)
        {
            if (destination.Length < 1) return -1;
            destination[0] = (byte)'0';
            return 1;
        }
        if (!Utf8Formatter.TryFormat(val, destination, out int bytes))
        {
            return -1;
        }
        return TrimAndNormalize(destination, bytes);
    }

    private static int FormatRealFromScratch(ReadOnlySpan<byte> src, Span<byte> destination)
    {
        int eIdx = src.IndexOfAny((byte)'E', (byte)'e');
        if (eIdx < 0)
        {
            if (src.Length > destination.Length) return -1;
            src.CopyTo(destination);
            return TrimAndNormalize(destination, src.Length);
        }
        return ExpandScientificToFixed(src, eIdx, destination);
    }

    private static int ExpandScientificToFixed(ReadOnlySpan<byte> src, int eIdx, Span<byte> destination)
    {
        int pos = 0;
        bool negative = src[0] == (byte)'-';
        if (negative)
        {
            pos++;
        }

        if (!Utf8Parser.TryParse(src[(eIdx + 1)..], out int exp, out int expConsumed) || eIdx + 1 + expConsumed != src.Length)
        {
            return -1;
        }

        Span<byte> digits = stackalloc byte[32];
        int digitCount = 0;
        int dotPos = -1;
        for (int i = pos; i < eIdx; i++)
        {
            byte b = src[i];
            if (b == (byte)'.')
            {
                dotPos = digitCount;
            }
            else
            {
                digits[digitCount++] = b;
            }
        }
        if (dotPos < 0)
        {
            dotPos = digitCount;
        }

        int newDot = dotPos + exp;
        int needed = negative ? 1 : 0;
        if (newDot <= 0)
        {
            needed += 2 + (-newDot) + digitCount;
        }
        else if (newDot < digitCount)
        {
            needed += digitCount + 1;
        }
        else
        {
            needed += newDot;
        }

        if (needed > destination.Length)
        {
            return -1;
        }

        int written = 0;
        if (negative)
        {
            destination[written++] = (byte)'-';
        }

        if (newDot <= 0)
        {
            destination[written++] = (byte)'0';
            destination[written++] = (byte)'.';
            int leadingZeros = -newDot;
            destination.Slice(written, leadingZeros).Fill((byte)'0');
            written += leadingZeros;
            digits[..digitCount].CopyTo(destination[written..]);
            written += digitCount;
        }
        else if (newDot < digitCount)
        {
            digits[..newDot].CopyTo(destination[written..]);
            written += newDot;
            destination[written++] = (byte)'.';
            int fracLen = digitCount - newDot;
            digits.Slice(newDot, fracLen).CopyTo(destination[written..]);
            written += fracLen;
        }
        else
        {
            digits[..digitCount].CopyTo(destination[written..]);
            written += digitCount;
            int trailingZeros = newDot - digitCount;
            destination.Slice(written, trailingZeros).Fill((byte)'0');
            written += trailingZeros;
        }

        return TrimAndNormalize(destination, written);
    }

    public static void WriteDouble(double val, Stream stream)
    {
        Span<byte> stack = stackalloc byte[64];
        int bytes = FormatDouble(val, stack);
        if (bytes >= 0)
        {
            stream.Write(stack[..bytes]);
            return;
        }
        var rented = ArrayPool<byte>.Shared.Rent(512);
        try
        {
            bytes = FormatDouble(val, rented);
            if (bytes >= 0)
            {
                stream.Write(rented, 0, bytes);
                return;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
        stream.WriteByte((byte)'0');
    }

    public static void WriteFloat(float val, Stream stream)
    {
        Span<byte> stack = stackalloc byte[64];
        int bytes = FormatFloat(val, stack);
        if (bytes >= 0)
        {
            stream.Write(stack[..bytes]);
            return;
        }
        var rented = ArrayPool<byte>.Shared.Rent(512);
        try
        {
            bytes = FormatFloat(val, rented);
            if (bytes >= 0)
            {
                stream.Write(rented, 0, bytes);
                return;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
        stream.WriteByte((byte)'0');
    }

    public static void WriteDecimal(decimal val, Stream stream)
    {
        Span<byte> stack = stackalloc byte[64];
        int bytes = FormatDecimal(val, stack);
        if (bytes >= 0)
        {
            stream.Write(stack[..bytes]);
            return;
        }
        var rented = ArrayPool<byte>.Shared.Rent(512);
        try
        {
            bytes = FormatDecimal(val, rented);
            if (bytes >= 0)
            {
                stream.Write(rented, 0, bytes);
                return;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
        stream.WriteByte((byte)'0');
    }

    private static int TrimAndNormalize(Span<byte> buffer, int bytes)
    {
        if (buffer.Slice(0, bytes).IndexOf((byte)'.') > -1)
        {
            for (; bytes > 0; bytes--)
            {
                var b = buffer[bytes - 1];
                if (b != (byte)'0')
                {
                    if (b == (byte)'.')
                    {
                        bytes--;
                    }
                    break;
                }
            }
        }
        if (bytes == 2 && buffer[0] == (byte)'-' && buffer[1] == (byte)'0')
        {
            buffer[0] = (byte)'0';
            return 1;
        }
        if (bytes == 0)
        {
            buffer[0] = (byte)'0';
            return 1;
        }
        return bytes;
    }
}

internal static class FPC<T> where T : IFloatingPoint<T>
{
    private static IFloatingPointConverter Create()
    {
        if (typeof(T) == typeof(decimal))
        {
            return new DecimalFPConverter();
        }
        else if (typeof(T) == typeof(double))
        {
            return new DoubleFPConverter();
        }
        else if (typeof(T) == typeof(float))
        {
            return new FloatFPConverter();
        }
        throw new NotImplementedException("Converter for FloatingPoint: " + typeof(T));
    }

    public static IFloatingPointConverter Util { get; } = Create();

    public static T V1000 { get; } = Util.FromDecimal<T>(1000m);
    public static T V100 { get; } = Util.FromDecimal<T>(100m);
    public static T V180 { get; } = Util.FromDecimal<T>(180m);
    public static T V2 { get; } = Util.FromDecimal<T>(2m);
    public static T V0_5 { get; } = Util.FromDecimal<T>(0.5m);
}
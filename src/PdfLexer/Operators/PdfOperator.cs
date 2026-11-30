using PdfLexer.Content;
using PdfLexer.Content.Model;
using PdfLexer.Lexing;
using System.Buffers.Text;
using System.Numerics;
using System.Text;

namespace PdfLexer.Operators;

public partial interface IPdfOperation
{
    public PdfOperatorType Type { get; }
    public void Serialize(Stream stream);
}


public partial interface IPdfOperation<T> : IPdfOperation where T : struct, IFloatingPoint<T>
{
    public void Apply(ref GfxState<T> state) 
    { }
}


public interface IPathCreatingOp<T> : IPdfOperation<T> where T : struct, IFloatingPoint<T>
{
    public PdfRect<T> GetApproximateBoundingBox(T xpos, T ypos);
    public (T, T) GetFinishingPoint();
}


public partial class PdfOperator
{
    public static bool TryRepair(ParsingContext ctx, ReadOnlySpan<byte> data, List<OperandInfo> info, List<string> types,
        out List<OperandInfo> fixedOps)
    {
        fixedOps = new List<OperandInfo>();
        var reversed = info.ToList();
        reversed.Reverse();
        types = types.ToList();
        types.Reverse();
        var i = 0;
        foreach (var type in types)
        {
            bool matched = false;
            while (i < reversed.Count)
            {
                var current = reversed[i];
                switch (type)
                {
                    case "int":
                        if (current.Type == PdfTokenType.NumericObj)
                        {
                            matched = true;
                        }
                        break;
                    case "decimal":
                    case "T":
                        if (current.Type == PdfTokenType.NumericObj || current.Type == PdfTokenType.DecimalObj)
                        {
                            matched = true;
                        }
                        break;
                    case "PdfName":
                        matched = current.Type == PdfTokenType.NameObj;
                        break;
                    default:
                        break;
                }
                i++;
                if (matched)
                {
                    fixedOps.Add(current);
                    break;
                }
            }
        }

        if (fixedOps.Count == types.Count)
        {
            fixedOps.Reverse();
            return true;
        }
        fixedOps.Clear();
        return false;
    }

    public static PdfOperatorType GetType(ReadOnlySpan<byte> data, int startAt, int length)
    {
        if (startAt < 0 || length <= 0 || startAt + length > data.Length)
        {
            return PdfOperatorType.Unknown;
        }
        int key = 0;
        var end = startAt + length;
        CommonUtil.SkipWhiteSpace(data, ref startAt);
        var tokenLen = end - startAt;
        if (tokenLen <= 0 || tokenLen > 3)
        {
            return PdfOperatorType.Unknown;
        }
        for (int i = 0; i < tokenLen; i++)
        {
            key |= (data[startAt + i] << 8 * i);
        }
        if (key < 30 || (key >= 200 && key <= 203))
        {
            return PdfOperatorType.Unknown;
        }
        return (PdfOperatorType)key;
    }


    internal static IPdfOperation NotImplementedParseOp(ParsingContext ctx, ReadOnlySpan<byte> data, List<OperandInfo> operands)
    {
        throw new NotImplementedException();
    }


    public static double ParseDouble(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out double val, out _))
        {
            ctx.Error("Bad double found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static decimal ParseDecimal(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out decimal val, out _))
        {
            ctx.Error("Bad decimal found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static float ParseFloat(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out float val, out _))
        {
            ctx.Error("Bad float found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static PdfName ParsePdfName(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        return ctx.NameParser.Parse(data.Slice(op.StartAt, op.Length));
    }

    public static PdfString ParsePdfString(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        return ctx.StringParser.Parse(data.Slice(op.StartAt, op.Length));
    }

    public static PdfArray ParsePdfArrayAndLength(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op, out int length)
    {
        var obj = ctx.NestedParser.ParseNestedItem(ctx.CurrentSource?.Document, data, op.StartAt, out length);
        if (obj.Type != PdfObjectType.ArrayObj)
        {
            ctx.Error("Bad array found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
            return new PdfArray();
        }
        return (PdfArray)obj;
    }
    public static PdfArray ParsePdfArray(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        return ParsePdfArrayAndLength(ctx, data, op, out var _);
    }

    public static int Parseint(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out int val, out _))
        {
            ctx.Error("Bad decimal found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static float Parsefloat(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out float val, out _))
        {
            ctx.Error("Bad float found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static double Parsedouble(ParsingContext ctx, ReadOnlySpan<byte> data, OperandInfo op)
    {
        if (!Utf8Parser.TryParse(data.Slice(op.StartAt, op.Length), out double val, out _))
        {
            ctx.Error("Bad double found in content stream: " + Encoding.ASCII.GetString(data.Slice(op.StartAt, op.Length)));
        }
        return val;
    }

    public static void Writedecimal(decimal val, Stream stream) => PdfNumberFormatting.WriteDecimal(val, stream);

    public static void Writedouble(double val, Stream stream) => PdfNumberFormatting.WriteDouble(val, stream);

    public static void Writefloat(float val, Stream stream) => PdfNumberFormatting.WriteFloat(val, stream);


    public static void Writeint(int val, Stream stream)
    {
        Span<byte> buffer = stackalloc byte[35];
        if (!Utf8Formatter.TryFormat(val, buffer, out int bytes))
        {
            throw new ApplicationException("TODO: Unable to write int: " + val.ToString());
        }
        stream.Write(buffer[..bytes]);
    }

    internal static Serializers.Serializers Shared { get; } = new Serializers.Serializers();

    public static void WritePdfName(PdfName val, Stream stream)
    {
        Shared.NameSerializer.WriteToStream(val, stream);
    }

    public static void WritePdfArray(PdfArray val, Stream stream)
    {
        Shared.ArraySerializer.WriteToStream(val, stream);
    }

    public static void WritePdfString(PdfString val, Stream stream)
    {
        Shared.StringSerializer.WriteToStream(val, stream);
    }
}



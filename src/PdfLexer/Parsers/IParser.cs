using System.Buffers;

namespace PdfLexer.Parsers;

internal interface IParser<out T> where T : IPdfObject
{
    /// <summary>
    /// Parses PDF object of type T from the provided buffer.
    /// </summary>
    /// <param name="buffer">Buffer to parse from.</param>
    /// <returns>Parsed object.</returns>
    T Parse(ReadOnlySpan<byte> buffer);

    /// <summary>
    /// Parses PDF object of type T from a portion of the provided buffer.
    /// </summary>
    /// <param name="buffer">Buffer to parse from</param>
    /// <param name="start">Start position</param>
    /// <param name="length">Length of object</param>
    /// <returns>Parsed object.</returns>
    T Parse(ReadOnlySpan<byte> buffer, int start, int length);

    /// <summary>
    /// Parses PDF object of type T from the provided sequence.
    /// </summary>
    /// <param name="sequence">Sequence to parse from</param>
    /// <returns>Parsed object</returns>
    T Parse(in ReadOnlySequence<byte> sequence);

    /// <summary>
    /// Parses PDF object of type T from a portion of the provided sequence.
    /// </summary>
    /// <param name="sequence">Sequence to parse from</param>
    /// <param name="start">Start position</param>
    /// <param name="length">Length of object</param>
    /// <returns>Parsed object</returns>
    T Parse(in ReadOnlySequence<byte> sequence, long start, int length);
}

/// <summary>
/// Base parser with helpers to automatically convert data types to a ReadOnlySpan
/// </summary>
/// <typeparam name="T"></typeparam>
internal abstract class Parser<T> : IParser<T> where T : IPdfObject
{
    public abstract T Parse(ReadOnlySpan<byte> buffer);

    public virtual T Parse(ReadOnlySpan<byte> buffer, int start, int length)
        => Parse(buffer.Slice(start, length));

    public virtual T Parse(in ReadOnlySequence<byte> sequence)
    {
        if (sequence.IsSingleSegment)
        {
            return Parse(sequence.FirstSpan);
        }

        var len = (int)sequence.Length;
        var buffer = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            sequence.CopyTo(buffer);
            Span<byte> buff = buffer;
            return Parse(buff.Slice(0, len));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public virtual T Parse(in ReadOnlySequence<byte> sequence, long start, int length) =>
        Parse(sequence.Slice(start, length));
}


using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PdfLexer.Serializers;

internal class TreeHasher : IDisposable
{
    private readonly Serializers Serializers;
    private readonly RefTracker Tracker;
    private readonly Sha256HashingStream Stream = new();
    private readonly List<PdfIndirectRef> Objs = new();

    public TreeHasher()
    {
        Serializers = new Serializers();
        Tracker = new RefTracker();
    }

    public void Dispose() => Stream.Dispose();


    public int GetQuickHash(IPdfObject obj)
    {
        var o = obj.Resolve();
        Stream.Reset();
        Serializers.SerializeObject(Stream, o, (s, x) => { });
        return Stream.ComputeHash().Hash;
    }

    public PdfStreamHash GetHash(IPdfObject obj)
    {
        Objs.Clear();
        Tracker.Reset();

        if (obj.Type != PdfObjectType.IndirectRefObj)
        {
            obj = PdfIndirectRef.Create(obj);
        }

        CommonUtil.Recurse(obj, new HashSet<PdfIndirectRef>(), x => false, (x, ir) =>
          {
              if (ir != null)
              {
                  Objs.Add(Tracker.Localize(ir));
              }
          }, true);


        Stream.Reset();
        foreach (var item in Objs.OrderBy(x => x.Reference.ObjectNumber))
        {
            Serializers.SerializeObject(Stream, item.GetObject(), (s) =>
            {
                if (Tracker.TryGetLocalRef(s, out var ns, false))
                {
                    return ns;
                }
                throw new ApplicationException("Unlocalized IR during hashing.");
            });
        }

        return Stream.ComputeHash();
    }
}

internal sealed class Sha256HashingStream : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _oneByte = new byte[1];
    public long ByteLength { get; private set; }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => ByteLength;
    public override long Position
    {
        get => ByteLength;
        set => throw new NotSupportedException();
    }

    public void Reset()
    {
        if (ByteLength > 0)
        {
            Span<byte> scratch = stackalloc byte[32];
            _hash.GetHashAndReset(scratch);
            ByteLength = 0;
        }
    }

    public PdfStreamHash ComputeHash()
    {
        Span<byte> digest = stackalloc byte[32];
        _hash.GetHashAndReset(digest);
        long len = ByteLength;
        ByteLength = 0;
        return new PdfStreamHash(
            len,
            BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(0, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(8, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(16, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(24, 8)));
    }

    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        _hash.AppendData(buffer, offset, count);
        ByteLength += count;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _hash.AppendData(buffer);
        ByteLength += buffer.Length;
    }

    public override void WriteByte(byte value)
    {
        _oneByte[0] = value;
        _hash.AppendData(_oneByte, 0, 1);
        ByteLength++;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
        }
        base.Dispose(disposing);
    }
}

class FNVStreamComparison : IEqualityComparer<PdfStreamHash>
{
    public bool Equals(PdfStreamHash x, PdfStreamHash y) => x.Equals(y);

    public int GetHashCode(PdfStreamHash obj) => obj.GetHashCode();

    public static FNVStreamComparison Default = new FNVStreamComparison();
}

readonly struct PdfStreamHash : IEquatable<PdfStreamHash>
{
    public PdfStreamHash(long byteLength, ulong h0, ulong h1, ulong h2, ulong h3)
    {
        ByteLength = byteLength;
        H0 = h0;
        H1 = h1;
        H2 = h2;
        H3 = h3;
    }

    public long ByteLength { get; }
    public ulong H0 { get; }
    public ulong H1 { get; }
    public ulong H2 { get; }
    public ulong H3 { get; }

    public int Hash => GetHashCode();

    public bool Equals(PdfStreamHash other) =>
        ByteLength == other.ByteLength && H0 == other.H0 && H1 == other.H1 && H2 == other.H2 && H3 == other.H3;

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PdfStreamHash other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ByteLength, H0, H1);
}

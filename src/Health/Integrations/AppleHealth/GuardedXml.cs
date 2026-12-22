using System.Text;
using System.Xml;
using Health.Import;

namespace Health.AppleHealth;

/// <summary>
/// The bytes of one XML entry of a ZIP as the reader may see them. It counts what really comes out (size and ratio), takes the DOCTYPE away before the XML reader sees it (Apple's export has an internal DTD, and some versions
/// write a broken one) and refuses a single token of more than 1 MiB, so nothing grows without bound in memory. Forward only.
/// </summary>
internal sealed class GuardedXml : Stream
{
    private const int PrologBytes = 256 * 1024, TokenBytes = 1024 * 1024, RatioFrom = 10 * 1024 * 1024;

    private readonly Stream _inner;
    private readonly ImportLimits _limits;
    private readonly long _packed;
    private byte[]? _head;
    private int _headAt;
    private long _out, _sinceTag;

    public GuardedXml(Stream inner, long packed, ImportLimits limits) => (_inner, _packed, _limits) = (inner, packed, limits);

    public override int Read(Span<byte> buffer)
    {
        _head ??= Prolog();
        if (_headAt < _head.Length)
        {
            var n = Math.Min(buffer.Length, _head.Length - _headAt);
            _head.AsSpan(_headAt, n).CopyTo(buffer);
            _headAt += n;
            return n;
        }
        return Counted(buffer);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    private int Counted(Span<byte> buffer)
    {
        var n = _inner.Read(buffer);
        _out += n;
        if (_out > _limits.MaxUnpacked) throw new ImportRefused(ImportRefused.TooLarge);
        if (_out > RatioFrom && _out / _limits.MaxRatio > _packed) throw new ImportRefused(ImportRefused.Ratio);
        // "<" cannot stand in an attribute value, so the bytes since the last one bound what the reader holds at once
        var last = buffer[..n].LastIndexOf((byte)'<');
        _sinceTag = last < 0 ? _sinceTag + n : n - last;
        if (_sinceTag > TokenBytes) throw new ImportRefused(ImportRefused.Broken);
        return n;
    }

    // the start of the file without its DOCTYPE
    private byte[] Prolog()
    {
        var buffer = new byte[PrologBytes];
        var length = 0;
        for (int n; length < buffer.Length && (n = Counted(buffer.AsSpan(length))) > 0;) length += n;
        var head = buffer.AsSpan(0, length);
        var start = head.IndexOf("<!DOCTYPE"u8);
        var root = head.IndexOf("<HealthData "u8);
        if (start < 0 || (root >= 0 && root < start)) return head.ToArray();
        var rest = head[start..];
        var subset = rest.IndexOf((byte)'[');
        var close = rest.IndexOf((byte)'>');
        int end;
        if (subset >= 0 && subset < close)
        {
            end = -1;
            for (var i = subset; i < rest.Length && end < 0; i++)
            {
                if (rest[i] != ']') continue;
                var j = i + 1;
                while (j < rest.Length && char.IsWhiteSpace((char)rest[j])) j++;
                if (j < rest.Length && rest[j] == '>') end = j;
            }
        }
        else end = close;
        if (end < 0) throw new ImportRefused(ImportRefused.Broken);
        return [.. head[..start], .. rest[(end + 1)..]];
    }

    /// <summary>A reader that resolves nothing, with a bounded table of names.</summary>
    public XmlReader Reader() => XmlReader.Create(this, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        NameTable = new BoundedNames(),
    });

    private sealed class BoundedNames : NameTable
    {
        private int _count;

        public override string Add(string key) => Get(key) ?? (++_count > 10_000 ? throw new ImportRefused(ImportRefused.Broken) : base.Add(key));

        public override string Add(char[] key, int start, int len) => Get(key, start, len) ?? (++_count > 10_000 ? throw new ImportRefused(ImportRefused.Broken) : base.Add(key, start, len));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

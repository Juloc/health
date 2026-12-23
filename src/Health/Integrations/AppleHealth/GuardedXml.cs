using System.Text;
using System.Xml;
using Health.Import;

namespace Health.AppleHealth;

/// <summary>
/// The bytes of one XML entry of a ZIP as the reader may see them. It counts what really comes out (size and ratio), takes the DOCTYPE away before the XML reader sees it (Apple's export has an internal DTD, and some versions
/// write a broken one) and refuses a single token of more than 1 MiB, so nothing grows without bound in memory: a comment and a processing instruction are one token, whatever stands in them. CDATA (an Apple export has
/// none, and its content could be anything) and any other encoding than UTF-8 are refused. Every read looks at the token, so a stop is seen while reading. With <c>probe</c> it ends after 1 MiB and leaves CDATA to the
/// reading itself. Forward only.
/// </summary>
internal sealed class GuardedXml : Stream
{
    private const int PrologBytes = 256 * 1024, TokenBytes = 1024 * 1024, RatioFrom = 10 * 1024 * 1024, ProbeBytes = 1024 * 1024;

    // where the bytes stand: in markup or text, behind "<", "<!" or "<!-", in a comment (and its closing "-", "--"), in a processing instruction (and its "?")
    private enum At { Markup, Open, Bang, BangDash, Comment, CommentDash, CommentEnd, Instruction, InstructionEnd }

    private readonly Stream _inner;
    private readonly ImportLimits _limits;
    private readonly long _packed;
    private readonly CancellationToken _ct;
    private readonly bool _probe;
    private byte[]? _head;
    private int _headAt;
    private long _out, _token;
    private At _at;

    public GuardedXml(Stream inner, long packed, ImportLimits limits, CancellationToken ct, bool probe = false) => (_inner, _packed, _limits, _ct, _probe) = (inner, packed, limits, ct, probe);

    public override int Read(Span<byte> buffer)
    {
        if (_head is null)
        {
            _head = Prolog();
            // the token is counted in what the reader sees: the DTD that was taken away may be broken in any way
            Scan(_head);
        }
        if (_headAt < _head.Length)
        {
            var n = Math.Min(buffer.Length, _head.Length - _headAt);
            _head.AsSpan(_headAt, n).CopyTo(buffer);
            _headAt += n;
            return n;
        }
        var read = Counted(buffer);
        Scan(buffer[..read]);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    private int Counted(Span<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        if (_probe) buffer = buffer[..(int)Math.Min(buffer.Length, ProbeBytes - _out)];
        if (buffer.Length == 0) return 0;
        var n = _inner.Read(buffer);
        _out += n;
        if (_out > _limits.MaxUnpacked) throw new ImportRefused(ImportRefused.TooLarge);
        if (_out > RatioFrom && _out / _limits.MaxRatio > _packed) throw new ImportRefused(ImportRefused.Ratio);
        return n;
    }

    // counts the bytes of the token at hand. "<" starts a new one only outside a comment or instruction; it cannot stand in an attribute value or in text.
    private void Scan(ReadOnlySpan<byte> bytes)
    {
        // no byte of UTF-8 text is zero; UTF-16 and UTF-32 would pass unseen by what follows
        if (bytes.Contains((byte)0)) throw new ImportRefused(ImportRefused.Broken);
        for (var i = 0; i < bytes.Length;)
        {
            if (_at is At.Markup or At.Comment or At.Instruction)
            {
                var found = bytes[i..].IndexOf(_at == At.Markup ? (byte)'<' : _at == At.Comment ? (byte)'-' : (byte)'?');
                _token += found < 0 ? bytes.Length - i : found + 1;
                if (_token > TokenBytes) throw new ImportRefused(ImportRefused.Broken);
                if (found < 0) return;
                i += found + 1;
                if (_at == At.Markup) { _token = 1; _at = At.Open; }
                else _at = _at == At.Comment ? At.CommentDash : At.InstructionEnd;
                continue;
            }
            var b = (char)bytes[i++];
            _token++;
            // "<![" outside a comment is CDATA
            if (_at == At.Bang && b == '[' && !_probe) throw new ImportRefused(ImportRefused.Broken);
            _at = (_at, b) switch
            {
                (At.Open, '!') => At.Bang,
                (At.Open, '?') => At.Instruction,
                (At.Bang, '-') => At.BangDash,
                (At.BangDash, '-') => At.Comment,
                (At.CommentDash, '-') or (At.CommentEnd, '-') => At.CommentEnd,
                (At.CommentEnd, '>') => At.Markup,
                (At.CommentDash, _) or (At.CommentEnd, _) => At.Comment,
                (At.InstructionEnd, '>') => At.Markup,
                (At.InstructionEnd, '?') => At.InstructionEnd,
                (At.InstructionEnd, _) => At.Instruction,
                _ => At.Markup,
            };
        }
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

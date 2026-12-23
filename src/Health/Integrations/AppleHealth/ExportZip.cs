using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Health.Import;

namespace Health.AppleHealth;

/// <summary>
/// The one XML file of an Apple Health <c>export.zip</c>, found by its root element <c>HealthData</c> (the name is in the language of the phone, German: Exportieren.xml). Not the base's <c>ZipFiles</c>: that reads no ZIP64 (the XML
/// may be over 4 GB), takes at most 50 MB in all and unpacks everything twice. Here only one entry is read, once, its bytes counted (<see cref="GuardedXml"/>); no name of an entry is ever a path, nothing is written to disk.
/// At most 5 entries are looked at for the root, each up to 1 MiB. The end record and the list of the ZIP must agree with each other and no two entries may point at the same data.
/// </summary>
internal sealed class ExportZip : IDisposable
{
    private const int EndRecord = 22, ListRecord = 46, Zip64Locator = 20, Candidates = 5;

    private readonly ZipArchive _archive;
    private readonly ZipArchiveEntry _main;
    private readonly long _packed;
    private readonly ImportLimits _limits;
    private readonly CancellationToken _ct;

    private ExportZip(ZipArchive archive, ZipArchiveEntry main, long packed, ImportLimits limits, CancellationToken ct) => (_archive, _main, _packed, _limits, _ct) = (archive, main, packed, limits, ct);

    public GuardedXml OpenMain() => new(_main.Open(), _packed, _limits, _ct);

    public void Dispose() => _archive.Dispose();

    public static ExportZip Open(string path, ImportLimits limits, CancellationToken ct)
    {
        var file = File.OpenRead(path);
        ZipArchive? archive = null;
        try
        {
            CheckDirectory(file, limits);
            file.Position = 0;
            archive = new ZipArchive(file, ZipArchiveMode.Read);
            foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Take(Candidates))
            {
                if (!IsHealthData(entry, file.Length, limits, ct)) continue;
                if (entry.Length > limits.MaxUnpacked) throw new ImportRefused(ImportRefused.TooLarge);
                return new ExportZip(archive, entry, file.Length, limits, ct);
            }
            throw new ImportRefused(ImportRefused.NotHealth);
        }
        catch (Exception e)
        {
            archive?.Dispose();
            file.Dispose();
            if (e is InvalidDataException or NotSupportedException or ArgumentException) throw new ImportRefused(ImportRefused.Zip);
            throw;
        }
    }

    private static bool IsHealthData(ZipArchiveEntry entry, long packed, ImportLimits limits, CancellationToken ct)
    {
        try
        {
            using var xml = new GuardedXml(entry.Open(), packed, limits, ct, probe: true);
            using var reader = xml.Reader();
            return reader.MoveToContent() == XmlNodeType.Element && reader.Name == "HealthData";
        }
        catch (Exception e) when (e is XmlException || e is ImportRefused { Code: ImportRefused.Broken }) { return false; }
    }

    // the list of a ZIP is read into memory as a whole, so its size is bounded before it is read. What the end record says must hold for the file: the reader of .NET takes it on trust.
    private static void CheckDirectory(FileStream file, ImportLimits limits)
    {
        static ImportRefused Refused() => new(ImportRefused.Zip);
        var length = file.Length;
        if (length < EndRecord) throw Refused();
        var tail = new byte[(int)Math.Min(length, EndRecord + ushort.MaxValue)];
        file.Position = length - tail.Length;
        file.ReadExactly(tail);
        var i = tail.Length - EndRecord;
        while (i >= 0 && !tail.AsSpan(i).StartsWith("PK\u0005\u0006"u8)) i--;
        if (i < 0) throw Refused();
        var end = tail.AsSpan(i, EndRecord);
        var at = length - tail.Length + i;
        var here = BinaryPrimitives.ReadUInt16LittleEndian(end[8..]);
        var all = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]), offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        // one disk (a ZIP64 marker in these fields is none), and nothing behind the comment. The ZIP64 form of the list is only needed past 65,534 files or 4 GB of archive, both more than is taken
        if (BinaryPrimitives.ReadUInt16LittleEndian(end[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end[6..]) != 0 || here != all || all == ushort.MaxValue
            || size == uint.MaxValue || offset == uint.MaxValue || i + EndRecord + BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != tail.Length || size > limits.MaxDirectoryBytes) throw Refused();

        // the list ends where the end record begins, or where a ZIP64 end record stands that some programs write without need
        var listEnd = at;
        if (at >= Zip64Locator)
        {
            var locator = new byte[Zip64Locator];
            file.Position = at - Zip64Locator;
            file.ReadExactly(locator);
            if (locator.AsSpan().StartsWith("PK\u0006\u0007"u8)) listEnd = BinaryPrimitives.ReadInt64LittleEndian(locator.AsSpan(8));
        }
        if (offset + size != listEnd) throw Refused();

        var list = new byte[size];
        file.Position = offset;
        file.ReadExactly(list);
        var data = new HashSet<long>();
        var next = 0;
        var count = 0;
        while (next < list.Length)
        {
            var rest = list.AsSpan(next);
            if (rest.Length < ListRecord || !rest.StartsWith("PK\u0001\u0002"u8)) throw Refused();
            int name = BinaryPrimitives.ReadUInt16LittleEndian(rest[28..]), extra = BinaryPrimitives.ReadUInt16LittleEndian(rest[30..]), comment = BinaryPrimitives.ReadUInt16LittleEndian(rest[32..]);
            if (rest.Length < ListRecord + name + extra + comment || !data.Add(LocalOffset(rest, rest.Slice(ListRecord + name, extra)))) throw Refused();
            next += ListRecord + name + extra + comment;
            count++;
        }
        if (count != all) throw Refused();
    }

    // where the data of one entry begins; in the ZIP64 form it stands in the extra field 1, behind the sizes that did not fit either
    private static long LocalOffset(ReadOnlySpan<byte> record, ReadOnlySpan<byte> extra)
    {
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(record[42..]);
        if (offset != uint.MaxValue) return offset;
        var skip = (BinaryPrimitives.ReadUInt32LittleEndian(record[24..]) == uint.MaxValue ? 8 : 0) + (BinaryPrimitives.ReadUInt32LittleEndian(record[20..]) == uint.MaxValue ? 8 : 0);
        while (extra.Length >= 4)
        {
            int id = BinaryPrimitives.ReadUInt16LittleEndian(extra), length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length > extra.Length - 4) break;
            if (id == 1 && length >= skip + 8) return BinaryPrimitives.ReadInt64LittleEndian(extra[(4 + skip)..]);
            extra = extra[(4 + length)..];
        }
        throw new ImportRefused(ImportRefused.Zip);
    }
}

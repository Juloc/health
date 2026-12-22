using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Health.Import;

namespace Health.AppleHealth;

/// <summary>
/// The one XML file of an Apple Health <c>export.zip</c>, found by its root element <c>HealthData</c> (the name is in the language of the phone, German: Exportieren.xml). Not the base's <c>ZipFiles</c>: that reads no ZIP64 (the XML
/// may be over 4 GB), takes at most 50 MB in all and unpacks everything twice. Here only one entry is read, once, its bytes counted (<see cref="GuardedXml"/>); no name of an entry is ever a path, nothing is written to disk.
/// </summary>
internal sealed class ExportZip : IDisposable
{
    private const int EndRecord = 22, Candidates = 50;

    private readonly ZipArchive _archive;
    private readonly ZipArchiveEntry _main;
    private readonly long _packed;
    private readonly ImportLimits _limits;

    private ExportZip(ZipArchive archive, ZipArchiveEntry main, long packed, ImportLimits limits) => (_archive, _main, _packed, _limits) = (archive, main, packed, limits);

    public GuardedXml OpenMain() => new(_main.Open(), _packed, _limits);

    public void Dispose() => _archive.Dispose();

    public static ExportZip Open(string path, ImportLimits limits)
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
                if (!IsHealthData(entry, file.Length, limits)) continue;
                if (entry.Length > limits.MaxUnpacked) throw new ImportRefused(ImportRefused.TooLarge);
                return new ExportZip(archive, entry, file.Length, limits);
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

    private static bool IsHealthData(ZipArchiveEntry entry, long packed, ImportLimits limits)
    {
        try
        {
            using var xml = new GuardedXml(entry.Open(), packed, limits);
            using var reader = xml.Reader();
            return reader.MoveToContent() == XmlNodeType.Element && reader.Name == "HealthData";
        }
        catch (Exception e) when (e is XmlException || e is ImportRefused { Code: ImportRefused.Broken }) { return false; }
    }

    // the list of a ZIP is read into memory as a whole, so its size is bounded before it is read
    private static void CheckDirectory(FileStream file, ImportLimits limits)
    {
        var length = file.Length;
        if (length < EndRecord) throw new ImportRefused(ImportRefused.Zip);
        var tail = new byte[(int)Math.Min(length, EndRecord + ushort.MaxValue)];
        file.Position = length - tail.Length;
        file.ReadExactly(tail);
        for (var i = tail.Length - EndRecord; i >= 0; i--)
        {
            var end = tail.AsSpan(i, EndRecord);
            if (!end.StartsWith("PK\u0005\u0006"u8)) continue;
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            // the ZIP64 form of the list is only needed past 65,534 files or 4 GB of archive, both more than is taken
            if (BinaryPrimitives.ReadUInt16LittleEndian(end[10..]) == ushort.MaxValue || offset == uint.MaxValue) throw new ImportRefused(ImportRefused.Zip);
            var size = length - tail.Length + i - offset;
            if (size < 0 || size > limits.MaxDirectoryBytes) throw new ImportRefused(ImportRefused.Zip);
            return;
        }
        throw new ImportRefused(ImportRefused.Zip);
    }
}

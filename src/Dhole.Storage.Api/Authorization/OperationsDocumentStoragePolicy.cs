using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.Api.Authorization;

/// <summary>Protected Operations documents are immutable physical file versions.
/// The Operations service owns their logical identity, visibility and lifecycle.</summary>
public static class OperationsDocumentStoragePolicy
{
    public const string Source = "DholeOperationsService";
    public const string EntityType = "OperationsCaseStageDocument";
    public const string NormalizedEntityType = "operationscasestagedocument";
    private static readonly byte[] CompoundSignature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];

    public static bool IsSupportedFile(string fileName, string mime, ReadOnlySpan<byte> header) =>
        DetectMimeType(fileName, mime, header) is not null;

    public static string? ValidateFile(string fileName, string? mime, byte[] bytes)
    {
        var canonical = DetectMimeType(fileName, mime, bytes);
        if (canonical is null) return null;
        try
        {
            switch (Path.GetExtension(fileName).ToLowerInvariant())
            {
                case ".docx":
                    return ValidateOfficePackage(bytes, "word/document.xml",
                        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml") ? canonical : null;
                case ".xlsx":
                    return ValidateOfficePackage(bytes, "xl/workbook.xml",
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml") ? canonical : null;
                case ".doc":
                    return ContainsCompoundStream(bytes, "WordDocument") ? canonical : null;
                case ".xls":
                    return ContainsCompoundStream(bytes, "Workbook") || ContainsCompoundStream(bytes, "Book") ? canonical : null;
                case ".svg":
                    using (var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 10_000_000 }))
                        return XDocument.Load(reader).Root?.Name.LocalName == "svg" ? canonical : null;
                default:
                    return canonical;
            }
        }
        catch (InvalidDataException) { return null; }
        catch (XmlException) { return null; }
    }

    // Additional formats are deliberately download-only, never passed to a renderer.
    // The protected upload still requires the fail-closed malware scan and size limit.
    private static readonly HashSet<string> DownloadOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".dot", ".dotx", ".dotm", ".xlsm", ".xlsb", ".xlt", ".xltx", ".xltm", ".xlw", ".pptx", ".ppt", ".pptm", ".pps", ".ppsx", ".ppsm", ".txt", ".rtf", ".csv", ".tsv", ".log", ".odt", ".ods", ".odp", ".eml", ".msg", ".mht", ".mhtml", ".vcf", ".ics", ".ico", ".svg", ".zip", ".rar", ".7z", ".tar", ".gz", ".xml", ".json", ".edi", ".dat", ".djvu", ".xps", ".oxps", ".wps", ".wks", ".wpd", ".123", ".dbf", ".sxw", ".sxc", ".sxi", ".dwg", ".dxf", ".ai", ".eps", ".psd", ".mp3", ".wav", ".m4a", ".ogg", ".mp4", ".mov", ".avi", ".wmv", ".mkv"
    };

    private static bool IsDownloadOnly(string ext, ReadOnlySpan<byte> header)
    {
        if (!DownloadOnly.Contains(ext) || header.IsEmpty ||
            header.StartsWith("MZ"u8) || header.StartsWith(new byte[] { 0x7f, 0x45, 0x4c, 0x46 }) ||
            header.StartsWith("#!"u8) || header.StartsWith(new byte[] { 0xca, 0xfe, 0xba, 0xbe }) ||
            header.StartsWith(new byte[] { 0xbe, 0xba, 0xfe, 0xca }) || header.StartsWith(new byte[] { 0xfe, 0xed, 0xfa, 0xce }) ||
            header.StartsWith(new byte[] { 0xce, 0xfa, 0xed, 0xfe }) ||
            header.StartsWith(new byte[] { 0xfe, 0xed, 0xfa, 0xcf }) ||
            header.StartsWith(new byte[] { 0xcf, 0xfa, 0xed, 0xfe })) return false;
        return ext switch
        {
            ".docm" or ".dotx" or ".dotm" or ".xlsm" or ".xlsb" or ".xltx" or ".xltm" or
            ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".odt" or ".ods" or ".odp" or
            ".xps" or ".oxps" or ".sxw" or ".sxc" or ".sxi" or ".zip" => header.StartsWith("PK\x03\x04"u8) || header.StartsWith("PK\x05\x06"u8),
            ".dot" or ".xlt" or ".ppt" or ".pps" or ".msg" => header.StartsWith(CompoundSignature),
            ".rar" => header.StartsWith("Rar!\x1a\x07"u8),
            ".7z" => header.StartsWith(new byte[] { 0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c }),
            ".gz" => header.StartsWith(new byte[] { 0x1f, 0x8b }),
            ".rtf" => header.StartsWith("{\\rtf"u8),
            ".svg" => header.IndexOf("<svg"u8) >= 0 && (header.IndexOf("</svg>"u8) >= 0 || header.IndexOf("/>"u8) >= 0),
            ".ico" => header.StartsWith(new byte[] { 0, 0, 1, 0 }),
            ".psd" => header.StartsWith("8BPS"u8),
            ".dwg" => header.StartsWith("AC10"u8),
            ".eps" => header.StartsWith("%!PS"u8) || header.StartsWith(new byte[] { 0xc5, 0xd0, 0xd3, 0xc6 }),
            ".wav" or ".avi" => header.StartsWith("RIFF"u8),
            ".ogg" => header.StartsWith("OggS"u8),
            ".djvu" => header.StartsWith("AT&TFORM"u8),
            ".mkv" => header.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }),
            ".mp4" or ".mov" or ".m4a" => header.Length >= 8 && (header[4..8].SequenceEqual("ftyp"u8) || header[4..8].SequenceEqual("moov"u8) || header[4..8].SequenceEqual("mdat"u8)),
            _ => true // Legacy and textual formats have no universal magic; validate by extension and malware scan.
        };
    }

    private static string? DetectMimeType(string fileName, string? mime, ReadOnlySpan<byte> header)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var detected = ext switch
        {
            ".pdf" when header.StartsWith("%PDF-"u8) => "application/pdf",
            ".png" when header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => "image/png",
            ".jpg" or ".jpeg" when header.StartsWith(new byte[] { 255, 216, 255 }) => "image/jpeg",
            ".gif" when header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8) => "image/gif",
            ".webp" when header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8) => "image/webp",
            ".bmp" when header.StartsWith("BM"u8) => "image/bmp",
            ".tif" or ".tiff" when header.StartsWith(new byte[] { 73,73,42,0 }) || header.StartsWith(new byte[] { 77,77,0,42 }) => "image/tiff",
            ".heic" or ".heif" when IsHeif(header) => ext == ".heic" ? "image/heic" : "image/heif",
            ".doc" when header.StartsWith(CompoundSignature) => "application/msword",
            ".xls" when header.StartsWith(CompoundSignature) => "application/vnd.ms-excel",
            ".docx" when header.StartsWith("PK\x03\x04"u8) => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" when header.StartsWith("PK\x03\x04"u8) => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => null
        };
        if (detected is null) return IsDownloadOnly(ext, header) ? "application/octet-stream" : null;

        var supplied = mime?.Split(';', 2)[0].Trim().ToLowerInvariant();
        return supplied is null or "" or "application/octet-stream" ||
               supplied == detected ||
               detected == "image/bmp" && (supplied is "image/x-ms-bmp" or "image/x-bmp") ||
               (detected is "image/heic" or "image/heif") && (supplied is "image/heic" or "image/heif") ||
               detected == "application/vnd.ms-excel" && (supplied is "application/x-msexcel" or "application/x-excel")
            ? detected : null;
    }

    private static bool IsHeif(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12 || !header[4..8].SequenceEqual("ftyp"u8)) return false;
        var boxSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
        if (boxSize < 16) return false;
        var limit = (int)Math.Min(Math.Min(boxSize, (uint)header.Length), 256u);
        for (var i = 8; i + 4 <= limit; i += 4)
        {
            if (i == 12) continue;
            var brand = header.Slice(i, 4);
            if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) ||
                brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8) ||
                brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("hevx"u8)) return true;
        }
        return false;
    }

    private static bool ContainsCompoundStream(byte[] bytes, string name)
    {
        // Inspect actual CFB directory sectors, rather than accepting a filename
        // or raw occurrence of a stream name in arbitrary embedded content.
        if (bytes.Length < 512) return false;
        var shift = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(30, 2));
        if (shift is not (9 or 12) || bytes.Length < 1 << shift) return false;
        var sectorSize = 1 << shift;
        var sectorCount = bytes.Length / sectorSize - 1;
        uint ReadUInt32(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
        bool ValidSector(uint sector) => sector < sectorCount;
        int SectorOffset(uint sector) => checked(((int)sector + 1) * sectorSize);
        var fatCount = ReadUInt32(44);
        if (fatCount == 0 || fatCount > sectorCount) return false;
        var fat = new List<uint>();
        for (var offset = 76; offset < 512 && fat.Count < fatCount; offset += 4)
        {
            var sector = ReadUInt32(offset);
            if (!ValidSector(sector)) return false;
            fat.Add(sector);
        }
        var difat = ReadUInt32(68);
        var difatCount = ReadUInt32(72);
        var visitedDifat = new HashSet<uint>();
        for (uint index = 0; index < difatCount && fat.Count < fatCount; index++)
        {
            if (!ValidSector(difat) || !visitedDifat.Add(difat)) return false;
            var offset = SectorOffset(difat);
            for (var slot = 0; slot < sectorSize - 4 && fat.Count < fatCount; slot += 4)
            {
                var sector = ReadUInt32(offset + slot);
                if (!ValidSector(sector)) return false;
                fat.Add(sector);
            }
            difat = ReadUInt32(offset + sectorSize - 4);
        }
        if (fat.Count != fatCount || fat.Distinct().Count() != fat.Count) return false;
        var encoded = Encoding.Unicode.GetBytes(name + "\0");
        var entriesPerFat = sectorSize / 4;
        var directory = ReadUInt32(48);
        var visitedDirectory = new HashSet<uint>();
        while (ValidSector(directory))
        {
            if (!visitedDirectory.Add(directory)) return false;
            var offset = SectorOffset(directory);
            for (var slot = 0; slot < sectorSize; slot += 128)
            {
                var entry = bytes.AsSpan(offset + slot, 128);
                if (entry[66] == 2 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]) == encoded.Length &&
                    entry.StartsWith(encoded)) return true;
            }
            var fatSector = directory / (uint)entriesPerFat;
            if (fatSector >= fat.Count) return false;
            directory = ReadUInt32(SectorOffset(fat[(int)fatSector]) + (int)(directory % (uint)entriesPerFat) * 4);
        }
        return false;
    }

    private static bool ValidateOfficePackage(byte[] bytes, string partName, string partMime)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (archive.Entries.Count > 4096 || archive.Entries.Sum(x => x.Length) > 256L * 1024 * 1024) return false;
        if (archive.Entries.Any(x => x.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                                    x.FullName.Contains("..", StringComparison.Ordinal) ||
                                    x.FullName.Contains('\\'))) return false;
        var types = archive.GetEntry("[Content_Types].xml");
        var main = archive.GetEntry(partName);
        if (types is null || main is null || types.Length > 1024 * 1024 || main.Length == 0) return false;
        using var reader = XmlReader.Create(types.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        var xml = XDocument.Load(reader);
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        return xml.Root?.Name == ns + "Types" && xml.Root.Elements(ns + "Override").Any(x =>
            (string?)x.Attribute("PartName") == "/" + partName &&
            (string?)x.Attribute("ContentType") == partMime);
    }

    public static bool IsReserved(string? entityType) =>
        string.Equals(entityType?.Trim(), EntityType, StringComparison.OrdinalIgnoreCase);

    public static IQueryable<StorageFile> ExcludeProtected(IQueryable<StorageFile> files) =>
        files.Where(f => !f.References.Any(r => r.EntityType.Trim().ToLower() == NormalizedEntityType));

    // Attest the physical version used by Operations, not a mutable general-storage pointer.
    public static Guid? ImmutableArtifactVersion(StorageFile file, Guid stageId)
    {
        if (!MatchesStage(file, stageId) || file.Checksum is not { Length: 64 } ||
            !file.Checksum.All(Uri.IsHexDigit) || file.SizeInBytes <= 0 || file.Versions.Count != 1)
            return null;
        var version = file.Versions.Single();
        return !version.IsDeleted && version.VersionNumber == 1 && version.FileId == file.Id &&
            version.Path == file.Path && version.SizeInBytes == file.SizeInBytes &&
            string.Equals(version.Checksum, file.Checksum, StringComparison.OrdinalIgnoreCase)
            ? version.Id : null;
    }

    public static bool MatchesStage(StorageFile file, Guid stageId) =>
        stageId != Guid.Empty && !file.IsDeleted && file.CurrentVersionNumber == 1 &&
        file.References.Count == 1 && file.References.All(r =>
            !r.IsDeleted && r.SourceService == Source && r.EntityType == EntityType && r.EntityId == stageId);
}

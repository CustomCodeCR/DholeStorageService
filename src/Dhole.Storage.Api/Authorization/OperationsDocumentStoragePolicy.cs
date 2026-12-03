using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.Api.Authorization;

/// <summary>Reserved namespace for new Operations document references. The
/// generic Storage API must not serve or mutate these files by UUID alone.</summary>
public static class OperationsDocumentStoragePolicy
{
    public const string Source = "DholeOperationsService";
    public const string EntityType = "OperationsCaseStageDocument";
    public const string NormalizedEntityType = "operationscasestagedocument";

    public const string WordMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string ExcelMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static bool IsSupportedFile(string fileName, string mime, ReadOnlySpan<byte> header)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return (mime.ToLowerInvariant(), ext) switch
        {
            ("application/pdf", ".pdf") => header.StartsWith("%PDF-"u8),
            ("image/png", ".png") => header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            ("image/jpeg", ".jpg" or ".jpeg") => header.StartsWith(new byte[] { 255, 216, 255 }),
            ("image/gif", ".gif") => header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8),
            ("image/webp", ".webp") => header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    // Header checks alone cannot distinguish an Office document from an arbitrary ZIP.
    // Inspect the package without extracting any entries to disk.
    public static bool IsSupportedContent(string fileName, string mime, Stream stream, ReadOnlySpan<byte> header)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".docx" or ".xlsx")) return IsSupportedFile(fileName, mime, header);
        if (!string.Equals(mime, ext == ".docx" ? WordMime : ExcelMime, StringComparison.OrdinalIgnoreCase) ||
            !header.StartsWith(new byte[] { 80, 75, 3, 4 }) || !stream.CanSeek) return false;
        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count is 0 or > 4096) return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (name.Length > 512 || name.StartsWith('/') || name.Contains('\\') || name.Contains(':') ||
                    name.Split('/').Any(part => part is ".." or ".") || !names.Add(name) ||
                    name.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("/activeX/", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("/customUI/", StringComparison.OrdinalIgnoreCase)) return false;
                if (entry.Length > 64L * 1024 * 1024 || entry.Length > 128L * 1024 * 1024 - total) return false;
                total += entry.Length;
                if (name.EndsWith('/')) continue;
                // Conservative package part allowlist: no binary/embedded objects, scripts or nested archives.
                if (Path.GetExtension(name).ToLowerInvariant() is not
                    (".xml" or ".rels" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff"))
                    return false;
            }
            var mainPart = ext == ".docx" ? "word/document.xml" : "xl/workbook.xml";
            var expectedType = ext == ".docx" ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"
                : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
            var manifest = archive.GetEntry("[Content_Types].xml");
            if (manifest is null || manifest.Length is <= 0 or > 1024 * 1024 || archive.GetEntry(mainPart) is null ||
                archive.GetEntry("_rels/.rels") is null) return false;
            using var reader = XmlReader.Create(manifest.Open(), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024,
                CloseInput = true
            });
            var types = XDocument.Load(reader);
            XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
            if (types.Root?.Name != ns + "Types") return false;
            var declarations = types.Root.Elements().ToArray();
            if (declarations.Any(e =>
            {
                var type = ((string?)e.Attribute("ContentType") ?? "").ToLowerInvariant();
                return type.Contains("macroenabled") || type.Contains("vba") || type.Contains("activex") ||
                    type.Contains("oleobject") || type.Contains("javascript") || type.Contains("executable");
            })) return false;
            return declarations.Any(e => e.Name == ns + "Override" &&
                (string?)e.Attribute("PartName") == "/" + mainPart && (string?)e.Attribute("ContentType") == expectedType);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsReserved(string? entityType) =>
        string.Equals(entityType?.Trim(), EntityType, StringComparison.OrdinalIgnoreCase);

    public static IQueryable<StorageFile> ExcludeProtected(IQueryable<StorageFile> files) =>
        files.Where(f => !f.References.Any(r => r.EntityType.Trim().ToLower() == NormalizedEntityType));

    public static bool MatchesStage(StorageFile file, Guid stageId) =>
        stageId != Guid.Empty && !file.IsDeleted && file.CurrentVersionNumber == 1 &&
        file.References.Count == 1 && file.References.All(r =>
            !r.IsDeleted && r.SourceService == Source && r.EntityType == EntityType && r.EntityId == stageId);
}

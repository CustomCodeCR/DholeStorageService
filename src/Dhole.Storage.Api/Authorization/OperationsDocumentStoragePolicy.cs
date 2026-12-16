using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.Api.Authorization;

/// <summary>Reserved namespace for new Operations document references. The
/// generic Storage API must not serve or mutate these files by UUID alone.</summary>
public static class OperationsDocumentStoragePolicy
{
    public const string Source = "DholeOperationsService";
    public const string EntityType = "OperationsCaseStageDocument";
    public const string NormalizedEntityType = "operationscasestagedocument";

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

    public static bool IsReserved(string? entityType) =>
        string.Equals(entityType?.Trim(), EntityType, StringComparison.OrdinalIgnoreCase);

    public static IQueryable<StorageFile> ExcludeProtected(IQueryable<StorageFile> files) =>
        files.Where(f => !f.References.Any(r => r.EntityType.Trim().ToLower() == NormalizedEntityType));

    public static bool MatchesStage(StorageFile file, Guid stageId) =>
        stageId != Guid.Empty && !file.IsDeleted && file.CurrentVersionNumber == 1 &&
        file.References.Count == 1 && file.References.All(r =>
            !r.IsDeleted && r.SourceService == Source && r.EntityType == EntityType && r.EntityId == stageId);
}

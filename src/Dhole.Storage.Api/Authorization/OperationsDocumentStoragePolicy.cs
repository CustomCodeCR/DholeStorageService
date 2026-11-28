using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.Api.Authorization;

/// <summary>Reserved namespace for new Operations document references. The
/// generic Storage API must not serve or mutate these files by UUID alone.</summary>
public static class OperationsDocumentStoragePolicy
{
    public const string Source = "DholeOperationsService";
    public const string EntityType = "OperationsCaseStageDocument";
    public const string NormalizedEntityType = "operationscasestagedocument";

    public static bool IsReserved(string? entityType) =>
        string.Equals(entityType?.Trim(), EntityType, StringComparison.OrdinalIgnoreCase);

    public static IQueryable<StorageFile> ExcludeProtected(IQueryable<StorageFile> files) =>
        files.Where(f => !f.References.Any(r => r.EntityType.Trim().ToLower() == NormalizedEntityType));

    public static bool MatchesStage(StorageFile file, Guid stageId) =>
        stageId != Guid.Empty && !file.IsDeleted && file.CurrentVersionNumber == 1 &&
        file.References.Count == 1 && file.References.All(r =>
            !r.IsDeleted && r.SourceService == Source && r.EntityType == EntityType && r.EntityId == stageId);
}

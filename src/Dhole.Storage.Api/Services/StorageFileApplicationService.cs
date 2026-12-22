using System.Text.Json;
using Dhole.Storage.Api.Authorization;
using Dhole.Storage.Application.Abstractions.Auditing;
using Dhole.Storage.Application.Abstractions.Services;
using Dhole.Storage.Application.Abstractions.Storage;
using Dhole.Storage.Contracts.Files.Response;
using Dhole.Storage.Domain.Files.Enums;
using Dhole.Storage.Domain.Providers.Entities;
using Dhole.Storage.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.Api.Services;

public sealed class StorageFileApplicationService(
    ServiceDbContext dbContext,
    IStorageObjectStoreResolver objectStoreResolver,
    IFileNameGenerator fileNameGenerator,
    IPathResolver pathResolver,
    IChecksumService checksumService,
    IStorageAuditService auditService,
    IConfiguration configuration,
    ILogger<StorageFileApplicationService> logger,
    IOperationsDocumentMalwareScanner? malwareScanner = null
)
{
    private readonly long _maximumFileSizeBytes = ReadPositiveLong(
        configuration["Storage:MaximumFileSizeBytes"],
        100L * 1024L * 1024L
    );

    public async Task<StoredFileResponse> UploadAsync(
        IFormFile formFile,
        string sourceService,
        string entityType,
        Guid entityId,
        Guid? providerId,
        string? metadataJson,
        Guid? actorUserId,
        CancellationToken cancellationToken,
        bool authorizedOperationsDocument = false,
        Guid? operationsUploadId = null
    )
    {
        if (!authorizedOperationsDocument)
            return await UploadCoreAsync(formFile, sourceService, entityType, entityId, providerId,
                metadataJson, actorUserId, cancellationToken, false, operationsUploadId);

        // Npgsql retry-on-failure requires the user transaction to run inside
        // the execution strategy. Keep the identity stable across attempts.
        var requestId = operationsUploadId ?? Guid.NewGuid();
        var strategy = dbContext.Database.CreateExecutionStrategy();
        var attempted = false;
        return await strategy.ExecuteAsync(async () =>
        {
            if (attempted) dbContext.ChangeTracker.Clear();
            attempted = true;
            return await UploadCoreAsync(formFile, sourceService, entityType, entityId, providerId,
                metadataJson, actorUserId, cancellationToken, true, requestId);
        });
    }

    private async Task<StoredFileResponse> UploadCoreAsync(
        IFormFile formFile, string sourceService, string entityType, Guid entityId,
        Guid? providerId, string? metadataJson, Guid? actorUserId, CancellationToken cancellationToken,
        bool authorizedOperationsDocument, Guid? operationsUploadId)
    {
        if (OperationsDocumentStoragePolicy.IsReserved(entityType) &&
            (!authorizedOperationsDocument || sourceService != OperationsDocumentStoragePolicy.Source ||
             entityType != OperationsDocumentStoragePolicy.EntityType))
            throw new InvalidOperationException("Use the authorized Operations document upload.");
        ValidateReference(sourceService, entityType, entityId);
        ValidateFile(formFile);
        ValidateMetadata(metadataJson);

        var provider = await ResolveProviderAsync(providerId, cancellationToken);
        var bytes = await ReadFormFileAsync(formFile, cancellationToken);
        var contentType = string.IsNullOrWhiteSpace(formFile.ContentType) ? "application/octet-stream" : formFile.ContentType.Trim();
        if (authorizedOperationsDocument)
        {
            contentType = OperationsDocumentStoragePolicy.ValidateFile(formFile.FileName, formFile.ContentType, bytes)
                ?? throw new InvalidOperationException("OPERATIONS_DOCUMENT_FORMAT_INVALID");
            if (malwareScanner is null) throw new OperationsDocumentMalwareUnavailableException();
            await malwareScanner.ScanAsync(bytes, cancellationToken);
            if (contentType.StartsWith("image/", StringComparison.Ordinal) &&
                !await OperationsDocumentPreview.IsDecodableImageAsync(bytes, contentType, cancellationToken))
                throw new InvalidOperationException("OPERATIONS_DOCUMENT_FORMAT_INVALID");
        }
        await using var contentStream = new MemoryStream(bytes, writable: false);
        var checksum = await checksumService.CalculateAsync(contentStream, cancellationToken);

        // Protected document registration owns a distinct immutable Storage ID.
        // Content hashes verify integrity, not the identity of an intentional upload.
        // Serialize only retries of the same actor/stage/request across replicas.
        await using var uploadTransaction = authorizedOperationsDocument
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (authorizedOperationsDocument)
        {
            if (actorUserId is not Guid actor || actor == Guid.Empty || operationsUploadId == Guid.Empty)
                throw new InvalidOperationException("Invalid protected upload identity.");
            var requestId = operationsUploadId ?? Guid.NewGuid();
            metadataJson = JsonSerializer.Serialize(new { operationsUploadId = requestId, actorUserId = actor });
            var lockKey = $"storage:operations-upload:{entityId:N}:{actor:N}:{requestId:N}";
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", cancellationToken);
        }

        var candidates = dbContext.Files.AsNoTracking().Include(x => x.References)
            .Where(x => !x.IsDeleted && x.Status == FileStatus.Uploaded &&
                x.References.Any(r => r.SourceService == sourceService &&
                    r.EntityType == entityType && r.EntityId == entityId));
        var existing = authorizedOperationsDocument
            ? await candidates.SingleOrDefaultAsync(x =>
                EF.Functions.JsonContains(x.MetadataJson!, metadataJson!), cancellationToken)
            : await candidates.FirstOrDefaultAsync(x => x.Checksum == checksum, cancellationToken);
        if (authorizedOperationsDocument && existing is not null &&
            (existing.Checksum != checksum || existing.OriginalFileName != Path.GetFileName(formFile.FileName) ||
             existing.ContentType != contentType))
            throw new InvalidOperationException("Protected upload identity already used for different content or file name.");

        if (existing is not null)
        {
            var existingProvider = existing.ProviderId == provider.Id
                ? provider
                : await dbContext.Providers.AsNoTracking().FirstAsync(
                    x => x.Id == existing.ProviderId,
                    cancellationToken
                );
            var existingObjectStore = objectStoreResolver.Resolve(existingProvider.ProviderType);
            var physicalObjectExists = await existingObjectStore.ExistsAsync(
                existing.Path,
                existingProvider.Configuration,
                cancellationToken
            );

            if (!physicalObjectExists)
            {
                logger.LogWarning(
                    "El registro {FileId} existe pero el objeto físico {StoragePath} no. Se intentará reparar desde el archivo recibido.",
                    existing.Id,
                    existing.Path
                );

                await using var repairStream = new MemoryStream(bytes, writable: false);
                await existingObjectStore.WriteAsync(
                    existing.Path,
                    repairStream,
                    existing.ContentType,
                    existingProvider.Configuration,
                    cancellationToken
                );

                await EnsurePhysicalObjectExistsAsync(
                    existingObjectStore,
                    existing.Path,
                    existingProvider.Configuration,
                    cancellationToken
                );

                logger.LogInformation(
                    "Se reparó el objeto físico del archivo {FileId} en {StoragePath}.",
                    existing.Id,
                    existing.Path
                );
            }

            if (uploadTransaction is not null) await uploadTransaction.CommitAsync(cancellationToken);
            return ToStoredResponse(existing, existingProvider);
        }

        var extension = Path.GetExtension(formFile.FileName);
        var storedFileName = fileNameGenerator.GenerateStoredFileName(
            formFile.FileName,
            extension
        );
        var storagePath = pathResolver.ResolveFilePath(
            sourceService,
            entityType,
            entityId,
            storedFileName
        );
        var objectStore = objectStoreResolver.Resolve(provider.ProviderType);

        await using var uploadStream = new MemoryStream(bytes, writable: false);
        await objectStore.WriteAsync(
            storagePath,
            uploadStream,
            contentType,
            provider.Configuration,
            cancellationToken
        );

        await EnsurePhysicalObjectExistsAsync(
            objectStore,
            storagePath,
            provider.Configuration,
            cancellationToken
        );

        StoredFileResponse stored;
        try
        {
            var file = StorageFile.Upload(
                provider.Id,
                sourceService.Trim(),
                entityType.Trim(),
                entityId,
                Path.GetFileName(formFile.FileName),
                storedFileName,
                contentType,
                string.IsNullOrWhiteSpace(extension) ? null : extension.ToLowerInvariant(),
                bytes.LongLength,
                storagePath,
                checksum,
                metadataJson,
                actorUserId
            );

            dbContext.Files.Add(file);
            await auditService.PublishAsync(
                new StorageAuditEvent(
                    "storage.file.uploaded",
                    "Upload",
                    "File",
                    file.Id,
                    actorUserId,
                    After: new
                    {
                        file.Id,
                        file.ProviderId,
                        SourceService = sourceService,
                        EntityType = entityType,
                        EntityId = entityId,
                        file.OriginalFileName,
                        file.ContentType,
                        file.SizeInBytes,
                        file.Checksum,
                        file.Path,
                        file.MetadataJson,
                    }
                ),
                cancellationToken
            );
            await dbContext.SaveChangesAsync(cancellationToken);

            stored = ToStoredResponse(file, provider);
        }
        catch
        {
            await TryDeletePhysicalObjectAsync(
                objectStore,
                storagePath,
                provider.Configuration,
                cancellationToken
            );
            throw;
        }
        // A commit response can be ambiguous; do not delete a potentially committed object.
        // The same request identity can safely reconcile it on retry.
        if (uploadTransaction is not null) await uploadTransaction.CommitAsync(cancellationToken);
        return stored;
    }

    public async Task<StoredFileResponse> UploadVersionAsync(
        Guid fileId,
        IFormFile formFile,
        Guid? actorUserId,
        CancellationToken cancellationToken
    )
    {
        ValidateFile(formFile);

        var file = await GetFileWithDetailsAsync(fileId, cancellationToken);
        var provider = await dbContext.Providers.FirstOrDefaultAsync(
            x => x.Id == file.ProviderId && !x.IsDeleted,
            cancellationToken
        ) ?? throw new KeyNotFoundException("El proveedor del archivo no existe.");

        if (!provider.IsActive)
        {
            throw new InvalidOperationException("El proveedor de almacenamiento está inactivo.");
        }

        var reference = file.References.FirstOrDefault()
            ?? throw new InvalidOperationException("El archivo no tiene una referencia de origen.");
        var bytes = await ReadFormFileAsync(formFile, cancellationToken);
        await using var checksumStream = new MemoryStream(bytes, writable: false);
        var checksum = await checksumService.CalculateAsync(checksumStream, cancellationToken);
        var nextVersion = file.Versions.Count == 0
            ? 1
            : file.Versions.Max(x => x.VersionNumber) + 1;
        var storedFileName = fileNameGenerator.GenerateVersionedStoredFileName(
            file.Id,
            nextVersion,
            formFile.FileName,
            Path.GetExtension(formFile.FileName)
        );
        var storagePath = pathResolver.ResolveVersionPath(
            reference.SourceService,
            reference.EntityType,
            reference.EntityId,
            file.Id,
            nextVersion,
            storedFileName
        );
        var contentType = string.IsNullOrWhiteSpace(formFile.ContentType)
            ? file.ContentType
            : formFile.ContentType.Trim();
        var objectStore = objectStoreResolver.Resolve(provider.ProviderType);

        await using var uploadStream = new MemoryStream(bytes, writable: false);
        await objectStore.WriteAsync(
            storagePath,
            uploadStream,
            contentType,
            provider.Configuration,
            cancellationToken
        );

        await EnsurePhysicalObjectExistsAsync(
            objectStore,
            storagePath,
            provider.Configuration,
            cancellationToken
        );

        try
        {
            var version = file.AddVersion(
                storedFileName,
                storagePath,
                bytes.LongLength,
                checksum,
                actorUserId
            );
            file.SetCurrentVersion(version.VersionNumber, actorUserId);

            await auditService.PublishAsync(
                new StorageAuditEvent(
                    "storage.file.version-uploaded",
                    "UploadVersion",
                    "File",
                    file.Id,
                    actorUserId,
                    After: new
                    {
                        FileId = file.Id,
                        VersionId = version.Id,
                        version.VersionNumber,
                        version.StoredFileName,
                        version.SizeInBytes,
                        version.Checksum,
                        version.Path,
                    }
                ),
                cancellationToken
            );
            await dbContext.SaveChangesAsync(cancellationToken);
            return ToStoredResponse(file, provider);
        }
        catch
        {
            await TryDeletePhysicalObjectAsync(
                objectStore,
                storagePath,
                provider.Configuration,
                cancellationToken
            );
            throw;
        }
    }

    public async Task<BrowseStorageFilesResponse> BrowseAsync(
        int pageNumber,
        int pageSize,
        string? search,
        string? contentType,
        string? sourceService,
        string? entityType,
        Guid? providerId,
        CancellationToken cancellationToken
    )
    {
        var page = Math.Max(1, pageNumber);
        var size = Math.Clamp(pageSize, 1, 100);
        var query = OperationsDocumentStoragePolicy.ExcludeProtected(dbContext.Files.AsNoTracking().Where(x => !x.IsDeleted));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var rawSearch = search.Trim();
            var term = rawSearch.ToLowerInvariant();
            var hasEntityId = Guid.TryParse(rawSearch, out var entityIdSearch);
            query = query.Where(x =>
                x.OriginalFileName.ToLower().Contains(term)
                || x.StoredFileName.ToLower().Contains(term)
                || (x.Checksum != null && x.Checksum.ToLower().Contains(term))
                || x.References.Any(r =>
                    r.SourceService.ToLower().Contains(term)
                    || r.EntityType.ToLower().Contains(term)
                    || (hasEntityId && r.EntityId == entityIdSearch)
                )
            );
        }

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            var normalizedContentType = contentType.Trim().ToLowerInvariant();
            query = query.Where(x => x.ContentType.ToLower().Contains(normalizedContentType));
        }

        if (!string.IsNullOrWhiteSpace(sourceService))
        {
            var normalizedSource = sourceService.Trim().ToLowerInvariant();
            query = query.Where(x =>
                x.References.Any(r => r.SourceService.ToLower() == normalizedSource)
            );
        }

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var normalizedEntityType = entityType.Trim().ToLowerInvariant();
            query = query.Where(x =>
                x.References.Any(r => r.EntityType.ToLower() == normalizedEntityType)
            );
        }

        if (providerId.HasValue)
        {
            query = query.Where(x => x.ProviderId == providerId.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var files = await query
            .Include(x => x.References)
            .Include(x => x.Versions)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);

        var providerIds = files.Select(x => x.ProviderId).Distinct().ToArray();
        var providers = await dbContext.Providers.AsNoTracking()
            .Where(x => providerIds.Contains(x.Id) && !x.IsDeleted)
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var items = files.Select(file =>
        {
            providers.TryGetValue(file.ProviderId, out var provider);
            var reference = file.References.FirstOrDefault();

            return new StorageFileListItemDto(
                file.Id,
                file.ProviderId,
                provider?.Name ?? "Proveedor no disponible",
                provider?.ProviderType.ToString() ?? "Unknown",
                file.OriginalFileName,
                file.ContentType,
                file.Extension,
                file.SizeInBytes,
                file.Checksum,
                file.Status.ToString(),
                file.CurrentVersionNumber,
                file.CreatedAtUtc,
                reference?.SourceService,
                reference?.EntityType,
                reference?.EntityId,
                file.References.Count,
                file.Versions.Count,
                file.MetadataJson
            );
        }).ToArray();

        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)size);
        return new BrowseStorageFilesResponse(items, totalCount, page, size, totalPages);
    }

    public async Task<StorageSummaryDto> GetSummaryAsync(CancellationToken cancellationToken)
    {
        var files = OperationsDocumentStoragePolicy.ExcludeProtected(dbContext.Files.AsNoTracking().Where(x => !x.IsDeleted));
        var totalFiles = await files.CountAsync(cancellationToken);
        var totalSize = await files.Select(x => (long?)x.SizeInBytes).SumAsync(cancellationToken) ?? 0L;
        var imageFiles = await files.CountAsync(
            x => x.ContentType.ToLower().StartsWith("image/"),
            cancellationToken
        );
        var pdfFiles = await files.CountAsync(
            x => x.ContentType.ToLower() == "application/pdf" || x.Extension == ".pdf",
            cancellationToken
        );
        var providerCount = await dbContext.Providers.AsNoTracking()
            .CountAsync(x => !x.IsDeleted, cancellationToken);
        var activeProviderCount = await dbContext.Providers.AsNoTracking()
            .CountAsync(x => !x.IsDeleted && x.IsActive, cancellationToken);

        return new StorageSummaryDto(
            totalFiles,
            totalSize,
            imageFiles,
            pdfFiles,
            Math.Max(0, totalFiles - imageFiles - pdfFiles),
            providerCount,
            activeProviderCount
        );
    }

    public async Task<FileDto?> GetAsync(Guid fileId, CancellationToken cancellationToken)
    {
        var file = await OperationsDocumentStoragePolicy.ExcludeProtected(dbContext.Files.AsNoTracking())
            .Include(x => x.References)
            .Include(x => x.Versions)
            .FirstOrDefaultAsync(x => x.Id == fileId && !x.IsDeleted, cancellationToken);

        return file is null ? null : ToDto(file);
    }

    public async Task<IReadOnlyCollection<FileDto>> GetByEntityAsync(
        string sourceService,
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken
    )
    {
        var source = sourceService.Trim();
        var type = entityType.Trim();

        var files = await OperationsDocumentStoragePolicy.ExcludeProtected(dbContext.Files.AsNoTracking())
            .Include(x => x.References)
            .Include(x => x.Versions)
            .Where(x =>
                !x.IsDeleted
                && x.References.Any(r =>
                    r.SourceService == source && r.EntityType == type && r.EntityId == entityId
                )
            )
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return files.Select(ToDto).ToArray();
    }

    public async Task<DownloadFileDto> DownloadAsync(
        Guid fileId,
        CancellationToken cancellationToken,
        Guid? authorizedStageId = null,
        bool dataExtractionOnly = false
    )
    {
        var file = await GetFileWithDetailsAsync(fileId, cancellationToken, authorizedStageId);
        if (dataExtractionOnly && (file.References.Count == 0 || file.References.Any(r =>
            !GeneralStorageAuthorization.IsExtractionReference(r.SourceService, r.EntityType))))
            throw new KeyNotFoundException("El archivo no existe.");
        var provider = await dbContext.Providers.AsNoTracking().FirstOrDefaultAsync(
            x => x.Id == file.ProviderId && !x.IsDeleted,
            cancellationToken
        ) ?? throw new KeyNotFoundException("El proveedor del archivo no existe.");
        var objectStore = objectStoreResolver.Resolve(provider.ProviderType);
        var result = await objectStore.ReadAsync(
            file.Path,
            provider.Configuration,
            cancellationToken
        );

        if (authorizedStageId.HasValue && !string.IsNullOrWhiteSpace(file.Checksum))
        {
            var returnedChecksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(result.Content));
            if (!string.Equals(returnedChecksum, file.Checksum, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogError("Protected file integrity mismatch for {FileId}.", file.Id);
                throw new IOException("OPERATIONS_DOCUMENT_INTEGRITY_INVALID");
            }
        }

        await auditService.PublishAsync(
            new StorageAuditEvent(
                "storage.file.downloaded",
                "Download",
                "File",
                file.Id,
                Payload: new
                {
                    file.OriginalFileName,
                    file.ContentType,
                    file.SizeInBytes,
                    file.Checksum,
                }
            ),
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);

        return new DownloadFileDto(
            new MemoryStream(result.Content, writable: false),
            file.OriginalFileName,
            result.ContentType ?? file.ContentType,
            result.Content.LongLength
        );
    }

    public async Task ChangeCurrentVersionAsync(
        Guid fileId,
        int versionNumber,
        Guid? actorUserId,
        CancellationToken cancellationToken
    )
    {
        var file = await GetFileWithDetailsAsync(fileId, cancellationToken);
        var before = file.CurrentVersionNumber;
        file.SetCurrentVersion(versionNumber, actorUserId);

        await auditService.PublishAsync(
            new StorageAuditEvent(
                "storage.file.current-version-changed",
                "ChangeCurrentVersion",
                "File",
                file.Id,
                actorUserId,
                Before: new { VersionNumber = before },
                After: new { VersionNumber = file.CurrentVersionNumber }
            ),
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(
        Guid fileId,
        Guid? actorUserId,
        CancellationToken cancellationToken
    )
    {
        var file = await GetFileWithDetailsAsync(fileId, cancellationToken);
        var provider = await dbContext.Providers.AsNoTracking().FirstOrDefaultAsync(
            x => x.Id == file.ProviderId && !x.IsDeleted,
            cancellationToken
        ) ?? throw new KeyNotFoundException("El proveedor del archivo no existe.");
        var objectStore = objectStoreResolver.Resolve(provider.ProviderType);
        var paths = file.Versions.Select(x => x.Path).Append(file.Path).Distinct().ToArray();

        file.Delete(actorUserId);
        await auditService.PublishAsync(
            new StorageAuditEvent(
                "storage.file.deleted",
                "Delete",
                "File",
                file.Id,
                actorUserId,
                Before: new
                {
                    file.OriginalFileName,
                    file.ContentType,
                    file.SizeInBytes,
                    file.Checksum,
                    Paths = paths,
                }
            ),
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (var path in paths)
        {
            await TryDeletePhysicalObjectAsync(
                objectStore,
                path,
                provider.Configuration,
                cancellationToken
            );
        }
    }

    private async Task<Provider> ResolveProviderAsync(
        Guid? providerId,
        CancellationToken cancellationToken
    )
    {
        var provider = providerId.HasValue
            ? await dbContext.Providers.FirstOrDefaultAsync(
                x => x.Id == providerId.Value && !x.IsDeleted,
                cancellationToken
            )
            : await dbContext.Providers.FirstOrDefaultAsync(
                x => x.IsDefault && x.IsActive && !x.IsDeleted,
                cancellationToken
            );

        provider ??= await dbContext.Providers.FirstOrDefaultAsync(
            x => x.IsActive && !x.IsDeleted,
            cancellationToken
        );

        if (provider is null)
        {
            throw new InvalidOperationException(
                "No existe un proveedor de almacenamiento activo."
            );
        }

        if (!provider.IsActive)
        {
            throw new InvalidOperationException("El proveedor de almacenamiento está inactivo.");
        }

        return provider;
    }

    public sealed record OperationsDocumentMetadata(Guid Id, string FileName, string MimeType, string? Sha256,
        long SizeInBytes, Guid? UploadedByUserId, DateTime CreatedAtUtc, Guid? StorageArtifactVersionId, bool ImmutableArtifact);

    public async Task<OperationsDocumentMetadata> GetOperationsDocumentMetadataAsync(Guid fileId, Guid stageId, CancellationToken ct)
    {
        var file = await GetFileWithDetailsAsync(fileId, ct, stageId);
        var versionId = OperationsDocumentStoragePolicy.ImmutableArtifactVersion(file, stageId);
        return new(file.Id, file.OriginalFileName, file.ContentType, file.Checksum, file.SizeInBytes,
            Guid.TryParse(file.CreatedBy, out var actor) ? actor : null, file.CreatedAtUtc, versionId, versionId.HasValue);
    }

    private async Task<StorageFile> GetFileWithDetailsAsync(
        Guid fileId,
        CancellationToken cancellationToken,
        Guid? authorizedStageId = null
    )
    {
        var query = authorizedStageId.HasValue
            ? dbContext.Files.AsQueryable()
            : OperationsDocumentStoragePolicy.ExcludeProtected(dbContext.Files);
        var file = await query.Include(x => x.References).Include(x => x.Versions)
            .FirstOrDefaultAsync(x => x.Id == fileId && !x.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException("El archivo no existe.");
        if (authorizedStageId.HasValue && !OperationsDocumentStoragePolicy.MatchesStage(file, authorizedStageId.Value))
            throw new KeyNotFoundException("El archivo no existe.");
        return file;
    }

    private async Task<byte[]> ReadFormFileAsync(
        IFormFile formFile,
        CancellationToken cancellationToken
    )
    {
        if (formFile.Length > _maximumFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"El archivo excede el tamaño máximo permitido de {_maximumFileSizeBytes} bytes."
            );
        }

        await using var input = formFile.OpenReadStream();
        using var memory = new MemoryStream(
            formFile.Length > int.MaxValue ? 0 : (int)formFile.Length
        );
        await input.CopyToAsync(memory, cancellationToken);

        if (memory.Length > _maximumFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"El archivo excede el tamaño máximo permitido de {_maximumFileSizeBytes} bytes."
            );
        }

        return memory.ToArray();
    }

    private void ValidateFile(IFormFile formFile)
    {
        if (formFile is null || formFile.Length <= 0)
        {
            throw new InvalidOperationException("Debe adjuntar un archivo no vacío.");
        }

        if (formFile.Length > _maximumFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"El archivo excede el tamaño máximo permitido de {_maximumFileSizeBytes} bytes."
            );
        }
    }

    private static void ValidateReference(string sourceService, string entityType, Guid entityId)
    {
        if (string.IsNullOrWhiteSpace(sourceService))
        {
            throw new InvalidOperationException("SourceService es requerido.");
        }

        if (string.IsNullOrWhiteSpace(entityType))
        {
            throw new InvalidOperationException("EntityType es requerido.");
        }

        if (entityId == Guid.Empty)
        {
            throw new InvalidOperationException("EntityId es requerido.");
        }
    }

    private static void ValidateMetadata(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
        {
            return;
        }

        try
        {
            using var _ = JsonDocument.Parse(metadataJson);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("MetadataJson debe contener JSON válido.", exception);
        }
    }

    private static async Task EnsurePhysicalObjectExistsAsync(
        IStorageObjectStore objectStore,
        string path,
        string? providerConfiguration,
        CancellationToken cancellationToken
    )
    {
        if (
            !await objectStore.ExistsAsync(
                path,
                providerConfiguration,
                cancellationToken
            )
        )
        {
            throw new IOException(
                $"Storage no pudo confirmar la persistencia física del objeto '{path}'."
            );
        }
    }

    private async Task TryDeletePhysicalObjectAsync(
        IStorageObjectStore objectStore,
        string path,
        string? providerConfiguration,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await objectStore.DeleteAsync(path, providerConfiguration, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "No se pudo eliminar el objeto físico {StoragePath} durante la compensación.",
                path
            );
        }
    }

    private static StoredFileResponse ToStoredResponse(StorageFile file, Provider provider)
    {
        return new StoredFileResponse(
            file.Id,
            $"storage://{file.Id:D}",
            file.OriginalFileName,
            file.ContentType,
            file.SizeInBytes,
            file.Checksum,
            file.CurrentVersionNumber,
            provider.Id,
            provider.ProviderType.ToString(),
            file.Path
        );
    }

    private static FileDto ToDto(StorageFile file)
    {
        return new FileDto(
            file.Id,
            file.ProviderId,
            file.OriginalFileName,
            file.StoredFileName,
            file.ContentType,
            file.Extension,
            file.SizeInBytes,
            file.Path,
            file.Checksum,
            file.Status.ToString(),
            file.CurrentVersionNumber,
            file.MetadataJson,
            file.CreatedAtUtc,
            file.References.Select(x => new FileReferenceDto(
                    x.Id,
                    x.SourceService,
                    x.EntityType,
                    x.EntityId
                ))
                .ToArray(),
            file.Versions.OrderByDescending(x => x.VersionNumber)
                .Select(x => new FileVersionDto(
                    x.Id,
                    x.VersionNumber,
                    x.StoredFileName,
                    x.Path,
                    x.SizeInBytes,
                    x.Checksum,
                    x.CreatedAtUtc
                ))
                .ToArray()
        );
    }

    private static long ReadPositiveLong(string? value, long fallback)
    {
        return long.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }
}

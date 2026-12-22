using System.Net;
using System.Net.Http.Headers;
using Dhole.Storage.Api.Authorization;
using Dhole.Storage.Api.Services;

namespace Dhole.Storage.Api.Endpoints;

/// <summary>Operations is authoritative for IDTRA and current stage membership.
/// Never authorize a protected file merely because the caller knows its UUID.</summary>
public static class OperationsDocumentStorageEndpoints
{
    public static IEndpointRouteBuilder MapOperationsDocumentStorageEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/storage/operations-documents/{stageId:guid}").RequireAuthorization();
        group.MapPost("/files", async (Guid stageId, HttpContext http, StorageFileApplicationService service,
            IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (!await Allowed(http, factory, config, stageId, null, ct)) return Results.StatusCode(403);
            if (!http.Request.HasFormContentType) return Results.BadRequest();
            var form = await http.Request.ReadFormAsync(ct);
            Guid? uploadId = null;
            if (form.TryGetValue("uploadId", out var rawUploadId))
            {
                if (rawUploadId.Count != 1 || !Guid.TryParse(rawUploadId[0], out var parsedUploadId) || parsedUploadId == Guid.Empty)
                    return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_UPLOAD_ID_INVALID" });
                uploadId = parsedUploadId;
            }
            var file = form.Files.GetFile("file");
            if (file is null || file.Length <= 0)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_FORMAT_INVALID" });
            try
            {
                var actor = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? http.User.FindFirst("sub")?.Value;
                if (!Guid.TryParse(actor, out var actorId) || actorId == Guid.Empty) return Results.StatusCode(403);
                var result = await service.UploadAsync(file, OperationsDocumentStoragePolicy.Source,
                    OperationsDocumentStoragePolicy.EntityType, stageId, null, null, actorId, ct,
                    authorizedOperationsDocument: true, operationsUploadId: uploadId);
                return Results.Ok(await service.GetOperationsDocumentMetadataAsync(result.Id, stageId, ct));
            }
            catch (OperationsDocumentMalwareRejectedException) { return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_MALWARE_REJECTED" }); }
            catch (OperationsDocumentMalwareUnavailableException) { return Results.Json(new { code = "OPERATIONS_DOCUMENT_SCAN_UNAVAILABLE" }, statusCode: 503); }
            catch (InvalidOperationException ex) when (ex.Message == "OPERATIONS_DOCUMENT_FORMAT_INVALID") { return Results.BadRequest(new { code = ex.Message }); }
            catch (InvalidOperationException) { return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_UPLOAD_INVALID" }); }
        }).DisableAntiforgery().RequireScope(GranularStorageScopeNames.OperationsDocumentsCreate);

        group.MapGet("/files/{fileId:guid}/registration", async (Guid stageId, Guid fileId, HttpContext http,
            StorageFileApplicationService service, IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (!await Allowed(http, factory, config, stageId, null, ct)) return Results.StatusCode(403);
            try { return Results.Ok(await service.GetOperationsDocumentMetadataAsync(fileId, stageId, ct)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        }).RequireScope(GranularStorageScopeNames.OperationsDocumentsViewRegistration);

        group.MapGet("/files/{fileId:guid}/content", async (Guid stageId, Guid fileId, HttpContext http,
            StorageFileApplicationService service, IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (!await Allowed(http, factory, config, stageId, fileId, ct)) return Results.StatusCode(403);
            try
            {
                var result = await service.DownloadAsync(fileId, ct, stageId);
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File(result.Content, "application/octet-stream", result.FileName, enableRangeProcessing: false);
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (IOException ex) when (ex.Message == "OPERATIONS_DOCUMENT_INTEGRITY_INVALID") { return Results.Conflict(new { code = ex.Message }); }
        }).RequireScope(GranularStorageScopeNames.OperationsDocumentsDownload);
        group.MapGet("/files/{fileId:guid}/preview", async (Guid stageId, Guid fileId, HttpContext http,
            StorageFileApplicationService service, IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (!await Allowed(http, factory, config, stageId, fileId, ct)) return Results.StatusCode(403);
            try
            {
                var result = await service.DownloadAsync(fileId, ct, stageId);
                var preview = await OperationsDocumentPreview.CreateAsync(result, ct);
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
                return preview is null ? Results.StatusCode(415) : Results.File(preview.Content, preview.MimeType);
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (IOException ex) when (ex.Message == "OPERATIONS_DOCUMENT_INTEGRITY_INVALID") { return Results.Conflict(new { code = ex.Message }); }
        }).RequireScope(GranularStorageScopeNames.OperationsDocumentsDownload);
        return app;
    }

    private static async Task<bool> Allowed(HttpContext http, IHttpClientFactory factory, IConfiguration config,
        Guid stageId, Guid? fileId, CancellationToken ct)
    {
        if (stageId == Guid.Empty || fileId == Guid.Empty || http.User.Identity?.IsAuthenticated != true ||
            !bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) || !enabled ||
            !Uri.TryCreate(config["OperationsDocuments:OperationsBaseUrl"], UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment) ||
            !AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(bearer.Parameter)) return false;
        var path = fileId.HasValue
            ? $"api/operations/document-stages/{stageId:D}/files/{fileId:D}/read-access"
            : $"api/operations/document-stages/{stageId:D}/upload-access";
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"), path));
        request.Headers.Authorization = bearer;
        try
        {
            using var response = await factory.CreateClient("operations-document-authorization")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }
}

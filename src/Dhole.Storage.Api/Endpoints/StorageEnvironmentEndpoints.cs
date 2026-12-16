using Dhole.Storage.Persistence.DbContexts;
using Dhole.Storage.Persistence.Initialization;

namespace Dhole.Storage.Api.Endpoints;

public static class StorageEnvironmentEndpoints
{
    public const string Scope = "dhole.storage.internal.environment-reseed";
    public const string ServiceKeyHeader = "X-Storage-Environment-Reseed-Key";

    public static IEndpointRouteBuilder MapStorageEnvironmentEndpoints(
        this IEndpointRouteBuilder app
    )
    {
        app.MapPost(
                "/api/internal/storage/environment-reseed",
                async (
                    HttpContext httpContext,
                    ServiceDbContext dbContext,
                    IConfiguration configuration,
                    CancellationToken cancellationToken
                ) =>
                {
                    if (!HasValidServiceKey(httpContext, configuration))
                    {
                        return Results.Unauthorized();
                    }

                    var result = await StorageDatabaseInitializer.InitializeAsync(
                        dbContext,
                        configuration,
                        cancellationToken
                    );

                    return Results.Ok(
                        new
                        {
                            providerRestored = result.ProviderSynchronized,
                            providerCode = result.ProviderCode,
                            providerType = result.ProviderType,
                            isDefault = result.IsDefault,
                            secretValuesReturned = false,
                        }
                    );
                }
            )
            .WithTags("Internal")
            .AllowAnonymous();

        return app;
    }

    public static bool HasValidServiceKey(HttpContext http, IConfiguration config)
    {
        if (http.User.Identity?.IsAuthenticated == true ||
            http.Request.Headers.ContainsKey("Authorization") ||
            http.Request.Headers.ContainsKey("X-Internal-Service-Key"))
            return false;

        var expected = config["Storage:Internal:EnvironmentReseedKey"];
        var supplied = http.Request.Headers[ServiceKeyHeader];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 || supplied.Count != 1 ||
            string.IsNullOrWhiteSpace(supplied[0]) ||
            new[] { config["INTERNAL_SERVICE_KEY"], config["InternalServices:ServiceKey"],
                config["Storage:DataExtraction:UploadKey"], config["Storage:DataExtraction:DownloadKey"] }
                .Any(key => string.Equals(key, expected, StringComparison.Ordinal)))
            return false;

        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(expected)),
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(supplied[0]!)));
    }
}

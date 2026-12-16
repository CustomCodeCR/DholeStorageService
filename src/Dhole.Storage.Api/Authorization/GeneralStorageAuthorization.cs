using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace Dhole.Storage.Api.Authorization;

public enum GeneralStorageAccess { Unauthenticated, Forbidden, User, DataExtraction }

// The general upload/download endpoints support two disjoint identities.
// Never infer a machine identity from network location or a caller-supplied sourceService.
public static class GeneralStorageAuthorization
{
    public const string Header = "X-Storage-DataExtraction-Key";

    public static async Task<GeneralStorageAccess> ResolveAsync(HttpContext http, string scope, string operation)
    {
        var hasKey = http.Request.Headers.ContainsKey(Header);
        if (http.User.Identity?.IsAuthenticated == true)
        {
            if (hasKey) return GeneralStorageAccess.Forbidden;
            var auth = http.RequestServices.GetRequiredService<IAuthorizationService>();
            return (await auth.AuthorizeAsync(http.User, null, "Scope:" + scope)).Succeeded
                ? GeneralStorageAccess.User : GeneralStorageAccess.Forbidden;
        }
        if (http.Request.Headers.ContainsKey("Authorization") || !hasKey)
            return GeneralStorageAccess.Unauthenticated;

        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        var upload = config["Storage:DataExtraction:UploadKey"];
        var download = config["Storage:DataExtraction:DownloadKey"];
        var supplied = http.Request.Headers[Header];
        return supplied.Count == 1 && ValidKey(operation, supplied[0], upload, download)
            ? GeneralStorageAccess.DataExtraction : GeneralStorageAccess.Unauthenticated;
    }

    public static bool ValidKey(string operation, string? supplied, string? upload, string? download)
    {
        var expected = operation switch { "Upload" => upload, "Download" => download, _ => null };
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 ||
            string.IsNullOrWhiteSpace(supplied) || string.Equals(upload, download, StringComparison.Ordinal))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }

    public static bool IsExtractionReference(string source, string type) =>
        string.Equals(source, "DholeDataExtractionService", StringComparison.Ordinal) &&
        type is "EmailMessage" or "EmailAttachment" or "ExtractionExecutionSource";
}

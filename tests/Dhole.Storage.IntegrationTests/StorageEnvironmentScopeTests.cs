using System.Security.Claims;
using Dhole.Storage.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class StorageEnvironmentScopeTests
{
    [TestMethod]
    public void OnlyDedicatedTechnicalCredentialIsAccepted()
    {
        var key = new string('s', 40);
        var old = new string('o', 40);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Internal:EnvironmentReseedKey"] = key,
            ["INTERNAL_SERVICE_KEY"] = old,
            ["Storage:DataExtraction:UploadKey"] = new string('u', 40)
        }).Build();
        var http = new DefaultHttpContext();
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[StorageEnvironmentEndpoints.ServiceKeyHeader] = old;
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[StorageEnvironmentEndpoints.ServiceKeyHeader] = key;
        Assert.IsTrue(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[StorageEnvironmentEndpoints.ServiceKeyHeader] = new Microsoft.Extensions.Primitives.StringValues(new[] { key, key });
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[StorageEnvironmentEndpoints.ServiceKeyHeader] = key;
        http.Request.Headers["X-Internal-Service-Key"] = old;
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("X-Internal-Service-Key");
        http.Request.Headers["Authorization"] = "Bearer test";
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("Authorization");
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("role", "SuperAdmin") }, "test"));
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        cfg["INTERNAL_SERVICE_KEY"] = key;
        Assert.IsFalse(StorageEnvironmentEndpoints.HasValidServiceKey(http, cfg));
    }
}

using Dhole.Storage.Api.Endpoints;
using Dhole.Storage.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class OperationsDocumentEndpointScopeTests
{
    [TestMethod]
    public async Task EachProtectedDocumentEndpointHasItsOwnScopePolicy()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<StorageFileApplicationService>();
        builder.Services.AddHttpClient();
        await using var app = builder.Build();
        app.MapOperationsDocumentStorageEndpoints();
        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        var expected = new Dictionary<string, string>
        {
            ["/api/v1/storage/operations-documents/{stageId:guid}/files"] = "dhole.storage.operations-documents.create",
            ["/api/v1/storage/operations-documents/{stageId:guid}/files/{fileId:guid}/registration"] = "dhole.storage.operations-documents.view-registration",
            ["/api/v1/storage/operations-documents/{stageId:guid}/files/{fileId:guid}/content"] = "dhole.storage.operations-documents.download",
            ["/api/v1/storage/operations-documents/{stageId:guid}/files/{fileId:guid}/preview"] = "dhole.storage.operations-documents.download"
        };
        Assert.AreEqual(expected.Count, routes.Length);
        foreach (var route in routes)
        {
            var path = route.RoutePattern.RawText!;
            Assert.IsTrue(expected.ContainsKey(path), path);
            var policies = route.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(data => data.Policy).Where(policy => !string.IsNullOrEmpty(policy)).ToArray();
            CollectionAssert.AreEqual(new[] { "Scope:" + expected[path] }, policies, path);
            Assert.IsNull(route.Metadata.GetMetadata<IAllowAnonymous>());
        }
    }
}

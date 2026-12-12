using System.Reflection;
using Dhole.Storage.Api.Endpoints;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class GranularStorageScopeTests
{
    [TestMethod]
    public void Storage_scope_names_are_unique_and_namespaced()
    {
        var type = typeof(StorageEndpoints).Assembly.GetType("Dhole.Storage.Api.Authorization.GranularStorageScopeNames")!;
        var scopes = type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!).ToArray();
        Assert.HasCount(12, scopes);
        Assert.HasCount(12, scopes.Distinct(StringComparer.Ordinal).ToArray());
        Assert.IsTrue(scopes.All(scope => scope.StartsWith("dhole.storage.", StringComparison.Ordinal)));
    }
}

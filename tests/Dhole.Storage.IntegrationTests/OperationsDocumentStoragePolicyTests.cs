using Dhole.Storage.Api.Authorization;
using StorageFile = Dhole.Storage.Domain.Files.Entities.File;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class OperationsDocumentStoragePolicyTests
{
    private static StorageFile Create(string source, string type, Guid entity) =>
        StorageFile.Upload(Guid.NewGuid(), source, type, entity, "hbl.pdf", "stored.pdf",
            "application/pdf", ".pdf", 100, "test/stored.pdf", new string('a', 64), null, Guid.NewGuid());

    [TestMethod]
    public void ProtectedNamespaceIsReservedRegardlessOfCaseOrWhitespace()
    {
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsReserved(" operationscasestagedocument "));
        Assert.IsFalse(OperationsDocumentStoragePolicy.IsReserved("MarketingImage"));
    }

    [TestMethod]
    public void OnlyExactImmutableStageReferenceMatches()
    {
        var stage = Guid.NewGuid();
        var file = Create(OperationsDocumentStoragePolicy.Source, OperationsDocumentStoragePolicy.EntityType, stage);
        Assert.IsTrue(OperationsDocumentStoragePolicy.MatchesStage(file, stage));
        Assert.IsFalse(OperationsDocumentStoragePolicy.MatchesStage(file, Guid.NewGuid()));
        Assert.IsFalse(OperationsDocumentStoragePolicy.MatchesStage(Create("Pricing", OperationsDocumentStoragePolicy.EntityType, stage), stage));
        Assert.IsFalse(OperationsDocumentStoragePolicy.MatchesStage(Create(OperationsDocumentStoragePolicy.Source, "Other", stage), stage));
        file.AddVersion("replacement.pdf", "test/replacement.pdf", 100, new string('b', 64), Guid.NewGuid());
        file.SetCurrentVersion(2, Guid.NewGuid());
        Assert.IsFalse(OperationsDocumentStoragePolicy.MatchesStage(file, stage));
    }

    [TestMethod]
    public void GenericInventoryExcludesReservedReferencesButKeepsLegacyFiles()
    {
        var stage = Guid.NewGuid();
        var protectedFile = Create(OperationsDocumentStoragePolicy.Source, OperationsDocumentStoragePolicy.EntityType, stage);
        var disguised = Create("Other", " operationscasestagedocument ", stage);
        var ordinary = Create("Pricing", "Rate", Guid.NewGuid());
        var visible = OperationsDocumentStoragePolicy.ExcludeProtected(new[] { protectedFile, disguised, ordinary }.AsQueryable()).ToArray();
        CollectionAssert.AreEqual(new[] { ordinary.Id }, visible.Select(f => f.Id).ToArray());
    }
}

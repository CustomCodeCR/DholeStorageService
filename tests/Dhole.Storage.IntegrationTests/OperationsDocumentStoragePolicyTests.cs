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
    public void PreviewableFormatsRequireMatchingMimeExtensionAndSignature()
    {
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.pdf", "application/pdf", "%PDF-1.7"u8));
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.png", "image/png", new byte[] { 137,80,78,71,13,10,26,10 }));
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.jpg", "image/jpeg", new byte[] { 255,216,255,0,0 }));
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.webp", "image/webp", "RIFF0000WEBP"u8));
        Assert.IsFalse(OperationsDocumentStoragePolicy.IsSupportedFile("x.png", "image/png", "%PDF-1.7"u8));
        Assert.IsFalse(OperationsDocumentStoragePolicy.IsSupportedFile("x.svg", "image/svg+xml", "<svg>"u8));
    }

    [TestMethod]
    public void AdditionalFormatsAreDownloadOnlyAndExecutablesAreRejected()
    {
        Assert.AreEqual("application/octet-stream", OperationsDocumentStoragePolicy.ValidateFile("contact.vcf", "text/vcard", "BEGIN:VCARD\r\nFN:Agent\r\nEND:VCARD"u8.ToArray()));
        Assert.AreEqual("application/octet-stream", OperationsDocumentStoragePolicy.ValidateFile("mail.eml", "", "Subject: Booking\r\n\r\nDetails"u8.ToArray()));
        Assert.AreEqual("application/octet-stream", OperationsDocumentStoragePolicy.ValidateFile("legacy.wps", "", "Legacy data"u8.ToArray()));
        Assert.AreEqual("application/octet-stream", OperationsDocumentStoragePolicy.ValidateFile("vector.svg", "image/svg+xml", "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("malware.exe", "", "MZ00"u8.ToArray()));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("renamed.txt", "", "MZ00"u8.ToArray()));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("renamed.dat", "", new byte[] { 0x7f, 0x45, 0x4c, 0x46 }));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("fake.pptx", "", "not a package"u8.ToArray()));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("fake.pdf", "", "not a PDF"u8.ToArray()));
    }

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
    public void ArtifactAttestationIsBoundToExactPhysicalVersionAndStage()
    {
        var stage = Guid.NewGuid();
        var file = Create(OperationsDocumentStoragePolicy.Source, OperationsDocumentStoragePolicy.EntityType, stage);
        Assert.AreEqual(file.Versions.Single().Id, OperationsDocumentStoragePolicy.ImmutableArtifactVersion(file, stage));
        Assert.IsNull(OperationsDocumentStoragePolicy.ImmutableArtifactVersion(file, Guid.NewGuid()));
        file.AddVersion("replacement.pdf", "replacement.pdf", 100, new string('b', 64), Guid.NewGuid());
        Assert.IsNull(OperationsDocumentStoragePolicy.ImmutableArtifactVersion(file, stage));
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

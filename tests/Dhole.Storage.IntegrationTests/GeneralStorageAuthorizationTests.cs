using Dhole.Storage.Api.Authorization;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class GeneralStorageAuthorizationTests
{
    [TestMethod]
    public void TechnicalKeysAreIndependentAndFailClosed()
    {
        var upload = new string('u', 40);
        var download = new string('d', 40);
        Assert.IsTrue(GeneralStorageAuthorization.ValidKey("Upload", upload, upload, download));
        Assert.IsTrue(GeneralStorageAuthorization.ValidKey("Download", download, upload, download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Upload", download, upload, download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Download", upload, upload, download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Upload", upload, upload, upload));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Upload", null, upload, download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Upload", upload, null, download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Upload", "short", "short", download));
        Assert.IsFalse(GeneralStorageAuthorization.ValidKey("Other", upload, upload, download));
    }

    [TestMethod]
    public void TechnicalIdentityCannotAccessOtherServiceReferences()
    {
        Assert.IsTrue(GeneralStorageAuthorization.IsExtractionReference("DholeDataExtractionService", "EmailMessage"));
        Assert.IsTrue(GeneralStorageAuthorization.IsExtractionReference("DholeDataExtractionService", "EmailAttachment"));
        Assert.IsTrue(GeneralStorageAuthorization.IsExtractionReference("DholeDataExtractionService", "ExtractionExecutionSource"));
        Assert.IsFalse(GeneralStorageAuthorization.IsExtractionReference("DholeOperationsService", "EmailAttachment"));
        Assert.IsFalse(GeneralStorageAuthorization.IsExtractionReference("DholeDataExtractionService", "OperationsDocumentStage"));
    }
}

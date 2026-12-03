using System.IO.Compression;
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

    private static MemoryStream OfficePackage(bool word, string? extra = null, bool macros = false)
    {
        var stream = new MemoryStream();
        var main = word ? "word/document.xml" : "xl/workbook.xml";
        var type = word ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"
            : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
            Add("[Content_Types].xml", $"<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/{main}' ContentType='{type}'/>" +
                (macros ? "<Override PartName='/word/other.xml' ContentType='application/vnd.ms-word.document.macroEnabled.main+xml'/>" : "") + "</Types>");
            Add(main, "<root/>"); Add("_rels/.rels", "<Relationships/>");
            if (extra is not null) Add(extra, "payload");
        }
        stream.Position = 0;
        return stream;
    }

    [TestMethod]
    public void OfficeRequiresCorrectPackageAndRejectsMacrosAndEmbeddedCode()
    {
        static bool Check(MemoryStream stream, string name, string mime)
        {
            using (stream)
            {
                var header = new byte[12];
                stream.ReadExactly(header);
                return OperationsDocumentStoragePolicy.IsSupportedContent(name, mime, stream, header);
            }
        }
        Assert.IsTrue(Check(OfficePackage(true), "invoice.docx", OperationsDocumentStoragePolicy.WordMime));
        Assert.IsTrue(Check(OfficePackage(false), "invoice.xlsx", OperationsDocumentStoragePolicy.ExcelMime));
        Assert.IsFalse(Check(OfficePackage(true), "invoice.xlsx", OperationsDocumentStoragePolicy.ExcelMime));
        Assert.IsFalse(Check(OfficePackage(true, "word/vbaProject.bin"), "invoice.docx", OperationsDocumentStoragePolicy.WordMime));
        Assert.IsFalse(Check(OfficePackage(false, "xl/embeddings/object.xml"), "invoice.xlsx", OperationsDocumentStoragePolicy.ExcelMime));
        Assert.IsFalse(Check(OfficePackage(true, "word/script.js"), "invoice.docx", OperationsDocumentStoragePolicy.WordMime));
        Assert.IsFalse(Check(OfficePackage(true, macros: true), "invoice.docx", OperationsDocumentStoragePolicy.WordMime));
        Assert.IsFalse(Check(OfficePackage(true), "invoice.docm", OperationsDocumentStoragePolicy.WordMime));
        Assert.IsFalse(Check(OfficePackage(false), "invoice.exe", OperationsDocumentStoragePolicy.ExcelMime));
        Assert.IsFalse(Check(OfficePackage(true), "invoice.docx", "application/zip"));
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

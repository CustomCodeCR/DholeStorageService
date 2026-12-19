using System.IO.Compression;
using System.Text;
using Dhole.Storage.Api.Authorization;
using Dhole.Storage.Api.Services;
using Dhole.Storage.Contracts.Files.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class OperationsDocumentFormatAndPreviewTests
{
    private static byte[] OfficePackage(string target, string mime, string payload, bool macro = false)
    {
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(text);
            }
            Add("[Content_Types].xml", $"<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/{target}' ContentType='{mime}'/></Types>");
            Add(target, payload);
            if (macro) Add("word/vbaProject.bin", "not executed");
        }
        return result.ToArray();
    }

    private const string WordMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string SheetMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string WordPart = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const string SheetPart = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WordMarkup = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>Booking autorizado</w:t></w:r></w:p></w:body></w:document>";

    [TestMethod]
    public void OfficeFormatsMustHaveMatchingPackageParts()
    {
        var word = OfficePackage("word/document.xml", WordPart, WordMarkup);
        var sheet = OfficePackage("xl/workbook.xml", SheetPart, "<workbook xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'/>");
        Assert.AreEqual(WordMime, OperationsDocumentStoragePolicy.ValidateFile("x.docx", "application/octet-stream", word));
        Assert.AreEqual(SheetMime, OperationsDocumentStoragePolicy.ValidateFile("x.xlsx", SheetMime, sheet));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("x.xlsx", SheetMime, word));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("x.docx", WordMime, "PK\x03\x04"u8.ToArray()));
        Assert.IsNull(OperationsDocumentStoragePolicy.ValidateFile("x.docx", WordMime, OfficePackage("word/document.xml", WordPart, WordMarkup, macro: true)));
    }

    [TestMethod]
    public void AdditionalImagesRequireMatchingSignaturesAndMime()
    {
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.bmp", "image/bmp", "BM000"u8));
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.tif", "image/tiff", new byte[] { 73, 73, 42, 0 }));
        Assert.IsTrue(OperationsDocumentStoragePolicy.IsSupportedFile("x.heic", "image/heic", new byte[] { 0,0,0,20,102,116,121,112,104,101,105,99,0,0,0,0,104,101,105,99 }));
        Assert.IsFalse(OperationsDocumentStoragePolicy.IsSupportedFile("x.bmp", "image/jpeg", "BM000"u8));
    }

    [TestMethod]
    public async Task MalwareScannerFailsClosedWithoutDefinitions()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["OperationsDocuments:MalwareDatabaseDirectory"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) }).Build();
        var scanner = new OperationsDocumentMalwareScanner(config, NullLogger<OperationsDocumentMalwareScanner>.Instance);
        Assert.IsFalse(scanner.IsReady());
        await Assert.ThrowsExactlyAsync<OperationsDocumentMalwareUnavailableException>(() =>
            scanner.ScanAsync("document"u8.ToArray(), CancellationToken.None));
    }

    [TestMethod]
    public async Task ImagePreviewRasterizesOriginal()
    {
        if (!File.Exists("/usr/bin/ffmpeg")) Assert.Inconclusive("Native image preview binary not installed.");
        // Valid one-pixel GIF with no embedded executable content.
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        var preview = await OperationsDocumentPreview.CreateAsync(new DownloadFileDto(
            new MemoryStream(gif), "image.gif", "image/gif", gif.Length), CancellationToken.None);
        Assert.IsNotNull(preview);
        Assert.AreEqual("image/png", preview.MimeType);
        Assert.IsTrue(preview.Content.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }));
    }

    [TestMethod]
    public async Task WordPreviewIsInertTextAndLegacyFormatsFallBackToOriginal()
    {
        var word = OfficePackage("word/document.xml", WordPart, WordMarkup);
        var preview = await OperationsDocumentPreview.CreateAsync(new DownloadFileDto(
            new MemoryStream(word), "booking.docx", WordMime, word.Length), CancellationToken.None);
        Assert.IsNotNull(preview);
        Assert.AreEqual("text/plain; charset=utf-8", preview.MimeType);
        StringAssert.Contains(Encoding.UTF8.GetString(preview.Content), "Booking autorizado");
        Assert.IsNull(await OperationsDocumentPreview.CreateAsync(new DownloadFileDto(
            new MemoryStream([1,2,3]), "booking.doc", "application/msword", 3), CancellationToken.None));
    }
}

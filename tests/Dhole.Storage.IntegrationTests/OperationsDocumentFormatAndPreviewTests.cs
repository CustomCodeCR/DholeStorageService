using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;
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
    public async Task ImageDecoderRejectsTruncatedContentWithValidSignature()
    {
        RequireNativeTool("convert");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACAQMAAABIeJ9nAAAAIGNIUk0AAHomAACAhAAA+gAAAIDoAAB1MAAA6mAAADqYAAAXcJy6UTwAAAAGUExURf8AAP///0EdNBEAAAABYktHRAH/Ai3eAAAAB3RJTUUH6gwWDRwHu0IsqwAAAAxJREFUCNdjYGBgAAAABAABJzQnCgAAACV0RVh0ZGF0ZTpjcmVhdGUAMjAyNi0xMi0yMlQxMzoyODowNyswMDowMJL7/mIAAAAldEVYdGRhdGU6bW9kaWZ5ADIwMjYtMTItMjJUMTM6Mjg6MDcrMDA6MDDjpkbeAAAAKHRFWHRkYXRlOnRpbWVzdGFtcAAyMDI2LTEyLTIyVDEzOjI4OjA3KzAwOjAwtLNnAQAAAABJRU5ErkJggg==");
        Assert.IsTrue(await OperationsDocumentPreview.IsDecodableImageAsync(png, "image/png", CancellationToken.None));
        Assert.IsFalse(await OperationsDocumentPreview.IsDecodableImageAsync(png[..25], "image/png", CancellationToken.None));
        Assert.IsFalse(await OperationsDocumentPreview.IsDecodableImageAsync(png, "image/jpeg", CancellationToken.None));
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

    private static void RequireNativeTool(string tool)
    {
        if (File.Exists("/usr/bin/" + tool)) return;
        if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            Assert.Fail($"Required native document tool '{tool}' is missing in CI.");
        Assert.Inconclusive($"Native document tool '{tool}' is not installed locally.");
    }

    [TestMethod]
    public async Task MalwareNativeEngineWithIsolatedSignatureDatabaseRejectsEicarAndFailsClosed()
    {
        RequireNativeTool("clamscan");
        var root = Path.Combine(Path.GetTempPath(), "dhole-clamav-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // EICAR is an industry-standard harmless test string, not executable malware.
            var eicar = Encoding.ASCII.GetBytes("X5O!P%@AP[4" + "\\PZX54(P^)7CC)7}$" +
                "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
            Assert.AreEqual(68, eicar.Length);
            var hash = Convert.ToHexString(MD5.HashData(eicar)).ToLowerInvariant();
            var signature = Path.Combine(root, "dhole.hdb");
            await File.WriteAllTextAsync(signature, $"{hash}:{eicar.Length}:Dhole.Test.EICAR\n");
            var config = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["OperationsDocuments:MalwareDatabaseDirectory"] = root }).Build();
            var scanner = new OperationsDocumentMalwareScanner(config, NullLogger<OperationsDocumentMalwareScanner>.Instance);

            // Isolated fixture signatures may never make production readiness pass.
            Assert.IsFalse(scanner.IsReady());
            await Assert.ThrowsExactlyAsync<OperationsDocumentMalwareUnavailableException>(() =>
                scanner.ScanAsync("clean fixture"u8.ToArray(), CancellationToken.None));
            // Exercise the same native process boundary as protected uploads.
            await scanner.ScanNativeAsync("clean fixture"u8.ToArray(), CancellationToken.None);
            await Assert.ThrowsExactlyAsync<OperationsDocumentMalwareRejectedException>(() =>
                scanner.ScanNativeAsync(eicar, CancellationToken.None));
            File.Delete(signature);
            await Assert.ThrowsExactlyAsync<OperationsDocumentMalwareUnavailableException>(() =>
                scanner.ScanNativeAsync("clean fixture"u8.ToArray(), CancellationToken.None));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task PdfPreviewRasterizesFirstPage()
    {
        RequireNativeTool("pdftoppm");
        // Generate minimal valid PDF in memory with accurate xref offsets.
        using var pdf = new MemoryStream();
        void Write(string value) => pdf.Write(Encoding.ASCII.GetBytes(value));
        Write("%PDF-1.4\n");
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 64 64] /Contents 4 0 R >>",
            "<< /Length 14 >>\nstream\n0 0 32 32 re f\nendstream"
        ];
        var offsets = new List<long> { 0 };
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        var bytes = pdf.ToArray();
        var preview = await OperationsDocumentPreview.CreateAsync(new DownloadFileDto(
            new MemoryStream(bytes), "booking.pdf", "application/pdf", bytes.Length), CancellationToken.None);
        Assert.IsNotNull(preview);
        Assert.AreEqual("image/png", preview.MimeType);
        Assert.IsTrue(preview.Content.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }));
    }

    [TestMethod]
    public async Task ImagePreviewRasterizesOriginal()
    {
        RequireNativeTool("ffmpeg");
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

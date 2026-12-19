using System.Text;
using System.Text.Json;
using Dhole.Storage.Api.Authorization;
using Dhole.Storage.Api.Services;
using Dhole.Storage.Application.Services;
using Dhole.Storage.Application.Paths;
using Dhole.Storage.Domain.Providers.Entities;
using Dhole.Storage.Domain.Providers.Enums;
using Dhole.Storage.Infrastructure.Storage;
using Dhole.Storage.Persistence.Auditing;
using Dhole.Storage.Persistence.DbContexts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dhole.Storage.IntegrationTests;

[TestClass]
public sealed class OperationsDocumentUploadIdentityTests
{
    private sealed class CleanTestScanner : IOperationsDocumentMalwareScanner
    {
        public bool IsReady() => true;
        public Task ScanAsync(byte[] content, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task SameNameAndContentCanBeSeparateDocumentsButRetryKeepsIdentity()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_STORAGE_UPLOAD_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Dedicated PostgreSQL required for upload identity integration.");
        var options = new DbContextOptionsBuilder<ServiceDbContext>().UseNpgsql(connection!, options => options.EnableRetryOnFailure()).Options;
        var root = Path.Combine(Path.GetTempPath(), "dhole-upload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var configuration = new ConfigurationBuilder().Build();
        var resolver = new StorageObjectStoreResolver([new LocalStorageObjectStore(configuration)]);
        try
        {
            await using var db = new ServiceDbContext(options);
            await db.Database.EnsureCreatedAsync();
            var actor = Guid.NewGuid();
            var stage = Guid.NewGuid();
            var provider = Provider.Create("TEST-" + Guid.NewGuid().ToString("N"), "Upload integration",
                ProviderType.Local, JsonSerializer.Serialize(new { rootPath = root }), false, actor);
            db.Providers.Add(provider);
            await db.SaveChangesAsync();

            StorageFileApplicationService Service(ServiceDbContext context) => new(context, resolver,
                new FileNameGenerator(), new PathResolver(), new ChecksumService(), new StorageAuditService(context),
                configuration, NullLogger<StorageFileApplicationService>.Instance, new CleanTestScanner());

            async Task<Guid> Upload(ServiceDbContext context, Guid request, string content, string name = "factura.pdf",
                Guid? user = null, bool isProtected = true)
            {
                await using var bytes = new MemoryStream(Encoding.UTF8.GetBytes("%PDF-1.7 " + content));
                var file = new FormFile(bytes, 0, bytes.Length, "file", name)
                { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
                var result = await Service(context).UploadAsync(file,
                    isProtected ? OperationsDocumentStoragePolicy.Source : "Pricing",
                    isProtected ? OperationsDocumentStoragePolicy.EntityType : "Rate", stage,
                    provider.Id, null, user ?? actor, CancellationToken.None,
                    authorizedOperationsDocument: isProtected, operationsUploadId: isProtected ? request : null);
                return result.Id;
            }

            var firstRequest = Guid.NewGuid();
            var first = await Upload(db, firstRequest, "first");
            var second = await Upload(db, Guid.NewGuid(), "second");
            var sameBytes = await Upload(db, Guid.NewGuid(), "first");
            Assert.AreNotEqual(first, second);
            Assert.AreNotEqual(first, sameBytes);
            Assert.AreEqual(first, await Upload(db, firstRequest, "first"));
            Assert.AreNotEqual(first, await Upload(db, firstRequest, "first", user: Guid.NewGuid()));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Upload(db, firstRequest, "modified"));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Upload(db, firstRequest, "first", "renamed.pdf"));

            var concurrentRequest = Guid.NewGuid();
            await using var left = new ServiceDbContext(options);
            await using var right = new ServiceDbContext(options);
            var concurrent = await Task.WhenAll(Upload(left, concurrentRequest, "concurrent"),
                Upload(right, concurrentRequest, "concurrent"));
            Assert.AreEqual(concurrent[0], concurrent[1]);

            var ids = new[] { first, second, sameBytes };
            var persisted = await db.Files.AsNoTracking().Where(x => ids.Contains(x.Id)).ToArrayAsync();
            Assert.AreEqual(3, persisted.Length);
            Assert.AreEqual(3, persisted.Select(x => x.Path).Distinct().Count());
            Assert.IsTrue(persisted.All(x => x.OriginalFileName == "factura.pdf"));
            foreach (var entry in persisted)
            {
                var downloaded = await Service(db).DownloadAsync(entry.Id, CancellationToken.None, stage);
                await using var stream = downloaded.Content;
                using var reader = new StreamReader(stream);
                Assert.AreEqual("%PDF-1.7 " + (entry.Id == second ? "second" : "first"), await reader.ReadToEndAsync());
            }
            var generic = await Upload(db, Guid.NewGuid(), "ordinary", isProtected: false);
            Assert.AreEqual(generic, await Upload(db, Guid.NewGuid(), "ordinary", isProtected: false));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

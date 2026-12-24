namespace Crm.Web.Tests.Files
{
    using System.Text;
    using Crm.Infrastructure.Files;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.Extensions.FileProviders;
    using Microsoft.Extensions.Options;

    public class LocalFileStorageTests
    {
        private sealed class TestWebHostEnvironment : IWebHostEnvironment
        {
            public string ApplicationName { get; set; } = "Crm.Web.Tests";
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string WebRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Testing";
            public string ContentRootPath { get; set; } = string.Empty;
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        }

        private static LocalFileStorage CreateStorage(string root, long maxBytes = 1024)
        {
            var env = new TestWebHostEnvironment
            {
                ContentRootPath = root,
                WebRootPath = Path.Combine(root, "wwwroot")
            };

            var options = Options.Create(new AttachmentStorageOptions
            {
                UploadsRootPath = root,
                MaxUploadBytes = maxBytes,
                AllowedContentTypes = new[] { "text/plain" }
            });

            return new LocalFileStorage(env, options);
        }

        [Theory]
        [InlineData("wwwroot")]
        [InlineData("wwwroot/uploads")]
        public void Refuses_A_Root_Inside_The_Public_Web_Root(string uploadsRoot)
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var env = new TestWebHostEnvironment { ContentRootPath = root }; // WebRootPath is empty while wwwroot does not exist
            var options = Options.Create(new AttachmentStorageOptions { UploadsRootPath = uploadsRoot });

            Assert.Throws<InvalidOperationException>(() => new LocalFileStorage(env, options));
        }

        [Fact]
        public async Task Save_Removes_The_Partial_File_When_The_Limit_Is_Exceeded()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var storage = CreateStorage(root, maxBytes: 10);

            await using var stream = new NonSeekableStream(new byte[4096]);
            await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.SaveAsync(stream, "note.txt", "text/plain", Guid.NewGuid(), "demo", CancellationToken.None));

            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task A_Smaller_Limit_Applies_To_One_Upload_And_A_Larger_One_Does_Not()
        {
            var storage = CreateStorage(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), maxBytes: 100);
            Task<string> SaveAsync(int size, long? limit) => storage.SaveAsync(new MemoryStream(new byte[size]), "note.txt", "text/plain", Guid.NewGuid(), "demo", CancellationToken.None, limit);

            await SaveAsync(50, 50);
            await Assert.ThrowsAsync<AttachmentStorageException>(() => SaveAsync(51, 50));
            await Assert.ThrowsAsync<AttachmentStorageException>(() => SaveAsync(101, 1000));
        }

        /// <summary>Every name that is tried here leads into the folder of this test, so even a broken check could not harm anything else.</summary>
        [Fact]
        public async Task A_Tenant_Folder_Is_Named_Directly_Below_The_Root()
        {
            var storage = CreateStorage(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            await storage.SaveAsync(new MemoryStream([1]), "a.txt", "text/plain", Guid.NewGuid(), "one", CancellationToken.None);
            await storage.SaveAsync(new MemoryStream([1]), "b.txt", "text/plain", Guid.NewGuid(), "two", CancellationToken.None);

            foreach (var name in new[] { ".", $"two/{DateTime.UtcNow.Year}" })
            {
                await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.DeleteFolderAsync(name, CancellationToken.None));
            }

            await storage.DeleteFolderAsync("one", CancellationToken.None);
            await storage.DeleteFolderAsync("one", CancellationToken.None);

            Assert.Equal(["two"], storage.GetFolders());
        }

        /// <summary>Hides the length, as a network stream does, so the limit is only found while copying.</summary>
        private sealed class NonSeekableStream(byte[] content) : MemoryStream(content)
        {
            public override bool CanSeek => false;
        }

        [Fact]
        public async Task OpenRead_Rejects_PathTraversal()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var storage = CreateStorage(root);

            var ex1 = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.OpenReadAsync("../secrets.txt", CancellationToken.None));
            var ex2 = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.OpenReadAsync("..\\secrets.txt", CancellationToken.None));

            Assert.Equal(StatusCodes.Status400BadRequest, ex1.StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, ex2.StatusCode);
        }

        [Fact]
        public async Task Delete_Rejects_PathTraversal()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var storage = CreateStorage(root);

            var ex1 = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.DeleteAsync("../secrets.txt", CancellationToken.None));
            var ex2 = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.DeleteAsync("..\\secrets.txt", CancellationToken.None));

            Assert.Equal(StatusCodes.Status400BadRequest, ex1.StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, ex2.StatusCode);
        }

        [Fact]
        public async Task Save_Rejects_Max_Size()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var storage = CreateStorage(root, maxBytes: 10);

            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("01234567890"));

            var ex = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.SaveAsync(
                stream,
                "note.txt",
                "text/plain",
                Guid.NewGuid(),
                "demo",
                CancellationToken.None));

            Assert.Equal(StatusCodes.Status413PayloadTooLarge, ex.StatusCode);
        }

        [Fact]
        public async Task Save_Rejects_Disallowed_ContentType()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var storage = CreateStorage(root, maxBytes: 1024);

            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));

            var ex = await Assert.ThrowsAsync<AttachmentStorageException>(() => storage.SaveAsync(
                stream,
                "note.txt",
                "application/pdf",
                Guid.NewGuid(),
                "demo",
                CancellationToken.None));

            Assert.Equal(StatusCodes.Status415UnsupportedMediaType, ex.StatusCode);
        }
    }
}

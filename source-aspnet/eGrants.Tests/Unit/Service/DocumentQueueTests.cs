using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using eGrants.Models;
using eGrants.Repositories.Interfaces;
using eGrants.Services;
using eGrants.Services.Interfaces;

using Microsoft.Extensions.Configuration;

using Moq;

using Xunit;

namespace eGrants.Tests.Unit.Service
{
    public class DocumentQueueTests
    {
        private static IConfiguration CreateConfiguration() => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AppSettings:imageServerUrl"] = "https://egrants-web-dev.nci.nih.gov/",
                ["AppSettings:egrantsDocNewRelativePath"] = "data/funded2/nci/main/",
                ["AppSettings:egrantsDocModifyRelativePath"] = "data/funded/nci/modify/"
            }).Build();

        [Theory]
        [InlineData("doc_create_by_file", "https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123.pdf")]
        [InlineData("doc_create_by_ddrop", "https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123.pdf")]
        [InlineData("doc_create_pdf_by_file", "https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123.pdf")]
        [InlineData("doc_create_pdf_by_ddrop", "https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123.pdf")]
        [InlineData("doc_upload_by_file", "https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.pdf")]
        [InlineData("doc_upload_by_ddrop", "https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.pdf")]
        [InlineData("doc_upload_pdf_by_file", "https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.pdf")]
        [InlineData("doc_upload_pdf_by_ddrop", "https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.pdf")]
        public async Task QueueLocalDocument_UsesConfiguredUrlForAction(string action, string expected)
        {
            var queue = new Mock<IEraGrantFolderPushService>();
            EraGrantFolderQueueRequest? captured = null;
            queue.Setup(s => s.QueueDocumentAsync(It.IsAny<EraGrantFolderQueueRequest>(), It.IsAny<CancellationToken>()))
                .Callback<EraGrantFolderQueueRequest, CancellationToken>((request, _) => captured = request)
                .Returns(Task.CompletedTask);
            var service = new DocumentService(Mock.Of<IDocumentRepository>(), null, null, null, queue.Object, configuration: CreateConfiguration());
            var session = new SessionInfo { UserId = "uploader", Ic = "NCI", ImageServerUrl = "https://localhost:7275/" };

            await service.TryQueueForEraGrantFolderAsync(123, 456, 7, "detail", @"C:\PdfFileOutput\123.pdf", session, action);

            Assert.NotNull(captured);
            Assert.Equal(expected, captured.FilePath);
            Assert.Equal("123.pdf", captured.FileName);
        }

        [Fact]
        public async Task QueueLocalDocument_DoesNotQueueWhenImageServerIsNotConfigured()
        {
            var queue = new Mock<IEraGrantFolderPushService>(MockBehavior.Strict);
            var service = new DocumentService(Mock.Of<IDocumentRepository>(), null, null, null, queue.Object);
            var session = new SessionInfo { UserId = "uploader", Ic = "NCI" };

            await service.TryQueueForEraGrantFolderAsync(123, 456, 7, "detail", @"C:\PdfFileOutput\123.pdf", session, "doc_create_by_file");

            queue.Verify(s => s.QueueDocumentAsync(It.IsAny<EraGrantFolderQueueRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task QueueLocalDocument_EscapesFileNameInUrl()
        {
            var queue = new Mock<IEraGrantFolderPushService>();
            EraGrantFolderQueueRequest? captured = null;
            queue.Setup(s => s.QueueDocumentAsync(It.IsAny<EraGrantFolderQueueRequest>(), It.IsAny<CancellationToken>()))
                .Callback<EraGrantFolderQueueRequest, CancellationToken>((request, _) => captured = request)
                .Returns(Task.CompletedTask);
            var service = new DocumentService(Mock.Of<IDocumentRepository>(), null, null, null, queue.Object, configuration: CreateConfiguration());
            var session = new SessionInfo { UserId = "uploader", Ic = "NCI" };

            await service.TryQueueForEraGrantFolderAsync(123, 456, 7, "detail", @"C:\PdfFileOutput\123 #1.pdf", session, "doc_create_by_file");

            Assert.NotNull(captured);
            Assert.Equal("https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123%20%231.pdf", captured.FilePath);
            Assert.Equal("123 #1.pdf", captured.FileName);
        }

        [Theory]
        [InlineData(@"\\fileserver\egrants\funded2\nci\main\123.pdf", "doc_create_by_file")]
        [InlineData(@"\\fileserver\egrants\funded\nci\modify\123.pdf", "doc_upload_pdf_by_file")]
        public async Task QueueSavedDocument_UsesConfiguredUrl_AndDoesNotSend(string path, string action)
        {
            var queue = new Mock<IEraGrantFolderPushService>(MockBehavior.Strict);
            EraGrantFolderQueueRequest? captured = null;
            queue.Setup(s => s.QueueDocumentAsync(It.IsAny<EraGrantFolderQueueRequest>(), It.IsAny<CancellationToken>()))
                .Callback<EraGrantFolderQueueRequest, CancellationToken>((request, _) => captured = request)
                .Returns(Task.CompletedTask);
            var service = new DocumentService(Mock.Of<IDocumentRepository>(), null, null, null, queue.Object, configuration: CreateConfiguration());
            var session = new SessionInfo { UserId = "uploader", Ic = "NCI" };

            await service.TryQueueForEraGrantFolderAsync(123, 456, 7, "detail", path, session, action);

            Assert.NotNull(captured);
            Assert.Equal(123, captured.DocumentId);
            Assert.Equal(456, captured.ApplId);
            Assert.Equal(7, captured.CategoryId);
            Assert.Equal("detail", captured.SubCategory);
            Assert.Equal("123.pdf", captured.FileName);
            Assert.Equal(action == "doc_create_by_file"
                ? "https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/123.pdf"
                : "https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.pdf", captured.FilePath);
            Assert.Equal("uploader", captured.UploadedByUserId);
            Assert.Equal("NCI", captured.Ic);
            Assert.Equal(action, captured.SourceAction);
            queue.Verify(s => s.ProcessDocumentAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
            queue.Verify(s => s.ProcessPendingAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task QueueReplacement_UsesDocumentMetadataAndSavedPath()
        {
            var repository = new Mock<IDocumentRepository>();
            repository.Setup(r => r.GetDocInfo(123)).ReturnsAsync(new System.Collections.Generic.List<DocumentInformation>
            {
                new DocumentInformation { appl_id = 456, category_id = 7, sub_category_name = "detail" }
            });
            var queue = new Mock<IEraGrantFolderPushService>();
            EraGrantFolderQueueRequest? captured = null;
            queue.Setup(s => s.QueueDocumentAsync(It.IsAny<EraGrantFolderQueueRequest>(), It.IsAny<CancellationToken>()))
                .Callback<EraGrantFolderQueueRequest, CancellationToken>((request, _) => captured = request)
                .Returns(Task.CompletedTask);
            var service = new DocumentService(repository.Object, null, null, null, queue.Object, configuration: CreateConfiguration());
            const string path = @"\\fileserver\egrants\funded\nci\modify\123.docx";

            await service.TryQueueExistingDocumentAsync(123, path, new SessionInfo { UserId = "uploader", Ic = "NCI" }, "doc_upload_by_file");

            Assert.NotNull(captured);
            Assert.Equal(456, captured.ApplId);
            Assert.Equal(7, captured.CategoryId);
            Assert.Equal("detail", captured.SubCategory);
            Assert.Equal("https://egrants-web-dev.nci.nih.gov/data/funded/nci/modify/123.docx", captured.FilePath);
            Assert.Equal("123.docx", captured.FileName);
            queue.Verify(s => s.ProcessDocumentAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}

using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

using eGrants.DAL;
using eGrants.Models;
using eGrants.Services;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

using Xunit;

namespace eGrants.Tests.Integration
{
    public sealed class LocalDbQueueFactAttribute : FactAttribute
    {
        public LocalDbQueueFactAttribute()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("EGRANTS_LOCALDB_QUEUE_TESTS"), "true", StringComparison.OrdinalIgnoreCase))
            {
                Skip = "Set EGRANTS_LOCALDB_QUEUE_TESTS=true to run against a disposable LocalDB database.";
            }
        }
    }

    public class EraGrantFolderQueueSqlTests
    {
        [LocalDbQueueFact]
        public async Task Enqueue_AndUpgrade_PreserveSnapshots_AndRollBackTogether()
        {
            var databaseName = "EgrantsQueueTest_" + Guid.NewGuid().ToString("N");
            var masterBuilder = new SqlConnectionStringBuilder
            {
                DataSource = @"(localdb)\MSSQLLocalDB",
                InitialCatalog = "master",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                Pooling = false,
                ConnectTimeout = 30
            };
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync();
            var created = false;
            try
            {
                await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}]");
                created = true;
                var databaseBuilder = new SqlConnectionStringBuilder(masterBuilder.ConnectionString) { InitialCatalog = databaseName };
                await using var connection = new SqlConnection(databaseBuilder.ConnectionString);
                await connection.OpenAsync();
                await ExecuteAsync(connection, @"
CREATE TABLE dbo.categories (category_id INT PRIMARY KEY, category_name NVARCHAR(200) NOT NULL, can_upload CHAR(1));
CREATE TABLE dbo.egrants (document_id INT PRIMARY KEY, category_id INT, created_date DATETIME2,
    file_modified_date DATETIME2, modified_date DATETIME2, url NVARCHAR(300), sub_category_name NVARCHAR(200));
INSERT dbo.categories VALUES (7, 'Application Update', 'Y');
INSERT dbo.egrants VALUES (123, 7, SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME(), 'data/file.pdf', 'detail');
INSERT dbo.egrants VALUES (124, 7, SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME(), 'data/file.pdf', 'detail');");

                var scripts = FindScriptsDirectory();
                var baseScript = await File.ReadAllTextAsync(Path.Combine(scripts, "eGrants-1401_create_era_grant_folder_push_backend.sql"));
                await ExecuteAsync(connection, baseScript);
                await ExecuteAsync(connection, baseScript);

                // Simulate the prior schema, including its non-filtered unique index.
                await ExecuteAsync(connection, @"
ALTER TABLE dbo.egrants_era_push_queue DROP COLUMN file_path, doc_label, upload_comments, service_userid;
ALTER TABLE dbo.egrants_era_push_audit DROP COLUMN event_type, queue_snapshot;
DROP INDEX IX_egrants_era_push_queue_document_doctype ON dbo.egrants_era_push_queue;
CREATE UNIQUE INDEX UX_egrants_era_push_queue_document_doctype ON dbo.egrants_era_push_queue(document_id, era_doctype_code);
INSERT dbo.egrants_era_push_queue (document_id, appl_id, category_id, era_doctype_code, status, uploaded_on_utc, uploaded_by_userid)
VALUES (999, 456, 7, 'AD', 'Pending', SYSUTCDATETIME(), 'legacy');");
                var upgrade = await File.ReadAllTextAsync(Path.Combine(scripts, "eGrants-1401_add_queued_upload_snapshot.sql"));
                await ExecuteAsync(connection, upgrade);
                await ExecuteAsync(connection, upgrade);
                await using (var legacy = new SqlCommand("SELECT file_path, doc_label, service_userid FROM dbo.egrants_era_push_queue WHERE document_id = 999", connection))
                await using (var legacyReader = await legacy.ExecuteReaderAsync())
                {
                    Assert.True(await legacyReader.ReadAsync());
                    Assert.True(legacyReader.IsDBNull(0));
                    Assert.True(legacyReader.IsDBNull(1));
                    Assert.True(legacyReader.IsDBNull(2));
                }

                var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(databaseBuilder.ConnectionString).Options;
                await using var context = new AppDbContext(options);
                var push = new EraGrantFolderPushService(context, new ConfigurationBuilder().Build(),
                    Options.Create(new EraGrantFolderPushOptions { EnableQueue = true, MinUploadDateUtc = new DateTime(2000, 1, 1) }));
                var request = new EraGrantFolderQueueRequest
                {
                    DocumentId = 123, ApplId = 456, CategoryId = 7, SubCategory = "detail",
                    FileName = "123.pdf", FilePath = "https://files.example.test/data/funded2/nci/main/123.pdf",
                    UploadedByUserId = "uploader", Ic = "NCI", SourceAction = "doc_create_by_file"
                };
                request.ApplId = 0;
                await Assert.ThrowsAsync<ArgumentException>(() => push.QueueDocumentAsync(request));
                request.ApplId = 456;
                request.FilePath = @"\\server\share\main\123.pdf";
                await Assert.ThrowsAsync<ArgumentException>(() => push.QueueDocumentAsync(request));
                request.FilePath = "https://files.example.test/" + new string('a', 2048) + "/123.pdf";
                await Assert.ThrowsAsync<ArgumentException>(() => push.QueueDocumentAsync(request));
                request.FilePath = "https://files.example.test/data/funded2/nci/main/other.pdf";
                await Assert.ThrowsAsync<ArgumentException>(() => push.QueueDocumentAsync(request));
                request.FilePath = "https://files.example.test/data/funded2/nci/main/123.pdf";
                await push.QueueDocumentAsync(request);
                request.FilePath = "https://files.example.test/data/funded/nci/modify/123.pdf";
                request.SourceAction = "doc_upload_pdf_by_file";
                await push.QueueDocumentAsync(request);

                await using (var command = new SqlCommand(@"
SELECT q.status, q.file_path, q.doc_label, q.upload_comments, q.uploaded_by_userid, q.service_userid,
       (SELECT COUNT(*) FROM dbo.egrants_era_push_queue WHERE document_id = 123),
       (SELECT COUNT(*) FROM dbo.egrants_era_push_audit WHERE event_type = 'Queued'),
       (SELECT TOP 1 queue_snapshot FROM dbo.egrants_era_push_audit ORDER BY audit_id)
FROM dbo.egrants_era_push_queue q WHERE q.document_id = 123", connection))
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal("Pending", reader.GetString(0));
                    Assert.Equal(request.FilePath, reader.GetString(1));
                    Assert.Equal("Application Update", reader.GetString(2));
                    Assert.Equal("detail", reader.GetString(3));
                    Assert.Equal("uploader", reader.GetString(4));
                    Assert.False(string.IsNullOrWhiteSpace(reader.GetString(5)));
                    Assert.Equal(1, reader.GetInt32(6));
                    Assert.Equal(2, reader.GetInt32(7));
                    using var snapshot = JsonDocument.Parse(reader.GetString(8));
                    Assert.Equal("https://files.example.test/data/funded2/nci/main/123.pdf", snapshot.RootElement.GetProperty("file_path").GetString());
                }

                await using var secondContext = new AppDbContext(options);
                var secondPush = new EraGrantFolderPushService(secondContext, new ConfigurationBuilder().Build(),
                    Options.Create(new EraGrantFolderPushOptions { EnableQueue = true, MinUploadDateUtc = new DateTime(2000, 1, 1) }));
                var concurrentRequest = new EraGrantFolderQueueRequest
                {
                    DocumentId = 123, ApplId = 456, CategoryId = 7, SubCategory = "detail",
                    FileName = "123.pdf", FilePath = "https://files.example.test/data/other/123.pdf",
                    UploadedByUserId = "other", Ic = "NCI", SourceAction = "doc_upload_by_file"
                };
                await Task.WhenAll(push.QueueDocumentAsync(request), secondPush.QueueDocumentAsync(concurrentRequest));

                string currentPath;
                await using (var command = new SqlCommand(@"
SELECT file_path, (SELECT COUNT(*) FROM dbo.egrants_era_push_queue WHERE document_id = 123),
       (SELECT COUNT(*) FROM dbo.egrants_era_push_audit)
FROM dbo.egrants_era_push_queue WHERE document_id = 123", connection))
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    Assert.True(await reader.ReadAsync());
                    currentPath = reader.GetString(0);
                    Assert.Contains(currentPath, new[] { request.FilePath, concurrentRequest.FilePath });
                    Assert.Equal(1, reader.GetInt32(1));
                    Assert.Equal(4, reader.GetInt32(2));
                }

                await ExecuteAsync(connection, @"
INSERT dbo.egrants_era_push_queue (document_id, appl_id, category_id, era_doctype_code, status, uploaded_on_utc, uploaded_by_userid)
SELECT document_id, appl_id, category_id, era_doctype_code, 'Retry', uploaded_on_utc, uploaded_by_userid
FROM dbo.egrants_era_push_queue WHERE document_id = 123;");
                var duplicateError = await Assert.ThrowsAsync<SqlException>(() => push.QueueDocumentAsync(request));
                Assert.Equal(50002, duplicateError.Number);
                await ExecuteAsync(connection, "DELETE dbo.egrants_era_push_queue WHERE document_id = 123 AND status = 'Retry'");

                await ExecuteAsync(connection, "UPDATE dbo.egrants_era_push_queue SET status = 'Processing' WHERE document_id = 123");
                var processingError = await Assert.ThrowsAsync<SqlException>(() => push.QueueDocumentAsync(request));
                Assert.Equal(50001, processingError.Number);
                await ExecuteAsync(connection, "UPDATE dbo.egrants_era_push_queue SET status = 'Pending' WHERE document_id = 123");

                await ExecuteAsync(connection, "ALTER TABLE dbo.egrants_era_push_audit WITH NOCHECK ADD CONSTRAINT CK_test_no_new_queue_events CHECK (event_type <> 'Queued')");
                request.FilePath = "https://files.example.test/data/changed/123.pdf";
                await Assert.ThrowsAsync<SqlException>(() => push.QueueDocumentAsync(request));
                await using var verify = new SqlCommand(@"
SELECT file_path, (SELECT COUNT(*) FROM dbo.egrants_era_push_audit)
FROM dbo.egrants_era_push_queue WHERE document_id = 123", connection);
                await using var verifyReader = await verify.ExecuteReaderAsync();
                Assert.True(await verifyReader.ReadAsync());
                Assert.Equal(currentPath, verifyReader.GetString(0));
                Assert.Equal(4, verifyReader.GetInt32(1));
                await verifyReader.DisposeAsync();

                await ExecuteAsync(connection, @"
ALTER TABLE dbo.egrants_era_push_audit DROP CONSTRAINT CK_test_no_new_queue_events;
UPDATE dbo.egrants_era_push_queue SET status = 'Sent' WHERE document_id = 123;");
                await push.QueueDocumentAsync(request);
                await using var reupload = new SqlCommand(@"
SELECT COUNT(*), SUM(CASE WHEN status = 'Pending' THEN 1 ELSE 0 END)
FROM dbo.egrants_era_push_queue WHERE document_id = 123", connection);
                await using var reuploadReader = await reupload.ExecuteReaderAsync();
                Assert.True(await reuploadReader.ReadAsync());
                Assert.Equal(2, reuploadReader.GetInt32(0));
                Assert.Equal(1, reuploadReader.GetInt32(1));
                await reuploadReader.DisposeAsync();

                request.DocumentId = 124;
                request.ApplId = -41579335;
                concurrentRequest.DocumentId = 124;
                concurrentRequest.ApplId = -41579335;
                await Task.WhenAll(push.QueueDocumentAsync(request), secondPush.QueueDocumentAsync(concurrentRequest));
                await using var firstUploads = new SqlCommand(@"
SELECT q.appl_id, q.push_endpoint_url,
       (SELECT COUNT(*) FROM dbo.egrants_era_push_queue WHERE document_id = 124 AND status = 'Pending'),
       (SELECT COUNT(*) FROM dbo.egrants_era_push_audit a WHERE a.queue_id = q.queue_id),
       (SELECT TOP 1 queue_snapshot FROM dbo.egrants_era_push_audit a WHERE a.queue_id = q.queue_id ORDER BY audit_id)
FROM dbo.egrants_era_push_queue q WHERE q.document_id = 124 AND q.status = 'Pending'", connection);
                await using var firstUploadsReader = await firstUploads.ExecuteReaderAsync();
                Assert.True(await firstUploadsReader.ReadAsync());
                Assert.Equal(-41579335, firstUploadsReader.GetInt32(0));
                Assert.Contains("/AD/-41579335/", firstUploadsReader.GetString(1));
                Assert.Equal(1, firstUploadsReader.GetInt32(2));
                Assert.Equal(2, firstUploadsReader.GetInt32(3));
                using var negativeSnapshot = JsonDocument.Parse(firstUploadsReader.GetString(4));
                Assert.Equal(-41579335, negativeSnapshot.RootElement.GetProperty("appl_id").GetInt32());
                await firstUploadsReader.DisposeAsync();

                request.FilePath = "https://unavailable.example.invalid/data/funded2/nci/main/124.pdf";
                request.FileName = "124.pdf";
                await push.QueueDocumentAsync(request);
                await using var savedPath = new SqlCommand(@"
SELECT q.file_path, a.queue_snapshot
FROM dbo.egrants_era_push_queue q
CROSS APPLY (SELECT TOP 1 queue_snapshot FROM dbo.egrants_era_push_audit
             WHERE queue_id = q.queue_id ORDER BY audit_id DESC) a
WHERE q.document_id = 124 AND q.status = 'Pending'", connection);
                await using var savedPathReader = await savedPath.ExecuteReaderAsync();
                Assert.True(await savedPathReader.ReadAsync());
                Assert.Equal(request.FilePath, savedPathReader.GetString(0));
                using var savedSnapshot = JsonDocument.Parse(savedPathReader.GetString(1));
                Assert.Equal(request.FilePath, savedSnapshot.RootElement.GetProperty("file_path").GetString());
            }
            finally
            {
                if (created)
                {
                    await ExecuteAsync(master, $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
                }
            }
        }

        private static async Task ExecuteAsync(SqlConnection connection, string sql)
        {
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private static string FindScriptsDirectory()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                var candidate = Path.Combine(directory.FullName, "eGrants", "Database", "Scripts");
                if (Directory.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            throw new InvalidOperationException("Could not find eGrants SQL scripts.");
        }
    }
}

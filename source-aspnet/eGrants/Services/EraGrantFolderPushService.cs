using System.Data;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;

using eGrants.DAL;
using eGrants.Models;
using eGrants.Services.Interfaces;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

using Serilog;

namespace eGrants.Services
{
    public class EraGrantFolderPushService : IEraGrantFolderPushService
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly EraGrantFolderPushOptions _options;

        public EraGrantFolderPushService(
            AppDbContext context,
            IConfiguration configuration,
            IOptions<EraGrantFolderPushOptions> options)
        {
            _context = context;
            _configuration = configuration;
            _options = options?.Value ?? new EraGrantFolderPushOptions();
        }

        public async Task QueueDocumentAsync(EraGrantFolderQueueRequest request, CancellationToken cancellationToken = default)
        {
            if (!_options.EnableQueue)
            {
                return;
            }

            if (request == null || request.DocumentId <= 0 || request.ApplId == 0 || request.CategoryId <= 0
                || !Uri.TryCreate(request.FilePath, UriKind.Absolute, out var fileUri)
                || request.FilePath.Length > 2048
                || (fileUri.Scheme != Uri.UriSchemeHttp && fileUri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(fileUri.Query) || !string.IsNullOrEmpty(fileUri.Fragment)
                || !string.IsNullOrEmpty(fileUri.UserInfo)
                || string.IsNullOrWhiteSpace(request.FileName) || string.IsNullOrWhiteSpace(request.UploadedByUserId)
                || !string.Equals(Uri.UnescapeDataString(fileUri.Segments.Last()), request.FileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Queue requests require a nonzero application ID, positive document and category IDs, an HTTP(S) file URL of at most 2048 characters matching the file name, and an uploader.", nameof(request));
            }

            if (!IsManualUploadSource(request.SourceAction))
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; source action {SourceAction} is not a manual upload action.",
                    request.DocumentId,
                    request.SourceAction);
                return;
            }

            using var conn = new SqlConnection(_context.Database.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            var eligibility = await ResolveDocumentEligibilityAsync(conn, request.DocumentId, cancellationToken);
            if (eligibility == null)
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; document metadata could not be resolved.",
                    request.DocumentId);
                return;
            }

            if (eligibility.FileChangedOnUtc < _options.MinUploadDateUtc)
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; file changed on {FileChangedOnUtc} is before cutoff {CutoffUtc}",
                    request.DocumentId,
                    eligibility.FileChangedOnUtc,
                    _options.MinUploadDateUtc);
                return;
            }

            if (eligibility.MetadataChangedOnUtc < _options.MinUploadDateUtc)
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; metadata changed on {MetadataChangedOnUtc} is before cutoff {CutoffUtc}",
                    request.DocumentId,
                    eligibility.MetadataChangedOnUtc,
                    _options.MinUploadDateUtc);
                return;
            }

            if (!eligibility.IsLocallyStored)
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; document URL indicates external/link-only storage.",
                    request.DocumentId);
                return;
            }

            var mapping = await ResolveMappingAsync(conn, request.CategoryId, request.SubCategory, cancellationToken);
            if (mapping == null)
            {
                Log.Information(
                    "No active eRA mapping found for category {CategoryId}/{SubCategory}. Skipping queue for doc {DocumentId}.",
                    request.CategoryId,
                    request.SubCategory,
                    request.DocumentId);
                return;
            }

            if (mapping.IsExcluded || mapping.IsResearchPending || string.IsNullOrWhiteSpace(mapping.EraDoctypeCode))
            {
                Log.Information(
                    "Mapping for category {CategoryId}/{SubCategory} is excluded or pending. Skipping queue for doc {DocumentId}.",
                    request.CategoryId,
                    request.SubCategory,
                    request.DocumentId);
                return;
            }

            var item = new EraGrantFolderQueueItem
            {
                DocumentId = request.DocumentId,
                ApplId = request.ApplId,
                EraDoctypeCode = mapping.EraDoctypeCode,
                UploadedByUserId = request.UploadedByUserId
            };
            var serviceUser = await ResolveServiceUserAsync(item, cancellationToken);
            var endpoint = ResolveEndpoint(item, serviceUser);

            using var cmd = new SqlCommand(@"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @changed TABLE (queue_id BIGINT NOT NULL);
DECLARE @processing INT;
DECLARE @active_count INT;

SELECT @processing = MAX(CASE WHEN status = 'Processing' THEN 1 ELSE 0 END),
       @active_count = SUM(CASE WHEN status IN ('Pending', 'Retry', 'Processing') THEN 1 ELSE 0 END)
FROM dbo.egrants_era_push_queue WITH (UPDLOCK, HOLDLOCK)
WHERE document_id = @document_id AND era_doctype_code = @era_doctype_code;

IF @active_count > 1
    THROW 50002, 'Multiple active queue items exist for this document and eRA document type.', 1;
IF @processing = 1
    THROW 50001, 'Cannot queue a replacement while the existing item is processing.', 1;

UPDATE dbo.egrants_era_push_queue
SET appl_id = @appl_id,
    category_id = @category_id,
    sub_category = @sub_category,
    file_name = @file_name,
    file_path = @file_path,
    doc_label = @doc_label,
    upload_comments = @upload_comments,
    service_userid = @service_userid,
    push_endpoint_url = @push_endpoint_url,
    source_action = @source_action,
    status = 'Pending',
    retry_count = 0,
    queued_on_utc = SYSUTCDATETIME(),
    last_attempt_on_utc = NULL,
    next_attempt_on_utc = SYSUTCDATETIME(),
    sent_on_utc = NULL,
    uploaded_on_utc = @uploaded_on_utc,
    uploaded_by_userid = @uploaded_by_userid,
    ic = @ic,
    last_error = NULL,
    modified_on_utc = SYSUTCDATETIME()
OUTPUT inserted.queue_id INTO @changed
WHERE document_id = @document_id AND era_doctype_code = @era_doctype_code
  AND status IN ('Pending', 'Retry');

IF NOT EXISTS (SELECT 1 FROM @changed)
BEGIN
    INSERT INTO dbo.egrants_era_push_queue
    (
        document_id, appl_id, category_id, sub_category, era_doctype_code,
        file_name, file_path, doc_label, upload_comments, service_userid, push_endpoint_url,
        source_action, status, retry_count, queued_on_utc, next_attempt_on_utc,
        uploaded_on_utc, uploaded_by_userid, ic, created_on_utc, modified_on_utc
    )
    OUTPUT inserted.queue_id INTO @changed
    VALUES
    (
        @document_id, @appl_id, @category_id, @sub_category, @era_doctype_code,
        @file_name, @file_path, @doc_label, @upload_comments, @service_userid, @push_endpoint_url,
        @source_action, 'Pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME(),
        @uploaded_on_utc, @uploaded_by_userid, @ic, SYSUTCDATETIME(), SYSUTCDATETIME()
    );
END;

INSERT INTO dbo.egrants_era_push_audit
    (queue_id, event_type, push_endpoint_url, queue_snapshot, created_on_utc)
SELECT q.queue_id, 'Queued', q.push_endpoint_url,
       (SELECT q.document_id, q.appl_id, q.category_id, q.sub_category, q.era_doctype_code,
               q.file_name, q.file_path, q.doc_label, q.upload_comments, q.service_userid,
               q.push_endpoint_url, q.source_action, q.uploaded_on_utc, q.uploaded_by_userid, q.ic
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES), SYSUTCDATETIME()
FROM dbo.egrants_era_push_queue q
JOIN @changed changed ON changed.queue_id = q.queue_id;
COMMIT TRANSACTION;", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@document_id", request.DocumentId);
            cmd.Parameters.AddWithValue("@appl_id", request.ApplId);
            cmd.Parameters.AddWithValue("@category_id", request.CategoryId);
            cmd.Parameters.AddWithValue("@sub_category", (object?)request.SubCategory ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@era_doctype_code", mapping.EraDoctypeCode);
            cmd.Parameters.AddWithValue("@file_name", request.FileName);
            cmd.Parameters.AddWithValue("@file_path", request.FilePath);
            cmd.Parameters.AddWithValue("@doc_label", eligibility.DocLabel);
            cmd.Parameters.AddWithValue("@upload_comments", eligibility.Comments);
            cmd.Parameters.AddWithValue("@service_userid", serviceUser);
            cmd.Parameters.AddWithValue("@push_endpoint_url", string.IsNullOrWhiteSpace(endpoint) ? DBNull.Value : endpoint);
            cmd.Parameters.AddWithValue("@source_action", (object?)request.SourceAction ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@uploaded_on_utc", eligibility.FileChangedOnUtc);
            cmd.Parameters.AddWithValue("@uploaded_by_userid", request.UploadedByUserId);
            cmd.Parameters.AddWithValue("@ic", (object?)request.Ic ?? DBNull.Value);

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken = default)
        {
            if (!_options.EnableProcessor)
            {
                return 0;
            }

            using var conn = new SqlConnection(_context.Database.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            var items = await LoadPendingItemsAsync(conn, null, cancellationToken);
            var processedCount = await ProcessItemsAsync(conn, items, cancellationToken);

            return processedCount;
        }

        public async Task<int> ProcessDocumentAsync(int documentId, CancellationToken cancellationToken = default)
        {
            if (!_options.EnableProcessor || documentId <= 0)
            {
                return 0;
            }

            using var conn = new SqlConnection(_context.Database.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            var items = await LoadPendingItemsAsync(conn, documentId, cancellationToken);
            var processedCount = await ProcessItemsAsync(conn, items, cancellationToken);

            return processedCount;
        }

        private async Task<int> ProcessItemsAsync(
            SqlConnection conn,
            List<EraGrantFolderQueueItem> items,
            CancellationToken cancellationToken)
        {
            var processedCount = 0;

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!await MarkProcessingAsync(conn, item.QueueId, cancellationToken))
                {
                    continue;
                }

                var pushResult = await TryPushAsync(item, cancellationToken);
                await WriteAuditAsync(conn, item.QueueId, pushResult.Endpoint, pushResult.RequestSummary, pushResult.ResponseSummary, pushResult.StatusCode, cancellationToken);
                await UpdateResultAsync(conn, item, pushResult.Success, pushResult.ErrorMessage, pushResult.Endpoint, cancellationToken);
                processedCount++;
            }

            return processedCount;
        }

        private async Task<List<EraGrantFolderQueueItem>> LoadPendingItemsAsync(
            SqlConnection conn,
            int? documentId,
            CancellationToken cancellationToken)
        {
            var list = new List<EraGrantFolderQueueItem>();

            var cmd = new SqlCommand(@"
SELECT TOP (@batch_size)
    queue_id,
    document_id,
    appl_id,
    category_id,
    sub_category,
    era_doctype_code,
    file_name,
    uploaded_by_userid,
    ic,
    retry_count
FROM dbo.egrants_era_push_queue WITH (READPAST)
WHERE status IN ('Pending', 'Retry')
  AND (next_attempt_on_utc IS NULL OR next_attempt_on_utc <= SYSUTCDATETIME())
  AND (@document_id IS NULL OR document_id = @document_id)
ORDER BY queued_on_utc, queue_id", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@batch_size", Math.Max(1, _options.BatchSize));
            cmd.Parameters.AddWithValue("@document_id", (object?)documentId ?? DBNull.Value);

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                list.Add(new EraGrantFolderQueueItem
                {
                    QueueId = reader.GetInt64(0),
                    DocumentId = reader.GetInt32(1),
                    ApplId = reader.GetInt32(2),
                    CategoryId = reader.GetInt32(3),
                    SubCategory = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    EraDoctypeCode = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                    FileName = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    UploadedByUserId = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    Ic = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                    RetryCount = reader.GetInt32(9)
                });
            }

            return list;
        }

        private async Task<bool> MarkProcessingAsync(SqlConnection conn, long queueId, CancellationToken cancellationToken)
        {
            var cmd = new SqlCommand(@"
UPDATE dbo.egrants_era_push_queue
SET status = 'Processing',
    last_attempt_on_utc = SYSUTCDATETIME(),
    modified_on_utc = SYSUTCDATETIME()
WHERE queue_id = @queue_id
  AND status IN ('Pending', 'Retry')", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@queue_id", queueId);
            return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
        }

        private async Task<(bool Success, string ErrorMessage, int? StatusCode, string RequestSummary, string ResponseSummary, string Endpoint)> TryPushAsync(EraGrantFolderQueueItem item, CancellationToken cancellationToken)
        {
            try
            {
                var serviceUser = await ResolveServiceUserAsync(item, cancellationToken);

                var endpoint = ResolveEndpoint(item, serviceUser);
                if (string.IsNullOrWhiteSpace(endpoint))
                {
                    return (false, "EraGrantFolderPush endpoint is not configured. Set Endpoint or EraUrlBase/EndpointPath.", null, string.Empty, string.Empty, string.Empty);
                }

                var filePath = ResolveStoredFilePath(item);
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return (false, $"Endpoint={endpoint}; Document file could not be found for upload.", null,
                        $"docId={item.DocumentId};applId={item.ApplId};docType={item.EraDoctypeCode};user={serviceUser}",
                        "missing-file", endpoint);
                }

                if (!IsSupportedFileForDocType(item.EraDoctypeCode, filePath, out var validationMessage))
                {
                    return (false, $"Endpoint={endpoint}; {validationMessage}", null,
                        $"docId={item.DocumentId};applId={item.ApplId};docType={item.EraDoctypeCode};user={serviceUser}",
                        "unsupported-file-type", endpoint);
                }

                var (docLabel, comments) = await ResolveDocLabelAndCommentsAsync(item, cancellationToken);
                var fileSizeBytes = new FileInfo(filePath).Length;

                using var client = CreateMutualTlsClient();
                using var form = BuildMultipartForm(item, filePath, docLabel, comments);
                using var bufferedContent = await BuildBufferedMultipartContentAsync(form, cancellationToken);

                var requestSummary = $"POST {endpoint}; docType={item.EraDoctypeCode}; applId={item.ApplId}; user={serviceUser}; file={Path.GetFileName(filePath)}; size={fileSizeBytes}";

                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Version = new Version(1, 1),
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
                    Content = bufferedContent
                };
                request.Headers.ExpectContinue = false;
                request.Headers.ConnectionClose = true;

                using var response = await client.SendAsync(request, cancellationToken);
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if ((int)response.StatusCode == 201 || response.IsSuccessStatusCode)
                {
                    return (true, string.Empty, (int)response.StatusCode, requestSummary, Truncate(responseBody, 2000), endpoint);
                }

                return (
                    false,
                    $"Endpoint={endpoint}; HTTP {(int)response.StatusCode}: {Truncate(responseBody, 1000)}",
                    (int)response.StatusCode,
                    requestSummary,
                    Truncate(responseBody, 2000),
                    endpoint);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "eRA grant-folder push failed for queue item {QueueId}", item.QueueId);
                var serviceUser = await ResolveServiceUserAsync(item, cancellationToken);
                var endpoint = ResolveEndpoint(item, serviceUser);
                return (
                    false,
                    $"Endpoint={endpoint}; {ex.Message}",
                    null,
                    $"docId={item.DocumentId};applId={item.ApplId};docType={item.EraDoctypeCode};user={serviceUser}",
                    Truncate(ex.ToString(), 2000),
                    endpoint);
            }
        }

        private string ResolveEndpoint(EraGrantFolderQueueItem item, string serviceUser)
        {
            if (Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out Uri? absoluteEndpoint))
            {
                return ReplaceEndpointTokens(absoluteEndpoint.ToString(), item, serviceUser);
            }

            var eraBaseUrl = ResolveEraBaseUrl();

            if (Uri.TryCreate(eraBaseUrl, UriKind.Absolute, out Uri? baseUri))
            {
                if (!string.IsNullOrWhiteSpace(_options.Endpoint))
                {
                    return ReplaceEndpointTokens(new Uri(baseUri, _options.Endpoint.TrimStart('/')).AbsoluteUri, item, serviceUser);
                }

                if (!string.IsNullOrWhiteSpace(_options.EndpointPath))
                {
                    return ReplaceEndpointTokens(new Uri(baseUri, _options.EndpointPath.TrimStart('/')).AbsoluteUri, item, serviceUser);
                }

                return baseUri.AbsoluteUri;
            }

            return string.Empty;
        }

        private string ResolveEraBaseUrl()
        {
            if (!string.IsNullOrWhiteSpace(_options.EraUrlBase))
            {
                return _options.EraUrlBase;
            }

            var fromSection = _configuration["EraGrantFolderPush:EraUrlBase"];
            if (!string.IsNullOrWhiteSpace(fromSection))
            {
                return fromSection;
            }

            var fromAppSettings = _configuration["AppSettings:eraUrlBase"];
            if (!string.IsNullOrWhiteSpace(fromAppSettings))
            {
                return fromAppSettings;
            }

            return string.Empty;
        }

        private static string ReplaceEndpointTokens(string template, EraGrantFolderQueueItem item, string serviceUser)
        {
            var docType = Uri.EscapeDataString(item.EraDoctypeCode ?? string.Empty);
            var applId = Uri.EscapeDataString(item.ApplId.ToString());
            var user = Uri.EscapeDataString(serviceUser ?? string.Empty);

            return template
                // literal tokens
                .Replace("{docType}", docType, StringComparison.OrdinalIgnoreCase)
                .Replace("{applId}", applId, StringComparison.OrdinalIgnoreCase)
                .Replace("{user}", user, StringComparison.OrdinalIgnoreCase)
                // URI-encoded tokens (e.g. %7BdocType%7D)
                .Replace("%7BdocType%7D", docType, StringComparison.OrdinalIgnoreCase)
                .Replace("%7BapplId%7D", applId, StringComparison.OrdinalIgnoreCase)
                .Replace("%7Buser%7D", user, StringComparison.OrdinalIgnoreCase);
        }

        private Task<string> ResolveServiceUserAsync(EraGrantFolderQueueItem item, CancellationToken cancellationToken)
        {
            // Temporary override requested by business for stage testing.
            // TODO: Remove hardcoded value and restore DB-driven specialist userid resolution.
            return Task.FromResult("COFIECM");
        }

        private HttpClient CreateMutualTlsClient()
        {
            // Temporary environment rule may override cert/base-url per appsettings.{Environment}.json
            // (for example Local currently points to stage URL + stage PFX for testing).
            var certPath = _configuration["AppSettings:certPath"];
            var certPass = _configuration["AppSettings:certPass"];

            var certFileExists = !string.IsNullOrWhiteSpace(certPath) && File.Exists(certPath);
            var passwordIsPlaceholder = string.Equals(certPass, "{CERT_PASSWORD}", StringComparison.OrdinalIgnoreCase);
            Log.Information(
                "eRA mTLS certificate diagnostics: Path='{CertPath}', Exists={CertExists}, PasswordPlaceholder={PasswordPlaceholder}",
                certPath,
                certFileExists,
                passwordIsPlaceholder);

            if (string.IsNullOrWhiteSpace(certPath) || !File.Exists(certPath))
            {
                throw new InvalidOperationException("AppSettings:certPath is missing or certificate file does not exist.");
            }

            var certificate = new X509Certificate2(certPath, certPass);
            Log.Information(
                "eRA mTLS certificate loaded: Subject='{Subject}', Thumbprint='{Thumbprint}', NotAfter='{NotAfter:O}', HasPrivateKey={HasPrivateKey}",
                certificate.Subject,
                certificate.Thumbprint,
                certificate.NotAfter,
                certificate.HasPrivateKey);

            var handler = new HttpClientHandler();
            handler.ClientCertificates.Add(certificate);

            return new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(Math.Max(10, _options.TimeoutSeconds))
            };
        }

        private static async Task<ByteArrayContent> BuildBufferedMultipartContentAsync(
            MultipartFormDataContent form,
            CancellationToken cancellationToken)
        {
            await using var memoryStream = new MemoryStream();
            await form.CopyToAsync(memoryStream, cancellationToken);
            var payload = memoryStream.ToArray();

            var bufferedContent = new ByteArrayContent(payload);

            if (form.Headers.ContentType is not null)
            {
                bufferedContent.Headers.ContentType = MediaTypeHeaderValue.Parse(form.Headers.ContentType.ToString());
            }

            return bufferedContent;
        }

        private MultipartFormDataContent BuildMultipartForm(EraGrantFolderQueueItem item, string filePath, string docLabel, string comments)
        {
            var form = new MultipartFormDataContent();

            // Required by eRA service contract
            form.Add(new StringContent(docLabel ?? string.Empty), "docLabel");
            form.Add(new StringContent(Truncate(comments ?? string.Empty, 2000)), "comments");

            var fileBytes = File.ReadAllBytes(filePath);
            var fileContent = new ByteArrayContent(fileBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(GetContentType(filePath));

            form.Add(fileContent, "uploadFile", Path.GetFileName(filePath));
            return form;
        }

        private async Task<(string DocLabel, string Comments)> ResolveDocLabelAndCommentsAsync(EraGrantFolderQueueItem item, CancellationToken cancellationToken)
        {
            var fallbackLabel = string.IsNullOrWhiteSpace(item.EraDoctypeCode) ? "Document" : item.EraDoctypeCode;
            var fallbackComments = item.SubCategory ?? string.Empty;

            try
            {
                using var conn = new SqlConnection(_context.Database.GetConnectionString());
                await conn.OpenAsync(cancellationToken);

                var cmd = new SqlCommand(@"
SELECT TOP 1
    COALESCE(NULLIF(LTRIM(RTRIM(c.category_name)), ''), 'Document') AS category_name,
    COALESCE(NULLIF(LTRIM(RTRIM(e.sub_category_name)), ''), '') AS sub_category_name
FROM dbo.egrants e
LEFT JOIN dbo.categories c ON c.category_id = e.category_id
WHERE e.document_id = @document_id", conn)
                {
                    CommandType = CommandType.Text
                };
                cmd.Parameters.AddWithValue("@document_id", item.DocumentId);

                using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    var label = reader.IsDBNull(0) ? fallbackLabel : reader.GetString(0);
                    var comments = reader.IsDBNull(1) ? fallbackComments : reader.GetString(1);
                    return (label, comments);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not resolve label/comments metadata for document_id {DocumentId}", item.DocumentId);
            }

            return (fallbackLabel, fallbackComments);
        }

        private static bool IsManualUploadSource(string? sourceAction)
        {
            if (string.IsNullOrWhiteSpace(sourceAction))
            {
                return false;
            }

            return sourceAction.Equals("doc_create_by_file", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_create_by_ddrop", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_upload_by_file", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_upload_by_ddrop", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_create_pdf_by_file", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_create_pdf_by_ddrop", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_upload_pdf_by_file", StringComparison.OrdinalIgnoreCase)
                || sourceAction.Equals("doc_upload_pdf_by_ddrop", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<DocumentEligibility?> ResolveDocumentEligibilityAsync(
            SqlConnection conn,
            int documentId,
            CancellationToken cancellationToken)
        {
            var cmd = new SqlCommand(@"
SELECT TOP 1
    e.created_date,
    e.file_modified_date,
    e.modified_date,
    e.url,
    COALESCE(NULLIF(LTRIM(RTRIM(c.category_name)), ''), 'Document'),
    COALESCE(NULLIF(LTRIM(RTRIM(e.sub_category_name)), ''), '')
FROM dbo.egrants e
LEFT JOIN dbo.categories c ON c.category_id = e.category_id
WHERE e.document_id = @document_id", conn)
            {
                CommandType = CommandType.Text
            };
            cmd.Parameters.AddWithValue("@document_id", documentId);

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            DateTime createdDateUtc = ParseUtc(reader, 0) ?? DateTime.MinValue;
            DateTime fileModifiedDateUtc = ParseUtc(reader, 1) ?? createdDateUtc;
            DateTime metadataModifiedDateUtc = ParseUtc(reader, 2) ?? createdDateUtc;
            var url = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);

            return new DocumentEligibility
            {
                FileChangedOnUtc = fileModifiedDateUtc,
                MetadataChangedOnUtc = metadataModifiedDateUtc,
                IsLocallyStored = IsLocalStorageUrl(url),
                DocLabel = reader.GetString(4),
                Comments = Truncate(reader.GetString(5), 2000)
            };
        }

        private static DateTime? ParseUtc(SqlDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal))
            {
                return null;
            }

            var raw = reader.GetValue(ordinal);
            if (raw is DateTime dt)
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }

            if (DateTime.TryParse(raw?.ToString(), out var parsed))
            {
                return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            }

            return null;
        }

        private static bool IsLocalStorageUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            // External/linked artifacts should not be queued for upload.
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        private string ResolveStoredFilePath(EraGrantFolderQueueItem item)
        {
            if (string.IsNullOrWhiteSpace(item.FileName))
            {
                return string.Empty;
            }

            var localPath = Path.Combine(@"C:\PdfFileOutput", item.FileName);
            if (File.Exists(localPath))
            {
                return localPath;
            }

            var webGrantUrl = _configuration["AppSettings:webGrantUrl"];
            if (!string.IsNullOrWhiteSpace(webGrantUrl))
            {
                var uncPath = Path.Combine($@"\\{webGrantUrl}\egrants\funded2\nci\main", item.FileName);
                if (File.Exists(uncPath))
                {
                    return uncPath;
                }

                return uncPath;
            }

            return localPath;
        }

        private static string GetContentType(string filePath)
        {
            return Path.GetExtension(filePath).ToLowerInvariant() switch
            {
                ".pdf" => "application/pdf",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12",
                ".txt" => "text/plain",
                ".msg" => "application/vnd.ms-outlook",
                ".wmv" => "video/x-ms-wmv",
                ".avi" => "video/x-msvideo",
                ".mov" => "video/quicktime",
                ".mp4" => "video/mp4",
                _ => "application/octet-stream"
            };
        }

        private static bool IsSupportedFileForDocType(string docType, string filePath, out string message)
        {
            var extension = Path.GetExtension(filePath).ToLowerInvariant();

            if (string.Equals(docType, "RAA", StringComparison.OrdinalIgnoreCase))
            {
                if (extension != ".docx")
                {
                    message = "RAA documents must be uploaded as .docx files.";
                    return false;
                }

                message = string.Empty;
                return true;
            }

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".txt", ".msg", ".wmv", ".avi", ".mov", ".mp4"
            };

            if (!allowed.Contains(extension))
            {
                message = $"Unsupported file extension '{extension}' for doc type {docType}.";
                return false;
            }

            message = string.Empty;
            return true;
        }

        private async Task WriteAuditAsync(
            SqlConnection conn,
            long queueId,
            string endpoint,
            string requestSummary,
            string responseSummary,
            int? responseStatusCode,
            CancellationToken cancellationToken)
        {
            var cmd = new SqlCommand(@"
INSERT INTO dbo.egrants_era_push_audit
(
    queue_id,
    push_endpoint_url,
    request_summary,
    response_summary,
    response_status_code,
    created_on_utc
)
VALUES
(
    @queue_id,
    @push_endpoint_url,
    @request_summary,
    @response_summary,
    @response_status_code,
    SYSUTCDATETIME()
)", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@queue_id", queueId);
            cmd.Parameters.AddWithValue("@push_endpoint_url", (object?)Truncate(endpoint, 1000) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@request_summary", (object?)Truncate(requestSummary, 2000) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@response_summary", (object?)Truncate(responseSummary, 2000) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@response_status_code", (object?)responseStatusCode ?? DBNull.Value);

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        private async Task UpdateResultAsync(
            SqlConnection conn,
            EraGrantFolderQueueItem item,
            bool success,
            string errorMessage,
            string endpoint,
            CancellationToken cancellationToken)
        {
            if (success)
            {
                var sentCmd = new SqlCommand(@"
UPDATE dbo.egrants_era_push_queue
SET status = 'Sent',
    sent_on_utc = SYSUTCDATETIME(),
    push_endpoint_url = @push_endpoint_url,
    last_error = NULL,
    modified_on_utc = SYSUTCDATETIME()
WHERE queue_id = @queue_id", conn)
                {
                    CommandType = CommandType.Text
                };

                sentCmd.Parameters.AddWithValue("@queue_id", item.QueueId);
                sentCmd.Parameters.AddWithValue("@push_endpoint_url", (object?)Truncate(endpoint, 1000) ?? DBNull.Value);
                await sentCmd.ExecuteNonQueryAsync(cancellationToken);
                return;
            }

            var nextRetryCount = item.RetryCount + 1;
            var maxRetries = Math.Max(1, _options.MaxRetries);
            var finalStatus = nextRetryCount >= maxRetries ? "Failed" : "Retry";
            var nextAttemptMinutes = Math.Min(60, Math.Max(1, nextRetryCount * 5));

            var failCmd = new SqlCommand(@"
UPDATE dbo.egrants_era_push_queue
SET status = @status,
    retry_count = @retry_count,
    push_endpoint_url = @push_endpoint_url,
    last_error = @last_error,
    next_attempt_on_utc = CASE WHEN @status = 'Retry' THEN DATEADD(MINUTE, @next_attempt_minutes, SYSUTCDATETIME()) ELSE NULL END,
    modified_on_utc = SYSUTCDATETIME()
WHERE queue_id = @queue_id", conn)
            {
                CommandType = CommandType.Text
            };

            failCmd.Parameters.AddWithValue("@status", finalStatus);
            failCmd.Parameters.AddWithValue("@retry_count", nextRetryCount);
            failCmd.Parameters.AddWithValue("@push_endpoint_url", (object?)Truncate(endpoint, 1000) ?? DBNull.Value);
            failCmd.Parameters.AddWithValue("@last_error", (object?)Truncate(errorMessage, 2000) ?? DBNull.Value);
            failCmd.Parameters.AddWithValue("@next_attempt_minutes", nextAttemptMinutes);
            failCmd.Parameters.AddWithValue("@queue_id", item.QueueId);

            await failCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        private async Task<MappingResult?> ResolveMappingAsync(
            SqlConnection conn,
            int categoryId,
            string subCategory,
            CancellationToken cancellationToken)
        {
            var cmd = new SqlCommand(@"
SELECT TOP 1
    era_doctype_code,
    is_research_pending,
    is_excluded
FROM dbo.egrants_era_doctype_mapping
WHERE category_id = @category_id
  AND is_active = 1
  AND (sub_category IS NULL OR sub_category = '' OR sub_category = @sub_category)
ORDER BY CASE WHEN sub_category = @sub_category THEN 0 ELSE 1 END,
         mapping_id", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@category_id", categoryId);
            cmd.Parameters.AddWithValue("@sub_category", (object?)subCategory ?? DBNull.Value);

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            return new MappingResult
            {
                EraDoctypeCode = reader.IsDBNull(0) ? null : reader.GetString(0),
                IsResearchPending = !reader.IsDBNull(1) && reader.GetBoolean(1),
                IsExcluded = !reader.IsDBNull(2) && reader.GetBoolean(2)
            };
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            {
                return value;
            }

            return value.Substring(0, maxLength);
        }

        private sealed class DocumentEligibility
        {
            public DateTime FileChangedOnUtc { get; set; }

            public DateTime MetadataChangedOnUtc { get; set; }

            public bool IsLocallyStored { get; set; }

            public string DocLabel { get; set; } = string.Empty;

            public string Comments { get; set; } = string.Empty;
        }

        private sealed class MappingResult
        {
            public string? EraDoctypeCode { get; set; }

            public bool IsResearchPending { get; set; }

            public bool IsExcluded { get; set; }
        }
    }
}

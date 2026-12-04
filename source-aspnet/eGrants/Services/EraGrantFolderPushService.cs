using System.Data;
using System.Net.Http.Json;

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
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly EraGrantFolderPushOptions _options;

        public EraGrantFolderPushService(
            AppDbContext context,
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            IOptions<EraGrantFolderPushOptions> options)
        {
            _context = context;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _options = options?.Value ?? new EraGrantFolderPushOptions();
        }

        public async Task QueueDocumentAsync(EraGrantFolderQueueRequest request, CancellationToken cancellationToken = default)
        {
            if (!_options.EnableQueue)
            {
                return;
            }

            if (request == null || request.DocumentId <= 0 || request.CategoryId <= 0)
            {
                return;
            }

            if (request.UploadedOnUtc < _options.MinUploadDateUtc)
            {
                Log.Information(
                    "Skipping queue for doc {DocumentId}; UploadedOnUtc {UploadedOnUtc} is before cutoff {CutoffUtc}",
                    request.DocumentId,
                    request.UploadedOnUtc,
                    _options.MinUploadDateUtc);
                return;
            }

            using var conn = new SqlConnection(_context.Database.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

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

            var cmd = new SqlCommand(@"
IF NOT EXISTS
(
    SELECT 1
    FROM dbo.egrants_era_push_queue
    WHERE document_id = @document_id
      AND era_doctype_code = @era_doctype_code
      AND status IN ('Pending', 'Processing', 'Retry', 'Sent')
)
BEGIN
    INSERT INTO dbo.egrants_era_push_queue
    (
        document_id,
        appl_id,
        category_id,
        sub_category,
        era_doctype_code,
        file_name,
        source_action,
        status,
        retry_count,
        queued_on_utc,
        next_attempt_on_utc,
        uploaded_on_utc,
        uploaded_by_userid,
        ic,
        created_on_utc,
        modified_on_utc
    )
    VALUES
    (
        @document_id,
        @appl_id,
        @category_id,
        @sub_category,
        @era_doctype_code,
        @file_name,
        @source_action,
        'Pending',
        0,
        SYSUTCDATETIME(),
        SYSUTCDATETIME(),
        @uploaded_on_utc,
        @uploaded_by_userid,
        @ic,
        SYSUTCDATETIME(),
        SYSUTCDATETIME()
    )
END", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@document_id", request.DocumentId);
            cmd.Parameters.AddWithValue("@appl_id", request.ApplId);
            cmd.Parameters.AddWithValue("@category_id", request.CategoryId);
            cmd.Parameters.AddWithValue("@sub_category", (object?)request.SubCategory ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@era_doctype_code", mapping.EraDoctypeCode!);
            cmd.Parameters.AddWithValue("@file_name", (object?)request.FileName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@source_action", (object?)request.SourceAction ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@uploaded_on_utc", request.UploadedOnUtc);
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

            var items = await LoadPendingItemsAsync(conn, cancellationToken);
            var processedCount = 0;

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!await MarkProcessingAsync(conn, item.QueueId, cancellationToken))
                {
                    continue;
                }

                var pushResult = await TryPushAsync(item, cancellationToken);
                await UpdateResultAsync(conn, item, pushResult.Success, pushResult.ErrorMessage, cancellationToken);
                processedCount++;
            }

            return processedCount;
        }

        private async Task<List<EraGrantFolderQueueItem>> LoadPendingItemsAsync(SqlConnection conn, CancellationToken cancellationToken)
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
ORDER BY queued_on_utc, queue_id", conn)
            {
                CommandType = CommandType.Text
            };

            cmd.Parameters.AddWithValue("@batch_size", Math.Max(1, _options.BatchSize));

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                list.Add(new EraGrantFolderQueueItem
                {
                    QueueId = reader.GetInt32(0),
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

        private async Task<bool> MarkProcessingAsync(SqlConnection conn, int queueId, CancellationToken cancellationToken)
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

        private async Task<(bool Success, string ErrorMessage)> TryPushAsync(EraGrantFolderQueueItem item, CancellationToken cancellationToken)
        {
            var endpoint = ResolveEndpoint();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return (false, "EraGrantFolderPush endpoint is not configured. Set Endpoint or EraUrlBase/EndpointPath.");
            }

            try
            {
                var client = _httpClientFactory.CreateClient("EraGrantFolderPush");
                var payload = new
                {
                    documentId = item.DocumentId,
                    applId = item.ApplId,
                    categoryId = item.CategoryId,
                    subCategory = item.SubCategory,
                    eraDoctypeCode = item.EraDoctypeCode,
                    fileName = item.FileName,
                    uploadedByUserId = item.UploadedByUserId,
                    ic = item.Ic
                };

                using var response = await client.PostAsJsonAsync(endpoint, payload, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    return (true, string.Empty);
                }

                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                return (false, $"HTTP {(int)response.StatusCode}: {Truncate(responseBody, 1000)}");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "eRA grant-folder push failed for queue item {QueueId}", item.QueueId);
                return (false, ex.Message);
            }
        }

        private string ResolveEndpoint()
        {
            if (Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out Uri? absoluteEndpoint))
            {
                return absoluteEndpoint.ToString();
            }

            var eraBaseUrl = ResolveEraBaseUrl();

            if (Uri.TryCreate(eraBaseUrl, UriKind.Absolute, out Uri? baseUri))
            {
                if (!string.IsNullOrWhiteSpace(_options.Endpoint))
                {
                    return new Uri(baseUri, _options.Endpoint.TrimStart('/')).AbsoluteUri;
                }

                if (!string.IsNullOrWhiteSpace(_options.EndpointPath))
                {
                    return new Uri(baseUri, _options.EndpointPath.TrimStart('/')).AbsoluteUri;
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

            return _configuration["EraGrantFolderPush:EraUrlBase"]
                ?? _configuration["AppSettings:eraUrlBase"]
                ?? string.Empty;
        }

        private async Task UpdateResultAsync(
            SqlConnection conn,
            EraGrantFolderQueueItem item,
            bool success,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            if (success)
            {
                var sentCmd = new SqlCommand(@"
UPDATE dbo.egrants_era_push_queue
SET status = 'Sent',
    sent_on_utc = SYSUTCDATETIME(),
    last_error = NULL,
    modified_on_utc = SYSUTCDATETIME()
WHERE queue_id = @queue_id", conn)
                {
                    CommandType = CommandType.Text
                };

                sentCmd.Parameters.AddWithValue("@queue_id", item.QueueId);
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
    last_error = @last_error,
    next_attempt_on_utc = CASE WHEN @status = 'Retry' THEN DATEADD(MINUTE, @next_attempt_minutes, SYSUTCDATETIME()) ELSE NULL END,
    modified_on_utc = SYSUTCDATETIME()
WHERE queue_id = @queue_id", conn)
            {
                CommandType = CommandType.Text
            };

            failCmd.Parameters.AddWithValue("@status", finalStatus);
            failCmd.Parameters.AddWithValue("@retry_count", nextRetryCount);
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

        private sealed class MappingResult
        {
            public string? EraDoctypeCode { get; set; }

            public bool IsResearchPending { get; set; }

            public bool IsExcluded { get; set; }
        }
    }
}

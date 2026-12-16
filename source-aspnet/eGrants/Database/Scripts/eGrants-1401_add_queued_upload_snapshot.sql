/*
	eGrants-1401: upgrade existing queue/audit tables for deferred uploads.
	Run before deploying the queue-only application. Existing rows cannot be
	backfilled safely without verifying their actual saved file and metadata.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.egrants_era_push_queue', 'U') IS NULL
	THROW 50000, 'Create the eRA push backend tables before applying this upgrade.', 1;
IF OBJECT_ID('dbo.egrants_era_push_audit', 'U') IS NULL
	THROW 50000, 'Create the eRA push backend audit table before applying this upgrade.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.egrants_era_push_queue', 'file_path') IS NULL
	ALTER TABLE dbo.egrants_era_push_queue ADD file_path NVARCHAR(2048) NULL;
IF COL_LENGTH('dbo.egrants_era_push_queue', 'doc_label') IS NULL
	ALTER TABLE dbo.egrants_era_push_queue ADD doc_label NVARCHAR(200) NULL;
IF COL_LENGTH('dbo.egrants_era_push_queue', 'upload_comments') IS NULL
	ALTER TABLE dbo.egrants_era_push_queue ADD upload_comments NVARCHAR(2000) NULL;
IF COL_LENGTH('dbo.egrants_era_push_queue', 'service_userid') IS NULL
	ALTER TABLE dbo.egrants_era_push_queue ADD service_userid NVARCHAR(100) NULL;
IF COL_LENGTH('dbo.egrants_era_push_queue', 'push_endpoint_url') IS NULL
	ALTER TABLE dbo.egrants_era_push_queue ADD push_endpoint_url NVARCHAR(1000) NULL;

IF COL_LENGTH('dbo.egrants_era_push_audit', 'event_type') IS NULL
	ALTER TABLE dbo.egrants_era_push_audit ADD event_type VARCHAR(30) NULL;
IF COL_LENGTH('dbo.egrants_era_push_audit', 'queue_snapshot') IS NULL
	ALTER TABLE dbo.egrants_era_push_audit ADD queue_snapshot NVARCHAR(MAX) NULL;
IF COL_LENGTH('dbo.egrants_era_push_audit', 'push_endpoint_url') IS NULL
	ALTER TABLE dbo.egrants_era_push_audit ADD push_endpoint_url NVARCHAR(1000) NULL;

IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.egrants_era_push_queue')
		   AND name = 'UX_egrants_era_push_queue_document_doctype')
	DROP INDEX UX_egrants_era_push_queue_document_doctype ON dbo.egrants_era_push_queue;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.egrants_era_push_queue')
			   AND name = 'IX_egrants_era_push_queue_document_doctype')
	CREATE INDEX IX_egrants_era_push_queue_document_doctype
		ON dbo.egrants_era_push_queue(document_id, era_doctype_code, status);

COMMIT TRANSACTION;

-- Review and repair legacy backlog rows before a scheduled job is enabled.
EXEC sys.sp_executesql N'
SELECT queue_id, document_id, source_action, file_name, status, file_path, doc_label, service_userid
FROM dbo.egrants_era_push_queue
WHERE status IN (''Pending'', ''Retry'', ''Processing'')
  AND (file_path IS NULL OR (file_path NOT LIKE ''http://%'' AND file_path NOT LIKE ''https://%'')
       OR doc_label IS NULL OR service_userid IS NULL)
ORDER BY queue_id;';

-- Multiple active rows need operator review before new uploads can be queued.
SELECT document_id, era_doctype_code, COUNT(*) AS active_count
FROM dbo.egrants_era_push_queue
WHERE status IN ('Pending', 'Retry', 'Processing')
GROUP BY document_id, era_doctype_code
HAVING COUNT(*) > 1;

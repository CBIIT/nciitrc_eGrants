/*
    eGrants-1401
    Replace the original queue unique index with an index supporting serialized
    enqueue operations and re-uploads after prior sends/failures.

    This is needed for existing databases that already executed
    eGrants-1401_create_era_grant_folder_push_backend.sql with the original
    non-filtered unique index. Stop old sender instances before applying it.
*/

SET NOCOUNT ON;

IF EXISTS
(
    SELECT 1
    FROM sys.indexes
    WHERE name = 'UX_egrants_era_push_queue_document_doctype'
      AND object_id = OBJECT_ID('dbo.egrants_era_push_queue')
)
BEGIN
    DROP INDEX UX_egrants_era_push_queue_document_doctype
    ON dbo.egrants_era_push_queue;
END;

IF NOT EXISTS
(
    SELECT 1
    FROM sys.indexes
    WHERE name = 'IX_egrants_era_push_queue_document_doctype'
      AND object_id = OBJECT_ID('dbo.egrants_era_push_queue')
)
BEGIN
    CREATE INDEX IX_egrants_era_push_queue_document_doctype
        ON dbo.egrants_era_push_queue(document_id, era_doctype_code, status);
END;

PRINT 'eGrants-1401 queue index adjustment completed.';

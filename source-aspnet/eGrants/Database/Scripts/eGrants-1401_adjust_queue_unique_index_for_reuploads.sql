/*
    eGrants-1401
    Adjust queue uniqueness to allow re-uploads after prior sends/failures.

    This is needed for existing databases that already executed
    eGrants-1401_create_era_grant_folder_push_backend.sql with the original
    non-filtered unique index.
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
    WHERE name = 'UX_egrants_era_push_queue_document_doctype_active'
      AND object_id = OBJECT_ID('dbo.egrants_era_push_queue')
)
BEGIN
    CREATE UNIQUE INDEX UX_egrants_era_push_queue_document_doctype_active
        ON dbo.egrants_era_push_queue(document_id, era_doctype_code)
        WHERE status IN ('Pending','Processing','Retry');
END;

PRINT 'eGrants-1401 queue unique index adjustment completed.';

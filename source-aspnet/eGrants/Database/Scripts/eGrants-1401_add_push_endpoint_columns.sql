/*
    eGrants-1401
    Add dedicated endpoint-tracking columns for queue and audit tables.

    Use on databases where eGrants-1401 base schema already exists.
*/

SET NOCOUNT ON;

IF COL_LENGTH('dbo.egrants_era_push_queue', 'push_endpoint_url') IS NULL
BEGIN
    ALTER TABLE dbo.egrants_era_push_queue
        ADD push_endpoint_url NVARCHAR(1000) NULL;
END;

IF COL_LENGTH('dbo.egrants_era_push_audit', 'push_endpoint_url') IS NULL
BEGIN
    ALTER TABLE dbo.egrants_era_push_audit
        ADD push_endpoint_url NVARCHAR(1000) NULL;
END;

PRINT 'eGrants-1401 endpoint column add script completed.';

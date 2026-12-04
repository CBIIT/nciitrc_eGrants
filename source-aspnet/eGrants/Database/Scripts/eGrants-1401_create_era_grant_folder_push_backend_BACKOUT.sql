/*
    eGrants-1401 BACKOUT
    Removes backend objects created for scheduled/offline eGrants -> eRA Grant Folder push.
*/

SET NOCOUNT ON;

IF OBJECT_ID('dbo.egrants_era_push_audit', 'U') IS NOT NULL
BEGIN
    DROP TABLE dbo.egrants_era_push_audit;
END;

IF OBJECT_ID('dbo.egrants_era_push_queue', 'U') IS NOT NULL
BEGIN
    DROP TABLE dbo.egrants_era_push_queue;
END;

IF OBJECT_ID('dbo.egrants_era_doctype_mapping', 'U') IS NOT NULL
BEGIN
    DROP TABLE dbo.egrants_era_doctype_mapping;
END;

PRINT 'eGrants-1401 backend schema backout completed.';

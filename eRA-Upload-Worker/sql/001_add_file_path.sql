USE [EIM];
GO

IF COL_LENGTH(N'dbo.egrants_era_push_queue', N'file_path') IS NULL
BEGIN
    ALTER TABLE dbo.egrants_era_push_queue ADD file_path nvarchar(2048) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.egrants_era_push_queue')
      AND name = N'file_path' AND system_type_id IN (TYPE_ID(N'varchar'), TYPE_ID(N'nvarchar'))
)
BEGIN
    THROW 50001, 'file_path must be a varchar or nvarchar column for this scheduler.', 1;
END;
GO
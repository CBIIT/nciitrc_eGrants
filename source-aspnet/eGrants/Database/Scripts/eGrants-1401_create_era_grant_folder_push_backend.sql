/*
    eGrants-1401
    Backend schema + seed data for scheduled/offline eGrants -> eRA Grant Folder push.

    This script is idempotent and safe to re-run.
*/

SET NOCOUNT ON;

/* =============================================================
   1) Mapping table: eGrants category/sub-category -> eRA doctype
   ============================================================= */
IF OBJECT_ID('dbo.egrants_era_doctype_mapping', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.egrants_era_doctype_mapping
    (
        mapping_id           INT IDENTITY(1,1) PRIMARY KEY,
        category_id          INT NOT NULL,
        category_name        NVARCHAR(200) NOT NULL,
        sub_category         NVARCHAR(200) NULL,
        era_doctype_code     VARCHAR(10) NULL,
        phase_group          VARCHAR(10) NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_phase_group DEFAULT('AD'),
        is_active            BIT NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_is_active DEFAULT(1),
        is_excluded          BIT NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_is_excluded DEFAULT(0),
        is_research_pending  BIT NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_is_research_pending DEFAULT(0),
        notes                NVARCHAR(1000) NULL,
        created_on_utc       DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_created_on DEFAULT SYSUTCDATETIME(),
        modified_on_utc      DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_modified_on DEFAULT SYSUTCDATETIME(),
        created_by           NVARCHAR(100) NOT NULL CONSTRAINT DF_egrants_era_doctype_mapping_created_by DEFAULT('eGrants-1401')
    );

    CREATE INDEX IX_egrants_era_doctype_mapping_category
        ON dbo.egrants_era_doctype_mapping(category_id, sub_category, is_active);
END;

/* =============================================================
   2) Queue table for scheduled/offline push processing
   ============================================================= */
IF OBJECT_ID('dbo.egrants_era_push_queue', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.egrants_era_push_queue
    (
        queue_id             BIGINT IDENTITY(1,1) PRIMARY KEY,
        document_id          INT NOT NULL,
        appl_id              INT NOT NULL,
        category_id          INT NOT NULL,
        sub_category         NVARCHAR(200) NULL,
        era_doctype_code     VARCHAR(10) NOT NULL,
        file_name            NVARCHAR(260) NULL,
        file_path            NVARCHAR(2048) NULL,
        doc_label            NVARCHAR(200) NULL,
        upload_comments      NVARCHAR(2000) NULL,
        service_userid       NVARCHAR(100) NULL,
        source_action        NVARCHAR(100) NULL,
        status               VARCHAR(20) NOT NULL,
        retry_count          INT NOT NULL CONSTRAINT DF_egrants_era_push_queue_retry_count DEFAULT(0),
        queued_on_utc        DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_push_queue_queued_on DEFAULT SYSUTCDATETIME(),
        last_attempt_on_utc  DATETIME2(0) NULL,
        next_attempt_on_utc  DATETIME2(0) NULL,
        sent_on_utc          DATETIME2(0) NULL,
        uploaded_on_utc      DATETIME2(0) NOT NULL,
        uploaded_by_userid   NVARCHAR(100) NOT NULL,
        ic                   NVARCHAR(20) NULL,
        push_endpoint_url    NVARCHAR(1000) NULL,
        last_error           NVARCHAR(2000) NULL,
        created_on_utc       DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_push_queue_created_on DEFAULT SYSUTCDATETIME(),
        modified_on_utc      DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_push_queue_modified_on DEFAULT SYSUTCDATETIME()
    );

    CREATE INDEX IX_egrants_era_push_queue_document_doctype
        ON dbo.egrants_era_push_queue(document_id, era_doctype_code, status);

    CREATE INDEX IX_egrants_era_push_queue_status_next
        ON dbo.egrants_era_push_queue(status, next_attempt_on_utc, queue_id);
END;

/* =============================================================
   3) Audit table for integration responses
   ============================================================= */
IF OBJECT_ID('dbo.egrants_era_push_audit', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.egrants_era_push_audit
    (
        audit_id              BIGINT IDENTITY(1,1) PRIMARY KEY,
        queue_id              BIGINT NOT NULL,
        event_type            VARCHAR(30) NULL,
        queue_snapshot        NVARCHAR(MAX) NULL,
        push_endpoint_url     NVARCHAR(1000) NULL,
        request_summary       NVARCHAR(2000) NULL,
        response_summary      NVARCHAR(2000) NULL,
        response_status_code  INT NULL,
        created_on_utc        DATETIME2(0) NOT NULL CONSTRAINT DF_egrants_era_push_audit_created_on DEFAULT SYSUTCDATETIME()
    );

    CREATE INDEX IX_egrants_era_push_audit_queue_id
        ON dbo.egrants_era_push_audit(queue_id);
END;

/* =============================================================
   4) Seed mapping rows from business worksheet snapshots
      - joins to dbo.categories by category_name
      - does not duplicate existing rows
   ============================================================= */
;WITH MappingSeed AS
(
    SELECT *
    FROM (VALUES
        ('Agency Priorities',               NULL, 'INT', 'INT', 1, 0, 0, 'Phase 2 mapping from worksheet'),
        ('Application File',                NULL, 'AD',  'AD',  1, 0, 0, 'Type-4 note in worksheet'),
        ('Application Update',              NULL, 'AD',  'AD',  1, 0, 0, NULL),
        ('Carryover',                       NULL, 'AD',  'AD',  1, 0, 0, NULL),
        ('Closeout',                        NULL, 'CLD', 'AD',  1, 0, 0, NULL),
        ('CO6 Monitoring',                  NULL, 'AD',  'AD',  1, 0, 0, NULL),
        ('Compliance',                      NULL, 'INT', 'INT', 1, 0, 0, NULL),
        ('Concurrence/Deviation',           NULL, 'INT', 'INT', 1, 0, 0, NULL),
        ('Correspondence',                  NULL, 'AD',  'AD',  1, 0, 0, 'Worksheet shows AD; validate with business against EXT/INT model'),
        ('Funding',                         NULL, 'FPM', 'AD',  1, 0, 0, 'PFR/payplan note in worksheet'),
        ('Inventions',                      NULL, 'INT', 'INT', 1, 0, 0, NULL),
        ('Memo to File',                    NULL, 'INT', 'INT', 1, 0, 0, NULL),
        ('PFR',                             NULL, 'FPM', 'AD',  1, 0, 0, 'In progress note from worksheet'),
        ('PMS Report',                      NULL, 'INT', 'INT', 1, 0, 0, NULL),
        ('Progress Report',                 NULL, 'EXT', 'EXT', 1, 0, 0, NULL),
        ('Provisional Response',            NULL, 'EXT', 'EXT', 1, 0, 0, NULL),
        ('SBIR/STTR Funding Agreement',     NULL, 'AD',  'AD',  1, 0, 0, NULL),
        ('Spread Sheet',                    NULL, 'AD',  'AD',  1, 0, 0, 'Confirm whether GSH should be used'),
        ('Supplement',                      NULL, 'AD',  'AD',  1, 0, 0, NULL),
        ('Transfer Documents',              NULL, 'TRA', 'AD',  1, 0, 0, NULL),
        ('Unobligated Balance Analysis',    NULL, 'INT', 'INT', 1, 0, 0, NULL),

        -- Explicit exclusions/no-upload based on worksheet notes
        ('eRA Notification',                NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('Indirect Costs',                  NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('JIT Info',                        NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('No Cost Extension',               NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('Revised Abstract',                NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('Revised Specific Aims',           NULL, NULL,  'EXCL', 0, 1, 0, 'No upload needed per worksheet'),
        ('Post-Award Charge',               NULL, NULL,  'EXCL', 0, 1, 0, 'Marked remove category in worksheet'),
        ('RPPR',                            NULL, NULL,  'EXCL', 0, 1, 0, 'Marked remove category in worksheet'),

        -- Pending research/clarification
        ('Activation Notice',               NULL, NULL,  'PEND', 0, 0, 1, 'Research needed per worksheet'),
        ('Termination Notice',              NULL, NULL,  'PEND', 0, 0, 1, 'Research needed per worksheet')
    ) AS X(category_name, sub_category, era_doctype_code, phase_group, is_active, is_excluded, is_research_pending, notes)
)
INSERT INTO dbo.egrants_era_doctype_mapping
(
    category_id,
    category_name,
    sub_category,
    era_doctype_code,
    phase_group,
    is_active,
    is_excluded,
    is_research_pending,
    notes,
    created_on_utc,
    modified_on_utc,
    created_by
)
SELECT
    c.category_id,
    c.category_name,
    s.sub_category,
    s.era_doctype_code,
    s.phase_group,
    s.is_active,
    s.is_excluded,
    s.is_research_pending,
    s.notes,
    SYSUTCDATETIME(),
    SYSUTCDATETIME(),
    'eGrants-1401'
FROM MappingSeed s
JOIN dbo.categories c
    ON c.category_name = s.category_name
WHERE NOT EXISTS
(
    SELECT 1
    FROM dbo.egrants_era_doctype_mapping m
    WHERE m.category_id = c.category_id
      AND ISNULL(m.sub_category, '') = ISNULL(s.sub_category, '')
      AND ISNULL(m.era_doctype_code, '') = ISNULL(s.era_doctype_code, '')
);

PRINT 'eGrants-1401 backend schema/mapping script completed.';

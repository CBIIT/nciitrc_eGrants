/*
    eGrants-1401
    Operational queries for eRA Grant Folder push queue.

    Use these to monitor backlog/health, inspect failures, and safely requeue work.
*/

SET NOCOUNT ON;

/* =============================================================
   1) High-level status counts
   ============================================================= */
SELECT
    q.status,
    COUNT(*) AS item_count
FROM dbo.egrants_era_push_queue q
GROUP BY q.status
ORDER BY q.status;

/* =============================================================
   2) Queue throughput by day
   ============================================================= */
SELECT
    CAST(q.queued_on_utc AS date) AS queued_date,
    COUNT(*) AS queued_count,
    SUM(CASE WHEN q.status = 'Sent' THEN 1 ELSE 0 END) AS sent_count,
    SUM(CASE WHEN q.status = 'Failed' THEN 1 ELSE 0 END) AS failed_count
FROM dbo.egrants_era_push_queue q
GROUP BY CAST(q.queued_on_utc AS date)
ORDER BY queued_date DESC;

/* =============================================================
   3) Backlog candidates (pending/retry waiting to be processed)
   ============================================================= */
SELECT TOP (200)
    q.queue_id,
    q.document_id,
    q.appl_id,
    q.category_id,
    q.sub_category,
    q.era_doctype_code,
    q.file_name,
    q.file_path,
    q.doc_label,
    q.upload_comments,
    q.service_userid,
    q.push_endpoint_url,
    q.status,
    q.retry_count,
    q.next_attempt_on_utc,
    q.queued_on_utc,
    q.uploaded_by_userid,
    q.ic
FROM dbo.egrants_era_push_queue q
WHERE q.status IN ('Pending', 'Retry')
ORDER BY q.next_attempt_on_utc, q.queued_on_utc, q.queue_id;

/* =============================================================
   4) Failure details for troubleshooting
   ============================================================= */
SELECT TOP (200)
    q.queue_id,
    q.document_id,
    q.appl_id,
    q.category_id,
    q.sub_category,
    q.era_doctype_code,
    q.push_endpoint_url,
    q.status,
    q.retry_count,
    q.last_error,
    q.last_attempt_on_utc,
    q.modified_on_utc,
    q.uploaded_by_userid,
    q.ic
FROM dbo.egrants_era_push_queue q
WHERE q.status = 'Failed'
ORDER BY q.modified_on_utc DESC, q.queue_id DESC;

/* =============================================================
   5) Audit details with endpoint + response traces
   ============================================================= */
SELECT TOP (200)
    a.audit_id,
    a.queue_id,
    a.event_type,
    a.queue_snapshot,
    a.push_endpoint_url,
    a.response_status_code,
    a.request_summary,
    a.response_summary,
    a.created_on_utc
FROM dbo.egrants_era_push_audit a
ORDER BY a.audit_id DESC;

/* =============================================================
   6) Mapping coverage report (active uploadable categories with/without mapping)
   ============================================================= */
SELECT
    c.category_id,
    c.category_name,
    CASE WHEN m.mapping_id IS NULL THEN 0 ELSE 1 END AS has_mapping,
    m.era_doctype_code,
    m.phase_group,
    m.is_active,
    m.is_excluded,
    m.is_research_pending,
    m.notes
FROM dbo.categories c
LEFT JOIN dbo.egrants_era_doctype_mapping m
    ON m.category_id = c.category_id
   AND m.is_active = 1
WHERE ISNULL(c.can_upload, 'N') = 'Y'
ORDER BY c.category_name, m.sub_category;

/* =============================================================
   7) Requeue ALL failed items (safe reset)
      - Use for controlled replay after an outage/config fix.
   ============================================================= */
-- BEGIN TRAN;

-- UPDATE dbo.egrants_era_push_queue
-- SET status = 'Retry',
--     next_attempt_on_utc = SYSUTCDATETIME(),
--     modified_on_utc = SYSUTCDATETIME(),
--     last_error = CONCAT('Requeued manually at ', CONVERT(varchar(30), SYSUTCDATETIME(), 126), '. Prior error: ', ISNULL(last_error, ''))
-- WHERE status = 'Failed';

-- SELECT @@ROWCOUNT AS requeued_rows;

-- COMMIT TRAN;
-- ROLLBACK TRAN;

/* =============================================================
   8) Requeue a SINGLE item by queue_id
   ============================================================= */
-- DECLARE @queue_id BIGINT = 0;
-- BEGIN TRAN;

-- UPDATE dbo.egrants_era_push_queue
-- SET status = 'Retry',
--     retry_count = 0,
--     next_attempt_on_utc = SYSUTCDATETIME(),
--     modified_on_utc = SYSUTCDATETIME(),
--     last_error = CONCAT('Requeued manually at ', CONVERT(varchar(30), SYSUTCDATETIME(), 126), '. Prior error: ', ISNULL(last_error, ''))
-- WHERE queue_id = @queue_id;

-- SELECT @@ROWCOUNT AS requeued_rows;

-- COMMIT TRAN;
-- ROLLBACK TRAN;

/* =============================================================
   9) Hard mark item as Failed (manual stop)
   ============================================================= */
-- DECLARE @queue_id BIGINT = 0;
-- UPDATE dbo.egrants_era_push_queue
-- SET status = 'Failed',
--     modified_on_utc = SYSUTCDATETIME(),
--     last_error = CONCAT('Manually failed at ', CONVERT(varchar(30), SYSUTCDATETIME(), 126), '. Note: ', ISNULL(last_error, ''))
-- WHERE queue_id = @queue_id;

/* =============================================================
   10) Purge old sent records (optional retention housekeeping)
      Keep sent history for N days; adjust as needed.
   ============================================================= */
-- DECLARE @retention_days INT = 180;
-- DELETE FROM dbo.egrants_era_push_queue
-- WHERE status = 'Sent'
--   AND sent_on_utc < DATEADD(DAY, -@retention_days, SYSUTCDATETIME());

-- SELECT @@ROWCOUNT AS purged_sent_rows;

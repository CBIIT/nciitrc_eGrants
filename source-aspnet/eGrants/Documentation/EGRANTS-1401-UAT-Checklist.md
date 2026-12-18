# UAT – eGrants to eRA Grant Folder Auto Push (EGRANTS-1401)

## Environment
- Env: `Local` / `Test` / `Stage`
- Build/branch:
- Tester:
- Date:

## Preconditions
- `EnableQueue=true`; the in-process worker and immediate upload are disabled.
- Stop old web-app sender instances before upgrading; apply the base schema for a new database, or `eGrants-1401_add_queued_upload_snapshot.sql` for an existing database, then deploy queue-only code.
- Verify the mappings and review any legacy queue rows and duplicate active items identified by the upgrade.
- Confirm the configured endpoint and the temporary stage service-user override before a future job uses them.

---

## Case 1: New eligible document upload
**Steps**
1. Upload new file under mapped eligible category (e.g., `Application Update`)
2. Capture `document_id`

**Expected**
- Queue row created with status `Pending` and the configured HTTP(S) document URL, label, comments, uploader, service user and endpoint.
- A `Queued` audit row contains the queue snapshot.
- No request is sent to eRA. For locally saved debug uploads, the configured URL may not serve the local file.

**Evidence**
- Queue row ID:
- Audit row ID:
- Saved path verified:

---

## Case 2: Reupload before processing (latest wins)

**Steps**
1. Upload an eligible document.
2. Reupload/replace it before a scheduled job runs.

**Expected**
- A single pending queue row for the same `document_id + doctype` contains the latest document URL and metadata.
- Both queue operations have separate audit snapshots.
- No request is sent to eRA.

**Evidence**
- Queue row:
- Audit rows:
- Latest saved path:

---

## Case 3: Converted PDF uploads
**Steps**
1. Create a document by converting to PDF, using file selection and drag-and-drop.
2. Replace an existing document using each PDF conversion flow.

**Expected**
- Each eligible save is queued with its configured PDF URL and has a `Queued` audit snapshot.
- No request is sent to eRA.

**Evidence**
- Queue and audit IDs:
- Saved paths:

---

## Case 4: Excluded/unmapped category should not queue
**Steps**
1. Upload doc in excluded or unmapped category

**Expected**
- No new queue row created

**Evidence**
- Query snapshot:
- Log entry:

---

## Case 5: Date cutoff eligibility
**Steps**
1. Use document scenario where file or metadata modified date is before cutoff
2. Upload/update

**Expected**
- Skipped due to cutoff rule
- No queue insert

**Evidence**
- Metadata timestamps:
- Queue check result:
- Log entry:

---

## Case 6: Link-only/local-storage rule
**Steps**
1. Use a doc record with external URL artifact

**Expected**
- Skipped (not locally stored)

**Evidence**
- URL value:
- Queue check result:

---

## Case 7: Payload metadata snapshot
**Steps**
1. Upload an eligible document with known category and subcategory.
2. Inspect the queue row and audit snapshot.

**Expected**
- `doc_label` is the eGrants category and `upload_comments` is the subcategory (at most 2000 characters).
- `uploaded_by_userid` records the uploader; `service_userid` and `push_endpoint_url` reflect the current temporary stage-testing override and endpoint configuration.

**Evidence**
- Queue and audit IDs:
- Snapshot values:

---

## Case 8: Queue-only behavior with processor settings enabled
**Steps**
1. Set `EnableProcessor` and `ProcessImmediatelyOnQueue` to true.
2. Upload an eligible document and wait longer than the old polling interval.

**Expected**
- The item remains `Pending` and has a `Queued` audit snapshot.
- No eRA request or send-attempt audit row is created.

**Evidence**
- Queue row timeline:
- Audit rows:

---

## Standard SQL snippets

```sql
-- queue
SELECT TOP 100 queue_id, document_id, appl_id, category_id, sub_category, era_doctype_code,
       status, uploaded_by_userid, file_name, file_path, doc_label, upload_comments,
       service_userid, push_endpoint_url, queued_on_utc, modified_on_utc
FROM dbo.egrants_era_push_queue
ORDER BY queue_id DESC;

-- audit
SELECT TOP 100 audit_id, queue_id, event_type, queue_snapshot, response_status_code, created_on_utc
FROM dbo.egrants_era_push_audit
ORDER BY audit_id DESC;
```

---

## Exit criteria
- All mandatory queue-only cases pass: 1, 2, 3, 4, 7, 8.
- No blocker defects open and evidence is attached.
- A scheduled job and eRA folder placement must be validated separately before sending.

# UAT – eGrants to eRA Grant Folder Auto Push (EGRANTS-1401)

## Environment
- Env: `Local` / `Test` / `Stage`
- Build/branch:
- Tester:
- Date:

## Preconditions
- `EnableQueue=true`
- `EnableProcessor=true`
- `ProcessImmediatelyOnQueue=true` (for rapid testing)
- Correct `eraUrlBase` and endpoint path
- Valid cert path/password
- Mapping script applied
- Queue index adjustment script applied (if needed)

---

## Case 1: New eligible document upload
**Steps**
1. Upload new file under mapped eligible category (e.g., `Application Update`)
2. Capture `document_id`

**Expected**
- Queue row created
- Status transitions to `Sent`
- Audit row created with success HTTP code

**Evidence**
- Queue row ID:
- Audit row ID:
- eRA screen/screenshot:

---

## Case 2: Reupload before processing (latest wins)
(temporarily set `ProcessImmediatelyOnQueue=false`)

**Steps**
1. Upload eligible doc
2. Reupload/replace same doc before worker processes
3. Re-enable processing

**Expected**
- Single active queue row for same `document_id + doctype`
- Row metadata/file reflects latest upload
- Sent result corresponds to latest version

**Evidence**
- Queue row(s):
- Final sent timestamp:
- eRA verification:

---

## Case 3: Reupload after already sent
**Steps**
1. Upload eligible doc and allow `Sent`
2. Reupload same document

**Expected**
- New queue row allowed
- Second send occurs
- eRA shows both versions (per assumption)

**Evidence**
- First queue ID:
- Second queue ID:
- eRA verification:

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

## Case 7: Payload metadata mapping
**Steps**
1. Upload eligible doc with known category/subcategory
2. Process send

**Expected**
- `docLabel = eGrants Category`
- `comments = eGrants Sub-Category` (<=2000 chars)
- `{user}` path token uses document modifier/uploader userid logic

**Evidence**
- Audit `request_summary`:
- eRA stored label/comments:

---

## Case 8: Retry behavior on failure
**Steps**
1. Force endpoint/cert failure
2. Upload eligible doc

**Expected**
- Status moves `Pending -> Retry` (or `Failed` after max)
- `retry_count` increments
- `last_error` populated
- Audit row has failure details

**Evidence**
- Queue row timeline:
- Audit failure row:

---

## Standard SQL snippets

```sql
-- queue
SELECT TOP 100 queue_id, document_id, appl_id, category_id, sub_category, era_doctype_code,
       status, retry_count, uploaded_by_userid, file_name, last_error, queued_on_utc, sent_on_utc, modified_on_utc
FROM dbo.egrants_era_push_queue
ORDER BY queue_id DESC;

-- audit
SELECT TOP 100 audit_id, queue_id, response_status_code, request_summary, response_summary, created_on_utc
FROM dbo.egrants_era_push_audit
ORDER BY audit_id DESC;
```

---

## Exit criteria
- All mandatory cases pass: 1, 3, 4, 7, 8
- No blocker defects open
- Evidence attached for each case
- Business confirms eRA folder placement and metadata correctness

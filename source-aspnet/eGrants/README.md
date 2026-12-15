# NCI ITRC eGrants

Source repository for eGrants application and supporting resources.

## Scheduled eRA Grant Folder Push (EGRANTS-1401)

eGrants supports scheduled/offline backend processing for sending eligible uploaded documents to eRA Grant Folder.

### How it operates

1. User uploads a document in eGrants using the existing upload flow.
2. After a successful save, eGrants queues a push item in `dbo.egrants_era_push_queue`.
3. Mapping is resolved from `dbo.egrants_era_doctype_mapping`.
4. A background worker processes `Pending`/`Retry` items and calls the configured endpoint.
5. Queue status transitions: `Pending` -> `Processing` -> `Sent` or `Retry` -> `Failed`.

### Database scripts

Run these scripts before enabling processor execution:

- `eGrants/Database/Scripts/eGrants-1401_create_era_grant_folder_push_backend.sql`
- `eGrants/Database/Scripts/eGrants-1401_create_era_grant_folder_push_backend_BACKOUT.sql`
- `eGrants/Database/Scripts/eGrants-1401_era_push_queue_operational_queries.sql`

### Configuration

Configure `EraGrantFolderPush` settings in app configuration:

- `EnableQueue`: enables queue insert after upload
- `EnableProcessor`: enables worker execution of queued items
- `EraUrlBase`: optional base eRA service URL override
- `Endpoint`: optional full URL override for outbound push
- `EndpointPath`: relative path appended to the resolved base URL when `Endpoint` is empty
  (default: `grantfolder/api/eadditions/upload/{docType}/{applId}/{user}`)
- If `EraUrlBase` is empty, the service falls back to `AppSettings:eraUrlBase`
  (environment-specific in `appsettings.{Environment}.json`)
- Upload calls use SSL client-certificate authentication via
  `AppSettings:certPath` + `AppSettings:certPass`.
- `PollingIntervalMinutes`, `BatchSize`, `MaxRetries`, `TimeoutSeconds`
- `MinUploadDateUtc`: cutoff date for eligibility

> If the exact eRA endpoint path is not finalized yet, leave `Endpoint` empty and
> set `EndpointPath` once the service team confirms the route.

### Rollout recommendation

1. Enable queueing first (`EnableQueue=true`, `EnableProcessor=false`).
2. Verify mappings and queue volume using the operational SQL queries.
3. Enable processor once endpoint and monitoring are validated.

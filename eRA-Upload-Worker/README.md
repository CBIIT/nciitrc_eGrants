# eGrants eRA Queue Scheduler

A one-shot Python job for `EIM.dbo.egrants_era_push_queue`. Each invocation processes
up to 100 due records and exits. Run it on demand or daily using Windows Task Scheduler.
It does not create a scheduled task or connect to a database during installation.

Database access uses SQLAlchemy 2.1 Core with the `mssql+mssqlpython` dialect and
the `mssql-python` driver. A separately installed Microsoft ODBC Driver 17 or 18
is not required. DB_SERVER, DB_DATABASE, DB_USER, DB_PASSWORD, and TLS settings
are unchanged; DB_DRIVER is no longer used. Install the updated requirements on
each deployment host before running this version.

## Before Deployment

- Install Python 3.11+ on a platform supported by `mssql-python`; check the
  driver's installation requirements for the deployment host.
- Have a DBA review and run [the migration](sql/001_add_file_path.sql) if `file_path`
  has not been added. It adds a nullable `nvarchar(2048)` path column and does not
  modify or remove any existing `uploaded_file` column. The job never runs migrations.
- Populate `file_path` with the HTTPS source folder URL ending in `/` and put the
  filename in `file_name`, as shown below. A complete HTTPS document URL is also
  accepted without appending the filename again. Absolute local/UNC paths remain
  supported; UNC access requires share and NTFS read permissions for the task account.
- Finish writing and closing the file before committing a `Pending` queue record.
  Retain the immutable source file until delivery is confirmed. This job does not
  delete, rename, or modify source files.
- Populate `push_endpoint_url` with the full upload URL, including the correct
  document type, application ID, and user ID for that record. `COFIECM` is not
  hardcoded; the job never builds or replaces user IDs in the URL.
- Confirm the service's response contract: currently HTTP **200, 201, or 204**
  means upload complete. The PowerShell example did not include a response body.
  If the service signals errors inside a successful HTTP response, or requires
  asynchronous polling, its documented response validator must be added before use.
- Rotate the PFX password previously shared in chat. It is not stored in this project.

## Configuration

Create an isolated environment and install dependencies on the deployment host:

```powershell
py -3 -m venv .venv
& .\.venv\Scripts\python.exe -m pip install -r requirements.txt
```

Supply `CERT_PASSWORD`, `DB_USER`, and `DB_PASSWORD` as environment variables
available to the account running the job. All settings are read from the process
environment; `.env` files are not loaded. `.env.example` is only a reference list
of supported settings, not a runtime configuration file. Never commit credentials.
Restrict PFX and log access to administrators and the task account. Prefer secrets
provisioned by your organization's approved secret-management process. Restart
the launching process after changing persistent Windows environment variables.

| Setting | Meaning |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | Selects the SQL Server, as in the eGrants app: `Development` (also used when unset or `Local`), `Test`, `Staging`, or `Production`. Any other value fails at startup unless `DB_SERVER` is set |
| `DB_SERVER`, `DB_DATABASE` | `DB_SERVER` optionally overrides the server chosen from `ASPNETCORE_ENVIRONMENT`; `DB_DATABASE` defaults to EIM |
| `DB_USER`, `DB_PASSWORD` | Required nonempty environment variables for the SQL login |
| `DB_TRUST_SERVER_CERTIFICATE` | Defaults to `no`; the supplied connection used `yes`. Use `yes` only with DBA approval, or install the trusted SQL Server CA |
| `ERA_CERT_PATH` | Defaults to `C:\utils\cert\2027\egrants-web-stage_nci_nih_gov.pfx` |
| `CERT_PASSWORD` | Required environment variable for the PFX password (empty only for an unencrypted PFX); replaces ERA_CERT_PASSWORD |
| `ERA_BASE_URL` | Trusted service URL used only to validate the host/port of each row's push_endpoint_url, never to build upload URLs |
| `ERA_DOC_LABEL`, `ERA_COMMENTS` | Fallback `docLabel`/`comments` multipart values, used only when the row's `doc_label`/`upload_comments` is null or blank; defaults `Application Update` and empty |
| `ERA_CONTENT_TYPE` | Defaults to `text/plain`, matching the working script; confirm the service's required MIME type before changing |
| `ERA_TIMEOUT_SECONDS` | Socket read timeout, default 120 seconds; connection timeout is 15 seconds, not a total run deadline |
| `ERA_CA_BUNDLE` | Optional trusted PEM CA bundle for internal HTTPS certificates; server verification is never disabled |
| `SOURCE_BASE_URL` | Trusted download host/port that each row's file_path must match. Defaults by `ASPNETCORE_ENVIRONMENT`: Development `https://egrants-web-dev.nci.nih.gov`, Test `https://egrants-web-test.nci.nih.gov`, Staging `https://egrants-web-stage.nci.nih.gov`, Production `https://egrants.nci.nih.gov`; setting this overrides it. Never used to build missing row URLs |
| `SOURCE_CA_BUNDLE` | Optional PEM CA bundle for source HTTPS downloads, separate from the eRA service CA |
| `QUEUE_PENDING_STATUS` | Only eligible status, default `Pending`; `Retry` rows are not selected |
| `QUEUE_BATCH_SIZE` | Maximum records per run, default 100 |
| `QUEUE_MAX_ATTEMPTS` | Maximum failed attempts before failure, default 5 |
| `QUEUE_RETRY_SECONDS` | Delay for retryable failures, default 300 seconds |
| `LOG_FILE` | Optional log path; defaults to `logs/scheduler.log` beside the script |

## Source Document

Save these values in the queue record:

```text
file_path: https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/
file_name: 43845133.pdf
```

The job appends the URL-encoded filename and downloads:
`https://egrants-web-dev.nci.nih.gov/data/funded2/nci/main/43845133.pdf`.
Alternatively, store that complete URL in `file_path`; it is used without appending
the filename again. Folder URLs must end with `/` and must not contain a query string.

Downloads use Windows integrated authentication (Negotiate/NTLM) with the Windows
identity running the process, using a separate HTTPS client without the eRA PFX.
Grant the scheduled task account access to the source site and test as that account;
a successful test using a different interactive account does not confirm its access.
Use a scheduled-task logon with network credentials. Redirects and HTML pages are
rejected, and `.pdf` files must start with a PDF signature. Source HTTPS verification
stays enabled and can use SOURCE_CA_BUNDLE for an internal CA. Source HTTP 401 marks
the row Failed; no eRA upload is attempted.

Each row must contain its complete upload URL in `push_endpoint_url`, for example:

```text
https://services.internal.stage.era.nih.gov/grantfolder/api/eadditions/upload/{era_doctype_code}/{appl_id}/{uploaded_by_userid}
```

A nonempty `push_endpoint_url` is required and used unchanged, with no appended
segments and no fallback URL. URLs must use HTTPS and the same host/port as `ERA_BASE_URL`.
Redirects are not followed. Each request sends `docLabel`, `comments`, and the
binary `uploadFile` multipart part read from `file_path`, with the basename of
`file_name` (or the source filename if file_name is empty). `docLabel` and `comments`
come from the row's `doc_label` and `upload_comments` columns (written by the eGrants
app), falling back to ERA_DOC_LABEL/ERA_COMMENTS when blank. The PFX is
loaded by `requests-pkcs12`; no unencrypted private key is exported to a file.
Files are uploaded one at a time and buffered in memory; allow memory for the
largest document plus its multipart encoding.

## Queue Behavior

| State | Behavior |
| --- | --- |
| `Pending` | Initial status assigned by the producer; eligible when next_attempt_on_utc is due |
| `Processing` | Atomically claimed; last_attempt_on_utc is set before file access/HTTP begins |
| `Complete` | Confirmed successful HTTP result; sent_on_utc set and last_error cleared |
| `Retry` | Source read/network failure, source HTTP 429/5xx, upload connection establishment timeout, or upload HTTP 429; held for manual review |
| `Failed` | Invalid path/endpoint, empty file, HTML response, invalid PDF signature, redirect, rejected HTTP 4xx, or retry limit reached |
| `Uncertain` | Transport interruption, HTTP 5xx, HTTP 202, or unrecognized response; requires reconciliation |

Use the status casing shown above, including on case-sensitive databases. All
values fit the existing `varchar(20)` status column. Only `Pending` (or the configured
initial status) is selected, with retry_count below the configured limit.

All timestamps are set by SQL Server using UTC. `retry_count` counts unsuccessful
attempts, not claims, and is preserved on success. A SQL session application lock
prevents overlapping copies of this worker, including across hosts. All queue
consumers must honor this same lock protocol. The account needs SELECT/UPDATE
on the queue and permission to use `sys.sp_getapplock` in EIM.

One SQLAlchemy connection remains open for the entire run so the session-owned
application lock stays held. SQLAlchemy uses AUTOCOMMIT to persist each claim and
result before further work, without a transaction spanning HTTP requests. Both
SQLAlchemy pooling (NullPool) and mssql-python pooling are disabled so closing the
connection closes the physical SQL session and releases its application lock.

**Exactly-once delivery cannot be guaranteed** without endpoint-side idempotency
or reconciliation. A crash or database failure after a remote upload may leave
`Processing` rows. The worker deliberately does not automatically reclaim these
or `Uncertain` rows. Check the eRA destination first; mark confirmed uploads
`Complete` (with sent_on_utc), or requeue confirmed non-uploads after correcting
the problem. Never reset active processing rows. For an approved manual retry,
set the row back to the configured pending status and clear next_attempt_on_utc;
reset retry_count only when deliberately granting a new retry budget.

HTTP 429 is treated as a rejected request and retried after the configured delay;
the service's Retry-After header is not currently interpreted. Other HTTP 4xx are
not retried automatically. A failure to persist any result aborts the whole run
without submitting that document again. `Processing`/`Uncertain` rows and exhausted
Pending rows must be monitored separately; a later empty run can still exit 0.

`Retry` rows are not picked up, even when next_attempt_on_utc is due. After review,
an operator must return an approved row to `Pending` before another attempt. The
default five-minute retry delay is only an eligibility timestamp after requeueing,
not a separate schedule. The batch limit is 100; increase
QUEUE_BATCH_SIZE or run again if a daily backlog exceeds that limit.

## Run and Schedule

To test database connectivity without reading/updating the queue or uploading files:

```powershell
& .\.venv\Scripts\python.exe .\scheduler.py --check-db
```

This check uses the same environment
configuration as a normal run. Database failures report a SQLSTATE and a categorized
hint without echoing raw messages, credentials, or the connection string.

Test configuration first in a nonproduction queue with a known document:

```powershell
& .\.venv\Scripts\python.exe .\scheduler.py
```

This command **does upload eligible records**. There is no dry-run mode.
No live database or endpoint validation has been performed by the project tests.

In Windows Task Scheduler, create a task under a dedicated least-privilege account:

1. Select **Run whether user is logged on or not**; administrative elevation is not required.
2. Set a daily trigger at the desired time, or omit the trigger for on-demand use
  and enable **Allow task to be run on demand**.
3. Program: `C:\Development\eGrants-Python-eRA-Scheduler\.venv\Scripts\python.exe`.
4. Arguments: `"C:\Development\eGrants-Python-eRA-Scheduler\scheduler.py"`.
5. Start in: `C:\Development\eGrants-Python-eRA-Scheduler`.
6. Under Settings, choose **Do not start a new instance**. Avoid short forced-stop
   limits: at the default batch size, a run may take hours if the service is slow.

The account needs network access to SQL Server and eRA, read access to both the PFX
and source file share, and write access to the log directory. Use an account with
network credentials; a local-only scheduled logon cannot read a protected share.
Environment variables must be available to that task
account, not just your interactive session. Adjust paths if deployed elsewhere.

Logs rotate at 10 MB with five backups. They include queue IDs/statuses but not
credentials, file bytes, request URLs, or response bodies. Startup failures before
logging configuration go to stderr. Exit codes: `0` successful/empty/another copy
active; `1` at least one processed record unsuccessful; `2` configuration or fatal
database/runtime error. Configure operational alerts for nonzero task results and
for stranded queue rows. Errors are deliberately sanitized; inspect infrastructure
diagnostics without enabling verbose HTTP logging that might expose sensitive data.

PFX startup errors identify missing or unreadable files, missing CERT_PASSWORD,
expired client certificates, and invalid passwords/formats without printing secrets.
Upload TLS failures are logged with the queue ID and stored in `last_error`, with
separate hints for server certificate validation and client certificate alerts.
They are `Uncertain`: reconcile with eRA before requeueing. HTTP 401/403 may indicate
authorization or certificate acceptance issues; they do not prove the cause. The
job does not disable TLS verification or log certificate passwords or raw errors.

## Tests

```powershell
& .\.venv\Scripts\python.exe -m unittest discover -s tests -v
```

Tests verify the encoded multipart request, queue SQL shape and ownership checks,
endpoint restrictions, response handling, retries, and persistence-failure behavior.
They use temporary local files and mocked SQL/HTTP, never the real database,
file share, endpoint, or certificate. They also verify environment-variable names,
missing-file retries, permission failures, and required per-record endpoints.
SQLAlchemy tests verify engine options, cleanup, session locking, SQL Server parameter
compilation, and sanitized diagnostics for wrapped database errors.
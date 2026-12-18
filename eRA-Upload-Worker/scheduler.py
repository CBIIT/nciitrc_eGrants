from __future__ import annotations

import argparse
import logging
import os
import sys
import time
from dataclasses import dataclass
from logging.handlers import RotatingFileHandler
from pathlib import Path
from urllib.parse import quote, unquote, urlsplit

import mssql_python
import requests
from cryptography.exceptions import UnsupportedAlgorithm
from requests_negotiate_sspi import HttpNegotiateAuth
from requests_pkcs12 import Pkcs12Adapter
from sqlalchemy import URL, create_engine, event, text
from sqlalchemy.engine import Connection, Engine
from sqlalchemy.exc import DBAPIError
from sqlalchemy.pool import NullPool


LOGGER = logging.getLogger("era_scheduler")
DEFAULT_BASE_URL = "https://services.internal.stage.era.nih.gov/grantfolder/api/eadditions/upload"
DEFAULT_CERT = r"C:\utils\cert\2027\egrants-web-stage_nci_nih_gov.pfx"
# Keys match the eGrants app's ASPNETCORE_ENVIRONMENT values (casefolded).
DATABASE_SERVERS = {
    "development": r"NCIDB-D687-V.nci.nih.gov\MSSQLEGRANTSD,52000",
    "test": r"NCIDB-Q389-V.nci.nih.gov\MSSQLEGRANTSQ,53500",
    "staging": r"NCIDB-S390-V.nci.nih.gov\MSSQLEGRANTSQ,55900",
    "production": r"NCIDB-P391-V.nci.nih.gov\MSSQLEGRANTSQ,59000",
}
# Hosts allowed for each row's file_path; the eGrants app's imageServerUrl per environment.
SOURCE_BASE_URLS = {
    "development": "https://egrants-web-dev.nci.nih.gov",
    "test": "https://egrants-web-test.nci.nih.gov",
    "staging": "https://egrants-web-stage.nci.nih.gov",
    "production": "https://egrants.nci.nih.gov",
}


@dataclass(frozen=True)
class Config:
    connection_string: str
    cert_password: str
    cert_path: str = DEFAULT_CERT
    base_url: str = DEFAULT_BASE_URL
    doc_label: str = "Application Update"
    comments: str = ""
    content_type: str = "text/plain"
    pending_status: str = "Pending"
    batch_size: int = 100
    max_attempts: int = 5
    retry_seconds: int = 300
    timeout_seconds: int = 120
    ca_bundle: str = ""
    source_base_url: str = "https://egrants-web-dev.nci.nih.gov"
    source_ca_bundle: str = ""

    @classmethod
    def from_environment(cls) -> Config:
        environment = os.getenv("ASPNETCORE_ENVIRONMENT", "").strip().casefold()
        if environment in {"", "local"}:
            environment = "development"
        server = os.getenv("DB_SERVER") or DATABASE_SERVERS.get(environment)
        if not server:
            raise ValueError(
                "ASPNETCORE_ENVIRONMENT must be one of Development, Test, Staging, or Production "
                "(or set DB_SERVER explicitly)"
            )
        parts = [
            f"SERVER={odbc_value(server)}",
            f"DATABASE={odbc_value(os.getenv('DB_DATABASE', 'EIM'))}",
            "Encrypt=yes",
            "TrustServerCertificate=" + os.getenv("DB_TRUST_SERVER_CERTIFICATE", "no"),
        ]
        parts.extend([
            f"UID={odbc_value(os.environ['DB_USER'])}",
            f"PWD={odbc_value(os.environ['DB_PASSWORD'])}",
        ])
        if not os.environ["DB_USER"] or not os.environ["DB_PASSWORD"]:
            raise ValueError("DB_USER and DB_PASSWORD must be nonempty")
        config = cls(
            connection_string=";".join(parts),
            cert_password=os.environ["CERT_PASSWORD"],
            cert_path=os.getenv("ERA_CERT_PATH", DEFAULT_CERT),
            base_url=os.getenv("ERA_BASE_URL", DEFAULT_BASE_URL).rstrip("/"),
            doc_label=os.getenv("ERA_DOC_LABEL", "Application Update"),
            comments=os.getenv("ERA_COMMENTS", ""),
            content_type=os.getenv("ERA_CONTENT_TYPE", "text/plain"),
            pending_status=os.getenv("QUEUE_PENDING_STATUS", "Pending"),
            batch_size=int(os.getenv("QUEUE_BATCH_SIZE", "100")),
            max_attempts=int(os.getenv("QUEUE_MAX_ATTEMPTS", "5")),
            retry_seconds=int(os.getenv("QUEUE_RETRY_SECONDS", "300")),
            timeout_seconds=int(os.getenv("ERA_TIMEOUT_SECONDS", "120")),
            ca_bundle=os.getenv("ERA_CA_BUNDLE", ""),
            source_base_url=os.getenv("SOURCE_BASE_URL") or SOURCE_BASE_URLS.get(environment, SOURCE_BASE_URLS["development"]),
            source_ca_bundle=os.getenv("SOURCE_CA_BUNDLE", ""),
        )
        if min(config.batch_size, config.max_attempts, config.retry_seconds, config.timeout_seconds) < 1:
            raise ValueError("Numeric settings must be positive")
        if config.pending_status.casefold() in {"complete", "processing", "uncertain", "failed", "retry"}:
            raise ValueError("Pending status conflicts with worker states")
        validate_endpoint(config.base_url, config.base_url)
        validate_endpoint(config.source_base_url, config.source_base_url)
        return config


def odbc_value(value: str) -> str:
    return "{" + value.replace("}", "}}") + "}"


def create_database_engine(config: Config) -> Engine:
    engine = create_engine(
        URL.create("mssql+mssqlpython"),
        creator=lambda: mssql_python.connect(config.connection_string, timeout=45),
        isolation_level="AUTOCOMMIT",
        poolclass=NullPool,
        echo=False,
        hide_parameters=True,
    )

    def set_query_timeout(dbapi_connection, connection_record) -> None:
        dbapi_connection.timeout = 60

    event.listen(engine, "connect", set_query_timeout)
    return engine


def validate_endpoint(endpoint: str, base_url: str, label: str = "URL") -> None:
    try:
        target = urlsplit(endpoint)
        base = urlsplit(base_url)
        valid = (
            target.scheme == "https"
            and bool(target.hostname)
            and target.username is None
            and target.password is None
            and not target.fragment
            and (target.hostname, target.port or 443) == (base.hostname, base.port or 443)
        )
    except ValueError:
        valid = False
    if not valid:
        raise ValueError(f"{label} must use HTTPS on the configured host and port, without credentials or fragment")


@dataclass(frozen=True)
class QueueItem:
    queue_id: int
    appl_id: int
    era_doctype_code: str
    uploaded_by_userid: str
    file_name: str | None
    file_path: str | None
    push_endpoint_url: str | None
    retry_count: int
    doc_label: str | None = None
    upload_comments: str | None = None


@dataclass(frozen=True)
class Outcome:
    status: str
    error: str | None = None


class CertificateConfigurationError(Exception):
    pass


def load_certificate_adapter(config: Config) -> Pkcs12Adapter:
    try:
        return Pkcs12Adapter(
            pkcs12_filename=config.cert_path,
            pkcs12_password=config.cert_password,
            max_retries=0,
        )
    except FileNotFoundError:
        raise CertificateConfigurationError("PFX certificate file not found; check ERA_CERT_PATH") from None
    except PermissionError:
        raise CertificateConfigurationError("PFX certificate cannot be read; check task account permissions") from None
    except (ValueError, UnsupportedAlgorithm) as error:
        if "client certificate expired" in str(error).casefold():
            raise CertificateConfigurationError("PFX client certificate has expired") from None
        raise CertificateConfigurationError("PFX could not be loaded; check CERT_PASSWORD and certificate format/private key") from None
    except OSError:
        raise CertificateConfigurationError("PFX certificate cannot be read; check path and task account permissions") from None


def upload_tls_error_summary(error: requests.exceptions.SSLError) -> str:
    message = str(error).casefold()
    if any(marker in message for marker in ("certificate verify failed", "certificate_verify_failed", "cert_verify_failed")):
        return "eRA TLS server certificate verification failed; check the server certificate and ERA_CA_BUNDLE"
    if any(alert in message for alert in ("bad certificate", "unknown ca", "certificate required", "certificate unknown", "certificate expired", "access denied")):
        return "eRA TLS certificate alert; check the client PFX, certificate validity and service trust"
    return "eRA TLS connection failed; check the client PFX and server certificate trust"


class QueueStore:
    def __init__(self, connection: Connection, config: Config):
        self.connection = connection
        self.config = config

    def acquire_lock(self) -> bool:
        with self.connection.execute(text("""
            SET NOCOUNT ON;
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = N'egrants_era_push_queue_scheduler',
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
            SELECT @result;
        """)) as result:
            lock_result = result.scalar_one()
        if lock_result == -1:
            return False
        if lock_result < 0:
            raise RuntimeError("Could not acquire scheduler lock")
        return True

    def claim(self) -> QueueItem | None:
        with self.connection.execute(text("""
            SET NOCOUNT ON;
            ;WITH candidate AS (
                SELECT TOP (1) * FROM dbo.egrants_era_push_queue WITH (UPDLOCK, ROWLOCK)
                WHERE status = :pending_status AND retry_count < :max_attempts
                  AND (next_attempt_on_utc IS NULL OR next_attempt_on_utc <= SYSUTCDATETIME())
                ORDER BY queued_on_utc, queue_id
            )
            UPDATE candidate
            SET status = 'Processing', last_attempt_on_utc = SYSUTCDATETIME(),
                modified_on_utc = SYSUTCDATETIME(), next_attempt_on_utc = NULL
            OUTPUT inserted.queue_id, inserted.appl_id, inserted.era_doctype_code,
                inserted.uploaded_by_userid, inserted.file_name, inserted.file_path,
                inserted.push_endpoint_url, inserted.retry_count,
                inserted.doc_label, inserted.upload_comments;
        """), {"pending_status": self.config.pending_status, "max_attempts": self.config.max_attempts}) as result:
            row = result.fetchone()
            return QueueItem(*row) if row is not None else None

    def finish(self, item: QueueItem, outcome: Outcome) -> None:
        with self.connection.execute(text("""
            SET NOCOUNT ON;
            UPDATE dbo.egrants_era_push_queue
            SET status = :status, last_error = :error, modified_on_utc = SYSUTCDATETIME(),
                retry_count = retry_count + CASE WHEN :status = 'Complete' THEN 0 ELSE 1 END,
                sent_on_utc = CASE WHEN :status = 'Complete' THEN SYSUTCDATETIME() ELSE sent_on_utc END,
                next_attempt_on_utc = CASE WHEN :status = 'Retry'
                    THEN DATEADD(SECOND, :retry_seconds, SYSUTCDATETIME()) ELSE NULL END
            WHERE queue_id = :queue_id AND status = 'Processing';
            SELECT @@ROWCOUNT;
        """), {"status": outcome.status, "error": outcome.error,
               "retry_seconds": self.config.retry_seconds, "queue_id": item.queue_id}) as result:
            if result.scalar_one() != 1:
                raise RuntimeError("Queue item is no longer owned by this attempt")


class Uploader:
    def __init__(self, session: requests.Session, config: Config):
        self.session = session
        self.config = config

    def upload(self, item: QueueItem) -> Outcome:
        try:
            if not item.file_path or "\x00" in item.file_path:
                raise ValueError("file_path is missing or invalid")
            source_url = None
            if item.file_path.lower().startswith(("https:", "http:")):
                source_url = item.file_path
                validate_endpoint(source_url, self.config.source_base_url, "file_path (SOURCE_BASE_URL)")
                source = urlsplit(source_url)
                source_name = unquote(source.path.rsplit("/", 1)[-1])
                if source.path.endswith("/"):
                    if not item.file_name or source.query:
                        raise ValueError("Source folder URL requires file_name and must not contain a query")
                    source_name = ""
            else:
                path = Path(item.file_path)
                if not path.is_absolute():
                    raise ValueError("file_path must be an HTTPS URL or absolute local/UNC path")
                source_name = path.name
            endpoint = item.push_endpoint_url
            if not endpoint or not endpoint.strip():
                raise ValueError("push_endpoint_url is required")
            validate_endpoint(endpoint, self.config.base_url, "push_endpoint_url (ERA_BASE_URL)")
            filename = (item.file_name or source_name).replace("\\", "/").rsplit("/", 1)[-1]
            if not filename or filename in {".", ".."} or any(character in filename for character in "\r\n\x00"):
                raise ValueError("file_name must contain a valid filename")
            if source_url and source.path.endswith("/"):
                source_url += quote(filename, safe="")
        except ValueError as error:
            return Outcome("Failed", str(error))
        if source_url:
            try:
                with requests.get(
                    source_url,
                    auth=HttpNegotiateAuth(),
                    timeout=(15, self.config.timeout_seconds),
                    allow_redirects=False,
                    verify=self.config.source_ca_bundle or True,
                ) as response:
                    if response.status_code != 200:
                        if response.status_code == 401:
                            return Outcome("Failed", "Source download HTTP 401; check the Windows task account's source access")
                        message = f"Source download HTTP {response.status_code}; no upload attempted"
                        if response.status_code == 429 or response.status_code >= 500:
                            return self.retry(item, message)
                        return Outcome("Failed", message)
                    if "text/html" in response.headers.get("Content-Type", "").lower():
                        return Outcome("Failed", "Source returned an HTML page instead of a document")
                    payload = response.content
            except requests.RequestException:
                return self.retry(item, "Source download failed; no upload attempted")
        else:
            try:
                payload = path.read_bytes()
            except OSError:
                return self.retry(item, "Cannot read source file; check share availability and task account permissions")
        if not payload:
            return Outcome("Failed", "Source file is empty")
        if filename.lower().endswith(".pdf") and not payload.startswith(b"%PDF-"):
            return Outcome("Failed", "Source file does not have a PDF signature")
        try:
            with self.session.post(
                endpoint,
                data={
                    "docLabel": (item.doc_label or "").strip() or self.config.doc_label,
                    "comments": (item.upload_comments or "").strip() or self.config.comments,
                },
                files={"uploadFile": (filename, payload, self.config.content_type)},
                timeout=(15, self.config.timeout_seconds),
                allow_redirects=False,
                verify=self.config.ca_bundle or True,
                stream=True,
            ) as response:
                code = response.status_code
        except requests.exceptions.SSLError as error:
            return Outcome("Uncertain", upload_tls_error_summary(error) + "; reconcile with eRA before requeueing")
        except requests.ConnectTimeout:
            return self.retry(item, "Connection timed out before upload")
        except requests.RequestException:
            return Outcome("Uncertain", "Transport failure; reconcile with eRA before requeueing")
        if code in {200, 201, 204}:
            return Outcome("Complete")
        if code == 429:
            return self.retry(item, "HTTP 429; service rate limit")
        if code in {401, 403}:
            return Outcome("Failed", f"HTTP {code}; check eRA authorization and client certificate acceptance")
        if 300 <= code < 500:
            return Outcome("Failed", f"HTTP {code}; upload rejected or redirected")
        return Outcome("Uncertain", f"HTTP {code}; verify remote upload before requeueing")

    def retry(self, item: QueueItem, error: str) -> Outcome:
        return Outcome("Retry" if item.retry_count + 1 < self.config.max_attempts else "Failed", error)


def process_queue(store: QueueStore, uploader: Uploader, batch_size: int) -> int:
    if not store.acquire_lock():
        LOGGER.info("Another scheduler instance is active; exiting")
        return 0
    failures = 0
    processed = 0
    for _ in range(batch_size):
        item = store.claim()
        if item is None:
            break
        outcome = uploader.upload(item)
        store.finish(item, outcome)
        processed += 1
        failures += outcome.status != "Complete"
        if outcome.error:
            LOGGER.warning("queue_id=%s status=%s detail=%s", item.queue_id, outcome.status, outcome.error)
        else:
            LOGGER.info("queue_id=%s status=%s", item.queue_id, outcome.status)
    LOGGER.info("Run finished: processed=%s unsuccessful=%s", processed, failures)
    return 1 if failures else 0


def database_error_summary(error: mssql_python.Error | DBAPIError) -> str:
    if isinstance(error, DBAPIError):
        error = error.orig
    state = getattr(error, "sqlstate", None) or (error.args[0] if error.args else "")
    if not isinstance(state, str) or len(state) != 5 or not state.isascii() or not state.isalnum():
        state = "unknown"
    message = str(error).casefold()
    if "certificate chain" in message or "self-signed certificate" in message or "certificate verify failed" in message:
        reason = "SQL Server certificate is not trusted. Install the trusted SQL Server CA or consult your DBA."
    elif "target principal name" in message or "hostname mismatch" in message:
        reason = "SQL Server certificate hostname mismatch. Verify DB_SERVER with your DBA."
    elif state == "28000" or "18456" in message:
        reason = "SQL login rejected. Check DB_USER and DB_PASSWORD for this process and SQL login access."
    elif "4060" in message or "cannot open database" in message:
        reason = "Database unavailable or login lacks access. Verify DB_DATABASE and database permissions."
    elif state == "IM002":
        reason = "SQL Server driver initialization failed. Check the mssql-python installation and its prerequisites."
    elif state in {"08001", "08S01", "HYT00", "HYT01"}:
        reason = "SQL connection failed or timed out. Check VPN, DNS, server/port, firewall, and SQL TLS configuration."
    else:
        reason = "Database operation failed. Ask your DBA to inspect SQL Server diagnostics for this SQLSTATE."
    return f"SQLSTATE={state}. {reason}"


def configure_logging() -> None:
    output = logging.StreamHandler(sys.stdout)
    output.addFilter(lambda record: record.levelno < logging.WARNING)
    errors = logging.StreamHandler(sys.stderr)
    errors.setLevel(logging.WARNING)
    logging.Formatter.converter = time.gmtime
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)sZ %(levelname)s %(message)s",
        handlers=[output, errors],
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Upload Pending eGrants queue records to eRA")
    parser.add_argument("--check-db", action="store_true", help="Test SQL access without reading or updating the queue or uploading files")
    options = parser.parse_args()
    configure_logging()
    engine = None
    config_loaded = False
    try:
        config = Config.from_environment()
        config_loaded = True
        log_path = Path(os.getenv("LOG_FILE", str(Path(__file__).parent / "logs" / "scheduler.log")))
        log_path.parent.mkdir(parents=True, exist_ok=True)
        handler = RotatingFileHandler(log_path, maxBytes=10_000_000, backupCount=5, encoding="utf-8")
        handler.setFormatter(logging.Formatter("%(asctime)sZ %(levelname)s %(message)s"))
        LOGGER.addHandler(handler)
        if options.check_db:
            engine = create_database_engine(config)
            with engine.connect() as connection:
                with connection.execute(text("SELECT 1;")) as result:
                    if result.scalar_one() != 1:
                        raise RuntimeError("Database connectivity check returned an unexpected result")
            LOGGER.info("Database connection check succeeded. No queue records were read or changed.")
            return 0
        with requests.Session() as session:
            session.mount("https://", load_certificate_adapter(config))
            engine = create_database_engine(config)
            with engine.connect() as connection:
                return process_queue(QueueStore(connection, config), Uploader(session, config), config.batch_size)
    except CertificateConfigurationError as error:
        LOGGER.error("Job aborted: %s. No queue records were processed.", error)
        return 2
    except KeyError as error:
        if not config_loaded and error.args == ("CERT_PASSWORD",):
            LOGGER.error("Job aborted: CERT_PASSWORD environment variable is missing. No queue records were processed.")
        elif not config_loaded:
            LOGGER.error("Job aborted: required configuration is missing. No queue records were processed.")
        else:
            LOGGER.error("Job aborted (KeyError). Reconcile processing rows before retrying.")
        return 2
    except (DBAPIError, mssql_python.Error) as error:
        LOGGER.error("Job aborted (%s). %s No automatic replay; reconcile any Processing rows before requeueing.",
                     type(error).__name__, database_error_summary(error))
        return 2
    except Exception as error:
        LOGGER.error("Job aborted (%s). Check configuration/database; reconcile processing rows before retrying.",
                     type(error).__name__)
        return 2
    finally:
        if engine is not None:
            engine.dispose()


if __name__ == "__main__":
    raise SystemExit(main())
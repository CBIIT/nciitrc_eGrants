import logging
import sys
import unittest
from dataclasses import replace
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import MagicMock, Mock, patch

import requests
import requests_negotiate_sspi
import mssql_python
from sqlalchemy.dialects.mssql.mssqlpython import dialect
from sqlalchemy.exc import OperationalError
from sqlalchemy.pool import NullPool

from scheduler import CertificateConfigurationError, Config, Outcome, QueueItem, QueueStore, Uploader, configure_logging, create_database_engine, database_error_summary, load_certificate_adapter, main, odbc_value, process_queue


class SchedulerTests(unittest.TestCase):
    def setUp(self):
        self.config = Config(connection_string="unused", cert_password="unused")
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "test.doc"
        self.path.write_bytes(b"document")
        self.endpoint = self.config.base_url + "/AD/10989909/ACTUALUSER"
        self.item = QueueItem(1, 10989909, "AD", "ACTUALUSER", "test.doc", str(self.path), self.endpoint, 0)
        self.session = MagicMock(spec=requests.Session)
        self.response = self.session.post.return_value.__enter__.return_value
        self.response.status_code = 200
        self.uploader = Uploader(self.session, self.config)

    def test_multipart_matches_powershell_contract(self):
        self.assertEqual(self.uploader.upload(self.item), Outcome("Complete"))
        arguments, options = self.session.post.call_args
        self.assertEqual(arguments[0], self.endpoint)
        self.assertEqual(options["files"], {"uploadFile": ("test.doc", b"document", "text/plain")})
        self.assertEqual(options["data"], {"docLabel": "Application Update", "comments": ""})
        self.assertFalse(options["allow_redirects"])
        self.assertTrue(options["verify"])

    def test_row_doc_label_and_comments_override_defaults(self):
        item = replace(self.item, doc_label="Budget", upload_comments="Revised")
        self.uploader.upload(item)
        self.assertEqual(self.session.post.call_args.kwargs["data"], {"docLabel": "Budget", "comments": "Revised"})

    def test_blank_row_values_fall_back_to_config(self):
        self.uploader.upload(replace(self.item, doc_label="  ", upload_comments=None))
        self.assertEqual(self.session.post.call_args.kwargs["data"], {"docLabel": "Application Update", "comments": ""})

    def test_actual_multipart_encoding_has_all_parts(self):
        self.uploader.upload(self.item)
        arguments, options = self.session.post.call_args
        prepared = requests.Request("POST", arguments[0], data=options["data"], files=options["files"]).prepare()
        self.assertIn(b'name="uploadFile"; filename="test.doc"', prepared.body)
        self.assertIn(b"Content-Type: text/plain", prepared.body)
        self.assertIn(b'name="docLabel"', prepared.body)
        self.assertIn(b'name="comments"', prepared.body)
        self.assertIn(b"document", prepared.body)

    def test_endpoint_override_on_same_host(self):
        endpoint = self.config.base_url + "/custom"
        self.uploader.upload(replace(self.item, push_endpoint_url=endpoint))
        self.assertEqual(self.session.post.call_args.args[0], endpoint)

    def test_disallows_untrusted_endpoints(self):
        for endpoint in ("http://services.internal.stage.era.nih.gov/upload", "https://other.invalid/upload",
                         "https://user@services.internal.stage.era.nih.gov/upload"):
            with self.subTest(endpoint=endpoint):
                self.assertEqual(self.uploader.upload(replace(self.item, push_endpoint_url=endpoint)).status, "Failed")
        self.session.post.assert_not_called()

    def test_url_errors_identify_source_or_upload_without_disclosing_urls(self):
        for item, field in (
            (replace(self.item, file_path="https://other.invalid/private.pdf"), "file_path (SOURCE_BASE_URL)"),
            (replace(self.item, push_endpoint_url="https://other.invalid/private/upload"), "push_endpoint_url (ERA_BASE_URL)"),
            (replace(self.item, push_endpoint_url="https://services.internal.stage.era.nih.gov:invalid/private"), "push_endpoint_url (ERA_BASE_URL)"),
        ):
            with self.subTest(field=field):
                outcome = self.uploader.upload(item)
                self.assertEqual(outcome.status, "Failed")
                self.assertIn(field, outcome.error)
                self.assertNotIn("private", outcome.error)
        self.session.post.assert_not_called()

    def test_invalid_file_is_not_sent(self):
        for path in (None, "", "relative.doc", "invalid\x00path"):
            with self.subTest(path=path):
                self.assertEqual(self.uploader.upload(replace(self.item, file_path=path)).status, "Failed")
        self.session.post.assert_not_called()

    def test_uses_row_url_without_replacing_its_user(self):
        self.uploader.upload(replace(self.item, uploaded_by_userid="OTHERUSER", file_name=r"C:\files\test.doc"))
        self.assertEqual(self.session.post.call_args.args[0], self.endpoint)
        self.assertEqual(self.session.post.call_args.kwargs["files"]["uploadFile"][0], "test.doc")

    def test_missing_endpoint_has_no_fallback(self):
        for endpoint in (None, "", " "):
            with self.subTest(endpoint=endpoint):
                self.assertEqual(self.uploader.upload(replace(self.item, push_endpoint_url=endpoint)).status, "Failed")
        self.session.post.assert_not_called()

    def test_missing_file_is_retryable(self):
        self.path.unlink()
        self.assertEqual(self.uploader.upload(self.item).status, "Retry")
        self.session.post.assert_not_called()

    def test_reads_unc_share_path(self):
        share_path = r"\\fileserver\share\documents\test.doc"
        with patch.object(Path, "read_bytes", autospec=True, return_value=b"share document") as read_file:
            outcome = self.uploader.upload(replace(self.item, file_path=share_path))
        self.assertEqual(outcome.status, "Complete")
        read_file.assert_called_once_with(Path(share_path))
        self.assertEqual(self.session.post.call_args.kwargs["files"]["uploadFile"][1], b"share document")

    def test_share_permission_failure_is_retryable_without_exposing_path(self):
        with patch.object(Path, "read_bytes", side_effect=PermissionError("sensitive path")):
            outcome = self.uploader.upload(self.item)
        self.assertEqual(outcome.status, "Retry")
        self.assertNotIn("sensitive path", outcome.error)
        self.session.post.assert_not_called()

    def test_empty_file_fails_without_upload(self):
        self.path.write_bytes(b"")
        self.assertEqual(self.uploader.upload(self.item).status, "Failed")
        self.session.post.assert_not_called()

    def test_filename_defaults_to_source_filename(self):
        self.uploader.upload(replace(self.item, file_name=None))
        self.assertEqual(self.session.post.call_args.kwargs["files"]["uploadFile"][0], "test.doc")

    def test_https_source_folder_appends_encoded_filename(self):
        with patch("scheduler.requests.get") as download:
            response = download.return_value.__enter__.return_value
            response.status_code = 200
            response.headers = {"Content-Type": "application/pdf"}
            response.content = b"%PDF-1.7 document"
            outcome = self.uploader.upload(replace(self.item,
                file_path=self.config.source_base_url + "/data/funded2/nci/main/", file_name="test file.pdf"))
        self.assertEqual(outcome.status, "Complete")
        self.assertEqual(download.call_args.args[0], self.config.source_base_url + "/data/funded2/nci/main/test%20file.pdf")
        self.assertFalse(download.call_args.kwargs["allow_redirects"])
        self.assertTrue(download.call_args.kwargs["verify"])
        self.assertIsInstance(download.call_args.kwargs["auth"], requests_negotiate_sspi.HttpNegotiateAuth)
        self.assertNotIn("cert", download.call_args.kwargs)
        self.assertEqual(self.session.post.call_args.kwargs["files"]["uploadFile"][1], b"%PDF-1.7 document")

    def test_full_source_url_does_not_duplicate_filename(self):
        url = self.config.source_base_url + "/data/funded2/nci/main/43845133.pdf"
        with patch("scheduler.requests.get") as download:
            response = download.return_value.__enter__.return_value
            response.status_code = 200
            response.headers = {}
            response.content = b"%PDF-1.7 document"
            outcome = self.uploader.upload(replace(self.item, file_path=url, file_name=None))
        self.assertEqual(outcome.status, "Complete")
        self.assertEqual(download.call_args.args[0], url)
        self.assertEqual(self.session.post.call_args.kwargs["files"]["uploadFile"][0], "43845133.pdf")

    def test_source_download_failures_never_upload(self):
        for code, expected in ((302, "Failed"), (401, "Failed"), (404, "Failed"), (429, "Retry"), (503, "Retry")):
            with self.subTest(code=code), patch("scheduler.requests.get") as download:
                download.return_value.__enter__.return_value.status_code = code
                outcome = self.uploader.upload(replace(self.item, file_path=self.config.source_base_url + "/test.doc"))
                self.assertEqual(outcome.status, expected)
        self.session.post.assert_not_called()

    def test_source_network_failure_is_safe_to_retry(self):
        with patch("scheduler.requests.get", side_effect=requests.ReadTimeout()):
            outcome = self.uploader.upload(replace(self.item, file_path=self.config.source_base_url + "/test.doc"))
        self.assertEqual(outcome.status, "Retry")
        self.session.post.assert_not_called()

    def test_source_unauthorized_reports_windows_account_without_posting(self):
        with patch("scheduler.requests.get") as download:
            download.return_value.__enter__.return_value.status_code = 401
            outcome = self.uploader.upload(replace(self.item, file_path=self.config.source_base_url + "/test.doc"))
        self.assertEqual(outcome.status, "Failed")
        self.assertIn("Windows task account", outcome.error)
        self.session.post.assert_not_called()

    def test_source_rejects_html_and_invalid_pdf(self):
        for content_type, payload in (("text/html", b"<html>login</html>"), ("application/pdf", b"not a PDF")):
            with self.subTest(content_type=content_type), patch("scheduler.requests.get") as download:
                response = download.return_value.__enter__.return_value
                response.status_code = 200
                response.headers = {"Content-Type": content_type}
                response.content = payload
                outcome = self.uploader.upload(replace(self.item,
                    file_path=self.config.source_base_url + "/test.pdf", file_name="test.pdf"))
                self.assertEqual(outcome.status, "Failed")
        self.session.post.assert_not_called()

    def test_source_rejects_http_and_untrusted_hosts(self):
        for url in ("http://egrants-web-dev.nci.nih.gov/test.pdf", "https://other.invalid/test.pdf"):
            with self.subTest(url=url), patch("scheduler.requests.get") as download:
                self.assertEqual(self.uploader.upload(replace(self.item, file_path=url)).status, "Failed")
                download.assert_not_called()
        self.session.post.assert_not_called()

    def test_http_statuses(self):
        for code, expected in ((200, "Complete"), (201, "Complete"), (204, "Complete"),
                       (202, "Uncertain"), (302, "Failed"), (400, "Failed"),
                       (401, "Failed"), (429, "Retry"), (500, "Uncertain")):
            with self.subTest(code=code):
                self.response.status_code = code
                self.assertEqual(self.uploader.upload(self.item).status, expected)

    def test_retry_limit(self):
        self.response.status_code = 429
        self.assertEqual(self.uploader.upload(replace(self.item, retry_count=4)).status, "Failed")

    def test_transport_ambiguity_is_not_automatically_retried(self):
        for error, expected in ((requests.ConnectTimeout(), "Retry"),
                    (requests.ReadTimeout(), "Uncertain"),
                    (requests.ConnectionError(), "Uncertain")):
            with self.subTest(error=type(error).__name__):
                self.session.post.side_effect = error
                self.assertEqual(self.uploader.upload(self.item).status, expected)

    def test_pfx_loading_errors_are_sanitized_and_actionable(self):
        for error, expected in (
            (FileNotFoundError("secret path"), "not found"),
            (PermissionError("secret path"), "permissions"),
            (ValueError("Invalid password SECRET"), "CERT_PASSWORD"),
            (ValueError("Client certificate expired: SECRET"), "expired"),
            (OSError("secret path"), "cannot be read"),
        ):
            with self.subTest(error=type(error).__name__), patch("scheduler.Pkcs12Adapter", side_effect=error):
                with self.assertRaises(CertificateConfigurationError) as caught:
                    load_certificate_adapter(self.config)
                self.assertIn(expected, str(caught.exception))
                self.assertNotIn("SECRET", str(caught.exception))
                self.assertNotIn("secret path", str(caught.exception))

    def test_pfx_load_failure_aborts_before_database_access(self):
        with patch("sys.argv", ["scheduler.py"]), \
             patch("scheduler.Config.from_environment", return_value=self.config), \
             patch("scheduler.RotatingFileHandler"), \
             patch("scheduler.LOGGER") as logger, \
             patch("scheduler.Pkcs12Adapter", side_effect=ValueError("SECRET")), \
             patch("scheduler.create_database_engine") as create_engine, \
             patch.dict("os.environ", {"LOG_FILE": str(self.path.parent / "test.log")}):
            self.assertEqual(main(), 2)
        create_engine.assert_not_called()
        logged = str(logger.error.call_args)
        self.assertIn("PFX could not be loaded", logged)
        self.assertNotIn("SECRET", logged)

    def test_missing_certificate_password_is_logged_without_accessing_queue(self):
        with patch("sys.argv", ["scheduler.py"]), \
             patch("scheduler.Config.from_environment", side_effect=KeyError("CERT_PASSWORD")), \
             patch("scheduler.LOGGER") as logger, \
             patch("scheduler.create_database_engine") as create_engine:
            self.assertEqual(main(), 2)
        self.assertIn("CERT_PASSWORD", str(logger.error.call_args))
        create_engine.assert_not_called()

    def test_upload_tls_errors_are_uncertain_and_sanitized(self):
        for detail, expected in (
            ("CERTIFICATE_VERIFY_FAILED: SECRET", "server certificate verification failed"),
            ("tlsv1 alert bad certificate SECRET", "TLS certificate alert"),
            ("unknown SSL failure SECRET", "TLS connection failed"),
        ):
            with self.subTest(detail=detail):
                self.session.post.side_effect = requests.exceptions.SSLError(detail)
                outcome = self.uploader.upload(self.item)
                self.assertEqual(outcome.status, "Uncertain")
                self.assertIn(expected, outcome.error)
                self.assertNotIn("SECRET", outcome.error)
                self.assertIn("reconcile", outcome.error)

    def test_http_authorization_failure_mentions_certificate_without_assuming_cause(self):
        for code in (401, 403):
            with self.subTest(code=code):
                self.response.status_code = code
                outcome = self.uploader.upload(self.item)
                self.assertEqual(outcome.status, "Failed")
                self.assertIn("authorization and client certificate", outcome.error)

    def test_queue_logs_certificate_error_after_persisting_outcome(self):
        store = Mock()
        store.claim.side_effect = [self.item, None]
        uploader = Mock()
        uploader.upload.return_value = Outcome("Uncertain", "eRA TLS connection failed")
        with self.assertLogs("era_scheduler", level="WARNING") as logs:
            self.assertEqual(process_queue(store, uploader, 10), 1)
        store.finish.assert_called_once_with(self.item, uploader.upload.return_value)
        self.assertIn("queue_id=1 status=Uncertain detail=eRA TLS connection failed", logs.output[0])

    def test_complete_is_persisted_after_success(self):
        store = Mock()
        store.claim.side_effect = [self.item, None]
        self.assertEqual(process_queue(store, self.uploader, 10), 0)
        store.finish.assert_called_once_with(self.item, Outcome("Complete"))

    def test_persistence_failure_aborts_without_retrying_upload(self):
        store = Mock()
        store.claim.return_value = self.item
        store.finish.side_effect = RuntimeError("database unavailable")
        with self.assertRaises(RuntimeError):
            process_queue(store, self.uploader, 10)
        self.session.post.assert_called_once()
        store.claim.assert_called_once()

    def test_overlapping_run_does_not_claim(self):
        store = Mock()
        store.acquire_lock.return_value = False
        self.assertEqual(process_queue(store, self.uploader, 10), 0)
        store.claim.assert_not_called()

    def test_claim_filters_and_atomically_marks_processing(self):
        connection = MagicMock()
        result = connection.execute.return_value.__enter__.return_value
        result.fetchone.return_value = tuple(self.item.__dict__.values())
        self.assertEqual(QueueStore(connection, self.config).claim(), self.item)
        statement, parameters = connection.execute.call_args.args
        sql = str(statement)
        self.assertIn("UPDLOCK", sql)
        self.assertIn("WHERE status = :pending_status AND retry_count < :max_attempts", sql)
        self.assertNotIn("'Retry'", sql)
        self.assertIn("status = 'Processing'", sql)
        self.assertIn("inserted.file_path", sql)
        self.assertNotIn("uploaded_file", sql)
        self.assertIn("next_attempt_on_utc <= SYSUTCDATETIME()", sql)
        self.assertEqual(parameters, {"pending_status": "Pending", "max_attempts": 5})
        connection.execute.return_value.__exit__.assert_called_once()

    def test_completion_updates_sent_timestamp_and_checks_ownership(self):
        connection = MagicMock()
        result = connection.execute.return_value.__enter__.return_value
        result.scalar_one.return_value = 1
        QueueStore(connection, self.config).finish(self.item, Outcome("Complete"))
        sql = str(connection.execute.call_args.args[0])
        self.assertIn("sent_on_utc = CASE WHEN :status = 'Complete'", sql)
        self.assertIn("status = 'Processing'", sql)
        self.assertIn("SELECT @@ROWCOUNT", sql)
        self.assertEqual(connection.execute.call_args.args[1], {
            "status": "Complete", "error": None, "retry_seconds": 300, "queue_id": 1
        })
        result.scalar_one.return_value = 0
        with self.assertRaises(RuntimeError):
            QueueStore(connection, self.config).finish(self.item, Outcome("Complete"))

    def test_environment_uses_required_secret_names(self):
        with patch.dict("os.environ", {
            "DB_USER": "test-user", "DB_PASSWORD": "test-password", "CERT_PASSWORD": "test-cert-password"
        }, clear=True):
            config = Config.from_environment()
        self.assertEqual(config.cert_password, "test-cert-password")
        self.assertIn("UID={test-user}", config.connection_string)
        self.assertIn("PWD={test-password}", config.connection_string)
        self.assertNotIn("DRIVER=", config.connection_string)
        self.assertIn("Encrypt=yes", config.connection_string)
        self.assertIn("TrustServerCertificate=no", config.connection_string)
        self.assertNotIn("Trusted_Connection", config.connection_string)
        self.assertEqual(config.pending_status, "Pending")

    def test_database_server_follows_environment(self):
        base = {"DB_USER": "u", "DB_PASSWORD": "p", "CERT_PASSWORD": "c"}
        cases = {
            "Test": r"NCIDB-Q389-V.nci.nih.gov\MSSQLEGRANTSQ,53500",
            "staging": r"NCIDB-S390-V.nci.nih.gov\MSSQLEGRANTSQ,55900",
            "Production": r"NCIDB-P391-V.nci.nih.gov\MSSQLEGRANTSQ,59000",
            "Development": r"NCIDB-D687-V.nci.nih.gov\MSSQLEGRANTSD,52000",
            "": r"NCIDB-D687-V.nci.nih.gov\MSSQLEGRANTSD,52000",
        }
        for name, server in cases.items():
            with self.subTest(environment=name), patch.dict(
                "os.environ", {**base, "ASPNETCORE_ENVIRONMENT": name}, clear=True
            ):
                self.assertIn("SERVER={" + server + "}", Config.from_environment().connection_string)

    def test_source_base_url_follows_environment_unless_overridden(self):
        base = {"DB_USER": "u", "DB_PASSWORD": "p", "CERT_PASSWORD": "c"}
        cases = {
            "Test": "https://egrants-web-test.nci.nih.gov",
            "Staging": "https://egrants-web-stage.nci.nih.gov",
            "Production": "https://egrants.nci.nih.gov",
            "": "https://egrants-web-dev.nci.nih.gov",
        }
        for name, url in cases.items():
            with self.subTest(environment=name), patch.dict(
                "os.environ", {**base, "ASPNETCORE_ENVIRONMENT": name}, clear=True
            ):
                self.assertEqual(Config.from_environment().source_base_url, url)
        with patch.dict("os.environ", {**base, "ASPNETCORE_ENVIRONMENT": "Test",
                                       "SOURCE_BASE_URL": "https://custom.example"}, clear=True):
            self.assertEqual(Config.from_environment().source_base_url, "https://custom.example")

    def test_db_server_overrides_environment_and_unknown_environment_fails(self):
        base = {"DB_USER": "u", "DB_PASSWORD": "p", "CERT_PASSWORD": "c"}
        with patch.dict("os.environ", {**base, "ASPNETCORE_ENVIRONMENT": "Test", "DB_SERVER": "custom,1"}, clear=True):
            self.assertIn("SERVER={custom,1}", Config.from_environment().connection_string)
        with patch.dict("os.environ", {**base, "ASPNETCORE_ENVIRONMENT": "Qa"}, clear=True):
            with self.assertRaisesRegex(ValueError, "ASPNETCORE_ENVIRONMENT"):
                Config.from_environment()

    def test_old_certificate_variable_does_not_replace_cert_password(self):
        with patch.dict("os.environ", {
            "DB_USER": "test-user", "DB_PASSWORD": "test-password", "ERA_CERT_PASSWORD": "unused"
        }, clear=True):
            with self.assertRaisesRegex(KeyError, "CERT_PASSWORD"):
                Config.from_environment()

    def test_odbc_password_delimiters_are_escaped(self):
        self.assertEqual(odbc_value("a};b"), "{a}};b}")

    def test_console_logging_routes_info_to_stdout_and_errors_to_stderr(self):
        with patch("scheduler.logging.basicConfig") as basic_config:
            configure_logging()
        output, errors = basic_config.call_args.kwargs["handlers"]
        self.assertIs(output.stream, sys.stdout)
        self.assertIs(errors.stream, sys.stderr)
        info = logging.LogRecord("test", logging.INFO, "", 0, "Connection succeeded", (), None)
        error = logging.LogRecord("test", logging.ERROR, "", 0, "Connection failed", (), None)
        self.assertTrue(output.filter(info))
        self.assertFalse(output.filter(error))
        self.assertEqual(errors.level, logging.WARNING)

    def test_database_diagnostics_are_actionable_and_do_not_echo_raw_messages(self):
        for state, detail, expected in (
            ("08001", "certificate chain was issued by an authority that is not trusted", "certificate is not trusted"),
            ("28000", "Login failed (18456)", "SQL login rejected"),
            ("42000", "Cannot open database (4060)", "login lacks access"),
            ("IM002", "driver missing", "driver initialization failed"),
            ("HYT00", "timeout", "Check VPN"),
        ):
            with self.subTest(state=state):
                result = database_error_summary(mssql_python.OperationalError("driver error", detail + " password=SECRET", sqlstate=state))
                self.assertIn("SQLSTATE=" + state, result)
                self.assertIn(expected, result)
                self.assertNotIn("SECRET", result)

    def test_database_diagnostics_do_not_echo_malformed_sqlstate(self):
        result = database_error_summary(mssql_python.OperationalError("password=SECRET", "failure"))
        self.assertIn("SQLSTATE=unknown", result)
        self.assertNotIn("SECRET", result)

    def test_check_db_never_reads_queue_or_uploads(self):
        engine = MagicMock()
        connection = engine.connect.return_value.__enter__.return_value
        connection.execute.return_value.__enter__.return_value.scalar_one.return_value = 1
        with patch("sys.argv", ["scheduler.py", "--check-db"]), \
             patch("scheduler.Config.from_environment", return_value=self.config), \
             patch("scheduler.RotatingFileHandler"), \
             patch("scheduler.LOGGER"), \
             patch("scheduler.create_database_engine", return_value=engine), \
             patch("scheduler.requests.Session") as session, \
             patch("scheduler.process_queue") as process, \
             patch.dict("os.environ", {"LOG_FILE": str(self.path.parent / "check.log")}):
            self.assertEqual(main(), 0)
        connection.execute.assert_called_once()
        self.assertEqual(str(connection.execute.call_args.args[0]), "SELECT 1;")
        engine.connect.return_value.__exit__.assert_called_once()
        engine.dispose.assert_called_once()
        process.assert_not_called()
        session.assert_not_called()

    def test_sqlalchemy_engine_preserves_autocommit_and_session_lock_lifetime(self):
        with patch("scheduler.create_engine") as factory, patch("scheduler.event.listen") as listen:
            engine = create_database_engine(self.config)
        self.assertIs(engine, factory.return_value)
        url = factory.call_args.args[0]
        self.assertEqual(url.drivername, "mssql+mssqlpython")
        options = factory.call_args.kwargs
        self.assertEqual(options["isolation_level"], "AUTOCOMMIT")
        self.assertIs(options["poolclass"], NullPool)
        with patch("scheduler.mssql_python.connect") as connect:
            options["creator"]()
        connect.assert_called_once_with(self.config.connection_string, timeout=45)
        self.assertFalse(options["echo"])
        self.assertTrue(options["hide_parameters"])
        dbapi_connection = Mock()
        listen.call_args.args[2](dbapi_connection, Mock())
        self.assertEqual(dbapi_connection.timeout, 60)

    def test_sqlalchemy_wrapped_error_uses_original_sqlstate(self):
        original = mssql_python.OperationalError("driver error", "Login rejected password=SECRET", sqlstate="28000")
        error = OperationalError("sensitive SQL", {"password": "SECRET"}, original)
        summary = database_error_summary(error)
        self.assertIn("SQLSTATE=28000", summary)
        self.assertIn("SQL login rejected", summary)
        self.assertNotIn("SECRET", summary)
        self.assertNotIn("sensitive SQL", summary)

    def test_session_lock_result_is_read_through_sqlalchemy(self):
        connection = MagicMock()
        result = connection.execute.return_value.__enter__.return_value
        for lock_result, expected in ((0, True), (1, True), (-1, False)):
            with self.subTest(lock_result=lock_result):
                result.scalar_one.return_value = lock_result
                self.assertEqual(QueueStore(connection, self.config).acquire_lock(), expected)
        result.scalar_one.return_value = -2
        with self.assertRaises(RuntimeError):
            QueueStore(connection, self.config).acquire_lock()
        self.assertIn("@LockOwner = 'Session'", str(connection.execute.call_args.args[0]))

    def test_empty_claim_returns_none_through_sqlalchemy(self):
        connection = MagicMock()
        connection.execute.return_value.__enter__.return_value.fetchone.return_value = None
        self.assertIsNone(QueueStore(connection, self.config).claim())

    def test_sqlalchemy_compiles_queue_parameters_for_sql_server(self):
        connection = MagicMock()
        result = connection.execute.return_value.__enter__.return_value
        result.fetchone.return_value = None
        store = QueueStore(connection, self.config)
        store.claim()
        compiled = connection.execute.call_args.args[0].compile(dialect=dialect(paramstyle="qmark"))
        self.assertEqual(compiled.positiontup, ["pending_status", "max_attempts"])
        self.assertIn("WHERE status = ? AND retry_count < ?", str(compiled))
        result.scalar_one.return_value = 1
        store.finish(self.item, Outcome("Complete"))
        compiled = connection.execute.call_args.args[0].compile(dialect=dialect(paramstyle="qmark"))
        self.assertEqual(compiled.positiontup,
                         ["status", "error", "status", "status", "status", "retry_seconds", "queue_id"])

    def test_actual_sqlalchemy_engine_construction_does_not_connect(self):
        with patch("scheduler.mssql_python.connect") as connect:
            engine = create_database_engine(self.config)
            try:
                self.assertIsInstance(engine.pool, NullPool)
                self.assertEqual(engine.url.drivername, "mssql+mssqlpython")
            finally:
                engine.dispose()
        connect.assert_not_called()

    def test_missing_secret_variables_fail_without_reading_dotenv(self):
        for missing in ("DB_USER", "DB_PASSWORD", "CERT_PASSWORD"):
            variables = {"DB_USER": "user", "DB_PASSWORD": "password", "CERT_PASSWORD": "certificate"}
            del variables[missing]
            with self.subTest(missing=missing), patch.dict("os.environ", variables, clear=True):
                with patch.object(Path, "open", side_effect=AssertionError("Must not read a config file")):
                    with self.assertRaisesRegex(KeyError, missing):
                        Config.from_environment()


if __name__ == "__main__":
    unittest.main()
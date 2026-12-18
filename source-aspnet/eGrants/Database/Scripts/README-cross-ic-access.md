# Cross-IC access SQL release

Use the consolidated scripts in `Release`:

- `Release/roll-in.sql` applies the six core document/search/URL procedures and functions, followed by the NCI-admin Access Control procedure.
- `Release/rollback.sql` restores the Access Control procedure first, then restores the six core objects.

Run the roll-in once against the intended `EIM` environment after reviewing the script and taking the required database backup. Smoke-test FOIA read-only access, non-NCI PD read-only access, and non-NCI specialist upload/update/read. Run the backout only when reverting the complete release.

The prior split SQL entry points have been retired to avoid applying overlapping release definitions. Environment branches in `fn_get_doc_url` are aligned with the SQL Server names in the application environment configuration.

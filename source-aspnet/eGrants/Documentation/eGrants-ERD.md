# eGrants entity relationship diagrams

These diagrams show the core eGrants data model: grants and documents, funding and institutional files, access, and the eRA push queue. All entities shown are `dbo` tables. Only selected columns are shown; this is **not a complete physical schema** of the EIM database. Reporting, integrations, archival, and other subsystems are outside this diagram's scope.

The diagrams were checked against development database catalog metadata on 2026-12-17 and the repository sources listed below. Other environments may have different schema versions. No application data was queried.

## Notation

- `PK` marks a catalog primary-key column; `FK` marks a catalog foreign-key column. Composite keys have multiple `PK` columns.
- Solid lines represent foreign-key constraints found in the development database. The category links to `categories_ic` and `categories_subcat_lookup` are enabled but **untrusted**: existing data has not been validated by SQL Server.
- Dashed lines represent logical associations evidenced by joins or queue processing, **not** database-enforced foreign keys. The `0..1` parent endpoint on these lines reflects that a matching row is not guaranteed by a constraint. Child multiplicities show the intended one-to-many use, not a guarantee of matching or unique data.
- Entity attributes without `PK` or `FK` may still participate in logical associations. The diagrams are not a substitute for inspecting constraints, indexes, nullability, or all columns in the target database.

## Grants and documents

```mermaid
erDiagram
	grants {
		int grant_id PK
		char admin_phs_org_code
		int serial_num
	}
	appls {
		int appl_id PK
		int grant_id
		int external_org_id
		int person_id
	}
	documents {
		int document_id PK
		int appl_id
		smallint category_id
		smallint profile_id
		int parent_id
		varchar sub_category_name
		varchar url
	}
	attachments {
		int attachment_id
		int document_id
		varchar file_name
	}
	categories {
		smallint category_id PK
		varchar category_name
	}
	categories_ic {
		smallint category_id PK, FK
		varchar ic PK
	}
	categories_subcat_lookup {
		int id PK
		smallint parent_category_id FK
		int created_by_person_id FK
		varchar sub_category_name
	}
	profiles {
		smallint profile_id PK
		varchar profile
	}
	people {
		int person_id PK
		varchar userid
	}

	grants o|..o{ appls : "grant_id - logical"
	appls o|..o{ documents : "appl_id - logical"
	categories o|..o{ documents : "category_id - logical"
	profiles o|..o{ documents : "profile_id - logical"
	documents o|..o{ attachments : "document_id - logical"
	categories ||--o{ categories_ic : "category_id - FK untrusted"
	categories ||--o{ categories_subcat_lookup : "parent_category_id - FK untrusted"
	people ||--o{ categories_subcat_lookup : "created_by_person_id - FK"
```

`dbo.egrants` is a **view**, not the base documents table. It joins documents to applications, grants, categories, profiles and people and excludes disabled documents. `attachments.attachment_id` is not marked as a primary key because the development catalog does not declare one. The diagram does not assert that `documents.parent_id`, `appls.person_id`, or `appls.external_org_id` reference any particular table.

## Funding and institutional files

```mermaid
erDiagram
	grants {
		int grant_id PK
	}
	appls {
		int appl_id PK
		int grant_id
	}
	funding_documents {
		int document_id PK
		smallint category_id
		varchar sub_category
		int document_fy
	}
	funding_categories {
		smallint category_id PK
		smallint parent_id
		varchar category_name
	}
	funding_appls {
		int document_id PK
		int appl_id PK
		smalldatetime disabled_date
	}
	Org_Master {
		int org_id PK
		varchar Org_name
	}
	Org_Categories {
		int doctype_id PK
		varchar doctype_name
	}
	Org_Document {
		int document_id PK
		int org_id
		int doctype_id
		varchar url
	}

	grants o|..o{ appls : "grant_id - logical"
	appls o|..o{ funding_appls : "appl_id - logical"
	funding_documents o|..o{ funding_appls : "document_id - logical"
	funding_categories o|..o{ funding_documents : "category_id - logical"
	funding_categories o|..o{ funding_categories : "parent_id - logical"
	Org_Master o|..o{ Org_Document : "org_id - logical"
	Org_Categories o|..o{ Org_Document : "doctype_id - logical"
```

`funding_appls` links funding documents to applications and can represent multiple applications per document. Institutional documents are associated with organizations and their own categories; no application relationship is asserted here. These are separate document types from `dbo.documents` and are not currently wired to the eRA push queue.

## Access and eRA queue

```mermaid
erDiagram
	egrants_people {
		int person_id PK
		varchar userid
	}
	egrants_role {
		smallint position_id PK
	}
	egrants_application_type {
		varchar application_type PK
	}
	egrants_access {
		int access_id PK
		int person_id FK
		smallint position_id FK
		varchar application_type FK
	}
	categories {
		smallint category_id PK
	}
	documents {
		int document_id PK
	}
	appls {
		int appl_id PK
	}
	egrants_era_doctype_mapping {
		int mapping_id PK
		int category_id
		nvarchar sub_category
		varchar era_doctype_code
		bit is_active
	}
	egrants_era_push_queue {
		bigint queue_id PK
		int document_id
		int appl_id
		int category_id
		varchar era_doctype_code
		nvarchar file_name
		nvarchar file_path
		varchar status
	}
	egrants_era_push_audit {
		bigint audit_id PK
		bigint queue_id
		varchar event_type
		nvarchar queue_snapshot
	}

	egrants_people ||--o{ egrants_access : "person_id - FK untrusted"
	egrants_role ||--o{ egrants_access : "position_id - FK"
	egrants_application_type ||--o{ egrants_access : "application_type - FK"
	categories o|..o{ egrants_era_doctype_mapping : "category_id - logical"
	documents o|..o{ egrants_era_push_queue : "document_id - logical"
	appls o|..o{ egrants_era_push_queue : "appl_id - logical"
	categories o|..o{ egrants_era_push_queue : "category_id - logical"
	egrants_era_push_queue o|..o{ egrants_era_push_audit : "queue_id - logical"
```

The `egrants_access.person_id` foreign key is enabled but untrusted. The eRA mapping is selected by category and subcategory; the queue stores a doctype snapshot rather than a mapping ID, so no queue-to-mapping foreign-key relationship is implied. Queue `file_path` contains the configured retrieval URL for newly queued grant-document uploads; legacy rows may contain another path or be null. The scheduled sender is not implemented, and the web application's in-process sender is disabled.

## Sources and verification

- [eGrants view definition](../../../source-sqlscripts/1.0.2.5/04_eGrants-519_update_eGrants_view_for_rppr_reminders.sql): core document joins and disabled-document filtering.
- [Application view definition](../../../source-sqlscripts/1.0.2.2/14_eGrants432_in_373_include_raw_doc_count_vw_appls%20.sql): grant/application join.
- Development database catalog (`sys.tables`, `sys.columns`, `sys.indexes`, and `sys.foreign_keys`) and the definitions of `dbo.vw_funding`, `dbo.vw_funding_docs`, and `dbo.vw_org_document`: keys, constraints, and funding and institutional joins.
- [Institutional files repository](../Repositories/InstitutionalFilesRepository.cs): organization and institutional-document workflows.
- [eRA queue schema](../Database/Scripts/eGrants-1401_create_era_grant_folder_push_backend.sql), [queue upgrade](../Database/Scripts/eGrants-1401_add_queued_upload_snapshot.sql), and [queue service](../Services/EraGrantFolderPushService.cs): queue metadata and application-managed associations.

The catalog contained 278 tables and 48 foreign-key constraints when inspected. Many core relationships are implemented in queries rather than declared as foreign keys; these diagrams intentionally do not infer constraints or guarantee data integrity from column names alone.

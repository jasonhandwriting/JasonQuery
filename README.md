# JasonQuery

**JasonQuery can do more than you think.**

JasonQuery is a Windows x64 desktop database query and management tool for **Oracle**, **PostgreSQL**, **SQL Server**, and **MySQL**.

Developed continuously by a single maintainer since 2018, JasonQuery combines a practical SQL-centered desktop workflow with multi-database support, schema browsing, history, formatting, update integrity, local data protection, diagnostics, and a growing regression-test baseline.

[Website](https://jasonquery.org/) · [GitHub Releases](https://github.com/jasonhandwriting/JasonQuery/releases) · [Changelog](CHANGELOG.md) · [Build from source](BUILD.md) · [Contributing](CONTRIBUTING.md)

[![Repository Guard](https://github.com/jasonhandwriting/JasonQuery/actions/workflows/repository-guard.yml/badge.svg)](https://github.com/jasonhandwriting/JasonQuery/actions/workflows/repository-guard.yml)
[![Secret Scan](https://github.com/jasonhandwriting/JasonQuery/actions/workflows/secret-scan.yml/badge.svg)](https://github.com/jasonhandwriting/JasonQuery/actions/workflows/secret-scan.yml)

## Quick start

1. Download `JasonQuery64.zip` from [GitHub Releases](https://github.com/jasonhandwriting/JasonQuery/releases) or the [JasonQuery website](https://jasonquery.org/).
2. Extract the ZIP to a local folder.
3. Run `JasonQuery.exe`.
4. Create a connection for Oracle, PostgreSQL, SQL Server, or MySQL and start querying.

JasonQuery requires **Windows x64** and **.NET Framework 4.8**. The qualified source-build environment is documented separately in [BUILD.md](BUILD.md).

## See JasonQuery in action

The examples below highlight JasonQuery's desktop workflow together with selected editor, safety, and transparency features.

### Full application overview

![JasonQuery main window showing Schema Browser, SQL editor, and query results](docs/images/readme/readme-overview.png)

JasonQuery keeps schema navigation, SQL editing, execution feedback, and result inspection in one Windows desktop workflow.

### AutoComplete — database-aware assistance you can inspect

![JasonQuery AutoComplete suggesting database objects while a SQL statement is being written](docs/images/readme/readme-autocomplete.gif)

JasonQuery's database-aware AutoComplete helps reduce manual typing while you build SQL statements, including longer queries that reference multiple database objects.

The SQL that JasonQuery issues to the connected database for AutoComplete can be reviewed in **SQL History**, so the database interaction behind the feature remains visible and can also be inspected when troubleshooting unexpected results.

### AutoReplace — turn short keywords into reusable SQL

![JasonQuery AutoReplace expanding a configured SQL shortcut after the Space key is pressed](docs/images/readme/readme-autoreplace.gif)

AutoReplace expands configured keywords into longer SQL snippets or templates. Type a configured keyword and press **Space** to trigger the replacement.

This makes frequently used SQL patterns faster to enter without repeatedly typing the same text, from short clauses to multi-line query fragments.

### Safety and transparency

#### Pending-transaction reminder

![JasonQuery pending-transaction reminder](docs/images/readme/readme-transaction-reminder.png)

JasonQuery keeps Commit/Rollback decisions explicit. When a transaction remains pending, the application periodically reminds the user instead of silently committing database changes.

#### SQL History — see what was sent to the database

![JasonQuery SQL History showing user-executed SQL and SQL issued by AutoComplete](docs/images/readme/readme-sql-history.gif)

SQL History keeps executed SQL visible and also exposes SQL issued by JasonQuery for supported internal workflows such as AutoComplete.

This makes it easier to see what was sent to the database and to inspect the SQL behind a feature when troubleshooting unexpected results or database activity.

## What JasonQuery provides

JasonQuery is built for day-to-day database work where direct SQL access, clear feedback, and compatibility matter.

Highlights include:

- one Windows desktop application for Oracle, PostgreSQL, SQL Server, and MySQL;
- a SQL editor with AutoComplete, syntax-aware workflows, file handling, and configurable formatting;
- SQL formatting through Hogimn SQL Formatter and Microsoft SQL ScriptDOM where applicable;
- schema browsing and database-object scripting;
- connection management, import/export, and per-connection SQL History;
- SQL History retention controls;
- structured runtime diagnostics for troubleshooting and performance analysis;
- localized English, Traditional Chinese, and Simplified Chinese UI/messages;
- a transactional update workflow with package size/SHA-256 verification, safe ZIP extraction, verified backup, rollback, and protected user-data paths;
- enterprise/offline update support through the Company Update Folder workflow; and
- protected local application data with explicit migration and disaster-recovery behavior.

JasonQuery is intentionally conservative around database transactions, upgrades, internal storage, and long-lived user data. Changes in those areas are expected to preserve compatibility or provide an explicit, qualified migration path.

## Why JasonQuery

JasonQuery is designed around a few deliberate operating principles:

- **Source transparency** — JasonQuery-owned source is publicly available, while proprietary and separately licensed build dependencies remain clearly separated from the repository.
- **Deliberate transaction control** — Commit/Rollback decisions remain explicit, and pending transactions can be surfaced through periodic reminders instead of being hidden behind an automatic commit policy.
- **Inspectable database activity** — SQL History exposes database SQL from supported JasonQuery workflows, including AutoComplete, so database interaction can be inspected when troubleshooting.
- **Conservative database safety** — transaction, locking, migration, recovery, updater, and internal-storage behavior are treated as explicit compatibility and qualification boundaries.
## Supported database platforms

All four supported databases provide SQL editing and execution, AutoComplete, schema/metadata workflows, SQL History, formatting, diagnostics, and transaction controls. Database-specific handling is implemented and qualified separately where SQL dialects or server behavior differ.

| Database | Database-specific handling |
| --- | --- |
| **Oracle** | Oracle schema objects, PL/SQL-oriented editing, Oracle-specific syntax and error handling, and transaction/locking workflows. |
| **PostgreSQL** | Schema-aware metadata, PostgreSQL-specific syntax including dollar-quoted strings, diagnostics, and transaction/locking workflows. |
| **SQL Server** | T-SQL metadata and syntax, Microsoft SQL ScriptDOM formatting option, SQL Server-specific diagnostics, and locking-hint handling. |
| **MySQL** | MySQL metadata and SQL syntax, backtick-quoted identifiers and comment handling, diagnostics, and transaction workflows. |

Support describes selected qualified JasonQuery workflows, not every feature or version of each database server. Provider compatibility alone does not imply that additional database products are officially supported.

## Project scope and maintainer expectations

JasonQuery is currently maintained by a single developer.

- **Platform:** Windows x64 only. Cross-platform support is not planned.
- **Databases:** Oracle, PostgreSQL, SQL Server, and MySQL are the supported external database platforms. SQLite is the only additional database platform that may be considered in the future; this is not a committed roadmap item. Additional external database platforms are not currently planned.
- **Issues and pull requests:** reviewed on a best-effort basis. Responses may take time, and not every request or proposed change can be accepted or implemented.

For contributor workflow and validation expectations, see [CONTRIBUTING.md](CONTRIBUTING.md).
## Download and releases

Official binary releases are published through:

- [JasonQuery website](https://jasonquery.org/)
- [GitHub Releases](https://github.com/jasonhandwriting/JasonQuery/releases)

The normal production package is `JasonQuery64.zip`.

Production releases may also provide a Company Update package for IT administrators who distribute updates through an internal folder or UNC path.

JasonQuery requires **Windows x64** and **.NET Framework 4.8**. There is no supported x86 build.

Release notes and release-package SHA-256 values are published with the corresponding release. See [CHANGELOG.md](CHANGELOG.md) for repository release history from v0.94 onward.

## SQL editor and query workflow

The SQL editor is a central part of JasonQuery.

Current functionality includes database-aware AutoComplete, configurable SQL formatting, multiple SQL files/tabs, query execution, SQL History, and database-specific behavior for the four supported platforms.

Formatter behavior is designed to preserve SQL meaning rather than simply reflow text. Regression coverage includes cases involving nested queries, function arguments, `IN` lists, window functions, comments, string literals, and quoted identifiers.

Query and transaction behavior is also tested separately from presentation features so that cancellation, timeout, locking, and pending-transaction states can be handled deliberately.

## Schema Browser

Schema Browser provides object-oriented navigation and scripting around connected databases.

To reduce unnecessary work, content such as SQL panes, object structure, view rows, and table rows can be loaded lazily when the corresponding tab is opened instead of automatically querying every available view when an object is selected.

Provider-specific metadata and schema behavior is qualified against real Oracle, PostgreSQL, SQL Server, and MySQL test environments.

## Secure local data

JasonQuery stores its own application data separately from the Oracle, PostgreSQL, SQL Server, and MySQL databases to which it connects.

Current `JasonQuery.db` storage uses **Storage V2**, a SQLCipher 4-compatible format accessed through an isolated Modern SQLite Runtime.

Important properties of this design include:

- a separately generated logical database key;
- Windows Protected and Custom Password protection modes;
- saved connection credentials protected by the secured `JasonQuery.db`;
- explicit persisted storage-format routing;
- fail-closed behavior for unknown storage versions;
- isolated Legacy Storage V1 and Modern Storage V2 runtime responsibilities;
- explicit Storage V1 → V2 migration for supported historical databases; and
- a Recovery Key for Windows Protected mode to support disaster recovery when the original Windows profile/DPAPI environment is no longer available.

Migration and recovery preserve the existing logical database identity instead of silently replacing it with unrelated new credentials.

For the current architecture, trust boundaries, and migration model, see [ARCHITECTURE.md](ARCHITECTURE.md).

## Updates and release integrity

JasonQuery's update process verifies release metadata and package integrity before modifying application files.

The update workflow includes:

- structured `jasonquery-update.json` metadata;
- Production and Test release channels;
- expected package size and SHA-256 verification;
- safe ZIP extraction;
- rejection of traversal, absolute paths, symbolic links, duplicate paths, unsafe Windows names, and protected user-data paths;
- verified backup before installation;
- transactional file replacement;
- verified rollback after failure; and
- retention of recent verified backups.

The separate `Updater` executable performs the file-system mutation side of an update so the running main application is not required to overwrite itself.

## Source availability

JasonQuery-owned source is licensed under the [MIT License](LICENSE.md).

The public repository intentionally does **not** contain every binary required for a full build. Some dependencies are proprietary, separately licensed, private, or locally qualified and therefore remain outside source control.

**Source and build commitment:** The repository provides JasonQuery-owned source for inspection, auditing, and contributions, together with documented release-provenance verification practices. It does **not** provide a self-contained, dependency-inclusive community build or guarantee that an independent build is identical to the official release. Independent builds remain possible when users obtain compatible `.local` dependencies under appropriate licenses and follow [BUILD.md](BUILD.md). Official releases are qualified in the maintainer's trusted Windows environment.

Important examples include:

- MESCIUS ComponentOne WinForms;
- Devart .NET Framework database providers;
- the private JasonQuery `IconLibrary` assembly; and
- qualified local SQLite / SQLCipher runtime binaries.

The JasonQuery MIT License does not grant rights to those third-party or proprietary components.

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for attribution and licensing boundaries.

## Build from source

A fresh clone requires local dependency setup before the solution can be rebuilt.

Supported development baseline:

```text
Windows x64
Visual Studio 2022
.NET Framework 4.8
C# 8.0
Debug | x64
Release | x64
```

The repository uses a documented `.local` dependency boundary for private/licensed inputs and qualified SQLite/SQLCipher runtime files.

Do not work around missing dependencies by committing vendor DLLs, private assets, activation material, or arbitrary binaries into tracked repository paths.

For the complete fresh-clone procedure, use [BUILD.md](BUILD.md).

## Testing and qualification

JasonQuery separates deterministic regression coverage from real-database integration tests.

| Test project | Purpose |
| --- | --- |
| `JasonLibrary.Tests` | Shared-library and update-related regression coverage |
| `JasonQuery.Tests` | Main application/core regression, security, migration, recovery, formatting, query, and failure-path coverage |
| `JasonQuery.IntegrationTests` | Real Oracle, PostgreSQL, SQL Server, and MySQL behavior |

The normal unit/regression suites do not require real external databases.

Integration tests require dedicated mutable database environments and are intentionally kept separate from production databases.

Security-, migration-, recovery-, updater-, release-, transaction-, and locking-sensitive changes may require additional negative-path or manual qualification beyond the normal automated test gate.

See [Tests/README.md](Tests/README.md) and [CONTRIBUTING.md](CONTRIBUTING.md).

## Maintainer automation

GitHub-hosted automation protects the public repository without pretending to replace the trusted Windows release environment.

Current automation includes:

- **Repository Guard** — repository structure, private/generated file guards, solution/configuration contracts, whitespace/line-ending checks, and automation policy;
- **Secret Scan** — Gitleaks scanning for pull requests, pushes, scheduled history checks, and manual runs;
- **Public Endpoint Monitor** — official website/TLS/update-metadata/download endpoint checks. Manual runs are always available; scheduled runs execute only when the repository variable `PUBLIC_ENDPOINT_MONITOR_ENABLED` is set to `true`;
- **Dependabot** — dependency maintenance; and
- **Draft Release** — manual preparation of a GitHub draft release from an already qualified production ZIP and SHA-256.

The full application build is not performed on GitHub-hosted runners because required licensed/private build inputs are intentionally absent from the repository.

Official release qualification remains a trusted Windows workflow that includes the applicable rebuild, tests, database checks, packaging validation, and manual smoke verification.

## Project architecture

The current solution contains eleven projects covering the main application, shared library code, vendored UI/editor components, tests, updater behavior, legacy migration, modern migration, and the isolated Modern SQLCipher runtime.

Major design boundaries include:

- external database providers vs. internal `JasonQuery.db`;
- application behavior vs. reusable `JasonLibrary` code;
- deterministic tests vs. real-database integration tests;
- Legacy Storage V1 vs. Modern Storage V2 runtimes;
- migration processes vs. normal startup/open behavior; and
- the running application vs. the separate updater process.

See [ARCHITECTURE.md](ARCHITECTURE.md) for the complete project map and architectural invariants.

## Project history

JasonQuery has been developed continuously by a single maintainer since 2018.

The current repository changelog begins at v0.94. Earlier versions v0.27 through v0.93 were documented through historical JasonQuery Release Notes rather than the present `CHANGELOG.md`.

[EVOLUTION.md](EVOLUTION.md) explains the project's longer development history and the transition from years of private development to the current public repository.

## AI-assisted development

JasonQuery is maintained by a single developer. Some recent refactoring, regression tests, automation scripts, and documentation have been developed with AI assistance. Architecture decisions, change acceptance, verification requirements, and official releases remain under maintainer control. AI-assisted changes are subject to the same applicable review, testing, licensing, and security requirements as other changes.

Maintainer-authored pull requests are also used for change management and qualification; a large pull-request count does not indicate an equivalent number of external contributors.

## Documentation

| Document | Purpose |
| --- | --- |
| [CHANGELOG.md](CHANGELOG.md) | Release-level changes from v0.94 onward |
| [EVOLUTION.md](EVOLUTION.md) | Project history and major evolution milestones |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Current architecture, runtime boundaries, projects, and invariants |
| [Shared Left Workspace](docs/architecture/shared-left-workspace.md) | F6–F9 ownership, metadata publication, navigation, and transaction safety |
| [PHILOSOPHY.md](PHILOSOPHY.md) | Engineering rationale behind JasonQuery's durable design choices |
| [BUILD.md](BUILD.md) | Fresh-clone build environment and local dependency setup |
| [FAQ.md](FAQ.md) | Frequently asked questions about use, releases, local data, builds, and reporting |
| [Tests/README.md](Tests/README.md) | Test organization, execution, and safety rules |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Contribution workflow and validation expectations |
| [SECURITY.md](SECURITY.md) | Vulnerability reporting and security policy |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Third-party attribution and redistribution boundaries |
| [LICENSE.md](LICENSE.md) | MIT license for JasonQuery-owned source |

## Contributing

Contributions are welcome when they preserve the documented build, compatibility, security, and architecture boundaries.

JasonQuery is maintained by a single developer, so issue and pull-request review is handled on a best-effort basis and may take time.

Before opening a pull request:

1. read [CONTRIBUTING.md](CONTRIBUTING.md);
2. prepare the supported build environment from [BUILD.md](BUILD.md);
3. keep the change focused;
4. run the validation appropriate to the change; and
5. make sure no private/licensed binaries, credentials, production databases, recovery keys, or other sensitive material are included.

Bug reports and feature requests use the repository Issue Forms.

Security vulnerabilities should **not** be reported through a public issue. Use GitHub Private Vulnerability Reporting as described in [SECURITY.md](SECURITY.md).

## License

JasonQuery-owned source and materials are licensed under the [MIT License](LICENSE.md).

Third-party components and proprietary build dependencies remain subject to their own licenses and terms. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

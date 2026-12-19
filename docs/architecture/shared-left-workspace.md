# Shared Left Workspace

This document describes the shared F6–F9 workspace introduced and qualified for JasonQuery v0.98, including the retirement of the legacy schema-navigation surfaces. It complements the [system architecture](../../ARCHITECTURE.md) rather than replacing it. The focus is the current ownership model, data-publication contracts, and safety boundaries, not a chronological account of every implementation phase.

The migration covers [PR #90](https://github.com/jasonhandwriting/JasonQuery/pull/90) through [PR #116](https://github.com/jasonhandwriting/JasonQuery/pull/116). The documented baseline is the merged PR #116. The left workspace is a single presentation surface; it is not a second database connection, a second editor model, or a general-purpose event bus.

## 1. Workspace ownership

`MainForm` owns the shared splitter and docking tabs, their visibility, appearance, current context, and lifecycle. It also owns the shared F6–F9 keyboard routing through a message filter that is registered and removed with the form. Unmodified function keys are consumed within the focused MainForm workspace, including when a page is unavailable; the filter does not redirect modified shortcuts or input belonging to another window or modal dialog.

The right-hand workspace remains a collection of independently identified tabs containing QueryForm, SchemaBrowserForm, and other supported forms. The selected right-hand tab determines which operations can be delivered. Selecting a left-hand page or another right-hand tab is not, by itself, a request for a new shared metadata load.

```mermaid
flowchart TD
    Host["MainForm: shared host and shortcut routing"]
    F6["F6 Auto Replace"]
    F7["F7 Schema Explorer"]
    F8["F8 Tab List"]
    F9["F9 SQL Navigator"]
    Query["QueryForm: editor and execution"]
    Browser["SchemaBrowserForm: object detail and data editing"]
    Metadata["Provider metadata and verified database operations"]
    Host --> F6
    Host --> F7
    Host --> F8
    Host --> F9
    F6 -->|"Published rules"| Query
    F8 -->|"Activate by tab identity"| Host
    Query -->|"Editor snapshot"| F9
    F9 -->|"Revalidated navigation"| Query
    Metadata -->|"Completed load"| F7
    F7 -->|"Qualified selection and commands"| Query
    F7 -->|"Qualified selection and navigation"| Browser
    Query -->|"Verified completion"| Host
    Browser -->|"Verified completion"| Host
```

The diagram shows responsibilities and publication directions, not exact provider call stacks. Remote actions remain behind the existing provider and form-specific validation boundaries.

[LeftPanelContracts.cs](../../JasonQuery/UI/LeftPanel/LeftPanelContracts.cs) defines the typed page, context, and receiver contracts. Availability is derived from the logical connection, configured feature flags, schema readiness, open tabs, and the active editor's SQL list. UI availability is not remote execution authorization.

## 2. Data sources, snapshots, and publication

The four pages deliberately have different state and lifetime requirements.

| Page | Authoritative source | Publication / view | Consumer |
| --- | --- | --- | --- |
| F6 — Auto Replace | Permanent Auto Replace configuration and MainForm's editable working table | Read-only, case-insensitive rule map derived from accepted table edits | QueryForm's Space-key Auto Replace path |
| F7 — Schema Explorer | Provider metadata loaded through `DatabaseSqlExecutor` | An independent `SharedSchemaMetadataSnapshot` associated with the current logical connection revision and database scope | MainForm grid, typed receivers, and qualified object commands; editors consume published metadata for AutoComplete and keywords |
| F8 — Tab List | Current MainForm tab list (`MyGlobal.dtTabList`) | Independent read-only table of titles and tab identities | MainForm tab activation |
| F9 — SQL Navigator | The active QueryForm's SQL navigator working table and the editor text from which it was built | A copied `SharedSqlNavigatorSnapshot`, tied to its source publication, editor text, and tab identity | The active QueryForm's statement navigation |

### F6 — Auto Replace

One `SharedAutoReplaceState` belongs to MainForm for its lifetime. The permanent rules are loaded from the settings already retrieved by MainForm, not queried per editor or per tab change. The working table supports temporary edits; publishing those edits does not make the temporary rules permanent. An unchanged permanent source preserves the current working table.

Only values in the current DataRow version enter the published map, not proposed values from an unfinished grid edit. Blank or incomplete rules are excluded, and the last valid row wins for duplicate case-insensitive keywords. A disabled feature exposes an empty map. QueryForm obtains the latest map through its injected provider at the time of its own Auto Replace trigger; it does not maintain a parallel copy.

### F7 — Schema Explorer

The snapshot owns a copy of the metadata table. Filtering, grouping and display-column transformations belong to that copy, not the authoritative `DatabaseSqlExecutor.dtSchema`. Provider-specific raw identity fields are retained when available; hiding a field from the grid must not destroy the information needed for later qualification. Filtering and focus restoration operate on the view; neither supplies a new database credential or execution receipt.

The logical connection revision and database scope determine whether a snapshot can be displayed. An ordinary physical Reader disconnect does not end the logical workspace. Oracle additionally carries verified session provenance for its qualified paths; a cached display row is not proof that a live physical connection is still authorized.

### F8 — Tab List

MainForm rebuilds the read-only list from the current tab collection. The visible title is presentation only; navigation uses the existing `AccessibleDescription` identity and looks it up in the current tabs using ordinal comparison. Renaming a tab or sharing a title with another tab must not redirect navigation to the wrong form. A removed or unresolvable identity is not replaced by a guessed match.

### F9 — SQL Navigator

QueryForm builds its own SQL navigation table from the editor text, using the existing SQL block extraction behavior. A refresh notification identifies the source QueryForm, but carries no navigation authority. MainForm only accepts a publication from the selected QueryForm and binds an independent copy containing `Type`, `Sql`, and the hidden one-based `Position`.

The view can filter and format the displayed SQL without changing the full SQL or stored position. Navigation resolves the displayed row's position, not its ordinal in the unfiltered table. Before moving the caret, the receiving QueryForm revalidates the active identity, current source table, current editor text, position, and editor readiness. A stale publication must not navigate. F9 is unavailable for non-QueryForm targets and is cleared when its snapshot cannot be used.

## 3. Form responsibilities and typed dispatch

### MainForm

- Owns the shared panels, workspace tab identities, availability, and shortcut routing.
- Coordinates F7 metadata refresh, publication, scope invalidation, and focus synchronization.
- Resolves the selected F7 row and transfers portable object semantics to the active receiver.
- Creates targeted SchemaBrowserForm tabs and coordinates database switching and transaction-completion notifications.
- Owns the outer application-close decision and shared UI resource disposal.

### QueryForm

- Owns its SQL editor, editor-content and file state, query execution, SQL results, local SQL navigation data, and editor settings.
- Applies the published Auto Replace map when its editor processes Space; consumes published schema metadata without another query for each editor.
- Receives allowed F7 paste actions in its editable editor and handles explicit Commit/Rollback through the existing verified transaction path.

### SchemaBrowserForm

- Owns the currently selected object, object-detail and SQL panes, lazy loading, table data, local editing state, and provider-specific data operations.
- Does not own a separate schema-navigation tree. New SchemaBrowserForm instances use the MDI workspace, and multiple instances may coexist.
- Accepts portable F7 selections only when they are compatible with its provider and its current local state permits navigation. It does not interrupt an active load or silently discard local edits.
- Treats selection of the same qualified object as an already-satisfied navigation request rather than unconditionally reloading it.

MainForm resolves selection through the current grid and [SchemaExplorerSelectionResolver](../../JasonQuery/Core/SchemaExplorer/Selection/SchemaExplorerSelectionResolver.cs). The dispatch bridge copies semantic fields into a portable selection, removing source-grid row and group positions, and checks the receiving form's kind and active tab identity. A row number, tab title, or visually similar object name is not a cross-form identity.

F7 double-click and Enter can paste allowed names into QueryForm or navigate a SchemaBrowserForm; a valid left-click gesture can navigate a Browser object group. Right-click is for the context menu, not implicit navigation. Other form types are eligible only for their expressly allowed commands; double-click and Enter do not automatically paste into them. Explicit Copy/Paste Name, Paste SELECT, Generate SQL, read-only object commands and DDL entries are subject to their target-specific policies. Generated or pasted SQL is text, not an instruction to execute it.

## 4. Metadata refresh lifecycle

### Completed loads and publication

Startup and manual F7 Refresh share the existing provider-dispatch and publication path. The four provider loaders remain responsible for retrieving schema information; MainForm coordinates binding and publication. An unselected database (where applicable) does not qualify database-scoped metadata. Switching tabs or opening a Browser from the current qualified selection is not another global metadata-load request.

A metadata reload checks logical connection revision and scope before and after provider work. A successful, scoped publication updates F7 and makes the published metadata available to the relevant editors. The editor rebind path updates keywords and AutoComplete from the completed data rather than reloading the entire schema per editor. Existing provider-specific reload notifications are still used where applicable.

If a reload fails, retain the previously valid same-scope display and restore its inputs when possible; otherwise invalidate the unusable view. Never relabel an old table as metadata from a new database. Oracle's completed-load provenance and qualified DDL receipt checks are distinct from display binding. The legacy non-Oracle loaders retain their own publication behavior; restoring a previous display on failure is not a claim of fully atomic publication for every provider.

### Transaction-related refresh

A structural DDL hint is captured before editor execution but is not completion evidence. The qualifying notification follows acknowledged execution; a refresh that depends on a transaction closing must wait for confirmed completion. Ordinary queries and data-only changes do not require a global F7 schema reload just because they finish. Oracle and MySQL DDL operations can have implicit-commit behavior; the supported paths use provider-specific result and notification semantics. PostgreSQL and SQL Server DDL that remains transaction-bound is tracked until the transaction is completed.

| Situation | Expected refresh behavior |
| --- | --- |
| Transaction-bound structural change | Mark the current scope dirty; do not publish speculative committed metadata. |
| Confirmed Commit with a pending schema refresh | Request the required reload through the existing F7 lifecycle. |
| Confirmed Rollback of transaction-bound DDL | PostgreSQL and SQL Server may retain the trusted same-scope pre-DDL snapshot without a redundant load, but only if the rollback-baseline conditions are satisfied. Otherwise use the required reload path. |
| Unknown outcome / recovery required | Do not convert uncertainty into a confirmed completion or publish transactional metadata. Remote refresh is blocked. |
| Skipped or failed required reload | Keep the dirty requirement for a later eligible attempt. |
| Successful reload | Clear the satisfied dirty requirement and consume the rollback baseline. |

The rollback optimization is not a general assumption that Rollback always restores every schema or object. The baseline is captured before the first dirty change, must still be the trusted snapshot in the same scope, and is consumed on confirmed completion even if a subsequent reload fails.

The primary implementations are [MainForm.SchemaDirtyLifecycle.cs](../../JasonQuery/UI/Forms/MainForm.SchemaDirtyLifecycle.cs), [MainForm.SharedSchemaExplorerPreview.cs](../../JasonQuery/UI/Forms/MainForm.SharedSchemaExplorerPreview.cs), and [SchemaDirtyPolicy.cs](../../JasonQuery/Core/Database/Execution/SchemaDirtyPolicy.cs).

## 5. Object identity and execution-time validation

Distinguish three levels of authority:

1. **Display and selection:** a logically valid, scoped snapshot allows supported cached operations, such as copying an allowed name. It does not authorize remote DDL or a table write.
2. **Form and command intent:** a qualified selection identifies the intended object and operation. Command invocation revalidates the menu context, active receiver, scope and selected identity as required by the command. A SQL preview may remain available when remote execution is not eligible.
3. **Execution:** database work that requires verified identity must validate the live provider target and physical session immediately before dispatch. A reconnect is permitted only on eligible paths and requires fresh verification; it must not inherit authorization from the old connection. Guarded dispatch uses the verified connection and must not reconnect or retry a possibly dispatched DDL.

Object identity depends on provider and operation. Preserve the actual identifiers rather than comparing display captions or using a case-folded first-row match:

| Provider | Identity / verification considerations |
| --- | --- |
| Oracle | Verified session user, database and container where relevant, connection ID, authoritative row owner and raw object/column names; package specification and body are distinct Browser targets. |
| PostgreSQL | Database scope and schema-qualified object identity, raw column identifiers, and live session/target checks. A newly supplied identifier must fit the applicable byte-length limit before DDL is dispatched. |
| SQL Server | Current database, schema, object name/type and Object ID where required; validated current connection. Browser data editing additionally depends on its verified loaded-target state. |
| MySQL | Database and raw object/column identity, current connection, server-version and column-definition constraints as required by the operation, including session-dependent SQL literal behavior. |

The selected identity, form intent and displayed SQL must agree with the validated operation. Oracle and the three non-Oracle providers use their respective guarded DDL paths. In particular, pending or uncertain transactions cannot be silently committed or lost to reconnect or DDL; MySQL's implicit-commit acknowledgment does not replace its live identity and SQL validation. A missing identity, changed scope, changed connection, changed SQL, or failed verification is a reason to refuse the applicable operation, not to guess a target.

Relevant code includes [OracleSchemaExplorerExecuteTimeHelper.cs](../../JasonQuery/UI/LeftPanel/OracleSchemaExplorerExecuteTimeHelper.cs), [NonOracleSchemaExplorerDdlExecuteGate.cs](../../JasonQuery/Core/Database/DdlPreview/NonOracleSchemaExplorerDdlExecuteGate.cs), and the [SchemaBrowserObjectIdentityPolicy](../../JasonQuery/Core/SchemaExplorer/Selection/SchemaBrowserObjectIdentityPolicy.cs). The exact set of supported commands and provider/version restrictions is defined by their implementation and tests, not by this overview.

## 6. Database switching

PostgreSQL, SQL Server and MySQL use the existing provider-specific database-switch paths. For SQL Server and MySQL, an editor USE command is eligible only as an independent batch and must use the same workspace protections. Database Switch is denied while a transaction is pending or recovery is required, while a participating form is busy or unsafe, or while applicable Browser transaction-completion notifications are still outstanding. Do not resolve those conditions by committing, rolling back or discarding edits on the user's behalf.

When the database change has been confirmed:

1. Keep the existing SchemaBrowserForm workspace tabs.
2. Invalidate old object selections, loaded-data and write-target state, local display data, and lazy-load state; return each Browser to the empty SQL pane without automatically selecting a same-named object.
3. Invalidate F7 metadata that no longer matches the logical scope. The target database name alone does not qualify the previous metadata table.
4. Publish the newly loaded metadata only after a successful provider load with the expected database scope and a new metadata table. If the reload fails, report that metadata is unavailable and allow an eligible Refresh later.
5. Synchronize the applicable editors from the published data.

A database-switch reset clears Browser display state, not the saved per-table filter configuration. The user may subsequently select an object in the new database.

See [MainForm.cs](../../JasonQuery/UI/Forms/MainForm.cs) for the switch guards and begin/complete publication boundary, [EditorDatabaseSwitchPolicy.cs](../../JasonQuery/Core/Database/Execution/EditorDatabaseSwitchPolicy.cs) for editor USE eligibility, and [SchemaBrowserForm.DisplaySchemaInfo.cs](../../JasonQuery/UI/Forms/SchemaBrowserForm.DisplaySchemaInfo.cs) for the Browser reset.

## 7. Transaction completion, closing, and recovery

### Verified transaction completion

Normal completion can originate from QueryForm toolbar actions, supported explicit editor COMMIT/ROLLBACK, or the MDI SchemaBrowserForm. QueryForm and Browser toolbar actions use the verified provider transaction result; explicit editor completion requires the Reader's corresponding transaction-closed evidence, not a keyword found in SQL text. A savepoint rollback is not a completed outer transaction.

The provider result distinguishes confirmed transaction outcome from later connection cleanup. A cleanup failure after confirmed completion does not undo that confirmation; a successfully closed physical connection does not by itself prove a Commit or Rollback. Failed or unverified attempts must not publish completion or clear pending state.

The existing MainForm `ValueUpdated` route handles confirmed `ExecuteCommitRollback` notifications, updates pending/button state, broadcasts completion to the relevant forms and calls the F7 transaction-refresh lifecycle once. The Browser initiator is itself a broadcast recipient; do not add a second completion route for it. Recovery reporting is distinct from completion.

### Recovery eligibility

`TransactionRecoveryState` is a process-lifetime latch driven by typed evidence of an unavailable transaction or an unknown execution outcome. A confirmed success, ordinary failure with a still-active transaction, or an unverified result is not by itself a recovery latch. Once required, later evidence, reconnect, or declined close cannot clear the latch.

When recovery is required, both explicit transaction actions and conflicting remote work are refused before dispatch; automatic disconnect and reconnection must not replace the original session. Existing Browser write receipts are invalidated without announcing completion or discarding local edits. UI button eligibility is derived from the same state, not just the pending flag or the current physical connection status.

An explicit, default-No recovery close confirmation is consent for the particular close request only. It does not resolve the transaction, authorize more remote work, or bypass local edit, file save, Save As or backup checks. Only after the applicable local checks succeed may the normal recovery-close resource release occur. Resource release is not transaction completion.

### Normal application close

The normal close entries (MainForm close command, File menu Exit, and the applicable ConnectionForm return path) reuse `TryPrepareApplicationClose` and the existing interactive close workflow; a startup exit without a loaded workspace remains simple. Transaction decisions and local file/data safety checks must still run as appropriate.

If confirmed transaction completion would require an F7 remote reload while the application is closing, defer only that reload. If the application actually closes or the close attempt throws, no replay is authorized. If a close is cancelled, consume the deferred request once and retry the existing metadata path only if the same logical scope and connection revision remain active, no pending transaction or recovery prevents work, and dirty metadata still requires reload. Skipping or failing the reload does not clear the dirty requirement. Replay is not a second transaction or a second completion notification.

### Windows session ending

Windows sign-out or shutdown is not a normal interactive Exit. The `FormClosing` path for `CloseReason.WindowsShutDown` only examines current local eligibility; it must not display interactive save/transaction prompts, start metadata work, dispatch a transaction, or process queued notifications.

An unsafe workspace (including dirty editors regardless of backup settings, busy forms, pending or unknown transactions, or in-flight operations) rejects the session-close query by setting `e.Cancel`. A clean, idle workspace may allow the close. Shared UI resources are disposed in `FormClosed`; the confirmed Windows shutdown path skips nonessential local settings writes. This policy does not promise that forced operating-system termination can always be prevented.

See [DatabaseTransactionActionResult.cs](../../JasonQuery/Core/Database/Transactions/DatabaseTransactionActionResult.cs), [DatabaseTransactionActionCoordinator.cs](../../JasonQuery/Core/Database/Transactions/DatabaseTransactionActionCoordinator.cs), [SchemaBrowserForm.TableEdit.cs](../../JasonQuery/UI/Forms/SchemaBrowserForm.TableEdit.cs), and [MainForm.cs](../../JasonQuery/UI/Forms/MainForm.cs).

## 8. Design decisions and non-goals

The following decisions are intended to survive later UI and performance work:

- **One shared UI owner, not centralized ownership of all data.** QueryForm and SchemaBrowserForm retain the state they can correctly manage. Prefer the existing explicit, typed dispatch and scoped publication over a new application-wide event bus.
- **Cached access is not authorization.** Preserve useful read-only or text-generation behavior where allowed; obtain current physical-session and target proof only where remote operations need it.
- **No automatic user transaction resolution.** Do not introduce Auto Commit or automatically Commit/Rollback to make a command, switch or close succeed. Internal provider metadata savepoint protection is distinct from automatically resolving the user's transaction.
- **No parallel legacy schema surface.** The shared F7 replaces duplicated Schema Browser navigation; preserve Browser detail/data functionality and independent MDI instances, not the old modal opening route.
- **No speculative or redundant publication.** A successful eligible load satisfies a required metadata refresh; verified rollback may instead permit reuse of the trusted baseline. Avoid redundant provider queries, especially on tab changes, confirmed safe rollback and actual exit.
- **Keep UX and source maintenance balanced.** Improve responsiveness if there is demonstrated user benefit, but do not require wholesale form restructuring, a universal snapshot abstraction, or a reduction in source-line count simply because the workspace is shared.

These are architectural constraints, not a promise that every database operation or every historical UI performance issue is covered by this refactoring.

## 9. Source and regression references

Start with these implementation areas rather than reading the entire history:

| Area | Source |
| --- | --- |
| Shared host and keyboard ownership | [MainForm.SharedLeftPanelHost.cs](../../JasonQuery/UI/Forms/MainForm.SharedLeftPanelHost.cs), [MainForm.SharedWorkspaceShortcuts.cs](../../JasonQuery/UI/Forms/MainForm.SharedWorkspaceShortcuts.cs), [MainForm.LeftPanelBridge.cs](../../JasonQuery/UI/Forms/MainForm.LeftPanelBridge.cs) |
| F6 rules and view | [SharedAutoReplaceState.cs](../../JasonQuery/UI/LeftPanel/SharedAutoReplaceState.cs), [MainForm.SharedAutoReplace.cs](../../JasonQuery/UI/Forms/MainForm.SharedAutoReplace.cs), [QueryForm.AutoReplace.cs](../../JasonQuery/UI/Forms/QueryForm.AutoReplace.cs) |
| F7 snapshot, commands and input | [SharedSchemaMetadataSnapshot.cs](../../JasonQuery/UI/LeftPanel/SharedSchemaMetadataSnapshot.cs), [MainForm.SharedSchemaExplorerGrid.cs](../../JasonQuery/UI/Forms/MainForm.SharedSchemaExplorerGrid.cs), [MainForm.SharedSchemaExplorerEvents.cs](../../JasonQuery/UI/Forms/MainForm.SharedSchemaExplorerEvents.cs), [MainForm.SharedSchemaExplorerObjectCommands.cs](../../JasonQuery/UI/Forms/MainForm.SharedSchemaExplorerObjectCommands.cs), [SchemaExplorerActionDispatchBridge.cs](../../JasonQuery/UI/LeftPanel/SchemaExplorerActionDispatchBridge.cs) |
| F8 tab identities | [WorkspaceTabNavigation.cs](../../JasonQuery/UI/LeftPanel/WorkspaceTabNavigation.cs), [MainForm.SharedTabList.cs](../../JasonQuery/UI/Forms/MainForm.SharedTabList.cs) |
| F9 publication and navigation | [SharedSqlNavigatorSnapshot.cs](../../JasonQuery/UI/LeftPanel/SharedSqlNavigatorSnapshot.cs), [MainForm.SharedSqlNavigator.cs](../../JasonQuery/UI/Forms/MainForm.SharedSqlNavigator.cs), [QueryForm.SqlNavigator.cs](../../JasonQuery/UI/Forms/QueryForm.SqlNavigator.cs) |

Representative regression contracts are defined in:

- [F6 shared rules](../../Tests/JasonQuery.Tests/UI/LeftPanel/SharedAutoReplaceStateGoldenTests.cs).
- [F7 metadata snapshots](../../Tests/JasonQuery.Tests/UI/LeftPanel/SharedSchemaMetadataSnapshotTests.cs), [selection and navigation](../../Tests/JasonQuery.Tests/UI/LeftPanel/SchemaExplorerTargetFocusGoldenTests.cs), [Oracle execute-time validation](../../Tests/JasonQuery.Tests/Core/Database/DdlPreview/OracleSchemaExplorerExecuteTimeGoldenTests.cs), and [non-Oracle execute-time validation](../../Tests/JasonQuery.Tests/Core/Database/DdlPreview/NonOracleSchemaExplorerExecuteTimeGoldenTests.cs).
- [F8 snapshots](../../Tests/JasonQuery.Tests/UI/LeftPanel/SharedTabListSnapshotGoldenTests.cs) and [F9 snapshots](../../Tests/JasonQuery.Tests/UI/LeftPanel/SharedSqlNavigatorSnapshotGoldenTests.cs).
- [Verified transaction and recovery state](../../Tests/JasonQuery.Tests/Core/Database/Transactions/DatabaseTransactionActionCoordinatorTests.cs), [transaction notification, recovery, close, and Windows session lifecycle](../../Tests/JasonQuery.Tests/UI/Forms/EditorTransactionConsistencyGoldenTests.cs), and [form/tab wiring](../../Tests/JasonQuery.Tests/UI/QueryEditor/QueryEditorTabFormTypeWiringGoldenTests.cs).

For historical design decisions, the primary merged PRs are [#90](https://github.com/jasonhandwriting/JasonQuery/pull/90) (host integration), [#91](https://github.com/jasonhandwriting/JasonQuery/pull/91) and [#93](https://github.com/jasonhandwriting/JasonQuery/pull/93) (metadata lifecycle and scope), [#95](https://github.com/jasonhandwriting/JasonQuery/pull/95), [#96](https://github.com/jasonhandwriting/JasonQuery/pull/96), [#97](https://github.com/jasonhandwriting/JasonQuery/pull/97), [#98](https://github.com/jasonhandwriting/JasonQuery/pull/98), [#99](https://github.com/jasonhandwriting/JasonQuery/pull/99) (qualified DDL and editor lifecycle), [#108](https://github.com/jasonhandwriting/JasonQuery/pull/108) (F8), [#110](https://github.com/jasonhandwriting/JasonQuery/pull/110) (F9), [#111](https://github.com/jasonhandwriting/JasonQuery/pull/111) (tab/file state), [#112](https://github.com/jasonhandwriting/JasonQuery/pull/112) (F6), [#113](https://github.com/jasonhandwriting/JasonQuery/pull/113) (keyboard ownership), and [#116](https://github.com/jasonhandwriting/JasonQuery/pull/116) (final legacy retirement, transaction, switching and close safety). Release-level changes belong in [CHANGELOG.md](../../CHANGELOG.md).

The PR #116 qualification baseline was 5,736 passing tests. When changing these contracts, review the relevant existing regression cases, preserve the provider-specific safety constraints, and use [the test guide](../../Tests/README.md) for the appropriate validation scope. Documentation changes alone do not require rerunning the full application test suite.

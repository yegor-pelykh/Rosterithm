# Rosterithm Architecture

This document describes how Rosterithm is organized, how the main pipelines work and which boundaries keep the desktop UI, local AI, solver and storage independent. For build instructions see [BUILDING.md](BUILDING.md); for user-facing behavior see [USER_GUIDE.md](USER_GUIDE.md).

## Design goals

- **Local first:** every feature works on local files with no account, cloud service or telemetry.
- **AI as a translator, not an authority:** the model converts natural language into a validated structured proposal. It never writes assignments directly and never receives tools, SQL, file or network access.
- **Deterministic core:** validation, scheduling constraints, solver orchestration, versioning and persistence are written in application code and do not depend on model behavior.
- **Optional AI:** manual editing, explicit demand/rules calculation, versions and factual schedule descriptions work without a model.
- **Self-contained documents:** one `.rosterithm` file stores all schedules, settings tied to schedules, AI requests and saved descriptions.
- **Explicit user control:** unsupported requirements, ambiguities, destructive operations, full-month recalculation and save conflicts require clear user action.

## Solution structure and dependencies

`Rosterithm.sln` contains six projects under `src/`:

| Project | Contents | References |
|---|---|---|
| `Rosterithm.Domain` | Entities, policies, schedule assignments, version employees, conflicts, validator, planning configuration and validation | None |
| `Rosterithm.Application` | Document workspace, scenarios, calculation services, AI orchestration, description generation, settings models, AI plan serialization and parsing | `Domain` |
| `Rosterithm.AI` | LLamaSharp inference engine, model catalog and download service, prompts, GBNF grammars, description and command writers, hardware probe | `Application`, `Domain` |
| `Rosterithm.Scheduling` | CP-SAT model, constraints, fixed cells, context, independent evaluator | `Application`, `Domain` |
| `Rosterithm.Infrastructure` | SQLite document store and session, schema migrations, repositories, settings store, locks, working-copy publisher, app data paths | `Application`, `Domain` |
| `Rosterithm.Desktop` | WPF application, views, view models, dialogue services, theming, localization, window placement, composition root | All projects for wiring only |

Dependency rules:

- `Application` has no dependency on LLamaSharp, OR-Tools, SQLite or WPF.
- `Domain` has no infrastructure or UI dependency.
- `Desktop` references implementation projects to construct them in `CompositionRoot`, but view models work through application interfaces and models. Views do not query SQLite or run inference directly.
- Cycles between projects are not allowed.

## Main scheduling pipeline

The "Create from description" flow is orchestrated by `AiScheduleGenerationService`:

1. Validate the period and text (non-empty, up to 4000 characters).
2. Build a prompt with `AiPromptBuilder` and grammar with `AiOutputGrammar` / `AiPlanSerializer`.
3. Run the local model through `IInferenceEngine` using the Qwen3.5 chat template with the reasoning block closed.
4. Parse the grammar-constrained JSON and validate it against the current period, roster, positions, dates, employees, demand, rules and weights.
5. Convert issues into clarifications and unsupported requirements. If any exist, confirmation is disabled.
6. On confirmation, save the draft configuration and execution request, build `SchedulingProblem`, call `ScheduleCalculationService`, run independent verification and create a proposal `schedule_versions` row with the calculation report.
7. Store the source text and confirmed interpretation in `ai_requests`.

The structured calculation flow bypasses AI entirely: demand and rules configured in "Demand & rules" are validated, saved into the draft and passed to `ScheduleCalculationService`. The solver result follows the same independent verification and proposal creation path.

The command flow ("Edit with text") is orchestrated by `AiScheduleCommandService`:

1. Interpret the command into `AiCommandPlan` with assignment edits, proposed configuration changes, recalculation area and an unsupported list.
2. Assignment edits are applied through document workspace operations as a sequence of transactions.
3. Rule or demand changes create a proposal draft, recalculate it and keep the active version untouched until approval.
4. Recalculation requests create a proposal draft with the selected area.
5. Commands with unsupported items cannot be applied.

## Local inference

`Rosterithm.AI` wraps LLamaSharp 0.30.0.

- `LlamaInferenceEngine` loads weights once, serializes requests, reports loading/warm-up status and selects Vulkan or CPU native libraries based on settings and available hardware. It uses the Qwen3.5 chat template with the reasoning block closed in advance.
- Requests support cancellation through `CancellationToken`. Because LLamaSharp cancellation during prompt prefill can be delayed, the UI shows a cancelling state and waits for the current prefill chunk to finish.
- Context sizes are 4096, 8192 and 16384 tokens. The CPU thread count is configurable up to the logical processor count.
- `ModelCatalog` pins the model source, revision, file name, byte size and SHA-256. `ModelDownloadService` downloads from the pinned Hugging Face revision, verifies the size and SHA-256, streams progress, keeps a `.part` file for resume and removes mismatches.
- `QwenScheduleInterpreter` returns grammar-constrained JSON for schedule descriptions. `QwenScheduleCommandInterpreter` handles text commands. `QwenScheduleDescriptionWriter` produces optional narrative text from the factual summary, with a 3000 token limit and a 6 minute deadline.
- The model has no tools. The only external network operation in the application is the explicit model download.

The application validates model output semantically after JSON parsing: it checks dates against the selected period, resolves employee names and reports ambiguity, checks positions and rules, and converts failures into clarifications instead of applying partial data.

## Solver and verification

`Rosterithm.Scheduling` implements the CP-SAT model in `CpSatScheduleOptimizer` using `Google.OrTools` 9.15.6755.

The model covers:

- Demand by weekday and date exceptions: interval, minimum and maximum staff.
- Position minimums during working hours.
- Employee availability ranges and absences.
- One work interval per employee per day, 30-minute alignment and maximum shift duration.
- Night hours according to the period night window.
- Numeric rules: maximum consecutive work days, minimum rest, minimum and maximum hours, minimum and maximum work days.
- Cycles with work/off patterns and anchors.
- Joint work/prohibition pairs.
- Employee soft preferences: day off on date, latest start, avoid night hours.
- Fairness and objective weights: hours fairness, night fairness, weekend fairness, minimize working hours and minimize changes.
- Fixed cells for partial regeneration and previous-period context constraints.
- Time limit from 5 to 600 seconds and cancellation through `StopSearch()`.

Priority levels are Mandatory, High, Medium and Low. Mandatory rules become hard constraints. Other priorities become weighted soft constraints in the objective. The solver returns `Optimal`, `Feasible`, `Infeasible` or `Unknown` status.

Two independent checks exist:

- `PlanningEvaluator` evaluates soft rules and preferences for the report and fairness spread.
- `ScheduleValidator` in `Domain` checks mandatory constraints against the resulting assignments, availability, absences, maximum shift and overlaps. A solver result that fails this independent check does not become a proposal.

Previous-period context is built from the active schedule of the previous month. The fingerprint of the source version is stored on the proposal; if the source changes, the context is marked stale and the UI shows a recheck warning.

## Document storage

A `.rosterithm` file is a single SQLite database managed by `Microsoft.Data.Sqlite` without EF Core. Direct SQL keeps schema migrations, integrity checks, journal mode control and atomic publication explicit.

### Schema version 6

| Table | Purpose |
|---|---|
| `collective` | Single row (`id = 1`) with document id, organization name, created and updated timestamps |
| `schema_migrations` | Applied schema versions and timestamps |
| `employees` | Employees with names, position, timestamps and optional archive timestamp |
| `periods` | Month/year periods with unique `(year, month)` |
| `schedule_versions` | Versions with number, status, period parameters, planning configuration JSON, calculation report JSON, proposal flag, revision/archive fields and context fields |
| `version_employees` | Per-version employee snapshot with names, position, availability range and sort order |
| `assignments` | Per-version, employee and date status with start and duration, constrained by check constraints and foreign keys |
| `ai_requests` | Source text, interpretation JSON, kind (generation or command) and timestamp |
| `schedule_descriptions` | Factual text, optional narrative, language (`ru`, `uk`, `en`), model flag and timestamp |

`PRAGMA application_id = 0x52535448` identifies Rosterithm files. `PRAGMA user_version` stores the schema version. Documents from versions 1 to 5 are migrated after a backup is written under `%LOCALAPPDATA%\Rosterithm\Backups`. A document with `user_version` greater than the supported schema is rejected with `NewerSchema` and is not modified. An invalid or unknown lower version is rejected with `UnsupportedSchema`.

Timestamps are stored in UTC in ISO 8601 format.

### Session working copy and locking

`SqliteDocumentStore` and `SqliteDocumentSession` implement the document lifecycle:

1. Opening verifies the application id, schema version and SQLite integrity, then creates a working copy under `%LOCALAPPDATA%\Rosterithm\Working\<guid>\document.db`.
2. The working copy uses `journal_mode=WAL`, `synchronous=FULL`, `foreign_keys=ON`.
3. A lock file named from the SHA-256 of the normalized document path is created under `%LOCALAPPDATA%\Rosterithm\Locks` with `FileShare.None`. OS file locking releases it if the process crashes; stale lock files are handled on access.
4. Local changes are made in the working copy. `DocumentWorkspace` serializes operations with a semaphore and exposes unsaved-change state.

### Atomic save

`WorkingCopyPublisher` publishes a working copy safely:

1. Run `PRAGMA wal_checkpoint(TRUNCATE)` and `PRAGMA integrity_check`.
2. Copy the database to a temporary file next to the target.
3. Switch the snapshot to `journal_mode=DELETE` so the result is independent of `-wal` and `-shm` sidecar files.
4. Run `integrity_check` again, flush the file and replace the target with `File.Replace` (or a `File.Move` fallback where `ReplaceFile` is unavailable).
5. Remove stale sidecar files next to the target.
6. Verify the target's SHA-256 and length against the fingerprint stored at open or last save. A mismatch produces `ExternalChange` without overwriting.

Before the first save of a copy, the fingerprint is computed after switching to `DELETE` mode to avoid a false mismatch. `DocumentOperationException` maps failure conditions to codes such as `Locked`, `NotFound`, `NotRosterithmDocument`, `NewerSchema`, `UnsupportedSchema`, `Corrupt`, `AccessDenied`, `InsufficientStorage`, `ExternalChange`, `UnsavedChanges`, `InvalidCollectiveName`, `InvalidPath`, `NoDocumentOpen` and `Io`; the UI maps them to localized messages.

## Versions and revisions

`schedule_versions` keeps all states of a period:

- `draft`: an editable working version.
- Solver proposal: a version flagged with `is_proposal` and containing a calculation report.
- `approved`: the active version; editing it stores changes and creates a new revision on save.
- Archived revisions, rejected drafts and superseded versions retain their data and are read-only in the UI.
- Approving a draft or proposal archives the previous active version. Rejecting keeps a draft read-only in history. Restoring an archived version creates a new active revision while keeping the current active schedule in history.

Each version snapshots employee data in `version_employees` so historical schedules remain readable even after an employee is renamed or archived. Period parameters and planning configuration are stored on the version. Saved full descriptions are versioned by language in `schedule_descriptions`.

## UI architecture

`Rosterithm.Desktop` is a WPF application using `CommunityToolkit.Mvvm` and `Microsoft.Extensions.DependencyInjection`.

- `CompositionRoot` wires concrete implementations (`SqliteDocumentStore`, `JsonAppSettingsStore`, `LlamaInferenceEngine`, `CpSatScheduleOptimizer`, dialogue services, theme service) to application interfaces.
- Views contain layout and styling; view models contain state, commands and validation. Code-behind is limited to view concerns.
- `Services` contains WPF adapters for file dialogs, user dialogs, color picker, schedule dialogs, employee dialogs, settings dialogs, window placement, theme interop and error mapping.
- `WindowPlacementService` clamps windows and dialogs to the current monitor work area using `MonitorFromWindow` and `GetMonitorInfo`, adds a safe margin, constrains size and centers or aligns the window. Tall and wide dialogs contain scrollable content.
- `AppThemeService` applies light or dark palette resources at runtime and hooks window loading to apply DWM title bar theming.
- `WindowsThemeInterop` uses uxtheme and DWM APIs for dark title bars, menus, scroll bars and native file dialogs on Windows 11. On unsupported versions the application degrades gracefully to system styling for native elements.
- All colors are centralized in `AppColors` constants and theme resources built from them. XAML and desktop code do not use local hex colors. Typography and spacing tokens live in `App.xaml`.
- Localization uses `LocalizationService`, the `LocExtension` markup extension and three resource files: `Strings.ru.resx`, `Strings.uk.resx`, `Strings.en.resx`. Each culture builds into its own satellite assembly. The key sets are kept identical. The initial language is detected from the current UI culture with `ru`, `uk`, `en` support and English fallback.
- `SchedulePanelViewModel` and related view models build the daily grid, employee summaries, conflict list, version state and action availability. `ScheduleReportFormatter` and `AiFormatter` format human-readable summaries.

## Security boundaries

| Boundary | Rule |
|---|---|
| Model output | Constrained by GBNF grammar, parsed as JSON, semantically validated; never applied raw |
| Model access | No SQL, file system, shell, network or arbitrary tools |
| Network | Only explicit model download from the pinned revision with size and SHA-256 verification |
| Document writes | Application id and schema version checked, newer schemas refused, atomic publish, fingerprint check, pre-migration backups |
| Concurrency | One writer per document through document lock and working copy |
| Settings | Validated on load and save; invalid values fall back to defaults or produce localized errors |
| Native dependencies | LLamaSharp Vulkan/CPU and OR-Tools native libraries are pinned by package version and verified in the publish script |

See [SECURITY.md](../SECURITY.md) for reporting and hardening guidance.

## Verification approach

The project intentionally has no automated test project or test framework. Quality is enforced by:

- Release build of the full solution.
- Formatting checks with CSharpier and XAML Styler, run locally and in CI.
- Independent mandatory-constraint verification inside the application.
- Manual end-to-end scenarios covering document lifecycle, manual editing, calculation, AI interpretation, commands, regeneration, versions, descriptions, localization and themes.
- Localization parity checks across the three `.resx` files.
- Publish script checks for required native files and removal of non-Windows runtime folders.

CI (`.github/workflows/ci.yml`) performs the Release build and formatting check on Windows for every push and pull request. The release workflow (`.github/workflows/release.yml`) builds the MSI and portable archive from a version tag and publishes them with SHA-256 checksums.

## Extending the code

Common extension points:

- **New planning rule:** add it to `PlanningConfig`, validation, CP-SAT model, `PlanningEvaluator`, calculation report formatting, persistence JSON and the Demand & rules UI. Add localized strings to all three resource files.
- **New schema change:** add a new `SchemaMigrations` step with a backup path, update the supported schema version and migrations tests through manual verification of old documents. Never modify a shipped migration.
- **New localization key:** add the same key to `Strings.ru.resx`, `Strings.uk.resx` and `Strings.en.resx`, then use it through `LocExtension` or `LocalizationService`.
- **New AI interpretation shape:** update the grammar, parser, application validation, serialization and UI summary, keeping the model isolated from direct state changes.
- **New UI theme token:** add the color to `AppColors`, expose it through theme resources and apply it through `AppThemeService`; do not hardcode hex colors in views.

# Rosterithm

[![License: BSD-2-Clause](https://img.shields.io/badge/license-BSD--2--Clause-blue.svg)](LICENSE)
[![CI](https://github.com/yegor-pelykh/Rosterithm/actions/workflows/ci.yml/badge.svg)](https://github.com/yegor-pelykh/Rosterithm/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4.svg)](#system-requirements)

Rosterithm is a local-first Windows desktop application for building, optimizing and maintaining work schedules for small organizations (up to 20 employees). You can describe a month in plain Russian, Ukrainian or English, let a local Qwen3.5-9B model turn the description into a validated structured task, and let Google OR-Tools CP-SAT calculate the assignments. You can also ignore AI completely, enter the schedule by hand and run the same solver against explicit demand and rules.

The app has no accounts, no cloud service and no telemetry. Employee data, schedules, settings and saved descriptions stay on your machine. The optional language model is a local GGUF file that you select or download yourself, and it is never embedded into a schedule document. Every schedule file is a single self-contained SQLite `.rosterithm` file that you can copy, back up or move between computers.

## Contents

- [What Rosterithm can do](#what-rosterithm-can-do)
- [How the scheduling pipeline works](#how-the-scheduling-pipeline-works)
- [Quick start](#quick-start)
- [Working with the local model](#working-with-the-local-model)
- [System requirements](#system-requirements)
- [Technical characteristics](#technical-characteristics)
- [Documents, settings and local data](#documents-settings-and-local-data)
- [Privacy and safety model](#privacy-and-safety-model)
- [Repository layout](#repository-layout)
- [Build from source](#build-from-source)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [Scope and known limitations](#scope-and-known-limitations)
- [License](#license)

## What Rosterithm can do

**Create a schedule from a text description.** Write the month, working days, shift hours, minimum and maximum headcount, rules, absences and preferences in natural language (up to 4000 characters). The local model extracts a structured task constrained by a GBNF grammar. Rosterithm validates the result, shows a readable summary, asks for missing details and lists unsupported requirements. After confirmation, OR-Tools CP-SAT builds a proposal version.

**Calculate from explicit demand and rules.** The "Demand & rules..." dialog covers staffing by weekday, date exceptions, minimum headcount by position, maximum consecutive work days, minimum rest between shifts, minimum and maximum hours, minimum and maximum work days, work/off cycles, "work together" and "do not work together" rules, and soft preferences such as a day off on a specific date, a latest shift start or avoiding night hours. Hard and soft priorities are configurable.

**Edit any open version by hand.** The daily grid shows every employee in the period, shift intervals, statuses (work, day off, vacation, sick leave), night shifts that continue into the next day, conflicts and totals. Shifts are stored in 30-minute steps and can be up to 24 hours long.

**Change the schedule with text commands.** Point the local model at the open version and ask for concrete assignment edits, new rules or a recalculation area. Assignment edits apply immediately after confirmation. Rule and demand changes are written into a new proposal draft and recalculated, so the active schedule does not change until you approve the proposal.

**Recalculate only part of a month.** Choose employees and a date range. Cells outside the area stay unchanged, including empty cells. Shifts that cross the area boundary must be handled by expanding the area, so no existing shift is split. A full-month recalculation requires an explicit choice and confirmation. The "Minimize changes" weight keeps the current schedule stable where possible.

**Keep a full history of versions.** Drafts, solver proposals, the active schedule, archived revisions and rejected drafts are stored in the document. You can compare any two versions, create a new edition, approve a draft or proposal, reject a draft and restore an archived version as a new active revision. The active schedule remains editable: saved edits are recorded as a new revision.

**Use the previous month as context.** The calculation reads the active schedule of the previous period, including carry-over night shifts, minimum rest before the first shift of the new month and runs of consecutive working days. If the source schedule changes later, dependent proposals are marked as requiring a recheck.

**Describe a schedule in full.** Rosterithm generates a factual summary of the open version in Russian, Ukrainian or English without using AI. You can copy it, save it as `.txt` or `.md`, or store it inside the document. Optionally, the local model can add a connected narrative based on that summary; the factual part remains the reference because model text may retell data inaccurately.

**Work comfortably in light or dark theme.** The interface is localized into Russian, Ukrainian and English, with the initial language selected from Windows and English as the fallback. Appearance settings include the theme, eleven grid colors with a built-in color picker, row height, day and employee column widths, cell text size, position display and weekend highlighting. On first run the interface language follows the OS language.

## How the scheduling pipeline works

```text
Requirements text
        |
        v
Local Qwen3.5-9B (LLamaSharp) with GBNF grammar
        |
        v
Structured JSON proposal
        |
        v
Application validation, clarifications, unsupported requirements
        |
        v
Confirmed planning task
        |
        v
Google OR-Tools CP-SAT solver
        |
        v
Independent mandatory-constraint verification
        |
        v
Proposal version in the SQLite document
```

The boundary between the model and the rest of the application is deliberate:

- The model never writes schedule assignments directly, never touches SQL or files, and has no tools, shell or network access.
- Model output is constrained to a JSON shape by GBNF grammar generated by the application, parsed and then validated by application code. Raw model text is never applied blindly.
- Missing or ambiguous details become clarifications with suggested answers; unsupported requirements are listed separately and block confirmation until the description is corrected.
- The solver owns the optimization. The model only converts language into a structured task and can optionally write narrative descriptions.
- Every solver result passes an independent `ScheduleValidator` check of mandatory constraints before it becomes a proposal.
- A manual grid and calculation from explicit demand and rules remain available without any model installed.

## Quick start

1. Take the latest per-user MSI installer or portable `win-x64` package from the [GitHub Releases page](https://github.com/yegor-pelykh/Rosterithm/releases).
2. Install .NET 10 Desktop Runtime (Windows x64) if it is not already present. The MSI checks for it and reports a missing runtime.
3. Run the installer. It installs Rosterithm into `%LOCALAPPDATA%\Programs\Rosterithm`, creates a Start menu shortcut and registers the app in "Installed apps". Administrator rights are not required, and uninstalling keeps your data in `%LOCALAPPDATA%\Rosterithm`.
4. Create a new schedule document (`Ctrl+N`), enter the organization name and add employees.
5. Choose one of the two scheduling routes:
   - Open "Demand & rules...", fill in weekday demand, rules and preferences, save, then press "Calculate".
   - Open "Settings" and choose or download the Qwen3.5-9B model if you want to use "Create from description...".
6. Review the proposal in the grid, fix anything manually if needed, compare versions and press "Approve" to make it the active schedule.
7. Save the document (`Ctrl+S`). Everything is written into the `.rosterithm` file.

The main command bar uses `Ctrl+N` (new), `Ctrl+O` (open), `Ctrl+S` (save) and `Ctrl+Shift+S` (save as).

## Working with the local model

The model is optional. Rosterithm can download it for you from settings or use an existing GGUF file.

| Property | Value |
|---|---|
| Model | Qwen3.5-9B, GGUF `Q4_K_M` |
| Source | `unsloth/Qwen3.5-9B-GGUF` on Hugging Face |
| File | `Qwen3.5-9B-Q4_K_M.gguf` |
| Revision | `3885219b6810b007914f3a7950a8d1b469d598a5` |
| Size | 5,680,522,464 bytes (5.29 GiB) |
| SHA-256 | `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8` |
| License | Apache-2.0 |
| Included in release | No |

In Settings, open the Model tab to choose a folder and start the download. The download verifies the pinned SHA-256, writes progress, supports cancellation and resumes a partial download through a `.part` file. The download is the only operation in the app that uses the network, and it only happens when you ask for it.

The runtime is LLamaSharp 0.30.0 with Vulkan and CPU native backends. "Auto" tries Vulkan first and falls back to CPU. Context size can be 4096, 8192 or 16384 tokens, and the CPU thread count is configurable. The model is loaded once and reused; requests are serialized. CUDA is not part of the standard package. Without a model, documents, employees, manual editing, structured demand/rules, calculation, versions and factual schedule descriptions all continue to work.

## System requirements

- Windows 11 x64 is the primary supported environment. The installer checks for 64-bit Windows and .NET 10 Desktop Runtime x64.
- .NET 10 Desktop Runtime (Windows x64) for the framework-dependent packages.
- Vulkan-capable GPU is recommended for AI features. CPU fallback works but is noticeably slower.
- Free disk space for the app (about 152 MB installed) plus about 5.3 GiB if you download the model.
- No internet connection is needed for normal work.

Dark theme support for native Windows file dialogs and window title bars relies on Windows 11 theming APIs. On older Windows versions those native elements may keep the system appearance while the WPF interface remains themed.

## Technical characteristics

| Component | Version | Notes |
|---|---|---|
| .NET | 10 LTS (`net10.0`, WPF `net10.0-windows`) | Nullable reference types enabled |
| UI | WPF + CommunityToolkit.Mvvm 8.4.2 | MVVM, dependency injection via `Microsoft.Extensions.DependencyInjection` 10.0.16 |
| Local inference | LLamaSharp 0.30.0 | Vulkan + CPU native backends, serialized requests, cancellation |
| Model | Qwen3.5-9B `Q4_K_M` | Apache-2.0, verified SHA-256, not bundled |
| Solver | Google OR-Tools CP-SAT 9.15.6755 | Apache-2.0, cancellation through `StopSearch()` |
| Storage | Microsoft.Data.Sqlite 10.0.16 | Direct SQL, no EF Core, schema version 6 |
| Serialization | System.Text.Json | Included with .NET 10 |
| Localization | Russian, Ukrainian, English | 608 resource keys per language, satellite assemblies |
| Installer | WiX 5.0.2 per-user MSI | No administrator rights, Start menu shortcut, ARP entry |

Project structure follows a clean layering:

| Project | Responsibility |
|---|---|
| `src/Rosterithm.Domain` | Employees, collectives, periods, schedule assignments, versions, validation, conflicts, planning configuration |
| `src/Rosterithm.Application` | Document workspace, scenarios, planning/calculation services, AI orchestration, description generation, settings models |
| `src/Rosterithm.AI` | LLamaSharp runtime, model catalog and download, prompts, GBNF grammars, text interpretation and narrative writing |
| `src/Rosterithm.Scheduling` | OR-Tools CP-SAT model, constraints, fixes, context and independent evaluation |
| `src/Rosterithm.Infrastructure` | SQLite document store and session, schema migrations, repositories, settings store, locking and working copies |
| `src/Rosterithm.Desktop` | WPF views and view models, theming, localization, dialogs, composition root |

`Application` has no dependency on LLamaSharp, OR-Tools, SQLite or WPF. `Desktop` references the implementation projects only to wire them in the composition root.

Source code and releases are hosted at [github.com/yegor-pelykh/Rosterithm](https://github.com/yegor-pelykh/Rosterithm). Use [GitHub Issues](https://github.com/yegor-pelykh/Rosterithm/issues) for bug reports and feature requests.

### Document format and save behavior

A `.rosterithm` document is a single SQLite database with `PRAGMA application_id = 0x52535448` and `PRAGMA user_version = 6`. It stores the organization, employees, periods, schedule versions, version employee snapshots, assignments, demand and rules, AI requests and confirmed interpretations, calculation reports and saved schedule descriptions. Documents from schema versions 1 to 5 are migrated automatically after a backup is written; a document from a newer schema is refused for writing.

While a document is open, Rosterithm works on a session copy in `%LOCALAPPDATA%\Rosterithm\Working\<guid>\document.db` in WAL mode. The target file is protected by a lock in `%LOCALAPPDATA%\Rosterithm\Locks`. Saving performs a WAL checkpoint, checks `integrity_check`, produces a self-contained snapshot in `journal_mode=DELETE`, verifies it again, flushes to disk and atomically replaces the target. The previous file fingerprint is checked before saving, so an external modification causes a safe `ExternalChange` error instead of overwriting someone else's changes.

## Documents, settings and local data

Rosterithm stores its files under `%LOCALAPPDATA%\Rosterithm`:

| Path | Purpose |
|---|---|
| `settings.json` | Interface language, model path, context size, CPU threads, backend, appearance settings |
| `Working\<guid>\document.db` | Temporary working copy of the open document, removed on close |
| `Locks\*.lock` | Lock files for documents open in a Rosterithm instance |
| `Backups\` | Automatic backups of original files before schema migrations |
| User-selected model folder | Qwen3.5-9B GGUF file and temporary `.part` download file |

Schedule documents can be saved to any folder with the `.rosterithm` extension. Appearance settings are per-user and are not written into documents. On first launch without `settings.json`, the interface language is resolved from the Windows UI language (`ru`, `uk` or `en`); other languages fall back to English.

The published `win-x64` folder is framework-dependent, contains the app, LLamaSharp and OR-Tools native libraries, keeps only `runtimes\win-x64` and is about 152 MB across 72 files. The MSI wraps that folder and is about 34.5 MB. Neither package includes the model or CUDA. The MSI is currently not code-signed; release assets include SHA-256 checksums.

## Privacy and safety model

- All scheduling data stays in local files. There are no accounts, analytics, crash uploads or cloud calls.
- Network access is limited to the explicit model download from Hugging Face, pinned to a revision and verified by SHA-256.
- The local model has no access to SQL, documents, the file system, a shell or the network. It receives a prompt built by the application and returns grammar-constrained JSON that is parsed and validated.
- Unsupported requirements and ambiguities are surfaced to the user and prevent silent changes. The application, not the model, builds the solver problem.
- Mandatory constraints are verified independently of the solver result before a proposal is created.
- Document saves are atomic, guarded against concurrent opens and external modifications, and backed up before migrations.

Report security issues privately as described in [SECURITY.md](SECURITY.md).

## Repository layout

```text
Rosterithm.sln
README.md
LICENSE                          BSD-2-Clause license
CHANGELOG.md                     Release history
THIRD_PARTY_NOTICES.md           Dependency versions, licenses and upstream links
Directory.Build.props            Shared assembly metadata and version values
CONTRIBUTING.md                  How to contribute and validate changes
CODE_OF_CONDUCT.md               Community rules
SECURITY.md                      Vulnerability reporting and security model
SUPPORT.md                       Where to get help
docs/
  USER_GUIDE.md                  End-user guide: workflows, dialogs, settings, limits
  ARCHITECTURE.md                Technical architecture, data model, AI and solver design
  BUILDING.md                    Build, formatting, publishing, installer and release process
.github/
  ISSUE_TEMPLATE/                Bug report and feature request forms
  PULL_REQUEST_TEMPLATE.md       Pull request checklist
  workflows/ci.yml               Build and formatting check on push and pull request
  workflows/release.yml          Installer, portable archive and checksums on tag
src/                              Six .NET projects described above
scripts/
  publish-win-x64.ps1            Framework-dependent win-x64 publish with native checks
  build-installer.ps1            Per-user MSI build through WiX 5
  format.ps1                     CSharpier + XAML Styler
  check-format.ps1               Non-modifying formatting check
.config/dotnet-tools.json        Pinned WiX 5.0.2, CSharpier 1.4.3, XAML Styler 3.2501.8
.vscode/                         F5 debug launch, build and format tasks
.editorconfig                    Indentation and line endings
.csharpierrc.json                C# and XML formatting
.csharpierignore                 XAML is formatted by XAML Styler
Settings.XamlStyler              XAML formatting rules
.gitattributes                   Line ending normalization
.gitignore                       Build outputs and local runtime files
```

## Build from source

Prerequisites: Windows 11 x64 with .NET 10 SDK (the solution targets `net10.0` and `net10.0-windows`).

```powershell
git clone https://github.com/yegor-pelykh/Rosterithm.git
cd Rosterithm
dotnet build Rosterithm.sln -c Release
.\src\Rosterithm.Desktop\bin\Release\net10.0-windows\Rosterithm.Desktop.exe
```

Run without a separate build step:

```powershell
dotnet run --project src\Rosterithm.Desktop -c Release
```

Formatting tools are pinned in `.config/dotnet-tools.json`:

```powershell
dotnet tool restore
.\scripts\format.ps1
.\scripts\check-format.ps1
```

Publish the portable folder and build the installer:

```powershell
.\scripts\publish-win-x64.ps1
.\scripts\build-installer.ps1 -Version 1.0.0
```

See [docs/BUILDING.md](docs/BUILDING.md) for VS Code debugging, publishing details, installer internals, release workflow and versioning.

## Documentation

| Document | Contents |
|---|---|
| [User Guide](docs/USER_GUIDE.md) | Installation, interface, manual editing, demand and rules, AI workflows, versions, descriptions, settings, troubleshooting |
| [Architecture](docs/ARCHITECTURE.md) | Project boundaries, pipelines, SQLite schema, save protocol, inference, solver, security model, UI architecture |
| [Building](docs/BUILDING.md) | Development environment, build and run, formatting, publishing, MSI, CI and release workflow |
| [Contributing](CONTRIBUTING.md) | Ways to help, coding conventions, localization, pull request process |
| [Code of Conduct](CODE_OF_CONDUCT.md) | Expected behavior and enforcement |
| [Security Policy](SECURITY.md) | Supported versions, private reporting, security design |
| [Support](SUPPORT.md) | Where to ask questions and what information to include |
| [Changelog](CHANGELOG.md) | Released versions and changes |
| [Third-Party Notices](THIRD_PARTY_NOTICES.md) | Dependency versions, licenses and upstream projects |

## Contributing

Bug reports, feature suggestions, documentation improvements and focused pull requests are welcome. The project is maintained by Yegor Pelykh (yegor.dev@gmail.com). It intentionally has no automated test project: changes are validated by a Release build, the formatting check and manual scenarios, and CI runs the build and formatting check on pushes to `main` and on every pull request. Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request and follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report vulnerabilities privately according to [SECURITY.md](SECURITY.md).

## Scope and known limitations

- The manual grid supports one work interval per employee per day, whole-day absences (vacation, sick leave) and the built-in statuses. Custom statuses, partial-day absences and multiple intervals per day are not implemented.
- Demand is configured as one working interval per weekday or date exception. Demand intervals that cross midnight are not supported, although employee shifts can cross midnight within allowed work slots.
- Text interpretation uses a selected month and year as the period. The model does not invent missing numbers or rules; they become clarifications. Unsupported requirements block confirmation.
- Names, positions, organization names and model output are not translated automatically. Interface, request and description languages are selected independently.
- Text commands support direct assignment edits, numeric rule and criteria changes, demand changes (full weekday scheme or date exceptions), new preferences and area recalculation. Replacing or deleting preferences, cycles, joint rules, shift swaps and other non-representable commands are reported as unsupported. Mass edits are applied sequentially, so cancelling a multi-step edit may leave the already applied part in place. Rule changes create a proposal draft; new rules become the template for future periods after approval.
- Partial regeneration fixes all cells outside the chosen area, including empty cells. Existing shifts crossing the boundary require expanding the area. Full-month regeneration is allowed only after explicit selection and confirmation.
- Previous-period context is built only from the active schedule of the previous month. It accounts for carry-over night shifts, rest and consecutive work runs; automatically carrying a long absence from the previous month into the next month is not performed.
- The factual part of the full schedule description is generated by the application and is available without AI. The optional model narrative is limited to 6 minutes and 3000 tokens and is not guaranteed to be exact; the factual part is the reference.
- A night shift tail that extends past the end of a month is shown in the starting period and is not duplicated into the next month's grid; it is still used as context for the next period.
- The local model requires a fast GPU (Vulkan) for comfortable use. CPU fallback works, but requests take seconds and cancellation during prompt prefill is delayed until the prefill chunk finishes.
- The release packages do not include CUDA, the model file or a code-signing certificate.

## License

Rosterithm is released under the [BSD 2-Clause License](LICENSE).

Third-party components keep their own licenses: LLamaSharp and CommunityToolkit.Mvvm are MIT, Google OR-Tools and the Qwen3.5-9B model are Apache-2.0, Microsoft.Data.Sqlite and Microsoft.Extensions.DependencyInjection are MIT. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the full component list, versions, licenses and upstream links.

# Rosterithm

[![License: BSD-2-Clause](https://img.shields.io/badge/license-BSD--2--Clause-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4.svg)](#system-requirements)

Rosterithm is a local-first Windows desktop app for building and optimizing monthly work schedules for small organizations. Describe the month in plain language or enter demand and rules by hand, let Google OR-Tools CP-SAT calculate shifts, then review, edit and approve the result in a desktop grid.

[Quick start](#quick-start) | [Build from source](#build-from-source) | [How the pieces divide the work](#how-the-pieces-divide-the-work) | [Support the project](DONATE.md)

<p align="center">
  <img src="docs/screenshots/main-light.png" alt="Rosterithm main window in light theme showing a calculated May 2026 schedule for the fictional Northside Coffee Roasters collective" width="720">
</p>

## What it does

- **Plan a month from a text description (optional AI).** Write the month, working days, shift hours, minimum and maximum headcount, rules, absences and preferences in Russian, Ukrainian or English (up to 4000 characters). The local Qwen3.5-9B model turns the description into a GBNF-constrained JSON proposal. Rosterithm validates it, shows a readable summary, presents missing or ambiguous details as clarifications and lists unsupported requirements separately. After confirmation, CP-SAT builds a draft. When a calculation result is not ideal, all calculation modes offer an optional AI diagnosis button: the model receives the complete solver input snapshot, explains likely causes and proposes fixes; structured suggestions are validated and probed with a short CP-SAT run before being marked as confirmed.
- **Calculate from explicit demand and rules.** Configure staffing by weekday and date exceptions, minimum headcount by position, maximum consecutive work days, minimum rest between shifts, minimum and maximum hours per month and per day, minimum and maximum work days, work/off cycles, "work together" and "do not work together" rules, soft preferences (a day off on a date, a latest shift start, avoiding night hours), priorities, the night window, a time limit and objective weights.
- **Edit by hand and keep versions.** The daily grid shows employees, shift intervals, statuses (work, day off, vacation, sick leave), night shifts that continue into the next day, conflicts and totals. Shifts use 30-minute steps and can be up to 24 hours long. The active schedule is read-only; editing it creates a draft. You can compare any two versions, approve or reject a draft and restore an archived version as a new active revision.
- **Recalculate only part of a month.** Choose employees and a date range. Cells outside the area stay unchanged, including empty cells. Shifts that cross the area boundary must be handled by expanding the area, and a full-month recalculation requires an explicit choice and confirmation. The "Minimize changes" weight keeps the current schedule stable where possible.
- **Use the previous month as context.** Calculation reads the active schedule of the previous period, including carry-over night shifts, minimum rest before the first shift of the new month and runs of consecutive working days. If the source schedule changes later, dependent versions show a recheck warning.
- **Describe a schedule in full.** Rosterithm generates a factual summary of the open version in Russian, Ukrainian or English without using AI. You can copy it or save it as `.txt` or `.md`. Optionally, the local model can add a connected narrative based on that summary; the factual part remains the reference. Descriptions are not stored in the document.
- **Export a print-ready schedule.** Export the current version to an Excel workbook (`.xlsx`) or a single PNG image. The Excel workbook contains the landscape schedule grid, legend, totals by employee and conflicts/warnings on separate sheets, with print area, repeated header and employee column, and page numbers. The PNG is one A4/A3 landscape image at 300 DPI, cropped to the schedule height with minimal margins and a month/year header. Export text defaults to the UI language and can use another language; all eleven schedule colors can be customized from the light theme defaults. Work cells can show time range, duration or both, with a separate setting in the export dialog. Export is read-only and does not change the document; the status notice stays pinned above the options.
- **Transfer dialog settings.** The Month employees and Calculation settings dialogs have an actions menu next to the title with Import settings and Export settings. Month employees files store roster order, employee identity and availability dates, and link imported rows to real directory employees. Calculation settings include demand, exceptions, positions, rules, cycles, joint rules, preferences, night window, weights and time limit. Planning files reference employees by identifier with full-name and position fallback resolution, and unknown or missing JSON keys are tolerated between app versions.
- **Work in light or dark theme and three languages.** The interface is localized into Russian, Ukrainian and English, with the initial language selected from Windows and English as the fallback. Appearance settings cover the theme, eleven grid colors with a built-in color picker, row height, day and employee column widths, cell text size, shift cell display (time range, duration or both), position display and weekend highlighting.

## How the pieces divide the work

| Part | Responsibility | What it does not do |
|---|---|---|
| Local model: Qwen3.5-9B via LLamaSharp | Optional conversion of natural-language schedule descriptions and text commands into structured JSON, and optional narrative text. Output is constrained by static GBNF grammars and validated by application code. | It never writes schedule assignments directly. It has no database, file, shell or network tools, and receives only prompts built by the application. |
| Solver: Google OR-Tools CP-SAT | Calculates assignments for a confirmed planning task, enforces mandatory hard constraints and optimizes weighted soft objectives within the configured time limit. | It does not interpret text and is not called for manual edits. |
| Independent check: `ScheduleValidator` / `PlanningEvaluator` | Evaluates every solver result against mandatory constraints before a proposal is saved, and supplies fairness and soft-violation information for the report. | It does not replace the solver or approve a schedule for the user. |
| Application and manual editing | Builds the solver problem, manages documents, versions, approval and history, runs the grid and dialogs, and generates factual descriptions. | It does not use the model for deterministic features; manual editing, explicit demand/rules, calculation, versions and factual descriptions all work without a model. |

```text
Description text
      |
      v
Local model (optional, GBNF-constrained JSON)
      |
      v
Application validation, clarifications, unsupported requirements
      |
      v
Confirmed planning task
      |
      v
OR-Tools CP-SAT
      |
      v
Independent mandatory-constraint check
      |
      v
Proposal or draft update in the SQLite document
```

### Valid, preferred and proven optimal

- A **valid** schedule satisfies the mandatory hard constraints of the current planning model. Soft preferences do not make a schedule invalid; they affect the objective and fairness report. Manual edits can introduce conflicts, which the grid shows; approving a draft with conflicts asks for confirmation and records the violation count on the active version.
- A **preferred** schedule is a feasible schedule with a better weighted objective, including fairness weights and "Minimize changes" when configured.
- **Proven optimal** means the solver reported status `Optimal`: no schedule with a better objective value exists for the configured model. The calculation report shows the status, objective value, best bound, wall time, fairness and violation counts. If the time limit is reached first, the status is `Feasible`: the schedule is valid, but optimality is not proven. Other outcomes are `Infeasible`, `Unknown`, `Cancelled` and `Error`.
- "Best option for the current settings" in the calculation result dialog refers to that model. It is not a promise of legal or labor-law compliance, and Rosterithm does not know rules you did not configure.

## Screenshots

The screenshots show the real WPF application with the included demo document, a fictional six-employee coffee roaster. The May 2026 draft was calculated by the CP-SAT solver with status `Optimal`, objective and best bound `1373`, zero hard violations and a wall time of `0.78 s`.

<p align="center">
  <img src="docs/screenshots/main-dark.png" alt="Rosterithm main window in dark theme showing the same May 2026 schedule" width="720">
</p>

<p align="center">
  <img src="docs/screenshots/calculation-result.png" alt="Calculation result dialog showing an optimal schedule, fairness spread, solver status, objective, best bound and wall time" width="720">
</p>

The screenshots use compact per-user appearance settings so more of the month fits in the grid: row height 40, day column width 84, employee column width 240, cell font size 12, positions hidden and weekends highlighted. Light and dark use the built-in palettes. The demo file stores schedule data, not appearance settings.

## Quick start

Rosterithm is at version `1.0.0` in the source tree. The release workflow regenerates `CHANGELOG.md` and the release notes from Conventional Commits, then builds `Rosterithm-<version>-x64.msi`, `Rosterithm-<version>-win-x64.zip` and `SHA256SUMS.txt` when a version tag is pushed or the workflow is started manually with a version. Check the [Releases page](https://github.com/yegor-pelykh/Rosterithm/releases) for a published build. If no build is available there yet, use [Build from source](#build-from-source).

### Use a prebuilt package (when available)

1. Install the .NET 10 Desktop Runtime (Windows x64) if it is not already present. The MSI checks for 64-bit Windows and the presence of the Windows Desktop Runtime folder, and reports a missing runtime; the portable ZIP also needs the .NET 10 Desktop Runtime.
2. Download the MSI or portable ZIP and `SHA256SUMS.txt` from the Releases page. Verify the checksum before running an unsigned binary, for example:
   ```powershell
   Get-FileHash .\Rosterithm-1.0.0-x64.msi -Algorithm SHA256
   ```
   The MSI is not code-signed, so Windows SmartScreen may show a warning.
3. Run the MSI to install Rosterithm per user into `%LOCALAPPDATA%\Programs\Rosterithm` with a Start menu shortcut and an entry in "Installed apps". Administrator rights are not required. Uninstalling removes the application but keeps your data in `%LOCALAPPDATA%\Rosterithm`. The portable ZIP can be extracted and started with `Rosterithm.Desktop.exe`.
4. On first launch Rosterithm opens the home screen with the interface language taken from Windows (`ru`, `uk` or `en`; other languages fall back to English), the light theme, no selected model and no recent documents. Choose "New" (`Ctrl+N`), enter the organization name and add employees.
5. Choose one of two routes:
   - Without AI: open "Month employees..." and "Calculation settings..." to configure the month, demand, rules and preferences, then press "Calculate schedule...".
   - With AI: open "Settings", choose the Model tab and select or download the Qwen3.5-9B GGUF file, then use "Create from description...".
6. Review the draft in the grid, fix anything manually if needed, compare versions and press "Approve schedule" to make it the active schedule.
7. Save the document (`Ctrl+S`). Everything is written into the `.rosterithm` file. Other shortcuts: `Ctrl+O` (open) and `Ctrl+Shift+S` (save as).

### Try the demo document

Open [Northside Coffee Roasters.rosterithm](<docs/demo/Northside Coffee Roasters.rosterithm>) to explore a real document without creating one first. It contains six fictional employees, an approved April 2026 schedule and a May 2026 draft calculated as optimal. It needs no model.

## Build from source

Prerequisites: Windows 11 x64 with the .NET 10 SDK (`net10.0` and `net10.0-windows`), Git and PowerShell 5.1 or PowerShell 7.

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

The version passed to `build-installer.ps1` must match `Directory.Build.props`; outputs go under `artifacts/`. The framework-dependent `win-x64` publish output is about 175 MB across 81 files (measured for the current source tree), and the MSI wraps that folder. Neither package includes the model or CUDA, both are unsigned, and PDB symbol files remain in the standard publish output. Legacy development snapshots can be converted with the separate `tools/Rosterithm.DocumentConverter` utility, which is not part of the solution.

Release notes and `CHANGELOG.md` are generated from Conventional Commits by `scripts/update-changelog.ps1` using a pinned `git-cliff` binary. The release workflow commits the changelog update to `main` and uses the generated section as the GitHub release body.

The project intentionally has no automated test project. CI (`.github/workflows/ci.yml`) runs `dotnet tool restore`, `dotnet build Rosterithm.sln -c Release` and `.\scripts\check-format.ps1` on `windows-latest` for pushes to `main` and pull requests.

## Local model (optional)

The model is optional. Rosterithm can download it from Settings or use an existing GGUF file.

| Property | Value |
|---|---|
| Model | Qwen3.5-9B, GGUF `Q4_K_M` |
| Repository | `unsloth/Qwen3.5-9B-GGUF` on Hugging Face |
| File | `Qwen3.5-9B-Q4_K_M.gguf` |
| Revision | `3885219b6810b007914f3a7950a8d1b469d598a5` |
| Size | 5,680,522,464 bytes (5.29 GiB) |
| SHA-256 | `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8` |
| License | Apache-2.0 |
| Included in packages | No |

In Settings, open the Model tab to choose a folder and start the download. The download verifies the pinned SHA-256, checks free disk space, shows progress, supports cancellation and resumes a partial download through a `.part` file. A checksum mismatch deletes the downloaded file. The download is the only operation in the app that uses the network, and it only happens when you ask for it.

The runtime is LLamaSharp 1.1.2 with Vulkan and CPU native backends. "Auto" tries Vulkan first and falls back to CPU. Context size can be 16384 or 32768 tokens (default 32768), and the CPU thread count is configurable. The model is loaded once and reused; requests are serialized. CUDA is not part of the standard package. Without a model, documents, employees, manual editing, structured demand/rules, calculation, versions and factual schedule descriptions all continue to work.

## System requirements

- Windows 11 x64 is the primary supported environment; 64-bit Windows is required. Rosterithm is a WPF desktop app and does not run on macOS, Linux or 32-bit Windows.
- .NET 10 Desktop Runtime (Windows x64) for the framework-dependent packages, or the .NET 10 SDK to build from source.
- Free disk space for the app (about 175 MB installed) plus about 5.3 GiB if you download the model. The download checks available space before starting.
- A Vulkan-capable GPU is recommended for AI features. CPU fallback works but is noticeably slower. CUDA is not included.
- The 5.3 GiB model must be loaded into memory or VRAM. The app does not enforce a fixed RAM minimum and reports an out-of-memory error if loading fails; 16 GB of system RAM is a comfortable baseline, while 8 GB may be tight.
- No internet connection is needed for normal work. Internet access is needed only when you download the model.

Dark theme support for native Windows file dialogs and window title bars relies on Windows 11 theming APIs. On older Windows versions those native elements may keep the system appearance while the WPF interface remains themed.

## Documents, settings and local data

A `.rosterithm` document is a single SQLite database with `PRAGMA application_id = 0x52535448` and `PRAGMA user_version = 1`. It stores the organization, employees, periods, schedule versions, version employee snapshots, assignments (including the night window in the planning configuration), AI requests and confirmed interpretations, and calculation reports. The complete schema is created directly for a new document; there is no public migration history. A document whose schema is not version `1` is refused for writing without modifying the file. Development snapshots can be converted explicitly with the separate utility in `tools/Rosterithm.DocumentConverter`.

While a document is open, Rosterithm works on a session copy in `%LOCALAPPDATA%\Rosterithm\Working\<guid>\document.db` in WAL mode. The target file is protected by a lock in `%LOCALAPPDATA%\Rosterithm\Locks`. Saving performs a WAL checkpoint, checks `integrity_check`, produces a self-contained snapshot in `journal_mode=DELETE`, verifies it again, flushes to disk and atomically replaces the target. The previous file fingerprint (length and SHA-256) is checked before saving, so an external modification causes an `ExternalChange` error instead of overwriting someone else's changes.

Rosterithm stores its files under `%LOCALAPPDATA%\Rosterithm`:

| Path | Purpose |
|---|---|
| `settings.json` | Interface language, model path, context size, CPU threads, backend and appearance settings |
| `recent-documents.json` | Up to ten recent document paths, display names and open times |
| `Working\<guid>\document.db` | Temporary working copy of the open document, removed on close; orphaned marked copies are cleaned when a later session directory is created; `session.lock` is the per-session marker |
| `Locks\*.lock` | Advisory lock files for documents open in a Rosterithm instance |
| User-selected model folder | Qwen3.5-9B GGUF file and temporary `.part` download file |

Settings and recent documents are written via temporary files with a short-lived lock file. Schedule documents can be saved to any folder with the `.rosterithm` extension. Appearance settings are per-user and are not written into documents. On first launch without `settings.json`, the interface language is resolved from the Windows UI language (`ru`, `uk` or `en`); other languages fall back to English, and the default theme is light.

**Backup and transfer:** copy the `.rosterithm` file. It is self-contained and can be moved between computers with the same schema version; appearance and model settings stay on the original computer. Close the document or save before copying. Document locks prevent two Rosterithm instances from writing the same file at once, but they are advisory for cooperative use and do not replace Windows file permissions.

**Network:** the application code contains no telemetry, analytics, update checks or cloud API calls. The only outbound HTTP request is the explicit Qwen3.5-9B download from the pinned Hugging Face URL when you start it. There are no accounts and no cloud sync. Report security issues privately as described in [SECURITY.md](SECURITY.md).

## Project layout

| Path | Responsibility |
|---|---|
| `src/Rosterithm.Domain` | Employees, collectives, periods, schedule assignments, versions, validation, conflicts, planning configuration |
| `src/Rosterithm.Application` | Document workspace, scenarios, planning/calculation services, AI orchestration, description generation, settings models |
| `src/Rosterithm.AI` | LLamaSharp runtime, model catalog and download, prompts, GBNF grammars, text interpretation and narrative writing |
| `src/Rosterithm.Scheduling` | OR-Tools CP-SAT model, constraints, fixes, context and independent evaluation |
| `src/Rosterithm.Infrastructure` | SQLite document store and session, first-version schema, repositories, settings store, locking and working copies |
| `src/Rosterithm.Desktop` | WPF views and view models, theming, localization, dialogs, composition root |
| `tools/Rosterithm.DocumentConverter` | Separate conversion utility for development snapshots, intentionally not in the solution |
| `scripts/` | Publish, installer, changelog, format and format-check scripts |
| `docs/` | Screenshots, demo document, donation page and detailed limitations |
| `.github/workflows/` | CI build/format check and release workflow with generated changelog and release notes |

`Application` has no dependency on LLamaSharp, OR-Tools, SQLite or WPF. `Desktop` references the implementation projects only to wire them in `CompositionRoot.cs`. Source code and releases are hosted at [github.com/yegor-pelykh/Rosterithm](https://github.com/yegor-pelykh/Rosterithm). Use [GitHub Issues](https://github.com/yegor-pelykh/Rosterithm/issues) for bug reports and feature requests.

## Limitations and FAQ

### Known limitations

- The manual grid supports one work interval per employee per day and whole-day absences (vacation, sick leave). Custom statuses, partial-day absences and multiple intervals per day are not implemented.
- Demand is one working interval per weekday or date exception; demand intervals that cross midnight are not supported, although employee shifts can cross midnight within allowed work slots.
- Text interpretation uses the selected month and year as the period. Missing details become clarifications, unsupported requirements block confirmation, names and positions are not translated automatically, and cycle anchor dates in AI-created plans must lie inside the selected month. Cycle instructions in both description modes can target one named employee, several named employees or all employees in the current list. Numeric rule clarifications show the rejected value, the allowed limit and direct contradictions between rules, such as a monthly minimum that exceeds what the daily maximum allows. Calculation diagnostics combine deterministic checks for numeric rules, demand, cycles, availability, positions, fixed cells and previous-period context with diagnostic CP-SAT probes when an infeasibility cause is not covered by the deterministic checks. AI diagnosis suggestions are auxiliary: only changes that pass schema validation and a trial solver run are marked as confirmed, and the AI help is not a proof of infeasibility. Blocked review pages in both text description modes hide non-applicable apply actions, offer a primary Edit text action and an optional AI command-fix helper; its suggestions are always shown as unverified assumptions.
- Partial recalculation fixes all cells outside the chosen area, including empty cells. Existing shifts crossing the boundary require expanding the area; full-month regeneration requires explicit selection and confirmation.
- Previous-period context uses only the active schedule of the previous month. It accounts for carry-over night shifts, rest and consecutive work runs, but does not carry a long absence into the next month automatically.
- The optional model narrative is limited to 6 minutes and 3000 tokens and is not guaranteed to be exact; the factual summary generated by the application is the reference. Descriptions are exported or copied, not stored in the document.
- Schedule export covers only the currently selected version. Excel export contains static formatted values without formulas; PNG export is one cropped image of the whole month (no pagination), so very large rosters produce a tall image and Excel is recommended for multi-page printing. Direct printing from the app, PDF and JPEG export are not included. Export colors and options are stored per user in `settings.json`; the export language defaults to the UI language on each open.
- The local model needs a Vulkan-capable GPU for comfortable use. CPU fallback works, but requests take seconds and cancellation during prompt prefill is delayed until the prefill chunk finishes.
- Rosterithm checks the rules you configure, not labor law. A solver `Optimal` result proves optimality only for the current model and settings.
- Packages do not include CUDA, the model file or a code-signing certificate. PDB symbols remain in the release output. There is no cloud sync, server edition or multi-user simultaneous editing.

See [docs/LIMITATIONS.md](docs/LIMITATIONS.md) for the full list, including supported and unsupported text commands and edge cases.

### FAQ

**Do I need the local model?** No. Manual editing, explicit demand and rules, calculation, versions and factual schedule descriptions work without it. The model only adds natural-language input, text commands and optional narrative descriptions.

**Does it work offline?** Yes. Internet access is needed only if you choose to download the model from Hugging Face.

**Where is my data stored?** Organization data, employees, schedules, saved AI requests and calculation reports stay in the local `.rosterithm` file. Settings and recent document paths stay in `%LOCALAPPDATA%\Rosterithm`. Nothing is uploaded.

**Can I open one document on two computers?** Copy the `.rosterithm` file, but do not edit the same file from two computers at once. Rosterithm has no multi-user merge; its lock is advisory on one machine.

**Is a calculated schedule legally compliant?** Rosterithm can enforce configured rest, hours, availability, demand and preference rules, but it does not know your local labor law or contracts. Check the rules and the result before approving a schedule.

## Support the project

Rosterithm is maintained by one person with no company, ads, paid tier or telemetry. If it saves you time, you can chip in with crypto. Donations are optional, one-time and do not buy features, priority or influence; Rosterithm stays free for everyone. See [Ways to donate, QR codes, and a few honest answers](DONATE.md), or open the [donation page](https://yegor-pelykh.github.io/Rosterithm/donate/) for the same addresses with copy buttons and QR codes. `.github/FUNDING.yml` points the GitHub Sponsor button to `DONATE.md`.

Not planning to donate? A star, a bug report, or sharing the project helps too.

## Contributing and documentation

Bug reports, feature suggestions, documentation improvements and focused pull requests are welcome. The project is maintained by Yegor Pelykh (yegor.dev@gmail.com). It intentionally has no automated test project: changes are verified by a Release build, the formatting check, temporary verification harnesses kept outside the repository and manual scenarios, and CI runs the build and formatting check on pushes to `main` and on every pull request. Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request and follow the [Code of Conduct](CODE_OF_CONDUCT.md). Never attach real employee data or real `.rosterithm` documents to public issues or pull requests. Report vulnerabilities privately according to [SECURITY.md](SECURITY.md).

| Document | Contents |
|---|---|
| [Contributing](CONTRIBUTING.md) | Ways to help, coding conventions, localization, pull request process |
| [Code of Conduct](CODE_OF_CONDUCT.md) | Expected behavior and enforcement |
| [Security Policy](SECURITY.md) | Supported versions, private reporting, security design |
| [Support](SUPPORT.md) | Where to ask questions and what information to include |
| [Limitations](docs/LIMITATIONS.md) | Detailed scheduling, AI, text-command and packaging limitations |
| [Changelog](CHANGELOG.md) | Release history generated from Conventional Commits |
| [Third-Party Notices](THIRD_PARTY_NOTICES.md) | Dependency versions, licenses and upstream projects |
| [Donation page](https://yegor-pelykh.github.io/Rosterithm/donate/) | Web page with crypto addresses, copy buttons and QR codes |
| [Donation guide](docs/donate/README.md) | How the donation page is published and maintained, including QR code regeneration |

## License

Rosterithm is released under the [BSD 2-Clause License](LICENSE).

Third-party components keep their own licenses: LLamaSharp and CommunityToolkit.Mvvm are MIT, Google OR-Tools and the Qwen3.5-9B model are Apache-2.0, Microsoft.Data.Sqlite and Microsoft.Extensions.DependencyInjection are MIT. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the full component list, versions, licenses and upstream links.

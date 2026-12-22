# Rosterithm

[![License: BSD-2-Clause](https://img.shields.io/badge/license-BSD--2--Clause-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4.svg)](#system-requirements)

Rosterithm is a local-first Windows desktop app for building monthly work schedules in small teams. Describe the month in plain language or enter demand and rules by hand, let Google OR-Tools CP-SAT calculate the shifts, then review, edit and approve the result in a desktop grid. Everything lives in one `.rosterithm` file on your computer: no account, no cloud, no telemetry.

[Quick start](#quick-start) | [What it does](#what-it-does) | [Build from source](#build-from-source) | [Limitations and FAQ](#limitations-and-faq) | [Support the project](DONATE.md)

<p align="center">
  <img src="docs/screenshots/main-light.png" alt="Rosterithm main window in light theme showing a calculated May 2026 schedule for the fictional Northside Coffee Roasters collective" width="720">
</p>

## What it does

A schedule is more than a grid of names and hours. It is a set of promises to people: enough rest, fair weekends, a day off when it matters. Rosterithm takes those promises seriously and handles the arithmetic.

- **Plan from a description (optional AI).** Write the month in Russian, Ukrainian or English, up to 4000 characters. The local Qwen3.5-9B model turns it into GBNF-constrained JSON; Rosterithm validates the result, shows a readable summary, asks about missing details and lists unsupported requests separately. After you confirm, CP-SAT builds a draft. When a result is not ideal, an optional AI diagnosis explains likely causes and suggests fixes, and suggestions are marked as confirmed only after a trial CP-SAT run.
- **Set the rules directly.** Configure demand by weekday and date exceptions, minimum headcount by position, limits on consecutive work days, rest, monthly and daily hours and work days, work/off cycles, "work together" and "do not work together" rules, soft preferences, priorities, the night window, a time limit and objective weights. No model is needed for any of this.
- **Edit by hand and keep history.** The daily grid shows employees, shift intervals, statuses (work, day off, vacation, sick leave), night shifts that run into the next day, conflicts and totals. Shifts use 30-minute steps and can last up to 24 hours. The active schedule is read-only; editing it creates a draft. Compare any two versions, approve or reject a draft, or restore an archived version as a new active revision.
- **Change only part of the month.** Pick employees and a date range, and cells outside the area stay unchanged, including empty ones. A shift that crosses the boundary means expanding the area, and a full-month recalculation needs an explicit choice and confirmation. The "Minimize changes" weight keeps the current schedule stable where possible. Calculation also reads the active schedule of the previous month for carry-over night shifts, minimum rest and consecutive work runs, and warns when that source changes later.
- **Describe and export the result.** Rosterithm writes a factual summary of the open version in Russian, Ukrainian or English without AI; copy it or save it as `.txt` or `.md`. The local model can optionally turn that summary into a connected narrative, while the factual part stays the reference. Export the current version to an Excel workbook (`.xlsx`) with the landscape grid, legend, totals and conflicts/warnings on separate sheets, or to a single A4/A3 landscape PNG at 300 DPI. Export text defaults to the UI language, all eleven schedule colors can be customized from the light theme defaults, and work cells can show time range, duration or both. Export is read-only.
- **Fit it to your team.** The Month employees and Calculation settings dialogs have Import settings and Export settings in their actions menu, with versioned JSON files that tolerate unknown or missing keys between app versions and link employees by identifier with full-name and position fallback. The interface comes in Russian, Ukrainian and English, with the first language taken from Windows and English as the fallback. Light and dark themes, eleven grid colors, row height, column widths, cell text size, shift cell display, position display and weekend highlighting are adjustable.

## How the pieces divide the work

| Part | Responsibility | What it does not do |
|---|---|---|
| Local model: Qwen3.5-9B via LLamaSharp | Optional conversion of natural-language schedule descriptions and text commands into structured JSON, and optional narrative text. Output is constrained by static GBNF grammars and validated by application code. | It never writes schedule assignments directly. It has no database, file, shell or network tools, and receives only prompts built by the application. |
| Solver: Google OR-Tools CP-SAT | Calculates assignments for a confirmed planning task, enforces mandatory hard constraints and optimizes weighted soft objectives within the configured time limit. | It does not interpret text and is not called for manual edits. |
| Independent check: `ScheduleValidator` / `PlanningEvaluator` | Evaluates every solver result against mandatory constraints before a proposal is saved, and supplies fairness and soft-violation information for the report. | It does not replace the solver or approve a schedule for the user. |
| Application and manual editing | Builds the solver problem, manages documents, versions, approval and history, runs the grid and dialogs, and generates factual descriptions. | It does not use the model for deterministic features; manual editing, explicit demand/rules, calculation, versions and factual descriptions all work without a model. |

The path from a text description to a schedule is short:

1. **You describe the month** in plain language.
2. **The local model (optional)** turns the text into GBNF-constrained JSON.
3. **Rosterithm validates it**, shows a readable summary, asks clarifications and lists unsupported requests.
4. **You confirm the planning task.**
5. **OR-Tools CP-SAT** calculates the schedule.
6. **An independent check** verifies the mandatory constraints.
7. **The result** becomes a proposal or a draft update in the `.rosterithm` document.

### Valid, preferred and proven optimal

- A **valid** schedule satisfies the mandatory hard constraints of the current planning model. Soft preferences affect the objective and fairness report, not validity. Manual edits can introduce conflicts, which the grid shows; approving a draft with conflicts asks for confirmation and records the violation count on the active version.
- A **preferred** schedule is a feasible schedule with a better weighted objective, including fairness weights and "Minimize changes" when configured.
- **Proven optimal** means the solver reported status `Optimal`: no schedule with a better objective value exists for the configured model. The report shows the status, objective value, best bound, wall time, fairness and violation counts. If the time limit is reached first, the status is `Feasible`: the schedule is valid, but optimality is not proven. Other outcomes are `Infeasible`, `Unknown`, `Cancelled` and `Error`. "Best option for the current settings" refers to that model, not to legal or labor-law compliance: Rosterithm does not know rules you did not configure.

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

Rosterithm is at version `1.1.0` in the source tree. The release workflow regenerates `CHANGELOG.md` and release notes from Conventional Commits, then builds `Rosterithm-<version>-x64.msi`, `Rosterithm-<version>-win-x64.zip` and `SHA256SUMS.txt` when a version tag is pushed or the workflow is started manually with a version. Check the [Releases page](https://github.com/yegor-pelykh/Rosterithm/releases) for a published build; if none is available yet, use [Build from source](#build-from-source).

### Use a prebuilt package (when available)

1. Install the .NET 10 Desktop Runtime (Windows x64) if it is not already present. The MSI checks for 64-bit Windows and the Windows Desktop Runtime folder and reports a missing runtime; the portable ZIP also needs the runtime.
2. Download the MSI or ZIP and `SHA256SUMS.txt` from the Releases page, and verify the checksum before running an unsigned binary:
   ```powershell
   Get-FileHash .\Rosterithm-1.1.0-x64.msi -Algorithm SHA256
   ```
   The MSI is not code-signed, so Windows SmartScreen may show a warning.
3. Run the MSI to install per user into `%LOCALAPPDATA%\Programs\Rosterithm` with a Start menu shortcut and an entry in "Installed apps". Administrator rights are not required, and uninstalling keeps your data in `%LOCALAPPDATA%\Rosterithm`. The portable ZIP can be extracted and started with `Rosterithm.Desktop.exe`.
4. On first launch, choose "New" (`Ctrl+N`), enter the organization name and add employees. Then either configure "Month employees..." and "Calculation settings..." and press "Calculate schedule...", or select or download the model in "Settings" and use "Create from description...". Review the draft, press "Approve schedule" and save (`Ctrl+S`). Other shortcuts: `Ctrl+O` (open) and `Ctrl+Shift+S` (save as).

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

Run without a separate build step: `dotnet run --project src\Rosterithm.Desktop -c Release`. Formatting tools are pinned in `.config/dotnet-tools.json`:

```powershell
dotnet tool restore
.\scripts\format.ps1
.\scripts\check-format.ps1
```

Publish the portable folder and build the installer:

```powershell
.\scripts\publish-win-x64.ps1
.\scripts\build-installer.ps1 -Version 1.1.0
```

The version passed to `build-installer.ps1` must match `Directory.Build.props`; outputs go under `artifacts/`. The framework-dependent `win-x64` publish output is about 175 MB across 81 files, and the MSI wraps that folder. Neither package includes the model or CUDA, both are unsigned, and PDB symbol files remain in the publish output. Legacy development snapshots can be converted with the separate `tools/Rosterithm.DocumentConverter` utility, which is not part of the solution.

The project intentionally has no automated test project. CI (`.github/workflows/ci.yml`) runs `dotnet tool restore`, `dotnet build Rosterithm.sln -c Release` and `.\scripts\check-format.ps1` on `windows-latest` for pushes to `main` and pull requests. Release notes and `CHANGELOG.md` are generated from Conventional Commits by `scripts/update-changelog.ps1` using a pinned `git-cliff` binary; the release workflow commits the changelog update to `main` and uses the generated section as the GitHub release body.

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

In Settings, open the Model tab to choose a folder and start the download. The download verifies the pinned SHA-256, checks free disk space, shows progress, supports cancellation and resumes a partial download through a `.part` file; a checksum mismatch deletes the downloaded file. It is the only operation in the app that uses the network, and it only happens when you ask for it.

The runtime is LLamaSharp 1.1.2 with Vulkan and CPU native backends. "Auto" tries Vulkan first and falls back to CPU. Context size can be 16384 or 32768 tokens (default 32768), and the CPU thread count is configurable. The model is loaded once and reused; requests are serialized. CUDA is not part of the standard package. Without a model, documents, employees, manual editing, structured demand/rules, calculation, versions and factual schedule descriptions all continue to work.

## System requirements

- Windows 11 x64 is the primary supported environment; 64-bit Windows is required. Rosterithm is a WPF desktop app and does not run on macOS, Linux or 32-bit Windows.
- .NET 10 Desktop Runtime (Windows x64) for the framework-dependent packages, or the .NET 10 SDK to build from source.
- Free disk space for the app (about 175 MB installed) plus about 5.3 GiB if you download the model. The download checks available space before starting.
- A Vulkan-capable GPU is recommended for AI features. CPU fallback works but is noticeably slower. CUDA is not included.
- The 5.3 GiB model must be loaded into memory or VRAM. The app does not enforce a fixed RAM minimum and reports an out-of-memory error if loading fails; 16 GB of system RAM is a comfortable baseline, while 8 GB may be tight.
- No internet connection is needed for normal work. Internet access is needed only when you download the model.
- Dark theme support for native Windows file dialogs and window title bars relies on Windows 11 theming APIs. On older Windows versions those native elements may keep the system appearance while the WPF interface remains themed.

## Documents, settings and local data

A `.rosterithm` document is a single SQLite database with `PRAGMA application_id = 0x52535448` and `PRAGMA user_version = 1`. It stores the organization, employees, periods, schedule versions, employee snapshots, assignments, saved AI requests and calculation reports. A new document gets the complete schema directly; there is no public migration history, and a document whose schema is not version `1` is refused for writing without modifying the file. Development snapshots can be converted explicitly with the separate `tools/Rosterithm.DocumentConverter` utility. See [SECURITY.md](SECURITY.md) for the document safety model.

While a document is open, Rosterithm works on a session copy in `%LOCALAPPDATA%\Rosterithm\Working\<guid>\document.db` in WAL mode, protected by an advisory lock in `%LOCALAPPDATA%\Rosterithm\Locks`. Saving checks `integrity_check`, produces a self-contained snapshot, flushes it to disk and atomically replaces the target, but only after the previous file fingerprint (length and SHA-256) matches; an external modification causes an `ExternalChange` error instead of a silent overwrite.

Settings live in `%LOCALAPPDATA%\Rosterithm`: `settings.json` holds language, model path, inference settings and appearance settings; `recent-documents.json` keeps up to ten recent paths, display names and open times; `Working\<guid>\document.db` is the temporary working copy, removed on close, with orphaned copies cleaned later; `Locks\*.lock` are advisory locks. The model file and `.part` download live in the folder you choose. Appearance settings are per-user and are not written into documents. On first launch without `settings.json`, the interface language comes from Windows (`ru`, `uk` or `en`); other languages fall back to English, and the default theme is light.

**Backup and transfer:** copy the `.rosterithm` file. It is self-contained and can be moved between computers with the same schema version; appearance and model settings stay on the original computer. Close the document or save before copying. Document locks are advisory for cooperative use and do not replace Windows file permissions.

**Network:** the application code contains no telemetry, analytics, update checks or cloud API calls. The only outbound HTTP request is the explicit Qwen3.5-9B download from the pinned Hugging Face URL when you start it. There are no accounts and no cloud sync.

**Security:** if you find a security problem, please do not publish it or discuss it in public. Do not open a public issue, discussion or pull request. Security reports and all discussion about them go only by email to the maintainer, Yegor Pelykh, at yegor.dev@gmail.com; we will sort it out privately. See [SECURITY.md](SECURITY.md) for the reporting process and security model.

## Project layout

`src/` contains `Rosterithm.Domain` (entities, validation, conflicts, planning configuration), `Rosterithm.Application` (workspace, planning, AI orchestration, descriptions, settings, XLSX export), `Rosterithm.AI` (LLamaSharp runtime, model download, prompts, GBNF grammars), `Rosterithm.Scheduling` (CP-SAT model and independent evaluator), `Rosterithm.Infrastructure` (SQLite storage, settings, locking, working copies) and `Rosterithm.Desktop` (WPF views, localization, composition root, PNG export). `Application` has no dependency on LLamaSharp, OR-Tools, SQLite or WPF; `Desktop` wires implementations in `CompositionRoot.cs`. `tools/Rosterithm.DocumentConverter` is a separate utility not in the solution. See [CONTRIBUTING.md](CONTRIBUTING.md) for the full architecture boundaries. Source code and releases are hosted at [github.com/yegor-pelykh/Rosterithm](https://github.com/yegor-pelykh/Rosterithm); use [GitHub Issues](https://github.com/yegor-pelykh/Rosterithm/issues) for bug reports and feature requests.

## Limitations and FAQ

### Known limitations

- The manual grid supports one work interval per employee per day and whole-day absences (vacation, sick leave). Custom statuses, partial-day absences and multiple intervals per day are not implemented. Demand is one working interval per weekday or date exception; demand intervals that cross midnight are not supported.
- Text interpretation uses the selected month and year as the period. Missing details become clarifications, unsupported requirements block confirmation, names and positions are not translated automatically, and cycle anchor dates in AI-created plans must lie inside the selected month. Calculation diagnostics combine deterministic checks with CP-SAT probes; AI diagnosis suggestions are auxiliary, and only changes that pass schema validation and a trial solver run are marked as confirmed.
- Partial recalculation fixes all cells outside the chosen area, including empty cells; shifts crossing the boundary require expanding the area, and full-month regeneration requires explicit confirmation. Previous-period context uses only the active schedule of the previous month and does not carry a long absence into the next month automatically.
- The optional model narrative is limited to 6 minutes and 3000 tokens and is not guaranteed to be exact; the factual summary generated by the application is the reference. Descriptions are exported or copied, not stored in the document.
- Schedule export covers only the selected version. Excel export contains static formatted values without formulas; PNG export is one cropped image of the whole month without pagination, so very large rosters produce a tall image and Excel is recommended for multi-page printing. Direct printing from the app, PDF and JPEG export are not included.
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

Rosterithm is maintained by one person with no company, ads, paid tier or telemetry. If it saves you time, you can chip in with crypto. Donations are optional, one-time and do not buy features, priority or influence; Rosterithm stays free for everyone. See [Ways to donate, QR codes, and a few honest answers](DONATE.md), or open the [donation page](https://yegor-pelykh.github.io/Rosterithm/donate/) for the same addresses with copy buttons and QR codes. `.github/FUNDING.yml` points the GitHub Sponsor button to `DONATE.md`. Not planning to donate? A star, a bug report, or sharing the project helps too.

## Contributing and documentation

Bug reports, feature suggestions, documentation improvements and focused pull requests are welcome. The project is maintained by Yegor Pelykh (yegor.dev@gmail.com). It intentionally has no automated test project: changes are verified by a Release build, the formatting check, temporary verification harnesses kept outside the repository and manual scenarios, and CI runs the build and formatting check on pushes to `main` and on every pull request. Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request and follow the [Code of Conduct](CODE_OF_CONDUCT.md). Never attach real employee data or real `.rosterithm` documents to public issues or pull requests. If you find a security issue, do not discuss it publicly and do not open a public issue, discussion or pull request: report it only by email to yegor.dev@gmail.com as described in [SECURITY.md](SECURITY.md).

| Document | Contents |
|---|---|
| [Contributing](CONTRIBUTING.md) | Ways to help, coding conventions, localization, pull request process |
| [Code of Conduct](CODE_OF_CONDUCT.md) | Expected behavior and enforcement |
| [Security Policy](SECURITY.md) | Supported versions, private email reporting, security design |
| [Support](SUPPORT.md) | Where to ask questions and what information to include |
| [Limitations](docs/LIMITATIONS.md) | Detailed scheduling, AI, text-command and packaging limitations |
| [Changelog](CHANGELOG.md) | Release history generated from Conventional Commits |
| [Third-Party Notices](THIRD_PARTY_NOTICES.md) | Dependency versions, licenses and upstream projects |
| [Donation page](https://yegor-pelykh.github.io/Rosterithm/donate/) | Web page with crypto addresses, copy buttons and QR codes |
| [Donation guide](docs/donate/README.md) | How the donation page is published and maintained, including QR code regeneration |

## License

Rosterithm is released under the [BSD 2-Clause License](LICENSE).

Third-party components keep their own licenses: LLamaSharp and CommunityToolkit.Mvvm are MIT, Google OR-Tools and the Qwen3.5-9B model are Apache-2.0, Microsoft.Data.Sqlite and Microsoft.Extensions.DependencyInjection are MIT. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the full component list, versions, licenses and upstream links.

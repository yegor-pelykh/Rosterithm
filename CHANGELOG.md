# Changelog

All notable changes to Rosterithm are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-18

### Added

- Windows desktop application on .NET 10 and WPF with MVVM, dependency injection and a light/dark theme.
- Interface localization into Russian, Ukrainian and English with automatic initial language selection from Windows and English fallback.
- Self-contained SQLite documents (`*.rosterithm`) with schema version 6, automatic migrations from versions 1 to 5, pre-migration backups, document locks, atomic save and external-change detection.
- Organization and employee management, employee archiving, period rosters with availability dates and version employee snapshots.
- Manual daily schedule grid with work, day off, vacation and sick leave statuses, 30-minute time steps, shifts up to 24 hours, next-day night shift indication, conflict checking and approval with explicit confirmation when mandatory violations exist.
- Demand configuration by weekday and date exceptions, position minimums, numeric rules, work/off cycles, joint work/prohibition pairs, soft preferences, priority weights, fairness criteria and calculation time limit.
- OR-Tools CP-SAT schedule calculation with optimal/feasible/infeasible/unknown statuses, cancellation, independent mandatory-constraint verification and a calculation report listing unsatisfied soft rules and preferences.
- Local Qwen3.5-9B inference through LLamaSharp 0.30.0 with Vulkan and CPU backends, configurable context size and CPU threads, serialized requests, warm-up and cancellation.
- Model download from the pinned `unsloth/Qwen3.5-9B-GGUF` revision with size and SHA-256 verification and `.part` resume support.
- "Create from description" workflow with GBNF-constrained JSON interpretation, clarification prompts, explicit unsupported-requirement listing, confirmation summary and proposal version creation.
- "Edit with text" commands for direct assignment edits, rule and demand changes with separate confirmation, and area recalculation requests.
- Version history with drafts, solver proposals, active schedules, archived revisions and rejected drafts; new edition, approve, reject, restore and version comparison.
- Partial and full area recalculation with fixed cells outside the area, boundary-crossing shift handling, explicit full-month confirmation and "Minimize changes" weight.
- Previous-period context from the active schedule of the previous month, including carry-over night shifts, rest checks, consecutive work runs and stale-context notification.
- Full schedule description dialog with an application-generated factual summary in Russian, Ukrainian or English, optional local model narrative, copy, export to `.txt`/`.md` and saving descriptions inside the document.
- Appearance settings for theme, eleven grid colors with a themed color picker, row height, column widths, cell font size, position display and weekend highlighting.
- Adaptive window placement that keeps dialogs within the current monitor work area and scrollable settings tabs.
- Application icon used for windows, executable, Start menu shortcut and MSI installer.
- Framework-dependent `win-x64` publish script that keeps only Windows x64 native LLamaSharp libraries and verifies required files.
- Per-user WiX 5.0.2 MSI installer with Start menu shortcut, "Installed apps" registration, 64-bit Windows check and .NET 10 Desktop Runtime check.
- CI workflow for Release build and formatting checks, and a release workflow for building the installer, portable archive and SHA-256 checksums on version tags.
- GitHub community documentation: README, user guide, architecture, building guide, contributing guide, code of conduct, security policy, support guide, third-party notices and changelog.
- Release metadata: author, company, copyright, product description, explicit assembly and file versions, Windows application manifest and MSI publisher/ARP fields.

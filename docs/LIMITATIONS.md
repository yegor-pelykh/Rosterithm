# Limitations and edge cases

This page collects the detailed limitations summarized in the main [README](../README.md). They describe the current `1.1.0` source tree.

## Scheduling model

- The manual grid supports one work interval per employee per day, whole-day absences (vacation, sick leave) and the built-in statuses. Custom statuses, partial-day absences and multiple work intervals per day are not implemented.
- Demand is configured as one working interval per weekday or date exception. Demand intervals that cross midnight are not supported, although employee shifts can cross midnight within allowed work slots.
- Work is stored in 30-minute steps and a single shift can be up to 24 hours long.
- The active schedule is read-only. Editing an active schedule creates a draft; the active version stays unchanged until the draft is approved.
- Manual edits can create conflicts with mandatory constraints. The grid shows them, and approving a draft with conflicts asks for confirmation and records the violation count on the active version. Solver results are different: a solver proposal is created only after independent verification finds no mandatory-constraint violations.
- A night shift tail that extends past the end of a month is shown in the starting period and is not duplicated into the next month's grid. It is still used as context for the next period.
- Partial recalculation fixes all cells outside the chosen area, including empty cells. Existing shifts that cross the area boundary require expanding the area; a full-month recalculation requires an explicit choice and confirmation.
- Previous-period context is built only from the active schedule of the previous month. It accounts for carry-over night shifts, minimum rest before the first shift of the new month and runs of consecutive working days. Automatically carrying a long absence from the previous month into the next month is not performed.
- If the previous-period schedule changes later, dependent versions show a recheck warning.
- The solver optimizes the model defined by the current demand, rules, priorities, weights, time limit and context. Proven optimality applies only to that model. Rosterithm does not check legal or labor-law compliance; verify the configured rules against the requirements that apply to your organization.

## Text interpretation and text commands

### Text interpretation

- Text interpretation uses the selected month and year as the period. The model does not invent missing numbers or rules; they become clarifications with suggested answers. Unsupported requirements are listed separately and block confirmation until the description is corrected.
- Cycle anchor dates in AI-created plans must lie inside the selected month.
- Names, positions, organization names and model output are not translated automatically. Interface, request and description languages are selected independently.
- The model never receives direct database, file, shell or network tools. Its structured output is constrained by GBNF grammars and validated by application code; raw model text is not applied without validation.

### Text commands

- Text commands support direct assignment edits, numeric rule and criteria changes (including minimum and maximum hours per day), clearing numeric rules with 0, demand changes (full weekday scheme, per-weekday schemes or date exceptions, including removing exceptions with working null), position minimums, joint rules, new preferences, employee work/off cycles for one, several named employees or all listed employees (for example "1 through 1" or "2/2"; without an explicit date the cycle starts on the first day of the month), night window changes, area recalculation and combinations of concrete edits with recalculation.
- The command context shows each employee's existing availability, and work assignment edits outside it are rejected with a clarification.
- Removing preferences, cycles or joint rules, replacing preferences, changing the month roster or availability, changing the time limit or weights, shift swaps and other non-representable commands are reported as unsupported.
- Mass edits are applied sequentially, so cancelling a multi-step edit may leave the already applied part in place.
- Rule changes recalculate the open draft or create a new draft from the active schedule. After approval the conditions become the template for new empty months.
- A single description may combine concrete edits with recalculation: edits are applied first, absence edits become fixed constraints, then the schedule is recalculated within the selected area. Assignment edits alone apply immediately after confirmation.
- If recalculation leaves assignments identical, the result screen says so explicitly. Cancelling after rules or edits were applied keeps those changes and the saved AI request, creates no new calculation version and reports cancellation with changes.
- When a text command is blocked by clarifications or unsupported requirements, non-applicable apply actions are hidden, the primary action returns to editing the text, and an optional AI command-fix helper explains the problem and suggests corrected wording without applying changes automatically. Its suggestions are always shown as unverified assumptions.

### Calculation diagnostics and AI help

- Calculation diagnostics report concrete reasons and suggested actions for mandatory limits, demand capacity, availability, cycles, positions, fixed cells and previous-period context, and use short solver probe runs when a cause is not covered deterministically.
- In all calculation modes a non-ideal result offers an optional AI diagnosis based on the complete solver input snapshot. Structured AI suggestions are schema-validated and marked as confirmed only after a trial solver run; the AI help is not a proof of infeasibility.

## Descriptions and local model

- The factual part of the full schedule description is generated by the application and is available without AI. It can be copied or saved as `.txt` or `.md`. Descriptions are not stored in the document.
- The optional model narrative is based on that factual summary, is limited to 6 minutes and 3000 tokens and is not guaranteed to be exact. The factual part remains the reference because model text may retell data inaccurately.
- The local model requires a Vulkan-capable GPU for comfortable use. CPU fallback works, but requests take seconds and cancellation during prompt prefill is delayed until the prefill chunk finishes.
- Model downloads require internet access. Normal work with a selected local model does not.
- The model file is not bundled with Rosterithm and is never embedded into a schedule document.

## Schedule export

- Export applies only to the currently selected schedule version (period and version open in the main grid).
- Excel export is a formatted `.xlsx` workbook with static values, not formulas, macros or linked data. Sheet layout, print area, landscape A4/A3 setup with minimal margins, repeating header rows and employee column, and page-number footer are prepared for printing.
- PNG export is a single A4/A3 landscape image of the whole month at 300 DPI without pagination, cropped to the schedule height with minimal margins. It contains only the grid and the month/year header; legend, totals and conflicts/warnings are Excel-only. Very large rosters produce a tall image; Excel export is recommended for multi-page printing.
- Direct printing from Rosterithm, PDF export, JPEG export and legacy `.xls` are not implemented. Printing is done from Excel or an image viewer.
- Export colors default to the light theme schedule palette and can be customized independently of the on-screen Appearance colors. Page background, header chrome and borders remain light. Export options, colors and the work-cell display mode (time range, duration or both) are stored per user in `settings.json`; the main grid has its own shift display option under Appearance > Layout. The export text language defaults to the current UI language each time the dialog opens and is not persisted as an override.
- Work cells in the main grid and in exported schedules show the time range, duration or both only when at least one option is selected; the duration is always computed from the full shift and is formatted in the active/export language. Compact fractional hours such as `8.5 h` may be used in narrow exported cells, while tooltips, totals and the main grid use hours and minutes.
- Employee names, positions and organization data are written as-is and are not translated.

## Settings import and export

- The Month employees and Calculation settings dialogs expose Import settings and Export settings in the title actions menu. Files are compact UTF-8 JSON with a format marker, kind and version. Unknown keys are ignored and missing optional keys fall back to safe defaults.
- Month employees export contains the roster order, employee identity and availability dates of the open month. Import resolves each employee against the employee directory by identifier and then by normalized full name with position tie-break, so the roster always links to real directory employees. Rows with shifts cannot be dropped, archived employees cannot be newly added from a file, and availability dates must belong to the open month. Imported rows populate the dialog and are persisted only after Save, including the imported order.
- Calculation settings export contains all editable dialog settings; cycles, joint rules and preferences reference a compact employee table with identifier, full name and position. Import resolves references against the current month roster by identifier and then by full name and position. Unresolved employees block import with a message instead of creating broken references.
- Imported calculation settings populate the dialog form for review and are persisted only after Save; date-specific settings must belong to the open month.
- Settings files are not documents: they contain no schedule assignments, periods, document metadata or user application settings. They do contain employee names, positions and availability dates, so treat them as internal data when sharing.

## Packaging and platform

- Rosterithm is a Windows x64 WPF application. It does not run on macOS, Linux or 32-bit Windows.
- Prebuilt packages are framework-dependent and require the .NET 10 Desktop Runtime (x64). The MSI checks for 64-bit Windows and the presence of the Windows Desktop Runtime folder, but does not install the runtime automatically.
- The release packages do not include CUDA, the model file or a code-signing certificate. Windows SmartScreen may warn about the unsigned MSI.
- PDB symbol files remain in the standard Release publish output and packages.
- The project intentionally has no automated test project or test framework. Verification uses a Release build, the formatting check, temporary harnesses kept outside the repository and manual scenarios; CI runs the build and formatting check.
- Cloud synchronization, multi-user simultaneous editing of one document and a server edition are not supported. Document locks are advisory for cooperative use of Rosterithm and do not replace operating system file permissions.
- Dark theme support for native Windows file dialogs and window title bars relies on Windows 11 theming APIs. On older Windows versions those native elements may keep the system appearance while the WPF interface remains themed.
- Development snapshots can be converted only through the separate `tools/Rosterithm.DocumentConverter` utility, which writes a new schema version 1 file and leaves the source untouched. The application does not migrate documents automatically.

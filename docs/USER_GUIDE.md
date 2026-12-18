# Rosterithm User Guide

This guide covers installation, everyday workflows, dialogs, settings and limitations of Rosterithm 1.0. For a short overview and technical summary see the [README](../README.md).

## Installation

Rosterithm is distributed for 64-bit Windows through [GitHub Releases](https://github.com/yegor-pelykh/Rosterithm/releases) in two forms:

- **MSI installer:** per-user installation into `%LOCALAPPDATA%\Programs\Rosterithm`, with a Start menu shortcut and an entry in "Installed apps". It does not require administrator rights. Uninstalling removes the application files but keeps user data in `%LOCALAPPDATA%\Rosterithm`.
- **Portable folder:** the `win-x64` publish folder. It contains the executable, managed assemblies and native LLamaSharp and OR-Tools libraries. Start `Rosterithm.Desktop.exe` from the folder.

Both packages are framework-dependent and require the .NET 10 Desktop Runtime (Windows x64). The MSI checks for 64-bit Windows and the installed desktop runtime; if the runtime is missing, install it first. The model file and CUDA are not included in either package.

On first launch Rosterithm creates `%LOCALAPPDATA%\Rosterithm\settings.json` if needed and chooses the interface language from the Windows UI language: Russian, Ukrainian or English, with English as the fallback for other languages. You can change the language at any time in Settings; the choice is saved.

## Main window

The top command bar has New, Open, Save, Save As and Settings buttons with the shortcuts `Ctrl+N`, `Ctrl+O`, `Ctrl+S` and `Ctrl+Shift+S`.

An opened document shows:

- **Organization:** editable organization name. Changes are saved with the document.
- **Schedule file:** file path, schema version, creation and modification timestamps, and saved/unsaved state.
- **Employees:** active employee count and the "Manage employees" button.
- **Periods:** a list of month/year periods. A period displays its status (draft, solver proposal, active, active with violations, archived revision, rejected or superseded).
- **Schedule area:** version selector, action buttons, the daily grid, employee summaries and a panel of mandatory constraint violations.
- **Status bar:** operation results and hints.

### Action buttons on the schedule

The action area is arranged in logical groups:

- Create from description, Edit with text, Recalculate area.
- Roster and settings, Demand and rules, Calculation report.
- Approve, New edition, Reject, Compare versions, Full description.

Which buttons are available depends on the selected version status. Archived and rejected versions are read-only. The active version remains editable; each save records a new revision in history.

## Documents and employees

### Creating and saving a document

Use New to create a `.rosterithm` document, enter the organization name and save it to a chosen folder. The organization name can contain 1 to 120 characters and must not contain control characters. Opening a document copies it into a locked session working folder; saving writes a new self-contained snapshot and replaces the file atomically.

If another Rosterithm instance already has the document open, opening fails with a "document is already open" error. If the file was changed outside Rosterithm after it was opened, saving stops with an external-change warning and suggests Save As instead of overwriting the other change. A document created by a newer schema version is refused for writing.

### Employees

Open "Manage employees" to add, edit or archive employees. Each employee has a last name, first name and position (1 to 80 characters each). Archiving removes the employee from future period rosters but keeps them in existing schedule versions and snapshots. Archived employees are read-only.

### Periods and period rosters

Create a period by choosing a month and year. Each month/year pair can exist only once in a document. A new period starts with a draft and a roster snapshot of the active employees.

Open "Roster & settings" to:

- Add active employees to the period roster or remove them from it. An employee with existing assignments cannot be removed until those cells are cleared.
- Set availability dates for each roster employee: "Available from" and "Available to". Work outside that range is reported as a conflict.
- Change the maximum shift duration and the night window (night start and night end). Defaults are 1440 minutes (24 hours), night from 22:00 to 06:00.

Availability dates and period parameters apply to the selected draft only. Changes to the active schedule are stored as a new revision when the document is saved.

## Manual editing of the schedule

The grid has one row per roster employee and one column per day of the month. Each cell displays the assignment status, time interval, duration and, for night shifts that cross midnight, a `(+1 day)` suffix. The employee summary shows shifts and night hours. Weekend columns can be highlighted according to appearance settings.

Click a cell to edit the assignment:

- Status: work, day off, vacation or sick leave.
- For work: start time and duration in 30-minute steps, with a maximum of 24 hours. The end time is shown as either the same day or `(+1 day)`.
- Absences are whole-day assignments with no time interval.
- An empty cell means no assignment.

The editor validates the interval and prevents impossible values. After saving a cell, the grid updates conflicts immediately. Mandatory violations are shown in the violations panel and on the affected cells:

- Invalid interval or assignment.
- Shift longer than the configured maximum.
- Work outside the employee's availability range.
- Shift overlapping an absence (vacation or sick leave).
- Overlapping shifts for the same employee.

The left column shows the employee name and, when enabled, the position.

### Approving and new editions

Press Approve to make the selected draft or proposal the active schedule. The previous active schedule is moved to history. If mandatory violations exist, Rosterithm asks for explicit confirmation and records the violation count with the approved version. The active version stays editable; saved edits become a new revision in history. Use New edition to create another draft for the same period when needed.

## Demand, rules and calculation

Open "Demand & rules" to configure the solver task. All values are stored in the selected draft.

### Demand tab

- **Working hours and staffing by weekday:** for each day of the week, mark whether it is working and set the interval start, interval end, minimum staff and maximum staff. Times use 30-minute steps. Demand must be configured for at least one working weekday or working exception.
- **Position requirements:** minimum headcount by position during working hours. Position names must match employee positions.
- **Date exceptions:** override a weekday with a specific date and demand (for example, a holiday or a busy Saturday).

### Rules tab

Rules have a priority: Mandatory, High, Medium or Low. Mandatory rules are hard constraints; other priorities are soft and contribute to the objective through weight values.

- Maximum consecutive work days.
- Minimum rest between shifts, in hours or days.
- Minimum and maximum work hours per employee in the period (30-minute steps).
- Minimum and maximum work days per employee.
- Cycles: per employee, work days and off days from 1 to 14 with a cycle anchor date. At most one cycle per employee.
- Joint rules: for a pair of employees, "work together" or "do not work together" on the same day. Pairs must be unique.

### Preferences tab

Preferences are always soft. Available types:

- Day off on a specific date.
- Shift start no later than a specified time.
- Avoid night hours.

Each preference targets a roster employee and has a soft priority.

### Criteria and calculation tab

- Priority weights for High, Medium and Low rules, integers from 1 to 1000.
- Criterion weights, integers from 0 to 1000 (0 disables a criterion): hours fairness, night fairness, weekend fairness, minimize working hours and minimize changes.
- Calculation time limit from 5 to 600 seconds.

Press Calculate to solve the selected draft. The calculation runs in the background with a cancel option. Results:

- **Optimal:** an optimal schedule was found and optimality is proved.
- **Feasible:** a feasible optimized schedule was found, but optimality was not proved within the time limit.
- **Infeasible:** infeasibility was proved.
- **Unknown:** the time limit was reached without a result.
- **Cancelled:** the user stopped the calculation.
- **Error:** a technical error occurred.

For a successful result, the application independently verifies mandatory constraints before creating a solver proposal version. The proposal version is added to the period and selected. Open "Calculation report" to see the status, objective and bound, calculation time, fairness spread, unsatisfied preferences and soft rules, and the result of independent verification.

## Local model setup

Open Settings and go to the Model tab. Rosterithm uses Qwen3.5-9B, file `Qwen3.5-9B-Q4_K_M.gguf` (about 5.3 GiB), from `unsloth/Qwen3.5-9B-GGUF`, revision `3885219b6810b007914f3a7950a8d1b469d598a5`, SHA-256 `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8`.

You can:

- **Choose a file:** pick an existing `.gguf` file. The path is saved in `settings.json`.
- **Download model:** choose a folder. The download shows progress, checks free space, verifies SHA-256, and can be cancelled. A partial download is kept as a `.part` file and can be resumed. If the folder already contains a model with a mismatched size or hash, the download refuses to overwrite it.

Hardware and inference options:

- **Context size:** 4096, 8192 or 16384 tokens. The default is 8192.
- **CPU threads:** 1 to the number of logical processors.
- **Backend:** Auto (Vulkan, then CPU), Vulkan (GPU) or CPU. Auto is recommended. The application reports the backend that actually loaded.

The model is loaded once and reused; requests are serialized, so only one inference runs at a time. The first request after loading may take longer because of warm-up. The model file is not stored in the document and can be changed at any time.

## Creating a schedule from a description

Select a period and press "Create from description". The dialog shows model status (not configured, ready to load, loading, warming up, ready or error) and a text field for up to 4000 characters.

Describe the month and year, working days, shift hours, minimum and maximum headcount, rules, absences and preferences. Example:

```text
April 2026. Monday to Friday, 09:00-18:00, minimum 2 and maximum 4 people.
Moreno prefers a day off on April 10. Lee is on vacation April 5-7.
At most 150 hours per employee, rest at least 10 hours.
```

Press Interpret. The local model returns a GBNF-constrained JSON task. Rosterithm parses and validates it and shows the interpretation summary:

- Period, demand by weekday, exceptions, position requirements.
- Rules, criteria, time limit, absences, preferences, cycles and joint rules.
- Clarifications and unsupported requirements.

If clarifications are needed or unsupported requirements exist, confirmation is disabled. Clicking an answer option in the clarifications section appends the suggested text to the description; edit the text and interpret again. The model does not invent missing numbers or rules.

After a clean interpretation, press "Confirm and create schedule". Rosterithm saves the draft settings, runs OR-Tools CP-SAT and creates a proposal version if a result is found. The original text and confirmed interpretation are stored in the document. If the model is not configured, the dialog explains how to open model settings.

## Editing a schedule with text

Press "Edit with text" on an open version. The dialog shows the target period and version and accepts up to 4000 characters. Talk about concrete changes to the open version:

- Assignment edits: employee, date or range, work/day off/vacation/sick leave, start and end time, or clearing an assignment.
- Rules and criteria changes: numeric rules, demand changes (full weekday scheme or date exceptions), criteria weights, new preferences.
- Recalculation area: employee subset and date range, or the whole month.

After interpretation, review the "What will be done" summary and choose an action:

- **Apply schedule edits:** applies direct assignment changes to the open version immediately after confirmation. No solver runs. Mass edits are applied as a sequence of transactions; cancelling in the middle may leave an already applied part.
- **Confirm rules and recalculate:** changes demand, rules or preferences in a new proposal draft and recalculates it. The active version does not change until you approve the proposal. After approval, the new rules become the template for future periods.
- **Recalculate area:** creates a proposal draft with the requested recalculation area. The open version does not change until approval.

Commands that cannot be represented in the structured format (replacing or deleting preferences, cycles, joint rules, shift swaps and similar requests) appear under "Unsupported requirements" and prevent application.

## Recalculating an area

Press "Recalculate area" to run the solver on part of the month. The dialog shows the previous-period context, employee checkboxes, a date range and a summary of the selected area.

- Cells outside the chosen area stay fixed, including empty cells. They are treated as constraints during solving.
- If a shift at the area boundary extends into the next day outside the area, Rosterithm reports it and offers "Expand area". Expand the area to keep the shift intact; a shift is never split.
- Selecting all employees and the whole month is a full regeneration. It requires an explicit full-month choice and a separate confirmation.
- The "Minimize changes" weight in criteria controls how strongly the solver avoids unnecessary changes (default 1).

Press Calculate to create a proposal version. Cancelling leaves the draft settings saved without a proposal.

### Previous-period context

The calculation reads the active schedule of the previous month when it exists:

- Night shift tails that continue into the first hours of the new month.
- Minimum rest between the last shift of the previous month and the first shift of the new month.
- Runs of consecutive working days across the month boundary.

The dialog shows which period and version supplied the context, or states that the context is empty. If the source schedule changes after the proposal was calculated, the proposal shows a "recheck required" warning. Automatic transfer of a multi-day absence that started in the previous month is not performed; enter the absence in the new period if needed.

## Versions

Every period keeps a history of versions. A version can be a draft, a solver proposal, the active schedule, an archived revision, a rejected draft or a superseded version. The version selector shows the version number and status.

- **Compare versions:** choose two versions. The comparison lists changes in demand/rules/criteria, period parameters, roster or snapshot data, and cell-by-cell assignment differences from the older version to the newer one.
- **Approve:** makes a draft or proposal active and archives the previous active version. If mandatory violations exist, asks for confirmation.
- **New edition:** creates a new draft from the current schedule for further editing.
- **Reject:** marks a draft or proposal as rejected. It remains in history as read-only and cannot be returned to work.
- **Restore:** restores an archived version as a new active revision; the current active schedule stays in history.
- **Active editing:** edits to the active version apply immediately and are recorded as revisions when the document is saved.

Archived and rejected versions are read-only. Compare versions and restore stay available where applicable.

## Full schedule description

Press "Full description" for the selected version. Choose the description language independently of the interface language: Russian, Ukrainian or English.

The dialog always builds a factual summary in the chosen language without AI. It includes the period, organization, employees, availability, assignments and transitions across midnight, totals, conflicts, demand, rules, preferences, calculation report, previous-period context and context staleness. You can:

- **Copy:** copy the current text to the clipboard.
- **Save to file:** save as `.txt` or `.md`. The default file name includes the period and version.
- **Save in document:** store the description for this version and language in the document.
- **Write narrative with model:** optionally ask the local model to turn the factual summary into connected text. The narrative is appended to the factual part with a separator. The request is limited to 3000 tokens and 6 minutes and can be stopped. On model error, timeout or missing context, the factual summary remains available.

The factual part is the reference. Model narrative is convenient prose and may retell numbers or details inaccurately. Previously saved descriptions for the version and language are loaded when the dialog opens.

## Settings

Settings are divided into tabs:

- **General:** interface language (Russian, Ukrainian, English).
- **Model:** model file path, download, context size, threads, backend.
- **Appearance:** light or dark theme and eleven schedule colors: work background/text, day off background/text, vacation background/text, sick leave background/text, empty cell background, empty weekend cell background, and conflict border/marker. Click a color swatch to open a color picker with HEX input, RGB sliders and a palette. Changing the theme applies the theme palette; colors can then be adjusted. "Reset to theme defaults" restores the palette.
- **Sizes and display:** row height (40-140 px, default 64), day column width (60-280 px, default 124), employee column width (140-520 px, default 232), cell text size (9-24, default 12.5), show position in the first column, highlight weekends.

Appearance settings are stored per user in `settings.json` and are not written into documents. Changes to theme and colors take effect immediately.

## Keyboard and accessibility notes

- `Ctrl+N`: new document.
- `Ctrl+O`: open document.
- `Ctrl+S`: save.
- `Ctrl+Shift+S`: save as.
- All dialogs fit within the current monitor work area and center or align inside it. Settings and tall dialogs scroll vertically when the window is smaller than their content.
- The interface supports light and dark themes, including window title bars, scroll bars, tabs, checkboxes, date pickers, tables and tooltips. Native Windows file dialogs use dark mode on Windows 11; older Windows versions may keep the system appearance for native dialogs.

## Troubleshooting

**The document is locked.** It is already open in another Rosterithm window. Close the other window or wait for the lock file to be released, then open again.

**Saving says the file changed outside Rosterithm.** Another program modified the document after it was opened. Use Save As to keep your changes without overwriting the external version.

**The model does not load or runs out of memory.** Check that the GGUF path exists and is readable. Close other memory-heavy applications, select the CPU backend, or reduce the context size. On CPU, inference is much slower.

**Context overflow.** The prompt does not fit the selected context. Shorten the description or increase the context size in Settings.

**Model download fails with a checksum error.** The downloaded file did not match the pinned SHA-256. The partial file is deleted automatically; retry the download. If the target folder already contains a mismatched model, remove it or choose another folder.

**Description model text failed.** The factual summary is still valid and can be copied or saved. The model may have timed out, run out of memory or lacked context; the dialog shows the reason.

**Calculation status is Unknown or Infeasible.** Unknown means the time limit expired without a solution: increase the time limit, reduce the problem size or relax soft weights. Infeasible means mandatory constraints contradict each other: check demand, availability, absences, cycles and joint rules.

**Native title bars or file dialogs are light in dark theme.** Dark native elements rely on Windows 11 theming APIs. Update Windows; on older versions the WPF interface stays themed while native elements can remain in the system style.

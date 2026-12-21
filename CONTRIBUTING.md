# Contributing to Rosterithm

Thanks for taking the time to improve Rosterithm. Bug reports, feature proposals, documentation fixes and focused code changes are all useful. This guide explains how the project is organized, how changes are verified and what a good pull request looks like.

## Before you start

- Read the [README](README.md) to understand the scope and the main workflows.
- Follow the [Code of Conduct](CODE_OF_CONDUCT.md) in every interaction.
- Report security vulnerabilities only by email to yegor.dev@gmail.com as described in [SECURITY.md](SECURITY.md). Please do not open a public issue, discussion or pull request, and do not discuss the issue publicly.
- Check existing issues and pull requests before opening a new one.

## Ways to contribute

- **Bug reports:** use the bug report form. Include the app version, Windows version, steps to reproduce, expected and actual result, and whether AI, the solver or manual editing is involved.
- **Feature ideas:** open a feature request describing the scheduling problem, the workflow you expect and any limitations that matter. Small, concrete proposals are easier to evaluate than broad feature lists.
- **Documentation:** fixes to wording, missing details, broken links and clearer examples are welcome. Documentation is written in English and uses an ASCII hyphen `-` instead of em or en dashes.
- **Code:** start with an issue for anything larger than a small fix so the approach can be agreed before implementation. UI changes should include a screenshot or a clear description of the affected dialogs.

Do not attach real `.rosterithm` documents, employee lists or other personal data to public issues or pull requests.

## Development environment

Required:

- Windows 11 x64.
- .NET 10 SDK with the Windows desktop workload components (`net10.0` and `net10.0-windows`).
- PowerShell 7 or Windows PowerShell 5.1.
- Git.

Optional:

- Visual Studio Code with the C# extension (`ms-dotnettools.csharp`). The repository includes `.vscode/launch.json` and `.vscode/tasks.json` for F5 debugging, build and formatting tasks.
- A Vulkan-capable GPU for testing AI features. The CPU backend works for functional checks.

Restore the pinned tools once per clone:

```powershell
dotnet tool restore
```

The tools are CSharpier 1.4.3, XAML Styler Console 3.2501.8 and WiX 5.0.2.

## Build, run and check

```powershell
dotnet build Rosterithm.sln -c Release
dotnet run --project src\Rosterithm.Desktop -c Release
.\scripts\format.ps1
.\scripts\check-format.ps1
```

`scripts/check-format.ps1` returns a non-zero exit code when formatting is wrong and is the same check used by CI. Publishing and installer builds are implemented in `scripts/publish-win-x64.ps1` and `scripts/build-installer.ps1`.

## Project conventions

### Architecture boundaries

- `Rosterithm.Domain` contains entities, value objects, validation, conflicts and planning configuration. It has no UI, database, solver or AI dependencies.
- `Rosterithm.Application` contains scenarios and services, including document workspace logic, calculation orchestration, AI orchestration and description generation. It must not reference WPF, SQLite, LLamaSharp or OR-Tools.
- `Rosterithm.AI` contains the local inference engine, prompts, GBNF grammars, model download and interpretation/description writers.
- `Rosterithm.Scheduling` contains the CP-SAT model, constraints, fixed assignments, context handling and the independent evaluator.
- `Rosterithm.Infrastructure` contains the SQLite document store, first-version schema definition, repositories, settings store, locking and working-copy publishing.
- `Rosterithm.Desktop` contains WPF views, view models, services, theming, localization, the composition root, PNG rendering and export document assembly. UI code must not talk to SQLite or the inference engine directly.
- Schedule export is split across layers: `Application/Export/XlsxScheduleExporter.cs` writes the workbook, while `Desktop/Export/` renders the PNG image and assembles the export document. The export palette is separate from the on-screen Appearance palette and defaults from `AppColors` light colors.
- Dialog settings import and export files are versioned JSON with kind and format markers. Keep `PlanningConfig`/validation, `PlanningSettingsTransfer` and `DialogSettingsTransfer` in sync, and tolerate unknown keys between app versions.

### C# and XAML

- Keep nullable reference types and implicit usings enabled.
- Run `scripts/format.ps1` before committing. CSharpier formats `*.cs` and `*.csproj`; XAML Styler formats `*.xaml` according to `Settings.XamlStyler`.
- Keep colors in `AppColors` constants or theme resources. Do not add local hex colors in XAML or desktop code.
- Use typography and spacing tokens from `App.xaml` where possible.
- Use `CommunityToolkit.Mvvm` for observable state and commands; keep code-behind limited to view concerns.
- Keep UI text out of code. Add new strings to all three resource files: `Strings.ru.resx`, `Strings.uk.resx` and `Strings.en.resx`. Keep the key sets identical.

### Solver and plan rules

- Hard constraints belong to the mandatory model; soft priorities are weighted in the objective and reported in the calculation report.
- Every result must pass independent mandatory-constraint verification before becoming a proposal.
- Changes to planning rules need matching updates in validation, solver model, evaluator, report formatting, persistence and all three localizations.
- The first public release ships document schema `1` directly with no migration history. Future changes to the public document format require an explicit versioned compatibility decision, backup/transfer handling and refusal to write unsupported or newer schemas; do not add development migration sequences to the application.

### AI boundary

- The model never receives direct database, file, shell or network tools.
- Keep structured output constrained by GBNF grammars and validated by application code. Raw model text must not be applied without validation.
- Keep deterministic fallbacks working without a model: manual editing, explicit demand/rules calculation, versions and factual schedule descriptions.
- Do not change the pinned model revision or SHA-256 without updating the model dialog, documentation and verification notes.

### Verification policy

Rosterithm deliberately has no automated test project or test framework. A change is expected to be verified by:

1. A successful Release build of `Rosterithm.sln`.
2. A clean `scripts/check-format.ps1` run.
3. Manual checks of the affected scenarios, including save and reopen when the document format or persistence changed; requirements and checks are tracked in the project documentation.
4. Localization checks in all three languages when text changed.
5. Checking both light and dark themes when UI styles changed.

Do not introduce a test framework or test project without prior agreement from the maintainer (Yegor Pelykh, yegor.dev@gmail.com). Temporary verification scripts and harnesses must stay outside the repository. Internal development snapshots may be converted with the separate utility in `tools/Rosterithm.DocumentConverter`, never by adding automatic migrations to the app.

## Localization

The interface supports Russian (`ru`), Ukrainian (`uk`) and English (`en`). The default language on first run comes from Windows; unsupported languages fall back to English. When adding or changing strings:

- Update all three `.resx` files with the same keys.
- Check that placeholders such as `{0}` and line breaks are preserved.
- Check the related dialogs in all three languages, especially where a label may become longer in translation.
- Keep names, positions and organization names as entered by the user; do not auto-translate them.

## Documentation style

- Write in English, in a direct technical tone with a human touch and without marketing boilerplate or stock phrases.
- Use an ASCII hyphen `-` instead of em dash or en dash. This rule applies to README, documentation, code comments and UI strings.
- Keep commands copyable and specify PowerShell syntax where the repository uses PowerShell scripts.
- Keep [README.md](README.md) updated when behavior or build steps change, and check [docs/LIMITATIONS.md](docs/LIMITATIONS.md) when a limitation or edge case changes.
- The static donation page lives in `docs/donate/` and is published at <https://yegor-pelykh.github.io/Rosterithm/donate/>. See [docs/donate/README.md](docs/donate/README.md) for publishing and QR code regeneration.
- Do not edit [CHANGELOG.md](CHANGELOG.md) by hand. The release workflow regenerates it from Conventional Commits with `git-cliff` and uses the same entries for GitHub release notes.

## Commit messages

Rosterithm uses [Conventional Commits 1.0.0](https://www.conventionalcommits.org/en/v1.0.0/). Every commit message must start with a type, optionally followed by a scope in parentheses and `!` for a breaking change, then a colon and a short imperative subject:

```text
<type>(optional-scope): <description>
```

Use the following types:

- `feat`: a new user-visible capability.
- `fix`: a bug fix.
- `docs`: documentation only.
- `style`: formatting or whitespace that does not change behavior.
- `refactor`: code restructuring without behavior changes.
- `perf`: performance improvement.
- `test`: test-related changes, if a test project is ever agreed.
- `build`: build system, dependencies or packaging.
- `ci`: CI or release workflow changes.
- `chore`: maintenance tasks that do not fit the other types.
- `revert`: reverting a previous commit.

Keep the subject concise and written in the imperative mood. Add a body only when context is needed, separated from the subject by a blank line. Mark breaking changes with `!` after the type or scope and describe them in a `BREAKING CHANGE:` footer.

Commit messages also feed the generated changelog: `feat`, `fix`, `perf`, `refactor`, `build` and `revert` appear in release notes, while `docs`, `style`, `test`, `ci` and `chore` are omitted.

Examples:

- `feat(solver): add minimum rest in days`
- `fix(ui): keep dialog inside the work area`
- `docs: describe conventional commit rules`
- `chore: update CSharpier tool version`

## Pull request process

1. Fork the repository at [github.com/yegor-pelykh/Rosterithm](https://github.com/yegor-pelykh/Rosterithm) and create a topic branch from `main`.
2. Keep the change focused. Separate unrelated refactoring from feature or fix commits.
3. Write commit messages according to [Commit messages](#commit-messages).
4. Run the Release build and formatting check locally.
5. Fill in the pull request template: summary, type of change, affected areas, verification performed and screenshots for UI changes.
6. Confirm that no personal data, documents or model files are included in the diff.
7. Respond to review comments. Squash or tidy commits if requested.

CI runs on Windows for pushes to `main` and for every pull request: it restores tools, builds `Rosterithm.sln` in Release and checks formatting. Because there is no automated test suite, reviewers rely on the verification notes in the pull request.

## Release checklist for maintainers

Releases are created from tags such as `v1.0.0` or by running the Release workflow manually with a version. Before releasing:

- Update `Version`, `AssemblyVersion`, `FileVersion` and `InformationalVersion` in `Directory.Build.props`.
- Confirm the Release build and formatting check pass.
- Confirm the model revision and SHA-256 in `README.md` still match `ModelCatalog`.
- Push the tag to `origin` or run the Release workflow with the version. The workflow runs `scripts/update-changelog.ps1` to regenerate `CHANGELOG.md` and release notes from Conventional Commits since the previous tag, commits the changelog update to `main`, builds the MSI and portable archive and publishes them with `SHA256SUMS.txt` to [GitHub Releases](https://github.com/yegor-pelykh/Rosterithm/releases). Do not edit `CHANGELOG.md` manually.

To preview the generated changelog locally before tagging, run:

```powershell
.\scripts\update-changelog.ps1 -Version 1.1.0 -ReleaseNotesPath artifacts\release-notes.md
```

The script downloads pinned `git-cliff` 2.14.2 with SHA-512 verification into `%LOCALAPPDATA%\Rosterithm\Tools\git-cliff` when it is not cached.

## Questions

Open an issue using the available templates or read [SUPPORT.md](SUPPORT.md). For security reports, email yegor.dev@gmail.com as described in [SECURITY.md](SECURITY.md); security reports and discussions about them happen only by email, not in public issues, discussions or pull requests.

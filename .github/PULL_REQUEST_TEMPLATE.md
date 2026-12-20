## Summary

Describe what changed and why. Link the related issue if one exists.

## Type of change

- [ ] Bug fix
- [ ] Feature
- [ ] Refactoring
- [ ] Documentation
- [ ] Build or packaging
- [ ] Localization or UI text

## Affected areas

- [ ] Domain
- [ ] Application
- [ ] AI
- [ ] Scheduling
- [ ] Infrastructure
- [ ] Desktop UI
- [ ] Localization (`Strings.ru.resx`, `Strings.uk.resx`, `Strings.en.resx`)
- [ ] Documentation or changelog
- [ ] Scripts or workflows

## Verification

The project has no automated test project. Describe how the change was checked:

- [ ] `dotnet build Rosterithm.sln -c Release` passes
- [ ] `.\scripts\check-format.ps1` passes
- [ ] Manual scenario checked (describe steps and result below)
- [ ] Save and reopen checked, if persistence or schema changed
- [ ] All three localizations checked, if UI text changed
- [ ] Light and dark themes checked, if UI styling changed

Manual verification notes:

## Screenshots

Add screenshots for UI changes, one for light theme and one for dark theme when appearance is affected.

## Checklist

- [ ] Commit messages follow Conventional Commits as described in `CONTRIBUTING.md`.
- [ ] The change follows the architecture boundaries in `CONTRIBUTING.md`.
- [ ] No real employee data, `.rosterithm` documents or model files are included.
- [ ] New or changed user-visible text is localized in Russian, Ukrainian and English.
- [ ] User-visible changes are described by Conventional Commit messages; `CHANGELOG.md` is generated at release.
- [ ] Documentation and comments do not use em dashes or en dashes.
- [ ] Model revision and SHA-256 were not changed without updating the docs and verification notes.

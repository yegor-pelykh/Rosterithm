# Support

## Documentation first

Most questions are answered in the project documentation:

- [README](README.md): overview, features and quick start.
- [User Guide](docs/USER_GUIDE.md): dialogs, workflows, model setup, versions and troubleshooting.
- [Architecture](docs/ARCHITECTURE.md): technical design, storage and AI/solver boundaries.
- [Building](docs/BUILDING.md): build, formatting, publishing and installer.
- [Contributing](CONTRIBUTING.md): development setup and pull request process.
- [Changelog](CHANGELOG.md): released changes.

## Opening an issue

Use [GitHub Issues](https://github.com/yegor-pelykh/Rosterithm/issues) for reproducible bugs and concrete feature requests:

- Use the bug report form for incorrect behavior. Include the Rosterithm version, Windows version, .NET Desktop Runtime version, steps to reproduce, expected and actual result, and the affected area (manual grid, demand/rules, solver, AI, documents, theming, installer).
- Use the feature request form for ideas. Describe the scheduling task and what is missing today.

If the issue involves AI, also mention the selected backend (Auto, Vulkan or CPU), context size and whether a model was loaded. If it involves calculation, mention the calculation status shown in the report (optimal, feasible, infeasible, unknown or cancelled).

Never attach real employee schedules, `.rosterithm` documents, model files or personal data to a public issue. Reproduce the problem on a new document with neutral example names instead.

## Security reports

Do not report security vulnerabilities in public issues. Follow [SECURITY.md](SECURITY.md) and use private reporting at https://github.com/yegor-pelykh/Rosterithm/security/advisories/new or email Yegor Pelykh at yegor.dev@gmail.com.

## Maintainer

Rosterithm is maintained by Yegor Pelykh. Email: yegor.dev@gmail.com.

## What is not supported

- Automatic installation of the .NET Desktop Runtime.
- A code-signed installer or SmartScreen reputation for the unsigned MSI.
- Cloud synchronization, multi-user simultaneous editing of one document or a server edition.
- CUDA packages in the standard release.
- Support for running the WPF desktop application on operating systems other than 64-bit Windows.

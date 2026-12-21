# Support

## Documentation first

Most questions are answered in the project documentation:

- [README](README.md): overview, features, workflows, build and quick start.
- [Limitations](docs/LIMITATIONS.md): detailed scheduling, AI, text-command, export and packaging limitations.
- [Contributing](CONTRIBUTING.md): development setup and pull request process.

## Opening an issue

Use [GitHub Issues](https://github.com/yegor-pelykh/Rosterithm/issues) for reproducible bugs and concrete feature requests:

- Use the bug report form for incorrect behavior. Include the Rosterithm version, Windows version, .NET Desktop Runtime version, steps to reproduce, expected and actual result, and the affected area (manual grid, demand/rules, solver, AI, documents, export, settings transfer, theming, installer).
- Use the feature request form for ideas. Describe the scheduling task and what is missing today.

If the issue involves AI, also mention the selected backend (Auto, Vulkan or CPU), context size and whether a model was loaded. If it involves calculation, mention the calculation status shown in the report (optimal, feasible, infeasible, unknown or cancelled).

Never attach real employee schedules, `.rosterithm` documents, model files or personal data to a public issue. Reproduce the problem on a new document with neutral example names instead.

## Security reports

Please do not report security vulnerabilities in public issues, discussions, pull requests, social media or anywhere else public, and do not discuss them publicly. This also applies to questions about whether something might be a security issue.

Security reports and all discussion about them go only by email to Yegor Pelykh at yegor.dev@gmail.com. We will talk it over privately; [SECURITY.md](SECURITY.md) describes what to include and the security model.

## Maintainer

Rosterithm is maintained by Yegor Pelykh. Email: yegor.dev@gmail.com.

## What is not supported

- Automatic installation of the .NET Desktop Runtime.
- A code-signed installer or SmartScreen reputation for the unsigned MSI.
- Cloud synchronization, multi-user simultaneous editing of one document or a server edition.
- CUDA packages in the standard release.
- Support for running the WPF desktop application on operating systems other than 64-bit Windows.

# Building Rosterithm

This guide covers the development environment, build and run commands, code formatting, publishing the portable folder, building the MSI installer and releasing a version. For architecture details see [ARCHITECTURE.md](ARCHITECTURE.md); for contribution rules see [CONTRIBUTING.md](../CONTRIBUTING.md).

## Prerequisites

- Windows 11 x64 (development and primary target).
- .NET 10 SDK with Windows desktop targeting support (`net10.0` and `net10.0-windows`). The solution has been built with SDK 11.0.101 targeting .NET 10.
- PowerShell 7 or Windows PowerShell 5.1.
- Internet access to NuGet on the first restore.
- Optional: Vulkan-capable GPU for AI runtime testing, and Visual Studio Code with the C# extension for F5 debugging.

The build does not require the Qwen3.5-9B model, a GPU or the .NET 10 runtime installed globally beyond the SDK requirements.

## Restore tools and build

The repository pins formatting and packaging tools in `.config/dotnet-tools.json`:

| Tool | Version | Purpose |
|---|---|---|
| CSharpier | 1.4.3 | Formats `*.cs` and `*.csproj`, including XML project files |
| XAML Styler Console | 3.2501.8 | Formats WPF XAML according to `Settings.XamlStyler` |
| WiX | 5.0.2 | Builds the per-user MSI installer |

```powershell
dotnet tool restore
dotnet build Rosterithm.sln -c Release
```

Run the built executable:

```powershell
.\src\Rosterithm.Desktop\bin\Release\net10.0-windows\Rosterithm.Desktop.exe
```

Or run directly from the project:

```powershell
dotnet run --project src\Rosterithm.Desktop -c Release
```

The application stores user settings and working files under `%LOCALAPPDATA%\Rosterithm`. Running Release and Debug builds uses the same data folder, so be aware that both instances share `settings.json` and document locks.

## Debugging in VS Code (F5)

Required: .NET 10 SDK and the C# extension `ms-dotnettools.csharp`, recommended in `.vscode/extensions.json`.

Open the repository folder in VS Code and press F5 or choose **Rosterithm.Desktop (Debug)** in Run and Debug:

1. The `build` task in `.vscode/tasks.json` builds `Rosterithm.sln` in Debug configuration.
2. `.vscode/launch.json` starts `src\Rosterithm.Desktop\bin\Debug\net10.0-windows\Rosterithm.Desktop.exe` under the `coreclr` debugger with breakpoints, stepping and exception inspection.
3. No separate terminal opens for the WPF window. Data and `settings.json` are the same as a normal run; select the model in settings if AI is needed.

Tasks `format` and `format:check` are also available in `.vscode/tasks.json`. Formatting on save is configured in `.vscode/settings.json` for C#, XML and XAML.

## Formatting

Two formatters are configured:

- **CSharpier 1.4.3** formats `*.cs` and `*.csproj` using `.csharpierrc.json`: 4-space indent, print width 120, LF line endings, strict XML whitespace. XAML is excluded through `.csharpierignore`.
- **XAML Styler Console 3.2501.8** formats `*.xaml` using `Settings.XamlStyler`: 4-space indent, first attribute on the tag line, alignment of remaining attributes, attribute grouping and sorting, space before `/>`, child order preserved.

`.editorconfig` defines indentation and line endings for editors. `.gitattributes` normalizes line endings: C#, project, JSON, Markdown and PowerShell files use LF, XAML uses CRLF to match formatters on Windows.

Format everything or check without modifying files:

```powershell
.\scripts\format.ps1
.\scripts\check-format.ps1
```

Individual commands:

```powershell
dotnet csharpier format .
dotnet csharpier check .
dotnet xstyler -r -d src -c Settings.XamlStyler -l Minimal
dotnet xstyler -r -d src -c Settings.XamlStyler -p -l Minimal
```

`check-format.ps1` exits with a non-zero code when formatting is wrong, which makes it suitable for CI and pre-commit hooks.

## Application metadata

Shared assembly metadata lives in `Directory.Build.props` and applies to all six projects:

- Version: `1.0.0`; AssemblyVersion and FileVersion: `1.0.0.0`; InformationalVersion: `1.0.0`.
- Authors and Company: Yegor Pelykh.
- Product: Rosterithm.
- Description and FileDescription: `Local-first work schedule planner with a local LLM and OR-Tools CP-SAT`.
- Copyright: `Copyright (c) 2026 Yegor Pelykh`.
- RepositoryUrl: `https://github.com/yegor-pelykh/Rosterithm`; RepositoryType: `git`.

The desktop executable embeds `src/Rosterithm.Desktop/app.manifest` with `asInvoker` execution level, Windows 10/11 compatibility, PerMonitorV2 DPI awareness and `longPathAware`. The MSI uses Manufacturer `Yegor Pelykh`, the same description in `ARPCOMMENTS`, `ARPPRODUCTICON`, `ARPNOMODIFY=1` and `ARPHELPLINK` pointing to `https://github.com/yegor-pelykh/Rosterithm`.

## Publishing the portable folder

`scripts/publish-win-x64.ps1` runs a framework-dependent publish and verifies the output:

```powershell
.\scripts\publish-win-x64.ps1
```

The script calls:

```powershell
dotnet publish src\Rosterithm.Desktop\Rosterithm.Desktop.csproj -c Release -r win-x64 --self-contained false -o artifacts\publish\win-x64
```

Then it:

- Removes `runtimes` subfolders other than `win-x64` (LLamaSharp ships native assets for all RIDs).
- Verifies required files exist: `Rosterithm.Desktop.exe`, `Rosterithm.Desktop.dll`, `LLamaSharp.dll`, `google-ortools-native.dll`, `runtimes/win-x64/native/vulkan/ggml-vulkan.dll`, `runtimes/win-x64/native/vulkan/llama.dll`, `runtimes/win-x64/native/avx2/llama.dll` and `runtimes/win-x64/native/noavx/llama.dll`.
- Prints the output size (about 152 MB across 72 files for version 1.0.0).

Use `-Output <path>` to publish elsewhere. The output is framework-dependent; the target machine needs the .NET 10 Desktop Runtime (Windows x64). The model and CUDA are not included. The model must be selected or downloaded in Rosterithm settings.

Run the published app:

```powershell
.\artifacts\publish\win-x64\Rosterithm.Desktop.exe
```

## Building the MSI installer

`scripts/build-installer.ps1` uses WiX 5.0.2 and builds a per-user MSI:

```powershell
.\scripts\build-installer.ps1 -Version 1.0.0
```

By default the script first runs `publish-win-x64.ps1`, restores tools, generates `artifacts/installer/Rosterithm.wxs` from the published files and builds:

- `artifacts/installer/Rosterithm-<Version>-x64.msi` (about 34.5 MB)
- `artifacts/installer/Rosterithm-<Version>-x64.wixpdb` (WiX symbols)

Use `-SkipPublish` to reuse an existing `artifacts/publish/win-x64` folder.

Installer properties:

- Per-user installation (`Scope="perUser"`), no administrator rights.
- Install folder: `%LOCALAPPDATA%\Programs\Rosterithm` (`LocalAppDataFolder\Programs\Rosterithm`).
- Start menu shortcut "Rosterithm" and registration in "Installed apps" (`HKCU\Software\Rosterithm`).
- Publisher and Company metadata: Yegor Pelykh; ARP comments contain the product description; `ARPNOMODIFY=1` disables the Modify action in Installed apps; `ARPHELPLINK` points to `https://github.com/yegor-pelykh/Rosterithm`.
- Major upgrade support with fixed upgrade code and deterministic component GUIDs derived from relative paths (SHA-256).
- Launch conditions check 64-bit Windows (`VersionNT64`) and the presence of `ProgramFiles64Folder\dotnet\shared\Microsoft.WindowsDesktop.App`. If the .NET Desktop Runtime is missing, installation stops with a message; the runtime is not installed automatically.
- Application icon from `src/Rosterithm.Desktop/Assets/app.ico` is used for the shortcut and installed application icon (`ARPPRODUCTICON`).
- The MSI includes the published application files, not the model or CUDA.
- Uninstall removes installed files and does not delete user data in `%LOCALAPPDATA%\Rosterithm`.
- The MSI is not code-signed.

Install, silently install or uninstall:

```powershell
msiexec /i .\artifacts\installer\Rosterithm-1.0.0-x64.msi
msiexec /i .\artifacts\installer\Rosterithm-1.0.0-x64.msi /qn
msiexec /x .\artifacts\installer\Rosterithm-1.0.0-x64.msi /qn
```

## Continuous integration

`.github/workflows/ci.yml` runs on Windows for pushes and pull requests:

1. Checkout.
2. Install .NET 10 SDK (`10.0.x`).
3. `dotnet tool restore`.
4. `dotnet build Rosterithm.sln -c Release`.
5. `pwsh -NoProfile -File scripts/check-format.ps1`.

The workflow has read-only repository permissions. There is no automated test step because the project deliberately has no test project; see `CONTRIBUTING.md` for the verification policy.

## Release workflow

`.github/workflows/release.yml` builds and publishes release assets when a tag matching `v*.*.*` is pushed, or when started manually through `workflow_dispatch` with a `version` input such as `1.0.0`.

Steps:

1. Validate that the version and tag have the form `X.Y.Z` and that `<Version>` in `Directory.Build.props` matches the version.
2. Restore tools and run `scripts/build-installer.ps1 -Version <version>`, which publishes the app, checks native files and builds the MSI.
3. Create `artifacts/Rosterithm-<version>-win-x64.zip` from the published folder.
4. Create `artifacts/SHA256SUMS.txt` with SHA-256 hashes for the MSI and portable zip.
5. Create a GitHub Release for tag `v<version>` with title `Rosterithm <version>`, generated release notes and the MSI, zip and checksum file attached at https://github.com/yegor-pelykh/Rosterithm/releases.

The workflow needs `contents: write` permission to create the release. Replace the version in the project file and update `CHANGELOG.md` before pushing the tag.

Typical release commands:

```powershell
# Update Directory.Build.props version metadata and CHANGELOG.md first.
git tag v1.0.0
git push origin v1.0.0
```

## Troubleshooting the build

**`dotnet csharpier` or `dotnet xstyler` is not found.** Run `dotnet tool restore` from the repository root. Tools are local to the repository and are not installed globally.

**Publish script reports missing native files.** Run the script from `scripts/` or through its path, not by copying the `dotnet publish` command without filtering. The script also removes non-Windows runtime folders; a manual publish leaves them in place and produces a larger folder.

**MSI build fails on WiX.** Ensure `dotnet tool restore` succeeds and that the publish folder exists. Pass `-SkipPublish` only after a successful publish. Check that the application icon file exists at `src/Rosterithm.Desktop/Assets/app.ico`.

**The app does not start on a target machine.** Verify that the .NET 10 Desktop Runtime (x64) is installed. The app is framework-dependent and will not run on a machine with only the .NET Runtime or an older .NET version.

**AI fails to load native libraries.** The output must contain `runtimes\win-x64\native\vulkan\`, `runtimes\win-x64\native\avx2\`, `runtimes\win-x64\native\noavx\` and `avx512` native files. Use `scripts/publish-win-x64.ps1` rather than a manual publish without filtering. For CPU-only verification select the CPU backend in settings.

# Third-Party Notices

Rosterithm is distributed under the [BSD 2-Clause License](LICENSE). It uses the following third-party components and services. Each component remains under its own license and copyright.

Copyright (c) 2026 Yegor Pelykh <yegor.dev@gmail.com>

## Runtime platform

| Component | Version | License | Notes |
|---|---|---|---|
| .NET Runtime and .NET Desktop Runtime | 10 | MIT | Required separately as a framework-dependent runtime; includes WPF and System.Text.Json |

## NuGet packages

The following packages are restored from NuGet and, directly or transitively, used by the published application. Versions match the resolved package graph for Rosterithm 1.0.0.

| Package | Version | License |
|---|---|---|
| ClosedXML | 0.105.1 | MIT |
| ClosedXML.Parser | 2.0.0 | MIT |
| CommunityToolkit.HighPerformance | 8.4.2 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| DocumentFormat.OpenXml | 3.1.1 | MIT |
| DocumentFormat.OpenXml.Framework | 3.1.1 | MIT |
| ExcelNumberFormat | 1.1.0 | MIT |
| Google.OrTools | 9.15.6755 | Apache-2.0 |
| Google.OrTools.runtime.win-x64 | 9.15.6755 | Apache-2.0 |
| Google.Protobuf | 3.33.1 | BSD-3-Clause |
| LLamaSharp | 1.1.2 | MIT |
| LLamaSharp.Backend.Cpu | 1.1.2 | MIT |
| LLamaSharp.Backend.Vulkan.Windows | 1.1.2 | MIT |
| Microsoft.Bcl.AsyncInterfaces | 11.0.1 | MIT |
| Microsoft.Bcl.Memory | 11.0.1 | MIT |
| Microsoft.Data.Sqlite | 11.0.1 | MIT |
| Microsoft.Data.Sqlite.Core | 11.0.1 | MIT |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | MIT |
| Microsoft.Extensions.DependencyInjection | 11.0.1 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 11.0.1 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 11.0.1 | MIT |
| RBush.Signed | 4.0.0 | MIT |
| SixLabors.Fonts | 1.0.0 | Apache-2.0 |
| SQLite | 3.53.4 | Public Domain |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.config.e_sqlite3 | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.core | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 3.0.5 | Apache-2.0 |
| System.Diagnostics.DiagnosticSource | 11.0.1 | MIT |
| System.Interactive.Async | 7.0.1 | MIT |
| System.IO.Packaging | 8.0.1 | MIT |
| System.Linq.Async | 7.0.1 | MIT |
| System.Linq.AsyncEnumerable | 11.0.1 | MIT |
| System.Numerics.Tensors | 11.0.1 | MIT |

The `Google.OrTools.runtime.win-x64` and LLamaSharp native packages contain additional native libraries, including OR-Tools solver libraries, llama.cpp/ggml backends, Abseil, Protocol Buffers, HiGHS, SCIP, RE2, bzip2 and zlib components. Those binaries retain the licenses declared by their upstream packages and repositories.

SQLite itself, bundled as native `e_sqlite3` through the `SQLite` package, is in the public domain.

## Local model

| Component | Version | License | Notes |
|---|---|---|---|
| Qwen3.5-9B GGUF `Q4_K_M` | `unsloth/Qwen3.5-9B-GGUF`, revision `3885219b6810b007914f3a7950a8d1b469d598a5` | Apache-2.0 | Not included in Rosterithm packages. Downloaded or selected locally by the user only. |

The model file SHA-256 is `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8`.

## Upstream projects and license texts

| Project | License | Source |
|---|---|---|
| .NET | MIT | https://github.com/dotnet/runtime |
| ClosedXML | MIT | https://github.com/ClosedXML/ClosedXML |
| CommunityToolkit.Mvvm and CommunityToolkit.HighPerformance | MIT | https://github.com/CommunityToolkit/dotnet |
| DocumentFormat.OpenXml | MIT | https://github.com/dotnet/Open-XML-SDK |
| LLamaSharp | MIT | https://github.com/SciSharp/LLamaSharp |
| Google OR-Tools | Apache-2.0 | https://github.com/google/or-tools |
| Google Protobuf | BSD-3-Clause | https://github.com/protocolbuffers/protobuf |
| Microsoft.Data.Sqlite | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| Qwen3.5-9B GGUF | Apache-2.0 | https://huggingface.co/unsloth/Qwen3.5-9B-GGUF |
| SixLabors.Fonts | Apache-2.0 | https://github.com/SixLabors/Fonts |

Standard license texts:

- MIT: https://opensource.org/license/mit
- Apache License 2.0: https://www.apache.org/licenses/LICENSE-2.0
- BSD 3-Clause: https://opensource.org/license/bsd-3-clause

The complete license files and copyright notices for NuGet dependencies are also present inside the corresponding packages in the local NuGet cache and in the upstream repositories. Build-only tools (WiX Toolset, CSharpier and XAML Styler) are not part of the distributed application.

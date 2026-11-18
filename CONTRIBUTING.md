# Contributing to MeesaUpscaler

Thanks for helping with **MeesaJarJar's Mass Upscaler**. The repository is called
MeesaUpscaler; the executable and internal project names stay `FolderUpscaler`.

## Prerequisites

- Windows 10 version 1903 (build 18362) or newer, or Windows 11, x64.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- PowerShell 7 (`pwsh`) is recommended; Windows PowerShell 5.1 also works.

## Get started

```powershell
# 1. Fetch and verify the Real-ESRGAN x4plus model (not committed; about 64 MiB)
.\scripts\fetch-model.ps1

# 2. Build
dotnet build FolderUpscaler.sln -c Release

# 3. Run the tests
dotnet test tests\FolderUpscaler.Core.Tests\FolderUpscaler.Core.Tests.csproj -c Release

# 4. Optional: build the release executable
.\publish.ps1
```

The model download is idempotent; pass `-Force` to `fetch-model.ps1` to download it
again. The build fails early with a clear message if the model is missing.

## Coding style

- Follow the existing C# style: nullable enabled, implicit usings, file-scoped
  namespaces, 4-space indentation, and `_camelCase` private fields.
- Keep the Core engine free of UI dependencies, and keep WinForms/CLI behavior stable.
- Prefer small, focused changes. Avoid new NuGet dependencies unless they are clearly
  necessary and license-compatible.
- Add or update tests for engine, validation, and concurrency changes.

## Pull requests

- Describe the problem and the change, and note how you tested it.
- Keep pull requests focused; unrelated refactors belong in a separate PR.
- Make sure `dotnet build` and the Core tests pass before opening a PR.
- Do not commit the model, `dist/`, `bin/`, `obj/`, or other large binaries. The model
  is fetched by `scripts\fetch-model.ps1`; releases attach the executable.
- The app must stay offline and telemetry-free at runtime. No network calls, analytics,
  auto-updates, or background uploads.

By contributing, you agree that your contributions are licensed under the repository's
MIT License.

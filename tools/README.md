# Optional tools

These tools are development aids. They are not part of the app or the release build.

## FolderUpscaler.Benchmarks

A console harness that measures the Core engine on this machine. It generates its own
test images in a temporary folder (under `%TEMP%\opencode\FolderUpscalerBench`), runs
GPU and CPU cases, and removes the output afterwards unless
`FOLDERUPSCALER_KEEP_TEST_OUTPUT=1` is set.

```powershell
dotnet run --project tools\FolderUpscaler.Benchmarks -c Release -- bench
dotnet run --project tools\FolderUpscaler.Benchmarks -c Release -- stress
dotnet run --project tools\FolderUpscaler.Benchmarks -c Release -- probe
dotnet run --project tools\FolderUpscaler.Benchmarks -c Release -- all
```

- `bench` runs the reference GPU/CPU tile and batch timings.
- `stress` exercises concurrency and repeated runs.
- `probe` checks DirectML session creation and takes `--skip-same` to skip the
  same-session case. A native DirectML failure can terminate the process, so run it
  separately from the other modes.
- `all` runs `bench` and `stress` (not `probe`).

Reference numbers depend on the GPU, driver, CPU, image content, tile count, and worker
count. Treat them as local measurements, not guarantees.

## make-icon.ps1

Regenerates `src\FolderUpscaler\Assets\app.ico` from code (no source image needed).
Requires Windows and .NET's `System.Drawing` (included with Windows PowerShell).

```powershell
.\tools\make-icon.ps1
```

Run it only when intentionally changing the icon; otherwise the existing `.ico` stays
as-is.

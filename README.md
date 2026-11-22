# MeesaUpscaler

**MeesaJarJar's Mass Upscaler** — batch Real-ESRGAN upscaling for Windows.

[![build](https://github.com/MeesaJarJar/MeesaUpscaler/actions/workflows/build.yml/badge.svg)](https://github.com/MeesaJarJar/MeesaUpscaler/actions/workflows/build.yml)
[![latest release](https://img.shields.io/github/v/release/MeesaJarJar/MeesaUpscaler?label=download)](https://github.com/MeesaJarJar/MeesaUpscaler/releases/latest)

MeesaUpscaler is the public source repository for **MeesaJarJar's Mass Upscaler**, a
portable Windows app that upscales every image in a folder with Real-ESRGAN x4plus. It
runs entirely on your PC: no uploads, no network calls, no telemetry, and no separate
runtime or model to install.

> The GitHub repository is **MeesaUpscaler**. The application is **MeesaJarJar's Mass
> Upscaler**; the executable and internal projects keep the name **FolderUpscaler**.

![MeesaJarJar's Mass Upscaler main window](docs/screenshot.png)

## Download

Get the latest portable build from
**[GitHub Releases](https://github.com/MeesaJarJar/MeesaUpscaler/releases/latest)**.

The release asset is `FolderUpscaler.exe`: one self-contained Windows x64 executable
with the .NET runtime, ONNX Runtime, DirectML and the Real-ESRGAN model bundled in.
There is no installer and nothing else to download. Each release lists the SHA-256 of
the executable so you can verify it.

This repository ships **source**. The release executable is the no-install artifact for
most users. If you build from source, the Real-ESRGAN model (67,051,616 bytes, about
64 MiB) is **not committed**; `scripts\fetch-model.ps1` downloads and verifies it first.

## Quick start

1. Download `FolderUpscaler.exe` and run it. There is no installer; the single file
   contains the app, the .NET runtime, ONNX Runtime, DirectML and the model.
2. Choose the **Input folder** that contains your images.
3. Choose an **Output folder**. MeesaJarJar's Mass Upscaler suggests `<input>_upscaled`; you can
   also type a path or drag a folder onto either box.
4. Pick a **Scale**: `2x`, `3x` or `4x`.
5. Leave **Workers** on **Auto** unless you have a reason to change it.
6. Click **Start upscaling**.

Progress, per-file messages, warnings and failures appear in the log. Files that
already exist at the destination are skipped by default. When the run finishes, the
log and the status line report the execution mode and how many workers were used.

## What "Workers" means

Workers control how many files and image tiles may be in flight at the same time.
It is a throughput and memory setting, not a quality setting.

- **Auto** uses 3 workers on the GPU and 2 on the CPU. This is the recommended
  default and adapts to the actual execution mode.
- **1** processes one file and one tile at a time; this is the original sequential
  behavior and uses the least memory.
- **1 through 64** are explicit worker counts. Higher values usually help batches of
  many small images, but use more RAM and GPU memory.
- The GUI and CLI both accept Auto and 1 through 64. The GPU inference session pool
  itself is capped at 4 DirectML sessions, so very high worker counts mostly overlap
  decoding, resizing and saving rather than creating dozens of GPU contexts.
- CPU inference is serialized on one shared session to keep output deterministic;
  additional CPU workers overlap file and image work. The CPU runtime itself already
  uses several cores per inference.

The engine splits each image into 192 px core tiles. For a single large image,
several workers can process different tiles from that image in parallel. For many
small images, workers process different files in parallel. Files and tiles share
one bounded worker pool, so the scheduler can keep the GPU or CPU busy either way.

Your Workers choice is saved in `%AppData%\FolderUpscaler\settings.json` together
with the other options.

## Portable, offline, no install

- One executable: `FolderUpscaler.exe`.
- No installer, no admin rights, no .NET download, no model download at runtime.
- The .NET runtime, Windows Desktop runtime, ONNX Runtime, DirectML and the
  Real-ESRGAN x4plus ONNX model are bundled.
- **Windows 10 version 1903 (build 18362) or newer, x64 only.** Windows 11 x64 is
  supported.
- The app works without an internet connection.

The executable is a self-contained single-file build. On first launch Windows may
spend a few seconds extracting the native libraries to a temporary folder; later
launches reuse the extraction cache. The first upscale also loads and warms up the
model, which is slower than the rest of the run.

## Supported formats and folder behavior

Supported input extensions (case-insensitive):

`png`, `jpg`, `jpeg`, `webp`, `bmp`, `tif`, `tiff`

- Input is scanned recursively. The relative folder structure is mirrored in the
  output folder.
- Output names, extensions and formats are preserved by default. An optional regex
  find/replace (see below) can change output base names while preserving extensions;
  images are never converted to a different format.
- The output folder is created if it does not exist.
- Existing destination files are skipped by default. Clear **Skip files that already
  exist** in the app, or use `--overwrite` on the CLI, to re-process them.
- The output folder may be inside the input folder. The output subtree is excluded
  from scanning, so outputs are never fed back in as inputs.
- The input and output folders cannot be the same folder.
- Files are written through a temporary file and moved into place, so an
  interrupted file does not leave a partial destination image behind.

### Renaming output files

The **File names** card applies an optional .NET regular expression to each output
file's base name (the part before the extension). **Find (regex)** matches and
**Replace with** substitutes; leave **Replace with** empty to delete the match. The
extension and image format are never changed, so `Item 0x12345.png` with Find
`^Item\s+` and an empty Replace becomes `0x12345.png`. .NET substitutions such as
`$1` and `${name}` are supported in the replacement, and the card shows a live
example using `Item 0x12345.png`.

If two inputs map to the same output name, the run stops with an error instead of
overwriting a file. Invalid patterns and replacements that produce an empty or
invalid file name are reported before any image is processed.

On the command line, the same rule is available as `--rename-pattern` and
`--rename-replacement`.

## Output quality, metadata and limits

- The model is natively 4x. `2x` and `3x` results are produced by Lanczos3
  downsampling of the native 4x result to the exact target size.
- Files are re-encoded, not passed through: PNG and BMP use their regular encoders,
  JPEG and WebP use quality 95, and TIFF uses Deflate compression. Outputs are not
  byte-identical to the input.
- Pixels are auto-oriented during decode. EXIF is intentionally **not** copied,
  including camera fields and GPS data.
- Alpha transparency is preserved. DPI/resolution metadata and the ICC profile are
  copied when present.
- Images whose output would exceed **250 megapixels** are refused before allocation.
  Outputs larger than **120 megapixels** are allowed but produce a warning in the
  log because they may use a lot of memory.
- Animated and multi-frame/multi-page images (for example animated WebP, APNG or
  multi-page TIFF) are not supported. They are skipped and reported as failed in
  the run summary.
- More workers means more decoded images in memory at once. Very large images plus
  a high worker count can exhaust RAM, so lower Workers if memory is tight.

## GPU, CPU and performance

- **DirectML GPU** is the default. If DirectML is unavailable, or the GPU session
  cannot be created, the run automatically falls back to CPU and says so in the log
  and status pill.
- **CPU** works everywhere but is much slower. Use `--cpu` on the CLI, or clear
  **Use GPU (DirectML)** in the app, to force it.
- Model sessions are cached while the app is open. Changing the execution mode or
  worker count recreates the session pool, which adds some startup cost.
- The first run includes model load and warmup; subsequent files in the same
  session do not pay that cost again.

Reference numbers from the core engine benchmark on an **NVIDIA RTX 4070**:

| Mode | Approximate time per 192 px core tile |
| --- | --- |
| GPU (DirectML) | ~170 ms |
| CPU | ~4.9 s |

These are reference measurements on one machine, not guarantees. Actual speed
depends on the GPU, driver, CPU, image content, tile count and the number of
workers. Larger images have many tiles; smaller images have fewer. Do not assume a
fixed time per photo.

## Command line

The app is normally a GUI, but the same executable has a batch CLI. Add `--cli` for
a batch run.

```text
FolderUpscaler.exe --cli --input <folder> --output <folder> [options]
```

| Option | Meaning |
| --- | --- |
| `--input <folder>` | Folder to scan recursively (required) |
| `--output <folder>` | Destination folder (required) |
| `--scale` | Upscale factor: 2, 3, or 4 (default: 4) |
| `--workers 0..64` | Files/tiles processed in parallel; `0` = Auto (default: 0) |
| `--cpu` | Force CPU instead of DirectML GPU |
| `--overwrite` | Re-process files that already exist |
| `--log <file>` | Also write logs to a UTF-8 text file |
| `--rename-pattern <regex>` | .NET regex applied to output base names (extension preserved) |
| `--rename-replacement <text>` | Replacement text (`$1`, `${name}`); omit to delete the match |
| `--help` | Show help |
| `--version` | Show the version |

Examples:

```powershell
# Auto workers on the GPU, skip existing outputs
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_upscaled" --scale 4

# Three workers, CPU only, overwrite existing outputs, keep a log
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_upscaled" `
  --scale 3 --workers 3 --cpu --overwrite --log "D:\Photos_upscaled\run.log"

# Strip a leading "Item " from output file names (omitted replacement deletes it)
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_upscaled" --rename-pattern "^Item\s+"
```

The CLI summary reports the execution mode, the requested worker setting, and the
number of workers actually used (`WorkersUsed`). Exit codes:

| Code | Meaning |
| --- | --- |
| 0 | Success (no failed files, not cancelled) |
| 1 | One or more files failed |
| 2 | Invalid arguments or a fatal error |
| 3 | Cancelled |

### Running the CLI from PowerShell

`FolderUpscaler.exe` is a GUI-subsystem (WinExe) executable, so PowerShell does not
wait for it and does not reliably attach its console output. Use `Start-Process
-Wait` when you need to wait for completion and read the exit code:

```powershell
$arguments = '--cli --input "D:\Photos" --output "D:\Photos_upscaled" --scale 4 --workers 3'
$process = Start-Process .\FolderUpscaler.exe -ArgumentList $arguments -Wait -PassThru
$process.ExitCode
```

Quotes inside the single argument string are important for paths that contain
spaces. Redirect the log with `--log` if you want a durable record.

## Build from source

Prerequisites: Windows x64 and the .NET 10 SDK. PowerShell 7 (`pwsh`) is recommended;
Windows PowerShell 5.1 also works.

```powershell
# 1. Fetch and verify the Real-ESRGAN model (idempotent; -Force re-downloads)
.\scripts\fetch-model.ps1

# 2. Build everything
dotnet build FolderUpscaler.sln -c Release

# 3. Core engine tests
dotnet test tests\FolderUpscaler.Core.Tests\FolderUpscaler.Core.Tests.csproj -c Release

# 4. Release single-file executable
.\publish.ps1
```

The model is not committed. `scripts\fetch-model.ps1` downloads
`RealESRGAN_x4plus.onnx` from
[Hugging Face](https://huggingface.co/SceneWorks/real-esrgan-onnx), verifies the exact
size (67,051,616 bytes) and SHA-256, and places it at
`src\FolderUpscaler.Core\Assets\RealESRGAN_x4plus.onnx`. The Core project embeds that
file as a resource; the build stops with a clear message if it is missing.

```text
SHA-256: 5c586662929cbc686c1a5c38d9c060dbdb4ea5863a1f7672b8c0761e6b89c033
```

The model is Real-ESRGAN x4plus, licensed under **BSD 3-Clause**. The weights are
embedded in the assembly for the build, not redistributed as repository content.

`publish.ps1` cleans `dist`, publishes a Release `win-x64` **self-contained
single-file** executable with native libraries and compression enabled
(`DebugType=None`, `DebugSymbols=false`), and removes everything except the app.
The result is:

```text
dist\FolderUpscaler.exe
```

That one file is the distributable. Do not copy the contents of `bin` or `obj`.

## Repository layout

```text
MeesaUpscaler/
|-- src/
|   |-- FolderUpscaler.Core/          Engine, tiling, batch scheduler, embedded model
|   `-- FolderUpscaler/               WinForms UI, CLI host, settings, icons
|-- tests/
|   `-- FolderUpscaler.Core.Tests/    Engine, validation, concurrency and integration tests
|-- scripts/
|   `-- fetch-model.ps1               Downloads and verifies the Real-ESRGAN model
|-- tools/
|   |-- FolderUpscaler.Benchmarks/    Optional GPU/CPU benchmark harness
|   |-- make-icon.ps1                 Regenerates the app icon
|   `-- README.md                     Notes on the optional tools
|-- docs/
|   `-- screenshot.png                README screenshot
|-- .github/workflows/                CI build and tagged release workflows
|-- publish.ps1                       Single-file release build
|-- FolderUpscaler.sln
|-- CHANGELOG.md
|-- CONTRIBUTING.md
|-- LICENSE
`-- THIRD-PARTY-NOTICES.txt
```

## Contributing

Contributions are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for prerequisites,
build and test commands, coding style, and pull request expectations. In short: keep
the app offline and telemetry-free at runtime, add tests for engine changes, and never
commit the model, `dist/`, `bin/`, `obj/`, or other large binaries.

## Safety notes

- The executable is **not code-signed**. Windows SmartScreen may show "Windows
  protected your PC". Choose **More info → Run anyway** only when you obtained the
  file from a source you trust.
- Single-file self-extraction and native ONNX/DirectML binaries occasionally
  trigger antivirus false positives. Verify the file's source or hash if that
  happens.
- Only process images you trust. Image decoders parse complex, untrusted input.
  The app pins **Six Labors ImageSharp 3.1.12**; like any decoder it has had
  security advisories in the past. Update the dependency when a newer compatible
  release is available, and avoid feeding it arbitrary files from untrusted
  sources.
- The app collects no telemetry and makes no network requests during normal use.

## License

- **MeesaJarJar's Mass Upscaler application:** MIT License (`LICENSE`).
- **Real-ESRGAN x4plus model:** BSD 3-Clause.
- **ONNX Runtime and DirectML:** MIT (the bundled `DirectML.dll` is also subject to
  Microsoft's DirectML license terms).
- **Six Labors ImageSharp:** Six Labors Split License; this open-source project
  uses the Apache 2.0 option.
- **.NET runtime and Windows Desktop runtime:** MIT.

The full license and third-party texts are embedded in the executable and shown
under **About & licenses**, and are also available in `THIRD-PARTY-NOTICES.txt`. The
app's own MIT text is in `LICENSE`.

# MeesaUpscaler

**MeesaJarJar's Mass Upscaler** — batch AI image upscaling for Windows.

[![build](https://github.com/MeesaJarJar/MeesaUpscaler/actions/workflows/build.yml/badge.svg)](https://github.com/MeesaJarJar/MeesaUpscaler/actions/workflows/build.yml)
[![latest release](https://img.shields.io/github/v/release/MeesaJarJar/MeesaUpscaler?label=download)](https://github.com/MeesaJarJar/MeesaUpscaler/releases/latest)

MeesaUpscaler is the public source repository for **MeesaJarJar's Mass Upscaler**, a
portable Windows app that upscales every image in a folder. It offers two selectable
engines: the embedded Real-ESRGAN x4plus model, which runs on DirectML with a CPU
fallback, and the optional Kandinsky ImageSR 2.0 sidecar for generative detail.
Everything runs on your PC: no uploads, no telemetry, and no network traffic beyond
loopback to the local sidecar.

> The GitHub repository is **MeesaUpscaler**. The application is **MeesaJarJar's Mass
> Upscaler**; the executable and internal projects keep the name **FolderUpscaler**.

![MeesaJarJar's Mass Upscaler main window](docs/screenshot.png)

## Download

Get the latest portable build from
**[GitHub Releases](https://github.com/MeesaJarJar/MeesaUpscaler/releases/latest)**.

The release asset is `FolderUpscaler.exe`: one self-contained Windows x64 executable
with the .NET runtime, ONNX Runtime, DirectML and the Real-ESRGAN model bundled in.
There is no installer. The default Real-ESRGAN engine needs nothing else to run; the
optional Kandinsky engine needs a one-time Python sidecar setup (see
[Engines](#engines)). Each release lists the SHA-256 of the executable so you can verify
it.

This repository ships **source**. The release executable is the no-install artifact for
most users. If you build from source, the Real-ESRGAN model (67,051,616 bytes, about
64 MiB) is **not committed**; `scripts\fetch-model.ps1` downloads and verifies it first.
The Kandinsky sidecar (`sidecar\`) is source-only as well: the single-file executable
does not embed it.

## Quick start

1. Download `FolderUpscaler.exe` and run it. There is no installer; the single file
   contains the app, the .NET runtime, ONNX Runtime, DirectML and the Real-ESRGAN model.
2. Choose the **Input folder** that contains your images.
3. Choose an **Output folder**. MeesaJarJar's Mass Upscaler suggests `<input>_upscaled`; you can
   also type a path or drag a folder onto either box.
4. Pick a **Model**: **Real-ESRGAN x4plus** (default) or **Kandinsky ImageSR 2.0** if you
   have set up the optional sidecar.
5. Pick a **Scale**: `2x`, `3x` or `4x`, or check **Downscale to Original Resolution** to
   get a clearer copy at the original size.
6. Leave **Workers** on **Auto** unless you have a reason to change it.
7. Click **Start upscaling**.

Progress, per-file messages, warnings and failures appear in the log. Files that
already exist at the destination are skipped by default. When the run finishes, the
log and the status line report the engine and how many workers were used.

## What "Workers" means

Workers control how many files may be in flight at the same time. It is a throughput
and memory setting, not a quality setting.

- **Auto** uses 3 workers on the GPU and 2 on the CPU with **Real-ESRGAN**. With
  **Kandinsky**, Auto uses 1 because the sidecar serializes inference; extra workers only
  overlap decode and save work. This is the recommended default and adapts to the
  selected engine and execution mode.
- **1** processes one file at a time; this is the original sequential behavior and uses
  the least memory.
- **1 through 64** are explicit worker counts. Higher values usually help batches of
  many small images, but use more RAM and GPU memory. **Kandinsky caps the effective
  count at 4** (`KandinskyMaxWorkers`); a higher value is reduced to 4 and the log says
  so, because more files in flight only add memory without adding inference throughput.
- The GUI and CLI both accept Auto and 1 through 64. The Real-ESRGAN GPU inference
  session pool itself is capped at 4 DirectML sessions, so very high worker counts
  mostly overlap decoding, resizing and saving rather than creating dozens of GPU
  contexts.
- Real-ESRGAN CPU inference is serialized on one shared session to keep output
  deterministic; additional CPU workers overlap file and image work. The CPU runtime
  itself already uses several cores per inference.

Real-ESRGAN splits each image into 192 px core tiles and can process several tiles from
one file in parallel. Concurrent tile work is not left unbounded: the backend gates it
with a semaphore sized to the planned worker count, so parallel files cannot multiply
into workers × workers simultaneous inferences. Decoding and saving still overlap across
files. Kandinsky processes one file at a time and tiles internally inside the sidecar. On
Real-ESRGAN, GPU inference is also bounded by the DirectML session pool.

Your Workers choice is saved in `%AppData%\FolderUpscaler\settings.json` together
with the other options.

### Downscale to Original Resolution

Check **Downscale to Original Resolution** in the Options card to save each result at
the source image's original width and height instead of upscaling it. With
**Real-ESRGAN**, the native 4x model still runs and the result is Lanczos-downscaled
back to 1x. With **Kandinsky**, the sidecar's native 1x enhancement pass is used. Either
way this is useful for producing a cleaner, sharper copy of an image without making the
files larger.

- The **Scale** selection is disabled and ignored while this is checked.
- Output names, extensions, formats, subfolders, alpha, DPI and ICC metadata behave
  exactly as in normal upscaling.
- The intermediate is handled tile by tile, so memory stays bounded; the saved file
  is at 1x.
- CLI equivalent: `--downscale-to-original`.

## Engines

MeesaJarJar's Mass Upscaler can run two super-resolution engines. Choose one with the
**Model** combo in the Options card, or with `--backend` on the CLI. The selection is
saved with the other options.

### Real-ESRGAN x4plus (default)

- Embedded ONNX model (about 64 MiB) running on ONNX Runtime; nothing extra to install.
- DirectML GPU by default, with automatic CPU fallback.
- Faithful reconstruction: it sharpens and rebuilds edges rather than inventing new
  content.
- Native 4x. `2x` and `3x` are produced by Lanczos3 downsampling of each native 4x
  tile to the exact target size; the `1x` result of **Downscale to Original Resolution**
  works the same way.
- Reference cost: about 4.9 s per 192 px core tile on CPU, or about 170 ms on the
  DirectML GPU of the benchmark machine (see
  [GPU, CPU and performance](#gpu-cpu-and-performance)).

### Kandinsky ImageSR 2.0 (optional)

- Runs in a local PyTorch sidecar (`sidecar\server.py`) that the app starts on first
  use and talks to over loopback HTTP. It needs a CUDA-capable GPU; when it is selected,
  the GPU checkbox is relabelled **Prefer GPU (CUDA)**.
- Native `1x`, `2x` and `4x`. `3x` is a native 4x pass followed by a Lanczos downscale.
- **Creativity** spinner (0-8, default 4; enabled only for Kandinsky) controls how much
  detail the model is allowed to invent. Higher values are more inventive; lower values
  stay closer to the source.
- It generates detail instead of interpolating it. On flat, repeating textures such as
  walls, floors and roofs, it can reinterpret the tiling pattern and produce detail
  that was never in the source. That is the honest tradeoff: use Real-ESRGAN when
  faithful reconstruction matters, and Kandinsky when you want a more detailed-looking
  result.

Kandinsky is materially heavier than Real-ESRGAN. The sidecar loads the model once at
startup: the BF16 bundle is 7.6 GB of weights, the optional GGUF Q8_0 build is 4.0 GB.
Close other GPU-heavy applications before a Kandinsky run.

On a 12 GB RTX 4070 the BF16 bundle does not fit. After loading, Torch reports no free
VRAM, Windows pages the weights, and a 44×106 sprite takes roughly **8-18 s** with spikes
past 40 s; Real-ESRGAN needs about 1 s for the same image. PyTorch's
`expandable_segments` allocator option is unsupported on Windows, so it cannot compact
its way out of that.

The **GGUF Q8_0 build is the supported fix** when BF16 does not fit. It reserves about
9.1 GB instead of 12.8 GB, so the weights stay resident: the same sprite takes
**about 3.5 s**, and the output is visually indistinguishable (45.6 dB PSNR against BF16,
identical alpha). Install it with `.\sidecar\bootstrap.ps1 -Gguf`, or point the app at an
existing file with `FOLDERUPSCALER_KANDINSKY_GGUF`. Kandinsky Lab also publishes an
INT8-ConvRot build; it requires a newer pipeline release than the one vendored here and
is **not** supported by this app.

### Setting up Kandinsky

The sidecar is optional. From the repository (or from a folder that contains the
`sidecar` directory next to the executable), run:

```powershell
.\sidecar\bootstrap.ps1
```

The script is idempotent and creates:

- `%LOCALAPPDATA%\FolderUpscaler\kandinsky-venv` — a Python 3.10+ virtual environment
  with PyTorch (CUDA 12.8 wheels) and the sidecar dependencies.
- `%LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr` — the pinned Kandinsky
  ImageSR 2.0 model bundle.

Budget about 5 GB for the Python environment plus 7.6 GB for the model, so roughly
13 GB of free disk space. Python 3.10 or newer must be on `PATH`, and the one-time
download needs an internet connection. After that the app spawns the sidecar
automatically on first use; the model load can take a while before the first image is
processed.

Add `-Gguf` to install the smaller Q8_0 transformer instead (4 GB instead of 7.6 GB, and
much faster on cards where BF16 does not fit). It downloads to
`%LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr-gguf` and prints the exact
command and `FOLDERUPSCALER_KANDINSKY_GGUF` value to use:

```powershell
.\sidecar\bootstrap.ps1 -Gguf
```

The following environment variables override the defaults when the sidecar lives
somewhere else or an existing service should be reused:

| Variable | Purpose |
| --- | --- |
| `FOLDERUPSCALER_KANDINSKY_PYTHON` | Python interpreter used to run the sidecar |
| `FOLDERUPSCALER_KANDINSKY_SCRIPT` | Path to `server.py` |
| `FOLDERUPSCALER_KANDINSKY_MODEL` | Path to the model bundle |
| `FOLDERUPSCALER_KANDINSKY_GGUF` | Path to a GGUF Q8_0 transformer to use instead of the BF16 weights |
| `FOLDERUPSCALER_KANDINSKY_URL` | Attach to an already-running sidecar instead of spawning one |

## Portable, offline, no install

- One executable: `FolderUpscaler.exe`.
- No installer, no admin rights, no .NET download. The default Real-ESRGAN engine needs
  no model download at runtime; the optional Kandinsky setup downloads its model once.
- The .NET runtime, Windows Desktop runtime, ONNX Runtime, DirectML and the
  Real-ESRGAN x4plus ONNX model are bundled.
- **Windows 10 version 1903 (build 18362) or newer, x64 only.** Windows 11 x64 is
  supported.
- The default Real-ESRGAN engine works without an internet connection. Kandinsky needs
  internet access while its Python environment and model are downloaded; once the model
  is local, inference is local and the only traffic is loopback HTTP between the app and
  its own sidecar.

The executable is a self-contained single-file build. On first launch Windows may
spend a few seconds extracting the native libraries to a temporary folder; later
launches reuse the extraction cache. The first upscale also loads and warms up the
model, which is slower than the rest of the run. The Kandinsky sidecar adds a separate
model load on first use.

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
- Both engines use the same scanning, renaming, metadata and save pipeline. The
  Kandinsky sidecar receives a PNG of the decoded source and returns a PNG; the app
  then re-encodes it in the original format like any other result.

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

- Real-ESRGAN is natively 4x: `2x` and `3x` results are produced by Lanczos3
  downsampling of the native 4x result. Kandinsky is natively `1x`, `2x` and `4x`;
  `3x` is its native 4x result downsampled with Lanczos3.
- **Downscale to Original Resolution** uses each engine's best route: Real-ESRGAN runs
  its native 4x model and downsamples to 1x; Kandinsky runs its native 1x pass.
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
  a high worker count can exhaust RAM, so lower Workers if memory is tight. Kandinsky
  also needs 8-10 GB of free VRAM regardless of the worker count.

## GPU, CPU and performance

- For **Real-ESRGAN**, **DirectML GPU** is the default. If DirectML is unavailable, or
  the GPU session cannot be created, the run automatically falls back to CPU and says
  so in the log and status pill.
- **Real-ESRGAN CPU** works everywhere but is much slower. Use `--cpu` on the CLI, or
  clear **Use GPU (DirectML)** in the app, to force it. With Kandinsky the sidecar
  reports whether it came up on CUDA in the log.
- Model sessions are cached while the app is open. Changing the engine, execution mode
  or worker count releases the previous backend, which adds some startup cost.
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

Kandinsky has no comparable tile figure here. The sidecar documentation reports that a
warm 4x request on the tested RTX 4070 takes a few seconds, with per-tile cost
materially higher than Real-ESRGAN because every request passes through the full
generative pipeline.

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
| `--backend esrgan\|kandinsky` | Super-resolution engine (default: `esrgan`) |
| `--creativity 0..8` | Kandinsky detail level; higher = more inventive (default: 4, ignored by Real-ESRGAN) |
| `--workers 0..64` | Files processed in parallel; `0` = Auto (default: 0) |
| `--cpu` | Force CPU instead of DirectML GPU (Real-ESRGAN; ignored by Kandinsky) |
| `--downscale-to-original` | Save at the source dimensions (1x); ignores `--scale` |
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

# Explicitly use Real-ESRGAN at native 2x
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_esrgan" `
  --backend esrgan --scale 2

# Kandinsky at native 4x with more inventive detail
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_kandinsky" `
  --backend kandinsky --scale 4 --creativity 6

# Three workers, CPU only, overwrite existing outputs, keep a log
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_upscaled" `
  --scale 3 --workers 3 --cpu --overwrite --log "D:\Photos_upscaled\run.log"

# Save clearer copies at the original dimensions (Real-ESRGAN native 4x -> 1x)
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_enhanced" --downscale-to-original

# Strip a leading "Item " from output file names (omitted replacement deletes it)
.\FolderUpscaler.exe --cli --input "D:\Photos" --output "D:\Photos_upscaled" --rename-pattern "^Item\s+"
```

The CLI summary reports the engine, the requested worker setting, and the number of
workers actually used (`WorkersUsed`). Exit codes:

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

## Troubleshooting

| Symptom | What to do |
| --- | --- |
| `Kandinsky sidecar python not found at ...` | Run `.\sidecar\bootstrap.ps1` once, or point `FOLDERUPSCALER_KANDINSKY_PYTHON` at an interpreter that has the sidecar dependencies. |
| Kandinsky fails to start or the sidecar dies mid-batch | The error message appends the tail of the sidecar's stderr (`Sidecar stderr: ...`). Read that first. If the process died, stop or finish the batch, restart the app, and retry; a new sidecar starts on the next run. You can also run `sidecar\server.py` by hand (see `sidecar\README.md`) to see the full traceback. |
| CUDA out of memory, or the PC becomes unresponsive during a Kandinsky batch | Close other GPU-heavy applications and browser tabs. The model needs roughly 8-10 GB of VRAM and stays loaded for the app session; lowering Workers reduces decode/save overlap but does not shrink the model. Use Real-ESRGAN if the GPU does not have enough memory. |
| Kandinsky is not available from a downloaded release executable | The single-file executable does not embed the Python sidecar. Keep the repository's `sidecar` folder next to the executable, or set `FOLDERUPSCALER_KANDINSKY_SCRIPT`, then run the bootstrap once. |

## Build from source

Prerequisites: Windows x64 and the .NET 10 SDK. PowerShell 7 (`pwsh`) is recommended;
Windows PowerShell 5.1 also works. The optional Kandinsky sidecar additionally needs
Python 3.10 or newer on `PATH`.

```powershell
# 1. Fetch and verify the Real-ESRGAN model (idempotent; -Force re-downloads)
.\scripts\fetch-model.ps1

# 2. Build everything
dotnet build FolderUpscaler.sln -c Release

# 3. Core engine tests
dotnet test tests\FolderUpscaler.Core.Tests\FolderUpscaler.Core.Tests.csproj -c Release

# 4. Release single-file executable
.\publish.ps1

# 5. Optional: set up the Kandinsky sidecar (not part of the single-file build)
.\sidecar\bootstrap.ps1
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

The embedded model is Real-ESRGAN x4plus, licensed under **BSD 3-Clause**. The weights
are embedded in the assembly for the build, not redistributed as repository content. The
optional Kandinsky pipeline is vendored Python source under `sidecar\kandinsky_image_sr\`
(MIT); its model weights are downloaded by `sidecar\bootstrap.ps1`, not committed.

`publish.ps1` cleans `dist`, publishes a Release `win-x64` **self-contained
single-file** executable with native libraries and compression enabled
(`DebugType=None`, `DebugSymbols=false`), and removes everything except the app.
The result is:

```text
dist\FolderUpscaler.exe
```

That one file is the distributable for the default Real-ESRGAN engine. The Kandinsky
sidecar is separate Python source under `sidecar\`; it is not embedded in the
executable, and `publish.ps1` removes everything else from `dist`. Do not copy the
contents of `bin` or `obj`.

## Repository layout

```text
MeesaUpscaler/
|-- src/
|   |-- FolderUpscaler.Core/          Engine, backends, tiling, batch scheduler, embedded model
|   `-- FolderUpscaler/               WinForms UI, CLI host, settings, icons
|-- tests/
|   `-- FolderUpscaler.Core.Tests/    Engine, backends, validation, concurrency and integration tests
|-- sidecar/                          Optional Kandinsky ImageSR 2.0 Python sidecar
|   |-- bootstrap.ps1                 Creates the venv and downloads the model
|   |-- server.py                     Loopback HTTP service spawned by the app
|   |-- kandinsky_image_sr/           Vendored MIT inference pipeline
|   `-- requirements.txt              Pinned Python dependencies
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
the app offline and telemetry-free at runtime (the only network traffic is loopback to
the optional Kandinsky sidecar), add tests for engine changes, and never commit the
model, `dist/`, `bin/`, `obj/`, or other large binaries.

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
- The Kandinsky setup installs Python packages from PyPI and the PyTorch CUDA wheel
  index. Review `sidecar\requirements.txt` and the bootstrap script before running it,
  and treat the generated virtual environment like any other local Python environment.
- The app collects no telemetry and uploads nothing. During a run, image data is only
  sent over loopback HTTP to the app's own sidecar on `127.0.0.1`. The Kandinsky setup
  downloads Python packages and model weights from the internet; after that, image data
  stays on the machine.

## License

- **MeesaJarJar's Mass Upscaler application:** MIT License (`LICENSE`).
- **Real-ESRGAN x4plus model:** BSD 3-Clause.
- **ONNX Runtime and DirectML:** MIT (the bundled `DirectML.dll` is also subject to
  Microsoft's DirectML license terms).
- **Six Labors ImageSharp:** Six Labors Split License; this open-source project
  uses the Apache 2.0 option.
- **.NET runtime and Windows Desktop runtime:** MIT.
- **Kandinsky ImageSR 2.0 sidecar and model:** MIT; the pipeline package is vendored
  under `sidecar\kandinsky_image_sr\`, and the weights are downloaded locally, not
  redistributed.
- **FLUX.1-schnell VAE (used by the Kandinsky bundle):** Apache 2.0, © Black Forest
  Labs.
- **Optional Kandinsky Python environment:** PyTorch, diffusers, transformers,
  accelerate, huggingface-hub, safetensors, Pillow, numpy and scipy are installed
  locally under their own licences and are not redistributed with the app.

The full license and third-party notices are embedded in the executable and shown
under **About & licenses**, and are also available in `THIRD-PARTY-NOTICES.txt`. The
vendored Kandinsky package's MIT text is in `sidecar\LICENSE-KANDINSKY-IMAGESR`. The
app's own MIT text is in `LICENSE`.

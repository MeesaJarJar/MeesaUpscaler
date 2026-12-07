# Changelog

## Unreleased

### Added

- **Downscale to Original Resolution** option in the Options card and
  `--downscale-to-original` in the CLI. Runs the native 4x model, then Lanczos-downscales
  the result back to the source image's dimensions (1x). The Scale selector is ignored
  while this is checked.
- Two selectable engines: embedded **Real-ESRGAN x4plus** (default) and optional
  **Kandinsky ImageSR 2.0** run by a local PyTorch sidecar. Choose with the new **Model**
  combo or `--backend esrgan|kandinsky`.
- **Creativity (0-8)** control for Kandinsky in the Options card and `--creativity` on
  the CLI (default 4; ignored by Real-ESRGAN).
- `IUpscaleBackend` seam with per-backend lifecycle: Real-ESRGAN owns its ONNX session
  pool, while Kandinsky spawns, supervises, retries and shuts down the sidecar.
- Optional `sidecar/` directory: a loopback HTTP service around the vendored
  MIT-licensed Kandinsky ImageSR 2.0 pipeline, a `bootstrap.ps1` that creates the Python
  environment and downloads the pinned model, and pinned Python requirements. The
  vendored package, model weights (MIT, downloaded rather than redistributed) and the
  FLUX.1-schnell VAE (Apache-2.0) are recorded in `THIRD-PARTY-NOTICES.txt`.
- Optional **GGUF Q8_0** transformer for Kandinsky (`--gguf` on the sidecar,
  `FOLDERUPSCALER_KANDINSKY_GGUF` for the app, `bootstrap.ps1 -Gguf` to install it).
  The 4 GB build reserves about 9.1 GB instead of 12.8 GB, so it stays resident on a
  12 GB card and runs about 2.9x faster than BF16 (3.5 s vs 10.4 s per 4x request) at
  45.6 dB PSNR versus BF16 with identical alpha.

### Changed

- Increased the default window height by 10% (900 -> 990) and migrated older saved
  window layouts once so the full options, preview and log area are visible.
- Batch scheduling now processes whole files through the backend seam. Each backend
  owns its inference gate: Real-ESRGAN parallelizes tiles within a file behind a
  semaphore sized to the planned worker count, so parallel files cannot multiply into
  workers x workers concurrent inferences, while Kandinsky serializes one pipeline call
  at a time.
- Kandinsky Auto uses one worker because the sidecar owns a single pipeline, and explicit
  worker counts are capped at four (`KandinskyMaxWorkers`) with a log line when reduced.
- The footer/device pill and CLI summary follow the selected engine (engine name,
  CUDA vs DirectML vs CPU, and creativity), and the About text lists both engines.
- Downscale to Original Resolution is engine-aware: Real-ESRGAN downsamples its native
  4x result, while Kandinsky uses its native 1x pass.

## 1.0.1 - 2026-11-22

### Added

- Optional regex output filename renaming in the GUI (**File names** card) and CLI
  (`--rename-pattern` / `--rename-replacement`). Only the base name changes; extensions
  and image formats are preserved.
- Live filename preview with pattern/replacement validation.
- Duplicate-destination detection and validation for empty, invalid, reserved, or
  overlong Windows file names.
- Rename details in progress logs (`source -> destination`).

### Changed

- Increased the default window height to fit the new **File names** card.

## 1.0.0 - 2026-11-18

- Initial public release: Real-ESRGAN x4plus batch folder upscaling, 2x/3x/4x output,
  DirectML GPU with CPU fallback, 1-64 workers, recursive folder mirroring, alpha and
  ICC/DPI preservation, CLI, and single-file Windows x64 build.

# Changelog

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

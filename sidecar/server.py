#!/usr/bin/env python
"""Minimal local HTTP sidecar for Kandinsky ImageSR 2.0.

Standard-library HTTP layer, one shared pipeline, one inference slot. Startup
writes exactly two machine readable lines to stdout:

    PORT=<actual port>
    READY=<seconds it took to load>

Everything else (access logs, diagnostics, tracebacks) goes to stderr.
"""

from __future__ import annotations

import argparse
import io
import json
import os
import signal
import sys
import tempfile
import threading
import time
import traceback
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

# Same allocator tuning as the reference demo; set before torch is imported.
os.environ.setdefault("PYTORCH_CUDA_ALLOC_CONF", "expandable_segments:True")

import numpy as np
import torch
from huggingface_hub import snapshot_download
from PIL import Image, ImageOps
from scipy import ndimage

from kandinsky_image_sr import KandinskyImageSRPipeline
from kandinsky_image_sr.image_processor import to_srgb
from kandinsky_image_sr.png import save_png
from kandinsky_image_sr.quantization import load_quantized_pipeline

MODEL_ID = "kandinskylab/Kandinsky-ImageSR-2.0"
MODEL_REVISION = "a4c0b6cdb9456c7dca23771303d5059d8b610807"
ALLOW_PATTERNS = ["model_index.json", "transformer/*.json", "transformer/*.safetensors", "vae/*"]
SCALES = (1, 2, 4)  # native model factors, reported by /health
SUPPORTED_SCALES = (1, 2, 3, 4)  # 3 is a 4x pass plus Lanczos downscale
CREATIVITY_LEVELS = tuple(range(9))
DTYPES = {"bfloat16": torch.bfloat16, "float16": torch.float16, "float32": torch.float32}
MAX_BODY_BYTES = 128 * 1024 * 1024
MAX_ERROR_CHARS = 500

# We enforce our own, scale-aware cap and return 413 before decoding pixels.
Image.MAX_IMAGE_PIXELS = None

SERVICE: "Service | None" = None


def one_line(exc: BaseException) -> str:
    """Squash an exception and its last frame to one readable line."""
    frames = traceback.extract_tb(exc.__traceback__)
    where = ""
    if frames:
        last = frames[-1]
        where = f" @ {Path(last.filename).name}:{last.lineno} {last.name}()"
    return f"{type(exc).__name__}: {exc}".replace("\n", " ").strip() + where


class ApiError(Exception):
    """An error that maps directly to an HTTP JSON response."""

    def __init__(self, status: int, message: str) -> None:
        super().__init__(message)
        self.status = status
        self.message = message


def fit_input_size(size: tuple[int, int], scale: int, max_side: int) -> tuple[int, int]:
    """Same rule as the demo's `_fit_input_size`."""
    max_input_side = max_side // scale
    longest_side = max(size)
    if longest_side <= max_input_side:
        return size
    width, height = size
    ratio = max_input_side / longest_side
    return max(1, round(width * ratio)), max(1, round(height * ratio))


def edge_fill(rgba: np.ndarray) -> np.ndarray:
    """Repaint transparent pixels with the colour of the nearest opaque pixel."""
    rgb = rgba[..., :3]
    transparent = rgba[..., 3] == 0
    if not transparent.any():
        return np.ascontiguousarray(rgb)
    # Non-zero (transparent) pixels get the index of their nearest zero
    # (opaque) neighbour, which is exactly the colour to smear outwards.
    _, (iy, ix) = ndimage.distance_transform_edt(transparent, return_indices=True)
    return np.ascontiguousarray(rgb[iy, ix])


class FifoGate:
    """Serialises inference in arrival order and exposes a busy flag."""

    def __init__(self) -> None:
        self._condition = threading.Condition(threading.Lock())
        self._next_ticket = 0
        self._now_serving = 0
        self._busy = False
        self._active = 0

    @property
    def busy(self) -> bool:
        return self._busy

    @property
    def active(self) -> int:
        return self._active

    @contextmanager
    def hold(self):
        # Condition's lock is held for the whole body, so only one inference
        # runs at a time; waiters release it and wake in ticket order.
        with self._condition:
            ticket = self._next_ticket
            self._next_ticket += 1
            while ticket != self._now_serving:
                self._condition.wait()
            self._busy = True
            self._active += 1
            try:
                yield
            finally:
                self._active -= 1
                self._busy = False
                self._now_serving += 1
                self._condition.notify_all()


class Service:
    """Holds the single pipeline, the inference gate and server settings."""

    def __init__(self, args: argparse.Namespace) -> None:
        self.args = args
        self.gate = FifoGate()
        self.pipeline: KandinskyImageSRPipeline | None = None
        self._load_lock = threading.Lock()
        self.server: ThreadingHTTPServer | None = None
        self.model_path: Path | None = None
        self.dtype = DTYPES[args.dtype]
        self.device = torch.device(args.device)
        # Q8_0 GGUF loading always computes in bfloat16; --dtype does not apply there.
        self.gguf_path: Path | None = (
            Path(args.gguf).expanduser().resolve() if getattr(args, "gguf", None) else None
        )

    @property
    def variant(self) -> str:
        return "gguf-q8" if self.gguf_path is not None else "bf16"

    def _resolve_model(self) -> Path:
        if self.args.model:
            path = Path(self.args.model).expanduser().resolve()
            if not (path / "model_index.json").is_file():
                raise FileNotFoundError(f"--model does not look like a Kandinsky ImageSR bundle: {path}")
            # A GGUF file supplies the transformer weights, so no safetensors are needed.
            if self.gguf_path is None and not list((path / "transformer").glob("*.safetensors")):
                raise FileNotFoundError(f"--model does not look like a Kandinsky ImageSR bundle: {path}")
            return path
        if self.gguf_path is not None and (self.gguf_path.parent / "model_index.json").is_file():
            # The GGUF release ships the configs next to the .gguf file.
            return self.gguf_path.parent
        return Path(
            snapshot_download(
                MODEL_ID,
                revision=MODEL_REVISION,
                allow_patterns=ALLOW_PATTERNS,
                token=False,
            )
        )

    def load(self) -> None:
        """Load the pipeline once. Safe to call from a handler thread."""
        with self._load_lock:
            if self.pipeline is not None:
                return
            started = time.perf_counter()
            path = self._resolve_model()
            self.model_path = path
            if self.gguf_path is not None:
                sys.stderr.write(f"loading GGUF pipeline from {path} + {self.gguf_path}\n")
                self.pipeline = load_quantized_pipeline(
                    str(path), str(self.gguf_path), str(self.device)
                ).to(self.device)
            else:
                sys.stderr.write(f"loading pipeline from {path}\n")
                self.pipeline = KandinskyImageSRPipeline.from_pretrained(
                    str(path), dtype=self.dtype, local_files_only=True
                ).to(self.device)
            load_seconds = time.perf_counter() - started
            sys.stderr.write(
                f"pipeline loaded in {load_seconds:.2f}s on {self.device} "
                f"({self.args.dtype}, variant={self.variant})\n"
            )
            if self.device.type == "cuda" and torch.cuda.is_available():
                free, total = torch.cuda.mem_get_info()
                sys.stderr.write(
                    f"vram after load: free={free // (1024 * 1024)}MiB "
                    f"total={total // (1024 * 1024)}MiB\n"
                )
            sys.stderr.flush()

    def ensure_loaded(self) -> KandinskyImageSRPipeline:
        if self.pipeline is None:
            self.load()
        assert self.pipeline is not None
        return self.pipeline

    def health(self) -> dict:
        cuda_available = torch.cuda.is_available()
        gpu = None
        vram_total = 0
        if cuda_available:
            try:
                gpu = torch.cuda.get_device_name(0)
                vram_total = int(torch.cuda.get_device_properties(0).total_memory // (1024 * 1024))
            except Exception:  # pragma: no cover - driver hiccup
                gpu = None
                vram_total = 0
        payload = {
            "status": "ready",
            "model": MODEL_ID,
            "revision": MODEL_REVISION,
            "device": str(self.args.device),
            "dtype": str(self.args.dtype),
            "torch": torch.__version__,
            "cuda": torch.version.cuda,
            "gpu": gpu,
            "vramTotalMiB": vram_total,
            "scales": list(SCALES),
            "creativity": list(CREATIVITY_LEVELS),
            "maxSide": int(self.args.max_side),
            "busy": self.gate.busy,
            "variant": self.variant,
        }
        if self.gguf_path is not None:
            payload["gguf"] = self.gguf_path.name
            try:
                payload["ggufMiB"] = int(self.gguf_path.stat().st_size // (1024 * 1024))
            except OSError:  # pragma: no cover - file vanished after startup
                payload["ggufMiB"] = 0
            # GGUF Q8_0 always runs bf16 math regardless of the --dtype flag.
            payload["dtype"] = "bfloat16"
        return payload


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "FolderUpscalerImageSR/1.0"
    sys_version = ""

    # ------------------------------------------------------------- plumbing
    def log_message(self, fmt: str, *args) -> None:
        sys.stderr.write(f"[{self.log_date_time_string()}] {fmt % args}\n")
        sys.stderr.flush()

    def _send(self, status: int, content_type: str, body: bytes, extra: dict | None = None, close: bool = False) -> None:
        if getattr(self, "_sent", False):
            return
        self._sent = True
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        for key, value in (extra or {}).items():
            self.send_header(key, value)
        if close:
            self.send_header("Connection", "close")
            self.close_connection = True
        self.end_headers()
        try:
            self.wfile.write(body)
            self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError):
            pass

    def _send_json(self, status: int, payload: dict, close: bool = False) -> None:
        body = json.dumps(payload, ensure_ascii=True, separators=(",", ":")).encode("utf-8")
        self._send(status, "application/json; charset=utf-8", body, close=close)

    def _error(self, status: int, message: str) -> None:
        # Unread request bodies can desync keep-alive, so close on errors.
        self._send_json(status, {"error": message}, close=True)

    def _safe(self, fn) -> None:
        self._sent = False
        try:
            fn()
        except ApiError as exc:
            self._error(exc.status, exc.message)
        except BaseException as exc:  # never let a handler kill the server
            traceback.print_exc(file=sys.stderr)
            self._error(500, one_line(exc)[:MAX_ERROR_CHARS])

    # --------------------------------------------------------------- routes
    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        self._safe(self._route_get)

    def do_POST(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        self._safe(self._route_post)

    def _route_get(self) -> None:
        path = urlsplit(self.path).path
        if path == "/health":
            assert SERVICE is not None
            self._send_json(200, SERVICE.health())
            return
        raise ApiError(404, f"unknown endpoint: {path}")

    def _route_post(self) -> None:
        path = urlsplit(self.path).path
        if path == "/upscale":
            self._upscale()
            return
        if path == "/shutdown":
            self._send_json(200, {"status": "stopping"})
            service = SERVICE
            if service is not None and service.server is not None:
                threading.Thread(target=service.server.shutdown, name="http-shutdown", daemon=True).start()
            return
        raise ApiError(404, f"unknown endpoint: {path}")

    # -------------------------------------------------------------- upscale
    def _upscale(self) -> None:
        started = time.perf_counter()
        scale, creativity = self._parse_upscale_query()
        body = self._read_body()

        try:
            with Image.open(io.BytesIO(body)) as opened:
                if opened.width * opened.height > SERVICE.args.max_side * SERVICE.args.max_side:
                    raise ApiError(
                        413,
                        f"image has {opened.width * opened.height} pixels; "
                        f"cap is {SERVICE.args.max_side * SERVICE.args.max_side}",
                    )
                opened.load()
                decoded = ImageOps.exif_transpose(opened)
        except ApiError:
            raise
        except BaseException as exc:  # noqa: BLE001 - reported as 400
            raise ApiError(400, f"cannot decode image: {one_line(exc)[:300]}") from exc

        if decoded.width < 1 or decoded.height < 1:
            raise ApiError(400, "image has no pixels")

        has_alpha = decoded.mode in ("RGBA", "LA", "PA") or "transparency" in decoded.info
        alpha_array: np.ndarray | None = None
        if has_alpha:
            rgba = np.asarray(decoded.convert("RGBA"), dtype=np.uint8)
            alpha_array = rgba[..., 3]
            if not alpha_array.any():
                raise ApiError(422, "image is fully transparent")
            if (alpha_array < 255).any():
                rgb_array = edge_fill(rgba)
            else:
                rgb_array = np.ascontiguousarray(rgba[..., :3])
            rgb_image = Image.fromarray(rgb_array, mode="RGB")
            if decoded.info.get("icc_profile"):
                rgb_image.info["icc_profile"] = decoded.info["icc_profile"]
            rgb = to_srgb(rgb_image)
        else:
            rgb = to_srgb(decoded)

        source_size = rgb.size
        fitted_size = fit_input_size(source_size, scale, SERVICE.args.max_side)
        if fitted_size != source_size:
            rgb = rgb.resize(fitted_size, resample=Image.Resampling.LANCZOS)

        expected = (fitted_size[0] * scale, fitted_size[1] * scale)
        infer_scale = 4 if scale == 3 else scale
        pipeline = SERVICE.ensure_loaded()

        with SERVICE.gate.hold():
            try:
                with torch.inference_mode():
                    result = pipeline(rgb, upscale_factor=infer_scale, creativity=creativity).images[0]
            except BaseException as exc:  # noqa: BLE001 - 500 with traceback
                traceback.print_exc(file=sys.stderr)
                raise ApiError(500, one_line(exc)[:MAX_ERROR_CHARS]) from exc

        if scale == 3:
            result = result.resize(expected, resample=Image.Resampling.LANCZOS)
        elif result.size != expected:
            result = result.resize(expected, resample=Image.Resampling.LANCZOS)
        if result.size != expected:
            raise ApiError(500, f"internal size mismatch: got {result.size}, expected {expected}")
        result = result.convert("RGB")

        if alpha_array is not None:
            up_alpha = Image.fromarray(alpha_array, mode="L").resize(
                expected, resample=Image.Resampling.LANCZOS
            )
            result.putalpha(up_alpha)

        png = self._encode_png(result)
        elapsed_ms = int(round((time.perf_counter() - started) * 1000))
        memory = ""
        if SERVICE.device.type == "cuda":
            peak_mib = torch.cuda.max_memory_allocated() // (1024 * 1024)
            reserved_mib = torch.cuda.memory_reserved() // (1024 * 1024)
            memory = f" gpu_peak={peak_mib}MiB gpu_reserved={reserved_mib}MiB"
        sys.stderr.write(
            f"upscale scale={scale} creativity={creativity} "
            f"{decoded.width}x{decoded.height}->{result.width}x{result.height} "
            f"{elapsed_ms} ms{memory}\n"
        )
        sys.stderr.flush()

        self._send(
            200,
            "image/png",
            png,
            extra={
                "X-Output-Width": str(result.width),
                "X-Output-Height": str(result.height),
                "X-Input-Width": str(decoded.width),
                "X-Input-Height": str(decoded.height),
                "X-Elapsed-Ms": str(elapsed_ms),
                "X-Scale": str(scale),
                "X-Creativity": str(creativity),
            },
        )

    def _parse_upscale_query(self) -> tuple[int, int]:
        query = parse_qs(urlsplit(self.path).query, keep_blank_values=True)
        scale = self._int_param(query, "scale", 4)
        creativity = self._int_param(query, "creativity", 4)
        if scale not in SUPPORTED_SCALES:
            raise ApiError(400, f"scale must be one of {', '.join(map(str, SUPPORTED_SCALES))}")
        if creativity not in CREATIVITY_LEVELS:
            raise ApiError(400, f"creativity must be an integer from 0 to {CREATIVITY_LEVELS[-1]}")
        return scale, creativity

    @staticmethod
    def _int_param(query: dict, name: str, default: int) -> int:
        values = query.get(name)
        if not values:
            return default
        raw = values[0].strip()
        try:
            return int(raw)
        except ValueError as exc:
            raise ApiError(400, f"{name} must be an integer") from exc

    def _read_body(self) -> bytes:
        raw_length = self.headers.get("Content-Length")
        if raw_length is None:
            raise ApiError(400, "Content-Length header is required")
        try:
            length = int(raw_length)
        except ValueError as exc:
            raise ApiError(400, "invalid Content-Length") from exc
        if length < 1:
            raise ApiError(400, "request body is empty")
        if length > MAX_BODY_BYTES:
            raise ApiError(413, f"request body exceeds {MAX_BODY_BYTES} bytes")
        body = self.rfile.read(length)
        if len(body) != length:
            raise ApiError(400, "request body ended early")
        return body

    @staticmethod
    def _encode_png(image: Image.Image) -> bytes:
        with tempfile.TemporaryDirectory(prefix="imagesr-png-") as directory:
            path = Path(directory) / "output.png"
            save_png(image, path)
            return path.read_bytes()


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Kandinsky ImageSR 2.0 local sidecar")
    parser.add_argument("--host", default="127.0.0.1", help="bind address (loopback only unless --allow-remote)")
    parser.add_argument("--port", type=int, default=0, help="TCP port; 0 picks an ephemeral port")
    parser.add_argument("--model", default=None, help="local model bundle directory")
    parser.add_argument(
        "--gguf",
        default=None,
        help="Q8_0 GGUF transformer file; loads it with the --model bundle's configs",
    )
    parser.add_argument("--device", default="cuda", help="torch device, e.g. cuda or cpu")
    parser.add_argument("--dtype", default="bfloat16", choices=sorted(DTYPES), help="inference dtype")
    parser.add_argument("--max-side", type=int, default=8192, help="maximum output side in pixels")
    parser.add_argument(
        "--warmup",
        action=argparse.BooleanOptionalAction,
        default=True,
        help="load the pipeline before serving (default: on)",
    )
    parser.add_argument("--allow-remote", action="store_true", help="allow binding a non-loopback address")
    args = parser.parse_args(argv)
    if args.max_side < 1:
        parser.error("--max-side must be positive")
    if not 0 <= args.port <= 65535:
        parser.error("--port must be between 0 and 65535")
    if args.gguf is not None:
        gguf_path = Path(args.gguf).expanduser()
        if not gguf_path.is_file():
            parser.error(f"--gguf does not point at a file: {gguf_path}")
        if gguf_path.suffix.lower() != ".gguf":
            parser.error(f"--gguf must be a .gguf file: {gguf_path}")
        if args.dtype != "bfloat16":
            sys.stderr.write(
                f"--gguf always computes in bfloat16; ignoring --dtype={args.dtype}\n"
            )
    return args


def main(argv: list[str] | None = None) -> int:
    global SERVICE

    args = parse_args(argv)
    loopback = {"127.0.0.1", "::1", "localhost"}
    if args.host not in loopback and not args.allow_remote:
        sys.stderr.write(f"refusing to bind non-loopback address {args.host!r} without --allow-remote\n")
        print(f"ERROR=refusing to bind {args.host} without --allow-remote", flush=True)
        return 2

    try:
        server = ThreadingHTTPServer((args.host, args.port), Handler)
    except OSError as exc:
        print(f"ERROR={one_line(exc)}", flush=True)
        return 1
    server.daemon_threads = True

    SERVICE = Service(args)
    SERVICE.server = server

    def _stop(signum, _frame) -> None:
        sys.stderr.write(f"received signal {signum}; shutting down\n")
        sys.stderr.flush()
        threading.Thread(target=server.shutdown, name="signal-shutdown", daemon=True).start()

    for name in ("SIGINT", "SIGTERM"):
        if hasattr(signal, name):
            try:
                signal.signal(getattr(signal, name), _stop)
            except (ValueError, OSError):  # pragma: no cover - non-main thread
                pass

    actual_port = server.server_address[1]
    print(f"PORT={actual_port}", flush=True)
    sys.stderr.write(f"listening on http://{args.host}:{actual_port}\n")
    sys.stderr.flush()

    load_seconds = 0.0
    if args.warmup:
        started = time.perf_counter()
        try:
            SERVICE.load()
        except BaseException as exc:  # noqa: BLE001 - startup failure
            traceback.print_exc(file=sys.stderr)
            print(f"ERROR={one_line(exc)}", flush=True)
            server.server_close()
            return 1
        load_seconds = time.perf_counter() - started

    print(f"READY={load_seconds:.3f}", flush=True)

    try:
        server.serve_forever(poll_interval=0.25)
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    sys.exit(main())

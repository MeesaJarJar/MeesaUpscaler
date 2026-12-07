# Kandinsky ImageSR 2.0 sidecar

A small local HTTP service around the MIT-licensed
[Kandinsky ImageSR 2.0](https://huggingface.co/kandinskylab/Kandinsky-ImageSR-2.0)
pipeline. FolderUpscaler spawns it as a child process and talks to it over
loopback; `kandinsky_image_sr/` is copied verbatim from the reference demo.

This is a GPU service. On the tested RTX 4070 (12 GB) the BF16 weights use
about 8 GB of VRAM, which leaves no free VRAM for the working set of a 4x
request, so the driver pages weights in and out of shared system memory. An
optional Q8_0 GGUF transformer (`--gguf`) cuts the weights to about 4.2 GB and
is roughly 3x faster on that card; see [GGUF variant](#gguf-variant-optional).

## Setup

```powershell
.\sidecar\bootstrap.ps1
```

Creates `%LOCALAPPDATA%\FolderUpscaler\kandinsky-venv` and downloads the pinned
model revision into `%LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr`.
It is idempotent; pass `-Force` to rebuild the environment. Python 3.10+ must be
on `PATH`.

Pass `-Gguf` to also download the optional Q8_0 GGUF transformer (about 4.2 GB)
into `%LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr-gguf` and install
the `gguf` package the loader needs. The default install stays BF16-only.

```powershell
.\sidecar\bootstrap.ps1 -Gguf
```

To reuse an existing Hugging Face cache instead of the bundle, omit `--model`
and point the cache root at it (the directory that contains `hub\`):

```powershell
$env:HF_HUB_CACHE = 'D:\somewhere\.hf-cache\hub'
```

## Run by hand

```powershell
& "$env:LOCALAPPDATA\FolderUpscaler\kandinsky-venv\Scripts\python.exe" `
    sidecar\server.py --port 7870 `
    --model "$env:LOCALAPPDATA\FolderUpscaler\models\kandinsky-imagesr"
```

Startup prints exactly two stdout lines, then logs to stderr:

```
PORT=7870
READY=14.812
```

`--port 0` picks an ephemeral port. Loading failures print `ERROR=<reason>` and
exit non-zero. Other options: `--host 127.0.0.1` (non-loopback needs
`--allow-remote`), `--device cuda`, `--dtype bfloat16|float16|float32`,
`--max-side 8192`, `--no-warmup` (load on the first request),
`--gguf <file.gguf>` (see below).

## GGUF variant (optional)

`--gguf` swaps only the transformer weights. Everything else (HTTP layer, alpha
handling, scaling, queueing) is unchanged, and the BF16 path is untouched when
the flag is absent.

```powershell
& "$env:LOCALAPPDATA\FolderUpscaler\kandinsky-venv\Scripts\python.exe" `
    sidecar\server.py --port 7870 `
    --model "$env:LOCALAPPDATA\FolderUpscaler\models\kandinsky-imagesr-gguf" `
    --gguf "$env:LOCALAPPDATA\FolderUpscaler\models\kandinsky-imagesr-gguf\Kandinsky-ImageSR-2.0-x1-Q8_0.gguf"
```

Expected bundle layout (the `kandinskylab/Kandinsky-ImageSR-2.0-GGUF` release):
the `.gguf` file next to a normal diffusers config bundle. Only the configs and
the VAE are used from the bundle; the transformer weights come from the GGUF.

```
kandinsky-imagesr-gguf/
  Kandinsky-ImageSR-2.0-x1-Q8_0.gguf   4047 MiB   Q8_0 transformer
  model_index.json
  transformer/config.json
  vae/config.json
  vae/diffusion_pytorch_model.safetensors   160 MiB
```

`--model` may also point at the regular BF16 bundle: the configs are identical.
When `--gguf` is given without `--model`, the sidecar first looks for a bundle
next to the `.gguf` file, then falls back to the pinned Hub snapshot.

The file is downloaded by `bootstrap.ps1 -Gguf` or by hand:

```python
from huggingface_hub import snapshot_download
snapshot_download(
    "kandinskylab/Kandinsky-ImageSR-2.0-GGUF",
    local_dir=r"C:\path\to\kandinsky-imagesr-gguf",
    allow_patterns=["model_index.json", "transformer/*.json", "vae/*", "*.gguf"],
)
```

`gguf` (the PyPI package) and diffusers' GGUF loading utilities are required;
`bootstrap.ps1 -Gguf` installs `gguf` into the venv.

Measured on the RTX 4070 (12 GB), one process per variant, same 44x106 sprite at
x4/creativity 4, warm:

| variant | weights | free VRAM after load | 4x request (4 runs) | mean |
| --- | --- | --- | --- | --- |
| BF16 | 7.7 GiB | 0-137 MiB (paging) | 7.4-12.0 s | 10.3 s |
| GGUF Q8_0 | 4.2 GiB | 6728 MiB | 3.47-3.82 s | 3.57 s |

Output is 45.6 dB PSNR against BF16 (mean absolute difference 0.73/255), i.e.
visually indistinguishable. GGUF loading always computes in bfloat16, so
`--dtype` is ignored (and warned about) when `--gguf` is set.

## API

### `GET /health`

```powershell
curl.exe http://127.0.0.1:7870/health
```

```json
{"status":"ready","model":"kandinskylab/Kandinsky-ImageSR-2.0","revision":"a4c0b6cdb9456c7dca23771303d5059d8b610807","device":"cuda","dtype":"bfloat16","torch":"2.11.0+cu128","cuda":"12.8","gpu":"NVIDIA GeForce RTX 4070","vramTotalMiB":12281,"scales":[1,2,4],"creativity":[0,1,2,3,4,5,6,7,8],"maxSide":8192,"busy":false,"variant":"bf16"}
```

`variant` is `bf16` or `gguf-q8`. In the GGUF case two extra fields are present:

```json
...,"variant":"gguf-q8","gguf":"Kandinsky-ImageSR-2.0-x1-Q8_0.gguf","ggufMiB":4046}
```

`busy` is true while an inference is in flight. Requests queue in arrival order;
only one pipeline call runs at a time.

### `POST /upscale?scale=4&creativity=4`

Body is raw PNG/JPEG/WebP/BMP/TIFF bytes. The response is a PNG that is exactly
`scale` times the processed input size.

```powershell
curl.exe -X POST --data-binary "@sprite.png" `
    "http://127.0.0.1:7870/upscale?scale=4&creativity=4" -o out.png
```

Scales: `1` enhances at native size, `2` and `4` are native model factors, and
`3` is produced by a 4x pass followed by a Lanczos downscale. Creativity is an
integer 0-8 (default 4). Images larger than `max-side / scale` on the longest
side are resized first, as in the demo.

Response headers: `X-Input-Width`, `X-Input-Height`, `X-Output-Width`,
`X-Output-Height`, `X-Elapsed-Ms`, `X-Scale`, `X-Creativity`.

Images with transparency are edge-filled before inference (nearest opaque
pixel), and the alpha channel is resized with Lanczos and reattached, so the
output stays RGBA without black fringes.

Status codes: `400` bad parameters or undecodable image, `413` over the pixel
cap (`maxSide` squared) or body limit, `422` fully transparent image, `500`
inference failure (`{"error":"..."}`).

### `POST /shutdown`

```powershell
curl.exe -X POST http://127.0.0.1:7870/shutdown
```

Returns `{"status":"stopping"}` and stops the server. `SIGINT`/`SIGTERM` do the
same.

## C# spawn contract

1. Start `python.exe server.py --port 0 --model <bundle>` with redirected stdout.
   When `FOLDERUPSCALER_KANDINSKY_GGUF` points at an existing `.gguf` file,
   append `--gguf <file>` as well; that is the only spawn difference.
2. Read stdout lines until `PORT=<n>` is seen, then until `READY=<seconds>`.
   Keep draining stderr into the log.
3. `POST /upscale?scale=4&creativity=4` with the raw image bytes; read the PNG
   and the `X-Output-*` headers.
4. On exit, `POST /shutdown` and wait briefly for the process to end.

`READY` is printed only after the model is loaded, so the first request does not
pay the load cost.

# NInfer Autorun

A Windows tray application that puts an automatic model-switching proxy in front of
[NInfer](https://github.com/ashalliants/ninfer-3090), so OpenAI-compatible clients can
keep talking to a single endpoint while the app loads whichever model each request asks for.

Instead of manually starting and stopping `ninfer-serve.exe` (and its `.bat` launchers)
every time you want a different model, clients point at the Autorun listen port
(`http://localhost:8081/v1` by default). When a request arrives naming a model that is
not currently loaded, Autorun drains in-flight requests, stops the current server,
launches the mapped runner `.bat` on a private internal port, waits for it to become
ready, and then streams the original request through unchanged.

With one listener in place, tools such as OpenCode, Kilo Code, Continue, Aider, or any
OpenAI-compatible client can switch between several locally-hosted, very large models
without you babysitting batch files.

---

## Table of contents

- [Features](#features)
- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [Configuration](#configuration)
- [Model table](#model-table)
- [Runner Studio](#runner-studio)
- [Model Converter](#model-converter)
- [Built-in presets](#built-in-presets)
- [HTTP API](#http-api)
- [Command-line flags](#command-line-flags)
- [Client setup](#client-setup)
- [Building from source](#building-from-source)
- [Project structure](#project-structure)
- [Troubleshooting](#troubleshooting)
- [Security notes](#security-notes)
- [Acknowledgements](#acknowledgements)

---

## Features

- **Transparent model switching.** Chat requests (`POST /v1/chat/completions`,
  `/v1/responses`, `/v1/completions`) are inspected for their `model` field. If that
  model is not already loaded, Autorun launches its runner automatically and holds the
  request until the model is ready, then forwards the request verbatim.
- **No interrupted generations.** Before killing a running server to load another
  model, Autorun waits for in-flight chat requests to finish (up to 120 seconds)
  instead of cutting a streaming response in half.
- **Switch cooldown.** A configurable minimum gap (default 60 s) between loads of
  *different* models prevents thrashing when a client bounces between models.
  Requests for the already-loaded model are never delayed.
- **Concurrent-request joining.** Simultaneous requests for the same not-yet-loaded
  model join one load instead of spawning duplicate server processes.
- **Honest health probing.** The proxy distinguishes *ok*, *loading*, *busy*, and
  *unreachable* (via `GET /v1/models` on the internal port) so a busy-but-correct
  server is never pointlessly restarted.
- **`GET /v1/models` catalog.** When nothing is loaded yet, the proxy returns your
  whole model table as the model list, so client-side model discovery/pickers work
  before the first request.
- **Runner Studio.** A visual editor that generates standardized runner `.bat` files
  in two modes — via NInfer's own `run.bat`, or by invoking `ninfer-serve.exe`
  directly — with a live preview, `.bat` re-import (embedded `NRDEF` definition),
  validation via `--print-settings`, optional add-to-model-table, and optional desktop
  shortcuts.
- **Built-in presets.** Six known-good runner configurations are generated on first
  run (see [presets](#built-in-presets)); you can also create your own.
- **NInfer auto-install.** On startup, if `ninfer-serve.exe` / `run.bat` are missing
  from the configured root, the latest Windows release is downloaded from GitHub and
  unpacked — your `models`, runners, and context-store folders are preserved.
- **Embedded NInfer dashboard.** The **NInfer Web** tab hosts a WebView2 browser
  pointed at the internal dashboard (`http://127.0.0.1:<internal>/dashboard`), with
  auto-reload when the loaded model changes, plus an "Open in browser" button.
- **System tray.** Closing the window hides to the tray (configurable). The tray menu
  offers *Open NInfer Web*, *Load model* (any enabled model), *Stop NInfer*,
  *Restart listener*, and *Exit*. Tray balloon notifications announce completed loads.
- **Start with Windows.** Optional logon autostart (hidden to tray) via a Task
  Scheduler task, with an `HKCU\...\Run` registry fallback if the task cannot be
  created.
- **Firewall helper.** One button requests an elevated Windows Firewall inbound rule
  for the listen port so other machines on your LAN can reach the proxy.
- **Safe stop script.** Generated runners ship with `stop-ninfer-on-port.ps1`, which
  stops only `ninfer-serve.exe` processes bound to the target port and refuses to
  kill unrelated processes holding that port.
- **Single instance.** Launching the app again while it is running in the tray exits
  immediately instead of starting a second listener.

## How it works

```
Client (OpenCode, curl, …)
   │  POST /v1/chat/completions   {"model": "qwen3.8-27b", …}
   ▼
┌──────────────────────────────┐      ┌───────────────────────────────┐
│ NInfer Autorun proxy         │      │ NInfer server (ninfer-serve)  │
│ listen :8081  (0.0.0.0/LAN)  │─────▶│ internal :8082 (127.0.0.1)    │
└──────────────────────────────┘      └───────────────────────────────┘
   ▲ reads "model", checks /v1/models on :8082
   │   • already serving that model → forward immediately
   │   • busy serving it            → forward (no restart)
   │   • loading it                 → wait for readiness, then forward
   │   • something else / nothing   → drain in-flight → apply cooldown →
   │                                   run mapped .bat with
   │                                   NINFER_HOST=127.0.0.1
   │                                   NINFER_PORT=<internal>
   │                                   poll /v1/models until ready → forward
```

Key behaviors:

1. **Routing table.** Each enabled row maps a *wire model id* (the exact `model`
   string clients send) to a runner `.bat`. Matching is case-insensitive.
2. **Probing.** Readiness is determined by `GET http://127.0.0.1:<internal>/v1/models`.
   A `503` body mentioning `model_loading`, a timeout while the server is busy, and a
   clean model id are treated as distinct states.
3. **Draining.** The proxy counts in-flight chat requests it is forwarding. A model
   switch first waits for that count to reach zero (up to 120 s) so a live generation
   is not severed.
4. **Cooldown.** After waiting out any in-flight requests, if a different model was
   loaded within the cooldown window (and the load was not manual), the switch waits
   out the remainder instead of failing the request.
5. **Launching.** The runner is spawned via `cmd.exe /c` with inherited `NINFER_*`
   variables stripped, then `NINFER_PORT` / `NINFER_STOP_PORT` set to the internal
   port and `NINFER_HOST=127.0.0.1`. Stdout/stderr are mirrored to the app log and to
   `<save-runners-folder>\..\autorun\runner-<model>.log`. Stdin is closed immediately
   so a runner stuck on `pause` after a failure exits instead of hanging. If the
   runner process exits before the model becomes ready, the load fails fast with a
   pointer to that log; otherwise the load timeout (default 180 s) applies.
6. **Forwarding.** Requests are relayed over raw TCP to `127.0.0.1:<internal>` with
   bodies, headers (minus hop-by-hop ones), chunked encoding, and streaming responses
   preserved. Non-chat paths (e.g. embeddings or other NInfer endpoints) are forwarded
   as-is without triggering a model switch.

## Requirements

| Requirement | Notes |
| --- | --- |
| Windows 10/11 (x64) | The app, batch runners, and `stop-ninfer-on-port.ps1` are Windows-only. |
| .NET 8 runtime (or SDK to build) | `Microsoft.NETCore.App` 8.0 and `Microsoft.WindowsDesktop.App` 8.0. A self-contained publish avoids this (see [Building](#building-from-source)). |
| Microsoft Edge WebView2 Runtime | Used by the embedded **NInfer Web** tab; normally already present on Windows 10/11. If missing, that tab degrades gracefully and suggests the external browser. |
| NInfer | Auto-downloaded on first run from [`ashalliants/ninfer-3090`](https://github.com/ashalliants/ninfer-3090) releases (Windows x64 zip) into the configured root — or install it yourself and point the app at it. Requires a suitable NVIDIA GPU/vRAM setup for the models you load. |
| Models | `.ninfer` artifacts under `<ninfer-root>\models`. None are bundled. |

No internet access is needed after the one-time NInfer download (unless you use
**Download NInfer** to update).

## Quick start

1. **Clone and build** (or use a published build):

   ```powershell
   git clone https://github.com/JayDescalsota/ninfer_autloader.git
   cd ninfer_autloader
   dotnet publish src\NInferAutorun\NInferAutorun.csproj -c Release -r win-x64 --self-contained false -o publish
   ```

2. **Run** `publish\NInferAutorun.exe`.

   - On first launch, six standard preset runners are generated into the save-runners
     folder (default `<app folder>\ninfer\autorun-runners`) and added to the model table
     if their model ids are not already present.
   - If NInfer is not found at the configured root (default `<app folder>\ninfer`),
     the latest release is downloaded automatically. Watch the **Control** tab log.
   - The listener starts automatically once the install check finishes.

3. **Point a client at the proxy:**

   ```
   Base URL:  http://localhost:8081/v1
   API key:   ninfer-autorun        (any value — the proxy does not authenticate)
   Model:     one of your wire model ids, e.g. qwen3.8-27b
   ```

4. **Send a test request:**

   ```powershell
   curl http://localhost:8081/v1/chat/completions `
     -H "Content-Type: application/json" `
     -d '{"model":"qwen3.8-27b","messages":[{"role":"user","content":"Hello"}]}'
   ```

   The first request for a model triggers a load (watch the log for
   `Loading '…'` → `Loaded '…'`) and may take as long as the load timeout; subsequent
   requests for the same model are forwarded immediately.

5. **Use the UI:**

   - **Control** — listener start/stop/restart, manual model load, live status, the
     model routing table, and the log.
   - **Runner Studio** — create/edit standardized runner `.bat` files.
   - **NInfer Web** — embedded NInfer dashboard for the currently loaded model.
   - **Settings** — installation folders, proxy ports/behavior, app behavior.

   Closing the window hides the app to the tray; use the tray icon's **Exit** to quit.

## Configuration

Settings persist as JSON at:

```
%LOCALAPPDATA%\NInferAutorun\settings.json
```

(WebView2 profile data lives alongside it under `...\NInferAutorun\WebView2\`.)

| Setting | Default | Meaning |
| --- | --- | --- |
| `NinferRoot` | `<app folder>\ninfer` | Where NInfer lives: `ninfer-serve.exe`, `run.bat`, `models\`, profiles. Relative to the folder containing the exe by default. |
| `SaveRunnersFolder` | `<app folder>\ninfer\autorun-runners` | Where generated `.bat` runners (and their shortcuts) are saved. Runner logs go to `<this folder>\..\autorun\`. |
| `ListenPort` | `8081` | Port clients connect to. Restart the listener after changing. |
| `InternalPort` | `8082` | Port NInfer itself runs on (loopback only, reached via the proxy). Restart the listener after changing. |
| `BindAllInterfaces` | `true` | Bind `0.0.0.0` (LAN-reachable) vs `127.0.0.1` (this PC only). |
| `LoadTimeoutSeconds` | `180` | Seconds to wait for a model to finish loading before reporting failure. |
| `ModelSwitchCooldownSeconds` | `60` | Minimum seconds between loading *different* models (`0` = off). Manual loads bypass it. |
| `NotifyOnLoad` | `true` | Tray balloon notification when a model finishes loading. |
| `CloseHidesToTray` | `true` | Closing the window hides to tray instead of quitting. |
| `PreloadWireId` | `""` (none) | Model id loaded automatically at startup; empty = lazy (load on first request). |

Notes:

- Changing folders/ports in **Settings** requires **Save settings**; port changes
  additionally require restarting the listener (**Control → Restart listener**).
- The `NInfer root` and `Save runners folder` defaults are relative to the app folder
  (the folder containing `NInferAutorun.exe`): `<app folder>\ninfer` and
  `<app folder>\ninfer\autorun-runners`, so a fresh install is portable. Point them
  elsewhere in Settings if your NInfer install/models live on another drive — note the
  two are independent settings, so update both if you move the root. Existing
  `settings.json` files are left untouched; delete the file (or edit the paths) to
  pick up the new defaults.
- **Download NInfer (latest release)** re-downloads and overwrites binaries/scripts
  but preserves `models\`, `autorun\`, `autorun-runners\`, and `ctx-store*` folders.
  A missing `stop-ninfer-on-port.ps1` is restored from the app's embedded copy.

## Model table

The **Control** tab grid is the routing table: *wire model-id → runner `.bat`*.

- **Name** — friendly label shown in dropdowns/tray.
- **Model id (as sent by clients)** — the exact `model` string clients must send.
  This is the runner preset's **alias**, unique per runner: several runners of
  the same artifact (e.g. Glimmer at 52K and at 65K) each get their own alias,
  even though they share one artifact and one server/`run.bat` id. The proxy
  routes on the alias, then rewrites the request to the id the server reports.
- **Runner .bat** — any batch file that starts NInfer with the desired model/options.
  Standard generated runners live in the save-runners folder and are named in the
  **Enabled** column's table (`StandardGenerated`).
- **Enabled** — disabled rows are ignored by the proxy, combos, and tray menu.

Use **Add row** / **Remove row** / **Browse runner…**, then **Save model table**.
Rows with neither a model id nor a runner path are dropped on save.
The toolbar above the grid filters rows by name, model id, or runner path
(filtering only hides rows — hidden rows and unsaved edits survive a save),
and sorts the table by name, model id, runner file, or Enabled (or click a
column header to sort natively). The Connectors tab has the same idea for
its model list, plus a source filter (built-in presets / custom runners /
local) and a context-size sort; checkmarks survive filtering, sorting, and
re-discovery. The divider between the model list and the code preview is
draggable (a `SplitContainer`), starting at 40/60.

## Runner Studio

Generates `.bat` files from a `RunnerDefinition`. Every form edit updates a live
preview of the exact file that will be written.

### Two launch modes

| Mode | How it launches | Use when |
| --- | --- | --- |
| `runbat` | Sets `NINFER_*` environment variables (explicitly clearing unset ones so stray variables cannot leak in), then calls `<ninfer-root>\run.bat <modelKey> [profile]`. | You want NInfer's own `run.bat` mapping (its tuned profiles, VRAM headroom logic, etc.). |
| `direct` | Invokes `<ninfer-root>\ninfer-serve.exe "<artifact>"` with explicit flags built from the form. | You need full control, or `run.bat` injects flags your server build rejects. |

Both modes:

- Honor `NINFER_HOST` / `NINFER_PORT` from the environment (the proxy sets them to
  `127.0.0.1` / the internal port), falling back to the definition's standalone
  host/port when run by hand.
- Stop any existing NInfer on the target port first via `stop-ninfer-on-port.ps1`
  (skipped when `NINFER_PRINT_SETTINGS=on`, used for validation).
- Embed a machine-readable `rem NRDEF: …` JSON line so a generated `.bat` can be
  **re-imported** into Runner Studio later (**Import .bat…**). Batch files without an
  `NRDEF` block can still be used directly as model-table runners — they just cannot
  be edited in the Studio.

### Form fields

Preset, runner name, model artifact (`.ninfer` under `<root>\models`, auto-applies a
matching preset), artifact path, launch mode, profile (`tuned`/`int8`/`c8`/`none` —

The artifact dropdown is grouped into **Defaults** and **Custom**. Defaults are the
built-in preset models (the repo defaults, with preset settings) — always listed,
even if their `.ninfer` files have not been downloaded yet. Custom is any other
`.ninfer` file in `<root>\models` (converted models, user-dropped files).
Selecting a preset whose artifact is missing prompts to download it via the NInfer
install's `download-model.bat <name>` (large: roughly 18-30 GB); progress and output
appear in the Studio's Validation/output pane and the app log. If
`download-model.bat` is missing, update NInfer from Settings to restore it.
In direct mode this becomes `--profile`), `run.bat` model key, server model-id
(`--model-id` / `NINFER_MODEL_ID`), host, standalone port, context tokens, fit
floor (`0` = off), direct-mode KV capacity (`0` = same as context), KV dtype
(blank = auto; e.g. `rk4v4`, `k8i4`, `int8`, `bf16`), speculation (blank = auto;
`mtp`, `dflash2`, …), draft tokens, prefill chunk, concurrency, host-context MiB,
VRAM headroom (`-1` = unset), vision (`auto`/`on`/`off`), vision residency
(`overlay`/`resident`), draft-model folder, extra serve flags (direct mode, appended
verbatim), and extra `KEY=VALUE` env lines (runbat mode).

The Studio is a guided 3-step flow: **1)** pick a model artifact (Defaults group first,
with on-demand download), **2)** start from a preset (auto-applied for a preset artifact,
or chosen from the preset list), **3)** tweak the settings, then Test/Validate/Save.

**Test (bench)** runs the NInfer install's `ninfer_bench.exe` against the current
artifact/settings — pp512 + tg128, one repetition — mapping context, prefill chunk, KV
dtype, spec/draft tokens (mtp/dflash/dflash2) and concurrency onto bench flags, and shows
the full table output plus elapsed time in the Test/validation/output pane. It requires
`ninfer_bench.exe` in the NInfer root and the artifact to be downloaded first.
**Validate (--print-settings)** writes a temporary copy, runs it with
`NINFER_PRINT_SETTINGS=on` (no server start, no port stopping), and shows the
resolved settings output — handy for catching flag errors before saving.
**Save runner** writes the `.bat`, optionally creates a desktop shortcut (same icon
as the app), and optionally adds/updates the model-table row. Saving never
overwrites an existing file, and a default preset's file/row is never replaced:
to customize a default, give the runner a new name first. The new runner gets
its own **alias** — the built-in presets keep their canonical ids (`glimmer15`,
`qwen3.8-27b`, …), while a user preset aliases from its runner name
(`Muse Glimmer 1.5 30B 65K` → `muse-glimmer-1-5-30b-65k`), made unique with
a `-2` suffix if needed. The alias is shown read-only next to the file name
and stored in the `.bat`'s `NRDEF` block, so the preset reappears in the
preset list for its artifact and Connectors list it (with its own context
limit) alongside the default. The shared server/`run.bat` id is still set via
the *Server model-id* field / `run.bat` model key.

**Updating / deleting a custom preset.** Saved custom presets appear in the
*2. Start from preset* list for their artifact (built-ins and user presets
alike). Pick one to load it unlocked, tweak the settings, and **Save runner**
again — it overwrites its own file in place, keeping its alias and model-table
row (renaming it removes the old file/row). **Delete preset** deletes the
selected saved preset's `.bat`, its model-table row(s), and its desktop
shortcut; built-in defaults cannot be deleted.

## Model Converter

The **Model Converter** tab downloads a model from Hugging Face and converts it to a
`.ninfer` artifact with NInfer's Python converter (`python -m tools.convert`), writing
it to `<root>\models\<name>.ninfer`. Converted models appear immediately in Runner
Studio's **Custom** artifact group (selecting one just sets the artifact path — no
preset is auto-applied).

1. **Source** — paste a Hugging Face repo id (e.g. `Qwen/Qwen3.6-27B`) and click
   **Download from Hugging Face** (downloads into `<root>\converted\<slug>` via
   `huggingface_hub`), or browse to a local checkpoint folder
   (`config.json` + `*.safetensors`) / `.gguf` file. Suggested repos are shown per
   recipe.
2. **Conversion** — pick one of the official recipes (`qwen3_6_27b`, `qwen3_8_27b`,
   `qwen3_6_35b_a3b`, the NVFP4 variants, `qwen4_exp_gguf`, `dsv4_gguf`,
   `inkling2_gguf`, `glimmer_1_5_int4`, `nemochonk`, `nanbeige`, `minicpm5_15b_a2_5b`,
   …) or a custom recipe `.py[:function]`, choose components (`vision`, `mtp`,
   `dflash`, `dflash2`, proposal head — safetensors recipes only), device
   (`cuda`/`cpu`) and the output name, then **Convert to .ninfer**.
3. **Setup** — the Windows release ships only the executables, so the first run needs
   **Setup converter**, which fetches the converter `tools/` from GitHub into
   `<root>\ninfer-tools`, creates a virtual environment at
   `<root>\ninfer-tools\venv`, and pip-installs the Python packages (`torch`,
   `numpy`, `huggingface_hub`, `safetensors`) into that venv — the system Python
   is never touched. Python 3.11+ must be on `PATH` (`python` or the `py`
   launcher). **Check prerequisites** reports the state.

## Built-in presets

Generated on first run into the save-runners folder (missing files only) and added to
the model table when their wire id is not already present. Paths assume the default
NInfer root; they are built from your configured root.

| Runner file | Name | Mode | Wire model id | Highlights |
| --- | --- | --- | --- | --- |
| `run-qwen38-262k.bat` | Qwen 3.8 27B 262K | direct | `qwen3.8-27b` | `--profile tuned --prefer spec=mtp`, 262144 ctx, 2048 prefill chunk (MTP tuned values; `run.bat` tuned would pick DFlash2/188,416 on Windows). |
| `run-qwen36-35b-a3b.bat` | Qwen 3.6 35B-A3B (tuned) | runbat (`qwen36-35b-a3b`) | `qwen3.6-35b-a3b` | Pure tuned (`mtp` only): ×3/262,144 on Linux, ×2/212,992 on Windows, fit floor 32,768. Pinning a context would disable the fit. |
| `run-inkling2-mini.bat` | Inkling 2 Mini (direct) | direct | `Inkling-2-Mini` | 110592 ctx, `dflash2` with draft-model folder, vision on (overlay). No tuned entry upstream, so flags are explicit (card's V100/3090 serve set). |

The rest of the upstream `download-model` menu is preset too, with the server's
`--profile tuned` defaults for `run.bat` keys (the server picks lanes, context, KV and
speculation per model/card) and model-card flags for direct-only models. Checked against
`ashalliants/ninfer-3090` @ `master` (`src/serve/serving_profile.cpp` +
`tests/test_serving_profile.cpp`): runbat presets pin nothing that would shadow tuned,
since `NINFER_CONTEXT` disables its fit and neither launcher reads `NINFER_FIT_CONTEXT`.

| Runner file | Name | Mode | Highlights |
| --- | --- | --- | --- |
| `run-qwen36-27b.bat` | Qwen3.6-27B (direct) | direct | `--profile tuned` (Qwen27B path covers it). |
| `run-qwen38-flash-next.bat` | Qwen3.8-Flash-Next IQ2_XS | runbat (`qwen38-flash-next`) | Pure tuned; pins ~33 GiB of host RAM for experts. |
| `run-qwen38-flash-next-iq3.bat` | Qwen3.8-Flash-Next UD-IQ3_XXS | runbat (`qwen38-flash-next-iq3`) | Pure tuned; better text, about half the speed, no images. |
| `run-qwen38-27b-qad.bat` | Qwen3.8-27B NVFP4 QAD | runbat (`qwen38-27b-qad`) | Pure tuned: NVIDIA QAD weights, more accurate, slower. |
| `run-qwen4-35b-a3b-v100.bat` | Qwen4-35B-A3B Q8_0 (V100) | direct | `--profile tuned` + 1,048,576 ctx, vision, n-gram volume. Tesla V100 / Linux only. |
| `run-qwen4-35b-a3b-q4-k-xl.bat` | Qwen4-35B-A3B UD-Q4_K_XL | direct | Card command verbatim: 32768 ctx, `int8` KV, `mtp` ×2, partial-RAM residency, n-gram volume. |
| `run-qwen4-35b-a3b-iq4-xs.bat` | Qwen4-35B-A3B UD-IQ4_XS | direct | Same as Q4_K_XL, except no `--moe-precast-input` (tuned skips it for IQ4 builds). |
| `run-bonsai2-27b.bat` | Ternary Bonsai 2.5 27B (direct) | direct | `--profile tuned` (Qwen27B path: dflash2 ×7, rk4v4, vision overlay). |
| `run-glimmer15.bat` | Muse Glimmer 1.5 30B | runbat (`glimmer15`) | Pure tuned: up to 1,048,576, fit floor 32,768, k8i4 KV. |
| `run-glimmer15-uncensored.bat` | Muse Glimmer 1.5 30B (uncensored) | runbat (`glimmer15-uncensored`) | Pure tuned; `run.bat` adds the uncensored LoRA adapter. |
| `run-nemochonk.bat` | NemoChonk-Nano-95B-A7B | runbat (`nemochonk`) | Pure tuned: ×4, 32,768 ctx, text only, keep on NVMe. |

Selecting a default (preset artifact or preset) **locks** the setting fields — runner
name, launch mode, context, KV, speculation, vision, extra flags, and file name all
come from the preset and cannot be edited; only the artifact/preset selectors, the
save folder, and Test/Validate/Save stay active. **Custom** means a separate
artifact not in the Defaults group (a converted/local `.ninfer`): every field is
editable.

Regenerate them headlessly at any time with `--generate-runners` (see below); existing
files are never overwritten, so edit the generated `.bat`s freely or delete them to
have the Studio defaults recreated.

## HTTP API

All traffic goes to the listen port. Everything not listed here is forwarded unchanged
to the internal NInfer port.

| Endpoint | Description |
| --- | --- |
| `POST /v1/chat/completions`, `POST /v1/responses`, `POST /v1/completions` | Reads the JSON `model` field, ensures that model is loaded (switching if needed), then forwards. Missing/unknown model → `400`/`503` with an `autorun:` error message. |
| `GET /v1/models` | If a model is loaded, forwarded to NInfer. Otherwise returns your enabled model table as an OpenAI-style list (`owned_by: ninfer-autorun`) so picker/discovery flows work. |
| `GET /autorun/status` | JSON: `{ listening, listenPort, internalPort, loaded, loading }`. |
| `POST /autorun/load` | Body `{"model": "<wire-id>"}`. Ensures that model is loaded; `200 {"loaded": …}` on success, `503` with an `autorun:` error otherwise. |

The proxy does not authenticate requests, honours `100-continue`, `Content-Length`
and chunked request bodies, and streams responses through as they arrive.

## Command-line flags

| Flag | Behavior |
| --- | --- |
| `--tray` / `--hidden` | Start hidden in the system tray (used by the autostart entry). |
| `--generate-runners` | Headless: generate any missing standard preset runners, save settings, print what was made, and exit. |
| `--check-ninfer` | Headless: ensure NInfer is installed in the configured root (downloads the latest release if missing). Prints `NInfer OK.` / `NInfer NOT installed.` and exits `0`/`1`. |

Example (useful after editing `settings.json` by hand):

```powershell
.\NInferAutorun.exe --generate-runners
.\NInferAutorun.exe --check-ninfer; echo "exit code: $LASTEXITCODE"
```

## Client setup

Point any OpenAI-compatible client at `http://<host>:8081/v1` with **any** API key
(e.g. `ninfer-autorun`) and use a wire model id from your model table as the model
name. For LAN clients use the PC's LAN IP instead of `localhost`, keep
**Listen on all interfaces** enabled, and allow the firewall rule (next section).

Example — OpenCode (`~/.config/opencode/opencode.json`, merged into your existing
config; preserving your other settings):

```jsonc
{
  "$schema": "https://opencode.ai/config.json",
  "model": "ninfer/qwen3.8-27b",
  "provider": {
    "ninfer": {
      "npm": "@ai-sdk/openai-compatible",
      "name": "NInfer Autorun",
      "options": {
        "baseURL": "http://localhost:8081/v1",
        "apiKey": "ninfer-autorun"
      },
      "models": {
        "qwen3.8-27b": {
          "name": "Qwen 3.8 27B 262K",
          "limit": { "context": 262144, "output": 32768 }
        }
      }
    }
  }
}
```

Equivalent manual configuration works for other file-based tools (Kilo Code, Continue,
Aider, Zed, Codex CLI, Tabby, Claude Code via its Anthropic-compatible endpoint —
note Claude Code expects the server *root* URL, since it appends `/v1/messages`
itself): set the OpenAI-compatible base URL to `http://<host>:8081/v1`, the key to
any value, and register each wire model id exactly as it appears in your model table.
GUI-only tools (Cursor, Cline, Roo Code, Windsurf/Devin) accept the same values in
their provider settings.

> Tip: model keys in a client must match the proxy's wire ids exactly (matching is
> case-insensitive on the proxy side, but pickers usually treat them case-sensitively).

## Building from source

Requires the .NET 8 SDK on Windows.

```powershell
# Build
dotnet build src\NInferAutorun\NInferAutorun.csproj -c Release

# Publish a framework-dependent build (needs Microsoft.NETCore.App 8.0 +
# Microsoft.WindowsDesktop.App 8.0 and the WebView2 runtime at run time)
dotnet publish src\NInferAutorun\NInferAutorun.csproj -c Release -r win-x64 --self-contained false -o publish

# Or publish self-contained (no .NET runtime prerequisite)
dotnet publish src\NInferAutorun\NInferAutorun.csproj -c Release -r win-x64 --self-contained true -o publish-selfcontained
```

Dependencies (see `NInferAutorun.csproj`): `Microsoft.Web.WebView2` 1.0.2792.45.
Target framework: `net8.0-windows`, WinForms (`WinExe`), nullable enabled, app icon
`app.ico` embedded. `stop-ninfer-on-port.ps1` is embedded as a resource and dropped
into the NInfer root when missing.

Optional: rebuild the app icon with `tools\make-ico.ps1` (edit the hard-coded
destination path if your clone lives elsewhere) or `tools\make-icon.ps1`, using
`assets\icon-reload.png` as the source image.

## Project structure

```
ninfer_autloader/
├── README.md
├── assets/
│   └── icon-reload.png            # source artwork for the app icon
├── publish/                       # `dotnet publish` output (git-ignored)
├── src/
│   └── NInferAutorun/
│       ├── NInferAutorun.csproj   # net8.0-windows WinForms project
│       ├── Program.cs             # entry point, single-instance, headless flags
│       ├── Form1.cs               # WinForms UI: Control / Runner Studio /
│       │                          #   NInfer Web / Settings tabs, tray, autostart
│       ├── ProxyEngine.cs         # TCP HTTP proxy, model switching, runners
│       ├── Models.cs              # settings/store, RunnerDefinition + template,
│       │                          #   built-in presets
│       ├── NinferSetup.cs         # first-run/update download of NInfer releases
│       ├── Connectors.cs          # IDE/app connector definitions & config merges
│       ├── stop-ninfer-on-port.ps1# embedded helper shipped into the NInfer root
│       └── app.ico
└── tools/
    ├── make-ico.ps1               # build multi-size app.ico from a PNG
    └── make-icon.ps1              # icon generation helper
```

## Troubleshooting

- **`unknown model '<id>'`** — the requested id matches no enabled model-table row.
  Check the id spelling and that the row is enabled and saved.
- **Load times out** — increase **Load timeout** in Settings; check
  `<save-runners-folder>\..\autorun\runner-<model>.log` and the Control-tab log for
  the runner's own errors (missing artifact, bad flags, port conflicts).
- **`runner … exited before becoming ready`** — the `.bat` finished without the
  server coming up (usually a bad flag or missing model file). The log path in the
  error is authoritative. Reproduce manually by running the `.bat` in a terminal.
- **Validate first** — in Runner Studio, **Validate (--print-settings)** resolves the
  exact command line without starting a server; most flag mistakes show up there.
- **Port held by another process** — generated runners refuse to kill non-NInfer
  processes and exit with a clear message. Free the port or change
  `NINFER_PORT` / the internal port in Settings. Use **Control → Stop NInfer** to
  stop whatever NInfer currently owns the internal (or listen) port.
- **Requests seem delayed on a switch** — this is the switch cooldown and/or the
  in-flight drain working as designed; they are visible in the log. Manual loads
  (dashboard dropdown, tray) bypass the cooldown.
- **Dashboard blank / "not reachable yet"** — normal until a model is loaded; the
  view appears automatically. If it stays blank, use **Open in browser**, and check
  that the WebView2 runtime is installed.
- **LAN clients cannot connect** — enable **Listen on all interfaces**, restart the
  listener, and click **Allow firewall** (approve the UAC prompt) on the Control tab.
- **Wrong model loads** — confirm the wire id the client sends (`model` field) matches
  a row exactly; remember the server-reported id (`/v1/models` on the internal port)
  is what the proxy waits for, so a runner whose `--model-id` differs from the table
  row will never report ready.
- **Settings appear ignored** — port/folder edits need **Save settings** and (for
  ports) a listener restart. `settings.json` can also be edited by hand while the app
  is closed; the app falls back to defaults if the file is corrupt.
- **App "does nothing" on launch** — another instance is already running (likely in
  the tray). Double-click the tray icon, or check with `--check-ninfer` headlessly.

## Security notes

- **No authentication.** The proxy accepts any API key and forwards matching requests.
  With the default **Listen on all interfaces** enabled, *anyone on your LAN* can use
  your GPU and load your models. Bind to loopback (`127.0.0.1`) unless you actually
  serve other machines, and keep the listener off untrusted networks.
- **Runners are code.** Model-table entries point at `.bat` files that execute with
  your privileges; only map runners you trust. The proxy strips inherited `NINFER_*`
  variables before spawning runners so launch-environment state cannot silently alter
  a run.
- **Auto-download.** First-run setup (and **Download NInfer**) fetches the latest
  release zip from the fixed GitHub repo over HTTPS and executes its binaries
  thereafter. The download source is fixed in code
  (`ashalliants/ninfer-3090`) and is not user-configurable.
- **Firewall/UAC.** **Allow firewall** and the autostart task creation involve
  elevated prompts/scheduled tasks; both are explicit user actions.
- `stop-ninfer-on-port.ps1` only terminates processes named `ninfer-serve.exe` whose
  command line matches the target port, and refuses to touch other port holders.

## Acknowledgements

- [NInfer](https://github.com/ashalliants/ninfer-3090) (`ashalliants/ninfer-3090`) —
  the inference server this app fronts, and the source of the auto-installed releases.
- Microsoft WebView2 (`Microsoft.Web.WebView2`) — embedded dashboard browser.
- Built with .NET 8 / Windows Forms.

No license file is currently included in this repository; all rights are reserved by
the repository owner unless stated otherwise.

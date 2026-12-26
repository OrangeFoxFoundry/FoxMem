---
name: check-model-load
description: Measure how a chat GGUF loads in llama-server on Windows, outside FoxMem. Use when a model is slow to load, times out or fails on the Models page, or when changing llama-server startup arguments.
---

# Check a model load

Runs `llama-server` on a spare port with FoxMem's usual arguments, samples disk speed and free RAM until the model is ready, then stops it. This shows whether a problem comes from FoxMem or from the model, build or hardware.

## Before running

- The script stops if a chat server is already using port 8080, because two models may not fit in memory. Ask the user to select **Unload** on the Models page. Do not stop the process yourself.
- Loading uses several gigabytes of RAM or GPU memory for up to three minutes. Tell the user first.

## Run

From the repository root in Windows PowerShell:

```powershell
.\.claude\skills\check-model-load\scripts\Test-ModelLoad.ps1
```

It reads `FOXMEM_LLAMA_SERVER` and `FOXMEM_CHAT_MODEL`. Override them with `-LlamaServer` and `-Model`. Match the context size and GPU layers shown on the Settings page with `-ContextSize` and `-GpuLayers`. Leave out `-GpuLayers` when the setting is blank. FoxMem passes 99 for builds that do not list `--fit` in `llama-server --help`, so do the same.

To compare loading modes, change only `-LoadMode`. FoxMem uses `none` unless `LLAMA_ARG_LOAD_MODE` is set. Older builds of `llama-server` ignore this setting, so check `llama-server --help` lists `--load-mode`. Windows caches files, so a second run can look faster than the first.

## Read the result

| Pattern | Likely cause |
| --- | --- |
| Ready here, fails in FoxMem | FoxMem's settings, startup checks or port 8080 |
| Read speed falls sharply as free RAM runs out | Memory-mapped loading. Compare `-LoadMode none` |
| Steady read speed, but not ready in time | Large file on a slow disk |
| Exits early | Unsupported argument or model, or too little memory. Read the log |

FoxMem stops a load after three minutes. Report the time, the lowest free RAM and the read speeds, and say which modes you ran. The log contains local paths, so quote only the lines that matter.

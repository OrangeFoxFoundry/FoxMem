# Working on FoxMem

Guidance for coding agents. Read [CONTRIBUTING.md](CONTRIBUTING.md) first for C# conventions, British English and commit style. This file covers what is easy to miss.

## Build and test

Run from the repository root. These match CI.

```sh
dotnet build FoxMem.slnx --configuration Release -p:EnableSourceLink=false
dotnet test FoxMem.slnx --configuration Release --no-build
dotnet format whitespace --folder . --verify-no-changes
```

- Keep `-p:EnableSourceLink=false`. The repository uses SHA-256 commit IDs, which Source Link rejects.
- The Windows desktop launcher is not in `FoxMem.slnx`. After changing it or `FoxMem.Launcher`, also run `dotnet build src/FoxMem.Desktop/FoxMem.Desktop.csproj --configuration Release -p:EnableSourceLink=false`.
- `Start-FoxMem.ps1` builds and runs Debug. Use Release for checks so a running copy does not lock the output.
- Tests must not need a model, a GPU or the network. Remove the real `IOnlineChatProvider` before a test turns an online provider on.
- After changing `packaging/windows`, also run `python -m unittest discover packaging/windows`.

## Layout

| Project | Responsibility |
| --- | --- |
| `FoxMem.Core` | Models and interfaces. References no other project |
| `FoxMem.Application` | Memory extraction, retrieval, reranking and resolution |
| `FoxMem.Providers` | OpenAI-compatible chat and embedding clients, and the keys and switches for online models |
| `FoxMem.Storage.Sqlite` | Memories, chat sessions, full-text search, vectors and backups |
| `FoxMem.ModelManagement` | Model library, downloads and the managed chat `llama-server` |
| `FoxMem.Api` | HTTP API, background workers, dependency injection and the Claude and OpenAI chat clients |
| `FoxMem.Web` | Blazor interface. Reaches data through the API |
| `FoxMem.Launcher` | Starts and stops the local services, with their logs and launcher settings. Not tied to Windows |
| `FoxMem.Desktop` | Windows launcher window, updates and key storage. Downloads the embedding model during setup |
| `benchmarks/FoxMem.Benchmark` | Measures memory quality with real models. See [the guide](docs/Benchmark.md) |

The API and the web interface run as separate processes. A change to an API response usually needs a matching change in `FoxMem.Web`.

## Running locally

`.\Start-FoxMem.ps1 -SkipModels` starts the API and web interface without models. It uses the real local database, so do not create, approve or delete memories as a test without asking.

| Port on 127.0.0.1 | Service |
| --- | --- |
| 5000 | API. `/health` needs no key |
| 5001 | Web interface. Use `127.0.0.1`, as `localhost` is rejected. Everything except `/health` needs a [browser sign-in](docs/Windows.md#browser-sign-in). Start with `-NoBrowser` to print a link |
| 8080 | Chat `llama-server`. The API starts it on demand, so nothing listens until a model loads |
| 8081 | Embedding `llama-server` |

`Start-FoxMem.ps1` writes each run's logs to a new folder in `%LOCALAPPDATA%\FoxMem\Launcher\logs`. The desktop launcher does the same in folders that start with `desktop-` and keeps the last ten. Treat them as private. The API saves the chat server's output to `chat-server.log` in `%LOCALAPPDATA%\FoxMem\Models`, only until the model is ready, so prompts and replies are never written. Keep it that way.

## Diagnosing model problems

- A `503` from `/health` on 8080 means the model is still loading.
- Check free RAM, disk read speed and free GPU memory before changing context size or GPU layers. A slow load is not always a GPU problem.
- To separate a FoxMem fault from a `llama-server` fault, use the `check-model-load` skill in `.claude/skills`. It runs the same load on a spare port and records disk speed and free RAM.
- FoxMem stops a load after three minutes. It turns off memory mapping unless `LLAMA_ARG_LOAD_MODE` is set, because mapping a large model from a hard disk can stall once free RAM runs out.
- Check `llama-server --help` before adding an argument. Names change between builds and unknown arguments stop it starting. Add new ones to `OPTIONS` in `packaging/windows/engine.py`, which checks the build that the installer includes.

## Boundaries

- Do not commit, push, merge or release unless asked.
- Do not add AI co-author lines or generated-by credits to commits or pull requests.
- Do not stop processes you did not start.
- Do not print or commit API keys, personal paths, conversations or memories. Personal notes for Claude Code belong in `CLAUDE.local.md`, which Git ignores.
- Say what you tested and what you did not. Passing tests do not show that a real model loads.

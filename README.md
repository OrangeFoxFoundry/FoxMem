# FoxMem

FoxMem gives a chat model memory across conversations. You choose which facts to keep and can see what the model has been told about you.

For example, tell FoxMem that you prefer metric measurements. With learning enabled, FoxMem can suggest saving that preference. Approve it, start a new chat and ask for a recipe. FoxMem can include the preference when it sends the new question to the model.

FoxMem stores memories in SQLite. It retrieves relevant ones using text search and, when enabled, embeddings and reranking. The model's weights stay the same.

## Windows installer preview

The [Windows installer guide](docs/Windows.md) covers the self-contained x64 installer, model setup and updates from GitHub Releases. The preview includes the .NET runtime, API and web interface. Chat still needs local model files and llama.cpp.

## Run from source on Windows

This is a development build. You'll need the .NET 10 SDK and Windows PowerShell 5.1. The launcher uses Windows features to manage processes and protect the local API key.

From the repository root, run the launcher without loading any models.

```powershell
.\Start-FoxMem.ps1 -SkipModels
```

Open [FoxMem](http://127.0.0.1:5001/) to browse stored memories and review candidates. A new database starts empty. Chat needs a running model. Press Ctrl+C in the launcher window to stop the services it started.

## Start a chat with memory

The Windows launcher can start two local llama.cpp servers. Supply your own `llama-server.exe`, a Qwen3 chat model in GGUF format and a Nomic Embed Text v1.5 GGUF model with 768 dimensions. Check each model's licence before use.

Stop the previous launcher first. Run these commands and paste each full file path without surrounding quotes.

```powershell
$models = @{
    LlamaServer = Read-Host 'Path to llama-server.exe'
    ChatModel = Read-Host 'Path to the Qwen3 GGUF file'
    EmbeddingModel = Read-Host 'Path to the Nomic GGUF file'
}

.\Start-FoxMem.ps1 @models -EnableLearning
```

1. Open [Chat](http://127.0.0.1:5001/chat) and tell the model a preference.
2. Open [Candidates](http://127.0.0.1:5001/candidates) and refresh once the background worker has processed the message.
3. Check the proposed fact against what you said. Approve or reject it.
4. Check [Memories](http://127.0.0.1:5001/memories) for the approved fact, then try a new chat.

Omit `-EnableLearning` to stop automatic suggestions. Existing memories can still be retrieved. Suggestions and retrieval can both miss relevant information.

## Local services and privacy

| Service | Default address |
| --- | --- |
| Web interface | `http://127.0.0.1:5001` |
| FoxMem API | `http://127.0.0.1:5000` |
| Chat model | `http://127.0.0.1:8080` |
| Embedding model | `http://127.0.0.1:8081` |

Use the FoxMem web interface or send chat requests through the FoxMem API at `/v1/chat/completions`. Connecting directly to the chat model bypasses FoxMem. The API expects the local key in the `X-Api-Key` header.

Keep these services on loopback. A provider you configure may receive prompts and selected memories. Treat the database, conversation history, API key and launcher logs as private. See [Security](SECURITY.md) for reporting instructions.

## Build and test

CI runs the .NET solution on Windows, Linux and macOS. The launcher above is Windows-specific. The build commands disable Source Link for compatibility with this repository's SHA-256 commit IDs.

```sh
dotnet restore FoxMem.slnx
dotnet build FoxMem.slnx --configuration Release --no-restore -p:EnableSourceLink=false
dotnet test FoxMem.slnx --configuration Release --no-build
```

See [Contributing](CONTRIBUTING.md) for coding conventions and how to propose a change.

## Licence

FoxMem is available under the [MIT licence](LICENSE). Third-party libraries, runtimes and model weights retain their own licences.

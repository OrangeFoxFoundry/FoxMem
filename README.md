<p align="center">
  <img src="src/FoxMem.Web/wwwroot/branding/foxmem-logo.png" width="112" height="112" alt="">
</p>

<h1 align="center">FoxMem</h1>

<p align="center">
  <strong>Local AI chat that remembers what you approve.</strong><br>
  Built with the help of AI, for AI.
</p>

<p align="center">
  <a href="docs/Windows.md">Windows preview</a> ·
  <a href="#try-it-from-source">Run from source</a> ·
  <a href="#how-i-used-ai-to-build-foxmem">How I used AI</a> ·
  <a href="https://github.com/OrangeFoxFoundry/FoxMem/releases">Releases</a> ·
  <a href="LICENSE">MIT licence</a>
</p>

This was just a fun little project I wanted to spin up in order to test the capabilities of AI, AI is heavily involved in this project and if that puts you off, I understand!

I'm sure there are current solutions on the market, but I wanted local models to have persistent memory locally across different models.

FoxMem sits between your chat and a local language model. It picks out things you might want to remember, asks you to review them and brings relevant details into future conversations.

## How I used AI to build FoxMem

I used **Multiple Models** throughout development. They helped me design FoxMem, write code and tests, debug failed builds and put the Windows installer together.


## Try it on Windows

The [Windows x64 preview](docs/Windows.md) includes the desktop launcher, web interface, API and .NET runtime. **You can browse memories without a model.** To chat using the launcher's local setup, you'll need these files.

| File | What it does |
| --- | --- |
| `llama-server.exe` from llama.cpp | Runs the two models locally |
| Chat model in GGUF format, such as Qwen3 | Answers messages and proposes memories. You can leave this blank and download one later |
| Nomic Embed Text v1.5 GGUF, 768 dimensions | Finds memories even when you phrase a question differently |

In the launcher, select **Start local models with FoxMem**, choose the files and tick **Suggest new memories from chat**. Select **Save and restart services**. If you left the chat model blank, open [Models](http://127.0.0.1:5001/models) and download one from **Discover**.

1. Open [Chat](http://127.0.0.1:5001/chat) and tell the model something you'd like it to remember.
2. Open [Candidates](http://127.0.0.1:5001/candidates) and select **Refresh** once the background worker has had a moment to process your message.
3. Review the suggestion, select **Approve memory**, then **Confirm approval**.
4. Check [Memories](http://127.0.0.1:5001/memories), start a **New chat** and ask about it.

You can switch **Learn memories** and **Retrieve memories** on or off independently in chat. Learning also needs to be enabled in the launcher. Suggestions and retrieval can both miss things.

You can change a conversation's model between messages. See [Chat](docs/Chat.md) and [Reviewing candidates](docs/Candidates.md) for more.

## Try it from source

You'll need the .NET 10 SDK and Windows PowerShell 5.1. The launcher uses Windows features to manage processes and protect the local API key.

From the repository root, run the launcher without loading any models.

```powershell
.\Start-FoxMem.ps1 -SkipModels
```

Open [FoxMem](http://127.0.0.1:5001/) to browse stored memories and review candidates. A new database starts empty. Chat needs a running model. Press Ctrl+C in the launcher window to stop the services it started.

<details>
<summary><strong>Start with local models and memory suggestions</strong></summary>

Stop the previous launcher first. Run these commands and paste each full file path without surrounding quotes. Leave the chat model blank to choose or download one on the Models page.

```powershell
$models = @{
    LlamaServer = Read-Host 'Path to llama-server.exe'
    ChatModel = Read-Host 'Path to the chat GGUF file (optional)'
    EmbeddingModel = Read-Host 'Path to the Nomic GGUF file'
}

.\Start-FoxMem.ps1 @models -EnableLearning
```

Omit `-EnableLearning` to stop automatic suggestions. Existing memories can still be retrieved.

</details>

## Using another chat client

Point an OpenAI-compatible client at `http://127.0.0.1:5000/v1` and use your local FoxMem API key. FoxMem accepts a bearer token or the `X-Api-Key` header. Use a model ID from `/v1/models`. Do not connect to port 8080 directly, as that bypasses memory retrieval. See the [chat API](docs/Chat.md#api) for optional headers.

| Local service | Default address |
| --- | --- |
| Web interface | `http://127.0.0.1:5001` |
| Chat completions | `http://127.0.0.1:5000/v1/chat/completions` |
| Chat model, started when needed | `http://127.0.0.1:8080` |
| Embedding model | `http://127.0.0.1:8081` |

### What stays on my machine?

With the local setup, chats, approved memories and model inference stay on your computer. The Windows launcher checks GitHub for updates on startup unless you untick **Check GitHub when FoxMem starts**. You choose when to install an update. Downloading a model from **Discover** contacts Hugging Face.

Keep the services on loopback. FoxMem only connects to chat and embedding servers on this computer. They receive your prompts and selected memories, so only use servers you trust. Treat your database, conversation history, API key and launcher logs as private. Please [report security issues privately](SECURITY.md).

## Build and test

GitHub Actions builds and tests the .NET solution on Windows and Linux for pull requests. macOS runs separately on a schedule, on version tags or by request. The desktop launcher is Windows-specific. The build command disables Source Link for compatibility with this repository's SHA-256 commit IDs.

```sh
dotnet restore FoxMem.slnx
dotnet build FoxMem.slnx --configuration Release --no-restore -p:EnableSourceLink=false
dotnet test FoxMem.slnx --configuration Release --no-build
```

See [Contributing](CONTRIBUTING.md) for coding conventions and how to propose a change.

## Licence

FoxMem is available under the [MIT licence](LICENSE). Third-party libraries, runtimes and model weights retain their own licences.

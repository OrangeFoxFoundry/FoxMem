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

I wanted to start a new chat without having to introduce myself all over again. I also wanted to see what the model thought it knew about me, particularly when it got something wrong.

FoxMem sits between your chat and a local language model. It picks out things you might want to remember, asks you to review them and brings relevant details into future conversations.

## What does that look like?

| Where | What happens |
| --- | --- |
| **First chat** | I always run `dotnet test` before commiting my changes. |
| **Candidates** | *Proposed memory* · The user runs `dotnet test` before committing code. |
| **Your call** | You check the wording and select **Approve memory**. |
| **New chat** | I'm about to commit. What do I normally run first? |
| **Assistant** | You usually run `dotnet test`. |

A **candidate** is a suggestion. You can see the excerpt behind it, check for duplicates or conflicting memories, and approve or reject it. Pending suggestions stay out of future memory searches.

FoxMem stores chats and approved memories separately in SQLite. **Deleting a chat leaves its approved memories intact.** When you ask a question, FoxMem can include relevant memories in the prompt without retraining the model.

## How I used AI to build FoxMem

I used **ChatGPT and Codex** throughout development. They helped me design FoxMem, write code and tests, debug failed builds and put the Windows installer together. AI helped write this README too.

One of my favourite tests was a question about a motorbike. FoxMem found the right bike. It also found a graphics card.

With AI's help, I tested 15 questions against a small set of memories. Raising the similarity threshold filtered out some unrelated results, but it also dropped useful ones. That's why FoxMem has an optional second pass called **reranking**, where the model checks which results actually help answer the question.

I decide what to build, test it locally and choose what gets merged. GitHub Actions runs the automated checks on each pull request.

## Try it on Windows

The [Windows x64 preview](docs/Windows.md) includes the desktop launcher, web interface, API and .NET runtime. **You can browse memories without a model.** To chat using the launcher's local setup, you'll need to supply three files.

| File | What it does |
| --- | --- |
| `llama-server.exe` from llama.cpp | Runs the two models locally |
| Qwen3 chat model in GGUF format | Answers messages and proposes memories |
| Nomic Embed Text v1.5 GGUF, 768 dimensions | Finds memories even when you phrase a question differently |

In the launcher, select **Start local models with FoxMem**, choose the files and tick **Suggest new memories from chat**. Select **Save and restart services**.

1. Open [Chat](http://127.0.0.1:5001/chat) and tell the model something you'd like it to remember.
2. Open [Candidates](http://127.0.0.1:5001/candidates) and select **Refresh** once the background worker has had a moment to process your message.
3. Review the suggestion, select **Approve memory**, then **Confirm approval**.
4. Check [Memories](http://127.0.0.1:5001/memories), start a **New chat** and ask about it.

You can switch **Learn memories** and **Retrieve memories** on or off independently in chat. Learning also needs to be enabled in the launcher. Suggestions and retrieval can both miss things.

## Try it from source

You'll need the .NET 10 SDK and Windows PowerShell 5.1. The launcher uses Windows features to manage processes and protect the local API key.

From the repository root, run the launcher without loading any models.

```powershell
.\Start-FoxMem.ps1 -SkipModels
```

Open [FoxMem](http://127.0.0.1:5001/) to browse stored memories and review candidates. A new database starts empty. Chat needs a running model. Press Ctrl+C in the launcher window to stop the services it started.

<details>
<summary><strong>Start both models and enable memory suggestions</strong></summary>

Stop the previous launcher first. Run these commands and paste each full file path without surrounding quotes.

```powershell
$models = @{
    LlamaServer = Read-Host 'Path to llama-server.exe'
    ChatModel = Read-Host 'Path to the Qwen3 GGUF file'
    EmbeddingModel = Read-Host 'Path to the Nomic GGUF file'
}

.\Start-FoxMem.ps1 @models -EnableLearning
```

Omit `-EnableLearning` to stop automatic suggestions. Existing memories can still be retrieved.

</details>

## Using another chat client

Point an OpenAI-compatible client at `http://127.0.0.1:5000/v1` and use your local FoxMem API key. FoxMem accepts a bearer token or the `X-Api-Key` header. Sending requests directly to the model on port 8080 bypasses memory retrieval.

| Local service | Default address |
| --- | --- |
| Web interface | `http://127.0.0.1:5001` |
| Chat completions | `http://127.0.0.1:5000/v1/chat/completions` |
| Chat model | `http://127.0.0.1:8080` |
| Embedding model | `http://127.0.0.1:8081` |

### What stays on my machine?

With the local setup, chats, approved memories and model inference stay on your computer. The Windows launcher checks GitHub for updates on startup unless you untick **Check GitHub when FoxMem starts**. You choose when to install an update.

Keep the services on loopback. Any provider you configure can receive prompts and selected memories. Treat your database, conversation history, API key and launcher logs as private. Please [report security issues privately](SECURITY.md).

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

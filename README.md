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

The [Windows x64 preview](docs/Windows.md) includes everything needed to run FoxMem except the AI models, which it downloads for you. **You can browse memories without a model.**

To chat, select **Set up chat** in the FoxMem window. It downloads a 274 MB model for finding memories, then suggests a chat model that suits your computer. Chat opens when the download finishes. If you already have model files, select **I already have model files** instead.

These links work in the browser that FoxMem opened. In any other, FoxMem asks you to [open it from its launcher](docs/Windows.md#browser-sign-in).

1. Open [Chat](http://127.0.0.1:5001/chat) and tell the model something you'd like it to remember.
2. Open [Candidates](http://127.0.0.1:5001/candidates) and select **Refresh** once the background worker has had a moment to process your message.
3. Review the suggestion, select **Approve memory**, then **Confirm approval**.
4. Check [Memories](http://127.0.0.1:5001/memories), start a **New chat** and ask about it.

You can switch **Learn memories** and **Retrieve memories** on or off independently in chat. Learning also needs to be enabled in the launcher. To save something straight away, start a message with "please remember that..." and FoxMem [asks before saving it](docs/Chat.md#asking-foxmem-to-remember-something). Suggestions and retrieval can both miss things.

You can also chat with [Claude or GPT models, using your own API key](docs/Chat.md#online-models). This is off by default, and it sends those chats to Anthropic or OpenAI.

You can change a conversation's model between messages. See [Chat](docs/Chat.md), [Reviewing candidates](docs/Candidates.md) and [Backing up and restoring](docs/Backup.md) for more.

## Try it from source

You'll need the .NET 10 SDK and Windows PowerShell 5.1. The launcher uses Windows features to manage processes and protect the local API key.

From the repository root, run the launcher without loading any models.

```powershell
.\Start-FoxMem.ps1 -SkipModels
```

Your browser opens so you can browse stored memories and review candidates. A new database starts empty. Chat needs a running model. In the launcher window, press O to open FoxMem again or Ctrl+C to stop the services it started.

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

With a local chat model, your chats, approved memories and model inference stay on your computer. The Windows launcher checks GitHub for updates on startup unless you untick **Check GitHub when FoxMem starts**. You choose when to install an update. Downloading a model from **Discover** contacts Hugging Face.

If you turn on [online models](docs/Chat.md#online-models), the chats that use one are sent to its provider, Anthropic or OpenAI. FoxMem doesn't add your memories to those chats unless you [allow it](docs/Chat.md#letting-an-online-model-see-memories). It can also [organise your memories with an online model](docs/Candidates.md#organising-with-an-online-model), but only if you choose one and agree each time. If you switch an existing chat to an online model, its earlier replies may repeat some. Chats with local models still stay on your computer.

Keep the services on loopback. Apart from online models, FoxMem only connects to chat and embedding servers on this computer. They receive your prompts and selected memories, so only use servers you trust. Treat your database, backups, conversation history, API keys and launcher logs as private. Please [report security issues privately](SECURITY.md).

## Build and test

GitHub Actions builds and tests the .NET solution on Windows and Linux for pull requests. macOS tests run only on request. The desktop launcher is Windows-specific. The build command disables Source Link for compatibility with this repository's SHA-256 commit IDs.

```sh
dotnet restore FoxMem.slnx
dotnet build FoxMem.slnx --configuration Release --no-restore -p:EnableSourceLink=false
dotnet test FoxMem.slnx --configuration Release --no-build
```

See [Contributing](CONTRIBUTING.md) for coding conventions and how to propose a change.

## Licence

FoxMem is available under the [MIT licence](LICENSE). Third-party libraries, runtimes and model weights retain their own licences.

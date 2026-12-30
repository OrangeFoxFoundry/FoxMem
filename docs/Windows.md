# FoxMem on Windows

This x64 preview uses a desktop launcher to run FoxMem locally. The installer includes the web app, API, .NET 10 runtimes and llama-server, which runs the AI models. Windows users do not need Git, the SDK or a terminal. It uses [Velopack](https://docs.velopack.io/) for installation and updates.

## First run

1. Close the development launcher and any previous copy. If you already have FoxMem data, [save a backup](Backup.md) first. If your version has no **Backup** section in **Settings**, stop all FoxMem services and copy the data folder instead, including any files that start with the database name.
2. Use a reviewed installer from [FoxMem Releases](https://github.com/OrangeFoxFoundry/FoxMem/releases) when available. The preview is unsigned. Verify the source before running it and respect Windows security policy.
3. Run `OrangeFoxFoundry.FoxMem-win-Setup.exe` under your usual Windows account. If the Microsoft Visual C++ runtime is missing, Setup downloads it from Microsoft, and Windows may ask for permission. Open FoxMem from the Start menu if necessary. Minimise the launcher to keep it running. Closing it stops the services it started. If the launcher crashes, Windows stops them.
4. Select **Set up chat**, or **Just browse memories** to skip it. Setup needs ports 8080 and 8081, so stop any other servers that use them.
5. Setup downloads a 274 MB search model, which finds related memories. You can pause it and continue later. Your browser then opens on **Set up chat**, which checks your graphics card and RAM and recommends a chat model. Chat opens when that download finishes.

**Suggest new memories from chat** starts ticked. Nothing is remembered until you approve it.

Only select executables you trust. The launcher runs the selected executable as your Windows user. The installer contains no model weights. The launcher can prefill paths from the three FOXMEM model environment variables used by Start-FoxMem.ps1. If a model fails to load, untick the models option and restart the services to return to the memory browser.

Only browsers you open from the launcher can use FoxMem. See [Browser sign-in](#browser-sign-in). Keep ports 5000 and 5001 on loopback. The desktop app shares the PowerShell launcher's DPAPI key file and the API's database selection. It stores launcher preferences separately in `%LOCALAPPDATA%\FoxMem\Launcher\desktop.local.json`. Existing legacy Engram data and an explicit database path still take precedence according to the API. Do not put data or models in the application installation folder.

## Online models

FoxMem works without these. To chat with Claude or GPT models, select **Online model keys...** in the launcher window and paste your own API key.

- **Anthropic:** create a key in the [Claude Console](https://platform.claude.com/keys/api-keys). Choose one workspace as its **Scope**, as FoxMem doesn't support **Organization** keys.
- **OpenAI:** create a key on the [OpenAI Platform](https://platform.openai.com/settings/organization/api-keys). If you limit its permissions, it must still be able to list models and write to the Responses API.

Copy the key straight away, because the full key is only shown once. It is encrypted for your Windows account and saved in `%LOCALAPPDATA%\FoxMem\Online`, outside the database. Backups never include it, and it is never shown in the browser. Select **Remove** to delete it.

Then turn on **Allow Anthropic models in chat** or **Allow OpenAI models in chat** in **Settings**. Read [Online models](Chat.md#online-models) first, as it explains what is sent and what it costs.

If you use `Start-FoxMem.ps1`, run `.\Start-FoxMem.ps1 -SetAnthropicKey` or `.\Start-FoxMem.ps1 -SetOpenAIKey` to save a key. The two launchers share it.

## Browser sign-in

FoxMem opens your browser with a link that signs it in, so there is no password to remember. Each link works once and expires after five minutes. Bookmarks work in that browser until FoxMem closes, and FoxMem signs it in again the next time it opens.

The link also gives your browser a sign-in token that it keeps for this exact address and port. Browsers share cookies between ports, but not this token, so a program on another port cannot read it. FoxMem shows nothing and allows no backup download until it sees the token, so a copied cookie on its own reveals nothing.

If a page says **Open FoxMem from its launcher**, select **Open FoxMem** in the launcher window. This signs in your default browser. If you use `Start-FoxMem.ps1`, press **O** in its window instead. To use a different browser, start it with `-NoBrowser` and paste the link that it prints.

| Sign-in stops | Sign-in does not stop |
| --- | --- |
| Other Windows accounts on the computer opening your chats, memories or backups while FoxMem runs | Administrators, or programs running under your own account |
| Someone using an old link, or a sign-in from before FoxMem last closed | A program that impersonates FoxMem on this exact address and port, or code running inside your signed-in browser |
| Another account's program on a different port copying your cookie: the cookie alone no longer opens your data or starts a backup | |

The API on port 5000 needs the FoxMem API key instead.

## Using your own files

Select **I already have model files**, or **Choose model files** once chat is set up. Leave a box blank to use what FoxMem provides. Then select **Save and restart services**.

| File | When to choose your own |
| --- | --- |
| `llama-server.exe` | You want a different [llama.cpp build](https://github.com/ggml-org/llama.cpp/releases), such as CUDA for NVIDIA. Extract the whole zip, because `llama-server.exe` needs the files beside it. FoxMem does not update a build you choose |
| Chat model | You already have a GGUF |
| Nomic Embed Text v1.5 | You already have `nomic-embed-text-v1.5.f16.gguf` from [Nomic's Hugging Face page](https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF/tree/main) |

For CUDA, pick `bin-win-cuda-<version>-x64.zip` and extract the `cudart` zip with the same version into the same folder. The included build uses Vulkan, which suits most AMD, NVIDIA and Intel graphics, and falls back to the processor.

llama.cpp is a free open source project that runs many kinds of model. Despite its name, it is not limited to Meta's Llama models. Hugging Face hosts models that anyone can upload, so check who published a file before you use it. The models in **Discover** come from Qwen's own account.

## Logs

If a service fails to start or stops, select **Open logs** in the launcher. Each start writes the output of the API, web interface and Nomic server to a new folder in `%LOCALAPPDATA%\FoxMem\Launcher\logs`. The launcher keeps its last ten folders.

If a chat model fails to load, **Models** shows the reason. The chat server's startup output is in `chat-server.log` in `%LOCALAPPDATA%\FoxMem\Models`. FoxMem stops saving it once the model is ready, so it does not contain conversations, and leaves out the server's key. `chat-server.previous.log` holds the load before, or earlier output from a long one. Each file is limited to 1 MB.

Logs stay on your computer. Treat them as private and check them before sharing.

## Choosing a chat model

Open **Models**. If you already have a trusted chat GGUF, paste its full local path and choose **Import in place**. **Remove** forgets an imported path and leaves the original file alone. Change the launcher file in the desktop window.

**Discover** lists five Qwen3 GGUF files. Check the model card and licence before downloading. Select **Check my hardware** to label each one **Fits your GPU**, **Will run slower** or **Too large**, and to suggest one. FoxMem asks llama-server for its GPUs and reads the amount of RAM. **Set up chat** in the browser does the same check when it opens. The result stays on your computer.

The labels are estimates. They cover the weights and your context size, and leave some memory for other apps. They do not measure speed or the quality of replies. A CPU build of llama-server reports no GPU, even if you have one. Integrated graphics share system RAM, so FoxMem counts that memory once and never shows **Fits your GPU** for them.

Downloads contact Hugging Face and its file hosts, disclosing the requested model and normal connection information. They use a separate client without the FoxMem key. Files are verified against the sizes and SHA-256 digests pinned in the catalogue. FoxMem keeps downloads, partial files and the local path registry under `%LOCALAPPDATA%\FoxMem\Models`. To download elsewhere, open **Settings**, enter a full local path and select **Save** under **Download folder**. This applies to new downloads. Existing models and the registry stay where they are. Finish or cancel any downloads first. Pause retains the partial file across restarts. Resume can start from the beginning if the host ignores range requests. **Cancel download** discards the partial file.

**Load** starts a single chat server. Its context size and GPU layers are in **Settings**. Leave GPU layers blank to let llama-server put as much of the model on the GPU as fits. If your build does not list `--fit` in `llama-server --help`, FoxMem asks for every layer instead, so set a lower number if a model fails to load. The earlier default of 99 becomes automatic when you update. **Set default** chooses the first model offered for new chats. Choose a different model above an existing conversation and send a message. FoxMem loads that model on demand and sends the saved transcript, subject to the new model’s context limit. Nomic and the approved memories stay in place. When a model is busy, wait for its reply or memory processing to finish before switching.

**Unload** frees the chat server. To delete a download, unload it, clear its default if set and confirm **Delete**. This leaves your conversations intact. Pick an available model to continue any chat that used it. External clients should use `http://127.0.0.1:5000/v1` with the FoxMem key. The managed process on port 8080 uses a separate temporary key.

## Updates

The desktop window checks public [GitHub Releases](https://github.com/OrangeFoxFoundry/FoxMem/releases) on launch. Uncheck **Check GitHub when FoxMem starts** for manual checks only. The request discloses normal network information to GitHub. No chat, API key, database or GitHub token is included. The local services can start offline.

Use **Check for updates** at any time. A newer stable Windows release enables **Update and restart**. Finish active work and save any launcher settings before confirming. Velopack downloads a full package, verifies the feed checksum and restarts the launcher after it stops the local services. Reopen the browser if necessary. A failed download leaves the running services alone. Updates do not change model files. If an update changes the database format, FoxMem first [keeps a copy of your data](Backup.md#copies-that-foxmem-keeps). An interrupted download never authorises an automatic installation on the next launch.

The repository and its release permissions are the trust boundary. SHA-256 checks for corruption. Anyone able to replace both a package and its feed could replace the hash as well. Before wider distribution, secure publishing access, enable immutable releases where available and configure [Windows signing](https://docs.velopack.io/packaging/signing). A private repository would require a different distribution arrangement. Never ship a GitHub token.

## Build and release

The desktop project is built separately from the cross-platform solution. Open `src/FoxMem.Desktop/FoxMem.Desktop.csproj` directly in Rider. The policy tests run in the existing solution. The Windows installer workflow runs a Windows smoke test on the published application before packaging. It uses a temporary database and key, verifies the API key, browser sign-in and web assets, and needs no models.

For a local maintainer build use .NET 10, Python 3.11 or newer and an internet connection for NuGet. Install the [GitHub CLI](https://cli.github.com/) and sign in with `gh auth login`, because the build uses it to check llama-server. Make sure ports 5000 and 5001 are free. Run from a clean repository root.

```powershell
dotnet test FoxMem.slnx -c Release -p:EnableSourceLink=false
py -3 packaging/windows/build.py 0.0.1
```

The build creates `artifacts/windows/0.0.1/`. Move an earlier output folder aside before reusing a local test version. The build matches the vpk tool version to the desktop project. It checks the package contents, produces SHA256SUMS.txt and includes runtime notices and package attribution. Review all notices and redistribution terms when changing dependencies.

### Updating llama-server

[llama.json](../packaging/windows/llama.json) pins the llama.cpp build that the installer includes. The build stops unless all of these pass:

- The archive matches the pinned SHA-256.
- GitHub's signed build record shows that llama.cpp's own release workflow built it from its main branch.
- The build is at least 14 days old, so that others have had time to notice a problem.
- Every expected file and licence is there. Other llama.cpp tools, such as its network RPC server, are left out.
- It runs and accepts every option that FoxMem uses.

To update it, choose a named [llama.cpp release](https://github.com/ggml-org/llama.cpp/releases), such as `v1.1.1`. Its `nightly-tag.txt` gives the build number. Copy the SHA-256 of `llama-<build>-bin-win-vulkan-x64.zip` from that build's page. Check [llama.cpp's security advisories](https://github.com/ggml-org/llama.cpp/security/advisories) before each FoxMem release, because users only get a fix when FoxMem ships one. An urgent fix may justify lowering `MINIMUM_AGE` in `engine.py`. Do that in a reviewed pull request and put it back afterwards.

If a pinned build turns out to be unsafe, delete the affected FoxMem release so that it is no longer offered, then publish a new version with a safe build.

### Making a release

1. Pull requests compile the desktop launcher but do not build the installer. Before merging a change to the desktop launcher or packaging, go to **Actions > Windows installer > Run workflow** and select its branch. Download the **foxmem-win-x64** artifact and try the installer in a clean Windows VM.
2. After review and merge, run the workflow again. Select main and a new three-part version, for example `0.1.0`. Leave the draft box clear for a test build.
3. To prepare a release, run on main with **Create a draft GitHub Release from main** selected. The workflow scans the packages with ClamAV first. Only the draft job gets write access. This job creates a draft with the installer, the full nupkg, releases.win.json and SHA256SUMS.txt. Check the target commit, verify the checksums and test the exact draft installer before publishing. Preserve all asset names. Never republish a version or point an existing tag elsewhere.
4. Edit the release notes. Publish manually once the build has passed review. Drafts and prereleases are excluded from the normal client feed. The first live update test requires an older installation and a newer public stable release. Test in a VM first.

## Windows acceptance checks

- Install without an SDK, open the browser and confirm the dashboard and memory list load. Close FoxMem and verify the two ports are released. Reopen it, end `FoxMem.exe` in Task Manager and check they are released again.
- Copy the address of an open FoxMem page into a different browser and confirm it asks you to open FoxMem from its launcher. If you can, repeat from another Windows account.
- Reopen under the same account. Confirm saved settings survive, a test memory is still visible and the local key remains valid. Confirm a second launcher cannot start duplicate services.
- On a PC without the Visual C++ runtime, install FoxMem and select **Set up chat**. Pause and continue the download, choose a chat model and get a reply. Repeat on Windows 10, and on a PC without a dedicated graphics card.
- Configure local models with spaces in their paths, start a chat and optionally approve a candidate. Close and reopen the launcher. Confirm an occupied model port leaves the existing process alone.
- Disconnect the network. Confirm startup and local operations still work. Reconnect and check manually. Decline the update once, then accept it. Check the new version, chat history and approved test memory after restart.
- Save a backup, delete a test chat, then restore the file. Confirm the chat returns, then undo the restore.
- Uninstall via Windows Settings. Confirm the database and external model files are intact. Keep a backup until the upgrade is verified.

# FoxMem chat workspace (alpha)

Baseline: FoxMem-Source.zip supplied from commit
51a55200ddd565b7770a4570eaea188270e235b0d664ddf1a0caac07d8866073.

## Installation

1. Stop the running API and Web services before backing up or migrating SQLite.
2. Back up the configured database (default: %LOCALAPPDATA%\Engram\engram.db),
   including any associated -wal and -shm files if they remain after shutdown.
3. Create a feature branch from your baseline. Review any existing local changes
   before overlaying the changed files from the archive. Keep your local launch
   scripts and credentials; none are supplied or modified here.
4. From the solution root, run:
   `dotnet build Engram.slnx --no-incremental` and `dotnet test Engram.slnx`.
5. Use your existing Start-Engram.ps1 launcher to run the chat/embedding models,
   API and Web applications. Open http://127.0.0.1:5001/chat or click Chat in
   the workspace sidebar. The existing API key configuration still applies.

The schema migrates from version 5 to version 6 on API startup. Older builds
that reject database versions above 5 will need the backed-up database if
you roll back. No existing memory records are transformed or removed.

## Included

- Local conversation transcripts separate from long-term memories.
- Session creation, list ordered by latest activity, open/resume, title search,
  rename and confirmed delete. Titles initially derive from the first prompt.
- Model discovery via the existing gateway; choose a model per new session.
- OpenAI-compatible streamed text via the existing memory-aware gateway.
- Save the user's prompt before starting generation and the full assistant
  reply after completion; store nonempty interrupted replies as partial.
- Stop generation, retry unanswered prompts, and copy text or fenced code.
- Independent retrieval and learning opt-outs (server learning policy still applies).
- Limited safe Markdown: bold, inline code and fenced code blocks. HTML from
  messages is escaped rather than interpreted.
- Six new xUnit tests (four storage tests and two API/gateway tests).

## API

All routes require the existing X-Api-Key or Bearer token.

- GET /api/chat-sessions
- POST /api/chat-sessions (model)
- GET /api/chat-sessions/{id}
- PUT /api/chat-sessions/{id} (title)
- DELETE /api/chat-sessions/{id}
- POST /api/chat-sessions/{id}/messages
  (expectedCount, role, content, isPartial)

Messages must alternate user/assistant. Expected count provides an optimistic
concurrency check against stale tabs. A session with an unanswered user message
can retry that message or be deleted; partial assistant messages remain part of
the transcript. Deleting a chat does not remove approved memories. Existing
OpenAI-compatible clients can still call /v1/chat/completions directly.

## Known limitations / next work

- This is an additive alpha; no public rebrand or launcher changes.
- When a chat outgrows the model's context, the oldest questions and replies are
  not sent. The transcript stays saved in full, and the chat shows how many
  messages were left out of the latest reply. Older messages are not summarised.
  This needs a llama-server that can count chat tokens. Without one, the whole
  chat is sent and an error is shown if it does not fit.
- Other API clients can opt in with the X-FoxMem-Trim: true request header. The
  X-FoxMem-Omitted-Messages response header gives the number left out. A 413
  response means that the last message is too long by itself.
- Chat completion is client-orchestrated by Blazor Server, so a hard process
  crash can leave a saved user prompt without a reply.
- Model choice is fixed after a session starts.
- Gateway forwarding handles standard line-oriented OpenAI SSE text deltas;
  no tools, multimodal input, reasoning display or full Markdown rendering yet.
- No syntax highlighting, edit/regenerate of completed replies, branching,
  full-text transcript search, auto-approval or per-memory provenance display.
- No new third-party dependencies were added.
- The environment used to prepare this patch lacked a .NET SDK. The SQL
  migration and constraints were exercised with local SQLite, but the C#
  build, xUnit tests, live model and browser interaction require your local
  SDK/runtime and running services. Treat this as an unverified alpha until
  those checks pass.

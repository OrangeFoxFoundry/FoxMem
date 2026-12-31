# Measuring memory quality

The benchmark runs made-up messages, questions and memories through FoxMem with real models and scores the results. Use it to compare chat models, or to see whether a change to a prompt, search or duplicate checking helped. It is not part of the tests and CI only builds it.

## Run it

You need the .NET 10 SDK, `llama-server`, a chat model and the Nomic embedding model. Set the same variables as `Start-FoxMem.ps1` uses:

| Variable | Full path to |
| --- | --- |
| `FOXMEM_LLAMA_SERVER` | `llama-server` |
| `FOXMEM_CHAT_MODEL` | The chat GGUF file |
| `FOXMEM_EMBEDDING_MODEL` | The Nomic GGUF file |

Close FoxMem, as the benchmark uses ports 8080 and 8081. Then run this from the repository root:

```sh
dotnet run --project benchmarks/FoxMem.Benchmark --configuration Release -p:EnableSourceLink=false
```

To run only some parts, add `--` and their names, for example `-- retrieval duplicates`. The parts are `extraction`, `retrieval`, `duplicates` and `organise`. Press Ctrl+C to stop early.

The benchmark uses a temporary database, which it deletes afterwards. It does not read or change your memories, chats or model settings.

## What it measures

The benchmark uses the same services, prompts, limits and time limits as the API, with the settings from the launchers. It always uses the default context size and GPU layers, not the ones on your Settings page.

| Part | Cases | Question |
| --- | --- | --- |
| Extraction | 15 messages | Does it suggest the facts worth keeping, and nothing else? |
| Retrieval | 20 questions about 28 memories | Does chat receive the memories that help, and none when nothing fits? |
| Duplicates | 13 candidates against the same memories | Does it spot repeated, extra, conflicting and new facts? |
| Organise | The same 28 memories, with their subjects and tags removed | Does search get better once the model has [filed them again](Candidates.md#organising-memories)? |

Each part reports separate steps, so you can see where a mistake starts. In retrieval, a memory that search finds but chat never receives was dropped by reranking. The **No local model** lines show what an [online chat](Chat.md#letting-an-online-model-see-memories) would be sent if no local model was loaded to check the memories. In duplicates, the relationship to the matching memory can be right while the overall advice is wrong.

The console lists every case that lost marks. The full output is saved as JSON in `artifacts/benchmark`, which Git ignores. If the chat model does not load, read `chat-server.log` in the same folder.

## Read the scores carefully

- Extraction is scored by looking for expected words, so read the listed cases before trusting a small change.
- One case is a large share of each score. A difference of one or two may not mean much.
- Compare runs only when the dataset value printed at the top is the same. Also keep the `llama-server` build and hardware the same.
- Errors and timeouts lose marks and are counted on the last line of each part. A slow computer can therefore score lower.

## Results so far

Qwen3 14B (Q4_K_M) with Nomic Embed Text v1.5 (f16), on a Radeon RX 9060 XT with llama.cpp build 13175 (Vulkan). Dataset 34B2A31887B2, 27 December 2026.

| Part | Measure | Score |
| --- | --- | --- |
| Extraction | Expected facts suggested | 9 of 9 |
| | Suggestions that were expected | 10 of 13 |
| | Messages rightly left alone | 5 of 6 |
| Retrieval | Relevant memories found by search | 19 of 19 |
| | Relevant memories given to the chat model | 17 of 19 |
| | Memories given that were relevant | 17 of 17 |
| | Questions rightly given no memories | 5 of 5 |
| Duplicates | Relationships that were right | 8 of 10 |
| | Overall advice that was right | 11 of 13 |

The overall advice was right in only 4 of 13 before a change to the comparison limit. Search nearly always returns more than eight memories, and FoxMem used to say it was uncertain whenever that happened. It now does so only when the ones it left out may matter. All four conflicts were right before and after. The two that are still wrong are ones where the model misjudged the relationship.

Online chats can use memories without a local model, but nothing then removes the unrelated ones. FoxMem uses a stricter search in that case. A memory must be very close in meaning (0.66 or more), or fairly close (0.60) and share a word with the message. On the same 20 questions, measured on 30 December 2026 with only the embedding model:

| Search without a local model | Relevant memories given | Memories given that were relevant | Rightly given none |
| --- | --- | --- | --- |
| Ordinary search | 19 of 19 | 19 of 58 | 2 of 5 |
| Strict search | 13 of 19 | 13 of 19 | 3 of 5 |

These limits were chosen using these questions and 20 others, so expect real use to be a little worse. They suit Nomic Embed Text v1.5, and another embedding model would need its own.

Two runs gave the same scores and the same output for every case. Each took under five minutes, including loading the model. Extraction was the slowest part, at about ten seconds a message.

## Change the dataset

Edit `benchmarks/FoxMem.Benchmark/dataset.json`. Only add invented people and facts, never real chats or memories. Decide the right answer before you run a model, and do not change it to suit the result.

- `facts` lists what should be suggested from a message. All `patterns` must match one suggestion. An `optional` fact is accepted but not required.
- `relevant` lists the keys of the memories that help answer a question.
- `memory` is the key of the stored memory that a candidate relates to, or `null` when the candidate is new.

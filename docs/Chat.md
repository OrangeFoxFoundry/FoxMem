# Chat

Open [Chat](http://127.0.0.1:5001/chat) in the web interface. Conversations are saved in the local FoxMem database, separately from your memories. Deleting a conversation does not delete approved memories.

## Conversations

- The first message sets the title. You can rename a conversation, search by title or delete it.
- **Stop** ends a reply early and saves what has arrived as a partial response.
- If a message has no saved reply, select **Retry response** before sending another.
- Select **Regenerate** under the last reply to replace it. The old reply is not sent to the model, and is deleted once the new one finishes. If you stop the new reply, or it fails, FoxMem keeps the old one. A reply cut off by the length limit only replaces one that was also partial.
- Select **Edit** under your last message to change it and get a new reply. The original message and its reply are replaced under the same rules, and your new text stays in the editor if they are kept. To change a message that has no reply, edit it in the same way.
- Messages can be up to 16,000 characters.
- Replies from local models can be up to 8,192 tokens, or less if the context fills first. Reasoning models think before they answer, and this counts towards the limit. The chat shows **Thinking...** but does not show or save the reasoning.
- Replies show Markdown headings, lists, quotes, tables, dividers, bold, italic, inline code, code blocks and links. Images and HTML appear as plain text.
- Only `http` and `https` links can be selected. They open in a new tab. Check the address first, as a link's text can differ from where it goes.
- Your own messages appear exactly as you typed them.

## Changing the model

Choose a model above the conversation, before or after it starts. The next message uses that model and sends the saved messages with it. With local models enabled, FoxMem loads the model when you send the message, which can take up to three minutes. Only one chat model runs at a time.

Add models and set the default on **Models**. Set the context size and GPU layers in **Settings**. See [Choosing a chat model](Windows.md#choosing-a-chat-model).

## Online models

You can chat with Claude or GPT models using your own Anthropic or OpenAI API key. Each provider is off until you [add its key in the launcher](Windows.md#online-models) and turn it on in **Settings**, for example with **Allow OpenAI models**. FoxMem never picks an online model for you. The model list, the chat and each reply name the provider, such as **Online: OpenAI**.

FoxMem lists only the models it knows and your key can use: Claude Opus 5.6, Sonnet 5.6, Haiku 5.5 and Fable 5.2, and GPT-6.3 Astra, GPT-6.2 Sol, GPT-6.1 Terra and GPT-6 Luna.

### What is sent

- Each message sends the conversation so far to the provider of the model you chose, with a short instruction from FoxMem. FoxMem only connects to `api.anthropic.com` for Anthropic and `api.openai.com` for OpenAI.
- FoxMem doesn't add your memories unless you [allow it in that chat](#letting-an-online-model-see-memories). If the chat started on a local model, earlier replies may already include details from them.
- FoxMem asks before a chat with messages in it moves to an online provider, or from one to the other. You can switch back to a local model or turn a provider off at any time, but you can't take back anything already sent.
- Finding, suggesting and comparing memories for chat stays on your computer. The only other place that can send memories is **Organise memories**, if you [choose an online model there](Candidates.md#organising-with-an-online-model). Online chats don't suggest memories. If you ask FoxMem to remember something, it only checks for conflicts if a local model is already loaded.

Each provider keeps what you send under its own rules. This is what they said in December 2026, so check the current policies.

- **Anthropic** said that Claude Opus 5.6 and Claude Fable 5.2 need messages to be kept for 30 days, that messages flagged by its safety systems can be kept for up to two years, and that it doesn't train on them without permission. See [Anthropic's policy](https://platform.claude.com/docs/en/manage-claude/api-and-data-retention).
- **OpenAI** said that it keeps messages and replies for up to 30 days to check for abuse, or longer if the law or safety requires it, and that it doesn't train on them unless you opt in. FoxMem asks OpenAI not to store replies for later use, but that doesn't change the 30 days. See [OpenAI's policy](https://developers.openai.com/api/docs/guides/your-data).

### Letting an online model see memories

This is off in every new chat, and when you open a saved one. To turn it on, tick **Let Anthropic see memories** or **Let OpenAI see memories** below the message box and read the warning.

- FoxMem sends up to five memories that seem related with each message. It sends their text only, not their subject, tags or dates.
- The provider can keep them under its own rules. You can untick the box at any time, but **you can't take back anything already sent**.
- Each reply lists the memories sent with that message. FoxMem saves which ones they were, not a copy, so the list shows their current text. If you delete a memory, its text goes from the list too. If a reply isn't saved, FoxMem says how many memories may have been sent.
- Earlier replies can repeat memories, and so can a summary. They still go with each message after you untick the box, so start a new chat to leave them behind.

**Load a local model first if you can.** It checks which memories really relate to your message before any are sent, and that check stays on your computer. FoxMem never loads a model for this by itself.

Without a local model, FoxMem relies on a stricter search. It misses some related memories, and **it can send private ones that have nothing to do with your message**. In [our test](Benchmark.md#results-so-far), about a third of the memories it chose were unrelated. The warning says when this applies. If the local model stops being available during a chat, FoxMem holds your next message and asks before it sends unchecked memories.

To skip these questions, open **Advanced** at the bottom of **Settings** and turn on **Always let Anthropic see memories** or **Always let OpenAI see memories**. Every chat with that provider's models then sends memories without asking, including saved chats and when no local model is loaded. Those chats show **Memories are being sent**. Turning off the provider also turns this off, and restoring a backup can't turn it on.

### What it costs

The provider charges your API account for each message. FoxMem can't see your balance. Before you start, set a spending limit with the provider and check its prices.

| | Anthropic | OpenAI |
| --- | --- | --- |
| Balance | [Billing](https://platform.claude.com/spending/billing) | [Billing](https://platform.openai.com/settings/organization/billing) |
| Spending limit | [Claude Console](https://platform.claude.com) | [Limits](https://platform.openai.com/settings/organization/limits) |
| Prices | [Pricing](https://platform.claude.com/docs/en/about-claude/pricing) | [Pricing](https://developers.openai.com/api/docs/pricing) |
| Subscriptions | Claude Pro doesn't cover this. Max, Ultra and Team plans [include some API credit](https://platform.claude.com/docs/en/about-claude/api-credits-for-subscribers) that you have to claim | ChatGPT Plus doesn't cover this. Pro and some Business plans [include some API credit](https://help.openai.com/en/articles/20001626-api-credits-benefit-for-eligible-chatgpt-subscriptions) |

- Each reply shows how many tokens it used and about what it cost. Below the message box, the chat shows about how much the next message will send, the cost of this chat and the total for this month.
- Set a **Monthly budget** in **Settings**. The chat warns you at 80%. Once the budget is used up, FoxMem asks before it sends each message. One reply can still go a little over, as its cost isn't known until it ends.
- Every message sends the earlier ones again, so long chats cost more. FoxMem sends up to 50,000 tokens at a time, and you can choose from 25,000 to 100,000 in **Settings**. This is an estimate, so the provider's count can differ. See [Summarising long chats](#summarising-long-chats) for what happens near the limit.
- **Reuse earlier messages to cut costs** is on by default. The provider keeps the chat ready after each message, for five minutes with Anthropic and at least 30 with OpenAI, and charges much less to read it again in that time. If you usually wait longer than that, turn it off in **Settings**, as storing the chat costs a quarter more than sending it. Short chats cost the same either way.
- A reply can use up to 25,000 tokens, including thinking.
- Sending memories adds up to about 2,000 tokens to each message. The estimate always allows for the full amount.
- If you stop a reply, or the model refuses to finish one, you may still be charged. The provider doesn't say what a stopped reply used, so the monthly total counts the most it could have cost.

The costs are FoxMem's own estimates in US dollars, using the prices from December 2026. They don't include tax, other apps that use your account, or replies from before FoxMem started counting. Deleting a chat or restoring a backup doesn't change the monthly total. Your real bill is on the provider's Billing page.

If the model refuses partway through, FoxMem discards the partial reply. It doesn't try another model for you. If a request fails, FoxMem doesn't repeat it until you select **Retry response**.

### Summarising long chats

When a chat with an online model reaches about 80% of the limit, FoxMem offers to summarise the older messages. Later messages then send the summary instead, which costs less.

- **Your messages stay saved.** The summary only changes what is sent. Local models still get the messages themselves.
- **The chat's own model writes it**, so nothing goes to another provider. The newest messages, up to about a quarter of the limit, are always sent in full.
- **You can read it.** Select **Earlier messages were summarised** in the chat. A summary can miss or mistake details, so check anything that matters.
- **You can correct it.** Add what is wrong or missing under **Your corrections**. They are sent word for word with every message, override the summary and stay when it is replaced. Delete any that no longer apply.
- **It is charged like another message.** FoxMem shows an estimate first, and it counts towards your monthly budget.

In **Settings**, choose what happens near the limit:

- **Ask me first** is the default. If you say no, FoxMem asks once more when messages would really be left out.
- **Summarise automatically** goes ahead without asking. It still asks if your budget is used up, or if a very long chat needs more than one request.
- **Leave out old messages** never offers. Past the limit, the oldest messages aren't sent, and the chat says so.

You can also select **Summarise earlier messages** below the message box at any time, once there is enough to summarise. If a summary fails or you stop it, the chat stays as it was. When the chat gets long again, the next summary is made from the last one and the messages since, so small details can fade over several summaries.

## Memory options

These apply to local models. [Online models](#letting-an-online-model-see-memories) have their own box.

- **Retrieve memories** adds up to five relevant approved memories to the request.
- **Learn memories** lets FoxMem suggest memories from your message. Learning must also be enabled in the launcher. See [Reviewing candidates](Candidates.md). Regenerating a complete reply does not learn from your message again. Editing a message can add new suggestions, and any from the original stay on **Candidates**.

## Asking FoxMem to remember something

Start a message or sentence with a phrase such as "please remember that..." or "save this: ...". FoxMem shows the exact text and asks **Save this as a memory?** before you get a reply.

- **Save** adds the memory straight away, without a candidate to review. It has no subject or tags until you [organise your memories](Candidates.md#organising-memories).
- **Edit** changes the text first. FoxMem can't tell when a detail is missing, so add anything the memory needs to make sense later, such as which motorcycle a torque figure is for.
- **Cancel** saves nothing.

FoxMem copies your words and never rewrites them, so numbers and units stay as you typed them. "Save this" by itself offers your previous message, not the model's reply. A memory saved this way can be up to 1,000 characters.

With local models running, the chat model looks for related and conflicting memories, and you can save without waiting for it. Its advice can be wrong. If it can't check, FoxMem lists up to three search results as **Possibly related**. Saving never changes an existing memory. If the same text is already saved, FoxMem says so.

This works even if **Learn memories** is off. If it is on, FoxMem doesn't suggest candidates from that message as well.

If your message asks for nothing else, FoxMem writes a short reply itself, labelled **FoxMem**, so there is no wait and it is always right. The label changes to **Assistant** when you leave the chat. FoxMem decides this from the message being a single sentence, or a list after "save this:". Select **Regenerate** if you wanted a reply from the model.

Otherwise the model replies to the rest of your message. It is told whether the memory was saved, but it can still get this wrong. Trust the **Saved as a memory** or **Not saved as a memory** label under your message, which stays until you leave the chat, or check **Memories**. If you leave before choosing, nothing is saved. Open the chat again and select **Retry response** to be asked again.

FoxMem looks for set phrases in English, so it can miss a request or ask when you didn't mean it. You can also select **Add memory** on [Memories](http://127.0.0.1:5001/memories).

## Long conversations

When a conversation outgrows the model's context, FoxMem leaves out the oldest questions and replies. They stay saved, and the chat shows how many were not sent. They are not summarised. FoxMem keeps a quarter of the context free for the reply, up to 8,192 tokens.

[Online models](#online-models) use the limit in **Settings** instead.

With local models, this needs a `llama-server` that can count chat tokens. Without one, FoxMem sends the whole conversation and shows an error if it does not fit. Increase the context size in **Settings** or start a new chat.

## Limitations

There are no attachments or tools. You cannot edit earlier messages, regenerate earlier replies, branch a conversation or search message text.

## API

The API listens on `http://127.0.0.1:5000`. Send the FoxMem API key as a bearer token or in the `X-Api-Key` header.

### Chat completions

`GET /v1/models` lists the available models. `POST /v1/chat/completions` accepts OpenAI-compatible requests and adds relevant memories. It does not save a conversation. With local models enabled, `model` must be an ID from the list, and FoxMem loads that model if needed. Online models are not in the list, and other apps can't use them.

| Request header | Effect |
| --- | --- |
| `X-FoxMem-Retrieve: false` | Does not add memories |
| `X-FoxMem-Learn: false` | Does not suggest memories from this message |
| `X-FoxMem-Trim: true` | Leaves out the oldest messages if the conversation does not fit |

With trimming on, the `X-FoxMem-Omitted-Messages` response header gives the number of messages left out, if any. A `413` response means the last message is too long by itself.

### Saved conversations

| Route | JSON body |
| --- | --- |
| `GET /api/chat-sessions` | |
| `POST /api/chat-sessions` | `model` |
| `GET /api/chat-sessions/{id}` | |
| `PUT /api/chat-sessions/{id}` | `title` |
| `PUT /api/chat-sessions/{id}/model` | `previous`, `model`, `confirmOnline` |
| `DELETE /api/chat-sessions/{id}` | |
| `POST /api/chat-sessions/{id}/messages` | `expectedCount`, `role`, `content`, `isPartial`, `model`, `tokens`, `memories` |
| `PUT /api/chat-sessions/{id}/reply` | `previous`, `question`, `content`, `isPartial`, `model`, `tokens`, `memories` |

These routes only store conversations. Adding a message does not generate a reply. Messages must alternate between `user` and `assistant`. `expectedCount` is the number of messages already saved, and `previous` is the current model. If either is out of date, the API returns `409` and changes nothing.

Changing the model returns `428` if it would send the chat to a new online provider. Set `confirmOnline` to `true` once the user has agreed.

For a reply, the optional `model` records which model wrote it. The optional `tokens` records what it used as `input`, `output` and, if known, `reasoning`, which is part of `output`, and `cost`, an estimate in US dollars. For an online model, the optional `memories` lists the IDs of up to five memories that were sent. The API returns them with their current `content`, which is `null` if the memory was deleted, and `isChanged`. Replies saved by older versions have none of these.

`PUT .../reply` replaces the last reply. Its `previous` is the `createdAt` of the last message, and the API also returns `409` if that is out of date. Set the optional `question` to replace the user message as well. It is required if that message has no reply yet. If the title came from the first message, it changes with it.

# Chat

Open [Chat](http://127.0.0.1:5001/chat) in the web interface. Conversations are saved in the local FoxMem database, separately from your memories. Deleting a conversation does not delete approved memories.

## Conversations

- The first message sets the title. You can rename a conversation, search by title or delete it.
- **Stop** ends a reply early and saves what has arrived as a partial response.
- If a message has no saved reply, select **Retry response** before sending another.
- Select **Regenerate** under the last reply to replace it. The old reply is not sent to the model, and is deleted once the new one finishes. If you stop the new reply, or it fails, FoxMem keeps the old one. A reply cut off by the length limit only replaces one that was also partial.
- Select **Edit** under your last message to change it and get a new reply. The original message and its reply are replaced under the same rules, and your new text stays in the editor if they are kept. To change a message that has no reply, edit it in the same way.
- Messages can be up to 16,000 characters.
- Replies can be up to 8,192 tokens, or less if the context fills first. Reasoning models think before they answer, and this counts towards the limit. The chat shows **Thinking...** but does not show or save the reasoning.
- Replies show Markdown headings, lists, quotes, tables, dividers, bold, italic, inline code, code blocks and links. Images and HTML appear as plain text.
- Only `http` and `https` links can be selected. They open in a new tab. Check the address first, as a link's text can differ from where it goes.
- Your own messages appear exactly as you typed them.

## Changing the model

Choose a model above the conversation, before or after it starts. The next message uses that model and sends the saved messages with it. With local models enabled, FoxMem loads the model when you send the message, which can take up to three minutes. Only one chat model runs at a time.

Add models and set the default on **Models**. Set the context size and GPU layers in **Settings**. See [Choosing a chat model](Windows.md#choosing-a-chat-model).

## Memory options

- **Retrieve memories** adds up to five relevant approved memories to the request.
- **Learn memories** lets FoxMem suggest memories from your message. Learning must also be enabled in the launcher. See [Reviewing candidates](Candidates.md). Regenerating a complete reply does not learn from your message again. Editing a message can add new suggestions, and any from the original stay on **Candidates**.

## Asking FoxMem to remember something

Start a message or sentence with a phrase such as "please remember that..." or "save this: ...". FoxMem shows the exact text and asks **Save this as a memory?** before you get a reply.

- **Save** adds the memory straight away, without a candidate to review.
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

This needs a `llama-server` that can count chat tokens. Without one, FoxMem sends the whole conversation and shows an error if it does not fit. Increase the context size in **Settings** or start a new chat.

## Limitations

There are no attachments or tools. You cannot edit earlier messages, regenerate earlier replies, branch a conversation or search message text.

## API

The API listens on `http://127.0.0.1:5000`. Send the FoxMem API key as a bearer token or in the `X-Api-Key` header.

### Chat completions

`GET /v1/models` lists the available models. `POST /v1/chat/completions` accepts OpenAI-compatible requests and adds relevant memories. It does not save a conversation. With local models enabled, `model` must be an ID from the list, and FoxMem loads that model if needed.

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
| `PUT /api/chat-sessions/{id}/model` | `previous`, `model` |
| `DELETE /api/chat-sessions/{id}` | |
| `POST /api/chat-sessions/{id}/messages` | `expectedCount`, `role`, `content`, `isPartial`, `model`, `tokens` |
| `PUT /api/chat-sessions/{id}/reply` | `previous`, `question`, `content`, `isPartial`, `model`, `tokens` |

These routes only store conversations. Adding a message does not generate a reply. Messages must alternate between `user` and `assistant`. `expectedCount` is the number of messages already saved, and `previous` is the current model. If either is out of date, the API returns `409` and changes nothing.

For a reply, the optional `model` records which model wrote it. The optional `tokens` records what it used as `input`, `output` and, if known, `reasoning`, which is part of `output`. Replies saved by older versions have neither.

`PUT .../reply` replaces the last reply. Its `previous` is the `createdAt` of the last message, and the API also returns `409` if that is out of date. Set the optional `question` to replace the user message as well. It is required if that message has no reply yet. If the title came from the first message, it changes with it.

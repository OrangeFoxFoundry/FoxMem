# Reviewing candidates

A candidate is a memory that FoxMem suggests from something you wrote in chat. It is not used in replies until you approve it. Open [Candidates](http://127.0.0.1:5001/candidates) in the web interface to review them.

## Where candidates come from

Select **Suggest new memories from chat** in the Windows launcher, or start `Start-FoxMem.ps1` with `-EnableLearning`. **Learn memories** must also be ticked in chat.

After a reply, the chat model checks your message in the background. It can suggest up to five candidates. FoxMem skips messages over 4,000 characters and those with terms such as "password" or "API key". This is not a complete check for private information, so read each candidate before approving it.

When you ask FoxMem to remember something, it asks you in the chat instead and doesn't suggest candidates from that message. See [Asking FoxMem to remember something](Chat.md#asking-foxmem-to-remember-something).

## Review

1. Select **Refresh** and choose a candidate. The page shows the proposed memory and the words it came from.
2. If you want to look for duplicates or conflicts, select **Check existing memories**.
3. Select **Approve memory** or **Reject**, then confirm.

You can filter by status and search the loaded candidates. Each view loads the latest 100. Rejected candidates stay in the review history.

## Comparing with existing memories

The check needs local models to be enabled. It uses the chat model to compare the candidate with up to eight memories, starting with those on the same subject and then the closest matches. It warns you if there may be more, for example when the last few it compared were still related. The advice is then **Uncertain**, unless the check has already found a duplicate or a conflict. The result is advice only and never changes a memory. Saved reports show the current text of each memory, which may have changed since the check.

## Conflicts

FoxMem will not approve a candidate that has the same subject or text as an existing memory. The candidate stays pending and nothing is overwritten.

To use the new information, edit the existing memory and reject the candidate. You can also delete the existing memory, then approve the candidate.

## Adding a memory

Open [Memories](http://127.0.0.1:5001/memories) and select **Add memory**. Only the text is required. FoxMem won't add the same text twice, but this form doesn't check for similar or conflicting memories.

## Correcting a memory

Open [Memories](http://127.0.0.1:5001/memories) and select **Details** next to the memory.

- **Edit** changes the text, subject, type, tags and pin. Select **Save changes** when you finish.
- **Delete** asks you to confirm. You cannot undo it.

Expired memories are hidden until you change the **Status** filter.

Keyword search uses the change straight away. With local models running, FoxMem also updates the search by meaning in the background, usually within a minute. It never uses the old version in the meantime.

Deleting a memory does not change your chats or the candidate it came from, so the words can still appear there. FoxMem may suggest the memory again if you mention it in chat.

You can also use the API with your FoxMem API key. `POST /api/memories/similar` takes the `content` of a new memory and returns any with the same text and up to three similar ones. `POST /api/memories/compare` also takes a `model` and compares the text using the chat model. Neither saves anything. `DELETE /api/memories/{id}` removes a memory. `PUT /api/memories/{id}` replaces the whole memory, so include every field you want to keep.

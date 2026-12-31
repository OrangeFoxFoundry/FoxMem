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

## Organising memories

Memories you save yourself, such as with "please remember that...", have no subject or tags. They show as **Uncategorised**, and FoxMem can only find them by their text. To fill these in, open **Memories**, select **Organise** and then **Suggest categories**.

- Your local model reads each memory and suggests a subject, a type and tags. Your memories stay on your computer unless you [choose an online model](#organising-with-an-online-model).
- Nothing changes until you select **Accept** or **Accept all**. You can change a suggestion first, or **Skip** it.
- Only the subject, type and tags change. The text and dates stay as they are.
- **Undo** puts back the categories from before your latest run. It leaves out any memory whose categories you changed again since. You can undo it later too, until you accept something from a new run.
- Choose **All of them** to check memories that already have a subject.

FoxMem leaves out expired memories, any over 4,000 characters and any that mention terms such as "password" or "API key". Suggestions you haven't accepted are lost when you leave the page. The model can be wrong, so read its suggestions, especially from a small model.

FoxMem warns you if two memories would have the same subject. [It won't approve a candidate](#conflicts) whose subject is already used, so give each memory a subject of its own, such as `vehicles.motorcycle.tyres`.

### Organising with an online model

If you use [online models](Chat.md#online-models), you can choose one under **Which model?**. The page always starts with your local model, and FoxMem shows a warning and waits for your answer before every online run. **Always let Anthropic see memories** and **Always let OpenAI see memories** don't skip that warning, as they are only for chats.

- The provider gets the full text of every memory in the run, one at a time, including anything private. It also gets up to 60 subjects that your other memories use, so that related ones are filed together.
- The provider can keep them [under its own rules](Chat.md#what-is-sent), even if you delete the memory in FoxMem. **You can't take back anything already sent.**
- FoxMem doesn't send memories or subjects that mention terms such as "password" or "API key". It can miss other secrets, so check first.
- The provider charges your account. The warning shows a rough estimate, and the cost counts towards your **Monthly budget**. If the budget runs out, FoxMem stops the run. It only goes over the budget if you agree.
- **Stop** waits for the memory being checked, as you would still pay for it.

## Correcting a memory

Open [Memories](http://127.0.0.1:5001/memories) and select **Details** next to the memory.

- **Edit** changes the text, subject, type, tags and pin. Select **Save changes** when you finish.
- **Delete** asks you to confirm. You cannot undo it.

Expired memories are hidden until you change the **Status** filter.

Keyword search uses the change straight away. With local models running, FoxMem also updates the search by meaning in the background, usually within a minute. It never uses the old version in the meantime.

Deleting a memory does not change your chats or the candidate it came from, so the words can still appear there. FoxMem may suggest the memory again if you mention it in chat.

You can also use the API with your FoxMem API key. `POST /api/memories/similar` takes the `content` of a new memory and returns any with the same text and up to three similar ones. `POST /api/memories/compare` also takes a `model` and compares the text using the chat model. Neither saves anything. `DELETE /api/memories/{id}` removes a memory. `PUT /api/memories/{id}` replaces the whole memory, so include every field you want to keep. `POST /api/memories/{id}/suggest-categories` asks the local model to file a memory and saves nothing. Other apps can't use an online model for this.

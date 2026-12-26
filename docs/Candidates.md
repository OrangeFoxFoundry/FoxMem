# Reviewing candidates

A candidate is a memory that FoxMem suggests from something you wrote in chat. It is not used in replies until you approve it. Open [Candidates](http://127.0.0.1:5001/candidates) in the web interface to review them.

## Where candidates come from

Select **Suggest new memories from chat** in the Windows launcher, or start `Start-FoxMem.ps1` with `-EnableLearning`. **Learn memories** must also be ticked in chat.

After a reply, the chat model checks your message in the background. It can suggest up to five candidates. FoxMem skips messages over 4,000 characters and those with terms such as "password" or "API key". This is not a complete check for private information, so read each candidate before approving it.

## Review

1. Select **Refresh** and choose a candidate. The page shows the proposed memory and the words it came from.
2. If you want to look for duplicates or conflicts, select **Check existing memories**.
3. Select **Approve memory** or **Reject**, then confirm.

You can filter by status and search the loaded candidates. Each view loads the latest 100. Rejected candidates stay in the review history.

## Comparing with existing memories

The check needs local models to be enabled. It uses the chat model to compare the candidate with up to eight memories, and warns you if there may be more. The result is advice only and never changes a memory. Saved reports show the current text of each memory, which may have changed since the check.

## Conflicts

FoxMem will not approve a candidate that has the same subject or text as an existing memory. The candidate stays pending and nothing is overwritten.

The web interface cannot edit or delete memories. To replace one, update it with `PUT /api/memories/{id}` or remove it with `DELETE /api/memories/{id}`. Both need the FoxMem API key.

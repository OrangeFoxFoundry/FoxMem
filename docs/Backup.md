# Backing up and restoring

Open [Settings](http://127.0.0.1:5001/settings) and find **Backup**. You do not need to stop FoxMem or set up chat first.

## Save a backup

Select **Save a backup**. Your browser downloads one file, such as `FoxMem backup 2026-12-27.foxmem`. Copy it to another drive or computer, because a backup on the same disk is lost if that disk fails.

The file holds your chats, memories, suggestions and review decisions. It leaves out anything you have deleted, as well as your models, settings and API keys. Restoring a backup never turns on an online model. It is not encrypted, so anyone who has it can read your chats and memories.

## Restore a backup

1. Wait for any chat reply to finish.
2. Select **Restore a backup** and choose the file. FoxMem checks it and shows how many chats and memories it holds. Nothing has changed yet.
3. Select **Replace my data**. The backup replaces everything you have now. The two are not combined.
4. Refresh any other FoxMem tabs you have open.

If you change your mind, select **Undo last restore**. This brings back the data from before the restore, without anything you added since. Undo again to return to the restored data.

You can restore a backup from an older version of FoxMem. If the backup is from a newer version, update FoxMem first.

## Moving to another computer

Install FoxMem on the new computer, then restore the backup there. Set up chat again, as models are not in the file. If an older chat used a model you no longer have, pick another one above the conversation.

## Copies that FoxMem keeps

These are in the same folder as the database, which is normally `%LOCALAPPDATA%\FoxMem`. Their names start with the database name.

| File | Contents |
| --- | --- |
| `foxmem.before-restore-<time>.foxmem` | Your data from before the last restore, used by **Undo last restore** |
| `foxmem.before-update.foxmem` | Your data from before an update last changed the database format |

FoxMem keeps one of each. Both can be restored like any other backup. They can include chats and memories you have deleted since, so delete the files if you want those gone for good.

They are on the same disk as your data, so they do not replace a backup of your own.

## API

Send the FoxMem API key as described in [Chat](Chat.md#api).

| Route | Effect |
| --- | --- |
| `GET /api/backup` | Counts what FoxMem holds now and what **Undo** would bring back |
| `GET /api/backup/file` | Downloads a backup |
| `POST /api/backup/uploads` | Checks the backup in the request body and returns its `id` and `summary` |
| `POST /api/backup/uploads/{id}/restore` | Replaces all data with that upload |
| `DELETE /api/backup/uploads/{id}` | Discards the upload |
| `POST /api/backup/undo` | Undoes the last restore |

FoxMem keeps only the latest upload. A `422` response means that the file cannot be restored, and a `404` that the upload or the data to undo to is not there. Neither changes anything.

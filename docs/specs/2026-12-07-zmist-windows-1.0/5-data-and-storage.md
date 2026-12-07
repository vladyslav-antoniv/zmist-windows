# 5. Data and storage

> §5.1 is **same as Zmist for Mac** (Mac 1.0 spec, `5-data-and-storage.md`),
> word for word, with one «On Windows» note. §5.2 and §5.3 are **Windows**.

## 5.1 Tables (SQLite through GRDB)

> **On Windows** — SQLite through `Microsoft.Data.Sqlite`, with the same
> tables, columns, migrations and migration names (`v1-all-tables` …), checked
> against the Mac schema in `tests/Golden/`. One table is stored differently:
> `chunk_vectors` is a plain table of vectors searched in managed code, not a
> sqlite-vec `vec0` table
> (`docs/decisions/2026-12-07-vectors-without-sqlite-vec.md`).

| Table           | Holds                                                                        |
|-----------------|------------------------------------------------------------------------------|
| `spaces`        | name, icon, description, "about me", detailed model, other side's name, switches |
| `conversations` | space, topic, start and end, record only, rolling summary, after-call summary |
| `messages`      | utterances and answers: who, text, time, model, sources                      |
| `files`         | owner (space or conversation), hash, weight, mode, status, rows of a table   |
| `pages`         | number, original text, is-visual, image path, description, enabled           |
| `maps`          | section map and page map of each file                                        |
| `chunks`        | chunk, page, header + FTS5 word index and sqlite-vec vectors                 |
| `attachments`   | screenshots and images of a conversation                                     |
| `usage_log`     | every request: step, model, input / cache / output tokens, time, price       |

## 5.2 Where things live — Windows

```
%LOCALAPPDATA%\Zmist\
  zmist.sqlite       one database for everything
  files\             copies of originals
  pages\             images of visual pages (JPEG, 1280 px)
  shots\             screenshots
  logs\zmist.log     debug log: counts, formats, timings and errors, never the conversation
Credential Manager   API keys; Jira and Figma tokens
```

- Local, not roaming, application data: the database and the files belong to
  this computer and are not copied by a roaming profile.
- Keys are generic credentials in Windows Credential Manager
  (`CredWriteW` / `CredReadW`), one per key, named `Zmist/<kind>` where
  `<kind>` is the Mac Keychain account name (`claude-api-key`,
  `soniox-api-key`, `atlassian-token`, `figma-token`), persisted for the
  local machine. Never in a file.
- Files of a conversation are deleted with it unless moved into the space.
- Deleting a space asks whether to delete its history too.

## 5.3 What leaves the computer — Windows

The same as the Mac's «What leaves the Mac».

| To        | What                                                              |
|-----------|-------------------------------------------------------------------|
| Soniox    | Audio of both channels, speech only                               |
| Anthropic | Text, page images and screenshots, inside requests; the Haiku cache lives up to an hour |
| Anthropic, then Atlassian and Figma | In a space with work tools on: the tokens, inside each detailed request; Anthropic calls the services with read tools only |
| Nowhere   | The database, original files, the search index, vectors           |

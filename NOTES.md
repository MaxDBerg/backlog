# Notes

## How it fits together

| File | What it does |
|---|---|
| `core/Store.cs`, `core/Model.cs` | The database: everything that reads or changes items goes through here |
| `core/Files.cs`, `core/GitCopy.cs` | The backlog as text files and back; committing and pushing them |
| `cli/Program.cs` | `bl.exe`, the command line |
| `app/MainWindow.cs`, `app/Api.cs` | The window (WebView2) and what the page can ask for |
| `app/Installer.cs`, `app/Program.cs` | Install, update, uninstall; a second start brings the open window forward |
| `app/ui/board.js`, `panel.js`, `dialogs.js` | Board and list, the open item, new item and settings |
| `app/ui/base.js`, `markdown.js` | Messages to the program and helpers; the small markdown reader |
| `tests/Program.cs` | Database tests, run by `build.ps1` |
| `tests/ui.mjs`, `tests/hidden.py` | Drives the built program on a hidden desktop with a throwaway database. Needs Node 22 and Python |

## Decisions

- One download: `build.ps1` publishes a single exe with .NET inside. `bl.exe` is a second, trimmed program inside it, because a window program can't write properly to a terminal. Installing unpacks it.
- The window and `bl.exe` open the database themselves (WAL mode). The window asks `PRAGMA data_version` every second to see changes by others.
- Every change raises an item's `rev`. A description is saved with the `rev` it was based on, so a newer one is never overwritten without asking.
- The Git copy goes one way. Reading back would need rules for two people changing one item.
- It never forces a push. If the remote has other commits, it goes on only when that is a copy of this same backlog (all its items exist here, created at the same moment); then our files win and theirs stay in the history. Anything else is refused.
- Who syncs: the open window 15 s after the last change; a closing window starts `Backlog.exe --git-sync`; `bl` starts a hidden `bl git-sync-soon` when no window is open. A mutex makes them take turns.
- Settings are in `git.json` next to the database, the last result in `git-status.json`, the working copy in `git\`.
- The database is not in AppData: programs in a Windows app container get their own copy of AppData, and two views of one database would damage it.
- Deleting an item only marks it. Deleting a profile is real.
- New database fields: raise `SchemaVersion` in `core/Store.cs` and add an upgrade step. There are databases with version 1.
- Release: raise `Version` in `Directory.Build.props`, commit, push a tag like `v1.0.1`. GitHub builds and publishes it.
- For automated tests: `BACKLOG_DB` names the database, `BACKLOG_DEBUG_PORT` opens the browser's debug port.

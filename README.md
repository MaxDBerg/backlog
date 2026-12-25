# Backlog

A board for everything that still has to be done on your games and programs: ideas, features, bugs. One profile per project, each with its own columns, types and labels. Like the ticket board of a big project site, but a small program on your own PC.

Windows 10 and 11 (64-bit). Free, no account, nothing leaves your PC.

## Install

1. Download `Backlog.exe` from the [latest release](https://github.com/MaxDBerg/backlog/releases/latest) and double-click it.
2. Click **Install**.
3. Make a profile and start adding items.

No admin rights or .NET needed. Windows may say "Windows protected your PC", because the file has no paid signature: click **More info > Run anyway**. Prefer not to install? Click **Just run it** instead.

To check your download, compare its SHA-256 with the one in the release notes. The second command needs the [GitHub CLI](https://cli.github.com) and proves that GitHub built the file from this code:

```powershell
Get-FileHash .\Backlog.exe
gh attestation verify .\Backlog.exe --repo MaxDBerg/backlog
```

**Update:** download the new version and open it. **Uninstall:** Settings > Apps > Backlog.

## Using it

- **Profiles:** start from a template (game, application, simple) and change its columns, types and labels under **Settings**.
- **Write ideas down fast:** **+** on a column, type a title, Enter, type the next one.
- **Board:** drag cards to order them or move them on. **List:** sort by anything, and find done and deleted items.
- **Items:** click one to edit it. Changes save themselves. Descriptions take markdown, including tasks: `- [ ] text`.
- Deleted items can be restored: **List**, then **Deleted items**.
- Keys: `Ctrl+N` new item, `Ctrl+F` search, `Esc` close.

## A copy in Git

**Git copy**, bottom left, keeps every version of your backlog in a Git repository, as text files you can read. Give it the address of an empty repository (GitHub, your own server, a folder on another disk), or no address to keep the history on this PC only. Needs [Git](https://git-scm.com).

- Changes are committed and pushed some seconds after you make them, also those from the command line. Without a connection they are pushed later.
- Everyone who can open the repository can read your items: make it private.
- It goes one way. Edits in the repository don't come back, and it doesn't sync two PCs.
- **Getting it back:** clone the repository and run `bl import FOLDER`. This works on an empty backlog only.

## Command line

Installing also adds `bl.exe`, which works on the same items, even while the window is open. Handy for scripts and for AI coding assistants. It is in `%LOCALAPPDATA%\Programs\Backlog`.

```powershell
bl list GAME --type Bug
bl show GAME-12
bl add GAME "Door stays open after a wipe" --type Bug --priority high
bl move GAME-12 "In progress"
bl help
```

## Good to know

- Everything is in one SQLite file: `%USERPROFILE%\.config\backlog\backlog.db`. `BACKLOG_DB` names another file.
- The first start of each day makes a copy in `backups` next to it; the newest 14 stay. They are on the same disk, so copy them elsewhere now and then.
- To carry it on a stick: unzip the zip into a folder called `program`, put an empty file called `portable` in it, and the items go to a `data` folder beside `program`.

## Build it yourself

With the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0): `powershell -ExecutionPolicy Bypass -File build.ps1` runs the tests and makes `release\Backlog.exe`. Design notes: [NOTES.md](NOTES.md). Licence: [MIT](LICENSE); parts by others: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

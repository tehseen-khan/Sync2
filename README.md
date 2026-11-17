# Sync2

Folder synchronization for Windows in the spirit of FreeFileSync: compare two folders (local or network), review the
differences, authorize what should happen, and keep backups of everything that gets overwritten or deleted.

Targets .NET Framework 4.8 (C# 7.3). Solution `Sync2.sln` contains:

| Project | Purpose |
|---|---|
| `Sync2.Core` | Engine library: scanner, comparer, planner, executor, backup manager, snapshot store, profiles, network logins |
| `Sync2.App` | WinForms application (`Sync2.exe`) |
| `Sync2.Cli` | Command-line runner (`Sync2c.exe`) for unattended and scheduled runs |
| `Sync2.Core.Tests` | NUnit tests (real temp folders for the end-to-end tests) |

Build: open `Sync2.sln` in Visual Studio 2019/2022 (NuGet restore pulls Newtonsoft.Json and NUnit), or `msbuild Sync2.sln`.

## How a sync works

1. **Scan** both folders in parallel (UNC paths supported, junctions skipped by default, include/exclude globs).
2. **Compare** by time and size (default, 2 s tolerance, optional 1-hour DST tolerance) or by file content.
3. **Plan** according to the mode:
   * **Mirror**: left is master, right is made identical, including deletions.
   * **Update**: copy new/newer files left to right, never delete.
   * **Two-way**: changes flow both ways; deletions are propagated using the snapshot of the last successful sync.
   * **Two-way, add/update only**: merges two diverged copies into their union. Files missing on either side are
     copied from the other side (even if they were deleted there since the last sync), newer/changed files are
     copied to the side that did not change, and nothing is ever deleted.
   Anything uncertain (conflicts) is planned but left **unauthorized**.
4. **Review** in the grid: check/uncheck rows, change direction (right-click), filter by difference type and by
   column (planned action, checked/unchecked, path text). "Check all shown" / "Uncheck all shown" act on the filtered
   rows, e.g. filter to the delete actions, uncheck them all, clear the filters and synchronize.
   A folder that exists on only one side (all new, or all to be deleted) appears as **one row** with its file count and
   size; checking, unchecking or redirecting that row applies to everything inside. Double-click it (or right-click >
   Expand folder contents) to see and change individual files; the "Group whole folders" button turns this off. Only
   folders whose entire content is planned the same way are grouped, so nothing mixed is ever hidden.
5. **Execute** only the authorized actions. Files are copied to `*.sync2tmp` and renamed into place; the file being
   replaced or deleted is moved to the backup folder first (`Overwritten\` and `Deleted\`, timestamp suffix per run).
   Source/target are re-checked right before each action and skipped if they changed after the comparison.

## Backing up several folders into one destination

A profile can use **several source folders** instead of one left folder (tick "Back up several source folders" in
the profile editor, add folders with the button or by dragging them in). Each source is mirrored into its own
sub-folder of the destination, named after the source (editable, must be unique): `D:\Pictures` and `C:\Work\Docs`
become `Backup\Pictures` and `Backup\Docs`. Everything else works as for a normal profile: one review grid
(paths start with the source name), filters, authorization, backup of overwritten/deleted files, safety guard.

* Left is master, so only **Mirror** and **Update** are allowed.
* Only the sub-folders named after your sources are managed. Other files and folders in the destination are never
  compared or deleted, and removing a source from the list leaves its existing backup untouched.
* If any source folder is missing or unreachable (e.g. an unplugged drive), the comparison fails instead of treating
  it as empty, so its backup cannot be wiped by accident.
* The destination folder is created on the first run if its parent folder exists.
* Include/exclude patterns apply relative to each source folder. New profiles pre-fill `$RECYCLE.BIN\` and
  `System Volume Information\` as excludes, which matters when a whole drive is a source.
* A network login on the left side applies to every source that is on a network share.

## Command line

```
Sync2c list
Sync2c compare  <profile>
Sync2c run      <profile> [--dry-run] [--quiet] [--max-deletes N] [--max-delete-percent P] [--no-delete-guard]
Sync2c schedule <profile> (--daily HH:mm | --every-minutes N) [--dry-run]
Sync2c unschedule <profile>
```

`<profile>` is a profile name or id from the app. `run` executes what the app would pre-select; conflicts are
reported, never resolved unattended. Exit codes: 0 ok, 1 finished with items needing attention, 2 error/usage,
3 aborted by the safety guard, 4 cancelled, 5 not enough disk space, 6 profile already running.

**Safety guard:** before anything is changed, a run is aborted when the plan deletes more than `--max-deletes` items or
more than `--max-delete-percent` percent (default 50, from 10 deletions on) of all items. This protects against an
unplugged drive or empty source folder turning a mirror into mass deletion.

**Scheduling:** `Sync2c schedule "My profile" --daily 02:00` creates a Windows Task Scheduler task `Sync2\My profile`
that runs as you while you are logged on. For "run whether logged on or not", edit the task in Task Scheduler.
Keep `Sync2c.exe` where it was when you created the task.

## Network shares and logins

UNC paths (`\\server\share\folder`) work with your normal Windows session. A profile can additionally define a login
per side; the password is stored encrypted with Windows DPAPI (current user), so it is only usable by the same
Windows user on the same PC. If a share is already connected with different credentials, Windows refuses a second
login to the same server; disconnect it first (`net use \\server\share /delete`).

## Files Sync2 writes

| Path | Content |
|---|---|
| `%AppData%\Sync2\profiles.json` | Profiles (passwords encrypted) |
| `%AppData%\Sync2\state\<profile id>.state.json` | Snapshot of the last sync (needed for two-way deletions) |
| `%AppData%\Sync2\logs\yyyyMMdd_<profile>.log` | Run logs |
| your backup folder | `Overwritten\...` and `Deleted\...` |

## Limits

Execution is sequential (deliberate for network shares); locked files are skipped without VSS; no real-time monitoring;
folder timestamps are not synchronized. Without a backup folder, deleted and replaced files are removed permanently.

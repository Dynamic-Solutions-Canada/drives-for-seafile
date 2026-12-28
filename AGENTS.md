# Drives for Seafile: Agent Instructions

Drives for Seafile is a WinUI 3 tray app that shows Seafile libraries as drives in File Explorer, and syncs ordinary folders. It is meant to replace the two official Windows programs. The name is a working name until one is reserved in the Store. Read [ARCHITECTURE.md](ARCHITECTURE.md) before changing anything: it has the parts, the rules that protect files, the decisions and the plan.

## Standards

This repo follows the shared standards at https://github.com/Dynamic-Solutions-Canada/app-standards. Read the index for this stack, https://github.com/Dynamic-Solutions-Canada/app-standards/blob/main/stacks/windows.md, then the topic file for the area you are changing. Where this file differs from the standards, this file wins and says why.

- A double click on the tray icon opens the settings window, where TRAY-4 has it do the same as a single click. The maintainer wants it that way. `SecondClick` notices one whose second click lands on the popup, which covers an icon in the panel behind the arrow.
- Interface text is English only until the wording settles. The family's other languages come before the first release (LOC-3).

## Architecture

| Area | Files |
| --- | --- |
| Account requests: sign-in, libraries, departments | `SeafileSync/Web/AccountClient.cs` |
| Sync requests and stored formats | `SeafileSync/Protocol/`, `SeafileSync/Objects/`, described in `docs/protocol.md` |
| Which library is in which drive, and drive names | `SeafileSync/Drives/` |
| Where in its drive a library is, and what the folders around shared ones are called | `SeafileSync/Local/LibraryPlaces.cs`, `FolderNames.cs`; those folders on Windows in `CloudDrives/HolderFolders.cs` |
| Counting files on their way, for the tray icon and its popup | `SeafileSync/Sync/Transfers.cs`; drawing it in `DrivesForSeafile/Classes/TrayIconRenderer.cs` |
| Names Windows cannot hold, and files to leave out | `SeafileSync/Local/LocalNames.cs`, `SeafileSync/Trees/FolderView.cs` |
| Syncing both ways: rounds, second copies, held deletions | `SeafileSync/Sync/`, starting at `LibrarySync.cs`; where a round looks in `NoticedFolders.cs`; sending contents in `FileUploads.cs`; the records it compares are in `SeafileSync/Trees/` |
| Locks and folder rights: what the server says, open documents, what a menu offers | `SeafileSync/Sync/RulesWatch.cs`, `DocumentLocks.cs`, `LockChoice.cs`; what they hold back in `ChangeRules.cs`, `HeldChanges.cs`, `ItemProtection.cs` |
| Finding a server that sends visitors on | `SeafileSync/Web/ServerFinder.cs` |
| Hearing from the server that something changed | `SeafileSync/Protocol/ServerMessages.cs`, `MessageSession.cs`; what it leads to in `CloudDrives/AccountDrives.cs` |
| What is remembered between runs | `SeafileSync/Local/StateDatabase.cs` |
| Reading and sending files in parts, and giving memory back afterwards | `SeafileSync/Contents/`, for the memory `QuietMemory.cs` |
| One account's drives: when to check, what to show | `CloudDrives/AccountDrives.cs` |
| What the person chose about syncing, and whether the connection is metered | `SeafileSync/Sync/SyncChoices.cs`; `CloudDrives/SyncPreferences.cs`, `MeteredConnection.cs` |
| Syncing ordinary folders: recognising files, downloads, what may be chosen | `SeafileSync/Folders/`, `SeafileSync/Sync/PairedFolder.cs`; what to leave out in `Local/IgnoreRules.cs` and `Sync/LeftOutRules.cs`, with `Local/ProgramShortcut.cs`; other sync programs in `Folders/OtherSyncProgram.cs` |
| The same on Windows: the folders of an account, the disk | `CloudDrives/SyncedFolder.cs`, `SyncedFolderSet.cs`, `FolderPlace.cs`, `WindowsDisk.cs`, `FileHandles.cs`, `BriefFile.cs`, `ItemKinds.cs` |
| Windows' own folders such as Documents, and the kind of disk a folder is on | `CloudDrives/UsualFolders.cs`, `DiskKind.cs` |
| What libraries in drives and synced folders have in common: rounds, locks, notices | `CloudDrives/SyncedPlace.cs`; which libraries are gone in `GoneLibraries.cs` |
| One drive and its libraries, new libraries, renamed ones | `CloudDrives/MountedDrive.cs`, `LibrarySet.cs`, `LibraryFolder.cs` |
| Taking drives and libraries away without losing files | `CloudDrives/DriveRemoval.cs`, `LeftBehind.cs`, `RecycleBin.cs`, `FolderContents.cs`; what the app asks first in `DrivesForSeafile/Controls/RemovalDialog.cs` |
| Where drives are kept, folders that are in the way, and one that was renamed | `CloudDrives/DrivePlace.cs`, `LostFolder.cs` |
| Answering Windows | `CloudDrives/DriveConnection.cs`, `Question.cs`, `NoContents.cs` for a drive that is being taken away; refusing downloads on a full disk in `DiskRoom.cs` |
| Commands in Explorer's menu, and pictures of online files | `CloudDrives/Explorer/`; the app's texts and class IDs for them in `DrivesForSeafile/Services/ExplorerCommands.cs` |
| Links to share, pictures and website pages of single files | `SeafileSync/Web/ItemClient.cs`; the window in `DrivesForSeafile/Windows/ShareWindow.xaml(.cs)` |
| What is not on the server yet, and why | `SeafileSync/Sync/UnsentList.cs`; the page in `DrivesForSeafile/Pages/WaitingPage.xaml(.cs)` |
| Things on their way to another library | `SeafileSync/Sync/MovedItems.cs`; looking for them in `CloudDrives/MovedPlaces.cs` |
| Looking at and changing files here | `CloudDrives/PlaceholderFolder.cs`, `PlaceholderFolder.Filled.cs`, `OpenedItem.cs`, `Placeholders.cs`; files that are open in `FilesInUse.cs` |
| Noticing changes, and keeping files on the device | `CloudDrives/ChangeWatcher.cs`, `KeptFiles.cs` |
| Registering drives with Explorer, and refusing changes in them | `CloudDrives/SyncRoots.cs`, `FolderProtection.cs` |
| The host window: tray icon, exit, first start | `DrivesForSeafile/MainWindow.xaml.cs` |
| Accounts in the app, and where they are kept | `DrivesForSeafile/Services/` |
| Windows, pages, the sign-in form, the tray popup | `DrivesForSeafile/SettingsWindow.xaml(.cs)`, `Pages/`, `Controls/`, `Windows/` |
| Choosing folders to sync, and questions about them | `DrivesForSeafile/Pages/FoldersPage.xaml(.cs)`, `Controls/SyncFolderDialog.cs`, `CloudFolderList.cs`, `QuestionBar.cs` |
| Interface texts | `DrivesForSeafile/Localization/Catalogs/en-US.json`; words for accounts and errors are chosen in `Services/AccountText.cs` |

## Conventions and gotchas

- **Never copy or translate Seafile's sync code.** It is under the GPL and this app is not. `docs/protocol.md` is the source of truth here; change it together with the code.
- **Losing or damaging a file is the worst this app can do.** Read `docs/data-safety.md` before changing how files are synced. A new way to lose one gets a row there and a check.
- **Never test against a real server.** `docs/development.md` has the throwaway one.
- **`SeafileSync` stays free of Windows,** so its rules can be tested on Linux. Put a rule about files there, with a check in `tests/`, and only the Windows calls in `CloudDrives`.
- **Every question from Windows gets an answer,** an error included, or the program that asked hangs for a minute. Answers for file contents start and end on 4 KB, except at the end of the file.
- **Windows refuses to drop the contents of a file marked "always keep",** and setting a placeholder's attributes clears that mark. `OpenedItem.Replace` handles both.
- **Windows' "in sync" mark is not proof that a file is unchanged, nor its absence that it changed.** Renaming clears it, and a program that has the file open can write after it was set. Only mark a file while nobody else can write to it, and ask `OpenedItem.IsUnchanged`.
- **While Windows waits for an answer about a move or deletion, it keeps everyone else away from that item.** Opening, listing or filling it before answering waits forever. Answer first and do the work afterwards, as `MountedDrive.FinishMoveAsync` does.
- **Windows' list of a folder can be old.** It has the old size and date of a file that a program has open, and of one that was changed under another of its names. Ask the file itself (`WindowsDisk.Find`) before believing that it is unchanged.
- **Never keep a person's file open longer than one read.** Windows refuses programs that save by replacing it meanwhile. `BriefFile` is for that.
- **A `FolderPair` never changes.** Syncing a folder with another place, or another folder in its place, is a new pair with a new ID, so that both sides are compared afresh.
- **Windows takes one answer per question about a folder.** It has to hold every item, also when there are thousands.
- **A library is not always directly in its drive.** A shared one is two folders down. Use `LibrarySet.Locate` to find out which library a path is in, and `HolderFolders.LibraryFoldersIn` to list the folders that libraries are in.
- **What this app does itself raises none of Windows' questions,** so moving a folder with online files out of a drive from inside the app leaves files nobody can open.
- **Registering a drive fails now and then for no reason;** `SyncRoots` tries again. A drive can only be registered by an installed package, never by a program started from a folder.
- **Explorer's menu has one entry for the app, "Seafile", and the commands are under it** (`CloudDrives/Explorer/CommandGroup.cs`). If the package manifest named several, Windows would put them under the app's name. The class IDs of that entry and of the maker of pictures are in three places: the manifest twice, and the code. The Windows tests have a manifest of their own. Windows waits for its answers while the menu opens, so they come from memory and never from the server.
- **Do not open the folder of a drive that was just registered before it is connected.** Even asking for its number makes Windows answer "the cloud file provider is not running" until it is connected. This happens only while the app has no other drive connected, so it shows at the first drive of a start and when signing out, and seldom in tests. `MountedDrive` connects first and opens its libraries after that; questions from Windows wait meanwhile.
- **Windows does not list a drive whose folder is missing,** although it still has it. `MountedDrive.MountAsync` looks for the folder first and asks again.
- **What the app remembers has a version** (`StateDatabase`). Until the first release a new one starts afresh; from then on it has to convert the old one.
- **Taking a drive away deletes everything in it that is not downloaded.** Never do it because something is missing from an answer.
- **A message from the server only says when to ask.** Nothing may depend on one: many servers send none.
- **`AccountService` belongs to the interface's thread.** `AccountDrives` does its work on its own and raises `Changed` from any thread.
- **The app's name shows only in the Store, the list of apps and the settings window.** Everything else says "Seafile": use `AboutContent.ShownName`.
- Drive labels are "Seafile" and "Seafile - <department>", never with the person's, the server's or the app's name.
- The kit's [Gotchas](external/winui-app-kit/README.md#gotchas) apply here and are not repeated.

## Commands

[docs/development.md](docs/development.md) lists every command, what it proves and when to run it. The everyday ones are `npm run validate`, `npm run verify:desktop`, `npm run test:live` and `npm run test:live:windows`.

## Guidance map

| Document | Read when | Governs |
| --- | --- | --- |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Always | Design, limits, where data is |
| [docs/data-safety.md](docs/data-safety.md) | Changing how files are synced, removed or remembered | `SeafileSync/Sync/`, `Local/`, `Contents/`, `CloudDrives/` |
| [docs/protocol.md](docs/protocol.md) | Changing a request or a stored format | `SeafileSync/Web/`, `Protocol/`, `Objects/`, `Contents/` |
| [docs/known-faults.md](docs/known-faults.md) | Changing how files are synced, or meeting a fault that may be known elsewhere | What went wrong in other sync programs, and where this app stands |
| [docs/official-apps.md](docs/official-apps.md) | Choosing what to build next, or building what the official programs have | Features and known faults to compare with |
| [docs/development.md](docs/development.md) | Building, testing, packaging | Commands, tests, package |
| [Release skill](.agents/skills/release/SKILL.md) | The user asks for a release | `release-notes/`, `.github/workflows/build-msix.yml` |
| [WinUI App Kit README](external/winui-app-kit/README.md) | Using any kit API or shared XAML | `external/winui-app-kit/**` (read only) |

## Keeping docs current

| What changed | Update |
| --- | --- |
| A request or a stored format | `docs/protocol.md` |
| A way to lose or damage a file, found or prevented | `docs/data-safety.md` |
| A limit, a wait, or where data is written | The tables in `ARCHITECTURE.md` |
| A step of the plan is done | `ARCHITECTURE.md` and the README's features |
| A file or part added, moved or removed | The table above |
| An npm command | `docs/development.md` |

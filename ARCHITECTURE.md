# Architecture

Drives for Seafile shows the libraries of a Seafile server as drives in File Explorer. It is meant to replace both official Windows programs: SeaDrive, whose files download when they are opened, and the sync client, which keeps ordinary folders on the PC the same as folders on the server.

**What works today:** drives and synced folders, for reading and changing files, file locks, share links, pictures of online files, a list of what is not sent yet, pausing, and choosing where drives are kept and how they are removed.

## Parts

| Part | Holds | Runs on |
| --- | --- | --- |
| `SeafileSync/` | Everything about Seafile and nothing about Windows: signing in, the sync requests, how libraries are stored, comparing and joining two sides, what is remembered between runs, which library belongs in which drive | Anything with .NET, so it is tested on Linux |
| `CloudDrives/` | Everything about drives in Windows: registering them with Explorer, showing files that are not downloaded, answering Windows when one is opened, moved or deleted, noticing changes, "always keep on this device" | Windows |
| `DrivesForSeafile/` | The app: accounts, windows, tray icon, texts | Windows |
| `DrivesForSeafileMSIX/` | The package's manifest and images | |
| `external/` | The shared WinUI App Kit and "Our other apps" page, as submodules | |

Each part knows only the ones above it. `SeafileSync` reaches the PC's folders through `ILocalFolder`. `CloudDrives` implements it with placeholders, for drives, and the tests with a pretend folder. `OrdinaryFolder` implements it for synced folders, and needs only an `IDisk`, which is `WindowsDisk` in the app.

One process does everything. Windows needs it running to open a file that is not downloaded, so it starts with Windows and closing its window leaves it in the tray.

## How a drive works

1. `AccountDrives` owns one account. It asks which libraries there are, sorts them into drives with `DriveLayout`, and shows each drive that is turned on as a `MountedDrive`.
2. A `MountedDrive` is one entry in Explorer's sidebar, with a folder for each library. A folder's contents are fetched when it is first opened, so a large library appears at once.
3. When a program opens a file, Windows asks `DriveConnection` for the part it wants. `FileReader` works out which blocks hold it, downloads those, checks each against its ID and hands them over. `BlockCache` shares blocks between readers.

## How a synced folder works

A synced folder is an ordinary folder of the person's, such as Documents, that is kept the same as a library or a folder in one (`FolderPair`). All of its files are really there, and it stays where it is.

- **The rounds are the same as for a drive** (`LibrarySync`). `SyncedFolder` runs them, as `LibraryFolder` does for a library in a drive; what both share is in `SyncedPlace`.
- **Items are recognised by the disk's own numbers** (`LocalRecords`), because nothing may be added to the person's files. That is why the disk has to be NTFS.
- **Files are downloaded first and then put in place** (`FileDownloads`). A download is a hidden file beside its place whose name starts with `~seafile-`. The round after it arrived puts it there in one step.
- **A synced folder shows only its part of the library.** `PairedFolder` translates the paths, and what is around it on the server is never touched.
- **Files are left out as the library says,** in `seafile-ignore.txt` at its top, the same file that the official program reads (`IgnoreRules`).
- **What is fit to be synced** is decided in `FolderChoice`, and `FolderPlace` finds out on Windows. Desktop, Documents, Pictures, Videos and Music are suggested; any other folder can be added.
- **Two PCs that sync their Documents with the same library** have the same Documents.
- Explorer's menu has no "Seafile" entry in synced folders. Windows offers that only in drives.

## Keeping both sides the same

`LibrarySync` does this for one library. It remembers the **synced tree**: every item that was last the same on both sides, each with a key that it keeps when it is renamed or moved. Comparing each side with that tree tells what changed on which side. Without it, a file that is on one side only could be new there or deleted on the other, and guessing wrong loses it.

1. A round starts when the server's state moved on (the server says so at once, or one request about all libraries finds out every 30 seconds), or when `ChangeWatcher` saw a change here and things have been quiet for 2 seconds.
2. `LocalScan` looks at the folders in which something changed, `RemoteChange` at what differs on the server. Placeholders carry their key, so a renamed or moved item is recognised and keeps its download.
3. `Puller` makes the server's changes here first. An item that also changed here is kept: a file that was edited on both sides stays as a second copy.
4. `Pusher` then sends what changed here, as one saved state per portion. `SaveRecord` notes each save beforehand, so that after a crash or a lost connection the next round finds out whether it went through.

What cannot be done now, mostly because a program has a file open, stays different from the synced tree and is therefore found again by the next round, after a restart too. There is no list of pending work that could get out of step.

Files that a program keeps open, as Word does, are sent too once their contents have stayed the same for 10 seconds (`FilesInUse`).

`FileUploads` sends the contents of new and changed files, up to six small ones side by side, before the save that names them.

## Hearing of changes

`ServerMessages` keeps a connection to the server open, over which it says that something changed: a file, a library's name, a lock or a folder's rights. The app then asks what it always asks, only sooner. So a message carries no news itself, and a wrong or missing one can do no harm.

- **Not every server has this.** It is a part of its own, the notification server, that whoever runs the server has to turn on. Without it everything works as well and shows up later. The log says at the start which it is.
- **There is no message for new libraries, departments, and libraries that are shared or no longer shared.** The app asks for the list every minute, and whenever its window or the popup over the tray icon opens.
- **A new name is noticed in the library's state.** Renaming a library makes a new state that has the name in it. When a round finds another name than the last one did, the list is asked for at once and the folder follows (`AccountDrives`). While a program has something in the library open, Windows does not let its folder be renamed.
- **There is no such connection while a metered one is not to be used,** because it is never quiet: the server asks every second whether the computer is still there.

## Locks

Only servers of the Professional edition have them. `RulesWatch` asks, for all libraries at once and whenever the app looks for changes, which files are locked and which folders have rights of their own.

- **Opening an Office document locks it for everyone else.** Office puts a small file beside a document that is open, and `DocumentLocks` finds the document by it. The lock ends once the document is closed and its last changes are on the server, not before. After a crash the app notices that the document is not open any more and ends the lock.
- **Explorer's menu locks and unlocks any file.** Such a lock stays until someone ends it, or the server does. The command runs in the app and not in Explorer (`CloudDrives/Explorer/`). While the app is closed, Windows starts it for a few seconds only to hear that there is nothing to offer.
- **A file that someone else locked opens read-only,** and cannot be renamed or deleted here (`ItemProtection`). The same goes for folders that may only be read.
- **What was changed anyway waits.** `HeldChanges` keeps it out of the save, because the server refuses a save as a whole. It is sent when the lock ends, and kept as a second copy if the other person changed the file too.

## What the app adds to Explorer

`CloudDrives/Explorer/` has the commands in the menu and the maker of pictures. Explorer calls them in the app's own process, which the package manifest names, so a fault in them cannot take Explorer down.

- **Commands in the menu:** locking, a link to share, a file's older versions, and the item's page on the website. The last three are for exactly one item, and the first of those also for a whole library. An item that was not sent yet is told apart: the app says so instead of asking the server for something it does not know.
- **A link to share** opens a small window (`ShareWindow`). Anyone who has the link can open the item, without a password and without an end unless the person sets them. The server keeps one link for each item, so the window shows the one there is.
- **The website opens signed in,** by an address that works once. It is never logged.
- **Pictures of files that are only online** come from the server, so that nothing downloads (`ThumbnailSource`). Windows makes the picture itself once a file is here. A file that was changed here gets none from the server, because that one would show the old contents.

## Pausing, and what is not sent yet

- **A pause holds back what happens by itself:** sending, receiving, new libraries, and downloads for "always keep on this device". Opening files and folders goes on, and so do locks, because they protect what waits here. A round that is going on stops where it is, which is safe anywhere, as after a crash. Signing out or removing a drive during a pause still sends the last changes first.
- **A metered connection has the same effect,** unless the settings allow it to be used (`MeteredConnection`). Windows knows of mobile networks, and people can mark any other as metered. It ends by itself with the next connection. A pause of the person's own is shown first. The server is still asked every 30 seconds what is new, which takes very little.
- **The list of what is not sent** is worked out each time from the synced tree and the folder (`LibrarySync.FindUnsentAsync`), like everything else that is shown. It only looks at folders in which something was noticed, so it may be asked every few seconds.

## Rules that protect files

[docs/data-safety.md](docs/data-safety.md) lists every known way to lose or damage a file, with the check that proves the protection. The rules behind it:

- **Nothing is overwritten that was not seen before.** A file here is only replaced or deleted if it still is what the synced tree says, checked while no other program can write to it. Anything else is a change of its own and is kept.
- **Very large deletions wait for an answer.** When more than 500 files are gone, the server keeps them until the person agrees or puts them back. A deletion is judged once it is over, and small ones add up for ten minutes, because Windows can take long over a large one and does it bit by bit (`DeletionGuard`).
- **A folder that nobody opened is not empty.** Windows does not know yet what is in it, so it lets any program remove it as if it were empty. Such a folder is shown again, unless Explorer deleted it: Explorer warns the person first, and is recognised by how it tries, takes back and repeats the deletion.
- **A folder on its way to another library holds up the library it leaves,** until everything in it that nobody opened is listed at its new place. Otherwise the first library could forget what was in it before the second one knows.
- **Libraries that may only be read refuse changes at once.** Windows itself does that (`FolderProtection`), so a program is told while saving rather than later. Loose files at the top of a drive, and deleting or renaming a library's own folder, are refused the same way.
- **Taking a drive away keeps what was not sent.** The last changes are sent first, and files that exist only here stay behind in an ordinary folder. Downloaded files go to the recycle bin when a drive is turned off or an account signs out, unless the person keeps them. Each library is one item there, except when unsent files stay in it. What was changed while the drive was being taken away stays too (`FolderContents`).
- **A library that is missing from a list is not a deleted library.** Its folder is taken away only after the server, asked about that library alone, says for a minute that it is gone. When all libraries are gone at once, nothing is taken away.
- **A folder counts as complete only while it is.** Before the first file is taken out of it, it is remembered as incomplete, so that it is compared again whatever happens in between.
- **A drive that Windows no longer has is not a deletion.** Other programs can take it away, and everything that was only online then vanishes here. The app looks first whether the drive is still registered.
- **What moved to another library stays in the old one until the new one has it.**
- **Something that cannot be shown is not something that was deleted.** Names Windows cannot hold are left out in one place, `FolderView`, and listed as hidden.
- **An error is never an empty folder.** While the server cannot be reached, opening a folder that was never listed fails instead of showing nothing. Some programs hide that error and show it as empty.
- **A synced folder belongs to the person.** No uninstall, sign-out or removal of drives deletes anything in it. A round that would empty it, or the server's side of it, stops and asks however few files there are, and so does one that would delete more than 500 on either side, or more than half of what is in it.
- **The same folder is not synced by two programs unnoticed.** One that OneDrive, the official Seafile program or this app has already is refused. For Syncthing, Nextcloud, ownCloud and Dropbox the app warns first and then allows it, and never sends what those programs keep for themselves (`OtherSyncProgram`).
- **Files that programs change in place are sent only once they are closed:** databases, mail archives, OneNote notebooks and virtual disks (`LocalNames.IsSentOnceClosed`). A copy made in the middle of a change can be of no use.
- **Two kinds of files stay on this PC unless the settings say otherwise** (`LeftOutRules`): those that end in `.tmp`, and shortcuts to programs on a synced desktop. A shortcut to a file, a folder or a website is sent. One that cannot be understood is sent too, so that nothing is left out by mistake.
- **Links are never followed,** never sent, and never reported as errors. A server folder with the same name is never written through one.
- **`desktop.ini`, `Thumbs.db` and `.DS_Store` stay out,** because every computer writes its own. So do the small files that programs put beside an open document, unfinished downloads of browsers and AutoCAD's automatic copies.
- **What the server has stays synced,** also when its name is one that is left out. Leaving something out never deletes it.

## How problems are shown

- **A temporary problem is a state, not an alert.** The server being unreachable, a file being open in another program and a full connection show in the tray icon and on the Drives page, and nowhere else. No notification, no window.
- **A problem clears itself.** What is shown is always worked out from the latest attempt, never kept in a list that someone has to open or dismiss. When the next attempt works, the problem is gone everywhere at once.
- **An alert means a decision is needed:** signing in again, approving a large deletion, or a synced folder that is missing or lost its place on the server.

A new kind of problem has to be sorted into one of these two before it is shown.

## Decisions

| Decision | Reason |
| --- | --- |
| Own libraries at the top of the main drive; departments and groups each a drive of their own, off until turned on | The official layout puts everything two levels down, under "My Libraries" and "Shared with groups" |
| What others share is in the main drive, in "Shared with me", in a folder named after who shared it, or in "Everyone" | Nobody can choose where a shared library goes, as in other cloud drives. Several people can share one called "Documents", and a number after its name would not say whose it is |
| The folders around shared libraries hold nothing else, and nobody can add to, rename or delete them (`HolderFolders`). The name of one can change at any time, and so its libraries are moved, never the folder | They follow the server. In the main drive, any folder that is no library becomes one, and these must not |
| Drives are named "Seafile" and "Seafile - <department>", without the person's or the server's name | The names should be short. A second account gets a word of its own, "Seafile (work)", or the drives could not be told apart |
| The app's own name is only in the Store, the list of apps and the settings window. Explorer's menu, the tray, messages and folders say "Seafile" | People think of what they use, not of the program that shows it |
| A library is always a folder inside a drive, even when a department has only one | The department's drive does not change shape when it gets a second library |
| Sidebar entries, not drive letters | Windows gives letters only to disks and network drives, and there are few to go around |
| Synced folders are kept in place with everything downloaded, and are apart from drives | Programs that work in Documents or on the Desktop expect ordinary files |
| Desktop, Documents, Pictures, Videos and Music are suggested, and any folder can be synced with any library or folder in one | The usual ones take one click, and nobody is limited to them |
| A program that opens an online file waits until all of it is here | Windows can also hand over each part as it arrives, so that a video starts at once. But it then says now and then that the file ends where the next part is still on its way, and a program that saves what it read cuts the file short |
| Portable code apart from Windows code | The rules about files are the part that must not go wrong, and this way each has a test that runs in seconds |
| Seafile's own sync code is not used | It is under the GPL and this app is not. [docs/protocol.md](docs/protocol.md) describes what was learned about the requests |

## Limits built in

| Limit | Value | What happens |
| --- | --- | --- |
| Looking for changes on the server, and for what is locked | at once when the server says so, and every 30 seconds in any case | Without the server's messages, a change or someone else's lock shows up that much later at most |
| Looking because of the server's messages | every 2 seconds at most | Someone who saves many times in a row does not keep every other computer busy |
| The connection for those messages | tried again after 30, 60, 120 and then every 300 seconds, or at once from the tray menu. Checked every 30 seconds | Until it is back the app only asks every 30 seconds. While it is open, the server and the app exchange a few bytes every second |
| Sending changes made here | after 2 seconds of quiet, 10 at most | |
| Space on the disk that downloads leave free | 1 GB | An online file that does not fit is refused, and the Drives page says why until there is room |
| Files deleted within 10 minutes | 500 | More are held until the person agrees or takes it back, also over a restart. The tray icon and the page of the drive or folder ask. In a synced folder this counts for deletions on the server too |
| Files deleted from a synced folder within 10 minutes, on either side | more than half of them, if that is at least 20 | The same question. Emptying the folder asks with any number of files |
| A deletion that is still going on | until nothing is deleted for 1.5 seconds, at most 1 minute | That library's other changes wait too |
| Files open in a program | sent up to 64 MB, once unchanged for 10 seconds | Larger ones, databases, mail archives, notebooks and virtual disks are sent when they are closed. "Waiting changes" lists them until then |
| A connection that Windows calls metered | not used, unless the settings allow it | Changes wait, and the tray icon and the Drives page say why. Files that are opened still download |
| Shortcuts that are looked into | up to 1 MB | A larger one counts as an ordinary file |
| One save | 200 files or 256 MB that the server does not have yet, and 5000 files or 4 GB in all | The rest follows in the next one, so that a large upload shows up bit by bit |
| Files sent side by side | 6 in each library, those over 1 MB one at a time | |
| Libraries synced side by side | 3 | One large upload does not hold up the others |
| Looking through a whole library for changes that Windows did not report | every 6 hours, and when Windows says it lost some | |
| A document counts as open with nothing but Office's small file beside it | 30 seconds | After a crash that file stays behind, and must not lock the document for ever |
| A lock that ran out while the document is open | taken again if it had lasted for more than 1 hour | One that ended sooner was ended by a person, and stays ended |
| A change the server refused for a reason it had not announced | tried again after 5 minutes | Everything else is saved meanwhile |
| A library that the server says is gone | taken away after 1 minute of the same answer | Files that were not sent stay here |
| Files looked at when Explorer's menu opens | 100 | With more selected, the menu does not offer locks |
| Pictures asked from the server side by side | 4, each for 30 seconds at most | The rest wait. A file whose picture does not come keeps its icon |
| Sizes of those pictures | 256 or 1024 pixels | The server keeps every size it was asked for, so it is not asked for others |
| A pause | 1 hour, 8 hours, or until resumed. It outlasts a restart | The tray icon, its text and the Drives page show it |
| Files listed under "Waiting changes" | 200, those that need the person first | The number of the others is given |
| Links to share | One for each item, set by the server. No password and no end unless chosen | An expired link is replaced when a new one is made |
| Files on their way | shown after 1 second, until 1 second after the last one | The arrows in the tray icon and the number of files in its text do not flicker for small files |
| A new folder at the top of the main drive becomes a library | after 30 seconds under the same name, 2 minutes when it is empty | Nobody gets a library called "New folder" |
| Sending the last changes before a drive is taken away | 60 seconds | What was not sent stays on this PC |
| Looking for new libraries, departments and rights to a library, and noticing that the server ended a sign-in | every minute, and at once from the tray menu or when a window of the app opens | |
| A renamed library that a program has something in open | tried again after 30, 60, 120 and then every 300 seconds, or at once from the tray menu | It keeps its old name until then. Each attempt interrupts what the library is sending |
| Server cannot be reached | tried again after 30 seconds and then every minute | The tray icon fades. Downloaded files keep working |
| An account that could not be opened, because its data is in use or damaged | tried again every 30 seconds | The settings window says so, and the other accounts go on |
| Nothing moves in the middle of an upload | 60 seconds, and 3 minutes for the answer once everything was sent | It is tried again. A slow line that goes on is never cut off |
| States of a library looked back through, to tell a server that was put back from a backup | 200, and as many from before the last one seen once 50 in a row look older | Beyond that the app takes the server's word |
| How far ahead another computer's clock may have been | 90 days | A new state is dated after the one it follows. With more, this computer's own time counts |
| A drive that Windows does not take | tried again every 5 minutes, or at once from the tray menu | The Drives page says so |
| No answer in the middle of a download | 60 seconds | The program that opened the file gets an error and can try again |
| Listing a folder | 50 seconds | The same. Windows itself gives up after 60 |
| Files downloading at once for "always keep on this device" | 3 | |
| Files downloading at once into a synced folder | 4, those of 8 MB or more one at a time | |
| Renaming or moving a synced folder while a file is being downloaded into it | not possible until that file is there | Windows says that the folder is in use. A large file can take minutes |
| A file that could not be downloaded into a synced folder | tried again at once. After two failures in a row, 10 minutes later, or at once from the tray menu | It is counted as waiting |
| Folders that can be synced | on an NTFS disk that stays in the PC; not a whole disk, the whole user folder, folders of Windows or programs, or one that a cloud program has | The app says why, and lets another be chosen |
| `seafile-ignore.txt` | read up to 256 KB | A longer one is not used, and nothing is left out |
| Downloaded blocks kept in memory | 64 MB, until none was read for a minute | What .NET holds beyond that goes back to Windows once the app is quiet for a minute (`QuietMemory`) |

There is no limit on the disk space that opened files use. Windows can free it from files that have not been used for a while, except those marked "always keep on this device".

Files and folders that are only online do not go to the recycle bin when they are deleted. Explorer says so and asks first. The library's trash on the server still has them. The bin also has a limit that Windows sets for each disk: downloaded files of a removed drive that do not fit are deleted for good, which loses nothing, because the server has them. Their space on the disk is free only once the bin is emptied. Drives that move to another place, or that the account lost, do not use the bin.

## Where data is

| Place | What | When it goes away |
| --- | --- | --- |
| `%AppData%\DrivesForSeafile\settings.json` | Settings: language, theme, window position, until when syncing is paused, and whether to use metered connections, send program shortcuts and send `.tmp` files | With the app |
| `%AppData%\DrivesForSeafile\protected-accounts.dat` | Accounts: server, name, sign-in token, which drives are on, which folders are synced. Encrypted for the Windows user. The password is never kept | With the app |
| `%AppData%\DrivesForSeafile\protected-accounts.dat.bad` | The same file as it was, if it could not be read and an account was added after that | With the app |
| `%AppData%\DrivesForSeafile\state-<account>.db` | The synced tree of every library, folder listings, and library tokens, the last encrypted for the Windows user | When signing out, and with the app |
| `%AppData%\DrivesForSeafile\logs*` | Logs. Never a password or token; the details of an error can name a file | With the app |
| `%UserProfile%\Seafile Drives\<drive>\`, or the same in a folder that the person chose | The drives' files. Those not downloaded take no space | When the drive is turned off or signed out of, except files that never reached the server. Uninstalling removes what was not downloaded and Windows leaves the rest |
| Synced folders, wherever the person has them | The person's own files, and a hidden `~seafile-*.tmp` for each one that is being downloaded | Never by this app. Downloads that were cut short go at the next start |

Windows redirects `%AppData%` for a packaged app to a folder of the package's own. The app writes nothing anywhere else.

How drives are placed and taken away:

- The person chooses the folder in Settings, on an NTFS disk that stays in the PC and outside OneDrive and programs like it. Moving the drives makes them anew, so what was downloaded downloads again. A drive with unsent files stays where it is.
- "Remove drives and files" in Settings signs out of every account and asks whether downloaded files go to the recycle bin or stay. It is in the app because Windows gives a packaged app no known chance to ask while it is uninstalled. Signing out of one account asks the same.
- A folder with something in it that the app knows nothing about is never used for a drive, as after an earlier installation. The app names it and waits until it is moved or deleted, which it notices within half a minute.

## What comes next

1. **Who has locked a file,** in Explorer's Status column.
2. **Seafile's menu in synced folders,** if it is wanted there. Windows' way for that has the app asked at every right-click anywhere on the PC.

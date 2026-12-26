# How files could be lost or damaged

Scope: every way found so far in which a file could disappear, be damaged or quietly stop syncing, what protects against it, and the check that proves it.
Governs: `SeafileSync/Sync/`, `SeafileSync/Local/`, `SeafileSync/Contents/`, `CloudDrives/`. Read it before changing any of them. A new way that turns up gets a row here and a check with it.

The ways come from four places: this app's own design, the reported faults and tests of the two official programs, what went wrong in other programs of this kind ([known-faults.md](known-faults.md)), and long random searches. No list like this can be complete. The random searches are there for what nobody thought of: they have found real faults, and each of those has a named check now.

**Where the checks run.** "Quick" ones are in `tests/` and run in seconds, against a pretend server and folder that can be interrupted at every step. "Server" ones are in `live-tests/SeafileSync.Live.Tests` and use a real Seafile server. "Windows" ones are in `live-tests/CloudDrives.Live.Tests` and use real Windows with that server.

## Interrupted at a bad moment

| What could happen | Protection | Check |
| --- | --- | --- |
| The app is ended, or Windows crashes, in the middle of a round | Each save is noted before it is sent, and each change here is written down only once it is made. The next round compares again | Quick: "stopping before any write to the state file", "stopping before any change to the folder". Windows: "ending the app at any moment loses nothing" |
| The person pauses in the middle of a round | The round stops where it is and goes on later from what both sides have by then | Quick: "a round that is stopped at any point goes on later with the same result" and its neighbours, at every request, change and write. Windows: "a large upload stops for a pause and goes on after it" |
| One step fails and the app goes on | The same | Quick: "going on after any write … failed", "going on after any change … failed" |
| The connection is lost at any request | What was sent is found out by looking at the server's history, never by guessing | Quick: "losing the connection at any request", "a save whose answer was lost, and then more changes here", "… on a server that keeps no history", "many files are sent side by side, and trouble in between loses none". Server: "a connection lost just after saving" |
| Someone else saves at the same moment | The server joins both, and the app takes over the result | Quick: "someone else saving at any moment". Server: "two computers saving at once" |
| A folder is only half listed when the app is ended | It is listed again, and what is there keeps its identity | Quick: "a listing that was interrupted is finished" |
| A folder is only half removed here, and someone brings it back on the website | A folder that is being removed counts as incomplete from the first file on. **Found by the random search:** before, the files already removed stayed missing here | Quick: "a folder that was half removed here and comes back…", "stopping while a folder is removed here…". Server: "a folder brought back on the web page while it is half removed here" |
| A file leaves a folder that is renamed here, while someone gives the folder the same new name on the website | After a save, every folder that something left or entered counts as incomplete, also one that was saved itself. **Found by the random search:** before, the renamed folder passed for the same as the server's, and the file that is still in it there never showed here. The server kept it all along | Quick: "a folder that both sides rename while a file leaves it here…", random searches |
| A folder is moved while the app is ended | It is recognised by the key that Windows keeps with it | Windows: "moving folders while the app is ended" |
| The power fails | What the app remembers may be a moment old, which the next round notices. A file saved in the last seconds before it can be damaged by Windows itself; the server's history has the earlier version | Only the first half can be checked, by "stopping before any write to the state file". That a finished download is written down on the disk before the app relies on it is by design |

## Two versions of a file

| What could happen | Protection | Check |
| --- | --- | --- |
| A file is changed on both sides | Both stay, one as `(SFConflict …)` | Quick: "a file changed on both sides is kept twice" and its neighbours. Windows: the same |
| The same large file is here and on the server, cut into other parts, because the official program or the website sent it. By their IDs the two differ, and every such file would be kept twice | The contents are compared with the server's own parts before anything is sent. **Found by reading how the official programs cut files** | Quick: "a large file that another program sent is recognised as the same". Server: "a large file that another program cut its own way counts as the same" |
| A file is deleted on one side and changed on the other | The changed one stays | Quick: "a file deleted on one side and changed on the other stays" |
| A file changes while it is being sent | It is looked at again afterwards. If it changed, nothing is saved and it is sent anew | Quick: "a file that changes while it is read is never saved half old and half new", "a file that changes here while it is being sent" |
| Something else takes a file's place just before the app changes it | Every change checks which file is there, while no program can write to it | Quick: "something else that takes a renamed item's place at any moment stays what it is", "a file that took another one's place follows the server" |
| A file that is only partly downloaded gets a new version | The old part is dropped first | Windows: "a new version of a file that is only partly here is not mixed with the old" |
| A program saves by writing a new file and swapping the two, as Word and Excel do | It counts as a change to the same file | Quick: "a file saved the way Word does it". Windows: "a program that saves by swapping files keeps the file's place" |
| Two people edit the same document | It is locked on the server while it is open here, until its last changes are there | Quick: `DocumentTests`. Windows: `LockScenarios` |
| Someone edits a file that another person has locked | It opens read-only. A change made before the lock was known waits, and is kept as a second version if the other person changed it too | Quick: "changes to a file someone else has locked wait", "a file changed here and by the person who had it locked is kept twice". Windows: "a change made before a lock was known waits and then arrives" |
| Two files are locked in the same second | The app asks for all locks each time. The server can be asked for news only, but goes by whole seconds and never tells of the second one. **Found by a Windows check** | Server: "files locked in the same second are all noticed" |

## Taken for a deletion

| What could happen | Protection | Check |
| --- | --- | --- |
| Something deletes very many files, by mistake or on purpose | More than 500 within ten minutes stay on the server until someone agrees, also after a restart. A question that was asked stays until it is answered, whatever happens in the folder meanwhile. **Found by comparing with other programs:** before, a single new file in an emptied folder made the question go away and the deletion go through | Quick: "deleting very much waits for someone to agree" and its neighbours. Windows: "deleting very many files waits until someone agrees" |
| Windows removes a folder that nobody opened, because it believes it is empty | The folder is shown again, unless the person deleted it in Explorer | Quick: "a folder that is gone without having been opened comes back". Windows: "folders nobody opened can be renamed, moved and deleted" |
| Something is moved into a folder that nobody opened. Windows lets that happen without saying what else is in there, so what was moved looks deleted | Such a folder is listed before anything counts as gone. **Found by a Windows check:** before, the move was undone, and a moved file would have counted as deleted until someone opened the folder | Quick: "what is moved into a folder nobody opened is neither deleted nor put back". Windows: "folders nobody opened can be renamed, moved and deleted" |
| A folder cannot be read | It is left alone, and "Waiting changes" names it, because no deletion in the library is passed on until it can be read | Quick: "a folder that cannot be listed is not deleted", "a folder that cannot be looked into is listed" |
| A file that is synced already gets a name or a rule that leaves it out, and is then saved by swapping two files | What the server knows goes on being synced, whatever the rules say. **Found by the code review:** before, such a file counted as deleted once its program saved it | Quick: "a file that the list leaves out, but that the server has, survives being saved" |
| Someone renames or moves the drive's folder while the app is closed, and goes on working in it | The folder is found again and gets its old place back before anything is compared. If a program keeps that from happening, the drive waits and the app says why. **Found by comparing with other programs** | Windows: "a drive whose folder was renamed while the app was closed gets it back" |
| Another program, or removing OneDrive, takes the drive away from Windows. Files that were only online are then gone here | The app notices that Windows no longer has the drive and sends no deletion. It sets the drive up again, and connects it before anything else, because Windows can refuse to list its folder until then. New files in it would otherwise wait unnoticed | Quick: "a drive that Windows took away is not taken for deletions". Windows: "a drive that something else took away comes back", "a drive that was only half made is shown, or goes" |
| A folder directly in the drive is open in another program, or nobody may look into it | It is left alone and tried again later, and never made into a library before it is clear what it is. Everything beside it goes on. While nobody can look into it, deletions wait, because something could have been moved there. **Found by a Windows check:** before, one such folder kept the whole drive from being shown, or all of the account from syncing | Windows: "a folder in the drive that cannot be opened holds nothing else up" |
| A library's folder is gone or was replaced while the app was closed | It is filled again from the server | Windows: "a library folder that vanished while the app was closed comes back" |
| The app's memory of what was the same is lost, damaged or old | It is replaced, and until everything is compared again nothing counts as deleted | Quick: "losing the remembered state deletes nothing", "a damaged state file is replaced" and its neighbours |
| A name that Windows cannot hold, or two that differ only in capitals | They are listed as hidden and stay on the server | Quick: "what cannot be shown here is not taken for deleted", "names on the server that differ only in capital letters" |
| A file is moved to another library, and the first one forgets it before the second has it | The old place is kept until the new one is on the server | Quick: "what is on its way to another library stays on the server until it is there". Windows: "a file moved to another library stays on the server until it is there" |
| Several things are moved to another library one right after the other, or something that waits there is renamed. The app remembers what waits, so one of them can be missing from that | What was found is relied on only once nothing more can be on its way, and only while all of it is still where it was. Right after a rename there, the app looks twice, because one rename can hide something from only one look. **Found by a Windows check:** before, the second of two things could go from the first library before the other one had it | Quick: "what arrives in another library just after a look there…", "what waits in another library is found again after it was renamed there", "whatever the order of moves, renames and looks…". Windows: "a file moved to another library stays on the server until it is there" |
| Hidden links such as My Music in Documents are followed into another folder | Links are never followed, sent, replaced or taken for deletions | Quick: "links are not followed, sent or taken for deletions". Windows: "links to other places are never followed" |

## Trouble on the server

| What could happen | Protection | Check |
| --- | --- | --- |
| It answers with errors, with a web page, or with nonsense | Nothing is concluded from it, and the next attempt starts again | Windows: "a server in trouble takes nothing away here". Quick: `ClientTests` |
| It lists no libraries at all, after a reinstall for example | Nothing is taken away, and the app says so | Windows: "a server that lost all libraries takes nothing away here" |
| It says that one library is gone | The folder goes only after a minute of the same answer. Files that were not sent stay | Windows: "libraries come, are renamed and go" |
| It was put back from a backup and knows nothing of newer files | Newer files here stay and are sent. This is told by whether the server's state descends from the last one seen, also when the server still has the newer state somewhere. **Found by the code review:** before, that second case took the newer files along | Quick: "a server put back from a backup does not take newer files along", "a server of which only a part was put back takes no newer files along either" |
| Its answer about the newest state is older than what was just saved, because both were under way at once | A state that the last one descends from is never followed. **Found by comparing with other programs:** before, files that had just been sent were deleted here and downloaded again | Quick: "a state from before the last save, which someone still names, is not followed" |
| A computer whose clock is wrong saves something. The server goes by those times when it clears out old history | A new state is never dated before the one it follows, unless that one is more than 90 days ahead | Quick: "a computer with a wrong clock does not make the server look put back", "a state is never dated before the one it follows" |
| A hotel's sign-in page or a proxy answers in the server's place while a file is being sent | A web page is never taken for an answer. It counts as not reaching the server | Quick: "a web page in the server's place is not taken for an answer to an upload" |
| Someone puts a library back to an earlier state on the website | That is a change like any other, and is followed | Quick and Server: "an earlier state brought back on the website is followed" |
| It clears out parts of a long upload before the save | Parts are asked about again before saving | Quick: "parts that the server cleared out during a long upload are sent again" |
| Something is damaged on the way | Every block and record is checked against its ID | Quick: "a block that does not match its checksum is refused", "a damaged or cut short bundle is refused" |
| A record written by the app is wrong and damages the library | Records are written byte for byte as the server does | Quick: "records are written byte for byte as the server writes them". Server: "a folder written again is byte for byte the server's own" |
| The account is full | Receiving goes on, and what is unsent waits here | Quick: "an account with no space left still receives, and sends once there is space" |
| It refuses one file | The rest is saved without it | Quick: "a refusal nobody announced holds nothing else up", "a save the server refuses for its own reasons is made good" |

## Changes that are never noticed

| What could happen | Protection | Check |
| --- | --- | --- |
| Windows reports too many changes at once and drops some | The whole library is looked through then, and every six hours in any case | Quick: "what Windows did not report is found later all the same". Windows: "thousands of new files all arrive" |
| A large file takes longer over a slow line than the app waits for an answer, and starts again for ever | The app gives up only when nothing at all moves for a minute. **Found by comparing with other programs** | Quick: "a slow upload is not cut off as long as it goes on" |
| A program changes a file without a new date or size | Windows' own change number is compared as well | Windows: "changes that hide themselves are sent" |
| A program keeps a file open for days | It is sent once its contents stay the same for a while | Windows: "a file that a program keeps open is sent as well" |
| A file cannot be read or sent | The rest goes on, the file stays, and it is tried again | Quick: "a file that cannot be read holds nothing else up" |
| Someone takes a file for safe that is only here, and wipes the PC or edits elsewhere | "Waiting changes" lists every file that the server does not have yet, and the status says that something waits instead of "Up to date" | Quick: `UnsentTests`. Windows: "what is not on the server yet is listed with the reason" |
| Changes are made while the app is closed | They are found at the next start | Windows: "what is changed while the app is closed is sent later" |

## Taken away here

| What could happen | Protection | Check |
| --- | --- | --- |
| A drive is turned off, or an account signed out, with unsent files | They are sent first. What still could not be sent stays, the app says where, and turning the drive on again sends it. **Found by reading the code for this list:** before, the drive got a new folder and those files were never sent | Windows: "files that could not be sent stay when their drive is turned off" |
| "Free up space" on a file that was not sent | Windows is told that the file is not the same as on the server, and refuses | Windows: "freeing up space never drops what was not sent" |
| Access to a library is withdrawn, or it may only be read from now on | What was not sent stays here, and the app says so | Quick: "a library that may only be read from now on keeps what was not sent". **Found by a Windows check:** when it was the last library of a drive, the app did not say where the files are. Windows: "files that could not be sent stay when their library is no longer shared" |
| The server refuses to make a library of a new folder | The folder stays here with its files, and the app says so | Windows: "a new library that the server refuses to make keeps its files" |
| The app is uninstalled | Downloaded files stay. The others are on the server | Windows: "uninstalling removes the drives and every file that was not downloaded" |
| The person removes all drives before uninstalling, or signs out | The app asks whether downloaded files go as well. What never reached the server stays in any case, and the app says where | Windows: "taking all drives away keeps downloaded files when asked to" |
| The app is installed again, and the drive's folder from before is still there. Taking it over could bring back what was deleted on the server meanwhile, or hide changes that were never sent | The app does not touch the folder. It names it and waits until it is moved or deleted | Windows: "a folder left by an earlier installation is never taken over" |
| The disk that the drives are on is not connected | Nothing is made elsewhere and nothing counts as deleted. The drives come back with the disk | Not checked: the test Windows has one disk |
| The person puts the drives on a network drive, a stick, or in OneDrive | The app refuses the folder and says why | Windows: "the drives are not put where they cannot work" |
| The disk is full | A download that does not fit fails, and nothing here is replaced by part of a file. Downloads leave 100 MB free, and the app says so. **Found by a Windows check:** when not one byte is left, Windows goes on refusing every online file that was opened then, also once there is room | Windows: "a full disk loses and damages nothing" |

## In synced folders

Everything above holds for folders such as Documents too, and most quick checks run three times: for a drive, for an ordinary folder synced with a whole library, and for one synced with a part of a library. The last two also run on Windows with its real disk. What follows can only happen in an ordinary folder.

| What could happen | Protection | Check |
| --- | --- | --- |
| Two sides that both have files are joined for the first time | Nothing counts as deleted. The same file on both sides is recognised, and one that differs is kept twice | Quick: "a folder that is on both sides already is joined…", "a copy of the same files is recognised…". Windows: "what is on both sides becomes the same, and stays so" |
| The folder is not there, because it was moved or renamed | Syncing stops, the app says so, and it goes on once the folder is back | Quick: "a folder that is missing deletes nothing…". Windows: "one that is away or replaced deletes nothing" |
| Another folder is in its place, for example after Windows was set up again | It is told apart by the disk's own number for it. The app asks before it uses that one, and then joins both sides afresh | Quick: "another folder in the place of the one that was chosen is left alone". Windows: the same as above |
| One side is emptied, or loses more than 500 files | The other side keeps them until someone agrees, however few there are. This also holds for what the server deletes, because here there is no second copy | Quick: "a folder emptied here does not empty the server…", "a folder emptied on the server is not emptied here…", "many deletions on the server wait…". Windows: "emptying either side asks first" |
| OneDrive's backup is turned on, or Windows is told in another way to keep Documents elsewhere. The files are moved out of the folder, which looks like deleting them | A folder that was one of Windows' own when it was chosen has to be that still, which is looked at before every round and again right before deletions are saved. Otherwise syncing stops and the app asks. **Found by comparing with other programs** | Quick: "a folder that the system replaces by another while it is synced…". Windows: "one that Windows keeps elsewhere from now on stops, and deletes nothing" |
| Its library is no longer shared, or may only be read | Nothing is deleted here. The app says so, and lists what stays here | Windows: "once its library may only be read, it says so and lists what stays here" |
| A new version takes the place of a file that was encrypted by Windows or closed to other people | It is encrypted and gets the same rights before it takes the place. If that fails, the old version stays | Windows: "a new version is no less secret than the one it replaces" |
| The folder on the server is deleted or renamed | Nothing is deleted here. The app asks for another place | Quick: "a folder that is gone from the server deletes nothing here". Windows: "only a part of a library is synced" |
| The computer stops in the middle of a download | A download has a name of its own until it is complete and matches its ID, and only then takes its place in one step | Quick: "downloads that were cut short…", "a download that arrives damaged…". Windows: "ending the app at any moment loses nothing" |
| A file changes, or a program has it open, just when a new version is to take its place | The app keeps every program from writing, checks that it still is the old file, and replaces it then | Quick: "a file that changes just before a new version arrives is kept". Windows: "nothing is put over a file that changed or is open" |
| A program saves while the file is being sent, and Windows refuses because the file is open | The file is open only for the moment in which a portion is read. **Found by a Windows check:** before, saving by putting a new file in the old one's place failed for as long as the upload took, in drives too | Windows: "programs can save in every way while a file is being sent" |
| A program writes to a file it keeps open. Windows lists its old size and date until it is closed | The file itself is asked whenever Windows reports a change to it. **Found by a Windows check** | Windows: "what a program writes to a file it keeps open is sent" |
| A link in the folder leads elsewhere, such as My Music in Documents, and the server has a real folder of that name | Nothing is read, written or deleted through a link | Quick: "nothing is put into the folder that a link leads to". Windows: "links are seen and never followed", "links and drives in it are left alone" |
| OneDrive, the official Seafile program or a drive of this app already has the folder. Two programs undo each other's changes | Such a folder is refused when it is chosen, and one that lies inside a synced folder is left out | Quick: `ChoiceTests`. Windows: "unfit folders are not offered", "links and drives in it are left alone" |
| Someone chooses a folder of Windows, the whole disk or the whole user folder | Refused | The same |
| The disk is full | Downloads stop with 100 MB free, and nothing is replaced by part of a file | Quick: "a full disk stops downloads and damages nothing" |
| The app is uninstalled, signed out, or told to stop syncing the folder | The folder is never touched. Only the marks that protect files other people have locked are taken off | Windows: "one that is not synced any more stays as it is" |
| A file belongs in a folder that someone made here at the same moment under the file's own name | One of them gets another name for a moment. **Found by the random search:** before, both waited for each other for good | Quick: "a file moved to where someone made a folder and put it in ends up there" |

## Known and accepted

- **A file in a synced folder that also has a name in another folder** (a hard link), changed under that other name. Windows does not say that it changed here, so it is sent when it is next touched here. A new version from the server never replaces it unseen.
- **After the app lost what it remembered,** for example because its data was deleted, a file in a synced folder that is older than the server's cannot be told from one that was changed here. Both are kept.
- **Read-only marks on files that others have locked** stay in a synced folder if the app is uninstalled without signing out first. They can be taken off in the file's properties.

- **A disk that is put back from an image,** while what the app remembers is on another disk and stays as it is. Files made since the image look deleted, and older ones look changed. The server's history has the newer ones.
- **What Windows can keep beside a file's contents,** such as tags in extra streams, is not sent, and is gone here once a new version arrives. The same goes for a file that was compressed on its own.
- **A folder that was deleted on the server comes back empty** if something is in it here that is left out of syncing, such as an unfinished download.
- **Two people who sign in to Windows on the same PC and sync the same folder** delete each other's unfinished downloads. No finished file is touched.

- **Ransomware** changes files like any other program, and the changes are sent. The library's history on the server has the versions from before.
- **A file changed in the same moment in which it is sent,** by a program that also sets its old date again and keeps its size, on a disk without a change journal. Drives need NTFS, which has one unless someone turned it off.
- **An online file opened while another program has filled the disk to the last byte.** Windows then keeps refusing that file, and never asks the app again. Its contents are safe on the server. Turning the drive off and on makes the file anew.
- **Two people editing the same document while one of them is offline.** No lock can prevent it, so both versions stay.

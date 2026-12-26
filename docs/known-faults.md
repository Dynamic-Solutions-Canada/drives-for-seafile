# What went wrong in other sync programs

Scope: faults that people reported about other programs of this kind, and where this app stands. The official Seafile programs have a list of their own in [official-apps.md](official-apps.md).
Governs: what to try before a release, and where to look when something odd turns up. Protections and their checks are in [data-safety.md](data-safety.md); this file says where the idea came from.

Compared in December 2026 with the issues, documents and release notes of Nextcloud, ownCloud, OpenCloud, Syncthing, OneDrive, abraunegg/onedrive, Dropbox, MEGA, rclone, Mutagen, cloudreve, Internxt and some smaller ones, and with Microsoft's own pages. Several of these programs are under the GPL. Only what happened was read, never copied from their code.

## Found here too, and mended

| What went wrong elsewhere | What it would have done here | Now |
| --- | --- | --- |
| A program followed an answer about the server that was older than its own last save ([abraunegg/onedrive 4001](https://github.com/abraunegg/onedrive/issues/4001) shows what a wrong record of the server can do) | Files that had just been sent were deleted here, and downloaded again | An older state is never followed |
| A folder was emptied by something else, and the program's question about it was got around by a single file ([Mutagen 275](https://github.com/mutagen-io/mutagen/issues/275)) | Up to 500 files deleted on the server without an answer | A question stays until it is answered |
| OneDrive's backup takes over Documents, Desktop and Pictures ([Microsoft](https://learn.microsoft.com/en-us/sharepoint/redirect-known-folders)) | Everything it moved would have been deleted on the server | Syncing stops and asks |
| Uploads over a slow line were cut off and began again for ever ([ownCloud 6527](https://github.com/owncloud/client/issues/6527)) | The same, after 60 seconds for each part | Only a line on which nothing moves is given up |
| A sign-in page of a hotel or a proxy was taken for the server ([ownCloud 3120](https://github.com/owncloud/client/issues/3120), [Nextcloud 2718](https://github.com/nextcloud/desktop/issues/2718)) | A part of a file could count as sent | A web page counts as not reaching the server |
| Joining a large folder that both sides have took hours ([Syncthing 10777](https://github.com/syncthing/syncthing/issues/10777)) | The same, and only 200 files at a time | Files the server has do not count, and are found at once |
| One file that stays open kept the program busy all day ([Nextcloud 70](https://github.com/nextcloud/desktop/issues/70)) | The whole folder was looked through every 30 seconds | Only the folders in which something waits |
| Leftovers of open documents travelled between computers ([Nextcloud 566](https://github.com/nextcloud/desktop/issues/566)) | "Changes are waiting" could stay for ever | They are left out on both sides |
| A computer with a wrong clock ([Dropbox](https://help.dropbox.com/sync/files-not-syncing)) | It could have shortened the history the server keeps, or stopped the app from looking for new libraries | A state is never dated before the last one, and waits do not go by the clock |
| New rules about what to leave out counted late ([Syncthing 7096](https://github.com/syncthing/syncthing/issues/7096)) | Up to 6 hours later | At once |
| A folder that cannot be read ([Syncthing 4573](https://github.com/syncthing/syncthing/issues/4573)) | Nothing was lost, but nobody was told which folder holds everything up | "Waiting changes" names it |
| A proxy that wants the Windows sign-in ([ownCloud 704](https://github.com/owncloud/client/issues/704)) | The app could not be used there | It signs in as the browser does. Not checked with a real one |
| A certificate that is not valid looked like a server that is not there | The same | The app says what is wrong. It never offers to go on regardless |
| Drives that Windows refuses were reported as fine ([Nextcloud 4401](https://github.com/nextcloud/desktop/issues/4401)), and trying again and again left dead entries in Explorer ([winrt-api 1130](https://github.com/MicrosoftDocs/winrt-api/issues/1130)) | Both | The Drives page says so, and it is tried every 5 minutes. Not checked: the test Windows never refuses for good |
| A disk shown as a folder of another disk is judged by the wrong one ([Nextcloud 9434](https://github.com/nextcloud/desktop/issues/9434) is about disk formats) | A folder on it could be chosen and then not work | The disk the folder is really on is asked. Not checked: the test Windows has one disk |
| A new version of a file loses its encryption and rights ([Microsoft on ReplaceFile](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-replacefilew)) | The same | Both are carried over |
| Programs that read everything download everything ([Nextcloud 11402](https://github.com/nextcloud/desktop/issues/11402)) | The same, down to 100 MB of free space, and nothing said which program it was | The log names the program, and downloads leave 1 GB free |
| Databases, mail archives, virtual disks and notebooks were copied while a program wrote to them | A copy that is of no use | They are sent only once they are closed. Two computers that both use one still get second copies |
| A shared Desktop shows one computer's shortcuts to programs on the others | The same | They stay on the computer they are on, unless the settings say otherwise |
| Most of a small folder was deleted without a question | Up to 500 files, whatever share of the folder that was | More than half of a synced folder, and at least 20 files, asks too |
| Metered connections were used like any other | The same | Syncing waits, unless the settings allow it. Battery saver still changes nothing |
| Two programs synced one folder and undid each other's changes | Only OneDrive and the official program were recognised | The app also recognises Syncthing, Nextcloud, ownCloud and Dropbox, and warns |
| Someone renames the drive's folder ([OtherSync 10](https://github.com/otherworld-dev/OtherSync/issues/10)) | Windows refuses that while the app runs. While it was closed, a new empty folder was made, and what was not sent stayed in the renamed one, unmentioned | The folder is found by the disk's own number for it and gets its name back |
| The power fails just after a download was put in place ([Syncthing](https://docs.syncthing.net/advanced/folder-disable-fsync.html)) | With the folder on another disk than what the app remembers, the file could look deleted | The new name is written down on the disk before it is remembered. This took 0.4 ms for each file on the test Windows |

## Tried here, and not found

Each of these is a check now, so that a later Windows cannot bring it in unnoticed. They ran on Windows 11 25H2 with the updates of March 2026 and with those of December 2026 (26200.10248).

| What went wrong elsewhere | Check |
| --- | --- |
| Since the updates of November 2026, files that get larger on the server arrive damaged in another program ([Autodesk's, as Microsoft lists it](https://www.bleepingcomputer.com/news/microsoft/microsoft-november-windows-11-updates-break-autodesk-cloud-sync/)) | Windows: "a file that grows on the server arrives whole", for 28 files of 0 bytes to 45 MB that are here in part, whole, not at all or always |
| In folders that Windows compresses, files arrive full of zeros ([one developer, 2021](https://learn.microsoft.com/en-us/answers/questions/278428/cfapi-cfexecute()-data-transfer-in-reacting-to-fet)) | Windows: "files in compressed and encrypted folders arrive whole" |
| A file whose space was freed once is freed again after each use ([cloudreve 66](https://github.com/cloudreve/desktop/issues/66)) | Windows: "a file whose space was freed stays once it is opened again" |
| New files in very deep folders never appear ([Internxt 2.6.6](https://github.com/internxt/drive-desktop/releases)) | Windows: "awkward files arrive as they are" |

## Known, and left as it is for now

| What | Why, or what it waits for |
| --- | --- |
| A file that a program saves all the time makes a new version each time | Decided: every save is sent, so that the server is never far behind |
| Deletions from the server do not go to the recycle bin | Decided: they are deleted here at once. The server's trash has them, and very large deletions ask first |
| A folder around a synced one cannot be renamed while the app runs. Windows refuses it, because the app watches the inner one | The person is told by Windows, and nothing is lost. The synced folder itself can be renamed, and the app then asks |
| A long download into a synced folder starts again after a restart of the app | Slow, not harmful |
| A disk is put back from an image while what the app remembers is on another disk | See [data-safety.md](data-safety.md), "Known and accepted" |
| Windows' protection against ransomware can refuse downloads into Documents | It is off unless someone turned it on. The file counts as waiting, but the reason is not named |
| What the app remembers is thrown away when an update changes its form. Older files then become second copies | Fine before the first release. From then on such a change has to convert it |
| `CfUpdatePlaceholder` damaged another program's memory on Windows 11 24H2 ([Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/2120335/heap-corruption-after-using-cfupdateplaceholder)) | Never seen here in any run. To look at first if the app ever ends for no reason |

# The official programs: what they do, and what went wrong with them

Scope: what Seafile's two Windows programs offer that this app does or does not have yet, and which of their known faults this app avoids.
Read it when choosing what to build next, and before building something the official programs already have: the fault they had with it is probably listed here.

It comes from their changelogs, their settings and menus, the names and ideas of their tests, about 250 reports on GitHub and 30 forum threads, read in December 2026. Their code was read only to learn how they behave; none of it is used here. A report is one person's account and not proof, and the German forum was not read. "SeaDrive" is the drive in Explorer, "the sync client" the one for ordinary folders.

## Locking files

This is where people had the most trouble with the official programs.

| What went wrong there | Here |
| --- | --- |
| A document counts as open for as long as Office's hidden `~$` file lies beside it. After a crash it [stayed locked for up to 12 hours](https://forum.seafile.com/t/9902) | The small file is only the first hint. The app also looks whether a program has the document open, and ends the lock when none has |
| The lock ended before the last changes were on the server, so the next person opened the old version | The lock ends only once the last changes are there |
| Changing a file that someone else locked was [silently never sent](https://github.com/haiwen/seafile/issues/1449) | It opens read-only. A change made all the same waits, and is sent once the lock ends, or kept as a second version |
| One refused file held up the whole library | The others are saved without it |
| Only DOCX, XLSX and PPTX were [locked dependably](https://forum.seafile.com/t/15279) | Every document counts for which Microsoft Office, LibreOffice or WPS makes its small file, whatever its ending |
| "File is locked" notices all day long | No notices. The app shows it only where someone looks |
| A setting to sync the `~$` files did more harm than good | They are never sent, and there is no setting |
| Newer locks showed up late | Asked every 30 seconds. See "push connection" below |

Not locked by itself: drawings and layouts in AutoCAD and InDesign, and Access databases. Their marker files are recognised and stay on the PC, but do not lock anything yet. Locking by hand works for every file.

## Faults this app avoids

Those that can lose a file are also in [data-safety.md](data-safety.md), with the check for each.

| What went wrong there | Here |
| --- | --- |
| [Uninstalling OneDrive](https://github.com/haiwen/seafile-client/issues/1339) removed the drive from Windows, and thousands of files were deleted on the server | A drive that Windows no longer has sends no deletions. It is set up again |
| [Trouble with the server's database](https://github.com/haiwen/seafile-client/issues/1315) was taken for "library deleted" | Nothing is concluded from an error. A library has to be reported gone for a minute, and never all of them at once |
| An [interrupted first download](https://forum.seafile.com/t/4863) was taken for deletions | What was not listed or downloaded completely never counts as deleted |
| ["Free up space"](https://github.com/haiwen/seafile-client/issues/1446) dropped files that were not sent yet | Windows refuses it for those files |
| [A burst of changes](https://github.com/haiwen/seafile/issues/3137) overflowed Windows' list of changes, and two thirds of the files were never sent | The library is then looked through as a whole |
| [Two edits in one second](https://github.com/haiwen/seafile/issues/3126) with the same size: the second was missed | Windows' own change number is compared too |
| [The same contents](https://github.com/haiwen/seafile-client/issues/860) counted as a conflict, because the website cuts files differently | Contents are compared, whichever way they were cut |
| Programs that [save by deleting and creating again](https://github.com/haiwen/seafile-client/issues/247) lost their file on the server | It counts as a change to the same file |
| [Read-only files](https://github.com/haiwen/seafile/issues/3068) could never be deleted | The mark is taken off first |
| [My Music, My Pictures and My Videos](https://github.com/haiwen/seafile-client/issues/1645) in Documents gave errors that never ended, and [links to their own parent](https://github.com/haiwen/seafile-client/issues/1430) used up all memory | Links are never followed, sent or reported |
| The error sign [stayed after the server was back](https://forum.seafile.com/t/24813) until the list of errors was opened | What is shown describes the present, so nothing has to be cleared |
| A server that answered 500 counted as a sync error, 502 as a network error | Both are quiet and end by themselves |
| Read-only libraries took changes that went nowhere | Windows refuses the change in Explorer |
| Names that differ [only in capitals](https://github.com/haiwen/seafile/issues/1917), and [libraries](https://github.com/haiwen/seafile/issues/3076) that do, got mixed up | Each keeps its own place, and what cannot be shown is listed as hidden |
| A server folder called [`..`](https://github.com/haiwen/seafile-client/issues/1274) was written outside the synced folder | Such names are never created |
| Files still being written gave [an error every two seconds](https://github.com/haiwen/seafile-client/issues/1268) | The app waits until they stay the same |
| Changing [only a date](https://github.com/haiwen/seafile/issues/2775) left the file "syncing" for ever | The date is sent without the contents |
| The extension [crashed or slowed Explorer](https://github.com/haiwen/seafile-client/issues/628) | The menu's commands run in the app, not in Explorer. Status icons are Windows' own, not from its short list of overlays |
| Changing [Windows' language](https://github.com/haiwen/seafile-client/issues/1567) made a second set of folders | Libraries are found by their ID. Only the labels of "Shared with me" and "Shared with all" depend on the language, and **this has to be checked when other languages are added** |

## Not settled yet

Known from the official programs and not tried here, or not solved.

| What | Where it stands |
| --- | --- |
| [Windows' Storage Sense](https://forum.seafile.com/t/17834) freed space only for OneDrive when Seafile's staff tried it in 2023 | The app allows it. Whether Windows does it takes weeks to see |
| [Deleting hangs for minutes](https://forum.seafile.com/t/25353) after looking at a picture in Microsoft Photos | Not tried |
| Virus scanners that hold new files for a moment | The app tries again. Not tried with any particular scanner |
| Saving in AutoCAD, Visio, Lightroom and other programs with ways of their own | Saving by swapping files is checked. The programs themselves are not |
| Above the server's [limit of files in a library](https://github.com/haiwen/seafile-client/issues/1681), deleting on the PC does not help | The app shows that something is wrong, not what |
| A [writable folder inside a read-only library](https://github.com/haiwen/seafile/issues/2923) | The whole library is read-only here too |
| Renaming a document on the website [while it is edited there](https://github.com/haiwen/seafile/issues/2702) loses the edits | A fault of the server that no app can prevent |

## What they have and this app does not

"Most wanted" means that their users ask for it, whether they have it or not.

| Feature | Who has it | Suggestion |
| --- | --- | --- |
| Share links from Explorer's menu | both | **Next.** Already agreed |
| Syncing ordinary folders | sync client | **Next.** Already agreed |
| Pictures' thumbnails without downloading them | SeaDrive | Soon: folders of photos are hard to use without |
| A list of what is waiting to be sent, and why | neither, most wanted | Soon: it belongs with "is my file safe yet?" |
| Pause | sync client, most wanted for SeaDrive | Soon: small |
| Files and folders to leave out, such as `node_modules` | sync client, with `seafile-ignore.txt` in the library. Most wanted for SeaDrive | With synced folders. Read the same file, so that both programs leave out the same |
| Older versions of a file from Explorer's menu | both, by opening the website | With share links: small |
| Who has locked a file | sync client | In Explorer's Status column |
| Push connection: news from the server at once instead of every 30 seconds | both, when the server offers it | Later: also makes locks show up at once |
| Search on the server | both, on Professional servers | Later |
| Speed limits | both | Later, if someone needs it |
| Links from the website that open a file here (`seafile://`) | both | Later. Any web page can send one, so each has to be checked strictly |
| Encrypted libraries | both | Later. Already agreed |
| Signing in through the browser (single sign-on) | both | Before others use the app: many organisations sign in no other way |
| A server with a certificate that Windows does not trust | both, by turning the check off | Not planned: install the certificate in Windows instead |
| A proxy of its own | both | Not planned: Windows' proxy setting is used |
| Deleting everything on a lost PC from the server | both | To decide: it deletes files because a server says so |
| Settings made by an administrator | both | When an organisation asks |
| Browsing files without syncing them | sync client | Not needed: the drives do this |
| A limit on the space that opened files use | SeaDrive | Not planned: Windows frees space itself, if Storage Sense turns out to work |

## Their tests

SeaDrive's tests are not public. The sync client's cover mostly two computers changing the same library, with a real server. Comparing theirs with ours gave 36 gaps, among them changes in the middle of a round, trouble at every single request, and what stays behind when a drive is taken away. Each that could lose a file has a check of its own now.

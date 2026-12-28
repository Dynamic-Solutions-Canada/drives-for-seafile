# Talking to a Seafile server

Scope: the requests this app sends and the formats it reads. It is written from the server's published API documentation and from watching a test server's answers.
Governs: `SeafileSync/Web/`, `SeafileSync/Protocol/`, `SeafileSync/Objects/`, `SeafileSync/Contents/`. Change it together with them.

Seafile's own sync code is under the GPL and this app is not. Read that code to understand the protocol if you must, and never copy or translate it.

## Account requests

These use the header `Authorization: Token <token>`, except the first two.

| Request | Used for |
| --- | --- |
| `GET api2/server-info/` | Checking that an address leads to a Seafile server, before a password is sent to it |
| `POST api2/auth-token/` | Signing in. Sends the name, password and this computer's ID and name, so the sign-in is listed on the server and can be ended there |
| `GET api2/account/info/` | The person's name |
| `GET api2/repos/` | Every library the account can open: its own, its groups', and those shared with it or with everyone. For one that a person shared, `owner_name` and `owner_contact_email` say who. For one that a department shared, `group_name` does |
| `GET api/v2.1/departments/` | Which of the groups are departments. Servers without this request have none |
| `GET api2/repo-tokens/?repos=<id>` | A token for one library's sync requests |
| `POST api2/repos/` with `name` | Making a new library. The answer has its ID as `repo_id` |
| `POST api2/logout-device/` | Signing out, which also ends the library tokens |
| `GET api2/repos/<id>/dir/?p=/<path>&t=d` | The folders in a folder, for choosing one to sync with. Each has a `type` and a `name`. Without `&t=d` files are listed too |
| `POST api2/repos/<id>/dir/?p=/<path>` with `operation=mkdir` | Making a folder. When the name is taken the server makes one with another name and does not say so, so look first |
| `GET api/v2.1/share-links/?repo_id=<id>&path=/<path>` | The links to share that this account made for an item, with their password and end |
| `POST api/v2.1/share-links/` with `repo_id`, `path`, and `password` and `expire_days` if wanted | Making one |
| `DELETE api/v2.1/share-links/<token>/` | Ending one. Doing it twice does no harm |
| `GET api2/repos/<id>/thumbnail/?p=/<path>&size=<pixels>` | A small picture of a file, mostly as JPEG |
| `POST api2/client-login/` | A token that signs a browser in once, as `/client-login/?token=<token>&next=<page>` |

- A wrong name or password is answered with 400, not 401.
- When the account needs an authenticator code, the answer has the header `X-Seafile-OTP: required`. The same request is sent again with the code in a header of that name. A wrong code gets the same answer as a missing one.
- A sign-in ended on the server is answered with 401 from then on.
- A server may send visitors on to another address. The app follows that for `api2/server-info/` only, five times at most and never from https to http, and then uses the address it ended at. No other request is sent on, because it carries a password or token.
- Signing in twice from one computer gives one sign-in: the server knows it by the computer's ID.
- In the requests for share links a folder's path ends in a slash, and a whole library is `/`. Without the slash the server looks for a file.
- There can be one link for each item. Asking for a second is refused with 400, also when the first has expired. For 400 the server gives the reason in `error_msg`, in words that are fit for the person, such as "Password is too short."
- A link that was ended still answers with 200: the page says that it does not exist.
- A file of which the server makes no picture, a damaged one and a missing one all get 400.
- A file's page is `/lib/<library>/file/<path>`, a folder's `/library/<library>/-/<path>/`, and a file's older versions are at `/repo/file_revisions/<library>/?p=/<path>`.

## Library requests

These are under `seafhttp/repo/<library>/` and use the header `Seafile-Repo-Token`.

| Request | Used for |
| --- | --- |
| `POST seafhttp/repo/head-commits-multi/` | Which state each of several libraries is in. Needs no token, and one request covers them all |
| `GET permission-check/?op=download&client_id=&client_name=&client_ver=` | Announcing this computer. `client_id` is 40 hexadecimal digits and `client_ver` has exactly three numbers; anything else is refused with 400. With `op=upload` it also tells whether the account may change the library |
| `GET commit/HEAD` and `GET commit/<id>` | The library's present state, and one state's details |
| `POST pack-fs/` | Folder and file records, by ID. The server stops after about 1 MB, so the rest is asked for again |
| `GET block-map/<file>` | How long each of a file's blocks is |
| `GET block/<id>` | One block |
| `GET quota-check/?delta=<bytes>` | Whether the library's owner has room for that much more |
| `POST check-blocks/`, `POST check-fs/` | Which of these IDs the server does not have yet. Both take and return a JSON list |
| `PUT block/<id>` | Sending one block |
| `POST recv-fs/` | Sending folder and file records, bundled as below |
| `PUT commit/<id>` | Sending a new state |
| `PUT commit/HEAD/?head=<id>` | Making it the library's present state |
| `GET jwt-token` | A token for the messages about this library, as `jwt_token`. It lasts for 72 hours |
| `PUT lock-file?p=/<path>`, `PUT unlock-file?p=/<path>` | Locking a file for everyone else, and ending that |
| `POST seafhttp/repo/locked-files`, `POST seafhttp/repo/folder-perm` | Which files are locked, and which folders have rights of their own, in several libraries at once. The body lists each library with its token |

- A library token that was ended and an account that lost access both get 403. The app asks for a new token once and tries again, which tells them apart.
- Statuses from 440 up are Seafile's own: 443 is no storage space left, 444 a deleted library, 445 a damaged one and 446 missing blocks.
- Some folders may only be looked at on the website (permissions `preview`, `invisible` and `cloud-edit`). `permission-check` with `op=download` then answers 403 with a `reason` and the `unsyncable_path`, and the app leaves the library alone. The server makes an exception for programs that call themselves SeaDrive. This app does not pretend to be one.
- Once an account is full, every save is answered with 443, also one that only renames or deletes.
- 409 while saving means the server cleaned up unused data meanwhile, which may include what was just sent. The whole save starts again.

## Locks and folder rights

Only the Professional edition has them. The others answer 404 to both questions, and are asked again when the app looks for new libraries.

- A lock belongs to an account, not to a computer. Locking a file again does no harm, and does not renew the lock. Unlocking one that is not locked is fine too.
- Locking a file that someone else locked is answered with 403 and "locked by others". So are a missing file and an account that may only read, with other words.
- A lock stays with a file that is renamed or moved, alone or with its folder, and so does a folder's right. Deleting the file ends the lock. The server also ends locks after a time, 12 hours unless set otherwise.
- **The server refuses a whole save** with 403 when anything in it changes the contents of a file that someone else locked, or anything in a folder that may only be read. The message names the file or folder. So the app leaves such changes out beforehand, or one of them would hold up everything else.
- The server does let anyone delete or rename a file that someone else locked. The app does not.
- Both questions can carry `ts`, the time of the server's last answer, to be told only of news. **The app always sends 0,** which asks for everything: the time is in whole seconds, and of two files locked in the same second the server may never tell of the second one.

## Messages about changes

A server can have a notification server, which says what changed over a WebSocket at `/notification`, below the server's address. One without it answers with an error, or with a web page. `GET /notification/ping` answers `{"ret": "pong"}` where there is one.

The app sends `{"type": "subscribe", "content": {"repos": [{"id": "<library>", "jwt_token": "<token>"}]}}` for each library, and the same with `unsubscribe` and no token. The server ends the connection for any other type. It sends:

| `type` | When | In `content` |
| --- | --- | --- |
| `repo-update` | The library has a new state, also when it was only renamed | `repo_id`, `commit_id` |
| `file-lock-changed` | A file was locked or unlocked | `repo_id`, `path`, `change_event`, `lock_user` |
| `folder-perm-changed` | A folder has other rights. Only those are told whose rights they are | `repo_id`, `path`, `perm` and more |
| `comment-update` | Someone wrote a comment. The app passes it over | |
| `jwt-expired` | The token ended, or was never good | `repo_id` |

- The server's answers are up to date by the time a message arrives, the name in `api2/repos/` included.
- After `jwt-expired` the app asks for a new token. When one ends within 5 minutes, it leaves that library alone until the next connection, because such a server takes none.
- The server sends a ping every second and ends the connection when no answer comes for 5 seconds. .NET answers by itself, but only while something reads from the connection.
- Nothing tells of a new library, or of one that was deleted, shared or no longer shared.

## How a library is stored

Everything has an ID, the SHA-1 of its contents in 40 lower-case hexadecimal digits, so contents with the same ID are the same and never change. Forty zeros stand for an empty file or folder, which is not stored.

- **Commit:** one state of the library, as JSON. `root_id` is its top folder and `parent_id` the state before.
- **Folder:** JSON with `type` 3 and `dirents`, a list of names, IDs, modes and dates. The mode says whether an entry is a file or a folder. Anything else, such as a symbolic link, is ignored.
- **File:** JSON with `type` 1, the `size`, and `block_ids` in order.
- **Block:** part of a file. Blocks differ in length, because the server cuts files where their contents suggest it.
- **Bundle** (the answer to `pack-fs`): for each record, its ID as 40 characters, a length as a big-endian 32-bit number, and that many bytes compressed with zlib.

The app checks every record and block against its ID before using it. Libraries in the old format (version 0) and encrypted libraries are not opened.

## Finding out what changed

Two states are compared from their top folders down. Folders with the same ID are the same all the way down and are skipped, so the work depends on how much changed, not on how large the library is.

## Saving changes

In this order, so that the library never refers to something the server does not have:

1. Ask whether the account may change the library, and whether there is room.
2. Cut each new file into blocks of 8 MB, ask which are missing, and send those. The server cuts files from its web page the same way, so unchanged blocks are recognised. Before that, a file whose namesake on the server has the same size is compared with that one's own blocks, because the official programs cut files elsewhere and the same contents then have another ID.
3. Send the records of the new files, and of every folder from the changed ones up to the top. The server does not check records, so a wrong one damages the library.
4. Send the new commit and make it the present state.

A record's ID depends on every byte of it, so records have to be written exactly as the server writes them. `tests/` compares them with records from a real server.

- A folder's entries are sorted by the bytes of their names, **last first**. In another order the server still shows the folder, but comparing states goes wrong.
- A commit's ID is the SHA-1 of the top folder's ID, the computer's ID, the account, the description and the time as a big-endian 64-bit number.
- A new commit takes over every field of the one before it that does not describe that commit alone, because the newest commit also carries the library's settings.

**When someone else saved first,** the server joins the two states itself: it makes a commit with both as parents (`parent_id` and `second_parent_id`) and keeps both versions of a file that changed in both, one named `<name> (SFConflict <account> <time>)<extension>`. So after saving, the app asks for the present state again. It also compares both sides beforehand, which leaves only changes of the same moment to the server.

**When someone brings back a deleted folder on the website,** it has the same ID as before. So a folder that is only partly here must never be remembered under the ID of the whole one, or it passes for complete.

**When several computers save in the same instant,** the server answers some of them with 500 and saves nothing of theirs. Making the same commit the present state again is safe.

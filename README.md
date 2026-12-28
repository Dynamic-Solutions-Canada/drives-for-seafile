<p align="center">
  <img src="assets/generated/icon-256.png" alt="Drives for Seafile" width="120">
</p>

<h1 align="center">Drives for Seafile</h1>

<p align="center">
  Your Seafile libraries as drives in File Explorer, and your folders in sync.
</p>

> [!WARNING]
> **This app is still being tested. Use it at your own risk.** It changes and deletes files on your server as well as on your PC, so a fault in it could lose or damage them. Until now it has been tested almost only with test servers. Keep a separate backup of anything important, and start with a library you can do without. It comes without any warranty, as the [license](LICENSE) says.

Seafile has two Windows programs: one that shows libraries as a drive, and one that keeps folders on the PC in sync. Drives for Seafile is being made to replace both with one app and a tidier layout.

## Features

- **Your own libraries come first:** they are at the top of a drive called Seafile, not in a folder called My Libraries.
- **A drive for each department or group:** turn on the ones you want, such as "Seafile - Family". The rest stay out of the way.
- **What others share is sorted by who shared it:** "Shared with me" in your drive has a folder for each person, so two people's "Documents" are easy to tell apart.
- **Files download when you open them:** a large library appears at once and takes no space. Mark a file or folder "Always keep on this device" to have it offline.
- **Changes go both ways:** save, rename, move or delete in Explorer, and the server follows within seconds. What others change shows up here just as fast if the server has Seafile's notification server, and within half a minute otherwise. A file changed in two places is kept twice, and deleting very many files at once waits for your answer.
- **Sync the folders you already have:** Documents, Desktop, Pictures, or any other folder on the PC, each with a library or a folder of your choice. They stay where they are, and several PCs can share them.
- **Nobody works in the same document at once:** opening a Word, Excel or PowerPoint file locks it for everyone else until you close it and your changes are on the server. Lock and unlock any file from its menu in Explorer. This needs a server with Seafile Professional.
- **Share from Explorer:** right-click a file, folder or library for a link that anyone can open, with a password or an end date if you like. Older versions and the page on the website are in the same menu.
- **See your photos before downloading them:** Explorer shows pictures of files that are only online.
- **Know what is safe:** a list shows every change that hasn't reached the server yet, and why. Pause syncing for a while when you need the connection for something else.
- **A new folder is a new library:** make one at the top of the Seafile drive.
- **You decide where it is and what stays:** keep the drives on another disk, and choose what happens to downloaded files before you uninstall. Files that never reached the server always stay.
- **Several accounts:** each with its own drives.
- **Tells you what is wrong:** the tray icon shows when files are uploading or downloading, and when a server can't be reached or wants you to sign in again.

[ARCHITECTURE.md](ARCHITECTURE.md) has the plan.

## Get it

The app is not in the Microsoft Store yet, and there is no download. The [development guide](docs/development.md) says how to build and install it. It needs:

- Windows 11 on x64 or ARM64
- An account on a Seafile server. It is tested with Seafile Professional 13

Encrypted libraries, and libraries last changed by Seafile programs from before 2014, are not shown yet.

## Privacy

Drives for Seafile talks to the servers you sign in to. "Check for updates" asks GitHub, only when you press it, and "Our other apps" loads its list when you open it. It collects no telemetry or crash reports.

## Developers

See the [development guide](docs/development.md) and [ARCHITECTURE.md](ARCHITECTURE.md).

## License

[PolyForm Noncommercial 1.0.0](LICENSE). Seafile is a trademark of its owner. This app is not made or endorsed by them.

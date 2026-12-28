> **Scope:** Building, checking and trying Drives for Seafile.
> **Governs:** `Directory.Build.props`, `package.json`, `windows-build.json`, `.github/**`, `release-notes/**`, `DrivesForSeafileMSIX/**`, `tests/**`, `live-tests/**`

# Drives for Seafile development

## Prerequisites

- Linux, with this repository and its submodules: clone with `--recurse-submodules`, or run `git submodule update --init`.
- [lefthook](https://lefthook.dev) for the git hooks: run `lefthook install` once after cloning.
- Node.js (22.12 or later, below 25) for the `npm run` commands, and Python 3.
- Docker, for the .NET SDK when the one in `global.json` is not installed, and for the throwaway Seafile server.
- The [shared Windows build tools](https://github.com/Dynamic-Solutions-Canada/windows-build-tools), which build and test on Windows from Linux.

## Commands

| Command | What it does | What it proves |
| --- | --- | --- |
| `npm test` | Runs the checks in `tests/` | The formats, names, syncing both ways and what is remembered are right, against made-up data. Part of it is a search: thousands of random changes on both sides, with files in use, crashes, lost connections and someone who works on meanwhile, after which nothing may be lost and both sides must be the same |
| `npm run test:live` | Starts a throwaway Seafile server and runs `live-tests/SeafileSync.Live.Tests` | The same code works with a real server |
| `npm run test:live:windows` | Runs `live-tests/CloudDrives.Live.Tests` in a throwaway Windows VM session against that server | Drives and synced folders work in real Windows: listing, reading, changing, the recycle bin, open files, offline, restart, uninstall. Not what the app's windows look like |
| `npm run verify:desktop` | Debug compile on Windows | The app compiles, XAML included |
| `npm run package:desktop:dev` | Signed package with the development identity | It packages. Not that it installs or runs |
| `npm run install:desktop` | Builds that package, installs it on the PC and starts it | It installs and starts |
| `npm run validate` | Formatting, notices, kit tag, gitignore, icons and texts, then `npm test` | The Linux side is in order |
| `npm run format`, `npm run icons` | Rewrite formatting, and the icons from `assets/brand/` | |

Before finishing a change, run `npm run validate`. Run `verify:desktop` when the app or `CloudDrives` changed, and the live test for the part you touched.

The two live tests share one server and one of them removes the other's people, so run them one after the other.

After a change to `SeafileSync/Sync/`, search longer than `npm test` does. These variables control it. `TEST_ONLY` and `SYNC_TEST_FIRST` also work for `test:live`:

| Variable | Meaning |
| --- | --- |
| `SYNC_TEST_LIBRARIES` | How many random libraries to try |
| `SYNC_TEST_FIRST` | The number of the first one. The same number always makes the same changes, so a failure can be repeated with that number and one library |
| `TEST_ONLY` | Runs only the scenarios with this in their name. Several parts have a `\|` between them |
| `TEST_PART` | `1/4` runs every fourth scenario, starting with the first, so that four runs side by side cover them all |
| `TEST_LIMIT_SECONDS` | How long one scenario may take |

For `test:live:windows` the same choice is `CLOUD_DRIVES_TEST_ONLY`. It first runs the checks for ordinary folders from `tests/` with the real disk, four parts side by side. After that come eight groups: `DiskScenarios` for what the app does to single files, `FolderScenarios` for synced folders, `DriveScenarios` for everyday use, `EditingScenarios` for changes, `LockScenarios` for locks and folder rights, `ExplorerScenarios` for pictures, menu commands, pausing and the list of unsent files, and `SafetyScenarios` for everything that could lose a file, such as the app being ended, a server in trouble or a full disk, and `FaultScenarios` for what went wrong in other programs ([known-faults.md](known-faults.md)). [data-safety.md](data-safety.md) says which check proves what.

## The throwaway server

`live-tests/seafile-server/server.sh up` starts Seafile Professional on this machine only, with passwords made up on first start. `server.sh down` deletes it with everything in it. It is left running for the next run, so end a day of testing with that. A server without a licence allows three people, so tests remove those they add.

Its notification server is behind the same address, as in a real deployment: Caddy sends `/notification` there and everything else to Seafile (`live-tests/seafile-server/Caddyfile`).

**Never point a test at a server that holds anything real.**

## Trying the app by hand

Install the development package in a throwaway session of the test VM, as `live-tests/run-windows.sh` does, and check:

- The first start invites you to add an account. A wrong address, a wrong password and a missing code each say so, and nothing typed is lost.
- The main drive appears in Explorer within a few seconds, and files saved, renamed or deleted in it show up on the server's web page.
- Deleting a folder with more than 500 files makes the tray icon and the Drives page ask. Both answers work.
- The menu of a file, under "Show more options" as well, offers "Lock for others", then "Unlock". For a file that someone else locked it says so and cannot be chosen. After Exit it offers neither, and the app does not start.
- "Share link…" opens a window in front of Explorer. The link works in a private browser window, and no longer after "Stop sharing". "Older versions" and "View on website" open the browser signed in.
- A folder of photos shows pictures, and the files stay online.
- Opening a large online file, and copying one into a drive, puts an arrow down or up into the tray icon. The popup and the icon's text say how many files are on their way.
- A double click on the tray icon opens the settings window, and leaves no popup behind.
- Pausing from the tray menu changes the icon and its text. "Waiting changes" lists a file saved meanwhile, and is empty again after resuming.
- With the connection marked as metered in Windows' settings, the tray and the Drives page say that syncing waits. The button there and the switch under Settings, Syncing, let it go on.
- Adding a folder that has a `.stfolder` in it warns that Syncthing already syncs it. Both answers work.
- "Synced folders" suggests Documents and the others. Syncing one makes a library of that name, and a folder in another library can be chosen or made. A folder in OneDrive or `C:\Windows` is refused with the reason.
- Renaming a synced folder makes its row say that it is missing, and renaming it back clears that. Emptying one asks before the server is emptied.
- Turning a department on and off adds and removes its drive.
- Open, on the page and in the tray popup, opens the drive under its own name.
- With the server stopped, the page and tray say so, and opened files still open. Starting it again, or Try again, brings it back.
- With the sign-in ended on the server's web page, the app asks to sign in again, and the drives stay.
- Exit, restart and an update keep the drives. Signing out takes them away.

## Releasing

The [release skill](../.agents/skills/release/SKILL.md) has the whole procedure. In short: approved notes in `release-notes/<version>.md`, one commit with the version and the notes, a tag `v<version>`, and CI creates a GitHub release with the notes and no download.

`ci.yml` runs `npm run validate` for every push to `main` and every pull request, and compiles the app on Windows when something it is built from changed. `build-msix.yml` does the same for a tag and proves that the package can be built. Neither runs the live tests, which need the throwaway server and the test VM. `codeql.yml` looks for security faults in the code and the workflows, for every push to `main`, every pull request and once a week. It leaves out the kits in `external/`, which are scanned in their own repositories.

## Version and package

`<Version>` in `Directory.Build.props` is the only version. `windows-build.json` configures the kit's packaging script. The manifest has a development identity until the name is reserved in the Store.

These can never change once people have the app, because Windows or saved data knows it by them: the values at the top of `MainWindow.xaml.cs`, the data folder and startup task names, the start of the drives' IDs and the provider ID in `CloudDrives/SyncRoots.cs`, and the entropy in `AccountStore.cs`.

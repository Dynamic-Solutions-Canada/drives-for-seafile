# Live tests

These run against a real, throwaway Seafile Professional 13 server in Docker.

- `npm run test:live` checks `SeafileSync` on Linux: signing in, listing libraries and departments, reading and saving files, noticing changes, and syncing both ways.
- `npm run test:live:windows` checks `CloudDrives` in a throwaway session of the Windows test VM: the drives in Explorer, listing and reading, changes made on either side, how Office saves, open files, large deletions, the recycle bin, libraries that may only be read, keeping files on the device, turning drives on and off, offline, restart, and what is left after uninstalling. Before that it runs the checks for ordinary folders from `tests/` with the real disk. Synced folders are checked with the server too. It takes about a quarter of an hour, a third of it starting and ending the VM. `live-tests/run-windows.sh` says how to repeat it in a session that is already open, and how to run some of the scenarios.
- `live-tests/seafile-server/server.sh down` stops the server and deletes everything it held.

They do not check the app's own windows; `docs/development.md` lists what to look at by hand.

These are apart from `tests/` because `npm test` has to stay quick and run anywhere, and these need Docker, a download of about 2 GB and a VM. They fail when there is no server; they never skip. Each run makes libraries of its own. Run one at a time: the server allows three people without a licence, and each run removes those left by others. Never point them at a server that holds anything real.

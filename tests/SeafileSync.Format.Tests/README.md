# SeafileSync.Format.Tests

Checks everything in `SeafileSync` that needs no server: reading the stored folder, file and commit formats (against records captured from a real Seafile 13 server), sorting libraries into drives, naming their folders, leaving out what Windows cannot show, working out what changed between two states of a library, and sharing downloaded blocks.

Run it with `npm test`. The tests that need a server are in `live-tests/`.

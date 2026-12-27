---
name: release
description: Cut a Drives for Seafile release. Write and approve the notes, bump the version, tag, and push so CI checks it and creates the GitHub release, then install it on the maintainer's PC when asked. Use only when the user asks to release. Do not use for development builds or test installs.
---

# Cut a release

Goal: a tagged version whose GitHub release has only notes, tested on Windows before the tag. The app is not in the Microsoft Store yet, so nothing is submitted there.

1. **Clean start.** Stop if the working tree has changes that are not part of this release, or if `HEAD` is not `origin/main` after `git fetch`. Run `scripts/check-newest-kits.mjs` from the [app standards](https://github.com/Dynamic-Solutions-Canada/app-standards) on this repo, and stop while a shared kit is behind (KIT-6).
2. **Gate.** Run `npm run validate`, `npm run test:live`, `npm run package:desktop:dev`, and then `npm run test:live:windows` in a fresh session of the test VM. The two live tests share one server, so never run them at the same time. Stop on any failure. A result counts only if nothing that is built from changed since.
3. **Choose the version and write the notes.** Three parts, never reused. Write `release-notes/X.Y.Z.md`: lines for users only, with no heading and no AI disclosure, because CI adds both, and at most 1,500 characters. Show the exact text and wait for approval before touching a version file.
4. **Bump and commit together (REL-2).** Set `<Version>` in `Directory.Build.props`. If what `StateDatabase` remembers changed its version, make sure the old one is converted: people have it from 0.1.0 on. Commit the version and the notes as `Bump version to vX.Y.Z`.
5. **Tag and push together.** `git tag -a vX.Y.Z -m "vX.Y.Z: <summary>"`, then `git push origin main vX.Y.Z`.
6. **Watch `ci.yml` and `build-msix.yml` to the end.** The second builds x64 and ARM64 to prove that they package, and creates the release from the notes. Never attach a package, also not as an Actions artifact.
7. **Install, only when asked.** Agree on the moment first. `npm run install:desktop` builds the tagged commit with the development identity and installs it. Its data goes through every update, but not into the later Store version, which Windows takes for another app: that one needs a sign-out here first.
8. **Look at what was installed.** It starts, shows the version, and logs no error. Never sign in for the user, and never read their libraries.

Before the first Store release, this procedure needs the Store's steps, the other languages (LOC-3), the website and privacy pages, and an entry in the promo catalog. ImmichDrive's `release` skill has them.

Report: the version and tag, both workflow results with links, what was installed where, and anything the user still has to check.

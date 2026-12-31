# GMod Replay (public edition)

GMod Replay plays back Garry's Mod recordings (`.dem` files) made on the PERPHeads
server, so you can watch what happened from any angle.
This is the public edition. It needs no account and has no sign-in.

## Install

Download the latest `GModReplay-Public-Setup-<version>-win-x64.exe` from
[Releases](https://github.com/JoeyMarrey29/gmod-replay-public/releases) and run it.
The viewer checks this page for a new version each time it starts, and asks before
installing one.

You need Windows 10 or 11 (64-bit), a graphics card that supports DirectX 12, and
Garry's Mod installed through Steam with the PERPHeads content downloaded.

The installer is not yet signed by a publisher, so Windows SmartScreen may warn about
it. `SHA256SUMS-Public-<version>.txt` on the release lists the installer's SHA256.

## Watching a recording

Start GMod Replay, pick a recording and press **Watch**. Inside a recording, **Tab**
opens the playback bar, **Esc** the menu and settings, and **F1** the list of keys.
The guide in the Start menu has the rest.

A recording can be opened once it is 15 minutes old, counted from when it finished
recording. This stops a recording being used to cheat in a situation that is still
going on. Copying, moving or renaming the file does not change it. Until then the
list shows how many minutes are left.

## What is in this repository

- The installers, on the [Releases](https://github.com/JoeyMarrey29/gmod-replay-public/releases) page.
- `releases-public/`: the notes for the current version.
- `gmod-demo-parser-app/`: the source of `gmoddem`, the program inside the installer
  that reads recordings. It is a modified version of
  [gmod-demo-parser](https://github.com/mgsmeris/gmod-demo-parser) and is licensed
  under GPL-3.0; see its `README.md` for what was changed and how to build it. The
  same source is in every installer (`source\gmoddem-source.zip`) and on each
  release as `gmoddem-source-<version>.zip`.
- `THIRD-PARTY-NOTICES.txt`: the other software the viewer and the parser include,
  and their licences. The installer puts the licence texts in its `licenses` folder.

The viewer itself is not open source. It runs `gmoddem` as a separate program.

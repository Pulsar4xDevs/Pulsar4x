Pulsar4X alpha - how to run
===========================

Unzip the whole folder somewhere you can write to, then start the game. You do not need to install .NET.

  Windows (win-x64)    double-click Pulsar4X.Client.Host.exe
                       Needs Windows 10 or later. No Visual C++ redistributable is required.
  Linux (linux-x64)    ./Pulsar4X.Client.Host        (needs a desktop session and the usual graphics/audio libraries)
  macOS (osx-arm64 for Apple silicon, osx-x64 for Intel)
                       ./Pulsar4X.Client.Host
                       This build is not signed or notarised, so macOS may block it the first time. Clear the
                       quarantine flag once:   xattr -dr com.apple.quarantine <the unzipped folder>
                       or right-click the program in Finder, choose Open, and confirm.
                       More on this, and on rebuilding the native libraries, is in the source repository at
                       Pulsar4X/docs/native-deps.md (https://github.com/Pulsar4xDevs/Pulsar4x).

Saves, settings and logs go in your user data folder, not in this folder. The game's data (mods) is the Data folder
next to the program; do not move it.

The window uses the Pulsar4X logo (on Windows the program file does too). The Linux zip includes pulsar4x.desktop
if you want a menu entry; give Exec, Icon and Path absolute paths to this folder if your desktop needs them.

Command line: --version prints the version and exits; --data <folder> uses another mods folder; --resources <folder>
uses another resources folder.

Licences: Pulsar4X is GPL-3.0-or-later (LICENSE, COPYING). Bundled libraries keep their own licences, listed in
THIRD-PARTY-NOTICES.md with the texts in LICENSES/. OrbitalMath (LGPL-3.0-or-later with the linking exception) is the
separate file Pulsar4X.Orbital.dll and may be replaced with your own build. Source: https://github.com/Pulsar4xDevs/Pulsar4x

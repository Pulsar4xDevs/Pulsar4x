# Pulsar4x

[![Discord](https://img.shields.io/discord/597360950517039117)](https://discord.gg/3uwCQSn)

## Overview

Pulsar4x is a fan-made 4X space simulation game developed in C#, inspired by Aurora (created by Steve Walmsley). The project aims to create a user-friendly and optimized experience while providing a flexible, moddable aurora-like engine.

## Features

- Detailed space simulation
- Complex economic and military systems
- Procedurally generated galaxies
- Extensive modding capabilities
- Cross-platform compatibility

## Getting Started

### Prerequisites

- .NET 8.0 SDK or higher
- Visual Studio 2022, VS Code, or Rider (recommended)

### Installation

1. Clone the repository:
   ```
   git clone https://github.com/Pulsar4xDevs/Pulsar4x.git && cd Pulsar4x
   ```
2. Checkout the development branch:
   ```
   git checkout DevBranch
   ```
3. Build the solution (`cd Pulsar4X && dotnet build`, or build in Rider / Visual Studio), following our [Compilation Guide](https://github.com/Pulsar4xDevs/Pulsar4x/wiki/Compilation). Nothing else needs fetching: OrbitalMath lives in its own repository, https://github.com/Pulsar4xDevs/OrbitalMath, and the first build clones it into `Pulsar4X/external/OrbitalMath` (so it needs `git` on the PATH and network access once).

#### OrbitalMath and the build

The build keeps `Pulsar4X/external/OrbitalMath` on the **latest `main`** of OrbitalMath: a missing folder is cloned (shallow), an existing clone gets a quiet `git pull --ff-only` at most every 5 minutes. If the pull fails (offline, bad remote, local edits, a detached HEAD) the build only prints a warning and uses what is there. Only a missing folder that cannot be cloned stops the build, with a message saying what to do. As this follows `main`, two builds on different days can use different OrbitalMath code.

| Option | Effect |
|---|---|
| `-p:OrbitalMathAutoUpdate=false` | Never pull. A missing folder is still cloned (the build cannot work without it). |
| `-p:ExternalGitUpdateIntervalSeconds=0` | Pull at every project of every build instead of every 5 minutes (or set any number of seconds). Shared by all libraries fetched this way. |
| `-p:OrbitalMathPath=/abs/path/to/OrbitalMath` | Use your own checkout of OrbitalMath. Nothing is cloned or pulled there, and the build fails if the folder has no `Pulsar4X.Orbital.csproj`. |

Set them on the command line or as environment variables. Design-time builds in the IDE never fetch; the first real build or restore does. If you used the old submodule, run `git -C Pulsar4X/external/OrbitalMath checkout main` once (or delete the folder), because a detached checkout cannot be pulled. The same mechanism (`Pulsar4X/build/ExternalGit.targets`, one `ExternalGitDependency` entry in `Pulsar4X/Directory.Build.props` per library, with `<Lib>Path` and `<Lib>AutoUpdate` options) is meant for any other library kept in its own repository. OrbitalMath is not part of `Pulsar4X.sln`; to work on it in an IDE, open its own repository (or use `OrbitalMathPath` to build against that checkout).

ImGui.NET, SDL3-CS and the native ImGui and SDL3 libraries are checked in under `Pulsar4X/Pulsar4X.Client/Libs` (the managed DLLs at the top level, natives in `linux-x64` and `win-x64`), so a normal build needs nothing else. The Linux natives are rebuilt by hand, only when a maintainer is deliberately updating ImGui or SDL3, with the Docker scripts in `Pulsar4X/Dependancies` (`Imgui_LinuxDeps/Build-Imgui.sh`, `Pulsar4x-SDL3_LinuxDeps/Build-SDL3.sh`), which run inside the Steam Runtime sniper SDK so the libraries keep a glibc 2.29 floor (public NuGet natives need 2.38 and break Ubuntu 22.04 / Debian 12). Pins and the maintainer steps are in `Pulsar4X/Dependancies/versions.sh` and [Pulsar4X/docs/native-deps.md](Pulsar4X/docs/native-deps.md). Windows has a Linux cross-build script (`Windows_NativeDeps/Build-Windows.sh`); macOS has a script for a Mac (`macOS_NativeDeps/Build-macOS.sh`) but `Libs/osx-arm64` and `Libs/osx-x64` hold only a README until it is run.

#### Release builds

`python3 tools/release.py` publishes the client self-contained for Windows, Linux and macOS and zips each (`dist/Pulsar4X-<version>-<rid>.zip`); players unzip and run, with no .NET install. How to cut an alpha, the GitHub Actions workflow and the macOS notes are in [Pulsar4X/docs/releasing.md](Pulsar4X/docs/releasing.md).

## Documentation

- [Wiki](https://github.com/Pulsar4xDevs/Pulsar4x/wiki) - Comprehensive documentation
- [FAQ](https://github.com/Pulsar4xDevs/Pulsar4x/wiki/FAQ) - Frequently asked questions
- [Issues](https://github.com/Pulsar4xDevs/Pulsar4x/issues) - Current development tasks

## Contributing

We welcome contributions from developers of all skill levels! Here's how to get started:

1. Fork the repository
2. Ensure you're working on the `DevBranch`
3. Find an issue to work on (check [Issues](https://github.com/Pulsar4xDevs/Pulsar4x/issues))
4. Make your changes
5. Submit a pull request
6. Wait for review and address any feedback

After a few successful contributions, you may be invited to join the core development team!

### We're Looking For:

- C# developers (any skill level - you can learn as you go!)
- UI/UX designers for improving the interface
- Content creators for JSON data configuration
- Anyone interested in the project willing to learn!

## Community

- [Discord Server](https://discord.gg/3uwCQSn) (Primary community hub)
- [Aurora Subforum](http://aurora2.pentarch.org/index.php?board=169.0)
- [Gitter Community](https://gitter.im/Pulsar4x/Lobby)

## Contributors

<a href="https://github.com/Pulsar4xDevs/Pulsar4x/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=Pulsar4xDevs/Pulsar4x&max=8" />
</a>

See also the list of [contributors](https://github.com/Pulsar4xDevs/Pulsar4x/graphs/contributors) who participated in this project.

## License

Pulsar4X is licensed under the **GNU General Public License v3.0 or later** (GPL-3.0-or-later); see [LICENSE](LICENSE) and [COPYING](COPYING). That covers the engine, the API contracts, the client, tools, tests, game data and project art.

- The [OrbitalMath](https://github.com/Pulsar4xDevs/OrbitalMath) library (cloned by the build into `Pulsar4X/external/OrbitalMath`) is a separate repository and keeps its own licence, LGPL-3.0-or-later with the LGPL-3.0 linking exception.
- Code mods or programs that link against the engine and are distributed must be under a GPL-compatible licence. Data-only mods (JSON) are not code.
- Pulsar4X was MIT-licensed up to DevBranch commit `49199d479` (28 November 2026). Code from then is also available under the MIT License; see [LICENSES/MIT.txt](LICENSES/MIT.txt).
- Bundled libraries, fonts and data keep their own licences; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Acknowledgments

- Steve Walmsley for creating Aurora, the inspiration for this project. Aurora is Copyright Steve Walmsley.
- All contributors who have helped make Pulsar4x possible
- The community for their continued support and feedback

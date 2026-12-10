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

- .NET 10 SDK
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
3. Build the solution (`cd Pulsar4X && dotnet build`, or build in Rider / Visual Studio), following our [Compilation Guide](https://github.com/Pulsar4xDevs/Pulsar4x/wiki/Compilation). You need the **.NET SDK 10** that `Pulsar4X/global.json` asks for (10.0.100 or a later 10.0.x; SDK 8 or 9 cannot build net10.0, and SDK 11 alone is not accepted). Nothing else needs fetching: the build uses only what is in the repository plus NuGet packages, so after the first restore it works offline. OrbitalMath, which lives in its own repository (https://github.com/Pulsar4xDevs/OrbitalMath), is committed here as a built library in `Pulsar4X/lib/OrbitalMath`.

#### OrbitalMath and the build

`Pulsar4X/lib/OrbitalMath` holds the **built** OrbitalMath library, committed in this repository: `Pulsar4X.Orbital.dll` (Release, a separate dll so it can be replaced, as the LGPL needs), its `.pdb` with the source files embedded, the `.xml` docs, its licence texts, and `ORBITALMATH_COMMIT`, which names the OrbitalMath repository and the exact commit it was built from. The projects reference the dll directly (`Pulsar4X/build/OrbitalMath.props`), so nothing is cloned, fetched or built for it, and every Pulsar4X revision uses the OrbitalMath that was committed with it: checking out an older revision gives you the older library.

**Updating OrbitalMath** is one command, run from anywhere in the Pulsar4X checkout, with nothing else staged:

```
tools/update-orbitalmath.sh                         # latest main of https://github.com/Pulsar4xDevs/OrbitalMath
tools/update-orbitalmath.sh <commit|branch|tag>     # a specific revision
tools/update-orbitalmath.sh --from ~/src/OrbitalMath [<commit|branch>]   # your own checkout (committed work only)
```

It builds that revision in Release with the SDK from `global.json`, replaces the folder and commits it as `Update OrbitalMath to <shortsha>: <subject>` (add `-n` to copy without committing). Review and push that commit like any other. Make and push the change in the OrbitalMath repository first, so the commit it names can be found by others.

**Debugging into OrbitalMath:** the `.pdb` carries the source (and a SourceLink URL for the commit), so the debugger in Rider or Visual Studio steps into OrbitalMath code with no checkout; enable "Just My Code" off / symbol loading for it if your IDE asks. **Working on OrbitalMath and Pulsar4X together:** point the build at your own source checkout instead of the committed dll, with `-p:OrbitalMathPath=/abs/path/to/OrbitalMath`, or (also for IDE builds) put `<Project><PropertyGroup><OrbitalMathPath>/abs/path/to/OrbitalMath</OrbitalMathPath></PropertyGroup></Project>` in the git-ignored `Pulsar4X/external.local.props`. The checkout is then built as a project reference with the rest, and its edits take effect at once. When it is ready, commit and push it in the OrbitalMath repository, remove the setting and run `tools/update-orbitalmath.sh`.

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

- The [OrbitalMath](https://github.com/Pulsar4xDevs/OrbitalMath) library (the built library is committed in `Pulsar4X/lib/OrbitalMath`) is a separate repository and keeps its own licence, LGPL-3.0-or-later with the LGPL-3.0 linking exception.
- Code mods or programs that link against the engine and are distributed must be under a GPL-compatible licence. Data-only mods (JSON) are not code.
- Pulsar4X was MIT-licensed up to DevBranch commit `49199d479` (28 November 2026). Code from then is also available under the MIT License; see [LICENSES/MIT.txt](LICENSES/MIT.txt).
- Bundled libraries, fonts and data keep their own licences; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Acknowledgments

- Steve Walmsley for creating Aurora, the inspiration for this project. Aurora is Copyright Steve Walmsley.
- All contributors who have helped make Pulsar4x possible
- The community for their continued support and feedback

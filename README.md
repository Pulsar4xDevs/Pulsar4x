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
3. Fetch the submodules (OrbitalMath lives in its own repository, https://github.com/Pulsar4xDevs/OrbitalMath, checked out at `Pulsar4X/external/OrbitalMath`)
   ```
   git submodule update --init
   ```
4. Build the solution following our [Compilation Guide](https://github.com/Pulsar4xDevs/Pulsar4x/wiki/Compilation)

ImGui.NET, SDL3-CS and the native ImGui and SDL3 libraries are checked in under `Pulsar4X/Pulsar4X.Client/Libs` (the managed DLLs at the top level, natives in `linux-x64` and `win-x64`), so a normal build needs nothing else. The Linux natives are rebuilt by hand, only when updating ImGui or SDL3, with the Docker scripts in `Pulsar4X/Dependancies` (`Imgui_LinuxDeps/Build-Imgui.sh`, `Pulsar4x-SDL3_LinuxDeps/Build-SDL3.sh`). There are no macOS natives.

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

- The [OrbitalMath](https://github.com/Pulsar4xDevs/OrbitalMath) library (the `Pulsar4X/external/OrbitalMath` submodule) is a separate repository and keeps its own licence, LGPL-3.0-or-later with the LGPL-3.0 linking exception.
- Code mods or programs that link against the engine and are distributed must be under a GPL-compatible licence. Data-only mods (JSON) are not code.
- Pulsar4X was MIT-licensed up to DevBranch commit `49199d479` (28 November 2026). Code from then is also available under the MIT License; see [LICENSES/MIT.txt](LICENSES/MIT.txt).
- Bundled libraries, fonts and data keep their own licences; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Acknowledgments

- Steve Walmsley for creating Aurora, the inspiration for this project. Aurora is Copyright Steve Walmsley.
- All contributors who have helped make Pulsar4x possible
- The community for their continued support and feedback

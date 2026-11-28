# Third-party notices

Pulsar4X itself is licensed under GPL-3.0-or-later, as described in
[LICENSE](LICENSE). It includes or depends on the components below, which keep
their own licences. Licence texts are in [LICENSES/](LICENSES/). Binary
releases should ship this file, LICENSE, COPYING, the LICENSES folder, and
OrbitalMath's LICENSE, COPYING and COPYING.LESSER.

## Libraries shipped with the game

| Component | Used by | Licence | Copyright |
|---|---|---|---|
| [OrbitalMath](https://github.com/Pulsar4xDevs/OrbitalMath) (separate repository, cloned by the build into `Pulsar4X/external/OrbitalMath`) | engine, client | LGPL-3.0-or-later with the LGPL-3.0 linking exception; see the LICENSE in that repository | Pulsar4X contributors (kept in its own repo) |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) 13.0.3 (NuGet) | engine, client | MIT | (c) 2007 James Newton-King |
| [CoreCLR-NCalc](https://github.com/sklose/NCalc2) 2.2.113 (NuGet) | engine | MIT | NCalc authors and Sebastian Klose |
| Microsoft.Extensions.Configuration.Ini 7.0.0 (NuGet) | client | MIT | (c) .NET Foundation and contributors |
| [ImGui.NET](https://github.com/behindcurtain3/ImGui.NET) 1.92.x (behindcurtain3 fork), `Pulsar4X.Client/Libs/ImGui.NET.dll` | client | MIT | (c) 2017 Eric Mellino and ImGui.NET contributors |
| [Dear ImGui](https://github.com/ocornut/imgui) and [cimgui](https://github.com/cimgui/cimgui), `cimgui.dll` / `cimgui.so` | client | MIT | (c) 2014-2025 Omar Cornut; (c) 2015 Stephan Dilly |
| [SDL3-CS](https://github.com/edwardgushchin/SDL3-CS), `Pulsar4X.Client/Libs/SDL3-CS.dll` | client | zlib | Eduard Gushchin |
| [SDL3](https://github.com/libsdl-org/SDL), [SDL3_image](https://github.com/libsdl-org/SDL_image), [SDL3_ttf](https://github.com/libsdl-org/SDL_ttf) (native, `Pulsar4X.Client/Libs/win-x64`, `linux-x64`) | client | zlib | (c) 1997-2025 Sam Lantinga and contributors |
| FreeType, HarfBuzz (used by SDL3_ttf); libpng, libwebp, libtiff (optional, SDL3_image) | client | FreeType: FTL or GPL-2.0 (dual); HarfBuzz: MIT-style; image libraries: permissive | their authors. On Linux these come from the system. Whether the bundled Windows DLLs include them statically has not been checked; if they do, FreeType's FTL asks for a credit such as "Portions of this software are copyright (c) The FreeType Project (www.freetype.org). All rights reserved." |
| JetBrains Annotations (`Pulsar4X/GameEngine/Properties/Annotations.cs`, source copy) | engine | MIT | (c) 2016 JetBrains; notice kept in the file |

## Fonts (`Pulsar4X.Client/Resources`)

| Font | Licence | Copyright |
|---|---|---|
| ProggyClean.ttf | MIT-style (ProggyFonts licence) | (c) 2004, 2005 Tristan Grimmer |
| DejaVuSans.ttf | Bitstream Vera licence plus DejaVu changes in the public domain ([LICENSES/Bitstream-Vera.txt](LICENSES/Bitstream-Vera.txt)) | (c) 2003 Bitstream, Inc.; DejaVu changes public domain |
| JetBrainsMono-Regular.ttf | SIL Open Font License 1.1 ([LICENSES/OFL-1.1.txt](LICENSES/OFL-1.1.txt)) | (c) 2020 The JetBrains Mono Project Authors |
| Roboto-Medium.ttf | Apache-2.0 ([LICENSES/Apache-2.0.txt](LICENSES/Apache-2.0.txt)) | (c) 2011 Google Inc. |

## Data and images

| Item | Licence or terms |
|---|---|
| Asteroid orbits in `Pulsar4X/GameData/systems/sol/asteroids-*.json` (via `SolBodies`) | From the JPL Small-Body Database (NASA/JPL-Caltech, https://ssd.jpl.nasa.gov/). US government data; JPL asks for credit, given here. |
| `Pulsar4X.Client/Resources/discord-mark-white.png` | Discord brand asset, used as a link to the community server under Discord's brand guidelines. Not covered by the project licence. |
| Character portraits (`Pulsar4X.Client/Resources/Portraits`) | Made for the project; see `ART-LICENSE.md` there. |
| Other icons, ship icons, logos and `character.png` | Believed to be project-original (contributed by Pulsar4X developers); provenance not recorded. |

## Development and test only (not shipped)

| Component | Licence |
|---|---|
| NUnit 3.13.3, NUnit3TestAdapter, Microsoft.NET.Test.Sdk | MIT |
| Microsoft.CSharp 4.7.0 | MIT |
| BenchmarkDotNet | MIT |

## Licence texts in `LICENSES/`

- `MIT.txt`: Pulsar4X's own MIT notice for code from before the GPL change.
- `Apache-2.0.txt`, `OFL-1.1.txt`, `Zlib.txt`, `Bitstream-Vera.txt`: third-party licences above. The MIT-licensed components carry their own notices in their packages and source.

# Third-party notices

Pulsar4X itself is licensed under GPL-3.0-or-later, as described in
[LICENSE](LICENSE). It includes or depends on the components below, which keep
their own licences. Licence texts are in [LICENSES/](LICENSES/). Binary
releases should ship this file, LICENSE, COPYING, the LICENSES folder, and
OrbitalMath's LICENSE, COPYING and COPYING.LESSER.

## Libraries shipped with the game

| Component | Used by | Licence | Copyright |
|---|---|---|---|
| [OrbitalMath](https://github.com/Pulsar4xDevs/OrbitalMath) (separate repository; the built library is committed in `Pulsar4X/lib/OrbitalMath`, with the commit it came from in `ORBITALMATH_COMMIT`) | engine, client | LGPL-3.0-or-later with the LGPL-3.0 linking exception; see the LICENSE in that repository | Pulsar4X contributors (kept in its own repo) |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) 13.0.3 (NuGet) | engine, client | MIT | (c) 2007 James Newton-King |
| [CoreCLR-NCalc](https://github.com/sklose/NCalc2) 2.2.113 (NuGet) | engine | MIT | NCalc authors and Sebastian Klose |
| Microsoft.Extensions.Configuration.Ini 7.0.0 (NuGet) | client | MIT | (c) .NET Foundation and contributors |
| [ImGui.NET](https://github.com/behindcurtain3/ImGui.NET) 1.92.x (behindcurtain3 fork), `Pulsar4X.Client/Libs/ImGui.NET.dll` | client | MIT | (c) 2017 Eric Mellino and ImGui.NET contributors |
| [Dear ImGui](https://github.com/ocornut/imgui) and [cimgui](https://github.com/cimgui/cimgui), `cimgui.dll` / `cimgui.so` / `cimgui.dylib` | client | MIT | (c) 2014-2025 Omar Cornut; (c) 2015 Stephan Dilly |
| [SDL3-CS](https://github.com/edwardgushchin/SDL3-CS), `Pulsar4X.Client/Libs/SDL3-CS.dll` | client | zlib | Eduard Gushchin |
| [SDL3](https://github.com/libsdl-org/SDL), [SDL3_image](https://github.com/libsdl-org/SDL_image), [SDL3_ttf](https://github.com/libsdl-org/SDL_ttf) (native, `Pulsar4X.Client/Libs/win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`) | client | zlib | (c) 1997-2025 Sam Lantinga and contributors |
| FreeType 2.13.3, HarfBuzz 8.5.0, plutosvg and plutovg (from the SDL_ttf `a49130e3` submodules) | client | FreeType: FTL ([LICENSES/FTL.TXT](LICENSES/FTL.TXT)); HarfBuzz: Old MIT ([LICENSES/HarfBuzz-COPYING](LICENSES/HarfBuzz-COPYING)); plutosvg, plutovg: MIT ([LICENSES/plutosvg-MIT.txt](LICENSES/plutosvg-MIT.txt), [LICENSES/plutovg-MIT.txt](LICENSES/plutovg-MIT.txt)) | FreeType: (c) 1996-2002, 2006 David Turner, Robert Wilhelm, and Werner Lemberg, and The FreeType Project; HarfBuzz: its authors (see that COPYING); plutosvg/plutovg: (c) 2020-2025 Samuel Ugochukwu |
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
| Other icons, ship icons and logos | Believed to be project-original (contributed by Pulsar4X developers); provenance not recorded. |

## Development and test only (not shipped)

| Component | Licence |
|---|---|
| NUnit 3.13.3, NUnit3TestAdapter, Microsoft.NET.Test.Sdk | MIT |
| Microsoft.CSharp 4.7.0 | MIT |
| BenchmarkDotNet | MIT |

On Windows and macOS, FreeType, HarfBuzz, plutosvg and plutovg are **statically
linked** into `SDL3_ttf.dll` / `libSDL3_ttf.dylib` (and `libSDL3_ttf.0.dylib`).
They come from the vendored submodules of SDL_ttf commit
`a49130e3ecc0ad5a4aad12083e9aeab57ac34dbd` (FreeType `d3a395b5`, HarfBuzz
`950d232c`, plutosvg `f2996dab`, plutovg `c42264b7`). Linux `libSDL3_ttf.so`
instead has NEEDED `libfreetype.so.6` and `libharfbuzz.so.0`: it links the
system libraries at run time, so those copies are covered by the
distribution's own notices and no extra Pulsar4X notice is needed for them.

FreeType is dual-licensed FTL or GPL-2.0 (see `LICENSE.TXT` in that
vendored tree). We elect the **FTL**, not the GPLv2 option. FreeType's own
licence file says the FTL is compatible with GPLv3 (Pulsar4X is
GPL-3.0-or-later) and is the licence that requires a credit in the product
documentation. As the FTL asks:

> Portions of this software are copyright © The FreeType Project
> (www.freetype.org). All rights reserved.

The current Windows and macOS SDL3_image builds use stb_image (Windows) or
ImageIO (macOS) and do not vendor libpng, libwebp or libtiff; the Linux
`libSDL3_image.so` also has no NEEDED on those libraries.

## Licence texts in `LICENSES/`

- `MIT.txt`: Pulsar4X's own MIT notice for code from before the GPL change.
- `Apache-2.0.txt`, `OFL-1.1.txt`, `Zlib.txt`, `Bitstream-Vera.txt`: third-party licences above. The MIT-licensed components carry their own notices in their packages and source.
- `FTL.TXT`: the FreeType License, copied verbatim from
  `external/freetype/docs/FTL.TXT` at the pin above (not the GPLv2 election
  in `docs/GPLv2.TXT`).
- `HarfBuzz-COPYING`: copied verbatim from `external/harfbuzz/COPYING`.
- `plutosvg-MIT.txt`, `plutovg-MIT.txt`: copied verbatim from
  `external/plutosvg/LICENSE` and `external/plutovg/LICENSE`.

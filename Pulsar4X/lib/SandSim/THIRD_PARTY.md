# Third-party components

This repository vendors the same native libraries and C# bindings that Pulsar4X
ships in `Pulsar4X.Client/Libs/`. They are not referenced as NuGet packages.

## Dear ImGui 1.92.7

- Upstream: https://github.com/ocornut/imgui
- License: MIT (Copyright (c) Omar Cornut)

## ImGui.NET 1.92.7.1 and cimgui 1.92.7

- C# wrapper built by Pulsar4X from https://github.com/behindcurtain3/ImGui.NET (tag v1.92.7)
- Native cimgui built from https://github.com/behindcurtain3/ImGui.NET-nativebuild (tag v1.92.7)
- ImGui.NET is MIT-licensed; cimgui / Dear ImGui are MIT-licensed.
- Official package site: https://imgui.net

## SDL3 3.5.0 (native), SDL3_image, SDL3_ttf

- Native libraries built by Pulsar4X (Steam Runtime sniper) from
  https://github.com/edwardgushchin/SDL (revision string `SDL-3.5.0-32cf5fe`),
  https://github.com/edwardgushchin/SDL_image, and
  https://github.com/edwardgushchin/SDL_ttf.
- libSDL3 soname `libSDL3.so.0` / file `libSDL3.so.0.5.0`, revision `SDL-3.5.0-32cf5fe`.
- libSDL3_image file `libSDL3_image.so.0.5.0`.
- libSDL3_ttf file `libSDL3_ttf.so.0.3.0` (also needs system libfreetype and libharfbuzz on Linux).
- SDL is licensed under the zlib license: https://github.com/libsdl-org/SDL/blob/main/LICENSE.txt

## SDL3-CS 3.4.2.0

- C# bindings built by Pulsar4X from https://github.com/edwardgushchin/SDL3-CS
  (product version `3.4.2+45c4585e29b8c529154ae7b9c1fe05b2a490b23f`).
- Wrapper description in the assembly: "a C# wrapper for SDL 3.4.2.x".
- See the upstream repository for its license.

Windows copies of the native DLLs are included under `src/Sdl3ImGui/Libs/win-x64/`.
macOS `cimgui.dylib` is not included (Pulsar referenced a path that is not in the tree).

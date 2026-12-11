# osx-arm64 natives (macOS, Apple silicon (arm64))

This folder has no binaries checked in yet. The macOS natives are not built
here by a normal build: they come from the macOS script or from CI.

Expected files (real files, not symlinks):

- `libSDL3.dylib`, `libSDL3.0.dylib`
- `libSDL3_image.dylib`, `libSDL3_image.0.dylib`
- `libSDL3_ttf.dylib`, `libSDL3_ttf.0.dylib`
- `cimgui.dylib`

To produce them, on a Mac (or a macOS runner):

    Pulsar4X/Dependancies/macOS_NativeDeps/Build-macOS.sh --arch arm64

or run the "Native libraries (manual)" workflow (`docs/native-deps-workflow.yml`)
and download the `osx-arm64` artifact. Then commit the files here together with
the pin change in `Pulsar4X/Dependancies/versions.sh`. See
`Pulsar4X/docs/native-deps.md`.

The files are ad-hoc signed, not notarised. A copy downloaded in a browser is
quarantined by macOS; clear it with
`xattr -dr com.apple.quarantine <folder>`.

This README is documentation only and is never copied to the build output.

# .NET 10 upgrade

Status: Built 11 Dec 2026 on `ada/net10-20261211` (Pulsar4X, over 0d784b357) and `ada/net10-20261211` (OrbitalMath, over 7b2e5ec). Not played. Delete once the client has been played on .NET 10 and the questions below are answered.

Jon asked on 11 Dec 2026: "Can you update it all to .net 10". No game behaviour was meant to change.

## What changed

Pulsar4X:

- Every project targets `net10.0`: GameEngine, Pulsar4X.Api, Pulsar4X.Client, Pulsar4X.Client.Host, Pulsar4X.Playthrough, Pulsar4X.Tests, Benchmarks, SolBodies. `Directory.Build.props` and `build/*.targets|props` name no framework and are unchanged (Natives.targets, OrbitalMath.props and Publish.targets are kept).
- `Pulsar4X/global.json`: SDK `10.0.100`, `rollForward: latestFeature` (was `8.0.122`, `latestMinor`). Any 10.0.x SDK builds it with no `DOTNET_ROLL_FORWARD`. SDK 8, 9 or 11 alone is refused.
- `Pulsar4X.Tests.csproj`: the `Microsoft.CSharp` 4.7.0 package reference is removed. On net10 NuGet warns NU1510 ("automatically available ... remove the PackageReference"). Nothing in the tests uses `dynamic`.
- No other package changed. Every package restored and worked on net10.
- `.github/workflows/Build_and_run_tests.yml`, `Benchmarks.yml` and the template `Pulsar4X/docs/release-workflow.yml`: `dotnet-version: 10.0.x`.
- Docs and scripts: README.md, AGENTS.md (SDK pin; `DOTNET_ROLL_FORWARD=LatestMajor` dropped from the test example), `docs/releasing.md`, `docs/native-deps.md` (output path `bin/Debug/net10.0/`), `SolBodies/README.md`, `tools/release.py`, `tools/update-orbitalmath.sh`.
- `tools/update-orbitalmath.sh` used to read `bin/Release/net8.0`. It now takes the one `bin/Release/net*` folder the build made, so it works for an old net8.0 revision and a new net10.0 one alike.

OrbitalMath:

- `Pulsar4X.Orbital.csproj` and `Pulsar4X.Orbital.Tests.csproj` target `net10.0`.
- New `global.json`, the same pin as Pulsar4X (10.0.100, latestFeature).
- README: targets .NET 10, needs SDK 10. The old note that `.slnx` needs SDK 9.0.200 is dropped, since SDK 10 is now needed anyway.

The committed library in `Pulsar4X/lib/OrbitalMath` (net8.0, bcc3827) was **not rebuilt**. A net8.0 library loads on .NET 10, and the build and the full suite passed with it as it is.

## Results

- SDK used: 10.0.404 (from inside Pulsar4X).
- Pulsar4X full suite on .NET 10, after a rebuild: 3706 passed, 0 failed, 0 skipped (8 m 57 s), checked 11 Dec 2026 about 12:55 PM NZDT.
- OrbitalMath tests on .NET 10: 70 passed, 0 failed.
- `.vscode/launch.json`: both paths changed from `net8.0` to `net10.0` after the build.

## Warnings

A clean rebuild of `Pulsar4X.sln` on SDK 10.0.404 gives 0 errors and 5213 warnings, all in the code's own nullability and obsolete-member groups (CS0618, CS0612, CS86xx, CS0672 ...). The only warning the upgrade added was NU1510 for `Microsoft.CSharp`, and that is fixed by removing the package. SYSLIB0050 (`StreamingContext.State` in `Player.cs`), CA1416 (`File.SetUnixFileMode` in `FileDialogTests`) and CS9191 (`ref` for an `in` parameter of SDL3-CS `RenderTexture`) also show. They come from .NET 7/8 obsoletions, a .NET 7 platform attribute and C# 12, so they were present on .NET 8 too. No side-by-side .NET 8 warning count was taken.

OrbitalMath builds with 8 warnings, all nullability or unused fields in its own code.

## Not changed

- `.vscode/launch.json` still points at `bin/Debug/net8.0/`. The tool environment would not let it be edited (protected file). It needs `net8.0` -> `net10.0` in its two paths.
- `Pulsar4X/Dependancies/` (versions.sh, Build-Imgui.sh, Build-SDL3.sh): these rebuild the committed ImGui.NET and SDL3-CS binding dlls inside a container with the .NET 8 SDK, targeting net8.0. Those dlls load on .NET 10 as they are, so the scripts and dlls are untouched (question 3).
- The historic test counts in `master-plan.md` section 5 still mention `DOTNET_ROLL_FORWARD=LatestMajor`. That is a record of how those counts were taken.
- OrbitalMath README "Using it in Pulsar4X" still describes the submodule layout, which is outdated. That is unrelated to this change.

## Leftovers found

- `tools/update-orbitalmath.sh` builds `Pulsar4X.Orbital/Pulsar4X.Orbital.csproj`, but OrbitalMath at 7b2e5ec has `Pulsar4X.Orbital.csproj` at the repo root (and the build output then sits in `bin/Release/net*` at the root). So the script cannot build current OrbitalMath main, with or without this upgrade. Left alone because it is not part of the framework move.
- Once the SDK is 10, rerunning `update-orbitalmath.sh bcc3827` would most likely give a different dll and pdb than the committed ones (they were built by SDK 8's compiler), so the script's "running it again changes nothing" holds only per SDK.

## Questions for Jon

1. SDK pin: `10.0.100` with `rollForward: latestFeature` (any 10.0.x SDK; never 11). Do you want `latestMajor` instead, so a future SDK 11 also builds it? I kept it to 10 so the build is the same on every machine.
2. I removed the `Microsoft.CSharp` package from the tests (NU1510; unused). OK?
3. The native-deps container scripts still build the ImGui.NET / SDL3-CS bindings for net8.0 with SDK 8. Should they move to SDK 10 / net10.0 the next time the natives are rebuilt? Nothing needs it now.
4. The committed OrbitalMath dll is still the net8.0 build of bcc3827. Should it be rebuilt as net10.0 when OrbitalMath next changes? Once the OrbitalMath net10 branch is merged, the next `update-orbitalmath.sh` run will do that anyway.
5. OrbitalMath now has its own `global.json` (the same pin). OK, or would you rather it float with whatever SDK is installed?
6. Players: a self-contained release carries its own runtime, so nothing changes for them. Anyone running a framework-dependent build needs the .NET 10 runtime now. Is that fine?

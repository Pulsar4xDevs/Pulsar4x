# Pulsar4X

Checkout is DevBranch. Do not commit or push unless asked. `git add` every new file and leave it uncommitted. A test written only to check a guess is not added; delete it instead.

## Start of a session

Read the Open section of `Pulsar4X/docs/agent-notes.md`, then the first unfinished item in the work queue in `Pulsar4X/docs/master-plan.md`.

If no bug is named, do that work-queue item. If a bug is named, do that and leave the list alone.

Read a plan or design doc only when the task is inside it. They are all linked from `Pulsar4X/docs/master-plan.md`: open plans in `Pulsar4X/docs/plans/`, reference notes in `Pulsar4X/docs/design/`.

Repo markdown wins over chat memory.

## While editing

If you are already in the code an open note describes, and the fix is small, fix it and mark the note done. If it is unrelated or not small, append one heading to `Pulsar4X/docs/agent-notes.md` and leave that code alone.

A plan, a saved idea, or an inbox item that says "do not build until asked" stays unbuilt. That includes the Ceres consignment plan, office purses, colony-administrator personality, price finding, faction grants (later), stations, and any logistics plan 13.

JSON mod data: edit basemod only. Leave sol-trade unchanged unless asked.

When asked to save an idea, write the note and do not implement it. When asked for a plan only, do not change game code. A test that checks a guess is the exception, and it follows the rule in Tests. When there is no room for a full plan, add one short open item to agent-notes.

When a choice would change behavior, scope, or a written design, ask before doing it. Match the surrounding code for local style, names, and shape. Do not stop to ask about those.

Prefer the plain form. Do not add a helper, abstraction, or parameter for a single call site. Do not compress a few clear lines into a clever one-liner.

## OrbitalMath

OrbitalMath is a separate repository (https://github.com/Pulsar4xDevs/OrbitalMath). Pulsar4X uses its **built** library, committed in `Pulsar4X/lib/OrbitalMath` (dll, pdb, xml docs, licences, `ORBITALMATH_COMMIT`), referenced through `Pulsar4X/build/OrbitalMath.props`; nothing is fetched or cloned at build time. Do not edit those files by hand: change the library in its own repo, push it, then run `tools/update-orbitalmath.sh [commit] [--from <checkout>]`, which rebuilds and commits the folder. To try a source change meanwhile, build with `-p:OrbitalMathPath=<abs path to your checkout>` (or set it in the git-ignored `Pulsar4X/external.local.props`). A project that uses a `Pulsar4X.Orbital` type must import `build/OrbitalMath.props` (a plain dll reference is not passed on through a project reference). Its pure maths tests live in that repo (`Pulsar4X.Orbital.Tests`); tests that need a game, entities or datablobs stay in `Pulsar4X.Tests`.

## SandSim damage engine

The SandSim damage engine (`Pulsar4X.Damage.SandSim`, a separate repository, https://github.com/AdaSoren/Pulsar4X.Damage.SandSim) is a damage engine plugin, not a reference. Its cross-platform package (plugin dlls, `Data/`, `runtimes/linux-x64/native` and `runtimes/win-x64/native` C cores, licences, `PLUGIN_COMMIT`) is committed in `Pulsar4X/lib/SandSim` and copied to `damage-engines/sandsim/` in the output and publish folders by `Pulsar4X/build/SandSim.props` (imported by Pulsar4X.Client.Host and Pulsar4X.Tests); `DamageEnginePluginLoader` finds it there at run time and the Settings window lists it as "sandsim". Do not edit those files by hand: change the plugin in its own repo, push it, then run `tools/update-sandsim.sh [commit] [--from <checkout>]`, which runs the plugin's `tools/package.sh` and commits the folder. To try an unpackaged plugin build, set `SandSimPath` (a folder such as `dist/Pulsar4X.Damage.SandSim` or `src/Pulsar4X.Damage.SandSim/bin/Release/net10.0` of your checkout) in the git-ignored `Pulsar4X/external.local.props` or pass `-p:SandSimPath=<abs path>`; or point `PULSAR4X_DAMAGE_PLUGINS` at it (see `docs/design/damage-engine-plugins.md`). `SandSimPluginTests` checks the package is found, loaded and resolves a real hit.

## Tests

A test may be written while examining a problem, including when the task is only to look. Use it to confirm a guess or to pin down the failure. Delete it when the question is answered. Keep it when it is the check that the bug stays fixed, and `git add` that file.

`Pulsar4X/global.json` pins SDK 10.0.100 with `latestMajor` (any 10.0.x or newer SDK is accepted); every project targets net10.0. Run `dotnet` with a working directory outside this repo, and pass the test project by its full path. The root disk fills up, so `TMPDIR` must be a directory under `/home/se5a`.

    TMPDIR=/home/se5a/.cache/build-tmp \
      dotnet test <repo>/Pulsar4X/Pulsar4X.Tests/Pulsar4X.Tests.csproj --filter <Name>

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Pulsar4X.Client;
using Pulsar4X.Client.Feedback;
using Pulsar4X.Client.Host;

// `--version` (any case): print the version and exit before anything graphical starts
// (used by the release smoke test).
if (HostArguments.WantsVersion(args))
{
    Console.WriteLine(HostArguments.FormatVersion(Assembly.GetExecutingAssembly()));
    return;
}
// A published build carries its mods in <app>/Data (nothing copies them to the user's folder as the dev build does).
// An explicit --data/-d with a path still wins. A bare -d/--data with no path is treated
// as unset (with a warning) so it does not suppress that default.
var shippedMods = Path.Combine(AppContext.BaseDirectory, "Data");
args = HostArguments.ApplyShippedModsDefault(args, shippedMods, Console.Out);

#if TRACE
Trace.Listeners.Add(new ConsoleTraceListener());
#endif
// Tester feedback: settings, log tail capture (after the console listener, so lines are not doubled), outbox retry.
FeedbackService.Initialize();
// dotnet core doesn't have Debug.Listeners for some reason...
// https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.debug?view=net-10.0
// https://github.com/dotnet/dotnet-api-docs/issues/4866
// Run the game
using (var pulsar = new PulsarMainWindow(args))
{
    var userScenarios = new UserScenarioStore();
    pulsar.State.Scenarios = userScenarios;
    pulsar.State.Lifecycle = new GameLifecycle(pulsar.State, userScenarios);
    DevToolWindows.Register(pulsar.State);
    // Developer-only: --dev-autotest <folder> plays the Hit Replay viewer test with no input, then quits (DevAutotest).
    if (DevAutotest.FolderFrom(args) is { } autotestFolder)
    {
        // The run's setting changes stay in the run.
        Pulsar4X.Client.GameSettings.SaveDisabled = true;
        _ = new DevAutotest(pulsar, autotestFolder, DevAutotest.ColonyFrom(args), DevAutotest.DoomFrom(args), DevAutotest.BombardFrom(args),
            DevAutotest.MissileFrom(args), DevAutotest.BeamFrom(args), DevAutotest.ArmouredFrom(args), DevAutotest.PointDefenceFrom(args),
            DevAutotest.PlacedHullsFrom(args), DevAutotest.CameraFrom(args), DevAutotest.TutorialFrom(args), DevAutotest.Designer3DFrom(args), DevAutotest.EMaserFrom(args), DevAutotest.Map3DFrom(args), DevAutotest.Map3DEarthShipFrom(args),
            DevAutotest.BodyScenesFrom(args));
    }
    pulsar.Run();
}
// Let a queued feedback package finish writing before the process exits (bounded).
FeedbackService.Flush(TimeSpan.FromSeconds(2));

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Pulsar4X.Client;
using Pulsar4X.Client.Feedback;
using Pulsar4X.Client.Host;

// `--version`: print the version and exit before anything graphical starts (used by the release smoke test).
if (args.Contains("--version"))
{
    var assembly = Assembly.GetExecutingAssembly();
    Console.WriteLine("Pulsar4X " + (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString()));
    return;
}
// A published build carries its mods in <app>/Data (nothing copies them to the user's folder as the dev build does).
// An explicit --data/-d still wins.
var shippedMods = Path.Combine(AppContext.BaseDirectory, "Data");
if (Directory.Exists(shippedMods) && !args.Any(a => a is "--data" or "-d"))
    args = args.Concat(new[] { "--data", shippedMods }).ToArray();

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
    pulsar.State.Lifecycle = new GameLifecycle(pulsar.State);
    DevToolWindows.Register(pulsar.State);
    pulsar.Run();
}
// Let a queued feedback package finish writing before the process exits (bounded).
FeedbackService.Flush(TimeSpan.FromSeconds(2));

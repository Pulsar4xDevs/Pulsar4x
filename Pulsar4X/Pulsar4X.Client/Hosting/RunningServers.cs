using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>A Pulsar4X.Server.Host found running on this computer, and whether its program was rebuilt after it started.</summary>
public sealed record RunningServer(ServerDiscoveryRecord Record, bool RebuiltSinceStart);

/// <summary>
/// Finds the Pulsar4X servers running on this computer: their discovery files (<see cref="ServerDiscovery"/>), and on Linux
/// the Server.Host processes in /proc that have none (a build from before the files). Does file and /proc reads: call it off
/// the UI thread (<see cref="RunningServerList"/> does).
/// </summary>
public static class RunningServerScan
{
    /// <summary>The discovery folders to read: LocalApplicationData/Pulsar4X/servers, and the same beside the client's app
    /// data folder when that is somewhere else.</summary>
    public static IReadOnlyList<string> Directories(string? clientAppData)
    {
        var dirs = new List<string> { ServerDiscovery.DefaultDirectory() };
        if (!string.IsNullOrEmpty(clientAppData)
            && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientAppData))) is { Length: > 0 } parent)
        {
            string beside = Path.Combine(parent, "servers");
            if (!dirs.Any(d => string.Equals(Path.GetFullPath(d), Path.GetFullPath(beside), StringComparison.Ordinal)))
                dirs.Add(beside);
        }
        return dirs;
    }

    public static List<RunningServer> Scan(IReadOnlyList<string> directories)
    {
        var found = new List<ServerDiscoveryRecord>();
        foreach (var dir in directories)
            foreach (var record in ServerDiscovery.ReadLive(dir, ServerProcessManager.Probe, ServerProcessManager.ReadCommandLine))
                if (found.All(r => r.Pid != record.Pid))
                    found.Add(record);
        foreach (var record in ScanProcesses())
            if (found.All(r => r.Pid != record.Pid))
                found.Add(record);
        return found.Select(r => new RunningServer(r, RebuiltSince(r))).ToList();
    }

    /// <summary>Linux: every Server.Host process, read off /proc/&lt;pid&gt;/cmdline, its cwd and its exe. Elsewhere: none.</summary>
    public static List<ServerDiscoveryRecord> ScanProcesses()
    {
        var list = new List<ServerDiscoveryRecord>();
        if (!OperatingSystem.IsLinux()) return list;
        string[] entries;
        try { entries = Directory.GetDirectories("/proc"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return list; }
        foreach (var entry in entries)
        {
            if (!int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid == Environment.ProcessId) continue;
            var cmdline = ServerProcessManager.ReadCommandLine(pid);
            if (string.IsNullOrEmpty(cmdline)) continue;
            var argv = ServerDiscovery.SplitCommandLine(cmdline);
            if (ServerDiscovery.ParseCommandLine(argv) == null) continue;
            var (alive, start) = ServerProcessManager.Probe(pid);
            if (!alive) continue;
            var record = ServerDiscovery.FromCommandLine(pid, argv, ReadLink(Path.Combine(entry, "cwd")), start);
            if (record == null) continue;
            // The program the OS actually runs (argv[0] may have come off the PATH).
            if (ReadLink(Path.Combine(entry, "exe")) is { } exe && !record.ViaDotnet)
                record = record with { ExecutablePath = exe, EntryAssembly = Path.Combine(Path.GetDirectoryName(exe) ?? "", ServerDiscovery.ProgramName + ".dll") };
            else if (ReadLink(Path.Combine(entry, "exe")) is { } host && record.ViaDotnet)
                record = record with { ExecutablePath = host };
            list.Add(record);
        }
        return list;
    }

    private static string? ReadLink(string path)
    {
        try { return new FileInfo(path).LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when the server's dll on disk was written after the process started: it runs an older build than its files.</summary>
    private static bool RebuiltSince(ServerDiscoveryRecord record)
    {
        if (record.ProcessStartUtc is not { } started || string.IsNullOrEmpty(record.EntryAssembly)) return false;
        try { return File.Exists(record.EntryAssembly) && File.GetLastWriteTimeUtc(record.EntryAssembly) > started.AddSeconds(2); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>The player-facing lines of a running server's card.</summary>
public static class RunningServerText
{
    /// <summary>
    /// A warning when the server may not run what this client is: its version unknown (a server too old to say), a different
    /// version (older when both are plain version numbers and its is lower), or its program rebuilt after it started. Null
    /// when it is this client's build.
    /// </summary>
    public static string? BuildWarning(string? serverVersion, string clientVersion, bool rebuiltSinceStart)
    {
        if (string.IsNullOrWhiteSpace(serverVersion))
            return "Unknown build — probably older than this client; restart to pick up changes";
        if (!string.Equals(serverVersion.Trim(), clientVersion.Trim(), StringComparison.Ordinal))
            return IsOlder(serverVersion, clientVersion)
                ? "Older build — restart to pick up changes"
                : "Different build — restart to pick up changes";
        if (rebuiltSinceStart)
            return "Rebuilt since it started — restart to pick up changes";
        return null;
    }

    /// <summary>True when both start with a version number (before any "+commit" or "-tag") and the server's is lower.</summary>
    private static bool IsOlder(string server, string client)
        => Version.TryParse(Head(server), out var s) && Version.TryParse(Head(client), out var c) && s < c;

    private static string Head(string v)
    {
        int cut = v.IndexOfAny(new[] { '+', '-', ' ' });
        return (cut >= 0 ? v[..cut] : v).Trim();
    }

    /// <summary>"5 s", "12 min", "3 h 4 min", "2 d 5 h".</summary>
    public static string Uptime(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return $"{(int)span.TotalSeconds} s";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h {span.Minutes} min";
        return $"{(int)span.TotalDays} d {span.Hours} h";
    }
}

/// <summary>
/// The running servers the main menu shows, rescanned in the background every few seconds while it asks; the UI reads
/// <see cref="Servers"/>, a snapshot. Also holds each card's Stop or Restart in progress, by pid.
/// </summary>
public sealed class RunningServerList
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly Func<IReadOnlyList<RunningServer>> _scan;
    private readonly object _gate = new();
    private IReadOnlyList<RunningServer> _servers = Array.Empty<RunningServer>();
    private readonly Dictionary<int, RunningServerAction> _actions = new();
    private DateTime _lastScanUtc = DateTime.MinValue;
    private bool _scanning;

    public RunningServerList(Func<IReadOnlyList<RunningServer>> scan) { _scan = scan; }

    public IReadOnlyList<RunningServer> Servers { get { lock (_gate) return _servers; } }

    /// <summary>Starts a scan when the last one is <see cref="Interval"/> old (or <paramref name="now"/> forces it) and none is running.</summary>
    public void RefreshIfDue(bool now = false)
    {
        lock (_gate)
        {
            if (_scanning || (!now && DateTime.UtcNow - _lastScanUtc < Interval)) return;
            _scanning = true;
            _lastScanUtc = DateTime.UtcNow;
        }
        _ = Task.Run(() =>
        {
            IReadOnlyList<RunningServer>? found = null;
            try { found = _scan(); }
            catch (Exception e) { Console.WriteLine("running server scan failed: " + e.Message); }
            lock (_gate)
            {
                if (found != null) _servers = found;
                _scanning = false;
                _lastScanUtc = DateTime.UtcNow;
            }
        });
    }

    /// <summary>The card's Stop or Restart for <paramref name="pid"/>, if one ran.</summary>
    public RunningServerAction? ActionFor(int pid) { lock (_gate) return _actions.TryGetValue(pid, out var a) ? a : null; }

    public void SetAction(int pid, RunningServerAction? action)
    {
        lock (_gate)
        {
            if (action == null) _actions.Remove(pid);
            else _actions[pid] = action;
        }
    }

    /// <summary>Runs <paramref name="work"/> in the background as <paramref name="pid"/>'s action; it reports through <paramref name="report"/>.</summary>
    public void Run(int pid, string label, Func<Action<string>, Task<(bool Ok, string Message)>> work)
    {
        if (ActionFor(pid) is { InProgress: true }) return;
        SetAction(pid, new RunningServerAction(label, true, false, label + "..."));
        _ = Task.Run(async () =>
        {
            (bool ok, string message) result;
            try { result = await work(m => SetAction(pid, new RunningServerAction(label, true, false, m))).ConfigureAwait(false); }
            catch (Exception e) { result = (false, e.Message); }
            SetAction(pid, new RunningServerAction(label, false, !result.ok, result.message));
            RefreshIfDue(now: true);
        });
    }
}

/// <summary>A Stop or Restart on a card: still running, or how it ended.</summary>
public sealed record RunningServerAction(string Label, bool InProgress, bool Failed, string Message);

/// <summary>Stops and restarts a running server found by <see cref="RunningServerScan"/>. Signals only the found pid, and
/// only while it is still that process.</summary>
public static class RunningServerControl
{
    /// <summary>The client's hosting record for a server found running, so the Host Console can attach to its admin channel.
    /// The tokens path and log come off its arguments (<c>--tokens</c>) when it has them.</summary>
    public static HostedServerRecord ToHostedRecord(ServerDiscoveryRecord r, string? logPath = null)
    {
        string? tokens = null;
        for (int i = 0; i + 1 < r.Args.Count; i++)
            if (r.Args[i] == "--tokens") tokens = r.Args[i + 1];
        if (tokens != null && r.WorkingDirectory != null) tokens = Path.GetFullPath(tokens, r.WorkingDirectory);
        return new HostedServerRecord
        {
            Pid = r.Pid,
            ProcessStartUtc = r.ProcessStartUtc,
            Port = r.GamePort,
            Bind = string.IsNullOrEmpty(r.Bind) ? HostSettings.DefaultBind : r.Bind,
            SavePath = r.Save ?? "",
            TokensPath = tokens ?? "",
            AdminFilePath = r.AdminFile,
            LogPath = logPath,
            StartedUtc = r.ProcessStartUtc ?? r.StartedUtc,
        };
    }

    /// <summary>The admin handoff of <paramref name="r"/>, when it has an admin channel and the file is that process's.</summary>
    public static AdminHandoff? Handoff(ServerDiscoveryRecord r)
        => !string.IsNullOrEmpty(r.AdminFile) && AdminChannelClient.ReadHandoff(r.AdminFile) is { } h && h.ProcessId == r.Pid ? h : null;

    /// <summary>Graceful stop: the admin Shutdown (it saves) when there is an admin channel, else SIGTERM (Server.Host saves
    /// on it) and kill after <see cref="HostStopPlan.ExitGrace"/>. On Windows without an admin channel it is a kill.</summary>
    public static async Task<(bool Ok, string Message)> StopAsync(ServerDiscoveryRecord r, Action<string> progress)
    {
        var record = ToHostedRecord(r);
        if (!ServerProcessManager.IsRunning(record)) return (true, "The server had already stopped.");
        if (Handoff(r) is { } handoff)
        {
            progress("Saving and stopping...");
            try
            {
                using var admin = await AdminChannelClient.ConnectAsync(handoff.Port, handoff.Token).ConfigureAwait(false);
                var saved = await admin.ShutdownAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                if (saved is { Success: false, TimedOut: false, ConnectionLost: false })
                    return (false, "The server could not save, so it is still running: " + (saved.Reason ?? "no reason given") + ".");
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException or ObjectDisposedException)
            {
                progress("The admin channel did not answer; signalling the process...");
            }
            var deadline = DateTime.UtcNow + HostStopPlan.ExitGrace;
            while (ServerProcessManager.IsRunning(record) && DateTime.UtcNow < deadline)
                await Task.Delay(200).ConfigureAwait(false);
            if (!ServerProcessManager.IsRunning(record)) return (true, "Server stopped.");
        }
        progress(OperatingSystem.IsWindows() ? "Stopping..." : "Asking it to stop (it saves first)...");
        var result = ServerProcessManager.StopDetailed(record, force: false);
        if (!result.Exited) return (false, result.Error ?? "The server did not stop.");
        return (true, result.Killed ? "Server stopped (it had to be killed)." : "Server stopped.");
    }

    /// <summary>Stop, then start the same program with the same arguments in the same folder. A program that is gone is
    /// replaced by this client's own Server.Host (<see cref="ServerProcessManager.LocateServer"/>). Output goes to
    /// <paramref name="logPath"/>. Returns the new process's pid in the message's result.</summary>
    public static async Task<(bool Ok, string Message, Process? Started)> RestartAsync(ServerDiscoveryRecord r, string logPath, Action<string> progress)
    {
        var stopped = await StopAsync(r, progress).ConfigureAwait(false);
        if (!stopped.Ok) return (false, stopped.Message, null);
        progress("Starting it again...");
        var command = RestartCommand(r, File.Exists, ServerProcessManager.LocateServer, ServerProcessManager.DotnetHost());
        if (command == null) return (false, "Stopped, but the server program was not found to start it again.", null);
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? command.Value.FileName : "/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = r.WorkingDirectory is { } cwd && Directory.Exists(cwd) ? cwd : Environment.CurrentDirectory,
            };
            if (OperatingSystem.IsWindows())
                foreach (var a in command.Value.Arguments) info.ArgumentList.Add(a);
            else
            {
                // As ServerHostCommand.BuildStartCommand: output to a file that outlives the client, the server keeps the pid.
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add("exec \"$0\" \"$@\" >\"$PULSAR4X_HOST_LOG\" 2>&1 </dev/null");
                info.ArgumentList.Add(command.Value.FileName);
                foreach (var a in command.Value.Arguments) info.ArgumentList.Add(a);
                info.Environment["PULSAR4X_HOST_LOG"] = logPath;
            }
            var process = Process.Start(info);
            if (process == null) return (false, "Stopped, but it could not be started again.", null);
            return (true, $"Restarted (pid {process.Id}).", process);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (false, "Stopped, but it could not be started again: " + e.Message, null);
        }
    }

    /// <summary>
    /// The program and arguments that start <paramref name="r"/> again: its recorded apphost, or the dotnet host with its dll;
    /// when that file is gone, <paramref name="locate"/>'s. Null when there is none.
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments)? RestartCommand(ServerDiscoveryRecord r, Func<string, bool> fileExists,
        Func<ServerHostExecutable?> locate, string dotnetHost)
    {
        string? program = r.ViaDotnet ? r.EntryAssembly : r.ExecutablePath;
        bool isDll = r.ViaDotnet;
        if (string.IsNullOrEmpty(program) || !fileExists(program))
        {
            if (locate() is not { } exe) return null;
            (program, isDll) = (exe.Path, exe.IsDll);
        }
        var args = new List<string>();
        string fileName = program;
        if (isDll)
        {
            fileName = r.ViaDotnet && !string.IsNullOrEmpty(r.ExecutablePath) && fileExists(r.ExecutablePath) ? r.ExecutablePath : dotnetHost;
            args.Add(program);
        }
        args.AddRange(r.Args);
        return (fileName, args);
    }

    /// <summary>Opens <paramref name="url"/> in the default browser.</summary>
    public static void OpenInBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsLinux()) Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false })?.Dispose();
            else if (OperatingSystem.IsMacOS()) Process.Start(new ProcessStartInfo("open", url) { UseShellExecute = false })?.Dispose();
            else Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Console.WriteLine("could not open " + url + ": " + e.Message);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// Starts, probes and stops the hosted Pulsar4X.Server.Host child process. The child is deliberately not tied to the
/// client (no job object, no kill-on-exit, output to a file rather than a pipe): it keeps running if the client
/// closes or crashes, and the client can reattach through <see cref="HostedServerRecord"/>. Stop kills only the
/// recorded pid, and only after checking it is still the process that was started.
/// </summary>
public static class ServerProcessManager
{
    /// <summary>The server program for this client install (see <see cref="ServerHostCommand.Locate"/>).</summary>
    public static ServerHostExecutable? LocateServer()
        => ServerHostCommand.Locate(AppContext.BaseDirectory, File.Exists, OperatingSystem.IsWindows(),
            Environment.GetEnvironmentVariable(ServerHostCommand.OverrideVariable));

    /// <summary>The dotnet host running this client (used for a dll server), else "dotnet" on the PATH.</summary>
    public static string DotnetHost()
    {
        var fromEnv = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv)) return fromEnv;
        var self = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(self) && Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return self;
        return "dotnet";
    }

    /// <summary>True when nothing on this computer is listening on <paramref name="port"/> at <paramref name="bind"/>.</summary>
    public static bool IsPortFree(string bind, int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Parse(bind), port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }

    /// <summary>Starts the server and returns its record (not yet saved). Throws with a player-facing message.</summary>
    public static HostedServerRecord Start(ServerHostExecutable exe, HostLaunch launch, int? hostFactionId)
    {
        foreach (var path in new[] { launch.TokensPath, launch.LogPath, launch.AdminFile })
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        // A handoff left by an earlier run is stale (dead pid, dead port): remove it so only this server's is ever read.
        try { if (File.Exists(launch.AdminFile)) File.Delete(launch.AdminFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // The server prints the tokens, so its log is private like the tokens file.
        using (File.Create(launch.LogPath)) { }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(launch.LogPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var command = ServerHostCommand.BuildStartCommand(exe, launch, OperatingSystem.IsWindows(), DotnetHost());
        var info = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(launch.LogPath)) ?? Environment.CurrentDirectory,
        };
        foreach (var arg in command.Arguments) info.ArgumentList.Add(arg);
        if (command.LogPath != null) info.Environment["PULSAR4X_HOST_LOG"] = command.LogPath;

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the server.");
        DateTime? started = null;
        try { started = process.StartTime.ToUniversalTime(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        return new HostedServerRecord
        {
            Pid = process.Id,
            ProcessStartUtc = started,
            Port = launch.Settings.Port,
            Bind = launch.Settings.Bind.Trim(),
            SavePath = launch.SavePath,
            TokensPath = launch.TokensPath,
            AdminFilePath = launch.AdminFile,
            LogPath = launch.LogPath,
            HostFactionId = hostFactionId,
            PlayerName = launch.Settings.PlayerName.Trim(),
            AutoJoin = launch.Settings.AutoJoin,
            StartedUtc = DateTime.UtcNow,
        };
    }

    /// <summary>Whether <paramref name="pid"/> is running, and when it started (UTC) if the OS says.</summary>
    public static (bool Alive, DateTime? StartUtc) Probe(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return (false, null);
            DateTime? start = null;
            try { start = p.StartTime.ToUniversalTime(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            return (true, start);
        }
        catch (ArgumentException) { return (false, null); }      // no such process
        catch (InvalidOperationException) { return (false, null); }
    }

    public static bool IsRunning(HostedServerRecord record)
    {
        var (alive, start) = Probe(record.Pid);
        // Only read the command line when a start time is missing: that is when identity cannot be proved from times.
        string? cmd = alive && (record.ProcessStartUtc is null || start is null) ? ReadCommandLine(record.Pid) : null;
        return record.IsSameProcess(alive, start, cmd);
    }

    /// <summary>
    /// The process command line, for <see cref="HostedServerRecord.IsSameProcess"/> when a start time is unknown.
    /// On Unix this is <c>/proc/pid/cmdline</c> (NUL-separated). On Windows, the image name, if it can be read.
    /// </summary>
    public static string? ReadCommandLine(int pid)
    {
        if (pid <= 0) return null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                string path = "/proc/" + pid.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/cmdline";
                if (!File.Exists(path)) return null;
                return Encoding.UTF8.GetString(File.ReadAllBytes(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return null;
            try { return p.MainModule?.FileName ?? p.ProcessName; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return p.ProcessName; }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Stops the recorded server process (only that pid, only if it is still the one started). True when it is gone
    /// afterwards. <paramref name="force"/> (and every call on Windows) sends an immediate kill: play since the last
    /// save is lost. Otherwise on Unix: SIGTERM (so Server.Host can save), wait <see cref="HostStopPlan.ExitGrace"/>,
    /// then SIGKILL only if it is still that process. Signals go through a P/Invoke of <c>kill(pid, sig)</c> for the
    /// exact pid; never pkill or a pattern.
    /// </summary>
    public static bool Stop(HostedServerRecord record, out string? error, bool force = false)
    {
        var result = StopDetailed(record, force);
        error = result.Error ?? (result.Exited ? null : "The server did not stop.");
        return result.Exited;
    }

    /// <summary>As <see cref="Stop"/>, with whether a Kill (not just a TERM) was sent.</summary>
    public static HostStopSignalResult StopDetailed(HostedServerRecord record, bool force)
    {
        var result = HostStopSignals.Run(
            HostStopSignals.Plan(force, OperatingSystem.IsWindows()),
            () => IsRunning(record),
            sig => TrySignal(record, sig, out _),
            () => DateTime.UtcNow,
            slice => { if (IsRunning(record)) TryWait(record.Pid, slice); });
        // Process.Kill / SIGKILL can take a moment to reap. Wait a little so a successful Kill is not reported as hung.
        if (result is { Killed: true, Exited: false, Error: null })
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (IsRunning(record) && DateTime.UtcNow < deadline) TryWait(record.Pid, TimeSpan.FromMilliseconds(200));
            if (!IsRunning(record)) return result with { Exited = true };
        }
        return result;
    }

    /// <summary>Send <paramref name="signal"/> (SIGTERM or SIGKILL) to the recorded pid, only after it is still ours.
    /// On Windows, any signal is <see cref="Process.Kill"/> (TerminateProcess). A process that has already gone counts as success.</summary>
    internal static bool TrySignal(HostedServerRecord record, int signal, out string? error)
    {
        error = null;
        if (!IsRunning(record)) return true;
        try
        {
            if (!OperatingSystem.IsWindows() && !forceKillViaProcess(signal))
            {
                if (UnixKill(record.Pid, signal) == 0) return true;
                int errno = Marshal.GetLastPInvokeError();
                if (errno == 3 /* ESRCH */) return true;   // gone between the check and the signal
                error = "Could not signal the server (errno " + errno + ").";
                return false;
            }
            using var p = Process.GetProcessById(record.Pid);
            if (p.HasExited) return true;
            if (!IsRunning(record)) return true;
            p.Kill(entireProcessTree: false);
            return true;
        }
        catch (ArgumentException) { return true; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = e.Message;
            return false;
        }

        // SIGKILL can use Process.Kill; SIGTERM must be libc kill, because Process.Kill is SIGKILL on Unix.
        static bool forceKillViaProcess(int sig) => sig != HostStopSignals.SigTerm;
    }

    private static void TryWait(int pid, TimeSpan slice)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.HasExited) p.WaitForExit((int)Math.Clamp(slice.TotalMilliseconds, 1, 10_000));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "kill")]
    private static extern int UnixKill(int pid, int sig);
}

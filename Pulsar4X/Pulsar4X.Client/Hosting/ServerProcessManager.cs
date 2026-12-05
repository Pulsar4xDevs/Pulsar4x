using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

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
        return record.IsSameProcess(alive, start);
    }

    /// <summary>Kills the recorded server process (only that pid, only if it is still the one started). True when it
    /// is gone afterwards.</summary>
    public static bool Stop(HostedServerRecord record, out string? error)
    {
        error = null;
        if (!IsRunning(record)) return true;
        try
        {
            using var p = Process.GetProcessById(record.Pid);
            p.Kill(entireProcessTree: false);
            if (!p.WaitForExit(10_000)) { error = "The server did not stop."; return false; }
            return true;
        }
        catch (ArgumentException) { return true; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = e.Message;
            return false;
        }
    }
}

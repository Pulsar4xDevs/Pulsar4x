using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Pulsar4X.Client.Hosting;

/// <summary>Everything one hosted server needs: the save it serves and where its files go.</summary>
public sealed record HostLaunch(string SavePath, string ModsPath, string TokensPath, string LogPath, HostSettings Settings,
    string? AdminFilePath = null)
{
    /// <summary>Where the server writes its admin handoff: the given path, else the tokens file's <c>.admin.json</c> sibling.</summary>
    public string AdminFile => AdminFilePath ?? HostedServerRecord.DefaultAdminFile(TokensPath);
}

/// <summary>Where Pulsar4X.Server.Host is: an apphost to run directly, or a dll that needs the dotnet host.</summary>
public sealed record ServerHostExecutable(string Path, bool IsDll);

/// <summary>The program and arguments that start one server child process.</summary>
public sealed record ServerStartCommand(string FileName, IReadOnlyList<string> Arguments, string? LogPath);

/// <summary>
/// Builds the Pulsar4X.Server.Host command line for a hosted save, and finds the server program. Pure: no process is
/// started here (see <see cref="ServerProcessManager"/>).
/// </summary>
public static class ServerHostCommand
{
    public const string ProgramName = "Pulsar4X.Server.Host";

    /// <summary>Set this to the server program (apphost or dll) to override the search.</summary>
    public const string OverrideVariable = "PULSAR4X_SERVER_HOST";

    /// <summary>The Server.Host arguments for <paramref name="launch"/>: always <c>--save</c>, <c>--mods</c>,
    /// <c>--port</c>, <c>--bind</c> (passed explicitly even though the exe now defaults to 0.0.0.0 too, so the console
    /// shows exactly what was asked for), <c>--tokens</c> and <c>--admin-file</c> (turns the admin channel on);
    /// <c>--sm-consent</c>, <c>--sm-timeout</c> and <c>--sm-empty-wait</c> when set (omitting a flag keeps the server
    /// default: 75% / 60 s / 1 h for a new game, None for a legacy save); <c>--slots</c> only when the player narrowed
    /// them, <c>--require-mod-hash</c> when asked; <c>--autosave</c> / <c>--no-autosave</c>,
    /// <c>--autosave-interval-days</c>, <c>--autosave-count</c> and <c>--autosave-dir</c> when the host
    /// set them (omitting them keeps the save's settings); <c>--web-port</c>, <c>--web-bind</c> and <c>--web-newcomers</c> when the
    /// browser UI is on; the time-rule flags of <see cref="HostTimeRules.ToArguments"/> when the host chose rules (omitting them
    /// keeps the save's).</summary>
    public static IReadOnlyList<string> BuildArguments(HostLaunch launch)
    {
        var s = launch.Settings;
        var args = new List<string>
        {
            "--save", launch.SavePath,
            "--mods", launch.ModsPath,
            "--port", s.Port.ToString(CultureInfo.InvariantCulture),
            "--bind", s.Bind.Trim(),
            "--tokens", launch.TokensPath,
            "--admin-file", launch.AdminFile,
        };
        if (s.SmConsent is { } sm)
        {
            args.Add("--sm-consent");
            args.Add(HostSettings.FormatSmConsent(sm));
        }
        if (s.SmTimeoutSeconds is { } timeout)
        {
            args.Add("--sm-timeout");
            args.Add(timeout.ToString(CultureInfo.InvariantCulture));
        }
        if (s.EmptyServerWaitSeconds is { } wait)
        {
            args.Add("--sm-empty-wait");
            args.Add(HostSettings.FormatEmptyWait(wait));
        }
        if (s.Slots is { Count: > 0 } slots)
        {
            args.Add("--slots");
            args.Add(string.Join(",", slots));
        }
        if (s.RequireModHash)
            args.Add("--require-mod-hash");
        if (s.AutosaveEnabled is false)
            args.Add("--no-autosave");
        else
        {
            if (s.AutosaveEnabled is true)
                args.Add("--autosave");
            if (s.AutosaveIntervalDays is { } days)
            {
                args.Add("--autosave-interval-days");
                args.Add(days.ToString(CultureInfo.InvariantCulture));
            }
            if (s.AutosaveCount is { } count)
            {
                args.Add("--autosave-count");
                args.Add(count.ToString(CultureInfo.InvariantCulture));
            }
        }
        if (!string.IsNullOrWhiteSpace(s.AutosaveDir))
        {
            args.Add("--autosave-dir");
            args.Add(s.AutosaveDir.Trim());
        }
        if (s.WebEnabled)
        {
            args.Add("--web-port");
            args.Add(s.WebPort.ToString(CultureInfo.InvariantCulture));
            args.Add("--web-bind");
            args.Add(s.WebBind.Trim());
            if (s.WebNewcomers)
                args.Add("--web-newcomers");
        }
        if (s.TimeRules is { } rules)
            args.AddRange(rules.ToArguments());
        if (s.HostOnly)
            args.Add("--host-only");
        if (s.NewEmpires is { } empires)
        {
            args.Add("--new-empires");
            args.Add(empires.Enabled ? "on" : "off");
            if (empires.Enabled)
            {
                args.Add("--new-empire-spawn");
                args.Add(empires.Spawn.ToString().ToLowerInvariant());
                if (empires.Spawn == Pulsar4X.Api.NewEmpireSpawn.Premades)
                {
                    args.Add("--new-empire-premades");
                    args.Add(empires.Premades.ToString(CultureInfo.InvariantCulture));
                }
                if (empires.Spawn == Pulsar4X.Api.NewEmpireSpawn.Host)
                {
                    args.Add("--new-empire-host-timeout");
                    args.Add(empires.HostTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
                }
                args.Add(empires.AllowMidGame ? "--allow-new-empires-midgame" : "--no-new-empires-midgame");
            }
        }
        return args;
    }

    /// <summary>
    /// The command that runs the server. On Unix it goes through <c>/bin/sh -c 'exec ...'</c> so the server's output
    /// lands in <see cref="HostLaunch.LogPath"/> (a file outlives the client; a pipe would break when the client
    /// closes) while keeping the server's own pid (exec replaces the shell). On Windows the server is started directly.
    /// </summary>
    public static ServerStartCommand BuildStartCommand(ServerHostExecutable exe, HostLaunch launch, bool isWindows, string dotnetHost = "dotnet")
    {
        var serverArgs = new List<string>();
        string program = exe.Path;
        if (exe.IsDll)
        {
            program = dotnetHost;
            serverArgs.Add(exe.Path);
        }
        serverArgs.AddRange(BuildArguments(launch));

        if (isWindows)
            return new ServerStartCommand(program, serverArgs, null);

        // $0 is the program; "$@" its arguments; $1.. are never interpolated into the script, so no quoting issues.
        var shArgs = new List<string> { "-c", "exec \"$0\" \"$@\" >\"$PULSAR4X_HOST_LOG\" 2>&1 </dev/null", program };
        shArgs.AddRange(serverArgs);
        return new ServerStartCommand("/bin/sh", shArgs, launch.LogPath);
    }

    /// <summary>
    /// Finds the server program: the override variable, then next to the client, then a sibling build output
    /// (bin/&lt;Project&gt;/&lt;config&gt;/... or &lt;Project&gt;/bin/&lt;config&gt;/&lt;tfm&gt;), walking up from the
    /// client's folder. Null when none exists.
    /// </summary>
    public static ServerHostExecutable? Locate(string clientBaseDirectory, Func<string, bool> fileExists, bool isWindows,
        string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return fileExists(overridePath) ? FromPath(overridePath) : null;

        foreach (var candidate in Candidates(clientBaseDirectory, isWindows))
            if (fileExists(candidate))
                return FromPath(candidate);
        return null;
    }

    /// <summary>Candidate paths in search order (apphost before dll in each folder).</summary>
    public static IEnumerable<string> Candidates(string clientBaseDirectory, bool isWindows)
    {
        string apphost = ProgramName + (isWindows ? ".exe" : "");
        string dll = ProgramName + ".dll";
        string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientBaseDirectory));

        yield return Path.Combine(baseDir, apphost);
        yield return Path.Combine(baseDir, dll);

        // Mirror the client's own path under a sibling project folder: walk up, and wherever a parent folder is the
        // client project's name, swap in the server project's name.
        var parts = baseDir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (!parts[i].StartsWith("Pulsar4X.Client", StringComparison.Ordinal)) continue;
            var swapped = (string[])parts.Clone();
            swapped[i] = ProgramName;
            string dir = string.Join(Path.DirectorySeparatorChar, swapped);
            if (dir.Length == 0) dir = Path.DirectorySeparatorChar.ToString();
            yield return Path.Combine(dir, apphost);
            yield return Path.Combine(dir, dll);
        }
    }

    private static ServerHostExecutable FromPath(string path)
        => new(path, path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
}

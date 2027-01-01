using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Pulsar4X.Api.Net;

/// <summary>
/// What a running Pulsar4X.Server.Host says about itself in its discovery file (<see cref="ServerDiscovery"/>), so a client
/// on the same computer can find it, say which build it is, monitor it, stop it and start it again. A record built from a
/// process's command line instead (a server too old to write the file) has <see cref="FromProcessScan"/> set and no
/// <see cref="Version"/>.
/// </summary>
public sealed record ServerDiscoveryRecord
{
    public int Pid { get; init; }
    /// <summary>When the OS started the process (UTC); guards against a reused pid.</summary>
    public DateTime? ProcessStartUtc { get; init; }
    /// <summary>When the server wrote the file, once it was listening (UTC).</summary>
    public DateTime StartedUtc { get; init; }
    /// <summary>The server's informational version (the client shows its own beside "Version"); null when not known.</summary>
    public string? Version { get; init; }
    /// <summary>The faction (TCP) port it is listening on; 0 when not known.</summary>
    public int GamePort { get; init; }
    public string Bind { get; init; } = "";
    /// <summary>The browser UI's port while it is served; null when it is not.</summary>
    public int? WebPort { get; init; }
    public string? WebBind { get; init; }
    public string? WebUrl { get; init; }
    /// <summary>The game's name as the lobby gives it.</summary>
    public string? GameName { get; init; }
    /// <summary>The <c>--save</c> file, as given.</summary>
    public string? Save { get; init; }
    /// <summary>The <c>--scenario</c> id, as given.</summary>
    public string? Scenario { get; init; }
    public bool WebDemo { get; init; }
    /// <summary>The arguments after the program (and after the dll when run through dotnet), to start it again.</summary>
    public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();
    /// <summary>The program the OS runs: the apphost, or the dotnet host when <see cref="EntryAssembly"/> is a dll it runs.</summary>
    public string? ExecutablePath { get; init; }
    /// <summary>Pulsar4X.Server.Host.dll (also set for an apphost: it is the file a rebuild changes).</summary>
    public string? EntryAssembly { get; init; }
    /// <summary>True when the server runs as <c>dotnet Pulsar4X.Server.Host.dll</c>.</summary>
    public bool ViaDotnet { get; init; }
    public string? WorkingDirectory { get; init; }
    /// <summary>The admin handoff file (<c>--admin-file</c>, full path) when the admin channel is on.</summary>
    public string? AdminFile { get; init; }
    /// <summary>True when this was read off the process's command line, not a discovery file.</summary>
    public bool FromProcessScan { get; init; }

    /// <summary>The save's file name without its extension, else the scenario id, else the game name.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName
        => !string.IsNullOrWhiteSpace(Save) ? Path.GetFileNameWithoutExtension(Save)
            : !string.IsNullOrWhiteSpace(Scenario) ? Scenario!
            : !string.IsNullOrWhiteSpace(GameName) ? GameName!
            : "Pulsar4X server";

    /// <summary>The address a player on this computer uses: the web URL when the browser UI is served, else host:port.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Address
        => !string.IsNullOrEmpty(WebUrl) ? WebUrl!
            : GamePort > 0 ? $"{ServerDiscovery.LocalHost(Bind)}:{GamePort}"
            : "game port not known";
}

/// <summary>
/// The discovery files of running servers: one <c>&lt;pid&gt;.json</c> each, in <see cref="DefaultDirectory"/>. The server
/// writes its own when it is listening and removes it when it stops; readers drop the files whose process is gone, or is
/// another program under a reused pid. Pure apart from the files: the OS questions come in as delegates.
/// </summary>
public static class ServerDiscovery
{
    public const string ProgramName = "Pulsar4X.Server.Host";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>LocalApplicationData/Pulsar4X/servers (on Linux ~/.local/share/Pulsar4X/servers).</summary>
    public static string DefaultDirectory()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "Pulsar4X", "servers");

    public static string FilePath(string directory, int pid)
        => Path.Combine(directory, pid.ToString(CultureInfo.InvariantCulture) + ".json");

    /// <summary>Writes (or replaces) the record's file, whole or not at all.</summary>
    public static void Write(string directory, ServerDiscoveryRecord record)
    {
        Directory.CreateDirectory(directory);
        string path = FilePath(directory, record.Pid);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(record, Options));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Removes <paramref name="pid"/>'s file; nothing happens when there is none.</summary>
    public static void Delete(string directory, int pid)
    {
        try { File.Delete(FilePath(directory, pid)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The record in <paramref name="path"/>; null when it is missing, unreadable, not JSON or names no pid.</summary>
    public static ServerDiscoveryRecord? TryRead(string path)
    {
        try
        {
            var record = JsonSerializer.Deserialize<ServerDiscoveryRecord>(File.ReadAllText(path), Options);
            return record is { Pid: > 0 } ? record : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="record"/>'s process is still that server: the pid is alive, it started when recorded
    /// (within 2 s; a different start time is a reused pid), and its command line, when it can be read, is Server.Host.
    /// </summary>
    public static bool IsLive(ServerDiscoveryRecord record, bool alive, DateTime? startUtc, string? commandLine)
    {
        if (!alive || record.Pid <= 0) return false;
        if (record.ProcessStartUtc is { } recorded && startUtc is { } actual && Math.Abs((recorded - actual).TotalSeconds) > 2)
            return false;
        if (commandLine != null && ParseCommandLine(SplitCommandLine(commandLine)) == null)
            return false;
        return true;
    }

    /// <summary>
    /// The live servers in <paramref name="directory"/>, oldest first. Files of servers that are gone, of a reused pid, or that
    /// cannot be read are deleted.
    /// </summary>
    /// <param name="probe">Whether a pid is alive, and when it started.</param>
    /// <param name="commandLine">A pid's command line (/proc/pid/cmdline, NUL-separated), or null when it cannot be read.</param>
    public static List<ServerDiscoveryRecord> ReadLive(string directory, Func<int, (bool Alive, DateTime? StartUtc)> probe, Func<int, string?> commandLine)
    {
        var live = new List<ServerDiscoveryRecord>();
        string[] files;
        try { files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : Array.Empty<string>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return live; }
        foreach (var file in files)
        {
            var record = TryRead(file);
            bool keep = false;
            if (record != null && Path.GetFileNameWithoutExtension(file) == record.Pid.ToString(CultureInfo.InvariantCulture))
            {
                var (alive, start) = probe(record.Pid);
                keep = IsLive(record, alive, start, alive ? commandLine(record.Pid) : null);
            }
            if (keep) live.Add(record!);
            else
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return live.OrderBy(r => r.StartedUtc).ToList();
    }

    /// <summary>A NUL-separated /proc cmdline (or a space-separated line) as its arguments.</summary>
    public static string[] SplitCommandLine(string commandLine)
        => commandLine.Contains('\0')
            ? commandLine.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : commandLine.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// When <paramref name="argv"/> runs Pulsar4X.Server.Host (its apphost, or <c>dotnet [exec] .../Pulsar4X.Server.Host.dll</c>):
    /// the program, the dll when run through dotnet, and the server's own arguments. Null for anything else.
    /// </summary>
    public static (string Program, string? Dll, string[] Args)? ParseCommandLine(IReadOnlyList<string> argv)
    {
        if (argv.Count == 0) return null;
        string program = argv[0];
        string name = FileName(program);
        if (name.Equals(ProgramName, StringComparison.OrdinalIgnoreCase) || name.Equals(ProgramName + ".exe", StringComparison.OrdinalIgnoreCase))
            return (program, null, argv.Skip(1).ToArray());
        if (!(name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) || name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))) return null;
        for (int i = 1; i < argv.Count; i++)
        {
            if (FileName(argv[i]).Equals(ProgramName + ".dll", StringComparison.OrdinalIgnoreCase))
                return (program, argv[i], argv.Skip(i + 1).ToArray());
            if (!(argv[i] == "exec" || argv[i].StartsWith("-", StringComparison.Ordinal))) return null;   // dotnet's own options only
        }
        return null;
    }

    /// <summary>The last part of a path, split at either kind of slash (a Windows command line read anywhere).</summary>
    private static string FileName(string path) => path[(path.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];

    /// <summary>
    /// A record for a server found by its command line (one too old to write a discovery file): the ports, bind, save or
    /// scenario, web demo and admin file read off its arguments the way Server.Host reads them, paths against <paramref name="workingDirectory"/>.
    /// Null when <paramref name="argv"/> is not Server.Host. The version is not known.
    /// </summary>
    public static ServerDiscoveryRecord? FromCommandLine(int pid, IReadOnlyList<string> argv, string? workingDirectory, DateTime? processStartUtc)
    {
        if (ParseCommandLine(argv) is not { } parsed) return null;
        string? save = null, scenario = null, bind = null, webBind = null, adminFile = null;
        int? port = null, webPort = null;
        bool demo = false;
        var args = parsed.Args;
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--save": save = Next(); break;
                case "--scenario": scenario = Next(); break;
                case "--port": port = ParseInt(Next()); break;
                case "--bind": bind = Next(); break;
                case "--web-port": webPort = ParseInt(Next()); break;
                case "--web-bind": webBind = Next(); break;
                case "--web-demo": demo = true; break;
                case "--admin-file": adminFile = Next(); break;
            }
        }
        // Server.Host's own defaults (Program.Main).
        if (demo)
        {
            webPort ??= 8080;
            bind ??= "127.0.0.1";
            port ??= 0;
            if (save == null && scenario == null) scenario = "Pulsar4x.Scenario.EarlyTechMultiplayer3";
        }
        bind ??= "0.0.0.0";
        port ??= 4200;
        webBind ??= "127.0.0.1";
        string? Full(string? p) => p == null ? null : workingDirectory != null ? Path.GetFullPath(p, workingDirectory) : p;
        string? dll = parsed.Dll != null ? Full(parsed.Dll) : null;
        string program = parsed.Dll == null ? Full(parsed.Program)! : parsed.Program;
        return new ServerDiscoveryRecord
        {
            Pid = pid,
            ProcessStartUtc = processStartUtc,
            StartedUtc = processStartUtc ?? DateTime.UtcNow,
            GamePort = port.Value,
            Bind = bind,
            WebPort = webPort,
            WebBind = webPort != null ? webBind : null,
            WebUrl = webPort is > 0 ? WebUrlFor(webBind, webPort.Value) : null,
            Save = save,
            Scenario = scenario,
            WebDemo = demo,
            Args = args,
            ExecutablePath = program,
            EntryAssembly = dll ?? (Path.GetDirectoryName(program) is { Length: > 0 } dir ? Path.Combine(dir, ProgramName + ".dll") : null),
            ViaDotnet = parsed.Dll != null,
            WorkingDirectory = workingDirectory,
            AdminFile = Full(adminFile),
            FromProcessScan = true,
        };

        static int? ParseInt(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    /// <summary>The browser UI's address as Server.Host prints it: localhost for a loopback or any-address bind.</summary>
    public static string WebUrlFor(string bind, int port) => $"http://{LocalHost(bind)}:{port}/";

    /// <summary>"localhost" for a loopback or any-address bind (what a player on this computer types), else the address.</summary>
    public static string LocalHost(string bind)
    {
        if (!IPAddress.TryParse(bind, out var address)) return string.IsNullOrWhiteSpace(bind) ? "localhost" : bind;
        return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ? "localhost" : bind;
    }
}

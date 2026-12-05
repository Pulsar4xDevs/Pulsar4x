using System;
using System.IO;
using System.Text.Json;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// The server this client started, written to disk so a restarted (or crashed) client can reattach to it. The server
/// is not tied to the client's lifetime: it keeps running until "Stop server" (or it is closed some other way).
/// <see cref="ProcessStartUtc"/> guards against a reused pid.
/// </summary>
public sealed record HostedServerRecord
{
    public int Pid { get; init; }
    public DateTime? ProcessStartUtc { get; init; }
    public int Port { get; init; }
    public string Bind { get; init; } = HostSettings.DefaultBind;
    public string SavePath { get; init; } = "";
    public string TokensPath { get; init; } = "";
    /// <summary>Where the server writes its admin handoff (port + token). Null in records from before the admin channel:
    /// <see cref="AdminFile"/> then derives it from <see cref="TokensPath"/>.</summary>
    public string? AdminFilePath { get; init; }
    public string? LogPath { get; init; }
    /// <summary>The save's starting faction (the host's), when known; auto-join and the console's "you" marker use it.</summary>
    public int? HostFactionId { get; init; }
    public string PlayerName { get; init; } = "Host";
    public bool AutoJoin { get; init; }
    public DateTime StartedUtc { get; init; }

    /// <summary>The admin handoff file: the recorded path, else <see cref="DefaultAdminFile"/> of the tokens file.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AdminFile => !string.IsNullOrEmpty(AdminFilePath) ? AdminFilePath : DefaultAdminFile(TokensPath);

    /// <summary>The admin handoff path convention: the tokens file with its extension changed to <c>.admin.json</c>.</summary>
    public static string DefaultAdminFile(string tokensPath) => System.IO.Path.ChangeExtension(tokensPath, ".admin.json");

    /// <summary>True when <paramref name="pidAlive"/>/<paramref name="pidStartUtc"/> (what the OS says about
    /// <see cref="Pid"/> now) are this record's process: alive and started when recorded (within 2 s).</summary>
    public bool IsSameProcess(bool pidAlive, DateTime? pidStartUtc)
    {
        if (!pidAlive || Pid <= 0) return false;
        if (ProcessStartUtc is not { } recorded || pidStartUtc is not { } actual) return true;
        return Math.Abs((recorded - actual).TotalSeconds) <= 2;
    }
}

/// <summary>Reads and writes <see cref="HostedServerRecord"/> (one running server per client install).</summary>
public sealed class HostedServerRecordStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public string Path { get; }

    public HostedServerRecordStore(string path) { Path = path; }

    public HostedServerRecord? Load()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            var record = JsonSerializer.Deserialize<HostedServerRecord>(File.ReadAllText(Path), Options);
            return record is { Pid: > 0, Port: > 0 } ? record : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(HostedServerRecord record)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(record, Options));
        File.Move(temp, Path, overwrite: true);
    }

    public void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

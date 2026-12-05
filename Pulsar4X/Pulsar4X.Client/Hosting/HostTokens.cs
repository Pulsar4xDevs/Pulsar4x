using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// The faction tokens the hosted server wrote (FactionTokenStore's file: a JSON object of faction id → token), and
/// how the console shows them: masked unless the host asks, and a copyable invite line.
/// </summary>
public static class HostTokens
{
    /// <summary>Reads the tokens file. Empty when it does not exist yet; null with <paramref name="error"/> when it is
    /// not a tokens file.</summary>
    public static IReadOnlyDictionary<int, string>? Read(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return new Dictionary<int, string>();
            return Parse(File.ReadAllText(path), out error);
        }
        catch (IOException e) { error = e.Message; return null; }
        catch (UnauthorizedAccessException e) { error = e.Message; return null; }
    }

    public static IReadOnlyDictionary<int, string>? Parse(string json, out string? error)
    {
        error = null;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            var result = new Dictionary<int, string>();
            if (raw == null) return result;
            foreach (var (key, value) in raw)
            {
                if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || string.IsNullOrEmpty(value))
                {
                    error = "The tokens file has an entry that is not a faction token.";
                    return null;
                }
                result[id] = value;
            }
            return result;
        }
        catch (JsonException)
        {
            error = "The tokens file is not valid JSON.";
            return null;
        }
    }

    /// <summary>The token as the console shows it: all of it when <paramref name="reveal"/>, else its first and last
    /// four characters around a fixed run of dots (the length is not shown).</summary>
    public static string Display(string? token, bool reveal)
    {
        if (string.IsNullOrEmpty(token)) return "(no token yet)";
        if (reveal) return token;
        if (token.Length <= 12) return "••••••••";
        return token[..4] + "••••••••" + token[^4..];
    }

    /// <summary>A line to paste to a player: where to connect, which slot, and the token. Never includes anything
    /// about the game itself.</summary>
    public static string Invite(string address, int port, int factionId, string slotName, string token)
        => $"Pulsar4X server {FormatEndpoint(address, port)} - slot {factionId} ({slotName}) - token {token}";

    /// <summary>host:port, with brackets around an IPv6 literal.</summary>
    public static string FormatEndpoint(string address, int port)
        => (address.Contains(':') && !address.StartsWith('[') ? $"[{address}]" : address) + ":" + port.ToString(CultureInfo.InvariantCulture);
}

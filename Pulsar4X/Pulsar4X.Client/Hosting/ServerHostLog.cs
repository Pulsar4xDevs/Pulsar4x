using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pulsar4X.Client.Hosting;

/// <summary>What the console learned from the server's output (its log file).</summary>
public sealed record ServerHostLogSummary(string? ListeningOn, int? ListeningPort, IReadOnlyList<int> Slots, IReadOnlyList<string> Problems);

/// <summary>
/// Reads Pulsar4X.Server.Host's console lines: "listening on {bind}:{port}. Ctrl+C to stop.",
/// "slot faction {id}: token {first 4}***  (full token in ...)", and its error lines ("could not start: ...", "usage: ...").
/// The server masks tokens in its output now, and nothing here reads one: only the slot id is taken from a slot line. Tokens come
/// ONLY from the tokens file (<see cref="HostTokens"/>).
/// </summary>
public static class ServerHostLog
{
    public static ServerHostLogSummary Summarize(IEnumerable<string> lines)
    {
        string? listening = null; int? port = null;
        var slots = new List<int>();
        var problems = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (TryParseListening(line, out var bind, out var p)) { listening = bind; port = p; continue; }
            if (TryParseSlot(line, out int id)) { if (!slots.Contains(id)) slots.Add(id); continue; }
            if (line.StartsWith("could not", StringComparison.OrdinalIgnoreCase)
                || line.Contains("cannot be a player slot", StringComparison.Ordinal)
                || line.StartsWith("Unhandled exception", StringComparison.OrdinalIgnoreCase)
                || line.Contains("needs a value", StringComparison.Ordinal)
                || line.StartsWith("unknown argument", StringComparison.Ordinal)
                || line.StartsWith("give exactly one", StringComparison.Ordinal)
                // "time policy: <problem>" is an error; "time policy: halt trigger = ..." is the startup summary.
                || (line.StartsWith("time policy:", StringComparison.Ordinal) && !line.Contains("halt trigger =", StringComparison.Ordinal)))
                problems.Add(line);
        }
        return new ServerHostLogSummary(listening, port, slots, problems);
    }

    /// <summary>"listening on 0.0.0.0:4200. Ctrl+C to stop." → ("0.0.0.0", 4200). IPv6 binds keep their colons.</summary>
    public static bool TryParseListening(string line, out string bind, out int port)
    {
        bind = ""; port = 0;
        const string prefix = "listening on ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string rest = line[prefix.Length..];
        int end = rest.IndexOf(". ", StringComparison.Ordinal);
        if (end >= 0) rest = rest[..end];
        rest = rest.TrimEnd('.');
        int colon = rest.LastIndexOf(':');
        if (colon <= 0) return false;
        if (!int.TryParse(rest[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port)) return false;
        bind = rest[..colon];
        return true;
    }

    /// <summary>"slot faction 7: token abcd***  (full token in ...)" → 7. The token part is ignored (the log never holds a usable one).</summary>
    public static bool TryParseSlot(string line, out int factionId)
    {
        factionId = 0;
        const string prefix = "slot faction ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return false;
        int colon = line.IndexOf(':', prefix.Length);
        return colon > prefix.Length
               && int.TryParse(line[prefix.Length..colon], NumberStyles.None, CultureInfo.InvariantCulture, out factionId);
    }

    /// <summary>The last <paramref name="maxLines"/> lines of the log; empty when it cannot be read.</summary>
    public static IReadOnlyList<string> ReadTail(string? path, int maxLines = 200)
    {
        if (string.IsNullOrEmpty(path)) return Array.Empty<string>();
        try
        {
            if (!File.Exists(path)) return Array.Empty<string>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var queue = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                queue.Enqueue(line);
                if (queue.Count > maxLines) queue.Dequeue();
            }
            return queue.ToList();
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}

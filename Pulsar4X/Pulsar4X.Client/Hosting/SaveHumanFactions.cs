using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Newtonsoft.Json;

namespace Pulsar4X.Client.Hosting;

/// <summary>A save's human factions: the starting one (the host's) and any others.</summary>
public sealed record SaveHumanFactions(int StartingFactionId, IReadOnlyList<int> AllHumanFactionIds);

/// <summary>
/// Reads which factions are human straight from a save file's top-level fields (<c>LocalHumanFactionId</c>,
/// <c>AdditionalHumanFactionIds</c>), streaming and skipping everything else, so "Host this save" never loads the
/// game into the client (no game state, no spoilers, no engine statics touched).
/// </summary>
public static class SaveHumanFactionsReader
{
    public static SaveHumanFactions? TryRead(string path, out string? error)
    {
        error = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return TryRead(file, out error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>From a seekable stream: gzip (1F 8B) or plain json, like the engine's loader.</summary>
    public static SaveHumanFactions? TryRead(Stream input, out string? error)
    {
        error = null;
        try
        {
            int b0 = input.ReadByte(), b1 = input.ReadByte();
            input.Seek(-((b0 >= 0 ? 1 : 0) + (b1 >= 0 ? 1 : 0)), SeekOrigin.Current);
            using var source = b0 == 0x1F && b1 == 0x8B ? new GZipStream(input, CompressionMode.Decompress, leaveOpen: true) : (Stream?)null;
            using var text = new StreamReader(source ?? input, leaveOpen: true);
            using var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, CloseInput = false };

            if (!json.Read() || json.TokenType != JsonToken.StartObject) { error = "Not a Pulsar4X save."; return null; }
            int? local = null;
            List<int>? additional = null;
            while (json.Read() && json.TokenType == JsonToken.PropertyName)
            {
                string name = (string)json.Value!;
                if (!json.Read()) break;
                if (name == "LocalHumanFactionId" && json.TokenType == JsonToken.Integer)
                    local = Convert.ToInt32(json.Value);
                else if (name == "AdditionalHumanFactionIds")
                    additional = ReadIntList(json);
                else
                    json.Skip();
                if (local != null && additional != null) break;
            }
            if (local is not { } id || id < 0) { error = "This save has no human faction."; return null; }
            var all = new List<int> { id };
            foreach (var other in additional ?? new List<int>())
                if (!all.Contains(other)) all.Add(other);
            return new SaveHumanFactions(id, all);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException)
        {
            error = "Could not read that save: " + e.Message;
            return null;
        }
    }

    // [1,2] or {"$type": ..., "$values": [1,2]} (Newtonsoft's typed-collection form).
    private static List<int> ReadIntList(JsonTextReader json)
    {
        var list = new List<int>();
        if (json.TokenType == JsonToken.StartObject)
        {
            while (json.Read() && json.TokenType == JsonToken.PropertyName)
            {
                string name = (string)json.Value!;
                json.Read();
                if (name == "$values" && json.TokenType == JsonToken.StartArray) ReadArray(json, list);
                else json.Skip();
            }
        }
        else if (json.TokenType == JsonToken.StartArray)
            ReadArray(json, list);
        else
            json.Skip();
        return list;
    }

    private static void ReadArray(JsonTextReader json, List<int> list)
    {
        while (json.Read() && json.TokenType != JsonToken.EndArray)
        {
            if (json.TokenType == JsonToken.Integer) list.Add(Convert.ToInt32(json.Value));
            else json.Skip();
        }
    }
}

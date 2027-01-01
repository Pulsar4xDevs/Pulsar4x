using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulsar4X.Api.Net;

/// <summary>Operations a client may ask of the server. Anything else is dropped.</summary>
public static class WireOp
{
    // client -> server
    public const string ListLobby = "lobby";
    /// <summary>Before connecting: found a new empire (<see cref="NewEmpireRequest"/> -> <see cref="NewEmpireResult"/>), when the lobby's
    /// <see cref="LobbyInfo.NewEmpires"/> allows it. The reply may wait while the host places it.</summary>
    public const string StartNewEmpire = "newEmpire";
    public const string Connect = "connect";
    public const string Subscribe = "subscribe";
    public const string Command = "command";
    public const string TimeControl = "time";
    public const string Focus = "focus";
    public const string PreviewMove = "previewMove";
    public const string AppraiseGood = "appraise";
    public const string PriceIntel = "priceIntel";
    public const string TransferWindows = "transferWindows";
    public const string ProfitHints = "profitHints";
    public const string DeltaVMap = "deltaVMap";
    public const string Disconnect = "disconnect";
    public const string DesignData = "designData";
    public const string ShipModel = "shipModel";
    public const string DesignModel = "designModel";
    public const string GoodInfo = "goodInfo";
    public const string GroundForces = "groundForces";
    public const string PreviewMarch = "previewMarch";
    public const string PreviewGroundDesign = "previewGroundDesign";
    public const string PreviewGroundKit = "previewGroundKit";
    public const string GroundClash = "groundClash";
    public const string GroundInterior = "groundInterior";
    public const string ReplayGroundHit = "replayGroundHit";
    public const string PreviewComponentDesign = "previewComponentDesign";
    public const string PreviewShipDesign = "previewShipDesign";

    // server -> client
    public const string Event = "event";
    public const string Response = "response";
}

/// <summary>
/// One length-prefixed JSON frame. The server never reads a session from a frame: a connection is bound
/// to the session the server issued at <see cref="WireOp.Connect"/> (rule 1).
/// </summary>
public sealed class WireFrame
{
    public string Op { get; set; } = "";
    /// <summary>Request id echoed in the response (0 for pushed events).</summary>
    public int Id { get; set; }
    public JsonElement? Body { get; set; }
}

public sealed record FocusBody(string? SystemId);
public sealed record PreviewMoveBody(int ShipId, int BodyId, MoveOrderOptions? Options);
public sealed record AppraiseBody(int ColonyId, string CargoId, long Quantity);
public sealed record ColonyBody(int ColonyId);
public sealed record ShipBody(int ShipId);
public sealed record DesignBody(string DesignId);
public sealed record TransferBody(string SystemId, int? OriginBodyId);
public sealed record SystemBody(string SystemId);
public sealed record GoodInfoBody(string GoodId, int? PlaceId);
public sealed record PreviewMarchBody(int ArmyId, int ColonyId);
public sealed record GroundDesignBody(GroundDesignSpec Design);
public sealed record GroundKitBody(GroundKitSpec Kit);
public sealed record GroundClashBody(int BattleId, int Clash);
public sealed record GroundInteriorBody(int ColonyId);
public sealed record ReplayGroundHitBody(int BattleId, int Clash, int HitEvent);
public sealed record ComponentDesignPreviewBody(string TemplateId, IReadOnlyList<DesignerInput>? Inputs);
public sealed record ShipDesignPreviewBody(IReadOnlyList<ShipComponentCount>? Components, string? ArmorId, float ArmorThickness, bool Station, float? ArmorTopBottom = null);

/// <summary>What an unauthenticated visitor may learn: slots a player can claim. No game state.</summary>
/// <param name="PlayerName">The connected player's own display name (ConnectRequest.PlayerName, trimmed, at most 32 characters), null when free.</param>
public sealed record LobbySlot(int FactionId, string Name, bool Claimed, string? PlayerName = null);
/// <param name="NewEmpires">Whether a player may found a new empire now, and with what choices. Null from a server without new empires.</param>
public sealed record LobbyInfo(string GameName, IReadOnlyList<LobbySlot> Slots, NewEmpireOffer? NewEmpires = null);

/// <summary>Length-prefixed frame IO: 4-byte big-endian length, then UTF-8 JSON.</summary>
public static class WireFraming
{
    public const int MaxClientFrameBytes = 1 << 20;        // what a server accepts from a client
    public const int MaxServerFrameBytes = 64 << 20;       // what a client accepts from a server

    public static async Task WriteAsync(Stream s, WireFrame frame, CancellationToken ct = default)
    {
        var payload = WireJson.SerializeToUtf8(frame);
        var buf = new byte[4 + payload.Length];
        buf[0] = (byte)(payload.Length >> 24); buf[1] = (byte)(payload.Length >> 16);
        buf[2] = (byte)(payload.Length >> 8); buf[3] = (byte)payload.Length;
        Buffer.BlockCopy(payload, 0, buf, 4, payload.Length);
        await s.WriteAsync(buf, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame; null on clean EOF. Throws <see cref="InvalidDataException"/> on an oversize or malformed frame.</summary>
    public static async Task<WireFrame?> ReadAsync(Stream s, int maxBytes, CancellationToken ct = default)
    {
        var head = new byte[4];
        if (!await ReadExactAsync(s, head, ct).ConfigureAwait(false)) return null;
        int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
        if (len <= 0 || len > maxBytes) throw new InvalidDataException("Bad frame length.");
        var body = new byte[len];
        if (!await ReadExactAsync(s, body, ct).ConfigureAwait(false)) return null;
        try { return WireJson.Deserialize<WireFrame>(body) ?? throw new InvalidDataException("Empty frame."); }
        catch (JsonException e) { throw new InvalidDataException("Malformed frame.", e); }
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(got), ct).ConfigureAwait(false);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }
}

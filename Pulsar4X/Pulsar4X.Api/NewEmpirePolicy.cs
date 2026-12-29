using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>Where a player's new empire starts. See docs/design/host-only-new-empires.md.</summary>
public enum NewEmpireSpawn
{
    /// <summary>A free system far from the other players, built when the empire is founded (the newcomer search).</summary>
    Fresh = 0,
    /// <summary>One of the starts set aside when the game began; when none is left, as <see cref="Fresh"/>.</summary>
    Premades = 1,
    /// <summary>The host picks the system in the host console; with no console connected, or no answer in time, as <see cref="Fresh"/>.</summary>
    Host = 2,
}

/// <summary>
/// The hosted game's rules for empires that players found when they join, and whether the host plays at all. Saved with the game
/// like <see cref="TimePolicy"/>, so a restarted server keeps them. The defaults are the behaviour from before it existed: the host
/// plays its faction and nobody may found an empire (the server's own <c>--web-newcomers</c> and <c>--newcomer</c> are apart from this).
/// </summary>
public sealed record NewEmpirePolicy
{
    public const int MaxPremades = 16;
    public const int DefaultHostTimeoutSeconds = 120, MinHostTimeoutSeconds = 10, MaxHostTimeoutSeconds = 3600;
    public const int MaxNameLength = 32, MaxAbbreviationLength = 6;

    /// <summary>The host has no empire: no faction is the host's, and the host runs the game from the host console.</summary>
    public bool HostOnly { get; init; }

    /// <summary>A joining player may found a new empire.</summary>
    public bool Enabled { get; init; }

    /// <summary>New empires also once the clock has run; otherwise only while the game is still at its start date.</summary>
    public bool AllowMidGame { get; init; }

    public NewEmpireSpawn Spawn { get; init; } = NewEmpireSpawn.Fresh;

    /// <summary>How many starts <see cref="NewEmpireSpawn.Premades"/> sets aside when the game begins.</summary>
    public int Premades { get; init; }

    /// <summary>How long a request waits for the host to place it (<see cref="NewEmpireSpawn.Host"/>) before it starts as Fresh.</summary>
    public int HostTimeoutSeconds { get; init; } = DefaultHostTimeoutSeconds;

    public string? Validate()
    {
        if (!System.Enum.IsDefined(Spawn)) return "Unknown spawn mode.";
        if (Premades < 0 || Premades > MaxPremades) return $"Pre-made starts must be 0 to {MaxPremades}.";
        if (HostTimeoutSeconds < MinHostTimeoutSeconds || HostTimeoutSeconds > MaxHostTimeoutSeconds)
            return $"The host's time to place an empire must be {MinHostTimeoutSeconds} to {MaxHostTimeoutSeconds} seconds.";
        return null;
    }

    /// <summary>The spawn mode as the server's <c>--new-empire-spawn</c> takes it: fresh, premades or host.</summary>
    public static bool TryParseSpawn(string? text, out NewEmpireSpawn spawn)
    {
        switch ((text ?? "").Trim().ToLowerInvariant())
        {
            case "fresh": spawn = NewEmpireSpawn.Fresh; return true;
            case "premades": case "premade": spawn = NewEmpireSpawn.Premades; return true;
            case "host": spawn = NewEmpireSpawn.Host; return true;
            default: spawn = NewEmpireSpawn.Fresh; return false;
        }
    }
}

/// <summary>A player asks to found an empire. <paramref name="Abbreviation"/> and <paramref name="SpeciesId"/> may be left out:
/// the abbreviation is made from the name, the species is the game's start species. <paramref name="PremadeSystemId"/> picks one of
/// the pre-made starts.</summary>
public sealed record NewEmpireRequest(string Name, string? Abbreviation = null, string? SpeciesId = null, string? PremadeSystemId = null,
    string? PlayerName = null);

/// <summary>The answer: the faction and its token (sent only this once), or why not.</summary>
public sealed record NewEmpireResult(int? FactionId, string? Token, string? Refusal, string? SystemName = null);

public sealed record NewEmpireSpecies(string Id, string Name);
public sealed record NewEmpireStartChoice(string SystemId, string Name);

/// <summary>What a joining player is told about founding an empire: whether they may now, and with what choices.</summary>
public sealed record NewEmpireOffer(bool Allowed, string? Reason, NewEmpireSpawn Spawn, IReadOnlyList<NewEmpireSpecies> Species,
    IReadOnlyList<NewEmpireStartChoice> Premades, bool HostOnly);

/// <summary>A request waiting for the host to place it (<see cref="NewEmpireSpawn.Host"/>), with the systems offered.</summary>
public sealed record PendingNewEmpire(string Id, string Name, string? PlayerName, string SpeciesId, System.DateTime DeadlineUtc,
    IReadOnlyList<NewEmpireStartChoice> Choices);

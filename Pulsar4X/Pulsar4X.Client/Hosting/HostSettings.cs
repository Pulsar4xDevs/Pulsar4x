using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// What the player chose in the "Host multiplayer" settings panel. Pure data; <see cref="Validate"/> says what is wrong.
/// See docs/plans/in-client-hosting.md.
/// </summary>
public sealed record HostSettings
{
    public const int DefaultPort = 4200;

    /// <summary>Every interface (LAN and internet). The faction tokens are the protection, so the console shows
    /// the address and port plainly.</summary>
    public const string DefaultBind = "0.0.0.0";

    public int Port { get; init; } = DefaultPort;
    public string Bind { get; init; } = DefaultBind;

    /// <summary>Faction ids to open as player slots; null = every human faction in the save (v1: the save's own
    /// human factions only).</summary>
    public IReadOnlyList<int>? Slots { get; init; }

    /// <summary>Join the server as the starting faction once it is up.</summary>
    public bool AutoJoin { get; init; } = true;

    /// <summary>Refuse players whose mod files differ from the host's.</summary>
    public bool RequireModHash { get; init; } = true;

    /// <summary>The SM consent threshold to start the server with; null omits <c>--sm-consent</c> so the server uses its
    /// default (75% for a new game, None for a legacy save).</summary>
    public SmConsentThreshold? SmConsent { get; init; } = new(SmConsentThresholdKind.Percent, Pulsar4X.Api.SmConsentPolicy.NewGamePercent);

    /// <summary>Real seconds an SM vote stays open (10 to 600); null omits <c>--sm-timeout</c> (server default 60).</summary>
    public int? SmTimeoutSeconds { get; init; } = DefaultSmTimeoutSeconds;

    /// <summary>How long an SM request waits for a first non-host player when nobody else is connected (0 to 7 days);
    /// null omits <c>--sm-empty-wait</c> (server default 1 hour). 0 = no wait.</summary>
    public int? EmptyServerWaitSeconds { get; init; } = DefaultEmptyServerWaitSeconds;

    public const int DefaultSmTimeoutSeconds = 60, MinSmTimeoutSeconds = 10, MaxSmTimeoutSeconds = 600;
    public const int DefaultEmptyServerWaitSeconds = Pulsar4X.Api.SmConsentPolicy.DefaultEmptyServerWaitSeconds;
    public const int MaxEmptyServerWaitSeconds = Pulsar4X.Api.SmConsentPolicy.MaxEmptyServerWaitSeconds;
    public const int NewGamePercent = Pulsar4X.Api.SmConsentPolicy.NewGamePercent;

    /// <summary>The name the host joins with.</summary>
    public string PlayerName { get; init; } = "Host";

    /// <summary>Null omits the autosave flags so the server keeps the save's (or engine default) setting.
    /// True passes <c>--autosave</c>, false passes <c>--no-autosave</c>.</summary>
    public bool? AutosaveEnabled { get; init; }

    /// <summary>Passed as <c>--autosave-interval-days</c> when set (1 to 3650); omitted when autosave is off.</summary>
    public int? AutosaveIntervalDays { get; init; }

    /// <summary>Passed as <c>--autosave-count</c> when set (1 to 20); omitted when autosave is off.</summary>
    public int? AutosaveCount { get; init; }

    /// <summary>Passed as <c>--autosave-dir</c> when set (unsaved / no <c>--save-path</c> games only).</summary>
    public string? AutosaveDir { get; init; }

    public const int DefaultWebPort = 8080;
    /// <summary>This computer only: the browser UI is plain HTTP, so another network is the host's choice to make.</summary>
    public const string DefaultWebBind = "127.0.0.1";

    /// <summary>Serve the browser UI (<c>--web-port</c>, <c>--web-bind</c>). Off: the console can still start it later.</summary>
    public bool WebEnabled { get; init; }
    public int WebPort { get; init; } = DefaultWebPort;
    public string WebBind { get; init; } = DefaultWebBind;
    /// <summary>A visitor of the browser UI may found a faction of their own (<c>--web-newcomers</c>).</summary>
    public bool WebNewcomers { get; init; }

    /// <summary>The clock mode and halt rules to start with; null keeps the save's (or a new game's defaults).</summary>
    public HostTimeRules? TimeRules { get; init; }

    /// <summary>The host plays no empire (<c>--host-only</c>): every human faction is a seat for players, the host runs the game
    /// from the Host Console and may watch it there. Saved with the game: once on, a restarted server stays host-only.</summary>
    public bool HostOnly { get; init; }

    /// <summary>Whether and where players may found new empires when they join (<c>--new-empires</c> and the rest); null omits the
    /// flags so the server keeps the save's rules (off for a game that never had them).</summary>
    public NewEmpirePolicy? NewEmpires { get; init; }

    /// <summary>Player-facing problems; empty when the settings can be used. <paramref name="humanFactionIds"/>
    /// (when known) are the save's human factions, which the slots must come from.</summary>
    public IReadOnlyList<string> Validate(IReadOnlyCollection<int>? humanFactionIds = null)
    {
        var errors = new List<string>();
        if (Port is < 1 or > 65535)
            errors.Add("The port must be between 1 and 65535.");
        if (!IsValidBind(Bind))
            errors.Add("The bind address must be an IP address, such as 0.0.0.0 (every network) or 127.0.0.1 (this computer only).");
        if (Slots != null)
        {
            if (Slots.Count == 0)
                errors.Add("Give at least one slot, or leave the slots blank for every human faction.");
            else if (Slots.Distinct().Count() != Slots.Count)
                errors.Add("A slot is listed twice.");
            if (humanFactionIds != null)
            {
                var unknown = Slots.Where(s => !humanFactionIds.Contains(s)).Distinct().ToList();
                if (unknown.Count > 0)
                    errors.Add($"Not a human faction in this save: {string.Join(", ", unknown)}.");
            }
        }
        if (SmConsent is { Kind: SmConsentThresholdKind.Percent } sm && sm.Percent is < 1 or > 100)
            errors.Add("The SM consent percentage must be between 1 and 100.");
        if (SmTimeoutSeconds is { } timeout && timeout is < MinSmTimeoutSeconds or > MaxSmTimeoutSeconds)
            errors.Add($"The SM vote timeout must be between {MinSmTimeoutSeconds} and {MaxSmTimeoutSeconds} seconds.");
        if (EmptyServerWaitSeconds is { } wait && wait is < 0 or > MaxEmptyServerWaitSeconds)
            errors.Add("The empty-server SM wait must be between 0 and 7 days (0 = no wait).");
        if (WebEnabled)
        {
            if (ValidateWeb(WebPort, WebBind) is { } webError) errors.Add(webError);
            else if (WebPort == Port) errors.Add("The web port must differ from the game port.");
        }
        if (TimeRules?.Validate() is { } timeError)
            errors.Add(timeError);
        if (NewEmpires?.Validate() is { } empireError)
            errors.Add(empireError);
        if (AutoJoin && !HostOnly && string.IsNullOrWhiteSpace(PlayerName))
            errors.Add("Enter the name you join with.");
        if (AutosaveEnabled is false && (AutosaveIntervalDays != null || AutosaveCount != null))
            errors.Add("Autosave interval and count cannot be set when autosave is off.");
        if (AutosaveIntervalDays != null || AutosaveCount != null)
        {
            var check = new AutosaveSettings
            {
                IntervalDays = AutosaveIntervalDays ?? AutosaveSettings.DefaultIntervalDays,
                Count = AutosaveCount ?? AutosaveSettings.DefaultCount,
            };
            if (check.Validate() is { } autosaveError)
                errors.Add(autosaveError);
        }
        return errors;
    }

    /// <summary>The browser UI's port and bind address; null when they can be used.</summary>
    public static string? ValidateWeb(int port, string? bind)
    {
        if (port is < 1 or > 65535) return "The web port must be between 1 and 65535.";
        if (!IsValidBind(bind)) return "The web bind address must be an IP address, such as 127.0.0.1 (this computer only) or 0.0.0.0 (every network).";
        return null;
    }

    /// <summary>An IPv4 or IPv6 literal (the server parses it with <see cref="IPAddress.Parse(string)"/>).</summary>
    public static bool IsValidBind(string? bind)
        => !string.IsNullOrWhiteSpace(bind)
           && IPAddress.TryParse(bind.Trim(), out var address)
           && address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
           // IPAddress.TryParse accepts "1" as 0.0.0.1: insist on the dotted or colon form.
           && (bind.Contains('.') || bind.Contains(':'));

    /// <summary>The server's <c>--sm-consent</c> value: none, all or N%.</summary>
    public static string FormatSmConsent(SmConsentThreshold t) => t.Kind switch
    {
        SmConsentThresholdKind.None => "none",
        SmConsentThresholdKind.All => "all",
        _ => t.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%",
    };

    /// <summary>The server's <c>--sm-empty-wait</c> value: <c>0</c>, or a compact duration (<c>5s</c>, <c>30m</c>, <c>1h</c>,
    /// <c>1h30m</c>, <c>1d</c>) that <see cref="Pulsar4X.Api.SmConsentPolicy.TryParseDuration"/> accepts.</summary>
    public static string FormatEmptyWait(int seconds)
    {
        if (seconds <= 0) return "0";
        int d = seconds / 86400; seconds %= 86400;
        int h = seconds / 3600; seconds %= 3600;
        int m = seconds / 60; int s = seconds % 60;
        return (d > 0 ? d + "d" : "") + (h > 0 ? h + "h" : "") + (m > 0 ? m + "m" : "") + (s > 0 ? s + "s" : "");
    }

    /// <summary>Player-facing duration: "no wait", "1 hour", "30 minutes", "5 seconds", "1 hour 30 minutes".</summary>
    public static string DescribeEmptyWait(int seconds)
    {
        if (seconds <= 0) return "no wait";
        int d = seconds / 86400; seconds %= 86400;
        int h = seconds / 3600; seconds %= 3600;
        int m = seconds / 60; int s = seconds % 60;
        var parts = new List<string>();
        if (d > 0) parts.Add(d == 1 ? "1 day" : d + " days");
        if (h > 0) parts.Add(h == 1 ? "1 hour" : h + " hours");
        if (m > 0) parts.Add(m == 1 ? "1 minute" : m + " minutes");
        if (s > 0) parts.Add(s == 1 ? "1 second" : s + " seconds");
        return string.Join(" ", parts);
    }

    public static bool TryParseEmptyWait(string? text, out int seconds)
        => Pulsar4X.Api.SmConsentPolicy.TryParseDuration(text, out seconds);

    /// <summary>"3, 5" → [3, 5]; blank → null (every human faction). False with a message on anything else.</summary>
    public static bool TryParseSlots(string? text, out IReadOnlyList<int>? slots, out string? error)
    {
        slots = null; error = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var list = new List<int>();
        foreach (var part in text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int id) || id <= 0)
            {
                error = $"\"{part}\" is not a faction id.";
                return false;
            }
            list.Add(id);
        }
        slots = list;
        return true;
    }

    /// <summary>Slots as the text field shows them ("" for every human faction).</summary>
    public static string FormatSlots(IReadOnlyList<int>? slots)
        => slots == null ? "" : string.Join(", ", slots);
}

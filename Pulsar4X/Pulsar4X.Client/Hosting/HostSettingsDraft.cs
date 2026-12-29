using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>The SM consent selector's entries, in the order the combo shows them (FromSave last, Host a Save only).</summary>
public enum SmConsentChoice { None, Percent, All, FromSave }

/// <summary>The settings panel's editable fields (ImGui edits them by ref); <see cref="TryBuild"/> turns them into
/// <see cref="HostSettings"/>.</summary>
public sealed class HostSettingsDraft
{
    public int Port = HostSettings.DefaultPort;
    public string Bind = HostSettings.DefaultBind;
    public string SlotsText = "";
    public bool AutoJoin = true;
    public bool RequireModHash = true;
    public string PlayerName = "Host";

    /// <summary>The SM consent selector: None, N% or All, or "keep the save's" (Host a Save only).</summary>
    // New Game defaults: 75% of connected players, 60 s vote, 1 h empty-server wait (same as a fresh server game).
    public SmConsentChoice SmChoice = SmConsentChoice.Percent;
    public int SmPercent = HostSettings.NewGamePercent;
    public int SmTimeoutSeconds = HostSettings.DefaultSmTimeoutSeconds;
    public string EmptyServerWaitText = "1h";

    /// <summary>When false (Host a Save default), omit autosave flags so the server keeps the save's settings.
    /// New Game always sets this true and writes the engine defaults (on, every day, three files) unless changed.</summary>
    public bool AutosaveOverride = true;
    public bool AutosaveEnabled = true;
    public int AutosaveIntervalDays = AutosaveSettings.DefaultIntervalDays;
    public int AutosaveCount = AutosaveSettings.DefaultCount;

    /// <summary>The browser UI to serve beside the game port.</summary>
    public HostWebDraft Web = new();

    /// <summary>When false (the default), omit the time-rule flags so the server keeps the save's clock and halt rules (a new
    /// game's: the host-controlled clock).</summary>
    public bool TimeRulesOverride;
    public HostTimeRulesDraft Time = new();

    /// <summary>The host plays no empire. Auto-join is then off whatever its box says.</summary>
    public bool HostOnly;

    /// <summary>When false (Host a Save default), omit the new-empire flags so the server keeps the save's rules. New Game sets it.</summary>
    public bool NewEmpiresOverride;
    public bool NewEmpiresEnabled;
    public NewEmpireSpawn NewEmpireSpawn = NewEmpireSpawn.Fresh;
    public int NewEmpirePremades = DefaultPremades;
    public bool NewEmpiresMidGame;
    public int NewEmpireHostTimeoutSeconds = NewEmpirePolicy.DefaultHostTimeoutSeconds;

    /// <summary>How many starts "pre-made" sets aside unless the host says otherwise.</summary>
    public const int DefaultPremades = 4;

    /// <summary>The settings, or null with the problems in <paramref name="errors"/>.</summary>
    public HostSettings? TryBuild(IReadOnlyCollection<int>? humanFactionIds, out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        if (!HostSettings.TryParseSlots(SlotsText, out var slots, out var slotError))
            list.Add(slotError!);
        var settings = new HostSettings
        {
            Port = Port,
            Bind = (Bind ?? "").Trim(),
            Slots = slots,
            AutoJoin = AutoJoin && !HostOnly,
            HostOnly = HostOnly,
            NewEmpires = NewEmpiresOverride
                ? new NewEmpirePolicy
                {
                    HostOnly = HostOnly, Enabled = NewEmpiresEnabled, AllowMidGame = NewEmpiresMidGame, Spawn = NewEmpireSpawn,
                    Premades = NewEmpirePremades, HostTimeoutSeconds = NewEmpireHostTimeoutSeconds,
                }
                : null,
            RequireModHash = RequireModHash,
            PlayerName = (PlayerName ?? "").Trim(),
            SmConsent = SmChoice switch
            {
                SmConsentChoice.FromSave => null,
                SmConsentChoice.None => new SmConsentThreshold(SmConsentThresholdKind.None),
                SmConsentChoice.All => new SmConsentThreshold(SmConsentThresholdKind.All),
                _ => new SmConsentThreshold(SmConsentThresholdKind.Percent, SmPercent),
            },
            // "Keep the save's setting" leaves all three flags out so the server uses the save (None for a legacy save).
            SmTimeoutSeconds = SmChoice == SmConsentChoice.FromSave ? null : SmTimeoutSeconds,
            EmptyServerWaitSeconds = EmptyWaitSeconds(out var waitError),
            AutosaveEnabled = AutosaveOverride ? AutosaveEnabled : null,
            AutosaveIntervalDays = AutosaveOverride && AutosaveEnabled ? AutosaveIntervalDays : null,
            AutosaveCount = AutosaveOverride && AutosaveEnabled ? AutosaveCount : null,
            WebEnabled = Web.Enabled,
            WebPort = Web.Port,
            WebBind = Web.Bind,
            WebNewcomers = Web.Enabled && Web.Newcomers,
            TimeRules = TimeRulesOverride ? Time.Build() : null,
        };
        if (waitError != null) list.Add(waitError);
        list.AddRange(settings.Validate(humanFactionIds));
        errors = list;
        return list.Count == 0 ? settings : null;
    }

    private int? EmptyWaitSeconds(out string? error)
    {
        error = null;
        if (SmChoice == SmConsentChoice.FromSave) return null;
        if (!HostSettings.TryParseEmptyWait(EmptyServerWaitText, out int seconds))
        {
            error = "The empty-server SM wait must be 0, a number of seconds, or a duration such as 1h, 30m or 5s (up to 7 days).";
            return 0;
        }
        return seconds;
    }
}

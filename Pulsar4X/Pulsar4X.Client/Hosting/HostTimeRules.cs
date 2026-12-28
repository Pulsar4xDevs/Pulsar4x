using System;
using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>How the hosted game's clock runs (the server's <see cref="TimePolicy"/>: no chunks and no persistent clock, chunks, or
/// the persistent clock).</summary>
public enum HostClockMode
{
    /// <summary>The host starts, pauses and steps the clock (the classic game).</summary>
    HostControlled = 0,
    /// <summary>Simultaneous turns: the clock is held, and a chunk of game time runs once a day at a set time.</summary>
    Chunks = 1,
    /// <summary>The persistent clock: game time passes at a fixed rate, day and night, and no player can stop it.</summary>
    Realtime = 2,
}

/// <summary>
/// The time rules a host chooses, at launch (passed as Server.Host flags) or live in the console (sent as a
/// <see cref="TimePolicy"/> over the admin channel). Pure data; <see cref="Validate"/> uses the server's own checks.
/// </summary>
public sealed record HostTimeRules
{
    public HostClockMode Mode { get; init; } = HostClockMode.HostControlled;

    /// <summary>Game seconds each real second, for <see cref="HostClockMode.Realtime"/>.</summary>
    public double RealtimeRate { get; init; } = DefaultRealtimeRate;

    /// <summary>Game days one chunk runs, for <see cref="HostClockMode.Chunks"/>.</summary>
    public int ChunkDays { get; init; } = 30;
    /// <summary>Daily start time, HH:mm, in <see cref="ChunkZone"/>.</summary>
    public string ChunkAt { get; init; } = "00:00";
    public string ChunkZone { get; init; } = "UTC";
    public ChunkEventBehaviour ChunkOnEvent { get; init; } = ChunkEventBehaviour.Ignore;

    public HaltTrigger Trigger { get; init; } = HaltTrigger.Any;
    public HaltResponse Response { get; init; } = HaltResponse.Pause;
    public double SlowdownFactor { get; init; } = 0.05;
    public int SlowdownSeconds { get; init; } = 120;
    public bool GuestsMayPause { get; init; } = true;
    /// <summary>Null = no limit.</summary>
    public int? MaxPauseMinutes { get; init; }

    public const double DefaultRealtimeRate = 60;

    /// <summary>The persistent clock's quick choices.</summary>
    public static readonly (string Label, double Rate)[] RealtimePresets =
    {
        ("1 second a second (true real time)", 1),
        ("1 minute a second", 60),
        ("10 minutes a second", 600),
        ("1 hour a second", 3600),
        ("1 day a second", 86400),
    };

    /// <summary>The rules a policy has. Fields the policy does not use keep their defaults (a 30-day chunk, 60x).</summary>
    public static HostTimeRules FromPolicy(TimePolicy p)
    {
        var rules = new HostTimeRules
        {
            Mode = p.RealtimeRate != null ? HostClockMode.Realtime : p.Chunks != null ? HostClockMode.Chunks : HostClockMode.HostControlled,
            RealtimeRate = p.RealtimeRate ?? DefaultRealtimeRate,
            Trigger = p.Trigger,
            Response = p.Response,
            SlowdownFactor = p.SlowdownFactor,
            SlowdownSeconds = p.SlowdownRealSeconds,
            GuestsMayPause = p.GuestsMayPause,
            MaxPauseMinutes = p.MaxPauseRealMinutes,
        };
        if (p.Chunks is { } c)
            rules = rules with
            {
                ChunkDays = (int)Math.Max(1, Math.Round(c.GameTime.TotalDays)),
                ChunkAt = c.DailyAt,
                ChunkZone = c.TimeZoneId,
                ChunkOnEvent = c.OnEvent,
            };
        return rules;
    }

    /// <summary>The policy to send: <paramref name="current"/> (the server's) with these rules. Its chunk catch-up settings and
    /// version are kept.</summary>
    public TimePolicy ToPolicy(TimePolicy? current = null)
    {
        var basis = current ?? new TimePolicy();
        return basis with
        {
            Trigger = Trigger,
            Response = Response,
            SlowdownFactor = SlowdownFactor,
            SlowdownRealSeconds = SlowdownSeconds,
            GuestsMayPause = GuestsMayPause,
            MaxPauseRealMinutes = MaxPauseMinutes,
            RealtimeRate = Mode == HostClockMode.Realtime ? RealtimeRate : null,
            Chunks = Mode != HostClockMode.Chunks ? null : (basis.Chunks ?? new ChunkSchedule()) with
            {
                GameTime = TimeSpan.FromDays(ChunkDays),
                DailyAt = (ChunkAt ?? "").Trim(),
                TimeZoneId = (ChunkZone ?? "").Trim(),
                OnEvent = ChunkOnEvent,
            },
        };
    }

    /// <summary>Null when the rules can be used; otherwise why not, in the server's words.</summary>
    public string? Validate()
    {
        if (Mode == HostClockMode.Chunks && ChunkDays is < 1 or > 3650) return "A chunk must run between 1 and 3650 game days.";
        return ToPolicy().Validate();
    }

    /// <summary>
    /// The Server.Host flags that give a game these rules, whatever its save had: the clock mode (<c>--realtime-rate</c>,
    /// <c>--no-chunks</c>, or <c>--chunk-days</c>, <c>--chunk-at</c>, <c>--chunk-zone</c>, <c>--chunk-on-event</c>), then the halt
    /// rules (<c>--halt-trigger</c>, <c>--halt-response</c>, <c>--slowdown-factor</c>, <c>--slowdown-seconds</c>,
    /// <c>--guest-pause</c> / <c>--no-guest-pause</c>, <c>--max-pause-minutes</c>, 0 = no limit).
    /// </summary>
    public IReadOnlyList<string> ToArguments()
    {
        var inv = CultureInfo.InvariantCulture;
        var args = new List<string>();
        switch (Mode)
        {
            case HostClockMode.Realtime:
                args.Add("--no-chunks");
                args.Add("--realtime-rate"); args.Add(RealtimeRate.ToString("R", inv));
                break;
            case HostClockMode.Chunks:
                args.Add("--realtime-rate"); args.Add("0");
                args.Add("--chunk-days"); args.Add(ChunkDays.ToString(inv));
                args.Add("--chunk-at"); args.Add(ChunkAt.Trim());
                args.Add("--chunk-zone"); args.Add(ChunkZone.Trim());
                args.Add("--chunk-on-event"); args.Add(ChunkOnEvent.ToString());
                break;
            default:
                args.Add("--realtime-rate"); args.Add("0");
                args.Add("--no-chunks");
                break;
        }
        args.Add("--halt-trigger"); args.Add(Trigger.ToString());
        args.Add("--halt-response"); args.Add(Response.ToString());
        args.Add("--slowdown-factor"); args.Add(SlowdownFactor.ToString("R", inv));
        args.Add("--slowdown-seconds"); args.Add(SlowdownSeconds.ToString(inv));
        args.Add(GuestsMayPause ? "--guest-pause" : "--no-guest-pause");
        args.Add("--max-pause-minutes"); args.Add((MaxPauseMinutes ?? 0).ToString(inv));
        return args;
    }

    /// <summary>One line for the console: "Persistent clock: 1 minute a second", "Chunks: 30 game days daily at 00:00 (UTC)".</summary>
    public string DescribeMode() => Mode switch
    {
        HostClockMode.Realtime => "Persistent clock: " + DescribeRate(RealtimeRate),
        HostClockMode.Chunks => $"Chunks: {ChunkDays} game day(s) daily at {ChunkAt} ({ChunkZone})",
        _ => "Host-controlled clock",
    };

    /// <summary>"1 minute a second" for a preset, else "N game seconds a second".</summary>
    public static string DescribeRate(double rate)
    {
        foreach (var (label, r) in RealtimePresets)
            if (r == rate) return label;
        return rate.ToString("0.###", CultureInfo.InvariantCulture) + " game seconds a second";
    }
}

/// <summary>The time-rules fields as ImGui edits them (by ref). Shared by the launch settings and the console.</summary>
public sealed class HostTimeRulesDraft
{
    public int Mode = (int)HostClockMode.HostControlled;
    public double RealtimeRate = HostTimeRules.DefaultRealtimeRate;
    public int ChunkDays = 30;
    public string ChunkAt = "00:00";
    public string ChunkZone = "UTC";
    public int ChunkOnEvent = (int)ChunkEventBehaviour.Ignore;
    public int Trigger = (int)HaltTrigger.Any;
    public int Response = (int)HaltResponse.Pause;
    public double SlowdownFactor = 0.05;
    public int SlowdownSeconds = 120;
    public bool GuestsMayPause = true;
    /// <summary>0 = no limit.</summary>
    public int MaxPauseMinutes;

    public static HostTimeRulesDraft From(HostTimeRules r) => new()
    {
        Mode = (int)r.Mode,
        RealtimeRate = r.RealtimeRate,
        ChunkDays = r.ChunkDays,
        ChunkAt = r.ChunkAt,
        ChunkZone = r.ChunkZone,
        ChunkOnEvent = (int)r.ChunkOnEvent,
        Trigger = (int)r.Trigger,
        Response = (int)r.Response,
        SlowdownFactor = r.SlowdownFactor,
        SlowdownSeconds = r.SlowdownSeconds,
        GuestsMayPause = r.GuestsMayPause,
        MaxPauseMinutes = r.MaxPauseMinutes ?? 0,
    };

    public HostTimeRules Build() => new()
    {
        Mode = (HostClockMode)Mode,
        RealtimeRate = RealtimeRate,
        ChunkDays = ChunkDays,
        ChunkAt = (ChunkAt ?? "").Trim(),
        ChunkZone = (ChunkZone ?? "").Trim(),
        ChunkOnEvent = (ChunkEventBehaviour)ChunkOnEvent,
        Trigger = (HaltTrigger)Trigger,
        Response = (HaltResponse)Response,
        SlowdownFactor = SlowdownFactor,
        SlowdownSeconds = SlowdownSeconds,
        GuestsMayPause = GuestsMayPause,
        MaxPauseMinutes = MaxPauseMinutes <= 0 ? null : MaxPauseMinutes,
    };
}

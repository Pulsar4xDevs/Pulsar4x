namespace Pulsar4X.Api;

/// <summary>
/// How an engine's main-thruster sound is made (the client synthesizes it; there are no sound files). Set per engine
/// template by an optional <c>ThrusterSound</c> block in the mod data (<c>TemplateFiles/engines.json</c>); every field left
/// out keeps its default here, and a template with no block uses <see cref="Default"/>. Carried to the client on
/// <see cref="ThrustView.Sound"/>. See docs/design/audio.md.
/// </summary>
public sealed record ThrusterSoundProfile
{
    /// <summary>The profile of an engine whose template has no <c>ThrusterSound</c> block: a plain chemical roar.</summary>
    public static readonly ThrusterSoundProfile Default = new();

    /// <summary>Centre of the low rumble at full throttle, Hz (deep: 20 to 80).</summary>
    public double RumbleHz { get; init; } = 38;

    /// <summary>Loudness of the low rumble, 0 to 1.</summary>
    public double RumbleLevel { get; init; } = 0.7;

    /// <summary>Loudness of the broadband hiss (the exhaust), 0 to 1.</summary>
    public double HissLevel { get; init; } = 0.3;

    /// <summary>Low-pass cutoff of the hiss at full throttle, Hz: lower is a duller roar, higher a brighter hiss.</summary>
    public double HissCutoffHz { get; init; } = 2200;

    /// <summary>A steady tone (an electric drive's hum or whine), Hz; 0 for none.</summary>
    public double ToneHz { get; init; } = 0;

    /// <summary>Loudness of the tone, 0 to 1. Unused while <see cref="ToneHz"/> is 0.</summary>
    public double ToneLevel { get; init; } = 0;

    /// <summary>How much the pitch (rumble, cutoff and tone) drops at low throttle, 0 to 1: at throttle t the pitch is
    /// 1 − PitchByThrottle·(1 − t) of full.</summary>
    public double PitchByThrottle { get; init; } = 0.3;

    /// <summary>How much the loudness drops at low throttle, 0 to 1: at throttle t the gain is 1 − GainByThrottle·(1 − t).</summary>
    public double GainByThrottle { get; init; } = 0.5;

    /// <summary>Depth of the slow random loudness flicker, 0 (steady) to 1.</summary>
    public double Flicker { get; init; } = 0.08;

    /// <summary>Rate of the flicker, Hz.</summary>
    public double FlickerHz { get; init; } = 5;

    /// <summary>Sparse crackle (pops in the exhaust), 0 (none) to 1. Leave 0 for a smooth vacuum plume.</summary>
    public double Crackle { get; init; } = 0;

    /// <summary>Overall loudness of this engine, 0 to 2.</summary>
    public double Gain { get; init; } = 1;
}

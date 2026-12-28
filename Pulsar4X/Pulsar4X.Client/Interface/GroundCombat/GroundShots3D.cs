using System;
using System.Collections.Generic;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The way a round or missile goes from where it is fired to where it comes down.</summary>
public enum GroundPath
{
    /// <summary>All but straight.</summary>
    Flat,
    /// <summary>A shell in a high arc.</summary>
    Lobbed,
    /// <summary>A guided missile that climbs, flies on and dives on the roof.</summary>
    Dive,
    /// <summary>A round from orbit at a slant.</summary>
    Slant,
    /// <summary>A missile from orbit that crosses the field, noses over and falls on the roof.</summary>
    RoofFromOrbit,
    /// <summary>A missile from orbit that comes almost straight down, faster and faster, to go deep.</summary>
    BunkerFromOrbit,
}

/// <summary>
/// What flies and burns within a beat, by the share of the beat that has gone, 0 to 1. A clash keeps only what happened in a beat, not when in it, so the
/// rounds of a beat are spread over it. All of it has burst by the end.
/// </summary>
public static class GroundShots3D
{
    /// <summary>When rounds leave, how long they fly and how long the burst lasts, as shares of a beat.</summary>
    public static (float LastLeaves, float Flies, float Bursts) Timing(GroundPath path) => path switch
    {
        GroundPath.Flat => (0.66f, 0.15f, 0.18f),
        GroundPath.Lobbed => (0.28f, 0.46f, 0.24f),
        GroundPath.Dive => (0.18f, 0.52f, 0.28f),
        _ => (0.20f, 0.42f, 0.36f),
    };

    /// <summary>How far a round is on its way, and its burst after that, each 0 to 1; -1 for one that is not in the air, or does not burst, now.</summary>
    /// <param name="salt">Puts the rounds of one pair out of step with those of another.</param>
    public static (float Flight, float Burst) Phase(GroundPath path, int round, int rounds, int salt, float t)
    {
        var (last, flies, bursts) = Timing(path);
        float since = t - last * (round + GroundRelief.Chance(salt, round)) / Math.Max(1, rounds);
        return (since >= 0 && since < flies ? since / flies : -1, since >= flies && since < flies + bursts ? (since - flies) / bursts : -1);
    }

    /// <summary>Where a round starts: for one from orbit high over the field, else where it is fired.</summary>
    public static Vector3 Start(GroundPath path, Vector3 from, Vector3 to) => path switch
    {
        GroundPath.Slant => to + new Vector3(-900, 700, 2400),
        GroundPath.RoofFromOrbit => to + new Vector3(-2100, 700, 1500),
        GroundPath.BunkerFromOrbit => to + new Vector3(-160, 120, 3000),
        _ => from,
    };

    /// <summary>The highest that an arc goes over the line between its ends, metres.</summary>
    public static float Rise(GroundPath path, Vector3 from, Vector3 to)
    {
        float length = Vector3.Distance(from, to);
        return path switch
        {
            GroundPath.Flat => 0.004f * length,
            GroundPath.Lobbed => Math.Clamp(0.32f * length, 60, 1500),
            GroundPath.Dive => Math.Clamp(0.34f * length, 60, 700),
            _ => 0,
        };
    }

    /// <summary>Where a round is when it has gone this share of its way.</summary>
    public static Vector3 At(GroundPath path, Vector3 from, Vector3 to, float share)
    {
        from = Start(path, from, to);
        float rise = Rise(path, from, to), left = 1 - share;
        // Between its ends by way of two points that draw it.
        Vector3 Bent(Vector3 a, Vector3 b, float s) => (1 - s) * (1 - s) * (1 - s) * from + 3 * s * (1 - s) * (1 - s) * a + 3 * s * s * (1 - s) * b + s * s * s * to;
        switch (path)
        {
            case GroundPath.Dive:
                return Bent(Vector3.Lerp(from, to, 0.12f) + new Vector3(0, 0, 1.3f * rise), to + new Vector3(0, 0, 1.3f * rise), share);
            case GroundPath.RoofFromOrbit:
                return Bent(Vector3.Lerp(from, to with { Z = from.Z }, 0.5f), to + new Vector3(0, 0, 1700), share);
            case GroundPath.BunkerFromOrbit:
                return Vector3.Lerp(from, to, share * share);
            default:
                return Vector3.Lerp(from, to, share) + new Vector3(0, 0, 4 * rise * share * left);
        }
    }

    public static GroundPath PathOf(AttackProfile profile) => profile switch
    {
        AttackProfile.TopAttack => GroundPath.RoofFromOrbit,
        AttackProfile.BunkerBuster => GroundPath.BunkerFromOrbit,
        _ => GroundPath.Slant,
    };

    /// <summary>How bright a laser's pulse is at a moment of the beat, 0 to 1: three pulses to a beat.</summary>
    public static float Pulse(float t, int salt)
    {
        float at = (t * 3 + GroundRelief.Chance(salt, 7) * 0.4f) % 1;
        return at < 0.75f ? MathF.Min(1, MathF.Min(at / 0.06f, (0.75f - at) / 0.2f)) : 0;
    }

    /// <summary>
    /// What is left of a beam after each stretch of its way: 1 where it starts and <paramref name="share"/> where it ends. It loses a little in the air
    /// all along and the rest where the smoke is.
    /// </summary>
    /// <param name="smoke">How thick the smoke is in each stretch.</param>
    public static float[] BeamLeft(IReadOnlyList<float> smoke, float share)
    {
        float air = 0.04f, sum = 0, gone = 0;
        foreach (float thick in smoke)
            sum += thick + air;
        // A beam of which nothing arrives still has to be drawn.
        share = Math.Clamp(share, 0.001f, 1);
        var left = new float[smoke.Count + 1];
        left[0] = 1;
        for (int i = 0; i < smoke.Count; i++)
        {
            gone += smoke[i] + air;
            left[i + 1] = MathF.Pow(share, gone / sum);
        }
        return left;
    }

    /// <summary>How thick the smoke is in every cell at a moment, 0 to 1: from what lay there at the end of the beat before to the end of this one.</summary>
    /// <param name="cells">What was given for the moment before, to be used again.</param>
    public static float[] Smoke(GroundClashView clash, int beat, float t, float[]? cells = null)
    {
        cells ??= new float[clash.Map.HeightM.Length];
        Array.Clear(cells);
        foreach (var smoke in clash.Smoke)
        {
            float part = smoke.Beat == beat ? t : smoke.Beat == beat - 1 ? 1 - t : 0;
            for (int i = 0; part > 0 && i < smoke.Cells.Count; i++)
                cells[smoke.Cells[i]] += part * smoke.Levels[i] / 100f;
        }
        return cells;
    }
}

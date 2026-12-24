using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;

namespace Pulsar4X.DoomAsteroid;

/// <summary>A body's closest approach to its target: when, how far from the target's centre, and the speed between them.</summary>
public readonly record struct DoomEncounter(DateTime At, double DistanceM, double RelativeSpeedMs);

/// <summary>
/// A tracked doom body's chance of hitting its target (the splitting doom asteroid plan, decision 3: no forecast of what a weapon will
/// do; each body shows its own chance instead). <paramref name="Chance"/> 0..1; <paramref name="SigmaM"/> the spread of its predicted
/// miss distance; <paramref name="Firmness"/> "rough", "firming" or "firm".
/// </summary>
public readonly record struct DoomChance(double Chance, double SigmaM, string Firmness, double MissM, double CaptureM);

/// <summary>
/// Tracking the doom asteroid and its pieces: each body's closest approach to the target from its own orbit (<see cref="Encounter"/>),
/// and its chance of hitting (<see cref="ChanceOf"/>). The chance is the share of the body's possible orbits, spread by how long it has
/// been tracked, that pass within the target's capture radius: rough at first, firm after a few months of tracking. A hit or a split
/// resets the tracking. It never reads the interior, so a survey tells the player about the rock, not about a strike.
/// </summary>
public static class DoomTracking
{
    /// <summary>The window searched round the expected date for a closest approach.</summary>
    public static readonly TimeSpan EncounterWindow = TimeSpan.FromDays(30);

    /// <summary>
    /// The closest approach of <paramref name="body"/> to <paramref name="target"/> (both orbiting the same parent) within
    /// <see cref="EncounterWindow"/> of <paramref name="around"/>, not before <paramref name="from"/>: hourly samples, then refined to
    /// a second. Null when they orbit different parents.
    /// </summary>
    public static DoomEncounter? Encounter(OrbitDB body, OrbitDB target, DateTime from, DateTime around)
    {
        if (body.Parent == null || target.Parent == null || body.Parent.Id != target.Parent.Id)
            return null;
        var lo = around - EncounterWindow < from ? from : around - EncounterWindow;
        var hi = around + EncounterWindow;
        if (hi <= lo)
            hi = lo + TimeSpan.FromHours(2);
        double Distance(double s) => Separation(body, target, lo.AddSeconds(s));
        double span = (hi - lo).TotalSeconds;
        double best = 0, bestD = double.MaxValue;
        for (double s = 0; s <= span; s += 3600)
        {
            double d = Distance(s);
            if (d < bestD)
            {
                bestD = d;
                best = s;
            }
        }
        // Golden-section search over the hours either side.
        double a = Math.Max(0, best - 3600), b = Math.Min(span, best + 3600);
        const double g = 0.6180339887498949;
        double c = b - g * (b - a), e = a + g * (b - a);
        double fc = Distance(c), fe = Distance(e);
        while (b - a > 1)
        {
            if (fc < fe)
            {
                b = e; e = c; fe = fc;
                c = b - g * (b - a); fc = Distance(c);
            }
            else
            {
                a = c; c = e; fc = fe;
                e = a + g * (b - a); fe = Distance(e);
            }
        }
        double at = (a + b) / 2;
        if (Distance(at) > bestD)
            at = best;
        var when = lo.AddSeconds(at);
        var dv = OrbitMath.InstantaneousOrbitalVelocityVector_m(body, when) - OrbitMath.InstantaneousOrbitalVelocityVector_m(target, when);
        return new DoomEncounter(when, Separation(body, target, when), dv.Length());
    }

    static double Separation(OrbitDB a, OrbitDB b, DateTime at) => (OrbitMath.GetPosition(a, at) - OrbitMath.GetPosition(b, at)).Length();

    /// <summary>The target's capture radius for a tracked body: <see cref="DoomAsteroidDamage.MissRadiusFactor"/> target radii.</summary>
    /// <summary>
    /// <paramref name="factionId"/> tracks this doom body: a sensor contact on it (made if missing), pushed to the faction's
    /// clients at once as a missile contact is, so the map shows it with its chance and fire control can aim at it. A sensor
    /// scan's own contacts are not pushed (see agent-notes), so the pieces of a split need this to appear.
    /// </summary>
    public static void Track(Entity body, int factionId, DateTime at)
    {
        var manager = body.Manager!;
        if (!manager.Game.Factions.TryGetValue(factionId, out var faction))
            return;
        var contacts = manager.GetSensorContacts(factionId);
        if (!contacts.SensorContactExists(body.Id))
            contacts.AddContact(new SensorContact(faction, body, at));
        manager.PublishContactChange(factionId, body.Id, true);
    }

    public static double CaptureRadiusM(double targetRadiusM) => DoomAsteroidDamage.MissRadiusFactor * targetRadiusM;

    /// <summary>
    /// The spread (1 σ) of <paramref name="doom"/>'s predicted miss distance at <paramref name="now"/>, m: the floor plus its spread when
    /// tracking began, shrinking by e every <see cref="AsteroidInteriorBlueprint.FirmUpDays"/> of tracking.
    /// </summary>
    public static double UncertaintyM(DoomsdayAsteroidDB doom, DateTime now, AsteroidInteriorBlueprint s)
    {
        double start = doom.UncertaintyStartM > 0 ? doom.UncertaintyStartM : s.InitialMissUncertaintyM;
        var since = doom.TrackedSince == default ? now : doom.TrackedSince;
        double days = Math.Max(0, (now - since).TotalDays);
        return s.MissUncertaintyFloorM + start * Math.Exp(-days / Math.Max(s.FirmUpDays, 1e-6));
    }

    /// <summary>
    /// The spread a hit or split starts tracking at: what an unknown push of <paramref name="pushMs"/> does to the miss by the encounter
    /// (3 Δv t, <see cref="DoomAsteroidDamage.AlongTrackFactor"/>), at least the floor.
    /// </summary>
    public static double ResetUncertaintyM(double pushMs, DateTime now, DateTime encounter, AsteroidInteriorBlueprint s)
        => Math.Max(s.MissUncertaintyFloorM, DoomAsteroidDamage.AlongTrackFactor * Math.Abs(pushMs) * Math.Max(0, (encounter - now).TotalSeconds));

    /// <summary>Starts tracking <paramref name="doom"/>'s orbit afresh at <paramref name="now"/> after a push of <paramref name="pushMs"/>.</summary>
    public static void Reset(DoomsdayAsteroidDB doom, double pushMs, DateTime now, AsteroidInteriorBlueprint s)
    {
        doom.TrackedSince = now;
        doom.UncertaintyStartM = ResetUncertaintyM(pushMs, now, doom.PredictedImpactDate, s);
    }

    /// <summary>
    /// <paramref name="body"/>'s chance of hitting its target at <paramref name="now"/>: 1 once it has hit, 0 once split (its pieces
    /// carry it on); else the share of its possible miss distances (centred on <see cref="DoomAsteroidDamage.PredictedMissDistanceM"/>,
    /// spread by <see cref="UncertaintyM"/>) inside the capture radius.
    /// </summary>
    public static DoomChance ChanceOf(Entity body, DateTime now)
    {
        if (!body.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var s = AsteroidInteriorGenerator.Settings(body.Manager?.Game);
        double capture = CaptureRadiusM(DoomAsteroidDamage.TargetRadiusM(doom));
        double miss = DoomAsteroidDamage.PredictedMissDistanceM(doom, now);
        if (doom.State == DoomAsteroidState.Impacted)
            return new DoomChance(1, 0, "firm", 0, capture);
        if (doom.State == DoomAsteroidState.Split)
            return new DoomChance(0, 0, "firm", miss, capture);
        double sigma = UncertaintyM(doom, now, s);
        return new DoomChance(HitChance(miss, sigma, capture), sigma, Firmness(sigma, capture), miss, capture);
    }

    /// <summary>"firm" within a third of the capture radius, "firming" within three, else "rough".</summary>
    public static string Firmness(double sigmaM, double captureM) => sigmaM <= captureM / 3 ? "firm" : sigmaM <= 3 * captureM ? "firming" : "rough";

    /// <summary>
    /// The chance that a miss distance spread round <paramref name="missM"/> (a 2D normal of <paramref name="sigmaM"/> in the target
    /// plane) falls inside <paramref name="captureM"/>: the Rice distribution's CDF, integrated numerically.
    /// </summary>
    public static double HitChance(double missM, double sigmaM, double captureM)
    {
        if (!(captureM > 0))
            return 0;
        if (!(sigmaM > 0))
            return missM < captureM ? 1 : 0;
        if (sigmaM < captureM / 50)
            return NormalCdf((captureM - missM) / sigmaM);
        const int steps = 2000;
        double h = captureM / steps, sum = 0, s2 = sigmaM * sigmaM;
        for (int i = 0; i <= steps; i++)
        {
            double r = i * h;
            double f = r / s2 * Math.Exp(-(r - missM) * (r - missM) / (2 * s2)) * I0e(r * missM / s2);
            sum += (i == 0 || i == steps ? 1 : i % 2 == 1 ? 4 : 2) * f;
        }
        return Math.Clamp(sum * h / 3, 0, 1);
    }

    /// <summary>The share of a debris cloud of <paramref name="cloudRadiusM"/> whose centre passes <paramref name="centreMissM"/> from the
    /// target that the target sweeps up: min(1, (R_capture / R_cloud)²), none when the centre passes beyond both radii.</summary>
    public static double CloudShare(double cloudRadiusM, double centreMissM, double captureM)
    {
        if (centreMissM > cloudRadiusM + captureM)
            return 0;
        if (cloudRadiusM <= captureM)
            return 1;
        return Math.Min(1, captureM * captureM / (cloudRadiusM * cloudRadiusM));
    }

    /// <summary>e^-x I0(x) for x ≥ 0 (Abramowitz &amp; Stegun 9.8.1, 9.8.2).</summary>
    static double I0e(double x)
    {
        if (x <= 3.75)
        {
            double t = x / 3.75;
            t *= t;
            return Math.Exp(-x) * (1 + t * (3.5156229 + t * (3.0899424 + t * (1.2067492 + t * (0.2659732 + t * (0.0360768 + t * 0.0045813))))));
        }
        double u = 3.75 / x;
        return (0.39894228 + u * (0.01328592 + u * (0.00225319 + u * (-0.00157565 + u * (0.00916281 + u * (-0.02057706 + u * (0.02635537
            + u * (-0.01647633 + u * 0.00392377)))))))) / Math.Sqrt(x);
    }

    /// <summary>The standard normal CDF (Abramowitz &amp; Stegun 7.1.26 for erf).</summary>
    static double NormalCdf(double z)
    {
        double x = Math.Abs(z) / Math.Sqrt(2);
        double t = 1 / (1 + 0.3275911 * x);
        double erf = 1 - t * (0.254829592 + t * (-0.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429)))) * Math.Exp(-x * x);
        return z >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
    }
}

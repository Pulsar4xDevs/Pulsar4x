using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Who of a vehicle's crew does what. The design has crew members and no more: they take the jobs in a fixed order, a driver, a gunner, a loader
/// where the main gun needs one, and a commander. A gun without an engine needs no driver. With too few of them some jobs are left undone, and
/// <see cref="ClashState"/> has what that costs. Soldiers and aircraft have nothing to do with it.
/// </summary>
/// <param name="Crew">How many there are; 0 for a soldier or an aircraft.</param>
/// <param name="Driven">It has an engine, and so somebody has to drive it.</param>
/// <param name="NeedsLoader">Its main gun is slower when nobody does nothing but load it.</param>
internal readonly record struct GroundCrewWork(int Crew, bool Driven, bool NeedsLoader)
{
    /// <summary>The jobs that are done when so many of the crew are hurt. The last one able to do anything still does what one can.</summary>
    int Filled(int hurt) => Math.Max(1, Crew - hurt) + (Driven ? 0 : 1);

    /// <summary>One person drives and shoots, and never both at once.</summary>
    public bool IsAlone(int hurt) => Filled(hurt) == 1;
    public bool HasLoader(int hurt) => Filled(hurt) >= (NeedsLoader ? 3 : 4);
    public bool HasCommander(int hurt) => Filled(hurt) >= (NeedsLoader ? 4 : 3);

    /// <summary>How wide it looks ahead of it while it moves, in degrees; 360 is all round.</summary>
    public double MovingArcDeg(int hurt, GroundCrewRulesBlueprint rules) => HasCommander(hurt) ? 360 : IsAlone(hurt) ? rules.LoneMovingArcDeg : rules.MovingArcDeg;

    /// <summary>How far it spots, against plain eyes, with optics that see so far. The commander looks through them; without one the others do now and then.</summary>
    public double Sight(double optics, int hurt, GroundCrewRulesBlueprint rules)
        => Crew == 0 ? optics : HasCommander(hurt) ? optics * rules.CommanderSightShare : 1 + (optics - 1) * rules.OpticsShareWithoutCommander;

    public static GroundCrewWork Of(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundCrewRulesBlueprint rules)
        => person || parts.Any(p => p.Lift != GroundLiftKind.None) ? default
            : new(parts.Count(p => p.Kind == GroundComponentKind.Crew), parts.Any(p => p.Kind == GroundComponentKind.Engine), MainGun(parts) is { } gun && ShareWithoutLoader(gun, rules) < 1);

    static GroundComponentBlueprint? MainGun(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.Gun).OrderBy(p => p.Secondary).FirstOrDefault();

    /// <summary>
    /// What is left of a gun's rate of fire when the gunner loads it too: the less, the larger its shells. 1 for one that loads itself, and for one that
    /// does not say how it is loaded, as launchers, lasers and the guns of old data.
    /// </summary>
    public static double ShareWithoutLoader(GroundComponentBlueprint gun, GroundCrewRulesBlueprint rules)
    {
        if (!gun.TemplateValues.TryGetValue("Loading", out double loading) || loading >= 1 || !gun.TemplateValues.TryGetValue("CalibreMm", out double calibre) || calibre <= rules.LightGunMm)
            return 1;
        double slower = (1 - rules.BigGunFireShare) * (calibre - rules.LightGunMm) / (rules.BigGunMm - rules.LightGunMm);
        return Math.Clamp(1 - slower, rules.LeastFireShare, 1);
    }

    /// <summary>The job of each of them, the first first. Empty when there is nobody.</summary>
    List<string> Jobs(bool armed)
    {
        var jobs = new List<string>();
        if (Driven)
            jobs.Add("driver");
        jobs.Add(armed ? "gunner" : "lookout");
        if (NeedsLoader)
            jobs.Add("loader");
        jobs.Add("commander");
        return jobs.Take(Crew).ToList();
    }

    /// <summary>What the player is told under the crew of a design: who does what, and what one more would be good for. Empty where there are no jobs.</summary>
    public static string Summary(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundCrewRulesBlueprint rules)
    {
        var work = Of(parts, person, rules);
        if (work.Crew == 0)
            return "";
        var gun = MainGun(parts);
        bool alone = work.IsAlone(0);
        var jobs = work.Jobs(gun != null);
        string who = alone && gun != null ? "drives or shoots, never both" : string.Join(", ", jobs);
        if (work.Crew > jobs.Count)
            who += $", {work.Crew - jobs.Count} spare";
        if (work.NeedsLoader && !work.HasLoader(0))
            who += $" (manual {gun!.TemplateValues["CalibreMm"]:0.#} mm at {100 * ShareWithoutLoader(gun, rules):0}% fire rate without a loader)";
        string more = alone ? gun != null ? "to fire on the move" : $"to watch {rules.MovingArcDeg:0}° on the move"
            : work.NeedsLoader && !work.HasLoader(0) ? "" : work.HasCommander(0) ? "" : "for 360° commander spotting";
        return $"{work.Crew} crew: {who}" + (more == "" ? "" : $" — add 1 more {more}");
    }

    /// <summary>
    /// The same hull with the job of each crew member at its seat. The driver is one who is not on the gun mount. The others take the jobs in the order of
    /// their numbers, those on the mount first. Of several who could drive it is the first, or where the player has moved them about, the one who sits
    /// lowest, and of those the one furthest in front.
    /// </summary>
    public static GroundCustomHullView WithJobs(GroundCustomHullView hull, IReadOnlyCollection<GroundComponentBlueprint> parts, GroundCrewRulesBlueprint rules)
    {
        var work = Of(parts, false, rules);
        var gun = MainGun(parts);
        var crewIds = parts.Where(p => p.Kind == GroundComponentKind.Crew).Select(p => p.UniqueID).ToHashSet();
        var seats = hull.Parts.Where(p => crewIds.Contains(p.Place.Component)).ToList();
        if (work.Crew == 0 || seats.Count == 0)
            return hull;
        if (hull.Mount is { } mount)
        {
            var atTheGun = seats.Where(s => mount.SlotIds.Contains(s.SlotId)).ToList();
            var others = seats.Except(atTheGun).ToList();
            seats = atTheGun.Concat(others).ToList();
            if (work.Driven)
            {
                // By the floor under each seat, to a hand's breadth.
                var could = others.Count > 0 ? others : atTheGun;
                var driver = could.Any(s => s.Moved) ? could.OrderBy(s => Math.Round(s.Place.ZM - s.SizeM[2] / 2, 1)).ThenByDescending(s => s.Place.XM).First() : could[0];
                seats = seats.Where(s => s != driver).Prepend(driver).ToList();
            }
        }
        var jobs = work.IsAlone(0) && gun != null ? new List<string> { "driver and gunner" } : work.Jobs(gun != null);
        var at = seats.Zip(jobs).ToDictionary(s => s.First.SlotId, s => char.ToUpperInvariant(s.Second[0]) + s.Second[1..]);
        return hull with { Parts = hull.Parts.Select(p => at.TryGetValue(p.SlotId, out var job) ? p with { Job = job } : p).ToList() };
    }
}

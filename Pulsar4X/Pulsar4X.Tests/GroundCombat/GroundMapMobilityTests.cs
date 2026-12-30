using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How fast armies march over different ground on the map of a planet, and when they arrive and meet.</summary>
[TestFixture]
[NonParallelizable]
public class GroundMapMobilityTests
{
    const double EarthM = 6.371e6;

    static readonly ClashTestField Field = new(coarse: true);
    static readonly GroundBattleRulesBlueprint Battle = Field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
    static readonly List<RoutePoint> East = new() { new(0, 0), new(0, 4) };
    static readonly double Trucks = GroundHasteTests.KmPerDay(Field.Data, "supply-truck"), Tanks = GroundHasteTests.KmPerDay(Field.Data, "tank");
    static readonly double EastKm = LandRoutes.LengthKm(East, EarthM);

    byte[] _start = Array.Empty<byte>();

    /// <summary>The colonies of <see cref="ArmyTests"/>, for the tests that need a game, with the pace on foot of the game data.</summary>
    byte[] Start => _start.Length > 0 ? _start : _start = ArmyTests.NewWorld(marchKmPerDay: null);

    static Func<RoutePoint, SurfaceSample> All(SurfaceKind kind, double climb = 0)
        => p => new SurfaceSample(climb * p.LongitudeDeg * Math.PI / 180 * EarthM, kind, 0, 0, 0);

    static List<GroupState> Groups(params string[] designs) => designs.Select((d, i) => GroupState.Fresh(i + 1, Field.Data.GroundGroups[d], 1, default, 0, 0, Field.Runner)).ToList();

    static MarchProfile? March(IReadOnlyList<RoutePoint> route, Func<RoutePoint, SurfaceSample> ground, params string[] designs)
    {
        var groups = Groups(designs);
        return MarchProfile.Of(route, EarthM, GroundTransports.MoversOf(groups, Field.Data, Battle), GroundTransports.KmPerDay(groups, Field.Data, Battle), ground, Field.Rules);
    }

    /// <summary>Its average pace over a route that is all alike.</summary>
    static double Pace(SurfaceKind ground, double climb, params string[] designs) => EastKm / March(East, All(ground, climb), designs)!.Days;

    [TestCase(SurfaceKind.Lowland, 0, 1, 1, 1)]
    [TestCase(SurfaceKind.Sand, 0, 0.8, 0.45, 0.85)]
    [TestCase(SurfaceKind.Rock, 0, 0.85, 0.5, 0.85)]
    [TestCase(SurfaceKind.Ice, 0, 0.7, 0.5, 0.8)]
    [TestCase(SurfaceKind.Lowland, 0.2, 1 / 1.7, 1 / 2.4, 1 / 1.8)]
    [TestCase(SurfaceKind.Sand, 0.2, 0.8 / 1.7, 0.45 / 2.4, 0.85 / 1.8)]
    [TestCase(SurfaceKind.Lowland, -0.2, 1, 1, 1)]
    public void FeetWheelsAndTracks_TakeTheirOwnTime(SurfaceKind ground, double climb, double feet, double wheels, double tracks)
    {
        Assert.That(Pace(ground, climb, "rifle-section"), Is.EqualTo(Battle.MarchKmPerDay * feet).Within(0.01).Percent);
        Assert.That(Pace(ground, climb, "supply-column"), Is.EqualTo(Trucks * wheels).Within(0.01).Percent);
        Assert.That(Pace(ground, climb, "tank-squad"), Is.EqualTo(Tanks * tracks).Within(0.01).Percent);
    }

    [Test]
    public void AMixedArmy_WaitsOnEachStretch_ForWhoeverIsSlowestThere()
    {
        // The first two degrees are lowland, the others sand.
        SurfaceSample Halves(RoutePoint p) => new(0, p.LongitudeDeg < 2 ? SurfaceKind.Lowland : SurfaceKind.Sand, 0, 0, 0);
        double half = EastKm / 2;
        var mixed = March(East, Halves, "tank-squad", "supply-column")!;
        // On lowland the tank is the slower of the two since it has a gunner's sight and a commander's periscope (30 December 2026).
        double lowland = Math.Min(Trucks, Tanks), sand = Math.Min(0.45 * Trucks, 0.85 * Tanks);
        Assert.That(mixed.DaysTo(half), Is.EqualTo(half / lowland).Within(1e-9));
        Assert.That(sand, Is.EqualTo(0.45 * Trucks), "on sand the trucks hold the tanks back");
        Assert.That(mixed.Days, Is.EqualTo(half / lowland + half / sand).Within(1e-9));
        Assert.That(mixed.KmAfter(half / lowland + 0.1), Is.EqualTo(half + 0.1 * sand).Within(1e-6));
        Assert.That(March(East, Halves, "tank-squad")!.Days, Is.EqualTo(half / Tanks + half / (0.85 * Tanks)).Within(1e-9));

        // Those on foot are slower than the trucks, also in sand.
        Assert.That(Pace(SurfaceKind.Sand, 0, "rifle-section", "rifle-section", "supply-column"), Is.EqualTo(35 * 0.8).Within(0.01));
    }

    [Test]
    public void WhoRidesOrIsTowed_GoesOnWhatCarriesThem()
    {
        List<MarchMover> Movers(params string[] designs) => GroundTransports.MoversOf(Groups(designs), Field.Data, Battle).Select(m => m with { Pressure = 1 }).ToList();
        MarchMover feet = new(GroundMobility.Feet, 35), tracks = new(GroundMobility.Tracks, Tanks), wheels = new(GroundMobility.Wheels, Tanks), carriers = new(GroundMobility.Tracks, GroundHasteTests.KmPerDay(Field.Data, "troop-carrier"));
        Assert.That(Movers("rifle-section", "rifle-section", "troop-carrier-squad"), Is.EquivalentTo(new[] { carriers }), "both sections ride");
        Assert.That(Movers("rifle-section", "rifle-section", "rifle-section", "troop-carrier-squad"), Is.EquivalentTo(new[] { feet, carriers }), "one of them walks");
        Assert.That(Movers("anti-tank-gun-team"), Is.EquivalentTo(new[] { feet }), "dragged by its crew");
        Assert.That(Movers("anti-tank-gun-team", "tank-squad"), Is.EquivalentTo(new[] { wheels, tracks }), "on its own wheels behind a tank");
        Assert.That(GroundTransports.MoversOf(Groups("troop-carrier-squad"), Field.Data, Battle).Single().Pressure, Is.LessThan(GroundTransports.MoversOf(Groups("tank-squad"), Field.Data, Battle).Single().Pressure), "a light vehicle sinks in less");
    }

    [Test]
    public void AHoverVehicle_CanGoFasterThanItsPace()
    {
        var hover = MarchProfile.Of(East, EarthM, new[] { new MarchMover(GroundMobility.Hover, 600) }, 600, All(SurfaceKind.Lowland), Field.Rules)!;
        Assert.That((hover.Fastest(), EastKm / hover.Days), Is.EqualTo((660.0, 660.0)).Within(1e-6));
        Assert.That(hover.SlowedBy, Is.Empty);
    }

    [Test]
    public void WhatSlowsAMarchMost_IsTold()
    {
        Assert.That(March(East, All(SurfaceKind.Lowland), "tank-squad")!.SlowedBy, Is.Empty);
        Assert.That(March(East, All(SurfaceKind.Sand), "tank-squad")!.SlowedBy, Is.EqualTo("by sand"));
        Assert.That(March(East, All(SurfaceKind.Sand, 0.2), "tank-squad")!.SlowedBy, Is.EqualTo("uphill"));
    }

    [Test]
    public void AFordOrAShore_StopsNobody_AndTheSeaBedIsNoHill()
    {
        var narrows = March(East, p => p.LongitudeDeg is > 1 and < 1.5 ? new SurfaceSample(-3000, SurfaceKind.Ocean, 3000, 0, 0) : new SurfaceSample(0, SurfaceKind.Lowland, 0, 0, 0), "tank-squad")!;
        Assert.That(narrows.Days, Is.EqualTo(EastKm / Tanks).Within(1e-9));
    }

    [Test]
    public void WithoutATableOfMobility_ThereIsOnePaceAllTheWay()
    {
        var old = new GroundClashRulesBlueprint { GroundSpeed = Field.Rules.GroundSpeed, ClimbSlowdown = 4 };
        Assert.That(MarchProfile.Of(East, EarthM, new[] { new MarchMover(GroundMobility.Wheels, 600) }, 600, All(SurfaceKind.Sand), old), Is.Null);

        var world = new ArmyTests.World(Start);
        world.Game.GroundCombat.Rules.Clash!.Mobility = new();
        var army = world.Raise("Red home", "Red army", ArmyPosture.Defend);
        Assert.That(GroundArmies.March(army, ArmyTests.BlueSite), Is.True);
        AssertGoesAtThePaceOnFoot(world, army);
    }

    [Test]
    public void AnArmyOnTheRoadInAnOldSave_GoesOnAtItsPace()
    {
        var world = new ArmyTests.World(Start);
        var army = world.Raise("Red home", "Red army", ArmyPosture.Defend);
        Assert.That(GroundArmies.March(army, ArmyTests.BlueSite), Is.True);
        // As it was saved before there were profiles.
        army.Blob<ArmyDB>().Profile = null;
        GroundArmies.Plan(army, world.Now);
        world = new ArmyTests.World(ArmyTests.Save(world.Game));
        AssertGoesAtThePaceOnFoot(world, world.Army("Red army"));
    }

    static void AssertGoesAtThePaceOnFoot(ArmyTests.World world, Entity army)
    {
        var db = army.Blob<ArmyDB>();
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(army)), km = LandRoutes.DistanceKm(ArmyTests.RedSite, ArmyTests.BlueSite, radius);
        Assert.That(db.Profile, Is.Null);
        var started = db.RouteStarted;
        Assert.That(LandRoutes.DistanceKm(ArmyTests.RedSite, db.PlaceAt(started.AddDays(1), Battle, radius), radius), Is.EqualTo(35).Within(1e-6));
        world.Run(TimeSpan.FromDays(25));
        Assert.That((db.Marching, db.RouteStarted), Is.EqualTo((false, started.AddSeconds(Math.Ceiling(km / 35 * 86400)))));
    }

    static ArmyDB Send(ArmyTests.World world, string colony, string name, RoutePoint to, params string[] groups)
    {
        var army = GroundArmies.Raise(world.Colony(colony), name, groups.GroupBy(g => g).ToDictionary(g => g.Key, g => g.Count()), ArmyPosture.Attack);
        Assert.That(GroundArmies.March(army, to), Is.True);
        return army.Blob<ArmyDB>();
    }

    [Test]
    public void TwoArmiesMeet_WhenAndWhereTheGroundLetsThem()
    {
        var world = new ArmyTests.World(Start);
        // They would run dry on the way (GroundFuelTests); this is about the ground.
        world.Game.GroundCombat.Rules.Battle!.MarchFuelShare = 0;
        ArmyDB red = Send(world, "Red home", "Trucks", ArmyTests.BlueSite, "supply-column"), blue = Send(world, "Blue home", "Walkers", ArmyTests.RedSite, "rifle-section");
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(world.Army("Trucks"))), km = red.Profile!.Km;
        // Sand from Red's colony to about the middle, and lowland from there to Blue's: made up, so that the sum can be done by hand.
        int stretches = red.Profile.Points.Count - 1;
        double sandKm = km * (stretches / 2) / stretches;
        SurfaceSample Ground(RoutePoint p) => new(0, LandRoutes.DistanceKm(ArmyTests.RedSite, p, radius) < sandKm ? SurfaceKind.Sand : SurfaceKind.Lowland, 0, 0, 0);
        foreach (string name in new[] { "Trucks", "Walkers" })
        {
            var its = world.Army(name).Blob<ArmyDB>();
            its.Profile = MarchProfile.Of(its.Route, radius, GroundTransports.MoversOf(its.Groups, world.Game.StartingGameData, Battle), its.KmPerDay, Ground, world.Game.GroundCombat.Rules.Clash!);
        }
        foreach (string name in new[] { "Trucks", "Walkers" })
            GroundArmies.Plan(world.Army(name), world.Now);

        // Red goes 270 km a day in the sand and 600 after it, where Blue comes to meet him at 35.
        double toLowland = sandKm / 270, days = toLowland + (km - sandKm - 35 * toLowland - 5) / (600 + 35);
        var started = red.RouteStarted;
        world.Run(TimeSpan.FromDays(2));
        var battle = world.Battles.Single();
        Assert.That((battle.Armies[0].Arrives - started).TotalDays, Is.EqualTo(days).Within(2.0 / 1440));
        var site = world.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Blob<GroundBattleDB>().Site;
        Assert.That(LandRoutes.DistanceKm(ArmyTests.RedSite, site, radius), Is.EqualTo(km - 35 * days - 2.5).Within(1), "half-way between the two");
    }

    [Test]
    public void OnEarthsOwnGround_NoMeetingIsMissed_AndOneLongJumpIsManyShortSteps()
    {
        var world = new ArmyTests.World(Start);
        // They would run dry on the way (GroundFuelTests); this is about the ground.
        world.Game.GroundCombat.Rules.Battle!.MarchFuelShare = 0;
        // Each at its own paces, and the raiders come from the side.
        ArmyDB red = Send(world, "Red home", "Red army", ArmyTests.BlueSite, "troop-truck-group", "tank-squad"), blue = Send(world, "Blue home", "Blue army", ArmyTests.RedSite, "rifle-section", "supply-column");
        Send(world, "Blue north", "Blue raiders", new RoutePoint(2, 19), "tank-squad");
        Assert.That(red.Profile, Is.Not.Null);
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(world.Army("Red army")));
        ArmyDB[] sent = new[] { "Red army", "Blue army", "Blue raiders" }.Select(n => (ArmyDB)world.Army(n).Blob<ArmyDB>().Clone()).ToArray();
        TestContext.Out.WriteLine(string.Join("\n", sent.Select(a => $"{a.Profile!.Km:0} km in {a.Profile.Days:0.00} days, {a.Profile.Km / a.Profile.Days:0} km a day of {a.KmPerDay:0}, slowed {a.Profile.SlowedBy}")));
        // Looked at every ten seconds.
        var met = red.RouteStarted;
        while (sent.Skip(1).All(b => LandRoutes.DistanceKm(sent[0].PlaceAt(met, Battle, radius), b.PlaceAt(met, Battle, radius), radius) > Battle.ContactKm))
            met = met.AddSeconds(10);

        var save = ArmyTests.Save(world.Game);
        ArmyTests.World Ran(int steps)
        {
            var its = new ArmyTests.World(save);
            Assert.That(its.Army("Red army").Blob<ArmyDB>().Profile!.Points, Is.EqualTo(sent[0].Profile!.Points), "saved");
            its.Run(TimeSpan.FromHours(20), steps);
            return its;
        }
        ArmyTests.World jump = Ran(1), many = Ran(40);
        foreach (string name in new[] { "Red army", "Blue army", "Blue raiders" })
            Assert.That(many.Army(name).Blob<ArmyDB>().PlaceAt(many.Now, Battle, radius), Is.EqualTo(jump.Army(name).Blob<ArmyDB>().PlaceAt(jump.Now, Battle, radius)), name);
        jump.Run(TimeSpan.FromHours(28));
        many.Run(TimeSpan.FromHours(28), 28);
        Assert.That(jump.Battles[0].Armies[0].Arrives, Is.InRange(met.AddSeconds(-10), met.AddSeconds(60)));
        Assert.That(many.Record == jump.Record, Is.True, "the same places, meetings and battles");
    }

    [Test]
    public void TheClientIsTold_AndDrawsAnArmyWhereItIsOnUnevenGround()
    {
        var world = new ArmyTests.World(Start);
        var db = Send(world, "Red home", "Red army", ArmyTests.BlueSite, "troop-truck-group");
        var army = world.Army("Red army");
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(army));
        // Sand on the last part only, so that a steady pace would be far off.
        db.Profile = MarchProfile.Of(db.Route, radius, GroundTransports.MoversOf(db.Groups, world.Game.StartingGameData, Battle), db.KmPerDay,
            p => new SurfaceSample(0, p.LongitudeDeg > 20 ? SurfaceKind.Sand : SurfaceKind.Lowland, 0, 0, 0), world.Game.GroundCombat.Rules.Clash!);
        GroundArmies.Plan(army, world.Now);
        world.Run(TimeSpan.FromHours(3));

        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = army.FactionOwnerID }).Session!;
        var seen = server.GetGroundForces(session).Armies.Single();
        var arrives = db.ArrivesAt(Battle, radius);
        Assert.That(seen.ArrivesAt, Is.EqualTo(arrives));
        Assert.That(seen.Doing, Does.Contain($"there on {arrives:yyyy-MM-dd HH:mm}"));
        Assert.That(seen.Going, Is.EqualTo(FormattableString.Invariant($"Over this route it averages {db.Profile!.Km / db.Profile.Days:0} km a day, slowed by sand.")));
        var track = new ArmyTrack(seen);
        foreach (double hours in new[] { 0, 1, 4, 9.5, 20, 100 })
        {
            var at = seen.AsOf.AddHours(hours);
            var place = db.PlaceAt(at, Battle, radius);
            var (x, y, z) = BodySurface.ToUnit(place.LatitudeDeg, place.LongitudeDeg);
            Assert.That(SurfaceLines.Angle(track.PlaceAt(at), new Pulsar4X.Orbital.Vector3(x, y, z)) * radius / 1000, Is.LessThan(0.1), $"km, after {hours} hours");
        }
    }
}

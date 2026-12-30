using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Aircraft in ground combat (docs/design/ground-combat-air.md): what flies where, airfields, sorties, and what shoots them down.</summary>
[TestFixture]
[NonParallelizable]
public partial class AirforceTests
{
    const string Jet = "attack-jet", Rotorcraft = "attack-rotorcraft", Gunship = "lift-gunship";
    const string JetFlight = "attack-jet-flight", RotorcraftFlight = "attack-rotorcraft-flight", GunshipFlight = "lift-gunship-flight";

    static readonly FlightWorld Moon = new(0, 1.62, 0);

    readonly ClashTestField _field = new();
    readonly Lazy<byte[]> _world = new(() => ArmyTests.NewWorld());

    // ----- what flies where -----

    FlightRating Rate(string design, FlightWorld world) => GroundFlight.Rate(_field.Data.GroundDesigns[design], _field.Data, world);

    [Test]
    public void WhatFlies_HangsOnAirAndOxygen()
    {
        foreach (string design in new[] { Jet, Rotorcraft, Gunship })
        {
            var rating = Rate(design, FlightWorld.Earth);
            TestContext.Out.WriteLine($"{design}: {rating}");
            Assert.That((rating.Problem, rating.Load), Is.EqualTo(("", 1.0)), design);
            Assert.That(GroundDesigner.Problem(_field.Data.GroundDesigns[design], 1, _field.Data), Is.Null, design);
        }
        Assert.That(Rate(Jet, FlightWorld.Earth).RadiusKm, Is.GreaterThan(Rate(Rotorcraft, FlightWorld.Earth).RadiusKm));
        Assert.That(Rate(Rotorcraft, FlightWorld.Earth).RadiusKm, Is.GreaterThan(Rate(Gunship, FlightWorld.Earth).RadiusKm));

        // Rotors give out in air that still carries wings, and neither flies without any.
        var thin = new FlightWorld(0.5, 3.7, 21);
        Assert.That(Rate(Rotorcraft, thin).Problem, Does.Contain("too thin for its rotors"));
        Assert.That(Rate(Jet, thin).Problem, Is.Empty);
        Assert.That(Rate(Jet, thin with { AirKgM3 = 0.02 }).Problem, Does.Contain("too thin for its wings"));
        Assert.That(Rate(Jet, Moon with { OxygenKPa = 21 }).Problem, Does.Contain("too thin"));
        // Air without oxygen carries them, and stops their engines. Rockets bring their own.
        var stale = FlightWorld.Earth with { OxygenKPa = 0 };
        Assert.That(Rate(Jet, stale).Problem, Does.Contain("oxygen"));
        Assert.That(Rate(Rotorcraft, stale).Problem, Does.Contain("oxygen"));
        Assert.That(Rate(Gunship, stale).Problem, Is.Empty);
        Assert.That(Rate(Gunship, Moon).Problem, Is.Empty);
    }

    [Test]
    public void LowGravity_LetsThemCarryMore_AndFlyFurther()
    {
        FlightRating earth = Rate(Gunship, FlightWorld.Earth), moon = Rate(Gunship, Moon), heavy = Rate(Gunship, FlightWorld.Earth with { GravityMs2 = 20 });
        TestContext.Out.WriteLine($"Earth {earth}\nMoon {moon}\nheavy {heavy}");
        Assert.That(moon.Load, Is.EqualTo(_field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Air!.MostLoads));
        Assert.That(moon.RadiusKm / earth.RadiusKm, Is.EqualTo(9.81 / 1.62).Within(1e-6));
        Assert.That(heavy.Problem, Does.Contain("too heavy"));
        var light = Rate(Jet, FlightWorld.Earth with { GravityMs2 = 7 });
        Assert.That((light.Load, light.RadiusKm / Rate(Jet, FlightWorld.Earth).RadiusKm), Is.EqualTo((9.81 / 7, 9.81 / 7)).Within(1e-6));
    }

    [Test]
    public void TheRealWorlds_AreTakenAsTheyAre()
    {
        var game = new ArmyTests.World(_world.Value).Game;
        FlightWorld Of(string name) => FlightWorld.Of(game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()).First(b => b.Blob<NameDB>().DefaultName == name));
        FlightWorld earth = Of("Earth"), luna = Of("Luna"), mars = Of("Mars");
        TestContext.Out.WriteLine($"Earth {earth}\nLuna {luna}\nMars {mars}");
        foreach (string design in new[] { Jet, Rotorcraft, Gunship })
            Assert.That(Rate(design, earth).Problem, Is.Empty, design);
        foreach (var world in new[] { luna, mars })
            Assert.That(new[] { Jet, Rotorcraft, Gunship }.Select(d => Rate(d, world).Problem == ""), Is.EqualTo(new[] { false, false, true }));
    }

    [Test]
    public void TheUnitDesigner_TakesAnAirframe_AndSaysWhatIsWrongWithOne()
    {
        var parts = _field.Data.GroundDesigns[Jet].Components;
        string? Problem(IEnumerable<string> components)
            => GroundDesigner.Problem(GroundDesigner.Draft(new GroundDesignSpec("Test", "", components.ToList(), 1) { CustomHull = _field.Data.GroundDesigns[Jet].CustomHull!.Asked }, _field.Data, "draft", 1), 1, _field.Data);
        Assert.That(Problem(parts), Is.Null);
        Assert.That(Problem(parts.Append("truck-axle")), Does.Contain("not for both"));
        Assert.That(Problem(parts.Where(p => p != "aircraft-wing")), Does.Contain("Add a pair of wings"));
        Assert.That(Problem(parts.Where(p => _field.Data.GroundComponents[p].Kind != GroundComponentKind.Engine)), Does.Contain("no engine"));
        Assert.That(Problem(parts.Where(p => _field.Data.GroundComponents[p].Kind is not (GroundComponentKind.Gun or GroundComponentKind.Ammunition))), Does.Contain("needs a gun"));
    }

    // ----- sorties over a clash -----

    /// <summary>An air group with loads for three sorties, that comes from its side's rear.</summary>
    ClashAir Air(string group, int side, int number = 0, int sorties = 3)
    {
        var fresh = GroupState.Fresh(1, _field.Data.GroundGroups[group], 1, default, 0, 0, _field.Runner);
        return new ClashAir(ClashAir.FirstId + number, side, "Flight " + (number + 1), fresh with { Ammo = fresh.Ammo.ToDictionary(a => a.Key, a => 3 * a.Value) }, side == 0 ? 180 : 0)
        {
            ArrivesAtBeat = 1, TurnaroundBeats = 10, MostSorties = sorties, FuelKgPerAircraft = 100, SpeedMs = group switch { JetFlight => 200, FighterFlight or ScoutFlight => 320, _ => 70 },
        };
    }

    GroupState Placed(string group, int id, Vec2d at, double facing = 180) => GroupState.Fresh(id, _field.Data.GroundGroups[group], 1, at, facing, 0, _field.Runner);

    /// <summary>Red goes for the ridge that Blue holds, with more for either side.</summary>
    ClashSetup Setup(int seed, IEnumerable<ClashAir>? air = null, IEnumerable<(string Group, Vec2d Off)>? blue = null, IEnumerable<(string Group, Vec2d Off)>? red = null)
    {
        var setup = _field.Attack(seed, ClashPlan.Frontal, dugIn: 1);
        var crest = setup.ObjectiveM;
        List<GroupState> With(ClashSide side, int firstId, IEnumerable<(string Group, Vec2d Off)>? more, double facing)
            => side.Groups.Concat((more ?? Array.Empty<(string, Vec2d)>()).Select((m, i) => Placed(m.Group, firstId + i, setup.Terrain.OnMap(crest + m.Off), facing))).ToList();
        return setup with
        {
            Sides = new[] { setup.Sides[0] with { Groups = With(setup.Sides[0], 50, red, 0) }, setup.Sides[1] with { Groups = With(setup.Sides[1], 150, blue, 180) } },
            Air = air?.ToList() ?? new(),
        };
    }

    /// <summary>Where every group is when an event happens.</summary>
    static Dictionary<int, Vec2d> PlacesAt(ClashReport report, int e)
    {
        var at = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id, g => g.PositionM);
        foreach (var x in report.Events.Take(e))
            if (x is GroupMoved moved)
                at[moved.GroupId] = moved.ToM;
            else if (x is GroupEntered entered)
                at[entered.GroupId] = entered.AtM;
        return at;
    }

    int OutBy(ClashReport report, Func<int, bool> by) => report.Events.OfType<MemberHit>().Count(h => by(h.ByGroupId) && (h.After & ~h.Before & GroundCondition.Out) != 0);

    [Test]
    public void ASortie_IsCalledIn_AndHurtsTheEnemy_ButNotNearItsOwnSide()
    {
        var rules = _field.Rules;
        var weapons = new SortedDictionary<string, (int Rounds, int Hits)>(StringComparer.Ordinal);
        int attacks = 0, observed = 0, put = 0, ownHit = 0;
        for (int seed = 1; seed <= 4; seed++)
        {
            var report = _field.Runner.Run(Setup(seed, new[] { Air(JetFlight, 0), Air(RotorcraftFlight, 0, 1), Air(GunshipFlight, 0, 2) }, red: new[] { ("forward-observer-team", new Vec2d(-900, 60)) }));
            for (int i = 0; i < report.Events.Count; i++)
            {
                if (report.Events[i] is not SortieAttacked attack)
                    continue;
                attacks++;
                observed += attack.ObserverId != null ? 1 : 0;
                var (rounds, hits) = weapons.GetValueOrDefault(attack.RoundId);
                weapons[attack.RoundId] = (rounds + attack.Rounds, hits + attack.Hits);
                var places = PlacesAt(report, i);
                double nearest = report.Sides[0].Start.Min(g => (places[g.Id] - attack.AtM).Length);
                // Those who have withdrawn are off the map, and nothing here says so: it is still true with them.
                Assert.That(nearest, Is.GreaterThanOrEqualTo(rules.Strike.DangerCloseM), $"seed {seed}, beat {attack.Beat}");
                var its = report.Events.Skip(i + 1).Take(attack.Hits).ToList();
                Assert.That(its, Has.All.InstanceOf<MemberHit>());
                Assert.That(its.Cast<MemberHit>().Select(h => (h.ByGroupId, h.RoundId)), Is.All.EqualTo((-attack.AirId, attack.RoundId)));
                Assert.That(its.Cast<MemberHit>().Where(h => attack.LandedM.Count == 0).Select(h => h.GroupId), Is.All.EqualTo(attack.TargetId), "what is aimed hits nobody else");
                if (attack.Profile == AttackProfile.TopAttack)
                    Assert.That(its.Cast<MemberHit>().Select(h => h.Shot!.Aspect), Is.All.EqualTo(GroundAspect.Roof));
            }
            put += OutBy(report, by => ClashAir.IsAir(by));
            ownHit += report.Events.OfType<MemberHit>().Count(h => ClashAir.IsAir(h.ByGroupId) && report.Sides[0].Start.Any(g => g.Id == h.GroupId));
            Assert.That(report.Air.Select(a => a.Lost), Is.All.Zero, "nobody there has anything against aircraft");
            Assert.That(report.Air.Select(a => a.Sorties), Is.All.InRange(1, 3));
        }
        TestContext.Out.WriteLine($"{attacks} attacks, {observed} by forward observers, {put} out, {ownHit} hits on their own side\n" + string.Join("\n", weapons.Select(w => $"{w.Key}: {w.Value.Hits} hits of {w.Value.Rounds}")));
        Assert.That(attacks, Is.GreaterThan(8));
        Assert.That(observed, Is.Positive);
        Assert.That(put, Is.GreaterThan(8));
        Assert.That(ownHit, Is.LessThanOrEqualTo(put / 8), "the scatter of bombs is wider than the distance that is kept, but seldom");
        Assert.That(weapons.Keys, Is.SupersetOf(new[] { "round-bomb-125kg", "round-rocket-70mm", "round-top-attack" }));
        Assert.That(weapons.Keys.Any(k => k.StartsWith("round-30mm")), Is.True, "and cannon");
    }

    [Test]
    public void CannonFromTheAir_MeetsTheRoof_AndTheSideTowardsIt()
    {
        var aspects = new List<GroundAspect>();
        for (int seed = 1; seed <= 4; seed++)
        {
            var report = _field.Runner.Run(Setup(seed, new[] { Air(JetFlight, 0), Air(RotorcraftFlight, 0, 1) }));
            aspects.AddRange(report.Events.OfType<MemberHit>().Where(h => ClashAir.IsAir(h.ByGroupId) && h.RoundId.StartsWith("round-30mm")).Select(h => h.Shot!.Aspect));
        }
        TestContext.Out.WriteLine(string.Join(", ", aspects.GroupBy(a => a).Select(a => $"{a.Key} {a.Count()}")));
        Assert.That(aspects.Count(a => a == GroundAspect.Roof), Is.Positive);
        // It comes from Red's rear, where Blue looks.
        Assert.That(aspects.Count(a => a == GroundAspect.Front), Is.Positive);
        Assert.That(aspects.Count(a => a == GroundAspect.Rear), Is.LessThan(aspects.Count(a => a == GroundAspect.Front)), "only of those who have turned to run");
    }

    [Test]
    public void AForwardObserver_BringsBombsInCloser()
    {
        double Off(bool observer)
        {
            var off = new List<double>();
            for (int seed = 1; seed <= 6; seed++)
            {
                var report = _field.Runner.Run(Setup(seed, new[] { Air(JetFlight, 0) }, red: observer ? new[] { ("forward-observer-team", new Vec2d(-900, 60)) } : null));
                off.AddRange(report.Events.OfType<SortieAttacked>().Where(a => a.LandedM.Count > 0 && a.ObserverId != null == observer).SelectMany(a => a.LandedM.Select(l => (l - a.AtM).Length)));
            }
            Assert.That(off, Has.Count.GreaterThan(4));
            return off.Average();
        }
        double with = Off(true), without = Off(false);
        TestContext.Out.WriteLine($"bombs land {with:0} m off with an observer, {without:0} m without");
        Assert.That(with, Is.LessThan(0.8 * without));
    }

    [Test]
    public void ItFliesNoMore_ThanItsFuelAndMunitionsAllow()
    {
        ClashAir air = Air(JetFlight, 0), dry = air with { Group = air.Group with { Ammo = air.Group.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? 250 : a.Value) } };
        var empty = air with { Group = air.Group with { Ammo = air.Group.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? a.Value : 0) } };
        int Sorties(ClashAir of) => _field.Runner.Run(Setup(2, new[] { of })).Air[0].Sorties;
        Assert.That((Sorties(air), Sorties(dry), Sorties(empty), Sorties(air with { MostSorties = 2 })), Is.EqualTo((3, 1, 0, 2)));

        var report = _field.Runner.Run(Setup(2, new[] { air }));
        var arrived = report.Events.OfType<SortieArrived>().ToList();
        Assert.That(arrived[0].Beat, Is.EqualTo(air.ArrivesAtBeat));
        foreach (var (left, next) in report.Events.OfType<SortieWentHome>().Zip(arrived.Skip(1)))
            Assert.That(next.Beat, Is.EqualTo(left.Beat + air.TurnaroundBeats));
        // What is gone from its base is what was dropped, and the fuel.
        foreach (string round in air.Group.Ammo.Keys.Where(a => a != ClashRunner.Fuel))
            Assert.That(report.Air[0].Start.Ammo[round] - report.Air[0].End.Ammo[round], Is.EqualTo(report.Events.OfType<SortieAttacked>().Where(a => a.RoundId == round).Sum(a => a.Rounds)), round);
        Assert.That(report.Air[0].Start.Ammo[ClashRunner.Fuel] - report.Air[0].End.Ammo[ClashRunner.Fuel], Is.EqualTo(3 * 2 * 100));
    }

    [Test]
    public void AClashWithAircraft_IsTheSameEachTime_AndOneWithoutIsAsItWas()
    {
        ClashSetup With() => Setup(3, new[] { Air(JetFlight, 0), Air(GunshipFlight, 1, 1) }, new[] { ("anti-air-section", new Vec2d(300, 0)) });
        string first = JsonConvert.SerializeObject(_field.Runner.Run(With()));
        Assert.That(JsonConvert.SerializeObject(_field.NewRunner(backwards: true).Run(With())), Is.EqualTo(first));
        // One that is there and never takes off changes nothing.
        string without = JsonConvert.SerializeObject(_field.Runner.Run(Setup(3)).Events);
        Assert.That(JsonConvert.SerializeObject(_field.Runner.Run(Setup(3, new[] { Air(JetFlight, 0, sorties: 0) })).Events), Is.EqualTo(without));
    }

    // ----- anti-aircraft -----

    (int Sorties, int Attacked, int DrivenOff, int Lost, int Fired, int Hits) Defended(IEnumerable<(string Group, Vec2d Off)> guns, string flight = JetFlight, bool smoke = false, int seeds = 8)
    {
        var sum = (0, 0, 0, 0, 0, 0);
        for (int seed = 1; seed <= seeds; seed++)
        {
            var setup = Setup(seed, new[] { Air(flight, 0) }, guns);
            if (smoke)
                setup = setup with
                {
                    // Smoke and nothing else on the guns: the rule for the radius of a blast is set so for it.
                    Strikes = (_, _) => setup.Sides[1].Groups.Where(g => g.Id >= 150).Select(g => new StrikeLanding(0, g.PositionM, "smoke", 30 * _field.Rules.Strike.LethalMPerCubeRootKg, 0)),
                };
            var report = _field.Runner.Run(setup);
            var events = report.Events;
            sum = (sum.Item1 + report.Air[0].Sorties, sum.Item2 + events.OfType<SortieWentHome>().Count(h => h.Attacked), sum.Item3 + events.OfType<SortieDrivenOff>().Count(), sum.Item4 + report.Air[0].Lost,
                sum.Item5 + events.OfType<AirFired>().Sum(f => f.Rounds), sum.Item6 + events.OfType<AirFired>().Sum(f => f.Hits));
            Assert.That(events.OfType<SortieShotDown>().Count(), Is.EqualTo(report.Air[0].Lost));
            Assert.That(events.OfType<SortieHit>().Count(), Is.LessThanOrEqualTo(events.OfType<AirFired>().Sum(f => f.Hits)));
            // Who is driven off lets go of nothing in that beat.
            foreach (var off in events.OfType<SortieDrivenOff>())
                Assert.That(events.OfType<SortieAttacked>().Any(a => a.Beat == off.Beat && a.AirId == off.AirId), Is.False);
        }
        return sum;
    }

    static readonly (string, Vec2d)[] Battery = { ("anti-air-section", new Vec2d(250, 100)), ("anti-air-gun-section", new Vec2d(-50, -150)), ("anti-air-gun-section", new Vec2d(-50, 150)) };

    [Test]
    public void AntiAircraft_ShootsSomeDown_AndDrivesOthersOff()
    {
        var alone = Defended(Array.Empty<(string, Vec2d)>());
        var guns = Defended(Battery.Skip(1));
        var missiles = Defended(Battery.Take(1));
        var both = Defended(Battery);
        TestContext.Out.WriteLine($"alone {alone}\nguns {guns}\nmissiles {missiles}\nboth {both}");
        Assert.That((alone.DrivenOff, alone.Lost, alone.Fired), Is.EqualTo((0, 0, 0)));
        foreach (var (what, name) in new[] { (guns, "guns"), (missiles, "missiles"), (both, "both") })
        {
            Assert.That(what.Lost, Is.Positive, name);
            Assert.That(what.DrivenOff, Is.Positive, name);
            Assert.That(what.Attacked, Is.LessThan(alone.Attacked), name);
        }
        // Of the sorties that come: those who lose aircraft in the first have fewer later.
        double guns1 = (double)guns.Attacked / guns.Sorties, missiles1 = (double)missiles.Attacked / missiles.Sorties, both1 = (double)both.Attacked / both.Sorties;
        TestContext.Out.WriteLine($"get to attack: {guns1:0%} past guns, {missiles1:0%} past missiles, {both1:0%} past both");
        Assert.That(both1, Is.Positive, "it is a chance, and no wall");
        Assert.That(both1, Is.LessThan(Math.Min(guns1, missiles1)));
    }

    [Test]
    public void AntiAircraft_NeedsToBeNear_AndToSee()
    {
        // The ridge is in the middle of the map; the far corner is out of reach of the guns, not of the missiles.
        var near = Defended(new[] { ("anti-air-gun-section", new Vec2d(100, 0)) }, seeds: 5);
        var far = Defended(new[] { ("anti-air-gun-section", new Vec2d(90_000, 90_000)) }, seeds: 5);
        TestContext.Out.WriteLine($"near {near}\nfar {far}");
        Assert.That(near.Fired, Is.Positive);
        Assert.That(far.Fired, Is.LessThan(near.Fired / 4));

        var clear = Defended(Battery, seeds: 5);
        var smoke = Defended(Battery, smoke: true, seeds: 5);
        TestContext.Out.WriteLine($"clear {clear}\nin smoke {smoke}");
        Assert.That(smoke.Hits, Is.LessThan(0.7 * clear.Hits), "smoke over the guns hides the aircraft from them");
    }

    [Test]
    public void WhatHitsAnAircraft_IsFromItsDuelTables_AndThinSheetStopsLittle()
    {
        var hits = new List<SortieHit>();
        for (int seed = 1; seed <= 8; seed++)
            hits.AddRange(_field.Runner.Run(Setup(seed, new[] { Air(JetFlight, 0), Air(RotorcraftFlight, 0, 1) }, Battery)).Events.OfType<SortieHit>());
        TestContext.Out.WriteLine(string.Join("\n", hits.GroupBy(h => (h.DesignId, h.Shot.RoundId)).Select(h => $"{h.Key}: {h.Count()} hits, {h.Count(x => (x.After & GroundCondition.Out) != 0)} down")));
        Assert.That(hits, Has.Count.GreaterThan(5));
        Assert.That(hits.Select(h => h.Shot.Shot), Is.All.GreaterThanOrEqualTo(0), "each names its shot in the table");
        Assert.That(hits.Count(h => (h.After & GroundCondition.Out) != 0), Is.GreaterThan(hits.Count / 5));
        Assert.That(hits.Select(h => h.Shot.Aspect), Is.All.Not.EqualTo(GroundAspect.Roof), "nobody on the ground sees its roof");
    }

    // ----- airfields in the game -----

    static Entity WithAirfield(ArmyTests.World world, string colony)
    {
        var at = world.Colony(colony);
        var faction = world.Faction(colony);
        var info = faction.Blob<FactionInfoDB>();
        info.Data.Unlock("airfield");
        var designer = new ComponentDesigner(info.Data.ComponentTemplates["airfield"], info.Data, faction.Blob<FactionTechDB>());
        ComponentDesigner.StartResearched = true;
        try { at.AddComponent(new ComponentInstance(designer.CreateDesign(faction))); }
        finally { ComponentDesigner.StartResearched = false; }
        return at;
    }

    static void Accepted(CommandResult result) => Assert.That(result.Accepted, Is.True, result.RejectionReason);

    static void Refused(CommandResult result, string why)
    {
        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain(why));
    }

    [Test]
    public void AnAirfield_RaisesAirGroups_FromTheColonysPeopleAndStock()
    {
        var world = new ArmyTests.World(_world.Value);
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        var home = world.Colony("Red home");
        Assert.That(server.GetGroundForces(session).Airbases, Is.Empty);
        Refused(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "First", JetFlight)), "airfield");
        WithAirfield(world, "Red home");
        var airbase = server.GetGroundForces(session).Airbases.Single();
        Assert.That((airbase.Stands, airbase.Taken, airbase.Groups.Count), Is.EqualTo((12, 0, 0)));
        Assert.That(airbase.Offers.Select(o => o.GroupDesignId), Is.EquivalentTo(new[] { JetFlight, RotorcraftFlight, GunshipFlight, FighterFlight, ScoutFlight, LiftFighterFlight, LiftScoutFlight }));
        Assert.That(airbase.Offers.Select(o => (o.GroupDesignId, o.Role, o.Band)), Has.Member((FighterFlight, GroundAirRole.Fighter, GroundAirBand.High)).And.Member((ScoutFlight, GroundAirRole.Recon, GroundAirBand.Medium)));
        Refused(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "First", "tank-squad")), "nothing else");
        Refused(server.SubmitCommand(session, new RaiseArmyCommand(home.Id, "Army", new Dictionary<string, int> { [JetFlight] = 1 }, GroundPosture.Attack)), "airfield");

        var goods = world.Faction("Red home").Blob<FactionInfoDB>().Data.CargoGoods;
        var design = server.GetGroundForces(session).GroupDesigns.Single(d => d.Id == JetFlight);
        Assert.That(design.Flies, Is.True);
        foreach (string good in design.GoodsKg.Keys.Append("rp-1"))
            CargoTransferProcessor.AddRemoveCargoMass(home, goods.GetAny(good)!, 60_000);
        long trained = GroundTraining.TrainedSoldiers(home);
        Accepted(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "First", JetFlight)));
        Assert.That(trained - GroundTraining.TrainedSoldiers(home), Is.EqualTo(design.People));
        var group = server.GetGroundForces(session).Airbases[0].Groups.Single();
        TestContext.Out.WriteLine($"{group}");
        Assert.That((group.Aircraft, group.Ready, group.ReadyAt > world.Now), Is.EqualTo((2, false, true)));

        // When it is ready its base has filled up, and paid for the fuel.
        double fuel = ArmyRaising.StockKg(home, "rp-1");
        world.Run(group.ReadyAt!.Value.AddHours(1) - world.Now);
        group = server.GetGroundForces(session).Airbases[0].Groups.Single();
        TestContext.Out.WriteLine($"{group}, {string.Join(", ", group.Stores)}");
        Assert.That((group.Ready, group.Loads), Is.EqualTo((true, 3)));
        Assert.That(ArmyRaising.StockKg(home, "rp-1"), Is.LessThan(fuel));

        // Twelve stands: five more of two.
        world.Game.Settings.FreeArmies = true;
        for (int i = 0; i < 5; i++)
            Accepted(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, $"More {i}", JetFlight)));
        Refused(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "Too many", JetFlight)), "room for 0 more");
    }

    [Test]
    public void WhatIsInReach_FliesToABattle_IsThereWhenItBegins_AndIsRearmedOverNight()
    {
        var world = new ArmyTests.World(_world.Value).War();
        world.Game.Settings.FreeArmies = true;
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        var home = WithAirfield(world, "Red home");
        foreach (var (name, design) in new[] { ("Jets", JetFlight), ("Idle", JetFlight), ("Rotors", RotorcraftFlight) })
            Accepted(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, name, design)));
        var idle = server.GetGroundForces(session).Airbases[0].Groups.Single(g => g.Name == "Idle");
        Accepted(server.SubmitCommand(session, new SetAirGroupStandbyCommand(home.Id, idle.Number, false)));

        world.Run(TimeSpan.FromHours(26));
        for (int i = 0; (world.Battles.Count == 0 || !world.Battles[0].WindowOpen) && i < 60; i++)
            world.Run(TimeSpan.FromMinutes(10));
        var battle = world.Battles.Single();
        var site = home.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Blob<GroundBattleDB>().Site;
        double km = LandRoutes.DistanceKm(ArmyTests.RedSite, site, 6371e3);
        var view = server.GetGroundForces(session).Airbases[0].Groups;
        TestContext.Out.WriteLine($"battle {km:0} km away: " + string.Join("; ", view.Select(g => $"{g.Name} reaches {g.Rating.RadiusKm:0} km and {g.Doing}")));
        Assert.That(km, Is.InRange(view.Single(g => g.Name == "Rotors").Rating.RadiusKm, view.Single(g => g.Name == "Jets").Rating.RadiusKm), "in reach of the one and not of the other");
        Assert.That(battle.Air.Select(a => a.Name), Is.EqualTo(new[] { "Jets" }));
        Assert.That(battle.Air[0].ArrivesAtBeat, Is.EqualTo(1));
        Assert.That(view.Single(g => g.Name == "Jets").Doing, Does.StartWith("flies to"));
        Assert.That(view.Where(g => g.Name != "Jets").Select(g => g.Ready), Is.All.True);
        Refused(server.SubmitCommand(session, new MoveAirGroupCommand(home.Id, view[0].Number, world.Colony("Blue home").Id)), "not ready");

        // A game saved while they are out goes on in the same way.
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        world.Run(TimeSpan.FromHours(5));
        loaded.Run(TimeSpan.FromHours(5));
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        var report = world.Battles[0].Reports[0];
        var flew = report.Air.Single();
        TestContext.Out.WriteLine(string.Join("\n", ClashLog.Lines(report, world.Game.StartingGameData).Where(l => report.Events[l.Event] is AirEvent or AirFired).Select(l => $"{l.Beat}: {l.Text}")));
        Assert.That(report.Events.OfType<SortieArrived>().First().Beat, Is.EqualTo(1));
        Assert.That(flew.Sorties, Is.InRange(1, 3));

        var jets = server.GetGroundForces(session).Airbases[0].Groups.Single(g => g.Name == "Jets");
        Assert.That((jets.Ready, jets.Aircraft, jets.Loads), Is.EqualTo((false, 2 - flew.Lost, 3 - flew.Sorties)).Or.EqualTo((false, 2 - flew.Lost, jets.Loads)));
        Assert.That(jets.ReadyAt, Is.LessThan(world.Battles[0].WindowOpens), "before the next clash");
        world.Run(jets.ReadyAt!.Value.AddMinutes(5) - world.Now);
        jets = server.GetGroundForces(session).Airbases[0].Groups.Single(g => g.Name == "Jets");
        Assert.That((jets.Ready, jets.Loads), Is.EqualTo((true, 3)));
    }

    [Test]
    public void ABaseThatIsTaken_LosesItsAircraft_AndAGroupMovesToAnother()
    {
        var world = new ArmyTests.World(_world.Value);
        world.Game.Settings.FreeArmies = true;
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Blue home").FactionOwnerID }).Session!;
        Entity home = WithAirfield(world, "Blue home"), north = WithAirfield(world, "Blue north");
        Accepted(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "Jets", JetFlight)));
        Accepted(server.SubmitCommand(session, new RaiseAirGroupCommand(home.Id, "Gunships", GunshipFlight)));
        var groups = server.GetGroundForces(session).Airbases.Single(b => b.ColonyId == home.Id).Groups;
        // 800 km: the jets fly it one way, the gunships do not.
        Refused(server.SubmitCommand(session, new MoveAirGroupCommand(home.Id, groups.Single(g => g.Name == "Gunships").Number, north.Id)), "km away");
        Accepted(server.SubmitCommand(session, new MoveAirGroupCommand(home.Id, groups.Single(g => g.Name == "Jets").Number, north.Id)));
        Assert.That((Airfields.GroupsAt(home).Single().Name, Airfields.GroupsAt(north).Single().Name), Is.EqualTo(("Gunships", "Jets")));
        Assert.That(Airfields.GroupsAt(north)[0].ReadyAt, Is.GreaterThan(world.Now));
        world.Run(TimeSpan.FromHours(15));
        Assert.That(Airfields.GroupsAt(north)[0].ReadyAt, Is.Null);

        ColonyCapture.Take(home, world.Colony("Red home").FactionOwnerID, world.Now);
        Assert.That(home.Blob<AirfieldDB>().Groups, Is.Empty);
        Assert.That(Airfields.GroupsAt(north), Has.Count.EqualTo(1));
    }

    // ----- log, saves and replay -----

    /// <summary>A battle whose first clash has sorties of every end in it.</summary>
    GroundBattle Fought()
    {
        for (int seed = 1; seed < 30; seed++)
        {
            var battle = _field.Battle(seed);
            var blue = battle.Armies[1];
            var at = blue.Groups[0].PositionM;
            blue.Groups.AddRange(Battery.Select((b, i) => Placed(b.Item1, 2050 + i, at, blue.Groups[0].FacingDeg)));
            battle.OpenWindow(_field.Runner);
            for (int i = 0; i < 3; i++)
                battle.Air.Add(Air(new[] { JetFlight, RotorcraftFlight, GunshipFlight }[i], 0, i) with { Id = battle.AirNumber("test:" + i) });
            var report = battle.CloseWindow(_field.Runner);
            if (report.Events.Any(e => e is SortieAttacked) && report.Events.Any(e => e is SortieDrivenOff) && report.Events.Any(e => e is SortieShotDown))
                return battle;
        }
        throw new AssertionException("no clash has them all");
    }

    [Test]
    public void EverySortie_IsInTheLog_TheReport_AndASave()
    {
        var battle = Fought();
        var report = battle.Reports[0];
        string log = ClashLog.Write(report, _field.Data);
        TestContext.Out.WriteLine(string.Join("\n", ClashLog.Lines(report, _field.Data).Where(l => report.Events[l.Event] is AirEvent or AirFired).Select(l => $"{l.Beat}: {l.Text}")));
        Assert.That(log, Does.Contain("comes in from the").And.Contain("attacks").And.Contain("is driven off").And.Contain("SHOOTS DOWN"));

        var copy = GroundBattleJson.Copy(battle);
        Assert.That(JsonConvert.SerializeObject(copy.Reports), Is.EqualTo(JsonConvert.SerializeObject(battle.Reports)));
        Assert.That(copy.Reports[0].Events.Select(e => e.GetType()), Is.EqualTo(report.Events.Select(e => e.GetType())));

        // The playback ends where the clash did: what was fired at aircraft is gone, and what they hit is hit.
        var last = ClashPlayback.Frames(copy.Reports[0], _field.Rules.Beats)[^1].ToDictionary(g => g.State.Id, g => g.State);
        foreach (var end in report.Sides.SelectMany(s => s.End))
        {
            Assert.That(last[end.Id].Members.Sum(m => (m.Condition & GroundCondition.Out) != 0 ? m.Count : 0), Is.EqualTo(end.CountWithAny(GroundCondition.Out)));
            Assert.That(last[end.Id].Ammo, Is.EquivalentTo(end.Ammo));
        }

        var sides = AfterActionReport.OfBattle(battle.Reports, battle.SideNames, battle.Armies.ToDictionary(a => a.Number, a => a.Name), _field.Data);
        var rows = sides[0].Groups.Where(g => g.Force == "Air group").ToList();
        TestContext.Out.WriteLine(string.Join("\n", rows.Select(r => $"{r.Name}: {r.Started} aircraft, {r.Out} lost, fired {r.Fired}, {r.PeopleOut} people and {r.VehiclesOut} vehicles out. {r.Note}")));
        Assert.That(rows.Sum(r => r.Out), Is.EqualTo(report.Events.OfType<SortieShotDown>().Count()));
        Assert.That(rows.Select(r => r.Started - r.Out), Is.EqualTo(rows.Select(r => r.Left)));
        Assert.That(sides[1].Groups.Sum(g => g.VehiclesOut), Is.GreaterThanOrEqualTo(rows.Sum(r => r.Out)), "whoever shot them down has them to his name");
    }

    /// <summary>With PULSAR_AIR_PICTURES set to a folder, pictures of it all are left there.</summary>
    [Test]
    public void TheClient_ShowsAirfields_AndPlaysSortiesBack_In2DAnd3D()
    {
        var world = new ArmyTests.World(_world.Value).War();
        world.Game.Settings.FreeArmies = true;
        var home = WithAirfield(world, "Red home");
        foreach (var name in new[] { "First Flight", "Second Flight", "Third Flight" })
            Airfields.Raise(home, name, world.Game.StartingGameData.GroundGroups[JetFlight]);
        // Blue has something against them.
        var blue = world.Army("Blue army").Blob<ArmyDB>();
        foreach (var (group, i) in new[] { "anti-air-section", "anti-air-gun-section" }.Select((g, i) => (g, i)))
            blue.Groups.Add(GroupState.Fresh(900 + i, world.Game.StartingGameData.GroundGroups[group], 1, default, 0, 0, world.Game.GroundCombat.Runner));
        world.Run(TimeSpan.FromHours(26));
        for (int i = 0; (world.Battles.Count == 0 || world.Battles[0].Reports.Count == 0) && i < 60; i++)
            world.Run(TimeSpan.FromMinutes(30));

        string? pictures = Environment.GetEnvironmentVariable("PULSAR_AIR_PICTURES");
        using var screen = new HeadlessClient(world.Game, home.FactionOwnerID);
        int battle = home.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Id;
        var clash = screen.Client.GetGroundClash(battle, 0);
        var report = world.Battles[0].Reports[0];
        TestContext.Out.WriteLine(string.Join("\n", clash.Sorties.Select(s => $"{clash.Air[s.Air].Name} {s.Number}: beats {s.Beat} to {s.EndBeat}, {s.End}, {s.Lost.Count} of {s.Aircraft} lost, {s.Fire.Count} groups fired, {string.Join(", ", s.Attacks.Select(a => $"{a.Rounds} {a.Weapon}"))}")));
        Assert.That(clash.Reason, Is.Empty);
        Assert.That(clash.Air.Select(a => (a.Aircraft, a.Lift)), Is.All.EqualTo((2, GroundLift.Wings)));
        Assert.That(clash.Sorties, Has.Count.EqualTo(report.Air.Sum(a => a.Sorties)));
        Assert.That(clash.Sorties.Sum(s => s.Lost.Count), Is.EqualTo(report.Air.Sum(a => a.Lost)));
        Assert.That(clash.Sorties.Sum(s => s.Attacks.Count), Is.EqualTo(report.Events.OfType<SortieAttacked>().Count()));
        Assert.That(clash.Sorties.Count(s => s.End == GroundSortieEnd.DrivenOff), Is.EqualTo(report.Events.OfType<SortieDrivenOff>().Count()));

        // They fly over the ground, without a jump, and are gone when the sortie is.
        var player = new GroundClashPlayer(clash);
        var scene = new GroundScene3D(player);
        for (int s = 0; s < clash.Sorties.Count; s++)
        {
            var sortie = clash.Sorties[s];
            foreach (float t in new[] { 0.05f, 0.3f, 0.45f, 0.6f, 0.95f })
            {
                player.Seek(sortie.EndBeat + t);
                scene.Paint(320, 200, t, 1, 0, -1);
                var seen = scene.Aircraft.Where(a => a.Sortie == s).ToList();
                Assert.That(seen.Count, t < 0.3f ? Is.EqualTo(sortie.Aircraft) : Is.InRange(sortie.Aircraft - sortie.Lost.Count, sortie.Aircraft));
                foreach (var (_, figure) in seen)
                    Assert.That(figure.Foot.Z, Is.GreaterThanOrEqualTo(scene.Relief.HeightAt(figure.Foot.X, figure.Foot.Y) - 0.1f));
            }
            System.Numerics.Vector3? before = null;
            var objective = new System.Numerics.Vector2((float)clash.ObjectiveXM, (float)clash.ObjectiveYM);
            for (double at = sortie.Beat; at < sortie.EndBeat + 1; at += 0.01)
            {
                var now = GroundAir3D.Lead(scene.Relief, sortie, GroundLift.Wings, objective, at);
                if (before is { } was)
                    Assert.That(System.Numerics.Vector3.Distance(was, now), Is.LessThan(200), $"sortie {s} at {at:0.00}");
                before = now;
            }
        }

        var forces = GroundForcesWindow.GetInstance();
        forces.Open(GroundForcesWindow.View.Air);
        screen.Frame(3);
        Assert.That(((GroundAirbases)typeof(GroundForcesWindow).GetField("_airbases", HeadlessClient.Any)!.GetValue(forces)!).Picked, Is.Empty, "the player picks the aircraft");
        if (pictures != null)
            screen.Save(Path.Combine(pictures, "airfield.png"));
        forces.SetActive(false);
        var window = GroundBattleWindow.GetInstance();
        window.Open(battle, 0);
        screen.Frame(3);
        var shown = (GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!;
        var view = typeof(GroundBattleWindow).GetField("_view", HeadlessClient.Any)!;
        foreach (var end in clash.Sorties.Select(s => s.End).Distinct())
        {
            var sortie = clash.Sorties.Where(s => s.End == end).MaxBy(s => s.Lost.Count)!;
            foreach (int kind in new[] { 0, 1 })
                foreach (double t in new[] { 0.3, 0.45, 0.62 })
                {
                    view.SetValue(window, kind);
                    shown.Seek(sortie.EndBeat + t);
                    screen.Frame(3);
                    if (pictures != null)
                        screen.Save(Path.Combine(pictures, $"{end}-{(kind == 0 ? "2d" : "3d")}-{t:0.00}.png"));
                }
        }
        window.SetActive(false);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Fights inside buildings: rooms and doors, breaching charges, air that rushes out and in, and whole assaults.</summary>
[TestFixture]
public class InteriorTests
{
    static readonly RoomAir Vacuum = default, Venus = new(0, 0, 9000), Earth = new(21, 80);

    ClashTestField _field = null!;
    GroundInteriorRulesBlueprint _rules = null!;
    InteriorClash _clash = null!;

    [SetUp]
    public void Basemod()
    {
        _field = new ClashTestField(coarse: true);
        _rules = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Interior!;
        _clash = new InteriorClash(_field.Runner);
    }

    InteriorMap Map(string structure, RoomAir outside) => InteriorMaps.Of(_field.Data.GroundStructures[structure], outside, _rules);
    static int Room(InteriorMap map, string name) => map.Rooms.Single(r => r.Name == name).Id;
    InteriorGroup Group(int id, int side, int room, string design = "rifle-section")
        => _clash.Group(side, room, GroupState.Fresh(id, _field.Data.GroundGroups[design], 1, default, 0, 0, _field.Runner));
    static int Out(InteriorFight fight, int side) => fight.Groups.Where(g => g.Side == side).Sum(g => g.State.CountWithAny(GroundCondition.Out));
    static string Text(InteriorFight fight) => JsonConvert.SerializeObject(fight);
    static InteriorMap Breach(InteriorMap map, int passage)
        => map with { Passages = map.Passages.Select(p => p.Id == passage ? p with { State = PassageState.Breached } : p).ToList() };

    /// <summary>Attackers outside; the defenders in the rooms named.</summary>
    InteriorFight Assault(int seed, string structure, RoomAir outside, int attackers, params (string Room, string Design)[] defenders)
    {
        var map = Map(structure, outside);
        return _clash.Start(SeedTree.Root(seed), map, Enumerable.Range(1, attackers).Select(i => Group(i, 0, InteriorMap.Outside, "assault-section"))
            .Concat(defenders.Select((d, i) => Group(101 + i, 1, Room(map, d.Room), d.Design))));
    }

    [Test]
    public void EveryStructureOfTheData_IsAMapOfRoomsAndDoors()
    {
        Assert.That(_field.Data.GroundStructures.Keys, Is.EquivalentTo(new[] { "habitat-dome", "command-bunker", "hab-block" }));
        foreach (var plan in _field.Data.GroundStructures.Values)
        {
            var map = InteriorMaps.Of(plan, Vacuum, _rules);
            Assert.That(map.Problem(), Is.Null, plan.Name);
            Assert.That(map.Rooms.All(r => r.HeldBy == 1 && r.Air.PressureKPa > 95 && r.Air.OxygenShare > 0.15), Is.True, plan.Name);
        }
        var dome = Map("habitat-dome", Vacuum);
        Assert.That(dome.IsOnHull(Room(dome, "dome")), Is.True);
        Assert.That(dome.IsOnHull(Room(dome, "command centre")), Is.False);

        var bad = new GroundStructureBlueprint { UniqueID = "bad", Rooms = { new() { Id = "a", VolumeM3 = 10, Objective = true } }, Passages = { new() { From = "outside", To = "b", AreaM2 = 1 } } };
        Assert.That(() => InteriorMaps.Of(bad, Vacuum, _rules), Throws.ArgumentException.With.Message.Contains("'b'"));
        bad.Passages.Clear();
        Assert.That(() => InteriorMaps.Of(bad, Vacuum, _rules), Throws.ArgumentException.With.Message.Contains("outside"));
    }

    [Test]
    public void ABreach_LetsTheAirOut_AndPutsTheFireOut_AndClosedDoorsHold()
    {
        var map = Map("habitat-dome", Vacuum);
        int dome = Room(map, "dome"), quarters = Room(map, "quarters");
        // The door of the quarters stands open: it shuts itself when the pressure falls.
        map = map with
        {
            Rooms = map.Rooms.Select(r => r.Id == dome ? r with { Fire = 80 } : r).ToList(),
            Passages = map.Passages.Select(p => p.RoomA == dome && p.RoomB == quarters ? p with { State = PassageState.Open } : p).ToList(),
        };
        map = Breach(map, map.Passages.Single(p => p.LeadsOutside && p.RoomB == dome).Id);
        var pressures = new List<double> { map.Rooms[dome].Air.PressureKPa };
        for (int beat = 0; beat < 10; beat++)
        {
            map = InteriorAtmosphere.After(map, _rules.BeatSeconds, _rules);
            pressures.Add(map.Rooms[dome].Air.PressureKPa);
        }
        TestContext.Out.WriteLine(string.Join(", ", pressures.Select(p => p.ToString("0.0"))));
        Assert.That(pressures, Is.Ordered.Descending);
        Assert.That(pressures[1], Is.GreaterThan(10), "a large dome takes a while");
        Assert.That(pressures[^1], Is.LessThan(0.1));
        Assert.That(map.Rooms[dome].Fire, Is.Zero, "no oxygen left");
        Assert.That(map.Passages.Single(p => p.RoomA == dome && p.RoomB == quarters).State, Is.EqualTo(PassageState.Closed));
        Assert.That(map.Rooms[quarters].Air.PressureKPa, Is.GreaterThan(30));
        Assert.That(map.Rooms[Room(map, "command centre")].Air.PressureKPa, Is.EqualTo(101).Within(1e-9), "behind a shut door");
    }

    [Test]
    public void OnADenseWorld_TheAirRushesIn_WithItsPoison()
    {
        var map = Map("habitat-dome", Venus);
        int dome = Room(map, "dome");
        map = InteriorAtmosphere.After(Breach(map, map.Passages.Single(p => p.LeadsOutside && p.RoomB == dome).Id), _rules.BeatSeconds, _rules);
        var air = map.Rooms[dome].Air;
        Assert.That(air.PressureKPa, Is.InRange(1000, 9000));
        Assert.That(air.PoisonKPa, Is.GreaterThan(900));
        Assert.That(air.OxygenKPa, Is.EqualTo(21).Within(1), "what was there is pressed together, not lost");
        Assert.That(InteriorAtmosphere.Danger(air, _rules), Is.EqualTo(_rules.CrushOutChance));

        var earth = InteriorAtmosphere.Of(new Dictionary<string, float> { ["oxygen"] = 0.21f, ["nitrogen"] = 0.79f }, _field.Data);
        Assert.That(InteriorAtmosphere.Danger(earth, _rules), Is.Zero);
        var carbonDioxide = InteriorAtmosphere.Of(new Dictionary<string, float> { ["carbon-dioxide"] = 0.9f, ["nitrogen"] = 0.1f }, _field.Data);
        Assert.That(carbonDioxide.PoisonKPa, Is.EqualTo(0.9 * 101.325).Within(0.01));
        Assert.That(InteriorAtmosphere.Danger(carbonDioxide, _rules), Is.EqualTo(_rules.BadAirOutChance));
    }

    [Test]
    public void BetweenTwoRooms_NoGasIsLostOrMade()
    {
        var map = Map("hab-block", Vacuum);
        var rooms = map.Rooms.Select(r => r.Name == "hall" ? r with { Air = new RoomAir(5, 90, 3, 40) } : r).ToList();
        map = map with { Rooms = rooms, Passages = map.Passages.Select(p => p.LeadsOutside ? p : p with { State = PassageState.Breached }).ToList() };
        RoomAir All(InteriorMap m) => m.Rooms.Aggregate(new RoomAir(), (sum, r) => sum + r.Air * r.VolumeM3);
        var before = All(map);
        for (int i = 0; i < 200; i++)
            map = InteriorAtmosphere.After(map, _rules.BeatSeconds, _rules);
        var after = All(map);
        Assert.That(after.OxygenKPa, Is.EqualTo(before.OxygenKPa).Within(1e-6));
        Assert.That(after.InertKPa, Is.EqualTo(before.InertKPa).Within(1e-6));
        Assert.That(after.PoisonKPa, Is.EqualTo(before.PoisonKPa).Within(1e-6));
        Assert.That(after.Smoke, Is.EqualTo(before.Smoke).Within(1e-6));
        Assert.That(map.Rooms.Max(r => r.Air.PressureKPa) - map.Rooms.Min(r => r.Air.PressureKPa), Is.LessThan(0.01));
        Assert.That(map.Rooms.Max(r => r.Air.Smoke) - map.Rooms.Min(r => r.Air.Smoke), Is.LessThan(5), "it has spread through all of them");
    }

    /// <summary>Pulsar's own rules for doors and walls, which every damage engine shares.</summary>
    [Test]
    public void Charges_BreachADoorAtOnce_AndABunkersDoorWithSeveral()
    {
        var dome = _clash.Run(Assault(1, "habitat-dome", Vacuum, 1), 2);
        var set = dome.Events.OfType<ChargesSet>().First();
        Assert.That((set.Beat, set.Charges), Is.EqualTo((0, 1)));
        var off = dome.Events.OfType<ChargesWentOff>().First();
        Assert.That((off.Beat, off.PassageId, off.Breached), Is.EqualTo((1, set.PassageId, true)));
        Assert.That(dome.Map.Passages[off.PassageId].State, Is.EqualTo(PassageState.Breached));
        Assert.That(dome.Groups[0].Charges, Is.EqualTo(19));

        var bunker = _clash.Run(Assault(1, "command-bunker", Vacuum, 1), 1);
        Assert.That(bunker.Groups[0].Sets, Is.EqualTo(3), "400 hit points at 140 a charge");

        // A weak charge leaves the door standing, but weaker.
        _field.Data.GroundComponents["breaching-kit"].Charge = new GroundChargeBlueprint { Count = 1, TntKg = 0.05 };
        _field.Data.GroundGroups["assault-section"].Members["assault-trooper"] = 3;
        var weak = _clash.Run(Assault(1, "habitat-dome", Vacuum, 1), 2);
        // 3 charges of 14 are too few for any way in, so nobody sets one.
        Assert.That(weak.Events.OfType<ChargesSet>(), Is.Empty);
        Assert.That(_clash.Run(weak).Outcome, Is.EqualTo(InteriorOutcome.Held));
    }

    [Test]
    public void InAVacuum_PeopleWithoutSuitsDrop_AndThoseInSuitsFightOn()
    {
        var map = Map("hab-block", Vacuum);
        int hall = Room(map, "hall");
        map = Breach(map, map.Passages.Single(p => p.LeadsOutside && p.RoomB == hall).Id);
        // Nothing to run to: every door of the hall is locked for good.
        map = map with { Passages = map.Passages.Select(p => p.State == PassageState.Breached || p.Kind == PassageKind.Bulkhead ? p : p with { Kind = PassageKind.Bulkhead, State = PassageState.Locked }).ToList() };
        // The attackers have no rounds, so that nothing but the air harms the defenders.
        var attackers = Group(1, 0, InteriorMap.Outside, "assault-section");
        attackers = attackers with { Charges = 0, State = attackers.State with { Ammo = new Dictionary<string, int>() } };
        InteriorFight Fight(string design) => _clash.Run(_clash.Start(SeedTree.Root(3), map, new[] { attackers, Group(101, 1, hall, design) }), 4);
        var (bare, suited) = (Fight("rifle-section"), Fight("assault-section"));
        Assert.That(bare.Events.OfType<MemberStricken>().Count(m => m.GroupId == 101 && !m.ByFire), Is.GreaterThanOrEqualTo(5));
        Assert.That(suited.Events.OfType<MemberStricken>().Where(m => m.GroupId == 101), Is.Empty);
        Assert.That(suited.Events.OfType<GroupFired>().Count(f => f.GroupId == 101), Is.GreaterThan(1));
    }

    [Test]
    public void AStrongAssault_CapturesTheDome_RoomByRoom()
    {
        var fight = _clash.Run(Assault(7, "habitat-dome", Vacuum, 5, ("dome", "rifle-section"), ("command centre", "rifle-section")));
        Print(fight);
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(fight.Map.Rooms.Where(r => r.Objective).All(r => r.HeldBy == 0), Is.True);
        Assert.That(fight.Events.OfType<RoomTaken>().Count(), Is.GreaterThanOrEqualTo(3));
        Assert.That(fight.Events.OfType<GroupFired>(), Is.Not.Empty);
        Assert.That(fight.Events.OfType<GroupFired>().All(f => f.Hits <= f.Rounds), Is.True);
        Assert.That(Out(fight, 0), Is.GreaterThan(0), "it is no walk");
    }

    [Test]
    public void AGarrisonThatIsStronger_HoldsTheBunker()
    {
        var fight = _clash.Run(Assault(7, "command-bunker", Earth, 1, ("guard room", "supported-rifle-section"), ("corridor", "supported-rifle-section"), ("command room", "supported-rifle-section")));
        Print(fight);
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Held));
        Assert.That(fight.Map.Rooms.Single(r => r.Objective).HeldBy, Is.EqualTo(1));
    }

    /// <summary>Every fight ends, whoever is in it, and more attackers win more often.</summary>
    [Test]
    public void EveryFightEnds_AndNumbersCount()
    {
        foreach (string structure in _field.Data.GroundStructures.Keys)
        {
            string goal = _field.Data.GroundStructures[structure].Rooms.First(r => r.Objective).Name, first = _field.Data.GroundStructures[structure].Rooms[1].Name;
            int Won(int attackers)
            {
                var fights = Enumerable.Range(1, 12).Select(seed => _clash.Run(Assault(seed, structure, Earth, attackers, (first, "rifle-section-armoured"), (goal, "rifle-section-armoured")))).ToList();
                Assert.That(fights.Select(f => f.Outcome), Has.None.EqualTo(InteriorOutcome.Undecided));
                int won = fights.Count(f => f.Outcome == InteriorOutcome.Captured);
                TestContext.Out.WriteLine($"{structure}: {attackers} sections take it {won} times of 12, {fights.Average(f => f.Beat):0} beats, out: attackers {fights.Average(f => Out(f, 0)):0.0}, defenders {fights.Average(f => Out(f, 1)):0.0}");
                return won;
            }
            int one = Won(1), three = Won(3);
            Assert.That(one, Is.LessThan(12), structure);
            Assert.That(three, Is.GreaterThan(one), structure);
        }
    }

    [Test]
    public void TheSameFight_IsTheSame_AlsoAfterASaveInTheMiddle_AndInAnyOrder()
    {
        var start = Assault(11, "habitat-dome", Venus, 4, ("dome", "assault-section"), ("command centre", "rifle-section"), ("life support", "assault-section"));
        var whole = _clash.Run(start);
        Assert.That(whole.Beat, Is.GreaterThan(5));
        Assert.That(Text(_clash.Run(start)), Is.EqualTo(Text(whole)));
        for (int beats = 1; beats < whole.Beat; beats++)
            Assert.That(Text(_clash.Run(GroundBattleJson.Copy(_clash.Run(start, beats)))), Is.EqualTo(Text(whole)), $"saved after {beats} beats");
        Assert.That(Text(new InteriorClash(_field.NewRunner(backwards: true)).Run(start)), Is.EqualTo(Text(whole)));
        Assert.That(Text(_clash.Run(start with { Seed = SeedTree.Root(12) })), Is.Not.EqualTo(Text(whole)));
    }

    /// <summary>The same rules on DamageSim3D's tables: only what a hit does differs.</summary>
    [Test]
    public void WithDamageSim3D_AnAssaultIsNotCoarse_AndEnds()
    {
        var field = new ClashTestField();
        if (field.EngineId == Pulsar4X.Damage.SimpleDamageEngine.EngineId)
            Assert.Ignore("The DamageSim3D package here has no GroundTargets.");
        (_field, _clash) = (field, new InteriorClash(field.Runner));
        var fight = _clash.Run(Assault(7, "habitat-dome", Vacuum, 5, ("dome", "rifle-section"), ("command centre", "rifle-section")));
        Print(fight);
        Assert.That(fight.Coarse, Is.False);
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Captured));
    }

    [Test]
    public void AVehicle_DoesNotFitThroughADoor()
        => Assert.That(() => _clash.Start(1, Map("hab-block", Vacuum), new[] { Group(1, 0, InteriorMap.Outside, "tank-squad") }), Throws.ArgumentException.With.Message.Contains("tank"));

    static void Print(InteriorFight fight)
    {
        TestContext.Out.WriteLine($"{fight.Outcome} after {fight.Beat} beats, out: attackers {Out(fight, 0)}, defenders {Out(fight, 1)}, seed {fight.Seed}");
        foreach (var e in fight.Events.Where(e => e is not (GroupPressed or MemberHit or MemberStricken)))
            TestContext.Out.WriteLine($"  {e}");
    }
}

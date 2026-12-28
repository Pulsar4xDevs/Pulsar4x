using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Power armour: what it is made of, what is shot at, the seats it takes, its fights and its saves. What research it waits for is in <see cref="GroundTechTreeTests"/>, its figure in <see cref="ArmyTests"/>.</summary>
[TestFixture]
[NonParallelizable]
public class PowerArmourTests
{
    const string Light = "light-exoskeleton", Sealed = "sealed-power-armour", Human = "species-human";

    byte[] _start = Array.Empty<byte>();
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void AWorld() => _start = ArmyTests.NewWorld(retired: false);

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    string? Problem(IEnumerable<string> parts) => GroundDesigner.Problem(GroundDesigner.Draft(new GroundDesignSpec("Test", Human, parts.ToList(), 0), _data, "test", 1), 1, _data);

    List<string> Parts(string design, string[]? without = null, params string[] with) => _data.GroundDesigns[design].Components.Except(without ?? Array.Empty<string>()).Concat(with).ToList();

    // ----- the design -----

    [Test]
    public void TheStarterDesigns_ArePowerArmour_LightAndSealed() => Assert.Multiple(() =>
    {
        foreach (var (id, closed, airtight, seats) in new[] { (Light, false, false, 2), (Sealed, true, true, 3) })
        {
            var design = _data.GroundDesigns[id];
            var parts = design.PartsIn(_data).ToList();
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, id);
            Assert.That(GroundPowerArmour.Is(design, _data), Is.True, id);
            Assert.That((GroundPowerArmour.FrameOf(parts)!.Closed, parts.Any(p => p.Sealed), GroundPowerArmour.SeatsFor(design, _data)), Is.EqualTo((closed, airtight, seats)), id);
            Assert.That(parts.Sum(p => p.MassKg), Is.LessThanOrEqualTo(GroundPowerArmour.CarriesKg(parts)), id);
        }
        double Kg(string id) => _data.GroundDesigns[id].PartsIn(_data).Sum(p => p.MassKg);
        Assert.That(Kg(Light), Is.InRange(2 * Kg("rifle-soldier"), Kg(Sealed)));
        Assert.That(Kg(Sealed), Is.LessThan(Kg("supply-truck") / 10));
        Assert.That(GroundPowerArmour.Is(_data.GroundDesigns["rifle-soldier"], _data), Is.False);
        Assert.That(GroundPowerArmour.SeatsFor(_data.GroundDesigns["rifle-soldier"], _data), Is.EqualTo(1));
        Assert.That(GroundPowerArmour.SeatsFor(_data.GroundDesigns["tank"], _data), Is.Zero);
    });

    static readonly object[] _wrong =
    {
        new object[] { Light, "suit-battery", "", "Nothing powers it" },
        new object[] { Light, "light-servos", "", "Nothing moves its frame" },
        new object[] { Light, "light-machine-gun,light-machine-gun-belts", "", "It needs a weapon" },
        new object[] { Light, "", "suit-life-support", "" },
        new object[] { Light, "", "light-servos", "" },
        new object[] { Light, "", "heavy-mount-missing-gun", "" },
        new object[] { Sealed, "steel-helmet-shell", "", "It cannot keep air in without a shell on the head" },
        new object[] { Sealed, "light-weapon-mount", "", "is too large for the hands" },
        new object[] { Sealed, "suit-heavy-battery", "suit-battery", " kW, and it needs " },
        new object[] { Sealed, "heavy-servos", "light-servos", "Its actuators carry 150 kg" },
        new object[] { Sealed, "", "ceramic-torso-shell", "There is place for only one shell on the" },
        new object[] { Sealed, "", "helmet", "There is no room for" },
        new object[] { Sealed, "", "tank-track", "is not for power armour" },
    };

    [TestCaseSource(nameof(_wrong))]
    public void WhatIsWrongWithADesign_IsSaid(string design, string without, string with, string says)
    {
        if (with != "" && !_data.GroundComponents.ContainsKey(with))
            Assert.That(with, Does.Contain("missing"), "a part of the data");
        else
            Assert.That(Problem(Parts(design, without.Split(','), with == "" ? Array.Empty<string>() : new[] { with })), says == "" ? Is.Not.Null : Does.Contain(says));
    }

    /// <summary>Its parts are for power armour alone: a soldier cannot carry them.</summary>
    [Test]
    public void ASoldier_CannotCarryItsParts()
    {
        foreach (var part in _data.GroundComponents.Values.Where(GroundPowerArmour.IsPartOf).Where(p => p.Kind != GroundComponentKind.PoweredFrame))
            Assert.That(Problem(Parts("rifle-soldier", null, part.UniqueID)), Is.Not.Null, part.Name);
    }

    [Test]
    public void AThickerShell_WeighsMore_AndIsThickerInTheScene()
    {
        GroundDesignBlueprint With(double percent) => GroundDesigner.Draft(new GroundDesignSpec("Test", Human, Parts(Sealed), 0)
            { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["steel-torso-shell"] = new Dictionary<string, double> { ["ThicknessPercent"] = percent } } }, _data, "test", 1);
        var (thin, thick) = (With(100), With(150));
        double Kg(GroundDesignBlueprint d) => d.PartsIn(_data).Single(p => p.UniqueID == "steel-torso-shell").MassKg;
        Assert.That(Kg(thick), Is.EqualTo(1.5 * Kg(thin)).Within(1).Percent);
        double Mm(GroundDesignBlueprint d) => GroundSceneBuilder.Build(d, _data).Scene.Geometry3D!.Plates.Where(p => p.MaterialKey.Contains("steel")).Max(p => 1000 * p.ThicknessM);
        Assert.That(Mm(thick), Is.EqualTo(1.5 * Mm(thin)).Within(1).Percent);
    }

    // ----- what is shot at -----

    [Test]
    public void ThePilot_StandsInTheShell_WithThePackAndTheActuatorsRoundThem([Values(Light, Sealed)] string id) => Assert.Multiple(() =>
    {
        var target = GroundSceneBuilder.Build(_data.GroundDesigns[id], _data);
        var bare = GroundSceneBuilder.Build(_data.GroundDesigns["rifle-soldier"], _data);
        Assert.That(target.IsPerson, Is.True);
        foreach (var (slot, role) in bare.Roles)
        {
            Assert.That(target.Roles[slot], Is.EqualTo(role), slot);
            Assert.That(target.Scene.Geometry3D!.Modules.Single(m => m.SlotId == slot).HalfExtentsM, Is.EqualTo(bare.Scene.Geometry3D!.Modules.Single(m => m.SlotId == slot).HalfExtentsM), "the pilot is as large as any person");
        }
        Assert.That(target.Roles.Where(r => r.Value == GroundPartRole.Power).Select(r => r.Key.Split('-')[0]), Is.EquivalentTo(new[] { "power", "actuator", "actuator", "actuator", "actuator" }));
        double Tall(GroundTarget t) => t.Scene.Hull!.LengthM;
        double Deep(GroundTarget t) => t.Scene.Hull!.Stations.Max(s => s.HalfHeightM);
        Assert.That(Tall(target), Is.InRange(Tall(bare) + 0.04, Tall(bare) + 0.4));
        Assert.That(Deep(target), Is.GreaterThan(Deep(bare) + 0.05));
        // All is within the outline.
        foreach (var volume in target.Scene.Geometry3D!.Modules)
        {
            var near = target.Scene.Hull!.Stations.OrderBy(s => Math.Abs(s.XM - volume.CenterM.X)).First();
            Assert.That(Math.Abs(volume.CenterM.Y), Is.LessThan(near.HalfWidthM), volume.SlotId);
            Assert.That(Math.Abs(volume.CenterM.Z), Is.LessThan(near.HalfHeightM), volume.SlotId);
        }
    });

    [Test]
    public void ALostPackOrActuator_StopsIt_AndDoesNotHurtThePilot()
    {
        var target = GroundSceneBuilder.Build(_data.GroundDesigns[Sealed], _data);
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        GroundCondition Of(params string[] lost) => GroundConditions.Classify(target, lost.Select(s => new ComponentDamage(s, 1, 0, true)).ToList(), rules);
        string vital = target.Roles.First(r => r.Value == GroundPartRole.Vital).Key;
        foreach (var (slot, _) in target.Roles.Where(r => r.Value == GroundPartRole.Power))
            Assert.That(Of(slot), Is.EqualTo(GroundCondition.MobilityOut), slot);
        Assert.That(Of(vital) & GroundCondition.Out, Is.EqualTo(GroundCondition.Out));
    }

    [Test]
    public void ShotsGoThroughTheShell_IntoThePilotAndTheMachines()
    {
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(registry);
        if (!(registry.TryGet(DamageEngineRegistry.DamageSim3DEngineId, out var factory) && factory.Info.Has(DamageCaps.GroundTargets)))
            Assert.Ignore("The DamageSim3D package here has no GroundTargets.");
        var sampler = new DuelTableSampler(_data, registry, DamageEngineRegistry.DamageSim3DEngineId, DamageEngineContext.Default with { ThreadCount = 2 });
        var tables = new DuelTables();
        double Share(string attacker, string defender, GroundCondition any, GroundAspect? aspect = null)
            => tables.Get(_data.GroundDesigns[attacker], _data.GroundDesigns[defender], _data, sampler)!.Rows.Where(r => aspect == null || r.Aspect == aspect).Average(r => r.ShareWithAny(any));
        const GroundCondition down = GroundCondition.Out, stopped = GroundCondition.MobilityOut;
        foreach (string defender in new[] { "rifle-soldier", Light, Sealed })
            TestContext.Out.WriteLine(FormattableString.Invariant($"{defender}: rifle {Share("rifle-soldier", defender, down):0.00} down, {Share("rifle-soldier", defender, stopped):0.00} stopped; 30 mm {Share("anti-air-vehicle", defender, down):0.00} down; tank {Share("tank", defender, down):0.00} down, {Share("tank", defender, stopped, GroundAspect.Rear):0.00} stopped from behind"));
        Assert.Multiple(() =>
        {
            Assert.That(Share("rifle-soldier", Sealed, down), Is.LessThan(0.5 * Share("rifle-soldier", "rifle-soldier", down)), "the shell stops rifles");
            Assert.That(Share("rifle-soldier", Light, down), Is.LessThan(Share("rifle-soldier", "rifle-soldier", down)).And.GreaterThan(Share("rifle-soldier", Sealed, down)), "light plates stop some");
            Assert.That(Share("tank", Sealed, down), Is.GreaterThan(0.1), "a tank gun goes through the shell into the pilot");
            Assert.That(Share("tank", Sealed, stopped, GroundAspect.Rear), Is.GreaterThan(0), "and into the pack and the actuators");
        });
    }

    // ----- armies -----

    static Entity Put(ArmyTests.World world, string of, RoutePoint place, string name, ArmyPosture posture, params (string Group, int Count)[] groups)
        => GroundArmies.Place(world.Colony(of).FactionOwnerID, world.Colony(of).Need<ColonyInfoDB>().PlanetEntity, place, name, groups.ToDictionary(g => g.Group, g => g.Count), posture, world.Colony(of).Id);

    [Test]
    public void ItTakesMoreSeatsThanASoldier_OnLandAtSeaAndInTheHold()
    {
        var world = new ArmyTests.World(_start);
        var data = world.Game.StartingGameData;
        IReadOnlyList<GroupState> Of(params (string, int)[] groups) => Put(world, "Red home", ArmyTests.RedSite, "Test", ArmyPosture.Defend, groups).Need<ArmyDB>().Groups;
        var suits = Of(("power-armour-squad", 1));
        Assert.Multiple(() =>
        {
            Assert.That(SeaTransports.NeedsOf(suits, data), Is.EqualTo(new SeaLift(12, 0)), "four of them in three seats each, and no room on a vehicle deck");
            Assert.That(SeaTransports.NeedsOf(Of(("exoskeleton-squad", 1)), data), Is.EqualTo(new SeaLift(12, 0)), "six in two seats each");
            // The carrier of a rifle section has 10 seats: enough for ten soldiers, not for four suits.
            Assert.That(GroundTransports.AllRide(Of(("rifle-section", 1), ("troop-carrier-squad", 1)).ToList(), data), Is.True);
            double suitKg = data.GroundDesigns[Sealed].PartsIn(data).Sum(p => p.MassKg);
            Assert.That(Planetfall.BerthKg(world.Game, suits), Is.EqualTo(4 * (suitKg + data.GroundCombatRules[CoreIds.GroundCombatRules].Planetfall!.BerthKgPerPerson)).Within(1));
            Assert.That(Planetfall.BerthKg(world.Game, suits), Is.LessThan(Planetfall.BerthKg(world.Game, Of(("supply-column", 1)))));
        });
        var march = GroundTransports.MarchOf(suits[0], data);
        Assert.That((march.OnFoot, march.SeatsNeeded), Is.EqualTo((4, 12)));
        Assert.That(GroundMarch.Pairs(new[] { march, new GroundMarchGroup(9001, 0, 11, false, 1) }), Is.Empty);
        Assert.That(GroundMarch.Pairs(new[] { march, new GroundMarchGroup(9001, 0, 12, false, 1) }), Has.Count.EqualTo(1));
    }

    /// <summary>The actuators set the pace of a march, and what the client works out is what the engine does.</summary>
    [Test]
    public void ItsActuatorsSetThePace()
    {
        var world = new ArmyTests.World(_start);
        var data = world.Game.StartingGameData;
        var rules = GroundArmies.RulesOf(world.Game);
        double Pace(string group) => GroundTransports.KmPerDay(Put(world, "Red home", ArmyTests.RedSite, "Test", ArmyPosture.Defend, (group, 1)).Need<ArmyDB>().Groups.ToList(), data, rules);
        Assert.That(Pace("exoskeleton-squad"), Is.EqualTo(Pace("rifle-section")).Within(0.01));
        Assert.That(Pace("power-armour-squad"), Is.EqualTo(0.9 * Pace("rifle-section")).Within(0.01));
        var fast = data.GroundDesigns[Sealed];
        fast.Components[fast.Components.IndexOf("heavy-servos")] = "fibre-actuators";
        Assert.That(Pace("power-armour-squad"), Is.EqualTo(1.35 * Pace("rifle-section")).Within(0.01));
    }

    [Test]
    public void ItFightsABattle_AndIsTheSameInASave()
    {
        BattleTests.FullField();
        var world = new ArmyTests.World(_start);
        var here = ArmyTests.RedSite;
        Put(world, "Blue home", new RoutePoint(here.LatitudeDeg, here.LongitudeDeg + 0.3), "Blue army", ArmyPosture.Defend, ("rifle-section", 4));
        var red = Put(world, "Red home", here, "Red army", ArmyPosture.Attack, ("power-armour-squad", 4), ("exoskeleton-squad", 2), ("supply-column", 1));
        Assert.That(GroundArmies.March(red, new RoutePoint(here.LatitudeDeg, here.LongitudeDeg + 0.3)), Is.True);
        for (int i = 0; i < 60 && world.Battles.All(b => b.Reports.Count == 0); i++)
            world.Run(TimeSpan.FromHours(1));
        var battle = world.Battles.Single();
        var clash = battle.Reports[0];
        var fought = clash.Sides.SelectMany(s => s.End).SelectMany(g => g.Members).ToList();
        TestContext.Out.WriteLine(string.Join("\n", fought.Select(m => $"{m.DesignId} {m.Count} {m.Condition}")));
        Assert.That(fought.Select(m => m.DesignId), Is.SupersetOf(new[] { Light, Sealed, "rifle-soldier" }));
        Assert.That(clash.Events.OfType<MemberHit>(), Is.Not.Empty);

        var again = new ArmyTests.World(ArmyTests.Save(world.Game));
        Assert.That(again.Record, Is.EqualTo(world.Record));
        var (before, after) = (world.Game.StartingGameData, again.Game.StartingGameData);
        foreach (string id in new[] { Light, Sealed })
            Assert.That(GroundSceneBuilder.Build(after.GroundDesigns[id], after).Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(before.GroundDesigns[id], before).Scene.SceneHash));
        again.Run(TimeSpan.FromHours(6));
        world.Run(TimeSpan.FromHours(6));
        Assert.That(again.Record, Is.EqualTo(world.Record), "and it goes on in the same way");
    }

    /// <summary>A design of the player's own, saved in the game and loaded with it.</summary>
    [Test]
    public void ADesignOfThePlayers_IsSaved()
    {
        var world = new ArmyTests.World(_start);
        int faction = world.Colony("Red home").FactionOwnerID;
        var spec = new GroundDesignSpec("Ceramic suit", Human, Parts(Sealed, new[] { "steel-torso-shell" }, "ceramic-torso-shell"), 0);
        var stats = GroundDesigner.Stats(world.Game, faction, spec);
        Assert.That(stats.Problem, Is.Empty);
        string? id = GroundDesigner.Save(world.Game, faction, spec, out string problem);
        Assert.That(id, Is.Not.Null, problem);
        var data = new ArmyTests.World(ArmyTests.Save(world.Game)).Game.StartingGameData;
        Assert.That(GroundPowerArmour.Is(data.GroundDesigns[id!], data), Is.True);
        Assert.That(data.GroundDesigns[id!].Components, Is.EqualTo(world.Game.StartingGameData.GroundDesigns[id!].Components));
    }
}

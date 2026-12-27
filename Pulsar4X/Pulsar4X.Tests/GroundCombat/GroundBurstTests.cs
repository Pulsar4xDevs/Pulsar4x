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

/// <summary>High explosive for the assault, fragmentation for the defence: how far each reaches, and which one soldiers take inside.</summary>
[TestFixture]
public class GroundBurstTests
{
    const string Explosive = "launcher-he", Fragments = "launcher-frag", Smoke = "launcher-smoke";

    ClashTestField _field = null!;
    GroundInteriorRulesBlueprint _rules = null!;

    [SetUp]
    public void Basemod()
    {
        _field = new ClashTestField(coarse: true);
        _rules = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Interior!;
    }

    GroundKitDesigner.Kit Kit(double calibre, bool indirect, params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double> { ["CalibreMm"] = calibre, ["BarrelCalibres"] = 26, ["ChargeRatio"] = 0.12, ["Loading"] = 0, ["RoundsPerMinute"] = 1, ["Ball"] = 0, ["He"] = 1, ["Frag"] = 1, ["Indirect"] = indirect ? 1 : 0 };
        foreach (var (id, value) in changes)
            values[id] = value;
        return GroundKitDesigner.Make(_field.Data.GroundKitTemplates["chemical-slugthrower"], new GroundKitSpec("launcher", "chemical-slugthrower", values), "launcher", null);
    }

    void AssaultAndDefence(GroundComponentBlueprint gun, GroundRoundBlueprint explosive, GroundRoundBlueprint fragments)
    {
        var (he, frag) = (RoundDamage.BurstOf(gun, explosive, _field.Rules)!, RoundDamage.BurstOf(gun, fragments, _field.Rules)!);
        TestContext.Out.WriteLine($"{explosive.CalibreMm} mm{(gun.Indirect ? " lobbed" : "")}: HE {he}, Frag {frag}");
        Assert.That(frag.OpenM, Is.GreaterThan(1.05 * he.OpenM), "fragments reach further in the open");
        Assert.That(frag.FragmentsM, Is.GreaterThan(he.BlastM).And.GreaterThan(he.FragmentsM), "and look so at a glance");
        Assert.That(he.BlastM, Is.GreaterThan(1.2 * frag.BlastM), "a thin case has more explosive in it");
        Assert.That(he.DugInM, Is.GreaterThan(frag.DugInM), "blast gets at people who are dug in");
    }

    [Test]
    public void Fragmentation_ReachesFurtherInTheOpen_AndHighExplosive_GetsAtThoseDugIn()
    {
        var data = _field.Data;
        AssaultAndDefence(data.GroundComponents["tank-gun-75mm"], data.GroundRounds["round-75mm-he"], data.GroundRounds["round-75mm-frag"]);
        foreach (double calibre in new[] { 20.0, 30, 60, 75, 105, 155 })
            foreach (bool indirect in new[] { false, true }.Where(lobbed => !lobbed || calibre >= 60))
            {
                var kit = Kit(calibre, indirect);
                AssaultAndDefence(kit.Part, kit.Rounds[0], kit.Rounds[1]);
            }
    }

    /// <summary>The radii are those of the hits that battles count with, and a stock shell does in all about what it did before it had a blast.</summary>
    [Test]
    public void TheRadii_AreThoseThatBattlesGoBy()
    {
        var (data, strike) = (_field.Data, _field.Rules.Strike);
        foreach (var (id, before) in new[] { ("round-75mm-he", 0.006), ("round-105mm-he", 0.014), ("round-105mm-howitzer", 0.014), ("round-30mm-he", 0.0006) })
        {
            var burst = data.GroundRounds[id].Burst!;
            double hits = GroundBursts.HitsPerM2(burst, _field.Rules);
            Assert.That(hits, Is.EqualTo(before).Within(10).Percent, id);
            Assert.That(Math.Pow(GroundBursts.DirectRadiusM(burst, _field.Rules) / strike.FootprintM, 2), Is.EqualTo(hits).Within(1e-12), id);
        }
        Assert.That(GroundBursts.LobbedRadiusM(data.GroundRounds["round-105mm-howitzer"].Burst!, _field.Rules), Is.EqualTo(3 * Math.Cbrt(2.2)).Within(1e-9), "artillery is as it was");
    }

    /// <summary>A howitzer that has both, on ten soldiers whom an observer sees.</summary>
    [TestCase(0, Fragments), TestCase(3, Explosive)]
    public void AHowitzerWithBoth_LobsWhatDoesMost(double dugIn, string expected)
    {
        var kit = Kit(105, true);
        Assert.That(kit.Problem, Is.Empty);
        Add(kit);
        _field.Data.GroundComponents["howitzer-105mm"].Round = Explosive;
        _field.Data.GroundComponents["howitzer-105mm"].AlsoFires = new() { Fragments };
        foreach (var design in _field.Data.GroundDesigns.Values.Where(d => d.Components.Contains("howitzer-105mm")).ToList())
            _field.Data.GroundDesigns[design.UniqueID] = GroundDesigner.Draft(new GroundDesignSpec(design.Name, "", design.Components.Where(c => !c.StartsWith("shell-box-105mm")).Append("launcher-he-load").Append("launcher-frag-load").ToList(), 1)
                { CustomHull = design.CustomHull!.Asked }, _field.Data, design.UniqueID, 1);
        string battery = _field.Data.GroundGroups.Values.First(g => g.Members.Keys.Any(d => _field.Data.GroundDesigns[d].Components.Contains("howitzer-105mm"))).UniqueID;
        var terrain = _field.Terrain(1);
        GroupState Of(int id, string group, Vec2d at, double facing, double level) => GroupState.Fresh(id, _field.Data.GroundGroups[group], 1, at, facing, level, _field.Runner);
        _field.Rules.Beats = 6;
        var setup = _field.Meeting(1) with
        {
            Sides = new[]
            {
                new ClashSide("Red", ClashPlan.Hold, new(0, 2000), new[] { Of(1, battery, new(300, 300), 0, 0), Of(2, "rifle-section", new(2300, 300), 0, 0) }),
                new ClashSide("Blue", ClashPlan.Hold, new(terrain.LengthM, 2000), new[] { Of(101, "rifle-section", new(2700, 300), 180, dugIn) }),
            },
        };
        var fired = Enumerable.Range(1, 10).SelectMany(seed => _field.Runner.Run(setup with { BattleSeed = SeedTree.Root(seed) }).Events.OfType<GroupShelled>()).Select(s => s.RoundId).ToList();
        Assert.That(fired, Is.Not.Empty);
        Assert.That(fired.Count(r => r == expected), Is.GreaterThan(fired.Count / 2));
    }

    void Add(GroundKitDesigner.Kit kit)
    {
        foreach (var round in kit.Rounds)
            _field.Data.GroundRounds[round.UniqueID] = round;
        foreach (var part in kit.Ammunition.Append(kit.Part))
            _field.Data.GroundComponents[part.UniqueID] = part;
    }

    /// <summary>Soldiers with a small launcher that has these rounds, in this order, against riflemen in one room with them.</summary>
    InteriorFight InARoom(int seed, double volumeM3, string enemies, params string[] rounds)
    {
        var kit = Kit(22, false, ("BarrelCalibres", 12), ("ChargeRatio", 0.05));
        Assert.That((kit.Problem, GroundDesigner.ForSoldiers(kit.Part)), Is.EqualTo(("", true)));
        Add(kit);
        _field.Data.GroundRounds[Smoke] = new GroundRoundBlueprint { UniqueID = Smoke, Name = "smoke", CalibreMm = 22, MassKg = 0.1, CartridgeKg = 0.1, MuzzleSpeedMs = 100, Material = "steel", Smoke = 20 };
        _field.Data.GroundComponents[Smoke + "-load"] = new GroundComponentBlueprint { UniqueID = Smoke + "-load", Name = "smoke", Kind = GroundComponentKind.Ammunition, MassKg = 1, Round = Smoke, Rounds = 10 };
        (kit.Part.Round, kit.Part.AlsoFires) = (rounds[0], rounds.Skip(1).ToList());
        _field.Data.GroundDesigns["grenadier"] = new GroundDesignBlueprint { UniqueID = "grenadier", Name = "Grenadier", Species = "species-human", Components = rounds.Select(r => r + "-load").Prepend("launcher").Prepend("uniform").ToList() };
        _field.Data.GroundGroups["grenadiers"] = new GroundGroupBlueprint { UniqueID = "grenadiers", Name = "Grenadiers", Members = { ["grenadier"] = 5 } };
        _field.Renew();
        var clash = new InteriorClash(_field.Runner);
        var plan = new GroundStructureBlueprint
        {
            UniqueID = "room", Name = "room", Rooms = { new() { Id = "a", Name = "a", VolumeM3 = volumeM3, Cover = 0.4, Objective = true } },
            Passages = { new() { From = "outside", To = "a", Kind = PassageKind.Door, State = PassageState.Locked, AreaM2 = 2, HitPoints = 1000 } },
        };
        InteriorGroup Of(int id, int side, string group) => clash.Group(side, 0, GroupState.Fresh(id, _field.Data.GroundGroups[group], 1, default, 0, 0, _field.Runner));
        return clash.Start(SeedTree.Root(seed), InteriorMaps.Of(plan, new RoomAir(21, 80), _rules), new[] { Of(1, 0, "grenadiers"), Of(2, 0, "rifle-section"), Of(101, 1, enemies) });
    }

    InteriorFight OneBeat(InteriorFight start) => new InteriorClash(_field.Runner).Run(start, 1);

    List<string> Fired(double volumeM3, string enemies, params string[] rounds) => Enumerable.Range(1, 20)
        .SelectMany(seed => OneBeat(InARoom(seed, volumeM3, enemies, rounds)).Events.OfType<GroupFired>()).Where(f => f.GroupId == 1).Select(f => f.RoundId).Distinct().ToList();

    [Test]
    public void InASmallRoom_SoldiersTakeHighExplosive_WhicheverIsListedFirst()
    {
        foreach (string enemies in new[] { "rifle-section", "rifle-section-armoured" })
        {
            Assert.That(Fired(60, enemies, Fragments, Explosive), Is.EqualTo(new[] { Explosive }), enemies);
            Assert.That(Fired(60, enemies, Explosive, Fragments), Is.EqualTo(new[] { Explosive }), enemies);
        }
        Assert.That(Fired(60, "rifle-section", Smoke, Fragments), Is.EqualTo(new[] { Fragments }), "all there is but smoke");
        Assert.That(Fired(60, "rifle-section", Smoke), Is.Empty, "smoke is not for shooting at people");
    }

    [Test]
    public void InALargeHall_WhereNoWallHelpsTheBlast_TheyTakeFragmentation()
    {
        Assert.That(Fired(20000, "rifle-section", Fragments, Explosive), Is.EqualTo(new[] { Fragments }));
        Assert.That(Fired(20000, "rifle-section", Explosive, Fragments), Is.EqualTo(new[] { Fragments }));
    }

    [Test]
    public void WhenTheBestRoundIsGone_TheyTakeTheOther()
    {
        var start = InARoom(1, 60, "rifle-section", Fragments, Explosive);
        var groups = start.Groups.Select(g => g.State.Id != 1 ? g : g with { State = g.State with { Ammo = new Dictionary<string, int> { [Explosive] = 0, [Fragments] = 50 } } }).ToList();
        Assert.That(OneBeat(start with { Groups = groups }).Events.OfType<GroupFired>().Where(f => f.GroupId == 1).Select(f => f.RoundId), Is.EqualTo(new[] { Fragments }));
    }

    [Test]
    public void WallsAddToTheBlast_NotToTheFragments()
    {
        (int Blast, int Fragment) Hits(double enclosed, string round)
        {
            _rules.EnclosedBlast = enclosed;
            var hits = Enumerable.Range(1, 60).SelectMany(seed => OneBeat(InARoom(seed, 250, "rifle-section", round)).Events.OfType<MemberHit>()).Where(h => h.ByGroupId == 1).ToList();
            return (hits.Count(h => h.Shot == null), hits.Count(h => h.Shot?.RoundId == "shell-fragment"));
        }
        var (open, walls) = (Hits(1, Explosive), Hits(3, Explosive));
        TestContext.Out.WriteLine($"HE, 60 beats: {open} without what walls add, {walls} with it");
        Assert.That(walls.Blast, Is.EqualTo(3 * open.Blast).Within(30).Percent);
        var fragmentation = (Hits(1, Fragments), Hits(3, Fragments));
        Assert.That(fragmentation.Item1, Is.EqualTo(fragmentation.Item2));
        Assert.That((fragmentation.Item1.Blast, fragmentation.Item1.Fragment > 0), Is.EqualTo((0, true)));

        Assert.That(GroundBursts.EnclosedBlast(60, _rules), Is.EqualTo(3));
        Assert.That(GroundBursts.EnclosedBlast(20000, _rules), Is.LessThan(1.1));
    }

    /// <summary>Two groups of the attackers are in the room with the enemy, and shells burst there.</summary>
    [Test]
    public void NobodyBlastsTheirOwnSide_AndTheOrderOfTheGroupsDoesNotMatter()
    {
        int blasts = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var start = InARoom(seed, 60, "rifle-section", Fragments, Explosive);
            var fight = OneBeat(start);
            var hits = fight.Events.OfType<MemberHit>().ToList();
            Assert.That(hits.Where(h => h.GroupId < 100 == h.ByGroupId < 100), Is.Empty);
            Assert.That(hits.Where(h => (h.Before & GroundCondition.Out) != 0), Is.Empty, "a burst does not catch the fallen again");
            blasts += hits.Count(h => h.Shot == null);
            Assert.That(JsonConvert.SerializeObject(new InteriorClash(_field.NewRunner(backwards: true)).Run(start, 1)), Is.EqualTo(JsonConvert.SerializeObject(fight)));
        }
        Assert.That(blasts, Is.GreaterThan(0));
    }
}

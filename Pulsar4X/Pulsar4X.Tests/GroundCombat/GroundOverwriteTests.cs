using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using World = Pulsar4X.Tests.GroundCombat.ArmyTests.World;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Unit designs and weapons that a faction saves again under their names.</summary>
[TestFixture]
[NonParallelizable]
public class GroundOverwriteTests
{
    const string Slugthrower = "chemical-slugthrower";

    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void ThreeColonies() => _start = ArmyTests.NewWorld();

    /// <summary>A game with Red at the designers.</summary>
    sealed class Screen : IDisposable
    {
        public readonly World World;
        public readonly EngineGameServer Server;
        public readonly PlayerSession Red;
        public readonly int RedId, BlueId;
        public ModDataStore Data => World.Game.StartingGameData;

        public Screen(byte[] save)
        {
            World = new World(save);
            World.Game.Settings.FreeArmies = true;
            (RedId, BlueId) = (World.Colony("Red home").FactionOwnerID, World.Colony("Blue home").FactionOwnerID);
            Server = new EngineGameServer(World.Game);
            Red = Server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = RedId }).Session!;
        }

        public string Done(GameCommand command)
        {
            var result = Server.SubmitCommand(Red, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }

        public string Refused(GameCommand command)
        {
            var result = Server.SubmitCommand(Red, command);
            Assert.That(result.Accepted, Is.False, command.ToString());
            return result.RejectionReason!;
        }

        public string Unit(string name, int members, params string[] parts) => Done(new SaveGroundDesignCommand(RedId, new GroundDesignSpec(name, "species-human", parts, members)));

        public GroundKitSpec Gun(string name, string preset, params (string Id, double Value)[] changes)
        {
            var values = new Dictionary<string, double>(Data.GroundKitTemplates[Slugthrower].Presets.Single(p => p.Name == preset).Values);
            foreach (var (id, value) in changes)
                values[id] = value;
            return new GroundKitSpec(name, Slugthrower, values);
        }

        public string Kit(string name, string preset, params (string Id, double Value)[] changes) => Done(new SaveGroundKitCommand(RedId, Gun(name, preset, changes)));

        public GroupState Group(string design) => GroupState.Fresh(1, Data.GroundGroups[design], 1, default, 0, 0, World.Game.GroundCombat.Runner);

        public string Raise(string group) => Done(new RaiseArmyCommand(World.Colony("Red home").Id, "Army of " + group, new Dictionary<string, int> { [group] = 1 }, GroundPosture.Attack));

        public void Dispose() => Server.Dispose();
    }

    static readonly string[] _riflemen = { "helmet", "uniform", "rifle" }, _armoured = { "helmet", "heavy-plates", "uniform", "light-machine-gun", "light-machine-gun-belts" };

    // ----- unit designs -----

    [Test]
    public void AnUnusedUnit_IsOverwrittenUnderItsId_WithItsGroup()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string unit = screen.Unit("Marksmen", 6, _riflemen);
        string mixed = screen.Done(new SaveGroundGroupCommand(screen.RedId, new GroundGroupSpec("", "Mixed", new Dictionary<string, int> { [unit] = 2, ["tank"] = 1 })));
        var (before, groups) = (data.GroundDesigns, data.GroundGroups);
        // The runner keeps what it knows of a design.
        Assert.That(screen.Group(unit).Ammo.Keys, Is.EqualTo(new[] { data.GroundComponents["rifle"].Round }));

        Assert.That(screen.Unit(" MARKSMEN ", 4, _armoured), Is.EqualTo(unit));
        Assert.That((data.GroundDesigns[unit].Name, data.GroundDesigns[unit].OwnerFactionId, data.GroundDesigns[unit].Deleted), Is.EqualTo(("MARKSMEN", (int?)screen.RedId, false)));
        Assert.That(data.GroundDesigns[unit].Components, Does.Contain("light-machine-gun").And.Not.Contain("rifle"));
        Assert.That((data.GroundGroups[unit].Name, data.GroundGroups[unit].Members[unit]), Is.EqualTo(("MARKSMEN", 4)));
        Assert.That(before[unit].Components, Does.Contain("rifle"), "whoever is reading the old dictionaries goes on with them");
        Assert.That(groups[unit].Members[unit], Is.EqualTo(6));
        Assert.That(data.GroundGroups[mixed].Members, Is.EquivalentTo(new Dictionary<string, int> { [unit] = 2, ["tank"] = 1 }));
        Assert.That(screen.Group(unit).Ammo.Keys, Is.EqualTo(new[] { data.GroundComponents["light-machine-gun"].Round }), "and not what it was before");
        Assert.That(data.GroundDesigns.Values.Count(d => d.OwnerFactionId == screen.RedId), Is.EqualTo(1));

        // The designer names no members: its group stays as large as it is.
        Assert.That(screen.Unit("Marksmen", 0, _riflemen), Is.EqualTo(unit));
        Assert.That((data.GroundGroups[unit].Name, data.GroundGroups[unit].Members[unit], data.GroundGroups[unit].Deleted), Is.EqualTo(("Marksmen", 4, false)));

        // A group with a name of its own keeps that, and one with others in it is the player's own.
        screen.Done(new SaveGroundGroupCommand(screen.RedId, new GroundGroupSpec(unit, "Squad", new Dictionary<string, int> { [unit] = 5 })));
        screen.Unit("Marksmen", 0, _armoured);
        Assert.That((data.GroundGroups[unit].Name, data.GroundGroups[unit].Members[unit]), Is.EqualTo(("Squad", 5)));
        screen.Done(new SaveGroundGroupCommand(screen.RedId, new GroundGroupSpec(unit, "Squad", new Dictionary<string, int> { [unit] = 5, ["tank"] = 1 })));
        screen.Unit("Marksmen", 3, _riflemen);
        Assert.That(data.GroundGroups[unit].Members, Is.EquivalentTo(new Dictionary<string, int> { [unit] = 5, ["tank"] = 1 }));

        // One without a group gets it when it names members.
        string alone = screen.Unit("Alone", 0, _riflemen);
        Assert.That(data.GroundGroups.Keys, Does.Not.Contain(alone));
        Assert.That(screen.Unit("Alone", 0, _armoured), Is.EqualTo(alone));
        Assert.That(data.GroundGroups.Keys, Does.Not.Contain(alone));
        Assert.That(screen.Unit("Alone", 2, _armoured), Is.EqualTo(alone));
        Assert.That(data.GroundGroups[alone].Members[alone], Is.EqualTo(2));
    }

    /// <summary>All that can hold units, each by itself.</summary>
    [TestCase("army"), TestCase("air group"), TestCase("troops aboard"), TestCase("on the way down"), TestCase("fight"), TestCase("frame of a fight"), TestCase("stayed outside"), TestCase("battle"),
     TestCase("wounded of a battle"), TestCase("aircraft over a battle")]
    public void AUnitInUse_StaysAsItIs_AndTheNewOneGetsAnId(string where)
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string kit = screen.Kit("Longshot", "Infantry rifle"), unit = screen.Unit("Marksmen", 6, "helmet", "uniform", kit);
        var group = screen.Group(unit);
        var fight = new InteriorFight(1, 0, null!, new[] { new InteriorGroup(0, 0, 0, group) }, Array.Empty<ClashEvent>(), InteriorOutcome.Held, true);
        GroundBattleDB Battle(Action<GroundBattle> with)
        {
            var battle = new GroundBattle();
            with(battle);
            return new GroundBattleDB { Battle = battle };
        }
        BaseDataBlob holder = where switch
        {
            "army" => new ArmyDB { Groups = { group } },
            "air group" => new AirfieldDB { Groups = { new AirGroup { Number = 1, Group = group } } },
            "troops aboard" => new ShipTroopsDB { Groups = { group } },
            "on the way down" => new PlanetfallDB { Groups = { group } },
            "fight" => new InteriorFightDB { Fight = fight },
            "frame of a fight" => new InteriorFightDB { Frames = { fight } },
            "stayed outside" => new InteriorFightDB { StayedOutside = new() { new AssaultBystander(1, unit, 6, false) } },
            "battle" => Battle(b => b.Armies.Add(new BattleArmy { Groups = { group } })),
            "wounded of a battle" => Battle(b => b.Armies.Add(new BattleArmy { Wounded = { [unit] = 1 } })),
            _ => Battle(b => b.Air.Add(new ClashAir(1000, 0, "", group, 0))),
        };
        var place = screen.World.Colony("Blue north");
        typeof(Entity).GetMethods().Single(m => m.Name == "SetDataBlob" && m.IsGenericMethod && m.GetParameters().Length == 1).MakeGenericMethod(holder.GetType()).Invoke(place, new object[] { holder });
        Assert.That(new GroundDesignUse(screen.World.Game).Has(data.GroundDesigns[unit]), Is.True);

        string next = screen.Unit("Marksmen", 0, _riflemen);
        Assert.That(next, Is.Not.EqualTo(unit));
        Assert.That((data.GroundDesigns[unit].Deleted, data.GroundGroups[unit].Deleted, data.GroundDesigns[next].Deleted), Is.EqualTo((true, true, false)));
        Assert.That(data.GroundDesigns[unit].Components, Does.Contain(kit), "whoever has it goes on with it");
        Assert.That((data.GroundGroups[next].Name, data.GroundGroups[next].Members[next]), Is.EqualTo(("Marksmen", 6)));

        // The weapon is in use by the old version, which is deleted.
        var part = data.GroundComponents[kit];
        string newer = screen.Kit("Longshot", "Infantry rifle", ("CalibreMm", 7.5));
        Assert.That(newer, Is.Not.EqualTo(kit));
        Assert.That((data.GroundComponents[kit], part.Deleted), Is.EqualTo((part, true)));

        // Once nobody has it any more, it is another matter: the new ones are not in use at all.
        Assert.That(screen.Unit("Marksmen", 0, _armoured), Is.EqualTo(next));
        Assert.That(screen.Kit("Longshot", "Infantry rifle"), Is.EqualTo(newer));
    }

    [Test]
    public void AUnitThatMustersOrFought_KeepsItsDesign_AlsoWhenOnlyTheReportIsLeft_AndAfterALoad()
    {
        using var screen = new Screen(_start);
        var world = screen.World;
        world.Game.Settings.FreeArmies = false;
        string kit = screen.Kit("Longshot", "Infantry rifle"), unit = screen.Unit("Marksmen", 6, "helmet", "uniform", kit);
        world.Game.Settings.FreeArmies = true;
        // As one that musters for a month.
        var mustering = GroundArmies.Raise(world.Colony("Red home"), "Recruits", new Dictionary<string, int> { [unit] = 1 }, ArmyPosture.Defend, TimeSpan.FromDays(30));
        string second = screen.Unit("Marksmen", 0, "uniform", kit);
        Assert.That(second, Is.Not.EqualTo(unit));
        mustering.Destroy();

        int army = int.Parse(screen.Raise(second));
        world.Raise("Blue home", "Blue army", ArmyPosture.Defend);
        screen.Done(new MarchArmyCommand(army, world.Colony("Blue home").Id));
        string third = screen.Unit("Marksmen", 0, "helmet", "uniform", kit);
        string newKit = screen.Kit("Longshot", "Infantry rifle", ("CalibreMm", 8));
        Assert.That((third == second, newKit == kit), Is.EqualTo((false, false)));
        world.Run(TimeSpan.FromHours(72));
        var battle = world.Battles.Single();
        Assert.That(battle.Reports, Is.Not.Empty);

        // Only the report is left of them.
        battle.Armies.Clear();
        battle.Air.Clear();
        foreach (var entity in world.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().ToList())
            entity.Destroy();
        var use = new GroundDesignUse(world.Game);
        Assert.That((use.Has(screen.Data.GroundDesigns[second]), use.Has(screen.Data.GroundDesigns[third])), Is.EqualTo((true, false)));

        using var loaded = new Screen(ArmyTests.Save(world.Game));
        foreach (var s in new[] { screen, loaded })
        {
            var data = s.Data;
            Assert.That(data.GroundDesigns.Values.Where(d => d.OwnerFactionId == s.RedId && !d.Deleted).Select(d => d.UniqueID), Is.EqualTo(new[] { third }));
            var forces = s.Server.GetGroundForces(s.Red);
            var clash = s.Server.GetGroundClash(s.Red, forces.Battles.Single().Id, 0);
            Assert.That(clash.Report.SelectMany(r => r.Groups).Select(g => g.Name), Has.Some.StartWith("Marksmen"));
            Assert.That(s.Unit("Marksmen", 0, _riflemen), Is.EqualTo(third));
        }
    }

    // ----- weapons -----

    [Test]
    public void AnUnusedWeapon_IsOverwrittenUnderItsId_AndUnbuiltDesignsHaveTheNewOne()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string rifle = screen.Kit("Longshot", "Infantry rifle"), cannon = screen.Kit("Long gun", "Tank cannon");
        string unit = screen.Unit("Marksmen", 6, "helmet", "uniform", rifle);
        string tank = screen.Done(new SaveGroundDesignCommand(screen.RedId, new GroundDesignSpec("Mammoth", "", new[] { "crewman", "crewman", "crewman", "tank-engine", "large-fuel-tank", "tank-track", "tank-track", "tank-track", "tank-track", "tank-track", "tank-track", cannon }, 2)));
        var (rifleBefore, tankBefore, armed) = (data.GroundComponents[rifle], data.GroundDesigns[tank], screen.Group(unit));
        Assert.That(screen.Group(tank).Ammo, Is.Not.Empty);
        double KgOf(string design) => data.GroundDesigns[design].PartsIn(data).Sum(p => p.MassKg);
        var (unitKg, tankKg) = (KgOf(unit), KgOf(tank));

        Assert.That(screen.Kit("LONGSHOT", "Infantry rifle", ("CalibreMm", 8)), Is.EqualTo(rifle));
        Assert.That(data.GroundComponents[rifle], Is.Not.SameAs(rifleBefore));
        Assert.That(data.GroundComponents[rifle].TemplateValues["CalibreMm"], Is.EqualTo(8));
        Assert.That(rifleBefore.TemplateValues["CalibreMm"], Is.Not.EqualTo(8));
        Assert.That(data.GroundRounds[data.GroundComponents[rifle].Round].CalibreMm, Is.EqualTo(8));
        Assert.That(data.GroundDesigns[unit].Unfit, Is.Null);
        Assert.That(KgOf(unit), Is.Not.EqualTo(unitKg));
        Assert.That(screen.Group(unit).Ammo, Is.Not.EqualTo(armed.Ammo), "larger rounds, and fewer of them");

        // The hull is wrapped round the larger gun and its shells.
        Assert.That(screen.Kit("Long gun", "Tank cannon", ("CalibreMm", 140)), Is.EqualTo(cannon));
        Assert.That(data.GroundDesigns[tank].Unfit, Is.Null);
        Assert.That(data.GroundDesigns[tank].CustomHull!.InsideM3, Is.GreaterThan(tankBefore.CustomHull!.InsideM3));
        Assert.That(GroundCustomHull.Problem(data.GroundDesigns[tank].CustomHull!, data.GroundDesigns[tank].GearIn(data)), Is.Null);
        Assert.That(KgOf(tank), Is.GreaterThan(tankKg));
        Assert.That(tankBefore.CustomHull.Asked, Is.EqualTo(data.GroundDesigns[tank].CustomHull!.Asked).Using<GroundCustomHullSpec>((a, b) => GroundCustomHullSpec.Same(a, b)));

        // And they are raised as they are now, and stay so in a saved game.
        screen.Raise(unit);
        screen.Raise(tank);
        using var loaded = new Screen(ArmyTests.Save(screen.World.Game));
        Assert.That(loaded.Group(tank).Ammo, Is.EquivalentTo(screen.Group(tank).Ammo));
        Assert.That(loaded.Kit("Long gun", "Tank cannon"), Is.Not.EqualTo(cannon), "now it is in the field");
    }

    [Test]
    public void AWeaponInTheField_StaysAsItIs_AlsoInUnbuiltDesigns()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string rifle = screen.Kit("Longshot", "Infantry rifle"), fielded = screen.Unit("Marksmen", 6, "helmet", "uniform", rifle), unbuilt = screen.Unit("Scouts", 4, "uniform", rifle);
        screen.Raise(fielded);
        var (part, scouts) = (data.GroundComponents[rifle], data.GroundDesigns[unbuilt]);

        string next = screen.Kit("Longshot", "Infantry rifle", ("CalibreMm", 8));
        Assert.That(next, Is.Not.EqualTo(rifle));
        Assert.That((data.GroundComponents[rifle], part.Deleted, data.GroundComponents[next].Deleted), Is.EqualTo((part, true, false)));
        Assert.That(data.GroundComponents.Values.Where(c => c.UniqueID.StartsWith(rifle + "-")).Select(c => c.Deleted), Is.Not.Empty.And.All.True);
        Assert.That(data.GroundComponents.Values.Where(c => c.UniqueID.StartsWith(next + "-")).Select(c => c.Deleted), Is.Not.Empty.And.All.False);
        Assert.That(data.GroundRounds.Keys, Does.Contain(part.Round));
        Assert.That(GroundKitDesigner.Named("longshot", screen.RedId, data)!.UniqueID, Is.EqualTo(next));
        // Both designs are what they were, and more can be raised.
        Assert.That((data.GroundDesigns[unbuilt], scouts.Unfit), Is.EqualTo((scouts, (string?)null)));
        screen.Raise(unbuilt);

        // To save the design again it takes the newer one, and the designer says so.
        Assert.That(screen.Refused(new SaveGroundDesignCommand(screen.RedId, new GroundDesignSpec("Marksmen", "species-human", new[] { "helmet", "uniform", rifle }, 6))), Does.Contain("newer Longshot"));
        Assert.That(screen.Unit("Marksmen", 6, "helmet", "uniform", next), Is.Not.EqualTo(fielded));
    }

    [Test]
    public void AmmunitionThatAWeaponHasNoMore_LeavesUnbuiltDesigns()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string rifle = screen.Kit("Longshot", "Infantry rifle", ("Ball", 1), ("Ap", 1));
        string ball = rifle + "-ball-load", ap = rifle + "-ap-load";
        Assert.That(data.GroundComponents.Keys, Does.Contain(ball).And.Contain(ap));
        GroundDesignSpec Spec(string name, params string[] loads) => new(name, "species-human", new[] { "uniform", rifle }.Concat(loads).ToList(), 4) { AmmoPickedFor = new[] { rifle } };
        string both = screen.Done(new SaveGroundDesignCommand(screen.RedId, Spec("Both", ball, ap))), only = screen.Done(new SaveGroundDesignCommand(screen.RedId, Spec("Only", ap, ap)));

        Assert.That(screen.Kit("Longshot", "Infantry rifle", ("Ball", 1), ("Ap", 0)), Is.EqualTo(rifle));
        Assert.That(data.GroundComponents.Keys.Concat(data.GroundRounds.Keys).Where(k => k.StartsWith(rifle + "-ap")), Is.Empty);
        Assert.That(data.GroundDesigns[both].Components, Is.EqualTo(new[] { "uniform", rifle, ball }));
        Assert.That(data.GroundDesigns[only].Components, Is.EqualTo(new[] { "uniform", rifle, ball }), "the standard load, for a gun without any");
        foreach (string design in new[] { both, only })
        {
            Assert.That(data.GroundDesigns[design].Unfit, Is.Null);
            Assert.That(screen.World.Game.GroundCombat.Preview(data.GroundDesigns[design], out string problem), Is.Not.Null, problem);
            screen.Raise(design);
        }
        Assert.That(screen.Server.GetGroundForces(screen.Red).Designs.Count(d => d.Yours), Is.EqualTo(2));

        // What is still on the table of a client from before.
        Assert.That(screen.Server.PreviewGroundDesign(screen.Red, Spec("", ball, ap)).Problem, Is.Empty);
        Assert.That(screen.Server.PreviewGroundDesign(screen.Red, Spec("", ap)).Problem, Does.Contain("has no ammunition"));
        Assert.That(screen.Server.PreviewGroundDesign(screen.Red, Spec("", ap) with { AmmoPickedFor = Array.Empty<string>() }).Problem, Is.Empty);
    }

    [Test]
    public void ADesignThatDoesNotWorkWithTheNewWeapon_IsNotRaised_UntilItDoes()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string gun = screen.Kit("Longshot", "Infantry rifle"), unit = screen.Unit("Marksmen", 6, "helmet", "uniform", gun);
        Assert.That(screen.Kit("Longshot", "Tank cannon"), Is.EqualTo(gun), "no soldier carries this one");
        Assert.That(data.GroundDesigns[unit].Unfit, Is.Not.Null);
        Assert.That(screen.Server.GetGroundForces(screen.Red).Designs.Count(d => d.Yours), Is.EqualTo(1));
        var raise = new RaiseArmyCommand(screen.World.Colony("Red home").Id, "Army", new Dictionary<string, int> { [unit] = 1 }, GroundPosture.Attack);
        Assert.That(screen.Refused(raise), Does.StartWith("Marksmen cannot be raised"));
        // Saved anew without it, or with a gun that fits again.
        Assert.That(screen.Kit("Longshot", "Infantry rifle"), Is.EqualTo(gun));
        Assert.That(data.GroundDesigns[unit].Unfit, Is.Null);
        screen.Kit("Longshot", "Tank cannon");
        Assert.That(screen.Unit("Marksmen", 6, _riflemen), Is.EqualTo(unit));
        Assert.That(data.GroundDesigns[unit].Unfit, Is.Null);
        screen.Done(raise);
    }

    // ----- what is not one's own -----

    [Test]
    public void StockDesigns_AndThoseOfOthers_AreNeverOverwritten()
    {
        using var screen = new Screen(_start);
        var game = screen.World.Game;
        var data = screen.Data;
        // Another faction may have the same names.
        string theirKit = GroundKitDesigner.Save(game, screen.BlueId, screen.Gun("Longshot", "Infantry rifle"), out string problem)!;
        Assert.That(problem, Is.Empty);
        string theirs = GroundDesigner.Save(game, screen.BlueId, new GroundDesignSpec("Marksmen", "species-human", _riflemen, 6), out problem)!;
        Assert.That(problem, Is.Empty);
        var (unit, kit) = (data.GroundDesigns[theirs], data.GroundComponents[theirKit]);
        string own = screen.Unit("Marksmen", 6, _riflemen), ownKit = screen.Kit("Longshot", "Infantry rifle");
        Assert.That((own == theirs, ownKit == theirKit), Is.EqualTo((false, false)));
        Assert.That((screen.Unit("Marksmen", 6, _armoured), screen.Kit("Longshot", "Infantry rifle", ("CalibreMm", 8))), Is.EqualTo((own, ownKit)));
        Assert.That((data.GroundDesigns[theirs], data.GroundComponents[theirKit], unit.Deleted, kit.Deleted), Is.EqualTo((unit, kit, false, false)));

        var (stock, rifle) = (data.GroundDesigns["rifle-soldier"], data.GroundComponents["rifle"]);
        Assert.That(screen.Refused(new SaveGroundDesignCommand(screen.RedId, new GroundDesignSpec(stock.Name.ToUpperInvariant(), "species-human", _armoured, 6))), Does.Contain("stock").And.Contain("already"));
        Assert.That(screen.Refused(new SaveGroundKitCommand(screen.RedId, screen.Gun(rifle.Name.ToUpperInvariant(), "Infantry rifle"))), Does.Contain("stock").And.Contain("already"));
        Assert.That((data.GroundDesigns["rifle-soldier"], data.GroundComponents["rifle"], stock.Deleted, rifle.Deleted), Is.EqualTo((stock, rifle, false, false)));
        // Nor does a weapon take the place of the ammunition of another.
        Assert.That(screen.Refused(new SaveGroundKitCommand(screen.RedId, screen.Gun(data.GroundComponents[ownKit + "-ball-load"].Name, "Infantry rifle"))), Does.Contain("already"));
    }

    [Test]
    public void ARefusedOverwrite_ChangesNothing_AndADeletedDesignIsNotOverwritten()
    {
        using var screen = new Screen(_start);
        var data = screen.Data;
        string kit = screen.Kit("Longshot", "Infantry rifle"), unit = screen.Unit("Marksmen", 6, "uniform", kit);
        var (design, part) = (data.GroundDesigns[unit], data.GroundComponents[kit]);
        screen.Refused(new SaveGroundDesignCommand(screen.RedId, new GroundDesignSpec("Marksmen", "species-human", new[] { "uniform" }, 6)));
        screen.Refused(new SaveGroundKitCommand(screen.RedId, screen.Gun("Longshot", "Infantry rifle", ("Sabot", 1))));
        Assert.That((data.GroundDesigns[unit], data.GroundComponents[kit], design.Deleted, part.Deleted), Is.EqualTo((design, part, false, false)));

        screen.Done(new DeleteGroundDesignCommand(screen.RedId, unit));
        screen.Done(new DeleteGroundKitDesignCommand(screen.RedId, kit));
        string kitAgain = screen.Kit("Longshot", "Infantry rifle"), again = screen.Unit("Marksmen", 6, "uniform", kitAgain);
        Assert.That((kitAgain == kit, again == unit), Is.EqualTo((false, false)));
        Assert.That((data.GroundDesigns[unit], design.Deleted, part.Deleted), Is.EqualTo((design, true, true)));
        Assert.That((screen.Kit("Longshot", "Infantry rifle", ("CalibreMm", 8)), screen.Unit("Marksmen", 6, _riflemen)), Is.EqualTo((kitAgain, again)));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the crew of a vehicle can do at once, by how many they are: drive, shoot, load and look round.</summary>
[TestFixture]
public class GroundCrewWorkTests
{
    const int Red = 1, Blue = 101;
    const string Cannon = "tank-gun-105mm", Autocannon = "autocannon-30mm", Towed = "gun-75mm";
    static readonly Vec2d Start = new(1500, 2000), Objective = new(4500, 2000);

    ClashTestField _field = null!;
    BattleTerrain _flat = null!;

    [OneTimeSetUp]
    public void Vehicles()
    {
        _field = new ClashTestField(coarse: true).InWholeBeats();
        // A vehicle moves all the time or not at all, so that a beat shows what its crew can do on the move. In dashes it halts now and then (ClashDashTests), and on contact to win the firefight (ClashDrillTests).
        (_field.Rules.Dash, _field.Rules.Drill) = (null, null);
        var data = _field.Data;
        for (int crew = 1; crew <= 5; crew++)
        {
            Add(Cannon, crew, "tank-engine", "tank-track", "tank-track", "shell-rack-105mm-sabot", "shell-rack-105mm-he", "shell-rack-105mm-he");
            Add(Autocannon, crew, "tank-engine", "tank-track", "tank-track", "shell-box-30mm-ap", "shell-box-30mm-he");
            Add(Towed, crew, "gun-wheel", "gun-wheel", "shell-box-75mm", "shell-box-75mm");
        }
        GroundCustomHull.MakeStock(data);
        _field.Renew();
        _flat = _field.Terrain(1);
        Array.Clear(_flat.Cover);
        Array.Clear(_flat.ObstacleM);
        Array.Clear(_flat.HeightM);

        void Add(string gun, int crew, params string[] others)
        {
            string id = Id(gun, crew);
            data.GroundDesigns.Add(id, new GroundDesignBlueprint
            {
                UniqueID = id, Name = id, Components = Enumerable.Repeat("crewman", crew).Concat(others).Append(gun).ToList(),
                CustomHull = new() { Spec = new() { Style = gun == Towed ? GroundHullStyle.Casemate : GroundHullStyle.Turreted } },
            });
            data.GroundGroups.Add(id, new GroundGroupBlueprint { UniqueID = id, Name = id, Members = { [id] = 1 } });
        }
    }

    static string Id(string gun, int crew) => $"{gun}-crew-{crew}";
    GroundCrewRulesBlueprint Rules => _field.Runner.Crew;
    List<GroundComponentBlueprint> PartsOf(string gun, int crew) => _field.Data.GroundDesigns[Id(gun, crew)].PartsIn(_field.Data).ToList();
    GroundCrewWork WorkOf(string gun, int crew) => GroundCrewWork.Of(PartsOf(gun, crew), false, Rules);
    string SummaryOf(string gun, int crew) => GroundCrewWork.Summary(PartsOf(gun, crew), false, Rules);

    GroupState Group(int id, string group, Vec2d at, bool armed = true, GroundCondition condition = GroundCondition.NoEffect)
    {
        var fresh = GroupState.Fresh(id, _field.Data.GroundGroups[group], 1, at, id < 100 ? 0 : 180, 0, _field.Runner);
        return fresh with
        {
            Ammo = armed ? fresh.Ammo : fresh.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? a.Value : 0),
            Members = fresh.Members.Select(m => m with { Condition = condition }).ToList(),
        };
    }

    ClashReport Run(int seed, ClashPlan plan, GroupState red, params GroupState[] blue) => _field.Runner.Run(new ClashSetup((ulong)seed, 0, _flat, 1.2, Objective, new[]
    {
        new ClashSide("Red", plan, new Vec2d(0, 2000), new[] { red }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), blue),
    }));

    /// <summary>Soldiers on both sides of the way to the objective, close enough to be found, who cannot shoot back.</summary>
    GroupState[] ByTheWay() => Enumerable.Range(0, 12).Select(i => Group(Blue + i, "rifle-section", Start + new Vec2d(200 + 220 * i, i % 2 == 0 ? 250 : -250), armed: false)).ToArray();

    /// <summary>It drives past soldiers who cannot shoot back: how often it fired in a beat in which it moved, and how often from a halt.</summary>
    (int Moving, int Still) Fired(string gun, int crew, GroundCondition condition = GroundCondition.NoEffect)
    {
        int moving = 0, still = 0;
        for (int seed = 1; seed <= 6; seed++)
        {
            var report = Run(seed, ClashPlan.Frontal, Group(Red, Id(gun, crew), Start, condition: condition), ByTheWay());
            var moved = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Red && m.FromM != m.ToM).Select(m => m.Beat).ToHashSet();
            foreach (var shot in report.Events.OfType<GroupFired>().Where(f => f.GroupId == Red))
                if (moved.Contains(shot.Beat))
                    moving++;
                else
                    still++;
        }
        return (moving, still);
    }

    [Test]
    public void OnePerson_DrivesOrShoots_AndTwoDoBoth()
    {
        foreach (string gun in new[] { Cannon, Autocannon })
        {
            var (alone, two) = (Fired(gun, 1), Fired(gun, 2));
            Assert.That(alone.Moving, Is.Zero, gun);
            Assert.That(alone.Still, Is.GreaterThan(0), gun);
            Assert.That(two.Moving, Is.GreaterThan(0), gun);
        }
    }

    [Test]
    public void AWoundedCrew_StepsDown()
    {
        Assert.That(Fired(Autocannon, 2, GroundCondition.CrewHurt).Moving, Is.Zero, "of two one is left");
        Assert.That(Fired(Autocannon, 3, GroundCondition.CrewHurt).Moving, Is.GreaterThan(0));
        var (full, alone) = (WorkOf(Cannon, 4), WorkOf(Cannon, 1));
        Assert.That((full.HasLoader(0), full.HasCommander(0), full.HasLoader(1), full.HasCommander(1)), Is.EqualTo((true, true, true, false)), "the commander goes first");
        Assert.That((WorkOf(Cannon, 3).HasLoader(0), WorkOf(Cannon, 3).HasLoader(1)), Is.EqualTo((true, false)));
        Assert.That(WorkOf(Cannon, 5).HasCommander(1), Is.True, "a spare one takes over");
        Assert.That(alone.IsAlone(1), Is.True, "wounded and alone it goes on, until it is out as before");
    }

    /// <summary>In how many beats a group was seen by a vehicle that had just moved, by how far off its way ahead it was, in degrees.</summary>
    List<double> SeenFromTheMove(string gun, int crew)
    {
        var seen = new List<double>();
        var blue = ByTheWay();
        for (int seed = 1; seed <= 4; seed++)
        {
            var report = Run(seed, ClashPlan.Frontal, Group(Red, Id(gun, crew), Start, armed: false), blue);
            var moves = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Red && m.FromM != m.ToM).ToDictionary(m => m.Beat);
            Assert.That(report.Events.OfType<GroupMoved>().Where(m => m.GroupId >= Blue && m.FromM != m.ToM), Is.Empty);
            for (int i = 0; i < blue.Length; i++)
                foreach (var (beat, move) in moves)
                {
                    // Who is spotted after the next beat's look round, which is from where this one ended.
                    if (report.Events.OfType<GroupSpotted>().LastOrDefault(s => s.GroupId == Blue + i && s.Beat <= beat + 1) is not { Seen: true })
                        continue;
                    var way = blue[i].PositionM - move.ToM;
                    double off = Math.Abs(Math.Atan2(way.Y, way.X) * 180 / Math.PI - move.FacingDeg) % 360;
                    seen.Add(Math.Min(off, 360 - off));
                }
        }
        return seen;
    }

    [Test]
    public void OnTheMove_OneSeesAhead_TwoSeeMore_AndACommanderAllRound()
    {
        var (alone, two, three, manual) = (SeenFromTheMove(Autocannon, 1), SeenFromTheMove(Autocannon, 2), SeenFromTheMove(Autocannon, 3), SeenFromTheMove(Cannon, 3));
        Assert.That(alone, Is.Not.Empty.And.All.LessThanOrEqualTo(50.001));
        Assert.That(two, Has.All.LessThanOrEqualTo(100.001).And.Some.GreaterThan(50.001));
        Assert.That(manual, Has.All.LessThanOrEqualTo(100.001), "the third one loads");
        Assert.That(three, Has.Some.GreaterThan(100.001));
        Assert.That(SeenFromTheMove(Cannon, 4), Has.Some.GreaterThan(100.001));
    }

    [Test]
    public void AtAHalt_EvenOneSeesAllRound()
    {
        // Behind it, near enough to be found within a few beats.
        var report = Run(1, ClashPlan.Hold, Group(Red, Id(Autocannon, 1), Start, armed: false), Group(Blue, "rifle-section", Start - new Vec2d(150, 0), armed: false));
        Assert.That(report.Events.OfType<GroupSpotted>().Any(s => s.GroupId == Blue && s.Seen), Is.True);
    }

    /// <summary>Rounds in the first beat of fire, from a halt, at soldiers in the open who cannot shoot back.</summary>
    double RoundsABeat(string gun, int crew) => Enumerable.Range(1, 60).Select(seed =>
        Run(seed, ClashPlan.Hold, Group(Red, Id(gun, crew), Start), Group(Blue, "rifle-section", Start + new Vec2d(500, 0), armed: false)).Events.OfType<GroupFired>()
            .First(f => f.GroupId == Red)).Average(f => f.Rounds);

    [Test]
    public void ALoader_BringsABigGunToItsFullRate()
    {
        double full = _field.Data.GroundComponents[Cannon].RoundsPerBeat;
        Assert.That(RoundsABeat(Cannon, 2), Is.EqualTo(0.6 * full).Within(0.08 * full));
        Assert.That(RoundsABeat(Cannon, 3), Is.EqualTo(full).Within(1e-9));
        Assert.That(RoundsABeat(Autocannon, 2), Is.EqualTo(_field.Data.GroundComponents[Autocannon].RoundsPerBeat).Within(1e-9), "it loads itself");
    }

    [Test]
    public void WithoutALoader_TheRateFallsWithTheCalibre()
    {
        GroundComponentBlueprint Gun(double calibre, double? loading) => new() { TemplateValues = loading is { } l ? new() { ["CalibreMm"] = calibre, ["Loading"] = l } : new() { ["CalibreMm"] = calibre } };
        double Share(double calibre, double? loading = 0) => GroundCrewWork.ShareWithoutLoader(Gun(calibre, loading), Rules);
        Assert.That(new[] { Share(155), Share(105), Share(75), Share(50) }, Is.Ordered.Ascending.And.Unique);
        Assert.That((Share(13), Share(40), Share(400)), Is.EqualTo((1.0, 1.0, Rules.LeastFireShare)));
        Assert.That(Share(105), Is.EqualTo(0.6).Within(1e-9));
        Assert.That((Share(105, 1), Share(105, 2), Share(105, null)), Is.EqualTo((1.0, 1.0, 1.0)), "one that does not say needs no loader");
        Assert.That(GroundCrewWork.ShareWithoutLoader(new GroundComponentBlueprint(), Rules), Is.EqualTo(1));
    }

    [Test]
    public void ATowedGun_NeedsNoDriver()
    {
        var (one, two, three) = (WorkOf(Towed, 1), WorkOf(Towed, 2), WorkOf(Towed, 3));
        Assert.That((one.Driven, one.IsAlone(0), one.HasLoader(0)), Is.EqualTo((false, false, false)));
        Assert.That((two.HasLoader(0), two.HasCommander(0)), Is.EqualTo((true, false)));
        Assert.That((three.HasLoader(0), three.HasCommander(0)), Is.EqualTo((true, true)));
        Assert.That(RoundsABeat(Towed, 1), Is.LessThan(0.9 * RoundsABeat(Towed, 2)));
    }

    [Test]
    public void SoldiersAndAircraft_HaveNoCrewJobs()
    {
        foreach (string id in new[] { "rifle-soldier", "fighter-jet", "attack-jet" })
        {
            Assert.That(_field.Runner.PieceOf(id).CrewWork.Crew, Is.Zero, id);
            var design = _field.Data.GroundDesigns[id];
            Assert.That(GroundCrewWork.Summary(design.PartsIn(_field.Data).ToList(), design.Species != "", Rules), Is.Empty, id);
        }
    }

    [Test]
    public void TheDesigner_SaysWhoDoesWhat() => Assert.Multiple(() =>
    {
        Assert.That(SummaryOf(Cannon, 1), Is.EqualTo("1 crew: drives or shoots, never both (manual 105 mm at 60% fire rate without a loader) — add 1 more to fire on the move"));
        Assert.That(SummaryOf(Cannon, 2), Is.EqualTo("2 crew: driver, gunner (manual 105 mm at 60% fire rate without a loader)"));
        Assert.That(SummaryOf(Cannon, 3), Is.EqualTo("3 crew: driver, gunner, loader — add 1 more for 360° commander spotting"));
        Assert.That(SummaryOf(Cannon, 4), Is.EqualTo("4 crew: driver, gunner, loader, commander"));
        Assert.That(SummaryOf(Cannon, 5), Is.EqualTo("5 crew: driver, gunner, loader, commander, 1 spare"));
        Assert.That(SummaryOf(Autocannon, 2), Is.EqualTo("2 crew: driver, gunner — add 1 more for 360° commander spotting"));
        Assert.That(SummaryOf(Autocannon, 3), Is.EqualTo("3 crew: driver, gunner, commander"));
        Assert.That(SummaryOf(Towed, 1), Does.StartWith("1 crew: gunner (manual 75 mm at "));
        Assert.That(SummaryOf(Towed, 2), Is.EqualTo("2 crew: gunner, loader — add 1 more for 360° commander spotting"));
        Assert.That(SummaryOf(Towed, 3), Is.EqualTo("3 crew: gunner, loader, commander"));
    });

    [Test]
    public void TheDesignerStats_HaveTheCrewLine_AndTheSeatsTheirJobs()
    {
        var game = new ArmyTests.World(ArmyTests.NewWorld(retired: false)).Game;
        var tank = game.StartingGameData.GroundDesigns["tank"];
        var spec = new GroundDesignSpec("Test", "", tank.Components.ToList(), 1) { CustomHull = tank.CustomHull!.Asked };
        var stats = GroundDesigner.Stats(game, game.GameMasterFaction.Id, spec);
        int crew = stats.Stats.ToList().FindIndex(s => s is { Section: "Unit", Name: "Crew" });
        Assert.That((stats.Stats[crew + 1].Name, stats.Stats[crew + 1].Value), Is.EqualTo(("Crew jobs", "4 crew: driver, gunner, loader, commander")));
        Assert.That(stats.Hull!.Parts.Where(p => p.Place.Component == "crewman").OrderBy(p => p.Place.Number).Select(p => p.Job), Is.EqualTo(new[] { "Driver", "Gunner", "Loader", "Commander" }));
        Assert.That(stats.Hull.Parts.Where(p => p.Place.Component != "crewman").Select(p => p.Job), Has.All.Empty);
        var seats = stats.Hull.Parts.Where(p => p.Job != "").ToDictionary(p => p.Job, p => p.Place);
        Assert.That(seats["Driver"].ZM, Is.LessThan(seats["Gunner"].ZM), "the driver is in the hull");

        // The first and the second change places.
        var swapped = spec with { CustomHull = spec.CustomHull! with { Places = new[] { seats["Gunner"] with { Number = 1 }, seats["Driver"] with { Number = 2 } } } };
        var parts = GroundDesigner.Stats(game, game.GameMasterFaction.Id, swapped).Hull!.Parts;
        Assert.That(parts.Single(p => p.Job == "Driver").Place.Number, Is.EqualTo(2));
        Assert.That(parts.Single(p => p.Job == "Gunner").Place.Number, Is.EqualTo(1));
    }

    [Test]
    public void EveryStockVehicle_CanFireOnTheMove_WithItsMainGunAtItsFullRate()
    {
        foreach (var design in _field.Data.GroundDesigns.Values.Where(d => d.OwnerFactionId == null && !d.UniqueID.Contains("-crew-") && !RetiredRoster.VehicleIds.Contains(d.UniqueID)))
        {
            var work = GroundCrewWork.Of(design.PartsIn(_field.Data).ToList(), design.Species != "", Rules);
            if (work.Crew > 0)
                Assert.That((work.IsAlone(0), work.NeedsLoader && !work.HasLoader(0)), Is.EqualTo((false, false)), design.UniqueID);
        }
    }
}

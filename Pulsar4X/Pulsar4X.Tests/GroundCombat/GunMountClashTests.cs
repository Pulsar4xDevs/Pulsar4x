using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>In a fight a vehicle fires only within the arc of its gun mount, and turns to bring the gun to bear.</summary>
[TestFixture]
public class GunMountClashTests
{
    const int Red = 1, Blue = 101;
    const string Gun = "autocannon-30mm";
    static readonly Vec2d Start = new(1500, 2000), Objective = new(4500, 2000);

    ClashTestField _field = null!;
    BattleTerrain _flat = null!;

    [OneTimeSetUp]
    public void Vehicles()
    {
        _field = new ClashTestField(coarse: true).InWholeBeats();
        // It moves all the time or not at all.
        (_field.Rules.Dash, _field.Rules.Drill) = (null, null);
        foreach (int arc in new[] { 30, 90, 360 })
            foreach (int crew in new[] { 2, 3 })
                Add(_field, $"arc-{arc}-crew-{crew}", arc, crew);
        GroundCustomHull.MakeStock(_field.Data);
        _field.Renew();
        _flat = _field.Terrain(1);
        Array.Clear(_flat.Cover);
        Array.Clear(_flat.ObstacleM);
        Array.Clear(_flat.HeightM);
    }

    static void Add(ClashTestField field, string id, double arc, int crew)
    {
        field.Data.GroundDesigns.Add(id, new GroundDesignBlueprint
        {
            UniqueID = id, Name = id, Components = Enumerable.Repeat("crewman", crew).Concat(new[] { "tank-engine", "tank-track", "tank-track", "shell-box-30mm-ap", "shell-box-30mm-he", Gun }).ToList(),
            CustomHull = new() { Spec = new() { Mounts = new[] { new GroundGunMount { ArcDeg = arc } } } },
        });
        field.Data.GroundGroups.Add(id, new GroundGroupBlueprint { UniqueID = id, Name = id, Members = { [id] = 1 } });
    }

    GroupState Group(int id, string group, Vec2d at, double facing, bool armed = true, double dugIn = 0)
    {
        var fresh = GroupState.Fresh(id, _field.Data.GroundGroups[group], 1, at, facing, dugIn, _field.Runner);
        return fresh with { Ammo = armed ? fresh.Ammo : fresh.Ammo.ToDictionary(a => a.Key, _ => 0) };
    }

    ClashReport Run(ClashPlan plan, GroupState red, GroupState[] blue, int seed = 3) => _field.Runner.Run(new ClashSetup((ulong)seed, 0, _flat, 1.2, Objective, new[]
    {
        new ClashSide("Red", plan, new Vec2d(0, 2000), new[] { red }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), blue),
    }));

    /// <summary>Of every burst, how far off its front the target was, and whether it had moved in that beat. The targets stay where they are.</summary>
    static List<(double OffDeg, bool Moved)> Shots(ClashReport report, double facing, IReadOnlyCollection<GroupState> blue)
    {
        var shots = new List<(double, bool)>();
        var at = report.Sides[0].Start.Single(g => g.Id == Red).PositionM;
        var movedIn = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Red && m.FromM != m.ToM).Select(m => m.Beat).ToHashSet();
        foreach (var e in report.Events)
            if (e is GroupMoved moved && moved.GroupId == Red)
                (at, facing) = (moved.ToM, moved.FacingDeg);
            else if (e is GroupFired fired && fired.GroupId == Red)
            {
                var way = blue.Single(b => b.Id == fired.TargetId).PositionM - at;
                double off = Math.Abs(Math.Atan2(way.Y, way.X) * 180 / Math.PI - facing) % 360;
                shots.Add((Math.Min(off, 360 - off), movedIn.Contains(fired.Beat)));
            }
        return shots;
    }

    [Test]
    public void AVehicleThatStands_TurnsUntilItsGunBears_AndATurretDoesNotNeedTo()
    {
        // Beside it, and out of sight of nobody.
        var blue = new[] { Group(Blue, "rifle-section", Start + new Vec2d(0, 500), 180, armed: false) };
        foreach (int arc in new[] { 30, 90, 360 })
        {
            var red = Group(Red, $"arc-{arc}-crew-3", Start, 0);
            var report = Run(ClashPlan.Hold, red, blue);
            var shots = Shots(report, 0, blue);
            Assert.That(shots, Is.Not.Empty, $"{arc}");
            Assert.That(shots.Max(s => s.OffDeg), Is.LessThanOrEqualTo(arc / 2.0 + 1e-6), $"{arc}");
        }
    }

    [Test]
    public void InItsPosition_AVehicleTurnsOnlySoFarAsThatCoversIt()
    {
        var ahead = new[] { Group(Blue, "rifle-section", Start + new Vec2d(500, 300), 180, armed: false) };
        var report = Run(ClashPlan.Hold, Group(Red, "arc-30-crew-3", Start, 0, dugIn: 2), ahead);
        Assert.That(Shots(report, 0, ahead), Is.Not.Empty);
        Assert.That(report.Events.OfType<GroupMoved>().First(m => m.GroupId == Red).FacingDeg, Is.EqualTo(Math.Atan2(300, 500) * 180 / Math.PI).Within(0.1));
        Assert.That(report.Events.OfType<GroupPressed>().Where(p => p.GroupId == Red).Select(p => p.DugIn), Has.All.GreaterThanOrEqualTo(2), "it is still dug in");
    }

    [Test]
    public void OnTheMove_AGunFiresWithinItsArc_AndNoFurtherThanTheCrewLooks()
    {
        // Trucks, which are seen from further away than soldiers.
        var blue = Enumerable.Range(0, 12).Select(i => Group(Blue + i, "supply-column", Start + new Vec2d(200 + 220 * i, i % 2 == 0 ? 250 : -250), 180, armed: false)).ToArray();
        double Furthest(string id)
        {
            var moving = Enumerable.Range(1, 8).SelectMany(seed => Shots(Run(ClashPlan.Frontal, Group(Red, id, Start, 0), blue, seed), 0, blue)).Where(s => s.Moved).ToList();
            Assert.That(moving, Is.Not.Empty, id);
            return moving.Max(s => s.OffDeg);
        }
        Assert.That(Furthest("arc-90-crew-3"), Is.LessThanOrEqualTo(45 + 1e-6));
        Assert.That(Furthest("arc-360-crew-2"), Is.LessThanOrEqualTo(100 + 1e-6), "nobody looks behind");
        Assert.That(Furthest("arc-360-crew-3"), Is.GreaterThan(100), "with a commander it fires all round");
    }

    [Test]
    public void WithGunsThatHaveToTurn_TheOrderOfTheGroupsDoesNotMatter()
    {
        var field = new ClashTestField(coarse: true);
        foreach (var design in field.Data.GroundDesigns.Values.Where(d => d.CustomHull != null))
            design.CustomHull!.Spec = design.CustomHull.Spec with { Mounts = new[] { new GroundGunMount { ArcDeg = 20 } } };
        field.Renew();
        var setup = field.Meeting(5);
        string Told(ClashReport report) => JsonConvert.SerializeObject(report.Events);
        Assert.That(Told(field.NewRunner(backwards: true).Run(setup)), Is.EqualTo(Told(field.Runner.Run(setup))));
    }
}

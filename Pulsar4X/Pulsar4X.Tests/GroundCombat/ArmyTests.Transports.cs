using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Armies whose infantry rides.</summary>
public partial class ArmyTests
{
    static double MarchedKm(World world, Entity army)
    {
        Pulsar4X.Orbital.Vector3 here = army.Blob<PositionDB>().RelativePosition, home = world.Colony("Red home").Blob<PositionDB>().RelativePosition;
        return Math.Acos(Pulsar4X.Orbital.Vector3.Dot(here, home) / here.Length() / home.Length()) * army.Blob<PositionDB>().Parent!.Blob<MassVolumeDB>().RadiusInM / 1000;
    }

    [TestCase(2, 588)]
    [TestCase(3, QuickMarchKmPerDay)]
    public void AnArmyMarchesAtTheSpeedOfItsTransports_OnlyWhenAllHaveASeat_AlsoAfterALoad(int sections, double kmPerDay)
    {
        var world = new World(_start);
        var army = GroundArmies.Raise(world.Colony("Red home"), "Riders", new Dictionary<string, int> { ["rifle-section"] = sections, ["troop-carrier-squad"] = 1, ["tank-squad"] = 1 }, ArmyPosture.Defend);
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        var db = army.Blob<ArmyDB>();
        Assert.That(db.KmPerDay, Is.EqualTo(kmPerDay).Within(0.5));
        var profile = db.Profile!;
        var arrives = db.RouteStarted.AddSeconds(Math.Ceiling(profile.Days * 86400));
        world.Run(TimeSpan.FromHours(12));
        Assert.That(MarchedKm(world, army), Is.EqualTo(profile.KmAfter(0.5)).Within(15).And.InRange(0.6 * kmPerDay / 2, kmPerDay / 2 + 15));

        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            w.Run(TimeSpan.FromHours(6));
            Assert.That(MarchedKm(w, w.Army("Riders")), Is.EqualTo(profile.KmAfter(0.75)).Within(15));
            w.Run(TimeSpan.FromDays(3));
            var there = w.Army("Riders").Blob<ArmyDB>();
            Assert.That((there.Marching, there.RouteStarted), Is.EqualTo((false, arrives)));
        }
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
    }

    [Test]
    public void ArmiesOfDifferentPace_MeetWhereTheirWaysCross()
    {
        var world = new World(_start);
        var riders = GroundArmies.Raise(world.Colony("Red home"), "Riders", new Dictionary<string, int> { ["rifle-section"] = 2, ["troop-carrier-squad"] = 1 }, ArmyPosture.Attack);
        Assert.That(GroundArmies.March(riders, BlueSite), Is.True);
        var foot = world.Raise("Blue home", "Blue army", ArmyPosture.Attack);
        Assert.That(GroundArmies.March(foot, RedSite), Is.True);
        MarchProfile ride = riders.Blob<ArmyDB>().Profile!, walk = foot.Blob<ArmyDB>().Profile!;
        var started = riders.Blob<ArmyDB>().RouteStarted;
        world.Run(TimeSpan.FromDays(2));
        double days = (world.Battles[0].Armies[0].Arrives - started).TotalDays;
        Assert.That(ride.KmAfter(days) + walk.KmAfter(days), Is.EqualTo(ride.Km - 5).Within(1), "5 km are left between them");
        Assert.That(days, Is.GreaterThan((ride.Km - 5) / 900), "later than over open ground");
    }
}

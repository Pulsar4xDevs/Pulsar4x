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

    [TestCase(2, 600)]
    [TestCase(3, 300)]
    public void AnArmyMarchesAtTheSpeedOfItsTransports_OnlyWhenAllHaveASeat_AlsoAfterALoad(int sections, double kmPerDay)
    {
        var world = new World(_start);
        var army = GroundArmies.Raise(world.Colony("Red home"), "Riders", new Dictionary<string, int> { ["rifle-section"] = sections, ["troop-carrier-squad"] = 1, ["tank-squad"] = 1 }, ArmyPosture.Defend);
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        var db = army.Blob<ArmyDB>();
        Assert.That(db.KmPerDay, Is.EqualTo(kmPerDay));
        double km = LandRoutes.DistanceKm(RedSite, BlueSite, army.Blob<PositionDB>().Parent!.Blob<MassVolumeDB>().RadiusInM);
        var arrives = db.RouteStarted.AddSeconds(Math.Ceiling(km / kmPerDay * 86400));
        world.Run(TimeSpan.FromHours(12));
        Assert.That(MarchedKm(world, army), Is.EqualTo(kmPerDay / 2).Within(15));

        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            w.Run(TimeSpan.FromHours(6));
            Assert.That(MarchedKm(w, w.Army("Riders")), Is.EqualTo(0.75 * kmPerDay).Within(15));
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
        double km = LandRoutes.DistanceKm(RedSite, BlueSite, riders.Blob<PositionDB>().Parent!.Blob<MassVolumeDB>().RadiusInM);
        var started = riders.Blob<ArmyDB>().RouteStarted;
        world.Run(TimeSpan.FromDays(2));
        double days = (world.Battles[0].Armies[0].Arrives - started).TotalDays;
        Assert.That(days, Is.EqualTo((km - 5) / 900).Within(0.02));
    }
}

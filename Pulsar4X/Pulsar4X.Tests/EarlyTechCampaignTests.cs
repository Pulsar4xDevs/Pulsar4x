using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Campaign Slice 1 on the Early Tech start. It inherits the Warp Tech Start's doom asteroid (the same rock and the same impact date)
/// and brings back Luna Concord with a reaction-drive belt miner, the Lunar Prospector (a Passive Sensor S50, an asteroid miner and a
/// Raptor). Once Luna's own sensors track the odd rock its Prospector climbs to Earth orbit and goes out to shadow the rock, so it is
/// alongside on the rock's confirming pass and its S50 sighting makes the rock public about 4.75 years out, ahead of the 4-year fallback.
/// </summary>
[TestFixture]
[NonParallelizable]
public class EarlyTechCampaignTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTech = "Pulsar4x.Scenario.WarpTechStart";

    static NewGameResult Start(string scenario)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, 12345);
        created.Game.Settings.EnforceSingleThread = true;
        return created;
    }

    static Entity Rock(StarSystem system) => system.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;

    static Entity Luna(Game game) => game.Factions.Values.Single(f => f.GetDataBlob<NameDB>().DefaultName == "Luna Concord");

    static Entity Prospector(Game game, Entity luna)
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.IsValid && s.FactionOwnerID == luna.Id && ProspectPlanner.IsBeltMiner(s));

    [Test]
    public void TheDoomAsteroid_IsTheSame_InWarpTechAndEarlyTech()
    {
        var warp = Start(WarpTech);
        var early = Start(EarlyTech);
        var warpDoom = Rock(warp.System).GetDataBlob<DoomsdayAsteroidDB>();
        var earlyDoom = Rock(early.System).GetDataBlob<DoomsdayAsteroidDB>();

        Assert.That(Rock(early.System).GetDataBlob<MassVolumeDB>().RadiusInM, Is.EqualTo(2750).Within(1), "5.5 km across");
        Assert.That(Rock(early.System).GetDataBlob<MassVolumeDB>().MassDry, Is.EqualTo(Rock(warp.System).GetDataBlob<MassVolumeDB>().MassDry));
        Assert.That(earlyDoom.PredictedImpactDate, Is.EqualTo(warpDoom.PredictedImpactDate));
        Assert.That(earlyDoom.TargetBodyId, Is.EqualTo(early.Body.Id), "it hits the player's home");
        Assert.That(early.Game.TimePulse.GameGlobalDateTime, Is.EqualTo(warp.Game.TimePulse.GameGlobalDateTime));
    }

    [Test]
    public void LunaConcord_StartsWithAReactionDriveS50BeltMiner_AndEnoughFood()
    {
        var game = Start(EarlyTech).Game;
        var luna = Luna(game);
        var db = luna.GetDataBlob<FactionAiDB>();
        Assert.That(db.Profile.Has(FactionGoalType.Prospect), Is.True);
        var colony = luna.GetDataBlob<FactionInfoDB>().Colonies.Single(c => c.IsValid);
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.FoodId), Is.GreaterThanOrEqualTo(db.Profile.FoodWaterDays));
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(db.Profile.FoodWaterDays));

        var prospector = Prospector(game, luna);
        Assert.That(prospector.GetDataBlob<NameDB>().DefaultName, Is.EqualTo("Concord Prospector"));
        Assert.That(prospector.HasDataBlob<WarpAbilityDB>(), Is.False, "no warp drive in Early Tech");
        var design = prospector.GetDataBlob<ShipInfoDB>().Design;
        Assert.That(design.Components.Any(c => c.design.UniqueID == "default-design-passive-sensor-s50"), Is.True);
        var spec = MoveCostShip.FromEntity(prospector);
        double deltaV = spec.ExhaustVelocity * Math.Log(spec.MassTotal_kg / (spec.MassTotal_kg - spec.FuelMass_kg));
        Assert.That(deltaV, Is.GreaterThan(12_000), "fuel for the climb and the transfer");
    }

    [Test]
    public void ThePlanner_ClimbsAReactionDriveMinerToEarthOrbit_ThenSendsItToMeetTheRockOnItsConfirmingPass()
    {
        var created = Start(EarlyTech);
        var game = created.Game;
        var sol = created.System;
        var luna = Luna(game);
        var db = luna.GetDataBlob<FactionAiDB>();
        var rock = Rock(sol);
        var doom = rock.GetDataBlob<DoomsdayAsteroidDB>();
        var now = game.TimePulse.GameGlobalDateTime;
        string Log() => string.Join("\n", db.Log.Select(d => d.ToString()));
        FactionAiDecision? LastMove(Entity ship) => db.Log.LastOrDefault(d => d.TargetId == ship.Id && d.Action == nameof(MoveToBodyCommand));

        // Not yet tracked by Luna: the Prospector stays home (no belt stints for a reaction-drive miner).
        var prospector = Prospector(game, luna);
        FactionAi.RunPass(game, luna, now);
        Assert.That(LastMove(prospector), Is.Null, Log());

        // Tracked by Luna, decades before the impact: first leg, Luna to Earth orbit.
        doom.DetectedBy[luna.Id] = now;
        FactionAi.RunPass(game, luna, now.AddDays(1));
        var climb = LastMove(prospector);
        Assert.That(climb, Is.Not.Null, Log());
        Assert.That(climb!.Reason, Does.StartWith("out to Earth orbit"));
        Assert.That(climb.Accepted, Is.True, climb.ToString());

        // A Prospector round Earth waits while a transfer would reach the rock decades before its confirming pass.
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var info = luna.GetDataBlob<FactionInfoDB>();
        double r = earth.GetDataBlob<MassVolumeDB>().RadiusInM * 4;
        var second = ShipFactory.CreateShip(prospector.GetDataBlob<ShipInfoDB>().Design, luna, new Vector3(r, 0, 0), earth, "Second Prospector");
        CargoTransferProcessor.AddRemoveCargoMass(second, info.Data.CargoGoods.GetAny("methalox"), 1_000_000);
        var captain = CommanderFactory.Create(sol, luna.Id, CommanderFactory.CreateShipCaptain(game));
        second.GetDataBlob<ShipInfoDB>().CommanderID = captain.Id;
        Assert.That(ProspectPlanner.MoonsPlanet(second), Is.Null);
        Assert.That(ProspectPlanner.ArrivesOnTheConfirmingPass(second, rock, now), Is.False);
        FactionAi.RunPass(game, luna, now.AddDays(2));
        Assert.That(LastMove(second), Is.Null, Log());

        // A rock about two years before its confirming pass: a transfer sent now flies past it on the pass, and the Prospector goes.
        rock.Destroy();
        var passing = DoomAsteroidBeltSightingTests.SolStartRock(sol, earth, 6.75);
        passing.GetDataBlob<DoomsdayAsteroidDB>().DetectedBy[luna.Id] = now;
        Assert.That(ProspectPlanner.ArrivesOnTheConfirmingPass(second, passing, now.AddDays(3)), Is.True);
        FactionAi.RunPass(game, luna, now.AddDays(3));
        var meet = LastMove(second);
        Assert.That(meet, Is.Not.Null, Log());
        Assert.That(meet!.Reason, Does.StartWith("out to meet "));
        Assert.That(meet.Accepted, Is.True, meet.ToString());
    }

    [Test]
    public void TheLunarProspectorsS50_AlongsideTheRock_MakesItPublic_OnlyOnItsConfirmingPass()
    {
        var created = Start(EarlyTech);
        var game = created.Game;
        var sol = created.System;
        var luna = Luna(game);
        var design = Prospector(game, luna).GetDataBlob<ShipInfoDB>().Design;
        var now = game.TimePulse.GameGlobalDateTime;
        var sun = sol.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(s => s.Id).First();

        Entity Alongside(Entity rock)
        {
            SensorProfileTools.UpdateReflectionProfile(rock.GetDataBlob<SensorProfileDB>(), SensorProfileTools.Illuminators(sol), now);
            var rockPos = rock.GetDataBlob<PositionDB>().AbsolutePosition;
            var sunPos = sun.GetDataBlob<PositionDB>().AbsolutePosition;
            return ShipFactory.CreateShip(design, luna, rockPos - sunPos + Vector3.Normalise(sunPos - rockPos) * 1e9, sun, "Shadow");
        }

        // Before the confirming pass (7 years out) a sighting stays private.
        var early = DoomAsteroidBeltSightingTests.SolStartRock(sol, created.Body, 7);
        var earlyShip = Alongside(early);
        Assert.That(DoomAsteroidComms.SightedBy(earlyShip, early, now), Is.True);
        Assert.That(DoomAsteroidComms.CheckBeltSighting(early, early.GetDataBlob<DoomsdayAsteroidDB>(), now), Is.Null);
        early.Destroy();
        earlyShip.Destroy();

        // On the pass (4.5 years out) it goes public, named for Luna Concord.
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(sol, created.Body, 4.5);
        var doom = rock.GetDataBlob<DoomsdayAsteroidDB>();
        Alongside(rock);
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, now), Is.SameAs(luna));
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(luna.Id));
    }

    /// <summary>
    /// The whole chain on the game clock, hands-off: the scenario's Prospector at Luna, a rock seven years from impact that Luna's
    /// sensors track. It climbs to Earth orbit, waits for its window, flies out, and its S50 sighting on the way past makes the rock
    /// public on its confirming pass, ahead of the 4-year fallback. About two and a half years of clock.
    /// </summary>
    [Test]
    public void HandsOff_TheLunarProspector_MakesTheRockPublic_OnItsConfirmingPass()
    {
        var created = Start(EarlyTech);
        var game = created.Game;
        var sol = created.System;
        created.System.IncrementExternalObserver(priority: true);
        var luna = Luna(game);
        var db = luna.GetDataBlob<FactionAiDB>();
        var prospector = Prospector(game, luna);
        Rock(sol).Destroy();
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(sol, created.Body, 7);
        // Only Luna Concord flies here: without the other colonies the years run in about half the time.
        foreach (var colony in sol.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().Where(c => c.FactionOwnerID != luna.Id).ToList())
            sol.TagEntityForRemoval(colony);
        var doom = rock.GetDataBlob<DoomsdayAsteroidDB>();
        doom.DetectedBy[luna.Id] = game.TimePulse.GameGlobalDateTime;
        var opens = DoomAsteroidComms.PublicSightingFrom(doom);
        var fallback = doom.PredictedImpactDate.AddDays(-365.25 * DoomAsteroidComms.LateDiscoveryYears);

        while (doom.LateDiscoveryBy == null && game.TimePulse.GameGlobalDateTime < fallback)
        {
            var limit = game.TimePulse.GameGlobalDateTime.AddDays(5);
            game.TimePulse.TimeStep(limit);
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }

        string log = string.Join("\n", db.Log.Where(d => d.TargetId == prospector.Id).Select(d => d.ToString()));
        Assert.That(db.Log.Any(d => d.TargetId == prospector.Id && d.Reason.StartsWith("out to Earth orbit") && d.Accepted), Is.True, log);
        Assert.That(db.Log.Any(d => d.TargetId == prospector.Id && d.Reason.StartsWith("out to meet ") && d.Accepted), Is.True, log);
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(luna.Id), "Luna's Prospector sighted it\n" + log);
        var now = game.TimePulse.GameGlobalDateTime;
        Assert.That(now, Is.GreaterThanOrEqualTo(opens).And.LessThan(fallback), "on the confirming pass, before the fallback");
        TestContext.Out.WriteLine($"public on {now:yyyy-MM-dd}, {(doom.PredictedImpactDate - now).TotalDays / 365.25:0.00} years before the impact");
    }
}

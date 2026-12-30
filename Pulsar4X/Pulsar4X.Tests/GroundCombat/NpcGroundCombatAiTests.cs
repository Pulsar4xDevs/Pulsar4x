using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

[TestFixture]
public class NpcGroundCombatAiTests
{
    static (Game Game, Entity Player, Entity Earth, Entity BlocFaction, Entity BlocColony) CreateWarpWorld(int seed = 777)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), seed))!.Value;
        var game = created.game;
        game.Settings.EnforceSingleThread = true;
        var player = created.faction;
        var earth = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == player.Id);
        var planet = earth.Need<ColonyInfoDB>().PlanetEntity;
        var blocColony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != player.Id && c.Need<ColonyInfoDB>().PlanetEntity == planet);
        var blocFaction = game.Factions[blocColony.FactionOwnerID];
        return (game, player, earth, blocFaction, blocColony);
    }

    [Test]
    public void StanceReaction_UndoBeforeOneSecond_NoNpcReaction()
    {
        var (game, player, _, blocFaction, _) = CreateWarpWorld();
        using var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = player.Id }).Session!;

        var blocInfo = blocFaction.Need<FactionInfoDB>();
        blocInfo.Stances[player.Id] = FactionStance.Friendly;
        FactionStanceRules.SetGrant(blocInfo, player.Id, FactionGrants.Trade, true);

        // Player clicks Hostile, then immediately undoes it while paused (before 1s game time).
        Assert.That(server.SubmitCommand(session, new SetFactionStanceCommand(player.Id, blocFaction.Id, FactionStance.Hostile)).Accepted, Is.True);
        Assert.That(blocInfo.Stances[player.Id], Is.EqualTo(FactionStance.Friendly), "must not react immediately on the command");
        Assert.That(server.SubmitCommand(session, new SetFactionStanceCommand(player.Id, blocFaction.Id, FactionStance.Friendly)).Accepted, Is.True);

        // Advance 10 seconds of game time.
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(10));

        Assert.That(blocInfo.Stances[player.Id], Is.EqualTo(FactionStance.Friendly));
        Assert.That(FactionStanceRules.Granted(game, blocFaction.Id, player.Id, FactionGrants.Trade), Is.True);
    }

    [Test]
    public void StanceReaction_StaysHostilePastOneSecond_FlipsHostileRevokesTradeAndReplansArmies()
    {
        var (game, player, earth, blocFaction, blocColony) = CreateWarpWorld();
        game.Settings.FactionAiEnabled = false; // isolate pure stance reaction + army replanning
        using var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = player.Id }).Session!;

        var blocInfo = blocFaction.Need<FactionInfoDB>();
        blocInfo.Stances[player.Id] = FactionStance.Friendly;
        FactionStanceRules.SetGrant(blocInfo, player.Id, FactionGrants.Trade, true);
        player.Need<FactionInfoDB>().Stances[blocFaction.Id] = FactionStance.Friendly;

        // Place an army of each faction right next to each other (at blocColony's site, within ContactKm).
        var site = GroundArmies.SiteOf(blocColony)!.Value;
        var planet = earth.Need<ColonyInfoDB>().PlanetEntity;
        var playerArmy = GroundArmies.Place(player.Id, planet, site, "Player Recon", new Dictionary<string, int> { ["rifle-section"] = 3 }, ArmyPosture.Defend);
        var blocArmy = GroundArmies.Raise(blocColony, "Bloc Guard", new Dictionary<string, int> { ["rifle-section"] = 3 }, ArmyPosture.Attack);

        Assert.That(playerArmy.Need<ArmyDB>().BattleId, Is.LessThan(0));
        Assert.That(blocArmy.Need<ArmyDB>().BattleId, Is.LessThan(0));

        // Flip to Hostile and advance 1 second -> NPC reciprocates, revokes Trade, and replans armies.
        Assert.That(server.SubmitCommand(session, new SetFactionStanceCommand(player.Id, blocFaction.Id, FactionStance.Hostile)).Accepted, Is.True);
        Assert.That(blocInfo.Stances[player.Id], Is.EqualTo(FactionStance.Friendly), "still waiting for 1s game time");

        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(1));
        Assert.That(blocInfo.Stances[player.Id], Is.EqualTo(FactionStance.Hostile));
        Assert.That(FactionStanceRules.Granted(game, blocFaction.Id, player.Id, FactionGrants.Trade), Is.False);
        Assert.That(playerArmy.Need<ArmyDB>().NextEvent != null || blocArmy.Need<ArmyDB>().NextEvent != null, Is.True, "armies in contact should be replanned");

        // Advance another 5 seconds -> battle starts!
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(5));
        Assert.That(playerArmy.Need<ArmyDB>().BattleId, Is.GreaterThanOrEqualTo(0), "armies in contact should enter battle after replan");
    }

    [Test]
    public void PeacetimeGarrison_EarthBlocBuildsOne_BrokeOrBaseLessColonySkips()
    {
        var (game, player, earth, blocFaction, blocColony) = CreateWarpWorld();
        var now = game.TimePulse.GameGlobalDateTime;

        // Ensure blocColony has iron/steel/kit stock to raise a normal-cost garrison.
        var data = blocFaction.Need<FactionInfoDB>().Data;
        foreach (var (id, kg) in new[] { ("iron", 200_000.0), ("structural-steel", 50_000.0), ("light-structure", 20_000.0), ("precision-assembly", 20_000.0) })
            CargoTransferProcessor.AddRemoveCargoMass(blocColony, data.CargoGoods.GetAny(id)!, kg);

        int trainedBefore = GroundTraining.TrainedSoldiers(blocColony);
        Assert.That(trainedBefore, Is.EqualTo(200));

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);

        var blocArmies = blocColony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>()
            .Where(a => a.IsValid && a.FactionOwnerID == blocFaction.Id).ToList();
        Assert.That(blocArmies, Has.Count.GreaterThanOrEqualTo(1), "wealthy Earth bloc should raise a peacetime garrison");
        Assert.That(GroundTraining.TrainedSoldiers(blocColony), Is.LessThan(trainedBefore), "must pay normal trained-soldier cost");

        // Now test a colony WITHOUT a Ground Training Base (Luna Concord): must skip!
        var lunaColony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.GetDefaultName().Contains("Luna", StringComparison.OrdinalIgnoreCase));
        var lunaFaction = game.Factions[lunaColony.FactionOwnerID];
        NpcGroundCombatAi.RunFaction(game, lunaFaction, now);
        var lunaArmies = lunaColony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>()
            .Where(a => a.IsValid && a.FactionOwnerID == lunaFaction.Id).ToList();
        Assert.That(lunaArmies, Is.Empty, "colony without Ground Training Base must skip standing garrison");

        // Now test a broke Earth bloc (drain funds below reserve): must skip!
        var otherBlocColony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != player.Id && c.FactionOwnerID != blocFaction.Id
                && c.Need<ColonyInfoDB>().PlanetEntity == earth.Need<ColonyInfoDB>().PlanetEntity);
        var otherBloc = game.Factions[otherBlocColony.FactionOwnerID];
        var otherInfo = otherBloc.Need<FactionInfoDB>();
        decimal funds = otherInfo.Money.GetCurrentFunds();
        if (funds > 0)
            otherInfo.Money.AddExpense(now, TransactionCategory.Construction, "Drain for test", funds);
        NpcGroundCombatAi.RunFaction(game, otherBloc, now);
        var brokeArmies = otherBlocColony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>()
            .Where(a => a.IsValid && a.FactionOwnerID == otherBloc.Id).ToList();
        Assert.That(brokeArmies, Is.Empty, "broke bloc with no spare funds must skip standing garrison");
    }

    /// <summary>On foot it would make 35 km a day.</summary>
    [Test]
    public void AnArmyRaisedToAttack_Rides_WithSupplyAndFuelTrucks()
    {
        var (game, _, _, blocFaction, blocColony) = CreateWarpWorld();
        var info = blocFaction.Need<FactionInfoDB>();
        foreach (var (id, kg) in new[] { ("iron", 500_000.0), ("structural-steel", 500_000.0), ("light-structure", 200_000.0), ("precision-assembly", 200_000.0) })
            CargoTransferProcessor.AddRemoveCargoMass(blocColony, info.Data.CargoGoods.GetAny(id)!, kg);
        var rules = GroundArmies.RulesOf(game);
        var before = blocColony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Select(a => a.Id).ToHashSet();
        Assert.That(NpcGroundCombatAi.TryRaiseBudgetGarrison(game, blocFaction, info, blocColony, rules, wartime: true, offensive: true), Is.True);
        var groups = blocColony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single(a => !before.Contains(a.Id)).Need<ArmyDB>().Groups;
        TestContext.Out.WriteLine(string.Join(", ", groups.Select(g => g.GroupDesignId)));
        Assert.That(groups.Select(g => g.GroupDesignId), Is.SupersetOf(new[] { "rifle-section", "troop-carrier-squad", "supply-column", "fuel-column" }));
        Assert.That(GroundTransports.KmPerDay(groups, game.StartingGameData, rules), Is.InRange(0.9 * rules.MountedMarchKmPerDay, 1.1 * rules.MountedMarchKmPerDay));
    }

    [Test]
    public void DefenceTactics_HoldWhenOutmatched_SallyOutWhenClearlyStronger()
    {
        var (game, player, earth, blocFaction, blocColony) = CreateWarpWorld();
        var now = game.TimePulse.GameGlobalDateTime;
        var planet = earth.Need<ColonyInfoDB>().PlanetEntity;
        var blocInfo = blocFaction.Need<FactionInfoDB>();
        blocInfo.Stances[player.Id] = FactionStance.Hostile;
        player.Need<FactionInfoDB>().Stances[blocFaction.Id] = FactionStance.Hostile;

        // Place Earth and blocColony on the same continent (nearby land coordinates) so land routes exist.
        ColonySites.Place(earth, 40.0, -100.0);
        ColonySites.Place(blocColony, 42.0, -98.0);
        var blocSite = GroundArmies.SiteOf(blocColony)!.Value;

        // Case 1: Incoming player army is stronger (10 rifle sections vs 5) -> NPC holds at colony on Defend!
        var bigThreat = GroundArmies.Raise(earth, "Big Threat", new Dictionary<string, int> { ["rifle-section"] = 10 }, ArmyPosture.Attack);
        Assert.That(GroundArmies.March(bigThreat, blocSite, now), Is.True);
        var smallGuard = GroundArmies.Raise(blocColony, "Small Guard", new Dictionary<string, int> { ["rifle-section"] = 5 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(smallGuard.Need<ArmyDB>().Marching, Is.False, "outmatched garrison must hold the colony");
        Assert.That(smallGuard.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Defend));

        // Case 2: NPC garrison is clearly stronger (20 rifle sections vs 10 = 2.0x >= 1.25x) -> sallies out to intercept!
        GroundArmies.Disband(smallGuard);
        var bigGuard = GroundArmies.Raise(blocColony, "Big Guard", new Dictionary<string, int> { ["rifle-section"] = 20, ["supply-column"] = 5, ["fuel-column"] = 1 }, ArmyPosture.Defend);

        // Alone it stays, as the home guard. With another one to stay it goes.
        foreach (var raised in ArmiesOf(blocFaction, blocColony).Where(a => a != bigGuard))
            GroundArmies.Disband(raised);
        GroundTraining.TakeTrained(blocColony, GroundTraining.TrainedSoldiers(blocColony));
        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(bigGuard.Need<ArmyDB>().Marching, Is.False, "nobody would stay at home");
        var stays = GroundArmies.Raise(blocColony, "Home Guard", new Dictionary<string, int> { ["rifle-section"] = 10 }, ArmyPosture.Defend);
        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(stays.Need<ArmyDB>().Marching, Is.False);
        Assert.That(bigGuard.Need<ArmyDB>().Marching, Is.True, "clearly stronger garrison (>= 1.25x) should sally out to intercept");
        Assert.That(bigGuard.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Attack));
    }

    /// <summary>With them it would go out against anybody who comes near, however strong.</summary>
    [Test]
    public void AnArmyThatWaitsAtHome_HasNoOrdersToAttack()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        var guard = GroundArmies.Raise(colony, "Bloc Guard", new Dictionary<string, int> { ["rifle-section"] = 5 }, ArmyPosture.Attack);
        var site = GroundArmies.SiteOf(colony)!.Value;
        GroundArmies.Place(earth.FactionOwnerID, GroundArmies.BodyOf(guard), new RoutePoint(site.LatitudeDeg - 1, site.LongitudeDeg), "Invader", new Dictionary<string, int> { ["rifle-section"] = 20 }, ArmyPosture.Defend, earth.Id);
        Check(game, bloc);
        Assert.That((guard.Need<ArmyDB>().Posture, guard.Need<ArmyDB>().Marching), Is.EqualTo((ArmyPosture.Defend, false)));
    }

    [Test]
    public void SisterColonyReinforcement_RetakeLostColony_AndSameBodyOffensive()
    {
        var (game, player, earth, blocFaction, blocColony) = CreateWarpWorld();
        var now = game.TimePulse.GameGlobalDateTime;
        var planet = earth.Need<ColonyInfoDB>().PlanetEntity;
        var blocInfo = blocFaction.Need<FactionInfoDB>();
        blocInfo.Stances[player.Id] = FactionStance.Hostile;
        player.Need<FactionInfoDB>().Stances[blocFaction.Id] = FactionStance.Hostile;

        // Place all colonies on North America land so land routes exist between them.
        ColonySites.Place(earth, 40.0, -100.0);
        ColonySites.Place(blocColony, 43.0, -98.0);
        var sister = ColonyFactory.CreateColony(blocFaction, blocInfo.Species[0], planet, 50_000);
        ColonySites.Place(sister, 45.0, -96.0);
        sister.Need<NameDB>().SetName(blocFaction.Id, "Sister Base");

        // 1. Offensive attack when at war and no immediate threat to home: strong NPC army marches on enemy colony!
        var striker = GroundArmies.Raise(blocColony, "Bloc Strike", new Dictionary<string, int> { ["rifle-section"] = 10, ["supply-column"] = 9, ["fuel-column"] = 5 }, ArmyPosture.Defend);
        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(striker.Need<ArmyDB>().Marching, Is.True, "NPC at war should launch same-body offensive march");
        Assert.That(striker.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Attack));
        var earthSite = GroundArmies.SiteOf(earth)!.Value;
        double goalDist = LandRoutes.DistanceKm(striker.Need<ArmyDB>().Route[^1], earthSite, GroundArmies.RadiusM(planet));
        Assert.That(goalDist, Is.LessThan(25.0), "offensive march should target enemy colony");

        // 2. Sister-colony reinforcement: threaten blocColony with a strong player army; idle army at sister colony marches to reinforce!
        GroundArmies.Disband(striker);
        var threat = GroundArmies.Raise(earth, "Invader", new Dictionary<string, int> { ["rifle-section"] = 12 }, ArmyPosture.Attack);
        Assert.That(GroundArmies.March(threat, GroundArmies.SiteOf(blocColony)!.Value, now), Is.True);
        var sisterArmy = GroundArmies.Raise(sister, "Sister Guard", new Dictionary<string, int> { ["rifle-section"] = 8, ["supply-column"] = 3, ["fuel-column"] = 1 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(sisterArmy.Need<ArmyDB>().Marching, Is.True, "idle army at sister colony should march to reinforce threatened colony");
        double reinDist = LandRoutes.DistanceKm(sisterArmy.Need<ArmyDB>().Route[^1], GroundArmies.SiteOf(blocColony)!.Value, GroundArmies.RadiusM(planet));
        Assert.That(reinDist, Is.LessThan(25.0));

        // 3. Counter-attack to retake a recently lost colony (ColonyOccupationDB.FormerOwnerId == blocFaction.Id).
        GroundArmies.Disband(threat);
        GroundArmies.Disband(sisterArmy);
        ColonyCapture.Take(blocColony, player.Id, now);
        Assert.That(blocColony.FactionOwnerID, Is.EqualTo(player.Id));
        var retaker = GroundArmies.Raise(sister, "Liberation Force", new Dictionary<string, int> { ["rifle-section"] = 10, ["supply-column"] = 6, ["fuel-column"] = 3 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(retaker.Need<ArmyDB>().Marching, Is.True, "NPC should march to retake recently lost colony");
        Assert.That(retaker.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Attack));
        double retakeDist = LandRoutes.DistanceKm(retaker.Need<ArmyDB>().Route[^1], GroundArmies.SiteOf(blocColony)!.Value, GroundArmies.RadiusM(planet));
        Assert.That(retakeDist, Is.LessThan(25.0));
    }

    // ----- food, fuel and rest -----

    /// <summary>The bloc and the player at war, 370 km apart over land, and nobody has an army. The test calls the AI.</summary>
    static (Game Game, Entity Bloc, Entity Colony, Entity Earth) AtWarOverLand()
    {
        var (game, player, earth, bloc, colony) = CreateWarpWorld();
        game.Settings.FactionAiEnabled = false;
        bloc.Need<FactionInfoDB>().Stances[player.Id] = FactionStance.Hostile;
        player.Need<FactionInfoDB>().Stances[bloc.Id] = FactionStance.Hostile;
        ColonySites.Place(earth, 40.0, -100.0);
        ColonySites.Place(colony, 43.0, -98.0);
        return (game, bloc, colony, earth);
    }

    static Entity Strike(Entity colony, int supplyColumns = 9, int fuelColumns = 5)
        => GroundArmies.Raise(colony, "Bloc Strike", new Dictionary<string, int> { ["rifle-section"] = 10, ["supply-column"] = supplyColumns, ["fuel-column"] = fuelColumns }, ArmyPosture.Defend);

    static List<Entity> ArmiesOf(Entity bloc, Entity colony) => colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == bloc.Id).ToList();
    static int Riflemen(Entity army) => 10 * army.Need<ArmyDB>().Groups.Count(g => g.GroupDesignId == "rifle-section");

    static void Check(Game game, Entity bloc) => NpcGroundCombatAi.RunFaction(game, bloc, game.TimePulse.GameGlobalDateTime);

    static void Days(Game game, double days)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(days));
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    /// <summary>Nothing but the plates of its carriers asks for armour steel. The blocs start with enough and keep it. When it is gone two of them make it, and the third, without the ores, buys it.</summary>
    [Test]
    public void TheEarthBlocs_KeepArmourSteelForTheirCarriers_AndGetMoreWhenItIsGone()
    {
        var (game, player, earth, _, _) = CreateWarpWorld();
        var blocs = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID != player.Id && c.Need<ColonyInfoDB>().PlanetEntity == earth.Need<ColonyInfoDB>().PlanetEntity && GroundTraining.HasBase(c)).ToList();
        Assert.That(blocs, Has.Count.EqualTo(3));
        Assert.That(ArmyRaising.StockKg(earth, "armour-steel"), Is.EqualTo(80_000));
        Assert.That(NpcGroundCombatAi.PlatesToKeep(earth), Is.Empty, "the player's colony is the player's to run");
        foreach (var bloc in blocs)
        {
            double keeps = NpcGroundCombatAi.PlatesToKeep(bloc)["armour-steel"];
            TestContext.Out.WriteLine($"{bloc.GetDefaultName()} keeps {keeps:N0} kg");
            Assert.That(keeps, Is.InRange(40_000, 80_000));
            Assert.That(ArmyRaising.StockKg(bloc, "armour-steel"), Is.GreaterThanOrEqualTo(keeps));
            if (bloc.GetDefaultName() != "Sino-Pacific Coalition") // it sells only what it has above its own
                GroundArmyUpkeep.DrawByGoodId(bloc, "armour-steel", ArmyRaising.StockKg(bloc, "armour-steel"));
            ManageWarehousePlan.Run(bloc, bloc.StarSysDateTime, force: true);
            var rule = StockRules.Get(bloc, "armour-steel")!;
            Assert.That(bloc.GetDefaultName() == "Euro Consortium" ? rule.MarketMin : rule.IndustryMin, Is.GreaterThanOrEqualTo(keeps), "made or bought up to it");
            Assert.That(rule.Max, Is.EqualTo((long)Math.Ceiling(keeps)), "and only sold above it");
        }
        for (int day = 0; day < 30; day++)
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(1));
        foreach (var bloc in blocs)
            TestContext.Out.WriteLine($"{bloc.GetDefaultName()} has {ArmyRaising.StockKg(bloc, "armour-steel"):N0} kg, with chromium {ArmyRaising.StockKg(bloc, "chromium"):N0}, nickel {ArmyRaising.StockKg(bloc, "nickel"):N0}, iron {ArmyRaising.StockKg(bloc, "iron"):N0}");
        foreach (var bloc in blocs)
            Assert.That(ArmyRaising.StockKg(bloc, "armour-steel"), Is.GreaterThan(bloc.GetDefaultName() == "Sino-Pacific Coalition" ? 79_000 : 1_000), bloc.GetDefaultName());

        // A save from before the blocs traded in it gets the rows of the start.
        foreach (var bloc in blocs.Where(b => b.GetDefaultName() != "Americas Compact"))
        {
            var rows = bloc.Need<ColonyMarketPolicyDB>().Rows;
            var row = rows["armour-steel"];
            Assert.That(BlocProductionMigration.Apply(bloc), Is.Zero, "a bloc that has it is left alone");
            rows.Remove("armour-steel");
            Assert.That(BlocProductionMigration.Apply(bloc), Is.EqualTo(1));
            var again = rows["armour-steel"];
            Assert.That((again.Ask, again.BidFactor, again.OutputPerDayPerMillion), Is.EqualTo((row.Ask, row.BidFactor, row.OutputPerDayPerMillion)), bloc.GetDefaultName());
            Assert.That(again.Min, Is.EqualTo(row.Min).Within(0.05 * row.Min), "for the people it has now");
        }
    }

    static bool GoesTo(Entity army, Entity colony)
        => army.Need<ArmyDB>() is { Marching: true } db && LandRoutes.DistanceKm(db.Route[^1], GroundArmies.SiteOf(colony)!.Value, GroundArmies.RadiusM(GroundArmies.BodyOf(army))) < NpcGroundCombatAi.SameGoalToleranceKm;

    [Test]
    public void AnArmyWithoutTheFoodForTheWay_StaysAtHome_UntilItsColonyCanPayForTrucks()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        var goods = bloc.Need<FactionInfoDB>().Data.CargoGoods;
        GroundArmyUpkeep.DrawByGoodId(colony, "iron", ArmyRaising.StockKg(colony, "iron"));
        var army = Strike(colony, 0, 0);
        var db = army.Need<ArmyDB>();
        Check(game, bloc);
        List<Entity> Armies() => colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == bloc.Id).ToList();
        Assert.That((db.Marching, Armies().Count), Is.EqualTo((false, 1)), "no iron, no trucks, no march");

        foreach (var (id, kg) in new[] { ("iron", 600_000.0), ("structural-steel", 100_000.0), ("light-structure", 20_000.0), ("precision-assembly", 100_000.0) })
            CargoTransferProcessor.AddRemoveCargoMass(colony, goods.GetAny(id)!, kg);
        int trained = GroundTraining.TrainedSoldiers(colony);
        double iron = ArmyRaising.StockKg(colony, "iron");
        Check(game, bloc);
        var trucks = Armies().Single(a => a != army);
        Assert.That(trucks.Need<ArmyDB>().ReinforcesId, Is.EqualTo(army.Id));
        Assert.That((GroundTraining.TrainedSoldiers(colony) < trained, ArmyRaising.StockKg(colony, "iron") < iron), Is.EqualTo((true, true)), "they are paid for");
        Check(game, bloc);
        Assert.That((db.Marching, Armies().Count(a => a.Need<ArmyDB>().ReinforcesId == army.Id)), Is.EqualTo((false, 1)), "it waits for them, and gets no second lot");

        double hungry = 0;
        bool went = false;
        for (int day = 0; day < 40 && !(went && !db.Marching); day++)
        {
            Days(game, 1);
            Check(game, bloc);
            if (!army.IsValid || db.AssaultId >= 0 || earth.FactionOwnerID == bloc.Id)
                break;
            if (!went && db.Marching)
                TestContext.Out.WriteLine($"day {day}: " + string.Join(", ", db.Groups.GroupBy(g => g.GroupDesignId).Select(g => $"{g.Count()} {g.Key}")));
            went |= GoesTo(army, earth);
            hungry = Math.Max(hungry, db.Groups.Max(g => g.HungryDays));
        }
        Assert.That(went, Is.True);
        Assert.That(hungry, Is.Zero, "and nobody goes hungry on the way");
    }

    [Test]
    public void WithAnEnemyArmyOnTheBody_AHomeGuardIsRaisedFirst_WhoeverIsAway_AndItStays()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        GroundArmies.Raise(earth, "Scouts", new Dictionary<string, int> { ["rifle-section"] = 3 }, ArmyPosture.Defend);
        // Its home is the colony, and it is far from there.
        var away = GroundArmies.Raise(colony, "Away", new Dictionary<string, int> { ["rifle-section"] = 20 }, ArmyPosture.Defend);
        away.Need<ArmyDB>().StandAt(new RoutePoint(41.5, -99), game.TimePulse.GameGlobalDateTime);
        Check(game, bloc);
        var guard = ArmiesOf(bloc, colony).Single(a => a != away);
        Assert.That((Riflemen(guard), guard.Need<ArmyDB>().ReadyAt != null), Is.EqualTo((100, true)));
        // The scouts are near enough to be a threat, so the garrisons grow to all that the base houses, and no further.
        GroundTraining.AddTrained(colony, 200);
        for (int i = 0; i < 3; i++)
            Check(game, bloc);
        Assert.That(ArmiesOf(bloc, colony).Where(a => a != away).Sum(Riflemen), Is.EqualTo(200), "who musters counts");

        foreach (var more in ArmiesOf(bloc, colony).Where(a => a != away && a != guard))
            GroundArmies.Disband(more);
        GroundTraining.TakeTrained(colony, GroundTraining.TrainedSoldiers(colony));
        guard.Need<ArmyDB>().ReadyAt = null;
        var strike = Strike(colony);
        Check(game, bloc);
        Assert.That((GoesTo(strike, earth), guard.Need<ArmyDB>().Marching), Is.EqualTo((true, false)));

        // Half of the guard is gone, so the next army has to stay.
        var db = guard.Need<ArmyDB>();
        db.Groups = db.Groups.Take(5).ToList();
        var second = Strike(colony);
        Check(game, bloc);
        Assert.That((second.Need<ArmyDB>().Marching, guard.Need<ArmyDB>().Marching), Is.EqualTo((false, false)));
    }

    [Test]
    public void Outmatched_ItCallsItsArmiesHome_RaisesAllItsSoldiers_AndDoesNotWaver()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        var info = bloc.Need<FactionInfoDB>();
        int body = colony.Need<ColonyInfoDB>().PlanetEntity.Id;
        // Nobody is trained but those of the test.
        GroundTraining.SetTargetPool(colony, 0);
        GroundTraining.TakeTrained(colony, GroundTraining.TrainedSoldiers(colony));
        var strike = Strike(colony);
        Check(game, bloc);
        Assert.That(GoesTo(strike, earth), Is.True, "nobody is there to stop it");
        Days(game, 1);
        GroundTraining.AddTrained(colony, 200);

        // 350 against 100 and the 200 in the barracks.
        var enemy = GroundArmies.Raise(earth, "Enemy", new Dictionary<string, int> { ["rifle-section"] = 35 }, ArmyPosture.Defend).Need<ArmyDB>();
        Check(game, bloc);
        Assert.That((GoesTo(strike, colony), strike.Need<ArmyDB>().Posture), Is.EqualTo((true, ArmyPosture.Withdraw)));
        Assert.That(ArmiesOf(bloc, colony).Where(a => a != strike).Sum(Riflemen), Is.EqualTo(200), "everybody whom it has trained");

        // A little weaker than the bloc is not enough, however long, and much weaker only after some days.
        enemy.Groups = enemy.Groups.Take(27).ToList();
        for (int day = 0; day < 8; day++)
        {
            Days(game, 1);
            Check(game, bloc);
            Assert.That(info.OutmatchedUntil.ContainsKey(body), Is.True, $"day {day}");
        }
        Assert.That(ArmiesOf(bloc, colony).Any(a => GoesTo(a, earth)), Is.False);
        enemy.Groups = enemy.Groups.Take(5).ToList();
        var until = info.OutmatchedUntil[body];
        for (int day = 0; day < 8; day++)
        {
            Days(game, 1);
            Check(game, bloc);
            Assert.That(info.OutmatchedUntil.ContainsKey(body), Is.EqualTo(game.TimePulse.GameGlobalDateTime < until), $"day {day}");
        }
    }

    [Test]
    public void AHungryArmy_GoesHome_AndIsNotSentOutAgainBeforeItHasRecovered()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        var army = Strike(colony);
        var db = army.Need<ArmyDB>();
        var rules = GroundArmies.RulesOf(game);
        // No steel for a second army, which would take the enemy colony before this one has rested.
        GroundArmyUpkeep.DrawByGoodId(colony, "structural-steel", ArmyRaising.StockKg(colony, "structural-steel"));
        Check(game, bloc);
        Assert.That(GoesTo(army, earth), Is.True);
        Days(game, 2);
        double fresh = NpcGroundCombatAi.EstimateStrength(db.Groups, game.StartingGameData);
        db.Groups = db.Groups.Select(g => g with { HungryDays = 9, Morale = rules.HungerMoraleFloor, Mood = GroupMood.Shaken }).ToList();
        Assert.That(NpcGroundCombatAi.EstimateStrength(db.Groups, game.StartingGameData), Is.EqualTo(fresh * rules.HungerMoraleFloor / 100).Within(0.01), "morale counts");
        Check(game, bloc);
        Assert.That((GoesTo(army, colony), db.Posture), Is.EqualTo((true, ArmyPosture.Withdraw)));

        bool rested = false;
        for (int day = 0; day < 20 && !GoesTo(army, earth); day++)
        {
            Days(game, 1);
            bool fit = NpcGroundCombatAi.Recovered(db, game.GroundCombat.Runner);
            Check(game, bloc);
            rested |= !db.Marching;
            if (!fit || !rested)
                Assert.That(GoesTo(army, earth), Is.False, $"day {day}");
        }
        Assert.That((rested, GoesTo(army, earth)), Is.EqualTo((true, true)), "it rests at home, and then it goes again");
        Assert.That(db.Groups.Min(g => g.Morale), Is.GreaterThan(90));
    }

    [Test]
    public void AGuardThatIsInABattle_StillCounts()
    {
        var (game, bloc, colony, earth) = AtWarOverLand();
        var guard = GroundArmies.Raise(earth, "Guard", new Dictionary<string, int> { ["rifle-section"] = 12 }, ArmyPosture.Attack);
        var few = GroundArmies.Place(bloc.Id, GroundArmies.BodyOf(guard), GroundArmies.SiteOf(earth)!.Value, "Few", new Dictionary<string, int> { ["rifle-section"] = 3 }, ArmyPosture.Defend);
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(10));
        Assert.That((guard.Need<ArmyDB>().BattleId >= 0, few.Need<ArmyDB>().BattleId >= 0), Is.EqualTo((true, true)));
        var army = Strike(colony);
        Check(game, bloc);
        Assert.That(army.Need<ArmyDB>().Marching, Is.False, "100 men and their trucks do not go against 120");
    }

    [Test]
    public void Rest_BringsBackTheMoraleThatFightingTook_AsFarAsTheLossesAllow()
    {
        var (game, _, colony, _) = AtWarOverLand();
        var army = Strike(colony, 0, 0);
        var db = army.Need<ArmyDB>();
        var hurt = db.Groups[1] with { Morale = 35, Mood = GroupMood.Shaken, Members = new List<GroupMembers> { new("rifle-soldier", GroundCondition.NoEffect, 8), new("rifle-soldier", GroundCondition.Out, 2) } };
        db.Groups = db.Groups.Select((g, i) => i == 1 ? hurt : g with { Morale = 35, Mood = GroupMood.Shaken }).ToList();
        Assert.That(NpcGroundCombatAi.Worn(db, game.GroundCombat.Runner), Is.True);
        Days(game, 4);
        Assert.That((db.Groups[0].Morale, db.Groups[0].Mood), Is.EqualTo((100.0, GroupMood.Steady)));
        Assert.That(db.Groups[1].Morale, Is.EqualTo(100 - 0.2 * GroundArmies.RulesOf(game).MoraleCapPerLoss).Within(1e-6));
        Assert.That(NpcGroundCombatAi.Recovered(db, game.GroundCombat.Runner), Is.True);
    }

    static readonly RoutePoint Mozambique = new(-15.1, 40.4), Madagascar = new(-18.9, 46.9);

    /// <summary>The bloc in Madagascar, at war with the player in Mozambique, with an army, goods for ships, and nobody else it is at war with.</summary>
    static (Game Game, Entity Bloc, Entity Colony, Entity Earth, Entity Army) AcrossTheSea()
    {
        var (game, player, earth, bloc, colony) = CreateWarpWorld();
        game.Settings.FactionAiEnabled = false; // the test calls it
        bloc.Need<FactionInfoDB>().Stances[player.Id] = FactionStance.Hostile;
        player.Need<FactionInfoDB>().Stances[bloc.Id] = FactionStance.Hostile;
        ColonySites.Place(earth, Mozambique.LatitudeDeg, Mozambique.LongitudeDeg);
        ColonySites.Place(colony, Madagascar.LatitudeDeg, Madagascar.LongitudeDeg);
        var goods = bloc.Need<FactionInfoDB>().Data.CargoGoods;
        foreach (var (id, kg) in new[] { ("iron", 400_000.0), ("structural-steel", 100_000.0), ("light-structure", 20_000.0), ("precision-assembly", 100_000.0) })
            CargoTransferProcessor.AddRemoveCargoMass(colony, goods.GetAny(id)!, kg);
        var army = GroundArmies.Raise(colony, "Bloc Strike", new Dictionary<string, int> { ["rifle-section"] = 10, ["supply-column"] = 5, ["fuel-column"] = 1 }, ArmyPosture.Defend);
        return (game, bloc, colony, earth, army);
    }

    static List<Entity> Flotillas(Entity bloc, Entity colony)
        => colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == bloc.Id && SeaTransports.IsFlotilla(a.Need<ArmyDB>().Groups, colony.Manager.Game.StartingGameData)).ToList();

    [Test]
    public void AcrossTheSea_ItRaisesOneFlotilla_AndInvadesWithIt()
    {
        var (game, bloc, colony, earth, army) = AcrossTheSea();
        var db = army.Need<ArmyDB>();
        int trained = GroundTraining.TrainedSoldiers(colony);
        double iron = ArmyRaising.StockKg(colony, "iron");
        NpcGroundCombatAi.RunFaction(game, bloc, game.TimePulse.GameGlobalDateTime);
        var flotilla = Flotillas(bloc, colony).Single();
        Assert.That(flotilla.Need<ArmyDB>().ReadyAt, Is.Not.Null, "it musters like any other");
        Assert.That((GroundTraining.TrainedSoldiers(colony) < trained, ArmyRaising.StockKg(colony, "iron") < iron), Is.EqualTo((true, true)), "and is paid for");
        Assert.That(db.Crossing, Is.Null);

        bool aboard = false;
        for (int day = 0; day < 40 && earth.FactionOwnerID != bloc.Id && army.IsValid && !(aboard && db.Crossing == null); day++)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(1));
            Assert.That(game.TimePulse.LastFault, Is.Null);
            NpcGroundCombatAi.RunFaction(game, bloc, game.TimePulse.GameGlobalDateTime);
            aboard |= db.Aboard;
            // Once it is ashore, the next army may get a larger one.
            if (!aboard || db.Crossing != null)
                Assert.That(Flotillas(bloc, colony), Has.Count.EqualTo(1), $"day {day}");
            Assert.That(colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Count(a => a.IsValid && a.FactionOwnerID == bloc.Id && a.Need<ArmyDB>().Crossing != null), Is.LessThanOrEqualTo(NpcGroundCombatAi.MaxSeaCrossingsPerBody));
        }
        Assert.That(aboard, Is.True, "it went aboard");
        Assert.That(army.IsValid && db.Crossing == null, Is.True, "and ashore");
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(army));
        Assert.That(LandRoutes.DistanceKm(db.PlaceAt(army.Manager.StarSysDateTime, GroundArmies.RulesOf(game), radius), Mozambique, radius), Is.LessThan(500), "on the enemy's side");
    }

    [Test]
    public void AcrossTheSea_ItRaisesNoFlotillaThatIsOfNoUse()
    {
        var (game, bloc, colony, earth, army) = AcrossTheSea();
        var now = game.TimePulse.GameGlobalDateTime;
        int After()
        {
            NpcGroundCombatAi.RunFaction(game, bloc, now);
            return Flotillas(bloc, colony).Count;
        }
        // Too strong an enemy there.
        var guard = GroundArmies.Raise(earth, "Guard", new Dictionary<string, int> { ["rifle-section"] = 12 }, ArmyPosture.Defend);
        Assert.That(After(), Is.Zero);
        GroundArmies.Disband(guard);
        // Land leads there.
        ColonySites.Place(earth, -20.5, 46.5);
        Assert.That(After(), Is.Zero);
        Assert.That((army.Need<ArmyDB>().Marching, army.Need<ArmyDB>().Crossing), Is.EqualTo((true, (SeaCrossing?)null)));
        GroundArmies.March(army, Madagascar, now);
        // At peace.
        ColonySites.Place(earth, Mozambique.LatitudeDeg, Mozambique.LongitudeDeg);
        bloc.Need<FactionInfoDB>().Stances[earth.FactionOwnerID] = FactionStance.Neutral;
        earth.Manager.Game.Factions[earth.FactionOwnerID].Need<FactionInfoDB>().Stances[bloc.Id] = FactionStance.Neutral;
        Assert.That(After(), Is.Zero);
    }

    [Test]
    public void AcrossTheSea_FlotillasThatAreTooSmall_MakePlace_AndNeverMoreThanTwo()
    {
        var (game, bloc, colony, _, _) = AcrossTheSea();
        var now = game.TimePulse.GameGlobalDateTime;
        // The army needs 100 seats, and each of these has 60.
        var small = Enumerable.Range(1, NpcGroundCombatAi.MaxTransportFlotillasPerBody).Select(i => GroundArmies.Raise(colony, $"Small {i}", new Dictionary<string, int> { ["landing-ship-squad"] = 1 }, ArmyPosture.Defend)).ToList();
        for (int i = 0; i < 3; i++)
        {
            NpcGroundCombatAi.RunFaction(game, bloc, now);
            Assert.That(Flotillas(bloc, colony), Has.Count.EqualTo(NpcGroundCombatAi.MaxTransportFlotillasPerBody));
        }
        Assert.That(small.Count(s => s.IsValid), Is.EqualTo(1), "one made place for a larger one");
    }

    [Test]
    public void AcrossTheSea_AnArmyLeftAboardABeatenFlotilla_IsBroughtHome()
    {
        var (game, bloc, colony, _, army) = AcrossTheSea();
        var flotilla = GroundArmies.Raise(colony, "Flotilla", new Dictionary<string, int> { ["landing-ship-squad"] = 2 }, ArmyPosture.Defend);
        NpcGroundCombatAi.RunFaction(game, bloc, game.TimePulse.GameGlobalDateTime);
        var db = army.Need<ArmyDB>();
        Assert.That((db.Crossing?.FlotillaId, db.Posture), Is.EqualTo(((int?)flotilla.Id, ArmyPosture.Attack)), "one that there is already is used at once");
        // On foot to the coast, which takes a week or two.
        for (int i = 0; i < 120 && !(db.Aboard && flotilla.Need<ArmyDB>().Marching); i++)
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddHours(6));
        Assert.That(db.Aboard, Is.True);
        // As after a defeat: no goal any more, and back at some shore.
        SeaTransports.GivesUp(flotilla, flotilla.Manager.StarSysDateTime);
        var its = flotilla.Need<ArmyDB>();
        its.StandAt(db.Crossing!.Meet, flotilla.Manager.StarSysDateTime);
        GroundArmies.SetPosture(flotilla, ArmyPosture.Withdraw);
        NpcGroundCombatAi.RunFaction(game, bloc, game.TimePulse.GameGlobalDateTime);
        Assert.That((its.Posture, db.Crossing!.Done != null), Is.EqualTo((ArmyPosture.Defend, true)), "it goes ashore there");
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(1));
        Assert.That((db.Crossing, db.Route[^1], its.ServesId), Is.EqualTo(((SeaCrossing?)null, Madagascar, -1)), "and marches home");
    }
}

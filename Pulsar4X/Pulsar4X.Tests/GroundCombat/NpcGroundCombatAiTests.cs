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
        var blocArmy = GroundArmies.Raise(blocColony, "Bloc Guard", new Dictionary<string, int> { ["rifle-section"] = 3 }, ArmyPosture.Defend);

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
        var bigGuard = GroundArmies.Raise(blocColony, "Big Guard", new Dictionary<string, int> { ["rifle-section"] = 20 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(bigGuard.Need<ArmyDB>().Marching, Is.True, "clearly stronger garrison (>= 1.25x) should sally out to intercept");
        Assert.That(bigGuard.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Attack));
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
        var striker = GroundArmies.Raise(blocColony, "Bloc Strike", new Dictionary<string, int> { ["rifle-section"] = 10 }, ArmyPosture.Defend);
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
        var sisterArmy = GroundArmies.Raise(sister, "Sister Guard", new Dictionary<string, int> { ["rifle-section"] = 8 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(sisterArmy.Need<ArmyDB>().Marching, Is.True, "idle army at sister colony should march to reinforce threatened colony");
        double reinDist = LandRoutes.DistanceKm(sisterArmy.Need<ArmyDB>().Route[^1], GroundArmies.SiteOf(blocColony)!.Value, GroundArmies.RadiusM(planet));
        Assert.That(reinDist, Is.LessThan(25.0));

        // 3. Counter-attack to retake a recently lost colony (ColonyOccupationDB.FormerOwnerId == blocFaction.Id).
        GroundArmies.Disband(threat);
        GroundArmies.Disband(sisterArmy);
        ColonyCapture.Take(blocColony, player.Id, now);
        Assert.That(blocColony.FactionOwnerID, Is.EqualTo(player.Id));
        var retaker = GroundArmies.Raise(sister, "Liberation Force", new Dictionary<string, int> { ["rifle-section"] = 10 }, ArmyPosture.Defend);

        NpcGroundCombatAi.RunFaction(game, blocFaction, now);
        Assert.That(retaker.Need<ArmyDB>().Marching, Is.True, "NPC should march to retake recently lost colony");
        Assert.That(retaker.Need<ArmyDB>().Posture, Is.EqualTo(ArmyPosture.Attack));
        double retakeDist = LandRoutes.DistanceKm(retaker.Need<ArmyDB>().Route[^1], GroundArmies.SiteOf(blocColony)!.Value, GroundArmies.RadiusM(planet));
        Assert.That(retakeDist, Is.LessThan(25.0));
    }
}

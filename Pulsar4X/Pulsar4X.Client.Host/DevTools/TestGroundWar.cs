using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;

namespace Pulsar4X.Client.Host;

/// <summary>A Space Master's enemy to try ground battles with: a faction with a colony some days' march from the player's, and an army of it on the way.</summary>
internal static class TestGroundWar
{
    const string EnemyName = "Test enemy";
    static readonly Dictionary<string, int> _army = new() { ["rifle-section"] = 6, ["tank-squad"] = 3, ["anti-tank-gun-team"] = 2, ["supply-column"] = 1 };

    /// <summary>Sends an army against the largest of the player's colonies that can be reached; what came of it, in words.</summary>
    internal static string Start(Game game, Entity player)
    {
        if (_army.Keys.Any(g => !game.StartingGameData.GroundGroups.ContainsKey(g)))
            return "The game data do not have the groups of the test army.";
        if (game.TimePulse.IsRunning)
        {
            game.TimePulse.PauseTime();
            game.TimePulse.WaitUntilStopped();
        }
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => c.IsValid)
            .Select(c => (Entity: c, Info: c.TryGetDataBlob<ColonyInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(ColonyInfoDB)))).ToList();
        foreach (var (home, info) in colonies.Where(c => c.Entity.FactionOwnerID == player.Id && c.Info is { SiteLatitudeDeg: not null, SiteLongitudeDeg: not null })
            .OrderByDescending(c => c.Info.Population.Values.Sum()).ThenBy(c => c.Entity.Id))
        {
            var body = info.PlanetEntity;
            RoutePoint to = new(info.SiteLatitudeDeg!.Value, info.SiteLongitudeDeg!.Value);
            var enemy = game.Factions.Values.FirstOrDefault(f => f.GetDefaultName() == EnemyName);
            var colony = colonies.FirstOrDefault(c => enemy != null && c.Entity.FactionOwnerID == enemy.Id && c.Info.PlanetEntity == body).Entity;
            if (colony == null)
            {
                if (Site(body, to, game.StartingGameData.GroundCombatRules[Pulsar4X.Api.CoreIds.GroundCombatRules]) is not { } site || !player.TryGetDataBlob<FactionInfoDB>(out var faction) || faction.Species.FirstOrDefault() is not { } species)
                    continue;
                enemy ??= FactionFactory.CreateBasicFaction(game, EnemyName, "TST", 0);
                colony = ColonyFactory.CreateColony(enemy, species, body, 1000);
                ColonySites.Place(colony, site.LatitudeDeg, site.LongitudeDeg);
                if (colony.TryGetDataBlob<NameDB>(out var name))
                    name.SetName(enemy.Id, "Test enemy camp");
            }
            int armies = colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Count(a => a.FactionOwnerID == colony.FactionOwnerID);
            var army = GroundArmies.Raise(colony, $"{EnemyName} army {armies + 1}", _army, ArmyPosture.Attack);
            GroundArmies.March(army, to);
            return $"An enemy army marches on {home.GetName(player.Id)}. Leave SM mode, raise an army there, or send one to meet it, and let time pass.";
        }
        return "None of your colonies has land round it for an enemy to come over.";
    }

    /// <summary>A place 300 to 1000 km from the colony by land.</summary>
    static RoutePoint? Site(Entity body, RoutePoint from, Pulsar4X.Blueprints.GroundCombatRulesBlueprint rules)
    {
        var surface = BodySurfaces.SurfaceFor(body);
        double degree = LandRoutes.DistanceKm(new RoutePoint(0, 0), new RoutePoint(0, 1), surface.Params.RadiusM);
        foreach (double km in new[] { 500, 700, 350 })
            foreach (var (north, east) in new[] { (0.0, 1.0), (0, -1), (0.7, 0.7), (0.7, -0.7), (-0.7, 0.7), (-0.7, -0.7), (1, 0), (-1, 0) })
            {
                var to = new RoutePoint(ColonySites.InBand(from.LatitudeDeg + north * km / degree), from.LongitudeDeg + east * km / degree);
                if (surface.Sample(to.LatitudeDeg, to.LongitudeDeg).Kind is not (Pulsar4X.Api.Surfaces.SurfaceKind.Ocean or Pulsar4X.Api.Surfaces.SurfaceKind.SeaIce)
                    && LandRoutes.Find(surface, to, from, rules) is { } route && LandRoutes.LengthKm(route, surface.Params.RadiusM) is >= 300 and <= 1000)
                    return to;
            }
        return null;
    }
}

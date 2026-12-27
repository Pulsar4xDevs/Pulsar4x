using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Engine.Api;

/// <summary>Airfields with their air groups, and the sorties of a clash.</summary>
internal sealed partial class GroundCombatProjector
{
    /// <param name="offered">The groups that the faction can raise, air groups or not.</param>
    List<GroundAirbaseView> Airbases(StarSystem system, int factionId, IReadOnlyList<GroundGroupBlueprint> offered, string fuelName)
    {
        var rules = _game.GroundCombat.Rules;
        var bases = new List<GroundAirbaseView>();
        if (rules.Air == null)
            return bases;
        var flying = offered.Where(g => !g.Deleted && GroundFlight.IsAirGroup(g, _game.StartingGameData)).ToList();
        var fields = system.GetAllEntitiesWithDataBlob<AirfieldDB>().Where(c => c.IsValid && (SeesAll(factionId) || c.FactionOwnerID == factionId) && GroundArmies.SiteOf(c) != null).OrderBy(c => c.Id).ToList();
        foreach (var colony in fields)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                continue;
            var body = info.PlanetEntity;
            var there = Airfields.GroupsAt(colony);
            var others = fields.Where(c => c != colony && c.FactionOwnerID == colony.FactionOwnerID && c.TryGetDataBlob<ColonyInfoDB>(out var its) && its.PlanetEntity == body).ToList();
            var battles = system.GetAllEntitiesWithDataBlob<GroundBattleDB>().Where(b => b.IsValid && BodyOf(b) == body).OrderBy(b => b.Id)
                .Select(b => (Entity: b, Db: b.TryGetDataBlob<GroundBattleDB>(out var fought) ? fought : null))
                .Where(b => b.Db is { Battle.Over: false } && GroundArmies.SideOf(_game, b.Db, colony.FactionOwnerID) != null)
                .Select(b => (Name: b.Entity.GetName(factionId), Km: LandRoutes.DistanceKm(GroundArmies.SiteOf(colony)!.Value, b.Db!.Site, RadiusM(body)))).ToList();
            bases.Add(new GroundAirbaseView(colony.Id, colony.GetName(factionId), body.Id, body.GetName(factionId), Airfields.StandsOf(colony), there.Sum(g => g.Aircraft),
                there.Select(g => AirGroupOf(colony, g, others, battles, factionId)).ToList(),
                flying.Select(g => new GroundAirOfferView(g.UniqueID, Airfields.WhyNotRaise(colony, g) ?? "", RatingOf(Airfields.Rate(colony, g.Members.Keys)))).ToList())
            {
                Fuel = fuelName, FuelKg = ArmyRaising.StockKg(colony, rules.Air.FuelGood),
            });
        }
        return bases;
    }

    GroundAirGroupView AirGroupOf(Entity colony, AirGroup group, IReadOnlyList<Entity> others, IReadOnlyList<(string Name, double Km)> battles, int factionId)
    {
        var data = _game.StartingGameData;
        var state = group.Group;
        var rating = Airfields.Rate(colony, state.Members.Select(m => m.DesignId));
        string doing = group.BattleId >= 0 ? "flies to the " + (colony.Manager.TryGetEntityById(group.BattleId, out var battle) && battle.IsValid ? battle.GetName(factionId) : "battle")
            : group.ReadyAt is { } ready ? $"gets ready, until {ready:yyyy-MM-dd HH:mm}" : rating.Problem != "" ? "cannot fly here" : group.StandsBy ? "stands by" : "stays at its base";
        return new GroundAirGroupView(group.Number, group.Name, DesignOf(state), LiftOf(state), group.Aircraft, doing, group is { ReadyAt: null, BattleId: < 0 } && rating.Problem == "", group.StandsBy,
            Airfields.LoadsOf(group, _game.GroundCombat.Runner))
        {
            ReadyAt = group.ReadyAt, Rating = RatingOf(rating),
            Stores = state.Ammo.Select(a => new GroundCountView(a.Key == ClashRunner.Fuel ? "kg of fuel" : data.GroundRounds[a.Key].Name, a.Value)).ToList(),
            Battles = battles.Where(b => b.Km <= rating.RadiusKm).Select(b => b.Name).ToList(),
            Bases = others.Select(o => new GroundAirMoveView(o.Id, o.GetName(factionId), Airfields.WhyNotMove(colony, group, o) ?? "")).ToList(),
        };
    }

    static GroundAirRating RatingOf(FlightRating rating) => new(rating.Problem, rating.Load, rating.RadiusKm, rating.SpeedMs);

    string DesignOf(GroupState group) => _game.StartingGameData.GroundGroups[group.GroupDesignId].Name;

    GroundLift LiftOf(GroupState group)
    {
        var data = _game.StartingGameData;
        return data.GroundGroups[group.GroupDesignId].Members.Keys.SelectMany(d => data.GroundDesigns[d].Components).Select(c => data.GroundComponents[c].Lift).First(l => l != GroundLiftKind.None) switch
        {
            GroundLiftKind.Rotors => GroundLift.Rotors,
            GroundLiftKind.Thrusters => GroundLift.Thrusters,
            _ => GroundLift.Wings,
        };
    }

    /// <summary>The air groups that flew in a clash, and what the report's events tell of each of their sorties.</summary>
    /// <param name="places">Of each group in the view, by its id.</param>
    (List<GroundClashAirView> Air, List<GroundSortieView> Sorties) SortiesOf(ClashReport report, IReadOnlyDictionary<int, int> places)
    {
        var data = _game.StartingGameData;
        var flew = report.Air.Where(a => a.Sorties > 0).ToList();
        var air = flew.Select(a => new GroundClashAirView(a.Side, a.Name, DesignOf(a.Start), LiftOf(a.Start), a.Start.Members.Sum(m => m.Count), a.Lost)).ToList();
        var guided = data.GroundComponents.Values.Where(c => c.AirHitChance > 0).Select(c => c.Round).ToHashSet();
        var sorties = new List<GroundSortieView>();
        for (int i = 0; i < flew.Count; i++)
        {
            int id = flew[i].Id;
            var its = report.Events.Where(e => e is AirEvent a && a.AirId == id || e is AirFired f && f.AirId == id).ToList();
            foreach (var came in its.OfType<SortieArrived>())
            {
                // Until the next one comes: no group has two out at once.
                var told = its.SkipWhile(e => e != came).Skip(1).TakeWhile(e => e is not SortieArrived).ToList();
                var attacks = told.OfType<SortieAttacked>().ToList();
                var lost = told.OfType<SortieShotDown>().ToList();
                var away = told.OfType<SortieDrivenOff>().FirstOrDefault();
                var home = told.OfType<SortieWentHome>().FirstOrDefault();
                var end = attacks.Count > 0 ? GroundSortieEnd.Attacked : away != null ? GroundSortieEnd.DrivenOff : home != null ? GroundSortieEnd.WentHome
                    : lost.Count > 0 ? GroundSortieEnd.ShotDown : GroundSortieEnd.Waited;
                var at = attacks.Count > 0 ? attacks[0].AtM : away?.AtM ?? (lost.Count > 0 ? lost[^1].AtM : report.ObjectiveM);
                sorties.Add(new GroundSortieView(i, came.Sortie, came.Aircraft, came.FromDeg, came.Beat, told.Count > 0 ? told[^1].Beat : (int)Math.Max(came.Beat, _game.GroundCombat.Runner.Clash.Beats - 1), end, at.X, at.Y)
                {
                    Target = attacks.Count > 0 ? places[attacks[0].TargetId] : -1, Observer = attacks.Count > 0 && attacks[0].ObserverId is { } by ? places[by] : -1,
                    Fire = told.OfType<AirFired>().Select(f => new GroundAirFireView(places[f.GroupId], f.Rounds, f.Hits, guided.Contains(f.RoundId))).ToList(),
                    Attacks = attacks.Select(a => new GroundAirAttackView(a.Profile == AttackProfile.TopAttack ? GroundAirWeapon.Missiles : a.LandedM.Count == 0 ? GroundAirWeapon.Cannon
                        : data.GroundRounds[a.RoundId].Burst?.BlastKg >= _game.GroundCombat.Rules.Air?.CraterFromKg ? GroundAirWeapon.Bombs : GroundAirWeapon.Rockets,
                        a.Rounds, a.Hits, a.LandedM.Select(l => (l.X, l.Y)).ToList(), a.LethalRadiusM, a.SuppressionRadiusM)).ToList(),
                    Lost = lost.Select(l => new GroundAirLossView(places[l.ByGroupId], l.AtM.X, l.AtM.Y)).ToList(),
                });
            }
        }
        return (air, sorties.OrderBy(s => s.Beat).ThenBy(s => s.Air).ToList());
    }
}

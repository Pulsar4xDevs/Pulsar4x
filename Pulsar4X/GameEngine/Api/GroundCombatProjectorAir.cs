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
                flying.Select(g => (Group: g, Task: GroundFlight.TaskOf(g.Members.Keys, _game.StartingGameData))).Select(g => new GroundAirOfferView(g.Group.UniqueID, Airfields.WhyNotRaise(colony, g.Group) ?? "",
                    RatingOf(Airfields.Rate(colony, g.Group.Members.Keys))) { Role = g.Task.Role, Band = g.Task.Band }).ToList())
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
        var (role, band) = GroundFlight.TaskOf(state.Members.Select(m => m.DesignId), data);
        string doing = group.BattleId >= 0 ? "flies to the " + (colony.Manager.TryGetEntityById(group.BattleId, out var battle) && battle.IsValid ? battle.GetName(factionId) : "battle")
            : group.ReadyAt is { } ready ? $"gets ready, until {ready:yyyy-MM-dd HH:mm}" : rating.Problem != "" ? "cannot fly here" : group.StandsBy ? "stands by" : "stays at its base";
        return new GroundAirGroupView(group.Number, group.Name, DesignOf(state), LiftOf(state), group.Aircraft, doing, group is { ReadyAt: null, BattleId: < 0 } && rating.Problem == "", group.StandsBy,
            Airfields.LoadsOf(group, _game.GroundCombat.Runner))
        {
            Role = role, Band = band, ReadyAt = group.ReadyAt, Rating = RatingOf(rating),
            Stores = state.Ammo.Select(a => new GroundCountView(a.Key == ClashRunner.Fuel ? "kg of fuel" : a.Key == ClashRunner.CargoFuel ? "kg of fuel for others" : data.GroundRounds[a.Key].Name, a.Value)).ToList(),
            Battles = battles.Where(b => b.Km <= rating.RadiusKm).Select(b => b.Name).ToList(),
            Bases = others.Select(o => new GroundAirMoveView(o.Id, o.GetName(factionId), Airfields.WhyNotMove(colony, group, o) ?? "")).ToList(),
        };
    }

    static GroundAirRating RatingOf(FlightRating rating) => new(rating.Problem, rating.Load, rating.RadiusKm, rating.SpeedMs);

    string DesignOf(GroupState group) => _game.StartingGameData.GroundGroups[group.GroupDesignId].Name;

    GroundLift LiftOf(GroupState group)
    {
        var data = _game.StartingGameData;
        return data.GroundGroups[group.GroupDesignId].Members.Keys.SelectMany(d => data.GroundDesigns[d].GearIn(data)).Select(c => c.Lift).First(l => l != GroundLiftKind.None) switch
        {
            // What hovers attacks as a helicopter does, and looks like one in the picture of a battle.
            GroundLiftKind.Rotors or GroundLiftKind.FanPods or GroundLiftKind.FlappingWings => GroundLift.Rotors,
            GroundLiftKind.Thrusters => GroundLift.Thrusters,
            _ => GroundLift.Wings,
        };
    }

    /// <summary>The place in the view of a group on the ground that a report names as a shooter or an observer, or -1 when it is in the air or there is none.</summary>
    static int OnGround(int? id, IReadOnlyDictionary<int, int> places) => id is >= 0 ? places[id.Value] : -1;

    /// <summary>The same for an air group, by its place in <see cref="GroundClashView.Air"/>.</summary>
    static int InAir(int? id, ClashReport report) => id is < 0 ? report.Air.Where(a => a.Sorties > 0).ToList().FindIndex(a => a.Id == -id) : -1;

    /// <summary>The air groups that flew in a clash, and what the report's events tell of each of their sorties.</summary>
    /// <param name="places">Of each group in the view, by its id.</param>
    (List<GroundClashAirView> Air, List<GroundSortieView> Sorties) SortiesOf(ClashReport report, IReadOnlyDictionary<int, int> places)
    {
        var data = _game.StartingGameData;
        var flew = report.Air.Where(a => a.Sorties > 0).ToList();
        var air = flew.Select(a => new GroundClashAirView(a.Side, a.Name, DesignOf(a.Start), LiftOf(a.Start), a.Start.Members.Sum(m => m.Count), a.Lost) { Role = a.Role }).ToList();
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
                var way = told.OfType<SortieMoved>().ToList();
                bool shotDown = lost.Count >= came.Aircraft, loiters = flew[i].Role != GroundAirRole.Strike;
                var end = attacks.Count > 0 ? GroundSortieEnd.Attacked : away != null ? GroundSortieEnd.DrivenOff : shotDown ? GroundSortieEnd.ShotDown
                    : loiters ? GroundSortieEnd.Patrolled : home != null ? GroundSortieEnd.WentHome : GroundSortieEnd.Waited;
                var at = attacks.Count > 0 ? attacks[0].AtM : away?.AtM ?? (shotDown ? lost[^1].AtM : loiters ? way[^1].ToM : report.ObjectiveM);
                // The clash may end while it is still there.
                int endBeat = shotDown || home != null ? told[^1].Beat : Math.Max(came.Beat, _game.GroundCombat.Runner.Clash.Beats - 1);
                int? caller = attacks.Count > 0 ? attacks[0].ObserverId : null;
                sorties.Add(new GroundSortieView(i, came.Sortie, came.Aircraft, came.FromDeg, came.Beat, endBeat, end, at.X, at.Y)
                {
                    Target = attacks.Count > 0 ? places[attacks[0].TargetId] : -1, Observer = OnGround(caller, places), AirObserver = InAir(caller, report), Loiters = loiters,
                    Path = way.Select(m => new GroundAirPointView(m.Beat + 1, m.ToM.X, m.ToM.Y, m.Band)).Prepend(way.Count == 0 ? null : new GroundAirPointView(way[0].Beat, way[0].FromM.X, way[0].FromM.Y, way[0].Band)).OfType<GroundAirPointView>().ToList(),
                    Fights = told.OfType<SortieFired>().Select(f => new GroundAirFightView(f.Beat, InAir(-f.TargetAirId, report), f.Rounds, f.Hits, guided.Contains(f.RoundId), f.AtM.X, f.AtM.Y)).ToList(),
                    Found = report.Events.OfType<GroupSpotted>().Where(s => s.ByAirId == id && s.Beat >= came.Beat && s.Beat <= endBeat).Select(s => new GroundAirFindView(s.Beat, places[s.GroupId])).ToList(),
                    Fire = told.OfType<AirFired>().Select(f => new GroundAirFireView(f.Beat, places[f.GroupId], f.Rounds, f.Hits, guided.Contains(f.RoundId))).ToList(),
                    Attacks = attacks.Select(a => new GroundAirAttackView(a.Profile == AttackProfile.TopAttack ? GroundAirWeapon.Missiles : a.LandedM.Count == 0 ? GroundAirWeapon.Cannon
                        : data.GroundRounds[a.RoundId].Burst?.BlastKg >= _game.GroundCombat.Rules.Air?.CraterFromKg ? GroundAirWeapon.Bombs : GroundAirWeapon.Rockets,
                        a.Rounds, a.Hits, a.LandedM.Select(l => (l.X, l.Y)).ToList(), a.LethalRadiusM, a.SuppressionRadiusM)).ToList(),
                    Lost = lost.Select(l => new GroundAirLossView(l.Beat, OnGround(l.ByGroupId, places), l.AtM.X, l.AtM.Y)).ToList(),
                });
            }
        }
        return (air, sorties.OrderBy(s => s.Beat).ThenBy(s => s.Air).ToList());
    }
}

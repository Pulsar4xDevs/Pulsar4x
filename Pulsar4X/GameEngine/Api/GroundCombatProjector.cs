using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Engine.Api;

/// <summary>
/// Ground combat as the client sees it (docs/design/ground-combat-battle.md): a faction's armies and battles, a clash to play back, and a hit
/// fired again. It copies what it reads, and changes nothing but the store of hit replays.
/// </summary>
internal sealed partial class GroundCombatProjector
{
    readonly Game _game;
    readonly GroundInteriorProjector _interiors;

    public GroundCombatProjector(Game game, GroundInteriorProjector interiors) => (_game, _interiors) = (game, interiors);

    bool SeesAll(int factionId) => factionId == _game.GameMasterFaction.Id;

    static Entity? BodyOf(Entity entity) => entity.TryGetDataBlob<PositionDB>(out var position) ? position.Parent : null;

    static double RadiusM(Entity body) => body.TryGetDataBlob<MassVolumeDB>(out var volume) ? volume.RadiusInM : 1;

    public GroundForcesView Forces(int factionId)
    {
        if (_game.GroundCombat.Rules.Battle is not { } rules)
            return GroundForcesView.None("The game data have no rules for ground battles.");
        var data = _game.StartingGameData;
        var armies = new List<GroundArmyView>();
        var battles = new List<GroundBattleView>();
        var sites = new List<GroundSiteView>();
        var fleets = new List<GroundFleetView>();
        var sieges = new List<GroundSiegeView>();
        var troopShips = new List<GroundTroopShipView>();
        var flights = new List<GroundFlightView>();
        var planetfall = _game.GroundCombat.Rules.Planetfall;
        var raising = _game.GroundCombat.Rules.Raising;
        var known = _game.Factions.TryGetValue(factionId, out var asks) && asks.TryGetDataBlob<FactionInfoDB>(out var its) ? its.Data.CargoGoods : null;
        var goodNames = raising == null ? new() : ArmyRaising.GoodNames(raising, data).ToDictionary(g => g.Key, g => known?.GetAny(g.Key)?.Name ?? g.Value);
        foreach (var system in _game.Systems.ToArray())
        {
            // Who stands on a body knows its colonies, seen by a sensor or not.
            var colonies = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => c.IsValid)
                .Select(c => (Entity: c, Info: c.TryGetDataBlob<ColonyInfoDB>(out var info) ? info : null)).Where(c => c.Info is { SiteLatitudeDeg: not null, SiteLongitudeDeg: not null })
                .OrderBy(c => c.Entity.Id).ToList();
            var mine = system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && (SeesAll(factionId) || a.FactionOwnerID == factionId)).OrderBy(a => a.Id).ToList();
            var bodies = colonies.Where(c => c.Entity.FactionOwnerID == factionId).Select(c => c.Info!.PlanetEntity).Concat(mine.Select(BodyOf)).ToHashSet();
            sites.AddRange(colonies.Where(c => bodies.Contains(c.Info!.PlanetEntity))
                .Select(c => new GroundSiteView(c.Entity.Id, c.Entity.GetName(factionId), c.Info!.PlanetEntity.Id, c.Info.PlanetEntity.GetName(factionId), c.Entity.FactionOwnerID == factionId)
                    { LatitudeDeg = c.Info.SiteLatitudeDeg!.Value, LongitudeDeg = c.Info.SiteLongitudeDeg!.Value })
                .Select(s => !s.Yours || raising == null || !system.TryGetEntityById(s.ColonyId, out var colony) ? s : s with
                {
                    PeopleToSpare = ArmyRaising.PeopleToSpare(colony, raising),
                    TrainedSoldiers = GroundTraining.ReadySoldiers(colony),
                    InTraining = GroundTraining.InTraining(colony),
                    HousingCapacity = GroundTraining.HousingCapacity(colony),
                    HasTrainingBase = GroundTraining.HasBase(colony),
                    StockKg = goodNames.Keys.ToDictionary(g => g, g => ArmyRaising.StockKg(colony, g)),
                }));

            var foughtOver = system.GetAllEntitiesWithDataBlob<InteriorFightDB>().Where(s => s.IsValid && s.HasDataBlob<ShipInfoDB>()).OrderBy(s => s.Id).ToList();
            sieges.AddRange(colonies.Select(c => c.Entity).Concat(foughtOver).Select(p => _interiors.Siege(p, factionId)).OfType<GroundSiegeView>());
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipTroopsDB>().Where(s => s.IsValid && (SeesAll(factionId) || s.FactionOwnerID == factionId)).OrderBy(s => s.Id).ToList())
                if (TroopShip(ship, foughtOver, factionId) is { } troopShip)
                    troopShips.Add(troopShip);

            foreach (var entity in system.GetAllEntitiesWithDataBlob<PlanetfallDB>().Where(f => f.IsValid && (SeesAll(factionId) || f.FactionOwnerID == factionId)).ToList())
                if (entity.TryGetDataBlob<PlanetfallDB>(out var flight) && system.TryGetEntityById(flight.BodyId, out var below))
                    flights.Add(new GroundFlightView(entity.Id, flight.Name, below.GetName(factionId), flight.Kind switch
                    {
                        PlanetfallKind.Embark => "goes aboard " + (system.TryGetEntityById(flight.ShipId, out var to) && to.IsValid ? to.GetName(factionId) : "a ship that is gone"),
                        PlanetfallKind.Land => "is landing on " + below.GetName(factionId),
                        _ => "is dropping on " + below.GetName(factionId),
                    }, flight.NextEvent, Counts(flight.Groups), flight.Groups.Sum(g => g.Members.Sum(m => m.Count))));
            var ships = mine.Count == 0 || planetfall == null ? new() : system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.IsValid && (SeesAll(factionId) || s.FactionOwnerID == factionId)).OrderBy(s => s.Id).ToList();

            foreach (var entity in mine)
            {
                if (!entity.TryGetDataBlob<ArmyDB>(out var army) || BodyOf(entity) is not { } body)
                    continue;
                var battle = army.BattleId >= 0 && system.TryGetEntityById(army.BattleId, out var place) && place.TryGetDataBlob<GroundBattleDB>(out var db) ? (Entity: place, Db: db) : default;
                var groups = (battle.Db?.Battle.Armies.FirstOrDefault(a => a.Number == army.NumberInBattle)?.Groups.Concat(army.HeldInside) ?? InAssault(system, entity.Id, army) ?? army.Groups).ToArray();
                var at = army.PlaceAt(system.StarSysDateTime, rules, RadiusM(body));
                var goal = army.Route[^1];
                string Place(RoutePoint point) => colonies.Where(c => c.Info!.PlanetEntity == body && c.Info.SiteLatitudeDeg == point.LatitudeDeg && c.Info.SiteLongitudeDeg == point.LongitudeDeg)
                    .Select(c => c.Entity.GetName(factionId)).FirstOrDefault() ?? FormattableString.Invariant($"{point.LatitudeDeg:0.0}, {point.LongitudeDeg:0.0}");
                string? joins = Reinforcements.GoalOf(entity)?.GetName(factionId);
                string doing = battle.Entity != null ? "in the " + battle.Entity.GetName(factionId)
                    : army.AssaultId >= 0 && system.TryGetEntityById(army.AssaultId, out var inside) ? "fights inside " + inside.GetName(factionId)
                    : FerryOf(entity, army, Place, rules, factionId) is { Length: > 0 } ferry ? ferry
                    : army.ReadyAt is { } ready ? $"musters at {Place(goal)}, ready on {ready:yyyy-MM-dd HH:mm}" + (joins != null ? $", and then joins {joins}" : army.GoesOnTo is { } next ? $", and then marches to {Place(next)}" : "")
                    : army.Marching && army.SallyFromId >= 0 && system.TryGetEntityById(army.SallyFromId, out var from) && GroundArmies.SiteOf(from) != goal
                        ? $"sallies out from {from.GetName(factionId)} against an enemy at {Place(goal)}, there on {army.ArrivesAt(rules, RadiusM(body)):yyyy-MM-dd HH:mm}"
                    : army.Marching ? $"marches to {(joins != null ? "join " + joins : Place(goal))}, there on {army.ArrivesAt(rules, RadiusM(body)):yyyy-MM-dd HH:mm}" : $"stands at {Place(goal)}";
                var (garrisonId, station) = StationOf(entity, army, factionId, system.StarSysDateTime);
                bool afloat = SeaTransports.IsFlotilla(groups, data);
                SeaLift needs = SeaTransports.NeedsOf(groups, data), room = SeaTransports.RoomOf(groups, data);
                var other = SeaTransports.PartnerOf(entity);
                var boards = army.Crossing ?? other?.Need<ArmyDB>().Crossing;
                armies.Add(new GroundArmyView(entity.Id, entity.GetName(factionId), body.Id, body.GetName(factionId), at.LatitudeDeg, at.LongitudeDeg, army.BattleId, (GroundPosture)army.Posture, doing,
                    Counts(groups),
                    groups.Where(g => !g.Surrendered).Sum(g => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out)), groups.Sum(g => g.Members.Sum(m => m.Count)))
                {
                    Sandworm = groups.Length > 0 && groups.All(g => g.IsSandworm(_game.GroundCombat.Runner)),
                    KmPerDay = GroundTransports.KmPerDay(groups, data, rules), OnFoot = groups.Select(g => GroundTransports.MarchOf(g, data)).Sum(m => m.OnFoot + m.SoldiersAmongVehicles), Seats = groups.Sum(g => GroundTransports.SeatsOf(g, data)),
                    FactionId = entity.FactionOwnerID, Yours = entity.FactionOwnerID == factionId, Mission = MissionOf(entity, army, body), GarrisonId = garrisonId, Station = station, Defence = DefenceOf(entity, army, battle.Db, system.StarSysDateTime), Marching = army.Marching,
                    GoalLatitudeDeg = (army.GoesOnTo ?? goal).LatitudeDeg, GoalLongitudeDeg = (army.GoesOnTo ?? goal).LongitudeDeg,
                    Route = !army.Marching ? Array.Empty<GroundPlace>() : army.RouteLeft(system.StarSysDateTime, rules, RadiusM(body)).Select(p => new GroundPlace(p.LatitudeDeg, p.LongitudeDeg)).ToList(),
                    AsOf = system.StarSysDateTime, ArrivesAt = army.Marching ? army.ArrivesAt(rules, RadiusM(body)) : null,
                    Progress = ProgressOf(army, system.StarSysDateTime, rules), Going = GoingOf(army),
                    ReadyAt = army.ReadyAt, AssaultId = army.AssaultId, BerthKg = planetfall == null ? 0 : Planetfall.BerthKg(_game, groups),
                    DeckKg = room.DeckKg, SeaSeats = needs.Seats, SeaDeckKg = needs.DeckKg, FlotillaId = army.Crossing?.FlotillaId ?? -1, Aboard = army.Aboard, HasArmyAboard = SeaTransports.CargoOf(entity) != null,
                    BoardingEnds = boards?.Done,
                    Ferry = other == null ? "" : boards?.Done is { } done ? $"{(army.Crossing == null ? boards.Aboard ? "Landing" : "Loading" : boards.Aboard ? "Going ashore from" : "Boarding")} {other.GetName(factionId)}, {LeftOf(done, system.StarSysDateTime)} left"
                        : army.Aboard ? $"Aboard {other.GetName(factionId)}" : army.Crossing != null ? army.Marching ? "" : "Waiting for sea transport"
                        : $"{(SeaTransports.CargoOf(entity) != null ? "Ferrying" : "Fetching")} {other.GetName(factionId)}",
                    NoLanding = army.Aboard && other != null ? SeaTransports.LandingRefusal(entity, system.StarSysDateTime, out _) ?? "" : "",
                    Flotillas = afloat || army.Aboard ? Array.Empty<GroundFlotillaView>() : SeaTransports.FlotillasFor(entity)
                        .Select(f => new GroundFlotillaView(f.Entity.Id, f.Entity.GetName(factionId), f.Room.Seats, f.Room.DeckKg, SeaTransports.Refusal(entity, f.Entity) ?? "")).ToList(),
                    ReinforcesId = army.ReinforcesId, TakesGroupsAtId = Reinforcements.TakesGroupsAt(entity, system.StarSysDateTime)?.Id ?? -1,
                    Others = mine.Where(o => o != entity && o.FactionOwnerID == entity.FactionOwnerID && BodyOf(o) == body)
                        .Select(o => new GroundReinforceView(o.Id, o.GetName(factionId), Reinforcements.Refusal(entity, o) ?? "")).ToList(),
                    Ships = ships.Where(s => s.FactionOwnerID == entity.FactionOwnerID && BodyOf(s) == body).Select(s => new GroundEmbarkView(s.Id, s.GetName(factionId), Planetfall.Refusal(entity, s) ?? "")).ToList(),
                });
            }

            foreach (var entity in system.GetAllEntitiesWithDataBlob<GroundBattleDB>().Where(b => b.IsValid).OrderBy(b => b.Id).ToList())
                if (entity.TryGetDataBlob<GroundBattleDB>(out var fought) && BodyOf(entity) is { } where && (SeesAll(factionId) || GroundArmies.SideOf(_game, fought, factionId) != null))
                    battles.Add(BattleOf(entity, fought, where, factionId, system.ID));
        }

        if (_game.Factions.TryGetValue(factionId, out var faction))
            foreach (var fleet in Fleets(faction))
            {
                var ships = Ships(fleet).ToList();
                if (ships.Count == 0)
                    continue;
                int supports = ships.Select(s => s.TryGetDataBlob<BattleSupportDB>(out var support) ? support.BattleId : -1).DefaultIfEmpty(-1).Max();
                fleets.Add(new GroundFleetView(fleet.Id, fleet.GetName(factionId), ships[0].Manager?.ManagerID ?? "", supports, ships.Any(BattleStrikes.CanSupport))
                {
                    HasMissiles = ships.Any(BattleStrikes.HasMissiles),
                    Profile = ships.Select(s => s.TryGetDataBlob<BattleSupportDB>(out var support) ? support.Profile : default).Max(),
                });
            }

        // Those of the game data first, then the faction's own in the order they were made.
        bool Has(int? owner) => owner == null || owner == factionId || SeesAll(factionId);
        List<T> InOrder<T>(IEnumerable<T> all, Func<T, int?> owner) where T : Blueprints.Blueprint
            => all.Where(x => Has(owner(x))).OrderBy(x => owner(x) ?? -1).ThenBy(x => owner(x) == null ? 0 : x.UniqueID.Length).ThenBy(x => x.UniqueID, StringComparer.Ordinal).ToList();
        var groupDesigns = InOrder(data.GroundGroups.Values, g => g.OwnerFactionId);
        var techs = GroundTech.LevelsOf(_game, factionId);
        var outOfSight = GroundTech.OutOfSight(_game, factionId);
        // One's own is always shown.
        bool HiddenDesign(Blueprints.GroundDesignBlueprint d) => d.OwnerFactionId == null && GroundDesigner.OutOfSight(d, _game, factionId) != null;
        bool HiddenGroup(Blueprints.GroundGroupBlueprint g) => g.OwnerFactionId == null && g.Members.Keys.Any(m => data.GroundDesigns.TryGetValue(m, out var d) && HiddenDesign(d));
        string flownOn = _game.GroundCombat.Rules.Air?.FuelGood ?? "";
        return new GroundForcesView(armies, battles, sites, groupDesigns.Select(g =>
        {
            var cost = ArmyRaising.CostOf(g, data);
            return new GroundGroupDesignView(g.UniqueID, g.Name, g.Members.Values.Sum(), g.OwnerFactionId != null, cost.People, cost.KitKg, cost.Goods) { Units = new Dictionary<string, int>(g.Members), Deleted = g.Deleted, Flies = GroundFlight.IsAirGroup(g, data), Locked = GroundDesigner.NotResearched(g, _game, factionId) ?? "", OutOfSight = HiddenGroup(g), Obsolete = g.Obsolete };
        }).ToList(), fleets, "")
        {
            Airbases = _game.Systems.ToArray().SelectMany(s => Airbases(s, factionId, groupDesigns.Where(g => !g.Obsolete && !HiddenGroup(g)).ToList(), known?.GetAny(flownOn)?.Name ?? flownOn)).ToList(),
            Formations = InOrder(data.GroundFormations.Values, f => f.OwnerFactionId).Select(f => new GroundFormationView(f.UniqueID, f.Name, f.OwnerFactionId != null, new Dictionary<string, int>(f.Groups),
                new Dictionary<string, int>(f.Formations), GroundFormations.Expand(new Dictionary<string, int> { [f.UniqueID] = 1 }, data, out _) ?? new())).ToList(),
            Raising = raising == null ? new GroundRaisingView(true, 0, 1, 1, 1, 1)
                : new GroundRaisingView(_game.Settings.FreeArmies || SeesAll(factionId), raising.BaseDays, raising.KitTonnesPerDay, raising.MostShareOfPeople, raising.MostPeopleInGroup, raising.MostVehiclesInGroup)
                    { MostGroupsInArmy = _game.GroundCombat.Rules.Clash!.MostGroupsPerSide },
            Components = data.GroundComponents.Values.Where(c => Has(c.OwnerFactionId)).Select(c => new GroundComponentView(c.UniqueID, c.Name, GroundDesigner.IsEquipment(c) ? GroundPartKind.Equipment : (GroundPartKind)c.Kind, c.MassKg, GroundDesigner.ForSoldiers(c),
                GroundDesigner.Describe(c.With(techs), data), GroundDesigner.WornOn(c, data), c.Rounds > 0) { ForPowerArmour = GroundPowerArmour.Takes(c), Ammunition = c.Kind == Blueprints.GroundComponentKind.Gun ? GroundDesigner.AmmunitionOf(c, data).Select(a => a.UniqueID).ToList() : Array.Empty<string>(),
                    Observer = c.Observer, SupplyPoints = ClashRunner.SuppliesOf(c), RationsKg = c.RationsKg, MedicalCare = c.With(techs).MedicalCare, RepairSkill = c.With(techs).RepairSkill, Techs = GroundTech.Told(c, techs, data).ToList(), SizeM = c.SizeM, HitPoints = c.HitPoints, Material = c.Material,
                    Yours = c.OwnerFactionId != null, Fitting = GroundFittings.TemplateOf(c, data)?.UniqueID ?? "", Template = c.Template, TemplateValues = c.TemplateValues, Deleted = c.Deleted, Superseded = c.Superseded, Locked = GroundTech.Lacks(c, null, _game, factionId) ?? "", OutOfSight = outOfSight.Contains(c.UniqueID), Obsolete = c.Obsolete, Drive = GroundPropulsion.DriveOf(c), Mover = MoverOf(c), Secondary = c.Secondary, Covers = c.Kind == Blueprints.GroundComponentKind.PoweredShell ? c.Layers.Select(l => l.Area).Distinct().ToList() : Array.Empty<string>(), BurnsFuel = c.FuelKgPerKm > 0 && c.FuelKg <= 0, ForOthers = c.FuelForOthers, NeedsPower = c.Kind == Blueprints.GroundComponentKind.Engine && c.NeedsKw > 0, ForWater = c.WaterPace > 0 || c.Propulsion == Blueprints.GroundPropulsionKind.ThrustFan, Facts = GroundKitDesigner.Facts(c, data) }).ToList(),
            KitTemplates = data.GroundKitTemplates.Values.Where(t => t.Kind is not (Blueprints.GroundKitTemplateBlueprint.FittingKind or Blueprints.GroundKitTemplateBlueprint.EngineKind)).Select(t => GroundKitDesigner.ViewOf(t, _game, factionId)).ToList(),
            Fittings = data.GroundKitTemplates.Values.Where(t => t.Kind is Blueprints.GroundKitTemplateBlueprint.FittingKind or Blueprints.GroundKitTemplateBlueprint.EngineKind).Select(t => GroundKitDesigner.ViewOf(t, _game, factionId)).ToList(),
            Species = data.BodyPlans.Values.SelectMany(b => b.Species).Distinct().OrderBy(s => s, StringComparer.Ordinal).Where(data.Species.ContainsKey).Select(s => (s, data.Species[s].Name)).ToList(),
            HullMaterials = _game.GroundCombat.Rules.CustomHull.Materials.Where(data.ParticleMaterials.ContainsKey).Select(m => (m, GroundDesignPreview.MaterialName(m), GroundTech.LackForHull(m, _game, factionId)?.Reason ?? "", GroundTech.LackForHull(m, _game, factionId) is { InSight: false })).ToList(),
            Worlds = GroundWorlds.For(_game, factionId).Select(w => w.View).ToList(),
            Designs = InOrder(data.GroundDesigns.Values, d => d.OwnerFactionId).Select(d => new GroundDesignView(d.UniqueID, d.Name, d.Species, d.Fittings == null ? GroundFittings.Renewed(d.Components, data) : d.Components.ToList(),
                groupDesigns.FirstOrDefault(g => g.Members.Count == 1 && g.Members.ContainsKey(d.UniqueID))?.Members[d.UniqueID] ?? 1, d.OwnerFactionId != null)
                {
                    Deleted = d.Deleted, Fittings = (d.Fittings ?? new()).ToDictionary(f => f.Key, f => (IReadOnlyDictionary<string, double>)f.Value), CustomHull = d.CustomHull?.Asked ?? d.CustomHull?.Spec, Flies = GroundFlight.IsAircraft(d, data), SpeedMs = GroundFlight.IsAircraft(d, data) ? AirSpeedOf(d.PartsIn(data).ToList())
                        : ClashRunner.AdvanceMs(d.PartsIn(data).ToList(), d.Species != "", _game.GroundCombat.Rules.Clash!),
                    WithdrawMs = HasteOf(d, r => r.WithdrawPace), FlankMs = HasteOf(d, r => r.FlankPace), SupplyMs = HasteOf(d, r => r.SupplyPace), DriveShare = GroundTransports.DriveShareOf(d.PartsIn(data).ToList(), _game.GroundCombat.Rules.Battle),
                    Mobility = GroundGoing.ViewOf(GroundGoing.MobilityOf(d.GearIn(data), d.Species != ""), _game.GroundCombat.Rules.Clash!, GroundGoing.PressureOf(d.PartsIn(data).ToList(), _game.GroundCombat.Rules.Clash!)),
                    Seats = d.GearIn(data).Sum(c => c.Seats), DeckKg = d.GearIn(data).Sum(c => c.DeckKg), HasEngine = d.GearIn(data).Any(c => c.Kind == Blueprints.GroundComponentKind.Engine),
                    FuelKg = GroundPropulsion.FuelOf(d.GearIn(data).ToList(), _game.GroundCombat.Rules.Battle?.OwnFuelKm ?? 0).OwnKg, CargoFuelKg = GroundPropulsion.FuelOf(d.GearIn(data).ToList(), _game.GroundCombat.Rules.Battle?.OwnFuelKm ?? 0).ForOthersKg,
                    FuelKgPerKm = GroundPropulsion.BurnOf(d.GearIn(data).ToList()),
                    Locked = GroundDesigner.NotResearched(d, _game, factionId) ?? "", OutOfSight = HiddenDesign(d), Obsolete = d.Obsolete,
                    PowerArmour = GroundPowerArmour.Is(d, data), SeatsTaken = GroundPowerArmour.SeatsFor(d, data), MarchShare = d.Species == "" ? 1 : GroundPowerArmour.PaceOf(d.GearIn(data)),
                }).ToList(),
            MarchKmPerDay = _game.GroundCombat.Rules.Battle?.MarchKmPerDay ?? 0, MountedMarchKmPerDay = _game.GroundCombat.Rules.Battle?.MountedMarchKmPerDay ?? 0,
            GoodNames = goodNames, Sieges = sieges.OrderBy(s => s.Over).ThenByDescending(s => s.Started).ToList(), TroopShips = troopShips, Flights = flights.OrderBy(f => f.Arrives).ToList(),
        };
    }

    /// <summary>How fast a unit goes in a fight when it is not advancing.</summary>
    double HasteOf(Blueprints.GroundDesignBlueprint design, Func<Blueprints.GroundHasteRulesBlueprint, double> pace)
    {
        var (data, clash) = (_game.StartingGameData, _game.GroundCombat.Rules.Clash!);
        var parts = design.PartsIn(data).ToList();
        return GroundFlight.IsAircraft(design, data) ? AirSpeedOf(parts) : Math.Max(ClashRunner.AdvanceMs(parts, design.Species != "", clash), ClashRunner.HasteMs(parts, design.Species != "", pace(clash.Haste), clash));
    }

    /// <summary>How fast an aircraft flies on Earth; one that cannot fly there, as fast as what lifts it is made for.</summary>
    double AirSpeedOf(List<Blueprints.GroundComponentBlueprint> parts)
        => GroundFlight.Rate(parts, _game.GroundCombat.Rules.Air, FlightWorld.Earth) is { Problem: "" } rating ? rating.SpeedMs : parts.Where(c => c.Lift != Blueprints.GroundLiftKind.None).Min(c => c.AirSpeedMs);

    /// <summary>What an army and the flotilla that takes it across the sea are about, in words. Empty for one that has nothing to do with that.</summary>
    static string FerryOf(Entity entity, ArmyDB army, Func<RoutePoint, string> place, Blueprints.GroundBattleRulesBlueprint rules, int factionId)
    {
        if (SeaTransports.PartnerOf(entity) is not { } other)
            return "";
        var its = other.Need<ArmyDB>();
        var crossing = (army.Crossing ?? its.Crossing)!;
        string name = other.GetName(factionId), there = crossing.Ashore.Count > 0 ? place(crossing.Ashore[^1]) : "";
        string When(ArmyDB one) => FormattableString.Invariant($"{one.ArrivesAt(rules, RadiusM(BodyOf(entity)!)):yyyy-MM-dd HH:mm}");
        if (crossing.Done is { } done)
        {
            string until = FormattableString.Invariant($", {LeftOf(done, entity.Manager.StarSysDateTime)} left, done on {done:yyyy-MM-dd HH:mm}");
            string next = there == "" ? "" : !crossing.Aboard ? $". Then they cross the sea, on the way to {there}" : $". Then {(army.Aboard ? "it" : name)} marches to {there}";
            return crossing.Aboard ? $"is {(army.Aboard ? "going ashore from" : "landing")} {name} at {place(crossing.Sea[^1])}{until}{next}"
                : $"is {(army.Crossing != null ? "going aboard" : "loading")} {name} at {place(crossing.Meet)}{until}{next}";
        }
        if (crossing.Aboard && crossing.Sea.Count > 0 && there == "" && its.BattleId < 0 && army.BattleId < 0)
            return (army.Aboard ? $"is aboard {name}, and begins to go ashore" : $"has {name} aboard, and begins to land it") + $" at {place(crossing.Sea[^1])} on {When(army)}";
        if (crossing.Aboard)
            return army.Aboard ? $"is aboard {name}" + (its.BattleId >= 0 ? ", which is fighting" : there == "" ? $" at {place(army.Route[^1])}, and waits for orders" : $", on its way to {there}, and begins to go ashore on {When(army)}")
                : there == "" ? $"has {name} aboard" + (army.Marching ? $", and goes to {place(army.Route[^1])}, there on {When(army)}" : $" at {place(army.Route[^1])}")
                : $"takes {name} across the sea, and begins to land it on {When(army)}";
        string goes = army.Marching ? $"there on {When(army)}" : "";
        return army.Crossing == null ? $"goes to fetch {name} at {place(crossing.Meet)}, " + (army.Marching ? goes : $"and waits for it there")
            : (army.Marching ? $"marches to the shore at {place(crossing.Meet)}, {goes}" : $"waits for sea transport at {place(crossing.Meet)}") + $"; {name} "
                + (its.BattleId >= 0 ? "is fighting on the way there" : its.Marching ? $"comes there on {When(its)}" : "is there") + (there == "" ? "" : $" and takes it across, on its way to {there}");
    }

    /// <summary>How long until a time, in words: "5 h 20 min".</summary>
    static string LeftOf(DateTime then, DateTime now)
    {
        int minutes = (int)Math.Ceiling(Math.Max(0, (then - now).TotalMinutes));
        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>When an army is how far along the way that it has left. Empty when it does not march, or goes at one pace.</summary>
    static IReadOnlyList<GroundProgress> ProgressOf(ArmyDB army, DateTime now, Blueprints.GroundBattleRulesBlueprint rules)
    {
        if (!army.Marching || army.Profile is not { } profile)
            return Array.Empty<GroundProgress>();
        double gone = army.MarchedKm(now, rules), left = profile.Km - gone;
        return left <= 0 ? Array.Empty<GroundProgress>()
            : profile.Points.Where(p => p.Km > gone).Select(p => new GroundProgress(army.RouteStarted.AddDays(p.Days), (p.Km - gone) / left)).ToList();
    }

    /// <summary>What the ground makes of an army's pace on the whole of its route, in a sentence. Empty when that is hardly anything.</summary>
    static string GoingOf(ArmyDB army)
    {
        if (!army.Marching || army.Profile is not { } profile)
            return "";
        double average = profile.Km / profile.Days;
        return Math.Abs(average / army.KmPerDay - 1) < 0.01 ? ""
            : FormattableString.Invariant($"Over this route it averages {average:0} km a day") + (average < army.KmPerDay ? $", slowed {profile.SlowedBy}." : ".");
    }

    List<GroundCountView> Counts(IEnumerable<GroupState> groups)
        => groups.GroupBy(g => g.GroupDesignId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new GroundCountView(_game.StartingGameData.GroundGroups[g.Key].Name, g.Count())).ToList();

    /// <summary>The colony that an army is the garrison of, or -1, and that or where else it is in words (<see cref="GroundArmyView.Station"/>).</summary>
    static (int GarrisonId, string Station) StationOf(Entity entity, ArmyDB army, int factionId, DateTime at)
    {
        if (army.AssaultId >= 0 && entity.Manager.TryGetEntityById(army.AssaultId, out var inside))
            return inside.FactionOwnerID == entity.FactionOwnerID ? (inside.Id, $"Garrison of {inside.GetName(factionId)}, fighting inside") : (-1, $"In the field, storming {inside.GetName(factionId)}");
        if (Garrisons.ColonyOf(entity, at) is { } colony)
            return (colony.Id, army.OutsideOf >= 0 ? $"Garrison of {colony.GetName(factionId)}, defending it outside" : army.BattleId >= 0 ? $"Garrison of {colony.GetName(factionId)}, in battle before it" : $"Garrisoned at {colony.GetName(factionId)}");
        return (-1, army.ReadyAt != null ? "Mustering, no garrison yet" : army.Aboard ? "Aboard a flotilla" : army.BattleId >= 0 ? "In the field, in battle" : army.Marching ? "In the field, on the march" : "In the field");
    }

    /// <summary>Who of a garrison is outside its colony and who inside (<see cref="GroundArmyView.Defence"/>).</summary>
    string DefenceOf(Entity entity, ArmyDB army, GroundBattleDB? battle, DateTime at)
    {
        string Names(IEnumerable<GroupState> groups) => string.Join(", ", Counts(groups).Select(g => $"{g.Count} x {g.Name}")) is { Length: > 0 } names ? names : "nobody";
        if (army.OutsideOf >= 0)
            return $"Holding positions outside: {Names(battle?.Battle.Armies.FirstOrDefault(a => a.Number == army.NumberInBattle)?.Groups ?? new())}. Inside: {Names(army.HeldInside)}.";
        if (army.BattleId >= 0 || army.Posture == ArmyPosture.Attack || SeaTransports.IsFlotilla(army.Groups, _game.StartingGameData) || Garrisons.ColonyOf(entity, at) is not { } colony)
            return "";
        if (army.DrivenInAt == colony.Id)
            return "Driven back from its positions outside. It stays inside until no enemy is left before the colony.";
        var (outside, inside) = Garrisons.Posted(entity, colony, at);
        return outside.Count == 0 ? "If attacked, all of it holds the inside." : $"If attacked, positions outside: {Names(outside)}. Inside: {Names(inside)}.";
    }

    /// <summary>
    /// What an army is about where its road ends. Only what its faction knows counts: the colonies of the body and the battles it has a side in,
    /// and not a hostile army that happens to stand there.
    /// </summary>
    GroundMission MissionOf(Entity entity, ArmyDB army, Entity body)
    {
        if (army.BattleId >= 0)
            return GroundMission.Battle;
        if (army.AssaultId >= 0)
            return GroundMission.Assault;
        if (army.ReadyAt != null)
            return GroundMission.Muster;
        if (army.Posture == ArmyPosture.Withdraw)
            return GroundMission.Withdraw;
        double reachKm = _game.GroundCombat.Rules.Battle!.ContactKm;
        bool AtGoal(RoutePoint place) => LandRoutes.DistanceKm(army.Route[^1], place, RadiusM(body)) <= reachKm;
        var there = body.ColoniesOnBody().Where(c => c.IsValid && GroundArmies.SiteOf(c) is { } site && AtGoal(site)).ToList();
        if (army.Posture == ArmyPosture.Defend)
            return there.Any(c => c.FactionOwnerID == entity.FactionOwnerID) ? GroundMission.Garrison : GroundMission.Defend;
        // It has sallied out, and is not on its way back.
        bool enemy = army.SallyFromId >= 0 && there.All(c => c.Id != army.SallyFromId) || there.Any(c => GroundArmies.Hostile(_game, entity.FactionOwnerID, c.FactionOwnerID))
            || body.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Any(b => b.IsValid && BodyOf(b) == body && b.TryGetDataBlob<GroundBattleDB>(out var fought) && !fought.Battle.Over
                && AtGoal(fought.Site) && GroundArmies.SideOf(_game, fought, entity.FactionOwnerID) != null);
        return enemy || !army.Marching ? GroundMission.Attack : GroundMission.March;
    }

    const int MostBoardingTargets = 12;

    /// <summary>A ship's troops and whom they could board; null for a ship that has none any more.</summary>
    /// <param name="foughtOver">The ships of the system that were or are boarded.</param>
    GroundTroopShipView? TroopShip(Entity ship, IReadOnlyList<Entity> foughtOver, int factionId)
    {
        if (!ship.TryGetDataBlob<ShipTroopsDB>(out var troops))
            return null;
        // Those who are in another ship are not in the list of those aboard.
        var away = foughtOver.FirstOrDefault(s => ShipBoarding.IsFoughtOver(s) && s.Need<InteriorFightDB>().Parties.Any(p => p.ArmyId == ship.Id));
        var party = away?.Need<InteriorFightDB>().Parties.First(p => p.ArmyId == ship.Id);
        var groups = troops.Groups.ToList();
        if (party != null)
            foreach (var g in away!.Need<InteriorFightDB>().Fight!.Groups.Where(g => g.State.Id / 1000 == party.Number))
                groups.Add(ShipBoarding.WithVehicles(groups, g.State));
        if (groups.Count == 0)
            return null;
        Entity? goal = null;
        if (troops.NextEvent != null)
            ship.Manager.TryGetEntityById(troops.TargetId, out goal);
        string doing = troops.NextEvent is { } there ? $"on their way to board {(goal is { IsValid: true } ? goal.GetName(factionId) : "a ship that is gone")}, there at {there:yyyy-MM-dd HH:mm}"
            : party == null ? "aboard" : party.Side == 0 ? "fighting inside " + away!.GetName(factionId) : "defending the ship";
        var targets = ship.Manager.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.IsValid && s != ship && s.HasDataBlob<PositionDB>() && GroundArmies.Hostile(_game, ship.FactionOwnerID, s.FactionOwnerID)
                && ship.Manager.IsEntityVisibleToFaction(s, ship.FactionOwnerID))
            .Select(s => (Ship: s, Km: ShipBoarding.DistanceKm(ship, s))).OrderBy(s => s.Km).ThenBy(s => s.Ship.Id).Take(MostBoardingTargets)
            .Select(s => new GroundBoardingTargetView(s.Ship.Id, s.Ship.GetName(factionId), s.Km, ShipBoarding.Refusal(ship, s.Ship) ?? "")).ToList();
        var below = Planetfall.BodyBelow(ship, out string noLanding);
        bool lands = _game.GroundCombat.Rules.Planetfall != null;
        return new GroundTroopShipView(ship.Id, ship.GetName(factionId), Counts(groups),
            groups.Sum(g => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out)), groups.Sum(g => g.Members.Sum(m => m.Count)), doing, troops.NextEvent != null ? troops.TargetId : away?.Id ?? -1, targets)
        {
            BodyId = below?.Id ?? -1, BodyName = below?.GetName(factionId) ?? "", NoLanding = noLanding, RoomKg = lands ? Planetfall.CapacityKg(ship) : 0, TakenKg = lands ? Planetfall.TakenKg(ship) : 0,
            Landings = below == null || troops.Groups.Count == 0 ? Array.Empty<GroundLandingView>() : Landings(ship, below, factionId),
        };
    }

    /// <summary>The colonies, battles and armies on a body that a faction knows of, as places for its troops to come down.</summary>
    List<GroundLandingView> Landings(Entity ship, Entity body, int factionId)
    {
        var at = ship.Manager.StarSysDateTime;
        var places = new List<(string Name, RoutePoint At)>();
        foreach (var colony in body.ColoniesOnBody().Where(c => c.IsValid).OrderByDescending(c => c.FactionOwnerID == ship.FactionOwnerID).ThenBy(c => c.Id))
            if (GroundArmies.SiteOf(colony) is { } site)
                places.Add((colony.GetName(factionId) + (GroundArmies.Hostile(_game, ship.FactionOwnerID, colony.FactionOwnerID) ? " (hostile)" : ""), site));
        foreach (var battle in body.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Where(b => b.IsValid && BodyOf(b) == body).OrderBy(b => b.Id))
            if (battle.TryGetDataBlob<GroundBattleDB>(out var fought) && !fought.Battle.Over && GroundArmies.SideOf(_game, fought, ship.FactionOwnerID) != null)
                places.Add((battle.GetName(factionId), fought.Site));
        foreach (var entity in body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == ship.FactionOwnerID && BodyOf(a) == body).OrderBy(a => a.Id))
            if (entity.TryGetDataBlob<ArmyDB>(out var army) && army is { BattleId: < 0, AssaultId: < 0 })
                places.Add(("with " + entity.GetName(factionId), army.PlaceAt(at, _game.GroundCombat.Rules.Battle!, RadiusM(body))));
        return places.Select(p => new GroundLandingView(p.Name, p.At.LatitudeDeg, p.At.LongitudeDeg, Planetfall.Refusal(ship, PlanetfallKind.Land, p.At) ?? "", Planetfall.Refusal(ship, PlanetfallKind.Drop, p.At) ?? "",
            Planetfall.LossChance(body, ship.FactionOwnerID, p.At, at))).ToList();
    }

    /// <summary>The groups of an army that fights inside a colony, as they are now; null for any other.</summary>
    List<GroupState>? InAssault(StarSystem system, int armyId, ArmyDB army)
    {
        if (army.AssaultId < 0 || !system.TryGetEntityById(army.AssaultId, out var colony) || !colony.TryGetDataBlob<InteriorFightDB>(out var db) || db.Fight is not { } fight
            || db.Parties.FirstOrDefault(p => p.ArmyId == armyId) is not { } party)
            return null;
        var inside = fight.Groups.Where(g => g.State.Id / 1000 == party.Number).ToDictionary(g => g.State.Id % 1000, g => g.State);
        return army.Groups.Select(g => !inside.TryGetValue(g.Id, out var now) ? g : ColonyAssaults.Parked(g, _game.GroundCombat.Runner) is { } parked ? ColonyAssaults.Rejoined(parked, now) : now).ToList();
    }

    static IEnumerable<Entity> Fleets(Entity holder) => holder.TryGetDataBlob<FleetDB>(out var tree)
        ? tree.Children.ToArray().Where(c => c.IsValid && c.HasDataBlob<FleetDB>()).SelectMany(c => Fleets(c).Prepend(c)) : Array.Empty<Entity>();

    static IEnumerable<Entity> Ships(Entity fleet) => fleet.TryGetDataBlob<FleetDB>(out var tree)
        ? tree.Children.ToArray().Where(c => c.IsValid).SelectMany(Ships) : new[] { fleet };

    GroundBattleView BattleOf(Entity entity, GroundBattleDB fought, Entity body, int factionId, string systemId)
    {
        var battle = fought.Battle;
        var rules = _game.GroundCombat.Rules.Battle!;
        var clashes = battle.Reports.ToArray().Select((r, i) => new GroundClashSummary(i, battle.Opened(i, rules), BattleLog.Summary(r, _game.StartingGameData))).ToList();
        string state = battle.Over ? battle.Winner is { } winner ? $"Over: {battle.SideNames[winner]} holds the field" : "Over: nobody holds the field"
            : battle.WindowOpen ? $"Clash {battle.ClashIndex + 1} is being fought until {battle.WindowCloses(_game.GroundCombat.Runner):yyyy-MM-dd HH:mm}"
            : $"Clash {battle.ClashIndex + 1} begins on {battle.WindowOpens:yyyy-MM-dd HH:mm}";
        var supporters = entity.Manager.GetAllEntitiesWithDataBlob<BattleSupportDB>()
            .Where(s => s.IsValid && s.FactionOwnerID == factionId && s.TryGetDataBlob<BattleSupportDB>(out var support) && support.BattleId == entity.Id).Select(s => s.GetName(factionId)).ToList();
        return new GroundBattleView(entity.Id, entity.GetName(factionId), systemId, body.Id, body.GetName(factionId), battle.SideNames.ToArray(), GroundArmies.SideOf(_game, fought, factionId),
            battle.Over, state, battle.WindowOpen, battle.Over ? null : fought.NextEvent, clashes, battle.Notes.ToArray().Select(n => $"{n.At:yyyy-MM-dd HH:mm}  {n.Text}").ToList(), supporters) { Type = TypeOf(battle) };
    }

    static GroundBattleTypeView TypeOf(GroundBattle battle)
        => BattleTypes.Of(battle.Type) is var kind ? new(kind.Type, kind.Name, kind.Goal, kind.HasObjective) : GroundBattleTypeView.Unknown;

    /// <summary>The battle, when this faction has a side in it and the clash has been fought; else null with the reason.</summary>
    GroundBattleDB? Fought(int factionId, int battleId, int clash, out string reason)
    {
        reason = "";
        if (!_game.GlobalManager.TryGetGlobalEntityById(battleId, out var entity) || !entity.TryGetDataBlob<GroundBattleDB>(out var fought)
            || !SeesAll(factionId) && GroundArmies.SideOf(_game, fought, factionId) == null)
            reason = "There is no such battle, or it is forgotten.";
        else if (clash < 0 || clash >= fought.Battle.Reports.Count)
            reason = "That clash has not been fought yet.";
        else
            return fought;
        return null;
    }

    /// <summary>By what most of its members are.</summary>
    static GroundAfloat AfloatOf(IEnumerable<GroupMembers> members, ClashRunner runner)
    {
        var most = runner.PieceOf(members.MaxBy(m => m.Count)!.DesignId);
        return !most.OnWater ? GroundAfloat.No : most.Mobility switch { Blueprints.GroundMobility.Boat => GroundAfloat.Vessel, Blueprints.GroundMobility.Hover => GroundAfloat.Hovercraft, _ => GroundAfloat.Swims };
    }

    static GroundUnitKind KindOf(IReadOnlyCollection<GroupMembers> members, ClashRunner runner)
    {
        var most = runner.PieceOf(members.GroupBy(m => m.DesignId).OrderByDescending(m => m.Sum(x => x.Count)).ThenBy(m => m.Key, StringComparer.Ordinal).First().Key);
        return most.Burrows ? GroundUnitKind.Sandworm : most.Supports ? GroundUnitKind.Supply : most.IsAntiAir ? GroundUnitKind.AntiAir : ClashState.IsArtillery(members.Select(m => (runner.PieceOf(m.DesignId), m.Count))) ? GroundUnitKind.Artillery : most.IsPerson ? GroundPowerArmour.Is(runner.Data.GroundDesigns[most.Id], runner.Data) ? GroundUnitKind.PowerArmour : GroundUnitKind.Infantry
            : most.Seats > 0 ? most.Weapons.Count == 0 ? GroundUnitKind.TroopTruck : GroundUnitKind.Carrier : most.Weapons.Count == 0 ? GroundUnitKind.Supply
            : most.Driven ? GroundUnitKind.Armour : GroundUnitKind.AntiTank;
    }

    public GroundClashView Clash(int factionId, int battleId, int clash)
    {
        if (Fought(factionId, battleId, clash, out string reason) is not { } fought)
            return GroundClashView.None(battleId, clash, reason);
        var battle = fought.Battle;
        var report = battle.Reports[clash];
        var runner = _game.GroundCombat.Runner;
        var data = runner.Data;
        var names = ClashLog.Names(report, data);
        var frames = ClashPlayback.Frames(report, runner.Clash.Beats);
        var places = frames[0].Select((g, i) => (g.State.Id, i)).ToDictionary(g => g.Id, g => g.i);
        string Condition(GroupMembers m) => m.Condition == GroundCondition.NoEffect ? "fit" : ClashLog.Words(m.Condition, m.DesignId, data);
        string Ammo(string what) => what == ClashRunner.Supplies ? "supply points" : what == ClashRunner.Fuel ? "kg of fuel" : what == ClashRunner.CargoFuel ? "kg of fuel for others" : what == ClashRunner.Rations ? "kg of rations" : data.GroundRounds[what].Name;
        var motions = ClashPlayback.Motions(frames);
        // Those who were in it, each with the edge it came over.
        var armies = battle.Armies.Where(a => places.Keys.Any(id => id / 1000 == a.Number)).ToList();
        var homes = armies.Select(a => (a.Side, a.Name, At: battle.HomeOf(a, runner.Clash))).Select(h => new GroundHomeView(h.Side, h.Name, h.At.X, h.At.Y)).ToList();
        static int Fit(PlaybackGroup g) => g.State.Members.Sum(m => m.Count) - g.State.CountWithAny(GroundCondition.Out);
        GroundGroupFrame Frame(PlaybackGroup g, IReadOnlyList<PlaybackGroup> all) => new(g.State.PositionM.X, g.State.PositionM.Y, g.State.FacingDeg, g.OnMap, g.Spotted, g.State.Withdrawn,
            Fit(g), g.State.Suppression, g.State.Morale, g.State.DugIn, g.State.Mood.ToString().ToLowerInvariant(),
            g.State.Surrendered ? "has surrendered" : g.Buried ? "goes under the sand" : g.RidesIn < 0 ? Doing(g.State.Action, g.Drill) : "rides in " + names[g.RidesIn], g.State.Members.Select(m => new GroundCountView($"{data.GroundDesigns[m.DesignId].Name}, {Condition(m)}", m.Count)).ToList(),
            g.State.Ammo.Select(a => new GroundCountView(Ammo(a.Key), a.Value)).ToList())
            { FoundAt = g.FoundAt, RidesIn = g.RidesIn < 0 ? -1 : places[g.RidesIn], Surrendered = g.State.Surrendered, Buried = g.Buried, Passengers = all.Where(o => o.RidesIn == g.State.Id).Sum(Fit) };

        var events = report.Events;
        GroundLogHit Hit(int index)
        {
            var hit = (MemberHit)events[index];
            return new GroundLogHit(index, $"{data.GroundDesigns[hit.DesignId].Name}: {ClashLog.Words(hit.After & ~hit.Before, hit.DesignId, data)}", hit.After != hit.Before, hit.Shot is { Shot: >= 0 });
        }
        var ground = battle.Terrain;
        var (air, sorties) = SortiesOf(report, places);
        var armyNames = battle.Armies.ToDictionary(a => a.Number, a => a.Name);
        var laidDown = battle.Armies.Where(a => a.LaidDownArms).Select(a => a.Number).ToHashSet();
        return new GroundClashView(battleId, clash, battle.Opened(clash, runner.Rules.Battle!), report.BeatMinutes, battle.SideNames.ToArray(), report.Coarse,
            new GroundMapView(ground.Columns, ground.Rows, ground.CellM, (float[])ground.HeightM.Clone(), (float[])ground.Cover.Clone(), (Pulsar4X.Api.Surfaces.SurfaceKind[])ground.Ground.Clone(),
                (float[])ground.Trench.Clone(), (int[])ground.Wrecks.Clone(), (int[])ground.Craters.Clone()) { Ways = (GroundWay[])ground.Ways.Clone(), WaterDepthM = (float[])ground.WaterDepthM.Clone() },
            report.ObjectiveM.X, report.ObjectiveM.Y, runner.Clash.ObjectiveRadiusM, runner.Clash.SuppressedAt, runner.Clash.PinnedAt, runner.Clash.DugInArcDeg,
            frames[0].Select(g => new GroundGroupView(g.State.Id, names[g.State.Id], data.GroundGroups[g.State.GroupDesignId].Name, g.Side, KindOf(g.State.Members, runner), g.State.Members.Sum(m => m.Count))
                { Home = armies.FindIndex(a => a.Number == g.State.Id / 1000), Observer = g.State.Members.Any(m => runner.PieceOf(m.DesignId).Observer), Seats = GroundTransports.SeatsOf(g.State, data),
                    Afloat = AfloatOf(g.State.Members, runner), DraftM = g.State.Members.Max(m => runner.PieceOf(m.DesignId).DraftM),
                    Beast = BeastOf(g.State, runner, report) }).ToList(),
            frames.Select((f, n) => (IReadOnlyList<GroundGroupFrame>)f.Select((g, i) => Frame(g, f) with { Motion = n == 0 ? GroundMotion.None : motions[n - 1][i] }).ToList()).ToList(),
            events.OfType<GroupFired>().Select(f => new GroundFireView(f.Beat, places[f.GroupId], places[f.TargetId], f.Rounds, f.Hits) { BeamShare = f.BeamShare, FromAbove = f.Aspect == GroundAspect.Roof }).ToList(),
            events.OfType<StrikeLanded>().Select(s => new GroundStrikeView(s.Beat, s.Landing.AtM.X, s.Landing.AtM.Y, s.Landing.LethalRadiusM, s.Landing.SuppressionRadiusM)
                { Observer = OnGround(s.Landing.ObserverId, places), AirObserver = InAir(s.Landing.ObserverId, report), Profile = s.Landing.Profile }).ToList(),
            ClashLog.Lines(report, data).Select(l => new GroundLogLine(l.Beat, l.GroupId < 0 ? -1 : places[l.GroupId], events[l.Event] switch { GroupFired f => places[f.TargetId], GroupShelled s => places[s.TargetId], SortieAttacked s => places[s.TargetId], GroupSurfaced s => places[s.TargetId], GroupEngulfed s => places[s.TargetId], _ => -1 }, l.Text, l.Hits.Select(Hit).ToList())).ToList(), "")
        {
            Type = TypeOf(battle), Homes = homes, Air = air, Sorties = sorties,
            Report = AfterActionReport.OfBattle(new[] { report }, battle.SideNames, armyNames, data, battle.Winner, clash == battle.Reports.Count - 1 ? laidDown : null),
            BattleReport = AfterActionReport.OfBattle(battle.Reports.ToArray(), battle.SideNames, armyNames, data, battle.Winner, laidDown),
            Breaches = BreachesOf(report, places),
            Smoke = events.OfType<SmokeOnField>().Select(s => new GroundSmokeView(s.Beat, s.Cells, s.Levels) { BlocksThermal = s.BlocksThermal }).ToList(),
            Shelling = events.OfType<GroupShelled>().Select(s => new GroundShellingView(s.Beat, places[s.GroupId], places[s.TargetId], s.Rounds, s.Hits, OnGround(s.ObserverId, places),
                s.LandedM.Select(p => (p.X, p.Y)).ToList(), s.LethalRadiusM, s.SuppressionRadiusM) { AirObserver = InAir(s.ObserverId, report) }).ToList(),
        };
    }

    /// <summary>The body of a sandworm, a ring for each of its segments; null for everything else.</summary>
    static GroundBeastView? BeastOf(GroupState g, ClashRunner runner, ClashReport report)
    {
        var design = g.Members.Select(m => m.DesignId).FirstOrDefault(d => runner.PieceOf(d).Burrows);
        if (design == null)
            return null;
        var shape = GroundSceneBuilder.Unhashed(runner.Data.GroundDesigns[design], runner.Data).Scene.Hull!.Stations;
        double front = shape[^1].XM;
        return new GroundBeastView(front - shape[0].XM, runner.Data.GroundDesigns[design].PartsIn(runner.Data).Count(p => p.Kind == Blueprints.GroundComponentKind.RunningGear),
            shape.Reverse().Select(s => new GroundGirthView(front - s.XM, (s.HalfWidthM + s.HalfHeightM) / 2)).ToList()) { Way = WayOf(g.Id, report) };
    }

    /// <summary>The way of a sandworm. In a step in which it comes up, it got there by then.</summary>
    static List<(double At, double XM, double YM)> WayOf(int groupId, ClashReport report)
    {
        var way = new List<(double, double, double)>();
        foreach (var moved in report.Events.OfType<GroupMoved>())
            if (moved.GroupId == groupId && moved.Way is { } points)
            {
                double from = points[0].At, to = points[^1].At;
                var up = report.Events.OfType<GroupSurfaced>().FirstOrDefault(u => u.GroupId == groupId && u.Beat == moved.Beat && u.At > from && u.At < to);
                double share = up == null ? 1 : (up.At - from) / (to - from);
                way.AddRange(points.Select(p => (moved.Beat + from + (p.At - from) * share, p.PlaceM.X, p.PlaceM.Y)));
            }
        return way;
    }

    /// <summary>When each sandworm was on top of the sand, in beats from the start of the clash.</summary>
    static List<GroundBreachView> BreachesOf(ClashReport report, IReadOnlyDictionary<int, int> places)
    {
        var breaches = new List<GroundBreachView>();
        for (int i = 0; i < report.Events.Count; i++)
            if (report.Events[i] is GroupSurfaced up)
            {
                var down = report.Events.Skip(i + 1).OfType<GroupDived>().FirstOrDefault(d => d.GroupId == up.GroupId);
                breaches.Add(new GroundBreachView(places[up.GroupId], places[up.TargetId], up.Beat + up.At, down == null ? double.PositiveInfinity : down.Beat + down.At, up.AtM.X, up.AtM.Y,
                    report.Events.Skip(i + 1).TakeWhile(e => e.Beat == up.Beat).OfType<GroupEngulfed>().Where(e => e.GroupId == up.GroupId).Sum(e => e.Swallowed + e.Crushed)));
            }
        return breaches;
    }

    static string Doing(GroupAction action, GroupDrill drill) => drill switch
    {
        GroupDrill.Firefight => "fights to win the firefight",
        GroupDrill.Assault when action is GroupAction.Advance or GroupAction.Flank => "assaults",
        GroupDrill.BreakOff => "breaks off",
        GroupDrill.Reorganise => "reorganises",
        _ => Doing(action),
    };

    static string Doing(GroupAction action) => action switch
    {
        GroupAction.Advance => "advances",
        GroupAction.Flank => "marches round the flank",
        GroupAction.DigIn => "holds and digs in",
        GroupAction.Withdraw => "falls back",
        GroupAction.Resupply => "hands out supplies",
        GroupAction.Rout => "runs",
        GroupAction.FetchSupplies => "falls back to resupply",
        GroupAction.GoToSupplies => "goes to a truck for ammunition",
        GroupAction.Refill => "goes back to be refilled",
        GroupAction.SeekRock => "runs for the rock",
        GroupAction.HoldBack => "holds back behind the line",
        GroupAction.FallBack => "falls back out of the enemy's reach",
        GroupAction.MoveUp => "moves up behind the line",
        _ => "holds",
    };

    public GroundHitView Hit(int factionId, int battleId, int clash, int hitEvent)
    {
        if (Fought(factionId, battleId, clash, out string reason) is not { } fought)
            return GroundHitView.None(battleId, clash, hitEvent, reason);
        var report = fought.Battle.Reports[clash];
        if (hitEvent < 0 || hitEvent >= report.Events.Count || report.Events[hitEvent] is not MemberHit hit)
            return GroundHitView.None(battleId, clash, hitEvent, "There is no such hit in this clash.");
        if (_game.GroundCombat.ReplayHit(fought, clash, hitEvent, out reason) is not var (shot, record))
            return GroundHitView.None(battleId, clash, hitEvent, reason);

        var runner = _game.GroundCombat.Runner;
        var data = runner.Data;
        var names = ClashLog.Names(report, data);
        // A missile from orbit was fired by no group, and an air group is not on the field.
        var flight = ClashAir.IsAir(hit.ByGroupId) ? report.Air.First(a => a.Id == -hit.ByGroupId) : null;
        var fire = hit.ByGroupId < 0 ? null : (GroupFired)report.Events[ClashLog.Lines(report, data).First(l => l.Hits.Contains(hitEvent)).Event];
        var design = data.GroundDesigns[hit.DesignId];
        bool fragment = hit.Shot!.RoundId != hit.RoundId;
        var shooter = flight?.Start ?? report.Sides.SelectMany(s => s.Start).FirstOrDefault(g => g.Id == hit.ByGroupId);
        // The log says which group fired which round; in it, those who have a gun for that round.
        string weapon = shooter == null ? report.Events.Take(hitEvent).OfType<StrikeLanded>().Last().Landing.What : string.Join(" or ", shooter.Members.Select(m => m.DesignId).Distinct().SelectMany(d => runner.PieceOf(d).Weapons.Where(w => w.Shells.Any(s => s.Round.UniqueID == hit.RoundId))
            .Select(w => $"{w.Gun.Name} of {data.GroundDesigns[d].Name}")));
        string from = hit.Shot.Aspect switch { GroundAspect.Front => "from the front", GroundAspect.Side => "from the side", GroundAspect.Roof => "from above", _ => "from behind" }
            + (hit.Shot.Exposure == GroundExposure.HullDown ? ", only its upper part showing" : "");
        string Words(GroundCondition c) => ClashLog.Words(c, hit.DesignId, data);
        string Condition(GroundCondition c) => c == GroundCondition.NoEffect ? "fit" : Words(c);
        return new GroundHitView(battleId, clash, hitEvent, record.GameTime, flight != null ? flight.Name : shooter == null ? report.Sides[-1 - hit.ByGroupId].Name : names[hit.ByGroupId], weapon, design.Name, names[hit.GroupId],
            data.GroundRounds[hit.Shot.RoundId].Name, fire?.RangeM ?? 0, from, shot.BearingDeg, shot.ElevationDeg, fragment || fire == null ? shot.SpeedMs : fire.ImpactSpeedMs, shot.SpeedMs, shot.Seed, shot.Result.EngineId,
            Words(hit.Shot.Effect), Words(shot.Effect), shot.Effect == hit.Shot.Effect, Condition(hit.Before), Condition(hit.After),
            record.Slots.Where(s => s.HealthAfter < s.HealthBefore).Select(s => new GroundPartView(s.Name, s.HealthAfter, s.Destroyed)).ToList(), record.Sequence, record.TargetId, "")
            { BeamJ = (shot.Shot as BeamHit)?.EnergyJ ?? 0, FromAir = flight != null, FromOrbit = shooter == null };
    }

    static GroundMover MoverOf(Blueprints.GroundComponentBlueprint c) => c.Lift switch
    {
        Blueprints.GroundLiftKind.Wings => GroundMover.Wings,
        Blueprints.GroundLiftKind.Rotors => GroundMover.Rotors,
        Blueprints.GroundLiftKind.FanPods => GroundMover.FanPods,
        Blueprints.GroundLiftKind.FlappingWings => GroundMover.FlappingWings,
        Blueprints.GroundLiftKind.Thrusters => GroundMover.Thrusters,
        _ => c.Propulsion switch
        {
            Blueprints.GroundPropulsionKind.Propeller => GroundMover.Propeller,
            Blueprints.GroundPropulsionKind.JetExhaust => GroundMover.JetExhaust,
            Blueprints.GroundPropulsionKind.ThrustFan => GroundMover.ThrustFans,
            Blueprints.GroundPropulsionKind.SwimDrive => GroundMover.SwimDrive,
            _ => c.Kind != Blueprints.GroundComponentKind.RunningGear ? GroundMover.None : c.Legs > 0 ? GroundMover.Legs
                : GroundFloating.IsBoat(new[] { c }) ? GroundMover.Boat : GroundFloating.Hovers(new[] { c }) ? GroundMover.HoverSkirt : GroundMover.None,
        },
    };
}

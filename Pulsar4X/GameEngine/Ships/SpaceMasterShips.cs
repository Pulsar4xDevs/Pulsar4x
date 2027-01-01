using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.People;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Technology;
using Pulsar4X.Extensions;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships;

/// <summary>Where a space master spawns or moves a ship (<see cref="SpaceMasterShips"/>).</summary>
public enum SpawnPlacementKind
{
    /// <summary>An orbit round <see cref="ShipPlacement.ReferenceId"/>: periapsis and apoapsis altitudes above its surface, inclination, direction.</summary>
    Orbit,
    /// <summary>A position and velocity relative to <see cref="ShipPlacement.ReferenceId"/> (a spot clicked on the map).</summary>
    PositionVelocity,
    /// <summary>Lagrange point L1–L5 of the body <see cref="ShipPlacement.ReferenceId"/> and the body it orbits.</summary>
    Lagrange,
    /// <summary>At the jump point <see cref="ShipPlacement.ReferenceId"/>.</summary>
    JumpPoint,
}

/// <summary>The tech levels a spawned ship's design is rebuilt at (<see cref="SpaceMasterShips.DesignAtTech"/>).</summary>
public enum SpawnTechPreset
{
    SameAsOwner,
    Maximum,
}

/// <summary>A placement for a spawned or moved ship. The reference entity must be in the ship's system.</summary>
public class ShipPlacement
{
    public SpawnPlacementKind Kind;
    public int ReferenceId;
    public double PeriapsisAltitude_m;
    public double ApoapsisAltitude_m;
    public double Inclination_deg;
    public bool Retrograde;
    public Vector3 Position_m;
    public Vector3 Velocity_m;
    public int LagrangePoint;

    public static ShipPlacement Orbit(Entity body, double periapsisAltitude_m, double apoapsisAltitude_m, double inclination_deg = 0, bool retrograde = false)
        => new() { Kind = SpawnPlacementKind.Orbit, ReferenceId = body.Id, PeriapsisAltitude_m = periapsisAltitude_m, ApoapsisAltitude_m = apoapsisAltitude_m, Inclination_deg = inclination_deg, Retrograde = retrograde };

    public static ShipPlacement Circular(Entity body, double altitude_m, double inclination_deg = 0, bool retrograde = false)
        => Orbit(body, altitude_m, altitude_m, inclination_deg, retrograde);

    public static ShipPlacement At(Entity parent, Vector3 position_m, Vector3 velocity_m)
        => new() { Kind = SpawnPlacementKind.PositionVelocity, ReferenceId = parent.Id, Position_m = position_m, Velocity_m = velocity_m };

    public static ShipPlacement Lagrange(Entity body, int point)
        => new() { Kind = SpawnPlacementKind.Lagrange, ReferenceId = body.Id, LagrangePoint = point };

    public static ShipPlacement AtJumpPoint(Entity jumpPoint)
        => new() { Kind = SpawnPlacementKind.JumpPoint, ReferenceId = jumpPoint.Id };
}

/// <summary>What a space master changes on a ship. A null field is left as it is.</summary>
public class ShipEdit
{
    /// <summary>Each fuel the ship burns, as a fraction of the room it has for it (0..1).</summary>
    public double? FuelFraction;
    public int? CrewAboard;
    /// <summary>Every component's health (1 = repaired, 0 = destroyed).</summary>
    public float? ComponentHealth;
    /// <summary>Every hull armour plate's health (1 closes every hole, as a shipyard refit does; 0 leaves every plate open).</summary>
    public float? ArmorHealth;
    /// <summary>An officer of the owner to captain the ship, or -1 to leave the chair empty. The owner's captain rules apply.</summary>
    public int? CaptainId;
    /// <summary>Commission a new navy captain for the owner (as scenario ships get theirs) and seat them.</summary>
    public bool NewCaptain;
    public int? OwnerFactionId;
    public string? Name;
    /// <summary>Cargo, fuel or ordnance id → units aboard after the edit (as many as fit). Ids the owner does not know are skipped.</summary>
    public Dictionary<string, long>? CargoUnits;
    /// <summary>A fleet of the (new) owner to put the ship in.</summary>
    public int? FleetId;
    public ShipPlacement? MoveTo;
    /// <summary>What was done (and what was refused, such as a captain), filled in when the edit runs.</summary>
    public string Result = "";
}

/// <summary>
/// Space master ship commands: spawn a ship of any design for any faction anywhere in a system, and edit any ship.
/// They go through <see cref="Game.OrderHandler"/> like other orders; <see cref="EntityAction.IsValidCommand"/> refuses
/// any token that is not the space master's (<see cref="AccessControl.IsSpaceMaster"/>). Each one done writes a
/// <see cref="EventType.SpaceMasterAction"/> event, which the space master's log keeps.
/// </summary>
public static class SpaceMasterShips
{
    /// <summary>Spawns a ship of <paramref name="design"/> for <paramref name="ownerFactionId"/>. Null when refused.</summary>
    public static Entity? Spawn(Game game, AuthenticationToken token, ShipDesign design, int ownerFactionId, ShipPlacement placement, string? name = null)
    {
        return Spawn(game, new SpaceMasterSpawnShipOrder(token, design, null, SpawnTechPreset.SameAsOwner, null, ownerFactionId, placement, name));
    }

    /// <summary>
    /// Spawns a ship of the spawn list's design <paramref name="designKey"/> (<see cref="SpaceMasterDesigns.Catalog"/>) for
    /// <paramref name="ownerFactionId"/> at the tech levels picked. The owner's research is not asked for: any design at any
    /// tech level spawns, as <see cref="SpaceMasterDesigns.Build"/> makes it. Null when refused.
    /// </summary>
    public static Entity? Spawn(Game game, AuthenticationToken token, string designKey, int ownerFactionId, SpawnTechPreset preset,
        IReadOnlyDictionary<string, int>? levels, ShipPlacement placement, string? name = null)
        => Spawn(game, new SpaceMasterSpawnShipOrder(token, null, designKey, preset, levels, ownerFactionId, placement, name));

    static Entity? Spawn(Game game, SpaceMasterSpawnShipOrder order)
    {
        var placement = order.Placement;
        if (!game.GlobalManager.TryGetGlobalEntityById(placement.ReferenceId, out var reference))
            return null;
        order.EntityCommandingGuid = reference.Id;
        order.RequestingFactionGuid = game.GameMasterFaction.Id;
        order.CreatedDate = reference.StarSysDateTime;
        return game.OrderHandler.HandleOrder(order) ? order.Spawned : null;
    }

    /// <summary>Applies <paramref name="edit"/> to <paramref name="ship"/>. False when refused.</summary>
    public static bool Edit(Game game, AuthenticationToken token, Entity ship, ShipEdit edit)
    {
        var order = new SpaceMasterEditShipOrder(token, edit)
        {
            EntityCommandingGuid = ship.Id,
            RequestingFactionGuid = game.GameMasterFaction.Id,
            CreatedDate = ship.StarSysDateTime,
        };
        return game.OrderHandler.HandleOrder(order);
    }

    /// <summary>
    /// A copy of <paramref name="design"/> with every component rebuilt from its template and inputs at other tech levels:
    /// the owner's levels, or every tech at its maximum (<paramref name="preset"/>), then <paramref name="levels"/> (tech id →
    /// level) on top. The owner's techs and designs are not touched: the levels live in a copy of its data, and the new
    /// component and ship designs belong to the space master's faction. A component whose template is unknown is kept as it is.
    /// </summary>
    public static ShipDesign DesignAtTech(Game game, ShipDesign design, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels = null)
    {
        if (!game.Factions[ownerFactionId].TryGetDataBlob<FactionTechDB>(out var ownerTech)) throw new KeyNotFoundException(nameof(FactionTechDB));
        if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var sm)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var data = TechData(game, ownerFactionId, preset, levels);

        var components = new List<(ComponentDesign design, int count)>();
        foreach (var (part, count) in design.Components)
        {
            var template = data.ComponentTemplates.TryGetValue(part.TemplateID, out var open) ? open
                : data.LockedComponentTemplates.TryGetValue(part.TemplateID, out var locked) ? locked
                : game.StartingGameData.ComponentTemplates.GetValueOrDefault(part.TemplateID);
            if (template == null)
            {
                components.Add((part, count));
                continue;
            }
            var inputs = new List<DesignerInput>(part.TemplatePropertyValues.Count);
            foreach (var (propName, _, propValue) in part.TemplatePropertyValues)
            {
                inputs.Add(propValue switch
                {
                    int i => new DesignerInput(propName, NumericValue: i),
                    float f => new DesignerInput(propName, NumericValue: f),
                    double d => new DesignerInput(propName, NumericValue: d),
                    _ => new DesignerInput(propName, StringValue: propValue?.ToString() ?? ""),
                });
            }
            var designer = DesignerInputs.Build(data, ownerTech, template, inputs);
            designer.Name = part.Name;
            components.Add((designer.CreateDesign(game.GameMasterFaction), count));
        }
        return new ShipDesign(sm, design.Name + " (SM)", components, design.Armor, station: design.Station, armorTopBottom: design.ArmorTopBottom);
    }

    /// <summary>A copy of the owner's data with its techs at <paramref name="preset"/> and then <paramref name="levels"/>; the owner's own data is not touched.</summary>
    internal static FactionDataStore TechData(Game game, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels)
    {
        if (!game.Factions[ownerFactionId].TryGetDataBlob<FactionInfoDB>(out var owner)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = new FactionDataStore(owner.Data);
        if (preset == SpawnTechPreset.Maximum)
        {
            foreach (var tech in data.Techs.Values.Concat(data.LockedTechs.Values).ToList())
                data.Techs[tech.UniqueID] = TechAt(tech, tech.MaxLevel);
        }
        if (levels != null)
        {
            foreach (var (id, level) in levels)
            {
                var tech = data.Techs.TryGetValue(id, out var open) ? open : data.LockedTechs.TryGetValue(id, out var locked) ? locked : null;
                if (tech != null)
                    data.Techs[id] = TechAt(tech, Math.Clamp(level, 0, tech.MaxLevel));
            }
        }
        return data;
    }

    static Tech TechAt(Tech tech, int level) => new(tech) { Level = level, Design = tech.Design, Faction = tech.Faction };

    /// <summary>For the map's preview: the body a ship placed by <paramref name="placement"/> would orbit, the orbit, and where on it the ship starts (from that body).</summary>
    public static (Entity parent, KeplerElements elements, Vector3 position_m) PreviewOrbit(Game game, ShipPlacement placement, double mass_kg, DateTime at)
    {
        var (orbit, parent) = OrbitFor(game, placement, mass_kg, at);
        return (parent, orbit.GetElements(), OrbitMath.GetPosition(orbit, at));
    }

    /// <summary>The orbit <paramref name="placement"/> gives a body of <paramref name="mass_kg"/> at <paramref name="at"/>, and its parent.</summary>
    internal static (OrbitDB orbit, Entity parent) OrbitFor(Game game, ShipPlacement placement, double mass_kg, DateTime at)
    {
        if (!game.GlobalManager.TryGetGlobalEntityById(placement.ReferenceId, out var reference))
            throw new ArgumentException("The placement's reference entity is missing.");

        switch (placement.Kind)
        {
            case SpawnPlacementKind.Orbit:
            {
                if (!reference.TryGetDataBlob<MassVolumeDB>(out var body)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                double pe = body.RadiusInM + Math.Min(placement.PeriapsisAltitude_m, placement.ApoapsisAltitude_m);
                double ap = body.RadiusInM + Math.Max(placement.PeriapsisAltitude_m, placement.ApoapsisAltitude_m);
                double a = (pe + ap) / 2;
                double sgp = GeneralMath.StandardGravitationalParameter(mass_kg + body.MassDry);
                double speed = Math.Sqrt(sgp * (2 / pe - 1 / a));
                double inc = placement.Inclination_deg * Math.PI / 180;
                double sign = placement.Retrograde ? -1 : 1;
                var position = new Vector3(pe, 0, 0);
                var velocity = new Vector3(0, sign * speed * Math.Cos(inc), speed * Math.Sin(inc));
                return (OrbitDB.FromVector(reference, mass_kg, body.MassDry, position, velocity, at), reference);
            }
            case SpawnPlacementKind.PositionVelocity:
            {
                if (!reference.TryGetDataBlob<MassVolumeDB>(out var body)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                return (OrbitDB.FromVector(reference, mass_kg, body.MassDry, placement.Position_m, placement.Velocity_m, at), reference);
            }
            case SpawnPlacementKind.Lagrange:
            {
                if (placement.LagrangePoint < 1 || placement.LagrangePoint > 5) throw new ArgumentException("A Lagrange point is 1 to 5.");
                if (!reference.TryGetDataBlob<OrbitDB>(out var bodyOrbit) || bodyOrbit.Parent == null)
                    throw new ArgumentException("A Lagrange point needs a body that orbits another.");
                var parent = bodyOrbit.Parent;
                if (!reference.TryGetDataBlob<MassVolumeDB>(out var body)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var (position, velocity) = LagrangeState(OrbitMath.GetPosition(bodyOrbit, at), bodyOrbit.InstantaneousOrbitalVelocityVector_m(at),
                    body.MassDry / parentMass.MassDry, placement.LagrangePoint);
                return (OrbitDB.FromVector(parent, mass_kg, parentMass.MassDry, position, velocity, at), parent);
            }
            case SpawnPlacementKind.JumpPoint:
            {
                if (!reference.TryGetDataBlob<PositionDB>(out var jpPosition) || jpPosition.Parent == null)
                    throw new ArgumentException("The jump point has no parent to orbit.");
                var parent = jpPosition.Parent;
                if (!parent.TryGetDataBlob<PositionDB>(out var parentPosition)) throw new KeyNotFoundException(nameof(PositionDB));
                var relative = jpPosition.AbsolutePosition - parentPosition.AbsolutePosition;
                return (OrbitDB.FromPosition(parent, relative, mass_kg, at), parent);
            }
        }
        throw new ArgumentException("Unknown placement.");
    }

    /// <summary>
    /// Position and velocity of Lagrange point <paramref name="point"/> relative to the primary, from the secondary's
    /// <paramref name="r"/> and <paramref name="v"/> and mass ratio <paramref name="q"/> (secondary / primary). L1–L3 use the
    /// usual small-q series; L4 leads the secondary by 60°, L5 trails it. The point moves with the secondary's angular rate.
    /// </summary>
    internal static (Vector3 position, Vector3 velocity) LagrangeState(Vector3 r, Vector3 v, double q, int point)
    {
        double hill = Math.Cbrt(q / 3);
        switch (point)
        {
            case 1: return (r * (1 - hill), v * (1 - hill));
            case 2: return (r * (1 + hill), v * (1 + hill));
            case 3: return (r * -(1 + 5 * q / 12), v * -(1 + 5 * q / 12));
        }
        var h = Vector3.Cross(r, v);
        var axis = h / h.Length();
        double angle = (point == 4 ? 1 : -1) * Math.PI / 3;
        return (Rotate(r, axis, angle), Rotate(v, axis, angle));
    }

    // Rodrigues' rotation of x about the unit axis k.
    static Vector3 Rotate(Vector3 x, Vector3 k, double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return x * c + Vector3.Cross(k, x) * s + k * (Vector3.Dot(k, x) * (1 - c));
    }

    /// <summary>Moves a ship onto the orbit <paramref name="placement"/> gives, dropping any move it was making.</summary>
    internal static void Place(Entity ship, ShipPlacement placement, DateTime at)
    {
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var (orbit, parent) = OrbitFor(ship.Manager.Game, placement, mass.MassTotal, at);
        if (!ship.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        if (ship.HasDataBlob<NewtonMoveDB>())
            ship.RemoveDataBlob<NewtonMoveDB>();
        if (ship.HasDataBlob<WarpMovingDB>())
            ship.RemoveDataBlob<WarpMovingDB>();
        position.SetParent(parent);
        position.RelativePosition = OrbitMath.GetPosition(orbit, at);
        ship.SetDataBlob(orbit);
        OrbitProcessor.ProcessEntity(ship, at);
    }

    internal static void Report(Entity entity, DateTime at, string text)
    {
        var game = entity.Manager.Game;
        game.Events.Publish(Event.Create(EventType.SpaceMasterAction, at, text, game.GameMasterFaction.Id, entity.Manager.ManagerID, entity.Id));
    }
}

/// <summary>The space master's spawn order (<see cref="SpaceMasterShips.Spawn"/>). The commanding entity is the placement's reference.</summary>
public class SpaceMasterSpawnShipOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Name => "SM: spawn ship";
    public override string Details => _design?.Name ?? _designKey ?? "";

    // The token is checked when the order is handled and is never saved.
    [JsonIgnore] readonly AuthenticationToken _token;
    // A design given whole, or a key of the spawn list built when the order runs.
    readonly ShipDesign? _design;
    readonly string? _designKey;
    readonly SpawnTechPreset _preset;
    readonly IReadOnlyDictionary<string, int>? _levels;
    readonly int _ownerFactionId;
    readonly string? _name;
    [JsonIgnore] SpawnDesignEntry? _entry;

    internal ShipPlacement Placement { get; }

    /// <summary>The ship made, once the order has run.</summary>
    [JsonIgnore] public Entity? Spawned { get; private set; }

    internal SpaceMasterSpawnShipOrder(AuthenticationToken token, ShipDesign? design, string? designKey, SpawnTechPreset preset,
        IReadOnlyDictionary<string, int>? levels, int ownerFactionId, ShipPlacement placement, string? name)
    {
        _token = token;
        _design = design;
        _designKey = designKey;
        _preset = preset;
        _levels = levels;
        _ownerFactionId = ownerFactionId;
        Placement = placement;
        _name = name;
        UseActionLanes = false;
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!AccessControl.IsSpaceMaster(game, _token) || RequestingFactionGuid != game.GameMasterFaction.Id)
            return false;
        if (!game.Factions.ContainsKey(_ownerFactionId))
            return false;
        if (_design == null && (_designKey == null || (_entry = SpaceMasterDesigns.Find(game, _designKey)) == null))
            return false;
        return game.GlobalManager.TryGetGlobalEntityById(EntityCommandingGuid, out _entityCommanding);
    }

    internal override void Execute(DateTime atDateTime)
    {
        var game = _entityCommanding.Manager.Game;
        var design = _design ?? SpaceMasterDesigns.Build(game, _entry!, _ownerFactionId, _preset, _levels);
        var (orbit, parent) = SpaceMasterShips.OrbitFor(game, Placement, design.MassPerUnit, atDateTime);
        Spawned = ShipFactory.CreateShip(design, game.Factions[_ownerFactionId], orbit, parent, _name);
        if (Spawned.HasDataBlob<NewtonThrustAbilityDB>())
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(Spawned);
        SpaceMasterShips.Report(Spawned, atDateTime, $"Space master spawned {Spawned.GetDefaultName()} ({design.Name}) for {game.Factions[_ownerFactionId].GetDefaultName()}.");
        Succeed();
    }

    public override EntityAction Clone() => throw new NotSupportedException();
}

/// <summary>The space master's ship edit order (<see cref="SpaceMasterShips.Edit"/>). The commanding entity is the ship.</summary>
public class SpaceMasterEditShipOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Name => "SM: edit ship";
    public override string Details => "";

    [JsonIgnore] readonly AuthenticationToken _token;
    readonly ShipEdit _edit;

    internal SpaceMasterEditShipOrder(AuthenticationToken token, ShipEdit edit)
    {
        _token = token;
        _edit = edit;
        UseActionLanes = false;
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!AccessControl.IsSpaceMaster(game, _token) || RequestingFactionGuid != game.GameMasterFaction.Id)
            return false;
        if (_edit.OwnerFactionId is { } owner && !game.Factions.ContainsKey(owner))
            return false;
        return game.GlobalManager.TryGetGlobalEntityById(EntityCommandingGuid, out _entityCommanding)
               && _entityCommanding.HasDataBlob<ShipInfoDB>();
    }

    internal override void Execute(DateTime atDateTime)
    {
        var ship = _entityCommanding;
        var game = ship.Manager.Game;
        var done = new List<string>();

        if (_edit.ComponentHealth is { } health)
        {
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            foreach (var component in instances.AllComponents.Values)
                component.HealthPercent = Math.Clamp(health, 0f, 1f);
            ReCalcProcessor.ReCalcAbilities(ship);
            done.Add($"component health {health:P0}");
        }

        // Hull armour is kept apart from component health, as damaged plates (ShipArmorDamageDB).
        if (_edit.ArmorHealth is { } armor)
        {
            if (armor >= 1)
                ShipArmor.RestoreAllArmorPlates(ship);
            else
            {
                var plates = ShipSceneBuilder.Build(ship).Slices.SelectMany(s => s.Blocks).Where(b => b.Contents == BlockContents.Armor);
                foreach (var plate in plates)
                    ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, armor);
            }
            done.Add($"armour {Math.Clamp(armor, 0f, 1f):P0}");
        }

        if (_edit.CrewAboard is { } crew && ship.TryGetDataBlob<ShipCrewDB>(out var crewDB))
        {
            crewDB.Aboard = Math.Max(0, crew);
            done.Add($"crew {crewDB.Aboard}");
        }

        if (_edit.FuelFraction is { } fraction
            && ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
            && ship.TryGetDataBlob<CargoStorageDB>(out var cargo)
            && game.Factions[ship.FactionOwnerID].TryGetDataBlob<Factions.FactionInfoDB>(out var ownerInfo)
            && ownerInfo.Data.CargoGoods.GetAny(thrust.FuelType) is { } fuel)
        {
            double stored = cargo.GetUnitsStored(fuel, false) * fuel.VolumePerUnit;
            double room = stored + cargo.GetFreeVolume(fuel);
            cargo.AddRemoveCargoByVolume(fuel, Math.Clamp(fraction, 0, 1) * room - stored);
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(ship);
            done.Add($"fuel {fraction:P0}");
        }

        if (_edit.OwnerFactionId is { } owner && owner != ship.FactionOwnerID)
        {
            var faction = game.Factions[ship.FactionOwnerID];
            if (faction.TryGetDataBlob<FleetDB>(out var fleetDB)
                && fleetDB.TryGetChild<FleetDB>(ship) is { OwningEntity: { } fleet })
                game.OrderHandler.HandleOrder(FleetOrder.UnassignShip(ship.FactionOwnerID, fleet, ship));
            ship.FactionOwnerID = owner;
            if (ship.TryGetDataBlob<NameDB>(out var names))
                names.SetName(owner, names.OwnersName);
            done.Add($"owner {game.Factions[owner].GetDefaultName()}");
        }

        if (!string.IsNullOrWhiteSpace(_edit.Name) && ship.TryGetDataBlob<NameDB>(out var nameDB))
        {
            nameDB.SetName(ship.FactionOwnerID, _edit.Name);
            nameDB.SetDefaultName(_edit.Name);
            done.Add($"name {_edit.Name}");
        }

        if (_edit.CargoUnits != null
            && ship.TryGetDataBlob<CargoStorageDB>(out var hold)
            && game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var holder))
        {
            foreach (var (id, units) in _edit.CargoUnits)
            {
                var item = holder.Data.CargoGoods.GetAny(id) ?? holder.Data.LockedCargoGoods.GetAny(id);
                if (item == null)
                    continue;
                long aboard = hold.GetUnitsStored(item, false);
                long want = Math.Max(0, units);
                if (want > aboard)
                    hold.AddCargoByUnit(item, want - aboard);
                else if (want < aboard)
                    hold.RemoveCargoByUnit(item, aboard - want);
                done.Add($"{item.Name} {hold.GetUnitsStored(item, false)}");
            }
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(ship);
        }

        if (_edit.FleetId is { } fleetId && game.GlobalManager.TryGetGlobalEntityById(fleetId, out var newFleet) && newFleet.HasDataBlob<FleetDB>())
        {
            if (game.Factions[ship.FactionOwnerID].TryGetDataBlob<FleetDB>(out var navy)
                && navy.TryGetChild<FleetDB>(ship) is { OwningEntity: { } oldFleet } && oldFleet != newFleet)
                game.OrderHandler.HandleOrder(FleetOrder.UnassignShip(ship.FactionOwnerID, oldFleet, ship));
            if (game.OrderHandler.HandleOrder(FleetOrder.AssignShip(ship.FactionOwnerID, newFleet, ship)))
                done.Add($"fleet {newFleet.GetDefaultName()}");
        }

        // The captain goes through the owner's own captain order, so its rules hold: a navy officer of the owner, a bridge seat, no other post.
        int? captainId = _edit.CaptainId;
        Entity? commissioned = null;
        if (_edit.NewCaptain)
        {
            var captain = CommanderFactory.CreateShipCaptain(game);
            captain.CommissionedOn = atDateTime - TimeSpan.FromDays(365.25 * 10);
            captain.RankedOn = atDateTime - TimeSpan.FromDays(365);
            commissioned = CommanderFactory.Create(ship.Manager, ship.FactionOwnerID, captain);
            captainId = commissioned.Id;
        }
        if (captainId is { } officer)
        {
            var result = new CommandTranslator(game).Translate(game.Factions[ship.FactionOwnerID], ship, new AssignCaptainCommand(ship.Id, officer));
            if (result.Accepted)
                done.Add(officer < 0 ? "captain removed" : "captain " + (game.GlobalManager.TryGetGlobalEntityById(officer, out var seated) ? seated.GetDefaultName() : officer.ToString()));
            else
            {
                done.Add("captain refused: " + result.RejectionReason);
                if (commissioned != null)
                    CommanderFactory.DestroyCommander(commissioned);
            }
        }

        if (_edit.MoveTo != null)
        {
            SpaceMasterShips.Place(ship, _edit.MoveTo, atDateTime);
            done.Add($"moved ({_edit.MoveTo.Kind})");
        }

        _edit.Result = string.Join(", ", done);
        SpaceMasterShips.Report(ship, atDateTime, $"Space master edited {ship.GetDefaultName()}: {_edit.Result}.");
        Succeed();
    }

    public override EntityAction Clone() => throw new NotSupportedException();
}

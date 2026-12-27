using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions;

/// <summary>
/// The Orbital Strike QA start (<c>GameData/scenarios/orbital-strike-qa</c>, docs/plans/space-to-ground-combat.md): the
/// Warp Tech Sol start plus a hostile NPC colony on Earth (the scenario's <see cref="TargetColonyId"/> blueprint, placed
/// by <see cref="ColonyFactory.PlaceOwnedColonies"/>) and, made here, the player's warship already in low orbit over it.
/// <para>The warship is the Sanctum Adroit Gunship's parts plus a railgun, a missile tube, an ordnance magazine and two
/// more fire controls, so each weapon has its own fire control: railgun, laser, missiles. It carries slugs and missiles;
/// no target is set, so the player picks the colony under "Colonies below" in the Fire Control tab.</para>
/// </summary>
public static class OrbitalStrikeQaStart
{
    /// <summary>The scenario's hostile colony blueprint. Its presence in the mod store is what makes a start this one.</summary>
    public const string TargetColonyId = "colony-strike-qa-target";

    /// <summary>Altitude of the warship's orbit, m: 1.1 Earth radii, inside the 1,593 km strike ceiling.</summary>
    public const double AltitudeM = 637_000;

    /// <summary>How far west of the colony the warship starts, degrees of longitude.</summary>
    public const double LeadDeg = 12;

    public const string ShipDesignId = "strike-qa-ship-frigate";
    public const string ShipName = "QA Strike Frigate";
    public const string FleetName = "QA Strike Group";
    public const string MissileId = "strike-qa-missile";
    /// <summary>The ground attack missile: a liquid engine it can relight, the frag warhead, and an electronics suite with ground attack guidance.</summary>
    public const string GroundAttackMissileId = "strike-qa-ground-attack-missile";
    /// <summary>
    /// The ground attack missile's propellant, kg: Δv 6,480 m/s, enough for its de-orbit burn (up to about 1.7 km/s), the casing-safe
    /// brake (about 3 km/s off 6.9 km/s) and the terminal reserve, with fuel left to push on through the air (strike follow-ups 3, items
    /// 1 and 2). It was 40 kg (4,259 m/s): the brake ran dry above the casing-safe speed.
    /// </summary>
    public const double GroundAttackFuelKg = 80;
    /// <summary>The missile tube's Max Length, m (the template's default is 1).</summary>
    public const double TubeLengthM = 3.6;

    /// <summary>Slugs (kg) and missiles stowed aboard.</summary>
    public const double AmmoMassKg = 2000;
    public const int Missiles = 8;
    public const int GroundAttackMissiles = 4;

    /// <summary>True when the scenario's target colony blueprint is loaded: the start is the Orbital Strike QA start.</summary>
    public static bool IsInStore(ModDataStore data) => data.Colonies.ContainsKey(TargetColonyId);

    /// <summary>
    /// Builds the warship over the target colony (already placed) for <paramref name="playerFaction"/> and returns it.
    /// The ship is <see cref="LeadDeg"/> of longitude west of the colony and heading east, so the colony is above its horizon and
    /// a railgun round can come down on it from the first tick (a round from straight overhead cannot take off the ship's speed).
    /// </summary>
    public static Entity Apply(Game game, ModDataStore data, Entity playerFaction, StarSystem system)
    {
        var target = TargetColony(game, data);
        if (!target.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        if (!playerFaction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var railgun = Design(playerFaction, "railgun", "strike-qa-design-railgun", "QA Railgun");
        var magazine = Design(playerFaction, "ordnance-cargo-hold", "strike-qa-design-magazine", "QA Ordnance Magazine");
        // Long enough for the ground attack missile (its fuel makes it 3.4 m at 200 mm).
        var tube = Design(playerFaction, "missile-launcher", "strike-qa-design-missile-tube", "QA Missile Tube",
            d => d.ComponentDesignProperties["Max Length"].SetValueFromInput(TubeLengthM));
        var booster = Design(playerFaction, "missile-srb", "strike-qa-design-srb", "QA Missile Booster");
        var warhead = Design(playerFaction, "missile-warhead-he", "strike-qa-design-frag", "QA Frag Warhead");
        var missile = new OrdnanceDesign(info, "QA Strike Missile", 20, new List<(ComponentDesign, int)> { (booster, 1), (warhead, 1) }, MissileId, true);
        var engine = Design(playerFaction, "missile-liquid-engine", "strike-qa-design-liquid-engine", "QA Missile Engine");
        var suite = Design(playerFaction, "missile-electronics-suite", "strike-qa-design-ground-attack-suite", "QA Ground Attack Suite",
            d => d.ComponentDesignProperties["Ground Attack"].SetValueFromInput(1));
        var groundAttack = new OrdnanceDesign(info, "QA Ground Attack Missile", GroundAttackFuelKg,
            new List<(ComponentDesign, int)> { (engine, 1), (warhead, 1), (suite, 1) }, GroundAttackMissileId, true);
        var gunship = info.ShipDesigns["default-ship-design-gunship"];
        var fireControl = gunship.Components.Single(c => c.design.HasAttribute<BeamFireControlAtbDB>()).design;
        var laser = gunship.Components.Single(c => c.design.HasAttribute<GenericBeamWeaponAtb>()).design;

        var parts = gunship.Components.ToList();
        parts.Add((railgun, 1));
        parts.Add((tube, 1));
        parts.Add((magazine, 1));
        parts.Add((fireControl, 2));
        var design = new ShipDesign(info, "QA Strike Frigate", parts, gunship.Armor, ShipDesignId);

        // Over the colony's site, LeadDeg of longitude short of it, in a circular orbit heading east, so the site is ahead.
        if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var ship = Launch(game, system, playerFaction, design, body, WestOf(Vector3.Normalise(positionDB.RelativePosition), LeadDeg), ShipName, FleetName);

        CargoTransferProcessor.AddRemoveCargoMass(ship, info.Data.CargoGoods[railgun.GetAttribute<KineticWeaponAtb>().MaterialId], AmmoMassKg);
        CargoTransferProcessor.AddStartingCount(ship, missile, Missiles);
        CargoTransferProcessor.AddStartingCount(ship, groundAttack, GroundAttackMissiles);

        // One fire control per weapon: railgun, laser, missile tube.
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var components = componentInstancesDB.AllComponents.Values.ToList();
        var launcher = components.Single(c => c.Design == tube);
        if (!launcher.GetAbilityState<WeaponState>().AssignOrdnance(missile))
            throw new InvalidOperationException("Orbital Strike QA: the missile does not fit the missile tube.");
        if (!launcher.GetAbilityState<WeaponState>().FireWeaponInstructions?.CanLoadOrdnance(groundAttack) == true)
            throw new InvalidOperationException($"Orbital Strike QA: the ground attack missile ({groundAttack.BodyLength_m:0.###} m by {groundAttack.BodyDiameter_m:0.###} m) does not fit the missile tube.");
        var weapons = new[]
        {
            components.Single(c => c.Design == railgun),
            components.First(c => c.Design == laser), // the gunship carries two; the second stays free for the player to assign
            launcher,
        };
        var fireControls = components.Where(c => c.HasAblity<FireControlAbilityState>()).ToList();
        for (int i = 0; i < weapons.Length; i++)
            fireControls[i].GetAbilityState<FireControlAbilityState>().SetChildren(new ComponentTreeHeirarchyAbilityState[] { weapons[i].GetAbilityState<WeaponState>() });
        return ship;
    }

    /// <summary>The colony placed from <see cref="TargetColonyId"/>: the one on its body owned by its blueprint's faction.</summary>
    public static Entity TargetColony(Game game, ModDataStore data)
    {
        var blueprint = data.Colonies[TargetColonyId];
        foreach (var system in game.Systems)
        {
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (game.Factions.TryGetValue(colony.FactionOwnerID, out var owner) && (owner.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == blueprint.OwnerFaction)
                    return colony;
            }
        }
        throw new InvalidOperationException($"Orbital Strike QA: the colony {TargetColonyId} was not placed.");
    }

    /// <summary>A direction from a body's centre turned so many degrees of longitude to the west.</summary>
    internal static Vector3 WestOf(Vector3 up, double degrees)
    {
        double turn = -degrees * Math.PI / 180;
        return new Vector3(up.X * Math.Cos(turn) - up.Y * Math.Sin(turn), up.X * Math.Sin(turn) + up.Y * Math.Cos(turn), up.Z);
    }

    /// <summary>A new ship with a captain, alone in a new fleet, in a round orbit at <see cref="AltitudeM"/>, over the place that is <paramref name="up"/> from the body's centre and heading east.</summary>
    internal static Entity Launch(Game game, StarSystem system, Entity faction, ShipDesign design, Entity body, Vector3 up, string shipName, string fleetName)
    {
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double bodyMass = massVolumeDB.MassDry;
        var east = Vector3.Cross(new Vector3(0, 0, 1), up);
        east = east.Length() > 1e-6 ? Vector3.Normalise(east) : new Vector3(0, 1, 0);
        var position = up * (massVolumeDB.RadiusInM + AltitudeM);
        var velocity = east * Math.Sqrt(GeneralMath.StandardGravitationalParameter(bodyMass + design.MassPerUnit) / position.Length());
        var orbit = OrbitDB.FromVector(body, design.MassPerUnit, bodyMass, position, velocity, body.StarSysDateTime);
        var ship = ShipFactory.CreateShip(design, faction, orbit, body, shipName);
        var fleet = FleetFactory.Create(system, faction.Id, fleetName);
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.SetParent(faction);
        fleetDB.AddChild(ship);
        fleetDB.FlagShipID = ship.Id;

        var captain = CommanderFactory.Create(system, faction.Id, CommanderFactory.CreateShipCaptain(game));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        shipInfoDB.CommanderID = captain.Id;
        return ship;
    }

    /// <summary>A design made from a template for the faction, whatever it has researched.</summary>
    internal static ComponentDesign Design(Entity faction, string templateId, string id, string name, Action<ComponentDesigner>? set = null)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(templateId);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, factionTechDB, id) { Name = name };
        set?.Invoke(designer);
        ComponentDesigner.StartResearched = true;
        try { return designer.CreateDesign(faction); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}

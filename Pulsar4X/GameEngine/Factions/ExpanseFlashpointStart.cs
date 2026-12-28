using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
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
/// The Sol Flashpoint combat test (<c>GameData/scenarios/expanse-flashpoint*</c>). Three sides, the UN Navy at Earth,
/// the MCRN at Mars and the OPA at Ceres, all Hostile to each other. The player is the side whose colony the scenario
/// starts on; this makes the other two (faction, species, colony, reserve fleet from the colony blueprint), the
/// missile designs, and a task force of each side a few km apart in orbit of Ceres. Every warship gets missiles in its
/// magazine, ordnance in its launchers (two of them loaded with Interceptors for point defence) and its other weapons
/// on its fire controls; the task forces also get a target on every fire control and open fire, so the fight starts
/// on the first tick.
/// </summary>
public static class ExpanseFlashpointStart
{
    public sealed record Side(string Key, string Name, string Abbreviation, string ColonyId, string HomeBody, string AmmoId,
        string TaskForceName, (string DesignId, string Name)[] TaskForce);

    public static readonly Side[] Sides =
    {
        new("unn", "United Nations Navy", "UNN", "colony-flashpoint-unn-earth", "Earth", "tungsten", "UNN Third Fleet",
            new[]
            {
                ("flashpoint-ship-truman", "UNS Agatha King"),
                ("flashpoint-ship-leonidas", "UNS Thomas Prince"),
                ("flashpoint-ship-xerxes", "UNS Xerxes"),
            }),
        new("mcrn", "Martian Congressional Republic Navy", "MCRN", "colony-flashpoint-mcrn-mars", "Mars", "tungsten", "MCRN Jupiter Fleet",
            new[]
            {
                ("flashpoint-ship-donnager", "MCRN Donnager"),
                ("flashpoint-ship-tachi", "MCRN Tachi"),
                ("flashpoint-ship-morrigan", "MCRN Morrigan"),
            }),
        new("opa", "Outer Planets Alliance", "OPA", "colony-flashpoint-opa-ceres", "Ceres", "stainless-steel", "OPA Belt Strike Group",
            new[]
            {
                ("flashpoint-ship-tynan", "OPAS Medina"),
                ("flashpoint-ship-pella", "Pella"),
                ("flashpoint-ship-skiff", "Screaming Firehawk"),
                ("flashpoint-ship-skiff", "Guanshiyin"),
            }),
    };

    /// <summary>The body the task forces orbit.</summary>
    public const string FlashpointBody = "Ceres";

    /// <summary>Orbit radius of the engagement round Ceres, m.</summary>
    public const double FlashpointOrbitRadius_m = 1_500_000;

    /// <summary>Side of the triangle the three task forces sit on, m. Inside every weapon's reach (autocannons 24 km+, PD 15-30 km).</summary>
    public const double TaskForceSeparation_m = 10_000;

    /// <summary>Spacing of ships within a task force, m.</summary>
    public const double ShipSpacing_m = 300;

    /// <summary>Missiles stowed per launcher that fires that design (not Interceptors: see <see cref="InterceptorStock"/>).</summary>
    public const int MissilesPerLauncher = 8;

    /// <summary>
    /// Interceptors stowed in each warship class's magazine for its two Interceptor Launchers: more on the big ships.
    /// They fire from the point defence pass, not from a fire control.
    /// </summary>
    public static readonly Dictionary<string, int> InterceptorStock = new()
    {
        ["flashpoint-ship-truman"] = 20,
        ["flashpoint-ship-donnager"] = 20,
        ["flashpoint-ship-tynan"] = 20,
        ["flashpoint-ship-leonidas"] = 16,
        ["flashpoint-ship-xerxes"] = 12,
        ["flashpoint-ship-tachi"] = 12,
        ["flashpoint-ship-morrigan"] = 12,
        ["flashpoint-ship-pella"] = 12,
        ["flashpoint-ship-skiff"] = 10,
    };

    /// <summary>Fuel (methalox, by volume) and kinetic ammunition (kg) loaded into each task-force ship.</summary>
    public const double FuelVolume = 20_000_000;
    public const double AmmoMass_kg = 2000;

    public const string Dart = "dart";
    public const string Torpedo = "torpedo";
    public const string Mirv = "mirv";
    public const string Bpl = "bpl";
    /// <summary>The anti-missile interceptor design, loaded in every warship's two Interceptor Launchers.</summary>
    public const string Interceptor = "interceptor";

    /// <summary>Data link range of the ship missiles' suites, km (1 kg of link): far past the ~10 km fight, inside the fire controls' lock range.</summary>
    public const double DataLinkRange_km = 10_000;

    /// <summary>
    /// The missile each launcher design is loaded with at the start. The loaded missile is held per launcher
    /// (<see cref="WeaponState.AssignedOrdnance"/>), so the player may load any launcher with another missile that fits.
    /// </summary>
    public static readonly Dictionary<string, string> Loadouts = new()
    {
        ["flashpoint-design-torpedo-tube"] = Torpedo,
        ["flashpoint-design-mirv-launcher"] = Mirv,
        ["flashpoint-design-bpl-launcher"] = Bpl,
        ["flashpoint-design-missile-rack"] = Dart,
        ["flashpoint-design-interceptor-launcher"] = Interceptor,
    };

    /// <summary>Ship classes whose point defence covers the whole formation (Area Defence); the rest defend themselves.</summary>
    public static readonly HashSet<string> AreaDefenceClasses = new() { "flashpoint-ship-truman", "flashpoint-ship-donnager", "flashpoint-ship-tynan" };

    /// <summary>True when <paramref name="colonyId"/> is one of the three Sol Flashpoint start colonies.</summary>
    public static bool IsFlashpointStart(string colonyId) => Sides.Any(s => s.ColonyId == colonyId);

    /// <summary>The id of one of a side's missile designs, e.g. <c>flashpoint-mcrn-bpl</c>.</summary>
    public static string OrdnanceId(Side side, string kind) => $"flashpoint-{side.Key}-{kind}";

    /// <summary>
    /// Builds the scenario round the player's start (already made from <paramref name="playerColonyId"/>): the other
    /// two sides, hostility all round, missile designs, the task forces off Ceres, and every warship armed and wired.
    /// </summary>
    public static void Apply(Game game, ModDataStore data, Entity playerFaction, StarSystem system, string speciesId, string playerColonyId)
    {
        var factions = new Dictionary<Side, Entity>();
        foreach (var side in Sides)
        {
            if (side.ColonyId == playerColonyId)
            {
                factions[side] = playerFaction;
                continue;
            }

            var faction = FactionFactory.CreateBasicFaction(game, side.Name, side.Abbreviation, 25_000_000);
            faction.FactionOwnerID = faction.Id;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.KnownSystems.Add(system.ID);

            var species = SpeciesFactory.CreateFromBlueprint(system, data.Species[speciesId]);
            species.FactionOwnerID = faction.Id;
            info.Species.Add(species);
            SpeciesCargo.Register(info.Data, info.Species);

            ColonyFactory.CreateFromBlueprint(game, faction, species, system, FindBody(system, side.HomeBody), data.Colonies[side.ColonyId]);
            factions[side] = faction;
        }

        foreach (var a in factions.Values)
        {
            foreach (var b in factions.Values)
            {
                if (a.Id == b.Id)
                    continue;
                if (!a.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                info.Stances[b.Id] = FactionStance.Hostile;
                FactionStanceRules.SeedFromStance(info, b.Id, FactionStance.Hostile);
            }
        }

        foreach (var (side, faction) in factions)
            CreateOrdnance(side, faction);

        var ceres = FindBody(system, FlashpointBody);
        var taskForces = new List<Entity>();
        for (int i = 0; i < Sides.Length; i++)
            taskForces.AddRange(CreateTaskForce(game, system, Sides[i], factions[Sides[i]], ceres, FormationCentre(i)));

        foreach (var (side, faction) in factions)
        {
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == faction.Id))
                Arm(side, faction, ship);
        }

        foreach (var ship in taskForces)
            OpenFire(ship, taskForces);

        // Only now spread each task force out: fire controls pick their targets by distance, and the three task
        // forces sit on an equilateral triangle, so moving the ships first would change who shoots whom.
        foreach (var group in taskForces.GroupBy(s => s.FactionOwnerID))
            SpreadAlongTrack(group.ToList(), ceres);
    }

    /// <summary>
    /// Moves the ships of one task force (in creation order) <see cref="ShipSpacing_m"/> apart along their orbit about
    /// Ceres, centred on where they were stacked. They were stacked out of plane (Z), which the map does not draw, and a
    /// Z offset only tilts the orbit, whose height is ~0 where the task forces cross the node.
    /// </summary>
    static void SpreadAlongTrack(List<Entity> ships, Entity ceres)
    {
        for (int i = 0; i < ships.Count; i++)
        {
            var ship = ships[i];
            if (!ship.TryGetDataBlob<PositionDB>(out var posDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var stacked = posDB.RelativePosition;
            double along = (i - (ships.Count - 1) / 2.0) * ShipSpacing_m;
            var orbit = OrbitDB.FromPosition(ceres, AlongTrack(stacked, along), (ship.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB)))._myMass, ceres.StarSysDateTime);
            ship.SetDataBlob(orbit);
            posDB.RelativePosition = OrbitMath.GetPosition(orbit, ceres.StarSysDateTime);
        }
    }

    /// <summary><paramref name="position"/> moved <paramref name="distance_m"/> along the circular orbit through it about Ceres, in the X/Y plane.</summary>
    public static Vector3 AlongTrack(Vector3 position, double distance_m)
    {
        double angle = distance_m / Math.Sqrt(position.X * position.X + position.Y * position.Y);
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        return new Vector3(position.X * cos - position.Y * sin, position.X * sin + position.Y * cos, 0);
    }

    /// <summary>Where side <paramref name="index"/>'s task force sits, relative to Ceres: the corners of a triangle on the flashpoint orbit.</summary>
    public static Vector3 FormationCentre(int index)
    {
        double half = TaskForceSeparation_m / 2;
        double height = TaskForceSeparation_m * Math.Sqrt(3) / 2;
        return index switch
        {
            0 => new Vector3(FlashpointOrbitRadius_m, -half, 0),
            1 => new Vector3(FlashpointOrbitRadius_m, half, 0),
            _ => new Vector3(FlashpointOrbitRadius_m + height, 0, 0),
        };
    }

    static Entity FindBody(StarSystem system, string name)
    {
        foreach (var body in system.GetAllDataBlobsOfType<SystemBodyInfoDB>())
        {
            if (body.OwningEntity != null && body.OwningEntity.TryGetDataBlob<NameDB>(out var bodyName) && bodyName.DefaultName == name)
                return body.OwningEntity;
        }
        throw new InvalidOperationException($"Sol Flashpoint: no body named {name} in {system.ID}.");
    }

    /// <summary>Missile parts and the missile designs of one side: Dart (dumbfire), Torpedo (link and active seeker), Hydra MIRV bus (link; 4 Darts), Lance bomb-pumped laser (link and passive seeker) and an Interceptor (active seeker and link).</summary>
    static void CreateOrdnance(Side side, Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        // Each engine is designed to its launcher's calibre, and the missile is as wide as its engine. Warheads are no
        // wider than the engine; fuel and the electronics suite fill the calibre and add length.
        var srb = Part(side, faction, "missile-srb", "srb", "Torpedo Booster", d =>
        {
            d.ComponentDesignProperties["Diameter"].SetValueFromInput(300);
            d.ComponentDesignProperties["Engine Mass"].SetValueFromInput(10);
        });
        var dartSrb = Part(side, faction, "missile-srb", "dart-srb", "Dart Booster", d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(200));
        var hydraSrb = Part(side, faction, "missile-srb", "hydra-srb", "Hydra Booster", d =>
        {
            d.ComponentDesignProperties["Diameter"].SetValueFromInput(1000);
            d.ComponentDesignProperties["Engine Mass"].SetValueFromInput(10);
        });
        var frag = Part(side, faction, "missile-warhead-he", "frag", "Frag Warhead", d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(200));
        // Guidance and fuze are the electronics suite. The Dart is a true dumbfire with a contact fuze: a 10 kg suite
        // stretched to its 200 mm calibre is about half a metre long, too long for the 1 m Swarm Missile Rack, and at
        // knife range it flies to the launch intercept point. The ship missiles take a data link of DataLinkRange_km to
        // their launcher's fire control (100 kkm lock range on a 300 m² hull), far past the ~10 km fight; the Torpedo
        // adds an active seeker for the end game, the Lance a passive one, the Hydra bus only the link.
        var torpedoSuite = Part(side, faction, "missile-electronics-suite", "prox-fuze", "Torpedo Guidance", d =>
        {
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(1);
            d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(DataLinkRange_km);
            d.ComponentDesignProperties["Active Seeker"].SetValueFromInput(1);
            d.ComponentDesignProperties["Seeker Torch Power"].SetValueFromInput(100);
        });
        var lanceSuite = Part(side, faction, "missile-electronics-suite", "lance-guidance", "Lance Guidance", d =>
        {
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(1);
            d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(DataLinkRange_km);
            d.ComponentDesignProperties["Passive Seeker"].SetValueFromInput(1);
        });
        var busLink = Part(side, faction, "missile-electronics-suite", "bus-link", "Hydra Bus Link", d =>
        {
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(1);
            d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(DataLinkRange_km);
        });
        // The anti-missile interceptor of the Interceptor Launchers: an active seeker finds a missile by its own echo,
        // and a short link takes the launcher's sight until it does.
        var interceptorSuite = Part(side, faction, "missile-electronics-suite", "interceptor-seeker", "Interceptor Seeker", d =>
        {
            d.ComponentDesignProperties["Target Class"].SetValueFromInput((int)MissileTargetClass.Missile);
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Proximity Standoff"].SetValueFromInput(15);
            d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(1);
            d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(1000);
            d.ComponentDesignProperties["Active Seeker"].SetValueFromInput(1);
            d.ComponentDesignProperties["Seeker Torch Power"].SetValueFromInput(100);
        });
        var laser = Part(side, faction, "missile-warhead-laser", "bpl", "X-Ray Laser Device", d =>
        {
            d.ComponentDesignProperties["Diameter"].SetValueFromInput(300);
            d.ComponentDesignProperties["Detonation Standoff"].SetValueFromInput(8000);
        });

        var dart = new OrdnanceDesign(info, "Dart", 20, new List<(ComponentDesign, int)> { (dartSrb, 1), (frag, 1) }, OrdnanceId(side, Dart), true);
        new OrdnanceDesign(info, "Torpedo", 60, new List<(ComponentDesign, int)> { (srb, 1), (frag, 1), (torpedoSuite, 1) }, OrdnanceId(side, Torpedo), true);
        new OrdnanceDesign(info, "Lance BPL", 60, new List<(ComponentDesign, int)> { (srb, 1), (laser, 1), (lanceSuite, 1) }, OrdnanceId(side, Bpl), true);
        new OrdnanceDesign(info, "Interceptor", 20, new List<(ComponentDesign, int)> { (srb, 1), (frag, 1), (interceptorSuite, 1) }, OrdnanceId(side, Interceptor), true);

        var bay = Part(side, faction, "missile-warhead-submunitions", "bay", "Hydra Bay", d =>
        {
            d.ComponentDesignProperties["Diameter"].SetValueFromInput(1000);
            d.ComponentDesignProperties["Submunition Count"].SetValueFromInput(4);
            d.ComponentDesignProperties["Bay Capacity"].SetValueFromInput(1000);
            d.ComponentDesignProperties["Release Range"].SetValueFromInput(8000);
            d.ComponentDesignProperties["Submunition Type"].SetValueFromString(dart.UniqueID);
        });
        new OrdnanceDesign(info, "Hydra MIRV", 150, new List<(ComponentDesign, int)> { (hydraSrb, 1), (bay, 1), (busLink, 1) }, OrdnanceId(side, Mirv), true);
    }

    static ComponentDesign Part(Side side, Entity faction, string templateId, string key, string name, Action<ComponentDesigner> set)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, factionTechDB, $"flashpoint-{side.Key}-part-{key}")
        {
            Name = name
        };
        set(designer);
        ComponentDesigner.StartResearched = true;
        try { return designer.CreateDesign(faction); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static List<Entity> CreateTaskForce(Game game, StarSystem system, Side side, Entity faction, Entity ceres, Vector3 centre)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var fleet = FleetFactory.Create(system, faction.Id, side.TaskForceName);
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.SetParent(faction);

        var ships = new List<Entity>();
        for (int i = 0; i < side.TaskForce.Length; i++)
        {
            var (designId, name) = side.TaskForce[i];
            var offset = new Vector3(0, 0, (i - (side.TaskForce.Length - 1) / 2.0) * ShipSpacing_m);
            var ship = ShipFactory.CreateShip(info.ShipDesigns[designId], faction, centre + offset, ceres, name);
            fleetDB.AddChild(ship);
            if (fleetDB.FlagShipID < 0)
                fleetDB.FlagShipID = ship.Id;

            var captainDB = CommanderFactory.CreateShipCaptain(game);
            captainDB.CommissionedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365.25 * 10);
            captainDB.RankedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365);
            var captain = CommanderFactory.Create(system, faction.Id, captainDB);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID = captain.Id;

            CargoTransferProcessor.AddRemoveCargoVolume(ship, info.Data.CargoGoods[CoreIds.Methalox], FuelVolume);
            CargoTransferProcessor.AddRemoveCargoMass(ship, info.Data.CargoGoods[side.AmmoId], AmmoMass_kg);
            ships.Add(ship);
        }
        return ships;
    }

    /// <summary>
    /// Stows missiles, loads each launcher, puts the weapons on the fire controls (kinetic guns, then lasers, then
    /// launchers, one group per fire control, extra groups on the last) and sets the point defence mode. Launchers
    /// loaded with Interceptors stay off the fire controls: point defence fires them.
    /// </summary>
    static void Arm(Side side, Entity faction, Entity ship)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        string designId = shipShipInfoDB.Design.UniqueID;
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var components = componentInstancesDB.AllComponents.Values.ToList();

        var launchers = components.Where(c => c.Design.HasAttribute<MissileLauncherAtb>()).ToList();
        foreach (var launcher in launchers)
        {
            if (!Loadouts.TryGetValue(launcher.Design.UniqueID, out var kind))
                continue;
            var design = info.MissileDesigns[OrdnanceId(side, kind)];
            launcher.GetAbilityState<WeaponState>().AssignOrdnance(design);
            if (kind != Interceptor)
                CargoTransferProcessor.AddStartingCount(ship, design, MissilesPerLauncher);
        }
        if (InterceptorStock.TryGetValue(designId, out int interceptors))
            CargoTransferProcessor.AddStartingCount(ship, info.MissileDesigns[OrdnanceId(side, Interceptor)], interceptors);
        var interceptorLaunchers = launchers
            .Where(l => l.GetAbilityState<WeaponState>().AssignedOrdnance?.TargetClass == MissileTargetClass.Missile)
            .ToList();
        if (interceptorLaunchers.Count > 0 && !ship.HasDataBlob<PointDefenceDB>())
            ship.SetDataBlob(new PointDefenceDB());

        var groups = new List<List<ComponentInstance>>
        {
            components.Where(c => c.Design.HasAttribute<KineticWeaponAtb>()).ToList(),
            components.Where(c => c.Design.HasAttribute<GenericBeamWeaponAtb>()).ToList(),
            launchers.Except(interceptorLaunchers).ToList(),
        };
        groups.RemoveAll(g => g.Count == 0);
        var fireControls = components.Where(c => c.HasAblity<FireControlAbilityState>()).ToList();
        for (int i = 0; i < fireControls.Count && i < groups.Count; i++)
        {
            var weapons = groups[i].ToList();
            if (i == fireControls.Count - 1)
                weapons.AddRange(groups.Skip(i + 1).SelectMany(g => g));
            fireControls[i].GetAbilityState<FireControlAbilityState>()
                .SetChildren(weapons.Select(w => (ComponentTreeHeirarchyAbilityState)w.GetAbilityState<WeaponState>()).ToArray());
        }

        if (ship.HasDataBlob<PointDefenceDB>())
            PointDefenceProcessor.SetMode(ship, AreaDefenceClasses.Contains(designId) ? PointDefenceMode.AreaDefence : PointDefenceMode.PointDefence);
    }

    /// <summary>
    /// Gives each fire control with weapons a target among the other sides' task-force ships (nearest first, the next
    /// one for the next fire control) and opens fire, as the Set Target and Open Fire orders do.
    /// </summary>
    static void OpenFire(Entity ship, List<Entity> taskForces)
    {
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var position = positionDB.AbsolutePosition;
        var targets = taskForces
            .Where(t => t.FactionOwnerID != ship.FactionOwnerID)
            .OrderBy(t => ((t.TryGetDataBlob<PositionDB>(out var tPositionDB) ? tPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition - position).Length())
            .ThenBy(t => t.Id)
            .ToList();
        if (targets.Count == 0)
            return;

        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fireControls = shipComponentInstancesDB.AllComponents.Values
            .Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .Where(fc => fc.GetChildrenInstances().Length > 0)
            .ToList();
        for (int i = 0; i < fireControls.Count; i++)
        {
            var fc = fireControls[i];
            fc.SetTarget(targets[i % targets.Count]);
            fc.IsEngaging = true;
            if (ship.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing))
                firing.AddWeapons(fc.GetChildrenInstances());
            else
                ship.SetDataBlob(new GenericFiringWeaponsDB(fc.GetChildrenInstances()));
        }
    }
}

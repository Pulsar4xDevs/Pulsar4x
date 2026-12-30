using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions;

/// <summary>
/// The Ground Combat Test start (<c>GameData/scenarios/ground-combat-test</c>, docs/design/ground-combat-battle.md): the Warp Tech Sol start
/// in the middle of a war with a hostile colony on Earth (the scenario's <see cref="EnemyColonyId"/> blueprint). An army of each has met
/// the other the day before, so one clash can be played back at once; the next begins <see cref="UntilNextClash"/> after the start, with a
/// ship of the player's coming up on the battle in low orbit. On the Moon a company of the player's goes into a dome of the enemy's as soon
/// as the clock runs, to be watched from room to room. The ship in orbit has troops aboard, and a ship of the enemy's flies near it, to be
/// boarded (<see cref="ShipBoarding"/>). The ship has missiles too, that can be aimed at roofs or at trenches, and in the battle four sections of the player's
/// ride up to the enemy in armoured carriers. The troops aboard can as well land or drop on Earth, and the guard of the player's colony can go up to the ship
/// (<see cref="Planetfall"/>).
/// </summary>
public static class GroundCombatTestStart
{
    /// <summary>The scenario's hostile colony blueprint. Its presence in the mod store is what makes a start this one.</summary>
    public const string EnemyColonyId = "colony-ground-combat-enemy";

    public const string ShipDesignId = "ground-test-ship-support";
    public const string ShipName = "Rolling Thunder";
    public const string FleetName = "Battle Support Group";
    public const string EnemyShipName = "Sand Viper", EnemyFleetName = "Dune Patrol";
    /// <summary>How far ahead of the player's ship the enemy's is, degrees of the orbit they share: some tens of km.</summary>
    public const double EnemyShipLeadDeg = 0.4;
    /// <summary>Who storms the enemy's dome on the Moon, which has only its militia.</summary>
    public const string PlayerCompany = "Moon Company";
    public const string PlayerArmy = "1st Army", EnemyArmy = "Dune Army", PlayerRelief = "2nd Army", EnemyRelief = "Dune Reserve", PlayerGuard = "Home Guard", EnemyGuard = "Dune Guard";

    public static readonly TimeSpan UntilNextClash = TimeSpan.FromMinutes(10);
    /// <summary>From the beginning of that clash until each side's second army reaches the battle.</summary>
    public static readonly TimeSpan UntilRelief = TimeSpan.FromMinutes(20);

    /// <summary>How far west of the battle the ship starts, degrees of longitude: it comes over when the relief is in the fight.</summary>
    public const double LeadDeg = 220;

    const double CalibreMm = 100, PlantMassKg = 500_000, SlugsKg = 20_000;
    const string MissileId = "ground-test-missile";
    public const int Missiles = 12;

    static readonly Dictionary<string, int> _playerGroups = new() { ["rifle-section"] = 10, ["tank-squad"] = 4, ["troop-carrier-squad"] = 2, ["self-propelled-battery"] = 1, ["supply-column"] = 1 };
    static readonly Dictionary<string, int> _enemyGroups = new() { ["rifle-section"] = 8, ["tank-squad"] = 4, ["self-propelled-battery"] = 1, ["supply-column"] = 1 };
    static readonly Dictionary<string, int> _playerRelief = new() { ["rifle-section"] = 4, ["tank-squad"] = 3, ["self-propelled-battery"] = 1, ["supply-column"] = 1 };
    static readonly Dictionary<string, int> _enemyRelief = new() { ["rifle-section"] = 5, ["tank-squad"] = 3, ["supply-column"] = 1 };
    static readonly Dictionary<string, int> _playerCompany = new() { ["rifle-section"] = 7 };
    static readonly Dictionary<string, int> _playerBoarders = new() { ["rifle-section"] = 6 };
    static readonly Dictionary<string, int> _playerGuard = new() { ["rifle-section"] = 4 };
    // With fewer at home the Dune Front counts itself outmatched, and calls its armies back from the battle (NpcGroundCombatAi.IsOutmatched).
    static readonly Dictionary<string, int> _enemyGuard = new() { ["rifle-section"] = 4, ["tank-squad"] = 5 };
    static readonly Dictionary<string, int> _enemyMarines = new() { ["rifle-section"] = 5 };

    /// <summary>True when the scenario's enemy colony blueprint is loaded: the start is the Ground Combat Test start.</summary>
    public static bool IsInStore(ModDataStore data) => data.Colonies.ContainsKey(EnemyColonyId);

    /// <summary>Raises both armies, has them meet and fight their first clash, and puts the ship in orbit. The colonies are placed already.</summary>
    public static void Apply(Game game, ModDataStore data, Entity playerFaction, StarSystem system, Entity startingBody)
    {
        string enemyName = data.Colonies[EnemyColonyId].OwnerFaction!;
        var colonies = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => c.Need<ColonyInfoDB>().PlanetEntity == startingBody).ToList();
        var home = colonies.First(c => c.FactionOwnerID == playerFaction.Id);
        var camp = colonies.First(c => game.Factions.TryGetValue(c.FactionOwnerID, out var owner) && owner.GetDefaultName() == enemyName);
        // For trying things out: the Space Master's switch, which can be put back in the window.
        game.Settings.FreeArmies = true;

        var ours = GroundArmies.Raise(home, PlayerArmy, _playerGroups, ArmyPosture.Attack);
        var theirs = GroundArmies.Raise(camp, EnemyArmy, _enemyGroups, ArmyPosture.Defend);
        var rules = game.GroundCombat.Rules;
        double radius = startingBody.Need<MassVolumeDB>().RadiusInM;
        var road = LandRoutes.Find(BodySurfaces.SurfaceFor(startingBody), ours.Need<ArmyDB>().Route[0], theirs.Need<ArmyDB>().Route[0], rules)
            ?? throw new InvalidOperationException("Ground Combat Test: no land joins the two colonies.");
        // The enemy has dug in half-way, and the player's army has marched up to it.
        double km = LandRoutes.LengthKm(road, radius) / 2;
        var met = system.StarSysDateTime + UntilNextClash - TimeSpan.FromHours(rules.Battle!.HoursBetweenClashes);
        ArmyDB marched = ours.Need<ArmyDB>(), stood = theirs.Need<ArmyDB>();
        // On the road since such a time that it is near the middle of it at another.
        void SetOut(ArmyDB army, List<RoutePoint> way, DateTime near)
        {
            GroundArmies.SetOut(army, way, near, startingBody);
            double gone = km - rules.Battle.ContactKm;
            army.RouteStarted = near.AddDays(-army.DaysTo(gone, rules.Battle));
            // It has filled up on the way: the road is longer than its tanks last, and dry vehicles neither drive nor carry anybody.
            army.FuelPaidKm = gone;
        }
        SetOut(marched, road, met);
        stood.StandAt(LandRoutes.At(road, km, radius), met.AddHours(-rules.Battle.HoursToDigIn));
        // Fresh troops of both sides come up the road in the next clash.
        foreach (var (from, name, groups, posture, way) in new[] { (home, PlayerRelief, _playerRelief, ArmyPosture.Attack, road), (camp, EnemyRelief, _enemyRelief, ArmyPosture.Defend, Enumerable.Reverse(road).ToList()) })
            SetOut(GroundArmies.Raise(from, name, groups, posture).Need<ArmyDB>(), way, system.StarSysDateTime + UntilNextClash + UntilRelief);
        var battle = GroundArmies.HaveMet(ours, theirs, met);

        GroundArmies.Raise(home, PlayerGuard, _playerGuard, ArmyPosture.Defend);
        GroundArmies.Raise(camp, EnemyGuard, _enemyGuard, ArmyPosture.Defend);

        var over = battle.Need<PositionDB>().RelativePosition;
        // Ships fly in the plane.
        var up = OrbitalStrikeQaStart.WestOf(Vector3.Normalise(new Vector3(over.X, over.Y, 0)), LeadDeg);
        var ship = GunShip(game, playerFaction, system, startingBody, up);

        var dome = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => c.FactionOwnerID == camp.FactionOwnerID && c != camp);
        var moon = dome.Need<ColonyInfoDB>().PlanetEntity;
        var gate = GroundArmies.SiteOf(dome)!.Value;
        GroundArmies.Place(playerFaction.Id, moon, gate, PlayerCompany, _playerCompany, ArmyPosture.Attack);

        // A gunship of the same class, with marines of the enemy's, that the player's troops can board. The enemy has to know what it flies on.
        var enemy = game.Factions[camp.FactionOwnerID];
        ColonyCapture.HandOverGoods(startingBody, playerFaction, enemy);
        var quarry = OrbitalStrikeQaStart.Launch(game, system, enemy, playerFaction.Need<FactionInfoDB>().ShipDesigns["default-ship-design-gunship"], startingBody,
            OrbitalStrikeQaStart.WestOf(up, -EnemyShipLeadDeg), EnemyShipName, EnemyFleetName);
        ShipBoarding.Embark(ship, _playerBoarders);
        ShipBoarding.Embark(quarry, _enemyMarines);
        system.GetSensorContacts(playerFaction.Id).AddContact(new SensorContact(playerFaction, quarry, system.StarSysDateTime));
    }

    /// <summary>The gunship's parts with a heavy railgun and a missile tube, each on a fire control of its own, the power to fire the gun, and slugs and ground attack missiles.</summary>
    static Entity GunShip(Game game, Entity playerFaction, StarSystem system, Entity body, Vector3 up)
    {
        var info = playerFaction.Need<FactionInfoDB>();
        var railgun = OrbitalStrikeQaStart.Design(playerFaction, "railgun", "ground-test-design-railgun", "Heavy Railgun", d => d.ComponentDesignProperties["Calibre"].SetValueFromInput(CalibreMm));
        var plant = OrbitalStrikeQaStart.Design(playerFaction, "steam-turbine-reactor", "ground-test-design-plant", "Railgun Power Plant", d => d.ComponentDesignProperties["Mass"].SetValueFromInput(PlantMassKg));
        var magazine = OrbitalStrikeQaStart.Design(playerFaction, "ordnance-cargo-hold", "ground-test-design-magazine", "Missile Magazine");
        var tube = OrbitalStrikeQaStart.Design(playerFaction, "missile-launcher", "ground-test-design-missile-tube", "Missile Tube", d => d.ComponentDesignProperties["Max Length"].SetValueFromInput(OrbitalStrikeQaStart.TubeLengthM));
        var engine = OrbitalStrikeQaStart.Design(playerFaction, "missile-liquid-engine", "ground-test-design-missile-engine", "Missile Engine");
        var warhead = OrbitalStrikeQaStart.Design(playerFaction, "missile-warhead-he", "ground-test-design-warhead", "Missile Warhead");
        var suite = OrbitalStrikeQaStart.Design(playerFaction, "missile-electronics-suite", "ground-test-design-suite", "Ground Attack Suite", d => d.ComponentDesignProperties["Ground Attack"].SetValueFromInput(1));
        var missile = new OrdnanceDesign(info, "Ground Attack Missile", OrbitalStrikeQaStart.GroundAttackFuelKg, new List<(ComponentDesign, int)> { (engine, 1), (warhead, 1), (suite, 1) }, MissileId, true);
        var gunship = info.ShipDesigns["default-ship-design-gunship"];
        var fireControl = gunship.Components.Single(c => c.design.HasAttribute<BeamFireControlAtbDB>()).design;
        var parts = gunship.Components.ToList();
        parts.Add((railgun, 1));
        parts.Add((tube, 1));
        parts.Add((magazine, 1));
        parts.Add((fireControl, 2));
        parts.Add((plant, 4));
        parts.Add((info.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        var design = new ShipDesign(info, "Battle Support Ship", parts, gunship.Armor, ShipDesignId);

        var ship = OrbitalStrikeQaStart.Launch(game, system, playerFaction, design, body, up, ShipName, FleetName);
        CargoTransferProcessor.AddRemoveCargoMass(ship, info.Data.CargoGoods[railgun.GetAttribute<KineticWeaponAtb>().MaterialId], SlugsKg);
        CargoTransferProcessor.AddStartingCount(ship, missile, Missiles);
        var components = ship.Need<ComponentInstancesDB>().AllComponents.Values.ToList();
        var fireControls = components.Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>()).ToList();
        var launcher = components.Single(c => c.Design == tube).GetAbilityState<WeaponState>();
        if (!launcher.AssignOrdnance(missile))
            throw new InvalidOperationException("Ground Combat Test: the missile does not fit the missile tube.");
        fireControls[0].SetChildren(new ComponentTreeHeirarchyAbilityState[] { components.Single(c => c.Design == railgun).GetAbilityState<WeaponState>() });
        fireControls[1].SetChildren(new ComponentTreeHeirarchyAbilityState[] { launcher });
        return ship;
    }
}

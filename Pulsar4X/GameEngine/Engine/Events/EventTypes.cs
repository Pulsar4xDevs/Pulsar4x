using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Pulsar4X.Events
{
    /// <summary>
    /// Game-log event kinds. A plain enum: publish and subscribe match on equality, not a bitmask.
    /// Serialized by name so saved log entries stay readable if values change.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum EventType
    {
        #region Time
        GlobalDateChange,
        #endregion

        #region Research
        ResearchCompleted,
        TechnologyQueued,
        TechnologyRemovedFromQueue,
        TechnologyMovedInQueue,
        TechnologyFundingChanged,
        TechnologyLabScientistAssigned,
        TechnologyLabScientistUnassigned,
        ScientistAssignedToLab,
        ScientistUnassignedFromLab,
        #endregion

        #region Surveys and exploration
        GeoSurveyCompleted,
        JumpPointSurveyCompleted,
        JumpPointFound,
        NewSystemDiscovered,
        MineralsLocated,
        #endregion

        #region Orders and movement
        OrdersHalt,
        OrdersCompleted,
        WarpExited,
        #endregion

        #region Economy and colonies
        ProductionCompleted,
        ShipRefitBegan,
        ShipRefitCompleted,
        FuelExhausted,
        PopulationChanged,
        ColonyCreated,
        PowerShortage,
        PlantOutOfFuel,
        #endregion

        #region Combat
        TargetHit,
        TargetMissed,
        TargetDestroyed,
        ShipDestroyed,
        CrewLosses,
        #endregion

        #region People
        OfficerPromoted,
        ColonyAdministratorAssigned,
        ColonyAdministratorUnassigned,
        AdministratorAssignedToColony,
        AdministratorUnassignedFromColony,
        #endregion

        #region Movement and orbit
        SOIChanged,
        #endregion

        #region Engine
        EngineError,
        #endregion

        #region Crew (appended so saved ordinals stay put)
        CrewGraduated,
        ShipUnderCrewed,
        /// <summary>A ship's batteries ran empty while its plant cannot carry its life support (crew plan phase 4).</summary>
        LifeSupportFailing,
        #endregion

        #region Market (appended so saved ordinals stay put)
        /// <summary>A same-body market trade settled instantly (multi-faction phase 4 auto-clearing included).</summary>
        MarketTradeSettled,
        #endregion

        #region Colony needs (appended so saved ordinals stay put)
        /// <summary>Food or water stock is below 30 days, or a shortage stage was reached (multi-faction phase 7a).</summary>
        SupplyWarning,
        /// <summary>A colony's food or water ran short today (day 0 of the shortage clock).</summary>
        SupplyShortage,
        /// <summary>People died of a long food or water shortage.</summary>
        PopulationStarved,
        /// <summary>People left a colony in shortage (the −1 %/month decline).</summary>
        PopulationLeft,
        #endregion

        #region Budget (appended so saved ordinals stay put)
        /// <summary>A month's wages, research and staff billing was settled (monthly billing, "budget day").</summary>
        BudgetDay,
        #endregion

        #region Crew market (appended so saved ordinals stay put)
        /// <summary>Trained crew bought on a crew market arrived (multi-faction phase 8).</summary>
        CrewTransferred,
        #endregion

        #region Runtime NPC companies (appended so saved ordinals stay put)
        /// <summary>A bloc chartered a runtime NPC company (multi-faction phase 9).</summary>
        NpcCompanySpawned,
        /// <summary>A runtime NPC company folded back into its sponsor (multi-faction phase 9).</summary>
        NpcCompanyFolded,
        #endregion

        #region Refit (appended so saved ordinals stay put)
        /// <summary>A refit unloaded the overflow of a hold it is removing to the yard colony.</summary>
        ShipRefitUnloaded,
        #endregion

        #region Market digest (appended so saved ordinals stay put)
        /// <summary>One colony's routine same-body market trades for one day, summed (<see cref="Pulsar4X.Logistics.MarketTradeDigest"/>).</summary>
        MarketTradesSummary,
        #endregion

        #region Power (appended so saved ordinals stay put)
        /// <summary>A colony's power shortage ended: every tier is fully served again.</summary>
        PowerRestored,
        #endregion

        #region Designs (appended so saved ordinals stay put)
        /// <summary>An obsolete component or ship design nothing used any more was deleted (<see cref="Pulsar4X.Industry.ObsoleteDesigns.RemoveUnused"/>).</summary>
        ObsoleteDesignRemoved,
        #endregion

        #region Doom asteroid (appended so saved ordinals stay put)
        /// <summary>A survey or scan found the alien device in a doom asteroid, or weapons destroyed it (<see cref="Pulsar4X.DoomAsteroid.DoomAsteroidScan"/>).</summary>
        AlienTechDiscovered,
        /// <summary>A doom asteroid (or a piece of one) was deflected and will not hit its target.</summary>
        DoomAsteroidAverted,
        /// <summary>A doom asteroid hit its target (<see cref="Pulsar4X.DoomAsteroid.DoomAsteroidProcessor"/>).</summary>
        DoomAsteroidImpact,
        /// <summary>A faction first saw a doom asteroid (<see cref="Pulsar4X.DoomAsteroid.DoomAsteroidComms.Detected"/>).</summary>
        DoomAsteroidDetected,
        #endregion

        #region Contacts and point defence (appended so saved ordinals stay put)
        /// <summary>A faction gained a sensor contact on a ship, missile or other entity it did not see before, or saw again after a while (<see cref="Pulsar4X.Engine.Sensors.SystemSensorContacts.AddContact"/>).</summary>
        ContactGained,
        /// <summary>Point defence or an interceptor shot down missiles (<see cref="Pulsar4X.Weapons.PointDefenceProcessor"/>, <see cref="Pulsar4X.Weapons.DamageMissileImpactSink"/>).</summary>
        MissileShotDown,
        #endregion

        #region Splitting doom asteroid (appended so saved ordinals stay put)
        /// <summary>A doom asteroid or one of its pieces split into tracked pieces and a debris cloud (<see cref="Pulsar4X.DoomAsteroid.DoomSplit"/>).</summary>
        DoomAsteroidSplit,
        /// <summary>A doom asteroid's debris cloud passed its target, with a capped meteor shower if any of it fell (<see cref="Pulsar4X.DoomAsteroid.DebrisCloudProcessor"/>).</summary>
        DoomMeteorShower,
        #endregion

        #region Wrecks and salvage (appended so saved ordinals stay put)
        /// <summary>A ship was wrecked: it left a wreck, and maybe lifeboats (<see cref="Pulsar4X.Salvage.Wrecks.WreckAndDestroy"/>).</summary>
        ShipWrecked,
        /// <summary>A wreck broke up: shot to pieces, decayed or stripped bare (<see cref="Pulsar4X.Salvage.Wrecks"/>).</summary>
        WreckBrokenUp,
        /// <summary>Salvage work: parts and materials recovered, a hull claimed, crew rescued or taken prisoner, a part studied (<see cref="Pulsar4X.Salvage.SalvageOps"/>).</summary>
        SalvageReport,
        #endregion

        #region Thrumbrood (appended so saved ordinals stay put)
        /// <summary>The Thrumbrood learned to grow a jump organ or a reactor organ from a part they ate (<see cref="Pulsar4X.Thrumbrood.ThrumbroodProcessor"/>).</summary>
        ThrumbroodHarvest,
        #endregion

        #region Sensors (appended so saved ordinals stay put)
        /// <summary>A faction's passive receivers heard another faction's active torch aimed at one of its ships or colonies (<see cref="Pulsar4X.Sensors.Emcon"/>).</summary>
        BeingPainted,
        /// <summary>A faction's passive sensors resolved a body well enough to found a colony on it (<see cref="Pulsar4X.Sensors.PlanetScan"/>).</summary>
        SensorScanCompleted,
        #endregion

        #region Faction AI (appended so saved ordinals stay put)
        /// <summary>A computer faction's brain pass and its decisions (<see cref="Pulsar4X.Factions.Ai.FactionAi"/>). Carries the AI faction's id only: the SM log shows it, the player's does not.</summary>
        FactionAiDecision,
        /// <summary>A pirate faction appeared (<see cref="Pulsar4X.Factions.Ai.PirateSpawner"/>).</summary>
        PirateSighted,
        #endregion

        #region Ground combat (appended so saved ordinals stay put)
        /// <summary>Armies met, a clash was fought or a ground battle ended (<see cref="Pulsar4X.GroundCombat.GroundArmies"/>).</summary>
        GroundBattle,
        /// <summary>A colony is assaulted, held, taken, settled or lost to a revolt (<see cref="Pulsar4X.GroundCombat.ColonyAssaults"/>).</summary>
        ColonyAssault,
        /// <summary>A boarding party sets out, or a ship is boarded, held, taken or lost with everybody aboard (<see cref="Pulsar4X.GroundCombat.ShipBoarding"/>).</summary>
        ShipBoarding,
        /// <summary>An army goes aboard a ship, or troops land or drop on a body (<see cref="Pulsar4X.GroundCombat.Planetfall"/>).</summary>
        Planetfall,
        #endregion

        #region Jump transit (appended so saved ordinals stay put)
        /// <summary>A ship finished its transit through a jump gate and arrived in the destination system (<see cref="Pulsar4X.JumpPoints.ShipJumpAction"/>). The jump-point counterpart of <see cref="WarpExited"/>.</summary>
        JumpExited,
        #endregion

        #region Towing (appended so saved ordinals stay put)
        /// <summary>A ship took a hull in tow, let it go, or lost it (<see cref="Pulsar4X.Towing.Tow"/>).</summary>
        TowReport,
        #endregion

        #region Ghost and tracked contacts (appended so saved ordinals stay put)
        /// <summary>A contact the player tracks burned, warped, was found off its predicted track, was lost, or came inside its range trigger (<see cref="Pulsar4X.Sensors.ContactTracking"/>).</summary>
        TrackedContactAlert,
        /// <summary>A hostile ship is not where its ghost said it would be, and the ghost was dropped (<see cref="Pulsar4X.Engine.Sensors.SystemSensorContacts.DropGhost"/>).</summary>
        ContactTrackLost,
        #endregion

        #region Sea transports (appended so saved ordinals stay put)
        /// <summary>An army goes aboard a flotilla, goes ashore from it, is lost with it, or cannot cross the sea after all (<see cref="Pulsar4X.GroundCombat.SeaTransports"/>).</summary>
        SeaTransport,
        #endregion

        #region Reinforcing armies (appended so saved ordinals stay put)
        /// <summary>An army has joined another one, or cannot join it after all (<see cref="Pulsar4X.GroundCombat.Reinforcements"/>).</summary>
        ArmyReinforcement,
        #endregion

        #region Homeless armies (appended so saved ordinals stay put)
        /// <summary>An army has no colony of its own left that it can reach, its people begin to desert, or the last of them have (<see cref="Pulsar4X.GroundCombat.ArmyHomes"/>).</summary>
        ArmyHomeless,
        #endregion

        #region Faction elimination (appended so saved ordinals stay put)
        /// <summary>An NPC faction lost all of its colonies (and any occupied former colonies settled) and was removed (<see cref="Pulsar4X.Factions.FactionElimination"/>).</summary>
        FactionFallen,

        #endregion
        #region Spice (appended so saved ordinals stay put)
        /// <summary>A faction's own Crust survey or colony founding found spice, and Spice Harvesting is on its tech tree (<see cref="Pulsar4X.Industry.Spice.RevealTech"/>).</summary>
        SpiceFound,
        #endregion

        #region Space master (appended so saved ordinals stay put)
        /// <summary>The space master spawned or edited a ship (<see cref="Pulsar4X.Ships.SpaceMasterShips"/>).</summary>
        SpaceMasterAction,
        #endregion

        #region Spice worms (appended so saved ordinals stay put)
        /// <summary>A sandworm attacked a spice-harvesting army on Arrakis (<see cref="Pulsar4X.GroundCombat.SpiceHarvesting"/>).</summary>
        SpiceWormAttack,
        #endregion
    }
}

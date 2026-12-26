using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Extensions;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace GameEngine.Engine.Orders;

/// <summary>
/// The command level of a ship or fleet (docs/plans/bridge-levels-review.md, Jon's finalized rules of 18 Dec 2026).
/// Automated: no Ship Bridge. Helm: a Ship Bridge with an empty chair, or every Ship Bridge disabled. Ship: a captain.
/// Well, System, Sector: a working Flag Bridge (a Command Room with a rated Flag Deck) with a Flag Officer.
/// </summary>
public enum CommandLevel
{
    Automated,
    Helm,
    Ship,
    Well,
    System,
    Sector,
}

/// <summary>What an order needs, for <see cref="CommandGate.Check(Entity, OrderKind)"/>.</summary>
public enum OrderKind
{
    /// <summary>Rename, cancel, pause, refit, scrap, crew, cargo transfer where it is: always allowed.</summary>
    Housekeeping,
    /// <summary>Weapons, fire control and point defence: always allowed, automated ships included.</summary>
    FireControl,
    /// <summary>Plotted micro actions (move, warp, circularise, plotted survey, plotted jump, load, unload, wait): needs Helm.</summary>
    Plotted,
    /// <summary>Self-contained ship goals (single-body survey, local-well trade, mine, refuel, move-to): needs Ship.</summary>
    ShipGoal,
    /// <summary>Fleet and taskforce goals, fleet logistics and hub-and-spoke: needs a working Flag Bridge with a Flag Officer (Well).</summary>
    FleetGoal,
}

/// <summary>The gate's answer. A refusal names its cause and a fix.</summary>
public readonly record struct GateResult(bool Allowed, string Cause, string Fix)
{
    public static readonly GateResult Ok = new(true, "", "");

    public static GateResult Refuse(string cause, string fix) => new(false, cause, fix);

    /// <summary>"Cause Fix", or empty when allowed.</summary>
    public string Text => Allowed ? "" : Fix.Length == 0 ? Cause : Cause + " " + Fix;
}

/// <summary>A unit's command level, both reaches and the reasons, as the UI shows them.</summary>
public sealed class CommandState
{
    public CommandLevel Level { get; init; }
    /// <summary>The level before any fleet above capped it.</summary>
    public CommandLevel OwnLevel { get; init; }
    public CommandSpanKind SurveyReach { get; init; }
    public CommandSpanKind TradeReach { get; init; }
    /// <summary>One line: who runs the unit. "Captain: Lt Kim runs this ship." "Flag: Fleet CIC (System), Flag Officer Rear Admiral Ito."</summary>
    public string Line { get; init; } = "";
    /// <summary>What holds the reach down, with what would widen it. Empty when nothing does.</summary>
    public string Limit { get; init; } = "";
    public bool IsFleet { get; init; }
    public bool IsCreature { get; init; }
    /// <summary>The Flag Bridge's rating (None without one), whether it works, and the seated Flag Officer's rank (0 for none).</summary>
    public FlagReach FlagRated { get; init; }
    public bool FlagWorking { get; init; }
    public int FlagOfficerRank { get; init; }
    /// <summary>The ship or station whose Flag Bridge counts, or null.</summary>
    public Entity? FlagHolder { get; init; }
    public bool FlagFromHeadquarters { get; init; }
}

/// <summary>
/// One gate for the UI, the command translator and the AI: whether a unit can take an order, at what reach, and if not,
/// why and what would fix it. Every rule in docs/plans/bridge-levels-review.md section 3 is read here.
/// </summary>
public static class CommandGate
{
    /// <summary>Flag Officer rank for each flag reach: any rank for Well, 6 for System, 8 for Sector.</summary>
    public const int SystemFlagRank = 6;
    public const int SectorFlagRank = 8;

    /// <summary>A Thrumbrood creature at or above this stage thinks at Well level (larvae think at Ship).</summary>
    public const int CreatureWellStage = 8;

    // ---------------- levels ----------------

    public static int Order(CommandLevel level) => (int)level;

    public static CommandLevel Lower(CommandLevel a, CommandLevel b) => a <= b ? a : b;

    public static CommandLevel Higher(CommandLevel a, CommandLevel b) => a >= b ? a : b;

    public static CommandLevel LevelOf(FlagReach reach) => reach switch
    {
        FlagReach.Well => CommandLevel.Well,
        FlagReach.System => CommandLevel.System,
        FlagReach.Sector => CommandLevel.Sector,
        _ => CommandLevel.Ship,
    };

    /// <summary>The widest flag reach a Flag Officer of <paramref name="rank"/> can run: Well for any rank, System at 6, Sector at 8.</summary>
    public static FlagReach RankReach(int rank)
        => rank >= SectorFlagRank ? FlagReach.Sector : rank >= SystemFlagRank ? FlagReach.System : FlagReach.Well;

    /// <summary>The lowest Flag Officer rank for <paramref name="reach"/>.</summary>
    public static int RankFor(FlagReach reach) => reach switch
    {
        FlagReach.Sector => SectorFlagRank,
        FlagReach.System => SystemFlagRank,
        _ => 1,
    };

    /// <summary>Survey and patrol reach of a level: Ship this body, Well this well, System this system, Sector one known jump beyond.</summary>
    public static CommandSpanKind SurveyReach(CommandLevel level) => level switch
    {
        CommandLevel.Well => CommandSpanKind.Well,
        CommandLevel.System => CommandSpanKind.System,
        CommandLevel.Sector => CommandSpanKind.Neighbor,
        _ => CommandSpanKind.Body,
    };

    /// <summary>Trade and haul reach: one step wider than <see cref="SurveyReach"/>, because trade joins two ends.</summary>
    public static CommandSpanKind TradeReach(CommandLevel level) => Wider(SurveyReach(level));

    public static CommandSpanKind Wider(CommandSpanKind reach) => reach switch
    {
        CommandSpanKind.Body => CommandSpanKind.Well,
        CommandSpanKind.Well => CommandSpanKind.System,
        CommandSpanKind.System => CommandSpanKind.Neighbor,
        _ => CommandSpanKind.Sector,
    };

    public static string Word(CommandLevel level) => level switch
    {
        CommandLevel.Automated => "Automated",
        CommandLevel.Helm => "Helm",
        CommandLevel.Ship => "Ship",
        CommandLevel.Well => "Well",
        CommandLevel.System => "System",
        _ => "Sector",
    };

    public static string Word(FlagReach reach) => reach switch
    {
        FlagReach.Well => "Well",
        FlagReach.System => "System",
        FlagReach.Sector => "Sector",
        _ => "none",
    };

    /// <summary>"this body", "this well", "this system", "this system + 1 jump", "this system + 2 jumps".</summary>
    public static string ReachWords(CommandSpanKind reach) => reach switch
    {
        CommandSpanKind.Well => "this well",
        CommandSpanKind.System => "this system",
        CommandSpanKind.Neighbor => "this system + 1 jump",
        CommandSpanKind.Sector => "this system + 2 jumps",
        _ => "this body",
    };

    // ---------------- parts ----------------

    public static bool IsShipBridge(ComponentDesign design) => ShipCrew.IsBridge(design);

    public static bool IsFlagBridge(ComponentDesign design)
        => design != null && design.TryGetAttribute<FlagBridgeAtb>(out var flag) && flag.Reach != FlagReach.None;

    public static bool IsCreature(Entity unit) => unit != null && unit.HasDataBlob<ThrumbroodDB>();

    /// <summary>True for a ship with parts and no Ship Bridge. Thrumbrood creatures are never automated here: they have minds.</summary>
    public static bool IsAutomated(Entity unit) => !IsCreature(unit) && ShipCrew.Automated(unit);

    /// <summary>
    /// The Ship Bridge: whether there is one (any command or operations room), and whether a captain can run the ship from one, a working
    /// room with a Captain seat. A ship with no parts at all (a test ship) has a working one.
    /// </summary>
    public static (bool has, bool working) ShipBridgeOf(Entity ship)
    {
        if (ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.AllComponents.Count > 0)
        {
            bool has = false, working = false;
            foreach (var part in instances.AllComponents.Values)
            {
                if (part.Design == null || !IsShipBridge(part.Design))
                    continue;
                has = true;
                if (part.IsWorking && OfficerSeatsDB.HasCaptainSeat(part.Design))
                    working = true;
            }
            return (has, working);
        }
        return (true, true);
    }

    /// <summary>Whether any room aboard, working or not, has a Captain seat. True for a ship with no parts at all (a test ship).</summary>
    public static bool HasCaptainSeat(Entity ship)
        => !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0
           || instances.AllComponents.Values.Any(part => part.Design != null && OfficerSeatsDB.HasCaptainSeat(part.Design));

    /// <summary>
    /// The widest working Flag Bridge on <paramref name="holder"/> and the widest mounted one. Read from the parts; an entity with no
    /// Flag Bridge part reads its <see cref="FlagBridgeDB"/> (test ships).
    /// </summary>
    public static (FlagReach mounted, FlagReach working) FlagBridgeOf(Entity holder)
    {
        var mounted = FlagReach.None;
        var working = FlagReach.None;
        if (holder == null)
            return (mounted, working);
        if (holder.TryGetDataBlob<ComponentInstancesDB>(out var instances))
        {
            foreach (var part in instances.AllComponents.Values)
            {
                if (part.Design == null || !part.Design.TryGetAttribute<FlagBridgeAtb>(out var flag) || flag.Reach == FlagReach.None)
                    continue;
                if (flag.Reach > mounted)
                    mounted = flag.Reach;
                if (part.IsWorking && flag.Reach > working)
                    working = flag.Reach;
            }
        }
        if (mounted == FlagReach.None && holder.TryGetDataBlob<FlagBridgeDB>(out var db))
        {
            mounted = db.Rated;
            working = db.Working ? db.Rated : FlagReach.None;
        }
        return (mounted, working);
    }

    public static bool TryGetFlagOfficer(Entity holder, out Entity officer, out CommanderDB db)
    {
        officer = null!;
        db = null!;
        return holder != null && holder.TryGetDataBlob<FlagBridgeDB>(out var flag) && flag.FlagOfficerID >= 0
               && holder.Manager != null
               && holder.Manager.TryGetGlobalEntityById(flag.FlagOfficerID, out officer)
               && officer.TryGetDataBlob(out db);
    }

    /// <summary>The level a holder's own Flag Bridge gives: its working rating capped at the Flag Officer's rank. Ship when it gives none.</summary>
    public static CommandLevel FlagLevelOf(Entity holder)
    {
        var (_, working) = FlagBridgeOf(holder);
        if (working == FlagReach.None || !TryGetFlagOfficer(holder, out _, out var officer))
            return CommandLevel.Ship;
        var rank = RankReach(officer.Rank);
        return LevelOf(working <= rank ? working : rank);
    }

    static bool TryGetEntity(Entity near, int id, out Entity found)
    {
        found = null!;
        return id >= 0 && near.Manager != null && near.Manager.TryGetGlobalEntityById(id, out found) && found.IsValid;
    }

    public static Entity? FlagshipOf(Entity fleet)
        => fleet.TryGetDataBlob<FleetDB>(out var db) && TryGetEntity(fleet, db.FlagShipID, out var ship) ? ship : null;

    /// <summary>The fleet's HQ when it is an own ship in the fleet's system (the flagship's, or the first member ship's).</summary>
    public static Entity? HeadquartersOf(Entity fleet)
    {
        if (!fleet.TryGetDataBlob<FleetDB>(out var db) || !TryGetEntity(fleet, db.HeadquartersID, out var hq))
            return null;
        if (hq.FactionOwnerID != fleet.FactionOwnerID)
            return null;
        var anchor = FlagshipOf(fleet) ?? db.Children.FirstOrDefault(c => c.HasDataBlob<ShipInfoDB>());
        if (anchor != null && anchor.Manager != hq.Manager)
            return null;
        return hq;
    }

    /// <summary>The ship or station whose Flag Bridge runs <paramref name="fleet"/> now (flagship first, then the HQ), or null.</summary>
    public static Entity? FlagHolderOf(Entity fleet, out bool fromHeadquarters)
    {
        fromHeadquarters = false;
        var flagship = FlagshipOf(fleet);
        if (flagship != null && FlagLevelOf(flagship) >= CommandLevel.Well)
            return flagship;
        var hq = HeadquartersOf(fleet);
        if (hq != null && FlagLevelOf(hq) >= CommandLevel.Well)
        {
            fromHeadquarters = true;
            return hq;
        }
        return null;
    }

    /// <summary>True when a working Flag Bridge with a Flag Officer runs the fleet (its flagship's or its HQ's).</summary>
    public static bool HasWorkingFlag(Entity fleet) => fleet != null && fleet.HasDataBlob<FleetDB>() && FlagHolderOf(fleet, out _) != null;

    // ---------------- the level ----------------

    /// <summary>A Thrumbrood creature's mind: larva Ship, stage 8 and up Well, the queen System.</summary>
    public static CommandLevel CreatureLevel(ThrumbroodDB db)
    {
        if (db.IsQueen)
            return CommandLevel.System;
        return db.Stage >= CreatureWellStage ? CommandLevel.Well : CommandLevel.Ship;
    }

    /// <summary>A unit's own level, ignoring any fleet above it.</summary>
    public static CommandLevel OwnLevel(Entity unit)
    {
        if (unit == null)
            return CommandLevel.Helm;
        if (unit.TryGetDataBlob<ThrumbroodDB>(out var creature))
            return CreatureLevel(creature);
        if (unit.HasDataBlob<FleetDB>())
        {
            var holder = FlagHolderOf(unit, out _);
            if (holder != null)
                return FlagLevelOf(holder);
            var flagship = FlagshipOf(unit);
            // No flagship, or an automated one the engine picked (it has no chair to read): the ships run on their own captains.
            if (flagship == null || IsAutomated(flagship))
                return CommandLevel.Ship;
            return Lower(ShipChairLevel(flagship), CommandLevel.Ship);
        }
        if (!unit.HasDataBlob<ShipInfoDB>())
            return CommandLevel.Ship;
        var chair = ShipChairLevel(unit);
        if (chair < CommandLevel.Ship)
            return chair;
        return Higher(chair, FlagLevelOf(unit));
    }

    /// <summary>Automated, Helm or Ship: the Ship Bridge and its chair only.</summary>
    static CommandLevel ShipChairLevel(Entity ship)
    {
        if (ship.TryGetDataBlob<ThrumbroodDB>(out var creature))
            return Lower(CreatureLevel(creature), CommandLevel.Ship);
        if (IsAutomated(ship))
            return CommandLevel.Automated;
        var (has, working) = ShipBridgeOf(ship);
        if (!has)
            return CommandLevel.Automated;
        if (!working || !ShipCrew.HasCaptain(ship))
            return CommandLevel.Helm;
        return CommandLevel.Ship;
    }

    /// <summary>
    /// The unit's level with every fleet above it (that has a flagship or an HQ) as a ceiling. The ceiling caps reach only: it never
    /// takes a unit below Ship, so a captain keeps their ship goals in a fleet whose flagship's chair is empty.
    /// </summary>
    public static CommandLevel LevelOf(Entity unit)
    {
        var own = OwnLevel(unit);
        if (own <= CommandLevel.Ship || unit == null || IsCreature(unit))
            return own;
        return Lower(own, Higher(CommandLevel.Ship, ParentCeiling(unit)));
    }

    /// <summary>The lowest own level of the fleets above <paramref name="unit"/> that have a flagship or HQ; Sector when none caps it.</summary>
    public static CommandLevel ParentCeiling(Entity unit)
    {
        var ceiling = CommandLevel.Sector;
        if (unit == null)
            return ceiling;
        var seen = new HashSet<int> { unit.Id };
        var node = unit.HasDataBlob<FleetDB>() ? ParentFleetOf(unit) : HoldingFleetOf(unit);
        while (node != null && ceiling > CommandLevel.Ship && seen.Add(node.Id))
        {
            if (FlagshipOf(node) != null || HeadquartersOf(node) != null)
                ceiling = Lower(ceiling, Higher(CommandLevel.Ship, OwnLevel(node)));
            node = ParentFleetOf(node);
        }
        return ceiling;
    }

    static Entity? ParentFleetOf(Entity fleet)
    {
        if (!fleet.TryGetDataBlob<FleetDB>(out var db) || db.Parent == null || db.Parent == Entity.InvalidEntity)
            return null;
        return db.Parent.HasDataBlob<FleetDB>() ? db.Parent : null;
    }

    /// <summary>The fleet with <paramref name="ship"/> among its direct children, or null.</summary>
    public static Entity? HoldingFleetOf(Entity ship)
    {
        if (ship.Manager == null)
            return null;
        var managers = new List<EntityManager> { ship.Manager };
        if (ship.Manager.Game?.GlobalManager is { } global && global != ship.Manager)
            managers.Add(global);
        foreach (var manager in managers)
        {
            foreach (var fleet in manager.GetAllEntitiesWithDataBlob<FleetDB>())
            {
                if (fleet.FactionOwnerID != ship.FactionOwnerID || !fleet.TryGetDataBlob<FleetDB>(out var db))
                    continue;
                foreach (var child in db.Children)
                {
                    if (child.Id == ship.Id)
                        return fleet;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="ship"/> takes a goal handed down by <paramref name="fleet"/>. An automated ship follows hand-downs from
    /// a working Flag Bridge only; every other ship follows its fleet.
    /// </summary>
    public static bool FollowsFleet(Entity ship, Entity fleet)
    {
        if (ship == null || IsCreature(ship))
            return true;
        if (IsAutomated(ship))
            return HasWorkingFlag(fleet);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="ship"/> takes a logistics hand-down (move goods, deliver, bootstrap, parcels): a captained ship always,
    /// and any member (automated or empty chair) when a working Flag Bridge runs the fleet.
    /// </summary>
    public static bool TakesLogisticsHandDown(Entity ship, Entity fleet)
    {
        if (ship == null)
            return false;
        if (IsCreature(ship))
            return true;
        if (!IsAutomated(ship) && ShipCrew.HasCaptain(ship))
            return true;
        return HasWorkingFlag(fleet);
    }

    // ---------------- the state, as the UI shows it ----------------

    public static CommandState StateOf(Entity unit)
    {
        bool isFleet = unit.HasDataBlob<FleetDB>();
        var own = OwnLevel(unit);
        var level = LevelOf(unit);
        Entity? holder = null;
        bool fromHq = false;
        if (isFleet)
            holder = FlagHolderOf(unit, out fromHq);
        else if (FlagLevelOf(unit) >= CommandLevel.Well)
            holder = unit;
        var flagSource = holder ?? (isFleet ? FlagshipOf(unit) ?? HeadquartersOf(unit) : unit);
        var (mounted, working) = flagSource == null ? (FlagReach.None, FlagReach.None) : FlagBridgeOf(flagSource);
        int rank = flagSource != null && TryGetFlagOfficer(flagSource, out _, out var officer) ? officer.Rank : 0;

        return new CommandState
        {
            Level = level,
            OwnLevel = own,
            SurveyReach = SurveyReach(level),
            TradeReach = TradeReach(level),
            Line = LineOf(unit, level, holder, fromHq),
            Limit = LimitOf(unit, level, own, mounted, working, rank, isFleet),
            IsFleet = isFleet,
            IsCreature = IsCreature(unit),
            FlagRated = mounted,
            FlagWorking = working != FlagReach.None,
            FlagOfficerRank = rank,
            FlagHolder = holder,
            FlagFromHeadquarters = fromHq,
        };
    }

    static string LineOf(Entity unit, CommandLevel level, Entity? holder, bool fromHq)
    {
        if (unit.TryGetDataBlob<ThrumbroodDB>(out var creature))
            return creature.IsQueen ? "Mind: the queen thinks for the whole system." : "Mind: stage " + creature.Stage + ", needs no captain.";
        string prefix = Word(level) + ". ";
        if (holder != null && TryGetFlagOfficer(holder, out var officerEntity, out var officer))
        {
            string where = fromHq ? " at HQ " + NameOf(holder) : holder.HasDataBlob<FleetDB>() || unit.Id == holder.Id ? "" : " on " + NameOf(holder);
            return prefix + "Flag Officer " + RankTitle(officerEntity, officer) + " " + officer.Name + where + " runs the fleet.";
        }
        return level switch
        {
            CommandLevel.Automated => prefix + "No Ship Bridge: follows a Flag Bridge's fleet, fire control only.",
            CommandLevel.Helm => prefix + (unit.HasDataBlob<FleetDB>() ? "The flagship's chair is empty: plot actions." : HelmWhy(unit) + ": plot actions."),
            _ => prefix + (unit.HasDataBlob<FleetDB>() ? "No Flag Bridge: each ship runs on its own captain." : "The captain runs this ship."),
        };
    }

    static string HelmWhy(Entity ship)
    {
        if (!HasCaptainSeat(ship))
            return "No Captain seat";
        var (_, working) = ShipBridgeOf(ship);
        return working ? "Empty chair" : "Ship Bridge disabled";
    }

    /// <summary>
    /// What holds the reach down, and what would widen it. "Fleet reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."
    /// </summary>
    static string LimitOf(Entity unit, CommandLevel level, CommandLevel own, FlagReach mounted, FlagReach working, int rank, bool isFleet)
    {
        if (IsCreature(unit) || level < CommandLevel.Ship)
            return "";
        string who = isFleet ? "Fleet reach: " : "Reach: ";
        if (own > level)
            return who + Word(level) + ", limited by the fleet above (" + Word(own) + " on its own).";
        if (level < CommandLevel.Well)
        {
            if (!isFleet && mounted == FlagReach.None)
                return "";
            if (mounted == FlagReach.None)
                return who + "Ship, no Flag Bridge. Fit a Command Room with a rated Flag Deck on the flagship (or name an HQ with one) and seat a Flag Officer for fleet goals.";
            if (working == FlagReach.None)
                return who + "Ship, the Flag Bridge is disabled. Repair it for fleet goals.";
            return who + "Ship, no Flag Officer. Seat a Flag Officer for fleet goals.";
        }
        var rankReach = RankReach(rank);
        if (working > rankReach)
        {
            var next = (FlagReach)((int)rankReach + 1);
            return who + Word(level) + ", limited by Flag Officer rank " + rank + "; needs rank " + RankFor(next) + " for " + Word(next) + ".";
        }
        if (working < FlagReach.Sector)
            return who + Word(level) + ", limited by the Flag Bridge (rated " + Word(working) + ").";
        return "";
    }

    // ---------------- the gate ----------------

    /// <summary>
    /// What each API command needs. Plotted: the Helm actions (geo/grav survey and jump are plotted on an empty chair and become
    /// goals under a captain, which the translator checks as ship goals). Ship goals: one ship's own goals. Fleet goals: fleet
    /// logistics and hub-and-spoke. Fire control is always allowed. Everything else is housekeeping.
    /// </summary>
    public static OrderKind KindOf(Pulsar4X.Api.GameCommand command) => command switch
    {
        Pulsar4X.Api.NewtonThrustCommand or Pulsar4X.Api.WarpMoveCommand or Pulsar4X.Api.GoToBodyCommand
            or Pulsar4X.Api.WarpToBodyCommand or Pulsar4X.Api.CirculariseCommand or Pulsar4X.Api.ChangeAltitudeCommand
            or Pulsar4X.Api.MatchOrbitCommand or Pulsar4X.Api.TransferFromWindowCommand
            or Pulsar4X.Api.QueueMoveGoodsCommand or Pulsar4X.Api.LoadGoodsCommand or Pulsar4X.Api.UnloadGoodsCommand
            or Pulsar4X.Api.WaitUntilCommand or Pulsar4X.Api.WaitForDurationCommand or Pulsar4X.Api.WaitForStockCommand
            or Pulsar4X.Api.GeoSurveyCommand or Pulsar4X.Api.GravSurveyCommand or Pulsar4X.Api.JumpCommand
            or Pulsar4X.Api.TowShipCommand
            => OrderKind.Plotted,
        Pulsar4X.Api.MoveToBodyCommand or Pulsar4X.Api.MineAsteroidsCommand or Pulsar4X.Api.RefuelAtCommand
            or Pulsar4X.Api.TradeCommand or Pulsar4X.Api.FreighterCommand or Pulsar4X.Api.MoveGoodsCommand
            or Pulsar4X.Api.BootstrapColonyCommand or Pulsar4X.Api.ClaimHaulCommand or Pulsar4X.Api.HaulPairCommand
            or Pulsar4X.Api.TradePairCommand or Pulsar4X.Api.PassengersCommand
            => OrderKind.ShipGoal,
        Pulsar4X.Api.FleetTradeCommand or Pulsar4X.Api.FleetFreighterCommand or Pulsar4X.Api.FleetHaulContractCommand
            or Pulsar4X.Api.FleetMoveGoodsCommand or Pulsar4X.Api.FleetBootstrapCommand or Pulsar4X.Api.FleetHubAndSpokeCommand
            or Pulsar4X.Api.FleetPassengersCommand or Pulsar4X.Api.SurveySystemCommand
            => OrderKind.FleetGoal,
        Pulsar4X.Api.SetFireControlWeaponsCommand or Pulsar4X.Api.SetFireControlTargetCommand or Pulsar4X.Api.AssignOrdnanceCommand
            or Pulsar4X.Api.SetFireModeCommand or Pulsar4X.Api.SetPointDefenceSettingsCommand
            => OrderKind.FireControl,
        _ => OrderKind.Housekeeping,
    };

    /// <summary>The gate for one API command: <see cref="Check(Entity, OrderKind)"/> with <see cref="KindOf"/>.</summary>
    public static GateResult Check(Entity unit, Pulsar4X.Api.GameCommand command)
    {
        // A hull in tow loads, surveys and fires as ever; it only goes nowhere by itself.
        if (Pulsar4X.Towing.Tow.TugOf(unit) is { } tug
            && command is Pulsar4X.Api.NewtonThrustCommand or Pulsar4X.Api.WarpMoveCommand or Pulsar4X.Api.GoToBodyCommand
                or Pulsar4X.Api.WarpToBodyCommand or Pulsar4X.Api.CirculariseCommand or Pulsar4X.Api.ChangeAltitudeCommand
                or Pulsar4X.Api.MatchOrbitCommand or Pulsar4X.Api.TransferFromWindowCommand or Pulsar4X.Api.JumpCommand
                or Pulsar4X.Api.TowShipCommand or Pulsar4X.Api.MoveToBodyCommand)
            return GateResult.Refuse($"In tow behind {tug.GetName(unit.FactionOwnerID)}: it goes where its tug goes.", "Release the tow first.");
        return Check(unit, KindOf(command));
    }

    /// <summary>Whether <paramref name="unit"/> can take an order of <paramref name="kind"/>, with the cause and the fix when it cannot.</summary>
    public static GateResult Check(Entity unit, OrderKind kind)
    {
        if (unit == null || kind is OrderKind.Housekeeping or OrderKind.FireControl)
            return GateResult.Ok;
        bool isFleet = unit.HasDataBlob<FleetDB>();
        if (!isFleet && !unit.HasDataBlob<ShipInfoDB>())
            return GateResult.Ok;

        // A Thrumbrood creature thinks at its own mind level and runs its own AI: it is never an automated ship, and no one orders it.
        if (IsCreature(unit))
            return GateResult.Refuse(CreatureCause, CreatureFix);

        if (Stations.IsStation(unit))
            return GateResult.Refuse(Stations.CannotMove, "Ships come to it; its own shuttles move cargo in their reach.");

        var level = LevelOf(unit);
        switch (kind)
        {
            case OrderKind.Plotted:
                if (isFleet || level >= CommandLevel.Helm)
                    return GateResult.Ok;
                return RefuseAutomated();
            case OrderKind.ShipGoal:
                if (level >= CommandLevel.Ship)
                    return GateResult.Ok;
                if (level == CommandLevel.Automated)
                    return RefuseAutomated();
                if (isFleet)
                    return GateResult.Refuse("Helm: the flagship's chair is empty, so the fleet takes no goals.",
                        "Seat a captain on the flagship, or seat a Flag Officer on a Flag Bridge; until then plot actions.");
                if (!HasCaptainSeat(unit))
                    return GateResult.Refuse("Helm: no room on this ship has a Captain seat, so the ship takes no goals.",
                        "Fit a bridge with a Captain seat; until then plot an action instead.");
                if (!ShipBridgeOf(unit).working)
                    return GateResult.Refuse("Helm: the Ship Bridge is disabled, so the ship takes no goals.",
                        "Repair the Ship Bridge; until then plot an action instead.");
                return GateResult.Refuse("Helm: this ship has no captain.", "Seat a captain, or plot an action instead.");
            case OrderKind.FleetGoal:
                if (level >= CommandLevel.Well)
                    return GateResult.Ok;
                if (!isFleet)
                    return level == CommandLevel.Automated
                        ? RefuseAutomated()
                        : GateResult.Refuse("Fleet goals need a fleet run by a Flag Bridge.",
                            "Put this ship in a fleet whose flagship or HQ has a working Flag Bridge (a Command Room with a rated Flag Deck) with a Flag Officer.");
                return RefuseNoFlag(unit);
        }
        return GateResult.Ok;
    }

    public const string CreatureCause = "A Thrumbrood creature follows its own mind (larva Ship, stage 8 and up Well, the queen System) and takes no orders.";
    public const string CreatureFix = "Nothing commands a creature: watch it, fight it, or leave it be.";

    public const string AutomatedCause = Pulsar4X.Api.CrewText.AutomatedCause;
    public const string AutomatedFix = Pulsar4X.Api.CrewText.AutomatedFix;

    static GateResult RefuseAutomated() => GateResult.Refuse(AutomatedCause, AutomatedFix);

    static GateResult RefuseNoFlag(Entity fleet)
    {
        if (OwnLevel(fleet) >= CommandLevel.Well)
            return GateResult.Refuse("The fleet above limits this fleet to its ships' own captains.",
                "Widen the fleet above, or take this fleet out of it.");
        foreach (var holder in new[] { FlagshipOf(fleet), HeadquartersOf(fleet) })
        {
            if (holder == null)
                continue;
            var (mounted, working) = FlagBridgeOf(holder);
            if (mounted == FlagReach.None)
                continue;
            if (working == FlagReach.None)
                return GateResult.Refuse("The Flag Bridge on " + NameOf(holder) + " is disabled: the fleet runs on its ships' own captains.",
                    "Repair the Flag Bridge.");
            if (!TryGetFlagOfficer(holder, out _, out _))
                return GateResult.Refuse("No Flag Officer sits the Flag Bridge on " + NameOf(holder) + ".",
                    "Seat a Flag Officer (Navy, any rank for Well, rank " + SystemFlagRank + " for System, rank " + SectorFlagRank + " for Sector).");
        }
        return GateResult.Refuse("No Flag Bridge: this fleet runs on its ships' own captains and takes no fleet goals.",
            "Fit a Command Room with a rated Flag Deck on the flagship, or name a station with one as the fleet's HQ, and seat a Flag Officer.");
    }

    /// <summary>The refusal for a target outside reach: the reach the unit has, and what would widen it.</summary>
    public static GateResult RefuseReach(Entity unit, bool trade)
    {
        var level = LevelOf(unit);
        var reach = trade ? TradeReach(level) : SurveyReach(level);
        string what = (trade ? "Trade reach is " : "Survey reach is ") + ReachWords(reach) + " (" + Word(level) + ")";
        string fix;
        if (level < CommandLevel.Well)
            fix = "Fleet goals reach further: fit a Command Room with a rated Flag Deck and seat a Flag Officer.";
        else
        {
            var state = StateOf(unit);
            fix = state.Limit.Length > 0 ? state.Limit : "The reach is already the widest.";
        }
        return GateResult.Refuse("The target is outside this " + (unit.HasDataBlob<FleetDB>() ? "fleet's" : "ship's") + " reach. " + what + ".", fix);
    }

    // ---------------- Flag Officer autofill ----------------

    /// <summary>
    /// The "Flag Officer fills captains" checkbox: fills the empty captain chairs under the Flag Officer (the flagship's own chair and the
    /// member ships' chairs of every fleet the holder runs) from the faction's free Navy officers, highest rank first, ties by id.
    /// Never unseats anyone and never moves an officer between ships. Returns how many chairs were filled.
    /// </summary>
    public static int Autofill(Entity holder)
    {
        if (holder?.Manager?.Game is not Game game || !holder.TryGetDataBlob<FlagBridgeDB>(out var flag)
            || !flag.AutofillCaptains || flag.FlagOfficerID < 0)
            return 0;
        var chairs = new List<Entity>();
        if (holder.HasDataBlob<ShipInfoDB>())
            chairs.Add(holder);
        foreach (var fleet in FleetsRunBy(holder))
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            foreach (var child in fleetDB.Children)
                if (child.HasDataBlob<ShipInfoDB>() && !chairs.Any(c => c.Id == child.Id))
                    chairs.Add(child);
        }

        var free = FreeNavyOfficers(game, holder.FactionOwnerID);
        int filled = 0;
        foreach (var ship in chairs)
        {
            if (free.Count == 0)
                break;
            if (!CanTakeCaptain(ship))
                continue;
            var officer = free[0];
            free.RemoveAt(0);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID = officer.Id;
            if (!officer.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
            commanderDB.AssignedTo = ship.Id;
            ShipCrew.SyncCaptain(ship);
            ShipLogBook.NoteTookPost(ship, officer, ship.StarSysDateTime, "command");
            filled++;
        }
        return filled;
    }

    /// <summary>An empty chair on a working Ship Bridge with an officer slot.</summary>
    static bool CanTakeCaptain(Entity ship)
    {
        if (IsCreature(ship) || IsAutomated(ship) || ShipCrew.HasCaptain(ship) || !HasCaptainSeat(ship))
            return false;
        if (ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.AllComponents.Count > 0
            && ShipCrew.SplitOf(ship).OfficerSlots < 1)
            return false;
        return true;
    }

    /// <summary>The fleets whose flagship or HQ is <paramref name="holder"/>.</summary>
    public static List<Entity> FleetsRunBy(Entity holder)
    {
        var found = new List<Entity>();
        if (holder.Manager?.Game is not Game game)
            return found;
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        foreach (var manager in managers)
            foreach (var fleet in manager.GetAllEntitiesWithDataBlob<FleetDB>())
            {
                if (fleet.FactionOwnerID != holder.FactionOwnerID || found.Any(f => f.Id == fleet.Id))
                    continue;
                if (!fleet.TryGetDataBlob<FleetDB>(out var db)) throw new KeyNotFoundException(nameof(FleetDB));
                if (db.FlagShipID == holder.Id || db.HeadquartersID == holder.Id)
                    found.Add(fleet);
            }
        return found;
    }

    /// <summary>Navy officers of the faction in no seat, on no course: highest rank first, then by id.</summary>
    public static List<Entity> FreeNavyOfficers(Game game, int factionId)
    {
        var seated = SeatedOfficerIds(game);
        var list = new List<Entity>();
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        foreach (var manager in managers)
            foreach (var person in manager.GetAllEntitiesWithDataBlob<CommanderDB>())
            {
                if (person.FactionOwnerID != factionId || list.Any(p => p.Id == person.Id))
                    continue;
                if (!person.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
                if (db.Type != CommanderTypes.Navy || db.AssignedTo >= 0 || seated.Contains(person.Id)
                    || NavalAcademyCourse.IsEnrolled(game, person.Id))
                    continue;
                list.Add(person);
            }
        return list.OrderByDescending(p => (p.TryGetDataBlob<CommanderDB>(out var pCommanderDB) ? pCommanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Rank).ThenBy(p => p.Id).ToList();
    }

    /// <summary>Every captain, Flag Officer and specialist seated anywhere (factory captains may not record AssignedTo).</summary>
    static HashSet<int> SeatedOfficerIds(Game game)
    {
        var seated = new HashSet<int>();
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        foreach (var manager in managers)
        {
            foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                if (shipShipInfoDB.CommanderID >= 0)
                {
                    if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                    seated.Add(shipInfoDB.CommanderID);
                }
            }
            foreach (var holder in manager.GetAllEntitiesWithDataBlob<FlagBridgeDB>())
            {
                if (!holder.TryGetDataBlob<FlagBridgeDB>(out var flagBridgeDB)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
                if (flagBridgeDB.FlagOfficerID >= 0)
                {
                    if (!holder.TryGetDataBlob<FlagBridgeDB>(out var holderFlagBridgeDB)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
                    seated.Add(holderFlagBridgeDB.FlagOfficerID);
                }
            }
            foreach (var holder in manager.GetAllEntitiesWithDataBlob<OfficerSeatsDB>())
                seated.UnionWith(OfficerSeatsDB.OfficersOn(holder));
        }
        return seated;
    }

    /// <summary>Empties every flag seat <paramref name="officerId"/> holds except on <paramref name="exceptId"/>. Returns the holders vacated.</summary>
    public static List<Entity> ClearFlagSeatsOf(Game game, int officerId, int exceptId = -1)
    {
        var vacated = new List<Entity>();
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        foreach (var manager in managers)
            foreach (var holder in manager.GetAllEntitiesWithDataBlob<FlagBridgeDB>())
            {
                if (!holder.TryGetDataBlob<FlagBridgeDB>(out var db)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
                if (holder.Id == exceptId || db.FlagOfficerID != officerId)
                    continue;
                db.FlagOfficerID = -1;
                vacated.Add(holder);
            }
        return vacated;
    }

    // ---------------- words ----------------

    static string NameOf(Entity entity)
    {
        if (entity.TryGetDataBlob<NameDB>(out var name))
        {
            string text = name.GetName(entity.FactionOwnerID);
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }
        return "#" + entity.Id;
    }

    static string RankTitle(Entity commander, CommanderDB db)
    {
        if (db.Type == CommanderTypes.Navy
            && commander.Manager?.Game is Game game
            && game.Themes != null
            && game.Themes.TryGetValue(game.Settings.CurrentTheme, out var theme)
            && theme.NavyRanks != null
            && theme.NavyRanks.TryGetValue(db.Rank, out var title)
            && !string.IsNullOrWhiteSpace(title))
            return title;
        return "Rank " + db.Rank;
    }
}

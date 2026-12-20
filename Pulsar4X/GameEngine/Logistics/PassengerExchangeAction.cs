using System;
using System.Globalization;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

public enum PassengerSide
{
    Board,
    Land,
}

/// <summary>
/// One in-range passenger exchange for the Passengers goal. Board takes people waiting at the colony for
/// <see cref="OtherColonyId"/> (its passenger ledger, <see cref="ColonyMigrationDB"/>) aboard; Land puts the people aboard
/// down as that colony's population and pays the carrier's faction <see cref="SpeciesCargo.FareCreditsPerPerson"/> a head.
/// <see cref="PassengerAdapter"/> moves the people. No market and no Logistics Office is involved. Does not move the ship.
/// </summary>
public class PassengerExchangeAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name => "Passengers";

    public override string Details => _details;

    string _details = "";

    [JsonProperty]
    public int ColonyId { get; set; }

    /// <summary>Board: the destination the people are waiting for. Land: the origin they came from.</summary>
    [JsonProperty]
    public int OtherColonyId { get; set; }

    [JsonProperty]
    public int SpeciesId { get; set; }

    [JsonProperty]
    public PassengerSide Side { get; set; }

    [JsonProperty]
    public long RequestedUnits { get; set; }

    internal override Entity EntityCommanding => _entityCommanding!;

    public static PassengerExchangeAction Create(Entity ship, int colonyId, int otherColonyId, int speciesId, PassengerSide side, long units)
    {
        return new PassengerExchangeAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            ColonyId = colonyId,
            OtherColonyId = otherColonyId,
            SpeciesId = speciesId,
            Side = side,
            RequestedUnits = units,
            CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
        };
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (_isFinished)
            return;
        var ship = _entityCommanding;
        if (ship == null)
        {
            Fail("No ship");
            return;
        }

        var game = ship.Manager.Game;
        if (!game.GlobalManager.TryGetGlobalEntityById(ColonyId, out var colony) || !colony.HasDataBlob<ColonyInfoDB>())
        {
            Fail("No colony");
            return;
        }
        if (!FactionStanceRules.CanTrade(game, ship.FactionOwnerID, colony.FactionOwnerID))
        {
            Fail("Trade is not mutual.");
            return;
        }
        if (!MarketExchangeAction.InRange(ship, colony))
        {
            Fail("Out of range");
            return;
        }
        // Boarding keeps the origin colony's own instance of the species, the way a hold keys another faction's migrants;
        // landing finds whatever instance the people aboard are kept under.
        int knownBy = Side == PassengerSide.Board ? colony.FactionOwnerID : ship.FactionOwnerID;
        if (!TryPeople(game, knownBy, ship, out var people))
        {
            Fail("Unknown species");
            return;
        }

        long requested = Math.Max(0, RequestedUnits);
        if (Side == PassengerSide.Board)
        {
            long waiting = MigrationBook.Waiting(colony, OtherColonyId, SpeciesId);
            long wanted = Math.Min(requested, waiting);
            // Places at the destination are taken by orders and pickups: never board more than it can still accept.
            bool capped = false;
            if (wanted > 0 && game.GlobalManager.TryGetGlobalEntityById(OtherColonyId, out var destination)
                && destination.HasDataBlob<ColonyInfoDB>())
            {
                long places = MigrationPlanner.PlacesLeft(destination, SpeciesId, ship, colony);
                if (places < wanted)
                {
                    wanted = places;
                    capped = true;
                }
            }
            long boarded = wanted > 0 ? PassengerAdapter.Board(colony, ship, people, wanted) : 0;
            MigrationBook.Boarded(colony, OtherColonyId, SpeciesId, boarded);
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(ship);
            // Somebody else's ship took them first: nothing to do, not a failed order. The goal plans again.
            _details = boarded > 0 ? "Boarded " + Count(boarded)
                : capped ? "The destination's places are already taken" : "Nobody waiting";
            _isFinished = true;
            // The people aboard are now committed to the destination: other origins' queues shrink to what is left.
            RefreshLedgers(colony, OtherColonyId);
            return;
        }

        long landed = PassengerAdapter.Land(colony, ship, people, requested);
        if (landed <= 0)
        {
            Fail("The colony is full.");
            return;
        }
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(ship);

        // Migrants pay the carrier on delivery only. Credits are created as income for the carrier's faction (a
        // civilian liner's owner, or the player); the exporting and importing colonies are not charged.
        if (SpeciesCargo.FareCreditsPerPerson > 0
            && game.Factions.TryGetValue(ship.FactionOwnerID, out var carrier)
            && carrier.TryGetDataBlob<FactionInfoDB>(out var carrierInfo))
        {
            decimal fare = SpeciesCargo.FareCreditsPerPerson * landed;
            carrierInfo.Money.AddIncome(atDateTime, TransactionCategory.Trade, $"passenger fare {SpeciesId} {landed}", fare);
        }
        _details = "Landed " + Count(landed);
        _isFinished = true;
        // Landed people are no longer committed, but they fill jobs and room: recount the queues.
        RefreshLedgers(colony, OtherColonyId);
    }

    /// <summary>Recount the passenger ledgers of the systems holding either colony, without adding a daily batch.</summary>
    static void RefreshLedgers(Entity colony, int otherColonyId)
    {
        MigrationBook.Refresh(colony.Manager, accrueVoluntary: false, signUp: false);
        if (colony.Manager.Game != null && colony.Manager.Game.GlobalManager.TryGetGlobalEntityById(otherColonyId, out var other)
            && other.Manager != null && other.Manager != colony.Manager)
            MigrationBook.Refresh(other.Manager, accrueVoluntary: false, signUp: false);
    }

    /// <summary>The species as <paramref name="factionId"/> knows it, under the instance the hold already keeps those people as.</summary>
    bool TryPeople(Game game, int factionId, Entity ship, out SpeciesCargo people)
    {
        people = null!;
        string id = SpeciesId.ToString(CultureInfo.InvariantCulture);
        if (!SpeciesCargo.EnsureKnown(game, factionId, id))
            return false;
        if (!game.Factions.TryGetValue(factionId, out var faction)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
            || info.Data.CargoGoods.GetAny(id) is not SpeciesCargo known)
            return false;
        ship.TryGetDataBlob<CargoStorageDB>(out var hold);
        people = (SpeciesCargo)SpeciesCargo.AsStoredIn(hold, known);
        return true;
    }

    static string Count(long people) => people.ToString("N0", CultureInfo.InvariantCulture);

    internal override bool IsFinished() => _isFinished;

    internal override bool IsValidCommand(Game game)
    {
        return CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding);
    }

    public override EntityAction Clone()
    {
        return new PassengerExchangeAction
        {
            ColonyId = ColonyId,
            OtherColonyId = OtherColonyId,
            SpeciesId = SpeciesId,
            Side = Side,
            RequestedUnits = RequestedUnits,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            ParentGoalId = ParentGoalId,
            UseActionLanes = UseActionLanes,
        };
    }

    void Fail(string message)
    {
        base.Fail(message);
        _details = message;
        _isFinished = true;
    }
}

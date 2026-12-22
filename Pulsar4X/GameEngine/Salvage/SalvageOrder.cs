using System;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Storage;

namespace Pulsar4X.Salvage;

/// <summary>
/// A salvage order for a ship (or, to study a part, a colony): start or stop stripping a wreck, claim a wreck's hull, pick up
/// lifeboats, or study a salvaged foreign part. Instant: the refusals are checked when it is given (<see cref="SalvageOps"/>,
/// <see cref="ReverseEngineering"/>), so a refused order is not queued and says why (<see cref="Refusal"/>).
/// </summary>
public class SalvageOrder : EntityAction
{
    public enum Kinds : byte
    {
        Salvage,
        StopSalvage,
        Claim,
        Rescue,
        Study,
        /// <summary>ADA-354: dig at precursor ruins on a body (<see cref="Artefacts"/>).</summary>
        RecoverArtefact,
    }

    [JsonProperty] public Kinds Kind { get; private set; }

    /// <summary>The wreck or lifeboats; for <see cref="Kinds.Study"/>, the part's component instance id.</summary>
    [JsonProperty] public int TargetId { get; private set; }

    /// <summary>Why the last order like this was refused (set by <see cref="IsValidCommand"/>), else null.</summary>
    [JsonIgnore] public string? Refusal { get; private set; }

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Name => "Salvage: " + Kind;
    public override string Details => Refusal ?? "";

    [JsonIgnore] Entity? _target;
    [JsonIgnore] ComponentInstance? _part;

    /// <summary>Gives the order; returns null when it was carried out, else why not.</summary>
    public static string? Give(Game game, int factionId, Entity commanded, Kinds kind, int targetId)
    {
        var order = new SalvageOrder
        {
            RequestingFactionGuid = factionId,
            EntityCommandingGuid = commanded.Id,
            CreatedDate = commanded.StarSysDateTime,
            Kind = kind,
            TargetId = targetId,
            UseActionLanes = false,
        };
        return game.OrderHandler.HandleOrder(order) ? null : order.Refusal ?? "The order was refused.";
    }

    internal override bool IsValidCommand(Game game)
    {
        Refusal = null;
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding))
        {
            Refusal = "That is not yours to command.";
            return false;
        }
        if (Kind == Kinds.StopSalvage)
            return true;
        if (Kind == Kinds.Study)
        {
            _part = _entityCommanding.TryGetDataBlob<CargoStorageDB>(out var store)
                ? store.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>().FirstOrDefault(c => c.ID == TargetId)
                : null;
            Refusal = _part == null ? ReverseEngineering.NotHeld : ReverseEngineering.StudyRefusal(_entityCommanding, _part);
            return Refusal == null;
        }
        if (!game.GlobalManager.TryGetGlobalEntityById(TargetId, out var target))
        {
            Refusal = "The target was not found.";
            return false;
        }
        _target = target;
        Refusal = Kind switch
        {
            Kinds.Salvage => SalvageOps.SalvageRefusal(_entityCommanding, target),
            Kinds.Claim => SalvageOps.ClaimRefusal(_entityCommanding, target),
            Kinds.Rescue => SalvageOps.RescueRefusal(_entityCommanding, target),
            Kinds.RecoverArtefact => Artefacts.RecoverRefusal(_entityCommanding, target),
            _ => "Unknown salvage order.",
        };
        return Refusal == null;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (IsRunning)
            return;
        switch (Kind)
        {
            case Kinds.Salvage: SalvageOps.StartSalvage(_entityCommanding, _target!); break;
            case Kinds.StopSalvage: SalvageOps.StopSalvage(_entityCommanding); break;
            case Kinds.Claim: SalvageOps.Claim(_entityCommanding, _target!); break;
            case Kinds.Rescue: SalvageOps.Rescue(_entityCommanding, _target!); break;
            case Kinds.Study: ReverseEngineering.Study(_entityCommanding, _part!); break;
            case Kinds.RecoverArtefact: Artefacts.StartRecovery(_entityCommanding, _target!); break;
        }
        IsRunning = true;
    }

    internal override bool IsFinished() => _isFinished = IsRunning;

    public override EntityAction Clone() => throw new NotImplementedException();
}

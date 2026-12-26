using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Salvage;

/// <summary>
/// Reverse engineering (docs/plans/wrecks-salvage-spec.md, spec item 6, changed by ADA-350). A salvaged foreign part can be installed
/// in a refit like any part in a yard's warehouse, or studied: the player's choice, which destroys the part. Studying teaches the
/// faction to build that one design (<see cref="Learn"/>): it joins the faction's component designs and what its industry can build.
/// No tech gains anything, and other designs on the same template stay as they were. Once per foreign design. A Thrumbrood organ gives
/// materials only and cannot be studied.
/// </summary>
public static class ReverseEngineering
{
    public const string NotForeign = "That part is of your own design: there is nothing to learn from it.";
    public const string OrganPart = "A Thrumbrood organ gives materials only: it cannot be reverse engineered.";
    public const string AlreadyStudied = "A part of this design has already been studied.";
    public const string NotHeld = "That part is not in this ship's hold or colony's warehouse.";

    /// <summary>The component type Thrumbrood organs carry (<see cref="Pulsar4X.Thrumbrood.ThrumbroodOrgans"/>).</summary>
    public const string OrganComponentType = "Thrumbrood Organ";

    public static bool IsOrgan(ComponentDesign design) => design.ComponentType == OrganComponentType;

    /// <summary>True when the design is not one of the faction's own.</summary>
    public static bool IsForeign(FactionInfoDB info, ComponentDesign design)
        => !info.ComponentDesigns.ContainsKey(design.UniqueID) && !info.InternalComponentDesigns.ContainsKey(design.UniqueID);

    public static string? StudyRefusal(Entity holder, ComponentInstance part)
    {
        var faction = holder.Manager.Game.Factions[holder.FactionOwnerID];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (IsOrgan(part.Design))
            return OrganPart;
        if (!holder.TryGetDataBlob<CargoStorageDB>(out var store) || store.GetUnitsStored(part, false) < 1)
            return NotHeld;
        if (SalvageFactionDB.Of(faction).StudiedDesigns.Contains(part.Design.UniqueID))
            return AlreadyStudied;
        if (!IsForeign(info, part.Design))
            return NotForeign;
        return null;
    }

    /// <summary>
    /// ADA-350: the faction can build <paramref name="design"/> from now on, and only it: it is added to the faction's component designs,
    /// its industry designs and its known cargo (moved out of the locked list if it was there). Researched: never a prototype.
    /// </summary>
    public static void Learn(FactionInfoDB info, ComponentDesign design)
    {
        info.InternalComponentDesigns[design.UniqueID] = design;
        info.IndustryDesigns[design.UniqueID] = design;
        info.Data.LockedCargoGoods.Remove(design);
        info.Data.CargoGoods.Add(design);
    }

    /// <summary>
    /// Studies (and so destroys) one foreign part from <paramref name="holder"/>'s storage: the faction learns to build its design
    /// (<see cref="Learn"/>), and the design is marked studied. False when refused (<see cref="StudyRefusal"/>).
    /// </summary>
    public static bool Study(Entity holder, ComponentInstance part)
    {
        if (StudyRefusal(holder, part) != null)
            return false;
        var faction = holder.Manager.Game.Factions[holder.FactionOwnerID];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!holder.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.RemoveCargoByUnit(part, 1);
        Learn(info, part.Design);
        SalvageFactionDB.Of(faction).StudiedDesigns.Add(part.Design.UniqueID);
        holder.Manager.Game.Events.Publish(Event.Create(EventType.SalvageReport, holder.StarSysDateTime,
            $"Engineers took apart a salvaged {part.Design.Name}: your industry can now build the {part.Design.Name}.",
            holder.FactionOwnerID, holder.Manager.ManagerID, holder.Id));
        return true;
    }
}

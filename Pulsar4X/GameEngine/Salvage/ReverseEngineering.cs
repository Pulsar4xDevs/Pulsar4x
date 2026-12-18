using System;
using System.Linq;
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
/// Reverse engineering (docs/plans/wrecks-salvage-spec.md, spec item 6). A salvaged foreign part can be installed in a refit like
/// any part in a yard's warehouse, or studied: the player's choice, which destroys the part. Studying gives
/// <see cref="WreckRules.ReverseEngineerShare"/> of the cost of the tech that unlocks the part's template (the next level of it the
/// faction has not researched), once per foreign design, and never completes the tech: progress stops one point short. A
/// Thrumbrood organ gives materials only and cannot be studied.
/// </summary>
public static class ReverseEngineering
{
    public const string NotForeign = "That part is of your own design: there is nothing to learn from it.";
    public const string OrganPart = "A Thrumbrood organ gives materials only: it cannot be reverse engineered.";
    public const string AlreadyStudied = "A part of this design has already been studied.";
    public const string NothingToLearn = "Your faction already has the technology behind this part.";
    public const string NotHeld = "That part is not in this ship's hold or colony's warehouse.";

    /// <summary>The component type Thrumbrood organs carry (<see cref="Pulsar4X.Thrumbrood.ThrumbroodOrgans"/>).</summary>
    public const string OrganComponentType = "Thrumbrood Organ";

    public static bool IsOrgan(ComponentDesign design) => design.ComponentType == OrganComponentType;

    /// <summary>True when the design is not one of the faction's own.</summary>
    public static bool IsForeign(FactionInfoDB info, ComponentDesign design)
        => !info.ComponentDesigns.ContainsKey(design.UniqueID) && !info.InternalComponentDesigns.ContainsKey(design.UniqueID);

    /// <summary>
    /// The tech whose next unresearched level unlocks the part's template for the faction, researchable ones first, then locked
    /// ones (by id); null when the faction already has the template.
    /// </summary>
    public static Tech? TechFor(FactionInfoDB info, ComponentDesign design)
    {
        if (string.IsNullOrEmpty(design.TemplateID))
            return null;
        bool Unlocks(Tech tech) => tech.Unlocks != null
            && tech.Unlocks.Any(u => u.Key > tech.Level && u.Value != null && u.Value.Contains(design.TemplateID));
        return info.Data.Techs.Values.Where(Unlocks).OrderBy(t => t.UniqueID, StringComparer.Ordinal).FirstOrDefault()
               ?? info.Data.LockedTechs.Values.Where(Unlocks).OrderBy(t => t.UniqueID, StringComparer.Ordinal).FirstOrDefault();
    }

    public static string? StudyRefusal(Entity holder, ComponentInstance part)
    {
        var faction = holder.Manager.Game.Factions[holder.FactionOwnerID];
        var info = faction.GetDataBlob<FactionInfoDB>();
        if (!holder.TryGetDataBlob<CargoStorageDB>(out var store) || store.GetUnitsStored(part, false) < 1)
            return NotHeld;
        if (IsOrgan(part.Design))
            return OrganPart;
        if (!IsForeign(info, part.Design))
            return NotForeign;
        if (SalvageFactionDB.Of(faction).StudiedDesigns.Contains(part.Design.UniqueID))
            return AlreadyStudied;
        if (TechFor(info, part.Design) == null)
            return NothingToLearn;
        return null;
    }

    /// <summary>Research points studying a part adds to <paramref name="tech"/> now: a quarter of its cost, stopped one short of finishing it.</summary>
    public static int PointsFor(Tech tech)
    {
        int add = (int)Math.Round(tech.ResearchCost * WreckRules.ReverseEngineerShare);
        int cap = Math.Max(tech.ResearchProgress, tech.ResearchCost - 1);
        return Math.Max(0, Math.Min(tech.ResearchProgress + add, cap) - tech.ResearchProgress);
    }

    /// <summary>
    /// Studies (and so destroys) one foreign part from <paramref name="holder"/>'s storage: its tech gains <see cref="PointsFor"/>, and
    /// the design is marked studied. Returns the points added, or -1 when refused (<see cref="StudyRefusal"/>).
    /// </summary>
    public static int Study(Entity holder, ComponentInstance part)
    {
        if (StudyRefusal(holder, part) != null)
            return -1;
        var faction = holder.Manager.Game.Factions[holder.FactionOwnerID];
        var info = faction.GetDataBlob<FactionInfoDB>();
        var tech = TechFor(info, part.Design)!;
        holder.GetDataBlob<CargoStorageDB>().RemoveCargoByUnit(part, 1);
        int points = PointsFor(tech);
        tech.ResearchProgress += points;
        SalvageFactionDB.Of(faction).StudiedDesigns.Add(part.Design.UniqueID);
        holder.Manager.Game.Events.Publish(Event.Create(EventType.SalvageReport, holder.StarSysDateTime,
            $"Engineers took apart a salvaged {part.Design.Name}: {points} research points towards {tech.DisplayName()} ({tech.ResearchProgress}/{tech.ResearchCost}).",
            holder.FactionOwnerID, holder.Manager.ManagerID, holder.Id));
        return points;
    }
}

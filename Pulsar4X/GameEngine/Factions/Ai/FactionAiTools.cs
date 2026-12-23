using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>Read-only helpers the planners share. Nothing here changes the game.</summary>
    internal static class FactionAiTools
    {
        /// <summary>
        /// A ship with no unfinished goal of its own and nothing queued. A given order stays on the ship once it is done
        /// (<see cref="AgentProcessor"/>), so a completed or failed goal counts as idle. So does a job the captain chose: an order
        /// replaces it, or the brain could no longer command its own ships.
        /// </summary>
        internal static bool IsIdle(Entity ship)
        {
            string? ownWorkId = null;
            if (ship.TryGetDataBlob<GoalsDB>(out var goals))
            {
                if (goals.ActiveGoal is { SelfChosen: true } own)
                    ownWorkId = own.Id;
                else if (Unfinished(goals.ActiveGoal) || Unfinished(goals.GivenGoal))
                    return false;
            }
            return !ship.TryGetDataBlob<ActionQueueDB>(out var orders)
                || orders.ActionList.All(action => ownWorkId != null && action.ParentGoalId == ownWorkId);
        }

        static bool Unfinished(Goal? goal) => goal != null && goal.Status is not (GoalStatus.Completed or GoalStatus.Failed);

        /// <summary>Units of a resource in the colony's warehouse.</summary>
        internal static long Stock(FactionInfoDB info, Entity colony, string resourceId)
        {
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage) || !LocalConstructionProcessor.TryResolve(info, resourceId, out var cargo))
                return 0;
            return storage.GetUnitsStored(cargo, false);
        }

        /// <summary>What the construction site's queued jobs still need of each resource.</summary>
        internal static Dictionary<string, long> SiteNeeds(Entity colony)
        {
            var needed = new Dictionary<string, long>(StringComparer.Ordinal);
            if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site))
                return needed;
            foreach (var job in site.BuildQueue)
            {
                if (job.ResourcesRemaining == null)
                    continue;
                foreach (var (id, remaining) in job.ResourcesRemaining)
                {
                    if (remaining > 0)
                        needed[id] = needed.GetValueOrDefault(id) + remaining;
                }
            }
            return needed;
        }

        /// <summary>
        /// Everything the colony must have in stock to put one <paramref name="design"/> up, in id order: its recipe, and for an orbital
        /// facility the launch fuel that lifts it (<see cref="OrbitalAtb.LiftFuel"/>), on top of the power plants' reserve of that fuel.
        /// </summary>
        internal static IEnumerable<KeyValuePair<string, long>> BuildNeeds(FactionInfoDB info, Entity colony, ComponentDesign design)
        {
            var needs = new Dictionary<string, long>(design.ResourceCosts ?? new Dictionary<string, long>(), StringComparer.Ordinal);
            var (fuelId, kg) = OrbitalAtb.LiftFuel(design, colony);
            if (kg > 0 && LocalConstructionProcessor.TryResolve(info, fuelId, out var fuel))
                needs[fuelId] = needs.GetValueOrDefault(fuelId) + (long)Math.Ceiling(kg / Math.Max(1, fuel.MassPerUnit))
                    + ColonyPowerProcessor.FuelReserveUnits(colony, fuelId);
            return needs.OrderBy(kv => kv.Key, StringComparer.Ordinal);
        }

        /// <summary>
        /// Why this colony cannot run the design now (the same checks <see cref="NpcGeoPlan.TryQueueBuild"/> makes), or null:
        /// the body refuses it, no construction site, short of crew or of spare power.
        /// </summary>
        internal static string? BuildRefusal(ComponentDesign design, Entity colony)
        {
            if (GeoSurveyLevels.InstallRefusal(design, colony) is { } refusal)
                return refusal;
            if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site) || site.PointsPerDay <= 0)
                return "no construction site";
            if (design.CrewReq > 0 && Workforce.Civilians(colony) < design.CrewReq)
                return "short of crew";
            if (design.TryGetAttribute<PowerConsumerAtb>(out var power) && power.Draw_kW > 0
                && colony.TryGetDataBlob<ColonyPowerDB>(out var grid) && grid.Balance_kW < power.Draw_kW)
                return "short of power";
            return null;
        }

        /// <summary>The first of the colony's production lines that can build <paramref name="design"/>, in line id order.</summary>
        internal static string? LineFor(Entity colony, IConstructableDesign design)
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return null;
            foreach (var (id, line) in industry.ProductionLines.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (IndustryTools.LineAccepts(line, design))
                    return id;
            }
            return null;
        }

        /// <summary>The colony can make this good itself: a recipe it holds, a line for it, and an industry head to run Make targets.</summary>
        internal static bool CanMake(FactionInfoDB info, Entity colony, string cargoId)
            => info.IndustryDesigns.TryGetValue(cargoId, out var design) && design != null
               && design.ResourceCosts != null && design.ResourceCosts.Values.Sum() > 0
               && LineFor(colony, design) != null
               && GameEngine.People.IndustrySeat.HasHead(colony);

        /// <summary>A held, researched design whose template id is <paramref name="templateId"/>, site-only first, then by id.</summary>
        internal static ComponentDesign? DesignOfTemplate(FactionInfoDB info, string templateId)
            => info.ComponentDesigns.Values
                .Where(d => d != null && !d.IsObsolete && LocalConstructionJob.ResearchRefusal(info, d) == null && string.Equals(d.TemplateID, templateId, StringComparison.Ordinal))
                .OrderBy(d => LocalConstructionJob.IsSiteOnly(d) ? 0 : 1)
                .ThenBy(d => d.UniqueID, StringComparer.Ordinal)
                .FirstOrDefault();
    }
}

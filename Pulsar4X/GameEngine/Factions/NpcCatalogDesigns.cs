using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Api;

namespace Pulsar4X.Factions
{
    /// <summary>
    /// Geo survey phase 6 follow-up: when an AutoHires NPC researches a tech level that unlocks a
    /// component template, grant every StartingGameData catalog design whose TemplateId matches, if
    /// the faction does not already hold it. The player's design list is left alone. Idempotent and
    /// re-entrant (creating a design increments its own design-research tech).
    /// </summary>
    internal static class NpcCatalogDesigns
    {
        [ThreadStatic]
        static int Depth;

        /// <summary>
        /// Grant catalog designs for component templates listed in <paramref name="unlockedIds"/>
        /// (typically the Unlocks of the level just researched). A no-op for the player and for
        /// non-AutoHires factions.
        /// </summary>
        internal static void AfterTechLevelUp(Game? game, FactionInfoDB info, IEnumerable<string>? unlockedIds)
        {
            if (Depth > 0 || game?.StartingGameData?.ComponentDesigns == null || info == null || !info.AutoHires)
                return;
            if (info.OwningEntity != null && info.OwningEntity.IsValid && info.OwningEntity.Id == game.LocalHumanFactionId)
                return;
            if (unlockedIds == null)
                return;

            var faction = info.OwningEntity;
            if (faction == null || !faction.IsValid)
                return;

            Depth++;
            try
            {
                foreach (var templateId in unlockedIds.Distinct(StringComparer.Ordinal))
                {
                    if (string.IsNullOrEmpty(templateId) || !info.Data.ComponentTemplates.ContainsKey(templateId))
                        continue;
                    GrantForTemplate(game, faction, info, templateId);
                }
            }
            finally
            {
                Depth--;
            }
        }

        /// <summary>
        /// Catch-up used after a charter copies the sponsor's libraries: grant baked survey-station, Surface and Crust Surveyor and
        /// mantle/seabed mine designs whose templates the company already holds, skipping kit designs
        /// <c>CreateFromBlueprint</c> has already added. Other catalog designs are left alone.
        /// </summary>
        internal static void GrantMissing(Game? game, FactionInfoDB info)
        {
            if (info == null)
                return;
            AfterTechLevelUp(game, info, new[]
            {
                CoreIds.GeoSurveyor,
                CoreIds.CrustSurveyor,
                CoreIds.CrustSurveyStation,
                CoreIds.MantleSurveyStation,
                CoreIds.SeabedSurveyStation,
                CoreIds.MantleMine,
                CoreIds.SeabedMine,
            });
        }

        /// <summary>
        /// Grant catalog designs for the given templates even to the player. Used when a ship
        /// scanner template is unlocked (Crust Surveyor) so Early Tech is not left to invent one.
        /// Idempotent: already-held designs are skipped.
        /// </summary>
        internal static void GrantCatalogDesignsFor(Game? game, FactionInfoDB info, IEnumerable<string>? templateIds)
        {
            if (game?.StartingGameData?.ComponentDesigns == null || info == null || templateIds == null)
                return;
            var faction = info.OwningEntity;
            if (faction == null || !faction.IsValid)
                return;
            if (Depth > 0)
                return;
            Depth++;
            try
            {
                foreach (var templateId in templateIds.Distinct(StringComparer.Ordinal))
                {
                    if (string.IsNullOrEmpty(templateId) || !info.Data.ComponentTemplates.ContainsKey(templateId))
                        continue;
                    GrantForTemplate(game, faction, info, templateId);
                }
            }
            finally
            {
                Depth--;
            }
        }

        static void GrantForTemplate(Game game, Entity faction, FactionInfoDB info, string templateId)
        {
            foreach (var blueprint in game.StartingGameData.ComponentDesigns.Values
                .Where(d => d != null && string.Equals(d.TemplateId, templateId, StringComparison.Ordinal))
                .OrderBy(d => d.UniqueID, StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(blueprint.UniqueID))
                    continue;
                if (info.InternalComponentDesigns.ContainsKey(blueprint.UniqueID)
                    || info.Data.Techs.ContainsKey("tech-" + blueprint.UniqueID)
                    || info.Data.LockedTechs.ContainsKey("tech-" + blueprint.UniqueID))
                    continue;
                bool was = ComponentDesigner.StartResearched;
                ComponentDesigner.StartResearched = true;
                try
                {
                    ComponentDesignFromJson.Create(faction, info.Data, blueprint);
                }
                finally
                {
                    ComponentDesigner.StartResearched = was;
                }
            }
        }
    }
}

using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Technology;
using Pulsar4X.Api;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// A save from before the jump drive was its own component (backlog item 19): any ship with warp could jump. On load,
/// every such ship gets a <see cref="JumpDriveAbilityDB"/> with no hull limit, so none loses the ability, and every
/// faction that can build warp drives can build jump drives. Saved designs are left as they are (see the plan,
/// docs/plans/jump-drive.md). Running it again changes nothing.
/// </summary>
public static class JumpDriveMigration
{
    public const string TemplateId = CoreIds.JumpDrive;
    const string WarpTemplateId = "alcubierre-warp-drive";

    /// <summary>The template's jump energy (placeholder, Tweaker to tune). Ships given the ability on load pay this.</summary>
    public const double LegacyEnergyPerTonne_kJ = 15000;

    internal static void AfterLoad(Game game)
    {
        foreach (var manager in game.GlobalManagerDictionary.Values)
            foreach (var ship in manager.GetAllEntitiesWithDataBlob<WarpAbilityDB>())
                GiveShip(ship);

        // The current data is read from disk only when a faction needs a template the save never had.
        TechUnlockRecheck.CurrentTechs? current = null;
        bool currentRead = false;
        foreach (var faction in game.Factions.Values)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.Data == null)
                continue;
            var data = info.Data;
            if (!data.ComponentTemplates.ContainsKey(WarpTemplateId) || data.ComponentTemplates.ContainsKey(TemplateId))
                continue;
            if (!data.Knows(TemplateId))
            {
                var store = game.StartingGameData;
                ComponentTemplateBlueprint? template = null;
                if (store != null && store.ComponentTemplates.TryGetValue(TemplateId, out var saved))
                    template = saved;
                if (template == null)
                {
                    if (!currentRead)
                    {
                        current = TechUnlockRecheck.LoadCurrentTechs(game);
                        currentRead = true;
                    }
                    if (current != null && current.Data.ComponentTemplates.TryGetValue(TemplateId, out var onDisk))
                    {
                        template = onDisk;
                        if (store != null && !store.ComponentTemplates.ContainsKey(TemplateId))
                            store.ComponentTemplates[TemplateId] = TechUnlockRecheck.Copy(onDisk);
                    }
                }
                if (template == null)
                    continue;
                data.AddLockedBlueprint(TechUnlockRecheck.Copy(template));
            }
            data.Unlock(TemplateId);
        }
    }

    /// <summary>A ship with warp and no jump drive gets one with no hull limit. True when it was given.</summary>
    public static bool GiveShip(Entity ship)
    {
        if (!ship.HasDataBlob<ShipInfoDB>() || !ship.HasDataBlob<WarpAbilityDB>() || ship.HasDataBlob<JumpDriveAbilityDB>())
            return false;
        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, CoreIds.Electricity, LegacyEnergyPerTonne_kJ));
        return true;
    }
}

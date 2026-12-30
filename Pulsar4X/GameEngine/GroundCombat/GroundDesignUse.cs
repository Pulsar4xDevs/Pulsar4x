using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The unit designs and groups that something in the game names, and that therefore have to stay as they are: armies (also those that still
/// muster), air groups, troops aboard ships and on their way up or down, battles and fights in ships and colonies, and the reports of both.
/// Units are paid for when they are raised and are entities from then on, so there is no queue beside these.
/// </summary>
internal sealed class GroundDesignUse
{
    readonly HashSet<string> _designs = new(), _groups = new();

    public GroundDesignUse(Game game)
    {
        foreach (var manager in game.Systems.ToArray().Append(game.GlobalManager))
        {
            foreach (var army in BlobsIn<ArmyDB>(manager))
                Add(army.Groups.Concat(army.HeldInside));
            foreach (var airfield in BlobsIn<AirfieldDB>(manager))
                Add(airfield.Groups.Select(g => g.Group));
            foreach (var troops in BlobsIn<ShipTroopsDB>(manager))
                Add(troops.Groups);
            foreach (var trip in BlobsIn<PlanetfallDB>(manager))
                Add(trip.Groups);
            foreach (var fought in BlobsIn<GroundBattleDB>(manager))
                Add(fought.Battle);
            foreach (var fight in BlobsIn<InteriorFightDB>(manager))
            {
                foreach (var state in fight.Frames.Append(fight.Fight).OfType<InteriorFight>())
                    Add(state.Groups.Select(g => g.State));
                _groups.UnionWith((fight.StayedOutside ?? new()).Select(o => o.GroupDesignId));
            }
        }
        // A report looks up what a group is made of.
        foreach (string id in _groups)
            if (game.StartingGameData.GroundGroups.TryGetValue(id, out var group))
                _designs.UnionWith(group.Members.Keys);
    }

    public bool HasGroup(string id) => _groups.Contains(id);
    public bool Has(GroundDesignBlueprint design) => _designs.Contains(design.UniqueID);

    static IEnumerable<T> BlobsIn<T>(EntityManager manager) where T : BaseDataBlob
        => manager.GetAllEntitiesWithDataBlob<T>().Select(e => e.TryGetDataBlob<T>(out var blob) ? blob : null).OfType<T>();

    void Add(GroundBattle battle)
    {
        foreach (var army in battle.Armies)
        {
            Add(army.Groups);
            _designs.UnionWith(army.Wounded.Keys);
        }
        Add(battle.Air.Select(a => a.Group));
        // Whoever is in an event of a report is in a group that it starts with.
        foreach (var report in battle.Reports)
        {
            Add(report.Sides.SelectMany(s => s.Start));
            Add(report.Air.Select(a => a.Start));
        }
    }

    void Add(IEnumerable<GroupState> groups)
    {
        foreach (var group in groups)
        {
            _groups.Add(group.GroupDesignId);
            _designs.UnionWith(group.Members.Select(m => m.DesignId));
        }
    }
}

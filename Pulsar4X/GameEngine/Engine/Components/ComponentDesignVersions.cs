using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Components
{
    /// <summary>
    /// A save from before <see cref="ComponentDesign.DesignVersion"/>: each design loads at 1 (not a prototype), and
    /// <see cref="AfterLoad"/> puts the ones still in a faction's LockedCargoGoods (research not done) back to 0, so
    /// they keep the prototype mark they had. A design whose save has the field keeps its saved value.
    /// See docs/plans/ship-design-copy-on-save.md.
    /// </summary>
    public static class ComponentDesignVersions
    {
        /// <summary>Returns the number of designs set back to 0.</summary>
        internal static int AfterLoad(Game game)
        {
            var factions = game.Factions.Values.ToList();
            if (game.GameMasterFaction != null && !game.Factions.ContainsKey(game.GameMasterFaction.Id))
                factions.Add(game.GameMasterFaction);

            int reset = 0;
            foreach (var faction in factions.OrderBy(f => f.Id))
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;
                foreach (var cargo in info.Data.LockedCargoGoods.GetAll().Values)
                {
                    if (cargo is ComponentDesign { DesignVersionMissingInSave: true } design)
                    {
                        design.DesignVersion = 0;
                        reset++;
                    }
                }
            }
            return reset;
        }
    }
}

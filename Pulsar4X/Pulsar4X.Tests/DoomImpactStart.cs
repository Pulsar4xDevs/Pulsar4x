using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The old "Doom Asteroid Impact (Test)" start, built without its scenario (removed before the alpha release): the Warp Tech
/// Start with its DefaultStart overrides (end-of-life on, Ellie detected and 3 days from Earth, landing at 45 N 5 W, no Thrumbrood).
/// </summary>
internal static class DoomImpactStart
{
    public static NewGameResult Create(int seed = 12345)
    {
        const string warpTechStart = "Pulsar4x.Scenario.WarpTechStart";
        var mods = GameSetup.FindMods("Data");
        var all = mods.Select(m => m.Path).ToList();
        var scenario = new ModLoader().DiscoverScenarios(GameSetup.ScenarioRoots(all)).Values.Single(s => s.Namespace == warpTechStart);
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        foreach (var ns in scenario.RequiredMods ?? new System.Collections.Generic.List<string>())
        {
            var mod = mods.FirstOrDefault(m => m.Manifest.Namespace == ns);
            if (mod.Path != null && !paths.Contains(mod.Path))
                paths.Add(mod.Path);
        }

        var store = GameSetup.LoadModStore(paths, all, warpTechStart);
        var start = store.ScenarioDefaultStart!;
        start.ThrumbroodJumps = 0;
        start.EleStart = true;
        start.DoomAsteroidDays = 3;
        start.DoomAsteroidImpactLatitudeDeg = 45.0;
        start.DoomAsteroidImpactLongitudeDeg = -5.0;
        return GameSetup.Create(store, GameSetup.OptionsFromDefaultStart(store, seed))
            ?? throw new System.InvalidOperationException("the doom impact test start could not be created");
    }
}

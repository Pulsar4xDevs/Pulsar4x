using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Load-time re-check of tech unlocks: a save that researched Construction Automation 1 while the data still unlocked
/// Construction Bay at level 2 gets the bay as researchable once loaded, through the research path's ApplyUnlocks.
/// Only adds; running it again changes nothing.
/// </summary>
[TestFixture]
public class TechUnlockRecheckTests
{
    const string Automation = "tech-construction-automation";
    const string Bay = "tech-construction-bay";

    static (Game Game, Entity Faction, FactionDataStore Data) EarlyTechGame()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null);
        var faction = created!.Value.faction;
        return (created.Value.game, faction, faction.GetDataBlob<FactionInfoDB>().Data);
    }

    /// <summary>The state of a save from before dc0004638: Automation 1 researched under the old data (bay at level 2).</summary>
    static void ResearchAutomationUnderOldData(FactionDataStore data)
    {
        data.IncrementTechLevel("tech-industry-basics");
        Assert.That(data.IsResearchable(Automation), "Industrial Base opens Automation");
        data.Techs[Automation].Unlocks = new Dictionary<int, List<string>> { [2] = new() { Bay } };
        data.IncrementTechLevel(Automation);
        Assert.That(data.Techs[Automation].Level, Is.EqualTo(1));
        Assert.That(data.IsResearchable(Bay), Is.False, "the old data did not unlock the bay at level 1");
        Assert.That(data.LockedTechs.ContainsKey(Bay));
    }

    sealed record Snapshot(
        string[] Techs, string[] LockedTechs, string[] Templates, string[] LockedTemplates, string[] Industry, string[] LockedIndustry,
        string[] Armor, string[] CargoTypes, string[] TechState, string[] Unlocks);

    static Snapshot Take(FactionDataStore d) => new(
        d.Techs.Keys.OrderBy(k => k).ToArray(), d.LockedTechs.Keys.OrderBy(k => k).ToArray(),
        d.ComponentTemplates.Keys.OrderBy(k => k).ToArray(), d.LockedComponentTemplates.Keys.OrderBy(k => k).ToArray(),
        d.IndustryTypes.Keys.OrderBy(k => k).ToArray(), d.LockedIndustryTypes.Keys.OrderBy(k => k).ToArray(),
        d.Armor.Keys.OrderBy(k => k).ToArray(), d.CargoTypes.Keys.OrderBy(k => k).ToArray(),
        d.Techs.Values.OrderBy(t => t.UniqueID).Select(t => $"{t.UniqueID}:{t.Level}:{t.ResearchProgress}:{t.ResearchCost}").ToArray(),
        d.Techs.Values.Concat(d.LockedTechs.Values).OrderBy(t => t.UniqueID)
            .Select(t => t.UniqueID + "=" + string.Join(";", (t.Unlocks ?? new()).OrderBy(kv => kv.Key).Select(kv => kv.Key + ":" + string.Join(",", kv.Value)))).ToArray());

    static void AssertOnlyAdded(Snapshot before, Snapshot after)
    {
        Assert.That(after.Techs, Is.SupersetOf(before.Techs), "no tech re-locked");
        Assert.That(after.Templates, Is.SupersetOf(before.Templates), "no component re-locked");
        Assert.That(after.Industry, Is.SupersetOf(before.Industry), "no industry type re-locked");
        Assert.That(after.Armor, Is.SupersetOf(before.Armor));
        Assert.That(after.CargoTypes, Is.SupersetOf(before.CargoTypes));
        Assert.That(after.Techs.Intersect(after.LockedTechs), Is.Empty, "no tech both locked and unlocked");
        Assert.That(after.Templates.Intersect(after.LockedTemplates), Is.Empty);
        Assert.That(after.Industry.Intersect(after.LockedIndustry), Is.Empty);
        var levels = before.TechState.Select(s => s.Split(':')).ToDictionary(p => p[0], p => (Level: int.Parse(p[1]), Progress: int.Parse(p[2])));
        foreach (var p in after.TechState.Select(s => s.Split(':')))
            if (levels.TryGetValue(p[0], out var was))
            {
                Assert.That(int.Parse(p[1]), Is.EqualTo(was.Level), p[0] + " level kept");
                Assert.That(int.Parse(p[2]), Is.EqualTo(was.Progress), p[0] + " progress kept");
            }
    }

    [Test]
    public void Recheck_MakesTheMovedUnlockResearchable_AndASecondRunChangesNothing()
    {
        var (game, _, data) = EarlyTechGame();
        ResearchAutomationUnderOldData(data);
        var before = Take(data);

        int unlocked = TechUnlockRecheck.AfterLoad(game, game.StartingGameData);

        Assert.That(unlocked, Is.GreaterThanOrEqualTo(1));
        Assert.That(data.IsResearchable(Bay), Is.True, "Automation 1 now unlocks the bay");
        Assert.That(data.Techs[Bay].Level, Is.EqualTo(0), "researchable, not researched");
        Assert.That(data.Techs[Bay].ResearchCost, Is.GreaterThan(0));
        Assert.That(data.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }), "later research follows the current data");
        var after = Take(data);
        AssertOnlyAdded(before, after);
        Assert.That(after.Techs.Except(before.Techs), Does.Contain(Bay));

        Assert.That(TechUnlockRecheck.AfterLoad(game, game.StartingGameData), Is.Zero, "second run unlocks nothing");
        var again = Take(data);
        Assert.That(again, Is.EqualTo(after).Using<Snapshot>((a, b) =>
            a.Techs.SequenceEqual(b.Techs) && a.LockedTechs.SequenceEqual(b.LockedTechs) && a.Templates.SequenceEqual(b.Templates)
            && a.LockedTemplates.SequenceEqual(b.LockedTemplates) && a.Industry.SequenceEqual(b.Industry)
            && a.LockedIndustry.SequenceEqual(b.LockedIndustry) && a.Armor.SequenceEqual(b.Armor) && a.CargoTypes.SequenceEqual(b.CargoTypes)
            && a.TechState.SequenceEqual(b.TechState) && a.Unlocks.SequenceEqual(b.Unlocks)), "idempotent");
    }

    [Test]
    public void Recheck_LeavesAResearchedUnlockAlone()
    {
        var (game, _, data) = EarlyTechGame();
        ResearchAutomationUnderOldData(data);
        // The bay was opened another way and researched, with progress on nothing else.
        data.Unlock(Bay);
        data.IncrementTechLevel(Bay);
        Assert.That(data.Techs[Bay].Level, Is.EqualTo(1));
        var before = Take(data);

        Assert.That(TechUnlockRecheck.AfterLoad(game, game.StartingGameData), Is.Zero, "nothing new to unlock");
        Assert.That(data.Techs[Bay].Level, Is.EqualTo(1), "still researched");
        AssertOnlyAdded(before, Take(data));
    }

    [Test]
    public void Recheck_AddsAnIdTheSaveNeverHad()
    {
        var (game, _, data) = EarlyTechGame();
        ResearchAutomationUnderOldData(data);
        // As if the bay tech was added to the data after the save was made.
        data.LockedTechs.Remove(Bay);
        Assert.That(data.Techs.ContainsKey(Bay) || data.LockedTechs.ContainsKey(Bay), Is.False);

        TechUnlockRecheck.AfterLoad(game, game.StartingGameData);
        Assert.That(data.IsResearchable(Bay), Is.True);
        Assert.That(data.LockedTechs.ContainsKey(Bay), Is.False);
    }

    [Test]
    public void Recheck_ResearchedBayUnlocksItsComponent()
    {
        var (game, _, data) = EarlyTechGame();
        // A researched tech whose level-1 unlock (a component template) is still locked, as if the unlock was added later.
        data.IncrementTechLevel("tech-industry-basics");
        data.IncrementTechLevel(Automation);
        Assert.That(data.IsResearchable(Bay));
        data.Techs[Bay].Unlocks = new Dictionary<int, List<string>>();
        data.IncrementTechLevel(Bay);
        var component = game.StartingGameData.Techs[Bay].Unlocks[1].Single();
        Assert.That(data.LockedComponentTemplates.ContainsKey(component), $"{component} still locked");

        TechUnlockRecheck.AfterLoad(game, game.StartingGameData);
        Assert.That(data.ComponentTemplates.ContainsKey(component), $"{component} is available");
        Assert.That(data.LockedComponentTemplates.ContainsKey(component), Is.False);
    }

    [Test]
    public void SaveLoadRoundTrip_RunsTheRecheckWithTheCurrentDataFromDisk()
    {
        var (game, _, data) = EarlyTechGame();
        ResearchAutomationUnderOldData(data);
        // The save's own copy of the data is the old one too.
        game.StartingGameData.Techs[Automation].Unlocks = new Dictionary<int, List<string>> { [2] = new() { Bay } };
        Assert.That(TechUnlockRecheck.LoadCurrentData(game), Is.Not.Null, "the mod folders are found again");

        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(game));
        var loadedData = faction.GetDataBlob<FactionInfoDB>().Data;
        Assert.That(loadedData.Techs[Automation].Level, Is.EqualTo(1));
        Assert.That(loadedData.IsResearchable(Bay), Is.True, "the load hook unlocked the bay from the current data");
        Assert.That(loadedData.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));

        var before = Take(loadedData);
        Assert.That(TechUnlockRecheck.AfterLoad(loaded, TechUnlockRecheck.LoadCurrentData(loaded)), Is.Zero, "the hook already ran");
        AssertOnlyAdded(before, Take(loadedData));
        Assert.That(Take(loadedData).Techs, Is.EqualTo(before.Techs));
    }
}

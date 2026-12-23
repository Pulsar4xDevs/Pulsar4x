using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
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
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return (created.Value.game, faction, factionInfoDB.Data);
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
        Assert.That(TechUnlockRecheck.LoadCurrentTechs(game)?.Complete, Is.True, "the mod folders are found again");

        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(game));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var loadedData = factionFactionInfoDB.Data;
        Assert.That(loadedData.Techs[Automation].Level, Is.EqualTo(1));
        Assert.That(loadedData.IsResearchable(Bay), Is.True, "the load hook unlocked the bay from the current data");
        Assert.That(loadedData.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));

        var before = Take(loadedData);
        Assert.That(TechUnlockRecheck.AfterLoad(loaded, TechUnlockRecheck.LoadCurrentTechs(loaded)!.Techs), Is.Zero, "the hook already ran");
        AssertOnlyAdded(before, Take(loadedData));
        Assert.That(Take(loadedData).Techs, Is.EqualTo(before.Techs));
    }

    const string ForeignDirectory = "/home/someone-else/.local/share/Pulsar4X/Pulsar4X/Mods/basemod";

    /// <summary>The state of a save made on another machine under the old data: its mod folder is that machine's.</summary>
    static (Game Game, FactionDataStore Data) OldForeignSave()
    {
        var (game, _, data) = EarlyTechGame();
        ResearchAutomationUnderOldData(data);
        game.StartingGameData.Techs[Automation].Unlocks = new Dictionary<int, List<string>> { [2] = new() { Bay } };
        foreach (var manifest in game.StartingGameData.ModManifests)
            manifest.ModDirectory = ForeignDirectory;
        Assert.That(Directory.Exists(ForeignDirectory), Is.False);
        return (game, data);
    }

    static string FullDataModsPath => Path.GetFullPath("Data");

    [Test]
    public void AForeignModDirectory_ResolvesThroughThisInstallsModsFolder()
    {
        var (game, _) = OldForeignSave();
        Assert.That(GameSetup.ModsPath, Is.EqualTo("Data"), "the mod list records the install's mods folder");

        var current = TechUnlockRecheck.LoadCurrentTechs(game);
        Assert.That(current, Is.Not.Null);
        Assert.That(current!.Complete, Is.True, string.Join("; ", current.Missing));
        Assert.That(current.Techs[Automation].Unlocks[1], Does.Contain(Bay), "the current data from this install");

        // A relative folder recorded on another machine resolves the same way.
        foreach (var manifest in game.StartingGameData.ModManifests)
            manifest.ModDirectory = "Data/../not-here/basemod";
        Assert.That(TechUnlockRecheck.LoadCurrentTechs(game, new[] { FullDataModsPath })?.Complete, Is.True);
        foreach (var manifest in game.StartingGameData.ModManifests)
            manifest.ModDirectory = ForeignDirectory;

        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(game));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var loadedData = factionInfoDB.Data;
        Assert.That(loadedData.IsResearchable(Bay), Is.True, "the load hook found the mod by namespace");
        Assert.That(loadedData.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public void AMissingLaterMod_DoesNotDropTheOthers_AndOnlyItsUnlocksAreKept()
    {
        var (game, data) = OldForeignSave();
        const string FromMissingMod = "tech-from-a-missing-mod";
        // The save's lists: the old bay at level 2 (basemod has since moved it to 1) and an id only the missing mod defines.
        data.Techs[Automation].Unlocks = new Dictionary<int, List<string>> { [2] = new() { Bay, FromMissingMod } };
        game.StartingGameData.Techs[Automation].Unlocks = TechUnlockRecheck.CopyUnlocks(data.Techs[Automation].Unlocks);
        game.StartingGameData.ModManifests.Add(new ModManifest { Namespace = "Someone.Missing.Mod", ModDirectory = "/nowhere/missing-mod", DataFiles = new() });

        var current = TechUnlockRecheck.LoadCurrentTechs(game);
        Assert.That(current, Is.Not.Null, "basemod is still read");
        Assert.That(current!.Complete, Is.False);
        Assert.That(current.Missing, Has.Count.EqualTo(1));
        Assert.That(current.Missing[0], Does.Contain("Someone.Missing.Mod"));
        Assert.That(current.Techs[Automation].Unlocks[1], Does.Contain(Bay));

        TechUnlockRecheck.AfterLoad(game, current);
        Assert.That(data.IsResearchable(Bay), Is.True);
        var lists = data.Techs[Automation].Unlocks;
        Assert.That(lists[1], Does.Contain(Bay), "the found mod's lists are applied");
        Assert.That(lists[2], Does.Not.Contain(Bay), "an unlock the found mod moved away stays moved");
        Assert.That(lists[2], Does.Contain(FromMissingMod), "the missing mod's unlock is kept");
        Assert.That(game.StartingGameData.Techs[Automation].Unlocks[2], Is.EqualTo(new[] { FromMissingMod }), "the save's own data the same");
    }

    [Test]
    public void AHeadlessLoad_WithoutAModList_FindsTheModsInTheStandardFolder()
    {
        var (game, _) = OldForeignSave();
        string json = Game.Save(game);
        string? modsPath = GameSetup.ModsPath;
        try
        {
            GameSetup.ModsPath = null;
            var (_, faction) = GameSetup.LoadSaveJson(json);
            Assert.That(GameSetup.ModsPath, Is.EqualTo(GameSetup.DefaultModsPath));
            Assert.That(Directory.Exists(GameSetup.DefaultModsPath), "<app>/Data is the standard mods folder");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            Assert.That(data.IsResearchable(Bay), Is.True, "found through the default mods folder");
            Assert.That(data.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));
        }
        finally
        {
            GameSetup.ModsPath = modsPath;
        }
    }

    [Test]
    public void AnUnlockedItemTheSaveNeverHad_IsAddedFromTheCurrentData_AsEachFactionsOwnCopy()
    {
        var (game, faction, data) = EarlyTechGame();
        data.IncrementTechLevel("tech-industry-basics");
        data.IncrementTechLevel(Automation);
        data.Techs[Bay].Unlocks = new Dictionary<int, List<string>>();
        data.IncrementTechLevel(Bay);
        var component = game.StartingGameData.Techs[Bay].Unlocks[1].Single();
        // As if the component was added to the data after the save was made: no faction and not the save's data has it.
        foreach (var f in game.Factions.Values.Append(game.GameMasterFaction))
        {
            if (!f.TryGetDataBlob<FactionInfoDB>(out var fFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            fFactionInfoDB.Data.LockedComponentTemplates.Remove(component);
        }
        game.StartingGameData.ComponentTemplates.Remove(component);
        game.StartingGameData.Techs[Bay].Unlocks = new Dictionary<int, List<string>>();
        Assert.That(data.Knows(component), Is.False);

        var current = TechUnlockRecheck.LoadCurrentTechs(game, new[] { FullDataModsPath });
        Assert.That(current?.Complete, Is.True);
        int ids = game.EntityIDCounter;
        TechUnlockRecheck.AfterLoad(game, current!);
        Assert.That(game.EntityIDCounter, Is.EqualTo(ids), "no entity ids");

        Assert.That(data.ComponentTemplates.ContainsKey(component), $"{component} added and unlocked");
        Assert.That(data.LockedComponentTemplates.ContainsKey(component), Is.False);
        Assert.That(data.Techs[Bay].Unlocks[1], Does.Contain(component), "kept in the tech's list");
        Assert.That(game.StartingGameData.ComponentTemplates.ContainsKey(component), "the save's own data has it too");
        var added = data.ComponentTemplates[component];
        Assert.That(added, Is.Not.SameAs(current!.Data.ComponentTemplates[component]), "a copy, not the read instance");
        Assert.That(added, Is.Not.SameAs(game.StartingGameData.ComponentTemplates[component]));
        Assert.That(added.Name, Is.EqualTo(current.Data.ComponentTemplates[component].Name));
        Assert.That(added.Properties?.Count, Is.EqualTo(current.Data.ComponentTemplates[component].Properties?.Count));
        Assert.That(added.FullIdentifier, Is.EqualTo(current.Data.ComponentTemplates[component].FullIdentifier));

        // An id nothing defines stays in the list, unlocked by nothing, for a later load to pick up.
        const string Nowhere = "component-not-in-any-data";
        current.Techs[Bay].Unlocks[1].Add(Nowhere);
        TechUnlockRecheck.AfterLoad(game, current);
        Assert.That(data.Knows(Nowhere), Is.False);
        Assert.That(data.Techs[Bay].Unlocks[1], Does.Contain(Nowhere));
        _ = faction;
    }

    [Test]
    public void AfterARecheck_TheSavesOwnDataMatches_SoAFallbackReloadKeepsTheNewLists()
    {
        var (game, _) = OldForeignSave();
        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(game));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Data.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));
        Assert.That(loaded.StartingGameData.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }), "StartingGameData took the current lists");
        Assert.That(loaded.StartingGameData.Techs[Automation].Unlocks[1], Does.Contain(Bay));

        // Next load on a machine without the mods: the save's own data is all there is.
        string json = Game.Save(loaded);
        string? modsPath = GameSetup.ModsPath;
        try
        {
            GameSetup.ModsPath = "/nowhere/mods";
            Assert.That(TechUnlockRecheck.LoadCurrentTechs(loaded), Is.Null, "nothing to read: falls back");
            var (again, againFaction) = GameSetup.LoadSaveJson(json);
            if (!againFaction.TryGetDataBlob<FactionInfoDB>(out var againFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = againFactionFactionInfoDB.Data;
            Assert.That(data.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }), "the fallback did not bring the old lists back");
            Assert.That(data.IsResearchable(Bay), Is.True);
            Assert.That(again.StartingGameData.Techs[Automation].Unlocks.Keys, Is.EqualTo(new[] { 1 }));
        }
        finally
        {
            GameSetup.ModsPath = modsPath;
        }
    }

    [Test]
    public void ALoad_TakesNoEntityIds()
    {
        var (game, _) = OldForeignSave();
        string json = Game.Save(game);
        int counter = game.EntityIDCounter;

        Assert.That(TechUnlockRecheck.LoadCurrentTechs(game)?.Complete, Is.True);
        Assert.That(game.EntityIDCounter, Is.EqualTo(counter), "reading the current techs takes no ids");

        var (loaded, faction) = GameSetup.LoadSaveJson(json);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Data.IsResearchable(Bay), Is.True, "the re-check ran");
        Assert.That(loaded.EntityIDCounter, Is.EqualTo(counter), "the counter is the saved one after the load");
    }
}

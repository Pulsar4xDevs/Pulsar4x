using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

/// <summary>
/// Space Master's Unlocks tab (<see cref="SpaceMasterUnlocks"/>): its rows per kind, search and locked/unlocked filters, and the
/// Unlock, Unlock all shown and Research +1 buttons on a live faction's data.
/// </summary>
[TestFixture]
public class SpaceMasterUnlocksTests
{
    FactionDataStore _data = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        if (!result!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _data = factionInfoDB.Data;
    }

    [Test]
    public void Rows_ListLockedAndUnlocked_AndFilterBySearchAndStatus()
    {
        foreach (SpaceMasterUnlocks.Kind kind in System.Enum.GetValues(typeof(SpaceMasterUnlocks.Kind)))
        {
            var all = SpaceMasterUnlocks.Rows(_data, kind);
            var locked = SpaceMasterUnlocks.Rows(_data, kind, show: SpaceMasterUnlocks.Show.Locked);
            var open = SpaceMasterUnlocks.Rows(_data, kind, show: SpaceMasterUnlocks.Show.Unlocked);
            Assert.That(locked.Count + open.Count, Is.EqualTo(all.Count), kind.ToString());
            Assert.That(locked, Is.All.Matches<SpaceMasterUnlocks.Row>(r => !r.Unlocked), kind.ToString());
            Assert.That(SpaceMasterUnlocks.Count(_data, kind), Is.EqualTo((open.Count, all.Count)), kind.ToString());
        }
        Assert.That(SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech).Count, Is.EqualTo(_data.Techs.Count + _data.LockedTechs.Count));
        Assert.That(SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.ComponentTemplate, show: SpaceMasterUnlocks.Show.Locked), Is.Not.Empty,
            "precondition: an early start has templates still to unlock");

        var engine = SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech, "CHEMICAL rock");
        Assert.That(engine.Select(r => r.Id), Does.Contain("tech-conventional-engine"), "search is by name, any case");
        Assert.That(SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech, "conventional-engine").Select(r => r.Id),
            Does.Contain("tech-conventional-engine"), "and by id");
        Assert.That(SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech, "no-such-thing-at-all"), Is.Empty);
    }

    [Test]
    public void Unlock_MovesOneRowToUnlocked_AndATechGetsItsResearchCost()
    {
        var row = SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech, show: SpaceMasterUnlocks.Show.Locked).First();
        Assert.That(SpaceMasterUnlocks.Unlock(_data, row), Is.True);
        Assert.That(_data.Techs.ContainsKey(row.Id), Is.True);
        Assert.That(_data.LockedTechs.ContainsKey(row.Id), Is.False);
        Assert.That(_data.Techs[row.Id].ResearchCost, Is.EqualTo(_data.Techs[row.Id].TechCostFormula()));

        var again = SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech).Single(r => r.Id == row.Id);
        Assert.That(again.Unlocked, Is.True);
        Assert.That(SpaceMasterUnlocks.Unlock(_data, again), Is.False, "an unlocked row is left alone");
    }

    [Test]
    public void UnlockAll_UnlocksOnlyTheShownLockedRows()
    {
        var kind = SpaceMasterUnlocks.Kind.ComponentTemplate;
        var lockedBefore = SpaceMasterUnlocks.Rows(_data, kind, show: SpaceMasterUnlocks.Show.Locked);
        Assume.That(lockedBefore.Count, Is.GreaterThanOrEqualTo(2));
        var shown = lockedBefore.Take(lockedBefore.Count / 2).ToList();

        Assert.That(SpaceMasterUnlocks.UnlockAll(_data, shown), Is.EqualTo(shown.Count));
        foreach (var row in shown)
            Assert.That(_data.ComponentTemplates.ContainsKey(row.Id), Is.True, row.Id);
        Assert.That(SpaceMasterUnlocks.Rows(_data, kind, show: SpaceMasterUnlocks.Show.Locked).Count,
            Is.EqualTo(lockedBefore.Count - shown.Count), "rows not shown stay locked");
    }

    [Test]
    public void CargoGoods_AndCargoTypes_Unlock()
    {
        foreach (var kind in new[] { SpaceMasterUnlocks.Kind.CargoGood, SpaceMasterUnlocks.Kind.CargoType })
        {
            var locked = SpaceMasterUnlocks.Rows(_data, kind, show: SpaceMasterUnlocks.Show.Locked).FirstOrDefault();
            if (locked == null)
                continue;
            Assert.That(SpaceMasterUnlocks.Unlock(_data, locked), Is.True, kind.ToString());
            Assert.That(SpaceMasterUnlocks.Rows(_data, kind).Single(r => r.Id == locked.Id).Unlocked, Is.True, kind.ToString());
        }
    }

    [Test]
    public void ResearchLevel_RaisesAnUnlockedTechOneLevel()
    {
        var row = SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech).First(r => r.CanResearch);
        Assert.That(SpaceMasterUnlocks.ResearchLevel(_data, row), Is.True);
        Assert.That(_data.Techs[row.Id].Level, Is.EqualTo(row.Level + 1));

        var lockedRow = SpaceMasterUnlocks.Rows(_data, SpaceMasterUnlocks.Kind.Tech, show: SpaceMasterUnlocks.Show.Locked).FirstOrDefault();
        if (lockedRow != null)
            Assert.That(SpaceMasterUnlocks.ResearchLevel(_data, lockedRow), Is.False, "a locked tech is unlocked first");
    }
}
